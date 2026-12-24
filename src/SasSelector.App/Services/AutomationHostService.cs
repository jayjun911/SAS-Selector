using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using SasSelector.Core.Models;
using SasSelector.Core.Services;

namespace SasSelector.App.Services;

/// <summary>
/// Watches running app launches/exits (for Spotify/Qobuz etc.) and foreground window focus changes,
/// and runs the Auto Power polling tick cleanly in the background.
/// </summary>
public sealed class AutomationHostService : IDisposable
{
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;

    private delegate void WinEventDelegate(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    private readonly IConfigService _configService;
    private readonly DeviceSyncService _syncService;
    private readonly IWindowsAudioController _audioController;
    private readonly IMediaSessionService _mediaSession;
    private readonly SoundChainEngine _chainEngine;
    private readonly AutoPowerController _autoPowerController;
    private readonly INotificationService _notifications;
    private readonly DlnaCastService _dlnaCast;

    private readonly HashSet<string> _knownRunningProcesses = new(StringComparer.OrdinalIgnoreCase);
    private string? _lastForegroundExe;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private IntPtr _winEventHook;
    private WinEventDelegate? _winEventProc;

    public AutomationHostService(
        IConfigService configService,
        DeviceSyncService syncService,
        IWindowsAudioController audioController,
        IMediaSessionService mediaSession,
        SoundChainEngine chainEngine,
        AutoPowerController autoPowerController,
        INotificationService notifications,
        DlnaCastService dlnaCast)
    {
        _configService = configService;
        _syncService = syncService;
        _audioController = audioController;
        _mediaSession = mediaSession;
        _chainEngine = chainEngine;
        _autoPowerController = autoPowerController;
        _notifications = notifications;
        _dlnaCast = dlnaCast;

        _chainEngine.ExecutionNotification += (_, n) =>
            _notifications.Show(NotificationCategory.AutomationOrProfile, n.Title, n.Body, n.IsError);
    }

    public AutoPowerEvaluation LastAutoPowerEvaluation { get; private set; } =
        new(AutoPowerStatus.Disabled, AutoPowerCommand.None, 0, "자동 전원 비활성");

    public event EventHandler<AutoPowerEvaluation>? AutoPowerEvaluated;

    public void Start()
    {
        if (_loopTask is not null)
            return;

        SeedCurrentProcesses();

        Application.Current?.Dispatcher.Invoke(() =>
        {
            _winEventProc = OnWinEvent;
            _winEventHook = SetWinEventHook(
                EVENT_SYSTEM_FOREGROUND,
                EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero,
                _winEventProc,
                0,
                0,
                WINEVENT_OUTOFCONTEXT);
        });

        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => MonitorLoopAsync(_cts.Token));
    }

    private async Task MonitorLoopAsync(CancellationToken ct)
    {
        int processTickCounter = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await EvaluateAutoPowerTickAsync(ct).ConfigureAwait(false);

                processTickCounter++;
                if (processTickCounter >= 3) // Every ~1.5s scan launched/exited apps if rules exist
                {
                    processTickCounter = 0;
                    await PollProcessChangesAsync(ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
            }

            try
            {
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task EvaluateAutoPowerTickAsync(CancellationToken ct)
    {
        var cfg = _configService.Current;
        var mappedDeviceIds = cfg.Profiles
            .Where(p => !string.IsNullOrWhiteSpace(p.PlaybackDeviceId))
            .Select(p => p.PlaybackDeviceId!)
            .Concat(cfg.EventTriggers
                .Where(r => r.Enabled && r.TriggerKind == EventTriggerKind.WindowsPlaybackChanged && !string.IsNullOrWhiteSpace(r.TargetDeviceId))
                .Select(r => r.TargetDeviceId!))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        bool meterPlaying = cfg.AutoPower.IsEnabled &&
                            _audioController.IsAudioPlaying(cfg.AutoPower.AudioScope, cfg.AutoPower.PeakThreshold, mappedDeviceIds);

        // Exclusive-mode players (Roon, HQPlayer ...) bypass the Windows audio engine, so the peak meter
        // stays at zero; the GSMTC media session still reports Playing and keeps the power on.
        var media = cfg.AutoPower.IsEnabled && cfg.AutoPower.KeepAliveOnMediaSession
            ? _mediaSession.GetActivity()
            : MediaSessionActivity.Empty;

        // DLNA casting plays the radio on another device; the local endpoint is silent on purpose.
        // Treat it like an exclusive-mode player so Auto Power keeps the S.A.S on while casting.
        bool dlnaCasting = _dlnaCast.IsCasting;
        bool playing = cfg.AutoPower.IsEnabled &&
                       (AutoPowerController.IsAudioPlaying(meterPlaying, media, cfg.AutoPower) || dlnaCasting);

        var playbackSource = dlnaCasting
            ? AutoPowerPlaybackSource.MediaSession
            : (cfg.AutoPower.KeepAliveOnMediaSession && !meterPlaying && media.IsPlaying
                ? (media.IsRenderingLocally
                    ? AutoPowerPlaybackSource.MediaSessionLocal
                    : AutoPowerPlaybackSource.MediaSession)
                : AutoPowerPlaybackSource.PeakMeter);

        var excludedSources = cfg.GetExcludedSasSourceIndices();
        var eval = _autoPowerController.Evaluate(
            cfg.AutoPower,
            _syncService.CurrentState,
            _syncService.Status == ConnectionStatus.Online,
            playing,
            excludedSources,
            cfg.PortAliases,
            playbackSource,
            dlnaCasting ? "DLNA" : media.SourceLabel);

        LastAutoPowerEvaluation = eval;
        AutoPowerEvaluated?.Invoke(this, eval);

        if (eval.Command == AutoPowerCommand.TurnOn)
        {
            if (await _syncService.SetPowerAsync(true, ct).ConfigureAwait(false))
            {
                _notifications.Show(NotificationCategory.AutomationOrProfile, "자동 전원 켜기", "PC 사운드 재생이 감지되어 S.A.S 전원을 켰습니다.");
            }
        }
        else if (eval.Command == AutoPowerCommand.TurnOff)
        {
            if (await _syncService.SetPowerAsync(false, ct).ConfigureAwait(false))
            {
                _notifications.Show(NotificationCategory.AutomationOrProfile, "자동 전원 끄기", $"{cfg.AutoPower.SilenceTimeoutSeconds}초 동안 무음이 지속되어 전원을 껐습니다.");
            }
        }
    }

    private void SeedCurrentProcesses()
    {
        _knownRunningProcesses.Clear();
        foreach (var name in SnapshotProcessNames())
        {
            _knownRunningProcesses.Add(name);
        }
    }

    private async Task PollProcessChangesAsync(CancellationToken ct)
    {
        var rules = _configService.Current.EventTriggers;
        if (!rules.Any(r => r.Enabled && r.TriggerKind == EventTriggerKind.AppLaunched))
            return;

        var current = SnapshotProcessNames();
        var started = current.Where(p => !_knownRunningProcesses.Contains(p)).ToList();
        var exited = _knownRunningProcesses.Where(p => !current.Contains(p)).ToList();

        _knownRunningProcesses.Clear();
        foreach (var p in current) _knownRunningProcesses.Add(p);

        foreach (var proc in started)
        {
            await _chainEngine.HandleAppActivatedOrLaunchedAsync(EventTriggerKind.AppLaunched, proc + ".exe", ct).ConfigureAwait(false);
        }

        foreach (var proc in exited)
        {
            await _chainEngine.HandleAppDeactivatedOrExitedAsync(EventTriggerKind.AppLaunched, proc + ".exe", ct).ConfigureAwait(false);
        }
    }

    private static HashSet<string> SnapshotProcessNames()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    set.Add(p.ProcessName);
                }
                catch
                {
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
        catch
        {
        }
        return set;
    }

    private void OnWinEvent(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (hwnd == IntPtr.Zero)
            return;

        var rules = _configService.Current.EventTriggers;
        if (!rules.Any(r => r.Enabled && r.TriggerKind == EventTriggerKind.AppFocused))
            return;

        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0)
            return;

        string? exeName = null;
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            exeName = proc.ProcessName + ".exe";
        }
        catch
        {
            return;
        }

        var prevExe = _lastForegroundExe;
        if (string.Equals(prevExe, exeName, StringComparison.OrdinalIgnoreCase))
            return;

        _lastForegroundExe = exeName;

        _ = Task.Run(async () =>
        {
            if (!string.IsNullOrWhiteSpace(prevExe))
                await _chainEngine.HandleAppDeactivatedOrExitedAsync(EventTriggerKind.AppFocused, prevExe).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(exeName))
                await _chainEngine.HandleAppActivatedOrLaunchedAsync(EventTriggerKind.AppFocused, exeName).ConfigureAwait(false);
        });
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc,
        uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        if (_winEventHook != IntPtr.Zero)
        {
            UnhookWinEvent(_winEventHook);
            _winEventHook = IntPtr.Zero;
        }
    }
}
