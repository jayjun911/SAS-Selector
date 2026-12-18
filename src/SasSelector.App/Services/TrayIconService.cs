using System.Diagnostics;
using System.Windows;
using System.Windows.Media.Imaging;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using SasSelector.App.Views;
using SasSelector.Core.Models;
using SasSelector.Core.Services;

namespace SasSelector.App.Services;

public sealed class TrayIconService : IDisposable
{
    /// <summary>
    /// A tray click that just dismissed a menu must not reopen it again. Two cases land here:
    /// the final WM_LBUTTONUP of a double click arrives right after TrayMouseDoubleClick, and
    /// re-clicking the icon while a menu is open arrives right after the menu window was deactivated.
    /// Both releases are swallowed inside this window instead of relying on click timing heuristics.
    /// </summary>
    private static readonly TimeSpan ReopenSuppressWindow = TimeSpan.FromMilliseconds(300);

    private readonly DeviceSyncService _syncService;
    private readonly IConfigService _configService;
    private readonly SoundChainEngine _chainEngine;
    private readonly IWindowsAudioController _audioController;

    private TaskbarIcon? _trayIcon;
    private TrayMenuWindow? _openMenu;
    private TrayMenuKind _openMenuKind;
    private DateTime _lastMenuDismissUtc = DateTime.MinValue;
    private bool _menuOpenInProgress;

    private enum TrayMenuKind
    {
        None,
        Profiles,
        Main
    }

    public TrayIconService(
        DeviceSyncService syncService,
        IConfigService configService,
        SoundChainEngine chainEngine,
        IWindowsAudioController audioController)
    {
        _syncService = syncService;
        _configService = configService;
        _chainEngine = chainEngine;
        _audioController = audioController;
    }

    public event EventHandler? ShowWindowRequested;
    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? CheckUpdatesRequested;
    public event EventHandler? ExitRequested;

    public void Initialize()
    {
        if (_trayIcon is not null)
            return;

        _trayIcon = new TaskbarIcon
        {
            IconSource = new BitmapImage(new Uri("pack://application:,,,/Assets/app.ico")),
            ToolTipText = "S.A.S Selector — 연결 중...",

            // Menus are rendered by TrayMenuWindow, so H.NotifyIcon must never open its own
            // ContextMenu: a popup based tray menu cannot be dismissed or sub-navigated reliably
            // (handoff §8). Every click is handled explicitly below.
            MenuActivation = PopupActivationMode.None
        };

        _trayIcon.TrayLeftMouseUp += OnTrayLeftMouseUp;
        _trayIcon.TrayRightMouseUp += OnTrayRightMouseUp;
        _trayIcon.TrayMouseDoubleClick += OnTrayMouseDoubleClick;
        _trayIcon.ForceCreate(enablesEfficiencyMode: false);

        _syncService.SnapshotChanged += OnSnapshotChanged;
        _configService.ConfigChanged += OnConfigChanged;
        _chainEngine.ActiveProfileChanged += OnActiveProfileChanged;

        RefreshTrayUi(_syncService.Status, _syncService.CurrentState, _configService.Current);
    }

    /// <summary>Closes the open tray menu, if any (main window restore, hotkey toggle, application exit).</summary>
    public void CloseMenus(bool recordDismissal = true)
    {
        var menu = _openMenu;
        if (menu is null)
            return;

        _openMenu = null;
        _openMenuKind = TrayMenuKind.None;
        menu.Dismissed -= OnMenuDismissed;

        if (recordDismissal)
            _lastMenuDismissUtc = DateTime.UtcNow;

        menu.CloseMenu();
    }

    private void OnTrayLeftMouseUp(object sender, RoutedEventArgs e) => OpenMenu(TrayMenuKind.Profiles);

    private void OnTrayRightMouseUp(object sender, RoutedEventArgs e) => OpenMenu(TrayMenuKind.Main);

    private void OnTrayMouseDoubleClick(object sender, RoutedEventArgs e)
    {
        // WM_LBUTTONDBLCLK is raised before the final WM_LBUTTONUP of the double click. Closing here and
        // always stamping the dismissal keeps that release from reopening the profile menu (reported bug).
        CloseMenus(recordDismissal: false);
        _lastMenuDismissUtc = DateTime.UtcNow;
        ShowWindowRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OpenMenu(TrayMenuKind kind)
    {
        // The shell forwards tray messages with SendMessage, so a click can be dispatched re-entrantly
        // while we are still creating/showing a menu. Ignore those nested requests (the close/show
        // window path also handles them) instead of building a second window stack.
        if (_menuOpenInProgress)
            return;

        if (DateTime.UtcNow - _lastMenuDismissUtc < ReopenSuppressWindow)
            return;

        var entries = kind == TrayMenuKind.Profiles
            ? BuildProfileMenu(_configService.Current)
            : BuildMainMenu(_syncService.Status, _syncService.CurrentState, _configService.Current);

        // Swapping menus must not count as a dismissal - that would swallow the next tray click.
        CloseMenus(recordDismissal: false);

        var window = new TrayMenuWindow();
        window.Dismissed += OnMenuDismissed;
        window.SetEntries(entries);

        _openMenu = window;
        _openMenuKind = kind;

        _menuOpenInProgress = true;
        try
        {
            window.ShowAboveCursor();
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            // A tray click must never take the app (and its device automation) down: drop this instance.
            window.Dismissed -= OnMenuDismissed;
            if (ReferenceEquals(_openMenu, window))
            {
                _openMenu = null;
                _openMenuKind = TrayMenuKind.None;
                _lastMenuDismissUtc = DateTime.UtcNow;
            }
        }
        finally
        {
            _menuOpenInProgress = false;
        }
    }

    private void OnMenuDismissed(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(sender, _openMenu))
            return;

        _openMenu = null;
        _openMenuKind = TrayMenuKind.None;
        _lastMenuDismissUtc = DateTime.UtcNow;
    }

    private void OnSnapshotChanged(object? sender, SyncSnapshot snapshot)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
            RefreshTrayUi(snapshot.Status, snapshot.State, _configService.Current));
    }

    private void OnConfigChanged(object? sender, AppConfig updated)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
            RefreshTrayUi(_syncService.Status, _syncService.CurrentState, updated));
    }

    private void OnActiveProfileChanged(object? sender, Guid? activeId)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
            RefreshTrayUi(_syncService.Status, _syncService.CurrentState, _configService.Current));
    }

    private void RefreshTrayUi(ConnectionStatus status, DeviceState? state, AppConfig cfg)
    {
        if (_trayIcon is null)
            return;

        _trayIcon.ToolTipText = BuildTooltip(status, state, cfg.PortAliases);

        // Keep a menu that is currently on screen in sync (device state, aliases or profiles changed).
        if (_openMenu is not null)
        {
            var entries = _openMenuKind == TrayMenuKind.Profiles
                ? BuildProfileMenu(cfg)
                : BuildMainMenu(status, state, cfg);
            _openMenu.SetEntries(entries);
        }
    }

    private static string BuildTooltip(ConnectionStatus status, DeviceState? state, PortAliases aliases)
    {
        if (status == ConnectionStatus.Discovering)
            return "S.A.S Selector — 기기 탐색 중...";

        if (status != ConnectionStatus.Online || state is null)
            return "S.A.S Selector — 오프라인";

        if (!state.IsPoweredOn)
            return "S.A.S Selector — POWER OFF";

        var srcUsed = PortAliasHelper.IsSlotUsed(aliases, PortKind.Source, state.SourceIndex);
        var src = srcUsed
            ? PortAliasHelper.FormatDisplay(aliases, PortKind.Source, state.SourceIndex)
            : $"{PortAliasHelper.FormatDisplay(aliases, PortKind.Source, state.SourceIndex)} (미사용)";
        var ampUsed = PortAliasHelper.IsSlotUsed(aliases, PortKind.Amp, state.AmpIndex);
        var amp = ampUsed
            ? PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, state.AmpIndex)
            : $"{PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, state.AmpIndex)} (미사용)";
        bool spkSubLocked = state.IsV333 && state.IsSubwooferOn && state.SpeakerIndex > 1;
        bool spkUsed = PortAliasHelper.IsSlotUsed(aliases, PortKind.Speaker, state.SpeakerIndex);
        var spk = spkUsed
            ? PortAliasHelper.FormatDisplay(aliases, PortKind.Speaker, state.SpeakerIndex, spkSubLocked)
            : $"{PortAliasHelper.FormatDisplay(aliases, PortKind.Speaker, state.SpeakerIndex, spkSubLocked)} (미사용)";

        var text = $"S.A.S Selector (ON)\n{src} · {amp} · {spk}";
        return text.Length > 120 ? text[..120] : text;
    }

    private IReadOnlyList<TrayMenuEntry> BuildProfileMenu(AppConfig cfg)
    {
        var entries = new List<TrayMenuEntry>
        {
            TrayMenuEntry.Action("S.A.S Selector 열기", () => ShowWindowRequested?.Invoke(this, EventArgs.Empty), isBold: true),
            TrayMenuEntry.SeparatorEntry(),
            TrayMenuEntry.HeaderEntry("Sound Chain Profiles")
        };

        if (cfg.Profiles.Count == 0)
        {
            entries.Add(TrayMenuEntry.Action(
                "등록된 프로필 없음 — 설정에서 추가...",
                () => OpenSettingsRequested?.Invoke(this, EventArgs.Empty)));
        }
        else
        {
            foreach (var profile in cfg.Profiles)
            {
                var p = profile;
                bool isActive = _chainEngine.ActiveProfileId == p.Id;
                entries.Add(TrayMenuEntry.Action(
                    p.Name,
                    () => _ = _chainEngine.ApplyProfileByIdAsync(p.Id, isExplicitUserOrShortcut: true),
                    isChecked: isActive,
                    isBold: isActive,
                    toolTip: p.FormatSasChainSummary(cfg.PortAliases)));
            }
        }

        entries.Add(TrayMenuEntry.SeparatorEntry());
        entries.Add(BuildWindowsPlaybackEntry());
        return entries;
    }

    private TrayMenuEntry BuildWindowsPlaybackEntry()
    {
        var rows = new List<TrayMenuEntry>();
        try
        {
            var endpoints = _audioController.GetPlaybackEndpoints();
            if (endpoints.Count == 0)
            {
                rows.Add(TrayMenuEntry.Action("활성 재생 장치 없음", null, isEnabled: false));
            }
            else
            {
                foreach (var ep in endpoints)
                {
                    var endpoint = ep;
                    rows.Add(TrayMenuEntry.Action(
                        endpoint.FriendlyName,
                        () => _audioController.SetDefaultDevice(
                            endpoint.Id,
                            setMultimediaAndConsole: true,
                            setCommunications: false),
                        isChecked: endpoint.IsDefaultMultimedia,
                        isBold: endpoint.IsDefaultMultimedia,
                        // Keep the menu open: the check mark moves as soon as the device switches.
                        closeOnClick: false));
                }
            }
        }
        catch
        {
            rows.Add(TrayMenuEntry.Action("재생 장치 목록을 불러올 수 없음", null, isEnabled: false));
        }

        return TrayMenuEntry.Submenu("Windows Playback", rows);
    }

    /// <summary>Port label with the <c>(미사용)</c> annotation for alias-less slots (desktop policy).</summary>
    private static string FormatPortLabel(PortAliases aliases, PortKind kind, int index, bool used, bool isSubwooferLocked = false)
    {
        var text = PortAliasHelper.FormatDisplay(aliases, kind, index, isSubwooferLocked);
        return used ? text : $"{text} (미사용)";
    }

    private IReadOnlyList<TrayMenuEntry> BuildMainMenu(ConnectionStatus status, DeviceState? state, AppConfig cfg)
    {
        var aliases = cfg.PortAliases;
        var entries = new List<TrayMenuEntry>
        {
            TrayMenuEntry.Action("S.A.S Selector 열기", () => ShowWindowRequested?.Invoke(this, EventArgs.Empty), isBold: true),
            TrayMenuEntry.SeparatorEntry()
        };

        bool online = status == ConnectionStatus.Online && state is not null;
        bool unlocked = online && state!.AreControlsEnabled;

        var powerText = !online
            ? "전원 전환 (오프라인)"
            : state!.IsPoweredOn ? "전원 끄기 (POWER OFF)" : "전원 켜기 (POWER ON)";

        entries.Add(TrayMenuEntry.Action(
            powerText,
            () => _ = _syncService.TogglePowerAsync(),
            isEnabled: online && !state!.IsHardwareMenuLocked,
            closeOnClick: false));

        int channelCount = state?.ChannelCount ?? 3;
        bool anySource = HasUsedSlot(aliases, PortKind.Source, channelCount);
        bool anyAmp = HasUsedSlot(aliases, PortKind.Amp, channelCount);
        bool anySpeaker = HasUsedSlot(aliases, PortKind.Speaker, channelCount);

        var sourceRows = new List<TrayMenuEntry>();
        var ampRows = new List<TrayMenuEntry>();
        var speakerRows = new List<TrayMenuEntry>();

        for (int i = 0; i < channelCount; i++)
        {
            int idx = i;

            bool sourceUsed = PortAliasHelper.IsSlotUsed(aliases, PortKind.Source, idx);
            sourceRows.Add(TrayMenuEntry.Action(
                FormatPortLabel(aliases, PortKind.Source, idx, sourceUsed),
                () => _ = _syncService.SetSourceAsync(idx),
                isChecked: state is not null && state.SourceIndex == idx && !state.IsBypassMode,
                isEnabled: unlocked && !state!.IsSourceDisabled && sourceUsed,
                closeOnClick: false));

            // Subwoofer mode locks SPK C only, so AMP 3 stays selectable.
            bool ampUsed = PortAliasHelper.IsSlotUsed(aliases, PortKind.Amp, idx);
            ampRows.Add(TrayMenuEntry.Action(
                FormatPortLabel(aliases, PortKind.Amp, idx, ampUsed),
                () => _ = _syncService.SetAmpAsync(idx),
                isChecked: state is not null && state.AmpIndex == idx,
                isEnabled: unlocked && ampUsed,
                closeOnClick: false));

            bool speakerUsed = PortAliasHelper.IsSlotUsed(aliases, PortKind.Speaker, idx);
            bool subLocked = state is not null && state.IsV333 && state.IsSubwooferOn && idx > 1;
            speakerRows.Add(TrayMenuEntry.Action(
                FormatPortLabel(aliases, PortKind.Speaker, idx, speakerUsed, subLocked),
                () => _ = _syncService.SetSpeakerAsync(idx),
                isChecked: state is not null && state.SpeakerIndex == idx,
                isEnabled: unlocked && speakerUsed && !subLocked,
                closeOnClick: false));
        }

        entries.Add(TrayMenuEntry.Submenu("Source 전환", sourceRows, unlocked && !state!.IsSourceDisabled && anySource));
        entries.Add(TrayMenuEntry.Submenu("Amp 전환", ampRows, unlocked && anyAmp));
        entries.Add(TrayMenuEntry.Submenu("Speaker 전환", speakerRows, unlocked && anySpeaker));

        if (state?.IsV333 ?? true)
        {
            bool subOn = state?.IsSubwooferOn ?? false;
            entries.Add(TrayMenuEntry.Action(
                subOn ? "Subwoofer 끄기 (현재 ON)" : "Subwoofer 켜기 (현재 OFF)",
                () => _ = _syncService.SetSubwooferOnAsync(!subOn),
                isChecked: subOn,
                isEnabled: unlocked && (state?.IsV333 ?? false),
                closeOnClick: false));
        }

        // Windows sound tools (matching SoundSwitch quick tools)
        entries.Add(TrayMenuEntry.SeparatorEntry());
        entries.Add(TrayMenuEntry.Action("Windows 사운드 설정", () => LaunchShell("ms-settings:sound", "")));
        entries.Add(TrayMenuEntry.Action("Playback Devices (소리 제어판)", () => LaunchShell("rundll32.exe", "shell32.dll,Control_RunDLL mmsys.cpl,,0")));
        entries.Add(TrayMenuEntry.Action("Volume Mixer (볼륨 믹서)", () => LaunchShell("sndvol.exe", "")));

        // Window behaviour: keep the rack above other windows (same state as the MORE drawer button).
        entries.Add(TrayMenuEntry.SeparatorEntry());
        entries.Add(TrayMenuEntry.Action(
            $"항상 위 (Always on Top): {(cfg.AlwaysOnTop ? "ON" : "OFF")}",
            () => _configService.Update(c => c.AlwaysOnTop = !c.AlwaysOnTop),
            isChecked: cfg.AlwaysOnTop,
            toolTip: "랙 창을 다른 창 위에 고정합니다 (MORE 패널의 [항상 위]와 동일)",
            closeOnClick: false));

        entries.Add(TrayMenuEntry.SeparatorEntry());
        entries.Add(TrayMenuEntry.Action("업데이트 확인 (Check Update)...", () => CheckUpdatesRequested?.Invoke(this, EventArgs.Empty)));
        entries.Add(TrayMenuEntry.Action("설정 (Settings)...", () => OpenSettingsRequested?.Invoke(this, EventArgs.Empty)));
        entries.Add(TrayMenuEntry.Action("종료 (Exit)", () => ExitRequested?.Invoke(this, EventArgs.Empty)));

        return entries;
    }

    private static bool HasUsedSlot(PortAliases aliases, PortKind kind, int channelCount)
    {
        for (int i = 0; i < channelCount; i++)
        {
            if (PortAliasHelper.IsSlotUsed(aliases, kind, i))
                return true;
        }
        return false;
    }

    private static void LaunchShell(string fileName, string arguments)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = true
            });
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        _syncService.SnapshotChanged -= OnSnapshotChanged;
        _configService.ConfigChanged -= OnConfigChanged;
        _chainEngine.ActiveProfileChanged -= OnActiveProfileChanged;

        CloseMenus(recordDismissal: false);

        _trayIcon?.Dispose();
        _trayIcon = null;
    }
}
