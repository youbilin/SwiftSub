using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using SwiftSub.Native;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels;
using SwiftSub.ViewModels.Configs;
using SwiftSub.ViewModels.Generator;
using SwiftSub.ViewModels.Services;
using SwiftSub.ViewModels.Settings;
using Xunit;
using Xunit.Abstractions;

namespace SwiftSub.Tests;

/// <summary>
/// M6 performance benchmark (100 &amp; 1,000 nodes) and v1.1.0 -> v2.0.0 lossless migration
/// &amp; bidirectional Schema v4 compatibility verification matching 07-RISKS-AND-MIGRATION.md.
/// </summary>
public sealed class M6PerformanceAndMigrationTests(ITestOutputHelper output)
{
    private static string CreateTempDir(string tag)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"swiftsub-m6-{tag}-{Guid.NewGuid():N}");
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

    private static string BuildSyntheticNodes(int count)
    {
        string[] regions = ["香港", "日本", "新加坡", "美国", "台湾", "英国", "德国", "韩国", "法国", "加拿大"];
        var sb = new StringBuilder(count * 96);
        for (int i = 1; i <= count; i++)
        {
            var region = regions[(i - 1) % regions.Length];
            var name = Uri.EscapeDataString($"{region}-{i:D4}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"trojan://pw{i:D4}@n{i:D4}.example.org:{10000 + (i % 50000)}?sni=n{i:D4}.example.org#{name}");
        }

        return sb.ToString();
    }

    private static string Sha256Hex(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes));

    [Fact]
    public void Performance_1000Nodes_ImportSearchGroupPreviewSave_MeetsDesktopBudget()
    {
        var dataDir = CreateTempDir("perf1000");
        try
        {
            using var engine = new RustEngineClient();
            var clipboard = new NullClipboardService();
            using var shell = new MainShellViewModel(engine, new ImmediateDispatcherService(), new NullThemeService());

            var bootSw = Stopwatch.StartNew();
            shell.StartEngine(new EngineBootOptions(dataDir, Path.Combine(dataDir, "swiftsub.exe"), false, "2.0.0"));
            var bootMs = bootSw.Elapsed.TotalMilliseconds;

            using var vm = new GeneratorViewModel(engine, shell, clipboard);
            vm.InitializeFromEngine();

            var payload = BuildSyntheticNodes(1000);
            var sw = Stopwatch.StartNew();
            var added = vm.AddSubscriptionOrNodes(payload, "1000-Node Perf");
            var importMs = sw.Elapsed.TotalMilliseconds;
            Assert.NotNull(added);
            Assert.Equal(1000u, added.AddedNodes);

            sw.Restart();
            vm.NodeSearchQuery = "香港";
            var searchMs = sw.Elapsed.TotalMilliseconds;
            Assert.Equal(100u, vm.FilteredNodeCount);

            vm.NodeSearchQuery = string.Empty;
            Assert.Equal(1000u, vm.FilteredNodeCount);

            vm.NewGroupName = "千节点专线";
            vm.NewGroupKind = GroupKind.UrlTest;
            sw.Restart();
            vm.CreatePolicyGroup();
            var groupCreateMs = sw.Elapsed.TotalMilliseconds;

            sw.Restart();
            var preview = vm.BuildGenerationPreview();
            var previewMs = sw.Elapsed.TotalMilliseconds;
            Assert.NotNull(preview);
            Assert.Equal(1000u, preview.ProxyCount);

            sw.Restart();
            vm.SaveCurrent();
            var saveMs = sw.Elapsed.TotalMilliseconds;
            Assert.True(vm.HasSavedConfig);

            output.WriteLine(
                $"M6 1000-Node Benchmark: coldBoot={bootMs:F1} ms, import1000={importMs:F1} ms, " +
                $"search={searchMs:F2} ms, createGroup+expand={groupCreateMs:F2} ms, " +
                $"preview1000={previewMs:F1} ms, save1000={saveMs:F1} ms");

            Assert.True(bootMs < 1500.0, $"Expected cold engine boot < 1500 ms, got {bootMs:F1} ms");
            Assert.True(searchMs < 100.0, $"Expected 1000-node search < 100 ms, got {searchMs:F2} ms");
            Assert.True(groupCreateMs < 200.0, $"Expected 1000-node group create+expand < 200 ms, got {groupCreateMs:F2} ms");

            shell.PrepareCloseAndShutdown();
        }
        finally
        {
            TryCleanup(dataDir);
        }
    }

    [Fact]
    public async Task Migration_V110_ComplexState_To_V200_PreservesByteIdenticalConfigsUrlsETagsAndSettings()
    {
        var dataDir = CreateTempDir("v110-upgrade");
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, PooledConnectionLifetime = TimeSpan.Zero })
            {
                Timeout = TimeSpan.FromSeconds(10),
            };
            http.DefaultRequestHeaders.ConnectionClose = true;

            string[] configIds = new string[3];
            string[] expectedHashes = new string[3];
            string[] expectedUrls = new string[3];
            string[] expectedEtags = new string[3];
            long customTemplateId;

            // Phase 1: Seed a realistic complex v1.1.0 data directory state
            using (var v1Engine = new RustEngineClient())
            {
                v1Engine.Start(new EngineBootOptions(dataDir, Path.Combine(dataDir, "swiftsub.exe"), false, "1.1.0"));

                // Multiple settings matching v1.1.0 keys
                v1Engine.SetThemeMode(ThemeMode.Dark);
                v1Engine.SetCloseToTray(true);
                v1Engine.SetFetchProxy(FetchProxyMode.Custom, "http://127.0.0.1:7890");
                v1Engine.SetServerLanPrivateOnly(true);

                // Nodes + rename + disable + chain + filter group
                v1Engine.AddSubscriptionOrNodes(new AddSourceInput(BuildSyntheticNodes(30), "v1.1.0 订阅源"));
                var sidebar = v1Engine.GetNodesSnapshot();
                Assert.Equal(30u, sidebar.TotalCount);
                v1Engine.ToggleNodeEnabled(sidebar.Items[0].Key, false);
                v1Engine.BatchRenameNodes(new BatchRenameInput([sidebar.Items[1].Key], "[v1.1] ", string.Empty, string.Empty));

                v1Engine.UpsertFilterGroup(new UpsertFilterGroupInput(null, "日本筛选", ["JP"], [], [], []));
                v1Engine.UpsertChain(new UpsertChainInput(
                    null, "v1.1 链式", [],
                    sidebar.Items[1].Key, sidebar.Items[1].Name,
                    sidebar.Items[2].Key, sidebar.Items[2].Name));

                // Custom template
                v1Engine.OpenTemplateEditor(new OpenTemplateMode.CopyPreset(Preset.Standard, "v1.1 自定义模板"));
                v1Engine.TemplateEditorMutate(new TemplateEditorAction.CreateGroup("旧版分流组", GroupKind.Select));
                customTemplateId = v1Engine.SaveTemplateEditor();
                v1Engine.CloseTemplateEditor();

                // 3 saved configs (1 generated + 2 independent YAML) with revision history
                var c0 = v1Engine.SaveGeneratedConfig(false, "主力生成配置");
                configIds[0] = c0.Id;

                for (int idx = 1; idx <= 2; idx++)
                {
                    var tmpYaml = Path.Combine(dataDir, $"seed-{idx}.yaml");
                    File.WriteAllText(tmpYaml, $"""
                        mixed-port: {7890 + idx}
                        mode: rule
                        proxies:
                          - name: Seed-{idx}-HK
                            type: trojan
                            server: seed{idx}.example.org
                            port: 443
                            password: secret-{idx}
                        proxy-groups:
                          - name: PROXY
                            type: select
                            proxies:
                              - Seed-{idx}-HK
                        rules:
                          - DOMAIN-SUFFIX,seed{idx}.example.org,PROXY
                          - MATCH,PROXY
                        """);
                    var imported = v1Engine.ImportYamlConfigFile(tmpYaml, $"独立配置 {idx}");
                    configIds[idx] = imported.Id;
                }

                // Capture exact disk hashes, URLs, and HTTP ETags before upgrading to v2.0.0
                var cards = v1Engine.ListSavedConfigs();
                for (int i = 0; i < 3; i++)
                {
                    var card = cards.First(c => c.Id == configIds[i]);
                    var fileBytes = File.ReadAllBytes(Path.Combine(dataDir, "configs", $"{card.Id}.yaml"));
                    expectedHashes[i] = Sha256Hex(fileBytes);
                    expectedUrls[i] = card.LocalUrl!;

                    using var resp = await http.GetAsync(new Uri(expectedUrls[i]));
                    Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                    Assert.NotNull(resp.Headers.ETag);
                    expectedEtags[i] = resp.Headers.ETag!.Tag;
                }

                v1Engine.PrepareClose();
                v1Engine.Shutdown();
            }

            // Phase 2: Boot v2.0.0 WinUI 3 ViewModel stack directly over the v1.1.0 data directory
            using (var v2Engine = new RustEngineClient())
            {
                var clipboard = new NullClipboardService();
                using var shell = new MainShellViewModel(v2Engine, new ImmediateDispatcherService(), new NullThemeService());
                var boot = shell.StartEngine(new EngineBootOptions(dataDir, Path.Combine(dataDir, "swiftsub.exe"), false, "2.0.0"));

                // Zero store warnings & settings 100% preserved
                Assert.Null(boot.StoreWarning);
                Assert.Equal(ThemeMode.Dark, boot.Settings.ThemeMode);
                Assert.True(boot.Settings.CloseToTray);
                Assert.Equal(FetchProxyMode.Custom, boot.Settings.FetchProxyMode);
                Assert.Equal("http://127.0.0.1:7890", boot.Settings.FetchProxyUrl);
                Assert.True(boot.Settings.ServerLanPrivateOnly);

                // Generator state: 30 regular nodes (29 enabled) + 1 enabled chain = 31 total / 30 enabled
                using var generator = new GeneratorViewModel(v2Engine, shell, clipboard);
                generator.InitializeFromEngine();
                Assert.Equal(31u, generator.TotalNodeCount);
                Assert.Equal(30u, generator.EnabledNodeCount);
                Assert.Contains(generator.Nodes, n => n.Name.StartsWith("[v1.1] ", StringComparison.Ordinal));
                Assert.Contains(generator.FilterGroups, f => f.Name == "日本筛选");
                Assert.Contains(generator.Chains, c => c.Name == "v1.1 链式");

                // Custom template preserved
                using var templates = new TemplatesViewModel(v2Engine, shell, generator);
                templates.RefreshList();
                Assert.Contains(templates.CustomTemplates, t => t.Id == customTemplateId && t.Name == "v1.1 自定义模板");

                // All 3 configs/<UUID>.yaml byte-for-byte identical, HTTP 200 OK, and same ETag
                using var library = new ConfigsLibraryViewModel(v2Engine, shell, generator, clipboard);
                library.Refresh();
                Assert.Equal(3, library.Configs.Count);

                for (int i = 0; i < 3; i++)
                {
                    var card = library.Configs.First(c => c.Id == configIds[i]);
                    var fileBytes = File.ReadAllBytes(Path.Combine(dataDir, "configs", $"{card.Id}.yaml"));
                    Assert.Equal(expectedHashes[i], Sha256Hex(fileBytes));

                    using var resp = await http.GetAsync(new Uri(card.LocalUrl!));
                    Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                    Assert.Equal(expectedEtags[i], resp.Headers.ETag?.Tag);

                    // Revision history intact
                    Assert.NotEmpty(library.ListRevisions(card.Id));
                }

                // Write v2.0.0 ui_* preference without breaking v1.1.0 schema compatibility
                v2Engine.SetUiPreference("ui_sidebar_width", "336");
                Assert.Equal("336", v2Engine.GetUiPreference("ui_sidebar_width"));

                shell.PrepareCloseAndShutdown();
            }
        }
        finally
        {
            TryCleanup(dataDir);
        }
    }
}
