using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SasSelector.App.Services;
using SasSelector.Core.Models;
using SasSelector.Core.Services;

namespace SasSelector.App.Views;

public sealed record TriggerKindChoice(EventTriggerKind Kind, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record PortKindChoice(PortKind Kind, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record ActionKindChoice(EventActionKind Kind, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record ActionTargetChoice(object? Value, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed class EditableActionRow
{
    public required EventActionItem Model { get; init; }
    public required string DisplayText { get; init; }
}

public partial class EventRuleEditorWindow : Window
{
    private readonly Guid _ruleId;
    private readonly IReadOnlyList<SoundChainProfile> _profiles;
    private readonly IReadOnlyList<AudioEndpointInfo> _playbackDevices;
    private readonly PortAliases _aliases;
    private readonly bool _isDeviceSubwooferOn;
    private readonly ObservableCollection<EditableActionRow> _actions = [];

    public EventRuleEditorWindow(
        EventTriggerRule? existing,
        IReadOnlyList<SoundChainProfile> profiles,
        IReadOnlyList<AudioEndpointInfo> playbackDevices,
        PortAliases aliases,
        bool isDeviceSubwooferOn)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeService.ApplyWindowChrome(this);

        _ruleId = existing?.Id ?? Guid.NewGuid();
        _profiles = profiles;
        _playbackDevices = playbackDevices;
        _aliases = aliases;
        _isDeviceSubwooferOn = isDeviceSubwooferOn;

        RuleNameBox.Text = existing?.Name ?? string.Empty;
        EnabledCheck.IsChecked = existing?.Enabled ?? true;

        var triggerKinds = new List<TriggerKindChoice>
        {
            new(EventTriggerKind.AppLaunched, "앱 실행 시 (Process Start)"),
            new(EventTriggerKind.AppFocused, "앱 포커스 시 (Foreground Window)"),
            new(EventTriggerKind.WindowsPlaybackChanged, "Windows 기본 재생 장치 변경 시"),
            new(EventTriggerKind.SasHardwareSwitched, "S.A.S 하드웨어 전환 시 (Cascade)")
        };
        TriggerKindCombo.ItemsSource = triggerKinds;
        TriggerKindCombo.SelectedItem = triggerKinds.First(t => t.Kind == (existing?.TriggerKind ?? EventTriggerKind.AppLaunched));

        AppExeBox.Text = existing?.AppExecutable ?? string.Empty;
        RestoreCheck.IsChecked = existing?.RestoreOnAppExit ?? false;

        var pbChoices = playbackDevices.Select(ep => new AudioChoice(ep.Id, ep.FriendlyName)).ToList();
        if (!string.IsNullOrWhiteSpace(existing?.TargetDeviceId) &&
            !pbChoices.Any(x => string.Equals(x.Id, existing.TargetDeviceId, StringComparison.OrdinalIgnoreCase)))
        {
            var cleanName = AudioDeviceNameHelper.StripMissingSuffix(existing.TargetDeviceName);
            pbChoices.Add(new AudioChoice(
                existing.TargetDeviceId,
                string.IsNullOrWhiteSpace(cleanName) ? existing.TargetDeviceId : cleanName,
                IsMissing: true));
        }
        CondPlaybackCombo.ItemsSource = pbChoices;
        CondPlaybackCombo.SelectedItem = pbChoices.FirstOrDefault(x => string.Equals(x.Id, existing?.TargetDeviceId, StringComparison.OrdinalIgnoreCase))
                                         ?? pbChoices.FirstOrDefault();

        var portKinds = new List<PortKindChoice>
        {
            new(PortKind.Source, "Source"),
            new(PortKind.Amp, "Amp"),
            new(PortKind.Speaker, "Speaker")
        };
        CondSasPortKindCombo.ItemsSource = portKinds;
        CondSasPortKindCombo.SelectedItem = portKinds.First(x => x.Kind == (existing?.SasPortKind ?? PortKind.Source));
        PopulateConditionSasSlots(existing?.SasPortIndex ?? 0);

        var actionKinds = new List<ActionKindChoice>
        {
            new(EventActionKind.ApplyProfile, "Sound Chain Profile 실행"),
            new(EventActionKind.SasPower, "S.A.S 전원 제어"),
            new(EventActionKind.SasSource, "S.A.S Source 전환"),
            new(EventActionKind.SasAmp, "S.A.S Amp 전환"),
            new(EventActionKind.SasSpeaker, "S.A.S Speaker 전환"),
            new(EventActionKind.SasSubwoofer, "S.A.S Subwoofer 제어"),
            new(EventActionKind.SwitchWindowsPlayback, "Windows 재생 장치 전환")
        };
        ActionKindCombo.ItemsSource = actionKinds;
        ActionKindCombo.SelectedIndex = 0;

        if (existing is not null)
        {
            foreach (var act in existing.Actions)
            {
                var copy = act.Clone();
                _actions.Add(new EditableActionRow
                {
                    Model = copy,
                    DisplayText = copy.FormatDescription(_profiles, _aliases)
                });
            }
        }
        ActionsList.ItemsSource = _actions;

        UpdateConditionPanels();
        PopulateActionTargets();
    }

    public EventTriggerRule? ResultRule { get; private set; }

    private void TriggerKindCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateConditionPanels();

    private void UpdateConditionPanels()
    {
        if (TriggerKindCombo.SelectedItem is not TriggerKindChoice choice)
            return;

        AppConditionPanel.Visibility = choice.Kind is EventTriggerKind.AppLaunched or EventTriggerKind.AppFocused
            ? Visibility.Visible : Visibility.Collapsed;
        PlaybackConditionPanel.Visibility = choice.Kind == EventTriggerKind.WindowsPlaybackChanged
            ? Visibility.Visible : Visibility.Collapsed;
        SasConditionPanel.Visibility = choice.Kind == EventTriggerKind.SasHardwareSwitched
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CondSasPortKindCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => PopulateConditionSasSlots(0);

    private void PopulateConditionSasSlots(int selectIndex)
    {
        if (CondSasPortKindCombo.SelectedItem is not PortKindChoice kindChoice)
            return;

        bool excludeChannel3 = _isDeviceSubwooferOn && kindChoice.Kind is PortKind.Speaker;
        int count = excludeChannel3 ? 2 : PortAliases.SlotCount;
        var slots = new List<IntChoice>();
        for (int i = 0; i < count; i++)
        {
            // Unused ports (blank alias or "미사용") cannot trigger S.A.S hardware switches.
            if (!PortAliasHelper.IsSlotUsed(_aliases, kindChoice.Kind, i))
                continue;

            slots.Add(new IntChoice(i, PortAliasHelper.FormatDisplay(_aliases, kindChoice.Kind, i)));
        }
        CondSasSlotCombo.ItemsSource = slots;
        CondSasSlotCombo.SelectedItem = slots.FirstOrDefault(s => s.Value == selectIndex) ?? slots.FirstOrDefault();
    }

    private void ActionKindCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => PopulateActionTargets();

    private void PopulateActionTargets()
    {
        if (ActionKindCombo.SelectedItem is not ActionKindChoice kindChoice)
            return;

        // Subwoofer mode locks SPK C only: Amp keeps all channels, Speaker skips channel 3.
        int maxAmpSlots = PortAliases.SlotCount;
        int maxSpeakerSlots = _isDeviceSubwooferOn ? 2 : PortAliases.SlotCount;
        var items = new List<ActionTargetChoice>();
        switch (kindChoice.Kind)
        {
            case EventActionKind.ApplyProfile:
                foreach (var p in _profiles)
                    items.Add(new ActionTargetChoice(p.Id, p.Name));
                break;

            case EventActionKind.SasPower:
                items.Add(new ActionTargetChoice(1, "전원 켜기 (ON)"));
                items.Add(new ActionTargetChoice(0, "전원 끄기 (OFF)"));
                items.Add(new ActionTargetChoice(2, "전원 토글"));
                break;

            case EventActionKind.SasSource:
                for (int i = 0; i < PortAliases.SlotCount; i++)
                {
                    if (!PortAliasHelper.IsSlotUsed(_aliases, PortKind.Source, i))
                        continue;
                    items.Add(new ActionTargetChoice(i, PortAliasHelper.FormatDisplay(_aliases, PortKind.Source, i)));
                }
                break;

            case EventActionKind.SasAmp:
                for (int i = 0; i < maxAmpSlots; i++)
                {
                    if (!PortAliasHelper.IsSlotUsed(_aliases, PortKind.Amp, i))
                        continue;
                    items.Add(new ActionTargetChoice(i, PortAliasHelper.FormatDisplay(_aliases, PortKind.Amp, i)));
                }
                break;

            case EventActionKind.SasSpeaker:
                for (int i = 0; i < maxSpeakerSlots; i++)
                {
                    if (!PortAliasHelper.IsSlotUsed(_aliases, PortKind.Speaker, i))
                        continue;
                    items.Add(new ActionTargetChoice(i, PortAliasHelper.FormatDisplay(_aliases, PortKind.Speaker, i)));
                }
                break;

            case EventActionKind.SasSubwoofer:
                items.Add(new ActionTargetChoice(1, "Subwoofer 켜기 (ON)"));
                items.Add(new ActionTargetChoice(0, "Subwoofer 끄기 (OFF)"));
                break;

            case EventActionKind.SwitchWindowsPlayback:
                foreach (var ep in _playbackDevices)
                    items.Add(new ActionTargetChoice(ep, ep.FriendlyName));
                break;
        }

        ActionTargetCombo.ItemsSource = items;
        if (items.Count > 0) ActionTargetCombo.SelectedIndex = 0;
    }

    private void BrowseApp_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "실행 파일 (*.exe)|*.exe|모든 파일 (*.*)|*.*",
            Title = "트리거 대상 애플리케이션 선택"
        };
        if (dlg.ShowDialog(this) == true)
        {
            AppExeBox.Text = Path.GetFileName(dlg.FileName);
        }
    }

    private void AddAction_Click(object sender, RoutedEventArgs e)
    {
        if (ActionKindCombo.SelectedItem is not ActionKindChoice kindChoice ||
            ActionTargetCombo.SelectedItem is not ActionTargetChoice targetChoice)
        {
            return;
        }

        var item = new EventActionItem { Kind = kindChoice.Kind };
        switch (kindChoice.Kind)
        {
            case EventActionKind.ApplyProfile when targetChoice.Value is Guid pid:
                item.ProfileId = pid;
                break;
            case EventActionKind.SwitchWindowsPlayback when targetChoice.Value is AudioEndpointInfo ep:
                item.DeviceId = ep.Id;
                item.DeviceName = ep.FriendlyName;
                break;
            case EventActionKind.SasPower or EventActionKind.SasSource or EventActionKind.SasAmp or EventActionKind.SasSpeaker or EventActionKind.SasSubwoofer
                when targetChoice.Value is int v:
                item.IntValue = v;
                break;
        }

        _actions.Add(new EditableActionRow
        {
            Model = item,
            DisplayText = item.FormatDescription(_profiles, _aliases)
        });
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: EditableActionRow row })
        {
            int idx = _actions.IndexOf(row);
            if (idx > 0) _actions.Move(idx, idx - 1);
        }
    }

    private void MoveDown_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: EditableActionRow row })
        {
            int idx = _actions.IndexOf(row);
            if (idx >= 0 && idx < _actions.Count - 1) _actions.Move(idx, idx + 1);
        }
    }

    private void RemoveAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: EditableActionRow row })
            _actions.Remove(row);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (TriggerKindCombo.SelectedItem is not TriggerKindChoice kindChoice)
            return;

        if (_actions.Count == 0)
        {
            MessageBox.Show(this, "실행할 액션을 1개 이상 추가하세요.", "입력 확인", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var rule = new EventTriggerRule
        {
            Id = _ruleId,
            Name = RuleNameBox.Text.Trim(),
            Enabled = EnabledCheck.IsChecked == true,
            TriggerKind = kindChoice.Kind,
            Actions = _actions.Select(a => a.Model.Clone()).ToList()
        };

        switch (kindChoice.Kind)
        {
            case EventTriggerKind.AppLaunched:
            case EventTriggerKind.AppFocused:
                var exe = AppExeBox.Text.Trim().Trim('"').Trim();
                if (string.IsNullOrWhiteSpace(exe))
                {
                    MessageBox.Show(this, "대상 앱 실행 파일명(예: Spotify.exe)을 입력하세요.", "입력 확인", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                rule.AppExecutable = exe;
                rule.RestoreOnAppExit = RestoreCheck.IsChecked == true;
                break;

            case EventTriggerKind.WindowsPlaybackChanged:
                if (CondPlaybackCombo.SelectedItem is not AudioChoice pb || string.IsNullOrWhiteSpace(pb.Id))
                {
                    MessageBox.Show(this, "감지할 Windows 재생 장치를 선택하세요.", "입력 확인", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                rule.TargetDeviceId = pb.Id;
                rule.TargetDeviceName = pb.Name;
                break;

            case EventTriggerKind.SasHardwareSwitched:
                rule.SasPortKind = (CondSasPortKindCombo.SelectedItem as PortKindChoice)?.Kind ?? PortKind.Source;
                rule.SasPortIndex = (CondSasSlotCombo.SelectedItem as IntChoice)?.Value ?? 0;
                break;
        }

        ResultRule = rule;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
