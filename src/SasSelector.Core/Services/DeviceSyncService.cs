using System.Diagnostics;
using SasSelector.Core.Diagnostics;
using SasSelector.Core.Models;
using SasSelector.Core.Network;

namespace SasSelector.Core.Services;

public enum ConnectionStatus
{
    Connecting,
    Online,
    Offline,
    Discovering
}

public sealed record SyncSnapshot(
    ConnectionStatus Status,
    DeviceState? State,
    string ActiveBaseUri,
    string? LastError);

public sealed class DeviceSyncService : IDisposable
{
    private readonly ISasApiClient _api;
    private readonly IConfigService _configService;
    private readonly IMacDiscoveryService? _discoveryService;

    private readonly object _stateGate = new();

    /// <summary>
    /// Serialises verified commands: two quick clicks (which are now allowed to run concurrently) must not
    /// interleave their confirmation reads, otherwise each would "see" the other's result and retry,
    /// sending four commands instead of two. With this gate the last click deterministically wins.
    /// </summary>
    private readonly SemaphoreSlim _commandSequence = new(1, 1);

    private readonly Dictionary<int, DateTime> _attLastSentUtc = new();
    private readonly Dictionary<int, CancellationTokenSource> _attCommitTimers = new();
    private readonly Dictionary<int, int> _attPendingValues = new();

    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private bool _isWindowVisible = true;
    private int _consecutiveFailures;
    private DateTime _lastAutoDiscoveryUtc = DateTime.MinValue;
    private bool _macCapturedThisSession;

    /// <summary>How often a command is sent before giving up (i.e. one retry).</summary>
    private const int CommandMaxAttempts = 2;

    /// <summary>Wait before reading /api/state to confirm a command (the firmware's own web UI uses 200 ms).</summary>
    private const int CommandConfirmDelayMs = 200;

    /// <summary>Wait before the confirmation read of a retried command.</summary>
    private const int CommandRetryDelayMs = 400;

    public DeviceSyncService(
        ISasApiClient api,
        IConfigService configService,
        IMacDiscoveryService? discoveryService = null)
    {
        _api = api;
        _configService = configService;
        _discoveryService = discoveryService;

        var cfg = _configService.Current;
        _api.Configure(cfg.BuildBaseUri(), cfg.RequestTimeoutMs);
        _configService.ConfigChanged += OnConfigChanged;
    }

    public ConnectionStatus Status { get; private set; } = ConnectionStatus.Connecting;
    public DeviceState? CurrentState { get; private set; }
    public string? LastError { get; private set; }
    public string ActiveBaseUri => _api.BaseUri;

    public event EventHandler<SyncSnapshot>? SnapshotChanged;
    public event EventHandler<string>? DeviceIpRediscovered;

    public void Start()
    {
        if (_loopTask is not null)
            return;

        _loopCts = new CancellationTokenSource();
        _loopTask = Task.Run(() => PollLoopAsync(_loopCts.Token));
    }

    public async Task StopAsync()
    {
        if (_loopCts is null || _loopTask is null)
            return;

        await _loopCts.CancelAsync().ConfigureAwait(false);
        try
        {
            await _loopTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _loopCts.Dispose();
            _loopCts = null;
            _loopTask = null;
        }
    }

    public void SetWindowVisible(bool visible) => _isWindowVisible = visible;

    public bool IsAttenuationDragging(int ampSlot)
    {
        lock (_stateGate)
        {
            return _attPendingValues.ContainsKey(ampSlot);
        }
    }

    public async Task<DeviceState?> RefreshNowAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_api.BaseUri))
        {
            lock (_stateGate)
            {
                Status = ConnectionStatus.Offline;
                LastError = "기기 IP가 설정되지 않았습니다.";
            }
            RaiseSnapshot();
            return null;
        }

        try
        {
            var fresh = await _api.GetStateAsync(ct).ConfigureAwait(false);
            ApplyFreshState(fresh);
            return fresh;
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            HandlePollFailure(ex.Message);
            return null;
        }
    }

    /// <summary>Firmware power is a toggle; reads the state first and verifies the result.</summary>
    public async Task<bool> TogglePowerAsync(CancellationToken ct = default)
    {
        var state = await EnsureFreshStateAsync(ct).ConfigureAwait(false);
        if (state is null || state.IsHardwareMenuLocked)
            return false;

        return await SetPowerAsync(!state.IsPoweredOn, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Firmware 'power' command is toggle-only, so explicit On/Off reads the current state first and only
    /// toggles when it differs. After a toggle the state is re-read; if the device acknowledged the command
    /// without applying it, the read/toggle cycle runs once more - never a blind double toggle.
    /// </summary>
    public async Task<bool> SetPowerAsync(bool targetOn, CancellationToken ct = default)
    {
        await _commandSequence.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await SetPowerCoreAsync(targetOn, ct).ConfigureAwait(false);
        }
        finally
        {
            _commandSequence.Release();
        }
    }

    private async Task<bool> SetPowerCoreAsync(bool targetOn, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= CommandMaxAttempts; attempt++)
        {
            try
            {
                var state = await EnsureFreshStateAsync(ct).ConfigureAwait(false);
                if (state is null || state.IsHardwareMenuLocked)
                    return false;

                if (state.IsPoweredOn == targetOn)
                    return true;

                var started = Stopwatch.GetTimestamp();
                await _api.TogglePowerAsync(ct).ConfigureAwait(false);
                DiagnosticsLog.Write("cmd",
                    $"power toggle attempt {attempt}/{CommandMaxAttempts} sent in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0}ms");

                if (await ConfirmAsync(s => s.IsPoweredOn == targetOn, "power", attempt, ct).ConfigureAwait(false))
                    return true;
            }
            catch (Exception ex) when (!IsCallerCancellation(ex, ct))
            {
                DiagnosticsLog.Write("cmd",
                    $"power attempt {attempt}/{CommandMaxAttempts} FAILED: {ex.GetType().Name}: {ex.Message}");
            }

            if (attempt < CommandMaxAttempts)
            {
                DiagnosticsLog.Write("cmd", "power not confirmed -> re-reading the state before the retry");
                await Task.Delay(CommandRetryDelayMs, ct).ConfigureAwait(false);
            }
        }

        DiagnosticsLog.Write("cmd", $"power GAVE UP after {CommandMaxAttempts} attempts");
        return false;
    }

    // Absolute (idempotent) selection commands are verified against /api/state and retried once when the
    // device acknowledged but did not apply them (see SendVerifiedAsync).
    public Task<bool> SetModeAsync(OperatingMode mode, CancellationToken ct = default) =>
        SendVerifiedAsync(t => _api.SetModeAsync(mode, t), s => s.Mode == mode, $"mode={(int)mode}", ct);

    public Task<bool> SetSourceAsync(int sourceIndex, CancellationToken ct = default) =>
        SendVerifiedAsync(t => _api.SetSourceAsync(sourceIndex, t), s => s.SourceIndex == sourceIndex, $"src={sourceIndex}", ct);

    public Task<bool> SetAmpAsync(int ampIndex, CancellationToken ct = default) =>
        SendVerifiedAsync(t => _api.SetAmpAsync(ampIndex, t), s => s.AmpIndex == ampIndex, $"amp={ampIndex}", ct);

    public Task<bool> SetSpeakerAsync(int speakerIndex, CancellationToken ct = default) =>
        SendVerifiedAsync(t => _api.SetSpeakerAsync(speakerIndex, t), s => s.SpeakerIndex == speakerIndex, $"spk={speakerIndex}", ct);

    public Task<bool> SetDisplayAsync(DisplayMode display, CancellationToken ct = default) =>
        SendVerifiedAsync(t => _api.SetDisplayAsync(display, t), s => s.Display == display, $"disp={(int)display}", ct);

    public Task<bool> SetFftGainAsync(FftGainLevel gain, CancellationToken ct = default) =>
        SendVerifiedAsync(t => _api.SetFftGainAsync(gain, t), s => s.FftGain == gain, $"fftgain={(int)gain}", ct);

    public Task<bool> SetVolumeOnAsync(bool volumeOn, CancellationToken ct = default) =>
        SendVerifiedAsync(t => _api.SetVolumeOnAsync(volumeOn, t), s => s.IsVolumeOn == volumeOn, $"volbyp={(volumeOn ? 0 : 1)}", ct);

    public Task<bool> SetSpeakerGainHighAsync(bool high, CancellationToken ct = default) =>
        SendVerifiedAsync(t => _api.SetSpeakerGainHighAsync(high, t), s => s.IsSpeakerGainHigh == high, $"spkgain={(high ? 1 : 0)}", ct);

    public Task<bool> SetSubwooferOnAsync(bool on, CancellationToken ct = default) =>
        SendVerifiedAsync(t => _api.SetSubwooferOnAsync(on, t), s => s.IsSubwooferOn == on, $"sub={(on ? 1 : 0)}", ct);

    public Task<bool> SetTestViewAsync(TestViewMode view, CancellationToken ct = default) =>
        SendVerifiedAsync(t => _api.SetTestViewAsync(view, t), s => s.TestView == view, $"view={(int)view}", ct);

    /// <summary>Auto tuning is a fire-and-forget action; /api/state cannot confirm it.</summary>
    public Task SendAutoTuneAsync(int command, CancellationToken ct = default) =>
        SendAndRefreshAsync(() => _api.SendAutoTuneAsync(command, ct), ct);

    /// <summary>
    /// Mirrors firmware JS attSet(): throttles k=0 preview at &gt;120ms while dragging,
    /// then sends k=1 commit after 700ms settle.
    /// </summary>
    public void QueueAttenuationChange(int ampSlot, int rawValue, bool immediateCommit = false)
    {
        int clamped = Math.Clamp(rawValue, 0, 190);
        bool sendPreviewNow = false;
        CancellationTokenSource? previousTimer;
        var commitCts = new CancellationTokenSource();

        lock (_stateGate)
        {
            _attPendingValues[ampSlot] = clamped;
            if (CurrentState is not null)
            {
                CurrentState = ampSlot switch
                {
                    1 => CurrentState with { Att1Raw = clamped },
                    2 => CurrentState with { Att2Raw = clamped },
                    3 => CurrentState with { Att3Raw = clamped },
                    _ => CurrentState
                };
            }

            if (_attCommitTimers.TryGetValue(ampSlot, out previousTimer))
            {
                previousTimer.Cancel();
                previousTimer.Dispose();
            }
            _attCommitTimers[ampSlot] = commitCts;

            var now = DateTime.UtcNow;
            if (!immediateCommit && (!_attLastSentUtc.TryGetValue(ampSlot, out var last) || (now - last).TotalMilliseconds >= 120))
            {
                _attLastSentUtc[ampSlot] = now;
                sendPreviewNow = true;
            }
        }

        if (sendPreviewNow)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await _api.SetAttenuationAsync(ampSlot, clamped, commit: false).ConfigureAwait(false);
                }
                catch
                {
                }
            });
        }

        int settleDelay = immediateCommit ? 0 : 700;
        _ = Task.Run(async () =>
        {
            try
            {
                if (settleDelay > 0)
                    await Task.Delay(settleDelay, commitCts.Token).ConfigureAwait(false);

                await _api.SetAttenuationAsync(ampSlot, clamped, commit: true, commitCts.Token).ConfigureAwait(false);
                lock (_stateGate)
                {
                    _attPendingValues.Remove(ampSlot);
                }
                await DelayedPollAfterCommandAsync(commitCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
                lock (_stateGate)
                {
                    _attPendingValues.Remove(ampSlot);
                }
            }
        });
    }

    public async Task<string?> TryRediscoverByMacAsync(CancellationToken ct = default)
    {
        if (_discoveryService is null)
            return null;

        var cfg = _configService.Current;
        if (string.IsNullOrWhiteSpace(cfg.DeviceMac))
            return null;

        lock (_stateGate)
        {
            Status = ConnectionStatus.Discovering;
        }
        RaiseSnapshot();

        var result = await _discoveryService.DiscoverByMacAsync(
            cfg.DeviceMac,
            cfg.DevicePort,
            cfg.ManualSubnetCidr,
            cfg.RequestTimeoutMs,
            ct).ConfigureAwait(false);

        if (result is not null)
        {
            _configService.Update(c => c.DeviceHost = result.IpAddress);
            DeviceIpRediscovered?.Invoke(this, result.IpAddress);
            await RefreshNowAsync(ct).ConfigureAwait(false);
            return result.IpAddress;
        }

        lock (_stateGate)
        {
            Status = ConnectionStatus.Offline;
        }
        RaiseSnapshot();
        return null;
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var cfg = _configService.Current;
            if (!cfg.IsDeviceConfigured)
            {
                lock (_stateGate)
                {
                    Status = ConnectionStatus.Offline;
                    LastError = "기기 IP가 설정되지 않았습니다.";
                }
                RaiseSnapshot();
            }
            else
            {
                try
                {
                    var fresh = await _api.GetStateAsync(ct).ConfigureAwait(false);
                    ApplyFreshState(fresh);
                    await TryCaptureMacOnceAsync(fresh, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    HandlePollFailure(ex.Message);
                    await MaybeAutoDiscoverAsync(cfg, ct).ConfigureAwait(false);
                }
            }

            int delayMs = _isWindowVisible ? cfg.ActivePollIntervalMs : cfg.TrayPollIntervalMs;
            try
            {
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task SendAndRefreshAsync(Func<Task> action, CancellationToken ct)
    {
        await action().ConfigureAwait(false);
        await DelayedPollAfterCommandAsync(ct).ConfigureAwait(false);
    }

    private async Task DelayedPollAfterCommandAsync(CancellationToken ct)
    {
        await Task.Delay(200, ct).ConfigureAwait(false);
        await RefreshNowAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Post-idle warm-up: refreshes the state right now so the first user click does not pay for a stale
    /// socket / sleeping device (called when the window is restored from the tray).
    /// </summary>
    public Task WarmUpAsync(CancellationToken ct = default) => RefreshNowAsync(ct);

    /// <summary>
    /// Sends an absolute (idempotent) command and confirms it against /api/state. When the device
    /// acknowledges the command but does not apply it - the "first click after a long idle is swallowed"
    /// case reproduced on 2026-12-12 - the command is sent once more with a fresh connection.
    /// </summary>
    private async Task<bool> SendVerifiedAsync(
        Func<CancellationToken, Task> send,
        Func<DeviceState, bool> applied,
        string label,
        CancellationToken ct)
    {
        await _commandSequence.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await SendVerifiedCoreAsync(send, applied, label, ct).ConfigureAwait(false);
        }
        finally
        {
            _commandSequence.Release();
        }
    }

    private async Task<bool> SendVerifiedCoreAsync(
        Func<CancellationToken, Task> send,
        Func<DeviceState, bool> applied,
        string label,
        CancellationToken ct)
    {
        for (var attempt = 1; attempt <= CommandMaxAttempts; attempt++)
        {
            var started = Stopwatch.GetTimestamp();
            try
            {
                await send(ct).ConfigureAwait(false);
                DiagnosticsLog.Write("cmd",
                    $"{label} attempt {attempt}/{CommandMaxAttempts} sent in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0}ms");

                if (await ConfirmAsync(applied, label, attempt, ct).ConfigureAwait(false))
                    return true;
            }
            catch (Exception ex) when (!IsCallerCancellation(ex, ct))
            {
                DiagnosticsLog.Write("cmd",
                    $"{label} attempt {attempt}/{CommandMaxAttempts} FAILED: {ex.GetType().Name}: {ex.Message}");
            }

            if (attempt < CommandMaxAttempts)
            {
                DiagnosticsLog.Write("cmd", $"{label} not confirmed -> retrying with a fresh connection");
                await Task.Delay(CommandRetryDelayMs, ct).ConfigureAwait(false);
            }
        }

        DiagnosticsLog.Write("cmd", $"{label} GAVE UP after {CommandMaxAttempts} attempts");
        return false;
    }

    /// <summary>Reads /api/state after the settle delay and returns whether the command was applied.</summary>
    private async Task<bool> ConfirmAsync(
        Func<DeviceState, bool> applied,
        string label,
        int attempt,
        CancellationToken ct)
    {
        await Task.Delay(attempt == 1 ? CommandConfirmDelayMs : CommandRetryDelayMs, ct).ConfigureAwait(false);

        var fresh = await RefreshNowAsync(ct).ConfigureAwait(false);
        var ok = fresh is not null && applied(fresh);

        DiagnosticsLog.Write("confirm",
            $"{label} attempt {attempt} ok={ok} state={(fresh is null ? "unreadable" : DescribeState(fresh))}");

        return ok;
    }

    private static string DescribeState(DeviceState state) =>
        $"p={(state.IsPoweredOn ? 1 : 0)} menu={(state.IsHardwareMenuLocked ? 1 : 0)} m={(int)state.Mode} " +
        $"src={state.SourceIndex} amp={state.AmpIndex} spk={state.SpeakerIndex} sw={(state.IsSubwooferOn ? 1 : 0)} d={(int)state.Display}";

    /// <summary>
    /// True only when the CALLER cancelled. A request timeout surfaces as <c>TaskCanceledException</c> too,
    /// but it is a device/network failure (the rack must retry, not abort silently).
    /// </summary>
    private static bool IsCallerCancellation(Exception ex, CancellationToken ct) =>
        ex is OperationCanceledException && ct.IsCancellationRequested;

    private async Task<DeviceState?> EnsureFreshStateAsync(CancellationToken ct)
    {
        try
        {
            var fresh = await _api.GetStateAsync(ct).ConfigureAwait(false);
            ApplyFreshState(fresh);
            return fresh;
        }
        catch (Exception ex) when (!IsCallerCancellation(ex, ct))
        {
            HandlePollFailure(ex.Message);
            return null;
        }
    }

    private void ApplyFreshState(DeviceState fresh)
    {
        lock (_stateGate)
        {
            _consecutiveFailures = 0;
            Status = ConnectionStatus.Online;
            LastError = null;

            // Preserve locally held attenuation slider value while dragging (mirrors JS hold=1)
            CurrentState = fresh with
            {
                Att1Raw = _attPendingValues.TryGetValue(1, out var p1) ? p1 : fresh.Att1Raw,
                Att2Raw = _attPendingValues.TryGetValue(2, out var p2) ? p2 : fresh.Att2Raw,
                Att3Raw = _attPendingValues.TryGetValue(3, out var p3) ? p3 : fresh.Att3Raw
            };
        }

        RaiseSnapshot();
    }

    private void HandlePollFailure(string error)
    {
        int failures;
        lock (_stateGate)
        {
            _consecutiveFailures++;
            failures = _consecutiveFailures;
            LastError = error;
            if (_consecutiveFailures >= 3 || CurrentState is null)
            {
                Status = ConnectionStatus.Offline;
            }
        }

        DiagnosticsLog.Write("poll", $"state read failed (#{failures}): {error}");

        RaiseSnapshot();
    }

    private async Task TryCaptureMacOnceAsync(DeviceState fresh, CancellationToken ct)
    {
        if (_macCapturedThisSession || _discoveryService is null)
            return;

        _macCapturedThisSession = true;
        var cfg = _configService.Current;
        if (!string.IsNullOrWhiteSpace(cfg.DeviceMac))
            return;

        var targetIp = string.IsNullOrWhiteSpace(fresh.Ip) ? cfg.DeviceHost : fresh.Ip;
        var mac = await _discoveryService.ResolveMacForHostAsync(targetIp, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(mac))
        {
            _configService.Update(c => c.DeviceMac = mac);
        }
    }

    private async Task MaybeAutoDiscoverAsync(AppConfig cfg, CancellationToken ct)
    {
        if (_discoveryService is null || !cfg.AutoDiscoverByMac || string.IsNullOrWhiteSpace(cfg.DeviceMac))
            return;

        if (_consecutiveFailures < 3)
            return;

        if ((DateTime.UtcNow - _lastAutoDiscoveryUtc).TotalSeconds < 30)
            return;

        _lastAutoDiscoveryUtc = DateTime.UtcNow;
        await TryRediscoverByMacAsync(ct).ConfigureAwait(false);
    }

    private void OnConfigChanged(object? sender, AppConfig updated)
    {
        var newUri = updated.BuildBaseUri();
        if (!string.Equals(newUri, _api.BaseUri, StringComparison.OrdinalIgnoreCase) ||
            updated.RequestTimeoutMs != _api.TimeoutMs)
        {
            _api.Configure(newUri, updated.RequestTimeoutMs);
            _consecutiveFailures = 0;
            _macCapturedThisSession = false;
            if (!string.IsNullOrWhiteSpace(newUri))
            {
                _ = Task.Run(() => RefreshNowAsync());
            }
        }
    }

    private void RaiseSnapshot()
    {
        SyncSnapshot snap;
        lock (_stateGate)
        {
            snap = new SyncSnapshot(Status, CurrentState, _api.BaseUri, LastError);
        }

        SnapshotChanged?.Invoke(this, snap);
    }

    public void Dispose()
    {
        _configService.ConfigChanged -= OnConfigChanged;
        _loopCts?.Cancel();
        _loopCts?.Dispose();
        lock (_stateGate)
        {
            foreach (var cts in _attCommitTimers.Values)
            {
                cts.Cancel();
                cts.Dispose();
            }
            _attCommitTimers.Clear();
        }
    }
}
