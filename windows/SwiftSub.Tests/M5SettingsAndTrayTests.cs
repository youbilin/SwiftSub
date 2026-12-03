using SwiftSub.Native;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels;
using SwiftSub.ViewModels.Services;
using SwiftSub.ViewModels.Settings;
using Xunit;

namespace SwiftSub.Tests;

/// <summary>
/// M5 real-DLL integration tests covering BasicDnsSettingsViewModel (Form <-> YAML dual mode),
/// RuleSourcesSettingsViewModel (mirror &amp; event sync), AppAndUpdateSettingsViewModel
/// (proxy, fixed port, LAN/private-only, firewall command, encrypted backup/restore), and CLI launch flags.
/// </summary>
public sealed class M5SettingsAndTrayTests
{
    private static string CreateTempDir(string tag)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"swiftsub-m5-{tag}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryCleanup(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void AppLaunchOptions_ParsesPageAndSettingsTabFlags()
    {
        var opts = AppLaunchOptions.Parse(["--background", "--settings-tab=app", "--design-demo"]);
        Assert.True(opts.StartMinimized);
        Assert.True(opts.DemoMode);
        Assert.Equal(ShellTab.Settings, opts.InitialTab);
        Assert.Equal(3, opts.InitialSettingsTab);

        var cfgOpts = AppLaunchOptions.Parse(["--page=configs"]);
        Assert.Equal(ShellTab.Configs, cfgOpts.InitialTab);
    }

    [Fact]
    public void BasicDnsSettingsViewModel_FormYamlDualMode_RoundtripAndPersist()
    {
        var dataDir = CreateTempDir("basic-dns");
        try
        {
            using var engine = new RustEngineClient();
            using var shell = new MainShellViewModel(engine, new ImmediateDispatcherService(), new NullThemeService());
            shell.StartEngine(new EngineBootOptions(dataDir, Path.Combine(dataDir, "swiftsub.exe"), false, "2.0.0-m5"));

            var vm = new BasicDnsSettingsViewModel(engine, shell);
            vm.Load();

            // Edit core + advanced DNS fields in Form mode
            vm.MixedPortText = "7892";
            vm.AllowLan = true;
            vm.TestIntervalText = "240";
            vm.TestToleranceText = "35";
            vm.FlagIpv6 = true;
            vm.FlagRespectRules = true;
            vm.NameserverText = "https://1.1.1.1/dns-query\nhttps://dns.google/dns-query";

            // Switch Form -> YAML -> verify YAML contains our changes
            Assert.True(vm.SwitchMode(yamlMode: true));
            Assert.True(vm.IsYamlMode);
            Assert.Contains("ipv6: true", vm.DnsYamlText, StringComparison.Ordinal);
            Assert.Contains("https://1.1.1.1/dns-query", vm.DnsYamlText, StringComparison.Ordinal);

            // Switch YAML -> Form -> verify lossless restoration
            Assert.True(vm.SwitchMode(yamlMode: false));
            Assert.False(vm.IsYamlMode);
            Assert.True(vm.FlagIpv6);
            Assert.Contains("1.1.1.1", vm.NameserverText, StringComparison.Ordinal);

            // Save & reload into a fresh ViewModel
            vm.Save();
            Assert.False(vm.HasError);

            var vm2 = new BasicDnsSettingsViewModel(engine, shell);
            vm2.Load();
            Assert.Equal("7892", vm2.MixedPortText);
            Assert.True(vm2.AllowLan);
            Assert.Equal("240", vm2.TestIntervalText);
            Assert.Equal("35", vm2.TestToleranceText);
            Assert.True(vm2.FlagIpv6);
            Assert.True(vm2.FlagRespectRules);

            shell.PrepareCloseAndShutdown();
        }
        finally
        {
            TryCleanup(dataDir);
        }
    }

    [Fact]
    public void RuleSources_And_AppUpdateSettings_FullPersistence_LanFirewall_And_EncryptedBackup()
    {
        var dataDir = CreateTempDir("app-settings");
        var backupPath = Path.Combine(dataDir, "m5-backup.ssbak");
        try
        {
            using var engine = new RustEngineClient();
            var clipboard = new NullClipboardService();
            using var shell = new MainShellViewModel(engine, new ImmediateDispatcherService(), new NullThemeService());
            shell.StartEngine(new EngineBootOptions(dataDir, Path.Combine(dataDir, "swiftsub.exe"), false, "2.0.0-m5"));

            using var rulesVm = new RuleSourcesSettingsViewModel(engine, shell);
            rulesVm.Load();
            Assert.Equal("github", rulesVm.SelectedMirrorKey);
            rulesVm.SelectMirrorPreset("jsdelivr");
            rulesVm.SaveMirror();
            Assert.False(rulesVm.HasError);
            Assert.Equal("jsdelivr", rulesVm.SelectedMirrorKey);
            Assert.Contains("cdn.jsdelivr.net", rulesVm.BaseUrl, StringComparison.Ordinal);

            // Editing BaseUrl directly auto-updates SelectedMirrorKey to "custom"
            rulesVm.BaseUrl = "https://mirror.example.org/meta/geo";
            Assert.Equal("custom", rulesVm.SelectedMirrorKey);

            // Restore jsdelivr preset for persistence consistency
            rulesVm.SelectMirrorPreset("jsdelivr");
            Assert.Equal("jsdelivr", rulesVm.SelectedMirrorKey);

            // AppMetadata reads assembly version cleanly
            Assert.False(string.IsNullOrWhiteSpace(AppMetadata.Version));
            Assert.StartsWith("v", AppMetadata.VersionTag, StringComparison.Ordinal);

            using var appVm = new AppAndUpdateSettingsViewModel(engine, shell, clipboard);
            appVm.Load();
            Assert.True(appVm.ServerRunning);
            Assert.Contains("netsh advfirewall", appVm.FirewallCommand, StringComparison.OrdinalIgnoreCase);

            appVm.CopyFirewallCommand();
            Assert.Equal(appVm.FirewallCommand, clipboard.LastCopiedText);

            // Close-to-tray + theme + custom fetch proxy
            appVm.SetCloseToTray(false);
            Assert.False(engine.GetAppSettings().CloseToTray);
            appVm.SetCloseToTray(true);
            Assert.True(engine.GetAppSettings().CloseToTray);

            appVm.SetTheme(ThemeMode.Dark);
            Assert.Equal(ThemeMode.Dark, engine.GetAppSettings().ThemeMode);

            appVm.SetFetchProxyMode(FetchProxyMode.Custom);
            appVm.FetchProxyUrl = "http://127.0.0.1:7890";
            appVm.SaveFetchProxy();
            Assert.False(appVm.HasError);
            Assert.Equal(FetchProxyMode.Custom, engine.GetAppSettings().FetchProxyMode);

            // LAN private-only toggle
            appVm.SetLanPrivateOnly(false);
            Assert.False(appVm.LanPrivateOnly);
            appVm.SetLanPrivateOnly(true);
            Assert.True(appVm.LanPrivateOnly);

            // Encrypted backup export & stage restore
            Assert.True(appVm.ExportBackup(backupPath, "m5-passphrase"));
            Assert.True(File.Exists(backupPath));

            var preview = engine.StageBackupRestore(backupPath, "m5-passphrase");
            Assert.True(preview.Encrypted);
            appVm.MarkBackupRestoreStaged();
            Assert.True(appVm.BackupRestorePending);

            shell.PrepareCloseAndShutdown();
        }
        finally
        {
            TryCleanup(dataDir);
        }
    }
}
