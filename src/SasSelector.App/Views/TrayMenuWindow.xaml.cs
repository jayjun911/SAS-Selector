using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using SasSelector.App.Interop;

namespace SasSelector.App.Views;

/// <summary>
/// Tray menu surface. Replaces the old tray-owned <see cref="ContextMenu"/> (and its P/Invoke dismissal
/// watchdog) with a real window so that
/// <list type="bullet">
/// <item>the menu closes itself when the OS moves focus away (outside click, double click on the icon),</item>
/// <item>"Amp/Source/Speaker 전환" style sub menus are expandable panels inside this window - no popup
/// focus juggling, so a selection is never swallowed,</item>
/// <item>the menu can stay open after a row is clicked, letting the user switch several ports in a row.</item>
/// </list>
/// </summary>
public partial class TrayMenuWindow : Window
{
    /// <summary>
    /// Gap between the cursor and the menu's bottom edge. Besides matching native tray menus it keeps
    /// the second click of a double click *outside* the menu, so it can never hit the first row.
    /// </summary>
    private const int MenuGapPx = 8;

    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StackPanel> _submenuPanels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Path> _submenuChevrons = new(StringComparer.Ordinal);

    private IReadOnlyList<TrayMenuEntry> _entries = [];
    private bool _closing;
    private bool _readyToClose;

    private int _anchorLeftPx;
    private int _anchorBottomPx;
    private bool _hasAnchor;

    public TrayMenuWindow()
    {
        InitializeComponent();

        Loaded += OnLoadedHandler;
        Deactivated += OnDeactivatedHandler;
        SizeChanged += OnSizeChangedHandler;
        PreviewKeyDown += OnPreviewKeyDown;
        Closed += (_, _) => Dismissed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Raised once the window is gone (outside click, Esc, row click or an explicit close).</summary>
    public event EventHandler? Dismissed;

    /// <summary>Shows the menu so its bottom edge sits just above the cursor (native tray menu direction).</summary>
    public void ShowAboveCursor() => Show();

    /// <summary>Replaces the content, keeping the expansion state of sub menus that still exist.</summary>
    public void SetEntries(IReadOnlyList<TrayMenuEntry> entries)
    {
        _entries = entries;

        var alive = new HashSet<string>(
            entries.Where(e => e.HasChildren).Select(e => e.Text),
            StringComparer.Ordinal);
        _expanded.RemoveWhere(key => !alive.Contains(key));

        Rebuild();
    }

    public void CloseMenu()
    {
        if (_closing)
            return;

        _closing = true;

        // CRASH FIX (2026-12-11): never destroy the HwndSource from inside a WPF message or event
        // callback. The shell forwards tray clicks with SendMessage, so a second click (double click)
        // is dispatched re-entrantly - even inside Window.Show()/CreateSourceWindow, where WPF runs
        // SetupInitialState only after the borderless style update fired WM_MOVE. Closing there threw
        // "System.ObjectDisposedException: Cannot access a disposed HwndSource" and killed the process
        // (WER 2026-12-11 15:27:56 / 15:28:15).
        // Hide() is safe (no hwnd destruction) so the menu disappears immediately, and the real Close()
        // runs one dispatcher turn later, outside message processing.
        if (_readyToClose)
        {
            try
            {
                Hide();
            }
            catch (InvalidOperationException)
            {
            }
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
        {
            try
            {
                Close();
            }
            catch (InvalidOperationException)
            {
            }
        }));
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Win32WindowStyles.ApplyToolWindowStyle(new WindowInteropHelper(this).Handle);
    }

    /// <summary>
    /// Placement runs in <see cref="FrameworkElement.Loaded"/> (layout done, first frame not rendered yet)
    /// so the window never flashes in the top-left corner: it is transparent until it has been moved onto
    /// the cursor. The work-area clamp is repeated once the SizeToContent size has fully settled.
    /// </summary>
    private void OnLoadedHandler(object sender, RoutedEventArgs e)
    {
        // A close was already requested while Show() was only queued (re-entrant tray click):
        // stay invisible and let the deferred Close() finish instead of flashing the menu.
        if (_closing)
        {
            // The earlier deferred Close() can run before the window exists and then be swallowed;
            // retry now that it is up (still outside the Loaded broadcast, so it is safe).
            Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
            {
                try
                {
                    Close();
                }
                catch (InvalidOperationException)
                {
                }
            }));
            return;
        }

        PlaceMenu();
        Opacity = 1;
        _readyToClose = true;

        // Window.Show() only queues its creation, so activation has to happen once the window is up
        // (a click on the tray icon grants this process foreground rights). Without activation there is
        // no Deactivated event and the menu would never close itself on an outside click.
        Activate();

        ItemsScroll.Focus();
        Keyboard.Focus(ItemsScroll);

        Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
        {
            if (_closing)
                return;

            PlaceMenu();
        }));
    }

    /// <summary>Positions the window above the cursor and remembers the anchor used for growth.</summary>
    private void PlaceMenu()
    {
        if (Win32WindowStyles.PlaceWindowAboveCursor(this, MenuGapPx, out int left, out int bottom))
        {
            _anchorLeftPx = left;
            _anchorBottomPx = bottom;
            _hasAnchor = true;
        }
    }

    /// <summary>
    /// The OS moves focus away as soon as the user clicks outside (or another window activates), so no
    /// GetAsyncKeyState polling is needed. The close is deferred one dispatcher step and re-checked
    /// because a transient deactivate/re-activate pair can happen right after Show().
    /// </summary>
    private void OnDeactivatedHandler(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
        {
            // Deactivations that happen while the window is still coming up are not outside clicks.
            if (_closing || !_readyToClose || IsActive)
                return;

            CloseMenu();
        }));
    }

    private void OnSizeChangedHandler(object sender, SizeChangedEventArgs e)
    {
        if (!IsLoaded || _closing || !_hasAnchor || !e.HeightChanged)
            return;

        // Sub menu expansion grows the window; SizeToContent keeps the top-left corner, so re-anchor
        // the bottom edge to keep the menu above the tray instead of off screen.
        ClampToAnchor();

        // The HWND size is applied after the layout pass, so GetWindowRect can still report the old
        // size here: clamp once more when the dispatcher is idle.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)ClampToAnchor);
    }

    private void ClampToAnchor()
    {
        if (_closing || !_hasAnchor)
            return;

        Win32WindowStyles.ClampWindowToWorkArea(this, _anchorLeftPx, _anchorBottomPx);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;

        e.Handled = true;
        CloseMenu();
    }

    private void Rebuild()
    {
        double scrollOffset = ItemsScroll.VerticalOffset;

        _submenuPanels.Clear();
        _submenuChevrons.Clear();
        ItemsHost.Children.Clear();

        foreach (var entry in _entries)
            ItemsHost.Children.Add(BuildRow(entry, isNested: false));

        ItemsScroll.ScrollToVerticalOffset(scrollOffset);
    }

    private FrameworkElement BuildRow(TrayMenuEntry entry, bool isNested)
    {
        switch (entry.Kind)
        {
            case TrayMenuEntryKind.Separator:
                var separator = new Border { Height = 1, Margin = new Thickness(8, 4, 8, 4) };
                separator.SetResourceReference(Border.BackgroundProperty, "LineBrush");
                return separator;

            case TrayMenuEntryKind.Header:
                var header = new TextBlock
                {
                    Text = entry.Text,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(isNested ? 24 : 10, 6, 10, 2)
                };
                header.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                return header;
        }

        var button = BuildItemButton(entry, isNested);
        if (!entry.HasChildren)
            return button;

        var children = new StackPanel();
        foreach (var child in entry.Children)
            children.Children.Add(BuildRow(child, isNested: true));

        bool isExpanded = _expanded.Contains(entry.Text);
        children.Visibility = isExpanded ? Visibility.Visible : Visibility.Collapsed;
        _submenuPanels[entry.Text] = children;

        var host = new StackPanel();
        host.Children.Add(button);
        host.Children.Add(children);
        return host;
    }

    private Button BuildItemButton(TrayMenuEntry entry, bool isNested)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });

        var checkGlyph = new Path
        {
            Data = Geometry.Parse("M 0 4.5 L 3.4 8 L 9 1"),
            StrokeThickness = 1.8,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = entry.IsChecked ? Visibility.Visible : Visibility.Collapsed
        };
        checkGlyph.SetResourceReference(Shape.StrokeProperty, "AccentBorderBrush");
        Grid.SetColumn(checkGlyph, 0);
        grid.Children.Add(checkGlyph);

        var label = new TextBlock
        {
            Text = entry.Text,
            FontSize = 12.5,
            FontWeight = entry.IsBold ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);

        if (entry.HasChildren)
        {
            var chevron = new Path
            {
                Data = Geometry.Parse("M 0 0 L 4 4 L 0 8 Z"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 2, 0),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new RotateTransform(_expanded.Contains(entry.Text) ? 90 : 0)
            };
            chevron.SetResourceReference(Shape.FillProperty, "MutedBrush");
            Grid.SetColumn(chevron, 2);
            grid.Children.Add(chevron);
            _submenuChevrons[entry.Text] = chevron;
        }

        var button = new Button
        {
            Content = grid,
            IsEnabled = entry.IsEnabled,
            ToolTip = string.IsNullOrWhiteSpace(entry.ToolTip) ? null : entry.ToolTip,
            Margin = isNested ? new Thickness(14, 0, 0, 0) : new Thickness(0)
        };
        button.SetResourceReference(StyleProperty, "TrayMenuButtonStyle");
        button.Click += (_, _) => OnRowClicked(entry);
        return button;
    }

    private void OnRowClicked(TrayMenuEntry entry)
    {
        if (!entry.IsEnabled)
            return;

        // Sub menu header: expand/collapse the panel in place. No popup, no focus change, so the
        // window (and the parent menu) stays usable.
        if (entry.HasChildren)
        {
            ToggleExpansion(entry.Text);
            return;
        }

        // Close first: the action may open a modal dialog (Settings), and a topmost menu window must
        // not be left floating above it.
        if (entry.CloseOnClick)
            CloseMenu();

        entry.Invoke?.Invoke();
    }

    private void ToggleExpansion(string key)
    {
        if (!_submenuPanels.TryGetValue(key, out var panel))
            return;

        bool expand = !_expanded.Contains(key);
        if (expand)
            _expanded.Add(key);
        else
            _expanded.Remove(key);

        panel.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;

        if (_submenuChevrons.TryGetValue(key, out var chevron) &&
            chevron.RenderTransform is RotateTransform rotate)
        {
            rotate.Angle = expand ? 90 : 0;
        }
    }
}
