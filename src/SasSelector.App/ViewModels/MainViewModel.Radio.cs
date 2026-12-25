using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SasSelector.App.Services;
using SasSelector.Core.Diagnostics;
using SasSelector.Core.Models;
using SasSelector.Core.Services;

namespace SasSelector.App.ViewModels;

/// <summary>One preset slot on the radio panel.</summary>
public sealed partial class RadioPresetItemViewModel : ObservableObject
{
    public required int Slot { get; init; }
    [ObservableProperty] private string _label = "—";
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private string _tooltipText = string.Empty;
}

/// <summary>One DLNA renderer in the device picker.</summary>
public sealed class DlnaDeviceItemViewModel
{
    public DlnaDeviceItemViewModel(DlnaRenderer renderer) => Renderer = renderer;
    public DlnaRenderer Renderer { get; }
    public string Name => Renderer.DisplayName;
    public string Address => string.IsNullOrWhiteSpace(Renderer.Address) ? Renderer.LocalAddress : Renderer.Address;
    public override string ToString() => Name;
}

/// <summary>
/// FM radio panel state (docs/radio-design.md). Stations are country specific; favorites are 10 fixed
/// slots per country (duplicates allowed). Stations without a frequency are internet-only: they cannot
/// be tuned with the dial/roller, are only reachable through favorites and hide the red FM needle.
/// </summary>
public sealed partial class MainViewModel
{
    private readonly RadioEngine _radioEngine;
    private readonly DlnaCastService _dlnaCast;
    private readonly Stopwatch _radioClock = Stopwatch.StartNew();
    private RadioStationsFile _radioFile = new();
    private IReadOnlyList<RadioStation> _radioStations = [];
    private string _radioCountry = RadioStationCatalog.DefaultCountryId;
    private RadioTuning? _radioTuning;
    private bool _radioStarted;
    private RadioStation? _webStation;   // internet-only station currently playing (no dial position)
    private bool _radioPausedInAlbum;    // paused from the Album face: keep radio info + allow resume
    private RadioStation? _pausedWebStation;

    public ObservableCollection<RadioPresetItemViewModel> RadioPresets { get; } = [];

    [ObservableProperty] private bool _isRadioOpen;
    [ObservableProperty] private double _radioFrequency = 93.1;
    [ObservableProperty] private string _radioStationText = string.Empty;
    [ObservableProperty] private string _radioDisplayText = "FM RADIO";
    [ObservableProperty] private bool _radioLocked;
    [ObservableProperty] private bool _radioPlaying;
    [ObservableProperty] private bool _radioPowerOn;
    [ObservableProperty] private double _radioPowerOpacity = 0.35;
    [ObservableProperty] private bool _radioDialNeedleVisible = true;

    // Country picker (items carry the stable country id + display name)
    [ObservableProperty] private bool _isRadioCountryPopupOpen;
    [ObservableProperty] private string _radioCountryName = RadioStationCatalog.DefaultRegion;
    public ObservableCollection<RadioCountry> RadioCountries { get; } = [];

    /// <summary>Id of the active radio country (e.g. "kr").</summary>
    public string RadioCountryId => _radioCountry;

    // DLNA casting: the station plays on an external UPnP/DLNA MediaRenderer instead of the PC.
    [ObservableProperty] private bool _isDlnaPopupOpen;
    [ObservableProperty] private bool _isDlnaSearching;
    [ObservableProperty] private string _dlnaStatusText = string.Empty;
    [ObservableProperty] private bool _isDlnaCasting;
    [ObservableProperty] private string _dlnaDeviceName = string.Empty;
    public ObservableCollection<DlnaDeviceItemViewModel> DlnaDevices { get; } = [];

    public string RadioFrequencyText => $"{RadioFrequency:0.0} MHz";

    /// <summary>OFF disables every radio control except the OFF switch itself.</summary>
    public bool RadioControlsEnabled => RadioPowerOn;

    /// <summary>TUNING/STEREO lamps light only while powered on and locked.</summary>
    public bool RadioLampLit => RadioLocked && RadioPowerOn;

    partial void OnRadioPowerOnChanged(bool value)
    {
        OnPropertyChanged(nameof(RadioControlsEnabled));
        OnPropertyChanged(nameof(RadioLampLit));
    }

    partial void OnRadioLockedChanged(bool value) =>
        OnPropertyChanged(nameof(RadioLampLit));

    partial void OnRadioFrequencyChanged(double value) =>
        OnPropertyChanged(nameof(RadioFrequencyText));

    private void InitRadio()
    {
        var cfg = _configService.Current;
        _radioFile = new RadioStationCatalog().LoadFile();
        _configService.Update(c =>
        {
            RadioConfigMigration.Apply(c, _radioFile.Countries);
            EnsureRadioPresets(c, _radioFile);
        });
        cfg = _configService.Current;
        RefreshRadioCountries();
        IsRadioOpen = cfg.RadioPanelOpen;
        _radioEngine.Volume = (float)cfg.RadioVolume;
        // Startup is always OFF, even if the panel was left open. The legacy
        // RadioDimLevel config value is intentionally ignored from now on.
        RadioPowerOn = false;
        RadioPowerOpacity = 0.35;
        _radioEngine.StateChanged += (_, _) =>
            Application.Current?.Dispatcher.BeginInvoke(UpdateRadioState);
        _dlnaCast.CastingChanged += (_, _) =>
            Application.Current?.Dispatcher.BeginInvoke(OnDlnaCastingChanged);

        for (int slot = 1; slot <= 10; slot++)
            RadioPresets.Add(new RadioPresetItemViewModel { Slot = slot });

        var countryId = _radioFile.Countries.FirstOrDefault(c =>
                            string.Equals(c.Id, cfg.RadioCountry, StringComparison.OrdinalIgnoreCase))?.Id
                        ?? _radioFile.Countries.FirstOrDefault()?.Id
                        ?? RadioStationCatalog.DefaultCountryId;
        ApplyRadioCountry(countryId, cfg.RadioFrequency);
    }

    /// <summary>First run / new country: seed favorites from the bundled country file defaults.</summary>
    private static void EnsureRadioPresets(AppConfig cfg, RadioStationsFile file)
    {
        foreach (var country in file.Countries)
        {
            if (cfg.RadioPresetsByCountry.ContainsKey(country.Id))
                continue;
            var defaults = file.DefaultFavorites.TryGetValue(country.Id, out var list) ? list : [];
            cfg.SetRadioPresets(country.Id, defaults);
        }
    }

    private void RefreshRadioCountries()
    {
        RadioCountries.Clear();
        foreach (var country in _radioFile.Countries)
            RadioCountries.Add(country);
    }

    /// <summary>Applies a country id: station list, dial tuning, favorites and needle visibility.</summary>
    private void ApplyRadioCountry(string countryId, double keepFrequency)
    {
        var country = _radioFile.Countries.FirstOrDefault(c =>
            string.Equals(c.Id, countryId, StringComparison.OrdinalIgnoreCase));
        _radioCountry = country?.Id ?? countryId;
        RadioCountryName = country?.DisplayName ?? countryId;
        _webStation = null;
        RadioDialNeedleVisible = true;
        _radioStations = _radioFile.Stations
            .Where(s => string.Equals(s.Region, _radioCountry, StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => s.HasFrequency ? 0 : 1)
            .ThenBy(s => s.HasFrequency ? s.Frequency : 0)
            .ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var dialStations = _radioStations.Where(s => s.HasFrequency).OrderBy(s => s.Frequency).ToList();
        var frequency = double.IsNaN(keepFrequency) || keepFrequency <= 0 ? 93.1 : keepFrequency;
        _radioTuning = new RadioTuning(dialStations, frequency);
        RadioFrequency = _radioTuning.Frequency;
        _radioEngine.SetMix(RadioMixCurve.ForDistance(0));
        UpdateRadioTexts();
    }

    [RelayCommand]
    private async Task ToggleRadioPanelAsync()
    {
        if (IsRadioOpen)
        {
            // Hiding the panel always turns the radio OFF. If it was already OFF
            // (e.g. panel left open at startup), this only hides the panel.
            IsRadioOpen = false;
            _configService.Update(c => c.RadioPanelOpen = IsRadioOpen);
            await SetRadioPowerAsync(false, keepAlbumFace: false);
            return;
        }

        IsRadioOpen = true;
        _configService.Update(c => c.RadioPanelOpen = IsRadioOpen);
        await SetRadioPowerAsync(true, keepAlbumFace: false);
    }

    /// <summary>
    /// Single radio power state behind the OFF switch, the RADIO panel button and
    /// Album View Pause/Play. ON lights every radio control and starts playback;
    /// OFF darkens every radio control and stops local playback, prebuffer and DLNA.
    /// keepAlbumFace preserves the paused station on the Album face for resume.
    /// </summary>
    private async Task SetRadioPowerAsync(bool on, bool keepAlbumFace, bool startPlayback = true)
    {
        if (on)
        {
            bool changed = !RadioPowerOn;
            RadioPowerOn = true;
            RadioPowerOpacity = 1.0;
            if (changed)
                PlayRadioSwitchSound();
            if (startPlayback)
            {
                if (_pausedWebStation is { } web)
                    await PlayWebStationAsync(web);
                else
                    await StartRadioAsync();
            }
            UpdateRadioTexts();
            return;
        }

        bool wasOn = RadioPowerOn;
        var pausedWeb = _webStation ?? _pausedWebStation
            ?? (IsDlnaCasting && _dlnaCast.Station is { HasFrequency: false } castWeb ? castWeb : null);
        RadioPowerOn = false;
        RadioPowerOpacity = 0.35;
        if (wasOn)
            PlayRadioSwitchSound();
        if (IsDlnaCasting)
            await _dlnaCast.StopAsync();
        StopRadio();
        _radioEngine.Stop();   // also drops any prebuffer
        if (keepAlbumFace)
        {
            _radioPausedInAlbum = true;
            _pausedWebStation = pausedWeb;
        }
        UpdateRadioTexts();
    }

    private static void PlayRadioSwitchSound()
    {
        try
        {
            var path = System.IO.Path.Combine(AppContext.BaseDirectory, "radio-noise", "dim-up.wav");
            if (System.IO.File.Exists(path))
                new System.Media.SoundPlayer(path).Play();
        }
        catch { }
    }

    [RelayCommand]
    private async Task ToggleRadioPlayAsync()
    {
        if (RadioPowerOn)
            await SetRadioPowerAsync(false, keepAlbumFace: AlbumView);
        else
            await SetRadioPowerAsync(true, keepAlbumFace: false);
    }

    [RelayCommand]
    private async Task RadioPresetAsync(int slot)
    {
        if (!RadioPowerOn)
            return;
        var station = PresetStation(slot);
        if (station is null)
            return;

        if (!station.HasFrequency)
        {
            await PlayWebStationAsync(station);
            return;
        }

        if (_radioTuning is null)
            return;
        _webStation = null;
        RadioDialNeedleVisible = true;
        _radioTuning.SnapTo(station);
        RadioFrequency = _radioTuning.Frequency;
        if (IsDlnaCasting)
        {
            await SwitchDlnaStationAsync(station);
            UpdateRadioTexts();
            return;
        }
        await StartRadioAsync();
    }

    /// <summary>Internet-only station: no dial position, only reachable from favorites.</summary>
    private async Task PlayWebStationAsync(RadioStation station)
    {
        _radioPausedInAlbum = false;
        _pausedWebStation = null;
        if (IsDlnaCasting)
        {
            await SwitchDlnaStationAsync(station);
            return;
        }
        if (!IsPoweredOn && IsOnline)
        {
            try { await _syncService.TogglePowerAsync(); } catch { }
        }
        _radioStarted = true;
        _webStation = station;
        RadioDialNeedleVisible = false;
        _radioEngine.SetMix(RadioMixCurve.ForDistance(0));
        _radioEngine.Start(station);
        UpdateRadioState();
        UpdateRadioTexts();
    }

    /// <summary>
    /// Arrow hold-seek to the previous/next real-frequency station. Returns
    /// false when there is no station in that direction (band edge or
    /// internet-only country). A DLNA cast switches station and keeps casting.
    /// </summary>
    public bool SeekRadio(int direction)
    {
        if (!RadioPowerOn)
            return false;
        var station = RadioSeek.Next(_radioStations, RadioFrequency, direction);
        if (station is null)
            return false;
        _ = PlayStationAsync(station);
        return true;
    }

    private async Task PlayStationAsync(RadioStation station)
    {
        if (!station.HasFrequency)
        {
            await PlayWebStationAsync(station);
            return;
        }
        if (_radioTuning is null)
            return;
        _webStation = null;
        RadioDialNeedleVisible = true;
        _radioTuning.SnapTo(station);
        RadioFrequency = _radioTuning.Frequency;
        if (IsDlnaCasting)
        {
            await SwitchDlnaStationAsync(station);
            UpdateRadioTexts();
            return;
        }
        await StartRadioAsync();
    }

    /// <summary>
    /// Long-press on a preset slot: save the current station there, following
    /// update.txt cases a-d (error / move / overwrite / silent save). The
    /// candidate is the playing internet/DLNA station, else the nearest dial
    /// station within one tuning step.
    /// </summary>
    public void AssignFavoriteFromPanel(int slot, Window owner)
    {
        if (!RadioPowerOn)
            return;
        var station = _webStation
                      ?? (IsDlnaCasting ? _dlnaCast.Station : null)
                      ?? RadioSeek.AssignCandidate(_radioStations, RadioFrequency);
        var presets = _configService.Current.GetRadioPresets(_radioCountry);
        var decision = FavoriteAssign.Decide(presets, slot, station?.EffectiveId);

        switch (decision.Kind)
        {
            case FavoriteAssignKind.NoStation:
                MessageBox.Show(owner, "지정 가능한 방송국이 없습니다.", "프리셋 저장",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            case FavoriteAssignKind.AlreadyInSlot:
                MessageBox.Show(owner, $"'{station!.Name}'은(는) 이미 {slot}번 버튼에 지정되어 있습니다.",
                    "프리셋 저장", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            case FavoriteAssignKind.Move:
                if (MessageBox.Show(owner,
                        $"해당 방송국은 {decision.ExistingSlot}번 버튼에 할당되어 있습니다. 옮길까요?",
                        "프리셋 저장", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;
                break;
            case FavoriteAssignKind.Overwrite:
                if (MessageBox.Show(owner,
                        $"{slot}번 버튼에 '{PresetStation(slot)?.Name ?? decision.OccupantId}'이(가) 있습니다. 덮어쓸까요?",
                        "프리셋 저장", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;
                break;
            case FavoriteAssignKind.MoveAndOverwrite:
                if (MessageBox.Show(owner,
                        $"해당 방송국은 {decision.ExistingSlot}번 버튼에 할당되어 있고, {slot}번 버튼에는 '{PresetStation(slot)?.Name ?? decision.OccupantId}'이(가) 있습니다. {slot}번으로 옮기고 덮어쓸까요?",
                        "프리셋 저장", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;
                break;
            case FavoriteAssignKind.Save:
                break;
        }

        var updated = FavoriteAssign.Apply(presets, slot, station!.EffectiveId, decision);
        _configService.Update(c => c.SetRadioPresets(_radioCountry, updated));
        RefreshRadioPresets();
    }

    [RelayCommand]
    private void RadioTuneStep(string deltaMHz) =>
        TuneRadioTo(RadioFrequency + double.Parse(deltaMHz,
            System.Globalization.CultureInfo.InvariantCulture));

    [RelayCommand]
    private async Task ToggleRadioPowerAsync() =>
        await SetRadioPowerAsync(!RadioPowerOn, keepAlbumFace: AlbumView);

    /// <summary>Global shortcut entry point (HotKeyManager event, any thread).</summary>
    public void HandleRadioShortcut(ShortcutAction action)
    {
        Application.Current?.Dispatcher.BeginInvoke(async () =>
        {
            switch (action)
            {
                case ShortcutAction.RadioPanelToggle:
                    await ToggleRadioPanelAsync();
                    break;
                case ShortcutAction.RadioPlayToggle:
                    if (RadioPowerOn)
                        await ToggleRadioPlayAsync();
                    break;
                case >= ShortcutAction.RadioPreset1 and <= ShortcutAction.RadioPreset6:
                    if (RadioPowerOn)
                        await RadioPresetAsync(action - ShortcutAction.RadioPreset1 + 1);
                    break;
            }
        });
    }

    /// <summary>Dial drag/wheel entry point from the view (frequency in MHz).</summary>
    public void TuneRadioTo(double frequencyMHz)
    {
        if (_radioTuning is null || !RadioPowerOn)
            return;
        _radioPausedInAlbum = false;
        _pausedWebStation = null;
        _webStation = null;
        RadioDialNeedleVisible = true;
        _radioTuning.TuneTo(frequencyMHz, _radioClock.ElapsedMilliseconds);
        RadioFrequency = _radioTuning.Frequency;
        _radioEngine.SetMix(_radioTuning.Mix);
        UpdateRadioTexts();

        if (IsDlnaCasting)
        {
            // Local engine stays stopped while casting; only a lock on another station re-pushes.
            if (_radioTuning.Locked && _radioTuning.Nearest is { } lockedStation &&
                !string.Equals(_dlnaCast.Station?.EffectiveId, lockedStation.EffectiveId, StringComparison.OrdinalIgnoreCase))
            {
                _ = SwitchDlnaStationAsync(lockedStation);
            }
            return;
        }

        // Follow the dwell-filtered candidate; prebuffer when stopped so the
        // station is already decoded when the needle lands / play is pressed.
        if (_radioTuning.StreamCandidate is { } candidate
            && !ReferenceEquals(candidate, _radioEngine.Station))
        {
            if (_radioStarted)
                _radioEngine.Start(candidate);
            else if (RadioPowerOn && IsRadioOpen)
                _radioEngine.Prebuffer(candidate);
        }
    }

    private async Task StartRadioAsync()
    {
        if (_radioTuning?.StreamCandidate is not { } station)
            return;

        _radioPausedInAlbum = false;
        _pausedWebStation = null;
        if (_webStation is not null)
        {
            _webStation = null;
            RadioDialNeedleVisible = true;
        }
        if (_dlnaCast.IsCasting)
            await _dlnaCast.StopAsync();

        // No sound with the S.A.S off: power it on first (design decision).
        if (!IsPoweredOn && IsOnline)
        {
            DiagnosticsLog.Write("radio", "powering S.A.S on for radio");
            await _syncService.TogglePowerAsync();
        }

        _radioStarted = true;
        _radioEngine.SetMix(_radioTuning.Mix);
        _radioEngine.Start(station);
        _configService.Update(c => c.RadioFrequency = RadioFrequency);
        UpdateRadioState();
    }

    private void StopRadio()
    {
        _radioPausedInAlbum = false;
        _pausedWebStation = null;
        _radioStarted = false;
        _radioEngine.Stop();
        if (_webStation is not null)
        {
            _webStation = null;
            RadioDialNeedleVisible = true;
        }
        UpdateRadioState();
    }

    private RadioStation? PresetStation(int slot)
    {
        var presets = _configService.Current.GetRadioPresets(_radioCountry);
        if (slot < 1 || slot > presets.Count)
            return null;
        var id = presets[slot - 1];
        if (string.IsNullOrWhiteSpace(id))
            return null;
        return _radioStations.FirstOrDefault(s => string.Equals(s.EffectiveId, id, StringComparison.OrdinalIgnoreCase));
    }

    private void RefreshRadioPresets()
    {
        // The preset LED follows the dial lock immediately: tuning away from a
        // favorite extinguishes it at once, tuning onto one lights it, without
        // waiting for the dwell-filtered stream switch.
        var activeStation = IsDlnaCasting
            ? _dlnaCast.Station
            : _webStation ?? (_radioTuning is { Locked: true } ? _radioTuning.Nearest : null);
        foreach (var item in RadioPresets)
        {
            var station = PresetStation(item.Slot);
            item.Label = station is null ? "—" : station.HasFrequency ? station.Frequency.ToString("0.0") : "WEB";
            item.TooltipText = station is null
                ? "빈 프리셋 (길게 눌러 현재 방송국 저장)"
                : station.HasFrequency
                    ? $"{station.Name} · {station.Frequency:0.0} MHz"
                    : $"{station.Name} · 인터넷";
            item.IsActive = station is not null && activeStation is not null &&
                            string.Equals(station.EffectiveId, activeStation.EffectiveId, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void UpdateRadioState()
    {
        RadioPlaying = _radioEngine.IsPlaying;
        UpdateRadioTexts();
        RefreshRadioPresets();
    }

    public double? RadioNearestFrequency { get; private set; }

    /// <summary>Station currently playing/selected (web, cast or dial lock) - used for the album logo.</summary>
    private RadioStation? CurrentRadioStation =>
        (IsDlnaCasting ? _dlnaCast.Station : null)
        ?? _webStation
        ?? _radioEngine.Station
        ?? (_radioTuning?.Nearest is { } nearest && Math.Abs(RadioFrequency - nearest.Frequency) <= 0.2 ? nearest : null);

    /// <summary>Station shown on the Album face: playing station, paused station, or the dial's nearest station.</summary>
    private RadioStation? AlbumRadioStation =>
        _webStation
        ?? _pausedWebStation
        ?? _radioEngine.Station
        ?? (_radioTuning?.Nearest is { } nearest && Math.Abs(RadioFrequency - nearest.Frequency) <= 0.2 ? nearest : null);

    private void UpdateRadioTexts()
    {
        var nearest = _radioTuning?.Nearest;
        var castStation = IsDlnaCasting ? _dlnaCast.Station : null;
        var webStation = _webStation;

        RadioLocked = castStation is null && webStation is null && (_radioTuning?.Locked ?? false);
        RadioDialNeedleVisible = castStation is null && webStation is null;
        RadioNearestFrequency = nearest?.Frequency;
        RadioStationText = castStation?.Name
            ?? webStation?.Name
            ?? (nearest is not null && Math.Abs(RadioFrequency - nearest.Frequency) <= 0.2 ? nearest.Name : string.Empty);

        if (castStation is not null)
        {
            RadioDisplayText = $"{castStation.Name} · DLNA";
        }
        else if (webStation is not null)
        {
            RadioDisplayText = _radioEngine.State switch
            {
                RadioEngineState.Error => $"오류: {_radioEngine.ErrorMessage}",
                RadioEngineState.Buffering => $"{webStation.Name} · 버퍼링...",
                RadioEngineState.Reconnecting => $"{webStation.Name} · 재연결 중...",
                RadioEngineState.DeviceWait => $"{webStation.Name} · 출력 장치 대기 중...",
                _ => webStation.Name,
            };
        }
        else
        {
            RadioDisplayText = _radioEngine.State switch
            {
                RadioEngineState.Error => $"오류: {_radioEngine.ErrorMessage}",
                RadioEngineState.Buffering when nearest is not null && Math.Abs(RadioFrequency - nearest.Frequency) <= 0.2 => $"{nearest.Name} · {RadioFrequency:0.0} MHz · 버퍼링...",
                RadioEngineState.Playing when nearest is not null && !RadioLocked && Math.Abs(RadioFrequency - nearest.Frequency) <= 0.2 => $"{nearest.Name} · {RadioFrequency:0.0} MHz · 버퍼링",
                RadioEngineState.Reconnecting => $"{nearest?.Name} · {RadioFrequency:0.0} MHz · 재연결 중...",
                RadioEngineState.DeviceWait => $"{RadioFrequency:0.0} MHz · 출력 장치 대기 중...",
                RadioEngineState.Playing when RadioLocked => $"{nearest?.Name} · {nearest?.Frequency:0.0} MHz",
                RadioEngineState.Playing => $"{RadioFrequency:0.0} MHz",
                _ => nearest is not null && Math.Abs(RadioFrequency - nearest.Frequency) <= 0.2 ? $"{nearest.Name} · {nearest.Frequency:0.0} MHz" : $"{RadioFrequency:0.0} MHz",
            };
        }
        RefreshRadioPresets();
        if (AlbumView)
            ApplyMediaSnapshot(_mediaSnapshot);
    }

    // ----- Country picker -----

    [RelayCommand]
    private void OpenRadioCountryList() => IsRadioCountryPopupOpen = true;

    [RelayCommand]
    private async Task SelectRadioCountryAsync(RadioCountry? country)
    {
        IsRadioCountryPopupOpen = false;
        if (country is null || string.IsNullOrWhiteSpace(country.Id) ||
            string.Equals(country.Id, _radioCountry, StringComparison.OrdinalIgnoreCase))
            return;
        bool wasOn = RadioPowerOn;
        if (_dlnaCast.IsCasting)
            await _dlnaCast.StopAsync();
        if (RadioPlaying || _radioStarted)
            StopRadio();
        _radioPausedInAlbum = false;
        _pausedWebStation = null;
        _configService.Update(c => c.RadioCountry = country.Id);
        ApplyRadioCountry(country.Id, RadioFrequency);
        if (wasOn)
            await StartRadioAsync();
    }

    // ----- Radio library (settings window) -----

    public RadioStationsFile LoadRadioLibrary() => new RadioStationCatalog().LoadFile();

    public Dictionary<string, List<string>> GetRadioFavoritesSnapshot()
    {
        var snapshot = _configService.Current.RadioPresetsByCountry.ToDictionary(
            kv => kv.Key, kv => kv.Value.ToList(), StringComparer.OrdinalIgnoreCase);
        // Countries that were never opened yet still need their bundled defaults visible in the editor.
        foreach (var country in _radioFile.Countries)
        {
            if (!snapshot.ContainsKey(country.Id) && _radioFile.DefaultFavorites.TryGetValue(country.Id, out var defaults))
                snapshot[country.Id] = defaults.ToList();
        }
        return snapshot;
    }

    /// <summary>Persists the edited library/favorites and makes the edited country the active one.</summary>
    public void SaveRadioLibrary(RadioStationsFile file, Dictionary<string, List<string>> favorites, string activeCountry)
    {
        bool wasOn = RadioPowerOn;
        if (RadioPlaying || _radioStarted)
            StopRadio();
        if (_dlnaCast.IsCasting)
        {
            try { _dlnaCast.StopAsync().GetAwaiter().GetResult(); } catch { }
        }
        new RadioStationCatalog().SaveFile(file);
        _configService.Update(c =>
        {
            foreach (var pair in favorites)
                c.SetRadioPresets(pair.Key, pair.Value);
            c.RadioCountry = activeCountry;
        });
        _radioFile = new RadioStationCatalog().LoadFile();
        RefreshRadioCountries();
        _radioPausedInAlbum = false;
        _pausedWebStation = null;
        ApplyRadioCountry(activeCountry, RadioFrequency);
        if (wasOn)
            _ = StartRadioAsync();
    }

    /// <summary>Settings Reset button: drops the country's user overlay and restores bundled stations/favorites.</summary>
    public void ResetRadioCountry(string countryId)
    {
        bool wasOn = RadioPowerOn;
        if (RadioPlaying || _radioStarted)
            StopRadio();
        if (_dlnaCast.IsCasting)
        {
            try { _dlnaCast.StopAsync().GetAwaiter().GetResult(); } catch { }
        }
        new RadioStationCatalog().ResetCountry(countryId);
        _radioFile = new RadioStationCatalog().LoadFile();
        var defaults = _radioFile.DefaultFavorites.TryGetValue(countryId, out var list) ? list : [];
        _configService.Update(c =>
        {
            c.SetRadioPresets(countryId, defaults);
            if (!_radioFile.Countries.Any(x => string.Equals(x.Id, countryId, StringComparison.OrdinalIgnoreCase)))
                c.RadioCountry = _radioFile.Countries.FirstOrDefault()?.Id ?? RadioStationCatalog.DefaultCountryId;
            else
                c.RadioCountry = countryId;
        });
        RefreshRadioCountries();
        _radioPausedInAlbum = false;
        _pausedWebStation = null;
        var targetId = _radioFile.Countries.FirstOrDefault(c =>
                          string.Equals(c.Id, _radioCountry, StringComparison.OrdinalIgnoreCase))?.Id
                      ?? _radioFile.Countries.FirstOrDefault()?.Id
                      ?? RadioStationCatalog.DefaultCountryId;
        ApplyRadioCountry(targetId, RadioFrequency);
        if (wasOn)
            _ = StartRadioAsync();
    }

    // ----- DLNA casting -----

    [RelayCommand]
    private async Task OpenDlnaListAsync()
    {
        IsDlnaPopupOpen = true;
        await RefreshDlnaDevicesAsync();
    }

    [RelayCommand]
    private async Task RefreshDlnaDevicesAsync()
    {
        if (IsDlnaSearching)
            return;
        IsDlnaSearching = true;
        DlnaStatusText = "검색 중...";
        DlnaDevices.Clear();
        try
        {
            var found = await _dlnaCast.DiscoverAsync();
            foreach (var renderer in found)
                DlnaDevices.Add(new DlnaDeviceItemViewModel(renderer));
            DlnaStatusText = DlnaDevices.Count == 0 ? "DLNA 기기를 찾지 못했습니다." : string.Empty;
        }
        catch (Exception ex)
        {
            DiagnosticsLog.Write("dlna", $"discovery failed: {ex.Message}");
            DlnaStatusText = "검색 실패";
        }
        finally
        {
            IsDlnaSearching = false;
        }
    }

    [RelayCommand]
    private async Task CastToDlnaAsync(DlnaDeviceItemViewModel? item)
    {
        if (item is null)
            return;
        var station = _webStation ?? (_radioTuning?.Locked == true ? _radioTuning.Nearest : null);
        if (station is null)
        {
            NotifyIfUiEnabled("DLNA 출력", "방송국에 락온했거나 인터넷 방송국을 선택한 상태에서만 DLNA로 보낼 수 있습니다.");
            return;
        }

        if (!RadioPowerOn)
            await SetRadioPowerAsync(true, keepAlbumFace: AlbumView, startPlayback: false);

        // Local playback stops; the renderer plays the station itself (no noise/detune; VU parks).
        if (RadioPlaying || _radioStarted)
            StopRadio();
        if (!IsPoweredOn && IsOnline)
        {
            try { await _syncService.TogglePowerAsync(); } catch { }
        }

        bool ok = await _dlnaCast.StartAsync(item.Renderer, station);
        IsDlnaPopupOpen = false;
        if (!ok)
        {
            NotifyIfUiEnabled("DLNA 출력", $"{item.Name} 연결/재생에 실패했습니다.");
            OnDlnaCastingChanged();
            return;
        }
        OnDlnaCastingChanged();
        UpdateRadioTexts();
        NotifyIfUiEnabled("DLNA 출력", $"{item.Name} · {station.Name}");
    }

    [RelayCommand]
    private async Task StopDlnaCastAsync()
    {
        var station = _dlnaCast.Station;
        await _dlnaCast.StopAsync();
        OnDlnaCastingChanged();
        // Power is still ON: fall back to local playback instead of silence.
        if (RadioPowerOn)
        {
            if (station is { HasFrequency: false })
                await PlayWebStationAsync(station);
            else
                await StartRadioAsync();
        }
    }

    private async Task SwitchDlnaStationAsync(RadioStation station)
    {
        bool ok = await _dlnaCast.SwitchStationAsync(station);
        if (ok)
        {
            DiagnosticsLog.Write("dlna", $"station switched to {station.Name}");
            OnDlnaCastingChanged();
        }
    }

    private void OnDlnaCastingChanged()
    {
        IsDlnaCasting = _dlnaCast.IsCasting;
        DlnaDeviceName = _dlnaCast.DeviceName;
        if (IsDlnaCasting)
        {
            VuLeftAngle = VuMeterScale.MinAngle;
            VuRightAngle = VuMeterScale.MinAngle;
        }
        UpdateMediaActivity();
        UpdateRadioTexts();
    }
}