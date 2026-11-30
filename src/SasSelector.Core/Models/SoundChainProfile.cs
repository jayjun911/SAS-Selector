namespace SasSelector.Core.Models;

/// <summary>
/// Full-stack Sound Chain Profile combining Windows Audio Endpoints + S.A.S Hardware Chain.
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
        SasSourceIndex = SasSourceIndex,
        SasAmpIndex = SasAmpIndex,
        SasSpeakerIndex = SasSpeakerIndex,
        SasSubwoofer = SasSubwoofer
    };

    public string FormatSasChainSummary(PortAliases aliases)
    {
        var parts = new List<string>(4);

        if (SasSourceIndex is int s) parts.Add(PortAliasHelper.FormatDisplay(aliases, PortKind.Source, s));
        if (SasAmpIndex is int a)
        {
            bool ampSubLock = SasSubwoofer == true && a > 1;
            parts.Add(PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, a, ampSubLock));
        }
        if (SasSpeakerIndex is int spk)
        {
            bool spkSubLock = SasSubwoofer == true && spk > 1;
            parts.Add(PortAliasHelper.FormatDisplay(aliases, PortKind.Speaker, spk, spkSubLock));
        }
        if (SasSubwoofer is bool sub) parts.Add(sub ? "Sub ON" : "Sub OFF");

        return parts.Count == 0 ? "S.A.S 변경 안 함" : string.Join(" · ", parts);
    }
}
