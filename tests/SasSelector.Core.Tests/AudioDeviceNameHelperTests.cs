using SasSelector.Core.Models;
using Xunit;

namespace SasSelector.Core.Tests;

public sealed class AudioDeviceNameHelperTests
{
    private const string BaseName = "Speakers (Game-Audeze Maxwell2 ANC)";

    [Fact]
    public void StripMissingSuffix_RemovesAccumulatedMarkers()
    {
        var polluted = BaseName
            + AudioDeviceNameHelper.MissingSuffix
            + AudioDeviceNameHelper.MissingSuffix
            + AudioDeviceNameHelper.MissingSuffix;

        Assert.Equal(BaseName, AudioDeviceNameHelper.StripMissingSuffix(polluted));
        Assert.Equal(BaseName, AudioDeviceNameHelper.StripMissingSuffix(BaseName));
        Assert.Equal(BaseName, AudioDeviceNameHelper.StripMissingSuffix($"  {BaseName}  "));
        Assert.Null(AudioDeviceNameHelper.StripMissingSuffix(null));
        Assert.Equal(string.Empty, AudioDeviceNameHelper.StripMissingSuffix("   "));
    }

    [Fact]
    public void AppConfigNormalize_HealsDeviceNamesSavedWithTheUiMarker()
    {
        var cfg = new AppConfig
        {
            Profiles =
            [
                new SoundChainProfile
                {
                    Name = "Polluted",
                    PlaybackDeviceId = "dev-pb",
                    PlaybackDeviceName = BaseName + AudioDeviceNameHelper.MissingSuffix + AudioDeviceNameHelper.MissingSuffix,
                    CommunicationRecordingDeviceId = "dev-rec",
                    CommunicationRecordingDeviceName = "Microphone (Chat-Audeze Maxwell2 ANC)" + AudioDeviceNameHelper.MissingSuffix
                }
            ],
            EventTriggers =
            [
                new EventTriggerRule
                {
                    Name = "Rule",
                    TriggerKind = EventTriggerKind.WindowsPlaybackChanged,
                    TargetDeviceId = "dev-pb",
                    TargetDeviceName = BaseName + AudioDeviceNameHelper.MissingSuffix,
                    Actions =
                    [
                        new EventActionItem
                        {
                            Kind = EventActionKind.SwitchWindowsPlayback,
                            DeviceId = "dev-pb",
                            DeviceName = BaseName + AudioDeviceNameHelper.MissingSuffix
                        }
                    ]
                }
            ]
        };

        cfg.Normalize();

        Assert.Equal(BaseName, cfg.Profiles[0].PlaybackDeviceName);
        Assert.Equal("Microphone (Chat-Audeze Maxwell2 ANC)", cfg.Profiles[0].CommunicationRecordingDeviceName);
        Assert.Equal(BaseName, cfg.EventTriggers[0].TargetDeviceName);
        Assert.Equal(BaseName, cfg.EventTriggers[0].Actions[0].DeviceName);
        Assert.Equal("dev-pb", cfg.Profiles[0].PlaybackDeviceId);
    }
}