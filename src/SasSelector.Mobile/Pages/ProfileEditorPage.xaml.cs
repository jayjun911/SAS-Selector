using SasSelector.Core.Models;
using SasSelector.Mobile.ViewModels;

namespace SasSelector.Mobile.Pages;

public partial class ProfileEditorPage : ContentPage
{
    private readonly MobileAppViewModel _vm;
    private readonly SoundChainProfile _editing;

    public ProfileEditorPage(MobileAppViewModel vm, SoundChainProfile? existing)
    {
        InitializeComponent();
        _vm = vm;
        _editing = existing is not null ? existing.Clone() : new SoundChainProfile();

        Title = existing is not null ? "프로파일 편집" : "새 프로파일";
        NameEntry.Text = _editing.Name;

        var aliases = _vm.CurrentAliases;

        SourcePicker.ItemsSource = new List<string>
        {
            "변경 안 함",
            PortAliasHelper.FormatDisplay(aliases, PortKind.Source, 0),
            PortAliasHelper.FormatDisplay(aliases, PortKind.Source, 1),
            PortAliasHelper.FormatDisplay(aliases, PortKind.Source, 2)
        };
        SourcePicker.SelectedIndex = _editing.SasSourceIndex is int s && s is >= 0 and <= 2 ? s + 1 : 0;

        AmpPicker.ItemsSource = new List<string>
        {
            "변경 안 함",
            PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, 0),
            PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, 1),
            PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, 2)
        };
        AmpPicker.SelectedIndex = _editing.SasAmpIndex is int a && a is >= 0 and <= 2 ? a + 1 : 0;

        SpeakerPicker.ItemsSource = new List<string>
        {
            "변경 안 함",
            PortAliasHelper.FormatDisplay(aliases, PortKind.Speaker, 0),
            PortAliasHelper.FormatDisplay(aliases, PortKind.Speaker, 1),
            PortAliasHelper.FormatDisplay(aliases, PortKind.Speaker, 2)
        };
        SpeakerPicker.SelectedIndex = _editing.SasSpeakerIndex is int spk && spk is >= 0 and <= 2 ? spk + 1 : 0;

        SubwooferPicker.ItemsSource = new List<string>
        {
            "변경 안 함",
            "Subwoofer ON",
            "Subwoofer OFF"
        };
        SubwooferPicker.SelectedIndex = _editing.SasSubwoofer switch
        {
            true => 1,
            false => 2,
            _ => 0
        };
    }

    private async void OnCancelClicked(object? sender, EventArgs e)
    {
        await Navigation.PopModalAsync();
    }

    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        var name = (NameEntry.Text ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(name))
        {
            await DisplayAlertAsync("입력 확인", "프로파일 이름을 입력해주세요.", "확인");
            return;
        }

        _editing.Name = name;
        _editing.SasSourceIndex = SourcePicker.SelectedIndex > 0 ? SourcePicker.SelectedIndex - 1 : null;
        _editing.SasAmpIndex = AmpPicker.SelectedIndex > 0 ? AmpPicker.SelectedIndex - 1 : null;
        _editing.SasSpeakerIndex = SpeakerPicker.SelectedIndex > 0 ? SpeakerPicker.SelectedIndex - 1 : null;
        _editing.SasSubwoofer = SubwooferPicker.SelectedIndex switch
        {
            1 => true,
            2 => false,
            _ => null
        };

        await _vm.SaveProfileAsync(_editing);
        await Navigation.PopModalAsync();
    }
}
