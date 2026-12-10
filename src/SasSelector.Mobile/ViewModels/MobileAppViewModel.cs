using System.Collections.ObjectModel;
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

public sealed partial class MobileAppViewModel : ObservableObject
{
    private readonly ISasApiClient _apiClient;
    private readonly MobileConfigService _configService;
    private readonly MobileDiscoveryService _discoveryService;
    private readonly MobileChainService _chainService;

    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private DateTimeOffset _lastAutoTrackAttempt = DateTimeOffset.MinValue;
    private IDispatcherTimer? _pollTimer;
    private MobileConfig _config = new();
    private bool _initialized;

    public MobileAppViewModel(
        ISasApiClient apiClient,
        MobileConfigService configService,
        MobileDiscoveryService discoveryService,
        MobileChainService chainService)
    {
        _apiClient = apiClient;
        _configService = configService;
        _discoveryService = discoveryService;
        _chainService = chainService;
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

    // Derived UI helpers
    public bool CanTogglePower => IsConnected && !IsMenuLocked;
    public bool CanControlMatrix => IsConnected && PowerOn && !IsMenuLocked;

    // Ports without a real alias ("미사용" or blank) are disabled on the remote deck too.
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
        _config = await _configService.LoadAsync();
        LoadFieldsFromConfig();
        RefreshAliasLabels();
        RebuildProfileItems();

        if (!string.IsNullOrWhiteSpace(_config.Host))
        {
            ConfigureClientFromFields();
            await RefreshStateAsync(allowAutoTrack: true);
        }
        else
        {
            StatusMessage = "기기 IP가 없습니다. [별칭 · 연결] 탭에서 자동 탐색을 눌러주세요.";
        }

        StartPolling();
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
            var hit = await _discoveryService.DiscoverDeviceAsync(
                _config.Port,
                _config.ManualSubnetCidr,
                probeTimeoutMs: 650);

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
                var hit = await _discoveryService.DiscoverDeviceAsync(
                    _config.Port,
                    _config.ManualSubnetCidr,
                    probeTimeoutMs: 550);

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

        await ExecuteCommandAsync(() => _apiClient.TogglePowerAsync());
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

        StatusMessage = sourceLabel;

        if (hostUpdated)
            await RefreshStateAsync(allowAutoTrack: false);
    }

    private async Task ExecuteCommandAsync(Func<Task> action, string? successMessage = null)
    {
        await _syncLock.WaitAsync();
        try
        {
            IsBusy = true;
            await action();
            await Task.Delay(180);
            var refreshed = await _apiClient.GetStateAsync();
            ApplyDeviceState(refreshed);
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
