using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace SasSelector.App.Views.Controls;

/// <summary>
/// Single line text that rolls left (marquee) only when it does not fit the available width.
/// Used for long album titles: no ellipsis, no clipped words - the text keeps moving slowly.
/// A second copy one gap behind makes the loop seamless.
/// </summary>
public partial class MarqueeTextBlock : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text),
        typeof(string),
        typeof(MarqueeTextBlock),
        new PropertyMetadata(string.Empty, OnTextChanged));

    /// <summary>Scroll speed in DIP per second.</summary>
    public static readonly DependencyProperty SpeedProperty = DependencyProperty.Register(
        nameof(Speed),
        typeof(double),
        typeof(MarqueeTextBlock),
        new PropertyMetadata(38.0));

    public MarqueeTextBlock()
    {
        InitializeComponent();
        Viewport.SizeChanged += (_, _) => Restart();
        Loaded += (_, _) => Restart();
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public double Speed
    {
        get => (double)GetValue(SpeedProperty);
        set => SetValue(SpeedProperty, value);
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((MarqueeTextBlock)d).Restart();

    private void Restart()
    {
        Shift.BeginAnimation(TranslateTransform.XProperty, null);
        Shift.X = 0;

        var text = Text ?? string.Empty;
        Primary.Text = text;
        Secondary.Text = text;
        Secondary.Visibility = Visibility.Collapsed;

        // Measure after layout settles (collapsed views report width 0).
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(StartIfNeeded));
    }

    private void StartIfNeeded()
    {
        double available = Viewport.ActualWidth;
        double textWidth = Primary.ActualWidth;

        if (available <= 1 || textWidth <= available)
            return;   // fits: stay static

        Secondary.Visibility = Visibility.Visible;

        double gap = Secondary.Margin.Left;
        double distance = textWidth + gap;
        var animation = new DoubleAnimation(0, -distance, TimeSpan.FromSeconds(distance / Math.Max(8.0, Speed)))
        {
            RepeatBehavior = RepeatBehavior.Forever
        };

        Shift.BeginAnimation(TranslateTransform.XProperty, animation);
    }
}
