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
}

/// <summary>
/// FM radio panel state (docs/radio-design.md). The dial drives RadioTuning;
/// the engine follows the dwell-filtered stream candidate and the mix curve.
/// Starting playback powers the S.A.S on first (no sound otherwise).
/// </summary>
public sealed partial class MainViewModel
{
    private readonly RadioEngine _radioEngine;
    private readonly Stopwatch _radioClock = Stopwatch.StartNew();
    private IReadOnlyList<RadioStation> _radioStations = [];
    private RadioTuning? _radioTuning;
    private bool _radioStarted;

    public ObservableCollection<RadioPresetItemViewModel> RadioPresets { get; } = [];

    public IReadOnlyList<RadioStation> RadioStationsForSettings() => _radioStations;
    public int RadioPresetSlotFor(RadioStation s)
    {
        var presets=_configService.Current.RadioPresets;
        for(int i=0;i<presets.Count && i<10;i++) if(presets[i]==s.EffectiveId) return i+1;
        return 0;
    }
    public void SaveRadioSettings(List<(RadioStation Station,string Name,string Url,int Preset)> rows)
    {
        var stations=rows.Select(r=>{
            var s=r.Station; s.Name=r.Name;
            if(r.Url.StartsWith("http")) { s.Url=r.Url; s.Resolver=""; } else { s.Resolver=r.Url; s.Url=""; }
            return s;
        }).ToList();
        new RadioStationCatalog().Save(stations);
        _radioStations=stations;
        _configService.Update(c=>{
            c.RadioPresets=Enumerable.Repeat("",10).ToList();
            foreach(var r in rows) if(r.Preset>=1 && r.Preset<=10) c.RadioPresets[r.Preset-1]=r.Station.EffectiveId;
        });
        RefreshRadioPresets(); UpdateRadioTexts();
    }

    [ObservableProperty] private bool _isRadioOpen;
    [ObservableProperty] private double _radioFrequency = 93.1;
    [ObservableProperty] private string _radioStationText = string.Empty;
    [ObservableProperty] private string _radioDisplayText = "FM RADIO";
    [ObservableProperty] private bool _radioLocked;
    [ObservableProperty] private bool _radioPlaying;
    [ObservableProperty] private double _radioDimOpacity = 1.0;

    public string RadioFrequencyText => $"{RadioFrequency:0.0} MHz";

    partial void OnRadioFrequencyChanged(double value) =>
        OnPropertyChanged(nameof(RadioFrequencyText));

    private void InitRadio()
    {
        var cfg = _configService.Current;
        _radioStations = new RadioStationCatalog().Load();
        _radioTuning = new RadioTuning(_radioStations, cfg.RadioFrequency);
        RadioFrequency = _radioTuning.Frequency;
        IsRadioOpen = cfg.RadioPanelOpen;
        _radioEngine.Volume = (float)cfg.RadioVolume;
        RadioDimOpacity = DimOpacity(cfg.RadioDimLevel);
        RadioDimmed = cfg.RadioDimLevel > 0;
        _radioEngine.StateChanged += (_, _) =>
            Application.Current?.Dispatcher.BeginInvoke(UpdateRadioState);

        for (int slot = 1; slot <= 10; slot++)
            RadioPresets.Add(new RadioPresetItemViewModel { Slot = slot });
        RefreshRadioPresets();
        UpdateRadioTexts();

        // Radio panel left open: resume playback at the saved frequency.
        if (IsRadioOpen)
            _ = StartRadioAsync();
    }

    private static double DimOpacity(int level) => level > 0 ? 0.35 : 1.0;

    [ObservableProperty] private bool _radioDimmed;

    [RelayCommand]
    private void ToggleRadioPanel()
    {
        IsRadioOpen = !IsRadioOpen;
        _configService.Update(c => c.RadioPanelOpen = IsRadioOpen);
        if (IsRadioOpen && !_radioStarted && _radioTuning?.StreamCandidate is { } candidate)
            _radioEngine.Prebuffer(candidate);
    }

    [RelayCommand]
    private async Task ToggleRadioPlayAsync()
    {
        if (RadioPlaying)
        {
            StopRadio();
            return;
        }
        await StartRadioAsync();
    }

    [RelayCommand]
    private async Task RadioPresetAsync(int slot)
    {
        var station = PresetStation(slot);
        if (station is null || _radioTuning is null)
            return;
        _radioTuning.SnapTo(station);
        RadioFrequency = _radioTuning.Frequency;
        await StartRadioAsync();
    }

    /// <summary>Right-click a preset to store the current station (design decision).</summary>
    [RelayCommand]
    private void SaveRadioPreset(int slot)
    {
        var station = _radioTuning?.Nearest;
        if (station is null || slot < 1 || slot > 6)
            return;
        _configService.Update(c =>
        {
            while (c.RadioPresets.Count < 6) c.RadioPresets.Add(string.Empty);
            c.RadioPresets[slot - 1] = station.EffectiveId;
        });
        RefreshRadioPresets();
        NotifyIfUiEnabled("라디오 프리셋 저장", $"{slot}번 · {station.Frequency:0.0} {station.Name}");
    }

    [RelayCommand]
    private void RadioTuneStep(string deltaMHz) =>
        TuneRadioTo(RadioFrequency + double.Parse(deltaMHz,
            System.Globalization.CultureInfo.InvariantCulture));

    [RelayCommand]
    private void CycleRadioDim()
    {
        int level = _configService.Current.RadioDimLevel > 0 ? 0 : 1;
        _configService.Update(c => c.RadioDimLevel = level);
        RadioDimOpacity = DimOpacity(level);
        RadioDimmed = level > 0;
    }

    /// <summary>Global shortcut entry point (HotKeyManager event, any thread).</summary>
    public void HandleRadioShortcut(ShortcutAction action)
    {
        Application.Current?.Dispatcher.BeginInvoke(async () =>
        {
            switch (action)
            {
                case ShortcutAction.RadioPanelToggle:
                    ToggleRadioPanel();
                    break;
                case ShortcutAction.RadioPlayToggle:
                    await ToggleRadioPlayAsync();
                    break;
                case >= ShortcutAction.RadioPreset1 and <= ShortcutAction.RadioPreset6:
                    await RadioPresetAsync(action - ShortcutAction.RadioPreset1 + 1);
                    break;
            }
        });
    }

    /// <summary>Dial drag/wheel entry point from the view (frequency in MHz).</summary>
    public void TuneRadioTo(double frequencyMHz)
    {
        if (_radioTuning is null)
            return;
        _radioTuning.TuneTo(frequencyMHz, _radioClock.ElapsedMilliseconds);
        RadioFrequency = _radioTuning.Frequency;
        _radioEngine.SetMix(_radioTuning.Mix);
        UpdateRadioTexts();

        // Follow the dwell-filtered candidate; prebuffer when stopped so the
        // station is already decoded when the needle lands / play is pressed.
        if (_radioTuning.StreamCandidate is { } candidate
            && !ReferenceEquals(candidate, _radioEngine.Station))
        {
            if (_radioStarted)
                _radioEngine.Start(candidate);
            else if (IsRadioOpen)
                _radioEngine.Prebuffer(candidate);
        }
    }

    private async Task StartRadioAsync()
    {
        if (_radioTuning?.StreamCandidate is not { } station)
            return;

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
        _radioStarted = false;
        _radioEngine.Stop();
        UpdateRadioState();
    }

    private RadioStation? PresetStation(int slot)
    {
        var presets = _configService.Current.RadioPresets;
        if (slot < 1 || slot > presets.Count)
            return null;
        string id = presets[slot - 1];
        return _radioStations.FirstOrDefault(s => s.EffectiveId == id);
    }

    private void RefreshRadioPresets()
    {
        foreach (var item in RadioPresets)
        {
            var station = PresetStation(item.Slot);
            item.Label = station is null ? "—" : station.Frequency.ToString("0.0");
            item.IsActive = station is not null && RadioPlaying
                            && ReferenceEquals(station, _radioEngine.Station);
        }
    }

    private void UpdateRadioState()
    {
        RadioPlaying = _radioEngine.IsPlaying;
        UpdateRadioTexts();
        RefreshRadioPresets();
    }

    public double? RadioNearestFrequency { get; private set; }

    private void UpdateRadioTexts()
    {
        var nearest = _radioTuning?.Nearest;
        RadioLocked = _radioTuning?.Locked ?? false;
        RadioNearestFrequency = nearest?.Frequency;
        RadioStationText = nearest is not null && Math.Abs(RadioFrequency - nearest.Frequency) <= 0.2 ? nearest.Name : string.Empty;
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
        RefreshRadioPresets();
    }
}
