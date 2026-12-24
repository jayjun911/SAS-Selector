using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SasSelector.App.Services;
using SasSelector.Core.Diagnostics;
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

// (RackSkinOption enum-based record removed — rack skins are now folder-based, see ISkinService / SkinInfo.)

public sealed record AlbumTransitionOption(AlbumTransitionKind Kind, string Name)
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
    private readonly IMediaSessionService _mediaService;
    private readonly ISkinService _skinService;

    private DeviceState? _lastState;
    private ConnectionStatus _lastStatus = ConnectionStatus.Connecting;
    private bool _suppressPlaybackSelection;
    private readonly DispatcherTimer _vuTimer;
    private readonly DispatcherTimer _mediaTimer;

    // Snapshot of the config, refreshed on ConfigChanged. The 60-200 ms UI tick used to call
    // IConfigService.Current (a full AppConfig clone) on every tick - 100 allocations/s of
    // shortcuts/profiles/triggers at the 10 ms setting.
    private volatile AppConfig? _cfgSnapshot;

    // Album view state: only a *changed* persisted value may override the local toggle, so the
    // periodic snapshot rebuild can never flip the view back while a save is in flight.
    private bool _configAlbumView;

    // Snapshot ordering: keep the newest snapshot rebuild, even if dispatcher callbacks race.
    private int _snapshotSeq;
    private int _appliedSnapshotSeq;

    public MainViewModel(
        DeviceSyncService syncService,
        IConfigService configService,
        INotificationService notificationService,
        SoundChainEngine chainEngine,
        AutoPowerController autoPowerController,
        IWindowsAudioController audioController,
        IMediaSessionService mediaService,
        ISkinService skinService,
        RadioEngine radioEngine,
        DlnaCastService dlnaCast)
    {
        _syncService = syncService;
        _configService = configService;
        _notificationService = notificationService;
        _chainEngine = chainEngine;
        _autoPowerController = autoPowerController;
        _audioController = audioController;
        _mediaService = mediaService;
        _skinService = skinService;
        _radioEngine = radioEngine;
        _dlnaCast = dlnaCast;
        InitRadio();
        _skinService.SkinsChanged += OnSkinsChanged;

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

        // Media (album view) poller - created before the first state rebuild because SyncAlbumView
        // runs from RebuildViewFromState and starts/stops this timer.
        _mediaTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _mediaTimer.Tick += (_, _) => _ = PollMediaAsync();

        UiScale = _configService.Current.UiScale;

        var startupCfg = _configService.Current;
        _cfgSnapshot = startupCfg;
        _configAlbumView = startupCfg.AlbumView;
        if (_configAlbumView)
        {
            _suppressAlbumViewSave = true;
            try { AlbumView = true; }
            finally { _suppressAlbumViewSave = false; }
        }

        RebuildViewFromState(_syncService.Status, _syncService.CurrentState, _syncService.ActiveBaseUri);
        _vuTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(60)
        };
        _vuTimer.Tick += (_, _) => OnUiTick();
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

    // "Media only" centre section: the PC endpoint stays silent while a GSMTC session plays
    // (Roon exclusive mode, Spotify Connect on another device). The VU cannot move, so it is unlit
    // and the owning app name glows under the skin logo instead of a dead needle.
    [ObservableProperty] private bool _isVuActive = true;
    [ObservableProperty] private bool _showMediaExclusiveLabel;
    [ObservableProperty] private string _mediaExclusiveLabelText = string.Empty;

    /// <summary>~1 s (60 ms UI tick x 16) between the cheap synchronous GSMTC reads.</summary>
    private const int ActivityPollTicks = 16;

    private readonly RackMediaIndicator _mediaIndicator = new();
    private int _activityTick;
    private bool _lastPeaksSilent = true;

    // Album view (rack centre section): the ALBUM lamp swaps the VU meters for the PC media session.
    [ObservableProperty] private bool _albumView;

    // VU <-> album view transition style (MORE drawer → TRANSITION combo).
    public IReadOnlyList<AlbumTransitionOption> AlbumTransitions { get; } =
    [
        new(AlbumTransitionKind.Crossfade, "크로스페이드"),
        new(AlbumTransitionKind.FadeSlideUp, "페이드 + 슬라이드 업"),
        new(AlbumTransitionKind.FadeScale, "페이드 + 스케일"),
        new(AlbumTransitionKind.SlideDown, "슬라이드 다운")
    ];

    [ObservableProperty] private AlbumTransitionOption? _selectedAlbumTransition;
    private bool _suppressAlbumTransitionSave;

    partial void OnSelectedAlbumTransitionChanged(AlbumTransitionOption? value)
    {
        if (value is null || _suppressAlbumTransitionSave)
            return;
        if (_configService.Current.AlbumTransition != value.Kind)
            _configService.Update(c => c.AlbumTransition = value.Kind);
    }

    private void SyncAlbumTransition(AppConfig cfg)
    {
        var opt = AlbumTransitions.FirstOrDefault(o => o.Kind == cfg.AlbumTransition) ?? AlbumTransitions[0];
        if (ReferenceEquals(SelectedAlbumTransition, opt))
            return;
        _suppressAlbumTransitionSave = true;
        try { SelectedAlbumTransition = opt; }
        finally { _suppressAlbumTransitionSave = false; }
    }

    // Transition duration (ms) — MORE drawer numeric spinner.
    [ObservableProperty] private int _albumTransitionMs = 200;
    private bool _suppressTransitionMsSave;

    partial void OnAlbumTransitionMsChanged(int value)
    {
        int c = Math.Clamp(value, 50, 1000);
        if (c != value) { AlbumTransitionMs = c; return; }
        if (_suppressTransitionMsSave || _configService.Current.AlbumTransitionMs == c)
            return;
        _configService.Update(cfg => cfg.AlbumTransitionMs = c);
    }

    private void SyncTransitionMs(AppConfig cfg)
    {
        int v = Math.Clamp(cfg.AlbumTransitionMs, 50, 1000);
        if (AlbumTransitionMs == v)
            return;
        _suppressTransitionMsSave = true;
        try { AlbumTransitionMs = v; }
        finally { _suppressTransitionMsSave = false; }
    }

    [RelayCommand] private void IncrementTransitionMs() => AlbumTransitionMs = Math.Clamp(AlbumTransitionMs + 20, 50, 1000);
    [RelayCommand] private void DecrementTransitionMs() => AlbumTransitionMs = Math.Clamp(AlbumTransitionMs - 20, 50, 1000);
    [ObservableProperty] private string _albumTitleText = string.Empty;
    [ObservableProperty] private string _albumArtistText = string.Empty;
    [ObservableProperty] private string _albumNameText = string.Empty;
    [ObservableProperty] private string _mediaSourceLabel = string.Empty;
    [ObservableProperty] private bool _hasMediaSession;
    [ObservableProperty] private bool _hasAlbumArt;
    [ObservableProperty] private bool _isMediaPlaying;
    [ObservableProperty] private bool _canTogglePlayPause;
    [ObservableProperty] private double _albumDimOpacity = 1.0;
    [ObservableProperty] private bool _canSkipNext;
    [ObservableProperty] private bool _canSkipPrevious;
    [ObservableProperty] private bool _canSeek;
    [ObservableProperty] private string _mediaElapsedText = "00:00";
    [ObservableProperty] private string _mediaDurationText = "--:--";
    [ObservableProperty] private double _mediaProgressPercent;
    [ObservableProperty] private ImageSource? _albumArtSource;

    /// <summary>Tiny (48 px) copy of the album art used as a soft, stretched backdrop - replaces the
    /// GPU/software BlurEffect that could spin the WPF render thread.</summary>
    [ObservableProperty] private ImageSource? _albumArtBackdropSource;

    private MediaPlaybackSnapshot _mediaSnapshot = MediaPlaybackSnapshot.Empty;
    private DateTime _mediaSnapshotUtc = DateTime.UtcNow;

    /// <summary>Smooth, monotonic playhead for the album progress bar (the 1 s poll jitters).</summary>
    private readonly PlaybackProgressInterpolator _progress = new();
    private bool _mediaPollInFlight;
    private bool _suppressAlbumViewSave;
    private string _albumArtSignature = string.Empty;
    private string _radioAlbumLogoPath = string.Empty;
    private bool _isSeeking;

    // Rack skins (folder-per-skin, runtime loaded by ISkinService). The combo lists every skin
    // folder found under Skins\ (bundled) and %APPDATA%\SAS-Selector\Skins\ (user).
    public ObservableCollection<SkinInfo> RackSkins { get; } = [];

    [ObservableProperty] private SkinInfo? _selectedRackSkin;
    [ObservableProperty] private ImageSource? _rackLogoSource;

    // Frame: skins with panel-frame-*/more-frame-* extend the window left/right.
    [ObservableProperty] private bool _hasSkinFrame;
    public bool ShowMoreFrame => HasSkinFrame && IsChainDrawerOpen;
    partial void OnHasSkinFrameChanged(bool value) => OnPropertyChanged(nameof(ShowMoreFrame));
    partial void OnIsChainDrawerOpenChanged(bool value) => OnPropertyChanged(nameof(ShowMoreFrame));

    private bool _suppressSkinSave;

    partial void OnSelectedRackSkinChanged(SkinInfo? value)
    {
        if (value is null)
            return;

        _skinService.Apply(value);
        HasSkinFrame = _skinService.CurrentHasFrame;
        UpdateRackLogoSource();

        if (_suppressSkinSave || string.Equals(_configService.Current.RackSkin, value.Id, StringComparison.OrdinalIgnoreCase))
            return;

        _configService.Update(c => c.RackSkin = value.Id);
    }

    partial void OnIsPoweredOnChanged(bool value) => UpdateRackLogoSource();

    /// <summary>Lit logo while POWER ON, unlit artwork while POWER OFF (pre-boot shows the unlit one).</summary>
    private void UpdateRackLogoSource()
    {
        RackLogoSource = IsPoweredOn ? _skinService.CurrentLogoOn : _skinService.CurrentLogoOff;
    }

    private void SyncRackSkin(AppConfig cfg)
    {
        if (RackSkins.Count != _skinService.Skins.Count || !RackSkins.SequenceEqual(_skinService.Skins))
        {
            RackSkins.Clear();
            foreach (var s in _skinService.Skins)
                RackSkins.Add(s);
        }

        var target = _skinService.Find(SelectedRackSkin?.Id ?? cfg.RackSkin) ?? _skinService.Skins.FirstOrDefault();
        if (target is null)
            return;

        if (!ReferenceEquals(SelectedRackSkin, target))
        {
            _suppressSkinSave = true;
            try { SelectedRackSkin = target; }
            finally { _suppressSkinSave = false; }
        }
        else
        {
            UpdateRackLogoSource();
        }
    }

    private void OnSkinsChanged(object? sender, EventArgs e)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
            RebuildViewFromState(
                _lastStatus,
                _syncService.CurrentState ?? _lastState,
                _configService.Current.BuildBaseUri()));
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

    // ----- Window / rack scale (settings › 일반) -----
    /// <summary>UI 크기 (0.6 - 2.0): scales the whole rack; the window follows (SizeToContent).</summary>
    [ObservableProperty]
    private double _uiScale = 1.0;


    partial void OnUiScaleChanged(double value)
    {
        double clamped = Math.Clamp(value, 0.6, 2.0);
        if (Math.Abs(clamped - value) > 0.0001)
        {
            UiScale = clamped;   // re-enter once with the clamped value
            return;
        }

        if (Math.Abs(_configService.Current.UiScale - clamped) > 0.0001)
            _configService.Update(c => c.UiScale = clamped);
    }

    private void SyncUiScale(AppConfig cfg)
    {
        if (Math.Abs(UiScale - cfg.UiScale) > 0.0001)
            UiScale = cfg.UiScale;
    }

    // ----- Window: always on top (MORE drawer [항상 위] + tray menu) -----
    /// <summary>Keeps the rack above other windows; persisted in <see cref="AppConfig.AlwaysOnTop"/>.</summary>
    [ObservableProperty]
    private bool _alwaysOnTop;

    partial void OnAlwaysOnTopChanged(bool value)
    {
        // The setter also runs when the tray menu changed the config: only write on a real change.
        if (_configService.Current.AlwaysOnTop == value)
            return;

        _configService.Update(c => c.AlwaysOnTop = value);
    }

    private void SyncAlwaysOnTop(AppConfig cfg)
    {
        if (AlwaysOnTop == cfg.AlwaysOnTop)
            return;

        AlwaysOnTop = cfg.AlwaysOnTop;   // setter sees the same value -> no config write
    }

    [RelayCommand]
    private void ToggleAlwaysOnTop() => AlwaysOnTop = !AlwaysOnTop;

    private readonly System.Diagnostics.Stopwatch _vuClock = System.Diagnostics.Stopwatch.StartNew();
    private long _lastVuTickMs;
    private int _appliedVuTickMs = -1;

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
            _lastPeaksSilent = true;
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
        _lastPeaksSilent = silent;
        _vuSilenceTicks = silent ? _vuSilenceTicks + 1 : 0;

        // Media is playing somewhere else (Roon exclusive mode, Spotify Connect on another device):
        // the meter is unlit and the rack shows the app name under the logo. Peaks keep being sampled
        // above so a return to local playback is picked up on the next tick.
        if (!IsVuActive && !RadioPlaying)
        {
            VuLeftAngle = VuMeterScale.MinAngle;
            VuRightAngle = VuMeterScale.MinAngle;
            return;
        }

        if (_vuSilenceTicks >= VuSilenceParkTicks)
        {
            VuLeftAngle = VuMeterScale.MinAngle;
            VuRightAngle = VuMeterScale.MinAngle;
            return;
        }

        // Ballistics come from the VU 미터 settings tab, and the step is time based so the needle
        // behaves the same whatever tick interval the user picked.
        var vuCfg = _cfgSnapshot ?? _configService.Current;
        VuMeterScale.Tuning.AttackMs = vuCfg.VuAttackMs;
        VuMeterScale.Tuning.ReleaseMs = vuCfg.VuReleaseMs;
        VuMeterScale.Tuning.MaxSlewDegPerSec = vuCfg.VuSlewDegPerSec;

        long nowMs = _vuClock.ElapsedMilliseconds;
        double dtMs = _lastVuTickMs == 0 ? 60.0 : nowMs - _lastVuTickMs;
        _lastVuTickMs = nowMs;

        double trimDb = vuCfg.VuSensitivityDb;
        VuLeftAngle = VuMeterScale.StepAngleTimed(VuLeftAngle, VuMeterScale.ToAngle(left, trimDb), dtMs);
        VuRightAngle = VuMeterScale.StepAngleTimed(VuRightAngle, VuMeterScale.ToAngle(right, trimDb), dtMs);
    }

    /// <summary>
    /// Keeps the rack's "media only" presentation in sync with the PC media session. Runs about once a
    /// second from the 60 ms UI tick, before the needle update, so the meter unlights on the same tick
    /// the exclusive/remote session is detected.
    /// </summary>
    private void UpdateMediaActivity()
    {
        MediaSessionActivity activity;
        try
        {
            activity = _mediaService.GetActivity();
        }
        catch
        {
            activity = MediaSessionActivity.Empty;
        }

        var state = _mediaIndicator.Observe(IsPoweredOn, AlbumView, _lastPeaksSilent, activity);

        // Diagnostics: one line per transition explains why the rack lit/unlit the meter
        // ("exclusive=on app=SPOTIFY presence=Present peakSilent=True").
        bool wasExclusive = _lastMediaExclusive;
        if (wasExclusive != _mediaIndicator.IsExclusive)
        {
            DiagnosticsLog.Write(
                "media",
                $"exclusive={_mediaIndicator.IsExclusive} app={activity.SourceLabel} presence={activity.LocalAudio} " +
                $"playing={activity.IsPlaying} peakSilent={_lastPeaksSilent}");
            _lastMediaExclusive = _mediaIndicator.IsExclusive;
        }

        // DLNA casting plays on another device: reuse the "exclusive" presentation (VU unlit + device
        // name under the logo). Auto Power also treats casting as playing (see AutomationHostService).
        if (IsDlnaCasting && IsPoweredOn)
        {
            IsVuActive = false;
            ShowMediaExclusiveLabel = !AlbumView;
            MediaExclusiveLabelText = string.IsNullOrWhiteSpace(DlnaDeviceName)
                ? "DLNA"
                : DlnaDeviceName.ToUpperInvariant();
            return;
        }

        IsVuActive = state.IsVuActive;
        ShowMediaExclusiveLabel = state.ShowSourceLabel;
        MediaExclusiveLabelText = state.Label;
    }

    private bool _lastMediaExclusive;

    /// <summary>UI tick (configurable, 60 ms by default): VU ballistics, or the album view progress bar.</summary>
    private void OnUiTick()
    {
        // The tick interval is a user setting (settings › VU 미터); apply it without restarting the timer.
        var cfg = _cfgSnapshot ?? _configService.Current;
        if (cfg.VuTickMs != _appliedVuTickMs)
        {
            _appliedVuTickMs = cfg.VuTickMs;
            _vuTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(cfg.VuTickMs, 8, 200));
        }

        if (++_activityTick >= ActivityPollTicks)
        {
            _activityTick = 0;
            UpdateMediaActivity();
        }

        if (AlbumView)
        {
            UpdateMediaProgressUi();
            if (IsRadioOpen)
                UpdateVuMeters();
            return;
        }

        UpdateVuMeters();
    }

    partial void OnAlbumViewChanged(bool value)
    {
        if (value)
        {
            _mediaTimer.Start();
            _ = PollMediaAsync();
        }
        else
        {
            _mediaTimer.Stop();
        }

        if (_suppressAlbumViewSave)
            return;

        // Remember the value we are persisting: SyncAlbumView compares against this instead of the
        // view model value, so a rebuild cannot undo the toggle.
        _configAlbumView = value;

        if (_configService.Current.AlbumView == value)
            return;

        _configService.Update(c => c.AlbumView = value);
    }

    private void SyncAlbumView(AppConfig cfg)
    {
        // Only adopt a persisted value that really changed outside this view model (e.g. a manual
        // config edit). Passing snapshot rebuilds must never bounce the view back.
        if (cfg.AlbumView == _configAlbumView)
            return;

        _configAlbumView = cfg.AlbumView;
        if (AlbumView == cfg.AlbumView)
            return;

        _suppressAlbumViewSave = true;
        try
        {
            AlbumView = cfg.AlbumView;
        }
        finally
        {
            _suppressAlbumViewSave = false;
        }
    }

    [RelayCommand]
    private void ToggleAlbumView() => AlbumView = !AlbumView;

    [RelayCommand]
    private async Task ToggleMediaPlayPauseAsync()
    {
        if (RadioPlaying && _radioStarted)
        {
            var web = _webStation;
            StopRadio();
            if (AlbumView)
            {
                // Paused from Album View: keep the radio station on the album face and allow resume.
                _radioPausedInAlbum = true;
                _pausedWebStation = web;
                ApplyMediaSnapshot(_mediaSnapshot);
            }
            return;
        }
        if (_radioPausedInAlbum)
        {
            var web = _pausedWebStation;
            _radioPausedInAlbum = false;
            _pausedWebStation = null;
            if (web is not null)
                await PlayWebStationAsync(web);
            else
                await StartRadioAsync();
            return;
        }
        if (IsRadioOpen && !_mediaSnapshot.HasSession)
        {
            await StartRadioAsync();
            return;
        }
        var snapshot = _mediaSnapshot;
        bool ok = snapshot.IsPlaying
            ? await _mediaService.TryPauseAsync()
            : await _mediaService.TryPlayAsync();

        if (!ok)
            await _mediaService.TryTogglePlayPauseAsync();   // fallback for players that only toggle

        await Task.Delay(150);
        await PollMediaAsync();
    }

    [RelayCommand]
    private async Task NextTrackAsync()
    {
        if (!CanSkipNext)
            return;

        await _mediaService.TrySkipNextAsync();
        await Task.Delay(250);
        await PollMediaAsync();
    }

    [RelayCommand]
    private async Task PreviousTrackAsync()
    {
        if (!CanSkipPrevious)
            return;

        await _mediaService.TrySkipPreviousAsync();
        await Task.Delay(250);
        await PollMediaAsync();
    }

    /// <summary>Live preview while the user drags the seek bar (no seek is sent yet).</summary>
    [RelayCommand]
    private void PreviewSeek(double percent)
    {
        if (!CanSeek || !_mediaSnapshot.HasSession)
            return;

        _isSeeking = true;
        double clamped = Math.Clamp(percent, 0, 100);
        MediaProgressPercent = clamped;
        MediaElapsedText = MediaPlaybackSnapshot.FormatClock(
            _mediaSnapshot.PositionForRatio(clamped / 100.0));
    }

    /// <summary>Commits the seek when the mouse is released on the seek bar.</summary>
    [RelayCommand]
    private async Task CommitSeekAsync(double percent)
    {
        _isSeeking = false;
        if (!CanSeek || !_mediaSnapshot.HasSession)
            return;

        var target = _mediaSnapshot.PositionForRatio(Math.Clamp(percent, 0, 100) / 100.0);
        _progress.SetPosition(target, DateTime.UtcNow);
        await _mediaService.TrySeekAsync(target);
        await Task.Delay(200);
        await PollMediaAsync();
    }

    /// <summary>Polls the GSMTC session (1 s) and refreshes the album view bindings.</summary>
    private async Task PollMediaAsync()
    {
        if (_mediaPollInFlight)
            return;

        _mediaPollInFlight = true;
        try
        {
            var snapshot = await _mediaService.GetCurrentAsync();
            _mediaSnapshot = snapshot;
            _mediaSnapshotUtc = DateTime.UtcNow;
            _progress.Sync(snapshot, _mediaSnapshotUtc);
            ApplyMediaSnapshot(snapshot);
            UpdateMediaProgressUi();
        }
        catch
        {
        }
        finally
        {
            _mediaPollInFlight = false;
        }
    }

    private void ApplyMediaSnapshot(MediaPlaybackSnapshot snapshot)
    {
        // Another app (Spotify etc.) started playing: leave the paused radio album face and show it.
        if (_radioPausedInAlbum && snapshot.HasSession && snapshot.IsPlaying)
        {
            _radioPausedInAlbum = false;
            _pausedWebStation = null;
        }
        if ((RadioPlaying && _radioStarted) || _radioPausedInAlbum)
        {
            // Album View shows the radio while it plays (or while paused from Album View: design doc 13).
            var station = AlbumRadioStation;
            bool onDial = station?.HasFrequency == true;
            bool near = !onDial || RadioNearestFrequency is { } nf && Math.Abs(RadioFrequency - nf) <= 0.1;
            bool locked = !onDial || RadioLocked;
            HasMediaSession = true;
            AlbumTitleText = station?.Name ?? RadioStationText;
            AlbumArtistText = RadioFrequencyText;
            AlbumNameText = "FM RADIO";
            MediaSourceLabel = "RADIO";
            IsMediaPlaying = RadioPlaying;
            CanTogglePlayPause = true;
            CanSkipNext = false;
            CanSkipPrevious = false;
            CanSeek = false;
            MediaDurationText = "--:--";
            var logoPath = near ? RadioLogoStore.Resolve(station) : null;
            if (!string.IsNullOrEmpty(logoPath) && System.IO.File.Exists(logoPath))
            {
                if (!string.Equals(logoPath, _radioAlbumLogoPath, StringComparison.OrdinalIgnoreCase))
                {
                    var bytes = System.IO.File.ReadAllBytes(logoPath);
                    AlbumArtSource = CreateAlbumArtSource(bytes, 320);
                    AlbumArtBackdropSource = CreateAlbumArtSource(bytes, 48);
                    _radioAlbumLogoPath = logoPath;
                }
                HasAlbumArt = true;
                // Dim the logo/backdrop/controls unless the dial is fully locked on the station.
                AlbumDimOpacity = locked ? 1.0 : 0.35;
                _albumArtSignature = "radio:" + (station?.EffectiveId ?? string.Empty);
            }
            else
            {
                HasAlbumArt = false;
                AlbumArtSource = null;
                AlbumArtBackdropSource = null;
                AlbumDimOpacity = 1.0;
                _radioAlbumLogoPath = string.Empty;
                _albumArtSignature = "radio:";
            }
            return;
        }
        _radioAlbumLogoPath = string.Empty;
        AlbumDimOpacity = 1.0;
        HasMediaSession = snapshot.HasSession;
        AlbumTitleText = snapshot.HasSession
            ? (string.IsNullOrWhiteSpace(snapshot.Title) ? "알 수 없는 트랙" : snapshot.Title)
            : string.Empty;
        AlbumArtistText = snapshot.Artist;
        AlbumNameText = snapshot.Album;
        MediaSourceLabel = snapshot.SourceLabel;
        IsMediaPlaying = snapshot.IsPlaying;
        CanTogglePlayPause = snapshot.CanTogglePlayPause || snapshot.CanPlay || snapshot.CanPause;
        CanSkipNext = snapshot.CanSkipNext;
        CanSkipPrevious = snapshot.CanSkipPrevious;
        CanSeek = snapshot.CanSeek;
        MediaDurationText = snapshot.HasSession && snapshot.Duration > TimeSpan.Zero
            ? snapshot.DurationText
            : "--:--";
        HasAlbumArt = snapshot.HasAlbumArt;

        var signature = snapshot.HasAlbumArt
            ? $"{snapshot.Title}|{snapshot.Artist}|{snapshot.Album}|{snapshot.AlbumArt!.Length}"
            : string.Empty;

        if (string.Equals(signature, _albumArtSignature, StringComparison.Ordinal))
        {
            if (!snapshot.HasAlbumArt)
            {
                AlbumArtSource = null;
                AlbumArtBackdropSource = null;
            }
            return;
        }

        _albumArtSignature = signature;
        AlbumArtSource = CreateAlbumArtSource(snapshot.AlbumArt, 320);      // 156 DIP artwork at 2x
        AlbumArtBackdropSource = CreateAlbumArtSource(snapshot.AlbumArt, 48); // stretched soft backdrop
    }

    /// <summary>Moves the progress bar between the 1 s polls (monotonic playhead interpolation).</summary>
    private void UpdateMediaProgressUi()
    {
        // While the user drags the seek bar the preview owns the bar (do not fight it).
        if (_isSeeking)
            return;

        var snapshot = _mediaSnapshot;
        if (!snapshot.HasSession || snapshot.Duration <= TimeSpan.Zero)
        {
            // e.g. Roon in WASAPI exclusive mode: no timeline exposed (00:00/00:00) -> show "--:--".
            _progress.Reset();
            MediaProgressPercent = 0;
            MediaElapsedText = "--:--";
            return;
        }

        long durationMs = (long)snapshot.Duration.TotalMilliseconds;
        long positionMs = _progress.PositionMs();
        if (positionMs > durationMs)
            positionMs = durationMs;

        MediaElapsedText = MediaPlaybackSnapshot.FormatClock(TimeSpan.FromMilliseconds(positionMs));
        double percent = durationMs > 0 ? positionMs * 100.0 / durationMs : 0;
        MediaProgressPercent = double.IsNaN(percent) ? 0 : Math.Clamp(percent, 0, 100);
    }

    /// <summary>Decodes the GSMTC thumbnail to a frozen bitmap at the requested decode width.</summary>
    private static ImageSource? CreateAlbumArtSource(byte[]? bytes, int decodeWidth)
    {
        if (bytes is not { Length: > 0 })
            return null;

        try
        {
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = decodeWidth;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task TogglePowerAsync()
    {
        if (!IsOnline || IsHardwareMenuLocked)
        {
            DiagnosticsLog.Write("click", $"power ignored (online={IsOnline} menuLocked={IsHardwareMenuLocked})");
            return;
        }

        bool wasOn = _lastState?.IsPoweredOn ?? false;
        DiagnosticsLog.Write("click", $"POWER toggle (wasOn={wasOn})");

        if (!await _syncService.TogglePowerAsync())
        {
            ReportCommandFailure("전원 전환", wasOn ? "OFF" : "ON");
            return;
        }

        if (wasOn)
        {
            _autoPowerController.NotifyManualPowerOff(_configService.Current.AutoPower);
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SelectModeAsync(string modeName)
    {
        if (!AreControlsEnabled || !Enum.TryParse<OperatingMode>(modeName, out var mode))
        {
            DiagnosticsLog.Write("click", $"mode '{modeName}' ignored (controls={AreControlsEnabled})");
            return;
        }

        DiagnosticsLog.Write("click", $"mode -> {mode}");

        if (!await _syncService.SetModeAsync(mode))
            ReportCommandFailure("모드 전환", mode.ToString());
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SelectSourceAsync(int index)
    {
        var aliases = _configService.Current.PortAliases;
        if (!AreControlsEnabled ||
            !PortAliasHelper.IsSlotUsed(aliases, PortKind.Source, index) ||
            (_lastState?.IsSourceDisabled ?? true))
        {
            DiagnosticsLog.Write("click",
                $"src {index} ignored (controls={AreControlsEnabled} used={PortAliasHelper.IsSlotUsed(aliases, PortKind.Source, index)} " +
                $"disabled={_lastState?.IsSourceDisabled.ToString() ?? "no-state"} powered={_lastState?.IsPoweredOn.ToString() ?? "?"} " +
                $"menu={_lastState?.IsHardwareMenuLocked.ToString() ?? "?"})");
            return;
        }

        DiagnosticsLog.Write("click", $"src -> {index}");

        if (!await _syncService.SetSourceAsync(index))
        {
            ReportCommandFailure("입력 전환", PortAliasHelper.FormatDisplay(aliases, PortKind.Source, index));
            return;
        }

        NotifyIfUiEnabled("입력 전환", PortAliasHelper.FormatDisplay(aliases, PortKind.Source, index));
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SelectAmpAsync(int index)
    {
        var aliases = _configService.Current.PortAliases;
        if (!AreControlsEnabled ||
            !PortAliasHelper.IsSlotUsed(aliases, PortKind.Amp, index) ||
            (_lastState?.IsAmpSlotDisabled(index) ?? true))
        {
            DiagnosticsLog.Write("click",
                $"amp {index} ignored (controls={AreControlsEnabled} used={PortAliasHelper.IsSlotUsed(aliases, PortKind.Amp, index)} " +
                $"disabled={_lastState?.IsAmpSlotDisabled(index).ToString() ?? "no-state"} powered={_lastState?.IsPoweredOn.ToString() ?? "?"} " +
                $"menu={_lastState?.IsHardwareMenuLocked.ToString() ?? "?"})");
            return;
        }

        DiagnosticsLog.Write("click", $"amp -> {index}");

        if (!await _syncService.SetAmpAsync(index))
        {
            ReportCommandFailure("앰프 전환", PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, index));
            return;
        }

        NotifyIfUiEnabled("앰프 전환", PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, index));
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SelectSpeakerAsync(int index)
    {
        var aliases = _configService.Current.PortAliases;
        if (!AreControlsEnabled ||
            !PortAliasHelper.IsSlotUsed(aliases, PortKind.Speaker, index) ||
            (_lastState?.IsSpeakerSlotDisabled(index) ?? true))
        {
            DiagnosticsLog.Write("click",
                $"spk {index} ignored (controls={AreControlsEnabled} used={PortAliasHelper.IsSlotUsed(aliases, PortKind.Speaker, index)} " +
                $"disabled={_lastState?.IsSpeakerSlotDisabled(index).ToString() ?? "no-state"} powered={_lastState?.IsPoweredOn.ToString() ?? "?"} " +
                $"menu={_lastState?.IsHardwareMenuLocked.ToString() ?? "?"})");
            return;
        }

        DiagnosticsLog.Write("click", $"spk -> {index}");

        if (!await _syncService.SetSpeakerAsync(index))
        {
            ReportCommandFailure("스피커 전환", PortAliasHelper.FormatDisplay(aliases, PortKind.Speaker, index));
            return;
        }

        NotifyIfUiEnabled("스피커 전환", PortAliasHelper.FormatDisplay(aliases, PortKind.Speaker, index));
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SelectDisplayAsync(string displayName)
    {
        if (!IsDisplayEnabled || !Enum.TryParse<DisplayMode>(displayName, out var disp))
        {
            DiagnosticsLog.Write("click", $"disp '{displayName}' ignored (enabled={IsDisplayEnabled})");
            return;
        }

        DiagnosticsLog.Write("click", $"disp -> {disp}");

        if (!await _syncService.SetDisplayAsync(disp))
            ReportCommandFailure("디스플레이 전환", disp.ToString());
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ToggleSubwooferAsync()
    {
        if (!AreControlsEnabled || !(_lastState?.IsV333 ?? false))
        {
            DiagnosticsLog.Write("click", $"sub ignored (controls={AreControlsEnabled} v333={_lastState?.IsV333.ToString() ?? "?"})");
            return;
        }

        bool target = !(_lastState?.IsSubwooferOn ?? false);
        DiagnosticsLog.Write("click", $"sub -> {(target ? "ON" : "OFF")}");

        if (!await _syncService.SetSubwooferOnAsync(target))
        {
            ReportCommandFailure("Subwoofer", target ? "ON" : "OFF");
            return;
        }

        NotifyIfUiEnabled("Subwoofer", target ? "서브우퍼 ON (Speaker C [SUB])" : "서브우퍼 OFF");
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ApplyQuickProfileAsync(Guid profileId)
    {
        DiagnosticsLog.Write("click", $"profile -> {profileId}");
        await _chainEngine.ApplyProfileByIdAsync(profileId, isExplicitUserOrShortcut: true);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SelectTestViewAsync(string viewName)
    {
        if (!AreControlsEnabled || !Enum.TryParse<TestViewMode>(viewName, out var tv))
        {
            DiagnosticsLog.Write("click", $"testview '{viewName}' ignored (controls={AreControlsEnabled})");
            return;
        }

        DiagnosticsLog.Write("click", $"testview -> {tv}");

        if (!await _syncService.SetTestViewAsync(tv))
            ReportCommandFailure("TEST VIEW", tv.ToString());
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SendTuneAsync(string cmd)
    {
        if (!AreControlsEnabled)
        {
            DiagnosticsLog.Write("click", $"tune '{cmd}' ignored (controls=False)");
            return;
        }

        int action = cmd switch
        {
            "Reset" => 0,
            "Auto" => 1,
            "Stop" => 2,
            _ => 0
        };

        DiagnosticsLog.Write("click", $"tune -> {cmd}");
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

    /// <summary>
    /// User-visible failure for a command the device acknowledged but never applied (after the automatic
    /// retry). Silence would look like "the click did nothing".
    /// </summary>
    private void ReportCommandFailure(string title, string detail)
    {
        DiagnosticsLog.Write("click", $"{title} ({detail}) NOT confirmed after retry");
        _notificationService.Show(
            NotificationCategory.UiAction,
            $"{title} 실패",
            "기기가 명령을 적용하지 않았습니다. 다시 시도해 주세요.",
            isError: true);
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
        int seq = Interlocked.Increment(ref _snapshotSeq);
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            // Drop an older snapshot that was queued behind a newer one (out-of-order raise).
            if (seq < _appliedSnapshotSeq)
                return;

            _appliedSnapshotSeq = seq;
            RebuildViewFromState(snapshot.Status, snapshot.State, snapshot.ActiveBaseUri);
        });
    }

    private void OnConfigChanged(object? sender, AppConfig updated)
    {
        _cfgSnapshot = updated;
        Application.Current?.Dispatcher.BeginInvoke(() =>
            RebuildViewFromState(_lastStatus, _syncService.CurrentState ?? _lastState, updated.BuildBaseUri()));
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
        SyncAlbumView(cfg);
        SyncAlbumTransition(cfg);
        SyncTransitionMs(cfg);
        SyncUiScale(cfg);
        SyncAlwaysOnTop(cfg);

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

    /// <summary>Summary chip label; ports marked "미사용" are annotated.</summary>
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
        _mediaTimer.Stop();
        _syncService.SnapshotChanged -= OnSnapshotChanged;
        _configService.ConfigChanged -= OnConfigChanged;
        _chainEngine.ActiveProfileChanged -= OnActiveProfileChanged;
        _audioController.DefaultPlaybackDeviceChanged -= OnAudioDefaultPlaybackChanged;
        _audioController.EndpointsChanged -= OnAudioEndpointsChanged;
    }
}
