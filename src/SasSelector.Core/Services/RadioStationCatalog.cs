using System.Text.Json;
using SasSelector.Core.Diagnostics;
using SasSelector.Core.Models;

namespace SasSelector.Core.Services;

/// <summary>
/// Loads stations.json from %APPDATA%\SAS-Selector (same folder as config.json).
/// The app never rewrites the user file: presets live in AppConfig. A missing file
/// is seeded from the built-in defaults; a corrupt file is backed up and replaced
/// in memory by the defaults (ConfigService pattern).
/// </summary>
public sealed class RadioStationCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly string[] KnownResolvers = ["kbs", "mbc", "sbs"];

    public RadioStationCatalog(string? stationsFilePath = null)
    {
        StationsFilePath = stationsFilePath ?? GetDefaultStationsPath();
    }

    public string StationsFilePath { get; }

    public static string GetDefaultStationsPath()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "SAS-Selector", "stations.json");
    }

    public IReadOnlyList<RadioStation> Load()
    {
        if (!File.Exists(StationsFilePath))
        {
            var defaults = RadioStationDefaults.Create();
            TrySeedFile(defaults);
            return defaults;
        }

        try
        {
            var json = File.ReadAllText(StationsFilePath);
            var file = JsonSerializer.Deserialize<RadioStationsFile>(json, JsonOptions)
                       ?? new RadioStationsFile();
            var valid = Validate(file.Stations);
            return valid.Count > 0 ? valid : RadioStationDefaults.Create();
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            DiagnosticsLog.Write("radio", $"stations.json load failed, using defaults: {ex.Message}");
            TryBackupCorruptFile();
            return RadioStationDefaults.Create();
        }
    }

    /// <summary>Drop invalid entries, keep the first of duplicate frequencies.</summary>
    public static List<RadioStation> Validate(IEnumerable<RadioStation> stations)
    {
        var result = new List<RadioStation>();
        var seenFrequencies = new HashSet<double>();
        foreach (var station in stations)
        {
            if (station.Frequency < RadioTuning.MinMHz || station.Frequency > RadioTuning.MaxMHz)
            {
                DiagnosticsLog.Write("radio", $"station skipped, frequency out of range: {station.Frequency} {station.Name}");
                continue;
            }
            if (string.IsNullOrWhiteSpace(station.Name))
                continue;
            if (!seenFrequencies.Add(Math.Round(station.Frequency, 1)))
            {
                DiagnosticsLog.Write("radio", $"station skipped, duplicate frequency: {station.Frequency} {station.Name}");
                continue;
            }
            // Heal resolver ids from the first seeded defaults (SBS path fix).
            station.Resolver = station.Resolver switch
            {
                "sbs:powerfm" => "sbs:powerpc/powerfm",
                "sbs:lovefm" => "sbs:lovepc/lovefm",
                _ => station.Resolver,
            };
            bool hasUrl = Uri.TryCreate(station.Url, UriKind.Absolute, out var uri)
                          && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
            bool hasResolver = IsKnownResolver(station.Resolver);
            if (!hasUrl && !hasResolver)
            {
                DiagnosticsLog.Write("radio", $"station skipped, no usable url/resolver: {station.Name}");
                continue;
            }
            result.Add(station);
        }
        return result.OrderBy(s => s.Frequency).ToList();
    }

    public static bool IsKnownResolver(string? resolver)
    {
        if (string.IsNullOrWhiteSpace(resolver))
            return false;
        var parts = resolver.Split(':', 2);
        return parts.Length == 2
               && KnownResolvers.Contains(parts[0].Trim().ToLowerInvariant())
               && !string.IsNullOrWhiteSpace(parts[1]);
    }

    public void Save(IReadOnlyList<RadioStation> stations)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StationsFilePath)!);
        var json = JsonSerializer.Serialize(new RadioStationsFile { Version = 1, Stations = stations.ToList() }, JsonOptions);
        File.WriteAllText(StationsFilePath, json);
    }

    private void TrySeedFile(IReadOnlyList<RadioStation> defaults)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StationsFilePath)!);
            var json = JsonSerializer.Serialize(
                new RadioStationsFile { Version = 1, Stations = defaults.ToList() }, JsonOptions);
            File.WriteAllText(StationsFilePath, json);
        }
        catch (IOException ex)
        {
            DiagnosticsLog.Write("radio", $"stations.json seed failed: {ex.Message}");
        }
    }

    private void TryBackupCorruptFile()
    {
        try
        {
            var backup = StationsFilePath + ".corrupt." + DateTime.Now.ToString("yyyyMMddHHmmss");
            File.Copy(StationsFilePath, backup, overwrite: false);
        }
        catch (IOException)
        {
            // Best effort only; defaults are already in use.
        }
    }
}
