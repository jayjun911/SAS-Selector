using SasSelector.Core.Models;
using SasSelector.Core.Network;

namespace SasSelector.Mobile.Services;

public sealed class MobileChainService
{
    public async Task ApplyProfileAsync(
        ISasApiClient apiClient,
        DeviceState? currentState,
        SoundChainProfile profile,
        CancellationToken ct = default)
    {
        bool hasSasChanges =
            profile.SasSourceIndex.HasValue ||
            profile.SasAmpIndex.HasValue ||
            profile.SasSpeakerIndex.HasValue ||
            profile.SasSubwoofer.HasValue;

        if (!hasSasChanges)
            return;

        if (currentState is { IsPoweredOn: false })
        {
            await apiClient.TogglePowerAsync(ct).ConfigureAwait(false);
            await Task.Delay(120, ct).ConfigureAwait(false);
        }

        if (profile.SasSubwoofer is bool sub)
        {
            await apiClient.SetSubwooferOnAsync(sub, ct).ConfigureAwait(false);
        }

        bool isSubLocked = profile.SasSubwoofer ?? (currentState is { IsV333: true, IsSubwooferOn: true });

        if (profile.SasSourceIndex is int src)
        {
            await apiClient.SetSourceAsync(src, ct).ConfigureAwait(false);
        }

        // Subwoofer mode locks SPK C only, so AMP 3 is still applied.
        if (profile.SasAmpIndex is int amp)
        {
            await apiClient.SetAmpAsync(amp, ct).ConfigureAwait(false);
        }

        if (profile.SasSpeakerIndex is int spk && !(isSubLocked && spk > 1))
        {
            await apiClient.SetSpeakerAsync(spk, ct).ConfigureAwait(false);
        }
    }
}
