using SasSelector.Core.Models;
using SasSelector.Mobile.ViewModels;

namespace SasSelector.Mobile.Pages;

public partial class ProfileEditorPage : ContentPage
{
    private readonly MobileAppViewModel _vm;
    private readonly SoundChainProfile _editing;
    private readonly List<int?> _sourceValues;
    private readonly List<int?> _ampValues;
    private readonly List<int?> _speakerValues;

    public ProfileEditorPage(MobileAppViewModel vm, SoundChainProfile? existing)
    {
        InitializeComponent();
        _vm = vm;
        _editing = existing is not null ? existing.Clone() : new SoundChainProfile();

        Title = existing is not null ? "프로파일 편집" : "새 프로파일";
        NameEntry.Text = _editing.Name;

        var aliases = _vm.CurrentAliases;

        // Ports without a real alias ("미사용" or blank) are disabled everywhere, so they are not offered.
        _sourceValues = BuildPortValues(PortKind.Source, aliases);
        _ampValues = BuildPortValues(PortKind.Amp, aliases);
        _speakerValues = BuildPortValues(PortKind.Speaker, aliases);

        SourcePicker.ItemsSource = BuildPortLabels(PortKind.Source, aliases, _sourceValues);
        SourcePicker.SelectedIndex = Math.Max(0, _sourceValues.IndexOf(_editing.SasSourceIndex));

        AmpPicker.ItemsSource = BuildPortLabels(PortKind.Amp, aliases, _ampValues);
        AmpPicker.SelectedIndex = Math.Max(0, _ampValues.IndexOf(_editing.SasAmpIndex));

        SpeakerPicker.ItemsSource = BuildPortLabels(PortKind.Speaker, aliases, _speakerValues);
        SpeakerPicker.SelectedIndex = Math.Max(0, _speakerValues.IndexOf(_editing.SasSpeakerIndex));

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

    private static List<int?> BuildPortValues(PortKind kind, PortAliases aliases)
    {
        var values = new List<int?> { null };
        for (int i = 0; i < PortAliases.SlotCount; i++)
        {
            if (PortAliasHelper.IsSlotUsed(aliases, kind, i))
                values.Add(i);
        }
        return values;
    }

    private static List<string> BuildPortLabels(PortKind kind, PortAliases aliases, List<int?> values)
    {
        var labels = new List<string>(values.Count);
        foreach (var value in values)
        {
            labels.Add(value is int idx
                ? PortAliasHelper.FormatDisplay(aliases, kind, idx)
                : "변경 안 함");
        }
        return labels;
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
        _editing.SasSourceIndex = _sourceValues[SourcePicker.SelectedIndex];
        _editing.SasAmpIndex = _ampValues[AmpPicker.SelectedIndex];
        _editing.SasSpeakerIndex = _speakerValues[SpeakerPicker.SelectedIndex];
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
