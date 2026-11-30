using System.Runtime.InteropServices;
using System.Windows.Interop;
using SasSelector.Core.Models;

namespace SasSelector.App.Interop;

public sealed class Win32HotKeySink : IDisposable
{
    public const int WM_HOTKEY = 0x0312;
    private const uint MOD_NOREPEAT = 0x4000;

    private readonly HwndSource _hwndSource;
    private readonly HashSet<int> _registeredIds = [];

    public Win32HotKeySink()
    {
        var parameters = new HwndSourceParameters("SasSelectorHotKeySink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
            ParentWindow = new IntPtr(-3) // HWND_MESSAGE
        };

        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);
    }

    public event EventHandler<int>? HotKeyPressed;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public bool TryRegister(int id, KeyModifiers modifiers, int virtualKey)
    {
        if (virtualKey <= 0)
            return false;

        uint mods = (uint)modifiers | MOD_NOREPEAT;
        if (RegisterHotKey(_hwndSource.Handle, id, mods, (uint)virtualKey))
        {
            _registeredIds.Add(id);
            return true;
        }

        return false;
    }

    public void UnregisterAll()
    {
        foreach (int id in _registeredIds)
        {
            UnregisterHotKey(_hwndSource.Handle, id);
        }
        _registeredIds.Clear();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            HotKeyPressed?.Invoke(this, id);
            handled = true;
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        UnregisterAll();
        _hwndSource.RemoveHook(WndProc);
        _hwndSource.Dispose();
    }
}
