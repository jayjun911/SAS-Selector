using System.Text.Json.Serialization;

namespace SasSelector.Core.Models;

/// <summary>
/// One FM station in a per-country station file. <see cref="Frequency"/> is the real FM dial position
/// (0 = an internet-only station with no dial position). Playback comes from <see cref="Url"/> directly
/// or from a named <see cref="Resolver"/> (e.g. "kbs:24") that issues a fresh signed URL.
/// </summary>
public sealed class RadioStation
{
    /// <summary>Stable id referenced by presets and logo fallback. Backfilled from the frequency on save.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Real FM frequency in MHz (87.5-108.0). 0 means an internet-only station.</summary>
    public double Frequency { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>Direct stream URL. May be empty when <see cref="Resolver"/> is set.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>Resolver id such as "kbs:24", "mbc:mfm", "sbs:powerfm". Empty for direct URLs.</summary>
    public string Resolver { get; set; } = string.Empty;

    /// <summary>Country id this station belongs to (set by the catalog when a country file is loaded).</summary>
    public string Region { get; set; } = string.Empty;

    /// <summary>Station logo file name (radio-logos folder) or URL for Album View. Optional.</summary>
    public string Logo { get; set; } = string.Empty;

    /// <summary>True when the station sits on the FM dial; false for internet-only stations.</summary>
    [JsonIgnore]
    public bool HasFrequency => Frequency >= RadioTuning.MinMHz && Frequency <= RadioTuning.MaxMHz;

    [JsonIgnore]
    public string EffectiveId =>
        string.IsNullOrWhiteSpace(Id) ? Frequency.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) : Id.Trim();
}

/// <summary>One country entry in assets/radio/countries.json (Id is the stable key/file name).</summary>
public sealed class RadioCountry
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string File { get; set; } = string.Empty;

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Id : Name;

    public override string ToString() => DisplayName;
}

/// <summary>Root of countries.json (bundled under radio/ and optionally overlaid in %APPDATA%).</summary>
public sealed class RadioCountriesFile
{
    public int Version { get; set; } = 1;
    public List<RadioCountry> Countries { get; set; } = [];
}

/// <summary>Root of a per-country station file (assets/radio/stations/&lt;id&gt;.json).</summary>
public sealed class RadioCountryStationsFile
{
    public int Version { get; set; } = 2;
    public string Country { get; set; } = string.Empty;

    /// <summary>Default favorites (station ids, max 10). Used on first run and by the settings Reset button.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Favorites { get; set; }

    public List<RadioStation> Stations { get; set; } = [];
}

/// <summary>
/// In-memory merged radio library: bundled countries/stations overlaid with the user's
/// %APPDATA%\SAS-Selector\radio edits. Station.Region carries the owning country id.
/// </summary>
public sealed class RadioStationsFile
{
    public int Version { get; set; } = 2;
    public List<RadioCountry> Countries { get; set; } = [];
    public List<RadioStation> Stations { get; set; } = [];

    /// <summary>Bundled default favorites per country id (used on first run and Reset).</summary>
    public Dictionary<string, List<string>> DefaultFavorites { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
