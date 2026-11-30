using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SasSelector.App.Interop;
using SasSelector.Core.Models;

namespace SasSelector.App.Views;

public sealed record OverlayChainRow(string Label, string Value);

public partial class NotificationOverlayWindow : Window
{
    private readonly DispatcherTimer _dismissTimer;

    public NotificationOverlayWindow()
    {
        InitializeComponent();
        _dismissTimer = new DispatcherTimer();
        _dismissTimer.Tick += OnDismissTimerTick;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        Win32WindowStyles.ApplyNonActivatingOverlayStyles(hwnd);
    }

    public void ShowMessage(
        string title,
        string? body,
        IReadOnlyList<OverlayChainRow>? chainRows,
        NotificationStyle position,
        int durationMs,
        bool isErrorOrOffline = false)
    {
        _dismissTimer.Stop();

        TitleText.Text = title;
        var palette = Services.ThemeService.GetPalette(Services.ThemeService.CurrentTheme);
        AccentDot.Fill = new SolidColorBrush(isErrorOrOffline ? palette.Bad : palette.Accent);

        if (!string.IsNullOrWhiteSpace(body))
        {
            BodyText.Text = body;
            BodyText.Visibility = Visibility.Visible;
        }
        else
        {
            BodyText.Visibility = Visibility.Collapsed;
        }

        if (chainRows is { Count: > 0 })
        {
            ChainRowsList.ItemsSource = chainRows;
            ChainRowsList.Visibility = Visibility.Visible;
        }
        else
        {
            ChainRowsList.ItemsSource = null;
            ChainRowsList.Visibility = Visibility.Collapsed;
        }

        UpdateLayout();
        Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Arrange(new Rect(DesiredSize));

        PositionOnWorkArea(position);

        if (!IsVisible)
        {
            Opacity = 0;
            Show();
        }

        var fadeIn = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(140));
        BeginAnimation(OpacityProperty, fadeIn);

        _dismissTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(durationMs, 1000, 10000));
        _dismissTimer.Start();
    }

    private void PositionOnWorkArea(NotificationStyle position)
    {
        var workArea = SystemParameters.WorkArea;
        const double edgeMargin = 16.0;
        double width = ActualWidth > 0 ? ActualWidth : DesiredSize.Width;

        Top = workArea.Top + edgeMargin;
        Left = position == NotificationStyle.CustomTopLeft
            ? workArea.Left + edgeMargin
            : Math.Max(workArea.Left + edgeMargin, workArea.Right - width - edgeMargin);
    }

    private void OnDismissTimerTick(object? sender, EventArgs e)
    {
        _dismissTimer.Stop();
        var fadeOut = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(180));
        fadeOut.Completed += (_, _) =>
        {
            if (!_dismissTimer.IsEnabled)
                Hide();
        };
        BeginAnimation(OpacityProperty, fadeOut);
    }
}
