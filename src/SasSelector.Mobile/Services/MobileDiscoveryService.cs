using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using SasSelector.Core.Models;
using SasSelector.Core.Network;

namespace SasSelector.Mobile.Services;

public sealed record MobileDiscoveryHit(string Ip, DeviceState State);

public sealed class MobileDiscoveryService
{
    private readonly ISasApiClient _apiClient;

    public MobileDiscoveryService(ISasApiClient apiClient)
    {
        _apiClient = apiClient;
    }

    /// <summary>
    /// Scans candidate /24 subnets in parallel via HTTP GET /api/state.
    /// Works on both Android and iOS without root/ARP permissions.
    /// </summary>
    public async Task<MobileDiscoveryHit?> DiscoverDeviceAsync(
        int port = 80,
        string? manualSubnetCidr = null,
        int probeTimeoutMs = 650,
        CancellationToken ct = default)
    {
        var prefixes = BuildSlash24Prefixes(manualSubnetCidr);
        if (prefixes.Count == 0)
            return null;

        using var sweepCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Hard ceiling: a /24 sweep at 650 ms/host must never run for minutes on a bad network.
        sweepCts.CancelAfter(TimeSpan.FromSeconds(12));
        using var gate = new SemaphoreSlim(12, 12);
        MobileDiscoveryHit? found = null;

        foreach (var prefix in prefixes)
        {
            if (sweepCts.IsCancellationRequested || found is not null)
                break;

            var tasks = new List<Task>(254);
            for (int host = 1; host <= 254; host++)
            {
                var ip = $"{prefix}.{host}";
                tasks.Add(Task.Run(async () =>
                {
                    // Only release the gate when it was actually acquired - releasing a slot that was
                    // never taken (cancelled wait) overflows the semaphore and used to kill the app.
                    bool acquired = false;
                    try
                    {
                        await gate.WaitAsync(sweepCts.Token).ConfigureAwait(false);
                        acquired = true;

                        if (found is not null || sweepCts.IsCancellationRequested)
                            return;

                        var baseUri = port == 80 ? $"http://{ip}" : $"http://{ip}:{port}";
                        var state = await _apiClient.TryGetStateAsync(baseUri, probeTimeoutMs, sweepCts.Token)
                            .ConfigureAwait(false);

                        if (state is null || state.ChannelCount <= 0)
                            return;

                        var hit = new MobileDiscoveryHit(ip, state);
                        if (Interlocked.CompareExchange(ref found, hit, null) is null)
                        {
                            await sweepCts.CancelAsync().ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch
                    {
                        // A probe failure (socket exhaustion, DNS, ...) must never take the scan down.
                    }
                    finally
                    {
                        if (acquired)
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
            catch
            {
                // Keep whatever the probes already decided; the next prefix (if any) still runs.
            }
        }

        return found;
    }

    public static List<string> BuildSlash24Prefixes(string? manualSubnetCidr)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void AddPrefix(string prefix)
        {
            if (seen.Add(prefix))
                result.Add(prefix);
        }

        if (!string.IsNullOrWhiteSpace(manualSubnetCidr))
        {
            var raw = manualSubnetCidr.Trim();
            var slashIdx = raw.IndexOf('/');
            var ipPart = slashIdx >= 0 ? raw[..slashIdx] : raw;

            if (IPAddress.TryParse(ipPart, out var parsed) && parsed.AddressFamily == AddressFamily.InterNetwork)
            {
                var b = parsed.GetAddressBytes();
                AddPrefix($"{b[0]}.{b[1]}.{b[2]}");
            }
            else
            {
                var segs = ipPart.Split('.', StringSplitOptions.RemoveEmptyEntries);
                if (segs.Length >= 3 &&
                    byte.TryParse(segs[0], out var b0) &&
                    byte.TryParse(segs[1], out var b1) &&
                    byte.TryParse(segs[2], out var b2))
                {
                    AddPrefix($"{b0}.{b1}.{b2}");
                }
            }
        }

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork)
                        continue;

                    var bytes = ua.Address.GetAddressBytes();
                    // Skip loopback 127.x and APIPA 169.254.x
                    if (bytes[0] == 127 || (bytes[0] == 169 && bytes[1] == 254))
                        continue;

                    AddPrefix($"{bytes[0]}.{bytes[1]}.{bytes[2]}");
                }
            }
        }
        catch
        {
            // Ignore restricted interface enumeration on sandboxed platforms
        }

        return result;
    }
}
