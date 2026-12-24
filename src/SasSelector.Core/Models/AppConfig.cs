using SasSelector.Core.Services;

namespace SasSelector.Core.Models;

public enum AppTheme
{
    HiFiMidnight,
    WindowsDark,
    WindowsLight,
    McIntoshBlue,
    TubeAmber,
    EmeraldStudio,
    CrimsonBurgundy
}

/// <summary>Rack skin (logo artwork shown between the two VU meters).</summary>
public enum RackSkinKind
{
    Default = 0,
    McIntosh = 1
}

/// <summary>Center-section transition when toggling VU meters &lt;-&gt; album view (MORE drawer).</summary>
public enum AlbumTransitionKind
{
    Crossfade = 0,
    FadeSlideUp = 1,
    FadeScale = 2,
    SlideDown = 3
}

public enum NotificationStyle
{
    WindowsDefault,
    CustomTopLeft,
    CustomTopRight
}

public sealed class NotificationOptions
{
    public bool Enabled { get; set; } = true;
    public NotificationStyle Style { get; set; } = NotificationStyle.CustomTopRight;
    public int DurationMs { get; set; } = 2500;
    public bool NotifyOnUiAction { get; set; }
    public bool NotifyOnShortcut { get; set; } = true;
    public bool NotifyOnConnectionOrDiscovery { get; set; } = true;
    public bool NotifyOnAutomationOrProfile { get; set; } = true;

    // Customizable fields shown in Chain Status notifications / preview
    public bool ShowPlaybackInStatus { get; set; } = true;
    public bool ShowProfileInStatus { get; set; } = true;
    public bool ShowSourceInStatus { get; set; } = true;
    public bool ShowAmpInStatus { get; set; } = true;
    public bool ShowSpeakerInStatus { get; set; } = true;
    public bool ShowSubwooferInStatus { get; set; } = true;
    public bool ShowDisplayInStatus { get; set; } = true;

    public NotificationOptions Clone() => new()
    {
        Enabled = Enabled,
        Style = Style,
        DurationMs = DurationMs,
        NotifyOnUiAction = NotifyOnUiAction,
        NotifyOnShortcut = NotifyOnShortcut,
        NotifyOnConnectionOrDiscovery = NotifyOnConnectionOrDiscovery,
        NotifyOnAutomationOrProfile = NotifyOnAutomationOrProfile,
        ShowPlaybackInStatus = ShowPlaybackInStatus,
        ShowProfileInStatus = ShowProfileInStatus,
        ShowSourceInStatus = ShowSourceInStatus,
        ShowAmpInStatus = ShowAmpInStatus,
        ShowSpeakerInStatus = ShowSpeakerInStatus,
        ShowSubwooferInStatus = ShowSubwooferInStatus,
        ShowDisplayInStatus = ShowDisplayInStatus
    };
}

public sealed class AppConfig
{
    public int ConfigVersion { get; set; } = 2;

    // Device & Discovery (blank until user configures in Initial Setup or Settings)
    public bool HasCompletedInitialSetup { get; set; }
    public string DeviceHost { get; set; } = string.Empty;
    public int DevicePort { get; set; } = 80;
    public string DeviceMac { get; set; } = string.Empty;
    public string ManualSubnetCidr { get; set; } = string.Empty;
    public bool AutoDiscoverByMac { get; set; } = true;
    public int RequestTimeoutMs { get; set; } = 2500;
    public int ActivePollIntervalMs { get; set; } = 750;
    public int TrayPollIntervalMs { get; set; } = 2500;

    public bool IsDeviceConfigured => !string.IsNullOrWhiteSpace(DeviceHost);

    // App Lifecycle & Startup
    public AppTheme Theme { get; set; } = AppTheme.HiFiMidnight;

    /// <summary>Selected rack skin = folder name under Skins\ (runtime loaded). Legacy enum values
    /// ("Default"/"McIntosh") load as this string unchanged (JsonStringEnumConverter).</summary>
    public string RackSkin { get; set; } = "Default";

    /// <summary>
    /// Keep the rack window above other windows. Toggled by the MORE drawer's [항상 위] button and by
    /// the tray context menu; persisted so the window starts pinned.
    /// </summary>
    public bool AlwaysOnTop { get; set; }

    /// <summary>
    /// VU needle sensitivity trim (dB). 0 = 0 dBFS at the right stop, negative values make the needle
    /// deflect less so normal playback sits mid-scale. Silence / POWER OFF always parks at the left stop.
    /// -15 dB keeps the previous feel now that the sweep is ±60° instead of ±45°.
    /// </summary>
    public double VuSensitivityDb { get; set; } = -15;

    /// <summary>
    /// VU needle ballistics (settings › VU 미터): rise/fall time constants in ms, slew-rate limit in
    /// degrees per second and the UI tick interval. Shared defaults with the mobile deck.
    /// </summary>
    public double VuAttackMs { get; set; } = 20;

    public double VuReleaseMs { get; set; } = 115;

    public double VuSlewDegPerSec { get; set; } = 2300;

    /// <summary>
    /// Rack UI scale (0.6 - 2.5). 1.0 = the original rack size. The rack always shrinks to fit the
    /// window: the whole rack is scaled and the window auto-sizes to it (no letterbox gaps).
    /// </summary>
    public double UiScale { get; set; } = 1.0;


    public int VuTickMs { get; set; } = 60;

    /// <summary>
    /// Rack centre section shows the album art view (true) instead of the VU meters (false).
    /// Toggled by the ALBUM lamp button left of MORE.
    /// </summary>
    public bool AlbumView { get; set; }

    /// <summary>VU &lt;-&gt; album view transition style (MORE drawer → TRANSITION).</summary>
    public AlbumTransitionKind AlbumTransition { get; set; } = AlbumTransitionKind.Crossfade;

    /// <summary>Transition duration in milliseconds (MORE drawer spinner). Clamped 50..1000.</summary>
    public int AlbumTransitionMs { get; set; } = 200;

    // FM radio (docs/radio-design.md). No auto-resume: always starts stopped.
    public bool RadioPanelOpen { get; set; }
    public double RadioFrequency { get; set; } = 93.1;
    public double RadioVolume { get; set; } = 0.8;
    public int RadioDimLevel { get; set; }
    public bool RadioBarDetached { get; set; }
    /// <summary>Favorites of the active country (10 fixed slots, duplicates allowed). Mirrors RadioPresetsByCountry[RadioCountry].</summary>
    public List<string> RadioPresets { get; set; } = [];

    /// <summary>Active radio country id (one of the countries.json ids, e.g. "kr").</summary>
    public string RadioCountry { get; set; } = RadioStationCatalog.DefaultCountryId;

    /// <summary>Favorites per country id: 10 fixed slots (empty = unassigned), duplicates allowed.</summary>
    public Dictionary<string, List<string>> RadioPresetsByCountry { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool LaunchOnWindowsStartup { get; set; }
    public bool StartMinimizedToTray { get; set; }
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool CheckUpdatesOnStartup { get; set; } = true;

    // Equalizer APO config.txt path (Windows only; blank = auto-detect)
    public string EqualizerApoConfigPath { get; set; } = string.Empty;

    // Shortcut Behavior
    public bool AutoPowerOnViaShortcut { get; set; } = true;

    // Aliases & Notifications
    public PortAliases PortAliases { get; set; } = new();
    public NotificationOptions Notifications { get; set; } = new();

    // Only user-added / assigned shortcuts are kept in this list
    public List<ShortcutBinding> Shortcuts { get; set; } = [];

    // Phase 5: Unified Sound Chain Profiles, Event Triggers & Auto Power
    public List<SoundChainProfile> Profiles { get; set; } = [];
    public List<EventTriggerRule> EventTriggers { get; set; } = [];
    public AutoPowerConfig AutoPower { get; set; } = new();

    public string BuildBaseUri()
    {
        var host = DeviceHost?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(host))
            return string.Empty;

        if (host.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            host.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return host.TrimEnd('/');
        }

        return DevicePort == 80 ? $"http://{host}" : $"http://{host}:{DevicePort}";
    }

    private static List<string> NormalizeRadioPresetList(IEnumerable<string>? source)
    {
        var list = (source ?? []).Select(s => s?.Trim() ?? string.Empty).Take(10).ToList();
        while (list.Count < 10)
            list.Add(string.Empty);
        return list;
    }

    /// <summary>Favorites of a country (10 fixed slots, duplicates allowed).</summary>
    public List<string> GetRadioPresets(string country) =>
        RadioPresetsByCountry.TryGetValue(country, out var list) ? list : NormalizeRadioPresetList(null);

    public void SetRadioPresets(string country, IEnumerable<string> ids)
    {
        RadioPresetsByCountry[country] = NormalizeRadioPresetList(ids);
        if (string.Equals(country, RadioCountry, StringComparison.OrdinalIgnoreCase))
            RadioPresets = RadioPresetsByCountry[country].ToList();
    }
    public void Normalize()
    {
        DeviceHost = DeviceHost?.Trim() ?? string.Empty;
        if (DevicePort <= 0 || DevicePort > 65535) DevicePort = 80;
        RequestTimeoutMs = Math.Clamp(RequestTimeoutMs, 500, 15000);
        ActivePollIntervalMs = Math.Clamp(ActivePollIntervalMs, 250, 10000);
        TrayPollIntervalMs = Math.Clamp(TrayPollIntervalMs, 500, 30000);

        if (!Enum.IsDefined(typeof(AppTheme), Theme)) Theme = AppTheme.HiFiMidnight;
        RackSkin = string.IsNullOrWhiteSpace(RackSkin) ? "Default" : RackSkin.Trim();
        if (!Enum.IsDefined(typeof(AlbumTransitionKind), AlbumTransition)) AlbumTransition = AlbumTransitionKind.Crossfade;
        AlbumTransitionMs = Math.Clamp(AlbumTransitionMs <= 0 ? 200 : AlbumTransitionMs, 50, 1000);
        VuSensitivityDb = Math.Clamp(
            double.IsNaN(VuSensitivityDb) ? -15 : VuSensitivityDb,
            VuMeterScale.MinTrimDb,
            VuMeterScale.MaxTrimDb);

        VuAttackMs = Math.Clamp(double.IsNaN(VuAttackMs) ? 20 : VuAttackMs, 5, 500);
        VuReleaseMs = Math.Clamp(double.IsNaN(VuReleaseMs) ? 115 : VuReleaseMs, 25, 2000);
        VuSlewDegPerSec = Math.Clamp(double.IsNaN(VuSlewDegPerSec) ? 2300 : VuSlewDegPerSec, 100, 10000);
        VuTickMs = Math.Clamp(VuTickMs <= 0 ? 60 : VuTickMs, 8, 200);

        UiScale = Math.Clamp(double.IsNaN(UiScale) || UiScale <= 0 ? 1.0 : UiScale, 0.6, 2.0);

        Notifications ??= new NotificationOptions();
        Notifications.DurationMs = Math.Clamp(Notifications.DurationMs, 1000, 10000);

        PortAliases ??= new PortAliases();
        PortAliases.Normalize();

        Profiles ??= [];
        foreach (var profile in Profiles)
        {
            // Heal names polluted by older builds that saved the "(연결 안 됨)" UI marker.
            profile.PlaybackDeviceName = AudioDeviceNameHelper.StripMissingSuffix(profile.PlaybackDeviceName);
            profile.RecordingDeviceName = AudioDeviceNameHelper.StripMissingSuffix(profile.RecordingDeviceName);
            profile.CommunicationPlaybackDeviceName = AudioDeviceNameHelper.StripMissingSuffix(profile.CommunicationPlaybackDeviceName);
            profile.CommunicationRecordingDeviceName = AudioDeviceNameHelper.StripMissingSuffix(profile.CommunicationRecordingDeviceName);
        }

        var validProfileIds = Profiles.Select(p => p.Id).ToHashSet();

        Shortcuts ??= [];
        Shortcuts = Shortcuts
            .Where(s => s is not null && s.VirtualKey != 0)
            .Where(s => s.Action != ShortcutAction.ApplyProfile || (s.ProfileId is Guid pid && validProfileIds.Contains(pid)))
            .Select(s =>
            {
                if (s.Id == Guid.Empty) s.Id = Guid.NewGuid();
                return s;
            })
            .ToList();

        EventTriggers ??= [];
        foreach (var rule in EventTriggers)
        {
            if (rule.Id == Guid.Empty) rule.Id = Guid.NewGuid();
            rule.Actions ??= [];
            rule.TargetDeviceName = AudioDeviceNameHelper.StripMissingSuffix(rule.TargetDeviceName);
            foreach (var action in rule.Actions)
            {
                action.DeviceName = AudioDeviceNameHelper.StripMissingSuffix(action.DeviceName);
            }
        }

        RadioFrequency = Math.Clamp(double.IsNaN(RadioFrequency) ? 93.1 : RadioFrequency, 88.0, 108.0);
        RadioVolume = Math.Clamp(double.IsNaN(RadioVolume) ? 0.8 : RadioVolume, 0.0, 1.0);
        RadioDimLevel = Math.Clamp(RadioDimLevel, 0, 2);
        RadioCountry = RadioTextRepair.Fix(RadioCountry).Trim();
        if (RadioCountry.Length == 0)
            RadioCountry = RadioStationCatalog.DefaultCountryId;
        RadioPresetsByCountry ??= new(StringComparer.OrdinalIgnoreCase);
        if (RadioPresetsByCountry.Count > 0)
        {
            // Heal mojibake country keys and merge them into the repaired key.
            var normalized = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in RadioPresetsByCountry)
            {
                var key = RadioTextRepair.Fix(pair.Key).Trim();
                if (key.Length == 0)
                    continue;
                var list = NormalizeRadioPresetList(pair.Value);
                if (!normalized.TryGetValue(key, out var existing) || existing.All(string.IsNullOrEmpty))
                    normalized[key] = list;
            }
            RadioPresetsByCountry = normalized;
        }
        else
        {
            // Legacy configs only had the active country's RadioPresets list.
            RadioPresets ??= [];
            if (RadioPresets.Count > 0)
                RadioPresetsByCountry[RadioCountry] = NormalizeRadioPresetList(RadioPresets);
        }
        foreach (var key in RadioPresetsByCountry.Keys.ToList())
            RadioPresetsByCountry[key] = NormalizeRadioPresetList(RadioPresetsByCountry[key]);
        RadioPresets = RadioPresetsByCountry.TryGetValue(RadioCountry, out var activePresets)
            ? activePresets.ToList()
            : NormalizeRadioPresetList(null);

        AutoPower ??= new AutoPowerConfig();
        AutoPower.Normalize();
        EqualizerApoConfigPath = EqualizerApoConfigPath?.Trim() ?? string.Empty;
    }

    public AppConfig Clone()
    {
        var copy = new AppConfig
        {
            ConfigVersion = ConfigVersion,
            HasCompletedInitialSetup = HasCompletedInitialSetup,
            DeviceHost = DeviceHost,
            DevicePort = DevicePort,
            DeviceMac = DeviceMac,
            ManualSubnetCidr = ManualSubnetCidr,
            AutoDiscoverByMac = AutoDiscoverByMac,
            RequestTimeoutMs = RequestTimeoutMs,
            ActivePollIntervalMs = ActivePollIntervalMs,
            TrayPollIntervalMs = TrayPollIntervalMs,
            LaunchOnWindowsStartup = LaunchOnWindowsStartup,
            Theme = Theme,
            RackSkin = RackSkin,
            AlwaysOnTop = AlwaysOnTop,
            VuSensitivityDb = VuSensitivityDb,
            VuAttackMs = VuAttackMs,
            VuReleaseMs = VuReleaseMs,
            VuSlewDegPerSec = VuSlewDegPerSec,
            VuTickMs = VuTickMs,
            UiScale = UiScale,
            AlbumView = AlbumView,
            AlbumTransition = AlbumTransition,
            AlbumTransitionMs = AlbumTransitionMs,
            RadioPanelOpen = RadioPanelOpen,
            RadioFrequency = RadioFrequency,
            RadioVolume = RadioVolume,
            RadioDimLevel = RadioDimLevel,
            RadioBarDetached = RadioBarDetached,
            RadioPresets = RadioPresets.ToList(),
            RadioCountry = RadioCountry,
            RadioPresetsByCountry = RadioPresetsByCountry.ToDictionary(
                kv => kv.Key,
                kv => kv.Value.ToList(),
                StringComparer.OrdinalIgnoreCase),
            StartMinimizedToTray = StartMinimizedToTray,
            MinimizeToTrayOnClose = MinimizeToTrayOnClose,
            CheckUpdatesOnStartup = CheckUpdatesOnStartup,
            EqualizerApoConfigPath = EqualizerApoConfigPath,
            AutoPowerOnViaShortcut = AutoPowerOnViaShortcut,
            PortAliases = PortAliases.Clone(),
            Notifications = Notifications.Clone(),
            Shortcuts = Shortcuts.Select(s => s.Clone()).ToList(),
            Profiles = Profiles.Select(p => p.Clone()).ToList(),
            EventTriggers = EventTriggers.Select(r => r.Clone()).ToList(),
            AutoPower = AutoPower.Clone()
        };
        copy.Normalize();
        return copy;
    }

    /// <summary>
    /// Returns the explicit set of SAS Source indices (0..2) excluded from Auto Power switching
    /// (e.g., external LP / CDP sources that should never be turned OFF when PC audio is idle).
    /// </summary>
    public HashSet<int> GetExcludedSasSourceIndices()
    {
        var set = new HashSet<int>();
        for (int i = 0; i < PortAliases.SlotCount; i++)
        {
            if (AutoPower.ExcludedSasSources is not null &&
                i < AutoPower.ExcludedSasSources.Length &&
                AutoPower.ExcludedSasSources[i])
            {
                set.Add(i);
            }
        }
        return set;
    }
}
