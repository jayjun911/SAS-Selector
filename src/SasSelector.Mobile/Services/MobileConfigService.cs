using System.Text.Json;
using SasSelector.Core.Models;
using SasSelector.Mobile.Models;

namespace SasSelector.Mobile.Services;

public sealed class MobileConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _configPath;

    public MobileConfigService()
    {
        _configPath = Path.Combine(FileSystem.AppDataDirectory, "mobile-config.json");
    }

    public async Task<MobileConfig> LoadAsync(CancellationToken ct = default)
    {
        try
        {
            if (!File.Exists(_configPath))
                return new MobileConfig();

            var json = await File.ReadAllTextAsync(_configPath, ct).ConfigureAwait(false);
            var cfg = JsonSerializer.Deserialize<MobileConfig>(json, JsonOptions) ?? new MobileConfig();
            cfg.Normalize();
            return cfg;
        }
        catch
        {
            return new MobileConfig();
        }
    }

    public async Task SaveAsync(MobileConfig config, CancellationToken ct = default)
    {
        config.Normalize();
        var dir = Path.GetDirectoryName(_configPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(config, JsonOptions);
        await File.WriteAllTextAsync(_configPath, json, ct).ConfigureAwait(false);
    }

    public string ExportSharedPresetJson(MobileConfig config)
    {
        var payload = new SharedPresetPayload
        {
            Aliases = config.Aliases.Clone(),
            Profiles = config.Profiles.Select(p => p.Clone()).ToList()
        };
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public bool TryImportSharedPresetJson(
        string json,
        out PortAliases? aliases,
        out List<SoundChainProfile>? profiles)
    {
        aliases = null;
        profiles = null;

        if (string.IsNullOrWhiteSpace(json))
            return false;

        try
        {
            var payload = JsonSerializer.Deserialize<SharedPresetPayload>(json, JsonOptions);
            if (payload is null)
                return false;

            if (payload.Aliases is null && (payload.Profiles is null || payload.Profiles.Count == 0))
                return false;

            if (payload.Aliases is not null)
            {
                payload.Aliases.Normalize();
                aliases = payload.Aliases;
            }

            if (payload.Profiles is not null)
            {
                profiles = payload.Profiles
                    .Where(p => !string.IsNullOrWhiteSpace(p.Name))
                    .Select(p =>
                    {
                        var clone = p.Clone();
                        if (clone.Id == Guid.Empty)
                            clone.Id = Guid.NewGuid();
                        return clone;
                    })
                    .ToList();
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private sealed class SharedPresetPayload
    {
        public PortAliases? Aliases { get; set; }
        public List<SoundChainProfile>? Profiles { get; set; }
    }
}
