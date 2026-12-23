using SasSelector.Core.Models;
using SasSelector.Core.Services;
using Xunit;

namespace SasSelector.Core.Tests;

public sealed class RadioMixCurveTests
{
    [Fact]
    public void Locked_IsPureBroadcast()
    {
        var mix = RadioMixCurve.ForDistance(0.0);
        Assert.Equal(1.0, mix.BroadcastGain);
        Assert.Equal(0.0, mix.NoiseGain);
        Assert.Equal(1.0, mix.SideGain);
        Assert.True(mix.Locked);
    }

    [Fact]
    public void FarOff_IsNoiseOnly()
    {
        var mix = RadioMixCurve.ForDistance(0.35);
        Assert.Equal(0.0, mix.BroadcastGain, 3);
        Assert.Equal(1.0, mix.NoiseGain, 3);
        Assert.Equal(0.0, mix.SideGain, 3);
        Assert.False(mix.Locked);
    }

    [Fact]
    public void MidDistance_MixesAndNarrows()
    {
        var mix = RadioMixCurve.ForDistance(0.15);
        Assert.InRange(mix.BroadcastGain, 0.3, 0.9);
        Assert.Equal(1.0, mix.NoiseGain, 3);
        Assert.Equal(0.0, mix.SideGain, 3);
        Assert.Equal(4000.0, mix.LowpassHz, 0);
    }

    [Fact]
    public void CurveIsMonotonic()
    {
        double previousBroadcast = double.MaxValue;
        double previousNoise = double.MinValue;
        for (double d = 0.0; d <= 0.4; d += 0.01)
        {
            var mix = RadioMixCurve.ForDistance(d);
            Assert.True(mix.BroadcastGain <= previousBroadcast + 1e-9);
            Assert.True(mix.NoiseGain >= previousNoise - 1e-9);
            previousBroadcast = mix.BroadcastGain;
            previousNoise = mix.NoiseGain;
        }
    }
}

public sealed class RadioTuningTests
{
    private static IReadOnlyList<RadioStation> Stations() => RadioStationDefaults.Create();

    [Fact]
    public void LockHysteresis()
    {
        var tuning = new RadioTuning(Stations(), 93.1);
        Assert.True(tuning.Locked);

        tuning.TuneTo(93.17, 0);          // 0.07 off: inside release band
        Assert.True(tuning.Locked);

        tuning.TuneTo(93.25, 100);        // 0.15 off: released
        Assert.False(tuning.Locked);

        tuning.TuneTo(93.17, 200);        // back to 0.07: not enough to re-lock
        Assert.False(tuning.Locked);

        tuning.TuneTo(93.13, 300);        // 0.03: re-lock
        Assert.True(tuning.Locked);
    }

    [Fact]
    public void CandidateNeedsDwell()
    {
        var tuning = new RadioTuning(Stations(), 93.1);
        Assert.Equal(93.1, tuning.StreamCandidate!.Frequency);

        tuning.TuneTo(93.9, 1000);        // candidate changes, dwell starts
        Assert.Equal(93.1, tuning.StreamCandidate!.Frequency);

        tuning.TuneTo(93.9, 1100);        // 100 ms < 250 ms dwell
        Assert.Equal(93.1, tuning.StreamCandidate!.Frequency);

        tuning.TuneTo(93.9, 1300);        // dwell satisfied
        Assert.Equal(93.9, tuning.StreamCandidate!.Frequency);
    }

    [Fact]
    public void SnapBypassesDwell()
    {
        var stations = Stations();
        var tuning = new RadioTuning(stations, 93.1);
        tuning.SnapTo(stations.First(s => s.Frequency == 107.7));
        Assert.Equal(107.7, tuning.Frequency);
        Assert.True(tuning.Locked);
        Assert.Equal(107.7, tuning.StreamCandidate!.Frequency);
    }

    [Fact]
    public void FrequencyClampsToBand()
    {
        var tuning = new RadioTuning(Stations(), 93.1);
        tuning.TuneTo(80.0, 0);
        Assert.Equal(RadioTuning.MinMHz, tuning.Frequency);
        tuning.TuneTo(120.0, 0);
        Assert.Equal(RadioTuning.MaxMHz, tuning.Frequency);
    }
}

public sealed class RadioStationCatalogTests
{
    [Fact]
    public void ValidateDropsBadEntries()
    {
        var stations = new[]
        {
            new RadioStation { Frequency = 93.1, Name = "KBS Classic FM", Resolver = "kbs:24" },
            new RadioStation { Frequency = 93.1, Name = "Duplicate", Url = "https://example.com/a.m3u8" },
            new RadioStation { Frequency = 50.0, Name = "Out of band", Url = "https://example.com/b.m3u8" },
            new RadioStation { Frequency = 95.1, Name = "No source" },
            new RadioStation { Frequency = 96.1, Name = "Bad resolver", Resolver = "nope:1" },
            new RadioStation { Frequency = 97.1, Name = "Bad scheme", Url = "ftp://example.com/c" },
            new RadioStation { Frequency = 98.1, Name = "CBS 표준FM", Url = "https://example.com/d.m3u8" },
        };

        var valid = RadioStationCatalog.Validate(stations);

        Assert.Equal(2, valid.Count);
        Assert.Equal("KBS Classic FM", valid[0].Name);
        Assert.Equal("CBS 표준FM", valid[1].Name);
    }

    [Fact]
    public void DefaultsAreValidAndWithinLimit()
    {
        var defaults = RadioStationDefaults.Create();
        Assert.InRange(defaults.Count, 1, 10);
        Assert.Equal(defaults.Count, RadioStationCatalog.Validate(defaults).Count);
    }

    [Fact]
    public void MissingFileSeedsDefaults()
    {
        var dir = Directory.CreateTempSubdirectory("sas-radio-test");
        try
        {
            var path = Path.Combine(dir.FullName, "stations.json");
            var catalog = new RadioStationCatalog(path);
            var loaded = catalog.Load();
            Assert.Equal(RadioStationDefaults.Create().Count, loaded.Count);
            Assert.True(File.Exists(path));

            // Second load reads the seeded file back.
            var reloaded = new RadioStationCatalog(path).Load();
            Assert.Equal(loaded.Count, reloaded.Count);
            Assert.Equal(93.1, reloaded.First(s => s.Name.Contains("Classic")).Frequency);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void CorruptFileFallsBackToDefaults()
    {
        var dir = Directory.CreateTempSubdirectory("sas-radio-test");
        try
        {
            var path = Path.Combine(dir.FullName, "stations.json");
            File.WriteAllText(path, "{ not json");
            var loaded = new RadioStationCatalog(path).Load();
            Assert.Equal(RadioStationDefaults.Create().Count, loaded.Count);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
