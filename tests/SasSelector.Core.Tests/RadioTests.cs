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
    private static IReadOnlyList<RadioStation> Stations() =>
    [
        new() { Frequency = 89.1, Name = "KBS Cool FM", Resolver = "kbs:25" },
        new() { Frequency = 91.9, Name = "MBC FM4U", Resolver = "mbc:mfm" },
        new() { Frequency = 93.1, Name = "KBS Classic FM", Resolver = "kbs:24" },
        new() { Frequency = 93.9, Name = "CBS 음악FM", Url = "https://example.com/cbs.m3u8" },
        new() { Frequency = 97.3, Name = "KBS 1Radio", Resolver = "kbs:21" },
        new() { Frequency = 103.5, Name = "SBS Love FM", Resolver = "sbs:lovepc/lovefm" },
        new() { Frequency = 107.7, Name = "SBS Power FM", Resolver = "sbs:powerpc/powerfm" },
    ];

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
    public void BundledKoreanLibrary_MatchLegacyDefaults()
    {
        var dir = Directory.CreateTempSubdirectory("sas-radio-test");
        try
        {
            var catalog = new RadioStationCatalog(Path.Combine(dir.FullName, "radio"));
            var file = catalog.LoadFile();

            var korean = file.Countries.Single(c => c.Id == "kr");
            Assert.Equal("대한민국", korean.Name);

            var stations = file.Stations.Where(s => s.Region == "kr").ToList();
            Assert.Equal(16, stations.Count);
            Assert.Equal(16, RadioStationCatalog.Validate(stations).Count);

            var cool = stations.Single(s => s.Frequency == 89.1);
            Assert.Equal("KBS Cool FM", cool.Name);
            Assert.Equal("kbs:25", cool.Resolver);
            Assert.Equal("CBS 음악FM", stations.Single(s => s.Frequency == 93.9).Name);
            Assert.Equal("YTN 라디오", stations.Single(s => s.Frequency == 94.5).Name);
            Assert.Equal("107.7", stations.Single(s => s.Frequency == 107.7).Id);

            string[] expectedFavorites = ["89.1", "91.9", "93.1", "93.9", "94.5", "95.9", "97.3", "98.1", "103.5", "107.7"];
            Assert.Equal(expectedFavorites, file.DefaultFavorites["kr"].Take(10).ToArray());

            // Foreign countries are bundled as internet-only station lists with 10 default favorites.
            foreach (var id in new[] { "us", "jp", "gb", "de", "fr" })
            {
                Assert.Equal(12, file.Stations.Count(s => s.Region == id));
                Assert.Equal(10, file.DefaultFavorites[id].Count(f => f.Length > 0));
            }
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void MissingUserOverlay_FallsBackToBundledWithoutWriting()
    {
        var dir = Directory.CreateTempSubdirectory("sas-radio-test");
        try
        {
            var catalog = new RadioStationCatalog(Path.Combine(dir.FullName, "radio"));
            var loaded = catalog.Load();
            Assert.Equal(16, loaded.Count(s => s.Region == "kr"));
            Assert.False(File.Exists(catalog.UserCountriesPath));

            var reloaded = new RadioStationCatalog(catalog.UserRoot).Load();
            Assert.Equal(loaded.Count, reloaded.Count);
            Assert.Equal(93.1, reloaded.First(s => s.Name.Contains("Classic")).Frequency);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void CorruptUserOverlay_FallsBackToBundled()
    {
        var dir = Directory.CreateTempSubdirectory("sas-radio-test");
        try
        {
            var catalog = new RadioStationCatalog(Path.Combine(dir.FullName, "radio"));
            Directory.CreateDirectory(Path.GetDirectoryName(catalog.UserStationsPath("kr"))!);
            File.WriteAllText(catalog.UserStationsPath("kr"), "{ not json");
            var loaded = catalog.Load();
            Assert.Equal(16, loaded.Count(s => s.Region == "kr"));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}


public sealed class RadioSeekTests
{
    private static List<RadioStation> Stations() =>
    [
        new() { Id = "89.1", Frequency = 89.1, Name = "Cool FM", Url = "https://example.com/891" },
        new() { Id = "91.9", Frequency = 91.9, Name = "FM4U", Url = "https://example.com/919" },
        new() { Id = "93.1", Frequency = 93.1, Name = "Classic FM", Url = "https://example.com/931" },
        new() { Id = "93.9", Frequency = 93.9, Name = "CBS", Url = "https://example.com/939" },
    ];

    [Fact]
    public void SeekFromLockedStation_MovesToNeighbour()
    {
        Assert.Equal("93.9", RadioSeek.Next(Stations(), 93.1, +1)?.Id);
        Assert.Equal("91.9", RadioSeek.Next(Stations(), 93.1, -1)?.Id);
    }

    [Fact]
    public void SeekBetweenStations_FindsNearestInDirection()
    {
        Assert.Equal("93.9", RadioSeek.Next(Stations(), 93.5, +1)?.Id);
        Assert.Equal("93.1", RadioSeek.Next(Stations(), 93.5, -1)?.Id);
    }

    [Fact]
    public void SeekAtBandEdge_ReturnsNullNoWrap()
    {
        Assert.Null(RadioSeek.Next(Stations(), 93.9, +1));
        Assert.Null(RadioSeek.Next(Stations(), 89.1, -1));
    }

    [Fact]
    public void SeekIgnoresInternetOnlyStations()
    {
        var webOnly = new List<RadioStation>
        {
            new() { Id = "i101", Frequency = 0, Name = "Web", Url = "https://example.com/web" },
        };
        Assert.Null(RadioSeek.Next(webOnly, 93.1, +1));
        Assert.Null(RadioSeek.Next(webOnly, 93.1, -1));
    }

    [Fact]
    public void AssignCandidate_WithinOneStepOnly()
    {
        Assert.Equal("93.1", RadioSeek.AssignCandidate(Stations(), 93.2)?.Id);
        Assert.Equal("93.1", RadioSeek.AssignCandidate(Stations(), 93.0)?.Id);
        Assert.Null(RadioSeek.AssignCandidate(Stations(), 93.5));
    }
}

public sealed class FavoriteAssignTests
{
    private static List<string> Presets() => ["89.1", "", "93.1", "", "", "", "", "", "", ""];

    [Fact]
    public void NoStation_WhenCandidateMissing()
    {
        var d = FavoriteAssign.Decide(Presets(), 2, null);
        Assert.Equal(FavoriteAssignKind.NoStation, d.Kind);
    }

    [Fact]
    public void AlreadyInSlot_WhenSameStation()
    {
        var d = FavoriteAssign.Decide(Presets(), 1, "89.1");
        Assert.Equal(FavoriteAssignKind.AlreadyInSlot, d.Kind);
    }

    [Fact]
    public void Move_WhenStationInAnotherSlotAndTargetEmpty()
    {
        var d = FavoriteAssign.Decide(Presets(), 2, "89.1");
        Assert.Equal(FavoriteAssignKind.Move, d.Kind);
        Assert.Equal(1, d.ExistingSlot);
        var applied = FavoriteAssign.Apply(Presets(), 2, "89.1", d);
        Assert.Equal("", applied[0]);
        Assert.Equal("89.1", applied[1]);
    }

    [Fact]
    public void Overwrite_WhenTargetOccupied()
    {
        var d = FavoriteAssign.Decide(Presets(), 3, "91.9");
        Assert.Equal(FavoriteAssignKind.Overwrite, d.Kind);
        Assert.Equal("93.1", d.OccupantId);
    }

    [Fact]
    public void MoveAndOverwrite_WhenBoth()
    {
        var d = FavoriteAssign.Decide(Presets(), 3, "89.1");
        Assert.Equal(FavoriteAssignKind.MoveAndOverwrite, d.Kind);
        var applied = FavoriteAssign.Apply(Presets(), 3, "89.1", d);
        Assert.Equal("", applied[0]);
        Assert.Equal("89.1", applied[2]);
    }

    [Fact]
    public void Save_WhenEmptySlot()
    {
        var d = FavoriteAssign.Decide(Presets(), 2, "91.9");
        Assert.Equal(FavoriteAssignKind.Save, d.Kind);
    }
}
