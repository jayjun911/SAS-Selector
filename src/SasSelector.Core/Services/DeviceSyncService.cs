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
    private readonly Dictionary<int, DateTime> _attLastSentUtc = new();
    private readonly Dictionary<int, CancellationTokenSource> _attCommitTimers = new();
    private readonly Dictionary<int, int> _attPendingValues = new();

    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private bool _isWindowVisible = true;
    private int _consecutiveFailures;
    private DateTime _lastAutoDiscoveryUtc = DateTime.MinValue;
    private bool _macCapturedThisSession;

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
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            HandlePollFailure(ex.Message);
            return null;
        }
    }

    public async Task TogglePowerAsync(CancellationToken ct = default)
    {
        var state = await EnsureFreshStateAsync(ct).ConfigureAwait(false);
        if (state is { IsHardwareMenuLocked: true })
            return;

        await _api.TogglePowerAsync(ct).ConfigureAwait(false);
        await DelayedPollAfterCommandAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Firmware 'power' command is toggle-only; reads current state first so explicit On/Off is idempotent.
    /// </summary>
    public async Task<bool> SetPowerAsync(bool targetOn, CancellationToken ct = default)
    {
        var state = await EnsureFreshStateAsync(ct).ConfigureAwait(false);
        if (state is null || state.IsHardwareMenuLocked)
            return false;

        if (state.IsPoweredOn == targetOn)
            return true;

        await _api.TogglePowerAsync(ct).ConfigureAwait(false);
        await DelayedPollAfterCommandAsync(ct).ConfigureAwait(false);
        return true;
    }

    public Task SetModeAsync(OperatingMode mode, CancellationToken ct = default) =>
        SendAndRefreshAsync(() => _api.SetModeAsync(mode, ct), ct);

    public Task SetSourceAsync(int sourceIndex, CancellationToken ct = default) =>
        SendAndRefreshAsync(() => _api.SetSourceAsync(sourceIndex, ct), ct);

    public Task SetAmpAsync(int ampIndex, CancellationToken ct = default) =>
        SendAndRefreshAsync(() => _api.SetAmpAsync(ampIndex, ct), ct);

    public Task SetSpeakerAsync(int speakerIndex, CancellationToken ct = default) =>
        SendAndRefreshAsync(() => _api.SetSpeakerAsync(speakerIndex, ct), ct);

    public Task SetDisplayAsync(DisplayMode display, CancellationToken ct = default) =>
        SendAndRefreshAsync(() => _api.SetDisplayAsync(display, ct), ct);

    public Task SetFftGainAsync(FftGainLevel gain, CancellationToken ct = default) =>
        SendAndRefreshAsync(() => _api.SetFftGainAsync(gain, ct), ct);

    public Task SetVolumeOnAsync(bool volumeOn, CancellationToken ct = default) =>
        SendAndRefreshAsync(() => _api.SetVolumeOnAsync(volumeOn, ct), ct);

    public Task SetSpeakerGainHighAsync(bool high, CancellationToken ct = default) =>
        SendAndRefreshAsync(() => _api.SetSpeakerGainHighAsync(high, ct), ct);

    public Task SetSubwooferOnAsync(bool on, CancellationToken ct = default) =>
        SendAndRefreshAsync(() => _api.SetSubwooferOnAsync(on, ct), ct);

    public Task SetTestViewAsync(TestViewMode view, CancellationToken ct = default) =>
        SendAndRefreshAsync(() => _api.SetTestViewAsync(view, ct), ct);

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

    private async Task<DeviceState?> EnsureFreshStateAsync(CancellationToken ct)
    {
        try
        {
            var fresh = await _api.GetStateAsync(ct).ConfigureAwait(false);
            ApplyFreshState(fresh);
            return fresh;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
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
        lock (_stateGate)
        {
            _consecutiveFailures++;
            LastError = error;
            if (_consecutiveFailures >= 3 || CurrentState is null)
            {
                Status = ConnectionStatus.Offline;
            }
        }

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
