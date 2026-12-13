using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SasSelector.Core.Models;
using SasSelector.Core.Network;
using SasSelector.Core.Services;
using SasSelector.Mobile.Models;
using SasSelector.Mobile.Services;

namespace SasSelector.Mobile.ViewModels;

public sealed record ProfileItemViewModel(SoundChainProfile Profile, string Summary)
{
    public Guid Id => Profile.Id;
    public string Name => Profile.Name;
}

/// <summary>One lamp tile of a SRC / AMP / SPK row (rack deck).</summary>
public sealed partial class PortTileViewModel : ObservableObject
{
    public PortKind Kind { get; init; }
    public int Index { get; init; }

    /// <summary>Parent deck command (assigned once so the XAML can stay compiled-binding friendly).</summary>
    public ICommand? SelectCommand { get; init; }

    [ObservableProperty] private string _slotCode = string.Empty;
    [ObservableProperty] private string _title = string.Empty;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isTileEnabled = true;
    [ObservableProperty] private bool _isUnused;
    [ObservableProperty] private bool _isLocked;
}

/// <summary>One of the three sound-chain favourite slots (long-press to assign a profile).</summary>
public sealed partial class ChainSlotViewModel : ObservableObject
{
    public int Slot { get; init; }

    public ICommand? ApplyCommand { get; init; }
    public ICommand? AssignCommand { get; init; }

    [ObservableProperty] private Guid? _profileId;
    [ObservableProperty] private string _name = "지정 안 됨";
    [ObservableProperty] private string _slotCode = string.Empty;
    [ObservableProperty] private bool _isAssigned;
    [ObservableProperty] private bool _isActive;
}

public sealed partial class MobileAppViewModel : ObservableObject
{
    private readonly ISasApiClient _apiClient;
    private readonly MobileConfigService _configService;
    private readonly MobileDiscoveryService _discoveryService;
    private readonly MobileChainService _chainService;
    private readonly IMicLevelService _micLevel;
    private readonly IMediaSessionService _mediaSession;

    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private DateTimeOffset _lastAutoTrackAttempt = DateTimeOffset.MinValue;
    private IDispatcherTimer? _pollTimer;
    private IDispatcherTimer? _vuTimer;
    private IDispatcherTimer? _mediaTimer;
    private bool _mediaPolling;
    private byte[]? _lastMediaArt;
    private int _vuSilenceTicks;
    private bool _suppressMicSave;
    private bool _micStartQueued;
    private MobileConfig _config = new();
    private bool _initialized;

    public MobileAppViewModel(
        ISasApiClient apiClient,
        MobileConfigService configService,
        MobileDiscoveryService discoveryService,
        MobileChainService chainService,
        IMicLevelService micLevel,
        IMediaSessionService mediaSession)
    {
        _apiClient = apiClient;
        _configService = configService;
        _discoveryService = discoveryService;
        _chainService = chainService;
        _micLevel = micLevel;
        _mediaSession = mediaSession;

        // iOS has no public Now Playing API for other apps, so the phone media bar / panel and the
        // media settings card are hidden there from the very first frame. Android keeps them.
        _mediaSupported = mediaSession.IsSupported;

        // Deck tiles are created once and updated in place - the XAML binds to stable properties
        // (Src1..3 / Amp1..3 / Spk1..3 / Chain1..3) inside a fixed 3-column grid.
        for (int i = 0; i < PortAliases.SlotCount; i++)
        {
            SourceTiles.Add(new PortTileViewModel { Kind = PortKind.Source, Index = i, SelectCommand = SelectPortCommand });
            AmpTiles.Add(new PortTileViewModel { Kind = PortKind.Amp, Index = i, SelectCommand = SelectPortCommand });
            SpeakerTiles.Add(new PortTileViewModel { Kind = PortKind.Speaker, Index = i, SelectCommand = SelectPortCommand });
        }

        for (int i = 0; i < 3; i++)
        {
            ChainSlots.Add(new ChainSlotViewModel
            {
                Slot = i,
                SlotCode = $"CHAIN {i + 1}",
                ApplyCommand = ApplyChainSlotCommand,
                AssignCommand = AssignChainSlotCommand
            });
        }

        // Defaults live in the view model (debug sliders); push them into the shared tuners once.
        ApplyVuTuning();
    }

    // Connection & Discovery
    [ObservableProperty] private string _host = string.Empty;
    [ObservableProperty] private string _portText = "80";
    [ObservableProperty] private string _manualSubnetCidr = string.Empty;
    [ObservableProperty] private bool _autoTrackIpOnDisconnect = true;

    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isDiscovering;
    [ObservableProperty] private string _statusMessage = "기기를 연결하거나 자동 탐색을 실행하세요.";
    [ObservableProperty] private string _deviceSsid = "-";
    [ObservableProperty] private string _deviceIp = "-";
    [ObservableProperty] private string _deviceModelLabel = "S.A.S Selector";

    // Hardware State
    [ObservableProperty] private DeviceState? _currentState;
    [ObservableProperty] private bool _powerOn;
    [ObservableProperty] private bool _isMenuLocked;
    [ObservableProperty] private bool _isSubwooferLocked;
    [ObservableProperty] private bool _isV333 = true;
    [ObservableProperty] private OperatingMode _activeMode = OperatingMode.Select;
    [ObservableProperty] private int _activeSource;
    [ObservableProperty] private int _activeAmp;
    [ObservableProperty] private int _activeSpeaker;
    [ObservableProperty] private DisplayMode _activeDisplay = DisplayMode.Fft;
    [ObservableProperty] private string _activeChainSummary = "연결 대기 중";

    // Port Alias Editors
    [ObservableProperty] private string _source1Alias = string.Empty;
    [ObservableProperty] private string _source2Alias = string.Empty;
    [ObservableProperty] private string _source3Alias = string.Empty;
    [ObservableProperty] private string _amp1Alias = string.Empty;
    [ObservableProperty] private string _amp2Alias = string.Empty;
    [ObservableProperty] private string _amp3Alias = string.Empty;
    [ObservableProperty] private string _speakerAAlias = string.Empty;
    [ObservableProperty] private string _speakerBAlias = string.Empty;
    [ObservableProperty] private string _speakerCAlias = string.Empty;

    public ObservableCollection<ProfileItemViewModel> Profiles { get; } = [];

    // --- Rack deck (2026-12-12 overhaul) ---
    public ObservableCollection<PortTileViewModel> SourceTiles { get; } = [];
    public ObservableCollection<PortTileViewModel> AmpTiles { get; } = [];
    public ObservableCollection<PortTileViewModel> SpeakerTiles { get; } = [];
    public ObservableCollection<ChainSlotViewModel> ChainSlots { get; } = [];

    /// <summary>Logo artwork: SAS Selector or McIntosh, lit/unlit by the power state. Tap = power.</summary>
    [ObservableProperty] private string _logoSource = "logo_sas_off.png";

    /// <summary>Rack skins (logo artwork). Mobile ships the same two skins as the desktop rack.</summary>
    public IReadOnlyList<SkinOption> SkinOptions { get; } =
    [
        new(MobileLogoStyle.Sas, "기본 스킨 (SAS)"),
        new(MobileLogoStyle.McIntosh, "McIntosh")
    ];

    [ObservableProperty] private SkinOption? _selectedSkinOption;

    /// <summary>Set while the combo box is being synced from the config (no save, no re-entry).</summary>
    private bool _suppressSkinSave;

    partial void OnSelectedSkinOptionChanged(SkinOption? value)
    {
        if (value is null || _suppressSkinSave || _config.LogoStyle == value.Kind)
            return;

        _config.LogoStyle = value.Kind;
        UpdateLogoSource();

        // The skin is a display preference: apply instantly, persist in the background.
        _ = SaveConfigQuietlyAsync();
    }

    private void SyncSkinFromConfig()
    {
        var option = SkinOptions.FirstOrDefault(s => s.Kind == _config.LogoStyle) ?? SkinOptions[0];
        if (ReferenceEquals(SelectedSkinOption, option))
            return;

        _suppressSkinSave = true;
        try
        {
            SelectedSkinOption = option;
        }
        finally
        {
            _suppressSkinSave = false;
        }
    }

    private async Task SaveConfigQuietlyAsync()
    {
        try
        {
            await _configService.SaveAsync(_config);
        }
        catch
        {
            // A failed preference save must never take the deck down.
        }
    }

    /// <summary>Secondary controls (MODE / DISPLAY / SUB) live in a collapsible section.</summary>
    [ObservableProperty] private bool _showAdvanced;

    /// <summary>MORE toggle artwork (provided skin: on = expanded, off = collapsed).</summary>
    public ImageSource MoreButtonSource => ShowAdvanced
        ? ImageSource.FromFile("more_on.png")
        : ImageSource.FromFile("more_off.png");

    partial void OnShowAdvancedChanged(bool value) => OnPropertyChanged(nameof(MoreButtonSource));

    // Stable tile instances for the deck XAML (fixed 3-column grid, no BindableLayout).
    public PortTileViewModel Src1 => SourceTiles[0];
    public PortTileViewModel Src2 => SourceTiles[1];
    public PortTileViewModel Src3 => SourceTiles[2];
    public PortTileViewModel Amp1 => AmpTiles[0];
    public PortTileViewModel Amp2 => AmpTiles[1];
    public PortTileViewModel Amp3 => AmpTiles[2];
    public PortTileViewModel Spk1 => SpeakerTiles[0];
    public PortTileViewModel Spk2 => SpeakerTiles[1];
    public PortTileViewModel Spk3 => SpeakerTiles[2];
    public ChainSlotViewModel Chain1 => ChainSlots[0];
    public ChainSlotViewModel Chain2 => ChainSlots[1];
    public ChainSlotViewModel Chain3 => ChainSlots[2];

    // Deck metrics - width driven (see Controls/DeckMetrics). Heights never depend on the screen height.
    [ObservableProperty] private double _pagePadding = 14;
    [ObservableProperty] private double _groupSpacing = 8;
    [ObservableProperty] private double _lampSize = 56;
    [ObservableProperty] private double _slotFont = 9.5;
    [ObservableProperty] private double _titleFont = 11;
    [ObservableProperty] private double _headerFont = 11;
    [ObservableProperty] private double _vuHeight = 186;
    [ObservableProperty] private double _barHeight = 64;
    [ObservableProperty] private double _mediaArtSize = 46;

    /// <summary>Deck content padding derived from the width breakpoint (thumb-friendly edges).</summary>
    public Thickness DeckPadding => new(PagePadding, 4, PagePadding, 8);

    private double _appliedDeckWidth = -1;

    /// <summary>Recomputes the deck sizing rules for the current page width (called from SizeChanged).</summary>
    public void ApplyDeckMetrics(double width)
    {
        // Guard: SizeChanged fires for height changes too. Re-applying the same metrics must not raise
        // property notifications, otherwise the layout pass re-enters (black screen / dropped frames).
        if (width <= 0 || Math.Abs(width - _appliedDeckWidth) < 0.5)
            return;

        _appliedDeckWidth = width;

        var metrics = Controls.DeckMetrics.FromWidth(width);
        PagePadding = metrics.PagePadding;
        GroupSpacing = metrics.GroupSpacing;
        LampSize = metrics.LampSize;
        SlotFont = metrics.SlotFont;
        TitleFont = metrics.TitleFont;
        HeaderFont = metrics.HeaderFont;
        VuHeight = metrics.VuHeight;
        BarHeight = metrics.BarHeight;
        MediaArtSize = metrics.MediaArtSize;
    }

    /// <summary>VU needle angle in degrees (driven by the phone microphone).</summary>
    [ObservableProperty] private double _vuAngle = VuMeterScale.MinAngle;

    /// <summary>Microphone meter switch (settings card).</summary>
    [ObservableProperty] private bool _micOn;

    [ObservableProperty] private string _micStatus = "마이크 VU 꺼짐";

    /// <summary>Live microphone level shown under the meter (dBFS, throttled).</summary>
    [ObservableProperty] private string _micLevelText = "— dB";

    /// <summary>
    /// Needle sensitivity trim in dB (settings slider, same range as the desktop rack). A negative
    /// value makes the needle deflect less, so loud music sits mid-scale instead of pinning right.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MicTrimLabel))]
    private double _micTrimDb = -15;

    public double MicTrimMin => VuMeterScale.MinTrimDb;
    public double MicTrimMax => VuMeterScale.MaxTrimDb;

    public string MicTrimLabel => $"{MicTrimDb:+0;-0;0} dB";

    /// <summary>Throttles config writes while the slider is being dragged.</summary>
    private DateTimeOffset _lastMicTrimSave = DateTimeOffset.MinValue;

    /// <summary>Set while the value is loaded from the config (no write back).</summary>
    private bool _suppressMicTrimSave;

    partial void OnMicTrimDbChanged(double value)
    {
        double clamped = Math.Clamp(
            double.IsNaN(value) ? MicTrimDefault : value,
            VuMeterScale.MinTrimDb,
            VuMeterScale.MaxTrimDb);

        // The slider cannot overshoot, but a NaN/loaded config can - normalise without killing the drag.
        if (Math.Abs(clamped - value) > 0.001)
        {
            MicTrimDb = clamped;
            return;
        }

        _config.MicTrimDb = clamped;

        if (_suppressMicTrimSave)
            return;

        if (MicOn)
            MicStatus = $"폰 마이크 수음 중 · 감도 {clamped:0} dB";

        // At most two writes per second: dragging a slider must not hammer the config file.
        var now = DateTimeOffset.UtcNow;
        if (now - _lastMicTrimSave < TimeSpan.FromMilliseconds(400))
            return;

        _lastMicTrimSave = now;
        _ = SaveConfigQuietlyAsync();
    }

    private const double MicTrimDefault = -15;

    /// <summary>Needle geometry shared with the GraphicsView on the deck.</summary>
    public Controls.VuNeedleDrawable VuNeedle { get; } = new();

    partial void OnVuAngleChanged(double value) => VuNeedle.Angle = value;

    // Derived UI helpers
    public bool CanTogglePower => IsConnected && !IsMenuLocked;
    public bool CanControlMatrix => IsConnected && PowerOn && !IsMenuLocked;

    // Ports marked "미사용" are disabled on the remote deck too.
    public bool CanSelectSource1 => CanControlMatrix && IsSlotUsed(PortKind.Source, 0);
    public bool CanSelectSource2 => CanControlMatrix && IsSlotUsed(PortKind.Source, 1);
    public bool CanSelectSource3 => CanControlMatrix && IsSlotUsed(PortKind.Source, 2);
    public bool CanSelectAmp1 => CanControlMatrix && IsSlotUsed(PortKind.Amp, 0);
    public bool CanSelectAmp2 => CanControlMatrix && IsSlotUsed(PortKind.Amp, 1);
    public bool CanSelectAmp3 => CanControlMatrix && IsSlotUsed(PortKind.Amp, 2);
    public bool CanSelectSpeakerA => CanControlMatrix && IsSlotUsed(PortKind.Speaker, 0);
    public bool CanSelectSpeakerB => CanControlMatrix && IsSlotUsed(PortKind.Speaker, 1);
    public bool CanSelectSpeakerC => CanControlMatrix && !IsSubwooferLocked && IsSlotUsed(PortKind.Speaker, 2);
    public bool IsBypassVisible => !IsV333;

    private bool IsSlotUsed(PortKind kind, int index) =>
        PortAliasHelper.IsSlotUsed(_config.Aliases, kind, index);

    public string PowerButtonText => PowerOn ? "POWER ON" : "POWER OFF";
    public string PowerSubText => IsMenuLocked
        ? "기기 로컬 메뉴 열림 (원격 잠금)"
        : (PowerOn ? "탭하여 전원 끄기" : "탭하여 전원 켜기");

    public string Source1Display => GetTileTitle(PortKind.Source, 0);
    public string Source2Display => GetTileTitle(PortKind.Source, 1);
    public string Source3Display => GetTileTitle(PortKind.Source, 2);
    public string Amp1Display => GetTileTitle(PortKind.Amp, 0);
    public string Amp2Display => GetTileTitle(PortKind.Amp, 1);
    public string Amp3Display => GetTileTitle(PortKind.Amp, 2);
    public string SpeakerADisplay => GetTileTitle(PortKind.Speaker, 0);
    public string SpeakerBDisplay => GetTileTitle(PortKind.Speaker, 1);
    public string SpeakerCDisplay => GetTileTitle(PortKind.Speaker, 2, IsSubwooferLocked);

    public PortAliases CurrentAliases => _config.Aliases.Clone();

    public async Task InitializeAsync()
    {
        if (_initialized)
            return;

        _initialized = true;

        try
        {
            SasSelector.Mobile.Services.PerfTrace.Mark("Init: before config load");
            _config = await _configService.LoadAsync();
            SasSelector.Mobile.Services.PerfTrace.Mark("Init: config loaded");
            LoadFieldsFromConfig();
            SasSelector.Mobile.Services.PerfTrace.Mark("Init: fields loaded");
            SyncSkinFromConfig();
            LoadVuTuningFromConfig();
            _suppressMicTrimSave = true;
            try
            {
                MicTrimDb = _config.MicTrimDb;
            }
            finally
            {
                _suppressMicTrimSave = false;
            }
            RefreshAliasLabels();
            SasSelector.Mobile.Services.PerfTrace.Mark("Init: alias labels");
            RebuildProfileItems();
            SasSelector.Mobile.Services.PerfTrace.Mark("Init: profile items");
            RebuildPortTiles(CurrentState);
            SasSelector.Mobile.Services.PerfTrace.Mark("Init: port tiles");
            UpdateLogoSource();
            SasSelector.Mobile.Services.PerfTrace.Mark("Init: logo");

            _suppressMicSave = true;
            try
            {
                MicOn = _config.MicEnabled;
            }
            finally
            {
                _suppressMicSave = false;
            }

            MicStatus = _config.MicEnabled ? "마이크 VU 준비됨" : "마이크 VU 꺼짐";

            // Media-session access is a system grant; check it after the first frame (deck paints first).
            var mediaDispatcher = Application.Current?.Dispatcher;
            if (mediaDispatcher is not null)
                mediaDispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(600), () => _ = InitializeMediaAsync());
            else
                _ = InitializeMediaAsync();

            if (!string.IsNullOrWhiteSpace(_config.Host))
            {
                ConfigureClientFromFields();
                SasSelector.Mobile.Services.PerfTrace.Mark("Init: client configured, state refresh start");
                await RefreshStateAsync(allowAutoTrack: true);
                SasSelector.Mobile.Services.PerfTrace.Mark("Init: state refresh done");
            }
            else
            {
                StatusMessage = "기기 IP가 없습니다. [별칭 · 연결] 탭에서 자동 탐색을 눌러주세요.";
            }

            StartPolling();
            SasSelector.Mobile.Services.PerfTrace.Mark("Init: polling started");
        }
        catch (Exception ex)
        {
            // Never take the whole app down from the first appearance (bad config, permission, ...).
            StatusMessage = $"초기화 오류: {ex.Message}";
        }
    }

    private void StartPolling()
    {
        if (_pollTimer is not null)
            return;

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
            return;

        _pollTimer = dispatcher.CreateTimer();
        _pollTimer.Interval = TimeSpan.FromMilliseconds(1500);
        _pollTimer.Tick += async (_, _) =>
        {
            if (IsDiscovering || string.IsNullOrWhiteSpace(_config.Host))
                return;

            await RefreshStateAsync(allowAutoTrack: AutoTrackIpOnDisconnect);
        };
        _pollTimer.Start();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (string.IsNullOrWhiteSpace(Host))
        {
            await DiscoverDeviceAsync();
            return;
        }

        ApplyConnectionInputsToConfig();
        ConfigureClientFromFields();
        await _configService.SaveAsync(_config);
        await RefreshStateAsync(allowAutoTrack: false);
    }

    [RelayCommand]
    private async Task DiscoverDeviceAsync()
    {
        if (IsDiscovering)
            return;

        IsDiscovering = true;
        IsBusy = true;
        StatusMessage = "현재 Wi-Fi 대역에서 S.A.S Selector 탐색 중...";

        try
        {
            ApplyConnectionInputsToConfig();
            // The /24 sweep blocks on socket connects on Android - keep it off the UI thread.
            var hit = await Task.Run(() => _discoveryService.DiscoverDeviceAsync(
                _config.Port,
                _config.ManualSubnetCidr,
                probeTimeoutMs: 650));

            if (hit is null)
            {
                IsConnected = false;
                StatusMessage = "기기를 찾지 못했습니다. 같은 Wi-Fi인지 확인하거나 수동 서브넷을 지정하세요.";
                return;
            }

            Host = hit.Ip;
            _config.Host = hit.Ip;
            ConfigureClientFromFields();
            await _configService.SaveAsync(_config);
            ApplyDeviceState(hit.State);
            StatusMessage = $"기기를 찾았습니다 ({hit.Ip})";
        }
        catch (Exception ex)
        {
            StatusMessage = $"탐색 오류: {ex.Message}";
        }
        finally
        {
            IsDiscovering = false;
            IsBusy = false;
        }
    }

    private async Task RefreshStateAsync(bool allowAutoTrack)
    {
        if (!await _syncLock.WaitAsync(0))
            return;

        try
        {
            var state = await _apiClient.GetStateAsync();
            ApplyDeviceState(state);
        }
        catch
        {
            IsConnected = false;
            NotifyDerivedProperties();

            if (allowAutoTrack &&
                AutoTrackIpOnDisconnect &&
                !IsDiscovering &&
                DateTimeOffset.UtcNow - _lastAutoTrackAttempt > TimeSpan.FromSeconds(20))
            {
                _lastAutoTrackAttempt = DateTimeOffset.UtcNow;
                StatusMessage = "연결 끊김 — IP 자동 추적 중...";
                var hit = await Task.Run(() => _discoveryService.DiscoverDeviceAsync(
                    _config.Port,
                    _config.ManualSubnetCidr,
                    probeTimeoutMs: 550));

                if (hit is not null)
                {
                    Host = hit.Ip;
                    _config.Host = hit.Ip;
                    ConfigureClientFromFields();
                    await _configService.SaveAsync(_config);
                    ApplyDeviceState(hit.State);
                    StatusMessage = $"새 IP로 자동 복구됨 ({hit.Ip})";
                    return;
                }
            }

            StatusMessage = "연결 안 됨 (기기 전원 및 Wi-Fi 확인)";
        }
        finally
        {
            _syncLock.Release();
        }
    }

    [RelayCommand]
    private async Task TogglePowerAsync()
    {
        if (!CanTogglePower)
            return;

        bool target = !PowerOn;

        // Optimistic: dot + logo artwork flip immediately. Firmware 'power' is a toggle, so a mismatch
        // is NOT resent (one attempt only) - the confirmation read corrects the UI instead.
        PowerOn = target;
        UpdateLogoSource();
        NotifyDerivedProperties();

        await ExecuteCommandAsync(
            () => _apiClient.TogglePowerAsync(),
            target ? "POWER ON" : "POWER OFF",
            verify: s => s.IsPoweredOn == target,
            attempts: 1);
    }

    [RelayCommand]
    private async Task SetModeAsync(string modeName)
    {
        if (!CanControlMatrix)
            return;

        if (Enum.TryParse<OperatingMode>(modeName, ignoreCase: true, out var mode))
        {
            await ExecuteCommandAsync(() => _apiClient.SetModeAsync(mode));
        }
    }

    [RelayCommand]
    private async Task SetSourceAsync(string indexText)
    {
        if (!CanControlMatrix || !int.TryParse(indexText, out int idx))
            return;
        if (!IsSlotUsed(PortKind.Source, idx))
            return;

        await ExecuteCommandAsync(() => _apiClient.SetSourceAsync(idx));
    }

    [RelayCommand]
    private async Task SetAmpAsync(string indexText)
    {
        if (!CanControlMatrix || !int.TryParse(indexText, out int idx))
            return;

        // Subwoofer mode locks SPK C only, so AMP 3 remains selectable; unused ports stay disabled.
        if (!IsSlotUsed(PortKind.Amp, idx))
            return;

        await ExecuteCommandAsync(() => _apiClient.SetAmpAsync(idx));
    }

    [RelayCommand]
    private async Task SetSpeakerAsync(string indexText)
    {
        if (!CanControlMatrix || !int.TryParse(indexText, out int idx))
            return;
        if (idx > 1 && IsSubwooferLocked)
            return;
        if (!IsSlotUsed(PortKind.Speaker, idx))
            return;

        await ExecuteCommandAsync(() => _apiClient.SetSpeakerAsync(idx));
    }

    [RelayCommand]
    private async Task SetDisplayAsync(string displayName)
    {
        if (!CanControlMatrix)
            return;

        if (Enum.TryParse<DisplayMode>(displayName, ignoreCase: true, out var disp))
        {
            await ExecuteCommandAsync(() => _apiClient.SetDisplayAsync(disp));
        }
    }

    [RelayCommand]
    private async Task ToggleSubwooferAsync()
    {
        if (!CanControlMatrix || !IsV333)
            return;

        await ExecuteCommandAsync(() => _apiClient.SetSubwooferOnAsync(!IsSubwooferLocked));
    }

    [RelayCommand]
    private async Task ApplyProfileAsync(ProfileItemViewModel? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(_config.Host))
            return;

        await ExecuteCommandAsync(
            () => _chainService.ApplyProfileAsync(_apiClient, CurrentState, item.Profile, CurrentAliases),
            $"프로파일 적용됨: {item.Name}");
    }

    [RelayCommand]
    private async Task DeleteProfileAsync(ProfileItemViewModel? item)
    {
        if (item is null)
            return;

        _config.Profiles.RemoveAll(p => p.Id == item.Id);
        await _configService.SaveAsync(_config);
        RebuildProfileItems();
        StatusMessage = $"프로파일 삭제됨: {item.Name}";
    }

    public async Task SaveProfileAsync(SoundChainProfile profile)
    {
        var idx = _config.Profiles.FindIndex(p => p.Id == profile.Id);
        if (idx >= 0)
            _config.Profiles[idx] = profile.Clone();
        else
            _config.Profiles.Add(profile.Clone());

        await _configService.SaveAsync(_config);
        RebuildProfileItems();
        StatusMessage = $"프로파일 저장됨: {profile.Name}";
    }

    [RelayCommand]
    private async Task SaveAliasesAsync()
    {
        _config.Aliases.Sources = [Source1Alias.Trim(), Source2Alias.Trim(), Source3Alias.Trim()];
        _config.Aliases.Amps = [Amp1Alias.Trim(), Amp2Alias.Trim(), Amp3Alias.Trim()];
        _config.Aliases.Speakers = [SpeakerAAlias.Trim(), SpeakerBAlias.Trim(), SpeakerCAlias.Trim()];
        _config.Aliases.Normalize();

        await _configService.SaveAsync(_config);
        NotifyDerivedProperties();
        RebuildProfileItems();
        if (CurrentState is not null)
            UpdateChainSummary(CurrentState);

        RebuildPortTiles(CurrentState);

        StatusMessage = "포트 별칭이 저장되었습니다.";
    }

    [RelayCommand]
    private async Task SaveConnectionSettingsAsync()
    {
        ApplyConnectionInputsToConfig();
        ConfigureClientFromFields();
        await _configService.SaveAsync(_config);
        await RefreshStateAsync(allowAutoTrack: false);
    }

    [RelayCommand]
    private async Task ExportPresetsToClipboardAsync()
    {
        var json = _configService.ExportSharedPresetJson(_config);
        await Clipboard.Default.SetTextAsync(json);
        StatusMessage = "별칭 및 프로파일 JSON을 클립보드에 복사했습니다.";
    }

    [RelayCommand]
    private async Task ImportPresetsFromClipboardAsync()
    {
        var raw = await Clipboard.Default.GetTextAsync();
        if (string.IsNullOrWhiteSpace(raw))
        {
            StatusMessage = "클립보드에 설정 텍스트가 없습니다.";
            return;
        }

        if (!_configService.TryImportSharedPayload(raw, out var payload) || payload is null)
        {
            StatusMessage = "올바른 S.A.S 설정 텍스트(JSON/QR) 형식이 아닙니다.";
            return;
        }

        await ApplyImportedPayloadAsync(payload, "클립보드에서 설정을 가져왔습니다.");
    }

    public async Task ApplyImportedPayloadAsync(QrSyncPayload payload, string sourceLabel)
    {
        bool hostUpdated = false;
        if (!string.IsNullOrWhiteSpace(payload.Host))
        {
            _config.Host = payload.Host.Trim();
            _config.Port = payload.Port is >= 1 and <= 65535 ? payload.Port : 80;
            Host = _config.Host;
            PortText = _config.Port.ToString();
            ConfigureClientFromFields();
            hostUpdated = true;
        }

        if (payload.Aliases is not null)
        {
            _config.Aliases = payload.Aliases.Clone();
            LoadAliasFieldsFromConfig();
        }

        if (payload.Profiles.Count > 0)
        {
            _config.Profiles = payload.Profiles.Select(p => p.Clone()).ToList();
        }

        await _configService.SaveAsync(_config);
        NotifyDerivedProperties();
        RebuildProfileItems();
        if (CurrentState is not null)
            UpdateChainSummary(CurrentState);

        RebuildPortTiles(CurrentState);

        StatusMessage = sourceLabel;

        if (hostUpdated)
            await RefreshStateAsync(allowAutoTrack: false);
    }

    /// <summary>
    /// Sends a command and confirms it against /api/state. The caller has already updated the UI
    /// optimistically, so there is no artificial settle delay; a mismatch resends once (the firmware
    /// occasionally ACKs a command without applying it - see desktop commit ed124cf).
    /// </summary>
    private async Task ExecuteCommandAsync(
        Func<Task> action,
        string? successMessage = null,
        Func<DeviceState, bool>? verify = null,
        int attempts = 2)
    {
        await _syncLock.WaitAsync();
        try
        {
            IsBusy = true;

            DeviceState? fresh = null;
            int totalAttempts = Math.Max(1, attempts);

            for (int attempt = 1; attempt <= totalAttempts; attempt++)
            {
                await action();
                fresh = await ReadStateSafeAsync();

                if (verify is null || (fresh is not null && verify(fresh)))
                    break;
            }

            if (fresh is not null)
                ApplyDeviceState(fresh);
            else
                StatusMessage = "명령 확인 실패 (기기 응답 없음)";

            if (!string.IsNullOrWhiteSpace(successMessage))
                StatusMessage = successMessage;
        }
        catch (Exception ex)
        {
            IsConnected = false;
            StatusMessage = $"명령 실패: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            _syncLock.Release();
        }
    }

    private async Task<DeviceState?> ReadStateSafeAsync()
    {
        try
        {
            return await _apiClient.GetStateAsync();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Lights the tapped lamp immediately; the confirmation read re-derives the row (~100 ms).</summary>
    private void ApplyOptimisticSelection(PortKind kind, int index)
    {
        ObservableCollection<PortTileViewModel> row = kind switch
        {
            PortKind.Source => SourceTiles,
            PortKind.Amp => AmpTiles,
            _ => SpeakerTiles
        };

        for (int i = 0; i < row.Count; i++)
            row[i].IsSelected = i == index;

        switch (kind)
        {
            case PortKind.Source:
                ActiveSource = index;
                break;
            case PortKind.Amp:
                ActiveAmp = index;
                break;
            default:
                ActiveSpeaker = index;
                break;
        }

        UpdateChainSummaryOptimistic();
    }

    private void UpdateChainSummaryOptimistic()
    {
        bool subLocked = IsSubwooferLocked;
        var source = PortAliasHelper.FormatDisplay(_config.Aliases, PortKind.Source, ActiveSource);
        var amp = PortAliasHelper.FormatDisplay(_config.Aliases, PortKind.Amp, ActiveAmp);
        var speaker = PortAliasHelper.FormatDisplay(
            _config.Aliases, PortKind.Speaker, ActiveSpeaker, subLocked && ActiveSpeaker > 1);

        ActiveChainSummary = $"{source}  ·  {amp}  ·  {speaker}";
    }

    private void ApplyDeviceState(DeviceState state)
    {
        bool subLocked = state.IsV333 && state.IsSubwooferOn;

        CurrentState = state;
        IsConnected = true;
        PowerOn = state.IsPoweredOn;
        IsMenuLocked = state.IsHardwareMenuLocked;
        IsSubwooferLocked = subLocked;
        IsV333 = state.IsV333;
        ActiveMode = state.Mode;
        ActiveSource = state.SourceIndex;
        ActiveAmp = state.AmpIndex;
        ActiveSpeaker = state.SpeakerIndex;
        ActiveDisplay = state.Display;
        DeviceSsid = string.IsNullOrWhiteSpace(state.Ssid) ? "-" : state.Ssid;
        DeviceIp = string.IsNullOrWhiteSpace(state.Ip) ? Host : state.Ip;
        DeviceModelLabel = state.IsV333 ? $"S.A.S Selector ({state.ChannelCount}-CH V333)" : $"S.A.S Selector ({state.ChannelCount}-CH)";
        StatusMessage = state.IsPoweredOn ? "연결됨 · POWER ON" : "연결됨 · STANDBY";

        UpdateChainSummary(state);
        NotifyDerivedProperties();
        RebuildPortTiles(state);
        UpdateLogoSource();
    }

    private void UpdateChainSummary(DeviceState state)
    {
        bool subLocked = state.IsV333 && state.IsSubwooferOn;
        var s = PortAliasHelper.FormatDisplay(_config.Aliases, PortKind.Source, state.SourceIndex);
        var a = PortAliasHelper.FormatDisplay(_config.Aliases, PortKind.Amp, state.AmpIndex);
        var spk = PortAliasHelper.FormatDisplay(_config.Aliases, PortKind.Speaker, state.SpeakerIndex, subLocked && state.SpeakerIndex > 1);
        ActiveChainSummary = $"{s}  ·  {a}  ·  {spk}";
    }

    private void LoadFieldsFromConfig()
    {
        Host = _config.Host;
        PortText = _config.Port.ToString();
        ManualSubnetCidr = _config.ManualSubnetCidr;
        AutoTrackIpOnDisconnect = _config.AutoTrackIpOnDisconnect;
        LoadAliasFieldsFromConfig();
    }

    private void LoadAliasFieldsFromConfig()
    {
        Source1Alias = _config.Aliases.Sources[0];
        Source2Alias = _config.Aliases.Sources[1];
        Source3Alias = _config.Aliases.Sources[2];
        Amp1Alias = _config.Aliases.Amps[0];
        Amp2Alias = _config.Aliases.Amps[1];
        Amp3Alias = _config.Aliases.Amps[2];
        SpeakerAAlias = _config.Aliases.Speakers[0];
        SpeakerBAlias = _config.Aliases.Speakers[1];
        SpeakerCAlias = _config.Aliases.Speakers[2];
    }

    private void ApplyConnectionInputsToConfig()
    {
        _config.Host = (Host ?? string.Empty).Trim();
        _config.Port = int.TryParse(PortText, out int p) && p is >= 1 and <= 65535 ? p : 80;
        PortText = _config.Port.ToString();
        _config.ManualSubnetCidr = (ManualSubnetCidr ?? string.Empty).Trim();
        _config.AutoTrackIpOnDisconnect = AutoTrackIpOnDisconnect;
    }

    private void ConfigureClientFromFields()
    {
        var baseUri = _config.BuildBaseUri();
        if (!string.IsNullOrEmpty(baseUri))
            _apiClient.Configure(baseUri, _config.TimeoutMs);
    }

    private string GetTileTitle(PortKind kind, int index, bool subLocked = false)
    {
        var code = PortAliasHelper.GetSlotCode(kind, index, subLocked);
        if (!IsSlotUsed(kind, index))
            return $"{code}\n미사용";

        var alias = PortAliasHelper.GetAlias(_config.Aliases, kind, index);
        if (subLocked)
            return $"{code}\n서브우퍼 잠금";

        return string.IsNullOrWhiteSpace(alias) ? $"{code}\n미사용" : $"{code}\n{alias}";
    }

    private void RebuildProfileItems()
    {
        Profiles.Clear();
        foreach (var profile in _config.Profiles)
        {
            Profiles.Add(new ProfileItemViewModel(profile, profile.FormatSasChainSummary(_config.Aliases)));
        }

        RebuildChainSlots();
    }

    private void RefreshAliasLabels()
    {
        OnPropertyChanged(nameof(Source1Display));
        OnPropertyChanged(nameof(Source2Display));
        OnPropertyChanged(nameof(Source3Display));
        OnPropertyChanged(nameof(Amp1Display));
        OnPropertyChanged(nameof(Amp2Display));
        OnPropertyChanged(nameof(Amp3Display));
        OnPropertyChanged(nameof(SpeakerADisplay));
        OnPropertyChanged(nameof(SpeakerBDisplay));
        OnPropertyChanged(nameof(SpeakerCDisplay));
    }

    // ----- Rack deck commands (2026-12-12 overhaul) -----

    [RelayCommand]
    private async Task TogglePowerFromLogoAsync()
    {
        try
        {
            HapticFeedback.Default.Perform(HapticFeedbackType.Click);
        }
        catch
        {
        }

        await TogglePowerAsync();
    }

    /// <summary>Settings tabs: 0 = general (connection/aliases), 1 = sound-chain profiles, 2 = VU meter.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowConnectionTab))]
    [NotifyPropertyChangedFor(nameof(ShowProfilesTab))]
    [NotifyPropertyChangedFor(nameof(ShowVuTab))]
    private int _settingsTab;

    public bool ShowConnectionTab => SettingsTab == 0;
    public bool ShowProfilesTab => SettingsTab == 1;
    public bool ShowVuTab => SettingsTab == 2;

    [RelayCommand]
    private void SelectSettingsTab(string? tab) => SettingsTab = tab switch
    {
        "profiles" => 1,
        "vu" => 2,
        _ => 0
    };

    [RelayCommand]
    private Task OpenSettingsAsync() => OpenSettingsTabAsync(0);

    /// <summary>Sound-chain profiles live in the settings page's second tab.</summary>
    [RelayCommand]
    private Task OpenProfilesAsync() => OpenSettingsTabAsync(1);

    /// <summary>VU meter reaction settings live in the settings page's third tab.</summary>
    [RelayCommand]
    private Task OpenVuSettingsAsync() => OpenSettingsTabAsync(2);

    private async Task OpenSettingsTabAsync(int tab)
    {
        // Every page binds the same singleton view model, so the tab can be selected up front - no
        // need to look at whatever page happens to be current.
        SettingsTab = tab;

        if (Shell.Current is { } shell)
            await shell.GoToAsync("settings");
    }

    [RelayCommand]
    private void ToggleAdvanced() => ShowAdvanced = !ShowAdvanced;

    [RelayCommand]
    private async Task SelectPortAsync(PortTileViewModel? tile)
    {
        if (tile is null || !tile.IsTileEnabled || !CanControlMatrix || !IsSlotUsed(tile.Kind, tile.Index))
            return;

        if (tile.Kind == PortKind.Speaker && tile.Index > 1 && IsSubwooferLocked)
            return;

        try
        {
            HapticFeedback.Default.Perform(HapticFeedbackType.Click);
        }
        catch
        {
        }

        Func<Task> action = tile.Kind switch
        {
            PortKind.Source => () => _apiClient.SetSourceAsync(tile.Index),
            PortKind.Amp => () => _apiClient.SetAmpAsync(tile.Index),
            _ => () => _apiClient.SetSpeakerAsync(tile.Index)
        };

        // Light the lamp on the next frame; the confirmation read (~100 ms) re-derives the row.
        ApplyOptimisticSelection(tile.Kind, tile.Index);

        int index = tile.Index;
        PortKind kind = tile.Kind;
        await ExecuteCommandAsync(action, verify: s => SelectedIndex(s, kind) == index);
    }

    [RelayCommand]
    private async Task ApplyChainSlotAsync(ChainSlotViewModel? slot)
    {
        if (slot?.ProfileId is not Guid id || string.IsNullOrWhiteSpace(_config.Host))
            return;

        var profile = _config.Profiles.FirstOrDefault(p => p.Id == id);
        if (profile is null)
        {
            RebuildChainSlots();
            return;
        }

        // Optimistic chain: light the lamps the profile selects before the device round trip.
        if (profile.SasSourceIndex is int sourceIndex)
            ApplyOptimisticSelection(PortKind.Source, sourceIndex);
        if (profile.SasAmpIndex is int ampIndex)
            ApplyOptimisticSelection(PortKind.Amp, ampIndex);
        if (profile.SasSpeakerIndex is int speakerIndex)
            ApplyOptimisticSelection(PortKind.Speaker, speakerIndex);
        if (profile.SasSubwoofer is bool subOn)
        {
            IsSubwooferLocked = subOn;
            NotifyDerivedProperties();
        }

        await ExecuteCommandAsync(
            () => _chainService.ApplyProfileAsync(_apiClient, CurrentState, profile, CurrentAliases),
            $"체인 적용됨: {profile.Name}",
            verify: s => profile.SasAmpIndex is not int amp || s.AmpIndex == amp);

        _config.LastAppliedProfileId = profile.Id;
        await _configService.SaveAsync(_config);
        RebuildChainSlots();
    }

    /// <summary>Long-press on a chain slot: assign (or clear) one of the saved profiles.</summary>
    [RelayCommand]
    private async Task AssignChainSlotAsync(ChainSlotViewModel? slot)
    {
        if (slot is null)
            return;

        // Shell.CurrentPage can be null inside Shell navigation; fall back to the Shell itself (a Page).
        Page? page = Shell.Current?.CurrentPage
                     ?? Shell.Current
                     ?? Application.Current?.Windows.FirstOrDefault()?.Page;

        if (page is null)
            return;

        if (_config.Profiles.Count == 0)
        {
            bool manage = await page.DisplayAlertAsync(
                "저장된 프로파일 없음",
                "먼저 사운드 체인 프로파일을 만들어 주세요.",
                "프로파일 관리",
                "취소");

            if (manage)
                await OpenProfilesAsync();
            return;
        }

        string[] options = _config.Profiles.Select(p => p.Name).ToArray();
        string choice = await page.DisplayActionSheetAsync(
            $"{slot.SlotCode} — 지정할 프로파일", "취소", "비우기", options);

        if (string.IsNullOrEmpty(choice) || choice == "취소")
            return;

        while (_config.FavoriteChainIds.Count < 3)
            _config.FavoriteChainIds.Add(null);

        if (choice == "비우기")
        {
            _config.FavoriteChainIds[slot.Slot] = null;
            StatusMessage = $"{slot.SlotCode} 지정 해제";
        }
        else
        {
            var match = _config.Profiles.FirstOrDefault(p => p.Name == choice);
            if (match is null)
                return;

            _config.FavoriteChainIds[slot.Slot] = match.Id;
            StatusMessage = $"{slot.SlotCode} 지정: {match.Name}";
        }

        await _configService.SaveAsync(_config);
        RebuildChainSlots();
    }

    private void RebuildPortTiles(DeviceState? state)
    {
        RebuildPortRow(SourceTiles, PortKind.Source, state);
        RebuildPortRow(AmpTiles, PortKind.Amp, state);
        RebuildPortRow(SpeakerTiles, PortKind.Speaker, state);
    }

    private void RebuildPortRow(ObservableCollection<PortTileViewModel> row, PortKind kind, DeviceState? state)
    {
        int channels = state?.ChannelCount ?? PortAliases.SlotCount;
        bool subLocked = state is { IsV333: true, IsSubwooferOn: true };

        for (int i = 0; i < row.Count; i++)
        {
            var tile = row[i];
            bool used = IsSlotUsed(kind, i);
            bool inRange = i < channels;
            bool locked = kind == PortKind.Speaker && subLocked && i > 1;

            tile.SlotCode = PortAliasHelper.GetSlotCode(kind, i, locked);
            tile.IsUnused = !used;
            tile.IsLocked = locked;
            // Slot code is the primary line; the second line is the user alias only (no duplication).
            tile.Title = !used
                ? "미사용"
                : (PortAliasHelper.GetAlias(_config.Aliases, kind, i) ?? string.Empty);
            tile.IsSelected = state is not null && inRange && SelectedIndex(state, kind) == i;
            // An already selected lamp stays tappable (=no-op) but is not dimmed; only ports the user
            // cannot switch to (unused / locked / off) are disabled.
            tile.IsTileEnabled = CanControlMatrix && inRange && used && !locked;
        }
    }

    private static int SelectedIndex(DeviceState state, PortKind kind) => kind switch
    {
        PortKind.Source => state.SourceIndex,
        PortKind.Amp => state.AmpIndex,
        _ => state.SpeakerIndex
    };

    private void RebuildChainSlots()
    {
        while (_config.FavoriteChainIds.Count < 3)
            _config.FavoriteChainIds.Add(null);

        for (int i = 0; i < ChainSlots.Count; i++)
        {
            var slot = ChainSlots[i];
            Guid? id = _config.FavoriteChainIds[i];
            var profile = id is Guid gid ? _config.Profiles.FirstOrDefault(p => p.Id == gid) : null;

            slot.ProfileId = profile?.Id;
            slot.IsAssigned = profile is not null;
            slot.Name = profile?.Name ?? "지정 안 됨";
            slot.IsActive = profile is not null && _config.LastAppliedProfileId == profile.Id;
        }
    }

    private void UpdateLogoSource() =>
        LogoSource = _config.LogoStyle == MobileLogoStyle.McIntosh
            ? (PowerOn ? "logo_mcintosh.png" : "logo_mcintosh_off.png")
            : (PowerOn ? "logo_sas.png" : "logo_sas_off.png");

    // ----- Microphone VU (P2) -----

    partial void OnMicOnChanged(bool value)
    {
        if (!_suppressMicSave)
            _ = ApplyMicStateAsync(value);
    }

    /// <summary>Starts / stops the microphone meter and persists the switch.</summary>
    public async Task ApplyMicStateAsync(bool enable)
    {
        if (enable)
        {
            bool ok = await _micLevel.StartAsync();
            MicStatus = ok
                ? $"폰 마이크 수음 중 · 감도 {_config.MicTrimDb:0} dB"
                : "마이크 권한이 필요합니다 (설정 → 앱 권한)";

            if (!ok)
            {
                _suppressMicSave = true;
                try
                {
                    MicOn = false;
                }
                finally
                {
                    _suppressMicSave = false;
                }

                ParkVu();
                return;
            }
        }
        else
        {
            _micLevel.Stop();
            MicStatus = "마이크 VU 꺼짐";
            ParkVu();
        }

        if (_config.MicEnabled != enable)
        {
            _config.MicEnabled = enable;
            await _configService.SaveAsync(_config);
        }
    }

    // ----- TEMP: VU responsiveness debug knobs (MORE drawer sliders, not persisted) -----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VuAttackLabel))]
    private double _vuAttackMs = 20;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VuReleaseLabel))]
    private double _vuReleaseMs = 115;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VuSlewLabel))]
    private double _vuSlewDegPerSec = 2300;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VuTickLabel))]
    private double _vuTickMs = 10;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VuBoostLabel))]
    private double _vuBoostDb = 20;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VuGateLabel))]
    private double _vuGateDb = -66;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MicEnvAttackLabel))]
    private double _micEnvAttackMs = 15;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MicEnvReleaseLabel))]
    private double _micEnvReleaseMs = 210;

    public string VuAttackLabel => $"{VuAttackMs:0} ms";
    public string VuReleaseLabel => $"{VuReleaseMs:0} ms";
    public string VuSlewLabel => $"{VuSlewDegPerSec:0} °/s";
    public string VuTickLabel => $"{VuTickMs:0} ms";
    public string VuBoostLabel => $"{VuBoostDb:0} dB";
    public string VuGateLabel => $"{VuGateDb:0} dB";
    public string MicEnvAttackLabel => $"{MicEnvAttackMs:0} ms";
    public string MicEnvReleaseLabel => $"{MicEnvReleaseMs:0} ms";

    partial void OnVuAttackMsChanged(double value)
    {
        VuMeterScale.Tuning.AttackMs = value;
        SaveVuTuningThrottled();
    }

    partial void OnVuReleaseMsChanged(double value)
    {
        VuMeterScale.Tuning.ReleaseMs = value;
        SaveVuTuningThrottled();
    }

    partial void OnVuSlewDegPerSecChanged(double value)
    {
        VuMeterScale.Tuning.MaxSlewDegPerSec = value;
        SaveVuTuningThrottled();
    }

    partial void OnVuTickMsChanged(double value)
    {
        if (_vuTimer is not null)
            _vuTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(value, 8, 120));

        SaveVuTuningThrottled();
    }

    partial void OnVuBoostDbChanged(double value) => SaveVuTuningThrottled();

    partial void OnVuGateDbChanged(double value) => SaveVuTuningThrottled();

    partial void OnMicEnvAttackMsChanged(double value)
    {
        MicLevelTuning.AttackMs = value;
        SaveVuTuningThrottled();
    }

    partial void OnMicEnvReleaseMsChanged(double value)
    {
        MicLevelTuning.ReleaseMs = value;
        SaveVuTuningThrottled();
    }

    /// <summary>Set while the values come from the config (no immediate write-back).</summary>
    private bool _suppressVuTuningSave;

    private DateTimeOffset _lastVuTuningSave = DateTimeOffset.MinValue;

    /// <summary>Persists the VU settings, throttled so dragging a slider does not hammer the file.</summary>
    private void SaveVuTuningThrottled()
    {
        if (_suppressVuTuningSave)
            return;

        var now = DateTimeOffset.UtcNow;
        if (now - _lastVuTuningSave < TimeSpan.FromMilliseconds(500))
            return;

        _lastVuTuningSave = now;
        _config.VuAttackMs = VuAttackMs;
        _config.VuReleaseMs = VuReleaseMs;
        _config.VuSlewDegPerSec = VuSlewDegPerSec;
        _config.VuTickMs = (int)Math.Round(VuTickMs);
        _config.VuBoostDb = VuBoostDb;
        _config.VuGateDb = VuGateDb;
        _config.MicEnvAttackMs = MicEnvAttackMs;
        _config.MicEnvReleaseMs = MicEnvReleaseMs;
        _ = SaveConfigQuietlyAsync();
    }

    /// <summary>Pulls the persisted VU reaction values into the sliders and the tuners.</summary>
    private void LoadVuTuningFromConfig()
    {
        _suppressVuTuningSave = true;
        try
        {
            VuAttackMs = _config.VuAttackMs;
            VuReleaseMs = _config.VuReleaseMs;
            VuSlewDegPerSec = _config.VuSlewDegPerSec;
            VuTickMs = _config.VuTickMs;
            VuBoostDb = _config.VuBoostDb;
            VuGateDb = _config.VuGateDb;
            MicEnvAttackMs = _config.MicEnvAttackMs;
            MicEnvReleaseMs = _config.MicEnvReleaseMs;
        }
        finally
        {
            _suppressVuTuningSave = false;
        }

        ApplyVuTuning();
    }

    /// <summary>Pushes the slider values into the (shared) ballistics / smoothing tuners.</summary>
    private void ApplyVuTuning()
    {
        VuMeterScale.Tuning.AttackMs = VuAttackMs;
        VuMeterScale.Tuning.ReleaseMs = VuReleaseMs;
        VuMeterScale.Tuning.MaxSlewDegPerSec = VuSlewDegPerSec;
        MicLevelTuning.AttackMs = MicEnvAttackMs;
        MicLevelTuning.ReleaseMs = MicEnvReleaseMs;
    }

    [RelayCommand]
    private void ResetVuTuning()
    {
        VuAttackMs = 20;
        VuReleaseMs = 115;
        VuSlewDegPerSec = 2300;
        VuTickMs = 10;
        VuBoostDb = 20;
        VuGateDb = -66;
        MicEnvAttackMs = 15;
        MicEnvReleaseMs = 210;
    }

    /// <summary>Deck visible: run the VU tick (~60 fps) and (re)start the microphone if enabled.</summary>
    public void StartVu()
    {
        if (_vuTimer is null)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null)
                return;

            _vuTimer = dispatcher.CreateTimer();
            _vuTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(VuTickMs, 8, 120));
            _vuTimer.Tick += (_, _) => UpdateVu();
        }

        _vuTimer.Start();

        // Open the microphone one tick later: AudioRecord init is slow and the deck must paint first.
        if (MicOn && !_micLevel.IsRunning && !_micStartQueued)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is not null)
            {
                _micStartQueued = true;
                dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(400), () =>
                {
                    _micStartQueued = false;
                    _ = ApplyMicStateAsync(true);
                });
            }
            else
            {
                _ = ApplyMicStateAsync(true);
            }
        }

        // The media bar lives on the deck only - re-check access and poll while visible.
        _ = RefreshMediaAccessAsync();
    }

    /// <summary>Deck hidden: stop the meter and release the microphone (battery / privacy).</summary>
    public void StopVu()
    {
        _vuTimer?.Stop();
        _mediaTimer?.Stop();
        _micLevel.Stop();
        ParkVu();

        if (MicOn)
            MicStatus = "마이크 VU 일시정지 (화면 복귀 시 재개)";
    }

    private int _micTextTick;

    private readonly System.Diagnostics.Stopwatch _vuClock = System.Diagnostics.Stopwatch.StartNew();
    private long _lastVuTickMs;

    private void UpdateVu()
    {
        // Real elapsed time: the beat of the tick is honest even when the UI thread is busy, so the
        // ballistics stay frame-rate independent.
        long nowMs = _vuClock.ElapsedMilliseconds;
        double dtMs = _lastVuTickMs == 0 ? 16.0 : nowMs - _lastVuTickMs;
        _lastVuTickMs = nowMs;

        if (!PowerOn || !_micLevel.IsRunning)
        {
            ParkVu();
            UpdateMicLevelText(0f);
            return;
        }

        float peak = _micLevel.Peak;
        UpdateMicLevelText(peak);

        float gatePeak = (float)Math.Pow(10.0, Math.Clamp(VuGateDb, -70, -20) / 20.0);
        if (peak <= gatePeak)
        {
            if (++_vuSilenceTicks >= 6)
                ParkVu();
            return;
        }

        _vuSilenceTicks = 0;
        double db = VuMeterScale.DbFromPeak(peak) + _config.MicTrimDb + VuBoostDb;
        VuAngle = VuMeterScale.StepAngleTimed(VuAngle, VuMeterScale.ToAngleFromDb(db), dtMs);
    }

    private void UpdateMicLevelText(float peak)
    {
        if (++_micTextTick < 15)   // ~4 x per second
            return;

        _micTextTick = 0;
        MicLevelText = peak <= 0.0006f ? "— dB" : $"{VuMeterScale.DbFromPeak(peak):0} dB";
    }

    private void ParkVu()
    {
        _vuSilenceTicks = 0;
        VuAngle = VuMeterScale.MinAngle;
    }

    // ----- Media bar (P5 rework): phone MediaSession only (no Spotify API, key or OAuth) -----

    /// <summary>Fallback bar colour while no artwork tint is available (matches the rack panel).</summary>
    private static readonly Color RackPanelColor = Color.FromArgb("#0E1116");

    private long _mediaDurationMs;
    private long _seekTargetMs = -1;
    private DateTimeOffset _seekAt = DateTimeOffset.MinValue;
    private bool _mediaSeeking;
    private byte[]? _lastBackdrop;
    private int _lastTint;

    [ObservableProperty] private bool _mediaSupported = true;
    [ObservableProperty] private bool _hasMediaAccess;
    [ObservableProperty] private string _mediaAccessLabel = "알림 접근 허용";
    [ObservableProperty] private string _mediaSourceLabel = "미디어";
    [ObservableProperty] private bool _mediaHasSession;
    [ObservableProperty] private bool _mediaHasTrack;
    [ObservableProperty] private bool _mediaPlaying;
    [ObservableProperty] private string _mediaTitle = "재생 중인 미디어 없음";
    [ObservableProperty] private string _mediaArtist = "폰에서 음악을 재생하세요";
    [ObservableProperty] private string _mediaAlbum = string.Empty;
    [ObservableProperty] private string _mediaElapsed = "00:00";
    [ObservableProperty] private string _mediaDuration = "--:--";
    [ObservableProperty] private double _mediaProgress;
    [ObservableProperty] private ImageSource? _mediaArt;
    [ObservableProperty] private bool _showMediaSheet;

    /// <summary>Blurred album art used as the panel backdrop (desktop ALBUM view parity).</summary>
    [ObservableProperty] private ImageSource? _mediaBackdrop;

    /// <summary>Alpha of the blurred backdrop over the rack panel colour.</summary>
    [ObservableProperty] private double _backdropOpacity = 0.8;

    /// <summary>Bar background = artwork's dominant colour blended towards the rack panel.</summary>
    [ObservableProperty] private Color _mediaBarColor = RackPanelColor;

    /// <summary>Panel height, set by the page so the sheet's top edge lands under the VU meter.</summary>
    [ObservableProperty] private double _sheetHeight = 420;

    /// <summary>Big album art in the panel: derived from the measured panel height.</summary>
    public double SheetArtSize => Math.Clamp(SheetHeight * 0.40, 132, 280);

    partial void OnSheetHeightChanged(double value) => OnPropertyChanged(nameof(SheetArtSize));

    [ObservableProperty] private string _mediaStatus = "미디어 세션 대기";

    public bool CanControlMedia => MediaHasSession;

    /// <summary>Material transport icon (white circle + punched-out glyph, generated from the mockup).</summary>
    public ImageSource MediaTransportSource => MediaPlaying
        ? ImageSource.FromFile("media_pause.png")
        : ImageSource.FromFile("media_play.png");

    /// <summary>The "알림 접근 허용" button only shows while the grant is missing.</summary>
    public bool ShowMediaAccessButton => MediaSupported && !HasMediaAccess;

    partial void OnMediaPlayingChanged(bool value) => OnPropertyChanged(nameof(MediaTransportSource));

    partial void OnMediaHasSessionChanged(bool value) => OnPropertyChanged(nameof(CanControlMedia));

    partial void OnHasMediaAccessChanged(bool value) => OnPropertyChanged(nameof(ShowMediaAccessButton));

    partial void OnMediaSupportedChanged(bool value) => OnPropertyChanged(nameof(ShowMediaAccessButton));


    /// <summary>Checks the system notification-access grant. Never blocks the first frame.</summary>
    private async Task InitializeMediaAsync()
    {
        try
        {
            MediaSupported = _mediaSession.IsSupported;

            if (!MediaSupported)
            {
                MediaStatus = "이 플랫폼에서는 폰 미디어 세션을 지원하지 않습니다";
                return;
            }

            await RefreshMediaAccessAsync();
        }
        catch (Exception ex)
        {
            MediaStatus = $"미디어 초기화 오류: {ex.Message}";
        }
    }

    /// <summary>Re-checks the grant - the deck re-appears after the user returns from the system screen.</summary>
    private async Task RefreshMediaAccessAsync()
    {
        bool access = _mediaSession.IsSupported && _mediaSession.HasAccess;
        if (access != HasMediaAccess)
        {
            HasMediaAccess = access;
            MediaAccessLabel = access ? "알림 접근 허용됨" : "알림 접근 허용";
        }

        if (!access)
        {
            _mediaTimer?.Stop();
            MediaStatus = MediaSupported ? "설정에서 알림 접근을 허용하세요" : "미디어 세션 미지원";
            return;
        }

        StartMediaPolling();
        await RefreshMediaAsync();
    }

    private void StartMediaPolling()
    {
        if (!HasMediaAccess)
            return;

        if (_mediaTimer is null)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null)
                return;

            _mediaTimer = dispatcher.CreateTimer();
            _mediaTimer.Interval = TimeSpan.FromSeconds(1);
            _mediaTimer.Tick += async (_, _) => await RefreshMediaAsync();
        }

        _mediaTimer.Start();
    }

    private async Task RefreshMediaAsync()
    {
        if (!HasMediaAccess || _mediaPolling)
            return;

        _mediaPolling = true;
        try
        {
            ApplyMediaSnapshot(await _mediaSession.ReadAsync());
        }
        catch (Exception ex)
        {
            MediaStatus = $"미디어 오류: {ex.Message}";
        }
        finally
        {
            _mediaPolling = false;
        }
    }

    private void ApplyMediaSnapshot(PhoneMediaSnapshot snapshot)
    {
        MediaHasSession = snapshot.HasSession;
        MediaHasTrack = snapshot.HasTrack;
        MediaPlaying = snapshot.IsPlaying;
        _mediaDurationMs = snapshot.DurationMs;

        if (!string.IsNullOrWhiteSpace(snapshot.SourceApp))
            MediaSourceLabel = snapshot.SourceApp;

        MediaTitle = snapshot.HasTrack ? snapshot.Title : "재생 중인 미디어 없음";
        MediaArtist = snapshot.HasTrack ? snapshot.Artist : "폰에서 음악을 재생하세요";
        MediaAlbum = snapshot.Album;
        MediaDuration = snapshot.DurationText;

        // Seek must be reflected immediately: MediaSession keeps reporting the pre-seek position until
        // the player catches up (worse on Spotify Connect), so hold the requested position briefly.
        long position = snapshot.PositionMs;
        bool seekPending = false;
        if (_seekTargetMs >= 0)
        {
            bool fresh = DateTimeOffset.UtcNow - _seekAt < TimeSpan.FromSeconds(2.5);
            bool caughtUp = Math.Abs(snapshot.PositionMs - _seekTargetMs) <= 1500;
            if (fresh && !caughtUp)
            {
                position = _seekTargetMs;
                seekPending = true;
            }
            else
            {
                _seekTargetMs = -1;
            }
        }

        // Do not fight the user's finger: skip progress updates while the slider is being dragged.
        if (!_mediaSeeking)
        {
            MediaElapsed = MediaPlaybackSnapshot.FormatClock(TimeSpan.FromMilliseconds(Math.Max(0, position)));
            MediaProgress = snapshot.DurationMs <= 0
                ? 0
                : Math.Clamp((double)position / snapshot.DurationMs, 0, 1);
        }

        if (!ReferenceEquals(snapshot.ArtBytes, _lastMediaArt))
        {
            _lastMediaArt = snapshot.ArtBytes;
            MediaArt = snapshot.ArtBytes is { Length: > 0 } bytes
                ? ImageSource.FromStream(() => new MemoryStream(bytes))
                : null;
        }

        if (!ReferenceEquals(snapshot.BackdropBytes, _lastBackdrop))
        {
            _lastBackdrop = snapshot.BackdropBytes;
            MediaBackdrop = snapshot.BackdropBytes is { Length: > 0 } backdrop
                ? ImageSource.FromStream(() => new MemoryStream(backdrop))
                : null;
        }

        // Bar background: the artwork's dominant colour, blended dark so the text stays legible.
        if (snapshot.TintColor != _lastTint)
        {
            _lastTint = snapshot.TintColor;
            MediaBarColor = snapshot.HasTint
                ? Color.FromArgb($"#{snapshot.TintColor & 0xFFFFFF:X6}")
                : RackPanelColor;
        }

        MediaStatus = snapshot.HasTrack
            ? $"{(snapshot.IsPlaying ? "재생 중" : "일시정지")} · {MediaSourceLabel}"
            : "재생 대기 (폰에서 음악을 재생하세요)";

        if (seekPending)
            MediaStatus = $"이동 중 · {MediaElapsed}";
    }

    /// <summary>Sheet state for the page's slide-up animation (the page animates, the VM owns state).</summary>
    public void SetMediaSheetOpen(bool open) => ShowMediaSheet = open;

    /// <summary>
    /// While the user drags the seek slider the 1 s poll must not fight the thumb, otherwise the
    /// progress jumps back mid-drag (the slider is a TwoWay binding).
    /// </summary>
    public void BeginMediaSeek() => _mediaSeeking = true;

    public void EndMediaSeek() => _mediaSeeking = false;
    [RelayCommand]
    private void ToggleMediaSheet() => ShowMediaSheet = !ShowMediaSheet;

    /// <summary>Opens the system "notification access" screen - the only setup this feature needs.</summary>
    [RelayCommand]
    private async Task OpenMediaAccessAsync()
    {
        try
        {
            HapticFeedback.Default.Perform(HapticFeedbackType.Click);
        }
        catch
        {
        }

        await _mediaSession.OpenAccessSettingsAsync();
        MediaStatus = "알림 접근을 허용한 뒤 이 화면으로 돌아오세요";
    }

    [RelayCommand]
    private async Task ToggleMediaPlayAsync()
    {
        if (!CanControlMedia)
            return;

        bool wasPlaying = MediaPlaying;
        MediaPlaying = !wasPlaying;   // optimistic: the glyph flips on the next frame

        if (wasPlaying)
            await _mediaSession.PauseAsync();
        else
            await _mediaSession.PlayAsync();

        await Task.Delay(150);
        await RefreshMediaAsync();
    }

    [RelayCommand]
    private async Task MediaNextAsync()
    {
        if (!CanControlMedia)
            return;

        await _mediaSession.NextAsync();
        await Task.Delay(150);
        await RefreshMediaAsync();
    }

    [RelayCommand]
    private async Task MediaPreviousAsync()
    {
        if (!CanControlMedia)
            return;

        await _mediaSession.PreviousAsync();
        await Task.Delay(150);
        await RefreshMediaAsync();
    }

    /// <summary>Seek from the sheet slider (ratio 0..1 of the track duration).</summary>
    [RelayCommand]
    private async Task MediaSeekAsync(double ratio)
    {
        if (!CanControlMedia || _mediaDurationMs <= 0)
            return;

        double clamped = Math.Clamp(ratio, 0, 1);
        long target = (long)(clamped * _mediaDurationMs);

        // Show the jump immediately and keep it until the session reports the new position.
        _seekTargetMs = target;
        _seekAt = DateTimeOffset.UtcNow;

        MediaProgress = clamped;
        MediaElapsed = MediaPlaybackSnapshot.FormatClock(TimeSpan.FromMilliseconds(target));

        await _mediaSession.SeekAsync(target);
        await RefreshMediaAsync();
    }


    private void NotifyDerivedProperties()
    {
        OnPropertyChanged(nameof(CanTogglePower));
        OnPropertyChanged(nameof(CanControlMatrix));
        OnPropertyChanged(nameof(CanSelectSource1));
        OnPropertyChanged(nameof(CanSelectSource2));
        OnPropertyChanged(nameof(CanSelectSource3));
        OnPropertyChanged(nameof(CanSelectAmp1));
        OnPropertyChanged(nameof(CanSelectAmp2));
        OnPropertyChanged(nameof(CanSelectAmp3));
        OnPropertyChanged(nameof(CanSelectSpeakerA));
        OnPropertyChanged(nameof(CanSelectSpeakerB));
        OnPropertyChanged(nameof(CanSelectSpeakerC));
        OnPropertyChanged(nameof(IsBypassVisible));
        OnPropertyChanged(nameof(PowerButtonText));
        OnPropertyChanged(nameof(PowerSubText));
        RefreshAliasLabels();
    }
}
