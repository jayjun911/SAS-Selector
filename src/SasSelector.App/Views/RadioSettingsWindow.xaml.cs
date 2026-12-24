using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using SasSelector.App.ViewModels;
using SasSelector.Core.Models;
using SasSelector.Core.Services;

namespace SasSelector.App.Views;

/// <summary>One row in the left-hand station list.</summary>
public sealed class RadioStationItemViewModel
{
    public RadioStationItemViewModel(RadioStation station) => Station = station;
    public RadioStation Station { get; }
    public string Caption => $"{Station.Name} [{FreqText}]";
    public string FreqText => Station.HasFrequency ? Station.Frequency.ToString("0.0", CultureInfo.InvariantCulture) : "WEB";
    public ImageSource? LogoSource => LogoLoader.Load(RadioLogoStore.Resolve(Station));
}

/// <summary>One of the 10 fixed favorites slots.</summary>
public sealed partial class FavoriteSlotViewModel : ObservableObject
{
    public required int Slot { get; init; }
    [ObservableProperty] private RadioStation? _station;

    public string Caption => Station is null
        ? "— 비어 있음"
        : $"{Station.Name} [{(Station.HasFrequency ? Station.Frequency.ToString("0.0", CultureInfo.InvariantCulture) : "WEB")}]";
    public ImageSource? LogoSource => Station is null ? null : LogoLoader.Load(RadioLogoStore.Resolve(Station));

    partial void OnStationChanged(RadioStation? value)
    {
        OnPropertyChanged(nameof(Caption));
        OnPropertyChanged(nameof(LogoSource));
    }
}

internal static class LogoLoader
{
    public static ImageSource? Load(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;
        try
        {
            var bmp = new BitmapImage();
            using var fs = File.OpenRead(path);
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = fs;
            bmp.DecodePixelWidth = 64;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}

internal static class RadioDialogTreeHelpers
{
    public static T? FindDataContext<T>(this DependencyObject? source) where T : class
    {
        var current = source;
        while (current is not null)
        {
            if (current is FrameworkElement fe && fe.DataContext is T match)
                return match;
            current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }
}

/// <summary>
/// Radio library editor: left = every station of the selected country (sorted by frequency, internet-only
/// last), right = 10 fixed favorite slots (duplicates allowed, drag &amp; drop reorder / assign, ▲▼ buttons).
/// </summary>
public partial class RadioSettingsWindow : Window
{
    private readonly MainViewModel _vm;
    private RadioStationsFile _file;
    private Dictionary<string, List<string>> _favorites;
    private readonly ObservableCollection<RadioStationItemViewModel> _stationItems = [];
    private readonly ObservableCollection<FavoriteSlotViewModel> _favoriteSlots = [];
    private string _country = RadioStationCatalog.DefaultCountryId;
    private bool _loading;

    private Point _dragStart;
    private RadioStationItemViewModel? _dragStation;
    private int _dragSlotIndex = -1;

    public RadioSettingsWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        _file = vm.LoadRadioLibrary();
        _favorites = vm.GetRadioFavoritesSnapshot();
        foreach (var station in _file.Stations)
        {
            if (string.IsNullOrWhiteSpace(station.Id))
                station.Id = station.EffectiveId;   // stable id even before the first save
        }

        for (int i = 1; i <= 10; i++)
            _favoriteSlots.Add(new FavoriteSlotViewModel { Slot = i });
        StationList.ItemsSource = _stationItems;
        FavList.ItemsSource = _favoriteSlots;

        _loading = true;
        CountryCombo.ItemsSource = _file.Countries;
        var initial = _file.Countries.FirstOrDefault(c =>
                          string.Equals(c.Id, vm.RadioCountryId, StringComparison.OrdinalIgnoreCase))
                      ?? _file.Countries.FirstOrDefault();
        CountryCombo.SelectedItem = initial;
        _loading = false;
        if (initial is not null)
            LoadCountry(initial.Id);

        CountryCombo.SelectionChanged += OnCountryChanged;
        StationList.MouseDoubleClick += (_, _) => EditStation();
        StationList.PreviewMouseLeftButtonDown += StationList_PreviewMouseLeftButtonDown;
        StationList.PreviewMouseMove += StationList_PreviewMouseMove;
        FavList.PreviewMouseLeftButtonDown += FavList_PreviewMouseLeftButtonDown;
        FavList.PreviewMouseMove += FavList_PreviewMouseMove;
        FavList.DragOver += FavList_DragOver;
        FavList.Drop += FavList_Drop;
    }

    private void OnCountryChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading)
            return;
        if (CountryCombo.SelectedItem is RadioCountry country)
            LoadCountry(country.Id);
    }

    private IEnumerable<RadioStation> StationsOf(string country) =>
        _file.Stations.Where(s => string.Equals(s.Region, country, StringComparison.OrdinalIgnoreCase));

    private IEnumerable<RadioStation> SortedStations(string country) =>
        StationsOf(country)
            .OrderBy(s => s.HasFrequency ? 0 : 1)
            .ThenBy(s => s.HasFrequency ? s.Frequency : 0)
            .ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase);

    private void LoadCountry(string country)
    {
        _country = country;
        _stationItems.Clear();
        foreach (var station in SortedStations(country))
            _stationItems.Add(new RadioStationItemViewModel(station));
        LoadFavoriteSlots();
    }

    private List<string> EnsureFavList()
    {
        var list = _favorites.TryGetValue(_country, out var found)
            ? found.ToList()
            : _file.DefaultFavorites.TryGetValue(_country, out var defaults)
                ? defaults.ToList()
                : new List<string>();
        while (list.Count < 10)
            list.Add(string.Empty);
        return list.Take(10).ToList();
    }

    private void SaveFavorites() =>
        _favorites[_country] = _favoriteSlots.Select(s => s.Station?.EffectiveId ?? string.Empty).ToList();

    private void LoadFavoriteSlots()
    {
        var list = EnsureFavList();
        var stations = StationsOf(_country).ToList();
        for (int i = 0; i < 10; i++)
        {
            var id = list[i];
            _favoriteSlots[i].Station = string.IsNullOrWhiteSpace(id)
                ? null
                : stations.FirstOrDefault(s => string.Equals(s.EffectiveId, id, StringComparison.OrdinalIgnoreCase));
        }
    }

    private void ReloadCurrentCountry(RadioStation? select = null)
    {
        SaveFavorites();
        _stationItems.Clear();
        foreach (var station in SortedStations(_country))
            _stationItems.Add(new RadioStationItemViewModel(station));
        LoadFavoriteSlots();
        if (select is not null)
        {
            var item = _stationItems.FirstOrDefault(i => ReferenceEquals(i.Station, select));
            if (item is not null)
            {
                StationList.SelectedItem = item;
                StationList.ScrollIntoView(item);
            }
        }
    }

    private bool HasDuplicateFrequency(RadioStation candidate, RadioStation? existing)
    {
        if (!candidate.HasFrequency)
            return false;
        var freq = Math.Round(candidate.Frequency, 1);
        return _file.Stations.Any(s =>
            !ReferenceEquals(s, candidate) &&
            !ReferenceEquals(s, existing) &&
            string.Equals(s.Region, _country, StringComparison.OrdinalIgnoreCase) &&
            s.HasFrequency && Math.Round(s.Frequency, 1) == freq);
    }

    private void AddStation_Click(object sender, RoutedEventArgs e)
    {
        var draft = new RadioStation { Region = _country, Frequency = 0 };
        var dlg = new RadioStationEditorWindow(draft, _country, StationsOf(_country).Select(s => s.EffectiveId)) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Result is not { } station)
            return;
        if (HasDuplicateFrequency(station, null))
        {
            MessageBox.Show(this, $"같은 국가에 이미 {station.Frequency:0.0} MHz 방송국이 있습니다.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _file.Stations.Add(station);
        SaveFavorites();
        ReloadCurrentCountry(station);
    }

    private void EditStation_Click(object sender, RoutedEventArgs e) => EditStation();

    private void EditStation()
    {
        if (StationList.SelectedItem is not RadioStationItemViewModel item)
            return;
        var original = item.Station;
        if (string.IsNullOrWhiteSpace(original.Id))
            original.Id = original.EffectiveId;
        var dlg = new RadioStationEditorWindow(original, _country) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Result is not { } updated)
            return;
        if (HasDuplicateFrequency(updated, original))
        {
            MessageBox.Show(this, $"같은 국가에 이미 {updated.Frequency:0.0} MHz 방송국이 있습니다.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var index = _file.Stations.IndexOf(original);
        if (index >= 0)
            _file.Stations[index] = updated;

        // Favorites reference ids; remap just in case the id changed.
        if (!string.Equals(original.EffectiveId, updated.EffectiveId, StringComparison.OrdinalIgnoreCase))
        {
            var list = EnsureFavList();
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], original.EffectiveId, StringComparison.OrdinalIgnoreCase))
                    list[i] = updated.EffectiveId;
            }
            _favorites[_country] = list;
        }
        SaveFavorites();
        ReloadCurrentCountry(updated);
    }

    private void DeleteStation_Click(object sender, RoutedEventArgs e)
    {
        if (StationList.SelectedItem is not RadioStationItemViewModel item)
            return;
        var station = item.Station;
        if (MessageBox.Show(this, $"'{station.Name}' 방송국을 삭제할까요?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        _file.Stations.Remove(station);
        var list = EnsureFavList();
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i], station.EffectiveId, StringComparison.OrdinalIgnoreCase))
                list[i] = string.Empty;
        }
        _favorites[_country] = list;
        ReloadCurrentCountry();
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => MoveSlot(-1);
    private void MoveDown_Click(object sender, RoutedEventArgs e) => MoveSlot(1);

    private void MoveSlot(int delta)
    {
        var index = FavList.SelectedIndex;
        var target = index + delta;
        if (index < 0 || target < 0 || target >= 10)
            return;
        var list = _favoriteSlots.Select(s => s.Station?.EffectiveId ?? string.Empty).ToList();
        (list[index], list[target]) = (list[target], list[index]);
        _favorites[_country] = list;
        LoadFavoriteSlots();
        FavList.SelectedIndex = target;
    }

    private void ClearSlot_Click(object sender, RoutedEventArgs e)
    {
        var index = FavList.SelectedIndex;
        if (index < 0)
            return;
        _favoriteSlots[index].Station = null;
        SaveFavorites();
    }

    private void StationList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(null);
        _dragStation = (e.OriginalSource as DependencyObject)?.FindDataContext<RadioStationItemViewModel>();
    }

    private void StationList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragStation is null)
            return;
        if (!ExceededDragThreshold(e.GetPosition(null)))
            return;
        var data = new DataObject("RadioStationId", _dragStation.Station.EffectiveId);
        DragDrop.DoDragDrop(StationList, data, DragDropEffects.Copy | DragDropEffects.Move);
        _dragStation = null;
    }

    private void FavList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(null);
        var slot = (e.OriginalSource as DependencyObject)?.FindDataContext<FavoriteSlotViewModel>();
        _dragSlotIndex = slot is null ? -1 : slot.Slot - 1;
    }

    private void FavList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragSlotIndex < 0)
            return;
        if (!ExceededDragThreshold(e.GetPosition(null)))
            return;
        var data = new DataObject("RadioFavIndex", _dragSlotIndex);
        DragDrop.DoDragDrop(FavList, data, DragDropEffects.Move);
        _dragSlotIndex = -1;
    }

    private bool ExceededDragThreshold(Point position) =>
        Math.Abs(position.X - _dragStart.X) >= SystemParameters.MinimumHorizontalDragDistance ||
        Math.Abs(position.Y - _dragStart.Y) >= SystemParameters.MinimumVerticalDragDistance;

    private void FavList_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent("RadioStationId") || e.Data.GetDataPresent("RadioFavIndex")
            ? DragDropEffects.Move
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void FavList_Drop(object sender, DragEventArgs e)
    {
        _dragStation = null;
        var target = (e.OriginalSource as DependencyObject)?.FindDataContext<FavoriteSlotViewModel>();
        if (target is null)
            return;
        var targetIndex = target.Slot - 1;
        var list = _favoriteSlots.Select(s => s.Station?.EffectiveId ?? string.Empty).ToList();

        if (e.Data.GetData("RadioStationId") is string stationId)
        {
            var station = StationsOf(_country).FirstOrDefault(s =>
                string.Equals(s.EffectiveId, stationId, StringComparison.OrdinalIgnoreCase));
            if (station is null)
                return;
            list[targetIndex] = station.EffectiveId;
        }
        else if (e.Data.GetData("RadioFavIndex") is int sourceIndex &&
                 sourceIndex >= 0 && sourceIndex < 10 && sourceIndex != targetIndex)
        {
            (list[sourceIndex], list[targetIndex]) = (list[targetIndex], list[sourceIndex]);
        }
        else
        {
            return;
        }

        _favorites[_country] = list;
        LoadFavoriteSlots();
        FavList.SelectedIndex = targetIndex;
    }

    private void AddCountry_Click(object sender, RoutedEventArgs e)
    {
        var name = PromptForText("국가 / 지역 추가");
        if (string.IsNullOrWhiteSpace(name))
            return;
        name = name.Trim();
        if (_file.Countries.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(this, "이미 있는 국가입니다.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var id = RadioStationCatalog.CreateCountryId(name, _file.Countries.Select(c => c.Id));
        var country = new RadioCountry { Id = id, Name = name, File = $"stations/{id}.json" };
        _file.Countries.Add(country);
        _favorites[id] = Enumerable.Repeat(string.Empty, 10).ToList();
        _loading = true;
        CountryCombo.ItemsSource = null;
        CountryCombo.ItemsSource = _file.Countries;
        CountryCombo.SelectedItem = country;
        _loading = false;
        LoadCountry(id);
    }

    private string? PromptForText(string title)
    {
        var win = new Window
        {
            Title = title,
            Width = 340,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.NoResize,
            Background = new SolidColorBrush(Color.FromRgb(11, 12, 14)),
            Foreground = Brushes.White,
        };
        var box = new TextBox { Margin = new Thickness(16, 16, 16, 8), Padding = new Thickness(6, 4, 6, 4) };
        var ok = new Button { Content = "확인", Width = 72, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancel = new Button { Content = "취소", Width = 72, IsCancel = true };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(16, 0, 16, 12) };
        row.Children.Add(ok);
        row.Children.Add(cancel);
        var panel = new StackPanel();
        panel.Children.Add(box);
        panel.Children.Add(row);
        win.Content = panel;
        ok.Click += (_, _) => win.DialogResult = true;
        return win.ShowDialog() == true ? box.Text.Trim() : null;
    }

    private void ResetCountry_Click(object sender, RoutedEventArgs e)
    {
        var country = _file.Countries.FirstOrDefault(c =>
            string.Equals(c.Id, _country, StringComparison.OrdinalIgnoreCase));
        if (country is null)
            return;
        bool bundled = new RadioStationCatalog().LoadBundledCountryFile(country.Id) is not null;
        var message = bundled
            ? $"'{country.Name}'을(를) 번들 기본값으로 되돌릴까요?\n편집한 방송국과 프리셋이 초기화되며, 저장하지 않은 변경도 사라집니다."
            : $"'{country.Name}'은(는) 번들에 없는 사용자 추가 국가입니다.\n국가와 방송국이 목록에서 제거됩니다. 계속할까요?";
        if (MessageBox.Show(this, message, Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _vm.ResetRadioCountry(country.Id);
        _file = _vm.LoadRadioLibrary();
        _favorites = _vm.GetRadioFavoritesSnapshot();
        foreach (var station in _file.Stations)
        {
            if (string.IsNullOrWhiteSpace(station.Id))
                station.Id = station.EffectiveId;
        }

        var target = _file.Countries.FirstOrDefault(c =>
                         string.Equals(c.Id, country.Id, StringComparison.OrdinalIgnoreCase))
                     ?? _file.Countries.FirstOrDefault();
        _loading = true;
        CountryCombo.ItemsSource = null;
        CountryCombo.ItemsSource = _file.Countries;
        CountryCombo.SelectedItem = target;
        _loading = false;
        if (target is not null)
        {
            LoadCountry(target.Id);
        }
        else
        {
            _stationItems.Clear();
            foreach (var slot in _favoriteSlots)
                slot.Station = null;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        SaveFavorites();
        foreach (var country in _file.Countries)
        {
            if (!_favorites.ContainsKey(country.Id))
                _favorites[country.Id] = Enumerable.Repeat(string.Empty, 10).ToList();
        }
        _vm.SaveRadioLibrary(_file, _favorites, _country);
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}