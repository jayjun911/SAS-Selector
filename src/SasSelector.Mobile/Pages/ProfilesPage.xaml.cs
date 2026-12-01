using SasSelector.Mobile.ViewModels;

namespace SasSelector.Mobile.Pages;

public partial class ProfilesPage : ContentPage
{
    private readonly MobileAppViewModel _vm;

    public ProfilesPage(MobileAppViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        BindingContext = vm;
    }

    private async void OnAddProfileClicked(object? sender, EventArgs e)
    {
        await Navigation.PushModalAsync(new NavigationPage(new ProfileEditorPage(_vm, null)));
    }

    private async void OnEditProfileClicked(object? sender, EventArgs e)
    {
        if (sender is Button { CommandParameter: ProfileItemViewModel item })
        {
            await Navigation.PushModalAsync(new NavigationPage(new ProfileEditorPage(_vm, item.Profile)));
        }
    }

    private async void OnApplyProfileClicked(object? sender, EventArgs e)
    {
        if (sender is Button { CommandParameter: ProfileItemViewModel item })
        {
            await _vm.ApplyProfileCommand.ExecuteAsync(item);
        }
    }

    private async void OnDeleteProfileClicked(object? sender, EventArgs e)
    {
        if (sender is Button { CommandParameter: ProfileItemViewModel item })
        {
            await _vm.DeleteProfileCommand.ExecuteAsync(item);
        }
    }
}
