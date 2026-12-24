using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using SasSelector.App.ViewModels;
using SasSelector.Core.Models;

namespace SasSelector.App.Views;

public sealed class RadioSettingsWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly List<(RadioStation Station, TextBox Name, TextBox Url, ComboBox Preset)> _rows = [];

    public RadioSettingsWindow(MainViewModel vm)
    {
        _vm = vm;
        Title = "라디오 설정";
        Width = 760; Height = 620;
        Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(10,14,18));
        Foreground = System.Windows.Media.Brushes.White;
        Resources[typeof(TextBox)] = new Style(typeof(TextBox)) { Setters = {
            new Setter(Control.BackgroundProperty, new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(18,24,32))),
            new Setter(Control.ForegroundProperty, System.Windows.Media.Brushes.White),
            new Setter(Control.BorderBrushProperty, new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(45,60,75))),
            new Setter(Control.PaddingProperty, new Thickness(6,4,6,4)), new Setter(TextBox.VerticalContentAlignmentProperty, VerticalAlignment.Center),
        }};
        Resources[typeof(ComboBox)] = new Style(typeof(ComboBox)) { Setters = {
            new Setter(Control.BackgroundProperty, new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(18,24,32))),
            new Setter(Control.ForegroundProperty, System.Windows.Media.Brushes.Black),
            new Setter(Control.PaddingProperty, new Thickness(4)),
        }};
        var panel = new StackPanel { Margin = new Thickness(16) };
        var country = new ComboBox { Width=220, HorizontalAlignment=HorizontalAlignment.Left, Margin=new Thickness(0,0,0,12), FontSize=16 };
        country.Items.Add("대한민국"); country.Items.Add("United States"); country.SelectedIndex=0;
        panel.Children.Add(country);
        var list = new StackPanel();
        foreach (var s in vm.RadioStationsForSettings())
        {
            var grid = new Grid { Margin = new Thickness(0,3,0,3) };
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(44)});
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(64)});
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(160)});
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(70)});
            var logoPath = Path.Combine(AppContext.BaseDirectory, "radio-logos", $"{s.Frequency:0.0}.png");
            var img = new Image { Width=40, Height=40, Cursor=System.Windows.Input.Cursors.Hand, ToolTip="로고 교체" };
            if (File.Exists(logoPath)) img.Source=new BitmapImage(new Uri(logoPath));
            img.MouseLeftButtonUp += (_,_) => {
                var dlg=new Microsoft.Win32.OpenFileDialog{Filter="이미지|*.png;*.jpg;*.jpeg"};
                if(dlg.ShowDialog()==true){ Directory.CreateDirectory(Path.GetDirectoryName(logoPath)!); File.Copy(dlg.FileName,logoPath,true); img.Source=new BitmapImage(new Uri(logoPath)); }
            };
            Grid.SetColumn(img,0); grid.Children.Add(img);
            var freq = new TextBlock{Text=$"{s.Frequency:0.0}", VerticalAlignment=VerticalAlignment.Center};
            Grid.SetColumn(freq,1); grid.Children.Add(freq);
            var name = new TextBox{Text=s.Name, Margin=new Thickness(2)};
            Grid.SetColumn(name,2); grid.Children.Add(name);
            var url = new TextBox{Text=string.IsNullOrWhiteSpace(s.Url)? s.Resolver : s.Url, Margin=new Thickness(2)};
            Grid.SetColumn(url,3); grid.Children.Add(url);
            var preset = new ComboBox{Margin=new Thickness(2)};
            preset.Items.Add("-");
            for(int i=1;i<=10;i++) preset.Items.Add(i.ToString());
            preset.SelectedIndex = vm.RadioPresetSlotFor(s);
            Grid.SetColumn(preset,4); grid.Children.Add(preset);
            list.Children.Add(grid);
            _rows.Add((s,name,url,preset));
        }
        var scroll=new ScrollViewer{Content=list, Height=500, VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        panel.Children.Add(scroll);
        country.SelectionChanged += (_,_) => scroll.Visibility = country.SelectedIndex==0 ? Visibility.Visible : Visibility.Collapsed;
        foreach(var row in _rows) row.Preset.SelectionChanged += (_,_) => { if(row.Preset.SelectedIndex>0) foreach(var other in _rows) if(other.Preset!=row.Preset && other.Preset.SelectedIndex==row.Preset.SelectedIndex) other.Preset.SelectedIndex=0; };
        var save = new Button{Content="저장", Width=110, Height=34, Background=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(30,140,55)), Foreground=System.Windows.Media.Brushes.White, FontWeight=FontWeights.Bold, Margin=new Thickness(0,10,0,0), HorizontalAlignment=HorizontalAlignment.Right};
        save.Click += (_,_) => { _vm.SaveRadioSettings(_rows.Select(r=>(r.Station, r.Name.Text, r.Url.Text, r.Preset.SelectedIndex)).ToList()); Close(); };
        panel.Children.Add(save);
        Content = panel;
    }
}
