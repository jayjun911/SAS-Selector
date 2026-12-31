using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using SasSelector.App.Services;
using SasSelector.App.ViewModels;
using SasSelector.App.Views;
using SasSelector.Core.Diagnostics;
using SasSelector.Core.Network;
using SasSelector.Core.Services;
using Sentry;

namespace SasSelector.App;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\SasSelectorDesktop_SingleInstance";
    private const string ShowWindowEventName = @"Local\SasSelectorDesktop_ShowWindow";

    private Mutex? _instanceMutex;
    private bool _ownsInstanceMutex;
    private EventWaitHandle? _showWindowEvent;
    private CancellationTokenSource? _ipcCts;
    private ServiceProvider? _services;
    private int _updateCheckInFlight;

    private MainWindow? _mainWindow;
    private SettingsWindow? _settingsWindow;
    private TrayIconService? _trayService;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DiagnosticsLog.Write("app", $"start v{typeof(App).Assembly.GetName().Version} args=[{string.Join(' ', e.Args)}]");

        // Global safety nets. A failed command (network hiccup) used to terminate the process with a WER
        // crash report; keep the rack alive and leave a trace in the diagnostics log instead.
        InitSentry();
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        _instanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool isFirstInstance);
        _ownsInstanceMutex = isFirstInstance;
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
        _services.GetRequiredService<ISkinService>().Initialize();

        var configService = _services.GetRequiredService<IConfigService>();
        var notificationService = _services.GetRequiredService<INotificationService>();
        var syncService = _services.GetRequiredService<DeviceSyncService>();
        var hotKeyManager = _services.GetRequiredService<IHotKeyManager>();
        var trayService = _services.GetRequiredService<TrayIconService>();
        _trayService = trayService;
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
        trayService.CheckUpdatesRequested += (_, _) => _ = CheckForUpdatesAsync(interactive: true);
        trayService.ExitRequested += (_, _) => ExitApplication();

        hotKeyManager.ToggleMainWindowRequested += (_, _) => Dispatcher.BeginInvoke(ToggleMainWindow);
        hotKeyManager.RadioShortcutRequested += (_, action) => mainVm.HandleRadioShortcut(action);

        syncService.DeviceIpRediscovered += (_, newIp) =>
            notificationService.Show(
                NotificationCategory.Connection,
                "기기 IP 자동 재연결",
                $"MAC 검색으로 새 IP({newIp})에 연결되었습니다.");

        trayService.Initialize();
        hotKeyManager.Initialize();
        syncService.Start();
        automationHost.Start();

        if (configService.Current.CheckUpdatesOnStartup)
        {
            _ = RunStartupUpdateCheckAsync();
        }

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

        // Diagnostics hook: SAS_OPEN_SETTINGS=1 opens the settings window right after startup
        // (used to verify the settings XAML on a build without touching the UI by hand).
        if (Environment.GetEnvironmentVariable("SAS_OPEN_SETTINGS") == "1")
        {
            DiagnosticsLog.Write("app", "open-settings hook: queued");
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    DiagnosticsLog.Write("app", "open-settings hook: invoking");
                    OpenSettingsWindow();
                    DiagnosticsLog.Write("app", "open-settings hook: returned");
                }
                catch (Exception ex)
                {
                    DiagnosticsLog.WriteException("app", ex);
                }
            });
        }
    }

    private void InitSentry()
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SAS-Selector");
            Directory.CreateDirectory(dir);
            string consentFile = Path.Combine(dir, "telemetry-consent.txt");
            bool consent;
            if (File.Exists(consentFile))
            {
                consent = File.ReadAllText(consentFile).Trim() == "yes";
            }
            else
            {
                consent = MessageBox.Show(
                    "앱 오류·멈춤 진단 정보를 익명으로 보내시겠습니까?\n개인 정보는 포함되지 않으며, 정상 동작 중에는 아무것도 전송되지 않습니다.",
                    "진단 정보 전송", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
                File.WriteAllText(consentFile, consent ? "yes" : "no");
            }
            if (!consent)
                return;
            SentrySdk.Init(o =>
            {
                o.Dsn = "https://19a50fc60568e394e208783607a602d5@o4512693297741824.ingest.us.sentry.io/4512693309341696";
                o.Release = $"sas-selector@{typeof(App).Assembly.GetName().Version}";
                o.SendDefaultPii = false;
                o.TracesSampleRate = 0;
            });
            StartHangWatchdog();
            if (Environment.GetEnvironmentVariable("SAS_SENTRY_TEST") == "1")
                SentrySdk.CaptureMessage("Hello Sentry (SAS-Selector test)");
        }
        catch (Exception ex)
        {
            DiagnosticsLog.WriteException("sentry", ex);
        }
    }

    private void StartHangWatchdog()
    {
        var timer = new System.Threading.Timer(_ =>
        {
            var ping = Dispatcher.BeginInvoke(() => { });
            if (ping.Wait(TimeSpan.FromSeconds(10)) != DispatcherOperationStatus.Completed)
            {
                SentrySdk.CaptureMessage("UI hang detected (dispatcher unresponsive >10s)", SentryLevel.Warning);
            }
        }, null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
        Exit += (_, _) => timer.Dispose();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        DiagnosticsLog.WriteException("crash", e.Exception);
        SentrySdk.CaptureException(e.Exception);
        e.Handled = true;   // a failed command must never close the rack
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        var ex = e.Exception.InnerExceptions.Count > 0 ? e.Exception.InnerExceptions[0] : e.Exception;
        DiagnosticsLog.WriteException("task", ex);
        SentrySdk.CaptureException(ex);
        e.SetObserved();
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            DiagnosticsLog.WriteException("domain", ex);
            SentrySdk.CaptureException(ex);
        }
    }

    private static ServiceProvider ConfigureServices(string? configFilePath = null)
    {
        var sc = new ServiceCollection();

        // An explicit path lets tools (renderprobe) run against a throwaway config instead of the
        // live %APPDATA% settings.
        sc.AddSingleton<IConfigService>(_ => new ConfigService(configFilePath));
        sc.AddSingleton<IArpProbe, WindowsArpProbe>();
        sc.AddSingleton<ISasApiClient, SasApiClient>();
        sc.AddSingleton<IMacDiscoveryService, MacDiscoveryService>();
        sc.AddSingleton<DeviceSyncService>();

        sc.AddSingleton<IWindowsAudioController, WasapiAudioService>();
        sc.AddSingleton<IMediaSessionService, MediaSessionService>();
        sc.AddSingleton<ISkinService, SkinService>();
        sc.AddSingleton<IEqualizerApoController, EqualizerApoService>();
        sc.AddSingleton<AutoPowerController>();
        sc.AddSingleton<RadioEngine>();
        sc.AddSingleton<DlnaCastService>();
        sc.AddSingleton<SoundChainEngine>();
        sc.AddSingleton<AutomationHostService>();

        sc.AddSingleton<INotificationService, NotificationService>();
        sc.AddSingleton<IHotKeyManager, HotKeyManager>();
        sc.AddSingleton<IStartupManager, StartupManager>();
        sc.AddSingleton<IUpdateService, GitHubUpdateService>();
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

    private void ShowMainWindow()
    {
        // A tray menu is a real window, so it would stay on top of the main window otherwise.
        _trayService?.CloseMenus();
        _mainWindow?.RestoreFromTray();
    }

    private void ToggleMainWindow()
    {
        if (_mainWindow is null)
            return;

        _trayService?.CloseMenus();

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

    private async Task RunStartupUpdateCheckAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            await CheckForUpdatesAsync(interactive: false);
        }
        catch
        {
        }
    }

    public async Task CheckForUpdatesAsync(bool interactive, Window? owner = null)
    {
        if (Interlocked.CompareExchange(ref _updateCheckInFlight, 1, 0) != 0)
            return;

        try
        {
            var updateService = _services?.GetService<IUpdateService>();
            if (updateService is null)
                return;

            var notificationService = _services?.GetService<INotificationService>();
            var result = await updateService.CheckForUpdatesAsync();

            var dialogOwner = ResolveVisibleOwner(owner);
            if (!result.Success)
            {
                if (interactive)
                {
                    ShowUpdateDialog(dialogOwner, result.ErrorMessage ?? "업데이트 정보를 확인하지 못했습니다.", MessageBoxImage.Warning);
                }
                return;
            }

            if (!result.HasUpdate || result.UpdateInfo is null)
            {
                if (interactive)
                {
                    ShowUpdateDialog(
                        dialogOwner,
                        $"현재 최신 버전 (v{result.CurrentVersion.ToString(3)})을 사용 중입니다.",
                        MessageBoxImage.Information);
                }
                return;
            }

            var info = result.UpdateInfo;
            bool hasInstaller = !string.IsNullOrWhiteSpace(info.InstallerDownloadUrl);
            var prompt = hasInstaller
                ? $"새 버전 {info.TagName}이(가) 출시되었습니다. (현재 버전: v{result.CurrentVersion.ToString(3)})\n\n지금 다운로드하여 자동으로 업데이트할까요?\n설치 중 앱이 종료되었다가 완료 후 자동으로 다시 실행됩니다."
                : $"새 버전 {info.TagName}이(가) 출시되었습니다. (현재 버전: v{result.CurrentVersion.ToString(3)})\n\n자동 설치 파일이 아직 등록되지 않아 GitHub 릴리즈 페이지를 엽니다. 이동할까요?";

            dialogOwner = ResolveVisibleOwner(owner);
            var choice = dialogOwner is not null
                ? MessageBox.Show(dialogOwner, prompt, "새 업데이트 확인", MessageBoxButton.YesNo, MessageBoxImage.Question)
                : MessageBox.Show(prompt, "새 업데이트 확인", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (choice != MessageBoxResult.Yes)
                return;

            if (!hasInstaller)
            {
                Process.Start(new ProcessStartInfo(info.HtmlUrl) { UseShellExecute = true });
                return;
            }

            notificationService?.Show(
                NotificationCategory.UiAction,
                "업데이트 다운로드 중...",
                $"{info.TagName} 설치 파일을 받고 있습니다.");

            var (ok, err) = await updateService.DownloadAndRunInstallerAsync(info);
            if (!ok)
            {
                ShowUpdateDialog(ResolveVisibleOwner(owner), err ?? "업데이트 설치 파일을 실행하지 못했습니다.", MessageBoxImage.Error);
                return;
            }

            ExitApplication();
        }
        finally
        {
            Interlocked.Exchange(ref _updateCheckInFlight, 0);
        }
    }

    private Window? ResolveVisibleOwner(Window? preferred)
    {
        if (preferred is { IsVisible: true })
            return preferred;
        if (_settingsWindow is { IsVisible: true })
            return _settingsWindow;
        if (_mainWindow is { IsVisible: true })
            return _mainWindow;
        return null;
    }

    private static void ShowUpdateDialog(Window? owner, string message, MessageBoxImage icon)
    {
        if (owner is not null)
            MessageBox.Show(owner, message, "업데이트 확인", MessageBoxButton.OK, icon);
        else
            MessageBox.Show(message, "업데이트 확인", MessageBoxButton.OK, icon);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        if (_mainWindow is not null)
            _mainWindow.AllowRealClose = true;

        base.OnSessionEnding(e);
    }

    internal void ExitApplication()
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
        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
        DiagnosticsLog.Write("app", "exit");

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

        // Only the first instance owns the mutex. A second instance used to crash here with
        // "ApplicationException: Object synchronization method was called from an unsynchronized block
        // of code" - i.e. launching the app while it is already in the tray produced a WER crash report.
        if (_ownsInstanceMutex)
            _instanceMutex?.ReleaseMutex();

        _instanceMutex?.Dispose();

        base.OnExit(e);
    }
}
