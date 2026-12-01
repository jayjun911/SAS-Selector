using System.Text.Json;
using System.Text.Json.Serialization;
using SasSelector.Core.Models;
using SasSelector.Core.Services;
using SasSelector.Mobile.Models;

namespace SasSelector.Mobile.Services;

public sealed class MobileConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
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
        var payload = new
        {
            DeviceHost = string.IsNullOrWhiteSpace(config.Host) ? null : config.Host.Trim(),
            DevicePort = config.Port,
            PortAliases = config.Aliases.Clone(),
            Profiles = config.Profiles.Select(p => p.Clone()).ToList()
        };
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    public bool TryImportSharedPayload(string rawText, out QrSyncPayload? payload)
        => QrSyncCodec.TryDecode(rawText, out payload);
}
