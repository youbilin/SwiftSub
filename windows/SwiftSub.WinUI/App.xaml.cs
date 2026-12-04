using System.ComponentModel;
using System.Diagnostics;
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
    private bool _servicesShutDown;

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

        mainWindow.Closed += (_, _) => ShutdownServicesOnce();

        // Poll native Windows wakeup event to restore/activate window when a 2nd process launches.
        // Relax interval while hidden in tray so Efficiency Mode sleeps longer with fewer CPU wakeups.
        _wakeupTimer = queue.CreateTimer();
        _wakeupTimer.Interval = TimeSpan.FromMilliseconds(_launchOptions.StartMinimized ? 750 : 250);
        _wakeupTimer.Tick += (_, _) =>
        {
            if (!_servicesShutDown && _singleInstanceGuard.PollWakeup())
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

    /// <summary>
    /// Idempotently stops timers, disposes ViewModels, flushes drafts, and shuts down the Rust engine
    /// so explicit tray exit and normal window close always clean up cleanly without double-shutdown.
    /// </summary>
    public void ShutdownServicesOnce()
    {
        if (_servicesShutDown)
        {
            return;
        }

        _servicesShutDown = true;
        _wakeupTimer?.Stop();
        Services.GetRequiredService<AppAndUpdateSettingsViewModel>().Dispose();
        Services.GetRequiredService<RuleSourcesSettingsViewModel>().Dispose();
        Services.GetRequiredService<TemplatesViewModel>().Dispose();
        Services.GetRequiredService<SavedConfigEditorViewModel>().Dispose();
        Services.GetRequiredService<ConfigsLibraryViewModel>().Dispose();
        Services.GetRequiredService<GeneratorViewModel>().Dispose();
        Services.GetRequiredService<MainShellViewModel>().PrepareCloseAndShutdown();
        _singleInstanceGuard.Dispose();
    }

    /// <summary>
    /// Validates a downloaded update package inside <c>&lt;dataDir&gt;\updates\</c>,
    /// flushes state, launches the installer, and cleanly exits the current SwiftSub instance.
    /// </summary>
    public bool TryInstallDownloadedUpdateAndExit(string installerPath, out string errorMessage)
    {
        errorMessage = string.Empty;
        if (string.IsNullOrWhiteSpace(installerPath) || !File.Exists(installerPath))
        {
            errorMessage = "找不到已下载的更新安装包，请重新下载。";
            return false;
        }

        var updatesRoot = Path.GetFullPath(Path.Combine(_dataDir, "updates"))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var fullInstaller = Path.GetFullPath(installerPath);
        if (!fullInstaller.StartsWith(updatesRoot, StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = "安装包路径不在受信任的更新缓存目录内。";
            return false;
        }

        var ext = Path.GetExtension(fullInstaller);
        if (!string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(ext, ".msi", StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = "该更新包不是可直接运行的安装程序，请打开目录手动解压更新。";
            return false;
        }

        try
        {
            // Flush SQLite drafts first while keeping the engine running in case Process.Start is cancelled.
            var engine = Services.GetRequiredService<IEngineClient>();
            if (engine.IsStarted)
            {
                engine.PrepareClose();
            }

            var isInstalledBuild = File.Exists(Path.Combine(AppContext.BaseDirectory, ".installed"));
            ProcessStartInfo startInfo;
            if (string.Equals(ext, ".msi", StringComparison.OrdinalIgnoreCase))
            {
                startInfo = new ProcessStartInfo("msiexec.exe", $"/i \"{fullInstaller}\"")
                {
                    UseShellExecute = true,
                };
            }
            else
            {
                var args = isInstalledBuild
                    ? "/SP- /SILENT /NORESTART /CLOSEAPPLICATIONS"
                    : "/SP-";
                startInfo = new ProcessStartInfo(fullInstaller, args)
                {
                    UseShellExecute = true,
                };
            }

            Process.Start(startInfo);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            errorMessage = $"无法启动更新安装程序：{ex.Message}";
            return false;
        }

        _wakeupTimer?.Stop();
        _singleInstanceGuard.Dispose();
        MainWindow?.RequestExplicitExit();
        return true;
    }
}
