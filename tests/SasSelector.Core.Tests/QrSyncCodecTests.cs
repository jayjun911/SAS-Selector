using SasSelector.Core.Models;
using SasSelector.Core.Services;
using Xunit;

namespace SasSelector.Core.Tests;

public sealed class QrSyncCodecTests
{
    [Fact]
    public void EncodeAndDecode_RoundTripsHostAliasesAndProfiles()
    {
        var aliases = new PortAliases
        {
            Sources = ["PC DAC", "LP Phono", "CD Transport"],
            Amps = ["Tube Amp", "Solid Amp", "Sub Amp"],
            Speakers = ["Main B&W", "Nearfield", ""]
        };

        var profiles = new List<SoundChainProfile>
        {
            new()
            {
                Name = "Warm Tube Chain",
                SasSourceIndex = 0,
                SasAmpIndex = 0,
                SasSpeakerIndex = 1,
                SasSubwoofer = false
            },
            new()
            {
                Name = "Sub Theater",
                SasSourceIndex = 2,
                SasAmpIndex = 1,
                SasSpeakerIndex = 0,
                SasSubwoofer = true
            }
        };

        var encoded = QrSyncCodec.Encode("192.0.2.50", 8080, aliases, profiles);

        Assert.StartsWith(QrSyncCodec.Prefix, encoded);
        Assert.True(QrSyncCodec.TryDecode(encoded, out var decoded));
        Assert.NotNull(decoded);
        Assert.Equal("192.0.2.50", decoded.Host);
        Assert.Equal(8080, decoded.Port);
        Assert.Equal(["PC DAC", "LP Phono", "CD Transport"], decoded.Aliases!.Sources);
        Assert.Equal(["Tube Amp", "Solid Amp", "Sub Amp"], decoded.Aliases.Amps);
        Assert.Equal(["Main B&W", "Nearfield", ""], decoded.Aliases.Speakers);
        Assert.Equal(2, decoded.Profiles.Count);
        Assert.Equal("Warm Tube Chain", decoded.Profiles[0].Name);
        Assert.Equal(1, decoded.Profiles[0].SasSpeakerIndex);
        Assert.True(decoded.Profiles[1].SasSubwoofer);
    }

    [Fact]
    public void TryDecode_SupportsDesktopAppConfigJsonFormat()
    {
        const string desktopJson = """
        {
          "deviceHost": "192.0.2.99",
          "devicePort": 80,
          "portAliases": {
            "sources": ["Streamer", "", ""],
            "amps": ["HA300", "", ""],
            "speakers": ["Lowther", "", ""]
          },
          "profiles": [
            {
              "name": "Morning Jazz",
              "sasSourceIndex": 0,
              "sasAmpIndex": 0,
              "sasSpeakerIndex": 0,
              "sasSubwoofer": false
            }
          ]
        }
        """;

        Assert.True(QrSyncCodec.TryDecode(desktopJson, out var decoded));
        Assert.NotNull(decoded);
        Assert.Equal("192.0.2.99", decoded.Host);
        Assert.Equal(80, decoded.Port);
        Assert.Equal("Streamer", decoded.Aliases!.Sources[0]);
        Assert.Single(decoded.Profiles);
        Assert.Equal("Morning Jazz", decoded.Profiles[0].Name);
    }

    [Fact]
    public void TryDecode_RejectsInvalidPayload()
    {
        Assert.False(QrSyncCodec.TryDecode("", out _));
        Assert.False(QrSyncCodec.TryDecode("SASQR1:not-valid-base64!", out _));
        Assert.False(QrSyncCodec.TryDecode("https://example.com", out _));
    }
}
