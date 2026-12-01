using Microsoft.Extensions.Logging;
using SasSelector.Core.Network;
using SasSelector.Mobile.Pages;
using SasSelector.Mobile.Services;
using SasSelector.Mobile.ViewModels;
using ZXing.Net.Maui.Controls;

namespace SasSelector.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .UseBarcodeReader()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
            });

        builder.Services.AddSingleton<ISasApiClient, SasApiClient>();
        builder.Services.AddSingleton<MobileConfigService>();
        builder.Services.AddSingleton<MobileDiscoveryService>();
        builder.Services.AddSingleton<MobileChainService>();
        builder.Services.AddSingleton<MobileAppViewModel>();

        builder.Services.AddSingleton<ControlPage>();
        builder.Services.AddSingleton<ProfilesPage>();
        builder.Services.AddSingleton<SettingsPage>();

#if DEBUG
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}
