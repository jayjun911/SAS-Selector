using System.Windows;
using SasSelector.Core.Models;
using SasSelector.Core.Services;

namespace SasSelector.App.Services;

/// <summary>
/// Keeps the main window resizable and remembers where/how big it was.
///
/// The rack itself never clips: it is drawn at its natural size inside a Viewbox (see MainWindow.xaml),
/// so it scales *down* to fit narrow/portrait screens and *up* to the UI-scale cap on large screens.
/// This service only deals with the window frame geometry.
/// </summary>
public static class WindowLayoutService
{
    private const double DefaultWidth = 1440;
    private const double DefaultHeight = 360;

    /// <summary>Restores the last window size/position (or centers a sensible default).</summary>
    public static void Apply(Window window, AppConfig config)
    {
        var area = SystemParameters.WorkArea;

        double width = config.WindowWidth > 100 ? config.WindowWidth : Math.Min(DefaultWidth, area.Width - 60);
        double height = config.WindowHeight > 100 ? config.WindowHeight : Math.Min(DefaultHeight, area.Height - 60);

        window.Width = Math.Clamp(width, 700, area.Width);
        window.Height = Math.Clamp(height, 220, area.Height);

        if (config.WindowLeft is double left && config.WindowTop is double top)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = Math.Clamp(left, area.Left - 50, area.Left + area.Width - 140);
            window.Top = Math.Clamp(top, area.Top - 10, area.Top + area.Height - 140);
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        if (config.WindowMaximized)
            window.WindowState = WindowState.Maximized;
    }

    /// <summary>Saves the current geometry (RestoreBounds keeps the normal size while maximized).</summary>
    public static void Save(Window window, IConfigService configService)
    {
        Rect bounds = window.RestoreBounds;
        if (bounds.IsEmpty || bounds.Width < 100 || bounds.Height < 100)
            return;

        bool maximized = window.WindowState == WindowState.Maximized;
        configService.Update(c =>
        {
            c.WindowWidth = bounds.Width;
            c.WindowHeight = bounds.Height;
            c.WindowLeft = bounds.Left;
            c.WindowTop = bounds.Top;
            c.WindowMaximized = maximized;
        });
    }

    /// <summary>Clears the saved geometry and UI scale, then re-applies the defaults immediately.</summary>
    public static void Reset(IConfigService configService)
    {
        configService.Update(c =>
        {
            c.UiScale = 1.0;
            c.WindowWidth = 0;
            c.WindowHeight = 0;
            c.WindowLeft = null;
            c.WindowTop = null;
            c.WindowMaximized = false;
        });

        if (Application.Current?.MainWindow is not { } window)
            return;

        window.WindowState = WindowState.Normal;
        Apply(window, configService.Current);
    }
}
