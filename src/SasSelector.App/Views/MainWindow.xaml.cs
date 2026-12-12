using System.ComponentModel;
using System.Windows;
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

        base.OnClosing(e);
    }

    public void HideToTray()
    {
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
