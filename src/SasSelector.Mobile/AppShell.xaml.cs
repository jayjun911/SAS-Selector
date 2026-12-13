namespace SasSelector.Mobile;

using Microsoft.Extensions.DependencyInjection;
using SasSelector.Mobile.Pages;

public partial class AppShell : Shell
{
	public AppShell(IServiceProvider services)
	{
		SasSelector.Mobile.Services.PerfTrace.Mark("AppShell ctor: begin");
		InitializeComponent();
		SasSelector.Mobile.Services.PerfTrace.Mark("AppShell ctor: InitializeComponent done");

		// DataTemplate(Type) is created with Activator.CreateInstance (no DI), so the root deck page is
		// built through the service provider explicitly. Shell routes already resolve via DI
		// (TypeRouteFactory -> ActivatorUtilities.GetServiceOrCreateInstance).
		RootContent.ContentTemplate = new DataTemplate(() => CreateRoot(services));
		SasSelector.Mobile.Services.PerfTrace.Mark("AppShell ctor: template set");

		Routing.RegisterRoute("settings", typeof(SettingsPage));
		Routing.RegisterRoute("profiles", typeof(ProfilesPage));
		SasSelector.Mobile.Services.PerfTrace.Mark("AppShell ctor: done");
	}

	/// <summary>
	/// Builds the deck page, but never lets a XAML/ctor exception kill the process: a startup error is
	/// shown on screen (and logged) instead of the app closing silently.
	/// </summary>
	private static Page CreateRoot(IServiceProvider services)
	{
		try
		{
			return services.GetRequiredService<ControlPage>();
		}
		catch (Exception ex)
		{
#if ANDROID
			Android.Util.Log.Error("SAS-Selector", "Deck page creation failed: " + ex);
#endif
			return BuildStartupErrorPage(ex);
		}
	}

	private static Page BuildStartupErrorPage(Exception ex) => new ContentPage
	{
		BackgroundColor = Color.FromArgb("#0A0B0D"),
		Content = new ScrollView
		{
			Content = new VerticalStackLayout
			{
				Padding = new Thickness(16, 24),
				Spacing = 10,
				Children =
				{
					new Label
					{
						Text = "S.A.S Selector — 시작 오류",
						FontSize = 16,
						FontAttributes = FontAttributes.Bold,
						TextColor = Color.FromArgb("#FF6B5A")
					},
					new Label
					{
						Text = ex.ToString(),
						FontSize = 11,
						TextColor = Color.FromArgb("#E8E6E3")
					}
				}
			}
		}
	};
}
