using SasSelector.Core.Models;

namespace SasSelector.Core.Network;

public sealed record DiscoveryResult(string IpAddress, string MacAddress, DeviceState State);

public interface IMacDiscoveryService
{
    Task<string?> ResolveMacForHostAsync(string hostOrIp, CancellationToken ct = default);

    Task<DiscoveryResult?> DiscoverByMacAsync(
        string targetMac,
        int port = 80,
        string? manualSubnetCidr = null,
        int probeTimeoutMs = 1500,
        CancellationToken ct = default);

    /// <summary>
    /// Scans local /24 subnets for any reachable S.A.S Selector (/api/state) and captures its MAC via ARP.
    /// Useful during initial setup when the user does not yet know the device's IP or MAC.
    /// </summary>
    Task<DiscoveryResult?> DiscoverFirstDeviceAsync(
        int port = 80,
        string? manualSubnetCidr = null,
        int probeTimeoutMs = 900,
        CancellationToken ct = default);
}
