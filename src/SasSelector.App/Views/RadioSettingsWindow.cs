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
        Background = System.Windows.Media.Brushes.Black;
        Foreground = System.Windows.Media.Brushes.White;
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock { Text = "대한민국 스테이션", FontSize = 16, Margin = new Thickness(0,0,0,8) });
        var list = new StackPanel();
        foreach (var s in vm.RadioStationsForSettings())
        {
            var grid = new Grid { Margin = new Thickness(0,2,0,2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(44)});
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(64)});
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(160)});
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(70)});
            var logoPath = Path.Combine(AppContext.BaseDirectory, "radio-logos", $"{s.Frequency:0.0}.png");
            if (File.Exists(logoPath))
            {
                var img = new Image { Width=40, Height=40, Source=new BitmapImage(new Uri(logoPath)) };
                Grid.SetColumn(img,0); grid.Children.Add(img);
            }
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
        panel.Children.Add(new ScrollViewer{Content=list, Height=500, VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        var save = new Button{Content="저장", Width=100, Margin=new Thickness(0,10,0,0), HorizontalAlignment=HorizontalAlignment.Right};
        save.Click += (_,_) => { _vm.SaveRadioSettings(_rows.Select(r=>(r.Station, r.Name.Text, r.Url.Text, r.Preset.SelectedIndex)).ToList()); Close(); };
        panel.Children.Add(save);
        Content = panel;
    }
}
