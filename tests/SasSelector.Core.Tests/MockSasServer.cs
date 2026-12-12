using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Web;
using SasSelector.Core.Models;

namespace SasSelector.Core.Tests;

/// <summary>
/// In-process TCP/HTTP simulator implementing the firmware REST behaviors verified from
/// source html.txt and source settings.txt (without requiring http.sys kernel privileges).
/// </summary>
public sealed class MockSasServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;
    private readonly object _gate = new();

    private DeviceStateDto _state = new()
    {
        P = 1,
        Menu = 0,
        M = 0,
        Src = 0,
        Amp = 1,
        Spk = 0,
        D = 5,
        Vb = 0, // Volume ON (Bypass OFF)
        Sh = 1,
        Sw = 0,
        Fg = 0,
        G1 = 0,
        G2 = 33, // -16.5 dB
        G3 = 26, // -13.0 dB
        Tv = 0,
        Tn = 0,
        Tm = "",
        L = -99.0,
        R = -99.0,
        Ch = 3,
        V333 = 1,
        Ssid = "Studio-WiFi",
        Ip = "127.0.0.1"
    };

    public MockSasServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        BaseUri = $"http://127.0.0.1:{port}";
        _acceptLoop = Task.Run(() => ServeAsync(_cts.Token));
    }

    public string BaseUri { get; }
    public List<(string Command, int A, int B, int K)> RecordedCommands { get; } = [];

    /// <summary>Commands that were acknowledged with 200 OK but NOT applied (simulates the firmware
    /// swallowing the first command after a long idle).</summary>
    public List<(string Command, int A, int B, int K)> IgnoredCommands { get; } = [];

    /// <summary>Number of upcoming commands that are acknowledged but ignored.</summary>
    public int IgnoreNextCommands { get; set; }

    /// <summary>Number of upcoming commands answered with 503 (device busy / send failure path).</summary>
    public int FailNextCommands { get; set; }

    /// <summary>Artificial latency for POST /api/cmd.</summary>
    public int CommandDelayMs { get; set; }

    /// <summary>Artificial latency for GET /api/state.</summary>
    public int StateDelayMs { get; set; }

    public void SetState(Func<DeviceStateDto, DeviceStateDto> mutate)
    {
        lock (_gate)
        {
            _state = mutate(_state);
        }
    }

    private async Task ServeAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException) when (ct.IsCancellationRequested)
            {
                break;
            }

            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        await using (var stream = client.GetStream())
        {
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            var requestLine = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(requestLine))
                return;

            // Drain HTTP headers until empty line
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (string.IsNullOrEmpty(line))
                    break;
            }

            var parts = requestLine.Split(' ');
            if (parts.Length < 2)
                return;

            var method = parts[0];
            var target = parts[1];
            var uri = new Uri("http://127.0.0.1" + target);
            var path = uri.AbsolutePath;

            if (method == "GET" && path == "/api/state")
            {
                string json;
                lock (_gate)
                {
                    json = JsonSerializer.Serialize(_state);
                }

                if (StateDelayMs > 0)
                    await Task.Delay(StateDelayMs, ct).ConfigureAwait(false);

                await WriteHttpResponseAsync(stream, 200, "OK", "application/json", json, ct).ConfigureAwait(false);
                return;
            }

            if (method == "POST" && path == "/api/cmd")
            {
                var query = HttpUtility.ParseQueryString(uri.Query);
                string cmd = query["c"] ?? string.Empty;
                int a = int.TryParse(query["a"], out var va) ? va : 0;
                int b = int.TryParse(query["b"], out var vb) ? vb : 0;
                int k = int.TryParse(query["k"], out var vk) ? vk : 0;

                if (CommandDelayMs > 0)
                    await Task.Delay(CommandDelayMs, ct).ConfigureAwait(false);

                bool fail;
                lock (_gate)
                {
                    fail = FailNextCommands > 0;
                    if (fail)
                        FailNextCommands--;
                }

                if (fail)
                {
                    await WriteHttpResponseAsync(stream, 503, "Service Unavailable", "text/plain", "busy", ct).ConfigureAwait(false);
                    return;
                }

                ApplyCommand(cmd, a, b, k);
                await WriteHttpResponseAsync(stream, 200, "OK", "text/plain", "OK", ct).ConfigureAwait(false);
                return;
            }

            await WriteHttpResponseAsync(stream, 404, "Not Found", "text/plain", "Not Found", ct).ConfigureAwait(false);
        }
    }

    private void ApplyCommand(string cmd, int a, int b, int k)
    {
        lock (_gate)
        {
            RecordedCommands.Add((cmd, a, b, k));

            // Simulates the firmware acknowledging a command without applying it (the "first command
            // after a long idle is swallowed" case). The HTTP layer still answers 200 OK.
            if (IgnoreNextCommands > 0)
            {
                IgnoreNextCommands--;
                IgnoredCommands.Add((cmd, a, b, k));
                return;
            }

            if (_state.Menu != 0)
                return;

            if (cmd == "power")
            {
                _state = _state with { P = _state.P == 0 ? 1 : 0 };
                return;
            }

            if (_state.P == 0)
                return;

            _state = cmd switch
            {
                "mode" => _state with { M = a },
                "src" => _state with { Src = a },
                "amp" => _state with { Amp = a },
                "spk" when !(_state.V333 != 0 && _state.Sw != 0 && a > 1) => _state with { Spk = a },
                "disp" => _state with { D = a },
                "fftgain" => _state with { Fg = a },
                "volbyp" => _state with { Vb = a },
                "spkgain" => _state with { Sh = a },
                "sub" => _state with { Sw = a },
                "att" when a == 1 => _state with { G1 = Math.Clamp(b, 0, 190) },
                "att" when a == 2 => _state with { G2 = Math.Clamp(b, 0, 190) },
                "att" when a == 3 => _state with { G3 = Math.Clamp(b, 0, 190) },
                "view" => _state with { Tv = a },
                "tune" => _state with { Tn = a == 1 ? 1 : 0 },
                _ => _state
            };
        }
    }

    private static async Task WriteHttpResponseAsync(
        NetworkStream stream,
        int statusCode,
        string reason,
        string contentType,
        string body,
        CancellationToken ct)
    {
        byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
        var headers = $"HTTP/1.1 {statusCode} {reason}\r\n" +
                      $"Content-Type: {contentType}; charset=utf-8\r\n" +
                      $"Content-Length: {bodyBytes.Length}\r\n" +
                      $"Connection: close\r\n\r\n";
        byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
        await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
        await stream.WriteAsync(bodyBytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        try
        {
            await _acceptLoop.ConfigureAwait(false);
        }
        catch
        {
        }
        _cts.Dispose();
    }
}
