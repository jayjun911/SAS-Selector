using SasSelector.Core.Models;
using Xunit;

namespace SasSelector.Core.Tests;

/// <summary>
/// "Does this profile still describe the hardware / Windows endpoints?" - the rule that turns the
/// MORE drawer's profile lamps off when the chain is changed outside the profile (lamp click,
/// trigger rule, front panel, another client, Windows device switch).
/// </summary>
public sealed class SoundChainProfileTests
{
    private static PortAliases UsedAliases() => new()
    {
        Sources = ["PC DAC", "LP", "Streamer"],
        Amps = ["Amp 1", "Amp 2", "Amp 3"],
        Speakers = ["Spk A", "Spk B", "Spk C"]
    };

    private static DeviceState State(
        int src = 0,
        int amp = 0,
        int spk = 0,
        bool powered = true,
        bool locked = false,
        bool sub = false,
        bool v333 = true,
        OperatingMode mode = OperatingMode.Select) => new()
    {
        IsPoweredOn = powered,
        IsHardwareMenuLocked = locked,
        SourceIndex = src,
        AmpIndex = amp,
        SpeakerIndex = spk,
        IsSubwooferOn = sub,
        IsV333 = v333,
        Mode = mode
    };

    [Fact]
    public void MatchesHardwareState_ComparesEverySpecifiedPort()
    {
        var profile = new SoundChainProfile
        {
            SasSourceIndex = 1,
            SasAmpIndex = 2,
            SasSpeakerIndex = 1,
            SasSubwoofer = false
        };

        Assert.True(profile.MatchesHardwareState(State(src: 1, amp: 2, spk: 1), UsedAliases()));

        Assert.False(profile.MatchesHardwareState(State(src: 0, amp: 2, spk: 1), UsedAliases()));
        Assert.False(profile.MatchesHardwareState(State(src: 1, amp: 0, spk: 1), UsedAliases()));
        Assert.False(profile.MatchesHardwareState(State(src: 1, amp: 2, spk: 0), UsedAliases()));
        Assert.False(profile.MatchesHardwareState(State(src: 1, amp: 2, spk: 1, sub: true), UsedAliases()));
    }

    [Fact]
    public void MatchesHardwareState_IgnoresUnspecifiedAndUnusedPorts()
    {
        // Only the amp is pinned: a different source/speaker must not clear the profile.
        var ampOnly = new SoundChainProfile { SasAmpIndex = 1 };
        Assert.True(ampOnly.MatchesHardwareState(State(src: 2, amp: 1, spk: 2), UsedAliases()));

        // Ports the applier skips ("미사용") are never judged.
        var unused = new SoundChainProfile { SasSourceIndex = 1, SasAmpIndex = 2, SasSpeakerIndex = 2 };
        var aliases = new PortAliases
        {
            Sources = ["PC", "미사용", "LP"],
            Amps = ["A1", "A2", "미사용"],
            Speakers = ["A", "B", "(미사용)"]
        };

        Assert.True(unused.MatchesHardwareState(State(src: 0, amp: 0, spk: 0), aliases));
    }

    [Fact]
    public void MatchesHardwareState_HandlesTheV333SubwooferLockAndNonV333Hardware()
    {
        // Sub ON permanently feeds SPK C, so the applier skips it - the profile must not judge it.
        var subOn = new SoundChainProfile { SasSubwoofer = true, SasSpeakerIndex = 2 };
        Assert.True(subOn.MatchesHardwareState(State(spk: 0, sub: true, v333: true), UsedAliases()));
        Assert.False(subOn.MatchesHardwareState(State(spk: 0, sub: false, v333: true), UsedAliases()));

        // Non-V333 hardware has no subwoofer mode: the profile's subwoofer target is not applicable.
        var nonV333 = new SoundChainProfile { SasSubwoofer = true };
        Assert.True(nonV333.MatchesHardwareState(State(sub: false, v333: false), UsedAliases()));
    }

    [Fact]
    public void MatchesHardwareState_IgnoresBypassAndPoweredOffOrLockedDevices()
    {
        var sourceProfile = new SoundChainProfile { SasSourceIndex = 1 };

        Assert.False(sourceProfile.MatchesHardwareState(State(src: 0), UsedAliases()));
        Assert.True(sourceProfile.MatchesHardwareState(State(src: 0, mode: OperatingMode.Bypass), UsedAliases()));
        Assert.True(sourceProfile.MatchesHardwareState(State(src: 0, powered: false), UsedAliases()));
        Assert.True(sourceProfile.MatchesHardwareState(State(src: 0, locked: true), UsedAliases()));
    }

    [Fact]
    public void MatchesWindowsEndpoints_ComparesOnlyTheDevicesTheProfileSets()
    {
        var profile = new SoundChainProfile
        {
            PlaybackDeviceId = "pb-a",
            CommunicationRecordingDeviceId = "rec-b"
        };

        Assert.True(profile.MatchesWindowsEndpoints("PB-A", "rec-any", "comm-any", "REC-B"));
        Assert.False(profile.MatchesWindowsEndpoints("pb-x", "rec-any", "comm-any", "rec-b"));
        Assert.False(profile.MatchesWindowsEndpoints("pb-a", "rec-any", "comm-any", "rec-x"));

        // An unreadable endpoint (null) is "cannot judge", not a mismatch.
        Assert.True(profile.MatchesWindowsEndpoints(null, "rec-any", "comm-any", null));

        // Nothing pinned -> everything matches (the profile only applies S.A.S ports / APO).
        Assert.True(new SoundChainProfile().MatchesWindowsEndpoints(null, null, null, null));
    }
}
