using System.Text.Json;
using System.Text.Json.Serialization;
using SasSelector.Core.Models;

namespace SasSelector.Core.Services;

public interface IConfigService
{
    string ConfigFilePath { get; }
    AppConfig Current { get; }
    event EventHandler<AppConfig>? ConfigChanged;

    AppConfig Load();
    void Save(AppConfig config);
    void Update(Action<AppConfig> mutate);
}

public sealed class ConfigService : IConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _gate = new();
    private AppConfig _current;

    public ConfigService(string? configFilePath = null)
    {
        ConfigFilePath = configFilePath ?? GetDefaultConfigPath();
        _current = Load();
    }

    public string ConfigFilePath { get; }

    public AppConfig Current
    {
        get
        {
            lock (_gate)
            {
                return _current.Clone();
            }
        }
    }

    public event EventHandler<AppConfig>? ConfigChanged;

    public static string GetDefaultConfigPath()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "SAS-Selector", "config.json");
    }

    public AppConfig Load()
    {
        lock (_gate)
        {
            if (!File.Exists(ConfigFilePath))
            {
                _current = new AppConfig();
                _current.Normalize();
                return _current.Clone();
            }

            try
            {
                var json = File.ReadAllText(ConfigFilePath);
                var loaded = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? new AppConfig();
                loaded.Normalize();
                _current = loaded;
                return _current.Clone();
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                TryBackupCorruptFile();
                _current = new AppConfig();
                _current.Normalize();
                return _current.Clone();
            }
        }
    }

    public void Save(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        AppConfig snapshot;
        lock (_gate)
        {
            snapshot = SaveCore(config);
        }

        ConfigChanged?.Invoke(this, snapshot.Clone());
    }

    public void Update(Action<AppConfig> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);

        // The whole read-modify-write runs under one lock: two concurrent updates (e.g. the
        // background device sync + a UI toggle) can no longer overwrite each other with a stale
        // snapshot (a lost update that made AlbumView jump back to VU).
        AppConfig snapshot;
        lock (_gate)
        {
            var updated = _current.Clone();
            mutate(updated);
            updated.Normalize();
            snapshot = SaveCore(updated);
        }

        ConfigChanged?.Invoke(this, snapshot.Clone());
    }

    /// <summary>Writes the config and updates <see cref="_current"/>. The caller must hold <see cref="_gate"/>.</summary>
    private AppConfig SaveCore(AppConfig config)
    {
        var snapshot = config.Clone();
        snapshot.Normalize();

        var dir = Path.GetDirectoryName(ConfigFilePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(snapshot, JsonOptions);
        var tempPath = ConfigFilePath + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, ConfigFilePath, overwrite: true);
        _current = snapshot.Clone();
        return snapshot;
    }

    private void TryBackupCorruptFile()
    {
        try
        {
            var backupPath = ConfigFilePath + $".corrupt.{DateTime.UtcNow:yyyyMMddHHmmss}";
            File.Copy(ConfigFilePath, backupPath, overwrite: true);
        }
        catch
        {
            // Best-effort backup; never crash startup
        }
    }
}
