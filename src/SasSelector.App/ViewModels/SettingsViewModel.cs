using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SasSelector.App.Services;
using SasSelector.Core.Models;
using SasSelector.Core.Network;
using SasSelector.Core.Services;

namespace SasSelector.App.ViewModels;

public sealed record ShortcutTargetOption(ShortcutAction Action, Guid? ProfileId, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed partial class ShortcutItemViewModel : ObservableObject
{
    public Guid Id { get; init; }
    public ShortcutAction Action { get; init; }
    public Guid? ProfileId { get; init; }

    [ObservableProperty] private string _displayName = string.Empty;
    [ObservableProperty] private KeyModifiers _modifiers;
    [ObservableProperty] private int _virtualKey;
    [ObservableProperty] private bool _enabled = true;
    [ObservableProperty] private string _comboText = "설정 안 됨";
    [ObservableProperty] private bool _isCapturing;
    [ObservableProperty] private HotKeyRegistrationState _registrationState;
    [ObservableProperty] private string _statusLabel = "대기";

    public void SetCapturing(bool capturing)
    {
        IsCapturing = capturing;
        RefreshComboText();
    }

    public void UpdateCombo(KeyModifiers modifiers, int virtualKey, bool enabled)
    {
        Modifiers = modifiers;
        VirtualKey = virtualKey;
        Enabled = enabled && virtualKey != 0;
        IsCapturing = false;
        RefreshComboText();
    }

    private void RefreshComboText()
    {
        if (IsCapturing)
        {
            ComboText = "키 조합 입력 중...";
            return;
        }

        var tmp = new ShortcutBinding
        {
            Id = Id,
            Action = Action,
            ProfileId = ProfileId,
            Modifiers = Modifiers,
            VirtualKey = VirtualKey,
            Enabled = Enabled
        };
        ComboText = tmp.FormatKeyCombo();
    }

    public void UpdateRegistrationStatus(HotKeyRegistrationState state)
    {
        RegistrationState = state;
        StatusLabel = state switch
        {
            HotKeyRegistrationState.Registered => "정상 등록",
            HotKeyRegistrationState.DuplicateInApp => "앱 내 중복",
            HotKeyRegistrationState.OsConflict => "OS 충돌",
            _ => VirtualKey == 0 ? "미지정" : "저장 시 등록"
        };
    }

    public ShortcutBinding ToModel() => new()
    {
        Id = Id,
        Action = Action,
        ProfileId = ProfileId,
        Modifiers = Modifiers,
        VirtualKey = VirtualKey,
        Enabled = Enabled
    };
}

public sealed partial class ProfileRowViewModel : ObservableObject
{
    public required SoundChainProfile Model { get; set; }
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _playbackSummary = string.Empty;
    [ObservableProperty] private string _recordingSummary = string.Empty;
    [ObservableProperty] private string _commSummary = string.Empty;
    [ObservableProperty] private string _sasSummary = string.Empty;
}

public sealed partial class EventRuleRowViewModel : ObservableObject
{
    public required EventTriggerRule Model { get; set; }
    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private string _title = string.Empty;
    [ObservableProperty] private string _conditionText = string.Empty;
    [ObservableProperty] private string _actionsText = string.Empty;

    partial void OnEnabledChanged(bool value) => Model.Enabled = value;
}

public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly IConfigService _configService;
    private readonly DeviceSyncService _syncService;
    private readonly ISasApiClient _apiClient;
    private readonly IMacDiscoveryService _discoveryService;
    private readonly IHotKeyManager _hotKeyManager;
    private readonly IStartupManager _startupManager;
    private readonly INotificationService _notificationService;
    private readonly IWindowsAudioController _audioController;
    private readonly IEqualizerApoController _apoController;
    private readonly IUpdateService _updateService;
    private readonly SoundChainEngine _chainEngine;
    private readonly AutomationHostService _automationHost;

    private bool _suppressAttSend;
    private bool _suppressThemeApply;
    private bool _closedViaSave;
    private bool _hasSyncedHardwareOnce;

    public event EventHandler? CheckUpdatesRequested;

    public SettingsViewModel(
        IConfigService configService,
        DeviceSyncService syncService,
        ISasApiClient apiClient,
        IMacDiscoveryService discoveryService,
        IHotKeyManager hotKeyManager,
        IStartupManager startupManager,
        INotificationService notificationService,
        IWindowsAudioController audioController,
        IEqualizerApoController apoController,
        IUpdateService updateService,
        SoundChainEngine chainEngine,
        AutomationHostService automationHost)
    {
        _configService = configService;
        _syncService = syncService;
        _apiClient = apiClient;
        _discoveryService = discoveryService;
        _hotKeyManager = hotKeyManager;
        _startupManager = startupManager;
        _notificationService = notificationService;
        _audioController = audioController;
        _apoController = apoController;
        _updateService = updateService;
        _chainEngine = chainEngine;
        _automationHost = automationHost;

        LoadFromConfig(_configService.Current);
        SyncHardwareFromState(_syncService.CurrentState, _syncService.Status);
        UpdateAutoPowerLiveStatus(_automationHost.LastAutoPowerEvaluation);

        _syncService.SnapshotChanged += OnSnapshotChanged;
        _hotKeyManager.RegistrationStatesChanged += OnRegistrationStatesChanged;
        _automationHost.AutoPowerEvaluated += OnAutoPowerEvaluated;
    }

    public ObservableCollection<ShortcutItemViewModel> Shortcuts { get; } = [];
    public ObservableCollection<ShortcutTargetOption> ShortcutTargetOptions { get; } = [];
    public ObservableCollection<ProfileRowViewModel> Profiles { get; } = [];
    public ObservableCollection<EventRuleRowViewModel> EventRules { get; } = [];

    // New Shortcut Add Bar state
    [ObservableProperty] private ShortcutTargetOption? _selectedNewShortcutTarget;
    [ObservableProperty] private KeyModifiers _pendingShortcutModifiers;
    [ObservableProperty] private int _pendingShortcutVirtualKey;
    [ObservableProperty] private string _pendingShortcutText = "여기를 클릭해 키 입력";
    [ObservableProperty] private bool _isPendingShortcutCapturing;

    [ObservableProperty] private ProfileRowViewModel? _selectedProfile;
    [ObservableProperty] private EventRuleRowViewModel? _selectedEventRule;

    // Connection & Discovery
    [ObservableProperty] private string _deviceHost = string.Empty;
    [ObservableProperty] private int _devicePort = 80;
    [ObservableProperty] private string _deviceMac = string.Empty;
    [ObservableProperty] private string _manualSubnetCidr = string.Empty;
    [ObservableProperty] private bool _autoDiscoverByMac = true;
    [ObservableProperty] private int _requestTimeoutMs = 2500;
    [ObservableProperty] private int _activePollIntervalMs = 750;
    [ObservableProperty] private int _trayPollIntervalMs = 2500;
    [ObservableProperty] private string _connectionTestStatus = string.Empty;
    [ObservableProperty] private bool _isBusyNetwork;

    // Read-only WiFi / Hardware Info
    [ObservableProperty] private string _wifiSsid = "-";
    [ObservableProperty] private string _wifiIp = "-";
    [ObservableProperty] private string _hardwareModel = "-";

    // Secondary Hardware Controls (live)
    [ObservableProperty] private bool _areHardwareControlsEnabled;
    [ObservableProperty] private bool _areAttenuationSlidersEnabled;
    [ObservableProperty] private FftGainLevel _fftGain = FftGainLevel.Db0;
    [ObservableProperty] private bool _isVolumeOn = true;
    [ObservableProperty] private bool _isSpeakerGainHigh;
    [ObservableProperty] private bool _isV333 = true;
    [ObservableProperty] private bool _isSubwooferOn;

    [ObservableProperty] private string _attFirstLabel = "Amp 2";
    [ObservableProperty] private string _attFirstAlias = string.Empty;
    [ObservableProperty] private int _attFirstRaw;
    [ObservableProperty] private string _attFirstDbText = "0.0 dB";

    [ObservableProperty] private string _attSecondLabel = "Amp 3";
    [ObservableProperty] private string _attSecondAlias = string.Empty;
    [ObservableProperty] private int _attSecondRaw;
    [ObservableProperty] private string _attSecondDbText = "0.0 dB";

    // Port Aliases (9 slots)
    [ObservableProperty] private string _sourceAlias1 = string.Empty;
    [ObservableProperty] private string _sourceAlias2 = string.Empty;
    [ObservableProperty] private string _sourceAlias3 = string.Empty;
    [ObservableProperty] private string _ampAlias1 = string.Empty;
    [ObservableProperty] private string _ampAlias2 = string.Empty;
    [ObservableProperty] private string _ampAlias3 = string.Empty;
    [ObservableProperty] private string _speakerAlias1 = string.Empty;
    [ObservableProperty] private string _speakerAlias2 = string.Empty;
    [ObservableProperty] private string _speakerAlias3 = string.Empty;

    // General, Theme & Startup
    public IReadOnlyList<ThemeOption> ThemeOptions { get; } = ThemeService.GetAvailableThemes();
    [ObservableProperty] private ThemeOption? _selectedThemeOption;

    // VU meter sensitivity (dB trim; 0 = 0 dBFS at the right stop)
    [ObservableProperty] private double _vuSensitivityDb = -12;
    [ObservableProperty] private string _vuSensitivityLabel = "-12 dB";

    // VU needle reaction (settings › VU 미터)
    [ObservableProperty] private double _vuAttackMs = 20;
    [ObservableProperty] private string _vuAttackLabel = "20 ms";
    [ObservableProperty] private double _vuReleaseMs = 115;
    [ObservableProperty] private string _vuReleaseLabel = "115 ms";
    [ObservableProperty] private double _vuSlewDegPerSec = 2300;
    [ObservableProperty] private string _vuSlewLabel = "2300 °/s";
    [ObservableProperty] private double _vuTickMs = 60;
    [ObservableProperty] private string _vuTickLabel = "60 ms";

    // Window / rack UI scale (percent; 100 = natural size, the rack still fits smaller windows)
    [ObservableProperty] private double _uiScalePercent = 100;
    [ObservableProperty] private string _uiScaleLabel = "100 %";

    /// <summary>Set while the value comes from the config (no write-back loop while loading).</summary>
    private bool _suppressUiScaleApply;

    partial void OnUiScalePercentChanged(double value)
    {
        UiScaleLabel = $"{value:0} %";

        if (_suppressUiScaleApply)
            return;

        // Live preview: the main view model watches ConfigChanged and re-caps the rack Viewbox.
        double scale = Math.Clamp(value / 100.0, 0.6, 2.0);
        if (Math.Abs(_configService.Current.UiScale - scale) > 0.0001)
            _configService.Update(c => c.UiScale = scale);
    }

    [ObservableProperty] private bool _launchOnWindowsStartup;
    [ObservableProperty] private bool _startMinimizedToTray;
    [ObservableProperty] private bool _minimizeToTrayOnClose = true;
    [ObservableProperty] private bool _autoPowerOnViaShortcut = true;
    [ObservableProperty] private bool _checkUpdatesOnStartup = true;
    [ObservableProperty] private string _equalizerApoConfigPath = string.Empty;
    [ObservableProperty] private string _equalizerApoStatus = string.Empty;
    [ObservableProperty] private string _footerNoticeText = "오디오 조절은 기기에 즉시 반영되며, 나머지 설정은 [적용] 또는 [적용 후 닫기] 시 저장됩니다.";

    public string CurrentVersionLabel => $"현재 버전: v{_updateService.CurrentVersion.ToString(3)}";

    // Notifications
    [ObservableProperty] private bool _notificationsEnabled = true;
    [ObservableProperty] private NotificationStyle _notificationStyle = NotificationStyle.CustomTopRight;
    [ObservableProperty] private int _notificationDurationMs = 2500;
    [ObservableProperty] private bool _notifyOnShortcut = true;
    [ObservableProperty] private bool _notifyOnUiAction;
    [ObservableProperty] private bool _notifyOnConnectionOrDiscovery = true;
    [ObservableProperty] private bool _notifyOnAutomationOrProfile = true;
    [ObservableProperty] private bool _showPlaybackInStatus = true;
    [ObservableProperty] private bool _showProfileInStatus = true;
    [ObservableProperty] private bool _showSourceInStatus = true;
    [ObservableProperty] private bool _showAmpInStatus = true;
    [ObservableProperty] private bool _showSpeakerInStatus = true;
    [ObservableProperty] private bool _showSubwooferInStatus = true;
    [ObservableProperty] private bool _showDisplayInStatus = true;

    // Auto Power (inside Event Trigger tab)
    [ObservableProperty] private bool _autoOnEnabled;
    [ObservableProperty] private bool _autoOffEnabled;
    [ObservableProperty] private int _autoPowerSilenceSeconds = 180;
    [ObservableProperty] private int _autoPowerPlaybackDebounceSeconds = 1;
    [ObservableProperty] private bool _keepAliveOnMediaSession = true;
    [ObservableProperty] private bool _excludedSource1;
    [ObservableProperty] private bool _excludedSource2;
    [ObservableProperty] private bool _excludedSource3;
    [ObservableProperty] private string _source1CheckLabel = "Source 1";
    [ObservableProperty] private string _source2CheckLabel = "Source 2";
    [ObservableProperty] private string _source3CheckLabel = "Source 3";
    [ObservableProperty] private bool _isSource1Used = true;
    [ObservableProperty] private bool _isSource2Used = true;
    [ObservableProperty] private bool _isSource3Used = true;
    [ObservableProperty] private string _autoPowerLiveStatus = "자동 전원 비활성";

    public event EventHandler? CloseRequested;

    public Func<SoundChainProfile?, IReadOnlyList<AudioEndpointInfo>, IReadOnlyList<AudioEndpointInfo>, PortAliases, bool, SoundChainProfile?>? OpenProfileEditorDialog { get; set; }
    public Func<EventTriggerRule?, IReadOnlyList<SoundChainProfile>, IReadOnlyList<AudioEndpointInfo>, PortAliases, bool, EventTriggerRule?>? OpenEventRuleEditorDialog { get; set; }
    public Action<string, string>? OpenQrExportDialog { get; set; }

    [RelayCommand]
    private void ExportMobileQr()
    {
        var aliases = BuildPortAliases();
        var profileModels = Profiles.Select(p => p.Model.Clone()).ToList();
        var payload = QrSyncCodec.Encode(DeviceHost, DevicePort, aliases, profileModels);
        var hostLabel = string.IsNullOrWhiteSpace(DeviceHost) ? "미설정" : $"{DeviceHost}:{DevicePort}";
        var summary = $"기기: {hostLabel} · 프로파일 {profileModels.Count}개 포함 (별칭 포함)";
        OpenQrExportDialog?.Invoke(payload, summary);
    }

    partial void OnSelectedThemeOptionChanged(ThemeOption? value)
    {
        if (_suppressThemeApply || value is null)
            return;

        ThemeService.ApplyTheme(value.Theme);
    }

    partial void OnVuSensitivityDbChanged(double value) =>
        VuSensitivityLabel = $"{value:0} dB";

    partial void OnVuAttackMsChanged(double value) => VuAttackLabel = $"{value:0} ms";

    partial void OnVuReleaseMsChanged(double value) => VuReleaseLabel = $"{value:0} ms";

    partial void OnVuSlewDegPerSecChanged(double value) => VuSlewLabel = $"{value:0} °/s";

    partial void OnVuTickMsChanged(double value) => VuTickLabel = $"{value:0} ms";

    partial void OnSourceAlias1Changed(string value) => RefreshAliasDependentLabels();
    partial void OnSourceAlias2Changed(string value) => RefreshAliasDependentLabels();
    partial void OnSourceAlias3Changed(string value) => RefreshAliasDependentLabels();
    partial void OnAmpAlias1Changed(string value) => RefreshAliasDependentLabels();
    partial void OnAmpAlias2Changed(string value) => RefreshAliasDependentLabels();
    partial void OnAmpAlias3Changed(string value) => RefreshAliasDependentLabels();
    partial void OnSpeakerAlias1Changed(string value) => RefreshAliasDependentLabels();
    partial void OnSpeakerAlias2Changed(string value) => RefreshAliasDependentLabels();
    partial void OnSpeakerAlias3Changed(string value) => RefreshAliasDependentLabels();

    partial void OnAttFirstRawChanged(int value)
    {
        AttFirstDbText = DeviceState.FormatAttenuationDb(value);
        if (_suppressAttSend) return;
        int slot = IsV333 ? 2 : 1;
        _syncService.QueueAttenuationChange(slot, value, immediateCommit: false);
    }

    partial void OnAttSecondRawChanged(int value)
    {
        AttSecondDbText = DeviceState.FormatAttenuationDb(value);
        if (_suppressAttSend) return;
        int slot = IsV333 ? 3 : 2;
        _syncService.QueueAttenuationChange(slot, value, immediateCommit: false);
    }

    public void CommitAttenuation(int channelIndex)
    {
        int slot = IsV333 ? (channelIndex == 0 ? 2 : 3) : (channelIndex == 0 ? 1 : 2);
        int raw = channelIndex == 0 ? AttFirstRaw : AttSecondRaw;
        _syncService.QueueAttenuationChange(slot, raw, immediateCommit: true);
    }

    public void SetPendingShortcutCapture(bool capturing)
    {
        IsPendingShortcutCapturing = capturing;
        if (capturing)
        {
            PendingShortcutText = "키 조합 입력 중...";
            return;
        }

        if (PendingShortcutVirtualKey == 0)
        {
            PendingShortcutText = "여기를 클릭해 키 입력";
            return;
        }

        var tmp = new ShortcutBinding
        {
            Modifiers = PendingShortcutModifiers,
            VirtualKey = PendingShortcutVirtualKey,
            Enabled = true
        };
        PendingShortcutText = tmp.FormatKeyCombo();
    }

    public void SetPendingShortcutCombo(KeyModifiers mods, int vk)
    {
        PendingShortcutModifiers = mods;
        PendingShortcutVirtualKey = vk;
        SetPendingShortcutCapture(false);
    }

    [RelayCommand]
    private void AddShortcut()
    {
        if (SelectedNewShortcutTarget is null || PendingShortcutVirtualKey == 0)
            return;

        var aliases = BuildPortAliases();
        var item = new ShortcutItemViewModel
        {
            Id = Guid.NewGuid(),
            Action = SelectedNewShortcutTarget.Action,
            ProfileId = SelectedNewShortcutTarget.ProfileId,
            DisplayName = DescribeShortcutTarget(SelectedNewShortcutTarget.Action, SelectedNewShortcutTarget.ProfileId, aliases)
        };
        item.UpdateCombo(PendingShortcutModifiers, PendingShortcutVirtualKey, enabled: true);
        Shortcuts.Add(item);

        PendingShortcutModifiers = KeyModifiers.None;
        PendingShortcutVirtualKey = 0;
        SetPendingShortcutCapture(false);
        ApplyLiveShortcutsNow();
        FooterNoticeText = $"단축키 등록됨 ({item.DisplayName}). 유지하려면 [적용] 또는 [적용 후 닫기]를 누르세요.";
    }

    [RelayCommand]
    private void RemoveShortcut(ShortcutItemViewModel item)
    {
        Shortcuts.Remove(item);
        ApplyLiveShortcutsNow();
        FooterNoticeText = "단축키가 즉시 해제(Deregister)되었습니다. 유지하려면 [적용] 또는 [적용 후 닫기]를 누르세요.";
    }

    public void ApplyLiveShortcutsNow()
    {
        _hotKeyManager.ApplyBindings(Shortcuts.Select(s => s.ToModel()));
        var reg = _hotKeyManager.RegistrationStates;
        foreach (var item in Shortcuts)
        {
            item.UpdateRegistrationStatus(reg.TryGetValue(item.Id, out var st) ? st : HotKeyRegistrationState.Unassigned);
        }
    }

    [RelayCommand]
    private void AddProfile()
    {
        if (OpenProfileEditorDialog is null)
            return;

        var created = OpenProfileEditorDialog(
            null,
            _audioController.GetPlaybackEndpoints(),
            _audioController.GetRecordingEndpoints(),
            BuildPortAliases(),
            IsV333 && IsSubwooferOn);

        if (created is null)
            return;

        Profiles.Add(CreateProfileRow(created));
        RefreshAliasDependentLabels();
    }

    [RelayCommand]
    private void EditProfile()
    {
        if (SelectedProfile is null || OpenProfileEditorDialog is null)
            return;

        var updated = OpenProfileEditorDialog(
            SelectedProfile.Model.Clone(),
            _audioController.GetPlaybackEndpoints(),
            _audioController.GetRecordingEndpoints(),
            BuildPortAliases(),
            IsV333 && IsSubwooferOn);

        if (updated is null)
            return;

        SelectedProfile.Model = updated;
        RefreshProfileRow(SelectedProfile);
        RefreshAliasDependentLabels();
        RefreshEventRuleRows();
    }

    [RelayCommand]
    private void DeleteProfile()
    {
        if (SelectedProfile is null)
            return;

        var removedId = SelectedProfile.Model.Id;
        Profiles.Remove(SelectedProfile);

        // Clean up shortcuts pointing to removed profile
        foreach (var s in Shortcuts.Where(x => x.Action == ShortcutAction.ApplyProfile && x.ProfileId == removedId).ToList())
        {
            Shortcuts.Remove(s);
        }

        RefreshAliasDependentLabels();
        RefreshEventRuleRows();
    }

    /// <summary>
    /// Reorders the profile list (TOP 5 rack drawer + tray menu follow this order).
    /// Called by drag &amp; drop in the settings profile list.
    /// </summary>
    public void ReorderProfile(ProfileRowViewModel dragged, ProfileRowViewModel target)
    {
        if (ReferenceEquals(dragged, target))
            return;

        int from = Profiles.IndexOf(dragged);
        int to = Profiles.IndexOf(target);
        if (from < 0 || to < 0)
            return;

        Profiles.Move(from, to);
        SelectedProfile = dragged;
    }

    /// <summary>Moves the selected profile by <paramref name="delta"/> (-1 = up, +1 = down).</summary>
    public void MoveSelectedProfile(int delta)
    {
        if (SelectedProfile is null)
            return;

        int index = Profiles.IndexOf(SelectedProfile);
        int target = index + delta;
        if (index < 0 || target < 0 || target >= Profiles.Count)
            return;

        Profiles.Move(index, target);
        SelectedProfile = Profiles[target];
    }

    [RelayCommand]
    private async Task ApplySelectedProfileNowAsync()
    {
        if (SelectedProfile is null)
            return;

        await _chainEngine.ApplyProfileAsync(SelectedProfile.Model, BuildPortAliases(), allowNotification: true);
    }

    [RelayCommand]
    private void AddEventRule()
    {
        if (OpenEventRuleEditorDialog is null)
            return;

        var created = OpenEventRuleEditorDialog(
            null,
            Profiles.Select(p => p.Model).ToList(),
            _audioController.GetPlaybackEndpoints(),
            BuildPortAliases(),
            IsV333 && IsSubwooferOn);

        if (created is null)
            return;

        EventRules.Add(CreateEventRuleRow(created));
    }

    [RelayCommand]
    private void EditEventRule()
    {
        if (SelectedEventRule is null || OpenEventRuleEditorDialog is null)
            return;

        var updated = OpenEventRuleEditorDialog(
            SelectedEventRule.Model.Clone(),
            Profiles.Select(p => p.Model).ToList(),
            _audioController.GetPlaybackEndpoints(),
            BuildPortAliases(),
            IsV333 && IsSubwooferOn);

        if (updated is null)
            return;

        SelectedEventRule.Model = updated;
        RefreshEventRuleRow(SelectedEventRule);
    }

    [RelayCommand]
    private void DeleteEventRule()
    {
        if (SelectedEventRule is null)
            return;

        EventRules.Remove(SelectedEventRule);
    }

    [RelayCommand]
    private async Task TestEventRuleNowAsync()
    {
        if (SelectedEventRule is null)
            return;

        await _chainEngine.ExecuteRuleActionsAsync(SelectedEventRule.Model);
    }

    [RelayCommand]
    private async Task SelectFftGainAsync(string levelName)
    {
        if (!AreHardwareControlsEnabled || !Enum.TryParse<FftGainLevel>(levelName, out var gain))
            return;

        await _syncService.SetFftGainAsync(gain);
    }

    [RelayCommand]
    private async Task SetVolumeOnAsync(string onStr)
    {
        if (!AreHardwareControlsEnabled || !bool.TryParse(onStr, out var on))
            return;

        await _syncService.SetVolumeOnAsync(on);
    }

    [RelayCommand]
    private async Task SetSpeakerGainHighAsync(string highStr)
    {
        if (!AreHardwareControlsEnabled || !bool.TryParse(highStr, out var high))
            return;

        await _syncService.SetSpeakerGainHighAsync(high);
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        var probeUri = BuildTempUri();
        if (string.IsNullOrWhiteSpace(probeUri))
        {
            ConnectionTestStatus = "먼저 기기의 IP 주소 또는 호스트명을 입력하세요.";
            return;
        }

        IsBusyNetwork = true;
        ConnectionTestStatus = "연결 테스트 중...";
        try
        {
            var state = await _apiClient.TryGetStateAsync(probeUri, Math.Clamp(RequestTimeoutMs, 500, 10000));
            if (state is null)
            {
                ConnectionTestStatus = $"연결 실패: {probeUri} 응답 없음";
                return;
            }

            WifiSsid = string.IsNullOrWhiteSpace(state.Ssid) ? "-" : state.Ssid;
            WifiIp = string.IsNullOrWhiteSpace(state.Ip) ? "-" : state.Ip;
            HardwareModel = state.IsV333 ? "S.A.S Selector (3-CH V333)" : "S.A.S Selector (Legacy)";

            var mac = await _discoveryService.ResolveMacForHostAsync(
                string.IsNullOrWhiteSpace(state.Ip) ? DeviceHost : state.Ip);
            if (!string.IsNullOrWhiteSpace(mac) && string.IsNullOrWhiteSpace(DeviceMac))
            {
                DeviceMac = mac;
            }

            ConnectionTestStatus = $"연결 성공! ({WifiSsid} / {WifiIp}, {(state.IsPoweredOn ? "POWER ON" : "POWER OFF")})";
        }
        finally
        {
            IsBusyNetwork = false;
        }
    }

    [RelayCommand]
    private async Task FindByMacAsync()
    {
        var normalized = MacAddressHelper.Normalize(DeviceMac);
        if (string.IsNullOrEmpty(normalized))
        {
            ConnectionTestStatus = "유효한 MAC 주소를 입력하세요 (예: AA:BB:CC:DD:EE:FF).";
            return;
        }

        DeviceMac = normalized;
        IsBusyNetwork = true;
        ConnectionTestStatus = $"서브넷에서 {normalized} 탐색 중...";
        try
        {
            var found = await _discoveryService.DiscoverByMacAsync(
                normalized,
                DevicePort,
                ManualSubnetCidr,
                Math.Clamp(RequestTimeoutMs, 500, 10000));

            if (found is null)
            {
                ConnectionTestStatus = "기기를 찾지 못했습니다. 기기 전원 및 동일 네트워크 연결을 확인하세요.";
                return;
            }

            DeviceHost = found.IpAddress;
            WifiSsid = string.IsNullOrWhiteSpace(found.State.Ssid) ? "-" : found.State.Ssid;
            WifiIp = found.IpAddress;
            ConnectionTestStatus = $"기기 발견: {found.IpAddress} (SSID: {WifiSsid}) — 저장을 누르면 적용됩니다.";
        }
        finally
        {
            IsBusyNetwork = false;
        }
    }

    [RelayCommand]
    private void ResetAliases()
    {
        SourceAlias1 = SourceAlias2 = SourceAlias3 = string.Empty;
        AmpAlias1 = AmpAlias2 = AmpAlias3 = string.Empty;
        SpeakerAlias1 = SpeakerAlias2 = SpeakerAlias3 = string.Empty;
    }

    [RelayCommand]
    private void TestNotification()
    {
        var previewOptions = new NotificationOptions
        {
            Enabled = true,
            Style = NotificationStyle,
            DurationMs = NotificationDurationMs,
            NotifyOnShortcut = true,
            NotifyOnUiAction = true,
            NotifyOnConnectionOrDiscovery = true,
            NotifyOnAutomationOrProfile = true,
            ShowPlaybackInStatus = ShowPlaybackInStatus,
            ShowProfileInStatus = ShowProfileInStatus,
            ShowSourceInStatus = ShowSourceInStatus,
            ShowAmpInStatus = ShowAmpInStatus,
            ShowSpeakerInStatus = ShowSpeakerInStatus,
            ShowSubwooferInStatus = ShowSubwooferInStatus,
            ShowDisplayInStatus = ShowDisplayInStatus
        };

        _notificationService.ShowChainStatus(_syncService.CurrentState, _syncService.Status, BuildPortAliases(), previewOptions);
    }

    partial void OnEqualizerApoConfigPathChanged(string value) => RefreshApoStatus();

    private void RefreshApoStatus()
    {
        var resolved = _apoController.ResolveTargetConfigPath(EqualizerApoConfigPath);
        if (string.IsNullOrWhiteSpace(resolved))
        {
            EqualizerApoStatus = "Equalizer APO의 config.txt 경로를 찾지 못했습니다. [찾아보기...]로 직접 지정해 주세요.";
            return;
        }

        bool exists = System.IO.File.Exists(resolved);
        EqualizerApoStatus = string.IsNullOrWhiteSpace(EqualizerApoConfigPath)
            ? (exists ? $"자동 감지됨: {resolved}" : $"자동 감지 경로 (파일 없음): {resolved}")
            : (exists ? $"지정된 경로: {resolved}" : $"지정된 경로에 파일이 없습니다: {resolved}");
    }

    [RelayCommand]
    private void AutoDetectApoPath()
    {
        EqualizerApoConfigPath = string.Empty;
        RefreshApoStatus();
    }

    [RelayCommand]
    private void RestoreApoBackup()
    {
        var result = _apoController.RestoreOriginalBackup(EqualizerApoConfigPath);
        EqualizerApoStatus = result.Success
            ? "Equalizer APO 원본 백업(config.sas-backup.txt)으로 복원했습니다."
            : (result.ErrorMessage ?? "원본 백업 복원에 실패했습니다.");
        FooterNoticeText = EqualizerApoStatus;
    }

    [RelayCommand]
    private void CheckUpdates() => CheckUpdatesRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void Apply()
    {
        PersistAllSettings();
        FooterNoticeText = "설정이 적용 및 저장되었습니다.";
    }

    [RelayCommand]
    private void Save()
    {
        PersistAllSettings();
        _closedViaSave = true;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void PersistAllSettings()
    {
        _configService.Update(c =>
        {
            c.DeviceHost = DeviceHost;
            c.DevicePort = DevicePort;
            c.DeviceMac = MacAddressHelper.Normalize(DeviceMac);
            c.ManualSubnetCidr = ManualSubnetCidr.Trim();
            c.AutoDiscoverByMac = AutoDiscoverByMac;
            c.RequestTimeoutMs = RequestTimeoutMs;
            c.ActivePollIntervalMs = ActivePollIntervalMs;
            c.TrayPollIntervalMs = TrayPollIntervalMs;

            c.Theme = SelectedThemeOption?.Theme ?? AppTheme.HiFiMidnight;
            c.LaunchOnWindowsStartup = LaunchOnWindowsStartup;
            c.StartMinimizedToTray = StartMinimizedToTray;
            c.MinimizeToTrayOnClose = MinimizeToTrayOnClose;
            c.VuSensitivityDb = VuSensitivityDb;
            c.VuAttackMs = VuAttackMs;
            c.VuReleaseMs = VuReleaseMs;
            c.VuSlewDegPerSec = VuSlewDegPerSec;
            c.VuTickMs = (int)Math.Round(VuTickMs);
            c.UiScale = Math.Clamp(UiScalePercent / 100.0, 0.6, 2.0);
            c.AutoPowerOnViaShortcut = AutoPowerOnViaShortcut;
            c.CheckUpdatesOnStartup = CheckUpdatesOnStartup;
            c.EqualizerApoConfigPath = EqualizerApoConfigPath.Trim();

            c.PortAliases = BuildPortAliases();

            c.Notifications.Enabled = NotificationsEnabled;
            c.Notifications.Style = NotificationStyle;
            c.Notifications.DurationMs = NotificationDurationMs;
            c.Notifications.NotifyOnShortcut = NotifyOnShortcut;
            c.Notifications.NotifyOnUiAction = NotifyOnUiAction;
            c.Notifications.NotifyOnConnectionOrDiscovery = NotifyOnConnectionOrDiscovery;
            c.Notifications.NotifyOnAutomationOrProfile = NotifyOnAutomationOrProfile;
            c.Notifications.ShowPlaybackInStatus = ShowPlaybackInStatus;
            c.Notifications.ShowProfileInStatus = ShowProfileInStatus;
            c.Notifications.ShowSourceInStatus = ShowSourceInStatus;
            c.Notifications.ShowAmpInStatus = ShowAmpInStatus;
            c.Notifications.ShowSpeakerInStatus = ShowSpeakerInStatus;
            c.Notifications.ShowSubwooferInStatus = ShowSubwooferInStatus;
            c.Notifications.ShowDisplayInStatus = ShowDisplayInStatus;

            c.Profiles = Profiles.Select(p => p.Model.Clone()).ToList();
            c.EventTriggers = EventRules.Select(r => r.Model.Clone()).ToList();
            c.Shortcuts = Shortcuts.Select(s => s.ToModel()).ToList();

            c.AutoPower.AutoOnEnabled = AutoOnEnabled;
            c.AutoPower.AutoOffEnabled = AutoOffEnabled;
            c.AutoPower.SilenceTimeoutSeconds = AutoPowerSilenceSeconds;
            c.AutoPower.PlaybackDebounceSeconds = AutoPowerPlaybackDebounceSeconds;
            c.AutoPower.AudioScope = AutoPowerAudioScope.MappedPcDevicesOnly;
            c.AutoPower.KeepAliveOnMediaSession = KeepAliveOnMediaSession;
            c.AutoPower.ExcludedSasSources = [ExcludedSource1, ExcludedSource2, ExcludedSource3];
        });

        _startupManager.ApplyStartupSetting(LaunchOnWindowsStartup, StartMinimizedToTray);
    }

    public void RevertUnsavedChangesIfNotSaved()
    {
        if (!_closedViaSave)
        {
            var savedCfg = _configService.Current;
            ThemeService.ApplyTheme(savedCfg.Theme);
            _hotKeyManager.ApplyBindings(savedCfg.Shortcuts);
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        RevertUnsavedChangesIfNotSaved();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void LoadFromConfig(AppConfig cfg)
    {
        DeviceHost = cfg.DeviceHost;
        DevicePort = cfg.DevicePort;
        DeviceMac = cfg.DeviceMac;
        ManualSubnetCidr = cfg.ManualSubnetCidr;
        AutoDiscoverByMac = cfg.AutoDiscoverByMac;
        RequestTimeoutMs = cfg.RequestTimeoutMs;
        ActivePollIntervalMs = cfg.ActivePollIntervalMs;
        TrayPollIntervalMs = cfg.TrayPollIntervalMs;

        _suppressThemeApply = true;
        try
        {
            SelectedThemeOption = ThemeOptions.FirstOrDefault(t => t.Theme == cfg.Theme) ?? ThemeOptions[0];
        }
        finally
        {
            _suppressThemeApply = false;
        }
        LaunchOnWindowsStartup = cfg.LaunchOnWindowsStartup || _startupManager.IsStartupEnabled();
        StartMinimizedToTray = cfg.StartMinimizedToTray;
        MinimizeToTrayOnClose = cfg.MinimizeToTrayOnClose;
        VuSensitivityDb = cfg.VuSensitivityDb;
        VuAttackMs = cfg.VuAttackMs;
        VuReleaseMs = cfg.VuReleaseMs;
        VuSlewDegPerSec = cfg.VuSlewDegPerSec;
        VuTickMs = cfg.VuTickMs;

        _suppressUiScaleApply = true;
        try
        {
            UiScalePercent = Math.Round(cfg.UiScale * 100);
        }
        finally
        {
            _suppressUiScaleApply = false;
        }
        AutoPowerOnViaShortcut = cfg.AutoPowerOnViaShortcut;
        CheckUpdatesOnStartup = cfg.CheckUpdatesOnStartup;
        EqualizerApoConfigPath = cfg.EqualizerApoConfigPath;
        RefreshApoStatus();

        SourceAlias1 = cfg.PortAliases.Sources[0];
        SourceAlias2 = cfg.PortAliases.Sources[1];
        SourceAlias3 = cfg.PortAliases.Sources[2];
        AmpAlias1 = cfg.PortAliases.Amps[0];
        AmpAlias2 = cfg.PortAliases.Amps[1];
        AmpAlias3 = cfg.PortAliases.Amps[2];
        SpeakerAlias1 = cfg.PortAliases.Speakers[0];
        SpeakerAlias2 = cfg.PortAliases.Speakers[1];
        SpeakerAlias3 = cfg.PortAliases.Speakers[2];

        NotificationsEnabled = cfg.Notifications.Enabled;
        NotificationStyle = cfg.Notifications.Style;
        NotificationDurationMs = cfg.Notifications.DurationMs;
        NotifyOnShortcut = cfg.Notifications.NotifyOnShortcut;
        NotifyOnUiAction = cfg.Notifications.NotifyOnUiAction;
        NotifyOnConnectionOrDiscovery = cfg.Notifications.NotifyOnConnectionOrDiscovery;
        NotifyOnAutomationOrProfile = cfg.Notifications.NotifyOnAutomationOrProfile;
        ShowPlaybackInStatus = cfg.Notifications.ShowPlaybackInStatus;
        ShowProfileInStatus = cfg.Notifications.ShowProfileInStatus;
        ShowSourceInStatus = cfg.Notifications.ShowSourceInStatus;
        ShowAmpInStatus = cfg.Notifications.ShowAmpInStatus;
        ShowSpeakerInStatus = cfg.Notifications.ShowSpeakerInStatus;
        ShowSubwooferInStatus = cfg.Notifications.ShowSubwooferInStatus;
        ShowDisplayInStatus = cfg.Notifications.ShowDisplayInStatus;

        AutoOnEnabled = cfg.AutoPower.AutoOnEnabled;
        AutoOffEnabled = cfg.AutoPower.AutoOffEnabled;
        AutoPowerSilenceSeconds = cfg.AutoPower.SilenceTimeoutSeconds;
        AutoPowerPlaybackDebounceSeconds = cfg.AutoPower.PlaybackDebounceSeconds;
        KeepAliveOnMediaSession = cfg.AutoPower.KeepAliveOnMediaSession;
        ExcludedSource1 = cfg.AutoPower.ExcludedSasSources[0];
        ExcludedSource2 = cfg.AutoPower.ExcludedSasSources[1];
        ExcludedSource3 = cfg.AutoPower.ExcludedSasSources[2];

        Profiles.Clear();
        foreach (var p in cfg.Profiles)
        {
            Profiles.Add(CreateProfileRow(p.Clone()));
        }

        EventRules.Clear();
        foreach (var r in cfg.EventTriggers)
        {
            EventRules.Add(CreateEventRuleRow(r.Clone()));
        }

        Shortcuts.Clear();
        var regStates = _hotKeyManager.RegistrationStates;
        foreach (var b in cfg.Shortcuts.Where(x => x.VirtualKey != 0))
        {
            var vm = new ShortcutItemViewModel
            {
                Id = b.Id,
                Action = b.Action,
                ProfileId = b.ProfileId
            };
            vm.UpdateCombo(b.Modifiers, b.VirtualKey, b.Enabled);
            vm.UpdateRegistrationStatus(regStates.TryGetValue(b.Id, out var st) ? st : HotKeyRegistrationState.Unassigned);
            Shortcuts.Add(vm);
        }

        RefreshAliasDependentLabels();
    }

    private PortAliases BuildPortAliases() => new()
    {
        Sources = [SourceAlias1.Trim(), SourceAlias2.Trim(), SourceAlias3.Trim()],
        Amps = [AmpAlias1.Trim(), AmpAlias2.Trim(), AmpAlias3.Trim()],
        Speakers = [SpeakerAlias1.Trim(), SpeakerAlias2.Trim(), SpeakerAlias3.Trim()]
    };

    private ProfileRowViewModel CreateProfileRow(SoundChainProfile p)
    {
        var row = new ProfileRowViewModel { Model = p };
        RefreshProfileRow(row);
        return row;
    }

    private void RefreshProfileRow(ProfileRowViewModel row)
    {
        var p = row.Model;
        row.Name = p.Name;
        row.PlaybackSummary = p.PlaybackDeviceName ?? "변경 안 함";
        row.RecordingSummary = p.RecordingDeviceName ?? "변경 안 함";

        var commParts = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(p.CommunicationPlaybackDeviceName))
            commParts.Add($"재생: {p.CommunicationPlaybackDeviceName}");
        if (!string.IsNullOrWhiteSpace(p.CommunicationRecordingDeviceName))
            commParts.Add($"녹음: {p.CommunicationRecordingDeviceName}");
        row.CommSummary = commParts.Count == 0 ? "변경 안 함" : string.Join(" / ", commParts);

        var apo = p.FormatApoSummary();
        var sas = p.FormatSasChainSummary(BuildPortAliases());
        row.SasSummary = apo is null ? sas : $"{sas}  ·  {apo}";
    }

    private EventRuleRowViewModel CreateEventRuleRow(EventTriggerRule r)
    {
        var row = new EventRuleRowViewModel { Model = r, Enabled = r.Enabled };
        RefreshEventRuleRow(row);
        return row;
    }

    private void RefreshEventRuleRow(EventRuleRowViewModel row)
    {
        var aliases = BuildPortAliases();
        var profiles = Profiles.Select(p => p.Model).ToList();
        var cond = row.Model.FormatConditionSummary(aliases);

        row.Enabled = row.Model.Enabled;
        row.Title = string.IsNullOrWhiteSpace(row.Model.Name) ? cond : row.Model.Name;
        row.ConditionText = cond;
        row.ActionsText = string.Join("  →  ", row.Model.Actions.Select(a => a.FormatDescription(profiles, aliases)));
    }

    private void RefreshEventRuleRows()
    {
        foreach (var row in EventRules) RefreshEventRuleRow(row);
    }

    private static string FormatSourceLabel(PortAliases aliases, int index)
    {
        var text = PortAliasHelper.FormatDisplay(aliases, PortKind.Source, index);
        return PortAliasHelper.IsSlotUsed(aliases, PortKind.Source, index) ? text : $"{text} (미사용)";
    }

    private void RefreshAliasDependentLabels()
    {
        var aliases = BuildPortAliases();

        IsSource1Used = PortAliasHelper.IsSlotUsed(aliases, PortKind.Source, 0);
        IsSource2Used = PortAliasHelper.IsSlotUsed(aliases, PortKind.Source, 1);
        IsSource3Used = PortAliasHelper.IsSlotUsed(aliases, PortKind.Source, 2);

        Source1CheckLabel = FormatSourceLabel(aliases, 0);
        Source2CheckLabel = FormatSourceLabel(aliases, 1);
        Source3CheckLabel = FormatSourceLabel(aliases, 2);

        if (IsV333)
        {
            AttFirstLabel = "Amp 2";
            AttFirstAlias = PortAliasHelper.GetAlias(aliases, PortKind.Amp, 1) ?? string.Empty;
            AttSecondLabel = "Amp 3";
            AttSecondAlias = PortAliasHelper.GetAlias(aliases, PortKind.Amp, 2) ?? string.Empty;
        }
        else
        {
            AttFirstLabel = "OUT 1";
            AttFirstAlias = string.Empty;
            AttSecondLabel = "OUT 2";
            AttSecondAlias = string.Empty;
        }

        // Rebuild Dropdown options ONLY when options actually changed (prevents open ComboBox jump/focus reset during 750ms polling)
        bool subLocked = IsV333 && IsSubwooferOn;
        var desiredTargets = new List<ShortcutTargetOption>(20)
        {
            new(ShortcutAction.PowerToggle, null, "Power 토글"),
            new(ShortcutAction.PowerOn, null, "Power 켜기"),
            new(ShortcutAction.PowerOff, null, "Power 끄기")
        };

        // Ports marked "미사용" (disable) are skipped; blank aliases keep the default slot name.
        for (int i = 0; i < PortAliases.SlotCount; i++)
        {
            if (PortAliasHelper.IsSlotUsed(aliases, PortKind.Source, i))
                desiredTargets.Add(new(ShortcutAction.Source1 + i, null, PortAliasHelper.FormatDisplay(aliases, PortKind.Source, i)));
        }
        desiredTargets.Add(new(ShortcutAction.SourceNext, null, "다음 Source 순환"));

        for (int i = 0; i < PortAliases.SlotCount; i++)
        {
            if (PortAliasHelper.IsSlotUsed(aliases, PortKind.Amp, i))
                desiredTargets.Add(new(ShortcutAction.Amp1 + i, null, PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, i)));
        }
        desiredTargets.Add(new(ShortcutAction.AmpNext, null, "다음 Amp 순환"));

        for (int i = 0; i < PortAliases.SlotCount; i++)
        {
            if (!PortAliasHelper.IsSlotUsed(aliases, PortKind.Speaker, i))
                continue;
            if (subLocked && i > 1)
                continue;
            desiredTargets.Add(new(ShortcutAction.SpeakerA + i, null, PortAliasHelper.FormatDisplay(aliases, PortKind.Speaker, i)));
        }
        desiredTargets.Add(new(ShortcutAction.SpeakerNext, null, "다음 Speaker 순환"));
        desiredTargets.Add(new(ShortcutAction.SubwooferToggle, null, "Subwoofer 토글"));
        desiredTargets.Add(new(ShortcutAction.ShowCurrentChain, null, "현재 S.A.S 체인 상태 표시"));
        desiredTargets.Add(new(ShortcutAction.ShowHideWindow, null, "창 열기 / 숨기기"));
        desiredTargets.Add(new(ShortcutAction.RadioPanelToggle, null, "라디오 패널 열기 / 닫기"));
        desiredTargets.Add(new(ShortcutAction.RadioPlayToggle, null, "라디오 재생 / 정지"));
        for (int i = 0; i < 6; i++)
            desiredTargets.Add(new(ShortcutAction.RadioPreset1 + i, null, $"라디오 프리셋 {i + 1}"));

        foreach (var p in Profiles)
        {
            desiredTargets.Add(new(ShortcutAction.ApplyProfile, p.Model.Id, $"Profile: {p.Model.Name}"));
        }

        if (!ShortcutTargetOptions.SequenceEqual(desiredTargets))
        {
            var prevAction = SelectedNewShortcutTarget?.Action;
            var prevProfileId = SelectedNewShortcutTarget?.ProfileId;

            ShortcutTargetOptions.Clear();
            foreach (var target in desiredTargets)
            {
                ShortcutTargetOptions.Add(target);
            }

            SelectedNewShortcutTarget = ShortcutTargetOptions.FirstOrDefault(o =>
                o.Action == prevAction && o.ProfileId == prevProfileId) ?? ShortcutTargetOptions.FirstOrDefault();
        }

        foreach (var item in Shortcuts)
        {
            var nextName = DescribeShortcutTarget(item.Action, item.ProfileId, aliases);
            if (!string.Equals(item.DisplayName, nextName, StringComparison.Ordinal))
                item.DisplayName = nextName;
        }

        foreach (var row in Profiles)
        {
            RefreshProfileRow(row);
        }
    }

    private string DescribeShortcutTarget(ShortcutAction action, Guid? profileId, PortAliases aliases) => action switch
    {
        ShortcutAction.PowerToggle => "Power 토글",
        ShortcutAction.PowerOn => "Power 켜기",
        ShortcutAction.PowerOff => "Power 끄기",
        ShortcutAction.Source1 => PortAliasHelper.FormatDisplay(aliases, PortKind.Source, 0),
        ShortcutAction.Source2 => PortAliasHelper.FormatDisplay(aliases, PortKind.Source, 1),
        ShortcutAction.Source3 => PortAliasHelper.FormatDisplay(aliases, PortKind.Source, 2),
        ShortcutAction.SourceNext => "다음 Source 순환",
        ShortcutAction.Amp1 => PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, 0),
        ShortcutAction.Amp2 => PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, 1),
        ShortcutAction.Amp3 => PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, 2),
        ShortcutAction.AmpNext => "다음 Amp 순환",
        ShortcutAction.SpeakerA => PortAliasHelper.FormatDisplay(aliases, PortKind.Speaker, 0),
        ShortcutAction.SpeakerB => PortAliasHelper.FormatDisplay(aliases, PortKind.Speaker, 1),
        ShortcutAction.SpeakerC => PortAliasHelper.FormatDisplay(aliases, PortKind.Speaker, 2),
        ShortcutAction.SpeakerNext => "다음 Speaker 순환",
        ShortcutAction.SubwooferToggle => "Subwoofer 토글",
        ShortcutAction.ShowCurrentChain => "현재 S.A.S 체인 상태 표시",
        ShortcutAction.ShowHideWindow => "창 열기 / 숨기기",
        ShortcutAction.RadioPanelToggle => "라디오 패널 열기 / 닫기",
        ShortcutAction.RadioPlayToggle => "라디오 재생 / 정지",
        >= ShortcutAction.RadioPreset1 and <= ShortcutAction.RadioPreset6 =>
            $"라디오 프리셋 {action - ShortcutAction.RadioPreset1 + 1}",
        ShortcutAction.ApplyProfile => $"Profile: {Profiles.FirstOrDefault(p => p.Model.Id == profileId)?.Model.Name ?? "(삭제됨)"}",
        _ => action.ToString()
    };

    private string BuildTempUri()
    {
        var tmp = new AppConfig { DeviceHost = DeviceHost, DevicePort = DevicePort };
        return tmp.BuildBaseUri();
    }

    private void OnSnapshotChanged(object? sender, SyncSnapshot snapshot)
    {
        Application.Current?.Dispatcher.BeginInvoke(() => SyncHardwareFromState(snapshot.State, snapshot.Status));
    }

    private void OnRegistrationStatesChanged(object? sender, EventArgs e)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            var reg = _hotKeyManager.RegistrationStates;
            foreach (var item in Shortcuts)
            {
                item.UpdateRegistrationStatus(reg.TryGetValue(item.Id, out var st) ? st : HotKeyRegistrationState.Unassigned);
            }
        });
    }

    private void OnAutoPowerEvaluated(object? sender, AutoPowerEvaluation eval)
    {
        Application.Current?.Dispatcher.BeginInvoke(() => UpdateAutoPowerLiveStatus(eval));
    }

    private void UpdateAutoPowerLiveStatus(AutoPowerEvaluation eval)
    {
        AutoPowerLiveStatus = eval.StatusMessage;
    }

    private void SyncHardwareFromState(DeviceState? state, ConnectionStatus status)
    {
        if (state is null || status == ConnectionStatus.Offline)
        {
            AreHardwareControlsEnabled = false;
            AreAttenuationSlidersEnabled = false;
            return;
        }

        bool prevV333 = IsV333;
        bool prevSub = IsSubwooferOn;

        IsV333 = state.IsV333;
        IsSubwooferOn = state.IsSubwooferOn;
        AreHardwareControlsEnabled = status == ConnectionStatus.Online && state.AreControlsEnabled;
        AreAttenuationSlidersEnabled = status == ConnectionStatus.Online && !state.IsAttenuationDisabled;

        FftGain = state.FftGain;
        IsVolumeOn = state.IsVolumeOn;
        IsSpeakerGainHigh = state.IsSpeakerGainHigh;
        WifiSsid = string.IsNullOrWhiteSpace(state.Ssid) ? "-" : state.Ssid;
        WifiIp = string.IsNullOrWhiteSpace(state.Ip) ? "-" : state.Ip;
        HardwareModel = state.IsV333 ? "S.A.S Selector (3-CH V333)" : "S.A.S Selector (Legacy)";

        _suppressAttSend = true;
        try
        {
            int slot1 = state.IsV333 ? 2 : 1;
            int slot2 = state.IsV333 ? 3 : 2;
            if (!_syncService.IsAttenuationDragging(slot1))
                AttFirstRaw = state.IsV333 ? state.Att2Raw : state.Att1Raw;
            if (!_syncService.IsAttenuationDragging(slot2))
                AttSecondRaw = state.IsV333 ? state.Att3Raw : state.Att2Raw;
        }
        finally
        {
            _suppressAttSend = false;
        }

        if (!_hasSyncedHardwareOnce || prevV333 != IsV333 || prevSub != IsSubwooferOn)
        {
            _hasSyncedHardwareOnce = true;
            RefreshAliasDependentLabels();
        }
    }

    public void Dispose()
    {
        _syncService.SnapshotChanged -= OnSnapshotChanged;
        _hotKeyManager.RegistrationStatesChanged -= OnRegistrationStatesChanged;
        _automationHost.AutoPowerEvaluated -= OnAutoPowerEvaluated;
    }
}
