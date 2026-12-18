using SasSelector.Core.Diagnostics;
using SasSelector.Core.Models;

namespace SasSelector.Core.Services;

public sealed record RestorableStateSnapshot(
    string? PlaybackDeviceId,
    string? RecordingDeviceId,
    string? CommPlaybackDeviceId,
    string? CommRecordingDeviceId,
    bool? WasPoweredOn,
    int? SourceIndex,
    int? AmpIndex,
    int? SpeakerIndex,
    bool? SubwooferOn,
    string? PreviousApoConfigText = null);

public sealed class SoundChainEngine : IDisposable
{
    private readonly IConfigService _configService;
    private readonly DeviceSyncService _syncService;
    private readonly IWindowsAudioController _audioController;
    private readonly IEqualizerApoController? _apoController;
    private readonly SemaphoreSlim _executionGate = new(1, 1);
    private readonly Dictionary<Guid, RestorableStateSnapshot> _appExitSnapshots = new();

    private DeviceState? _lastObservedState;
    private int _activeExecutionDepth;
    private DateTime _suppressCascadeUntilUtc = DateTime.MinValue;
    private string? _lastSuppressedDeviceId;

    /// <summary>Snapshots that must disagree with the active profile before it is cleared.</summary>
    private const int ProfileDriftConfirmSamples = 2;

    private int _profileDriftSamples;

    public SoundChainEngine(
        IConfigService configService,
        DeviceSyncService syncService,
        IWindowsAudioController audioController,
        IEqualizerApoController? apoController = null)
    {
        _configService = configService;
        _syncService = syncService;
        _audioController = audioController;
        _apoController = apoController;

        _lastObservedState = _syncService.CurrentState;
        _syncService.SnapshotChanged += OnDeviceSnapshotChanged;
        _audioController.DefaultPlaybackDeviceChanged += OnWindowsDefaultPlaybackChanged;
    }

    public Guid? ActiveProfileId { get; private set; }

    public event EventHandler<Guid?>? ActiveProfileChanged;
    public event EventHandler<(string Title, string Body, bool IsError)>? ExecutionNotification;

    public async Task<bool> ApplyProfileByIdAsync(Guid profileId, bool isExplicitUserOrShortcut = true, CancellationToken ct = default)
    {
        var cfg = _configService.Current;
        var profile = cfg.Profiles.FirstOrDefault(p => p.Id == profileId);
        if (profile is null)
            return false;

        return await ApplyProfileAsync(profile, cfg.PortAliases, isExplicitUserOrShortcut, ct).ConfigureAwait(false);
    }

    public async Task<bool> ApplyProfileAsync(
        SoundChainProfile profile,
        PortAliases? aliases = null,
        bool allowNotification = true,
        CancellationToken ct = default)
    {
        await _executionGate.WaitAsync(ct).ConfigureAwait(false);
        EnterCascadeSuppression();
        try
        {
            var cfg = _configService.Current;
            var effectiveAliases = aliases ?? cfg.PortAliases;

            ApplyProfileAudioEndpoints(profile);
            ApplyProfileEqualizerApo(profile, cfg);
            await ApplyProfileHardwareAsync(profile, effectiveAliases, ct).ConfigureAwait(false);

            ActiveProfileId = profile.Id;
            _profileDriftSamples = 0;
            ActiveProfileChanged?.Invoke(this, ActiveProfileId);

            if (allowNotification && profile.NotifyWhenTriggered)
            {
                var summary = BuildProfileSummary(profile, effectiveAliases);
                ExecutionNotification?.Invoke(this, ($"프로필 전환: {profile.Name}", summary, false));
            }

            return true;
        }
        finally
        {
            ExitCascadeSuppression();
            _executionGate.Release();
        }
    }

    public async Task ExecuteRuleActionsAsync(EventTriggerRule rule, CancellationToken ct = default)
    {
        if (!rule.Enabled || rule.Actions.Count == 0)
            return;

        await _executionGate.WaitAsync(ct).ConfigureAwait(false);
        EnterCascadeSuppression();
        try
        {
            var cfg = _configService.Current;

            if (rule.RestoreOnAppExit &&
                rule.TriggerKind is EventTriggerKind.AppLaunched or EventTriggerKind.AppFocused &&
                !_appExitSnapshots.ContainsKey(rule.Id))
            {
                _appExitSnapshots[rule.Id] = CaptureSnapshot();
            }

            foreach (var action in rule.Actions)
            {
                await ExecuteSingleActionAsync(action, cfg, ct).ConfigureAwait(false);
            }

            var desc = string.IsNullOrWhiteSpace(rule.Name)
                ? rule.FormatConditionSummary(cfg.PortAliases)
                : rule.Name;
            ExecutionNotification?.Invoke(this, ($"이벤트 트리거: {desc}", $"{rule.Actions.Count}개 동작 실행 완료", false));
        }
        finally
        {
            ExitCascadeSuppression();
            _executionGate.Release();
        }
    }

    public async Task HandleAppActivatedOrLaunchedAsync(EventTriggerKind kind, string executableOrPath, CancellationToken ct = default)
    {
        var cfg = _configService.Current;
        var matching = cfg.EventTriggers
            .Where(r => r.Enabled && r.TriggerKind == kind && MatchesExecutable(r.AppExecutable, executableOrPath))
            .ToList();

        foreach (var rule in matching)
        {
            await ExecuteRuleActionsAsync(rule, ct).ConfigureAwait(false);
        }
    }

    public async Task HandleAppDeactivatedOrExitedAsync(EventTriggerKind kind, string executableOrPath, CancellationToken ct = default)
    {
        var cfg = _configService.Current;
        var matching = cfg.EventTriggers
            .Where(r => r.Enabled && r.TriggerKind == kind && r.RestoreOnAppExit && MatchesExecutable(r.AppExecutable, executableOrPath))
            .ToList();

        foreach (var rule in matching)
        {
            if (!_appExitSnapshots.Remove(rule.Id, out var snap))
                continue;

            await _executionGate.WaitAsync(ct).ConfigureAwait(false);
            EnterCascadeSuppression();
            try
            {
                await RestoreSnapshotAsync(snap, ct).ConfigureAwait(false);
                ExecutionNotification?.Invoke(this, ($"상태 복구: {rule.AppExecutable}", "앱 종료/이탈로 이전 오디오 상태로 복구했습니다.", false));
            }
            finally
            {
                ExitCascadeSuppression();
                _executionGate.Release();
            }
        }
    }

    private void ApplyProfileAudioEndpoints(SoundChainProfile profile)
    {
        // Note: setting Multimedia also updates Console so standard desktop + Windows audio align cleanly.
        if (!string.IsNullOrWhiteSpace(profile.PlaybackDeviceId))
        {
            _lastSuppressedDeviceId = profile.PlaybackDeviceId;
            _audioController.SetDefaultDevice(profile.PlaybackDeviceId, setMultimediaAndConsole: true, setCommunications: false);
        }

        if (!string.IsNullOrWhiteSpace(profile.RecordingDeviceId))
        {
            _audioController.SetDefaultDevice(profile.RecordingDeviceId, setMultimediaAndConsole: true, setCommunications: false);
        }

        if (!string.IsNullOrWhiteSpace(profile.CommunicationPlaybackDeviceId))
        {
            _audioController.SetDefaultDevice(profile.CommunicationPlaybackDeviceId, setMultimediaAndConsole: false, setCommunications: true);
        }

        if (!string.IsNullOrWhiteSpace(profile.CommunicationRecordingDeviceId))
        {
            _audioController.SetDefaultDevice(profile.CommunicationRecordingDeviceId, setMultimediaAndConsole: false, setCommunications: true);
        }
    }

    private async Task ApplyProfileHardwareAsync(SoundChainProfile profile, PortAliases aliases, CancellationToken ct)
    {
        bool hasAnySasChange = profile.SasSourceIndex.HasValue ||
                               profile.SasAmpIndex.HasValue ||
                               profile.SasSpeakerIndex.HasValue ||
                               profile.SasSubwoofer.HasValue;

        if (!hasAnySasChange)
            return;

        if (_syncService.Status == ConnectionStatus.Offline)
            return;

        var state = _syncService.CurrentState;
        if (state is null || !state.AreControlsEnabled)
            return;

        if (profile.SasSourceIndex is int src &&
            src >= 0 && src < state.ChannelCount &&
            PortAliasHelper.IsSlotUsed(aliases, PortKind.Source, src) &&
            !state.IsBypassMode && state.SourceIndex != src)
        {
            await _syncService.SetSourceAsync(src, ct).ConfigureAwait(false);
        }

        await ApplyAmpSpeakerAndSubSafelyAsync(
            state,
            aliases,
            profile.SasAmpIndex,
            profile.SasSpeakerIndex,
            profile.SasSubwoofer,
            ct).ConfigureAwait(false);
    }

    private async Task ApplyAmpSpeakerAndSubSafelyAsync(
        DeviceState state,
        PortAliases aliases,
        int? targetAmp,
        int? targetSpeaker,
        bool? targetSub,
        CancellationToken ct)
    {
        // Order matters: while Subwoofer is ON on V333 only SPK C (index 2) is dedicated to SUB.
        // AMP 3 stays a normal selectable channel and must still be applied.
        if (targetSub == false && state.IsV333 && state.IsSubwooferOn)
        {
            await _syncService.SetSubwooferOnAsync(false, ct).ConfigureAwait(false);
            state = state with { IsSubwooferOn = false };
        }

        bool effectiveSub = targetSub ?? state.IsSubwooferOn;

        if (targetAmp is int amp && amp >= 0 && amp < state.ChannelCount)
        {
            // Ports marked "미사용" are disabled and must never be applied.
            if (PortAliasHelper.IsSlotUsed(aliases, PortKind.Amp, amp) && state.AmpIndex != amp)
            {
                await _syncService.SetAmpAsync(amp, ct).ConfigureAwait(false);
            }
        }

        if (targetSpeaker is int spk && spk >= 0 && spk < state.ChannelCount)
        {
            if (PortAliasHelper.IsSlotUsed(aliases, PortKind.Speaker, spk) &&
                !(state.IsV333 && effectiveSub && spk > 1) &&
                state.SpeakerIndex != spk)
            {
                await _syncService.SetSpeakerAsync(spk, ct).ConfigureAwait(false);
            }
        }

        if (targetSub == true && state.IsV333 && !state.IsSubwooferOn)
        {
            await _syncService.SetSubwooferOnAsync(true, ct).ConfigureAwait(false);
        }
    }

    private async Task ExecuteSingleActionAsync(EventActionItem action, AppConfig cfg, CancellationToken ct)
    {
        switch (action.Kind)
        {
            case EventActionKind.ApplyProfile when action.ProfileId is Guid pid:
                var profile = cfg.Profiles.FirstOrDefault(p => p.Id == pid);
                if (profile is not null)
                {
                    ApplyProfileAudioEndpoints(profile);
                    ApplyProfileEqualizerApo(profile, cfg);
                    await ApplyProfileHardwareAsync(profile, cfg.PortAliases, ct).ConfigureAwait(false);
                    ActiveProfileId = profile.Id;
                    _profileDriftSamples = 0;
                    ActiveProfileChanged?.Invoke(this, ActiveProfileId);
                }
                break;

            case EventActionKind.SasPower:
                if (action.IntValue == 1) await _syncService.SetPowerAsync(true, ct).ConfigureAwait(false);
                else if (action.IntValue == 0) await _syncService.SetPowerAsync(false, ct).ConfigureAwait(false);
                else await _syncService.TogglePowerAsync(ct).ConfigureAwait(false);
                break;

            case EventActionKind.SasSource:
                if (PortAliasHelper.IsSlotUsed(cfg.PortAliases, PortKind.Source, action.IntValue))
                    await _syncService.SetSourceAsync(action.IntValue, ct).ConfigureAwait(false);
                break;

            case EventActionKind.SasAmp:
                if (PortAliasHelper.IsSlotUsed(cfg.PortAliases, PortKind.Amp, action.IntValue))
                    await _syncService.SetAmpAsync(action.IntValue, ct).ConfigureAwait(false);
                break;

            case EventActionKind.SasSpeaker:
                if (PortAliasHelper.IsSlotUsed(cfg.PortAliases, PortKind.Speaker, action.IntValue) &&
                    !(_syncService.CurrentState is { IsV333: true, IsSubwooferOn: true } && action.IntValue > 1))
                {
                    await _syncService.SetSpeakerAsync(action.IntValue, ct).ConfigureAwait(false);
                }
                break;

            case EventActionKind.SasSubwoofer:
                await _syncService.SetSubwooferOnAsync(action.IntValue != 0, ct).ConfigureAwait(false);
                break;

            case EventActionKind.SwitchWindowsPlayback when !string.IsNullOrWhiteSpace(action.DeviceId):
                _lastSuppressedDeviceId = action.DeviceId;
                _audioController.SetDefaultDevice(action.DeviceId, setMultimediaAndConsole: true, setCommunications: false);
                break;
        }
    }

    private void ApplyProfileEqualizerApo(SoundChainProfile profile, AppConfig cfg)
    {
        if (_apoController is null || profile.EqualizerApoMode == EqualizerApoMode.Unchanged)
            return;

        var res = _apoController.ApplyProfileSetting(
            profile.EqualizerApoMode,
            profile.EqualizerApoIncludePath,
            cfg.EqualizerApoConfigPath);

        if (!res.Success)
        {
            if (!string.IsNullOrWhiteSpace(res.ErrorMessage))
                ExecutionNotification?.Invoke(this, ("Equalizer APO 적용 오류", res.ErrorMessage, true));
            return;
        }

        if (!string.IsNullOrWhiteSpace(res.WarningMessage))
            ExecutionNotification?.Invoke(this, ($"Equalizer APO 적용됨 · {profile.Name}", res.WarningMessage, false));
    }

    private RestorableStateSnapshot CaptureSnapshot()
    {
        var sas = _syncService.CurrentState;
        var prevApo = _apoController?.ReadCurrentConfigText(_configService.Current.EqualizerApoConfigPath);
        return new RestorableStateSnapshot(
            _audioController.GetDefaultDeviceId(true, AudioEndpointRole.Multimedia),
            _audioController.GetDefaultDeviceId(false, AudioEndpointRole.Multimedia),
            _audioController.GetDefaultDeviceId(true, AudioEndpointRole.Communications),
            _audioController.GetDefaultDeviceId(false, AudioEndpointRole.Communications),
            sas?.IsPoweredOn,
            sas?.SourceIndex,
            sas?.AmpIndex,
            sas?.SpeakerIndex,
            sas?.IsSubwooferOn,
            prevApo);
    }

    private async Task RestoreSnapshotAsync(RestorableStateSnapshot snap, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(snap.PlaybackDeviceId))
        {
            _lastSuppressedDeviceId = snap.PlaybackDeviceId;
            _audioController.SetDefaultDevice(snap.PlaybackDeviceId, setMultimediaAndConsole: true, setCommunications: false);
        }
        if (!string.IsNullOrWhiteSpace(snap.RecordingDeviceId))
            _audioController.SetDefaultDevice(snap.RecordingDeviceId, setMultimediaAndConsole: true, setCommunications: false);
        if (!string.IsNullOrWhiteSpace(snap.CommPlaybackDeviceId))
            _audioController.SetDefaultDevice(snap.CommPlaybackDeviceId, setMultimediaAndConsole: false, setCommunications: true);
        if (!string.IsNullOrWhiteSpace(snap.CommRecordingDeviceId))
            _audioController.SetDefaultDevice(snap.CommRecordingDeviceId, setMultimediaAndConsole: false, setCommunications: true);

        if (snap.PreviousApoConfigText is not null && _apoController is not null)
        {
            _apoController.RestoreConfigText(snap.PreviousApoConfigText, _configService.Current.EqualizerApoConfigPath);
        }

        if (_syncService.Status == ConnectionStatus.Online && _syncService.CurrentState is not null)
        {
            if (snap.WasPoweredOn == false)
            {
                await _syncService.SetPowerAsync(false, ct).ConfigureAwait(false);
                return;
            }
            if (snap.WasPoweredOn == true)
            {
                await _syncService.SetPowerAsync(true, ct).ConfigureAwait(false);
            }
            if (snap.SourceIndex is int s) await _syncService.SetSourceAsync(s, ct).ConfigureAwait(false);
            await ApplyAmpSpeakerAndSubSafelyAsync(
                _syncService.CurrentState,
                _configService.Current.PortAliases,
                snap.AmpIndex,
                snap.SpeakerIndex,
                snap.SubwooferOn,
                ct).ConfigureAwait(false);
        }
    }

    private void OnWindowsDefaultPlaybackChanged(object? sender, string deviceId)
    {
        if (IsCascadeSuppressed())
        {
            if (string.Equals(_lastSuppressedDeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                return;
        }

        var rules = _configService.Current.EventTriggers
            .Where(r => r.Enabled &&
                        r.TriggerKind == EventTriggerKind.WindowsPlaybackChanged &&
                        string.Equals(r.TargetDeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (rules.Count == 0)
            return;

        _ = Task.Run(async () =>
        {
            foreach (var rule in rules)
            {
                await ExecuteRuleActionsAsync(rule).ConfigureAwait(false);
            }
        });
    }

    /// <summary>
    /// Clears the active profile when the hardware chain or the Windows endpoints no longer match it.
    /// Lamp clicks in the rack, trigger rules, the front panel, another client and a Windows device
    /// switch all land here, so the MORE drawer turns every profile lamp off instead of claiming a
    /// selection that is no longer applied. Two consecutive mismatches are required so an in-flight
    /// snapshot right after applying a profile (or a transient device re-enumeration) cannot clear it
    /// by accident.
    /// </summary>
    private void EvaluateActiveProfileDrift(ConnectionStatus status, DeviceState? state)
    {
        if (ActiveProfileId is not Guid activeId)
        {
            _profileDriftSamples = 0;
            return;
        }

        // A profile is being applied right now - the chain is mid-transition.
        if (Volatile.Read(ref _activeExecutionDepth) > 0)
            return;

        var cfg = _configService.Current;
        var profile = cfg.Profiles.FirstOrDefault(p => p.Id == activeId);

        bool matches = profile is not null &&
                       profile.MatchesWindowsEndpoints(
                           _audioController.GetDefaultDeviceId(true, AudioEndpointRole.Multimedia),
                           _audioController.GetDefaultDeviceId(false, AudioEndpointRole.Multimedia),
                           _audioController.GetDefaultDeviceId(true, AudioEndpointRole.Communications),
                           _audioController.GetDefaultDeviceId(false, AudioEndpointRole.Communications)) &&
                       (status != ConnectionStatus.Online ||
                        state is null ||
                        profile.MatchesHardwareState(state, cfg.PortAliases));

        if (matches)
        {
            _profileDriftSamples = 0;
            return;
        }

        if (++_profileDriftSamples < ProfileDriftConfirmSamples)
            return;

        _profileDriftSamples = 0;
        DiagnosticsLog.Write("chain", $"profile '{profile?.Name ?? activeId.ToString()}' drifted -> no active profile");
        ActiveProfileId = null;
        ActiveProfileChanged?.Invoke(this, null);
    }

    private void OnDeviceSnapshotChanged(object? sender, SyncSnapshot snapshot)
    {
        var next = snapshot.State;
        var prev = _lastObservedState;
        _lastObservedState = next;

        EvaluateActiveProfileDrift(snapshot.Status, next);

        if (snapshot.Status != ConnectionStatus.Online || next is null || prev is null || !next.IsPoweredOn)
            return;

        if (IsCascadeSuppressed())
            return;

        var rules = _configService.Current.EventTriggers
            .Where(r => r.Enabled && r.TriggerKind == EventTriggerKind.SasHardwareSwitched)
            .ToList();

        if (rules.Count == 0)
            return;

        var triggered = new List<EventTriggerRule>();
        foreach (var rule in rules)
        {
            bool matched = rule.SasPortKind switch
            {
                PortKind.Source => prev.SourceIndex != next.SourceIndex && next.SourceIndex == rule.SasPortIndex,
                PortKind.Amp => prev.AmpIndex != next.AmpIndex && next.AmpIndex == rule.SasPortIndex,
                PortKind.Speaker => prev.SpeakerIndex != next.SpeakerIndex && next.SpeakerIndex == rule.SasPortIndex,
                _ => false
            };

            if (matched)
                triggered.Add(rule);
        }

        if (triggered.Count == 0)
            return;

        _ = Task.Run(async () =>
        {
            foreach (var rule in triggered)
            {
                await ExecuteRuleActionsAsync(rule).ConfigureAwait(false);
            }
        });
    }

    private void EnterCascadeSuppression()
    {
        Interlocked.Increment(ref _activeExecutionDepth);
        _suppressCascadeUntilUtc = DateTime.UtcNow.AddMilliseconds(2200);
    }

    private void ExitCascadeSuppression()
    {
        _suppressCascadeUntilUtc = DateTime.UtcNow.AddMilliseconds(1200);
        Interlocked.Decrement(ref _activeExecutionDepth);
    }

    private bool IsCascadeSuppressed() =>
        Volatile.Read(ref _activeExecutionDepth) > 0 || DateTime.UtcNow < _suppressCascadeUntilUtc;

    public static bool MatchesExecutable(string? ruleApp, string? actualExeOrPath)
    {
        if (string.IsNullOrWhiteSpace(ruleApp) || string.IsNullOrWhiteSpace(actualExeOrPath))
            return false;

        var ruleClean = ruleApp.Trim().Trim('"').Trim();
        var actualClean = actualExeOrPath.Trim().Trim('"').Trim();

        if (string.IsNullOrEmpty(ruleClean) || string.IsNullOrEmpty(actualClean))
            return false;

        if (string.Equals(ruleClean, actualClean, StringComparison.OrdinalIgnoreCase))
            return true;

        var ruleFile = Path.GetFileName(ruleClean);
        var actualFile = Path.GetFileName(actualClean);
        if (string.Equals(ruleFile, actualFile, StringComparison.OrdinalIgnoreCase))
            return true;

        var ruleNoExt = Path.GetFileNameWithoutExtension(ruleFile);
        var actualNoExt = Path.GetFileNameWithoutExtension(actualFile);
        return string.Equals(ruleNoExt, actualNoExt, StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildProfileSummary(SoundChainProfile profile, PortAliases aliases)
    {
        var lines = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(profile.PlaybackDeviceName))
            lines.Add($"재생: {profile.PlaybackDeviceName}");
        var apo = profile.FormatApoSummary();
        if (!string.IsNullOrWhiteSpace(apo))
            lines.Add(apo);
        var sas = profile.FormatSasChainSummary(aliases);
        if (sas != "S.A.S 변경 안 함")
            lines.Add($"S.A.S: {sas}");

        return lines.Count == 0 ? "프로필이 적용되었습니다." : string.Join("\n", lines);
    }

    public void Dispose()
    {
        _syncService.SnapshotChanged -= OnDeviceSnapshotChanged;
        _audioController.DefaultPlaybackDeviceChanged -= OnWindowsDefaultPlaybackChanged;
        _executionGate.Dispose();
    }
}
