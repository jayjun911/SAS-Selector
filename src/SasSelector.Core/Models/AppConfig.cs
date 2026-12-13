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
    public RackSkinKind RackSkin { get; set; } = RackSkinKind.Default;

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
    /// window (so narrow/portrait screens never clip); this value only caps how far it may grow.
    /// </summary>
    public double UiScale { get; set; } = 1.0;

    // --- Main window geometry (0 / null = auto) ---
    public double WindowWidth { get; set; }
    public double WindowHeight { get; set; }
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public bool WindowMaximized { get; set; }

    public int VuTickMs { get; set; } = 60;

    /// <summary>
    /// Rack centre section shows the album art view (true) instead of the VU meters (false).
    /// Toggled by the ALBUM lamp button left of MORE.
    /// </summary>
    public bool AlbumView { get; set; }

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

    public void Normalize()
    {
        DeviceHost = DeviceHost?.Trim() ?? string.Empty;
        if (DevicePort <= 0 || DevicePort > 65535) DevicePort = 80;
        RequestTimeoutMs = Math.Clamp(RequestTimeoutMs, 500, 15000);
        ActivePollIntervalMs = Math.Clamp(ActivePollIntervalMs, 250, 10000);
        TrayPollIntervalMs = Math.Clamp(TrayPollIntervalMs, 500, 30000);

        if (!Enum.IsDefined(typeof(AppTheme), Theme)) Theme = AppTheme.HiFiMidnight;
        if (!Enum.IsDefined(typeof(RackSkinKind), RackSkin)) RackSkin = RackSkinKind.Default;
        VuSensitivityDb = Math.Clamp(
            double.IsNaN(VuSensitivityDb) ? -15 : VuSensitivityDb,
            VuMeterScale.MinTrimDb,
            VuMeterScale.MaxTrimDb);

        VuAttackMs = Math.Clamp(double.IsNaN(VuAttackMs) ? 20 : VuAttackMs, 5, 500);
        VuReleaseMs = Math.Clamp(double.IsNaN(VuReleaseMs) ? 115 : VuReleaseMs, 25, 2000);
        VuSlewDegPerSec = Math.Clamp(double.IsNaN(VuSlewDegPerSec) ? 2300 : VuSlewDegPerSec, 100, 10000);
        VuTickMs = Math.Clamp(VuTickMs <= 0 ? 60 : VuTickMs, 8, 200);

        UiScale = Math.Clamp(double.IsNaN(UiScale) || UiScale <= 0 ? 1.0 : UiScale, 0.6, 1.0);
        WindowWidth = double.IsNaN(WindowWidth) || WindowWidth < 0 ? 0 : Math.Clamp(WindowWidth, 0, 20000);
        WindowHeight = double.IsNaN(WindowHeight) || WindowHeight < 0 ? 0 : Math.Clamp(WindowHeight, 0, 20000);
        if (WindowLeft is double left)
            WindowLeft = double.IsNaN(left) ? null : Math.Clamp(left, -30000, 30000);
        if (WindowTop is double top)
            WindowTop = double.IsNaN(top) ? null : Math.Clamp(top, -30000, 30000);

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
            VuSensitivityDb = VuSensitivityDb,
            VuAttackMs = VuAttackMs,
            VuReleaseMs = VuReleaseMs,
            VuSlewDegPerSec = VuSlewDegPerSec,
            VuTickMs = VuTickMs,
            UiScale = UiScale,
            WindowWidth = WindowWidth,
            WindowHeight = WindowHeight,
            WindowLeft = WindowLeft,
            WindowTop = WindowTop,
            WindowMaximized = WindowMaximized,
            AlbumView = AlbumView,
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
