using System.Globalization;
using System.Text.Json;
using SasSelector.Core.Diagnostics;
using SasSelector.Core.Models;

namespace SasSelector.Core.Services;

/// <summary>
/// Radio station library. Bundled defaults live under &lt;app&gt;\radio (countries.json + stations\&lt;id&gt;.json)
/// and can be overlaid per country by user edits in %APPDATA%\SAS-Selector\radio. A user station file replaces
/// the bundled file for that country; files identical to the bundle are not written so app updates still flow.
/// Legacy single-file %APPDATA%\SAS-Selector\stations.json is migrated once and renamed to *.legacy.bak.
/// </summary>
public sealed class RadioStationCatalog
{
    public const string DefaultCountryId = "kr";
    public const string DefaultRegion = "대한민국";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly string[] KnownResolvers = ["kbs", "mbc", "sbs"];

    public RadioStationCatalog(string? userRoot = null, string? bundledRoot = null)
    {
        var appDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SAS-Selector");
        UserRoot = string.IsNullOrWhiteSpace(userRoot) ? Path.Combine(appDir, "radio") : userRoot;
        BundledRoot = string.IsNullOrWhiteSpace(bundledRoot) ? Path.Combine(AppContext.BaseDirectory, "radio") : bundledRoot;
        LegacyStationsPath = string.IsNullOrWhiteSpace(userRoot)
            ? Path.Combine(appDir, "stations.json")
            : Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(UserRoot)) ?? appDir, "stations.json");
    }

    public string UserRoot { get; }

    public string BundledRoot { get; }

    public string LegacyStationsPath { get; }

    public string UserCountriesPath => Path.Combine(UserRoot, "countries.json");

    public string BundledCountriesPath => Path.Combine(BundledRoot, "countries.json");

    public string UserStationsPath(string countryId) =>
        Path.Combine(UserRoot, "stations", NormalizeCountryId(countryId) + ".json");

    /// <summary>Full merged library (bundled countries/stations + user overlay, legacy file migrated first).</summary>
    public RadioStationsFile LoadFile()
    {
        MigrateLegacyIfNeeded();
        var countries = LoadCountries();
        var file = new RadioStationsFile { Version = 2, Countries = countries };
        foreach (var country in countries)
        {
            var bundled = LoadCountryFile(BundledStationsPath(country));
            if (bundled?.Favorites is not null)
                file.DefaultFavorites[country.Id] = NormalizeFavorites(bundled.Favorites);

            var user = LoadCountryFile(UserStationsPath(country.Id));
            var source = user ?? bundled;
            if (source is null)
                continue;
            var stations = Validate(source.Stations);
            foreach (var station in stations)
                station.Region = country.Id;
            file.Stations.AddRange(stations);
        }
        return file;
    }

    public IReadOnlyList<RadioStation> Load() => LoadFile().Stations;

    /// <summary>Merged country list: bundled entries first (user name/file overrides), then user-added countries.</summary>
    public List<RadioCountry> LoadCountries()
    {
        var result = new List<RadioCountry>();
        foreach (var bundled in ReadCountriesFile(BundledCountriesPath))
            AddOrMerge(result, bundled);
        foreach (var user in ReadCountriesFile(UserCountriesPath))
            AddOrMerge(result, user);
        return result;
    }

    /// <summary>
    /// Drops invalid entries. Validation rules: name required; frequency either 0 (internet-only)
    /// or inside 87.5-108.0; duplicate frequencies and duplicate ids rejected per region; a station
    /// needs a direct URL or a known resolver. Empty ids are backfilled (frequency string, or i1/i2/...).
    /// </summary>
    public static List<RadioStation> Validate(IEnumerable<RadioStation> stations)
    {
        var result = new List<RadioStation>();
        var seenFrequencies = new Dictionary<string, HashSet<double>>(StringComparer.OrdinalIgnoreCase);
        var usedIds = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var station in stations)
        {
            if (station is null)
                continue;
            station.Region = RadioTextRepair.Fix(station.Region).Trim();
            station.Name = RadioTextRepair.Fix(station.Name);
            if (station.Region.Length == 0)
                station.Region = DefaultCountryId;
            if (string.IsNullOrWhiteSpace(station.Name))
                continue;

            if (!usedIds.TryGetValue(station.Region, out var ids))
            {
                ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                usedIds[station.Region] = ids;
            }
            if (string.IsNullOrWhiteSpace(station.Id))
            {
                station.Id = station.Frequency == 0
                    ? NextInternetId(ids)
                    : station.Frequency.ToString("0.0", CultureInfo.InvariantCulture);
            }

            bool internetOnly = station.Frequency == 0;
            if (!internetOnly)
            {
                if (station.Frequency < RadioTuning.MinMHz || station.Frequency > RadioTuning.MaxMHz)
                {
                    DiagnosticsLog.Write("radio", $"station skipped, frequency out of range: {station.Frequency} {station.Name}");
                    continue;
                }
                if (!seenFrequencies.TryGetValue(station.Region, out var seen))
                {
                    seen = new HashSet<double>();
                    seenFrequencies[station.Region] = seen;
                }
                if (!seen.Add(Math.Round(station.Frequency, 1)))
                {
                    DiagnosticsLog.Write("radio", $"station skipped, duplicate frequency: {station.Frequency} {station.Name}");
                    continue;
                }
            }

            if (!ids.Add(station.EffectiveId))
            {
                DiagnosticsLog.Write("radio", $"station skipped, duplicate id: {station.Id} {station.Name}");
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
        return result;
    }


    /// <summary>
    /// Writes user overlays for the library: countries.json plus stations\&lt;id&gt;.json whose content
    /// differs from the bundle (identical countries fall back to bundled files).
    /// </summary>
    public void SaveFile(RadioStationsFile file)
    {
        var countries = NormalizeCountries(file.Countries);
        var stations = Validate(file.Stations);

        WriteJson(UserCountriesPath, new RadioCountriesFile { Version = 1, Countries = countries });
        foreach (var country in countries)
        {
            var mine = stations
                .Where(s => string.Equals(s.Region, country.Id, StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var station in mine)
                station.Region = country.Id;

            var bundledFile = LoadCountryFile(BundledStationsPath(country));
            if (bundledFile is not null)
            {
                var bundledStations = Validate(bundledFile.Stations);
                foreach (var station in bundledStations)
                    station.Region = country.Id;
                if (SameStations(bundledStations, mine))
                {
                    DeleteFile(UserStationsPath(country.Id));
                    continue;
                }
            }

            WriteJson(UserStationsPath(country.Id), new RadioCountryStationsFile
            {
                Version = 2,
                Country = country.Name,
                Favorites = null,
                Stations = mine,
            });
        }
    }

    /// <summary>Removes a country's user overlay (stations + country entry) so the bundled defaults apply again.</summary>
    public void ResetCountry(string countryId)
    {
        var id = NormalizeCountryId(countryId);
        if (id.Length == 0)
            return;
        DeleteFile(UserStationsPath(id));
        if (!File.Exists(UserCountriesPath))
            return;
        var user = ReadCountriesFileRaw(UserCountriesPath);
        if (user is null)
            return;
        user.Countries.RemoveAll(c => string.Equals(NormalizeCountryId(c.Id), id, StringComparison.OrdinalIgnoreCase));
        if (user.Countries.Count == 0)
            DeleteFile(UserCountriesPath);
        else
            WriteJson(UserCountriesPath, user);
    }

    /// <summary>Bundled stations for a country (null when the country has no bundled file).</summary>
    public RadioCountryStationsFile? LoadBundledCountryFile(string countryId)
    {
        var id = NormalizeCountryId(countryId);
        var country = LoadCountries().FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        return country is null ? null : LoadCountryFile(BundledStationsPath(country));
    }

    /// <summary>Returns a free internet-only id (i1, i2, ...) not present in <paramref name="usedIds"/>.</summary>
    public static string NextInternetId(IEnumerable<string> usedIds)
    {
        var used = new HashSet<string>(usedIds, StringComparer.OrdinalIgnoreCase);
        for (int n = 1; ; n++)
        {
            var candidate = "i" + n.ToString(CultureInfo.InvariantCulture);
            if (!used.Contains(candidate))
                return candidate;
        }
    }

    /// <summary>Creates a unique ascii country id (slug) from a display name.</summary>
    public static string CreateCountryId(string? name, IEnumerable<string> existingIds)
    {
        var existing = new HashSet<string>(existingIds, StringComparer.OrdinalIgnoreCase);
        var slug = new string((name ?? string.Empty)
            .Trim()
            .ToLowerInvariant()
            .Where(ch => char.IsAsciiLetterOrDigit(ch))
            .Take(12)
            .ToArray());
        if (slug.Length == 0)
        {
            for (int n = 1; ; n++)
            {
                var candidate = "c" + n.ToString(CultureInfo.InvariantCulture);
                if (!existing.Contains(candidate))
                    return candidate;
            }
        }
        if (!existing.Contains(slug))
            return slug;
        for (int n = 2; ; n++)
        {
            var candidate = slug + n.ToString(CultureInfo.InvariantCulture);
            if (!existing.Contains(candidate))
                return candidate;
        }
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


    /// <summary>Normalizes a country list: unique sanitized ids, display names and default file paths.</summary>
    public static List<RadioCountry> NormalizeCountries(IEnumerable<RadioCountry>? countries)
    {
        var result = new List<RadioCountry>();
        foreach (var country in countries ?? [])
        {
            if (country is null)
                continue;
            var name = RadioTextRepair.Fix(country.Name).Trim();
            var id = NormalizeCountryId(country.Id);
            if (id.Length == 0 && name.Length > 0)
                id = CreateCountryId(name, result.Select(c => c.Id));
            if (id.Length == 0)
                continue;
            if (result.Any(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (name.Length == 0)
                name = id;
            var file = NormalizeCountryFile(country.File, id);
            result.Add(new RadioCountry { Id = id, Name = name, File = file });
        }
        return result;
    }

    private static void AddOrMerge(List<RadioCountry> result, RadioCountry? country)
    {
        if (country is null)
            return;
        var name = RadioTextRepair.Fix(country.Name).Trim();
        var id = NormalizeCountryId(country.Id);
        if (id.Length == 0 && name.Length > 0)
            id = CreateCountryId(name, result.Select(c => c.Id));
        if (id.Length == 0)
            return;
        var file = NormalizeCountryFile(country.File, id);
        var existing = result.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            result.Add(new RadioCountry { Id = id, Name = name.Length == 0 ? id : name, File = file });
            return;
        }
        if (name.Length > 0)
            existing.Name = name;
        existing.File = file;
    }

    private static string NormalizeCountryId(string? id) =>
        string.IsNullOrWhiteSpace(id)
            ? string.Empty
            : new string(id.Trim().ToLowerInvariant().Where(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_').ToArray());

    private static string NormalizeCountryFile(string? file, string id)
    {
        var value = (file ?? string.Empty).Trim().Replace('\\', '/').TrimStart('/');
        if (value.Length == 0 || value.Contains("..", StringComparison.Ordinal))
            value = $"stations/{id}.json";
        return value;
    }

    private static List<string> NormalizeFavorites(IEnumerable<string>? favorites)
    {
        var list = (favorites ?? []).Select(s => s?.Trim() ?? string.Empty).Take(10).ToList();
        while (list.Count < 10)
            list.Add(string.Empty);
        return list;
    }

    private string BundledStationsPath(RadioCountry country) =>
        Path.Combine(BundledRoot, country.File.Replace('/', Path.DirectorySeparatorChar));

    private static RadioCountryStationsFile? LoadCountryFile(string path)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            return JsonSerializer.Deserialize<RadioCountryStationsFile>(File.ReadAllText(path), JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            DiagnosticsLog.Write("radio", $"country file load failed: {path}: {ex.Message}");
            return null;
        }
    }

    private static List<RadioCountry> ReadCountriesFile(string path)
    {
        var file = ReadCountriesFileRaw(path);
        return file?.Countries ?? [];
    }

    private static RadioCountriesFile? ReadCountriesFileRaw(string path)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            return JsonSerializer.Deserialize<RadioCountriesFile>(File.ReadAllText(path), JsonOptions)
                   ?? new RadioCountriesFile();
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            DiagnosticsLog.Write("radio", $"countries load failed: {path}: {ex.Message}");
            return null;
        }
    }


    private static bool SameStations(IReadOnlyList<RadioStation> a, IReadOnlyList<RadioStation> b)
    {
        if (a.Count != b.Count)
            return false;
        var left = a.Select(Canonical).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var right = b.Select(Canonical).OrderBy(x => x, StringComparer.Ordinal).ToList();
        return left.SequenceEqual(right, StringComparer.Ordinal);
    }

    private static string Canonical(RadioStation s) =>
        string.Join('\u001f',
            s.EffectiveId,
            s.Frequency.ToString("0.0", CultureInfo.InvariantCulture),
            s.Name.Trim(),
            (s.Url ?? string.Empty).Trim(),
            (s.Resolver ?? string.Empty).Trim(),
            (s.Logo ?? string.Empty).Trim());

    private static void WriteJson<T>(string path, T value)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(value, JsonOptions);
            var tempPath = path + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, path, overwrite: true);
        }
        catch (IOException ex)
        {
            DiagnosticsLog.Write("radio", $"write failed: {path}: {ex.Message}");
        }
    }

    private static void DeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException ex)
        {
            DiagnosticsLog.Write("radio", $"delete failed: {path}: {ex.Message}");
        }
    }

    /// <summary>
    /// One-time migration of the old single %APPDATA%\SAS-Selector\stations.json: splits stations into
    /// per-country user overlay files and renames the old file to *.legacy.bak.
    /// </summary>
    private void MigrateLegacyIfNeeded()
    {
        if (!File.Exists(LegacyStationsPath))
            return;
        try
        {
            var json = File.ReadAllText(LegacyStationsPath);
            var legacy = JsonSerializer.Deserialize<LegacyStationsFile>(json, JsonOptions);
            if (legacy is null)
                return;

            var countries = LoadCountries();
            var nameToId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var country in countries)
            {
                nameToId[country.Id] = country.Id;
                nameToId[country.Name] = country.Id;
            }

            var legacyStations = Validate(legacy.Stations ?? []);
            var names = new List<string>();
            void AddName(string? value)
            {
                var name = RadioTextRepair.Fix(value).Trim();
                if (name.Length > 0 && !names.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
                    names.Add(name);
            }
            foreach (var name in legacy.Countries ?? [])
                AddName(name);
            foreach (var station in legacy.Stations ?? [])
                AddName(station?.Region);

            foreach (var name in names)
            {
                if (nameToId.ContainsKey(name))
                    continue;
                var id = CreateCountryId(name, countries.Select(c => c.Id));
                countries.Add(new RadioCountry { Id = id, Name = name, File = $"stations/{id}.json" });
                nameToId[name] = id;
            }

            if (countries.Count > 0)
                WriteJson(UserCountriesPath, new RadioCountriesFile { Version = 1, Countries = countries });

            foreach (var group in legacyStations.GroupBy(
                         s => nameToId.TryGetValue(s.Region, out var id) ? id : DefaultCountryId,
                         StringComparer.OrdinalIgnoreCase))
            {
                var stations = group.ToList();
                foreach (var station in stations)
                    station.Region = group.Key;
                var country = countries.FirstOrDefault(c => string.Equals(c.Id, group.Key, StringComparison.OrdinalIgnoreCase));
                WriteJson(UserStationsPath(group.Key), new RadioCountryStationsFile
                {
                    Version = 2,
                    Country = country?.Name ?? group.Key,
                    Favorites = null,
                    Stations = stations,
                });
            }

            var backup = LegacyStationsPath + ".legacy.bak";
            if (File.Exists(backup))
                backup = LegacyStationsPath + $".legacy.{DateTime.Now:yyyyMMddHHmmss}.bak";
            File.Move(LegacyStationsPath, backup);
            DiagnosticsLog.Write("radio", $"legacy stations.json migrated to {UserRoot}");
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            DiagnosticsLog.Write("radio", $"legacy migration failed: {ex.Message}");
        }
    }

    private sealed class LegacyStationsFile
    {
        public int Version { get; set; }
        public List<string>? Countries { get; set; }
        public List<RadioStation>? Stations { get; set; }
    }
}

