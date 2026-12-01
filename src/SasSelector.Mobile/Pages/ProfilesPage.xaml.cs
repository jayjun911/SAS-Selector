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

    private async void OnScanQrClicked(object? sender, EventArgs e)
    {
        var status = await Permissions.CheckStatusAsync<Permissions.Camera>();
        if (status != PermissionStatus.Granted)
        {
            status = await Permissions.RequestAsync<Permissions.Camera>();
        }

        if (status != PermissionStatus.Granted)
        {
            await DisplayAlertAsync("카메라 권한 필요", "QR 코드를 스캔하려면 카메라 접근 권한을 허용해 주세요.", "확인");
            return;
        }

        var page = new QrScannerPage(async payload =>
        {
            await _vm.ApplyImportedPayloadAsync(payload, "QR 스캔으로 설정을 가져왔습니다.");
        });

        await Navigation.PushModalAsync(new NavigationPage(page));
    }
}
