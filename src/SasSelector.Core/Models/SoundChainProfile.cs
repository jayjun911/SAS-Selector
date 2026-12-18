namespace SasSelector.Core.Models;

public enum EqualizerApoMode
{
    Unchanged = 0,
    Bypass = 1,
    IncludeFile = 2
}

/// <summary>
/// Full-stack Sound Chain Profile combining Windows Audio Endpoints + Equalizer APO Include + S.A.S Hardware Chain.
/// Triggers are intentionally separated into Global Shortcuts and Event Triggers.
/// </summary>
public sealed class SoundChainProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public bool NotifyWhenTriggered { get; set; } = true;

    // Windows Audio Targets (null or empty = Unchanged)
    public string? PlaybackDeviceId { get; set; }
    public string? PlaybackDeviceName { get; set; }

    public string? RecordingDeviceId { get; set; }
    public string? RecordingDeviceName { get; set; }

    public string? CommunicationPlaybackDeviceId { get; set; }
    public string? CommunicationPlaybackDeviceName { get; set; }

    public string? CommunicationRecordingDeviceId { get; set; }
    public string? CommunicationRecordingDeviceName { get; set; }

    // Windows Equalizer APO (Include mode)
    public EqualizerApoMode EqualizerApoMode { get; set; } = EqualizerApoMode.Unchanged;
    public string? EqualizerApoIncludePath { get; set; }

    // S.A.S Hardware Matrix Targets (null = Unchanged)
    public int? SasSourceIndex { get; set; }
    public int? SasAmpIndex { get; set; }
    public int? SasSpeakerIndex { get; set; }
    public bool? SasSubwoofer { get; set; }

    public SoundChainProfile Clone() => new()
    {
        Id = Id,
        Name = Name,
        NotifyWhenTriggered = NotifyWhenTriggered,
        PlaybackDeviceId = PlaybackDeviceId,
        PlaybackDeviceName = PlaybackDeviceName,
        RecordingDeviceId = RecordingDeviceId,
        RecordingDeviceName = RecordingDeviceName,
        CommunicationPlaybackDeviceId = CommunicationPlaybackDeviceId,
        CommunicationPlaybackDeviceName = CommunicationPlaybackDeviceName,
        CommunicationRecordingDeviceId = CommunicationRecordingDeviceId,
        CommunicationRecordingDeviceName = CommunicationRecordingDeviceName,
        EqualizerApoMode = EqualizerApoMode,
        EqualizerApoIncludePath = EqualizerApoIncludePath,
        SasSourceIndex = SasSourceIndex,
        SasAmpIndex = SasAmpIndex,
        SasSpeakerIndex = SasSpeakerIndex,
        SasSubwoofer = SasSubwoofer
    };

    public string? FormatApoSummary() => EqualizerApoMode switch
    {
        EqualizerApoMode.Bypass => "APO Bypass (끄기)",
        EqualizerApoMode.IncludeFile when !string.IsNullOrWhiteSpace(EqualizerApoIncludePath)
            => $"APO: {Path.GetFileName(EqualizerApoIncludePath)}",
        _ => null
    };

    /// <summary>
    /// True when the S.A.S hardware still matches every port this profile sets. Mirrors the applier
    /// exactly so a profile is never cleared for something it would not have changed:
    /// unset (null) fields, ports marked "미사용", bypass mode, the V333 subwoofer/SPK-C lock and a
    /// powered-off or menu-locked device are ignored.
    /// </summary>
    public bool MatchesHardwareState(DeviceState state, PortAliases aliases)
    {
        if (!state.AreControlsEnabled)
            return true;   // Off/locked: the chain cannot change, so there is nothing to disagree with.

        if (!state.IsBypassMode &&
            SasSourceIndex is int src &&
            PortAliasHelper.IsSlotUsed(aliases, PortKind.Source, src) &&
            state.SourceIndex != src)
        {
            return false;
        }

        if (SasAmpIndex is int amp &&
            PortAliasHelper.IsSlotUsed(aliases, PortKind.Amp, amp) &&
            state.AmpIndex != amp)
        {
            return false;
        }

        // While the V333 subwoofer mode is on, SPK C (index > 1) is permanently fed and the applier
        // skips it, so the current speaker index must not be judged in that state.
        bool speakerLocked = state.IsV333 && state.IsSubwooferOn && SasSpeakerIndex is int locked && locked > 1;
        if (!speakerLocked &&
            SasSpeakerIndex is int spk &&
            PortAliasHelper.IsSlotUsed(aliases, PortKind.Speaker, spk) &&
            state.SpeakerIndex != spk)
        {
            return false;
        }

        if (SasSubwoofer is bool sub && state.IsV333 && state.IsSubwooferOn != sub)
            return false;

        return true;
    }

    /// <summary>
    /// True when the Windows default endpoints match the ones this profile sets (null/blank fields
    /// mean "unchanged" and are ignored). An unreadable current endpoint (null) is treated as
    /// "cannot judge" instead of a mismatch, so a transient COM/device-enumeration failure can never
    /// turn the profile lamp off. Pure check so the engine and tests share one rule.
    /// </summary>
    public bool MatchesWindowsEndpoints(
        string? playbackDeviceId,
        string? recordingDeviceId,
        string? communicationPlaybackDeviceId,
        string? communicationRecordingDeviceId)
    {
        return MatchesDevice(PlaybackDeviceId, playbackDeviceId) &&
               MatchesDevice(RecordingDeviceId, recordingDeviceId) &&
               MatchesDevice(CommunicationPlaybackDeviceId, communicationPlaybackDeviceId) &&
               MatchesDevice(CommunicationRecordingDeviceId, communicationRecordingDeviceId);

        static bool MatchesDevice(string? expected, string? actual) =>
            string.IsNullOrWhiteSpace(expected) ||
            string.IsNullOrWhiteSpace(actual) ||
            string.Equals(expected.Trim(), actual.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public string FormatSasChainSummary(PortAliases aliases)
    {
        var parts = new List<string>(4);

        if (SasSourceIndex is int s) parts.Add(PortAliasHelper.FormatDisplay(aliases, PortKind.Source, s));
        if (SasAmpIndex is int a) parts.Add(PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, a));
        if (SasSpeakerIndex is int spk)
        {
            bool spkSubLock = SasSubwoofer == true && spk > 1;
            parts.Add(PortAliasHelper.FormatDisplay(aliases, PortKind.Speaker, spk, spkSubLock));
        }
        if (SasSubwoofer is bool sub) parts.Add(sub ? "Sub ON" : "Sub OFF");

        return parts.Count == 0 ? "S.A.S 변경 안 함" : string.Join(" · ", parts);
    }
}
