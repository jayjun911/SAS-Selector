using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using SasSelector.Core.Diagnostics;
using SasSelector.Core.Models;

namespace SasSelector.Core.Services;

/// <summary>
/// Tiny local HTTP relay for one HLS radio station. The DLNA renderer is given a stable URL
/// (http://&lt;pc-lan-ip&gt;:&lt;port&gt;/live/&lt;station&gt;.m3u8); playlists and segments are fetched from the resolved
/// upstream URL, and KBS/MBC/SBS signed URLs are re-resolved when they near expiry or start failing.
/// </summary>
public sealed class HlsRelay : IDisposable
{
    private readonly RadioStreamResolver _resolver = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly object _gate = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private RadioStation? _station;
    private string? _upstreamUrl;
    private DateTimeOffset? _expiresAt;
    private string _playlistPath = "/live/station.m3u8";

    public bool IsRunning => _listener is not null;
    public string PlaylistUrl { get; private set; } = string.Empty;

    public void Start(IPAddress localAddress, RadioStation station)
    {
        Stop();
        _station = station;
        _upstreamUrl = null;
        _expiresAt = null;
        var listener = new TcpListener(localAddress, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _listener = listener;
        _playlistPath = $"/live/{Slug(station)}.m3u8";
        PlaylistUrl = $"http://{localAddress}:{port}{_playlistPath}";
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _ = Task.Run(() => AcceptLoopAsync(listener, token), token);
        DiagnosticsLog.Write("dlna", $"relay started {PlaylistUrl} for {station.Name}");
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
        try { _cts?.Dispose(); } catch { }
        _cts = null;
        PlaylistUrl = string.Empty;
        _station = null;
        _upstreamUrl = null;
        _expiresAt = null;
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                break;
            }
            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                using var stream = client.GetStream();
                var request = await ReadRequestAsync(stream, ct).ConfigureAwait(false);
                if (request is null)
                    return;
                var (method, path) = request.Value;
                var headOnly = method.Equals("HEAD", StringComparison.OrdinalIgnoreCase);
                if (!method.Equals("GET", StringComparison.OrdinalIgnoreCase) && !headOnly)
                {
                    await WriteResponseAsync(stream, 405, "text/plain", Array.Empty<byte>(), ct).ConfigureAwait(false);
                    return;
                }

                var q = path.IndexOf('?');
                var clean = q >= 0 ? path.Substring(0, q) : path;

                if (clean.Equals(_playlistPath, StringComparison.OrdinalIgnoreCase))
                {
                    var (body, ok) = await GetPlaylistBodyAsync(ct).ConfigureAwait(false);
                    await WriteResponseAsync(stream, ok ? 200 : 502, ok ? "application/vnd.apple.mpegurl" : "text/plain",
                        ok ? Encoding.UTF8.GetBytes(body) : Array.Empty<byte>(), ct, headOnly).ConfigureAwait(false);
                    return;
                }

                if (clean.StartsWith("/r/", StringComparison.OrdinalIgnoreCase))
                {
                    var (uri, ext) = DecodeToken(clean.Substring(3));
                    if (uri is null)
                    {
                        await WriteResponseAsync(stream, 404, "text/plain", Array.Empty<byte>(), ct, headOnly).ConfigureAwait(false);
                        return;
                    }

                    if (ext.Equals("m3u8", StringComparison.OrdinalIgnoreCase))
                    {
                        var playlist = await FetchStringAsync(uri.ToString(), ct).ConfigureAwait(false);
                        await WriteResponseAsync(stream, playlist is null ? 502 : 200,
                            playlist is null ? "text/plain" : "application/vnd.apple.mpegurl",
                            playlist is null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(RewritePlaylist(playlist, uri, MakePublicPath)),
                            ct, headOnly).ConfigureAwait(false);
                        return;
                    }

                    var bytes = await FetchBytesAsync(uri, ct).ConfigureAwait(false);
                    await WriteResponseAsync(stream, bytes is null ? 502 : 200,
                        bytes is null ? "text/plain" : ContentTypeFor(ext), bytes ?? Array.Empty<byte>(), ct, headOnly).ConfigureAwait(false);
                    return;
                }

                await WriteResponseAsync(stream, 404, "text/plain", Array.Empty<byte>(), ct, headOnly).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                DiagnosticsLog.Write("dlna", $"relay request failed: {ex.Message}");
            }
        }
    }

    private static async Task<(string Method, string Path)?> ReadRequestAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[4096];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct).ConfigureAwait(false);
            if (read <= 0)
                break;
            total += read;
            var text = Encoding.ASCII.GetString(buffer, 0, total);
            if (text.IndexOf("\r\n\r\n", StringComparison.Ordinal) < 0)
                continue;
            var firstLineEnd = text.IndexOf("\r\n", StringComparison.Ordinal);
            var firstLine = firstLineEnd > 0 ? text.Substring(0, firstLineEnd) : text;
            var parts = firstLine.Split(' ');
            if (parts.Length < 2)
                return null;
            return (parts[0], parts[1]);
        }
        return null;
    }

    private static async Task WriteResponseAsync(Stream stream, int status, string contentType, byte[] body, CancellationToken ct, bool headOnly = false)
    {
        var reason = status switch { 200 => "OK", 404 => "Not Found", 405 => "Method Not Allowed", 502 => "Bad Gateway", _ => "Error" };
        var header = $"HTTP/1.1 {status} {reason}\r\n" +
                     $"Content-Type: {contentType}\r\n" +
                     $"Content-Length: {body.Length}\r\n" +
                     "Cache-Control: no-cache\r\n" +
                     "Connection: close\r\n\r\n";
        var headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
        if (!headOnly && body.Length > 0)
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private async Task<(string Body, bool Ok)> GetPlaylistBodyAsync(CancellationToken ct)
    {
        var upstream = await GetUpstreamAsync(false, ct).ConfigureAwait(false);
        var text = upstream is null ? null : await FetchStringAsync(upstream, ct).ConfigureAwait(false);
        if (text is null)
        {
            upstream = await GetUpstreamAsync(true, ct).ConfigureAwait(false);
            text = upstream is null ? null : await FetchStringAsync(upstream, ct).ConfigureAwait(false);
        }
        if (upstream is null || text is null)
            return (string.Empty, false);
        return (RewritePlaylist(text, new Uri(upstream), MakePublicPath), true);
    }

    private async Task<string?> GetUpstreamAsync(bool force, CancellationToken ct)
    {
        var station = _station;
        if (station is null)
            return null;
        lock (_gate)
        {
            if (!force && _upstreamUrl is not null &&
                (_expiresAt is null || _expiresAt > DateTimeOffset.UtcNow.AddSeconds(15)))
                return _upstreamUrl;
        }
        try
        {
            var resolved = await _resolver.ResolveAsync(station, ct).ConfigureAwait(false);
            lock (_gate)
            {
                _upstreamUrl = resolved.Url;
                _expiresAt = resolved.ExpiresAt;
            }
            return resolved.Url;
        }
        catch (Exception ex)
        {
            DiagnosticsLog.Write("dlna", $"upstream resolve failed: {ex.Message}");
            return null;
        }
    }

    private async Task<string?> FetchStringAsync(string url, CancellationToken ct)
    {
        try
        {
            using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;
            return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    private async Task<byte[]?> FetchBytesAsync(Uri uri, CancellationToken ct)
    {
        try
        {
            using var response = await _http.GetAsync(uri, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;
            return await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Rewrites every URI line of a playlist to the relay path (tags are kept verbatim).</summary>
    public static string RewritePlaylist(string playlist, Uri playlistUri, Func<Uri, string, string> map)
    {
        var sb = new StringBuilder();
        using var reader = new StringReader(playlist);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                sb.Append(line).Append('\n');
                continue;
            }
            if (!Uri.TryCreate(playlistUri, trimmed, out var absolute))
            {
                sb.Append(line).Append('\n');
                continue;
            }
            var isAbsolute = Uri.TryCreate(trimmed, UriKind.Absolute, out _);
            // Relative segment URIs drop the playlist query; signed HLS wants it carried along.
            if (!isAbsolute && absolute.Query.Length == 0 && playlistUri.Query.Length > 0)
                absolute = new UriBuilder(absolute) { Query = playlistUri.Query.TrimStart('?') }.Uri;
            sb.Append(map(absolute, ExtensionOf(absolute))).Append('\n');
        }
        return sb.ToString();
    }

    private static string MakePublicPath(Uri uri, string ext) => "/r/" + EncodeToken(uri.ToString(), ext);

    private static string ExtensionOf(Uri uri)
    {
        var ext = Path.GetExtension(uri.AbsolutePath);
        return string.IsNullOrEmpty(ext) ? "ts" : ext.TrimStart('.').ToLowerInvariant();
    }

    public static string EncodeToken(string url, string ext)
    {
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(url))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
        return payload + "." + ext;
    }

    public static (Uri? Uri, string Ext) DecodeToken(string token)
    {
        var dot = token.LastIndexOf('.');
        if (dot <= 0)
            return (null, "ts");
        var ext = token.Substring(dot + 1);
        var payload = token.Substring(0, dot).Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight(payload.Length + ((4 - (payload.Length % 4)) % 4), '=');
        try
        {
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(payload));
            return Uri.TryCreate(text, UriKind.Absolute, out var uri) ? (uri, ext) : (null, ext);
        }
        catch
        {
            return (null, ext);
        }
    }

    public static string ContentTypeFor(string ext) => ext.ToLowerInvariant() switch
    {
        "aac" => "audio/aac",
        "mp3" => "audio/mpeg",
        "m4s" => "video/iso.segment",
        "mp4" => "video/mp4",
        "ts" => "video/mp2t",
        _ => "application/octet-stream",
    };

    private static string Slug(RadioStation station) => $"f{station.Frequency:0.0}".Replace('.', '_');

    public void Dispose() => Stop();
}