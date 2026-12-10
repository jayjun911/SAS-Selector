using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using SasSelector.Core.Models;
using SasSelector.Core.Services;

namespace SasSelector.App.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly DeviceSyncService _syncService;
    private readonly IConfigService _configService;
    private readonly SoundChainEngine _chainEngine;
    private readonly IWindowsAudioController _audioController;

    private TaskbarIcon? _trayIcon;
    private ContextMenu? _rightClickMenu;
    private ContextMenu? _leftClickProfileMenu;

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

        _rightClickMenu = CreateStyledContextMenu();
        _leftClickProfileMenu = CreateStyledContextMenu();

        _trayIcon = new TaskbarIcon
        {
            IconSource = new BitmapImage(new Uri("pack://application:,,,/Assets/app.ico")),
            ToolTipText = "S.A.S Selector — 연결 중...",
            ContextMenu = _rightClickMenu,
            MenuActivation = PopupActivationMode.RightClick
        };

        _trayIcon.TrayLeftMouseUp += OnTrayLeftMouseUp;
        _trayIcon.TrayMouseDoubleClick += (_, _) =>
        {
            if (_leftClickProfileMenu is not null)
                _leftClickProfileMenu.IsOpen = false;
            ShowWindowRequested?.Invoke(this, EventArgs.Empty);
        };
        _trayIcon.ForceCreate(enablesEfficiencyMode: false);

        _syncService.SnapshotChanged += OnSnapshotChanged;
        _configService.ConfigChanged += OnConfigChanged;
        _chainEngine.ActiveProfileChanged += OnActiveProfileChanged;

        RefreshTrayUi(_syncService.Status, _syncService.CurrentState, _configService.Current);
    }

    private void OnTrayLeftMouseUp(object sender, RoutedEventArgs e)
    {
        if (_leftClickProfileMenu is null)
            return;

        RebuildLeftClickProfileMenu(_leftClickProfileMenu, _configService.Current);
        _leftClickProfileMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        _leftClickProfileMenu.IsOpen = true;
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
        if (_trayIcon is null || _rightClickMenu is null)
            return;

        _trayIcon.ToolTipText = BuildTooltip(status, state, cfg.PortAliases);
        RebuildRightClickMenuItems(_rightClickMenu, status, state, cfg.PortAliases);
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

    private void RebuildLeftClickProfileMenu(ContextMenu menu, AppConfig cfg)
    {
        var palette = ThemeService.GetPalette(cfg.Theme);
        ApplyMenuTheme(menu, palette);
        menu.Items.Clear();

        menu.Items.Add(CreateItem("S.A.S Selector 열기", palette, isBold: true, onClick: () =>
            ShowWindowRequested?.Invoke(this, EventArgs.Empty)));

        menu.Items.Add(new Separator());

        var header = new MenuItem
        {
            Header = new TextBlock
            {
                Text = "Sound Chain Profiles",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(palette.Muted)
            },
            IsEnabled = false
        };
        menu.Items.Add(header);

        if (cfg.Profiles.Count == 0)
        {
            menu.Items.Add(CreateItem("등록된 프로필 없음 — 설정에서 추가...", palette, onClick: () =>
                OpenSettingsRequested?.Invoke(this, EventArgs.Empty)));
        }
        else
        {
            foreach (var profile in cfg.Profiles)
            {
                var p = profile;
                bool isActive = _chainEngine.ActiveProfileId == p.Id;
                var item = CreateItem(
                    p.Name,
                    palette,
                    isChecked: isActive,
                    isBold: isActive,
                    onClick: () => _ = _chainEngine.ApplyProfileByIdAsync(p.Id, isExplicitUserOrShortcut: true));
                item.ToolTip = p.FormatSasChainSummary(cfg.PortAliases);
                menu.Items.Add(item);
            }
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(BuildWindowsPlaybackMenu(palette));
    }

    private MenuItem BuildWindowsPlaybackMenu(ThemePalette palette)
    {
        var playbackMenu = CreateParentItem("Windows Playback", palette);
        try
        {
            var endpoints = _audioController.GetPlaybackEndpoints();
            if (endpoints.Count == 0)
            {
                var empty = CreateItem("활성 재생 장치 없음", palette, onClick: () => { });
                empty.IsEnabled = false;
                playbackMenu.Items.Add(empty);
                return playbackMenu;
            }

            foreach (var ep in endpoints)
            {
                var endpoint = ep;
                playbackMenu.Items.Add(CreateItem(
                    endpoint.FriendlyName,
                    palette,
                    isChecked: endpoint.IsDefaultMultimedia,
                    isBold: endpoint.IsDefaultMultimedia,
                    onClick: () => _audioController.SetDefaultDevice(
                        endpoint.Id,
                        setMultimediaAndConsole: true,
                        setCommunications: false)));
            }
        }
        catch
        {
            var err = CreateItem("재생 장치 목록을 불러올 수 없음", palette, onClick: () => { });
            err.IsEnabled = false;
            playbackMenu.Items.Add(err);
        }

        return playbackMenu;
    }

    private void RebuildRightClickMenuItems(ContextMenu menu, ConnectionStatus status, DeviceState? state, PortAliases aliases)
    {
        var palette = ThemeService.GetPalette(_configService.Current.Theme);
        ApplyMenuTheme(menu, palette);
        menu.Items.Clear();

        menu.Items.Add(CreateItem("S.A.S Selector 열기", palette, isBold: true, onClick: () =>
            ShowWindowRequested?.Invoke(this, EventArgs.Empty)));

        menu.Items.Add(new Separator());

        bool online = status == ConnectionStatus.Online && state is not null;
        bool unlocked = online && state!.AreControlsEnabled;

        var powerText = !online
            ? "전원 전환 (오프라인)"
            : state!.IsPoweredOn ? "전원 끄기 (POWER OFF)" : "전원 켜기 (POWER ON)";

        var powerItem = CreateItem(powerText, palette, isEnabled: online && !state!.IsHardwareMenuLocked, onClick: () =>
            _ = _syncService.TogglePowerAsync());
        menu.Items.Add(powerItem);

        // Source Submenu
        int channelCount = state?.ChannelCount ?? 3;
        bool anySource = HasUsedSlot(aliases, PortKind.Source, channelCount);
        bool anyAmp = HasUsedSlot(aliases, PortKind.Amp, channelCount);
        bool anySpeaker = HasUsedSlot(aliases, PortKind.Speaker, channelCount);

        var srcMenu = CreateParentItem("Source 전환", palette, isEnabled: unlocked && !state!.IsSourceDisabled && anySource);
        for (int i = 0; i < (state?.ChannelCount ?? 3); i++)
        {
            int idx = i;
            bool used = PortAliasHelper.IsSlotUsed(aliases, PortKind.Source, idx);
            bool isSelected = state is not null && state.SourceIndex == idx && !state.IsBypassMode;
            srcMenu.Items.Add(CreateItem(
                used
                    ? PortAliasHelper.FormatDisplay(aliases, PortKind.Source, idx)
                    : $"{PortAliasHelper.FormatDisplay(aliases, PortKind.Source, idx)} (미사용)",
                palette,
                isChecked: isSelected,
                isEnabled: unlocked && !state!.IsSourceDisabled && used,
                onClick: () => _ = _syncService.SetSourceAsync(idx)));
        }
        menu.Items.Add(srcMenu);

        // Amp Submenu (Subwoofer mode locks SPK C only, so AMP 3 stays selectable)
        var ampMenu = CreateParentItem("Amp 전환", palette, isEnabled: unlocked && anyAmp);
        for (int i = 0; i < (state?.ChannelCount ?? 3); i++)
        {
            int idx = i;
            bool used = PortAliasHelper.IsSlotUsed(aliases, PortKind.Amp, idx);
            bool isSelected = state is not null && state.AmpIndex == idx;
            ampMenu.Items.Add(CreateItem(
                used
                    ? PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, idx)
                    : $"{PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, idx)} (미사용)",
                palette,
                isChecked: isSelected,
                isEnabled: unlocked && used,
                onClick: () => _ = _syncService.SetAmpAsync(idx)));
        }
        menu.Items.Add(ampMenu);

        // Speaker Submenu
        var spkMenu = CreateParentItem("Speaker 전환", palette, isEnabled: unlocked && anySpeaker);
        for (int i = 0; i < (state?.ChannelCount ?? 3); i++)
        {
            int idx = i;
            bool used = PortAliasHelper.IsSlotUsed(aliases, PortKind.Speaker, idx);
            bool subLocked = state is not null && state.IsV333 && state.IsSubwooferOn && idx > 1;
            bool isSelected = state is not null && state.SpeakerIndex == idx;
            spkMenu.Items.Add(CreateItem(
                used
                    ? PortAliasHelper.FormatDisplay(aliases, PortKind.Speaker, idx, subLocked)
                    : $"{PortAliasHelper.FormatDisplay(aliases, PortKind.Speaker, idx, subLocked)} (미사용)",
                palette,
                isChecked: isSelected,
                isEnabled: unlocked && used && !subLocked,
                onClick: () => _ = _syncService.SetSpeakerAsync(idx)));
        }
        menu.Items.Add(spkMenu);

        // Subwoofer Toggle
        if (state?.IsV333 ?? true)
        {
            bool subOn = state?.IsSubwooferOn ?? false;
            menu.Items.Add(CreateItem(
                subOn ? "Subwoofer 끄기 (현재 ON)" : "Subwoofer 켜기 (현재 OFF)",
                palette,
                isChecked: subOn,
                isEnabled: unlocked && (state?.IsV333 ?? false),
                onClick: () => _ = _syncService.SetSubwooferOnAsync(!subOn)));
        }

        // Windows Sound Tools (matching SoundSwitch quick tools)
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateItem("Windows 사운드 설정", palette, onClick: () => LaunchShell("ms-settings:sound", "")));
        menu.Items.Add(CreateItem("Playback Devices (소리 제어판)", palette, onClick: () => LaunchShell("rundll32.exe", "shell32.dll,Control_RunDLL mmsys.cpl,,0")));
        menu.Items.Add(CreateItem("Volume Mixer (볼륨 믹서)", palette, onClick: () => LaunchShell("sndvol.exe", "")));

        menu.Items.Add(new Separator());
        menu.Items.Add(CreateItem("업데이트 확인 (Check Update)...", palette, onClick: () =>
            CheckUpdatesRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(CreateItem("설정 (Settings)...", palette, onClick: () =>
            OpenSettingsRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(CreateItem("종료 (Exit)", palette, onClick: () =>
            ExitRequested?.Invoke(this, EventArgs.Empty)));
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

    private static ContextMenu CreateStyledContextMenu()
    {
        var palette = ThemeService.GetPalette(ThemeService.CurrentTheme);
        var menu = new ContextMenu { BorderThickness = new Thickness(1) };
        ApplyMenuTheme(menu, palette);
        return menu;
    }

    private static void ApplyMenuTheme(ContextMenu menu, ThemePalette palette)
    {
        menu.Background = new SolidColorBrush(palette.Card);
        menu.Foreground = new SolidColorBrush(palette.Text);
        menu.BorderBrush = new SolidColorBrush(palette.Line);
    }

    private static MenuItem CreateParentItem(string text, ThemePalette palette, bool isEnabled = true)
    {
        return new MenuItem
        {
            Header = new TextBlock { Text = text, Foreground = new SolidColorBrush(palette.Text) },
            IsEnabled = isEnabled
        };
    }

    private static MenuItem CreateItem(
        string text,
        ThemePalette palette,
        bool isChecked = false,
        bool isEnabled = true,
        bool isBold = false,
        Action? onClick = null)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontWeight = isBold ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = new SolidColorBrush(palette.Text)
        };

        var item = new MenuItem
        {
            Header = tb,
            IsChecked = isChecked,
            IsEnabled = isEnabled
        };

        if (onClick is not null)
        {
            item.Click += (_, _) => onClick();
        }
        return item;
    }

    public void Dispose()
    {
        _syncService.SnapshotChanged -= OnSnapshotChanged;
        _configService.ConfigChanged -= OnConfigChanged;
        _chainEngine.ActiveProfileChanged -= OnActiveProfileChanged;
        _trayIcon?.Dispose();
        _trayIcon = null;
    }
}
