namespace SasSelector.Core.Services;

using SasSelector.Core.Models;

/// <summary>What the rack centre section shows while media plays somewhere else.</summary>
/// <param name="ShowSourceLabel">Draw the app name under the skin logo.</param>
/// <param name="Label">Uppercase app name (ROON / SPOTIFY ...) or the <c>MEDIA</c> fallback.</param>
/// <param name="IsVuActive">False = unlit meter with both needles parked at the left stop.</param>
public readonly record struct RackMediaState(bool ShowSourceLabel, string Label, bool IsVuActive);

/// <summary>
/// Decides the rack presentation when the PC audio endpoint is silent but a GSMTC media session is
/// still playing - exclusive-mode players (Roon, HQPlayer ...) and Spotify Connect playing on another
/// device both look like this. The VU meters cannot move in that state, so instead of leaving a dead
/// needle on the scale the rack unlights the meter and shows the owning app name under the logo.
/// </summary>
/// <remarks>
/// The transition is debounced (default 2 s each way) so a track change or a short pause never makes
/// the whole centre section flicker. On top of the timing, the player's <b>local output state</b> is
/// consulted: a shared-mode app (Spotify, Chrome ...) that rendered audio to the default endpoint a
/// moment ago is never treated as exclusive, which keeps a track gap from flashing the badge. Only a
/// player with no recent local output (WASAPI exclusive mode, Spotify Connect on another device) or
/// an unidentifiable one (see <see cref="SasSelector.Core.Models.LocalAudioPresence.Unknown"/>) can
/// switch the rack. The peak meter is still sampled while the meter is unlit (see
/// <c>MainViewModel.UpdateVuMeters</c>) so a return to local playback is detected immediately.
/// </remarks>
public sealed class RackMediaIndicator
{
    /// <summary>Label used when GSMTC reports a session without a usable app id.</summary>
    public const string FallbackLabel = "MEDIA";

    /// <summary>Switch delay so track changes / short pauses never flicker the rack.</summary>
    public static readonly TimeSpan DefaultDebounce = TimeSpan.FromSeconds(2);

    private readonly Func<DateTime> _utcNow;
    private readonly TimeSpan _debounce;

    private bool _isExclusive;
    private DateTime? _pendingSinceUtc;
    private string _lastLabel = string.Empty;

    public RackMediaIndicator(Func<DateTime>? utcNow = null, TimeSpan? debounce = null)
    {
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _debounce = debounce is { } value && value >= TimeSpan.Zero ? value : DefaultDebounce;
    }

    /// <summary>True while the rack is showing the "media only" presentation (VU unlit + app label).</summary>
    public bool IsExclusive => _isExclusive;

    /// <summary>Observes the current signals using the injected clock.</summary>
    public RackMediaState Observe(bool isPoweredOn, bool albumView, bool peakSilent, MediaSessionActivity activity) =>
        Observe(_utcNow(), isPoweredOn, albumView, peakSilent, activity);

    /// <summary>Observes one tick (tests pass an explicit timestamp).</summary>
    public RackMediaState Observe(
        DateTime utcNow,
        bool isPoweredOn,
        bool albumView,
        bool peakSilent,
        MediaSessionActivity activity)
    {
        if (!isPoweredOn)
        {
            Reset();
            return new RackMediaState(false, string.Empty, false);   // powered off: everything is unlit anyway
        }

        // Playing session + silent endpoint = the audio is rendered somewhere else. A shared-mode
        // player that just rendered to this endpoint (LocalAudio.Present) only looks "silent" for a
        // moment between tracks, so it must never flip the rack to the exclusive presentation.
        // Unknown (packaged apps / probe unavailable) keeps the previous timing-only behaviour.
        bool wantExclusive = peakSilent && activity.IsPlaying && !activity.IsRenderingLocally;
        ApplyDebounce(utcNow, wantExclusive);

        if (!_isExclusive)
            return new RackMediaState(false, string.Empty, true);

        if (!string.IsNullOrWhiteSpace(activity.SourceLabel))
            _lastLabel = activity.SourceLabel.Trim();

        // The album view carries its own source badge - only the VU view shows this one.
        bool show = !albumView;
        return new RackMediaState(show, show ? ResolveLabel() : string.Empty, false);
    }

    private string ResolveLabel() => string.IsNullOrWhiteSpace(_lastLabel) ? FallbackLabel : _lastLabel;

    private void ApplyDebounce(DateTime utcNow, bool wantExclusive)
    {
        if (wantExclusive == _isExclusive)
        {
            _pendingSinceUtc = null;
            return;
        }

        _pendingSinceUtc ??= utcNow;
        if (utcNow - _pendingSinceUtc.Value < _debounce)
            return;

        _isExclusive = wantExclusive;
        _pendingSinceUtc = null;
    }

    private void Reset()
    {
        _isExclusive = false;
        _pendingSinceUtc = null;
        _lastLabel = string.Empty;
    }
}
