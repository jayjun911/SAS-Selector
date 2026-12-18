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

    /// <summary>
    /// Maps a GSMTC <c>SourceAppUserModelId</c> to the process name that owns the app's WASAPI audio
    /// session (e.g. <c>Spotify.exe</c> → <c>Spotify</c>). Used to answer "is this player actually
    /// rendering to the default endpoint right now?".
    /// </summary>
    /// <remarks>
    /// Packaged (UWP) apps carry ids such as <c>AppleInc.AppleMusicWin_nzyj5cx40ttqa!App</c> and are
    /// hosted by ApplicationFrameHost, so they cannot be mapped reliably - callers treat that as
    /// "unknown" and keep the previous behaviour.
    /// </remarks>
    public static bool TryGetProcessName(string? appUserModelId, out string processName)
    {
        processName = string.Empty;
        if (string.IsNullOrWhiteSpace(appUserModelId))
            return false;

        var id = appUserModelId.Trim();
        if (id.Contains('!'))
            return false;

        var name = Path.GetFileNameWithoutExtension(id);
        if (string.IsNullOrWhiteSpace(name))
            return false;

        processName = name;
        return true;
    }

    /// <summary>
    /// True when a GSMTC app id and a WASAPI audio-session process name describe the same player.
    /// Exact names match first; containment ("TIDALMusic" vs "TIDAL") is accepted when both sides are
    /// specific enough (>= 4 chars) to avoid accidental matches.
    /// </summary>
    public static bool MatchesProcessName(string? appUserModelId, string? processName)
    {
        if (!TryGetProcessName(appUserModelId, out var appProcess) || string.IsNullOrWhiteSpace(processName))
            return false;

        var candidate = processName.Trim();
        if (string.Equals(appProcess, candidate, StringComparison.OrdinalIgnoreCase))
            return true;

        return appProcess.Length >= 4 &&
               candidate.Length >= 4 &&
               (appProcess.Contains(candidate, StringComparison.OrdinalIgnoreCase) ||
                candidate.Contains(appProcess, StringComparison.OrdinalIgnoreCase));
    }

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
/// Whether the player that owns the GSMTC session is (or very recently was) rendering audio to this
/// PC's default playback endpoint. This is the signal that tells a shared-mode track gap apart from
/// playback that never reaches this PC (WASAPI exclusive mode, Spotify Connect on another device).
/// </summary>
public enum LocalAudioPresence
{
    /// <summary>The app id could not be mapped to a process, or the endpoint could not be read.</summary>
    Unknown = 0,

    /// <summary>The app rendered non-silent audio to the default endpoint inside the grace window.</summary>
    Present = 1,

    /// <summary>No recent local output for this app (exclusive mode / another device / another endpoint).</summary>
    Absent = 2
}

/// <summary>
/// Lightweight snapshot of the PC media sessions (GSMTC) for Auto Power.
/// Players that render through WASAPI <b>exclusive</b> mode (Roon, HQPlayer, Audirvana ...) make the
/// endpoint peak meter read silence and create no audio sessions, yet they still publish a media session
/// with <c>PlaybackStatus = Playing</c>. That signal keeps the hardware on.
/// </summary>
/// <param name="LocalAudio">
/// Local output state of the same player (see <see cref="LocalAudioPresence"/>). Defaults to
/// <see cref="LocalAudioPresence.Unknown"/> so existing call sites keep the previous behaviour.
/// </param>
public readonly record struct MediaSessionActivity(
    bool HasSession,
    bool IsPlaying,
    bool CanSkipNext,
    bool CanSkipPrevious,
    bool CanSeek,
    string? SourceAppId,
    LocalAudioPresence LocalAudio = LocalAudioPresence.Unknown)
{
    /// <summary>True when the player is rendering to this PC's default output (shared mode).</summary>
    public bool IsRenderingLocally => LocalAudio == LocalAudioPresence.Present;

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
