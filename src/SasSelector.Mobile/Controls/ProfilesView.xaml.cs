using SasSelector.Mobile.Pages;
using SasSelector.Mobile.ViewModels;

namespace SasSelector.Mobile.Controls;

/// <summary>
/// Sound-chain profiles, embedded as the second tab of <see cref="SettingsPage"/> (the deck's MORE
/// drawer PROFILES button opens settings on this tab). Lives in a ContentView so both entry points
/// share one implementation.
/// </summary>
public partial class ProfilesView : ContentView
{
    public ProfilesView()
    {
        InitializeComponent();
    }

    private MobileAppViewModel? ViewModel => BindingContext as MobileAppViewModel;

    private static Page? HostPage =>
        Shell.Current?.CurrentPage ?? Application.Current?.Windows.FirstOrDefault()?.Page;

    private static INavigation? HostNavigation =>
        Shell.Current?.Navigation ?? Application.Current?.Windows.FirstOrDefault()?.Page?.Navigation;

    private async void OnAddProfileClicked(object? sender, EventArgs e)
    {
        if (ViewModel is not { } vm || HostNavigation is not { } navigation)
            return;

        await navigation.PushModalAsync(new NavigationPage(new ProfileEditorPage(vm, null)));
    }

    private async void OnEditProfileClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: ProfileItemViewModel item })
            return;

        if (ViewModel is not { } vm || HostNavigation is not { } navigation)
            return;

        await navigation.PushModalAsync(new NavigationPage(new ProfileEditorPage(vm, item.Profile)));
    }

    private async void OnApplyProfileClicked(object? sender, EventArgs e)
    {
        if (sender is Button { CommandParameter: ProfileItemViewModel item } && ViewModel is { } vm)
            await vm.ApplyProfileCommand.ExecuteAsync(item);
    }

    private async void OnDeleteProfileClicked(object? sender, EventArgs e)
    {
        if (sender is Button { CommandParameter: ProfileItemViewModel item } && ViewModel is { } vm)
            await vm.DeleteProfileCommand.ExecuteAsync(item);
    }

    private async void OnScanQrClicked(object? sender, EventArgs e)
    {
        if (ViewModel is not { } vm || HostNavigation is not { } navigation)
            return;

        var status = await Permissions.CheckStatusAsync<Permissions.Camera>();
        if (status != PermissionStatus.Granted)
            status = await Permissions.RequestAsync<Permissions.Camera>();

        if (status != PermissionStatus.Granted)
        {
            if (HostPage is { } page)
                await page.DisplayAlertAsync("카메라 권한 필요", "QR 코드를 스캔하려면 카메라 접근 권한을 허용해 주세요.", "확인");
            return;
        }

        var scanner = new QrScannerPage(async payload =>
        {
            await vm.ApplyImportedPayloadAsync(payload, "QR 스캔으로 설정을 가져왔습니다.");
        });

        await navigation.PushModalAsync(scanner);
    }
}
