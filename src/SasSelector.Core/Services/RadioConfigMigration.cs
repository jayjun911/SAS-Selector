using SasSelector.Core.Models;

namespace SasSelector.Core.Services;

/// <summary>
/// Converts older radio config values that used display names (e.g. "대한민국") as country keys into
/// stable country ids ("kr"). Safe to call repeatedly.
/// </summary>
public static class RadioConfigMigration
{
    public static void Apply(AppConfig config, IEnumerable<RadioCountry> countries)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var country in countries)
        {
            if (string.IsNullOrWhiteSpace(country.Id))
                continue;
            map[country.Id.Trim()] = country.Id.Trim();
            if (!string.IsNullOrWhiteSpace(country.Name))
                map[country.Name.Trim()] = country.Id.Trim();
        }

        if (map.Count == 0)
            return;

        string Map(string? key)
        {
            var value = RadioTextRepair.Fix(key).Trim();
            return map.TryGetValue(value, out var id) ? id : value;
        }

        config.RadioCountry = Map(config.RadioCountry);
        if (config.RadioCountry.Length == 0)
            config.RadioCountry = RadioStationCatalog.DefaultCountryId;

        var merged = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in config.RadioPresetsByCountry ?? [])
        {
            var key = Map(pair.Key);
            if (key.Length == 0)
                continue;
            var list = pair.Value ?? [];
            if (!merged.TryGetValue(key, out var existing) || existing.All(string.IsNullOrEmpty))
                merged[key] = list.ToList();
        }
        config.RadioPresetsByCountry = merged;
        if (config.RadioPresetsByCountry.TryGetValue(config.RadioCountry, out var active))
            config.RadioPresets = active.ToList();
    }
}
