using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace SasSelector.App.Interop;

public static class Win32WindowStyles
{
    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_NOACTIVATE = 0x08000000;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public int dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT point, int flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO monitorInfo);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    private const int MONITOR_DEFAULTTONEAREST = 2;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOACTIVATE = 0x0010;

    [DllImport("shell32.dll", SetLastError = true)]
    public static extern int SetCurrentProcessExplicitAppUserModelID([MarshalAs(UnmanagedType.LPWStr)] string appId);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    /// <summary>
    /// Places an already shown window so that its bottom-left corner sits just above the cursor - the
    /// direction native tray menus open. The window is moved with <c>SetWindowPos</c> (physical pixels,
    /// so no DPI math is needed) and clamped into the monitor work area under the cursor.
    /// The resulting left edge and bottom edge are returned so the caller can keep them as the anchor
    /// while the content grows (see <see cref="ClampWindowToWorkArea"/>).
    /// </summary>
    /// <returns>True when the window was repositioned.</returns>
    public static bool PlaceWindowAboveCursor(Window window, int gapPx, out int anchorLeft, out int anchorBottom)
    {
        anchorLeft = 0;
        anchorBottom = 0;

        try
        {
            if (!GetCursorPos(out var cursor))
                return false;

            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var rect))
                return false;

            int width = rect.Right - rect.Left;
            int height = rect.Bottom - rect.Top;
            if (width <= 0 || height <= 0)
                return false;

            int x = cursor.X;
            int y = cursor.Y - height - gapPx;

            anchorLeft = x;
            anchorBottom = y + height;

            ClampToWorkArea(cursor, ref x, ref y, width, height);
            return SetWindowPos(hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Overload used when the caller does not need to remember the anchor.</summary>
    public static bool PlaceWindowAboveCursor(Window window) =>
        PlaceWindowAboveCursor(window, 8, out _, out _);

    /// <summary>
    /// Anchors the window to the left/bottom edge it was placed at and clamps it into the work area.
    /// Used when the tray menu content grows (sub menu expansion): SizeToContent keeps the top-left
    /// corner, which would run the menu off the bottom of the screen from the tray area.
    /// </summary>
    public static bool ClampWindowToWorkArea(Window window, int anchorLeft, int anchorBottom)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var rect))
                return false;

            int width = rect.Right - rect.Left;
            int height = rect.Bottom - rect.Top;
            if (width <= 0 || height <= 0)
                return false;

            int x = anchorLeft;
            int y = anchorBottom - height;
            var anchor = new POINT { X = anchorLeft, Y = anchorBottom };

            ClampToWorkArea(anchor, ref x, ref y, width, height);

            if (x == rect.Left && y == rect.Top)
                return true;

            return SetWindowPos(hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
        }
        catch
        {
            return false;
        }
    }

    private static void ClampToWorkArea(POINT anchor, ref int x, ref int y, int width, int height)
    {
        var monitor = MonitorFromPoint(anchor, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero)
            return;

        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info))
            return;

        if (x + width > info.rcWork.Right)
            x = Math.Max(info.rcWork.Left, info.rcWork.Right - width);
        if (y + height > info.rcWork.Bottom)
            y = Math.Max(info.rcWork.Top, info.rcWork.Bottom - height);
        if (x < info.rcWork.Left)
            x = info.rcWork.Left;
        if (y < info.rcWork.Top)
            y = info.rcWork.Top;
    }

    /// <summary>Keeps a window out of Alt+Tab / the task switcher (used by the tray menu window).</summary>
    public static void ApplyToolWindowStyle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return;

        try
        {
            int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_TOOLWINDOW);
        }
        catch
        {
        }
    }

    public static void ApplyNonActivatingOverlayStyles(IntPtr hwnd)
    {
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT);
    }

    public static void SetWindowTitleBarDarkMode(Window window, bool useDarkMode)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
                return;

            int value = useDarkMode ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref value, sizeof(int));
        }
        catch
        {
        }
    }
}
