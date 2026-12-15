using SasSelector.Core.Models;
using SasSelector.Core.Services;
using Xunit;

namespace SasSelector.Core.Tests;

public sealed class PlaybackProgressInterpolatorTests
{
    private static readonly DateTime T0 = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);

    private static MediaPlaybackSnapshot Playing(string title, double positionSeconds, double durationSeconds = 200) =>
        new(
            HasSession: true,
            Title: title,
            Artist: "Artist",
            Album: "Album",
            IsPlaying: true,
            CanTogglePlayPause: true,
            Position: TimeSpan.FromSeconds(positionSeconds),
            Duration: TimeSpan.FromSeconds(durationSeconds),
            SourceAppId: "Spotify.exe");

    [Fact]
    public void Position_InterpolatesBetweenPolls_WhilePlaying()
    {
        var sut = new PlaybackProgressInterpolator();
        sut.Sync(Playing("A", 10), T0);

        Assert.Equal(10_000, sut.PositionMs(T0));
        Assert.Equal(10_500, sut.PositionMs(T0.AddMilliseconds(500)));
    }

    [Fact]
    public void SlightlyBehindPoll_DoesNotRewindThePlayhead()
    {
        var sut = new PlaybackProgressInterpolator();
        sut.Sync(Playing("A", 10), T0);

        // The screen is at ~11.0 s when the next poll reports 10.2 s (delivery latency).
        Assert.Equal(11_000, sut.PositionMs(T0.AddMilliseconds(1000)));
        sut.Sync(Playing("A", 10.2), T0.AddMilliseconds(1000));

        Assert.Equal(11_000, sut.PositionMs(T0.AddMilliseconds(1000)));
        Assert.True(sut.PositionMs(T0.AddMilliseconds(1600)) >= 11_000);
    }

    [Fact]
    public void ForwardPoll_ReAnchors()
    {
        var sut = new PlaybackProgressInterpolator();
        sut.Sync(Playing("A", 10), T0);
        sut.Sync(Playing("A", 25), T0.AddMilliseconds(1000));

        Assert.Equal(25_000, sut.PositionMs(T0.AddMilliseconds(1000)));
    }

    [Fact]
    public void RealBackwardSeek_IsHonoured()
    {
        var sut = new PlaybackProgressInterpolator();
        sut.Sync(Playing("A", 30), T0);

        // Playhead would be ~33 s; the player reports a 12 s seek (gap > SeekThresholdMs).
        sut.Sync(Playing("A", 12), T0.AddMilliseconds(3000));
        Assert.Equal(12_000, sut.PositionMs(T0.AddMilliseconds(3000)));
    }

    [Fact]
    public void TrackChange_RestartsFromTheNewPosition()
    {
        var sut = new PlaybackProgressInterpolator();
        sut.Sync(Playing("A", 90), T0);
        sut.Sync(Playing("B", 0.5), T0.AddMilliseconds(1000));

        Assert.Equal(500, sut.PositionMs(T0.AddMilliseconds(1000)));
    }

    [Fact]
    public void PausedSession_FreezesThePlayhead()
    {
        var sut = new PlaybackProgressInterpolator();
        var paused = Playing("A", 42) with { IsPlaying = false };
        sut.Sync(paused, T0);

        Assert.Equal(42_000, sut.PositionMs(T0.AddSeconds(5)));
    }

    [Fact]
    public void SetPosition_ContinuesFromTheSeekTarget()
    {
        var sut = new PlaybackProgressInterpolator();
        sut.Sync(Playing("A", 10), T0);
        sut.SetPosition(TimeSpan.FromSeconds(80), T0.AddSeconds(2));

        Assert.Equal(80_000, sut.PositionMs(T0.AddSeconds(2)));
        Assert.Equal(80_500, sut.PositionMs(T0.AddSeconds(2.5)));
    }
}