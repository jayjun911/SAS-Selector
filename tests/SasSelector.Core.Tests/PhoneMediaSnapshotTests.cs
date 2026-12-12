using SasSelector.Core.Models;
using Xunit;

namespace SasSelector.Core.Tests;

/// <summary>Covers the phone (MediaSession) media snapshot used by the mobile deck bar.</summary>
public sealed class PhoneMediaSnapshotTests
{
    private static PhoneMediaSnapshot Playing(long positionMs, long durationMs) =>
        new(true, "Spotify", "com.spotify.music", "So What", "Miles Davis", "Kind of Blue",
            null, positionMs, durationMs, true, true, true, true, true, true);

    [Fact]
    public void ProgressAndClockTexts_AreDerivedFromMilliseconds()
    {
        var snapshot = Playing(65_000, 545_000);

        Assert.True(snapshot.HasTrack);
        Assert.InRange(snapshot.ProgressRatio, 0.119, 0.120);
        Assert.Equal("01:05", snapshot.ElapsedText);
        Assert.Equal("09:05", snapshot.DurationText);
    }

    [Fact]
    public void ProgressRatio_Clamps_WhenTheSessionReportsPastTheEnd()
    {
        Assert.Equal(1.0, Playing(900_000, 545_000).ProgressRatio);
        Assert.Equal(0.0, Playing(-5_000, 545_000).ProgressRatio);
        Assert.Equal(0.0, Playing(10_000, 0).ProgressRatio);
    }

    [Fact]
    public void PositionForRatio_ClampsInsideTheTrack()
    {
        var snapshot = Playing(0, 120_000);

        Assert.Equal(0, snapshot.PositionForRatio(-1));
        Assert.Equal(60_000, snapshot.PositionForRatio(0.5));
        Assert.Equal(120_000, snapshot.PositionForRatio(4));
        Assert.Equal(0, snapshot.PositionForRatio(double.NaN));
        Assert.Equal(0, Playing(0, 0).PositionForRatio(0.5));
    }

    [Fact]
    public void Empty_HasNoTrackAndNoArt()
    {
        Assert.False(PhoneMediaSnapshot.Empty.HasSession);
        Assert.False(PhoneMediaSnapshot.Empty.HasTrack);
        Assert.False(PhoneMediaSnapshot.Empty.HasAlbumArt);
        Assert.Equal("--:--", PhoneMediaSnapshot.Empty.DurationText);
        Assert.Equal("00:00", PhoneMediaSnapshot.Empty.ElapsedText);
    }

    [Fact]
    public void SessionWithoutATitle_DoesNotCountAsATrack()
    {
        var idle = new PhoneMediaSnapshot(true, "YouTube Music", "com.google.android.apps.youtube.music",
            string.Empty, string.Empty, string.Empty, null, 0, 0, false, false, false, false, false, false);

        Assert.True(idle.HasSession);
        Assert.False(idle.HasTrack);
    }
}
