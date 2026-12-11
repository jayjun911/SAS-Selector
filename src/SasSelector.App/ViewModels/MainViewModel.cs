using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SasSelector.App.Services;
using SasSelector.Core.Models;
using SasSelector.Core.Services;

namespace SasSelector.App.ViewModels;

public sealed partial class PortSlotViewModel : ObservableObject
{
    public PortKind Kind { get; init; }
    public int Index { get; init; }

    [ObservableProperty] private string _slotCode = string.Empty;
    [ObservableProperty] private string? _alias;
    [ObservableProperty] private string _primaryLabel = string.Empty;
    [ObservableProperty] private string _tooltipText = string.Empty;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isEnabled;
    [ObservableProperty] private bool _isSubwooferLocked;
    [ObservableProperty] private bool _isUnused;

    public bool HasAlias => !string.IsNullOrWhiteSpace(Alias);

    /// <summary>Slot code stays visible for unused ports so users can see which port is disabled.</summary>
    public bool ShowSlotCode => HasAlias || IsUnused;

    partial void OnAliasChanged(string? value)
    {
        OnPropertyChanged(nameof(HasAlias));
        OnPropertyChanged(nameof(ShowSlotCode));
    }

    partial void OnIsUnusedChanged(bool value) => OnPropertyChanged(nameof(ShowSlotCode));
}

public sealed partial class QuickProfileItemViewModel : ObservableObject
{
    public Guid Id { get; init; }
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _tooltipText = string.Empty;
    [ObservableProperty] private bool _isActive;
}

/// <summary>Rack skin option shown in the MORE drawer combo box.</summary>
/// <remarks>Custom ComboBox templates bind the selection box to <c>SelectionBoxItem</c> and
/// <c>DisplayMemberPath</c> only affects the generated dropdown items, so the closed box would
/// show the record's synthesized ToString. Override it to show the skin name (same pattern as
/// <see cref="SasSelector.Core.Services.AudioEndpointInfo"/>).</remarks>
public sealed record RackSkinOption(RackSkinKind Kind, string Name, string LogoPath, string LogoOffPath)
{
    public override string ToString() => Name;
}

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly DeviceSyncService _syncService;
    private readonly IConfigService _configService;
    private readonly INotificationService _notificationService;
    private readonly SoundChainEngine _chainEngine;
    private readonly AutoPowerController _autoPowerController;
    private readonly IWindowsAudioController _audioController;

    private DeviceState? _lastState;
    private ConnectionStatus _lastStatus = ConnectionStatus.Connecting;
    private bool _suppressPlaybackSelection;
    private readonly DispatcherTimer _vuTimer;

    public MainViewModel(
        DeviceSyncService syncService,
        IConfigService configService,
        INotificationService notificationService,
        SoundChainEngine chainEngine,
        AutoPowerController autoPowerController,
        IWindowsAudioController audioController)
    {
        _syncService = syncService;
        _configService = configService;
        _notificationService = notificationService;
        _chainEngine = chainEngine;
        _autoPowerController = autoPowerController;
        _audioController = audioController;

        for (int i = 0; i < PortAliases.SlotCount; i++)
        {
            Sources.Add(new PortSlotViewModel { Kind = PortKind.Source, Index = i });
            Amps.Add(new PortSlotViewModel { Kind = PortKind.Amp, Index = i });
            Speakers.Add(new PortSlotViewModel { Kind = PortKind.Speaker, Index = i });
        }

        _syncService.SnapshotChanged += OnSnapshotChanged;
        _configService.ConfigChanged += OnConfigChanged;
        _chainEngine.ActiveProfileChanged += OnActiveProfileChanged;
        _audioController.DefaultPlaybackDeviceChanged += OnAudioDefaultPlaybackChanged;
        _audioController.EndpointsChanged += OnAudioEndpointsChanged;

        RefreshPlaybackDevices();
        RebuildViewFromState(_syncService.Status, _syncService.CurrentState, _syncService.ActiveBaseUri);
        _vuTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(60)
        };
        _vuTimer.Tick += (_, _) => UpdateVuMeters();
        _vuTimer.Start();
    }

    public ObservableCollection<PortSlotViewModel> Sources { get; } = [];
    public ObservableCollection<PortSlotViewModel> Amps { get; } = [];
    public ObservableCollection<PortSlotViewModel> Speakers { get; } = [];
    public ObservableCollection<QuickProfileItemViewModel> QuickProfiles { get; } = [];
    public ObservableCollection<QuickProfileItemViewModel> TopQuickProfiles { get; } = [];
    public ObservableCollection<AudioEndpointInfo> PlaybackDevices { get; } = [];

    [ObservableProperty] private AudioEndpointInfo? _selectedPlaybackDevice;
    [ObservableProperty] private bool _showQuickProfiles;

    [ObservableProperty] private bool _isOnline;
    [ObservableProperty] private bool _isOffline;
    [ObservableProperty] private bool _isDiscovering;
    [ObservableProperty] private string _connectionLabel = "연결 중...";
    [ObservableProperty] private string _endpointLabel = string.Empty;
    [ObservableProperty] private string _bannerText = string.Empty;
    [ObservableProperty] private bool _showBanner;

    [ObservableProperty] private bool _isPoweredOn;
    [ObservableProperty] private bool _isPowerButtonEnabled = true;
    [ObservableProperty] private bool _areControlsEnabled;
    [ObservableProperty] private bool _isHardwareMenuLocked;
    [ObservableProperty] private string _powerTitle = "POWER OFF";
    [ObservableProperty] private string _powerSubtitle = "연결 대기 중";

    [ObservableProperty] private OperatingMode _currentMode = OperatingMode.Select;
    [ObservableProperty] private bool _isTestMode;
    [ObservableProperty] private bool _showBypassMode;
    [ObservableProperty] private bool _showMatrixSelectors = true;
    [ObservableProperty] private string _modeHint = string.Empty;

    [ObservableProperty] private DisplayMode _currentDisplay = DisplayMode.Fft;
    [ObservableProperty] private bool _isDisplayEnabled;
    [ObservableProperty] private bool _isSubwooferVisible = true;
    [ObservableProperty] private bool _isSubwooferOn;
    [ObservableProperty] private string _subwooferHint = "Speaker C 일반 스피커로 사용 중";

    // McIntosh rack skin: chain drawer + VU needles (PC playback level)
    [ObservableProperty] private bool _isChainDrawerOpen;
    [ObservableProperty] private double _vuLeftAngle = VuMeterScale.MinAngle;
    [ObservableProperty] private double _vuRightAngle = VuMeterScale.MinAngle;

    // Rack skins (logo artwork between the VU meters). Each skin has a lit and an unlit (power off)
    // logo so the logo dims together with the VU meters.
    public IReadOnlyList<RackSkinOption> RackSkins { get; } =
    [
        new(RackSkinKind.Default, "기본스킨",
            "/Assets/Skin/logo-default.png",
            "/Assets/Skin/logo-default-off.png"),
        new(RackSkinKind.McIntosh, "McIntosh",
            "/Assets/Skin/logo-mcintosh.png",
            "/Assets/Skin/logo-mcintosh-off.png")
    ];

    [ObservableProperty] private RackSkinOption? _selectedRackSkin;
    [ObservableProperty] private string _rackLogoSource = "/Assets/Skin/logo-default-off.png";

    private bool _suppressSkinSave;

    partial void OnSelectedRackSkinChanged(RackSkinOption? value)
    {
        if (value is null)
            return;

        UpdateRackLogoSource();

        if (_suppressSkinSave || _configService.Current.RackSkin == value.Kind)
            return;

        _configService.Update(c => c.RackSkin = value.Kind);
    }

    partial void OnIsPoweredOnChanged(bool value) => UpdateRackLogoSource();

    /// <summary>Lit logo while POWER ON, unlit artwork while POWER OFF (pre-boot shows the unlit one).</summary>
    private void UpdateRackLogoSource()
    {
        var skin = SelectedRackSkin;
        if (skin is null)
            return;

        RackLogoSource = IsPoweredOn ? skin.LogoPath : skin.LogoOffPath;
    }

    private void SyncRackSkin(AppConfig cfg)
    {
        var option = RackSkins.FirstOrDefault(s => s.Kind == cfg.RackSkin) ?? RackSkins[0];
        if (ReferenceEquals(SelectedRackSkin, option))
            return;

        _suppressSkinSave = true;
        try
        {
            SelectedRackSkin = option;
        }
        finally
        {
            _suppressSkinSave = false;
        }
    }

    public bool IsModeSelect => CurrentMode == OperatingMode.Select;
    public bool IsModeCompare => CurrentMode == OperatingMode.Compare;
    public bool IsModeTestButton => CurrentMode == OperatingMode.Test;

    partial void OnCurrentModeChanged(OperatingMode value)
    {
        OnPropertyChanged(nameof(IsModeSelect));
        OnPropertyChanged(nameof(IsModeCompare));
        OnPropertyChanged(nameof(IsModeTestButton));
    }

    // Active summary chips
    [ObservableProperty] private bool _showSummaryChips;
    [ObservableProperty] private string _summarySourceChip = string.Empty;
    [ObservableProperty] private string _summaryAmpChip = string.Empty;
    [ObservableProperty] private string _summarySpeakerChip = string.Empty;
    [ObservableProperty] private bool _showSummarySubChip;
    [ObservableProperty] private string _summaryModeChip = string.Empty;
    [ObservableProperty] private bool _showSummaryModeChip;

    // TEST mode state
    [ObservableProperty] private TestViewMode _testView = TestViewMode.Off;
    [ObservableProperty] private bool _isAutoTuning;
    [ObservableProperty] private string _tuneMessage = string.Empty;
    [ObservableProperty] private string _levelLeftLabel = "--- dB";
    [ObservableProperty] private string _levelRightLabel = "--- dB";
    [ObservableProperty] private string _levelLeftTitle = "Amp 1";
    [ObservableProperty] private string _levelRightTitle = "Amp 2";
    [ObservableProperty] private bool _showTestLevels;

    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? MinimizeToTrayRequested;

    [RelayCommand]
    private void ToggleChainDrawer() => IsChainDrawerOpen = !IsChainDrawerOpen;

    /// <summary>Consecutive silent ticks before the needle parks (~3 x 60 ms).</summary>
    private const int VuSilenceParkTicks = 3;

    private int _vuSilenceTicks;

    private void UpdateVuMeters()
    {
        // POWER OFF: the meter is unlit -> park both needles at the left stop (the XAML style
        // swaps the face to the dark 'vu-face-off' artwork and dims the needles), and skip the
        // peak sampling entirely.
        if (!IsPoweredOn)
        {
            VuLeftAngle = VuMeterScale.MinAngle;
            VuRightAngle = VuMeterScale.MinAngle;
            _vuSilenceTicks = 0;
            return;
        }

        if (!_audioController.TryGetPlaybackPeakLevels(out float left, out float right))
        {
            left = 0f;
            right = 0f;
        }

        // Nothing playing: park. Without this the needle only creeps towards the left stop on the
        // smoothing tail and appears to rest mid-scale.
        bool silent = VuMeterScale.IsSilent(left) && VuMeterScale.IsSilent(right);
        _vuSilenceTicks = silent ? _vuSilenceTicks + 1 : 0;
        if (_vuSilenceTicks >= VuSilenceParkTicks)
        {
            VuLeftAngle = VuMeterScale.MinAngle;
            VuRightAngle = VuMeterScale.MinAngle;
            return;
        }

        double trimDb = _configService.Current.VuSensitivityDb;
        VuLeftAngle = VuMeterScale.StepAngle(VuLeftAngle, VuMeterScale.ToAngle(left, trimDb));
        VuRightAngle = VuMeterScale.StepAngle(VuRightAngle, VuMeterScale.ToAngle(right, trimDb));
    }

    [RelayCommand]
    private async Task TogglePowerAsync()
    {
        if (!IsOnline || IsHardwareMenuLocked)
            return;

        bool wasOn = _lastState?.IsPoweredOn ?? false;
        await _syncService.TogglePowerAsync();
        if (wasOn)
        {
            _autoPowerController.NotifyManualPowerOff(_configService.Current.AutoPower);
        }
    }

    [RelayCommand]
    private async Task SelectModeAsync(string modeName)
    {
        if (!AreControlsEnabled || !Enum.TryParse<OperatingMode>(modeName, out var mode))
            return;

        await _syncService.SetModeAsync(mode);
    }

    [RelayCommand]
    private async Task SelectSourceAsync(int index)
    {
        var aliases = _configService.Current.PortAliases;
        if (!AreControlsEnabled ||
            !PortAliasHelper.IsSlotUsed(aliases, PortKind.Source, index) ||
            (_lastState?.IsSourceDisabled ?? true))
            return;

        await _syncService.SetSourceAsync(index);
        NotifyIfUiEnabled("입력 전환", PortAliasHelper.FormatDisplay(aliases, PortKind.Source, index));
    }

    [RelayCommand]
    private async Task SelectAmpAsync(int index)
    {
        var aliases = _configService.Current.PortAliases;
        if (!AreControlsEnabled ||
            !PortAliasHelper.IsSlotUsed(aliases, PortKind.Amp, index) ||
            (_lastState?.IsAmpSlotDisabled(index) ?? true))
            return;

        await _syncService.SetAmpAsync(index);
        NotifyIfUiEnabled("앰프 전환", PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, index));
    }

    [RelayCommand]
    private async Task SelectSpeakerAsync(int index)
    {
        var aliases = _configService.Current.PortAliases;
        if (!AreControlsEnabled ||
            !PortAliasHelper.IsSlotUsed(aliases, PortKind.Speaker, index) ||
            (_lastState?.IsSpeakerSlotDisabled(index) ?? true))
            return;

        await _syncService.SetSpeakerAsync(index);
        NotifyIfUiEnabled("스피커 전환", PortAliasHelper.FormatDisplay(aliases, PortKind.Speaker, index));
    }

    [RelayCommand]
    private async Task SelectDisplayAsync(string displayName)
    {
        if (!IsDisplayEnabled || !Enum.TryParse<DisplayMode>(displayName, out var disp))
            return;

        await _syncService.SetDisplayAsync(disp);
    }

    [RelayCommand]
    private async Task ToggleSubwooferAsync()
    {
        if (!AreControlsEnabled || !(_lastState?.IsV333 ?? false))
            return;

        bool target = !(_lastState?.IsSubwooferOn ?? false);
        await _syncService.SetSubwooferOnAsync(target);
        NotifyIfUiEnabled("Subwoofer", target ? "서브우퍼 ON (Speaker C [SUB])" : "서브우퍼 OFF");
    }

    [RelayCommand]
    private async Task ApplyQuickProfileAsync(Guid profileId)
    {
        await _chainEngine.ApplyProfileByIdAsync(profileId, isExplicitUserOrShortcut: true);
    }

    [RelayCommand]
    private async Task SelectTestViewAsync(string viewName)
    {
        if (!AreControlsEnabled || !Enum.TryParse<TestViewMode>(viewName, out var tv))
            return;

        await _syncService.SetTestViewAsync(tv);
    }

    [RelayCommand]
    private async Task SendTuneAsync(string cmd)
    {
        if (!AreControlsEnabled)
            return;

        int action = cmd switch
        {
            "Reset" => 0,
            "Auto" => 1,
            "Stop" => 2,
            _ => 0
        };
        await _syncService.SendAutoTuneAsync(action);
    }

    [RelayCommand]
    private async Task ReconnectOrFindAsync()
    {
        var fresh = await _syncService.RefreshNowAsync();
        if (fresh is null)
        {
            var foundIp = await _syncService.TryRediscoverByMacAsync();
            if (foundIp is null)
            {
                _notificationService.Show(NotificationCategory.Connection, "S.A.S Selector 검색 실패", "저장된 MAC 주소로 기기를 찾지 못했습니다. 전원 및 Wi-Fi 연결을 확인하세요.");
            }
        }
    }

    [RelayCommand]
    private void OpenSettings() => OpenSettingsRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void MinimizeToTray() => MinimizeToTrayRequested?.Invoke(this, EventArgs.Empty);

    private void NotifyIfUiEnabled(string title, string body)
    {
        if (_configService.Current.Notifications.NotifyOnUiAction)
        {
            _notificationService.Show(NotificationCategory.UiAction, title, body);
        }
    }

    partial void OnSelectedPlaybackDeviceChanged(AudioEndpointInfo? value)
    {
        if (_suppressPlaybackSelection || value is null)
            return;

        var currentDefault = _audioController.GetDefaultDeviceId(true, AudioEndpointRole.Multimedia);
        if (!string.Equals(currentDefault, value.Id, StringComparison.OrdinalIgnoreCase))
        {
            _audioController.SetDefaultDevice(value.Id, setMultimediaAndConsole: true, setCommunications: false);
            NotifyIfUiEnabled("Windows 재생 장치 전환", value.FriendlyName);
        }
    }

    private void OnAudioDefaultPlaybackChanged(object? sender, string deviceId)
    {
        Application.Current?.Dispatcher.BeginInvoke(() => RefreshPlaybackDevices(deviceId));
    }

    private void OnAudioEndpointsChanged(object? sender, EventArgs e)
    {
        Application.Current?.Dispatcher.BeginInvoke(() => RefreshPlaybackDevices());
    }

    private void RefreshPlaybackDevices(string? knownDefaultId = null)
    {
        var endpoints = _audioController.GetPlaybackEndpoints();
        var defaultId = knownDefaultId ?? _audioController.GetDefaultDeviceId(true, AudioEndpointRole.Multimedia);

        _suppressPlaybackSelection = true;
        try
        {
            bool listChanged = PlaybackDevices.Count != endpoints.Count ||
                               PlaybackDevices.Zip(endpoints).Any(pair =>
                                   !string.Equals(pair.First.Id, pair.Second.Id, StringComparison.OrdinalIgnoreCase) ||
                                   !string.Equals(pair.First.FriendlyName, pair.Second.FriendlyName, StringComparison.Ordinal));

            if (listChanged)
            {
                PlaybackDevices.Clear();
                foreach (var ep in endpoints)
                {
                    PlaybackDevices.Add(ep);
                }
            }

            SelectedPlaybackDevice =
                PlaybackDevices.FirstOrDefault(e => string.Equals(e.Id, defaultId, StringComparison.OrdinalIgnoreCase)) ??
                PlaybackDevices.FirstOrDefault(e => e.IsDefaultMultimedia) ??
                PlaybackDevices.FirstOrDefault();
        }
        finally
        {
            _suppressPlaybackSelection = false;
        }
    }

    private void OnSnapshotChanged(object? sender, SyncSnapshot snapshot)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
            RebuildViewFromState(snapshot.Status, snapshot.State, snapshot.ActiveBaseUri));
    }

    private void OnConfigChanged(object? sender, AppConfig updated)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
            RebuildViewFromState(_lastStatus, _lastState, updated.BuildBaseUri()));
    }

    private void OnActiveProfileChanged(object? sender, Guid? activeId)
    {
        Application.Current?.Dispatcher.BeginInvoke(() => RebuildQuickProfiles(_configService.Current));
    }

    private void RebuildViewFromState(ConnectionStatus status, DeviceState? state, string activeUri)
    {
        _lastStatus = status;
        _lastState = state;
        var cfg = _configService.Current;
        var aliases = cfg.PortAliases;

        SyncRackSkin(cfg);

        RebuildQuickProfiles(cfg);

        IsOnline = status == ConnectionStatus.Online && state is not null;
        IsDiscovering = status == ConnectionStatus.Discovering;
        IsOffline = status == ConnectionStatus.Offline;

        ConnectionLabel = status switch
        {
            ConnectionStatus.Online => "연결됨",
            ConnectionStatus.Discovering => "MAC으로 탐색 중...",
            ConnectionStatus.Offline => "오프라인",
            _ => "연결 중..."
        };

        var displayHost = state is not null && !string.IsNullOrWhiteSpace(state.Ip)
            ? state.Ip
            : (cfg.IsDeviceConfigured ? cfg.DeviceHost : "IP 미설정");
        EndpointLabel = string.IsNullOrWhiteSpace(cfg.DeviceMac)
            ? displayHost
            : $"{displayHost} · {cfg.DeviceMac}";

        if (state is null)
        {
            IsPoweredOn = false;
            IsHardwareMenuLocked = false;
            IsPowerButtonEnabled = false;
            AreControlsEnabled = false;
            IsDisplayEnabled = false;
            PowerTitle = "OFFLINE";
            PowerSubtitle = !cfg.IsDeviceConfigured
                ? "기기 IP 설정 필요"
                : (IsDiscovering ? "LAN에서 기기를 찾는 중..." : "기기 응답 대기 중");
            ShowSummaryChips = false;
            BannerText = !cfg.IsDeviceConfigured
                ? "최초 기기 IP가 설정되지 않았습니다. 우측 상단 [설정] → [장치 · MAC 검색]에서 기기 IP를 입력하거나 자동 검색하세요."
                : (IsOffline
                    ? "기기에 연결할 수 없습니다. 전원·네트워크를 확인하거나 [MAC 찾기]를 눌러주세요."
                    : string.Empty);
            ShowBanner = !string.IsNullOrEmpty(BannerText);

            UpdatePortSlots(aliases, null);
            return;
        }

        IsPoweredOn = state.IsPoweredOn;
        IsHardwareMenuLocked = state.IsHardwareMenuLocked;
        IsPowerButtonEnabled = IsOnline && !state.IsHardwareMenuLocked;
        AreControlsEnabled = IsOnline && state.AreControlsEnabled;

        PowerTitle = state.IsPoweredOn ? "POWER ON" : "POWER OFF";
        PowerSubtitle = state.IsPoweredOn ? "클릭하면 끕니다" : "클릭하면 켭니다";

        if (state.IsHardwareMenuLocked)
        {
            BannerText = "본체 SETTING 메뉴 사용 중 - 원격 제어가 잠겨 있습니다.";
            ShowBanner = true;
        }
        else if (!state.IsPoweredOn)
        {
            BannerText = "전원이 꺼져 있습니다. 전원 버튼을 눌러 켜세요.";
            ShowBanner = true;
        }
        else if (IsOffline)
        {
            BannerText = "일시적으로 연결이 끊겼습니다. 재연결을 시도하는 중입니다.";
            ShowBanner = true;
        }
        else
        {
            BannerText = string.Empty;
            ShowBanner = false;
        }

        CurrentMode = state.Mode;
        IsTestMode = state.IsTestMode;
        ShowBypassMode = !state.IsV333;
        ShowMatrixSelectors = !state.IsTestMode;

        ModeHint = state.Mode switch
        {
            OperatingMode.Test => "TEST: 소스 · 앰프 · 스피커 선택은 비활성",
            OperatingMode.Bypass => "BYPASS: 소스는 고정(Source 1 / Source 2)",
            OperatingMode.Compare => "COMPARE: 앰프 / 스피커를 바꿔가며 비교",
            _ => "SELECT: 소스 · 앰프 · 스피커를 자유롭게 선택"
        };

        CurrentDisplay = state.Display;
        IsDisplayEnabled = AreControlsEnabled && !(state.IsV333 && state.IsTestMode);

        IsSubwooferVisible = state.IsV333;
        IsSubwooferOn = state.IsSubwooferOn;
        SubwooferHint = state.IsSubwooferOn
            ? "ON · Speaker C가 서브우퍼 상시 출력 [SUB]으로 잠금 (Amp 3은 계속 사용 가능)"
            : "OFF · Amp 3 · Speaker C 일반 셀렉터 채널로 사용 가능";

        ShowSummaryChips = state.IsPoweredOn;
        if (state.IsPoweredOn)
        {
            if (state.IsTestMode || state.IsBypassMode)
            {
                ShowSummaryModeChip = true;
                SummaryModeChip = state.IsTestMode ? "TEST" : "BYPASS";
                SummarySourceChip = string.Empty;
                SummaryAmpChip = string.Empty;
                SummarySpeakerChip = string.Empty;
            }
            else
            {
                ShowSummaryModeChip = false;
                SummarySourceChip = FormatSummaryPort(aliases, PortKind.Source, state.SourceIndex);
                SummaryAmpChip = FormatSummaryPort(aliases, PortKind.Amp, state.AmpIndex);
                SummarySpeakerChip = FormatSummaryPort(
                    aliases, PortKind.Speaker, state.SpeakerIndex,
                    isSubwooferLocked: state.IsV333 && state.IsSubwooferOn && state.SpeakerIndex > 1);
            }
            ShowSummarySubChip = state.IsV333 && state.IsSubwooferOn;
        }

        TestView = state.TestView;
        IsAutoTuning = state.IsAutoTuning;
        TuneMessage = state.TuneMessage;
        ShowTestLevels = state.IsTestMode && state.IsV333 && state.TestView != TestViewMode.Off;
        if (ShowTestLevels)
        {
            bool pair23 = state.TestView == TestViewMode.Amp2And3;
            LevelLeftTitle = pair23
                ? PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, 1)
                : PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, 0);
            LevelRightTitle = pair23
                ? PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, 2)
                : PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, 1);
            LevelLeftLabel = DeviceState.FormatLevelDb(state.LevelLeftDb);
            LevelRightLabel = DeviceState.FormatLevelDb(state.LevelRightDb);
        }

        UpdatePortSlots(aliases, state);
    }

    /// <summary>Summary chip label; unused ports ("미사용" / blank alias) are annotated.</summary>
    private static string FormatSummaryPort(PortAliases aliases, PortKind kind, int index, bool isSubwooferLocked = false)
    {
        var text = PortAliasHelper.FormatChip(aliases, kind, index, isSubwooferLocked);
        return PortAliasHelper.IsSlotUsed(aliases, kind, index) ? text : $"{text} (미사용)";
    }

    private void RebuildQuickProfiles(AppConfig cfg)
    {
        QuickProfiles.Clear();
        TopQuickProfiles.Clear();

        foreach (var p in cfg.Profiles)
        {
            var tip = p.PlaybackDeviceName is not null
                ? $"{p.PlaybackDeviceName}\n{p.FormatSasChainSummary(cfg.PortAliases)}"
                : p.FormatSasChainSummary(cfg.PortAliases);

            var item = new QuickProfileItemViewModel
            {
                Id = p.Id,
                Name = p.Name,
                TooltipText = tip,
                IsActive = _chainEngine.ActiveProfileId == p.Id
            };

            QuickProfiles.Add(item);

            // The rack drawer only shows the TOP 5 entries (order matches the settings list).
            if (TopQuickProfiles.Count < 5)
                TopQuickProfiles.Add(item);
        }

        ShowQuickProfiles = QuickProfiles.Count > 0;
    }

    private void UpdatePortSlots(PortAliases aliases, DeviceState? state)
    {
        int ch = state?.ChannelCount ?? 3;
        bool onlineAndUnlocked = IsOnline && (state?.AreControlsEnabled ?? false);

        for (int i = 0; i < PortAliases.SlotCount; i++)
        {
            bool inRange = i < ch;

            // Sources
            bool srcUsed = PortAliasHelper.IsSlotUsed(aliases, PortKind.Source, i);
            var srcSlot = Sources[i];
            srcSlot.SlotCode = PortAliasHelper.GetSlotCode(PortKind.Source, i);
            srcSlot.Alias = PortAliasHelper.GetAlias(aliases, PortKind.Source, i);
            srcSlot.PrimaryLabel = srcUsed ? PortAliasHelper.GetPrimaryLabel(aliases, PortKind.Source, i) : PortAliasHelper.UnusedAliasName;
            srcSlot.TooltipText = srcUsed
                ? PortAliasHelper.FormatDisplay(aliases, PortKind.Source, i)
                : PortAliasHelper.GetUnusedTooltip(PortKind.Source, i);
            srcSlot.IsUnused = !srcUsed;
            srcSlot.IsSelected = state is not null && inRange && state.SourceIndex == i && !state.IsBypassMode;
            srcSlot.IsEnabled = onlineAndUnlocked && inRange && srcUsed && !(state?.IsSourceDisabled ?? true);

            // Amps (Subwoofer mode locks SPK C only, so AMP 3 stays fully selectable)
            bool ampUsed = PortAliasHelper.IsSlotUsed(aliases, PortKind.Amp, i);
            var ampSlot = Amps[i];
            ampSlot.SlotCode = PortAliasHelper.GetSlotCode(PortKind.Amp, i);
            ampSlot.Alias = PortAliasHelper.GetAlias(aliases, PortKind.Amp, i);
            ampSlot.PrimaryLabel = ampUsed ? PortAliasHelper.GetPrimaryLabel(aliases, PortKind.Amp, i) : PortAliasHelper.UnusedAliasName;
            ampSlot.TooltipText = ampUsed
                ? PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, i)
                : PortAliasHelper.GetUnusedTooltip(PortKind.Amp, i);
            ampSlot.IsSubwooferLocked = false;
            ampSlot.IsUnused = !ampUsed;
            ampSlot.IsSelected = state is not null && inRange && state.AmpIndex == i;
            ampSlot.IsEnabled = onlineAndUnlocked && inRange && ampUsed && !(state?.IsAmpSlotDisabled(i) ?? true);

            // Speakers
            bool subLocked = state is not null && state.IsV333 && state.IsSubwooferOn && i > 1;
            bool spkUsed = PortAliasHelper.IsSlotUsed(aliases, PortKind.Speaker, i);
            var spkSlot = Speakers[i];
            spkSlot.SlotCode = PortAliasHelper.GetSlotCode(PortKind.Speaker, i, subLocked);
            spkSlot.Alias = PortAliasHelper.GetAlias(aliases, PortKind.Speaker, i);
            spkSlot.PrimaryLabel = spkUsed ? PortAliasHelper.GetPrimaryLabel(aliases, PortKind.Speaker, i, subLocked) : PortAliasHelper.UnusedAliasName;
            spkSlot.TooltipText = !spkUsed
                ? PortAliasHelper.GetUnusedTooltip(PortKind.Speaker, i)
                : subLocked
                    ? $"{PortAliasHelper.FormatDisplay(aliases, PortKind.Speaker, i, true)} — Subwoofer ON 상태로 상시 출력 중"
                    : PortAliasHelper.FormatDisplay(aliases, PortKind.Speaker, i);
            spkSlot.IsSubwooferLocked = subLocked;
            spkSlot.IsUnused = !spkUsed;
            spkSlot.IsSelected = state is not null && inRange && state.SpeakerIndex == i;
            spkSlot.IsEnabled = onlineAndUnlocked && inRange && spkUsed && !(state?.IsSpeakerSlotDisabled(i) ?? true);
        }
    }

    public void Dispose()
    {
        _vuTimer.Stop();
        _syncService.SnapshotChanged -= OnSnapshotChanged;
        _configService.ConfigChanged -= OnConfigChanged;
        _chainEngine.ActiveProfileChanged -= OnActiveProfileChanged;
        _audioController.DefaultPlaybackDeviceChanged -= OnAudioDefaultPlaybackChanged;
        _audioController.EndpointsChanged -= OnAudioEndpointsChanged;
    }
}
