using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using SasSelector.Core.Diagnostics;
using SasSelector.Core.Models;
using SasSelector.Core.Services;

namespace SasSelector.App.Services;

/// <summary>
/// DLNA casting for the FM radio: discovers MediaRenderers, pushes the current station to the
/// selected one through a local HLS relay (stable URL; signed KBS/MBC/SBS URLs are re-resolved by
/// the relay), and exposes the casting state for the rack "exclusive" badge and Auto Power.
/// </summary>
public sealed class DlnaCastService : IDisposable
{
    private readonly RadioStreamResolver _resolver = new();
    private readonly HlsRelay _relay = new();
    private readonly object _gate = new();
    private DlnaRenderer? _renderer;
    private RadioStation? _station;

    public bool IsCasting { get { lock (_gate) return _renderer is not null && _station is not null; } }
    public string DeviceName { get { lock (_gate) return _renderer?.DisplayName ?? string.Empty; } }
    public RadioStation? Station { get { lock (_gate) return _station; } }

    public event EventHandler? CastingChanged;

    public Task<IReadOnlyList<DlnaRenderer>> DiscoverAsync(CancellationToken ct = default) =>
        DlnaDiscovery.DiscoverAsync(null, ct);

    public async Task<bool> StartAsync(DlnaRenderer renderer, RadioStation station, CancellationToken ct = default)
    {
        DlnaRenderer? previous = null;
        try
        {
            previous = StopInternal();
            if (previous is not null)
            {
                try { await DlnaAvTransport.StopAsync(previous, ct).ConfigureAwait(false); } catch { }
            }

            await _resolver.ResolveAsync(station, ct).ConfigureAwait(false);   // fail early on resolver errors
            if (!IPAddress.TryParse(renderer.LocalAddress, out var local))
                return false;

            _relay.Start(local, station);
            var url = _relay.PlaylistUrl;
            var didl = DlnaAvTransport.BuildDidlLite(station.Name, url);
            await DlnaAvTransport.SetUriAsync(renderer, url, didl, ct).ConfigureAwait(false);
            await DlnaAvTransport.PlayAsync(renderer, ct).ConfigureAwait(false);
            await Task.Delay(1200, ct).ConfigureAwait(false);
            var state = await DlnaAvTransport.GetTransportStateAsync(renderer, ct).ConfigureAwait(false);
            if (!string.Equals(state, "PLAYING", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(state, "TRANSITIONING", StringComparison.OrdinalIgnoreCase))
            {
                DiagnosticsLog.Write("dlna", $"cast to {renderer.DisplayName} did not start (state={state ?? "null"})");
                _relay.Stop();
                lock (_gate) { _renderer = null; _station = null; }
                CastingChanged?.Invoke(this, EventArgs.Empty);
                return false;
            }

            lock (_gate) { _renderer = renderer; _station = station; }
            DiagnosticsLog.Write("dlna", $"casting {station.Name} to {renderer.DisplayName} ({url})");
            CastingChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            DiagnosticsLog.Write("dlna", $"cast start failed: {ex.Message}");
            _relay.Stop();
            lock (_gate) { _renderer = null; _station = null; }
            if (previous is not null)
                CastingChanged?.Invoke(this, EventArgs.Empty);
            return false;
        }
    }

    public async Task<bool> SwitchStationAsync(RadioStation station, CancellationToken ct = default)
    {
        var renderer = _renderer;
        if (renderer is null || !IsCasting)
            return false;
        return await StartAsync(renderer, station, ct).ConfigureAwait(false);
    }

    public async Task StopAsync()
    {
        var renderer = StopInternal();
        if (renderer is null)
            return;
        try { await DlnaAvTransport.StopAsync(renderer).ConfigureAwait(false); } catch { }
        DiagnosticsLog.Write("dlna", "casting stopped");
        CastingChanged?.Invoke(this, EventArgs.Empty);
    }

    private DlnaRenderer? StopInternal()
    {
        DlnaRenderer? previous;
        lock (_gate)
        {
            previous = _renderer;
            _renderer = null;
            _station = null;
        }
        _relay.Stop();
        return previous;
    }

    public void Dispose()
    {
        try { StopAsync().GetAwaiter().GetResult(); } catch { }
        _relay.Dispose();
    }
}