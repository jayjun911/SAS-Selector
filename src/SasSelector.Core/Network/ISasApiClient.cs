using SasSelector.Core.Models;

namespace SasSelector.Core.Network;

public interface ISasApiClient
{
    string BaseUri { get; }
    int TimeoutMs { get; }

    void Configure(string baseUri, int timeoutMs);

    Task<DeviceState> GetStateAsync(CancellationToken ct = default);
    Task<DeviceState?> TryGetStateAsync(string baseUri, int timeoutMs, CancellationToken ct = default);

    Task TogglePowerAsync(CancellationToken ct = default);
    Task SetModeAsync(OperatingMode mode, CancellationToken ct = default);
    Task SetSourceAsync(int sourceIndex, CancellationToken ct = default);
    Task SetAmpAsync(int ampIndex, CancellationToken ct = default);
    Task SetSpeakerAsync(int speakerIndex, CancellationToken ct = default);
    Task SetDisplayAsync(DisplayMode display, CancellationToken ct = default);
    Task SetFftGainAsync(FftGainLevel gain, CancellationToken ct = default);
    Task SetVolumeOnAsync(bool volumeOn, CancellationToken ct = default);
    Task SetSpeakerGainHighAsync(bool high, CancellationToken ct = default);
    Task SetSubwooferOnAsync(bool on, CancellationToken ct = default);
    Task SetAttenuationAsync(int ampSlot, int rawValue, bool commit, CancellationToken ct = default);
    Task SetTestViewAsync(TestViewMode view, CancellationToken ct = default);
    Task SendAutoTuneAsync(int tuneCommand, CancellationToken ct = default);
}
