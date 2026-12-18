using SasSelector.Core.Models;
using SasSelector.Core.Services;
using Xunit;

namespace SasSelector.Core.Tests;

public sealed class RackMediaIndicatorTests
{
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(2);

    private static MediaSessionActivity Playing(string appId = "Roon.exe") =>
        new(HasSession: true, IsPlaying: true, CanSkipNext: true, CanSkipPrevious: true, CanSeek: false, SourceAppId: appId);

    private static MediaSessionActivity Paused(string appId = "Roon.exe") =>
        new(HasSession: true, IsPlaying: false, CanSkipNext: true, CanSkipPrevious: true, CanSeek: false, SourceAppId: appId);

    [Fact]
    public void PoweredOff_UnlightsVuAndHidesTheLabel()
    {
        var sut = new RackMediaIndicator(debounce: Debounce);

        var state = sut.Observe(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), false, false, true, Playing());

        Assert.False(state.ShowSourceLabel);
        Assert.False(state.IsVuActive);
        Assert.Equal(string.Empty, state.Label);
        Assert.False(sut.IsExclusive);
    }

    [Fact]
    public void LocalPlayback_KeepsTheVuLiveAndHidesTheLabel()
    {
        var sut = new RackMediaIndicator(debounce: Debounce);
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        // Shared-mode player: the endpoint peak is not silent, so nothing changes.
        for (int i = 0; i < 5; i++)
        {
            var state = sut.Observe(now.AddSeconds(i), true, false, peakSilent: false, Playing("Spotify.exe"));
            Assert.True(state.IsVuActive);
            Assert.False(state.ShowSourceLabel);
            Assert.Equal(string.Empty, state.Label);
        }
    }

    [Fact]
    public void ExclusivePlayback_DebouncesThenUnlightsVuAndShowsTheAppName()
    {
        var sut = new RackMediaIndicator(debounce: Debounce);
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        // First tick: still live (debounce) - no flicker on a short silence between tracks.
        var first = sut.Observe(now, true, false, peakSilent: true, Playing());
        Assert.True(first.IsVuActive);
        Assert.False(first.ShowSourceLabel);

        // After the debounce window the meter is unlit and the owning app glows under the logo.
        var state = sut.Observe(now.AddSeconds(2), true, false, peakSilent: true, Playing());
        Assert.False(state.IsVuActive);
        Assert.True(state.ShowSourceLabel);
        Assert.Equal("ROON", state.Label);
        Assert.True(sut.IsExclusive);
    }

    [Fact]
    public void SpotifyConnect_ShowsSpotifyLabel()
    {
        var sut = new RackMediaIndicator(debounce: Debounce);
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        sut.Observe(now, true, false, peakSilent: true, Playing("Spotify.exe"));
        var state = sut.Observe(now.AddSeconds(2), true, false, peakSilent: true, Playing("Spotify.exe"));

        Assert.Equal("SPOTIFY", state.Label);
        Assert.False(state.IsVuActive);
    }

    [Fact]
    public void PausedSession_ReturnsToTheLiveVuAfterTheDebounce()
    {
        var sut = new RackMediaIndicator(debounce: Debounce);
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        sut.Observe(now, true, false, peakSilent: true, Playing());
        Assert.True(sut.Observe(now.AddSeconds(2), true, false, peakSilent: true, Playing()).ShowSourceLabel);

        // Paused -> still exclusive during the debounce window, then the VU comes back.
        Assert.True(sut.Observe(now.AddSeconds(3), true, false, peakSilent: true, Paused()).ShowSourceLabel);
        var back = sut.Observe(now.AddSeconds(5), true, false, peakSilent: true, Paused());
        Assert.False(back.ShowSourceLabel);
        Assert.True(back.IsVuActive);
        Assert.False(sut.IsExclusive);
    }

    [Fact]
    public void ShortSilence_DoesNotFlipThePresentation()
    {
        var sut = new RackMediaIndicator(debounce: Debounce);
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        // One second of silence and back to local playback must never show the badge.
        sut.Observe(now, true, false, peakSilent: true, Playing());
        sut.Observe(now.AddSeconds(1), true, false, peakSilent: false, Playing());

        var state = sut.Observe(now.AddSeconds(1.5), true, false, peakSilent: false, Playing());
        Assert.False(state.ShowSourceLabel);
        Assert.True(state.IsVuActive);
    }

    [Fact]
    public void AlbumView_HidesTheLabelButKeepsTheExclusiveState()
    {
        var sut = new RackMediaIndicator(debounce: Debounce);
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        sut.Observe(now, true, albumView: false, peakSilent: true, Playing());
        var album = sut.Observe(now.AddSeconds(2), true, albumView: true, peakSilent: true, Playing());

        // The album view has its own source badge on the artwork.
        Assert.False(album.ShowSourceLabel);
        Assert.Equal(string.Empty, album.Label);
        Assert.False(album.IsVuActive);

        // Switching back to the VU view restores the label without another debounce.
        var vu = sut.Observe(now.AddSeconds(3), true, albumView: false, peakSilent: true, Playing());
        Assert.True(vu.ShowSourceLabel);
        Assert.Equal("ROON", vu.Label);
    }

    [Fact]
    public void UnknownOrMissingAppId_FallsBackToMedia()
    {
        var sut = new RackMediaIndicator(debounce: Debounce);
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        sut.Observe(now, true, false, peakSilent: true, Playing(appId: string.Empty));
        var state = sut.Observe(now.AddSeconds(2), true, false, peakSilent: true, Playing(appId: string.Empty));

        Assert.Equal(RackMediaIndicator.FallbackLabel, state.Label);
        Assert.Equal("MEDIA", state.Label);

        // Unknown players fall back to the upper-cased executable name (10 chars max).
        var other = new RackMediaIndicator(debounce: Debounce);
        other.Observe(now, true, false, peakSilent: true, Playing("SomeLongPlayer.exe"));
        Assert.Equal(
            "SOMELONGPL",
            other.Observe(now.AddSeconds(2), true, false, peakSilent: true, Playing("SomeLongPlayer.exe")).Label);
    }

    [Fact]
    public void PoweredOffMidSession_ResetsSoPowerOnStartsFromTheLiveVu()
    {
        var sut = new RackMediaIndicator(debounce: Debounce);
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        sut.Observe(now, true, false, peakSilent: true, Playing());
        sut.Observe(now.AddSeconds(2), true, false, peakSilent: true, Playing());
        Assert.True(sut.IsExclusive);

        sut.Observe(now.AddSeconds(3), false, false, peakSilent: true, Playing());
        Assert.False(sut.IsExclusive);

        // After power on the debounce runs again (no stale label / no instantly unlit meter).
        var first = sut.Observe(now.AddSeconds(4), true, false, peakSilent: true, Playing());
        Assert.True(first.IsVuActive);
        Assert.False(first.ShowSourceLabel);
    }

    private static MediaSessionActivity PlayingLocally(string appId = "Spotify.exe") =>
        new(HasSession: true, IsPlaying: true, CanSkipNext: true, CanSkipPrevious: true, CanSeek: true,
            SourceAppId: appId, LocalAudio: LocalAudioPresence.Present);

    private static MediaSessionActivity PlayingElsewhere(string appId = "Spotify.exe") =>
        new(HasSession: true, IsPlaying: true, CanSkipNext: true, CanSkipPrevious: true, CanSeek: true,
            SourceAppId: appId, LocalAudio: LocalAudioPresence.Absent);

    [Fact]
    public void SharedModeTrackGap_KeepsTheVuLiveBecauseTheAppRendersLocally()
    {
        var sut = new RackMediaIndicator(debounce: Debounce);
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        // Spotify skipping to the next track: the endpoint is silent for several seconds while the
        // session stays Playing, but the app rendered to this PC a moment ago -> never exclusive.
        for (int i = 0; i <= 10; i++)
        {
            var state = sut.Observe(now.AddSeconds(i), true, false, peakSilent: true, PlayingLocally());
            Assert.True(state.IsVuActive);
            Assert.False(state.ShowSourceLabel);
            Assert.Equal(string.Empty, state.Label);
        }

        Assert.False(sut.IsExclusive);
    }

    [Fact]
    public void NoLocalOutput_StillShowsTheExclusivePresentation()
    {
        var sut = new RackMediaIndicator(debounce: Debounce);
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        // Spotify Connect on another device (or Roon in exclusive mode): no local output at all.
        sut.Observe(now, true, false, peakSilent: true, PlayingElsewhere());
        var state = sut.Observe(now.AddSeconds(2), true, false, peakSilent: true, PlayingElsewhere());

        Assert.False(state.IsVuActive);
        Assert.True(state.ShowSourceLabel);
        Assert.Equal("SPOTIFY", state.Label);
        Assert.True(sut.IsExclusive);
    }

    [Fact]
    public void LocalOutputLost_StartsTheDebounceAgain()
    {
        var sut = new RackMediaIndicator(debounce: Debounce);
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        sut.Observe(now, true, false, peakSilent: true, PlayingLocally());
        var stillLive = sut.Observe(now.AddSeconds(3), true, false, peakSilent: true, PlayingLocally());
        Assert.True(stillLive.IsVuActive);

        // The app stops rendering locally (e.g. an exclusive-mode player takes over): the normal
        // 2 s debounce applies again before the badge appears.
        sut.Observe(now.AddSeconds(4), true, false, peakSilent: true, PlayingElsewhere());
        var exclusive = sut.Observe(now.AddSeconds(6), true, false, peakSilent: true, PlayingElsewhere());

        Assert.False(exclusive.IsVuActive);
        Assert.True(exclusive.ShowSourceLabel);
    }
}
