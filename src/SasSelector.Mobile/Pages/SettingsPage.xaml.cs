using SasSelector.Mobile.ViewModels;

namespace SasSelector.Mobile.Pages;

public partial class SettingsPage : ContentPage
{
    public SettingsPage(MobileAppViewModel vm)
    {
        InitializeComponent();
        BindingContext = vm;
    }
}
