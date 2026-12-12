using SasSelector.Core.Models;

namespace SasSelector.Mobile.Models;

/// <summary>Rack logo artwork shown above the power status line (both PNGs already ship with the app).</summary>
public enum MobileLogoStyle
{
    Sas = 0,
    McIntosh = 1
}

public sealed class MobileConfig
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 80;
    public int TimeoutMs { get; set; } = 2500;
    public bool AutoTrackIpOnDisconnect { get; set; } = true;
    public string ManualSubnetCidr { get; set; } = string.Empty;

    public PortAliases Aliases { get; set; } = new();
    public List<SoundChainProfile> Profiles { get; set; } = [];

    // --- Rack deck (2026-12-12 overhaul) ---
    /// <summary>Logo artwork above the power line. The logo itself toggles the power.</summary>
    public MobileLogoStyle LogoStyle { get; set; } = MobileLogoStyle.Sas;

    /// <summary>Phone microphone drives the VU needles (sampled only while the deck is visible).</summary>
    public bool MicEnabled { get; set; } = true;

    /// <summary>VU sensitivity trim in dB (-36..+6, same scale as the desktop rack).</summary>
    public double MicTrimDb { get; set; } = -15;

    /// <summary>Three chain-favourite slots (profile ids assigned by long-press).</summary>
    public List<Guid?> FavoriteChainIds { get; set; } = [null, null, null];

    /// <summary>Last applied chain favourite, so the green lamp can stay lit.</summary>
    public Guid? LastAppliedProfileId { get; set; }

    public string BuildBaseUri()
    {
        var cleanHost = (Host ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cleanHost))
            return string.Empty;

        if (cleanHost.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            cleanHost.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return cleanHost.TrimEnd('/');
        }

        return Port == 80 ? $"http://{cleanHost}" : $"http://{cleanHost}:{Port}";
    }

    public void Normalize()
    {
        Host = (Host ?? string.Empty).Trim();
        Port = Math.Clamp(Port <= 0 ? 80 : Port, 1, 65535);
        TimeoutMs = Math.Clamp(TimeoutMs <= 0 ? 2500 : TimeoutMs, 500, 15000);
        ManualSubnetCidr = (ManualSubnetCidr ?? string.Empty).Trim();
        Aliases ??= new PortAliases();
        Aliases.Normalize();
        Profiles ??= [];

        if (!Enum.IsDefined(typeof(MobileLogoStyle), LogoStyle))
            LogoStyle = MobileLogoStyle.Sas;

        MicTrimDb = Math.Clamp(
            double.IsNaN(MicTrimDb) ? -15 : MicTrimDb,
            VuMeterScale.MinTrimDb,
            VuMeterScale.MaxTrimDb);

        FavoriteChainIds ??= [];
        while (FavoriteChainIds.Count < 3)
            FavoriteChainIds.Add(null);
        if (FavoriteChainIds.Count > 3)
            FavoriteChainIds.RemoveRange(3, FavoriteChainIds.Count - 3);

        if (LastAppliedProfileId is Guid last && Profiles.All(p => p.Id != last))
            LastAppliedProfileId = null;
    }
}
