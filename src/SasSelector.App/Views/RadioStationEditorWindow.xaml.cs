using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SasSelector.Core.Models;
using SasSelector.Core.Services;

namespace SasSelector.App.Views;

/// <summary>Sub dialog for adding/editing a radio station (logo, name, optional frequency, URL/resolver).</summary>
public partial class RadioStationEditorWindow : Window
{
    private readonly RadioStation _source;
    private readonly string _country;
    private readonly IReadOnlyList<string> _usedIds;
    private string? _pendingLogoPath;   // null = unchanged, empty = remove, path = import on OK

    public RadioStation? Result { get; private set; }

    public RadioStationEditorWindow(RadioStation station, string country, IEnumerable<string>? usedIds = null)
    {
        InitializeComponent();
        _source = station;
        _country = country;
        _usedIds = usedIds?.ToList() ?? [];
        Title = string.IsNullOrWhiteSpace(station.Name) ? "방송국 추가" : "방송국 편집";
        NameBox.Text = station.Name;
        FreqBox.Text = station.HasFrequency ? station.Frequency.ToString("0.0", CultureInfo.InvariantCulture) : string.Empty;
        UrlBox.Text = station.Url;
        ResolverBox.Text = station.Resolver;
        RefreshLogoPreview();
    }

    private void RefreshLogoPreview()
    {
        string? path = _pendingLogoPath == string.Empty ? null : _pendingLogoPath ?? RadioLogoStore.Resolve(_source);
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            LogoPreview.Source = null;
            return;
        }
        try
        {
            var bmp = new BitmapImage();
            using var fs = File.OpenRead(path);
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = fs;
            bmp.DecodePixelWidth = 128;
            bmp.EndInit();
            bmp.Freeze();
            LogoPreview.Source = bmp;
        }
        catch
        {
            LogoPreview.Source = null;
        }
    }

    private void PickLogo_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "이미지|*.png;*.jpg;*.jpeg;*.bmp;*.webp" };
        if (dlg.ShowDialog(this) == true)
        {
            _pendingLogoPath = dlg.FileName;
            RefreshLogoPreview();
        }
    }

    private void ClearLogo_Click(object sender, RoutedEventArgs e)
    {
        _pendingLogoPath = string.Empty;
        RefreshLogoPreview();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            MessageBox.Show(this, "이름을 입력하세요.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        double frequency = 0;
        var freqText = FreqBox.Text.Trim();
        if (freqText.Length > 0)
        {
            var parsed = double.TryParse(freqText, NumberStyles.Float, CultureInfo.InvariantCulture, out frequency) ||
                         double.TryParse(freqText, out frequency);
            if (!parsed || frequency < RadioTuning.MinMHz || frequency > RadioTuning.MaxMHz)
            {
                MessageBox.Show(this, "주파수는 87.5–108.0 MHz 이거나 비워 두세요.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            frequency = Math.Round(frequency, 1);
        }

        var url = UrlBox.Text.Trim();
        var resolver = ResolverBox.Text.Trim();
        bool hasUrl = Uri.TryCreate(url, UriKind.Absolute, out var uri)
                      && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        bool hasResolver = RadioStationCatalog.IsKnownResolver(resolver);
        if (!hasUrl && !hasResolver)
        {
            MessageBox.Show(this, "스트림 URL 또는 Resolver(kbs:.. / mbc:.. / sbs:..) 중 하나를 입력하세요.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var result = new RadioStation
        {
            Id = _source.Id,
            Region = _country,
            Frequency = frequency,
            Name = name,
            Url = hasUrl ? url : string.Empty,
            Resolver = hasUrl ? string.Empty : resolver,
            Logo = _source.Logo,
        };
        if (string.IsNullOrWhiteSpace(result.Id))
        {
            result.Id = result.HasFrequency
                ? result.Frequency.ToString("0.0", CultureInfo.InvariantCulture)
                : RadioStationCatalog.NextInternetId(_usedIds);
        }
        if (_pendingLogoPath == string.Empty)
            result.Logo = string.Empty;
        else if (!string.IsNullOrWhiteSpace(_pendingLogoPath))
            RadioLogoStore.Import(_pendingLogoPath!, result, _country);

        Result = result;
        DialogResult = true;
    }
}