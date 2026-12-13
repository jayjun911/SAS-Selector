using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using SasSelector.App.Services;
using SasSelector.App.ViewModels;
using SasSelector.Core.Services;

namespace SasSelector.App.Views;

public partial class MainWindow : Window
{
    private readonly DeviceSyncService _syncService;
    private readonly IConfigService _configService;

    public MainWindow(
        MainViewModel viewModel,
        DeviceSyncService syncService,
        IConfigService configService)
    {
        InitializeComponent();
        DataContext = viewModel;
        _syncService = syncService;
        _configService = configService;

        StateChanged += OnWindowStateChanged;
        IsVisibleChanged += OnIsVisibleChanged;
        SourceInitialized += (_, _) => Services.ThemeService.ApplyWindowChrome(this);
        Loaded += OnWindowLoaded;
    }
    private void OnWindowLoaded(object? sender, RoutedEventArgs e)
    {
        Loaded -= OnWindowLoaded;

        WindowLayoutService.Apply(this, _configService.Current);

        if (DataContext is MainViewModel vm)
            vm.PropertyChanged += OnViewModelPropertyChanged;

        SizeChanged += (_, _) => ApplyRackScale();
        ApplyRackScale();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.UiScale))
            ApplyRackScale();
    }

    /// <summary>
    /// UI 크기(%): the Viewbox always fits the window, so the scale is applied as padding around it.
    /// 100% = as large as the window allows, 60% = 40% smaller (the whole deck stays visible).
    /// </summary>
    private void ApplyRackScale()
    {
        if (RackViewbox is null || DataContext is not MainViewModel vm)
            return;

        double scale = Math.Clamp(vm.UiScale, 0.6, 1.0);
        double padX = Math.Max(0, ActualWidth * (1 - scale) / 2);
        double padY = Math.Max(0, ActualHeight * (1 - scale) / 2);
        RackViewbox.Margin = new Thickness(padX, padY, padX, padY);
    }

    public bool AllowRealClose { get; set; }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowRealClose && _configService.Current.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        WindowLayoutService.Save(this, _configService);
        base.OnClosing(e);
    }

    public void HideToTray()
    {
        WindowLayoutService.Save(this, _configService);
        _syncService.SetWindowVisible(false);
        Hide();
    }

    public void RestoreFromTray()
    {
        if (!IsVisible)
            Show();

        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        _syncService.SetWindowVisible(true);

        // Post-idle warm-up: burn the first (stale-socket / sleeping device) request before the user
        // clicks, so the first selection click is not the one that pays for it.
        _ = _syncService.WarmUpAsync();

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            HideToTray();
        }
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        bool visible = IsVisible && WindowState != WindowState.Minimized;
        _syncService.SetWindowVisible(visible);

        if (visible)
        {
            // Same warm-up as RestoreFromTray: keep the first user click from paying the idle cost.
            _ = _syncService.WarmUpAsync();
        }
    }
}
