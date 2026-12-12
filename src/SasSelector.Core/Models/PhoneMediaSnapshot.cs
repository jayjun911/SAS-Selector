namespace SasSelector.Core.Models;

/// <summary>
/// Platform-neutral snapshot of whatever the phone is playing (Android <c>MediaSession</c>). Read about
/// once per second by the mobile bar - no Spotify account, API key or OAuth is involved.
/// Deliberately separate from <see cref="MediaPlaybackSnapshot"/> (which models the Windows GSMTC
/// session used by the desktop rack).
/// </summary>
public sealed record PhoneMediaSnapshot(
    bool HasSession,
    string SourceApp,
    string PackageName,
    string Title,
    string Artist,
    string Album,
    byte[]? ArtBytes,
    long PositionMs,
    long DurationMs,
    bool IsPlaying,
    bool CanPlay,
    bool CanPause,
    bool CanNext,
    bool CanPrevious,
    bool CanSeek,
    int TintColor = 0,
    byte[]? BackdropBytes = null)
{
    public static PhoneMediaSnapshot Empty { get; } =
        new(false, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty,
            null, 0, 0, false, false, false, false, false, false);

    public bool HasTrack => HasSession && !string.IsNullOrWhiteSpace(Title);

    public bool HasAlbumArt => ArtBytes is { Length: > 0 };

    public bool HasTint => (TintColor >> 24) != 0;

    public bool HasBackdrop => BackdropBytes is { Length: > 0 };

    public double ProgressRatio =>
        DurationMs <= 0 ? 0 : Math.Clamp((double)PositionMs / DurationMs, 0, 1);

    public string ElapsedText => MediaPlaybackSnapshot.FormatClock(TimeSpan.FromMilliseconds(Math.Max(0, PositionMs)));

    public string DurationText => DurationMs <= 0
        ? "--:--"
        : MediaPlaybackSnapshot.FormatClock(TimeSpan.FromMilliseconds(DurationMs));

    public long PositionForRatio(double ratio)
    {
        if (DurationMs <= 0 || double.IsNaN(ratio))
            return 0;

        double clamped = Math.Clamp(ratio, 0, 1);
        return (long)Math.Clamp(Math.Round(DurationMs * clamped), 0, DurationMs);
    }
}
