using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SasSelector.App.Services;
using SasSelector.Core.Models;
using SasSelector.App.ViewModels;
using SasSelector.Core.Diagnostics;
using SasSelector.Core.Services;

namespace SasSelector.App.Views;

public partial class MainWindow : Window
{
    private readonly DeviceSyncService _syncService;
    private readonly IConfigService _configService;

    // VU <-> album view transition (MORE drawer → TRANSITION).
    private ScaleTransform? _vuScale;
    private TranslateTransform? _vuTrans;
    private ScaleTransform? _alScale;
    private TranslateTransform? _alTrans;
    private Storyboard? _albumTransitionSb;
    private bool _albumViewReady;
    private int _albumTransitionGen;

    public MainWindow(
        MainViewModel viewModel,
        DeviceSyncService syncService,
        IConfigService configService)
    {
        InitializeComponent();
        PreviewMouseLeftButtonDown += OnWindowPreviewMouseLeftButtonDown;
        DataContext = viewModel;
        if (ContextMenu is not null)
            ContextMenu.DataContext = viewModel;
        _syncService = syncService;
        _configService = configService;

        StateChanged += OnWindowStateChanged;
        IsVisibleChanged += OnIsVisibleChanged;
        SourceInitialized += (_, _) => Services.ThemeService.ApplyWindowChrome(this);
        Loaded += OnWindowLoaded;
    }

    /// <summary>
    /// Borderless window: drag anywhere on the non-interactive rack surface (skin art, labels, panels).
    /// Buttons, combo boxes, sliders, the radio dial/roller and text boxes keep their own input.
    /// </summary>
    private void OnWindowPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed)
            return;
        if (IsInteractiveElement(e.OriginalSource as DependencyObject))
            return;
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // DragMove throws when the mouse button was already released.
        }
    }

    private static bool IsInteractiveElement(DependencyObject? source, bool ignoreCanvas = false)
    {
        for (var current = source; current is not null && current is not Window; current = VisualTreeHelper.GetParent(current))
        {
            if (current is System.Windows.Controls.Primitives.ButtonBase
                or System.Windows.Controls.Primitives.Thumb
                or System.Windows.Controls.Primitives.ScrollBar
                or System.Windows.Controls.Primitives.TextBoxBase
                or System.Windows.Controls.ComboBox
                or System.Windows.Controls.ComboBoxItem
                or System.Windows.Controls.Slider
                or System.Windows.Controls.ListBoxItem
                or System.Windows.Controls.MenuItem
                or System.Windows.Controls.TabItem
                or System.Windows.Controls.Canvas)
            {
                if (ignoreCanvas && current is System.Windows.Controls.Canvas)
                    continue;
                return true;
            }
        }
        return false;
    }

    private void OnWindowContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // The window menu only opens on the plain rack surface, not over controls.
        if (IsInteractiveElement(Mouse.DirectlyOver as DependencyObject, ignoreCanvas: true))
            e.Handled = true;
    }

    private void ToggleAlwaysOnTop_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.ToggleAlwaysOnTopCommand.Execute(null);
    }

    private void MainSettings_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.OpenSettingsCommand.Execute(null);
    }

    private async void UpdateCheck_Click(object sender, RoutedEventArgs e)
    {
        if (Application.Current is App app)
            await app.CheckForUpdatesAsync(interactive: true, owner: this);
    }

    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void MinimizeToTray_Click(object sender, RoutedEventArgs e) => HideToTray();

    private void Exit_Click(object sender, RoutedEventArgs e)
    {
        if (Application.Current is App app)
            app.ExitApplication();
    }

    private void OnWindowLoaded(object? sender, RoutedEventArgs e)
    {
        Loaded -= OnWindowLoaded;

        if (DataContext is MainViewModel vm)
        {
            vm.PropertyChanged += OnViewModelPropertyChanged;
            Topmost = vm.AlwaysOnTop;
        }

        ApplyRackScale();
        ApplySkinLayout();

        InitAlbumView((DataContext as MainViewModel)?.AlbumView ?? false);
    }


    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.UiScale))
            ApplyRackScale();
        else if (e.PropertyName == nameof(MainViewModel.AlwaysOnTop) && DataContext is MainViewModel topVm)
            Topmost = topVm.AlwaysOnTop;
        else if (e.PropertyName == nameof(MainViewModel.AlbumView) && DataContext is MainViewModel vm)
            // Fixed: always crossfade, 1000 ms (selector removed from MORE per request).
            AnimateAlbumView(vm.AlbumView, AlbumTransitionKind.Crossfade, 1000);
        else if (e.PropertyName == nameof(MainViewModel.SelectedRackSkin))
        {
            ApplySkinLayout();
            ApplyRackScale();
            Dispatcher.BeginInvoke(PositionRadioNeedle);
        }
        else if (e.PropertyName is nameof(MainViewModel.RadioFrequency) or nameof(MainViewModel.IsRadioOpen))
        {
            Dispatcher.BeginInvoke(PositionRadioNeedle);
            if (_panelMode) Dispatcher.BeginInvoke(PositionPanelNeedle);
        }
    }

    private void EnsureAlbumTransforms()
    {
        if (_vuScale is null)
        {
            var g = new TransformGroup();
            _vuScale = new ScaleTransform(1, 1);
            _vuTrans = new TranslateTransform(0, 0);
            g.Children.Add(_vuScale);
            g.Children.Add(_vuTrans);
            VuView.RenderTransformOrigin = new Point(0.5, 0.5);
            VuView.RenderTransform = g;
        }
        if (_alScale is null)
        {
            var g = new TransformGroup();
            _alScale = new ScaleTransform(1, 1);
            _alTrans = new TranslateTransform(0, 0);
            g.Children.Add(_alScale);
            g.Children.Add(_alTrans);
            AlbumViewPanel.RenderTransformOrigin = new Point(0.5, 0.5);
            AlbumViewPanel.RenderTransform = g;
        }
    }

    private void ResetTransforms()
    {
        if (_vuScale is not null) { _vuScale.ScaleX = _vuScale.ScaleY = 1; }
        if (_vuTrans is not null) { _vuTrans.X = _vuTrans.Y = 0; }
        if (_alScale is not null) { _alScale.ScaleX = _alScale.ScaleY = 1; }
        if (_alTrans is not null) { _alTrans.X = _alTrans.Y = 0; }
    }

    private void InitAlbumView(bool toAlbum)
    {
        // Any transition still running belongs to an older state: stop it and invalidate its
        // Completed callback so it cannot touch the panels after this point.
        _albumTransitionSb?.Stop();
        _albumTransitionSb = null;
        _albumTransitionGen++;

        EnsureAlbumTransforms();
        ResetTransforms();
        _albumViewReady = true;
        VuView.Opacity = toAlbum ? 0 : 1;
        AlbumViewPanel.Opacity = toAlbum ? 1 : 0;
        VuView.Visibility = toAlbum ? Visibility.Collapsed : Visibility.Visible;
        AlbumViewPanel.Visibility = toAlbum ? Visibility.Visible : Visibility.Collapsed;
        VuView.IsHitTestVisible = !toAlbum;
        AlbumViewPanel.IsHitTestVisible = toAlbum;
        TopLogoHost.Visibility = toAlbum ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AnimateAlbumView(bool toAlbum, AlbumTransitionKind kind, int ms)
    {
        if (!_albumViewReady)
        {
            InitAlbumView(toAlbum);
            return;
        }

        EnsureAlbumTransforms();

        var incoming = toAlbum ? AlbumViewPanel : VuView;
        var outgoing = toAlbum ? VuView : AlbumViewPanel;
        var inScale = toAlbum ? _alScale! : _vuScale!;
        var inTrans = toAlbum ? _alTrans! : _vuTrans!;
        var outScale = toAlbum ? _vuScale! : _alScale!;
        var outTrans = toAlbum ? _vuTrans! : _alTrans!;

        // Start from what is actually on screen right now. Stopping the old storyboard would
        // otherwise snap both opacities back to their base values and flash the incoming panel.
        double inFrom = incoming.Opacity;
        double outFrom = outgoing.Opacity;

        _albumTransitionSb?.Stop();
        _albumTransitionSb = null;
        int gen = ++_albumTransitionGen;

        incoming.Visibility = Visibility.Visible;
        outgoing.Visibility = Visibility.Visible;
        TopLogoHost.Visibility = toAlbum ? Visibility.Collapsed : Visibility.Visible;
        incoming.IsHitTestVisible = false;
        outgoing.IsHitTestVisible = false;
        Panel.SetZIndex(incoming, 1);
        Panel.SetZIndex(outgoing, 0);
        ResetTransforms();

        double h = CenterHost.ActualHeight > 0 ? CenterHost.ActualHeight : 156.0;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = new Duration(TimeSpan.FromMilliseconds(Math.Clamp(ms, 50, 1000)));
        var sb = new Storyboard();

        void Anim(DependencyObject target, DependencyProperty prop, double from, double to)
        {
            // FillBehavior.Stop: when the animation ends the property returns to its base value,
            // which the Completed handler sets to the final state (no lingering animation clocks).
            var a = new DoubleAnimation(from, to, dur)
            {
                EasingFunction = ease,
                FillBehavior = FillBehavior.Stop
            };
            Storyboard.SetTarget(a, target);
            Storyboard.SetTargetProperty(a, new PropertyPath(prop));
            sb.Children.Add(a);
        }

        incoming.Opacity = inFrom;
        outgoing.Opacity = outFrom;

        switch (kind)
        {
            case AlbumTransitionKind.FadeSlideUp:
                inTrans.Y = 14;
                Anim(incoming, UIElement.OpacityProperty, inFrom, 1);
                Anim(outgoing, UIElement.OpacityProperty, outFrom, 0);
                Anim(inTrans, TranslateTransform.YProperty, 14, 0);
                Anim(outTrans, TranslateTransform.YProperty, 0, -14);
                break;
            case AlbumTransitionKind.FadeScale:
                inScale.ScaleX = inScale.ScaleY = 0.94;
                Anim(incoming, UIElement.OpacityProperty, inFrom, 1);
                Anim(outgoing, UIElement.OpacityProperty, outFrom, 0);
                Anim(inScale, ScaleTransform.ScaleXProperty, 0.94, 1);
                Anim(inScale, ScaleTransform.ScaleYProperty, 0.94, 1);
                Anim(outScale, ScaleTransform.ScaleXProperty, 1, 0.94);
                Anim(outScale, ScaleTransform.ScaleYProperty, 1, 0.94);
                break;
            case AlbumTransitionKind.SlideDown:
                inTrans.Y = -h;
                Anim(inTrans, TranslateTransform.YProperty, -h, 0);
                Anim(outTrans, TranslateTransform.YProperty, 0, h);
                break;
            default: // Crossfade
                Anim(incoming, UIElement.OpacityProperty, inFrom, 1);
                Anim(outgoing, UIElement.OpacityProperty, outFrom, 0);
                break;
        }

        sb.Completed += (_, _) =>
        {
            // A stopped / superseded storyboard must never touch the panels again.
            if (gen != _albumTransitionGen)
                return;

            _albumTransitionSb = null;
            incoming.Opacity = 1;
            incoming.Visibility = Visibility.Visible;
            incoming.IsHitTestVisible = true;
            outgoing.Opacity = 1;
            outgoing.Visibility = Visibility.Collapsed;
            outgoing.IsHitTestVisible = false;
            Panel.SetZIndex(incoming, 0);
            ResetTransforms();
        };
        _albumTransitionSb = sb;
        sb.Begin();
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

        // Dan panel natural width (1110) is narrower than rack skins (~1466);
        // meet in the middle so skins look similar size at the same UiScale.
        double skinFactor = IsPanelSkin ? 1.16 : 0.88;
        double requested = Math.Clamp(vm.UiScale * skinFactor, 0.6, 2.0);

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

        // Raise the window above the foreground app. When the user pinned it (MORE [항상 위] / tray),
        // keep Topmost so the refresh does not silently unpin it.
        bool pinned = DataContext is MainViewModel { AlwaysOnTop: true };
        Topmost = true;
        if (!pinned)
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

    // ----- FM radio dial -----
    private bool _radioDialDragging;

    private double RadioDialX88 => Application.Current.Resources["SkinRadioDial88X"] is double v ? v : 0.301;
    private double RadioDialX108 => Application.Current.Resources["SkinRadioDial108X"] is double v ? v : 0.897;

    // Glass-face left insets of the radio artwork (fraction of the image width, see radio.json). The
    // dial image is stretched across the dial cell while the VU sits in a fixed 232-wide box, so the
    // VU host is shifted by the difference of the two insets: both lit faces then start at the same
    // x (the mockup has the dial face and the VU face left-aligned).
    private const double RadioVuHostWidth = 232;
    private double RadioDialFaceLeftX => Application.Current.Resources["SkinRadioDialFaceLeftX"] is double v ? v : 0.00525;
    private double RadioVuFaceLeftX => Application.Current.Resources["SkinRadioVuFaceLeftX"] is double v ? v : 0.01;

    // Radio VU / tuning-meter needle geometry (radio.json; fractions of the artwork). The VU needle is
    // pivoted at the bottom (like the rack VU), the FM tuning needle hangs from the top of the glass.
    private double RadioVuPivotX => Application.Current.Resources["SkinRadioVuPivotX"] is double v ? v : 0.4438;
    private double RadioVuPivotY => Application.Current.Resources["SkinRadioVuPivotY"] is double v ? v : 0.8717;
    private double RadioVuNeedleLength => Application.Current.Resources["SkinRadioVuNeedleLength"] is double v ? v : 0.827;
    private double RadioVuHubRadius => Application.Current.Resources["SkinRadioVuHubRadius"] is double v ? v : 0.085;
    private double RadioVuPinRadius => Application.Current.Resources["SkinRadioVuPinRadius"] is double v ? v : 0.045;
    private double RadioTuningPivotX => Application.Current.Resources["SkinRadioTuningPivotX"] is double v ? v : 0.1097;
    private double RadioTuningPivotY => Application.Current.Resources["SkinRadioTuningPivotY"] is double v ? v : 0.066;
    private double RadioTuningNeedleLength => Application.Current.Resources["SkinRadioTuningNeedleLength"] is double v ? v : 0.549;

    private double _needleX = -1;
    private double _needleTargetX = -1;
    private bool _needleAnimating;

    // ----- Press-and-hold (arrow seek / preset save), ported from Lily Radio -----
    // Short press keeps the original click action; holding past the threshold
    // fires the hold action once and suppresses the click on release.
    private DispatcherTimer? _holdTimer;
    private bool _holdFired;
    private Button? _holdButton;

    private void StartHold(Button button, int thresholdMs, Action holdAction)
    {
        CancelHold();
        _holdFired = false;
        _holdButton = button;
        _holdTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(thresholdMs) };
        _holdTimer.Tick += (_, _) =>
        {
            CancelHold();
            if (_holdButton is { IsMouseOver: true } && Mouse.LeftButton == MouseButtonState.Pressed)
            {
                _holdFired = true;
                holdAction();
            }
        };
        _holdTimer.Start();
    }

    private bool EndHold()
    {
        CancelHold();
        _holdButton = null;
        return _holdFired;
    }

    private void CancelHold()
    {
        _holdTimer?.Stop();
        _holdTimer = null;
    }

    private void RadioArrow_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Button button || DataContext is not MainViewModel vm || !vm.RadioPowerOn)
            return;
        int direction = int.Parse((string)button.Tag);
        StartHold(button, 450, () =>
        {
            if (vm.SeekRadio(direction))
                RadioArrowEffect(direction);
        });
    }

    private void RadioArrow_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (EndHold())
            return;
        if (sender is not Button button || DataContext is not MainViewModel vm || !vm.RadioPowerOn)
            return;
        int direction = int.Parse((string)button.Tag);
        vm.RadioTuneStepCommand.Execute(direction < 0 ? "-0.1" : "0.1");
        RadioArrowEffect(direction);
    }

    private void RadioPreset_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Button button || DataContext is not MainViewModel vm || !vm.RadioPowerOn)
            return;
        int slot = (int)button.Tag;
        PlayRadioSound("dim-up.wav");
        StartHold(button, 600, () => vm.AssignFavoriteFromPanel(slot, this));
    }

    private void RadioPreset_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (EndHold())
            return;
        if (sender is not Button button || DataContext is not MainViewModel vm || !vm.RadioPowerOn)
            return;
        vm.RadioPresetCommand.Execute((int)button.Tag);
    }

    private static void PlayRadioSound(string fileName)
    {
        try
        {
            var path = System.IO.Path.Combine(AppContext.BaseDirectory, "radio-noise", fileName);
            if (System.IO.File.Exists(path))
                new System.Media.SoundPlayer(path).Play();
        }
        catch { }
    }

    private void RadioArrowEffect(int direction)
    {
        try
        {
            var path = System.IO.Path.Combine(AppContext.BaseDirectory, "radio-noise", "click.wav");
            if (System.IO.File.Exists(path))
                new System.Media.SoundPlayer(path).Play();
        }
        catch { }
        double start = ((_rollerOffset % 260) + 260) % 260;
        if (start >= 0) start -= 260;
        double target = start + direction * 26;
        var anim = new System.Windows.Media.Animation.DoubleAnimation(start, target, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
            FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop
        };
        _rollerOffset = target;
        RadioRollerShift.X = target;
        RadioRollerShift.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, anim);
    }

    private void RadioSettings_Click(object sender, RoutedEventArgs e) { if (DataContext is MainViewModel vm) new RadioSettingsWindow(vm){Owner=this}.ShowDialog(); }

    private void RadioDialCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        _needleX = -1;
        PositionRadioNeedle();
    }

    private void AlignRadioLeft()
    {
        if (RadioDialCanvas is null || RadioVuHost is null)
            return;

        double dialWidth = RadioDialCanvas.ActualWidth;
        if (dialWidth <= 0)
            return;

        double left = Math.Max(0, (dialWidth * RadioDialFaceLeftX) - (RadioVuHostWidth * RadioVuFaceLeftX));
        var margin = RadioVuHost.Margin;
        if (Math.Abs(margin.Left - left) > 0.01)
            RadioVuHost.Margin = new Thickness(left, margin.Top, margin.Right, margin.Bottom);

        ApplyRadioVuNeedleGeometry();
        AlignRadioDisplayBox();
    }

    /// <summary>
    /// Places the radio VU hub, needle and pin from the skin spec. The hub is a half-disc whose flat base
    /// sits on the bottom edge of the glass (the rack VU gets that look from the dark lower band in
    /// vu-on.png, the radio VU artwork is blue to the bottom edge). The needle root, the rotation centre
    /// and the pin centre are the same point, so the root can never drift out of the pin while it swings.
    /// </summary>
    private void ApplyRadioVuNeedleGeometry()
    {
        if (RadioVuNeedle is null || RadioVuNeedleRotate is null || RadioVuHost is null)
            return;

        double w = RadioVuHost.ActualWidth > 0 ? RadioVuHost.ActualWidth : RadioVuHostWidth;
        double h = RadioVuHost.ActualHeight > 0 ? RadioVuHost.ActualHeight : 78;
        double x = w * RadioVuPivotX;
        double y = h * RadioVuPivotY;
        double len = h * RadioVuNeedleLength;

        RadioVuNeedle.X1 = x;
        RadioVuNeedle.X2 = x;
        RadioVuNeedle.Y1 = y;
        RadioVuNeedle.Y2 = y - len;
        RadioVuNeedleRotate.CenterX = x;
        RadioVuNeedleRotate.CenterY = y;

        double hubR = h * RadioVuHubRadius;
        if (RadioVuHub is not null)
        {
            var hub = new StreamGeometry();
            using (var dc = hub.Open())
            {
                dc.BeginFigure(new Point(x - hubR, y), isFilled: true, isClosed: true);
                dc.ArcTo(new Point(x + hubR, y), new Size(hubR, hubR), 0, isLargeArc: false,
                    SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
            }
            hub.Freeze();
            RadioVuHub.Data = hub;
        }

        double pinR = h * RadioVuPinRadius;
        if (RadioVuPin is not null)
        {
            RadioVuPin.Width = pinR * 2;
            RadioVuPin.Height = pinR * 2;
            Canvas.SetLeft(RadioVuPin, x - pinR);
            Canvas.SetTop(RadioVuPin, y - pinR);
        }
    }

    /// <summary>
    /// Left/right of the station display box = the visible edges of the first and 10th preset buttons
    /// (the two white guide lines in the mockup). Preset buttons are 44-dip artwork centred in a 48-dip
    /// button with a 5-dip slot margin, so the row starts/ends 7 dip inside the ItemsControl bounds.
    /// </summary>
    private void AlignRadioDisplayBox()
    {
        if (RadioDisplayBox is null || RadioPresetList is null || Content is not FrameworkElement root)
            return;
        if (RadioPresetList.ActualWidth <= 0)
        {
            Dispatcher.BeginInvoke(new Action(AlignRadioDisplayBox), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }
        if (VisualTreeHelper.GetParent(RadioDisplayBox) is not FrameworkElement statusGrid || statusGrid.ActualWidth <= 0)
            return;

        var presetRect = RadioPresetList.TransformToAncestor(root)
            .TransformBounds(new Rect(0, 0, RadioPresetList.ActualWidth, RadioPresetList.ActualHeight));
        var statusRect = statusGrid.TransformToAncestor(root)
            .TransformBounds(new Rect(0, 0, statusGrid.ActualWidth, statusGrid.ActualHeight));

        const double presetArtInset = 7.0;
        double left = Math.Max(0, presetRect.Left - statusRect.Left + presetArtInset);
        double right = Math.Max(0, statusRect.Right - presetRect.Right + presetArtInset);
        var margin = RadioDisplayBox.Margin;
        if (Math.Abs(margin.Left - left) > 0.01 || Math.Abs(margin.Right - right) > 0.01)
            RadioDisplayBox.Margin = new Thickness(left, margin.Top, right, margin.Bottom);

        if (RadioDlnaButton is not null)
        {
            double boxWidth = Math.Max(0, statusGrid.ActualWidth - left - right);
            double buttonLeft = left + boxWidth + 8;
            var buttonMargin = RadioDlnaButton.Margin;
            if (Math.Abs(buttonMargin.Left - buttonLeft) > 0.01)
                RadioDlnaButton.Margin = new Thickness(buttonLeft, buttonMargin.Top, buttonMargin.Right, buttonMargin.Bottom);
        }
    }

    private void RadioDlna_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.OpenDlnaListCommand.Execute(null);
    }

    private void RadioCountry_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.OpenRadioCountryListCommand.Execute(null);
    }

    private void PositionRadioNeedle()
    {
        AlignRadioLeft();
        if (DataContext is not MainViewModel vm || RadioDialCanvas.ActualWidth <= 0)
            return;
        double frac = RadioDialX88 + (vm.RadioFrequency - 88.0) / 20.0 * (RadioDialX108 - RadioDialX88);
        _needleTargetX = Math.Clamp(frac, RadioDialX88, RadioDialX108) * RadioDialCanvas.ActualWidth - 1;
        if (_needleX < 0)
        {
            _needleX = _needleTargetX;
            ApplyNeedleX();
            return;
        }
        if (!_needleAnimating)
        {
            _needleAnimating = true;
            CompositionTarget.Rendering += NeedleAnimationStep;
        }
    }

    private void NeedleAnimationStep(object? sender, EventArgs e)
    {
        _needleX += (_needleTargetX - _needleX) * 0.18;
        if (Math.Abs(_needleTargetX - _needleX) < 0.2 && Math.Abs(_tuningTarget - _tuningAngle) < 0.1)
        {
            _needleX = _needleTargetX;
            CompositionTarget.Rendering -= NeedleAnimationStep;
            _needleAnimating = false;
        }
        ApplyNeedleX();
    }

    private double _tuningAngle = 0;
    private double _tuningTarget = 0;
    private bool _tuningInitialized;

    private void ApplyNeedleX()
    {
        if (DataContext is MainViewModel vm2 && RadioDialCanvas.ActualWidth > 0)
        {
            // The FM tuning needle hangs from the top of the meter and swings left/right downwards
            // (opposite of the VU needle, which is pivoted at the bottom).
            double cx = RadioDialCanvas.ActualWidth * RadioTuningPivotX;
            double cy = RadioDialCanvas.ActualHeight * RadioTuningPivotY;
            double len = RadioDialCanvas.ActualHeight * RadioTuningNeedleLength;
            double detune = vm2.RadioNearestFrequency is double nf ? vm2.RadioFrequency - nf : 0;
            double zone = Application.Current.Resources["SkinRadioTuningZoneMHz"] is double z ? z : 0.3;
            double[] steps = detune < 0 ? (Application.Current.Resources["SkinRadioTuningStepAnglesNegative"] is double[] sn ? sn : [20, 20, 20]) : (Application.Current.Resources["SkinRadioTuningStepAnglesPositive"] is double[] sp ? sp : [20, 20, 20]);
            double parkA = Application.Current.Resources["SkinRadioTuningParkAngle"] is double pa ? pa : 60;
            double smooth = Application.Current.Resources["SkinRadioTuningSmoothing"] is double sm ? sm : 0.05;
            double stepPos = Math.Abs(detune) / 0.1;
            int full = (int)Math.Floor(stepPos);
            double angleSum = 0;
            for (int i = 0; i < full && i < steps.Length; i++) angleSum += steps[i];
            if (full < steps.Length) angleSum += steps[full] * (stepPos - full);
            _tuningTarget = vm2.RadioLocked ? 0 : Math.Abs(detune) > zone ? parkA : -Math.Sign(detune) * angleSum;
            if (!_tuningInitialized) { _tuningAngle = _tuningTarget; _tuningInitialized = true; }
            else _tuningAngle += (_tuningTarget - _tuningAngle) * smooth;
            double angle = _tuningAngle;
            RadioTuningNeedle.X1 = cx;
            RadioTuningNeedle.Y1 = cy;
            RadioTuningNeedle.X2 = cx;
            RadioTuningNeedle.Y2 = cy + len;
            RadioTuningNeedle.RenderTransform = new RotateTransform(angle, cx, cy);
        }
        Canvas.SetLeft(RadioNeedle, _needleX);
        Canvas.SetLeft(RadioNeedleShadow1, _needleX + 5);
        Canvas.SetLeft(RadioNeedleShadow2, _needleX + 3);
    }

    // TUNE roller: drag horizontally, pattern shifts like a rolling drum.
    private bool _rollerDragging;
    private double _rollerLastX;
    private double _rollerOffset = -260;

    private void RadioRoller_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        RadioRollerShift.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, null);
        _rollerDragging = true;
        _rollerLastX = e.GetPosition(this).X;
        ((UIElement)sender).CaptureMouse();
    }

    private void RadioRoller_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_rollerDragging || DataContext is not MainViewModel vm)
            return;
        double x = e.GetPosition(this).X;
        double dx = x - _rollerLastX;
        _rollerLastX = x;
        _rollerOffset += dx; while (_rollerOffset < -260) _rollerOffset += 260; while (_rollerOffset >= 0) _rollerOffset -= 260;
        RadioRollerShift.X = _rollerOffset;
        vm.TuneRadioTo(vm.RadioFrequency + dx * 0.005);
    }

    private void RadioRoller_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _rollerDragging = false;
        ((UIElement)sender).ReleaseMouseCapture();
    }

    private void RadioRoller_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.TuneRadioTo(vm.RadioFrequency + (e.Delta > 0 ? 0.1 : -0.1));
    }

    private double RadioFrequencyFromX(double x)
    {
        double frac = x / Math.Max(1, RadioDialCanvas.ActualWidth);
        double freq = 88.0 + (frac - RadioDialX88) / (RadioDialX108 - RadioDialX88) * 20.0;
        return Math.Round(Math.Clamp(freq, 88.0, 108.0) * 10) / 10.0;
    }

    private void RadioDial_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _radioDialDragging = true;
        RadioDialCanvas.CaptureMouse();
        if (DataContext is MainViewModel vm)
            vm.TuneRadioTo(RadioFrequencyFromX(e.GetPosition(RadioDialCanvas).X));
    }

    private void RadioDial_MouseMove(object sender, MouseEventArgs e)
    {
        if (_radioDialDragging && DataContext is MainViewModel vm)
            vm.TuneRadioTo(RadioFrequencyFromX(e.GetPosition(RadioDialCanvas).X));
    }

    private void RadioDial_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _radioDialDragging = false;
        RadioDialCanvas.ReleaseMouseCapture();
    }

    private RadioBarWindow? _radioBarWindow;

    private void DetachRadio_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || _radioBarWindow is not null)
            return;
        _radioBarWindow = new RadioBarWindow(vm);
        _radioBarWindow.Closed += (_, _) =>
        {
            _radioBarWindow = null;
            _configService.Update(c => c.RadioBarDetached = false);
        };
        _configService.Update(c => c.RadioBarDetached = true);
        _radioBarWindow.Show();
    }

    private void RadioDial_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.TuneRadioTo(vm.RadioFrequency + (e.Delta > 0 ? 0.1 : -0.1));
        e.Handled = true;
    }
}
