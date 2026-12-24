using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using SasSelector.Core.Diagnostics;
using SasSelector.Core.Models;

namespace SasSelector.Core.Services;

/// <summary>Minimal UPnP AVTransport:1 client (SetAVTransportURI / Play / Stop / GetTransportInfo).</summary>
public static class DlnaAvTransport
{
    private const string ServiceType = "urn:schemas-upnp-org:service:AVTransport:1";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    public static async Task SetUriAsync(DlnaRenderer renderer, string url, string metadataXml, CancellationToken ct = default)
    {
        var args = $"<InstanceID>0</InstanceID><CurrentURI>{Escape(url)}</CurrentURI><CurrentURIMetaData>{Escape(metadataXml)}</CurrentURIMetaData>";
        await InvokeAsync(renderer, "SetAVTransportURI", args, ct).ConfigureAwait(false);
    }

    public static Task PlayAsync(DlnaRenderer renderer, CancellationToken ct = default) =>
        InvokeAsync(renderer, "Play", "<InstanceID>0</InstanceID><Speed>1</Speed>", ct);

    public static Task StopAsync(DlnaRenderer renderer, CancellationToken ct = default) =>
        InvokeAsync(renderer, "Stop", "<InstanceID>0</InstanceID>", ct);

    public static async Task<string?> GetTransportStateAsync(DlnaRenderer renderer, CancellationToken ct = default)
    {
        try
        {
            var xml = await InvokeAsync(renderer, "GetTransportInfo", "<InstanceID>0</InstanceID>", ct).ConfigureAwait(false);
            var match = Regex.Match(xml, "<CurrentTransportState>(.*?)</CurrentTransportState>");
            return match.Success ? match.Groups[1].Value.Trim() : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>DIDL-Lite metadata for a radio stream (title + <c>res</c> with protocolInfo).</summary>
    public static string BuildDidlLite(string title, string url)
    {
        var protocol = ProtocolInfoFor(url);
        return "<DIDL-Lite xmlns=\"urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/\" " +
               "xmlns:dc=\"http://purl.org/dc/elements/1.1/\" " +
               "xmlns:upnp=\"urn:schemas-upnp-org:metadata-1-0/upnp/\">" +
               "<item id=\"0\" parentID=\"-1\" restricted=\"1\">" +
               $"<dc:title>{Escape(title)}</dc:title>" +
               "<upnp:class>object.item.audioItem.musicTrack</upnp:class>" +
               $"<res protocolInfo=\"{protocol}\">{Escape(url)}</res>" +
               "</item></DIDL-Lite>";
    }

    public static string ProtocolInfoFor(string url)
    {
        var path = url;
        var q = path.IndexOf('?');
        if (q >= 0)
            path = path.Substring(0, q);
        if (path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
            return "http-get:*:video/m3u8:*";
        if (path.EndsWith(".aac", StringComparison.OrdinalIgnoreCase))
            return "http-get:*:audio/aac:*";
        if (path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase))
            return "http-get:*:audio/mpeg:*";
        return "http-get:*:audio/mpeg:*";
    }

    private static async Task<string> InvokeAsync(DlnaRenderer renderer, string action, string argsXml, CancellationToken ct)
    {
        var envelope =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" " +
            "s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">" +
            $"<s:Body><u:{action} xmlns:u=\"{ServiceType}\">{argsXml}</u:{action}></s:Body></s:Envelope>";
        using var request = new HttpRequestMessage(HttpMethod.Post, renderer.ControlUrl);
        request.Content = new StringContent(envelope, Encoding.UTF8, "text/xml");
        request.Headers.TryAddWithoutValidation("SOAPACTION", $"\"{ServiceType}#{action}\"");
        using var response = await Http.SendAsync(request, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            DiagnosticsLog.Write("dlna", $"{action} failed on {renderer.DisplayName}: HTTP {(int)response.StatusCode} {body}");
            throw new InvalidOperationException($"DLNA {action} failed ({(int)response.StatusCode})");
        }
        return body;
    }

    public static string Escape(string value) => value
        .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
        .Replace("\"", "&quot;").Replace("'", "&apos;");
}