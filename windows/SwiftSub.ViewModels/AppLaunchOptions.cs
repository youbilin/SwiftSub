namespace SwiftSub.ViewModels;

/// <summary>
/// Parsed command-line launch flags compatible with SwiftSub v1.1.0 &amp; ADR-005:
/// <c>--background</c>/<c>--minimized</c>, <c>--demo</c>/<c>--design-demo</c>,
/// <c>--data-dir</c>, <c>--page=</c>, <c>--settings-tab=</c>.
/// </summary>
public sealed record AppLaunchOptions(
    bool StartMinimized,
    bool DemoMode,
    string? DataDirOverride,
    ShellTab InitialTab = ShellTab.Generator,
    int InitialSettingsTab = 0)
{
    public static AppLaunchOptions Parse(string[]? args)
    {
        if (args is null || args.Length == 0)
        {
            return new AppLaunchOptions(false, false, null);
        }

        var minimized = false;
        var demo = false;
        string? dataDir = null;
        var initialTab = ShellTab.Generator;
        var initialSettingsTab = 0;

        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase)
                || string.Equals(arg, "--background", StringComparison.OrdinalIgnoreCase))
            {
                minimized = true;
            }
            else if (string.Equals(arg, "--demo", StringComparison.OrdinalIgnoreCase)
                || string.Equals(arg, "--design-demo", StringComparison.OrdinalIgnoreCase))
            {
                demo = true;
            }
            else if (string.Equals(arg, "--data-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                dataDir = args[++i];
            }
            else if (arg.StartsWith("--data-dir=", StringComparison.OrdinalIgnoreCase))
            {
                dataDir = arg["--data-dir=".Length..];
            }
            else if (arg.StartsWith("--page=", StringComparison.OrdinalIgnoreCase))
            {
                var page = arg["--page=".Length..].Trim().ToLowerInvariant();
                initialTab = page switch
                {
                    "configs" or "saved" => ShellTab.Configs,
                    "settings" => ShellTab.Settings,
                    _ => ShellTab.Generator,
                };
            }
            else if (arg.StartsWith("--settings-tab=", StringComparison.OrdinalIgnoreCase))
            {
                var tab = arg["--settings-tab=".Length..].Trim().ToLowerInvariant();
                initialTab = ShellTab.Settings;
                initialSettingsTab = tab switch
                {
                    "rules" or "rule-sources" => 1,
                    "templates" => 2,
                    "app" or "update" => 3,
                    _ => 0,
                };
            }
        }

        return new AppLaunchOptions(
            minimized,
            demo,
            string.IsNullOrWhiteSpace(dataDir) ? null : dataDir.Trim(),
            initialTab,
            initialSettingsTab);
    }
}
