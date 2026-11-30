using System.Text.Json;
using SasSelector.Core.Models;

namespace SasSelector.Core.Network;

public sealed class SasApiClient : ISasApiClient, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly SemaphoreSlim _commandGate = new(1, 1);

    private string _baseUri = string.Empty;
    private int _timeoutMs = 2500;

    public SasApiClient(HttpClient? httpClient = null)
    {
        if (httpClient is null)
        {
            var handler = new SocketsHttpHandler { UseProxy = false };
            _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            _ownsHttpClient = true;
        }
        else
        {
            _http = httpClient;
            _ownsHttpClient = false;
        }
    }

    public string BaseUri => _baseUri;
    public int TimeoutMs => _timeoutMs;

    public void Configure(string baseUri, int timeoutMs)
    {
        _baseUri = string.IsNullOrWhiteSpace(baseUri) ? string.Empty : baseUri.Trim().TrimEnd('/');
        _timeoutMs = Math.Clamp(timeoutMs, 300, 15000);
    }

    public async Task<DeviceState> GetStateAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_baseUri))
            throw new InvalidOperationException("Device endpoint is not configured.");

        await _commandGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await FetchStateCoreAsync(_baseUri, _timeoutMs, ct).ConfigureAwait(false);
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public async Task<DeviceState?> TryGetStateAsync(string baseUri, int timeoutMs, CancellationToken ct = default)
    {
        try
        {
            return await FetchStateCoreAsync(baseUri.Trim().TrimEnd('/'), timeoutMs, ct).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    public Task TogglePowerAsync(CancellationToken ct = default) =>
        SendCmdAsync("power", 0, 0, 0, ct);

    public Task SetModeAsync(OperatingMode mode, CancellationToken ct = default) =>
        SendCmdAsync("mode", (int)mode, 0, 0, ct);

    public Task SetSourceAsync(int sourceIndex, CancellationToken ct = default) =>
        SendCmdAsync("src", sourceIndex, 0, 0, ct);

    public Task SetAmpAsync(int ampIndex, CancellationToken ct = default) =>
        SendCmdAsync("amp", ampIndex, 0, 0, ct);

    public Task SetSpeakerAsync(int speakerIndex, CancellationToken ct = default) =>
        SendCmdAsync("spk", speakerIndex, 0, 0, ct);

    public Task SetDisplayAsync(DisplayMode display, CancellationToken ct = default) =>
        SendCmdAsync("disp", (int)display, 0, 0, ct);

    public Task SetFftGainAsync(FftGainLevel gain, CancellationToken ct = default) =>
        SendCmdAsync("fftgain", (int)gain, 0, 0, ct);

    // Verified from /settings JS: a=1 is Volume Bypass ON (Volume OFF), a=0 is Volume ON.
    public Task SetVolumeOnAsync(bool volumeOn, CancellationToken ct = default) =>
        SendCmdAsync("volbyp", volumeOn ? 0 : 1, 0, 0, ct);

    public Task SetSpeakerGainHighAsync(bool high, CancellationToken ct = default) =>
        SendCmdAsync("spkgain", high ? 1 : 0, 0, 0, ct);

    public Task SetSubwooferOnAsync(bool on, CancellationToken ct = default) =>
        SendCmdAsync("sub", on ? 1 : 0, 0, 0, ct);

    public Task SetAttenuationAsync(int ampSlot, int rawValue, bool commit, CancellationToken ct = default)
    {
        int clamped = Math.Clamp(rawValue, 0, 190);
        return SendCmdAsync("att", ampSlot, clamped, commit ? 1 : 0, ct);
    }

    public Task SetTestViewAsync(TestViewMode view, CancellationToken ct = default) =>
        SendCmdAsync("view", (int)view, 0, 0, ct);

    public Task SendAutoTuneAsync(int tuneCommand, CancellationToken ct = default) =>
        SendCmdAsync("tune", tuneCommand, 0, 0, ct);

    private async Task SendCmdAsync(string command, int a, int b, int k, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_baseUri))
            throw new InvalidOperationException("Device endpoint is not configured.");

        await _commandGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(_timeoutMs);

            var url = $"{_baseUri}/api/cmd?c={Uri.EscapeDataString(command)}&a={a}&b={b}&k={k}";
            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoStore = true };

            using var response = await _http.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
        }
        finally
        {
            _commandGate.Release();
        }
    }

    private async Task<DeviceState> FetchStateCoreAsync(string baseUri, int timeoutMs, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);

        var url = $"{baseUri}/api/state";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoStore = true, NoCache = true };

        using var response = await _http.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);
        var dto = await JsonSerializer.DeserializeAsync<DeviceStateDto>(stream, JsonOptions, timeoutCts.Token)
            .ConfigureAwait(false)
            ?? throw new InvalidDataException("Empty /api/state JSON payload.");

        return dto.ToDomain();
    }

    public void Dispose()
    {
        _commandGate.Dispose();
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }
}
