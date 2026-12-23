using System.Text.Json.Serialization;

namespace SasSelector.Core.Models;

public enum EventTriggerKind
{
    AppLaunched,
    AppFocused,
    WindowsPlaybackChanged,
    SasHardwareSwitched
}

public enum EventActionKind
{
    ApplyProfile,
    SasPower,
    SasSource,
    SasAmp,
    SasSpeaker,
    SasSubwoofer,
    SwitchWindowsPlayback
}

public sealed class EventActionItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public EventActionKind Kind { get; set; } = EventActionKind.ApplyProfile;
    public Guid? ProfileId { get; set; }
    public int IntValue { get; set; } // Power: 0=Off, 1=On, 2=Toggle; Slot: 0..2; Sub: 0/1
    public string? DeviceId { get; set; }
    public string? DeviceName { get; set; }

    public EventActionItem Clone() => new()
    {
        Id = Id,
        Kind = Kind,
        ProfileId = ProfileId,
        IntValue = IntValue,
        DeviceId = DeviceId,
        DeviceName = DeviceName
    };

    public string FormatDescription(IReadOnlyList<SoundChainProfile> profiles, PortAliases aliases)
    {
        return Kind switch
        {
            EventActionKind.ApplyProfile => $"프로필 실행: {profiles.FirstOrDefault(p => p.Id == ProfileId)?.Name ?? "(삭제된 프로필)"}",
            EventActionKind.SasPower => IntValue switch
            {
                1 => "S.A.S 전원 켜기",
                0 => "S.A.S 전원 끄기",
                _ => "S.A.S 전원 토글"
            },
            EventActionKind.SasSource => $"S.A.S 입력: {PortAliasHelper.FormatDisplay(aliases, PortKind.Source, IntValue)}",
            EventActionKind.SasAmp => $"S.A.S 앰프: {PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, IntValue)}",
            EventActionKind.SasSpeaker => $"S.A.S 스피커: {PortAliasHelper.FormatDisplay(aliases, PortKind.Speaker, IntValue)}",
            EventActionKind.SasSubwoofer => IntValue != 0 ? "Subwoofer 켜기" : "Subwoofer 끄기",
            EventActionKind.SwitchWindowsPlayback => $"Windows 재생 장치: {DeviceName ?? DeviceId ?? "(미지정)"}",
            _ => Kind.ToString()
        };
    }
}

public sealed class EventTriggerRule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public EventTriggerKind TriggerKind { get; set; } = EventTriggerKind.AppLaunched;

    // App trigger fields
    public string? AppExecutable { get; set; }
    public bool RestoreOnAppExit { get; set; }

    // Windows Playback Device Changed fields
    public string? TargetDeviceId { get; set; }
    public string? TargetDeviceName { get; set; }

    // SAS Hardware Switched (Cascade) fields
    public PortKind? SasPortKind { get; set; }
    public int? SasPortIndex { get; set; }

    public List<EventActionItem> Actions { get; set; } = [];

    public EventTriggerRule Clone() => new()
    {
        Id = Id,
        Name = Name,
        Enabled = Enabled,
        TriggerKind = TriggerKind,
        AppExecutable = AppExecutable,
        RestoreOnAppExit = RestoreOnAppExit,
        TargetDeviceId = TargetDeviceId,
        TargetDeviceName = TargetDeviceName,
        SasPortKind = SasPortKind,
        SasPortIndex = SasPortIndex,
        Actions = Actions.Select(a => a.Clone()).ToList()
    };

    public string FormatConditionSummary(PortAliases aliases) => TriggerKind switch
    {
        EventTriggerKind.AppLaunched => $"앱 실행 시: {AppExecutable ?? "(미지정)"}" + (RestoreOnAppExit ? " (종료 시 복구)" : ""),
        EventTriggerKind.AppFocused => $"앱 포커스 시: {AppExecutable ?? "(미지정)"}" + (RestoreOnAppExit ? " (이탈 시 복구)" : ""),
        EventTriggerKind.WindowsPlaybackChanged => $"재생 장치 변경 시: {TargetDeviceName ?? TargetDeviceId ?? "(미지정)"}",
        EventTriggerKind.SasHardwareSwitched when SasPortKind is PortKind kind && SasPortIndex is int idx
            => $"S.A.S 전환 시: {PortAliasHelper.FormatDisplay(aliases, kind, idx)}",
        _ => TriggerKind.ToString()
    };
}

public enum AutoPowerAudioScope
{
    MappedPcDevicesOnly,
    DefaultPlaybackDevice,
    AllPlaybackDevices
}

public sealed class AutoPowerConfig
{
    /// <summary>Auto ON: turn the S.A.S power on when PC audio keeps playing (see PlaybackDebounceSeconds).</summary>
    public bool AutoOnEnabled { get; set; }

    /// <summary>Auto OFF: turn the S.A.S power off after SilenceTimeoutSeconds of silence.</summary>
    public bool AutoOffEnabled { get; set; }

    /// <summary>
    /// Legacy single ON/OFF switch (pre-split configs, JSON key "enabled"). Older config files only stored
    /// this flag; Normalize() folds it into both AutoOnEnabled and AutoOffEnabled and then clears it, so newly
    /// saved configs only contain the split flags.
    /// </summary>
    [JsonPropertyName("enabled")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyEnabled { get; set; }

    /// <summary>True when either the Auto ON or the Auto OFF half is enabled.</summary>
    [JsonIgnore]
    public bool IsEnabled => AutoOnEnabled || AutoOffEnabled;

    public int SilenceTimeoutSeconds { get; set; } = 180;

    /// <summary>
    /// Auto ON confirmation window: PC audio must keep playing for this many seconds before the power turns
    /// on. Guards against short false positives such as notification chimes. 0 = turn on immediately.
    /// </summary>
    public int PlaybackDebounceSeconds { get; set; } = 1;
    public float PeakThreshold { get; set; } = 0.0005f;
    public int ManualOffCooldownSeconds { get; set; } = 30;
    public AutoPowerAudioScope AudioScope { get; set; } = AutoPowerAudioScope.MappedPcDevicesOnly;

    /// <summary>
    /// Treat a playing PC media session (GSMTC — Roon, HQPlayer, browsers, ...) as "audio playing" even
    /// when the endpoint peak meter is silent. Exclusive-mode players bypass the Windows audio engine, so
    /// the peak meter and session list show nothing while the media session still reports Playing.
    /// </summary>
    public bool KeepAliveOnMediaSession { get; set; } = true;

    /// <summary>
    /// Source indices (0..2) connected to non-PC external gear (e.g. LP/CDP).
    /// When an excluded source is active on S.A.S, Auto Power leaves power alone.
    /// </summary>
    public bool[] ExcludedSasSources { get; set; } = [false, false, false];

    public AutoPowerConfig Clone()
    {
        var flags = new bool[PortAliases.SlotCount];
        for (int i = 0; i < PortAliases.SlotCount; i++)
        {
            flags[i] = ExcludedSasSources is not null && i < ExcludedSasSources.Length && ExcludedSasSources[i];
        }

        return new AutoPowerConfig
        {
            AutoOnEnabled = AutoOnEnabled,
            AutoOffEnabled = AutoOffEnabled,
            SilenceTimeoutSeconds = SilenceTimeoutSeconds,
            PlaybackDebounceSeconds = PlaybackDebounceSeconds,
            PeakThreshold = PeakThreshold,
            ManualOffCooldownSeconds = ManualOffCooldownSeconds,
            AudioScope = AudioScope,
            KeepAliveOnMediaSession = KeepAliveOnMediaSession,
            ExcludedSasSources = flags
        };
    }

    public void Normalize()
    {
        // Migrate the legacy single toggle: it controlled both Auto ON and Auto OFF.
        if (LegacyEnabled.HasValue)
        {
            AutoOnEnabled = LegacyEnabled.Value;
            AutoOffEnabled = LegacyEnabled.Value;
            LegacyEnabled = null;
        }

        SilenceTimeoutSeconds = Math.Clamp(SilenceTimeoutSeconds, 10, 7200);
        PlaybackDebounceSeconds = Math.Clamp(PlaybackDebounceSeconds, 0, 60);
        PeakThreshold = Math.Clamp(PeakThreshold, 0.00005f, 0.2f);
        ManualOffCooldownSeconds = Math.Clamp(ManualOffCooldownSeconds, 0, 600);
        if (ExcludedSasSources is null || ExcludedSasSources.Length != PortAliases.SlotCount)
        {
            var next = new bool[PortAliases.SlotCount];
            if (ExcludedSasSources is not null)
            {
                Array.Copy(ExcludedSasSources, next, Math.Min(ExcludedSasSources.Length, PortAliases.SlotCount));
            }
            ExcludedSasSources = next;
        }
    }
}
