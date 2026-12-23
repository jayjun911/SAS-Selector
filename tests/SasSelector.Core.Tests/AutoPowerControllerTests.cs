using SasSelector.Core.Models;
using SasSelector.Core.Services;
using Xunit;

namespace SasSelector.Core.Tests;

public sealed class AutoPowerControllerTests
{
    private static DeviceState StateWith(bool powerOn, int sourceIndex, bool menuLocked = false) => new()
    {
        IsPoweredOn = powerOn,
        SourceIndex = sourceIndex,
        IsHardwareMenuLocked = menuLocked
    };

    [Fact]
    public void Evaluate_SuspendsWhenCurrentSasSourceIsExcluded()
    {
        var now = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        var ctrl = new AutoPowerController(() => now);
        var cfg = new AutoPowerConfig
        {
            AutoOnEnabled = true,
            AutoOffEnabled = true,
            SilenceTimeoutSeconds = 10,
            PlaybackDebounceSeconds = 1
        };
        var excludedSources = new HashSet<int> { 1 }; // Source 2 (LP) is excluded

        // Listening to Source 2 (LP, index 1) while PC is silent for 60s -> MUST NOT turn off!
        var eval1 = ctrl.Evaluate(cfg, StateWith(true, sourceIndex: 1), isOnline: true, isAudioPlaying: false, excludedSources);
        Assert.Equal(AutoPowerStatus.SuspendedExcludedSource, eval1.Status);
        Assert.Equal(AutoPowerCommand.None, eval1.Command);

        now = now.AddSeconds(60);
        var eval2 = ctrl.Evaluate(cfg, StateWith(true, sourceIndex: 1), isOnline: true, isAudioPlaying: false, excludedSources);
        Assert.Equal(AutoPowerStatus.SuspendedExcludedSource, eval2.Status);
        Assert.Equal(AutoPowerCommand.None, eval2.Command);

        // Device OFF on excluded source while PC plays sound -> MUST NOT turn on!
        var eval3 = ctrl.Evaluate(cfg, StateWith(false, sourceIndex: 1), isOnline: true, isAudioPlaying: true, excludedSources);
        Assert.Equal(AutoPowerStatus.SuspendedExcludedSource, eval3.Status);
        Assert.Equal(AutoPowerCommand.None, eval3.Command);
    }

    [Fact]
    public void Evaluate_TurnsOnAfterDebounceAndTurnsOffAfterNSecSilence_OnNonExcludedSource()
    {
        var now = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        var ctrl = new AutoPowerController(() => now);
        var cfg = new AutoPowerConfig
        {
            AutoOnEnabled = true,
            AutoOffEnabled = true,
            SilenceTimeoutSeconds = 30,
            PlaybackDebounceSeconds = 2
        };
        var excludedSources = new HashSet<int> { 1 }; // Source 2 excluded; Source 1 active

        // Audio starts while OFF on Source 1 (index 0) -> waits 2s debounce
        Assert.Equal(AutoPowerCommand.None, ctrl.Evaluate(cfg, StateWith(false, 0), true, true, excludedSources).Command);
        now = now.AddSeconds(1);
        Assert.Equal(AutoPowerCommand.None, ctrl.Evaluate(cfg, StateWith(false, 0), true, true, excludedSources).Command);
        now = now.AddSeconds(1);
        Assert.Equal(AutoPowerCommand.TurnOn, ctrl.Evaluate(cfg, StateWith(false, 0), true, true, excludedSources).Command);

        // Audio stops while ON -> counts down 30s
        var counting = ctrl.Evaluate(cfg, StateWith(true, 0), true, false, excludedSources);
        Assert.Equal(AutoPowerCommand.None, counting.Command);
        Assert.Equal(30, counting.RemainingSilenceSeconds);

        now = now.AddSeconds(29);
        Assert.Equal(1, ctrl.Evaluate(cfg, StateWith(true, 0), true, false, excludedSources).RemainingSilenceSeconds);

        now = now.AddSeconds(1);
        Assert.Equal(AutoPowerCommand.TurnOff, ctrl.Evaluate(cfg, StateWith(true, 0), true, false, excludedSources).Command);
    }

    [Fact]
    public void IsAudioPlaying_UsesMediaSessionForExclusiveModePlayers()
    {
        var cfg = new AutoPowerConfig { KeepAliveOnMediaSession = true };
        var playingRoon = new MediaSessionActivity(true, true, true, true, false, "Roon");
        var pausedRoon = new MediaSessionActivity(true, false, true, true, false, "Roon");

        // Peak meter silent (exclusive mode) but the media session plays -> keep the power on.
        Assert.True(AutoPowerController.IsAudioPlaying(false, playingRoon, cfg));
        Assert.Equal("ROON", playingRoon.SourceLabel);

        // Session paused -> still silence.
        Assert.False(AutoPowerController.IsAudioPlaying(false, pausedRoon, cfg));

        // Peak meter alone is enough (shared mode players).
        Assert.True(AutoPowerController.IsAudioPlaying(true, MediaSessionActivity.Empty, cfg));

        // Option disabled -> media session is ignored.
        var optOut = new AutoPowerConfig { KeepAliveOnMediaSession = false };
        Assert.False(AutoPowerController.IsAudioPlaying(false, playingRoon, optOut));
        Assert.True(AutoPowerController.IsAudioPlaying(true, playingRoon, optOut));
    }

    [Fact]
    public void Evaluate_ReportsMediaSessionAsTheReasonForKeepingPowerOn()
    {
        var now = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);
        var ctrl = new AutoPowerController(() => now);
        var cfg = new AutoPowerConfig { AutoOnEnabled = true, AutoOffEnabled = true, SilenceTimeoutSeconds = 300, PlaybackDebounceSeconds = 1 };
        var excluded = new HashSet<int>();

        // Roon (exclusive) playing while the device is ON: stays on, and the status explains why.
        var on = ctrl.Evaluate(
            cfg, StateWith(true, 0), isOnline: true, isAudioPlaying: true, excluded,
            aliases: null,
            playbackSource: AutoPowerPlaybackSource.MediaSession,
            playbackSourceLabel: "ROON");

        Assert.Equal(AutoPowerStatus.ActivePlaying, on.Status);
        Assert.Equal(AutoPowerCommand.None, on.Command);
        Assert.Contains("ROON", on.StatusMessage);
        Assert.Contains("전원 유지", on.StatusMessage);

        // Device OFF while Roon plays: the same signal turns it on after the debounce.
        var first = ctrl.Evaluate(
            cfg, StateWith(false, 0), true, true, excluded,
            playbackSource: AutoPowerPlaybackSource.MediaSession, playbackSourceLabel: "ROON");
        Assert.Equal(AutoPowerCommand.None, first.Command);
        Assert.Contains("ROON", first.StatusMessage);

        now = now.AddSeconds(1);
        var on2 = ctrl.Evaluate(
            cfg, StateWith(false, 0), true, true, excluded,
            playbackSource: AutoPowerPlaybackSource.MediaSession, playbackSourceLabel: "ROON");
        Assert.Equal(AutoPowerCommand.TurnOn, on2.Command);

        // Peak-meter message stays the generic one.
        var meter = ctrl.Evaluate(cfg, StateWith(true, 0), true, true, excluded,
            playbackSource: AutoPowerPlaybackSource.PeakMeter);
        Assert.Equal("PC 사운드 재생 감지 중 (전원 ON 유지)", meter.StatusMessage);
    }

    [Fact]
    public void Evaluate_LocalTrackGapDoesNotClaimExclusiveMode()
    {
        var now = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        var ctrl = new AutoPowerController(() => now);
        var cfg = new AutoPowerConfig { AutoOnEnabled = true, AutoOffEnabled = true, SilenceTimeoutSeconds = 300, PlaybackDebounceSeconds = 1 };

        // Spotify renders to this PC but is between tracks (meter silent): the power stays on, and the
        // status must not claim that it is keeping it on for an exclusive-mode player.
        var eval = ctrl.Evaluate(
            cfg, StateWith(true, 0), isOnline: true, isAudioPlaying: true, new HashSet<int>(),
            playbackSource: AutoPowerPlaybackSource.MediaSessionLocal,
            playbackSourceLabel: "SPOTIFY");

        Assert.Equal(AutoPowerStatus.ActivePlaying, eval.Status);
        Assert.Contains("SPOTIFY", eval.StatusMessage);
        Assert.Contains("구간 무음", eval.StatusMessage);
        Assert.DoesNotContain("독점", eval.StatusMessage);
    }

    [Fact]
    public void AutoPowerConfig_KeepAliveOnMediaSessionDefaultsOnAndIsCloned()
    {
        var cfg = new AutoPowerConfig();
        Assert.True(cfg.KeepAliveOnMediaSession);

        cfg.KeepAliveOnMediaSession = false;
        Assert.False(cfg.Clone().KeepAliveOnMediaSession);
    }

    [Fact]
    public void NotifyManualPowerOff_SuppressesImmediateTurnOnWhileAudioStillPlays()
    {
        var now = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        var ctrl = new AutoPowerController(() => now);
        var cfg = new AutoPowerConfig { AutoOnEnabled = true, AutoOffEnabled = true, PlaybackDebounceSeconds = 1, ManualOffCooldownSeconds = 30 };
        var excludedSources = new HashSet<int>();

        ctrl.NotifyManualPowerOff(cfg);

        // Even past cooldown, remains paused until silence resets latch
        now = now.AddSeconds(45);
        var eval = ctrl.Evaluate(cfg, StateWith(false, 0), true, isAudioPlaying: true, excludedSources);
        Assert.Equal(AutoPowerStatus.ManualOffCooldown, eval.Status);
        Assert.Equal(AutoPowerCommand.None, eval.Command);

        // Silence clears latch, then new playback triggers TurnOn
        ctrl.Evaluate(cfg, StateWith(false, 0), true, isAudioPlaying: false, excludedSources);
        ctrl.Evaluate(cfg, StateWith(false, 0), true, isAudioPlaying: true, excludedSources);
        now = now.AddSeconds(2);
        Assert.Equal(AutoPowerCommand.TurnOn, ctrl.Evaluate(cfg, StateWith(false, 0), true, isAudioPlaying: true, excludedSources).Command);
    }

    [Fact]
    public void Evaluate_OnlyAutoOffEnabled_NeverTurnsOn_ButTurnsOffAfterSilence()
    {
        var now = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
        var ctrl = new AutoPowerController(() => now);
        var cfg = new AutoPowerConfig
        {
            AutoOffEnabled = true,
            SilenceTimeoutSeconds = 20,
            PlaybackDebounceSeconds = 1
        };
        var excluded = new HashSet<int>();

        // Device OFF while audio plays: Auto ON is disabled -> stays off.
        for (int i = 0; i < 5; i++)
        {
            var off = ctrl.Evaluate(cfg, StateWith(false, 0), true, isAudioPlaying: true, excluded);
            Assert.Equal(AutoPowerStatus.AutoOnDisabled, off.Status);
            Assert.Equal(AutoPowerCommand.None, off.Command);
            now = now.AddSeconds(1);
        }

        // Device ON while silent: Auto OFF still counts down and turns off.
        var counting = ctrl.Evaluate(cfg, StateWith(true, 0), true, isAudioPlaying: false, excluded);
        Assert.Equal(AutoPowerCommand.None, counting.Command);
        Assert.Equal(20, counting.RemainingSilenceSeconds);

        now = now.AddSeconds(20);
        Assert.Equal(AutoPowerCommand.TurnOff, ctrl.Evaluate(cfg, StateWith(true, 0), true, isAudioPlaying: false, excluded).Command);
    }

    [Fact]
    public void Evaluate_OnlyAutoOnEnabled_TurnsOnAfterDebounce_ButNeverTurnsOff()
    {
        var now = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
        var ctrl = new AutoPowerController(() => now);
        var cfg = new AutoPowerConfig
        {
            AutoOnEnabled = true,
            SilenceTimeoutSeconds = 10,
            PlaybackDebounceSeconds = 2
        };
        var excluded = new HashSet<int>();

        // Device ON through a long silence: Auto OFF is disabled -> never turns off.
        ctrl.Evaluate(cfg, StateWith(true, 0), true, isAudioPlaying: false, excluded);
        now = now.AddSeconds(600);
        var silent = ctrl.Evaluate(cfg, StateWith(true, 0), true, isAudioPlaying: false, excluded);
        Assert.Equal(AutoPowerStatus.AutoOffDisabled, silent.Status);
        Assert.Equal(AutoPowerCommand.None, silent.Command);
        Assert.Equal(0, silent.RemainingSilenceSeconds);

        // Device OFF while audio plays: Auto ON debounces, then turns on.
        Assert.Equal(AutoPowerCommand.None, ctrl.Evaluate(cfg, StateWith(false, 0), true, true, excluded).Command);
        now = now.AddSeconds(1);
        var waiting = ctrl.Evaluate(cfg, StateWith(false, 0), true, true, excluded);
        Assert.Equal(AutoPowerStatus.WaitingPlaybackDebounce, waiting.Status);
        Assert.Equal(AutoPowerCommand.None, waiting.Command);
        Assert.Contains("1초 후", waiting.StatusMessage);
        now = now.AddSeconds(1);
        Assert.Equal(AutoPowerCommand.TurnOn, ctrl.Evaluate(cfg, StateWith(false, 0), true, true, excluded).Command);
    }

    [Fact]
    public void Evaluate_BothDisabled_ReturnsDisabled()
    {
        var now = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
        var ctrl = new AutoPowerController(() => now);
        var cfg = new AutoPowerConfig { AutoOnEnabled = false, AutoOffEnabled = false };
        var excluded = new HashSet<int>();

        var on = ctrl.Evaluate(cfg, StateWith(false, 0), true, isAudioPlaying: true, excluded);
        Assert.Equal(AutoPowerStatus.Disabled, on.Status);
        Assert.Equal(AutoPowerCommand.None, on.Command);
        Assert.Equal("자동 전원 비활성", on.StatusMessage);

        now = now.AddSeconds(3600);
        var off = ctrl.Evaluate(cfg, StateWith(true, 0), true, isAudioPlaying: false, excluded);
        Assert.Equal(AutoPowerStatus.Disabled, off.Status);
        Assert.Equal(AutoPowerCommand.None, off.Command);
    }

    [Fact]
    public void Evaluate_LongDebounceIgnoresShortFalsePositiveSounds()
    {
        var now = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
        var ctrl = new AutoPowerController(() => now);
        var cfg = new AutoPowerConfig
        {
            AutoOnEnabled = true,
            AutoOffEnabled = true,
            SilenceTimeoutSeconds = 60,
            PlaybackDebounceSeconds = 5
        };
        var excluded = new HashSet<int>();

        // A 1 second notification chime while the device is OFF must not turn the power on.
        Assert.Equal(AutoPowerCommand.None, ctrl.Evaluate(cfg, StateWith(false, 0), true, true, excluded).Command);
        now = now.AddSeconds(1);
        Assert.Equal(AutoPowerCommand.None, ctrl.Evaluate(cfg, StateWith(false, 0), true, true, excluded).Command);
        // Chime ends -> the debounce timer resets.
        Assert.Equal(AutoPowerCommand.None, ctrl.Evaluate(cfg, StateWith(false, 0), true, false, excluded).Command);

        // Sustained playback for 5 seconds does turn the power on.
        Assert.Equal(AutoPowerCommand.None, ctrl.Evaluate(cfg, StateWith(false, 0), true, true, excluded).Command);
        now = now.AddSeconds(4);
        Assert.Equal(AutoPowerCommand.None, ctrl.Evaluate(cfg, StateWith(false, 0), true, true, excluded).Command);
        now = now.AddSeconds(1);
        Assert.Equal(AutoPowerCommand.TurnOn, ctrl.Evaluate(cfg, StateWith(false, 0), true, true, excluded).Command);
    }

    [Fact]
    public void AutoPowerConfig_CloneCopiesSplitFlagsAndDebounce()
    {
        var cfg = new AutoPowerConfig
        {
            AutoOnEnabled = true,
            AutoOffEnabled = false,
            PlaybackDebounceSeconds = 7
        };

        var clone = cfg.Clone();
        Assert.True(clone.AutoOnEnabled);
        Assert.False(clone.AutoOffEnabled);
        Assert.Equal(7, clone.PlaybackDebounceSeconds);
        Assert.True(clone.IsEnabled);
    }
}
