using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using SasSelector.Core.Diagnostics;
using SasSelector.Core.Models;

namespace SasSelector.Core.Services;

/// <summary>
/// Discovers UPnP/DLNA MediaRenderer devices with an SSDP M-SEARCH sent from every active LAN IPv4
/// interface. Binding the socket matters: with VPN / Tailscale adapters present the default
/// multicast route can leave through the wrong interface and the search returns nothing.
/// </summary>
public static class DlnaDiscovery
{
    public const string MediaRendererSearchTarget = "urn:schemas-upnp-org:device:MediaRenderer:1";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(4) };

    public static async Task<IReadOnlyList<DlnaRenderer>> DiscoverAsync(TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var wait = timeout ?? TimeSpan.FromMilliseconds(2500);
        var found = new Dictionary<string, DlnaRenderer>(StringComparer.OrdinalIgnoreCase);
        var gate = new object();
        var searches = new List<Task>();
        foreach (var address in GetSearchAddresses())
            searches.Add(SearchInterfaceAsync(address, wait, found, gate, ct));
        await Task.WhenAll(searches).ConfigureAwait(false);
        return found.Values.OrderBy(r => r.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Active LAN IPv4 addresses (loopback, APIPA and Tailscale CGNAT 100.64/10 are skipped).</summary>
    public static IReadOnlyList<IPAddress> GetSearchAddresses()
    {
        var result = new List<IPAddress>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork)
                        continue;
                    var bytes = ua.Address.GetAddressBytes();
                    if (bytes[0] == 127 || (bytes[0] == 169 && bytes[1] == 254))
                        continue;
                    if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127)   // Tailscale CGNAT
                        continue;
                    if (!result.Contains(ua.Address))
                        result.Add(ua.Address);
                }
            }
        }
        catch (Exception ex)
        {
            DiagnosticsLog.Write("dlna", $"interface scan failed: {ex.Message}");
        }
        return result;
    }

    private static async Task SearchInterfaceAsync(IPAddress local, TimeSpan timeout, Dictionary<string, DlnaRenderer> found, object gate, CancellationToken ct)
    {
        try
        {
            using var udp = new UdpClient(new IPEndPoint(local, 0));
            try { udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes()); } catch { }

            var message = "M-SEARCH * HTTP/1.1\r\n" +
                          "HOST: 239.255.255.250:1900\r\n" +
                          "MAN: \"ssdp:discover\"\r\n" +
                          "MX: 2\r\n" +
                          $"ST: {MediaRendererSearchTarget}\r\n\r\n";
            var bytes = Encoding.ASCII.GetBytes(message);
            var endpoint = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
            await udp.SendAsync(bytes, bytes.Length, endpoint).ConfigureAwait(false);

            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
            {
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                    break;
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(remaining);
                UdpReceiveResult result;
                try
                {
                    result = await udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                var location = ParseLocation(Encoding.ASCII.GetString(result.Buffer));
                if (location is null)
                    continue;
                var renderer = await DescribeAsync(location, local, result.RemoteEndPoint.Address, ct).ConfigureAwait(false);
                if (renderer is null)
                    continue;
                lock (gate)
                {
                    found[renderer.Udn] = renderer;
                }
            }
        }
        catch (Exception ex)
        {
            DiagnosticsLog.Write("dlna", $"search on {local} failed: {ex.Message}");
        }
    }

    /// <summary>Extracts the LOCATION header from an SSDP response.</summary>
    public static string? ParseLocation(string response)
    {
        if (string.IsNullOrWhiteSpace(response))
            return null;
        foreach (var raw in response.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase))
                return line.Substring("LOCATION:".Length).Trim();
        }
        return null;
    }

    private static async Task<DlnaRenderer?> DescribeAsync(string location, IPAddress localAddress, IPAddress remoteAddress, CancellationToken ct)
    {
        try
        {
            using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            requestCts.CancelAfter(TimeSpan.FromSeconds(4));
            var xml = await Http.GetStringAsync(location, requestCts.Token).ConfigureAwait(false);
            return ParseDescription(xml, location, localAddress.ToString(), remoteAddress.ToString());
        }
        catch (Exception ex)
        {
            DiagnosticsLog.Write("dlna", $"describe {location} failed: {ex.Message}");
            return null;
        }
    }

    public static DlnaRenderer? ParseDescription(string xml, string location, string localAddress, string remoteAddress = "")
    {
        if (string.IsNullOrWhiteSpace(xml))
            return null;

        var friendly = Match(xml, "<friendlyName>(.*?)</friendlyName>");
        var udn = Match(xml, "<UDN>(.*?)</UDN>") ?? string.Empty;

        string? controlUrl = null;
        foreach (Match device in Regex.Matches(xml, "<service>(.*?)</service>", RegexOptions.Singleline))
        {
            var block = device.Groups[1].Value;
            var serviceType = Match(block, "<serviceType>(.*?)</serviceType>");
            if (serviceType is null || !serviceType.Contains("AVTransport", StringComparison.OrdinalIgnoreCase))
                continue;
            controlUrl = Match(block, "<controlURL>(.*?)</controlURL>");
            if (!string.IsNullOrWhiteSpace(controlUrl))
                break;
        }
        if (string.IsNullOrWhiteSpace(controlUrl))
            return null;

        string absoluteControl;
        try
        {
            absoluteControl = Uri.TryCreate(controlUrl, UriKind.Absolute, out var abs)
                ? abs.ToString()
                : new Uri(new Uri(location), controlUrl).ToString();
        }
        catch
        {
            return null;
        }

        var name = string.IsNullOrWhiteSpace(friendly) ? udn : WebUtility.HtmlDecode(friendly);
        return new DlnaRenderer(name, string.IsNullOrWhiteSpace(udn) ? absoluteControl : udn, absoluteControl, localAddress, remoteAddress);
    }

    private static string? Match(string text, string pattern)
    {
        var match = Regex.Match(text, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline);
        return match.Success && match.Groups.Count > 1 ? match.Groups[1].Value.Trim() : null;
    }
}