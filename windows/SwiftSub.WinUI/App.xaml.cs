using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using SwiftSub.Native;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels;
using SwiftSub.ViewModels.Configs;
using SwiftSub.ViewModels.Generator;
using SwiftSub.ViewModels.Services;
using SwiftSub.ViewModels.Settings;
using SwiftSub.WinUI.Services;
using SwiftSub.WinUI.Shell;

namespace SwiftSub.WinUI;

public partial class App : Application
{
    public static new App Current => (App)Application.Current;

    public IServiceProvider Services { get; }
    public MainWindow? MainWindow { get; private set; }
    public WinUiThemeService ThemeService => _themeService;

    private readonly ISingleInstanceGuard _singleInstanceGuard;
    private readonly AppLaunchOptions _launchOptions;
    private readonly string _dataDir;
    private readonly WinUiDispatcherService _dispatcherService;
    private readonly WinUiFileDialogService _fileDialogService;
    private readonly WinUiThemeService _themeService;
    private DispatcherQueueTimer? _wakeupTimer;

    public App(
        IEngineClient engineClient,
        ISingleInstanceGuard singleInstanceGuard,
        AppLaunchOptions launchOptions,
        string dataDir)
    {
        ArgumentNullException.ThrowIfNull(engineClient);
        ArgumentNullException.ThrowIfNull(singleInstanceGuard);
        ArgumentNullException.ThrowIfNull(launchOptions);
        ArgumentNullException.ThrowIfNull(dataDir);

        _singleInstanceGuard = singleInstanceGuard;
        _launchOptions = launchOptions;
        _dataDir = dataDir;
        _dispatcherService = new WinUiDispatcherService();
        _fileDialogService = new WinUiFileDialogService();
        _themeService = new WinUiThemeService();

        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            try
            {
                File.AppendAllText(
                    Path.Combine(_dataDir, "winui-crash.log"),
                    $"[{DateTimeOffset.Now:O}] {e.Message}\n{e.Exception}\n");
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        };

        var services = new ServiceCollection();
        services.AddSingleton(engineClient);
        services.AddSingleton(singleInstanceGuard);
        services.AddSingleton(launchOptions);
        services.AddSingleton<IDispatcherService>(_dispatcherService);
        services.AddSingleton<IClipboardService, WinUiClipboardService>();
        services.AddSingleton<IFileDialogService>(_fileDialogService);
        services.AddSingleton<IThemeService>(_themeService);
        services.AddSingleton<MainShellViewModel>();
        services.AddSingleton<GeneratorViewModel>();
        services.AddSingleton<ConfigsLibraryViewModel>();
        services.AddSingleton<SavedConfigEditorViewModel>();
        services.AddSingleton<TemplatesViewModel>();
        services.AddSingleton<BasicDnsSettingsViewModel>();
        services.AddSingleton<RuleSourcesSettingsViewModel>();
        services.AddSingleton<AppAndUpdateSettingsViewModel>();
        services.AddSingleton<MainWindow>();
        Services = services.BuildServiceProvider();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var queue = DispatcherQueue.GetForCurrentThread();
        _dispatcherService.Attach(queue);

        var shellVm = Services.GetRequiredService<MainShellViewModel>();
        var generatorVm = Services.GetRequiredService<GeneratorViewModel>();

        var exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "swiftsub.exe");
        shellVm.StartEngine(new EngineBootOptions(
            DataDir: _dataDir,
            ExePath: exePath,
            DemoMode: _launchOptions.DemoMode,
            AppVersion: AppMetadata.Version));

        generatorVm.InitializeFromEngine();
        shellVm.SelectTab(_launchOptions.InitialTab);

        var mainWindow = Services.GetRequiredService<MainWindow>();
        MainWindow = mainWindow;

        _fileDialogService.AttachWindow(mainWindow);
        _themeService.Attach(mainWindow, mainWindow.RootElement);
        mainWindow.InitializeTrayIcon(_launchOptions.StartMinimized);
        mainWindow.NavigateToInitialTab();

        mainWindow.Closed += (_, _) =>
        {
            _wakeupTimer?.Stop();
            Services.GetRequiredService<AppAndUpdateSettingsViewModel>().Dispose();
            Services.GetRequiredService<RuleSourcesSettingsViewModel>().Dispose();
            Services.GetRequiredService<TemplatesViewModel>().Dispose();
            Services.GetRequiredService<SavedConfigEditorViewModel>().Dispose();
            Services.GetRequiredService<ConfigsLibraryViewModel>().Dispose();
            generatorVm.Dispose();
            shellVm.PrepareCloseAndShutdown();
        };

        // Poll native Windows wakeup event to restore/activate window when a 2nd process launches.
        // Relax interval while hidden in tray so Efficiency Mode sleeps longer with fewer CPU wakeups.
        _wakeupTimer = queue.CreateTimer();
        _wakeupTimer.Interval = TimeSpan.FromMilliseconds(_launchOptions.StartMinimized ? 750 : 250);
        _wakeupTimer.Tick += (_, _) =>
        {
            if (_singleInstanceGuard.PollWakeup())
            {
                mainWindow.RestoreAndActivate();
            }
        };
        mainWindow.TrayVisibilityChanged += (_, hiddenToTray) =>
        {
            if (_wakeupTimer is not null)
            {
                _wakeupTimer.Interval = TimeSpan.FromMilliseconds(hiddenToTray ? 750 : 250);
            }
        };
        _wakeupTimer.Start();

        if (_launchOptions.StartMinimized)
        {
            mainWindow.HideToTrayWithEfficiencyMode();
        }
        else
        {
            mainWindow.Activate();
        }
    }
}
