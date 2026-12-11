using SasSelector.Core.Models;

namespace SasSelector.Core.Services;

public enum AudioEndpointRole
{
    Console = 0,
    Multimedia = 1,
    Communications = 2
}

public sealed record AudioEndpointInfo(
    string Id,
    string FriendlyName,
    bool IsRender,
    bool IsDefaultMultimedia,
    bool IsDefaultCommunications)
{
    public override string ToString() => FriendlyName;
}

public interface IWindowsAudioController
{
    IReadOnlyList<AudioEndpointInfo> GetPlaybackEndpoints();
    IReadOnlyList<AudioEndpointInfo> GetRecordingEndpoints();

    string? GetDefaultDeviceId(bool isRender, AudioEndpointRole role);
    bool SetDefaultDevice(string deviceId, bool setMultimediaAndConsole, bool setCommunications);

    bool IsAudioPlaying(AutoPowerAudioScope scope, float peakThreshold, IReadOnlySet<string> mappedPlaybackDeviceIds);

    /// <summary>
    /// Reads the current peak level (0..1) of the default playback device, left/right channels.
    /// Used by the rack VU meters (PC playback level, not the device FFT).
    /// </summary>
    bool TryGetPlaybackPeakLevels(out float left, out float right);

    event EventHandler<string>? DefaultPlaybackDeviceChanged;
    event EventHandler? EndpointsChanged;
}
