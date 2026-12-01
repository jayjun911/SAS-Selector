using SasSelector.Mobile.ViewModels;

namespace SasSelector.Mobile.Pages;

public partial class ControlPage : ContentPage
{
    private readonly MobileAppViewModel _vm;

    public ControlPage(MobileAppViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        BindingContext = vm;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _vm.InitializeAsync();
    }

    private async void OnApplyProfileClicked(object? sender, EventArgs e)
    {
        if (sender is Button { CommandParameter: ProfileItemViewModel item })
        {
            await _vm.ApplyProfileCommand.ExecuteAsync(item);
        }
    }
}
