using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Windows;
using SasSelector.App.Interop;
using SasSelector.App.Views;
using SasSelector.Core.Models;
using SasSelector.Core.Services;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace SasSelector.App.Services;

public enum NotificationCategory
{
    UiAction,
    Shortcut,
    Connection,
    AutomationOrProfile,
    ExplicitChainQuery
}

public interface INotificationService
{
    void InitializeShellIdentity();
    void Show(NotificationCategory category, string title, string body, bool isError = false);
    void ShowChainStatus(DeviceState? state, ConnectionStatus connectionStatus, PortAliases aliases, NotificationOptions? overrideOptions = null);
}

public sealed class NotificationService : INotificationService, IDisposable
{
    private const string AppUserModelId = "HiFiDigi.SasSelector.Desktop";

    private readonly IConfigService _configService;
    private readonly IWindowsAudioController _audioController;
    private readonly SoundChainEngine _chainEngine;
    private NotificationOverlayWindow? _overlayWindow;
    private bool _shellShortcutEnsured;

    public NotificationService(
        IConfigService configService,
        IWindowsAudioController audioController,
        SoundChainEngine chainEngine)
    {
        _configService = configService;
        _audioController = audioController;
        _chainEngine = chainEngine;
    }

    public void InitializeShellIdentity()
    {
        try
        {
            Win32WindowStyles.SetCurrentProcessExplicitAppUserModelID(AppUserModelId);
            EnsureStartMenuToastShortcut();
        }
        catch
        {
            // Non-fatal: Custom OSD remains fully functional even if Start Menu shortcut fails
        }
    }

    public void Show(NotificationCategory category, string title, string body, bool isError = false)
    {
        var opts = _configService.Current.Notifications;
        if (!ShouldDisplay(category, opts))
            return;

        DispatchShow(title, body, chainRows: null, opts, isError);
    }

    /// <summary>
    /// Chain status label. Ports without a real alias ("미사용" or blank) are annotated for clarity.
    /// </summary>
    private static string FormatStatusPort(PortAliases aliases, PortKind kind, int index, bool isSubwooferLocked = false)
    {
        var text = PortAliasHelper.FormatDisplay(aliases, kind, index, isSubwooferLocked);
        return PortAliasHelper.IsSlotUsed(aliases, kind, index) ? text : $"{text} (미사용)";
    }

    public void ShowChainStatus(DeviceState? state, ConnectionStatus connectionStatus, PortAliases aliases, NotificationOptions? overrideOptions = null)
    {
        var opts = overrideOptions ?? _configService.Current.Notifications;
        var rows = new List<OverlayChainRow>(7);

        if (opts.ShowPlaybackInStatus)
        {
            rows.Add(new("PLAYBACK", GetCurrentPlaybackName()));
        }

        if (opts.ShowProfileInStatus)
        {
            rows.Add(new("PROFILE", GetActiveProfileName()));
        }

        if (connectionStatus == ConnectionStatus.Offline || state is null)
        {
            DispatchShow(
                "S.A.S SELECTOR · 연결 안 됨 (오프라인)",
                rows.Count == 0 ? "연결 안 됨 (오프라인)" : null,
                rows.Count > 0 ? rows : null,
                opts,
                isError: true);
            return;
        }

        if (!state.IsPoweredOn)
        {
            DispatchShow(
                "S.A.S SELECTOR · POWER OFF",
                rows.Count == 0 ? "POWER OFF (전원 꺼짐)" : null,
                rows.Count > 0 ? rows : null,
                opts,
                isError: false);
            return;
        }

        string modeLabel = state.Mode switch
        {
            OperatingMode.Compare => "COMPARE",
            OperatingMode.Test => "TEST",
            OperatingMode.Bypass => "BYPASS",
            _ => "SELECT"
        };

        if (opts.ShowSourceInStatus)
        {
            rows.Add(new("SOURCE", FormatStatusPort(aliases, PortKind.Source, state.SourceIndex)));
        }

        if (opts.ShowAmpInStatus)
        {
            rows.Add(new("AMP", FormatStatusPort(aliases, PortKind.Amp, state.AmpIndex)));
        }

        if (opts.ShowSpeakerInStatus)
        {
            rows.Add(new("SPEAKER", FormatStatusPort(
                aliases,
                PortKind.Speaker,
                state.SpeakerIndex,
                state.IsV333 && state.IsSubwooferOn && state.SpeakerIndex > 1)));
        }

        if (opts.ShowSubwooferInStatus && state.IsV333)
        {
            rows.Add(new("SUBWOOFER", state.IsSubwooferOn ? "ON (Spk C [SUB])" : "OFF"));
        }

        if (opts.ShowDisplayInStatus)
        {
            rows.Add(new("DISPLAY", state.Display switch
            {
                DisplayMode.Fft => "FFT",
                DisplayMode.Vu1 => "VU 1",
                DisplayMode.Vu2 => "VU 2",
                DisplayMode.Vu3 => "VU 3",
                DisplayMode.Vu4 => "VU 4",
                DisplayMode.None => "NONE",
                DisplayMode.TestText => "1kHz TXT",
                _ => state.Display.ToString()
            }));
        }

        DispatchShow(
            $"현재 S.A.S 체인 · {modeLabel} · POWER ON",
            rows.Count == 0 ? "표시할 알림 항목이 선택되지 않았습니다." : null,
            rows.Count > 0 ? rows : null,
            opts,
            isError: false);
    }

    private string GetCurrentPlaybackName()
    {
        try
        {
            var defId = _audioController.GetDefaultDeviceId(true, AudioEndpointRole.Multimedia);
            var endpoints = _audioController.GetPlaybackEndpoints();
            var match = !string.IsNullOrWhiteSpace(defId)
                ? endpoints.FirstOrDefault(e => string.Equals(e.Id, defId, StringComparison.OrdinalIgnoreCase))
                : endpoints.FirstOrDefault(e => e.IsDefaultMultimedia);
            return match?.FriendlyName ?? "장치 없음";
        }
        catch
        {
            return "확인 불가";
        }
    }

    private string GetActiveProfileName()
    {
        if (_chainEngine.ActiveProfileId is Guid pid)
        {
            var found = _configService.Current.Profiles.FirstOrDefault(p => p.Id == pid);
            if (found is not null)
                return found.Name;
        }
        return "직접 선택 (프로필 없음)";
    }

    private static bool ShouldDisplay(NotificationCategory category, NotificationOptions opts)
    {
        if (category == NotificationCategory.ExplicitChainQuery)
            return true;

        if (!opts.Enabled)
            return false;

        return category switch
        {
            NotificationCategory.UiAction => opts.NotifyOnUiAction,
            NotificationCategory.Shortcut => opts.NotifyOnShortcut,
            NotificationCategory.Connection => opts.NotifyOnConnectionOrDiscovery,
            NotificationCategory.AutomationOrProfile => opts.NotifyOnAutomationOrProfile,
            _ => true
        };
    }

    private void DispatchShow(
        string title,
        string? body,
        IReadOnlyList<OverlayChainRow>? chainRows,
        NotificationOptions opts,
        bool isError)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
            return;

        dispatcher.BeginInvoke(() =>
        {
            if (opts.Style == NotificationStyle.WindowsDefault)
            {
                ShowWindowsToast(title, body, chainRows);
            }
            else
            {
                _overlayWindow ??= new NotificationOverlayWindow();
                _overlayWindow.ShowMessage(title, body, chainRows, opts.Style, opts.DurationMs, isError);
            }
        });
    }

    private void ShowWindowsToast(string title, string? body, IReadOnlyList<OverlayChainRow>? chainRows)
    {
        try
        {
            EnsureStartMenuToastShortcut();
            var sb = new StringBuilder();
            sb.Append("<toast><visual><binding template='ToastGeneric'>");
            sb.Append($"<text>{SecurityElement.Escape(title)}</text>");

            if (!string.IsNullOrWhiteSpace(body))
            {
                sb.Append($"<text>{SecurityElement.Escape(body)}</text>");
            }

            if (chainRows is { Count: > 0 })
            {
                if (chainRows.Count <= 4)
                {
                    foreach (var row in chainRows)
                    {
                        sb.Append($"<text>{SecurityElement.Escape($"{row.Label}: {row.Value}")}</text>");
                    }
                }
                else
                {
                    // Combine pairs so all selected fields fit within Toast 4-line display budget
                    for (int i = 0; i < chainRows.Count && i < 8; i += 2)
                    {
                        var line = i + 1 < chainRows.Count
                            ? $"{chainRows[i].Label}: {chainRows[i].Value}  ·  {chainRows[i + 1].Label}: {chainRows[i + 1].Value}"
                            : $"{chainRows[i].Label}: {chainRows[i].Value}";
                        sb.Append($"<text>{SecurityElement.Escape(line)}</text>");
                    }
                }
            }

            sb.Append("</binding></visual></toast>");

            var xml = new XmlDocument();
            xml.LoadXml(sb.ToString());
            var toast = new ToastNotification(xml);
            ToastNotificationManager.CreateToastNotifier(AppUserModelId).Show(toast);
        }
        catch
        {
            // Fallback silently to Top-Right custom OSD if OS toast is disabled by policy
            _overlayWindow ??= new NotificationOverlayWindow();
            _overlayWindow.ShowMessage(title, body, chainRows, NotificationStyle.CustomTopRight, _configService.Current.Notifications.DurationMs);
        }
    }

    private void EnsureStartMenuToastShortcut()
    {
        if (_shellShortcutEnsured)
            return;

        _shellShortcutEnsured = true;
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
            return;

        var startMenu = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        var shortcutPath = Path.Combine(startMenu, "S.A.S Selector.lnk");
        if (File.Exists(shortcutPath))
            return;

        var shellLink = (IShellLinkW)new CShellLink();
        shellLink.SetPath(exePath);
        shellLink.SetArguments(string.Empty);

        var propertyStore = (IPropertyStore)shellLink;
        var pv = PropVariant.FromString(AppUserModelId);
        try
        {
            var key = new PropertyKey(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5); // System.AppUserModel.ID
            propertyStore.SetValue(ref key, ref pv);
            propertyStore.Commit();
        }
        finally
        {
            PropVariantClear(ref pv);
        }

        var persistFile = (IPersistFile)shellLink;
        persistFile.Save(shortcutPath, true);
    }

    public void Dispose()
    {
        Application.Current?.Dispatcher.BeginInvoke(() => _overlayWindow?.Close());
    }

    #region Shell Shortcut COM Interop for Toast AUMID
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class CShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    private interface IPropertyStore
    {
        void GetCount(out uint cProps);
        void GetAt(uint iProp, out PropertyKey pkey);
        void GetValue(ref PropertyKey key, out PropVariant pv);
        void SetValue(ref PropertyKey key, ref PropVariant pv);
        void Commit();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly struct PropertyKey(Guid fmtid, uint pid)
    {
        public readonly Guid fmtid = fmtid;
        public readonly uint pid = pid;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pwszVal;

        public static PropVariant FromString(string value) => new()
        {
            vt = 31, // VT_LPWSTR
            pwszVal = Marshal.StringToCoTaskMemUni(value)
        };
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);
    #endregion
}
