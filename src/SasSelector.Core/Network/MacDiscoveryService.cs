using System.Net;
using System.Net.Sockets;

namespace SasSelector.Core.Network;

public sealed class MacDiscoveryService : IMacDiscoveryService
{
    private readonly ISasApiClient _apiClient;
    private readonly IArpProbe _arpProbe;

    public MacDiscoveryService(ISasApiClient apiClient, IArpProbe? arpProbe = null)
    {
        _apiClient = apiClient;
        _arpProbe = arpProbe ?? new WindowsArpProbe();
    }

    public async Task<string?> ResolveMacForHostAsync(string hostOrIp, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(hostOrIp))
            return null;

        var cleanHost = hostOrIp.Trim();
        if (Uri.TryCreate(cleanHost, UriKind.Absolute, out var uri))
        {
            cleanHost = uri.Host;
        }

        IPAddress? targetIp = null;
        if (!IPAddress.TryParse(cleanHost, out targetIp))
        {
            try
            {
                var addrs = await Dns.GetHostAddressesAsync(cleanHost, ct).ConfigureAwait(false);
                targetIp = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            }
            catch
            {
                return null;
            }
        }

        if (targetIp is null || targetIp.AddressFamily != AddressFamily.InterNetwork)
            return null;

        var mac = await _arpProbe.ResolveMacAsync(targetIp, ct).ConfigureAwait(false);
        var normalized = MacAddressHelper.Normalize(mac);
        return string.IsNullOrEmpty(normalized) ? null : normalized;
    }

    public async Task<DiscoveryResult?> DiscoverByMacAsync(
        string targetMac,
        int port = 80,
        string? manualSubnetCidr = null,
        int probeTimeoutMs = 1500,
        CancellationToken ct = default)
    {
        var normalizedTarget = MacAddressHelper.Normalize(targetMac);
        if (string.IsNullOrEmpty(normalizedTarget))
            return null;

        // 1. Instant check against existing OS ARP table
        var cache = _arpProbe.ReadArpCache();
        foreach (var (ip, mac) in cache)
        {
            if (!MacAddressHelper.AreEqual(mac, normalizedTarget))
                continue;

            var verified = await VerifySasEndpointAsync(ip, port, normalizedTarget, probeTimeoutMs, ct)
                .ConfigureAwait(false);
            if (verified is not null)
                return verified;
        }

        // 2. Build candidate /24 prefixes (manual CIDR first if specified, then local adapters)
        var prefixes = BuildSlash24Prefixes(manualSubnetCidr);
        if (prefixes.Count == 0)
            return null;

        using var sweepCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var gate = new SemaphoreSlim(48, 48);
        DiscoveryResult? found = null;

        foreach (var prefix in prefixes)
        {
            if (sweepCts.IsCancellationRequested || found is not null)
                break;

            var tasks = new List<Task>(254);
            for (int host = 1; host <= 254; host++)
            {
                var candidateIp = IPAddress.Parse($"{prefix}.{host}");
                tasks.Add(Task.Run(async () =>
                {
                    await gate.WaitAsync(sweepCts.Token).ConfigureAwait(false);
                    try
                    {
                        if (found is not null || sweepCts.IsCancellationRequested)
                            return;

                        var resolvedMac = await _arpProbe.ResolveMacAsync(candidateIp, sweepCts.Token)
                            .ConfigureAwait(false);
                        if (!MacAddressHelper.AreEqual(resolvedMac, normalizedTarget))
                            return;

                        var verified = await VerifySasEndpointAsync(
                            candidateIp, port, normalizedTarget, probeTimeoutMs, sweepCts.Token)
                            .ConfigureAwait(false);
                        if (verified is not null)
                        {
                            Interlocked.CompareExchange(ref found, verified, null);
                            await sweepCts.CancelAsync().ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    finally
                    {
                        gate.Release();
                    }
                }, sweepCts.Token));
            }

            try
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (found is not null)
            {
                break;
            }
        }

        return found;
    }

    public async Task<DiscoveryResult?> DiscoverFirstDeviceAsync(
        int port = 80,
        string? manualSubnetCidr = null,
        int probeTimeoutMs = 900,
        CancellationToken ct = default)
    {
        // 1. Probe valid unicast hosts already in ARP cache first
        var cache = _arpProbe.ReadArpCache();
        foreach (var (ip, mac) in cache)
        {
            if (IsMulticastOrBroadcast(ip))
                continue;

            var normalized = MacAddressHelper.Normalize(mac);
            if (string.IsNullOrEmpty(normalized))
                continue;

            var verified = await VerifySasEndpointAsync(ip, port, normalized, probeTimeoutMs, ct)
                .ConfigureAwait(false);
            if (verified is not null)
                return verified;
        }

        // 2. Sweep local /24 subnets: resolve ARP first, then verify HTTP /api/state on active hosts
        var prefixes = BuildSlash24Prefixes(manualSubnetCidr);
        if (prefixes.Count == 0)
            return null;

        using var sweepCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var gate = new SemaphoreSlim(48, 48);
        DiscoveryResult? found = null;

        foreach (var prefix in prefixes)
        {
            if (sweepCts.IsCancellationRequested || found is not null)
                break;

            var tasks = new List<Task>(254);
            for (int host = 1; host <= 254; host++)
            {
                var candidateIp = IPAddress.Parse($"{prefix}.{host}");
                tasks.Add(Task.Run(async () =>
                {
                    await gate.WaitAsync(sweepCts.Token).ConfigureAwait(false);
                    try
                    {
                        if (found is not null || sweepCts.IsCancellationRequested)
                            return;

                        var resolvedMac = await _arpProbe.ResolveMacAsync(candidateIp, sweepCts.Token)
                            .ConfigureAwait(false);
                        var normalized = MacAddressHelper.Normalize(resolvedMac);
                        if (string.IsNullOrEmpty(normalized))
                            return;

                        var verified = await VerifySasEndpointAsync(
                            candidateIp, port, normalized, probeTimeoutMs, sweepCts.Token)
                            .ConfigureAwait(false);
                        if (verified is not null)
                        {
                            Interlocked.CompareExchange(ref found, verified, null);
                            await sweepCts.CancelAsync().ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    finally
                    {
                        gate.Release();
                    }
                }, sweepCts.Token));
            }

            try
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (found is not null)
            {
                break;
            }
        }

        return found;
    }

    private static bool IsMulticastOrBroadcast(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        if (b.Length != 4) return true;
        return b[0] >= 224 || b[3] == 255 || b[3] == 0;
    }

    public List<string> BuildSlash24Prefixes(string? manualSubnetCidr)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var prefixes = new List<string>();

        if (TryExtractPrefix(manualSubnetCidr, out var manualPrefix) && seen.Add(manualPrefix))
        {
            prefixes.Add(manualPrefix);
        }

        foreach (var ip in _arpProbe.GetLocalCandidateIpv4Addresses())
        {
            var bytes = ip.GetAddressBytes();
            if (bytes.Length == 4)
            {
                var prefix = $"{bytes[0]}.{bytes[1]}.{bytes[2]}";
                if (seen.Add(prefix))
                {
                    prefixes.Add(prefix);
                }
            }
        }

        return prefixes;
    }

    private async Task<DiscoveryResult?> VerifySasEndpointAsync(
        IPAddress ip,
        int port,
        string normalizedMac,
        int timeoutMs,
        CancellationToken ct)
    {
        var uri = port == 80 ? $"http://{ip}" : $"http://{ip}:{port}";
        var state = await _apiClient.TryGetStateAsync(uri, timeoutMs, ct).ConfigureAwait(false);
        return state is null ? null : new DiscoveryResult(ip.ToString(), normalizedMac, state);
    }

    private static bool TryExtractPrefix(string? input, out string prefix)
    {
        prefix = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
            return false;

        var trimmed = input.Trim();
        var slashIdx = trimmed.IndexOf('/');
        if (slashIdx > 0)
            trimmed = trimmed[..slashIdx];

        if (IPAddress.TryParse(trimmed, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            prefix = $"{b[0]}.{b[1]}.{b[2]}";
            return true;
        }

        var parts = trimmed.Split('.');
        if (parts.Length == 3 &&
            byte.TryParse(parts[0], out var a) &&
            byte.TryParse(parts[1], out var b2) &&
            byte.TryParse(parts[2], out var c))
        {
            prefix = $"{a}.{b2}.{c}";
            return true;
        }

        return false;
    }
}
