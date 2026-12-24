using System.Net;
using System.Net.Sockets;
using System.Text;
using SasSelector.Core.Models;
using SasSelector.Core.Services;
using Xunit;

namespace SasSelector.Core.Tests;

public sealed class DlnaTests
{
    [Fact]
    public void DidlLite_EscapesTitleAndUrl_WithM3u8Protocol()
    {
        var didl = DlnaAvTransport.BuildDidlLite("KBS & <Classic>", "http://10.0.1.2:8000/live/f93_1.m3u8");
        Assert.Contains("<dc:title>KBS &amp; &lt;Classic&gt;</dc:title>", didl);
        Assert.Contains("protocolInfo=\"http-get:*:video/m3u8:*\"", didl);
        Assert.Contains("http://10.0.1.2:8000/live/f93_1.m3u8</res>", didl);
    }

    [Theory]
    [InlineData("http://x/a.m3u8", "http-get:*:video/m3u8:*")]
    [InlineData("http://x/a.m3u8?Policy=1", "http-get:*:video/m3u8:*")]
    [InlineData("http://x/a.aac", "http-get:*:audio/aac:*")]
    [InlineData("http://x/a.mp3", "http-get:*:audio/mpeg:*")]
    public void ProtocolInfoFor_PicksByExtension(string url, string expected) =>
        Assert.Equal(expected, DlnaAvTransport.ProtocolInfoFor(url));

    [Fact]
    public void ParseLocation_ReadsHeaderCaseInsensitively()
    {
        const string response = "HTTP/1.1 200 OK\r\nCACHE-CONTROL: max-age=1800\r\nLocation: http://10.0.1.211:1640/description.xml\r\nST: x\r\n\r\n";
        Assert.Equal("http://10.0.1.211:1640/description.xml", DlnaDiscovery.ParseLocation(response));
    }

    [Fact]
    public void ParseDescription_FindsAvTransportControlUrl()
    {
        const string xml = """
            <root><device>
              <friendlyName>T8(Eversolo T8)</friendlyName>
              <UDN>uuid:2614B916</UDN>
              <serviceList>
                <service>
                  <serviceType>urn:schemas-upnp-org:service:RenderingControl:1</serviceType>
                  <controlURL>/RenderingControl/control.xml</controlURL>
                </service>
                <service>
                  <serviceType>urn:schemas-upnp-org:service:AVTransport:1</serviceType>
                  <controlURL>/AVTransport/control.xml</controlURL>
                </service>
              </serviceList>
            </device></root>
            """;
        var renderer = DlnaDiscovery.ParseDescription(xml, "http://10.0.1.211:1640/description.xml", "10.0.1.2", "10.0.1.211");
        Assert.NotNull(renderer);
        Assert.Equal("T8(Eversolo T8)", renderer!.FriendlyName);
        Assert.Equal("http://10.0.1.211:1640/AVTransport/control.xml", renderer.ControlUrl);
        Assert.Equal("10.0.1.211", renderer.Address);
        Assert.Equal("10.0.1.2", renderer.LocalAddress);
    }

    [Fact]
    public void RewritePlaylist_KeepsTags_MapsUris_AndCarriesPlaylistQuery()
    {
        var playlistUri = new Uri("https://cdn.example/live/playlist.m3u8?Policy=abc&Signature=sig");
        const string playlist = "#EXTM3U\n#EXTINF:4.0,\nseg1.aac\n#EXTINF:4.0,\nhttps://other.example/seg2.ts\n";
        var mapped = new List<Uri>();
        var result = HlsRelay.RewritePlaylist(playlist, playlistUri, (uri, ext) =>
        {
            mapped.Add(uri);
            return "/r/" + HlsRelay.EncodeToken(uri.ToString(), ext);
        });

        Assert.Contains("#EXTM3U\n#EXTINF:4.0,\n", result);
        Assert.Equal(2, mapped.Count);
        Assert.Equal("https://cdn.example/live/seg1.aac?Policy=abc&Signature=sig", mapped[0].ToString());
        Assert.Equal("https://other.example/seg2.ts", mapped[1].ToString());

        var uriLines = result.Split('\n').Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();
        Assert.Equal(2, uriLines.Count);
        Assert.All(uriLines, l => Assert.StartsWith("/r/", l));
        var (firstUri, firstExt) = HlsRelay.DecodeToken(uriLines[0].Substring(3));
        Assert.Equal("aac", firstExt);
        Assert.Equal(mapped[0], firstUri);
    }

    [Fact]
    public async Task Relay_ServesRewrittenPlaylist_AndProxiesSegments()
    {
        using var upstream = new FakeHttpServer(path =>
        {
            if (path.StartsWith("/playlist.m3u8"))
                return ("application/vnd.apple.mpegurl", "#EXTM3U\n#EXTINF:4.0,\nseg1.aac\n#EXTINF:4.0,\nseg2.ts\n");
            if (path.StartsWith("/seg1.aac"))
                return ("audio/aac", "SEG1:" + path);
            if (path.StartsWith("/seg2.ts"))
                return ("video/mp2t", "SEG2:" + path);
            return ("text/plain", "no");
        });

        using var relay = new HlsRelay();
        var station = new RadioStation
        {
            Frequency = 93.9,
            Name = "Test FM",
            Url = upstream.BaseUrl + "/playlist.m3u8",
        };
        relay.Start(IPAddress.Loopback, station);

        using var http = new HttpClient();
        var playlist = await http.GetStringAsync(relay.PlaylistUrl);
        Assert.Contains("#EXTM3U", playlist);
        var uriLine = playlist.Split('\n').First(l => l.StartsWith("/r/"));
        var baseUri = new Uri(relay.PlaylistUrl);
        var segment = await http.GetStringAsync(new Uri(baseUri, uriLine));
        Assert.StartsWith("SEG1:", segment);
    }

    /// <summary>Minimal loopback HTTP server for the relay test.</summary>
    private sealed class FakeHttpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly Func<string, (string ContentType, string Body)> _handler;
        private readonly CancellationTokenSource _cts = new();

        public string BaseUrl { get; }

        public FakeHttpServer(Func<string, (string ContentType, string Body)> handler)
        {
            _handler = handler;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            BaseUrl = "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token);
                }
                catch
                {
                    break;
                }
                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    using var stream = client.GetStream();
                    var buffer = new byte[2048];
                    var read = await stream.ReadAsync(buffer);
                    var request = Encoding.ASCII.GetString(buffer, 0, read);
                    var firstLine = request.Split("\r\n")[0].Split(' ');
                    var path = firstLine.Length >= 2 ? firstLine[1] : "/";
                    var (contentType, body) = _handler(path);
                    var bodyBytes = Encoding.UTF8.GetBytes(body);
                    var header = $"HTTP/1.1 200 OK\r\nContent-Type: {contentType}\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(header));
                    await stream.WriteAsync(bodyBytes);
                    await stream.FlushAsync();
                }
                catch
                {
                }
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            _cts.Dispose();
        }
    }
}