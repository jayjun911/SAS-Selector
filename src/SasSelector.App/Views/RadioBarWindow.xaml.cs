using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SasSelector.App.ViewModels;

namespace SasSelector.App.Views;

/// <summary>
/// Detached radio panel for a bar display (e.g. 1920x440). Same process and
/// same MainViewModel as the main window; closing it returns the panel to the
/// main window drawer.
/// </summary>
public partial class RadioBarWindow : Window
{
    private bool _dragging;

    public RadioBarWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.PropertyChanged += OnVmPropertyChanged;
        Closed += (_, _) => viewModel.PropertyChanged -= OnVmPropertyChanged;
        Loaded += (_, _) =>
        {
            PlaceOnBarMonitor();
            PositionNeedle();
        };
        SizeChanged += (_, _) => PositionNeedle();
        BarDialCanvas.SizeChanged += (_, _) => PositionNeedle();   // dial width changes when the bar window resizes
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.RadioFrequency) or nameof(MainViewModel.SelectedRackSkin))
            Dispatcher.BeginInvoke(PositionNeedle);
    }

    private double X88 => Application.Current.Resources["SkinRadioDial88X"] is double v ? v : 0.301;
    private double X108 => Application.Current.Resources["SkinRadioDial108X"] is double v ? v : 0.897;

    private const double BarVuWidth = 348;
    private double DialFaceLeftX => Application.Current.Resources["SkinRadioDialFaceLeftX"] is double v ? v : 0.00525;
    private double VuFaceLeftX => Application.Current.Resources["SkinRadioVuFaceLeftX"] is double v ? v : 0.01;

    /// <summary>Left-aligns the dial and VU glass faces (same rule as MainWindow.AlignRadioLeft).</summary>
    private void AlignRadioLeft()
    {
        if (BarDialCanvas is null || BarVuImage is null)
            return;

        double dialWidth = BarDialCanvas.ActualWidth;
        if (dialWidth <= 0)
            return;

        double left = Math.Max(0, (dialWidth * DialFaceLeftX) - (BarVuWidth * VuFaceLeftX));
        var margin = BarVuImage.Margin;
        if (Math.Abs(margin.Left - left) > 0.01)
            BarVuImage.Margin = new Thickness(left, margin.Top, margin.Right, margin.Bottom);
    }

    private void PositionNeedle()
    {
        AlignRadioLeft();
        if (DataContext is not MainViewModel vm || BarDialCanvas.ActualWidth <= 0)
            return;
        BarNeedle.Height = BarDialCanvas.ActualHeight;
        double frac = X88 + (vm.RadioFrequency - 88.0) / 20.0 * (X108 - X88);
        Canvas.SetLeft(BarNeedle, Math.Clamp(frac, 0, 1) * BarDialCanvas.ActualWidth - 1.5);
    }

    private double FrequencyFromX(double x)
    {
        double frac = x / Math.Max(1, BarDialCanvas.ActualWidth);
        double freq = 88.0 + (frac - X88) / (X108 - X88) * 20.0;
        return Math.Round(Math.Clamp(freq, 87.5, 108.0) * 10) / 10.0;
    }

    private void Dial_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragging = true;
        BarDialCanvas.CaptureMouse();
        if (DataContext is MainViewModel vm)
            vm.TuneRadioTo(FrequencyFromX(e.GetPosition(BarDialCanvas).X));
    }

    private void Dial_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragging && DataContext is MainViewModel vm)
            vm.TuneRadioTo(FrequencyFromX(e.GetPosition(BarDialCanvas).X));
    }

    private void Dial_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragging = false;
        BarDialCanvas.ReleaseMouseCapture();
    }

    private void Dial_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.TuneRadioTo(vm.RadioFrequency + (e.Delta > 0 ? 0.1 : -0.1));
        e.Handled = true;
    }

    private void Attach_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>Prefer a wide bar-aspect monitor; otherwise the widest non-primary; else primary.</summary>
    private void PlaceOnBarMonitor()
    {
        var monitors = MonitorInfo.Enumerate();
        MonitorInfo? best = null;
        foreach (var m in monitors)
        {
            double aspect = (double)m.Width / Math.Max(1, m.Height);
            if (aspect >= 3.5 && (best is null || m.Width > best.Width))
                best = m;
        }
        best ??= monitors.Count > 1 ? monitors[1] : (monitors.Count > 0 ? monitors[0] : null);
        if (best is null)
            return;

        var source = PresentationSource.FromVisual(this);
        double scale = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        Left = best.Left / scale;
        Top = best.Top / scale;
        Width = best.Width / scale;
        Height = best.Height / scale;
    }

    private sealed record MonitorInfo(int Left, int Top, int Width, int Height)
    {
        public static System.Collections.Generic.List<MonitorInfo> Enumerate()
        {
            var list = new System.Collections.Generic.List<MonitorInfo>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
                (IntPtr h, IntPtr dc, ref RECT rect, IntPtr data) =>
                {
                    list.Add(new MonitorInfo(rect.Left, rect.Top,
                        rect.Right - rect.Left, rect.Bottom - rect.Top));
                    return true;
                }, IntPtr.Zero);
            return list;
        }

        private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }
    }
}
