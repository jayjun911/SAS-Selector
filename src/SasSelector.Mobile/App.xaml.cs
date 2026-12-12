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
		return new Window(new AppShell(_services));
	}
}