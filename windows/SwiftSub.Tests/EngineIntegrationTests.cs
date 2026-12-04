using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using SwiftSub.Native;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels;
using SwiftSub.ViewModels.Generator;
using SwiftSub.ViewModels.Services;
using Xunit;

namespace SwiftSub.Tests;

/// <summary>
/// M2-3 full real-DLL integration tests covering process-level helpers, all 6 business domains,
/// real local HTTP serving (200/ETag/304/token rotation), saved config visual editor + external conflict,
/// template editor, DNS form <-> YAML, encrypted backup/restore across restart, and callback/error safety.
/// </summary>
public sealed class EngineIntegrationTests
{
    private static string CreateTempDir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"swiftsub-m2-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryCleanup(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (IOException)
        {
            // Ignore transient file locks on Windows temp cleanup.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string Build100NodeLinks()
    {
        string[] regions = ["香港", "日本", "新加坡", "美国", "台湾", "英国", "德国", "韩国", "法国", "加拿大"];
        var sb = new StringBuilder();
        for (int i = 1; i <= 100; i++)
        {
            var region = regions[(i - 1) % regions.Length];
            var name = Uri.EscapeDataString($"{region}-{i:D3}");
            if (i % 2 == 0)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"trojan://pass{i:D3}@node{i:D3}.example.com:{10000 + i}?sni=node{i:D3}.example.com#{name}");
            }
            else
            {
                var creds = Convert.ToBase64String(Encoding.UTF8.GetBytes($"aes-256-gcm:secret{i:D3}"));
                sb.AppendLine(CultureInfo.InvariantCulture, $"ss://{creds}@node{i:D3}.example.com:{10000 + i}#{name}");
            }
        }

        return sb.ToString();
    }

    [Fact]
    public void FreeHelpers_SingleInstance_Qr_ImportPreview_Firewall_WorkAcrossFfi()
    {
        var tempDir = CreateTempDir("helpers");
        try
        {
            using var client = new RustEngineClient();

            // Data dir resolution
            var resolved = client.ResolveDataDir(tempDir);
            Assert.False(string.IsNullOrWhiteSpace(resolved));

            // Single-instance mutex + duplicate wakeup signal + auto-reset
            using (var guard1 = client.AcquireSingleInstance(tempDir))
            {
                Assert.NotNull(guard1);
                Assert.False(guard1.PollWakeup());

                var guard2 = client.AcquireSingleInstance(tempDir);
                Assert.Null(guard2);

                Assert.True(guard1.PollWakeup());
                Assert.False(guard1.PollWakeup());
            }

            // Re-acquiring after dispose succeeds
            using (var guard3 = client.AcquireSingleInstance(tempDir))
            {
                Assert.NotNull(guard3);
            }

            // Real-time import input inspection
            var emptyPreview = client.InspectImportInput("   ");
            Assert.Equal(ImportInputKind.Empty, emptyPreview.Kind);

            var subPreview = client.InspectImportInput("https://example.com/sub?token=abc");
            Assert.Equal(ImportInputKind.SubscriptionUrls, subPreview.Kind);
            Assert.Equal(1u, subPreview.DetectedCount);

            var linksPreview = client.InspectImportInput(Build100NodeLinks());
            Assert.Equal(ImportInputKind.NodeLinksOrBase64, linksPreview.Kind);
            Assert.True(linksPreview.DetectedCount >= 100u);

            // QR SVG encoding
            var qr = client.EncodeQrSvg("http://192.168.1.10:7899/sub/demo/demo.yaml");
            Assert.Contains("<svg", qr.Svg, StringComparison.Ordinal);
            Assert.True(qr.ModuleSize >= 21u);

            // Windows LAN firewall command
            var fw = client.BuildLanFirewallCommand(@"C:\Program Files\SwiftSub\swiftsub.exe", 7899);
            Assert.Contains("netsh advfirewall", fw, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("7899", fw, StringComparison.Ordinal);
        }
        finally
        {
            TryCleanup(tempDir);
        }
    }

    [Fact]
    public async Task EndToEnd_100Nodes_SixDomains_Http200Etag_RotateToken_Rollback_BackupRestore()
    {
        var dataDir = CreateTempDir("e2e");
        var backupFile = Path.Combine(dataDir, "e2e-backup.ssbak");
        try
        {
            var receivedEvents = new ConcurrentQueue<EngineEvent>();
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

            string configId;
            string initialUrl;
            long firstRevisionId;

            using (var client = new RustEngineClient())
            {
                client.EventReceived += (_, ev) => receivedEvents.Enqueue(ev);

                var boot = client.Start(new EngineBootOptions(
                    DataDir: dataDir,
                    ExePath: Path.Combine(dataDir, "swiftsub.exe"),
                    DemoMode: false,
                    AppVersion: "2.0.0-test"));

                Assert.True(client.IsStarted);
                Assert.True(boot.ServerStatus.Running, $"Server failed to start: {boot.ServerStatus.Error}");
                Assert.True(boot.ServerStatus.Port > 0);
                Assert.Equal(dataDir, boot.Settings.DataDir);

                // UI preferences roundtrip (keys must start with ui_)
                var invalidPrefEx = Assert.Throws<SwiftSubEngineException>(
                    () => client.SetUiPreference("forbidden_key", "1"));
                Assert.Equal(EngineErrorKind.Validation, invalidPrefEx.Kind);
                Assert.Equal("key", invalidPrefEx.Field);

                client.SetUiPreference("ui_sidebar_width", "312");
                Assert.Equal("312", client.GetUiPreference("ui_sidebar_width"));

                // Domain 2: Import 100 nodes
                var importResult = client.AddSubscriptionOrNodes(new AddSourceInput(Build100NodeLinks(), "100-Node Batch"));
                Assert.Equal(100u, importResult.AddedNodes);

                var sidebar = client.GetNodesSnapshot();
                Assert.Equal(100u, sidebar.TotalCount);
                Assert.Equal(100u, sidebar.EnabledCount);

                var hkFiltered = client.GetNodesSnapshot("香港");
                Assert.Equal(10u, hkFiltered.FilteredCount);

                // Batch toggle + single toggle + rename + reorder + edit detail + share link
                var sampleKeys = sidebar.Items.Take(5).Select(i => i.Key).ToList();
                var disabled = client.BatchToggleNodes(sampleKeys, BatchToggleMode.Disable);
                Assert.Equal(5u, disabled);
                Assert.Equal(95u, client.GetNodesSnapshot().EnabledCount);

                var reEnabled = client.BatchToggleNodes(sampleKeys, BatchToggleMode.Enable);
                Assert.Equal(5u, reEnabled);
                Assert.Equal(100u, client.GetNodesSnapshot().EnabledCount);

                var renamed = client.BatchRenameNodes(new BatchRenameInput([sampleKeys[0]], "[VIP] ", string.Empty, string.Empty));
                Assert.Equal(1u, renamed);

                var editDetail = client.GetNodeEditDetail(sampleKeys[0]);
                Assert.StartsWith("[VIP] ", editDetail.Name, StringComparison.Ordinal);
                Assert.Contains("server:", editDetail.ProxyYaml, StringComparison.Ordinal);
                var shareLink = client.ExportNodeShareLink(sampleKeys[0]);
                Assert.False(string.IsNullOrWhiteSpace(shareLink));

                client.ReorderWorkspaceNode(sampleKeys[1], sampleKeys[0]);

                // Domain 3: Policy groups, filter group, chain, rule catalog, manual rule, preview
                var customGroupId = client.CreatePolicyGroup("M2 专线组", GroupKind.UrlTest);
                Assert.False(string.IsNullOrWhiteSpace(customGroupId));

                client.UpdatePolicyGroupSettings(new UpdatePolicyGroupInput(
                    GroupId: customGroupId,
                    Name: "M2 专线组",
                    Description: "M2 集成测试策略组",
                    Kind: GroupKind.UrlTest,
                    TestUrl: "https://www.gstatic.com/generate_204",
                    TestInterval: 180,
                    TestTolerance: 30,
                    Strategy: null));

                var groupDetail = client.GetPolicyGroupDetail(customGroupId);
                Assert.Equal("M2 专线组", groupDetail.Summary.Name);
                Assert.Equal(GroupKind.UrlTest, groupDetail.Summary.Kind);

                client.SetGroupIncludeAllNodes(customGroupId, includeAll: false);
                var firstTwoNodes = client.GetNodesSnapshot().Items.Take(2).ToList();
                client.BatchSetGroupMembers(customGroupId, [firstTwoNodes[0].Name, firstTwoNodes[1].Name], included: true);

                client.UpsertFilterGroup(new UpsertFilterGroupInput(
                    OriginalName: null,
                    Name: "日本筛选组",
                    Regions: ["JP"],
                    Sources: [],
                    IncludeKeywords: [],
                    ExcludeKeywords: []));

                client.UpsertChain(new UpsertChainInput(
                    OriginalName: null,
                    Name: "M2 链式落地",
                    Hops: [],
                    EntryNode: firstTwoNodes[0].Key,
                    EntryName: firstTwoNodes[0].Name,
                    LandingNode: firstTwoNodes[1].Key,
                    LandingName: firstTwoNodes[1].Name));

                var catalog = client.SearchRuleCatalog(customGroupId, null, "openai");
                Assert.NotEmpty(catalog);
                client.AddCatalogRulesToGroup(customGroupId, [catalog[0].Id], moveExisting: true);
                client.UpsertManualRule(null, customGroupId, "DOMAIN-SUFFIX,m2-test.example,M2 专线组");

                var preview = client.GetGenerationPreview();
                Assert.True(preview.ProxyCount >= 100u);
                Assert.True(preview.GroupCount >= 3u);
                Assert.True(preview.RuleCount >= 1u);
                Assert.Contains("m2-test.example", preview.Yaml, StringComparison.Ordinal);
                Assert.Contains("M2 专线组", preview.Yaml, StringComparison.Ordinal);
                Assert.False(string.IsNullOrWhiteSpace(preview.TraceJson));

                // Domain 5 & 6: Save config -> real HTTP 200 OK + ETag -> 304 Not Modified
                var saved = client.SaveGeneratedConfig(saveAsNew: false, name: "M2 100节点配置");
                configId = saved.Id;
                Assert.False(string.IsNullOrWhiteSpace(saved.LocalUrl));
                initialUrl = saved.LocalUrl!;

                using (var resp1 = await http.GetAsync(new Uri(initialUrl)))
                {
                    Assert.Equal(HttpStatusCode.OK, resp1.StatusCode);
                    Assert.NotNull(resp1.Headers.ETag);
                    var body = await resp1.Content.ReadAsStringAsync();
                    Assert.Contains("proxies:", body, StringComparison.Ordinal);
                    Assert.Contains("m2-test.example", body, StringComparison.Ordinal);

                    // Conditional GET with If-None-Match -> 304 Not Modified
                    using var req304 = new HttpRequestMessage(HttpMethod.Get, initialUrl);
                    req304.Headers.IfNoneMatch.Add(resp1.Headers.ETag);
                    using var resp304 = await http.SendAsync(req304);
                    Assert.Equal(HttpStatusCode.NotModified, resp304.StatusCode);
                }

                var revisionsV1 = client.ListConfigRevisions(configId);
                Assert.NotEmpty(revisionsV1);
                firstRevisionId = revisionsV1[0].Id;

                // Modify rule and save v2, then rollback to v1 (preserving ID & URL)
                client.UpsertManualRule(null, customGroupId, "DOMAIN-SUFFIX,v2-only.example,M2 专线组");
                var savedV2 = client.SaveGeneratedConfig(saveAsNew: false, name: "M2 100节点配置 v2");
                Assert.Equal(configId, savedV2.Id);

                var rolledBack = client.RollbackConfigRevision(configId, firstRevisionId);
                Assert.Equal(configId, rolledBack.Id);
                Assert.Equal(initialUrl, rolledBack.LocalUrl);

                using (var respAfterRollback = await http.GetAsync(new Uri(initialUrl)))
                {
                    Assert.Equal(HttpStatusCode.OK, respAfterRollback.StatusCode);
                    var body = await respAfterRollback.Content.ReadAsStringAsync();
                    Assert.DoesNotContain("v2-only.example", body, StringComparison.Ordinal);
                    Assert.Contains("m2-test.example", body, StringComparison.Ordinal);
                }

                // Rotate token -> old URL 404, new URL 200
                var rotated = client.RotateSavedConfigToken(configId);
                Assert.NotEqual(configId, rotated.Id);
                Assert.NotNull(rotated.LocalUrl);
                Assert.NotEqual(initialUrl, rotated.LocalUrl);
                configId = rotated.Id;

                using (var oldResp = await http.GetAsync(new Uri(initialUrl)))
                {
                    Assert.Equal(HttpStatusCode.NotFound, oldResp.StatusCode);
                }

                using (var newResp = await http.GetAsync(new Uri(rotated.LocalUrl!)))
                {
                    Assert.Equal(HttpStatusCode.OK, newResp.StatusCode);
                }

                // Domain 1: Encrypted backup export + inspect + wrong passphrase error + stage restore
                client.SetThemeMode(ThemeMode.Dark);
                client.ExportBackup(backupFile, passphrase: "m2-strong-password");
                Assert.True(File.Exists(backupFile));

                var badPassEx = Assert.Throws<SwiftSubEngineException>(
                    () => client.InspectBackup(backupFile, passphrase: "wrong-password"));
                Assert.True(badPassEx.Kind is EngineErrorKind.Validation or EngineErrorKind.Storage);

                var previewBackup = client.InspectBackup(backupFile, passphrase: "m2-strong-password");
                Assert.True(previewBackup.Encrypted);
                Assert.True(previewBackup.SavedConfigs >= 1u);

                var staged = client.StageBackupRestore(backupFile, passphrase: "m2-strong-password");
                Assert.True(staged.Encrypted);
                Assert.True(client.GetAppSettings().BackupRestorePending);

                // Graceful close & shutdown
                client.PrepareClose();
                client.Shutdown();
                Assert.False(client.IsStarted);
            }

            // Verify callbacks were emitted during the session
            Assert.Contains(receivedEvents, ev => ev is EngineEvent.StateChanged);

            // Second boot applies staged encrypted backup cleanly
            using (var client2 = new RustEngineClient())
            {
                var boot2 = client2.Start(new EngineBootOptions(
                    DataDir: dataDir,
                    ExePath: Path.Combine(dataDir, "swiftsub.exe"),
                    DemoMode: false,
                    AppVersion: "2.0.0-test"));

                Assert.False(string.IsNullOrWhiteSpace(boot2.RestoreNotice));
                Assert.Equal(ThemeMode.Dark, boot2.Settings.ThemeMode);
                Assert.Contains(client2.ListSavedConfigs(), c => c.Id == configId);

                client2.PrepareClose();
                client2.Shutdown();
            }
        }
        finally
        {
            TryCleanup(dataDir);
        }
    }

    [Fact]
    public void SavedEditor_UndoRedo_ExternalConflict_RawYaml_And_SingboxExport()
    {
        var dataDir = CreateTempDir("saved-editor");
        try
        {
            var sampleYamlPath = Path.Combine(dataDir, "imported.yaml");
            File.WriteAllText(sampleYamlPath, """
                mixed-port: 7890
                allow-lan: false
                mode: rule
                log-level: info
                proxies:
                  - name: HK-01
                    type: trojan
                    server: hk01.example.com
                    port: 443
                    password: secret
                  - name: JP-01
                    type: trojan
                    server: jp01.example.com
                    port: 443
                    password: secret
                proxy-groups:
                  - name: PROXY
                    type: select
                    proxies:
                      - HK-01
                      - JP-01
                rules:
                  - DOMAIN-SUFFIX,example.org,PROXY
                  - MATCH,PROXY
                """);

            using var client = new RustEngineClient();
            client.Start(new EngineBootOptions(dataDir, Path.Combine(dataDir, "swiftsub.exe"), false, "2.0.0-test"));

            var card = client.ImportYamlConfigFile(sampleYamlPath, "导入测试配置");
            Assert.False(card.IsGenerated);
            Assert.Equal(2u, card.ProxyCount);

            var openRes = client.OpenSavedConfigForEdit(card.Id);
            Assert.Equal(OpenSavedConfigRoute.SavedVisualEditor, openRes.Route);
            Assert.False(openRes.ExternalChange);

            // Mutate + Undo + Redo
            var s1 = client.SavedEditorMutate(new SavedEditorAction.AddRule("DOMAIN-SUFFIX,undo-test.org,PROXY"));
            Assert.True(s1.Dirty);
            Assert.True(s1.CanUndo);
            Assert.Contains(s1.Rules, r => r.Contains("undo-test.org", StringComparison.Ordinal));

            var sUndo = client.SavedEditorUndo(redo: false);
            Assert.True(sUndo.CanRedo);
            Assert.DoesNotContain(sUndo.Rules, r => r.Contains("undo-test.org", StringComparison.Ordinal));

            var sRedo = client.SavedEditorUndo(redo: true);
            Assert.Contains(sRedo.Rules, r => r.Contains("undo-test.org", StringComparison.Ordinal));

            // Raw YAML read & apply
            var rawYaml = client.SavedEditorGetRawYaml();
            Assert.Contains("undo-test.org", rawYaml, StringComparison.Ordinal);
            var sRaw = client.SavedEditorApplyRawYaml(rawYaml.Replace("mixed-port: 7890", "mixed-port: 7891", StringComparison.Ordinal));
            Assert.Equal((ushort)7891, sRaw.MixedPort);

            // Simulate external edit on configs/<id>.yaml -> Save without acceptExternal throws ExternalFileConflict
            var storedYamlPath = Path.Combine(dataDir, "configs", $"{card.Id}.yaml");
            Assert.True(File.Exists(storedYamlPath));
            var diskContent = File.ReadAllText(storedYamlPath);
            File.WriteAllText(storedYamlPath, diskContent + "\n# external-edit\n");

            var conflict = Assert.Throws<SwiftSubEngineException>(
                () => client.SavedEditorSave(saveAsNew: false, newName: null, acceptExternal: false));
            Assert.Equal(EngineErrorKind.ExternalFileConflict, conflict.Kind);
            Assert.Equal(card.Id, conflict.ConfigId);

            // Reload external or save with acceptExternal=true
            var reloaded = client.SavedEditorReloadExternal();
            Assert.False(reloaded.ExternalChange);

            var savedCard = client.SavedEditorSave(saveAsNew: false, newName: "导入测试配置-已保存", acceptExternal: true);
            Assert.Equal("导入测试配置-已保存", savedCard.Name);

            // Export sing-box JSON
            var singboxPath = Path.Combine(dataDir, "out.singbox.json");
            var exportedJson = client.ExportSingboxJson(singboxPath, card.Id);
            Assert.Contains("\"outbounds\"", exportedJson, StringComparison.Ordinal);
            Assert.True(File.Exists(singboxPath));
            var singboxText = File.ReadAllText(singboxPath);
            Assert.Equal(exportedJson, singboxText);

            client.PrepareClose();
            client.Shutdown();
        }
        finally
        {
            TryCleanup(dataDir);
        }
    }

    [Fact]
    public void TemplateEditor_CreateMutateSaveApplyDelete_And_DnsFormRoundtrip()
    {
        var dataDir = CreateTempDir("templates-dns");
        try
        {
            using var client = new RustEngineClient();
            client.Start(new EngineBootOptions(dataDir, Path.Combine(dataDir, "swiftsub.exe"), false, "2.0.0-test"));

            // DNS Form <-> YAML lossless roundtrip & SaveGenerationDefaults
            var defaults = client.GetGenerationDefaults();
            var yaml = client.ConvertDnsFormToYaml(defaults.DnsForm);
            Assert.Contains("enable:", yaml, StringComparison.Ordinal);
            var parsedBack = client.ConvertDnsYamlToForm(yaml);
            Assert.Equal(defaults.DnsForm.EnhancedMode, parsedBack.EnhancedMode);

            var updatedDefaults = client.SaveGenerationDefaults(new SaveGenerationDefaultsInput(
                MixedPort: 7895,
                AllowLan: true,
                TestUrl: defaults.TestUrl,
                TestInterval: 240,
                TestTolerance: 40,
                DnsYaml: yaml,
                DnsForm: null));
            Assert.Equal((ushort)7895, updatedDefaults.MixedPort);
            Assert.True(updatedDefaults.AllowLan);

            // Independent Template Editor
            var listBefore = client.ListTemplates();
            Assert.Equal(3, listBefore.Builtins.Count);

            var editor = client.OpenTemplateEditor(new OpenTemplateMode.CopyPreset(Preset.Standard, "M2 自定义模板"));
            Assert.Equal("M2 自定义模板", editor.Name);

            var mutated = client.TemplateEditorMutate(new TemplateEditorAction.CreateGroup("开发服务", GroupKind.Select));
            Assert.Contains(mutated.Groups, g => g.Name == "开发服务");

            mutated = client.TemplateEditorMutate(new TemplateEditorAction.UpsertManualRule(null, "开发服务", "DOMAIN-SUFFIX,github.dev,开发服务"));
            Assert.Contains(mutated.ManualRules, r => r.Line.Contains("github.dev", StringComparison.Ordinal));

            var templateId = client.SaveTemplateEditor();
            Assert.True(templateId > 0);
            client.CloseTemplateEditor();

            var listAfter = client.ListTemplates();
            Assert.Contains(listAfter.Custom, t => t.Id == templateId && t.Name == "M2 自定义模板");

            client.ApplyTemplate(new TemplateTarget.CustomTemplate(templateId));
            var ws = client.GetGeneratorSnapshot();
            Assert.Equal(templateId, ws.SelectedTemplateId);
            Assert.Contains(ws.Groups, g => g.Name == "开发服务");

            client.DeleteCustomTemplate(templateId);
            Assert.DoesNotContain(client.ListTemplates().Custom, t => t.Id == templateId);

            client.PrepareClose();
            client.Shutdown();
        }
        finally
        {
            TryCleanup(dataDir);
        }
    }

    [Fact]
    public async Task Callbacks_And_ErrorMapping_AreThreadSafeAndNeverCrashClr()
    {
        var dataDir = CreateTempDir("callbacks");
        try
        {
            using var client = new RustEngineClient();
            var lanUpdatedSignal = new TaskCompletionSource<EngineEvent.LanInterfacesUpdated>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var callbackThreads = new ConcurrentBag<int>();

            // Subscriber 1 intentionally throws to verify RustEngineClient isolates callback exceptions
            client.EventReceived += (_, _) => throw new InvalidOperationException("intentional subscriber throw");

            // Subscriber 2 records worker-thread callbacks without blocking
            client.EventReceived += (_, ev) =>
            {
                callbackThreads.Add(Environment.CurrentManagedThreadId);
                if (ev is EngineEvent.LanInterfacesUpdated lan && !lan.Refreshing)
                {
                    lanUpdatedSignal.TrySetResult(lan);
                }
            };

            client.Start(new EngineBootOptions(dataDir, Path.Combine(dataDir, "swiftsub.exe"), false, "2.0.0-test"));

            // Trigger async background LAN scan (emits callback on Rust worker thread)
            client.RefreshLanInterfaces();

            // Typed NotFound error does not poison engine
            var notFound = Assert.Throws<SwiftSubEngineException>(
                () => client.OpenSavedConfigForEdit(Guid.NewGuid().ToString("N")));
            Assert.Equal(EngineErrorKind.NotFound, notFound.Kind);

            // Invalid UUID format on DeleteSavedConfig maps to Validation
            var badId = Assert.Throws<SwiftSubEngineException>(() => client.DeleteSavedConfig("does-not-exist-id"));
            Assert.Equal(EngineErrorKind.Validation, badId.Kind);

            // Typed Validation error does not poison engine
            var invalid = Assert.Throws<SwiftSubEngineException>(() => client.CreatePolicyGroup("   ", GroupKind.Select));
            Assert.Equal(EngineErrorKind.Validation, invalid.Kind);

            // Wait for background worker callback (up to 5 seconds)
            var completed = await Task.WhenAny(lanUpdatedSignal.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.Same(lanUpdatedSignal.Task, completed);

            // Concurrent FFI reads across multiple threads while engine is active
            var tasks = Enumerable.Range(0, 8).Select(i => Task.Run(() =>
            {
                for (int j = 0; j < 25; j++)
                {
                    var snap = client.GetGeneratorSnapshot();
                    Assert.NotEmpty(snap.Groups);
                    var status = client.GetServerStatus();
                    Assert.True(status.Running);
                }
            }));
            await Task.WhenAll(tasks);

            client.PrepareClose();
            client.Shutdown();
        }
        finally
        {
            TryCleanup(dataDir);
        }
    }

    [Fact]
    public void PolicyGroupExclusions_LeftOrder_DefaultDirectReject_And_ChainWithoutExtraGroup()
    {
        var dataDir = CreateTempDir("policy-exclusions-chain");
        try
        {
            using var engine = new RustEngineClient();
            using var shell = new MainShellViewModel(engine, new ImmediateDispatcherService(), new NullThemeService());
            shell.StartEngine(new EngineBootOptions(dataDir, Path.Combine(dataDir, "swiftsub.exe"), false, "2.0.5-test"));

            using var vm = new GeneratorViewModel(engine, shell, new NullClipboardService());
            vm.InitializeFromEngine();

            var links = """
                trojan://p1@hk.example.org:443#HK-Entry
                trojan://p2@us.example.org:443#US-Landing
                trojan://p3@jp.example.org:443#JP-Direct
                """;
            var added = vm.AddSubscriptionOrNodes(links, "TestNodes");
            Assert.NotNull(added);
            Assert.Equal(3u, added.AddedNodes);

            var entry = vm.Nodes.First(n => n.Name == "HK-Entry");
            var landing = vm.Nodes.First(n => n.Name == "US-Landing");
            var jp = vm.Nodes.First(n => n.Name == "JP-Direct");

            // Create chained proxy HK-Entry -> US-Landing
            vm.ChainName = "美链出口";
            vm.ChainEntryKey = entry.Key;
            vm.ChainLandingKey = landing.Key;
            vm.SaveChain();

            // Expand 节点选择 and verify DIRECT & REJECT are included by default
            var selectCard = vm.PolicyGroups.First(g => g.Name == "节点选择");
            vm.ToggleExpandGroup(selectCard);
            Assert.True(selectCard.IncludeAllNodes);
            Assert.Contains(selectCard.Candidates, c => c.Name == "DIRECT" && c.Included);
            Assert.Contains(selectCard.Candidates, c => c.Name == "REJECT" && c.Included);
            Assert.Contains(selectCard.Candidates, c => c.Name == "US-Landing" && c.Included);
            Assert.False(selectCard.HasExcludedNodes);

            // Turn OFF US-Landing while IncludeAllNodes remains true
            Assert.True(vm.SetGroupMember(selectCard, "US-Landing", included: false));
            Assert.True(selectCard.IncludeAllNodes);
            Assert.True(selectCard.HasExcludedNodes);
            Assert.Equal(1, selectCard.ExcludedNodeCount);
            Assert.Contains(selectCard.Candidates, c => c.Name == "US-Landing" && !c.Included);
            Assert.DoesNotContain("US-Landing", selectCard.SelectedMembers);

            // Reorder left sidebar: chain first, then JP-Direct
            vm.ReorderNode("chain:美链出口", entry.Key);
            vm.ReorderNode(jp.Key, entry.Key);

            var orderedCandidateNodes = selectCard.Candidates
                .Where(c => c.KindLabel is "节点" or "链式")
                .Select(c => c.Name)
                .ToList();
            Assert.Equal(["美链出口", "JP-Direct", "HK-Entry", "US-Landing"], orderedCandidateNodes);

            // Verify generated YAML: chain is a proxy (not an extra proxy-group),
            // US-Landing is excluded from 节点选择, DIRECT & REJECT are present, and node order matches left sidebar
            var preview = vm.BuildGenerationPreview();
            Assert.NotNull(preview);
            var proxyGroupsIndex = preview.Yaml.IndexOf("\nproxy-groups:\n", StringComparison.Ordinal);
            var rulesIndex = preview.Yaml.IndexOf("\nrules:\n", StringComparison.Ordinal);
            Assert.True(proxyGroupsIndex > 0 && rulesIndex > proxyGroupsIndex);
            var proxyGroupsSection = preview.Yaml[proxyGroupsIndex..rulesIndex];
            Assert.DoesNotContain("name: 美链出口", proxyGroupsSection, StringComparison.Ordinal);
            Assert.Contains("name: 美链出口", preview.Yaml[..proxyGroupsIndex], StringComparison.Ordinal);
            Assert.Contains("dialer-proxy: HK-Entry", preview.Yaml[..proxyGroupsIndex], StringComparison.Ordinal);

            // Restore all nodes clears exclusion cleanly
            vm.RestoreAllGroupNodes(selectCard);
            Assert.False(selectCard.HasExcludedNodes);
            Assert.Equal(0, selectCard.ExcludedNodeCount);
            Assert.Contains("US-Landing", selectCard.SelectedMembers);

            shell.PrepareCloseAndShutdown();
        }
        finally
        {
            TryCleanup(dataDir);
        }
    }
}
