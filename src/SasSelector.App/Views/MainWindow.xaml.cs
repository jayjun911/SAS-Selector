using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SasSelector.App.Services;
using SasSelector.App.ViewModels;
using SasSelector.Core.Diagnostics;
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

        if (DataContext is MainViewModel vm)
            vm.PropertyChanged += OnViewModelPropertyChanged;

        ApplyRackScale();
        ApplyRackCentering();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.UiScale))
            ApplyRackScale();
        else if (e.PropertyName == nameof(MainViewModel.AlbumView))
            ApplyRackCentering();
    }

    /// <summary>
    /// UI 크기(%): the layout is fixed-size and scaled as a whole; <c>SizeToContent</c> then sizes the
    /// window to the scaled content, so the frame hugs the rack exactly (no letterbox / black gaps).
    /// The scale is capped so the window still fits the work area (e.g. 200% on a 1080p screen).
    /// </summary>
    private void ApplyRackScale()
    {
        if (RackScale is null || Content is not FrameworkElement root || DataContext is not MainViewModel vm)
            return;

        double requested = Math.Clamp(vm.UiScale, 0.6, 2.0);

        // Natural (100%) size: measure untransformed once per change (cheap - two layout passes).
        RackScale.ScaleX = RackScale.ScaleY = 1;
        root.UpdateLayout();
        double naturalWidth = Math.Max(1, root.ActualWidth);
        double naturalHeight = Math.Max(1, root.ActualHeight);

        var area = SystemParameters.WorkArea;
        double maxScale = Math.Min(
            (area.Width - 20) / naturalWidth,
            (area.Height - 60) / naturalHeight);

        double effective = Math.Max(0.6, Math.Min(requested, maxScale));
        RackScale.ScaleX = RackScale.ScaleY = effective;
        root.UpdateLayout();
    }

    /// <summary>
    /// The MODE/SRC/AMP/... labels hang under each lamp, so the lamp and VU bodies sat ~9.4 dip above
    /// the band centre. In VU view a negative bottom margin recentres the bodies; the album view has
    /// no labels and keeps the plain margin so nothing clips.
    /// </summary>
    private void ApplyRackCentering()
    {
        if (RackGrid is null || DataContext is not MainViewModel vm)
            return;

        RackGrid.Margin = vm.AlbumView
            ? new Thickness(10, 0, 10, 0)
            : new Thickness(10, 0, 10, -18.7);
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
