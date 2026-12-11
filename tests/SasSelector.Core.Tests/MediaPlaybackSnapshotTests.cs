using SasSelector.Core.Models;
using Xunit;

namespace SasSelector.Core.Tests;

public sealed class MediaPlaybackSnapshotTests
{
    [Fact]
    public void ProgressRatio_ClampsAndHandlesMissingDuration()
    {
        var track = new MediaPlaybackSnapshot(
            true, "Know you, Feel you", "소수빈", "Know you, Feel you", true, true,
            TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(120), "Spotify.exe");

        Assert.Equal(0.25, track.ProgressRatio, 6);

        // No duration -> 0 (never NaN)
        Assert.Equal(0, (track with { Duration = TimeSpan.Zero }).ProgressRatio);

        // Position past the end already clamps to 1
        Assert.Equal(1, (track with { Position = TimeSpan.FromSeconds(500) }).ProgressRatio);

        // Negative position clamps to 0
        Assert.Equal(0, (track with { Position = TimeSpan.FromSeconds(-5) }).ProgressRatio);
    }

    [Fact]
    public void FormatClock_UsesMinutesUntilAnHour()
    {
        Assert.Equal("00:00", MediaPlaybackSnapshot.FormatClock(TimeSpan.Zero));
        Assert.Equal("00:07", MediaPlaybackSnapshot.FormatClock(TimeSpan.FromSeconds(7)));
        Assert.Equal("03:45", MediaPlaybackSnapshot.FormatClock(TimeSpan.FromSeconds(225)));
        Assert.Equal("1:02:03", MediaPlaybackSnapshot.FormatClock(new TimeSpan(1, 2, 3)));

        // Negative values never render "-00:03"
        Assert.Equal("00:00", MediaPlaybackSnapshot.FormatClock(TimeSpan.FromSeconds(-3)));
    }

    [Fact]
    public void SourceLabel_MapsKnownPlayers()
    {
        // Real AUMIDs observed on this PC
        Assert.Equal("SPOTIFY", MediaSourceLabel.FromAppUserModelId("Spotify.exe"));
        Assert.Equal("CHROME", MediaSourceLabel.FromAppUserModelId("Chrome._crx_agimnkijcamfeangaknmldooml"));

        Assert.Equal("EDGE", MediaSourceLabel.FromAppUserModelId("MSEdge"));
        Assert.Equal("TIDAL", MediaSourceLabel.FromAppUserModelId("TIDALMusic"));
        Assert.Equal("APPLE MUSIC", MediaSourceLabel.FromAppUserModelId("AppleMusic"));
        Assert.Equal("MUSICBEE", MediaSourceLabel.FromAppUserModelId("MusicBee.exe"));
        Assert.Equal("FOOBAR", MediaSourceLabel.FromAppUserModelId("foobar2000.exe"));
        Assert.Equal("YOUTUBE", MediaSourceLabel.FromAppUserModelId("YouTubeMusic"));
    }

    [Fact]
    public void SourceLabel_FallsBackToTheAppName()
    {
        Assert.Equal("COOLPLAYER", MediaSourceLabel.FromAppUserModelId("CoolPlayer.exe"));
        Assert.Equal("SOMEVERYLO", MediaSourceLabel.FromAppUserModelId("SomeVeryLongPlayer.exe"));
        Assert.Equal(string.Empty, MediaSourceLabel.FromAppUserModelId(null));
        Assert.Equal(string.Empty, MediaSourceLabel.FromAppUserModelId("   "));
    }

    [Fact]
    public void PositionForRatio_ClampsToTheTrack()
    {
        var track = new MediaPlaybackSnapshot(
            true, "T", "A", "B", true, true,
            TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(120), "Spotify.exe");

        Assert.Equal(TimeSpan.Zero, track.PositionForRatio(0));
        Assert.Equal(TimeSpan.FromSeconds(60), track.PositionForRatio(0.5));
        Assert.Equal(TimeSpan.FromSeconds(120), track.PositionForRatio(1));

        // Out of range and NaN never escape the track
        Assert.Equal(TimeSpan.FromSeconds(120), track.PositionForRatio(2.5));
        Assert.Equal(TimeSpan.Zero, track.PositionForRatio(-0.3));
        Assert.Equal(TimeSpan.Zero, track.PositionForRatio(double.NaN));

        // Missing duration -> 0
        Assert.Equal(TimeSpan.Zero, (track with { Duration = TimeSpan.Zero }).PositionForRatio(0.5));
    }

    [Fact]
    public void TransportCapabilities_DefaultToFalse()
    {
        var empty = MediaPlaybackSnapshot.Empty;
        Assert.False(empty.CanPlay);
        Assert.False(empty.CanPause);
        Assert.False(empty.CanSkipNext);
        Assert.False(empty.CanSkipPrevious);
        Assert.False(empty.CanSeek);

        var spotify = new MediaPlaybackSnapshot(
            true, "T", "A", "B", true, true, TimeSpan.Zero, TimeSpan.FromSeconds(60), "Spotify.exe",
            CanPlay: false, CanPause: true, CanSkipNext: true, CanSkipPrevious: true, CanSeek: true);

        Assert.True(spotify.CanSkipNext);
        Assert.True(spotify.CanSeek);
        Assert.Equal(0, spotify.ProgressPercent);
    }

    [Fact]
    public void Empty_HasNoSessionNoArtAndNoProgress()
    {
        var empty = MediaPlaybackSnapshot.Empty;

        Assert.False(empty.HasSession);
        Assert.False(empty.HasAlbumArt);
        Assert.Equal(string.Empty, empty.SourceLabel);
        Assert.Equal(0, empty.ProgressRatio);
        Assert.Equal("00:00", empty.ElapsedText);
        Assert.Equal("00:00", empty.DurationText);

        Assert.True((empty with { AlbumArt = [1, 2, 3] }).HasAlbumArt);
    }
}
