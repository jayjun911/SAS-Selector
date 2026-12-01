using SasSelector.Core.Models;

namespace SasSelector.Mobile.Models;

public sealed class MobileConfig
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 80;
    public int TimeoutMs { get; set; } = 2500;
    public bool AutoTrackIpOnDisconnect { get; set; } = true;
    public string ManualSubnetCidr { get; set; } = string.Empty;

    public PortAliases Aliases { get; set; } = new();
    public List<SoundChainProfile> Profiles { get; set; } = [];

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
    }
}
