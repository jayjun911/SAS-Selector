using Microsoft.Extensions.DependencyInjection;

namespace SasSelector.Mobile;

public partial class App : Application
{
	private readonly IServiceProvider _services;

	public App(IServiceProvider services)
	{
		InitializeComponent();
		_services = services;
	}

	protected override Window CreateWindow(IActivationState? activationState)
	{
		// Shell content is built through DI (see AppShell) so the deck page gets its view model.
		// NOTE: do NOT pre-warm other pages here - inflating them competes with the deck's own first
		// measurement on the UI thread and made startup measurably worse (57s vs 24s on the Y700).
		return new Window(new AppShell(_services));
	}
}