using System.Windows;
using SasSelector.App.Interop;
using SasSelector.Core.Models;
using SasSelector.Core.Services;

namespace SasSelector.App.Services;

public enum HotKeyRegistrationState
{
    Unassigned,
    Registered,
    DuplicateInApp,
    OsConflict
}

public interface IHotKeyManager
{
    IReadOnlyDictionary<Guid, HotKeyRegistrationState> RegistrationStates { get; }
    event EventHandler? RegistrationStatesChanged;
    event EventHandler? ToggleMainWindowRequested;
    event EventHandler<ShortcutAction>? RadioShortcutRequested;

    void Initialize();
    void ApplyBindings(IEnumerable<ShortcutBinding> bindings);
}

public sealed class HotKeyManager : IHotKeyManager, IDisposable
{
    private readonly IConfigService _configService;
    private readonly DeviceSyncService _syncService;
    private readonly SoundChainEngine _chainEngine;
    private readonly AutoPowerController _autoPowerController;
    private readonly INotificationService _notifications;
    private readonly Dictionary<int, ShortcutBinding> _idToBinding = new();
    private readonly Dictionary<Guid, HotKeyRegistrationState> _states = new();

    private Win32HotKeySink? _sink;
    private bool _isInitialized;

    public HotKeyManager(
        IConfigService configService,
        DeviceSyncService syncService,
        SoundChainEngine chainEngine,
        AutoPowerController autoPowerController,
        INotificationService notifications)
    {
        _configService = configService;
        _syncService = syncService;
        _chainEngine = chainEngine;
        _autoPowerController = autoPowerController;
        _notifications = notifications;
    }

    public IReadOnlyDictionary<Guid, HotKeyRegistrationState> RegistrationStates => _states;

    public event EventHandler? RegistrationStatesChanged;
    public event EventHandler? ToggleMainWindowRequested;
    public event EventHandler<ShortcutAction>? RadioShortcutRequested;

    public void Initialize()
    {
        if (_isInitialized)
            return;

        _isInitialized = true;
        _sink = new Win32HotKeySink();
        _sink.HotKeyPressed += OnHotKeyPressed;
        _configService.ConfigChanged += OnConfigChanged;

        ApplyBindings(_configService.Current.Shortcuts);
    }

    public void ApplyBindings(IEnumerable<ShortcutBinding> bindings)
    {
        if (_sink is null)
            return;

        _sink.UnregisterAll();
        _idToBinding.Clear();
        _states.Clear();

        var seenCombos = new HashSet<(KeyModifiers, int)>();
        int nextId = 100;

        foreach (var binding in bindings)
        {
            if (!binding.IsAssigned)
            {
                _states[binding.Id] = HotKeyRegistrationState.Unassigned;
                continue;
            }

            var combo = (binding.Modifiers, binding.VirtualKey);
            if (!seenCombos.Add(combo))
            {
                _states[binding.Id] = HotKeyRegistrationState.DuplicateInApp;
                continue;
            }

            int id = nextId++;
            if (_sink.TryRegister(id, binding.Modifiers, binding.VirtualKey))
            {
                _idToBinding[id] = binding.Clone();
                _states[binding.Id] = HotKeyRegistrationState.Registered;
            }
            else
            {
                _states[binding.Id] = HotKeyRegistrationState.OsConflict;
            }
        }

        RegistrationStatesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnConfigChanged(object? sender, AppConfig updated)
    {
        Application.Current?.Dispatcher.BeginInvoke(() => ApplyBindings(updated.Shortcuts));
    }

    private void OnHotKeyPressed(object? sender, int id)
    {
        if (!_idToBinding.TryGetValue(id, out var binding))
            return;

        if (binding.Action == ShortcutAction.ShowHideWindow)
        {
            ToggleMainWindowRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        _ = Task.Run(() => ExecuteBindingAsync(binding));
    }

    private async Task ExecuteBindingAsync(ShortcutBinding binding)
    {
        var cfg = _configService.Current;
        var aliases = cfg.PortAliases;

        if (binding.Action == ShortcutAction.ApplyProfile && binding.ProfileId is Guid profileId)
        {
            await _chainEngine.ApplyProfileByIdAsync(profileId, isExplicitUserOrShortcut: true).ConfigureAwait(false);
            return;
        }

        // Radio works regardless of device connection/power gate (playback powers
        // the S.A.S on itself); handled by MainViewModel via event.
        if (binding.Action is >= ShortcutAction.RadioPanelToggle and <= ShortcutAction.RadioPreset6)
        {
            RadioShortcutRequested?.Invoke(this, binding.Action);
            return;
        }

        if (binding.Action == ShortcutAction.ShowCurrentChain)
        {
            var fresh = await _syncService.RefreshNowAsync().ConfigureAwait(false);
            _notifications.ShowChainStatus(fresh ?? _syncService.CurrentState, _syncService.Status, aliases);
            return;
        }

        var state = _syncService.CurrentState ?? await _syncService.RefreshNowAsync().ConfigureAwait(false);
        if (state is null || _syncService.Status == ConnectionStatus.Offline)
        {
            _notifications.Show(NotificationCategory.Shortcut, "S.A.S SELECTOR", "기기에 연결되어 있지 않습니다.", isError: true);
            return;
        }

        if (state.IsHardwareMenuLocked)
        {
            _notifications.Show(NotificationCategory.Shortcut, "제어 잠금", "본체 SETTING 메뉴 사용 중입니다.", isError: true);
            return;
        }

        switch (binding.Action)
        {
            case ShortcutAction.PowerToggle:
                await _syncService.TogglePowerAsync().ConfigureAwait(false);
                if (state.IsPoweredOn)
                    _autoPowerController.NotifyManualPowerOff(cfg.AutoPower);
                _notifications.Show(
                    NotificationCategory.Shortcut,
                    "전원 전환",
                    state.IsPoweredOn ? "POWER OFF" : "POWER ON");
                return;

            case ShortcutAction.PowerOn:
                if (await _syncService.SetPowerAsync(true).ConfigureAwait(false))
                    _notifications.Show(NotificationCategory.Shortcut, "전원 켜기", "POWER ON");
                return;

            case ShortcutAction.PowerOff:
                if (await _syncService.SetPowerAsync(false).ConfigureAwait(false))
                {
                    _autoPowerController.NotifyManualPowerOff(cfg.AutoPower);
                    _notifications.Show(NotificationCategory.Shortcut, "전원 끄기", "POWER OFF");
                }
                return;
        }

        // Switching actions below require power ON
        if (!state.IsPoweredOn)
        {
            if (!cfg.AutoPowerOnViaShortcut)
            {
                _notifications.Show(NotificationCategory.Shortcut, "전원 꺼짐", "전원이 꺼져 있어 전환할 수 없습니다.", isError: true);
                return;
            }

            if (!await _syncService.SetPowerAsync(true).ConfigureAwait(false))
                return;

            state = _syncService.CurrentState ?? state;
        }

        int ch = Math.Max(1, state.ChannelCount);

        switch (binding.Action)
        {
            case ShortcutAction.Source1:
            case ShortcutAction.Source2:
            case ShortcutAction.Source3:
                await SwitchSourceAsync(binding.Action - ShortcutAction.Source1, state, aliases).ConfigureAwait(false);
                break;

            case ShortcutAction.SourceNext:
                await SwitchNextAsync(PortKind.Source, state, aliases, ch).ConfigureAwait(false);
                break;

            case ShortcutAction.Amp1:
            case ShortcutAction.Amp2:
            case ShortcutAction.Amp3:
                await SwitchAmpAsync(binding.Action - ShortcutAction.Amp1, state, aliases).ConfigureAwait(false);
                break;

            case ShortcutAction.AmpNext:
                await SwitchNextAsync(PortKind.Amp, state, aliases, ch).ConfigureAwait(false);
                break;

            case ShortcutAction.SpeakerA:
            case ShortcutAction.SpeakerB:
            case ShortcutAction.SpeakerC:
                await SwitchSpeakerAsync(binding.Action - ShortcutAction.SpeakerA, state, aliases).ConfigureAwait(false);
                break;

            case ShortcutAction.SpeakerNext:
                await SwitchNextAsync(PortKind.Speaker, state, aliases, ch).ConfigureAwait(false);
                break;

            case ShortcutAction.SubwooferToggle:
                if (!state.IsV333)
                    return;
                bool targetSub = !state.IsSubwooferOn;
                await _syncService.SetSubwooferOnAsync(targetSub).ConfigureAwait(false);
                _notifications.Show(
                    NotificationCategory.Shortcut,
                    "Subwoofer 전환",
                    targetSub ? "Subwoofer ON (Speaker C 잠금)" : "Subwoofer OFF");
                break;
        }
    }

    /// <summary>
    /// Rotates to the next selectable slot. Slots marked "미사용" (disable) and
    /// locked Speaker C (Subwoofer ON) are skipped.
    /// </summary>
    private async Task SwitchNextAsync(PortKind kind, DeviceState state, PortAliases aliases, int channelCount)
    {
        int current = kind switch
        {
            PortKind.Source => state.SourceIndex,
            PortKind.Amp => state.AmpIndex,
            _ => state.SpeakerIndex
        };

        for (int step = 1; step <= channelCount; step++)
        {
            int candidate = (current + step) % channelCount;

            if (!PortAliasHelper.IsSlotUsed(aliases, kind, candidate))
                continue;

            if (kind == PortKind.Speaker && state.IsV333 && state.IsSubwooferOn && candidate > 1)
                continue;

            switch (kind)
            {
                case PortKind.Source:
                    await SwitchSourceAsync(candidate, state, aliases).ConfigureAwait(false);
                    return;
                case PortKind.Amp:
                    await SwitchAmpAsync(candidate, state, aliases).ConfigureAwait(false);
                    return;
                default:
                    await SwitchSpeakerAsync(candidate, state, aliases).ConfigureAwait(false);
                    return;
            }
        }

        string label = kind switch
        {
            PortKind.Source => "Source",
            PortKind.Amp => "Amp",
            _ => "Speaker"
        };

        _notifications.Show(
            NotificationCategory.Shortcut,
            "전환할 포트 없음",
            $"{label} 포트가 모두 '미사용'(별칭 없음)으로 설정되어 있습니다.",
            isError: true);
    }

    private async Task SwitchSourceAsync(int targetIndex, DeviceState state, PortAliases aliases)
    {
        if (!PortAliasHelper.IsSlotUsed(aliases, PortKind.Source, targetIndex))
        {
            _notifications.Show(
                NotificationCategory.Shortcut,
                "미사용 포트",
                PortAliasHelper.GetUnusedTooltip(PortKind.Source, targetIndex),
                isError: true);
            return;
        }

        if (state.IsBypassMode)
        {
            _notifications.Show(NotificationCategory.Shortcut, "BYPASS 모드", "BYPASS 모드에서는 소스를 바꿀 수 없습니다.", isError: true);
            return;
        }

        await _syncService.SetSourceAsync(targetIndex).ConfigureAwait(false);
        _notifications.Show(
            NotificationCategory.Shortcut,
            "입력(Source) 전환",
            PortAliasHelper.FormatDisplay(aliases, PortKind.Source, targetIndex));
    }

    private async Task SwitchAmpAsync(int targetIndex, DeviceState state, PortAliases aliases)
    {
        if (!PortAliasHelper.IsSlotUsed(aliases, PortKind.Amp, targetIndex))
        {
            _notifications.Show(
                NotificationCategory.Shortcut,
                "미사용 포트",
                PortAliasHelper.GetUnusedTooltip(PortKind.Amp, targetIndex),
                isError: true);
            return;
        }

        if (state.IsAmpSlotDisabled(targetIndex))
        {
            _notifications.Show(
                NotificationCategory.Shortcut,
                "앰프 선택 불가",
                "전원이 꺼져 있거나 본체 메뉴 사용 중에는 Amp를 선택할 수 없습니다.",
                isError: true);
            return;
        }

        await _syncService.SetAmpAsync(targetIndex).ConfigureAwait(false);
        _notifications.Show(
            NotificationCategory.Shortcut,
            "앰프(Amp) 전환",
            PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, targetIndex));
    }

    private async Task SwitchSpeakerAsync(int targetIndex, DeviceState state, PortAliases aliases)
    {
        if (!PortAliasHelper.IsSlotUsed(aliases, PortKind.Speaker, targetIndex))
        {
            _notifications.Show(
                NotificationCategory.Shortcut,
                "미사용 포트",
                PortAliasHelper.GetUnusedTooltip(PortKind.Speaker, targetIndex),
                isError: true);
            return;
        }

        if (state.IsSpeakerSlotDisabled(targetIndex))
        {
            _notifications.Show(
                NotificationCategory.Shortcut,
                "스피커 선택 불가",
                "서브우퍼가 켜져 있어 Speaker C [SUB]를 선택할 수 없습니다.",
                isError: true);
            return;
        }

        await _syncService.SetSpeakerAsync(targetIndex).ConfigureAwait(false);
        _notifications.Show(
            NotificationCategory.Shortcut,
            "스피커(Speaker) 전환",
            PortAliasHelper.FormatDisplay(aliases, PortKind.Speaker, targetIndex));
    }

    public void Dispose()
    {
        _configService.ConfigChanged -= OnConfigChanged;
        if (_sink is not null)
        {
            _sink.HotKeyPressed -= OnHotKeyPressed;
            _sink.Dispose();
            _sink = null;
        }
    }
}
