using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using SwiftSub.Native;
using SwiftSub.ViewModels;
using WinRT;

namespace SwiftSub.WinUI;

/// <summary>
/// Custom process entry point (<c>DISABLE_XAML_GENERATED_MAIN</c>).
/// Resolves the active SwiftSub data directory and acquires the v1.1.0-compatible
/// single-instance mutex (<c>Local\SwiftSub-Instance-{key}</c>) BEFORE WinUI initialization.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var launchOptions = AppLaunchOptions.Parse(args);
        using var engineClient = new RustEngineClient();

        var exeDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var dataDir = launchOptions.DataDirOverride ?? engineClient.ResolveDataDir(exeDir);

        using var singleInstanceGuard = engineClient.AcquireSingleInstance(dataDir);
        if (singleInstanceGuard is null)
        {
            // Another instance owns this data directory and has already been signaled to wake up.
            return 0;
        }

        ComWrappersSupport.InitializeComWrappers();

        Application.Start(param =>
        {
            _ = param;
            var context = new DispatcherQueueSynchronizationContext(
                DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App(engineClient, singleInstanceGuard, launchOptions, dataDir);
        });

        return 0;
    }
}
