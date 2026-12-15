using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SasSelector.App.Views.Controls;

/// <summary>
/// Seekable progress bar for the album view. A click or drag previews the position
/// (<see cref="PreviewCommand"/>) and the seek is committed once on mouse release
/// (<see cref="SeekCommand"/>) so a drag never floods the player with commands.
/// </summary>
public partial class SeekBar : UserControl
{
    public static readonly DependencyProperty PercentProperty = DependencyProperty.Register(
        nameof(Percent),
        typeof(double),
        typeof(SeekBar),
        new PropertyMetadata(0.0, OnPercentChanged));

    /// <summary>True when the current session supports seeking (click/drag enabled).</summary>
    public static readonly DependencyProperty CanSeekProperty = DependencyProperty.Register(
        nameof(CanSeek),
        typeof(bool),
        typeof(SeekBar),
        new PropertyMetadata(false, OnCanSeekChanged));

    public static readonly DependencyProperty PreviewCommandProperty = DependencyProperty.Register(
        nameof(PreviewCommand),
        typeof(ICommand),
        typeof(SeekBar),
        new PropertyMetadata(null));

    public static readonly DependencyProperty SeekCommandProperty = DependencyProperty.Register(
        nameof(SeekCommand),
        typeof(ICommand),
        typeof(SeekBar),
        new PropertyMetadata(null));

    private bool _dragging;

    public SeekBar()
    {
        InitializeComponent();
        Root.SizeChanged += (_, _) => UpdateFill();
        Root.PreviewMouseLeftButtonDown += OnMouseDown;
        Root.PreviewMouseMove += OnMouseMove;
        Root.PreviewMouseLeftButtonUp += OnMouseUp;
    }

    public double Percent
    {
        get => (double)GetValue(PercentProperty);
        set => SetValue(PercentProperty, value);
    }

    public bool CanSeek
    {
        get => (bool)GetValue(CanSeekProperty);
        set => SetValue(CanSeekProperty, value);
    }

    public ICommand? PreviewCommand
    {
        get => (ICommand?)GetValue(PreviewCommandProperty);
        set => SetValue(PreviewCommandProperty, value);
    }

    public ICommand? SeekCommand
    {
        get => (ICommand?)GetValue(SeekCommandProperty);
        set => SetValue(SeekCommandProperty, value);
    }

    private static void OnPercentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((SeekBar)d).UpdateFill();

    private static void OnCanSeekChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var bar = (SeekBar)d;
        bar.Root.Cursor = (bool)e.NewValue ? Cursors.Hand : Cursors.Arrow;
    }

    private void UpdateFill()
    {
        double available = Root.ActualWidth;
        if (available <= 0)
            return;

        double percent = double.IsNaN(Percent) ? 0 : Math.Clamp(Percent, 0, 100);

        // Width is only touched when the track size changes (layout); the per-tick progress update
        // rides the ScaleTransform (render only) so the album view no longer re-lays out 100x/s.
        // NOTE: Width starts as NaN ("Auto"), so NaN must be treated as "needs a value" - comparing
        // with > alone left the fill at auto (zero) width and the progress bar looked empty.
        if (double.IsNaN(Fill.Width) || Math.Abs(Fill.Width - available) > 0.5)
            Fill.Width = available;

        FillScale.ScaleX = percent / 100.0;
    }

    private double PercentAt(Point position)
    {
        double available = Root.ActualWidth;
        if (available <= 0)
            return 0;

        return Math.Clamp(position.X / available * 100.0, 0, 100);
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!CanSeek)
            return;

        _dragging = true;
        Root.CaptureMouse();
        Execute(PreviewCommand, PercentAt(e.GetPosition(Root)));
        e.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || e.LeftButton != MouseButtonState.Pressed)
            return;

        Execute(PreviewCommand, PercentAt(e.GetPosition(Root)));
        e.Handled = true;
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging)
            return;

        _dragging = false;
        if (Root.IsMouseCaptured)
            Root.ReleaseMouseCapture();

        Execute(SeekCommand, PercentAt(e.GetPosition(Root)));
        e.Handled = true;
    }

    private static void Execute(ICommand? command, double percent)
    {
        if (command is not null && command.CanExecute(percent))
            command.Execute(percent);
    }
}
