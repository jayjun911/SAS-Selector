namespace SasSelector.Core.Models;

/// <summary>
/// Display label for the app that owns the current media session (GSMTC <c>SourceAppUserModelId</c>),
/// e.g. <c>Spotify.exe</c> → <c>SPOTIFY</c>, <c>Chrome._crx_...</c> → <c>CHROME</c>.
/// Used as the small badge on the album art.
/// </summary>
public static class MediaSourceLabel
{
    private static readonly (string Fragment, string Label)[] Known =
    [
        ("spotify", "SPOTIFY"),
        ("tidal", "TIDAL"),
        ("applemusic", "APPLE MUSIC"),
        ("itunes", "APPLE MUSIC"),
        ("amazonmusic", "AMAZON"),
        ("musicbee", "MUSICBEE"),
        ("foobar", "FOOBAR"),
        ("wmplayer", "WMP"),
        ("vlc", "VLC"),
        ("msedge", "EDGE"),
        ("edge", "EDGE"),
        ("chrome", "CHROME"),
        ("firefox", "FIREFOX"),
        ("brave", "BRAVE"),
        ("opera", "OPERA"),
        ("youtube", "YOUTUBE")
    ];

    public static string FromAppUserModelId(string? appUserModelId)
    {
        if (string.IsNullOrWhiteSpace(appUserModelId))
            return string.Empty;

        var id = appUserModelId.Trim();
        var lower = id.ToLowerInvariant();

        foreach (var (fragment, label) in Known)
        {
            if (lower.Contains(fragment, StringComparison.Ordinal))
                return label;
        }

        // Fallback: "SomePlayer.exe" / "SomePlayer!App" → "SOMEPLAYER"
        var name = id.Split('!', '.', '_')[0];
        if (string.IsNullOrWhiteSpace(name))
            return string.Empty;

        var upper = name.ToUpperInvariant();
        return upper.Length > 10 ? upper[..10] : upper;
    }
}

/// <summary>
/// Lightweight snapshot of the PC media sessions (GSMTC) for Auto Power.
/// Players that render through WASAPI <b>exclusive</b> mode (Roon, HQPlayer, Audirvana ...) make the
/// endpoint peak meter read silence and create no audio sessions, yet they still publish a media session
/// with <c>PlaybackStatus = Playing</c>. That signal keeps the hardware on.
/// </summary>
public readonly record struct MediaSessionActivity(
    bool HasSession,
    bool IsPlaying,
    bool CanSkipNext,
    bool CanSkipPrevious,
    bool CanSeek,
    string? SourceAppId)
{
    public static MediaSessionActivity Empty => default;

    /// <summary>Small chip label for the source app (ROON / SPOTIFY / CHROME ...).</summary>
    public string SourceLabel => MediaSourceLabel.FromAppUserModelId(SourceAppId);
}

/// <summary>
/// Snapshot of the PC media session shown by the rack album view. Plain data (no WinRT types) so the
/// view model and the unit tests stay portable.
/// </summary>
public sealed record MediaPlaybackSnapshot(
    bool HasSession,
    string Title,
    string Artist,
    string Album,
    bool IsPlaying,
    bool CanTogglePlayPause,
    TimeSpan Position,
    TimeSpan Duration,
    string SourceAppId,
    byte[]? AlbumArt = null,
    bool CanPlay = false,
    bool CanPause = false,
    bool CanSkipNext = false,
    bool CanSkipPrevious = false,
    bool CanSeek = false)
{
    public static MediaPlaybackSnapshot Empty { get; } =
        new(false, string.Empty, string.Empty, string.Empty, false, false, TimeSpan.Zero, TimeSpan.Zero, string.Empty);

    public bool HasAlbumArt => AlbumArt is { Length: > 0 };

    public bool HasArtist => !string.IsNullOrWhiteSpace(Artist);

    public bool HasAlbum => !string.IsNullOrWhiteSpace(Album);

    /// <summary>Small chip text over the album art (SPOTIFY / TIDAL / CHROME / ...).</summary>
    public string SourceLabel => MediaSourceLabel.FromAppUserModelId(SourceAppId);

    /// <summary>Progress 0..1, safe for missing/zero durations and positions past the end.</summary>
    public double ProgressRatio
    {
        get
        {
            if (Duration <= TimeSpan.Zero)
                return 0;

            double ratio = Position.TotalMilliseconds / Duration.TotalMilliseconds;
            return double.IsNaN(ratio) ? 0 : Math.Clamp(ratio, 0, 1);
        }
    }

    public string ElapsedText => FormatClock(Position);

    public string DurationText => FormatClock(Duration);

    /// <summary>
    /// Position for a progress-bar ratio (0..1). Clamped so a click/drag can never seek outside the
    /// track; a missing duration keeps the track at 0.
    /// </summary>
    public TimeSpan PositionForRatio(double ratio)
    {
        if (Duration <= TimeSpan.Zero || double.IsNaN(ratio))
            return TimeSpan.Zero;

        var clamped = Math.Clamp(ratio, 0, 1);
        var ticks = (long)Math.Round(Duration.Ticks * clamped);
        return TimeSpan.FromTicks(Math.Clamp(ticks, 0, Duration.Ticks));
    }

    /// <summary>Progress 0..100 for the seek bar (safe for missing/zero durations).</summary>
    public double ProgressPercent => ProgressRatio * 100.0;

    /// <summary>mm:ss, or h:mm:ss for long tracks. Negative/invalid values clamp to 00:00.</summary>
    public static string FormatClock(TimeSpan value)
    {
        if (value < TimeSpan.Zero)
            value = TimeSpan.Zero;

        return value.TotalHours >= 1
            ? $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}"
            : $"{value.Minutes:00}:{value.Seconds:00}";
    }
}
