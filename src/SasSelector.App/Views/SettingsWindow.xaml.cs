using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SasSelector.App.ViewModels;
using SasSelector.Core.Models;

namespace SasSelector.App.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _viewModel;

    public SettingsWindow(SettingsViewModel viewModel)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Services.ThemeService.ApplyWindowChrome(this);
        _viewModel = viewModel;
        DataContext = viewModel;
        _viewModel.CloseRequested += OnCloseRequested;
        _viewModel.CheckUpdatesRequested += OnCheckUpdatesRequested;

        _viewModel.OpenProfileEditorDialog = (existing, pb, rec, aliases, isSubOn) =>
        {
            var dlg = new ProfileEditorWindow(existing, pb, rec, aliases, isSubOn) { Owner = this };
            return dlg.ShowDialog() == true ? dlg.ResultProfile : null;
        };

        _viewModel.OpenEventRuleEditorDialog = (existing, profiles, pb, aliases, isSubOn) =>
        {
            var dlg = new EventRuleEditorWindow(existing, profiles, pb, aliases, isSubOn) { Owner = this };
            return dlg.ShowDialog() == true ? dlg.ResultRule : null;
        };

        _viewModel.OpenQrExportDialog = (payload, summary) =>
        {
            var dlg = new QrExportWindow(payload, summary) { Owner = this };
            dlg.ShowDialog();
        };
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.CloseRequested -= OnCloseRequested;
        _viewModel.CheckUpdatesRequested -= OnCheckUpdatesRequested;
        _viewModel.OpenProfileEditorDialog = null;
        _viewModel.OpenEventRuleEditorDialog = null;
        _viewModel.OpenQrExportDialog = null;
        _viewModel.RevertUnsavedChangesIfNotSaved();
        _viewModel.Dispose();
        base.OnClosed(e);
    }

    private void OnCloseRequested(object? sender, EventArgs e) => Close();

    private void AttSlider1_OnCommit(object sender, MouseButtonEventArgs e) => _viewModel.CommitAttenuation(0);
    private void AttSlider2_OnCommit(object sender, MouseButtonEventArgs e) => _viewModel.CommitAttenuation(1);

    private void AttSlider1_OnKeyCommit(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End)
            _viewModel.CommitAttenuation(0);
    }

    private void AttSlider2_OnKeyCommit(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End)
            _viewModel.CommitAttenuation(1);
    }

    private void PendingShortcutBox_OnGotFocus(object sender, RoutedEventArgs e)
        => _viewModel.SetPendingShortcutCapture(true);

    private void PendingShortcutBox_OnLostFocus(object sender, RoutedEventArgs e)
        => _viewModel.SetPendingShortcutCapture(false);

    private void PendingShortcutBox_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        if (!TryExtractHotkey(e, out var mods, out int vk, out bool isClear, out bool isCancel))
            return;

        if (isCancel)
        {
            _viewModel.SetPendingShortcutCapture(false);
            Keyboard.ClearFocus();
            return;
        }

        if (isClear)
        {
            _viewModel.SetPendingShortcutCombo(KeyModifiers.None, 0);
            Keyboard.ClearFocus();
            return;
        }

        _viewModel.SetPendingShortcutCombo(mods, vk);
        Keyboard.ClearFocus();
    }

    private void ShortcutBox_OnGotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { Tag: ShortcutItemViewModel item })
            item.SetCapturing(true);
    }

    private void ShortcutBox_OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { Tag: ShortcutItemViewModel item })
            item.SetCapturing(false);
    }

    private void ShortcutBox_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { Tag: ShortcutItemViewModel item })
            return;

        e.Handled = true;
        if (!TryExtractHotkey(e, out var mods, out int vk, out bool isClear, out bool isCancel))
            return;

        if (isCancel)
        {
            item.SetCapturing(false);
            Keyboard.ClearFocus();
            return;
        }

        if (isClear)
        {
            item.UpdateCombo(KeyModifiers.None, 0, enabled: false);
            _viewModel.ApplyLiveShortcutsNow();
            Keyboard.ClearFocus();
            return;
        }

        item.UpdateCombo(mods, vk, enabled: true);
        _viewModel.ApplyLiveShortcutsNow();
        Keyboard.ClearFocus();
    }

    private static bool TryExtractHotkey(
        KeyEventArgs e,
        out KeyModifiers mods,
        out int vk,
        out bool isClear,
        out bool isCancel)
    {
        mods = KeyModifiers.None;
        vk = 0;
        isClear = false;
        isCancel = false;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            isCancel = true;
            return true;
        }

        if (key is Key.Back or Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
        {
            isClear = true;
            return true;
        }

        if (IsModifierKey(key))
            return false;

        vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk <= 0)
            return false;

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) mods |= KeyModifiers.Control;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) mods |= KeyModifiers.Alt;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) mods |= KeyModifiers.Shift;
        if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin)) mods |= KeyModifiers.Win;

        return true;
    }

    private static bool IsModifierKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or
        Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or
        Key.LWin or Key.RWin;

    private void ProfileList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.EditProfileCommand.CanExecute(null))
            _viewModel.EditProfileCommand.Execute(null);
    }

    // --- Profile order (drag & drop on the handle column) ---------------------
    private Point _profileDragStart;
    private ProfileRowViewModel? _profileDragCandidate;

    private void ProfileList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _profileDragStart = e.GetPosition(ProfileList);
        _profileDragCandidate = FindProfileRow(e.OriginalSource as DependencyObject);
    }

    private void ProfileList_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _profileDragCandidate is null)
            return;

        var position = e.GetPosition(ProfileList);
        if (Math.Abs(position.Y - _profileDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        DragDrop.DoDragDrop(ProfileList, _profileDragCandidate, DragDropEffects.Move);
        _profileDragCandidate = null;
    }

    private void ProfileList_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(ProfileRowViewModel)) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void ProfileList_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(ProfileRowViewModel)) is not ProfileRowViewModel dragged)
            return;

        var target = FindProfileRow(e.OriginalSource as DependencyObject);
        if (target is null)
            return;

        _viewModel.ReorderProfile(dragged, target);
        e.Handled = true;
    }

    private static ProfileRowViewModel? FindProfileRow(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ListViewItem { DataContext: ProfileRowViewModel row })
                return row;

            source = System.Windows.Media.VisualTreeHelper.GetParent(source);
        }

        return null;
    }

    private void EventRuleList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.EditEventRuleCommand.CanExecute(null))
            _viewModel.EditEventRuleCommand.Execute(null);
    }

    private void NotifStyle_WindowsDefault(object sender, RoutedEventArgs e)
        => _viewModel.NotificationStyle = NotificationStyle.WindowsDefault;

    private void NotifStyle_TopLeft(object sender, RoutedEventArgs e)
        => _viewModel.NotificationStyle = NotificationStyle.CustomTopLeft;

    private void NotifStyle_TopRight(object sender, RoutedEventArgs e)
        => _viewModel.NotificationStyle = NotificationStyle.CustomTopRight;

    private void OnCheckUpdatesRequested(object? sender, EventArgs e)
    {
        if (Application.Current is App app)
            _ = app.CheckForUpdatesAsync(interactive: true, owner: this);
    }

    private void BrowseApoConfigPath_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Equalizer APO config.txt 선택",
            Filter = "Equalizer APO Config (config.txt;*.txt)|config.txt;*.txt|모든 파일 (*.*)|*.*",
            CheckFileExists = true
        };

        if (!string.IsNullOrWhiteSpace(_viewModel.EqualizerApoConfigPath))
        {
            try
            {
                var dir = System.IO.Path.GetDirectoryName(_viewModel.EqualizerApoConfigPath);
                if (!string.IsNullOrWhiteSpace(dir) && System.IO.Directory.Exists(dir))
                    dialog.InitialDirectory = dir;
            }
            catch
            {
            }
        }

        if (dialog.ShowDialog(this) == true)
            _viewModel.EqualizerApoConfigPath = dialog.FileName;
    }
}
