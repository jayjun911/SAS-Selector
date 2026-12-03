using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using SasSelector.App.Services;
using SasSelector.App.ViewModels;
using SasSelector.App.Views;
using SasSelector.Core.Network;
using SasSelector.Core.Services;

namespace SasSelector.App;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\SasSelectorDesktop_SingleInstance";
    private const string ShowWindowEventName = @"Local\SasSelectorDesktop_ShowWindow";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _showWindowEvent;
    private CancellationTokenSource? _ipcCts;
    private ServiceProvider? _services;

    private MainWindow? _mainWindow;
    private SettingsWindow? _settingsWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _instanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool isFirstInstance);
        if (!isFirstInstance)
        {
            try
            {
                using var existingEvent = EventWaitHandle.OpenExisting(ShowWindowEventName);
                existingEvent.Set();
            }
            catch
            {
            }

            Shutdown(0);
            return;
        }

        _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);
        _ipcCts = new CancellationTokenSource();
        StartSecondInstanceListener(_ipcCts.Token);

        _services = ConfigureServices();

        var configService = _services.GetRequiredService<IConfigService>();
        var notificationService = _services.GetRequiredService<INotificationService>();
        var syncService = _services.GetRequiredService<DeviceSyncService>();
        var hotKeyManager = _services.GetRequiredService<IHotKeyManager>();
        var trayService = _services.GetRequiredService<TrayIconService>();
        var automationHost = _services.GetRequiredService<AutomationHostService>();
        var mainVm = _services.GetRequiredService<MainViewModel>();

        ThemeService.ApplyTheme(configService.Current.Theme);
        configService.ConfigChanged += (_, updated) =>
            Dispatcher.BeginInvoke(() => ThemeService.ApplyTheme(updated.Theme));

        notificationService.InitializeShellIdentity();

        // First-run setup: never assume hardcoded IP/hostname; prompt user for device IP & capture MAC
        if (!configService.Current.IsDeviceConfigured && !configService.Current.HasCompletedInitialSetup)
        {
            var setupWindow = _services.GetRequiredService<InitialSetupWindow>();
            setupWindow.ShowDialog();
        }

        _mainWindow = _services.GetRequiredService<MainWindow>();
        MainWindow = _mainWindow;

        mainVm.OpenSettingsRequested += (_, _) => OpenSettingsWindow();
        mainVm.MinimizeToTrayRequested += (_, _) => _mainWindow.HideToTray();

        trayService.ShowWindowRequested += (_, _) => ShowMainWindow();
        trayService.OpenSettingsRequested += (_, _) => OpenSettingsWindow();
        trayService.ExitRequested += (_, _) => ExitApplication();

        hotKeyManager.ToggleMainWindowRequested += (_, _) => Dispatcher.BeginInvoke(ToggleMainWindow);

        syncService.DeviceIpRediscovered += (_, newIp) =>
            notificationService.Show(
                NotificationCategory.Connection,
                "기기 IP 자동 재연결",
                $"MAC 검색으로 새 IP({newIp})에 연결되었습니다.");

        trayService.Initialize();
        hotKeyManager.Initialize();
        syncService.Start();
        automationHost.Start();

        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase)) ||
                              configService.Current.StartMinimizedToTray;

        if (startMinimized)
        {
            syncService.SetWindowVisible(false);
        }
        else
        {
            _mainWindow.Show();
            syncService.SetWindowVisible(true);
        }
    }

    private static ServiceProvider ConfigureServices()
    {
        var sc = new ServiceCollection();

        sc.AddSingleton<IConfigService>(_ => new ConfigService());
        sc.AddSingleton<IArpProbe, WindowsArpProbe>();
        sc.AddSingleton<ISasApiClient, SasApiClient>();
        sc.AddSingleton<IMacDiscoveryService, MacDiscoveryService>();
        sc.AddSingleton<DeviceSyncService>();

        sc.AddSingleton<IWindowsAudioController, WasapiAudioService>();
        sc.AddSingleton<IEqualizerApoController, EqualizerApoService>();
        sc.AddSingleton<AutoPowerController>();
        sc.AddSingleton<SoundChainEngine>();
        sc.AddSingleton<AutomationHostService>();

        sc.AddSingleton<INotificationService, NotificationService>();
        sc.AddSingleton<IHotKeyManager, HotKeyManager>();
        sc.AddSingleton<IStartupManager, StartupManager>();
        sc.AddSingleton<TrayIconService>();

        sc.AddSingleton<MainViewModel>();
        sc.AddTransient<SettingsViewModel>();

        sc.AddSingleton<MainWindow>();
        sc.AddTransient<SettingsWindow>();
        sc.AddTransient<InitialSetupWindow>();

        return sc.BuildServiceProvider();
    }

    private void StartSecondInstanceListener(CancellationToken ct)
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            var handles = new[] { _showWindowEvent!, ct.WaitHandle };
            while (!ct.IsCancellationRequested)
            {
                int signaled = WaitHandle.WaitAny(handles);
                if (signaled != 0)
                    break;

                Dispatcher.BeginInvoke(ShowMainWindow);
            }
        });
    }

    private void ShowMainWindow() => _mainWindow?.RestoreFromTray();

    private void ToggleMainWindow()
    {
        if (_mainWindow is null)
            return;

        if (_mainWindow.IsVisible && _mainWindow.WindowState != WindowState.Minimized)
            _mainWindow.HideToTray();
        else
            _mainWindow.RestoreFromTray();
    }

    private void OpenSettingsWindow()
    {
        if (_services is null)
            return;

        ShowMainWindow();

        if (_settingsWindow is { IsVisible: true })
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = _services.GetRequiredService<SettingsWindow>();
        _settingsWindow.Owner = _mainWindow;
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.ShowDialog();
    }

    private void ExitApplication()
    {
        if (_mainWindow is not null)
        {
            _mainWindow.AllowRealClose = true;
            _mainWindow.Close();
        }

        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _ipcCts?.Cancel();
        _ipcCts?.Dispose();
        _showWindowEvent?.Dispose();

        if (_services is not null)
        {
            try
            {
                _services.GetRequiredService<DeviceSyncService>().StopAsync().GetAwaiter().GetResult();
            }
            catch
            {
            }
            _services.Dispose();
        }

        _instanceMutex?.ReleaseMutex();
        _instanceMutex?.Dispose();

        base.OnExit(e);
    }
}
