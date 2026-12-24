using System.IO;
using SasSelector.Core.Models;
using SasSelector.Core.Services;
using Xunit;

namespace SasSelector.Core.Tests;

public sealed class RadioCountryTests
{
    private static RadioStationCatalog NewCatalog(out DirectoryInfo dir)
    {
        dir = Directory.CreateTempSubdirectory("sas-radio-test");
        return new RadioStationCatalog(Path.Combine(dir.FullName, "radio"));
    }

    [Fact]
    public void Validate_AllowsInternetOnly_AndPerRegionDuplicates()
    {
        var list = new[]
        {
            new RadioStation { Frequency = 93.1, Name = "KR A", Url = "https://a/x.m3u8", Region = "kr" },
            new RadioStation { Frequency = 93.1, Name = "KR DUP", Url = "https://a/y.m3u8", Region = "kr" },
            new RadioStation { Frequency = 93.1, Name = "US A", Url = "https://a/z.m3u8", Region = "us" },
            new RadioStation { Frequency = 0, Name = "Web Only", Url = "https://a/web.m3u8", Region = "us" },
            new RadioStation { Frequency = 50.0, Name = "Bad", Url = "https://a/bad.m3u8", Region = "kr" },
        };
        var valid = RadioStationCatalog.Validate(list);
        Assert.Equal(3, valid.Count);
        var web = Assert.Single(valid, s => s.Name == "Web Only");
        Assert.False(web.HasFrequency);
        Assert.Equal("i1", web.Id);
    }

    [Fact]
    public void SaveFile_RoundTripsCountries_AndBackfillsIds()
    {
        var catalog = NewCatalog(out var dir);
        try
        {
            catalog.SaveFile(new RadioStationsFile
            {
                Countries =
                [
                    new RadioCountry { Id = "kr", Name = "대한민국" },
                    new RadioCountry { Id = "us", Name = "미국" },
                ],
                Stations =
                [
                    new RadioStation { Frequency = 93.1, Name = "KBS Classic FM", Url = "https://x/a.m3u8", Region = "kr" },
                    new RadioStation { Frequency = 0, Name = "Web FM", Url = "https://x/web.m3u8", Region = "us" },
                ],
            });

            var loaded = new RadioStationCatalog(catalog.UserRoot).LoadFile();
            Assert.Contains(loaded.Countries, c => c.Id == "kr" && c.Name == "대한민국");
            Assert.Contains(loaded.Countries, c => c.Id == "us" && c.Name == "미국");
            Assert.Equal("93.1", loaded.Stations.Single(s => s.Name == "KBS Classic FM").Id);
            Assert.Equal("i1", loaded.Stations.Single(s => s.Name == "Web FM").Id);
            Assert.True(File.Exists(catalog.UserStationsPath("kr")));
            Assert.True(File.Exists(catalog.UserStationsPath("us")));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void ResetCountry_RestoresBundledStations_AndDropsUserOverlay()
    {
        var catalog = NewCatalog(out var dir);
        try
        {
            var file = catalog.LoadFile();
            var krStations = file.Stations.Where(s => s.Region == "kr").ToList();
            Assert.Equal(16, krStations.Count);

            file.Stations.Add(new RadioStation
            {
                Id = "i1", Frequency = 0, Name = "Extra Web", Url = "https://example.com/web", Region = "kr",
            });
            catalog.SaveFile(file);
            Assert.Equal(17, new RadioStationCatalog(catalog.UserRoot).LoadFile()
                .Stations.Count(s => s.Region == "kr"));

            catalog.ResetCountry("kr");

            var reset = new RadioStationCatalog(catalog.UserRoot).LoadFile();
            Assert.Equal(16, reset.Stations.Count(s => s.Region == "kr"));
            Assert.False(File.Exists(catalog.UserStationsPath("kr")));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void AppConfig_MigratesLegacyPresets_AndKeepsPerCountryDuplicates()
    {
        var cfg = new AppConfig { RadioPresets = ["89.1", "89.1", "", "", "", "", "", "", "", ""] };
        cfg.Normalize();
        Assert.Equal("kr", cfg.RadioCountry);
        Assert.Equal("89.1", cfg.GetRadioPresets("kr")[0]);
        Assert.Equal("89.1", cfg.GetRadioPresets("kr")[1]);

        cfg.SetRadioPresets("us", ["101.1", "101.1"]);
        Assert.Equal(10, cfg.GetRadioPresets("us").Count);
        Assert.Equal("101.1", cfg.GetRadioPresets("us")[1]);
        Assert.Equal("89.1", cfg.GetRadioPresets("kr")[0]);

        var clone = cfg.Clone();
        Assert.Equal("101.1", clone.GetRadioPresets("us")[0]);
    }

    [Fact]
    public void ConfigMigration_MapsLegacyCountryNames_ToIds()
    {
        var cfg = new AppConfig
        {
            RadioCountry = "대한민국",
            RadioPresetsByCountry = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["대한민국"] = ["89.1", "91.9"],
                ["미국"] = ["i101"],
            },
        };
        cfg.Normalize();
        RadioConfigMigration.Apply(cfg, [
            new RadioCountry { Id = "kr", Name = "대한민국" },
            new RadioCountry { Id = "us", Name = "미국" },
        ]);
        Assert.Equal("kr", cfg.RadioCountry);
        Assert.Equal("89.1", cfg.GetRadioPresets("kr")[0]);
        Assert.Equal("i101", cfg.GetRadioPresets("us")[0]);
        Assert.DoesNotContain("대한민국", cfg.RadioPresetsByCountry.Keys);
    }

    [Fact]
    public void LoadFile_MigratesLegacySingleFile_ToPerCountryOverlay()
    {
        var dir = Directory.CreateTempSubdirectory("sas-radio-legacy");
        try
        {
            var userRoot = Path.Combine(dir.FullName, "radio");
            var legacyPath = Path.Combine(dir.FullName, "stations.json");
            File.WriteAllText(legacyPath,
                "{\"version\":2,\"countries\":[\"대한민국\"],\"stations\":[" +
                "{\"frequency\":93.1,\"name\":\"KBS Classic FM\",\"url\":\"https://x/a.m3u8\",\"region\":\"대한민국\"}," +
                "{\"frequency\":0,\"name\":\"Web Only\",\"url\":\"https://x/web.m3u8\",\"region\":\"Japan\"}]}");

            var catalog = new RadioStationCatalog(userRoot);
            var file = catalog.LoadFile();

            Assert.False(File.Exists(legacyPath));
            Assert.True(File.Exists(legacyPath + ".legacy.bak"));
            Assert.True(File.Exists(catalog.UserStationsPath("kr")));
            Assert.Contains(file.Stations, s => s.Region == "kr" && s.Name == "KBS Classic FM");
            Assert.Contains(file.Countries, c => c.Name == "Japan");
            Assert.Contains(file.Stations, s => s.Name == "Web Only" && s.Id == "i1");
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}

