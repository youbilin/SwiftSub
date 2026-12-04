using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using SwiftSub.Native;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels;
using SwiftSub.ViewModels.Configs;
using SwiftSub.ViewModels.Generator;
using SwiftSub.ViewModels.Rules;
using SwiftSub.ViewModels.Services;
using SwiftSub.ViewModels.Settings;
using Xunit;

namespace SwiftSub.Tests;

[Collection("RustEngine")]
public sealed class BugFixRegressionTests
{
    private static string CreateTempDir(string tag)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"swiftsub-fix-{tag}-{Guid.NewGuid():N}");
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
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void CustomRuleBuilder_GuidedMode_BuildsBatchRules_WithAutoCidr_NoResolve_AndPassthrough()
    {
        var domainLines = CustomRuleBuilder.BuildGuidedRules(
            matchKind: "DOMAIN-SUFFIX",
            rawValues: """
                # AI domains
                openai.com
                - 'chatgpt.com'
                "anthropic.com"
                // passthrough full rule pasted while in guided mode
                DOMAIN,api.claude.ai
                IP-CIDR,1.1.1.1/32,DIRECT,no-resolve
                """,
            targetGroup: "AI 服务",
            noResolve: false,
            includeTarget: true);

        Assert.Equal(
            [
                "DOMAIN-SUFFIX,openai.com,AI 服务",
                "DOMAIN-SUFFIX,chatgpt.com,AI 服务",
                "DOMAIN-SUFFIX,anthropic.com,AI 服务",
                "DOMAIN,api.claude.ai,AI 服务",
                "IP-CIDR,1.1.1.1/32,DIRECT,no-resolve",
            ],
            domainLines);

        var ipv4Lines = CustomRuleBuilder.BuildGuidedRules(
            matchKind: "IP-CIDR",
            rawValues: "1.1.1.1\n10.0.0.0/8",
            targetGroup: "DIRECT",
            noResolve: true,
            includeTarget: true);

        Assert.Equal(
            [
                "IP-CIDR,1.1.1.1/32,DIRECT,no-resolve",
                "IP-CIDR,10.0.0.0/8,DIRECT,no-resolve",
            ],
            ipv4Lines);

        var ipv6Lines = CustomRuleBuilder.BuildGuidedRules(
            matchKind: "IP-CIDR6",
            rawValues: "2606:4700:4700::1111\n2001:db8::/32",
            targetGroup: "DIRECT",
            noResolve: true,
            includeTarget: true);

        Assert.Equal(
            [
                "IP-CIDR6,2606:4700:4700::1111/128,DIRECT,no-resolve",
                "IP-CIDR6,2001:db8::/32,DIRECT,no-resolve",
            ],
            ipv6Lines);
    }

    [Fact]
    public void CustomRuleBuilder_RawMode_HandlesOptions_RegexCommas_LogicalRules_AndYamlBullets()
    {
        HashSet<string> knownTargets = ["PROXY", "DIRECT", "REJECT"];
        var lines = CustomRuleBuilder.BuildRawRules(
            rawText: """
                - DOMAIN-SUFFIX,example.com
                - 'IP-CIDR,192.168.0.0/16,no-resolve'
                IP-CIDR,10.0.0.0/8,src,no-resolve
                DOMAIN-REGEX,^api[0-9]{1,3}\.example\.org$
                DOMAIN-REGEX,^cdn\.example\.org$,DIRECT
                AND,((DOMAIN,a.example.org),(NETWORK,TCP))
                MATCH
                """,
            targetGroup: "PROXY",
            ensureTarget: true,
            knownTargets: knownTargets);

        Assert.Equal(
            [
                "DOMAIN-SUFFIX,example.com,PROXY",
                "IP-CIDR,192.168.0.0/16,PROXY,no-resolve",
                "IP-CIDR,10.0.0.0/8,PROXY,src,no-resolve",
                "DOMAIN-REGEX,^api[0-9]{1,3}\\.example\\.org$,PROXY",
                "DOMAIN-REGEX,^cdn\\.example\\.org$,DIRECT",
                "AND,((DOMAIN,a.example.org),(NETWORK,TCP)),PROXY",
                "MATCH,PROXY",
            ],
            lines);
    }

    [Fact]
    public void GeneratorViewModel_BatchCustomRules_GuidedAndRaw_PersistAndRollbackAtomically()
    {
        var dataDir = CreateTempDir("batch-rules");
        try
        {
            using var engine = new RustEngineClient();
            using var shell = new MainShellViewModel(engine, new ImmediateDispatcherService(), new NullThemeService());
            shell.StartEngine(new EngineBootOptions(dataDir, Path.Combine(dataDir, "swiftsub.exe"), false, "2.0.3"));

            using var vm = new GeneratorViewModel(engine, shell, new NullClipboardService());
            vm.InitializeFromEngine();
            vm.AddSubscriptionOrNodes("trojan://pw@hk.example.com:443#HK-01", "Sub");

            vm.NewGroupName = "规则测试组";
            vm.NewGroupKind = GroupKind.Select;
            vm.CreatePolicyGroup();

            var card = vm.PolicyGroups.First(g => g.Name == "规则测试组");

            // 1. Guided mode batch paste (DOMAIN-SUFFIX)
            var guidedLines = CustomRuleBuilder.BuildGuidedRules(
                "DOMAIN-SUFFIX",
                "openai.com\nclaude.ai\nperplexity.ai",
                card.Name,
                noResolve: false,
                includeTarget: false);
            vm.UpsertManualRule(null, card.Name, string.Join('\n', guidedLines));

            // 2. Raw mode batch paste with YAML bullets, no-resolve, and explicit target
            var rawLines = CustomRuleBuilder.BuildRawRules(
                """
                - IP-CIDR,1.1.1.1/32,no-resolve
                DOMAIN-KEYWORD,anthropic
                DOMAIN,direct.example.org,DIRECT
                """,
                card.Name,
                ensureTarget: false);
            vm.UpsertManualRule(null, card.Name, string.Join('\n', rawLines));

            vm.LoadGroupDetail(card);
            Assert.Equal(5, card.ManualRules.Count);
            Assert.Contains(card.ManualRules, r => r.Line == "DOMAIN-SUFFIX,openai.com,规则测试组");
            Assert.Contains(card.ManualRules, r => r.Line == "DOMAIN-SUFFIX,claude.ai,规则测试组");
            Assert.Contains(card.ManualRules, r => r.Line == "DOMAIN-SUFFIX,perplexity.ai,规则测试组");
            Assert.Contains(card.ManualRules, r => r.Line == "IP-CIDR,1.1.1.1/32,规则测试组,no-resolve");
            Assert.Contains(card.ManualRules, r => r.Line == "DOMAIN-KEYWORD,anthropic,规则测试组");

            var preview = vm.BuildGenerationPreview();
            Assert.NotNull(preview);
            Assert.Contains("DOMAIN-SUFFIX,openai.com,规则测试组", preview.Yaml, StringComparison.Ordinal);
            Assert.Contains("IP-CIDR,1.1.1.1/32,规则测试组,no-resolve", preview.Yaml, StringComparison.Ordinal);
            Assert.Contains("DOMAIN,direct.example.org,DIRECT", preview.Yaml, StringComparison.Ordinal);

            // 3. Atomic failure: invalid line inside batch leaves existing 5 rules intact
            Assert.Throws<SwiftSubEngineException>(() =>
                vm.UpsertManualRule(null, card.Name, "DOMAIN-SUFFIX,valid-before-bad.org\nNOT-A-TYPE,bad.org"));

            vm.LoadGroupDetail(card);
            Assert.Equal(5, card.ManualRules.Count);
            Assert.DoesNotContain(card.ManualRules, r => r.Line.Contains("valid-before-bad.org", StringComparison.Ordinal));

            shell.PrepareCloseAndShutdown();
        }
        finally
        {
            TryCleanup(dataDir);
        }
    }

    [Fact]
    public void SavedConfigEditorViewModel_BatchCustomRules_InsertsBeforeMatch_AndSingleStepUndo()
    {
        var dataDir = CreateTempDir("saved-batch-rules");
        try
        {
            var yamlPath = Path.Combine(dataDir, "saved.yaml");
            File.WriteAllText(yamlPath, """
                mixed-port: 7890
                proxies:
                  - name: HK-1
                    type: trojan
                    server: hk.example.com
                    port: 443
                    password: pw
                proxy-groups:
                  - name: PROXY
                    type: select
                    proxies:
                      - HK-1
                rules:
                  - DOMAIN-SUFFIX,initial.org,PROXY
                  - MATCH,PROXY
                """);

            using var engine = new RustEngineClient();
            var clipboard = new NullClipboardService();
            using var shell = new MainShellViewModel(engine, new ImmediateDispatcherService(), new NullThemeService());
            shell.StartEngine(new EngineBootOptions(dataDir, Path.Combine(dataDir, "swiftsub.exe"), false, "2.0.3"));

            using var generator = new GeneratorViewModel(engine, shell, clipboard);
            using var library = new ConfigsLibraryViewModel(engine, shell, generator, clipboard);
            using var editor = new SavedConfigEditorViewModel(engine, shell, clipboard);

            var imported = library.ImportYamlFile(yamlPath, "SavedBatch");
            Assert.NotNull(imported);
            library.OpenConfigForEdit(imported.Id);
            editor.LoadActiveSession();

            var batch = CustomRuleBuilder.BuildGuidedRules(
                "DOMAIN-SUFFIX",
                "alpha.example\nbeta.example\ngamma.example",
                "PROXY",
                noResolve: false,
                includeTarget: true);
            Assert.True(editor.Mutate(new SavedEditorAction.AddRule(string.Join('\n', batch))));

            Assert.Equal(5, editor.Rules.Count);
            Assert.Equal("DOMAIN-SUFFIX,initial.org,PROXY", editor.Rules[0]);
            Assert.Equal("DOMAIN-SUFFIX,alpha.example,PROXY", editor.Rules[1]);
            Assert.Equal("DOMAIN-SUFFIX,beta.example,PROXY", editor.Rules[2]);
            Assert.Equal("DOMAIN-SUFFIX,gamma.example,PROXY", editor.Rules[3]);
            Assert.Equal("MATCH,PROXY", editor.Rules[4]);

            // One Undo reverts the entire pasted batch atomically
            editor.Undo();
            Assert.Equal(2, editor.Rules.Count);
            Assert.Equal("MATCH,PROXY", editor.Rules[1]);

            shell.PrepareCloseAndShutdown();
        }
        finally
        {
            TryCleanup(dataDir);
        }
    }

    [Fact]
    public void GeneratorViewModel_PolicyGroupReorder_PersistsAfterSave_AndAcrossRestart()
    {
        var dataDir = CreateTempDir("group-reorder");
        List<string> expectedOrder;
        try
        {
            using (var engine = new RustEngineClient())
            using (var shell = new MainShellViewModel(engine, new ImmediateDispatcherService(), new NullThemeService()))
            {
                shell.StartEngine(new EngineBootOptions(dataDir, Path.Combine(dataDir, "swiftsub.exe"), false, "2.0.3"));
                using var vm = new GeneratorViewModel(engine, shell, new NullClipboardService());
                vm.InitializeFromEngine();
                vm.AddSubscriptionOrNodes("trojan://pw@hk.example.com:443#香港-01", "Sub");

                vm.NewGroupName = "自建专线";
                vm.NewGroupKind = GroupKind.Select;
                vm.CreatePolicyGroup();

                vm.UpsertFilterGroup(new UpsertFilterGroupInput(
                    OriginalName: null,
                    Name: "香港筛选",
                    Regions: ["HK"],
                    Sources: [],
                    IncludeKeywords: [],
                    ExcludeKeywords: []));

                var reorderable = vm.PolicyGroups.Where(g => !g.IsSystemTarget).ToList();
                Assert.True(reorderable.Count >= 4);

                var customCard = reorderable.First(g => g.Name == "自建专线");
                var filterCard = reorderable.First(g => g.Name == "香港筛选");
                var builtinCard = reorderable.First(g => g.IsBuiltin);
                var otherBuiltin = reorderable.Last(g => g.IsBuiltin);

                // Reorder builtin, custom, and filter cards using card.Id (exactly what GeneratorPage sends)
                vm.ReorderPolicyGroup(otherBuiltin.Id, builtinCard.Id);
                vm.ReorderPolicyGroup(filterCard.Id, vm.PolicyGroups[0].Id);
                vm.ReorderPolicyGroup(customCard.Id, vm.PolicyGroups[2].Id);

                expectedOrder = vm.PolicyGroups.Where(g => !g.IsSystemTarget).Select(g => g.Name).ToList();
                Assert.Equal("香港筛选", expectedOrder[0]);
                Assert.Equal("自建专线", expectedOrder[2]);

                // Save current config — order MUST NOT revert after save!
                vm.SaveCurrent();
                var afterSaveOrder = vm.PolicyGroups.Where(g => !g.IsSystemTarget).Select(g => g.Name).ToList();
                Assert.Equal(expectedOrder, afterSaveOrder);

                // Preview YAML proxy-groups must also honor the exact reordered sequence
                var preview = vm.BuildGenerationPreview();
                Assert.NotNull(preview);
                var hkFilterPos = preview.Yaml.IndexOf("name: 香港筛选", StringComparison.Ordinal);
                var customPos = preview.Yaml.IndexOf("name: 自建专线", StringComparison.Ordinal);
                Assert.True(hkFilterPos > 0 && customPos > hkFilterPos, "Expected 香港筛选 before 自建专线 in generated YAML.");

                shell.PrepareCloseAndShutdown();
            }

            // Reopen engine on the same dataDir — order must survive full app restart
            using (var engine2 = new RustEngineClient())
            using (var shell2 = new MainShellViewModel(engine2, new ImmediateDispatcherService(), new NullThemeService()))
            {
                shell2.StartEngine(new EngineBootOptions(dataDir, Path.Combine(dataDir, "swiftsub.exe"), false, "2.0.3"));
                using var vm2 = new GeneratorViewModel(engine2, shell2, new NullClipboardService());
                vm2.InitializeFromEngine();

                var reopenedOrder = vm2.PolicyGroups.Where(g => !g.IsSystemTarget).Select(g => g.Name).ToList();
                Assert.Equal(expectedOrder, reopenedOrder);

                shell2.PrepareCloseAndShutdown();
            }
        }
        finally
        {
            TryCleanup(dataDir);
        }
    }

    [Fact]
    public async Task AppAndUpdateSettingsViewModel_UpdateMirror_And_InAppDownloadWithSha256_EndToEnd()
    {
        var dataDir = CreateTempDir("in-app-update");
        try
        {
            var payload = new byte[4096];
            payload[0] = (byte)'M';
            payload[1] = (byte)'Z';
            for (int i = 2; i < payload.Length; i++)
            {
                payload[i] = (byte)(i % 251);
            }

            var expectedHex = Convert.ToHexStringLower(SHA256.HashData(payload));
            var sumsBody = Encoding.UTF8.GetBytes($"{expectedHex}  SwiftSub-v2.9.0-windows-x64-Setup.exe\n");

            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;

            var serverTask = Task.Run(async () =>
            {
                for (int i = 0; i < 2; i++)
                {
                    using var client = await listener.AcceptTcpClientAsync();
                    using var stream = client.GetStream();
                    var reqBuf = new byte[4096];
                    var read = await stream.ReadAsync(reqBuf);
                    var head = Encoding.ASCII.GetString(reqBuf, 0, read);
                    var path = head.Split('\n')[0].Split(' ')[1];
                    var body = path.Contains("SHA256SUMS", StringComparison.Ordinal) ? sumsBody : payload;
                    var header = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(header);
                    await stream.WriteAsync(body);
                    await stream.FlushAsync();
                }
            });

            using var engine = new RustEngineClient();
            var clipboard = new NullClipboardService();
            using var shell = new MainShellViewModel(engine, new ImmediateDispatcherService(), new NullThemeService());
            shell.StartEngine(new EngineBootOptions(dataDir, Path.Combine(dataDir, "swiftsub.exe"), false, "2.0.2"));
            engine.SetFetchProxy(FetchProxyMode.Direct, null);

            using var vm = new AppAndUpdateSettingsViewModel(engine, shell, clipboard);
            vm.Load();

            // 1. Update mirror persistence & effective download URL rewriting
            vm.SelectUpdateMirrorPreset("ghfast");
            Assert.Equal("https://ghfast.top/", engine.GetAppSettings().UpdateMirrorUrl);
            Assert.Equal("ghfast", vm.SelectedUpdateMirrorKey);

            var downloadUrl = $"http://127.0.0.1:{port}/SwiftSub-v2.9.0-windows-x64-Setup.exe";
            var shaUrl = $"http://127.0.0.1:{port}/SHA256SUMS.txt";
            vm.LatestRelease = new ReleaseInfo(
                CurrentVersion: "2.0.2",
                LatestVersion: "2.9.0",
                HasUpdate: true,
                ReleaseUrl: "https://github.com/youbilin/SwiftSub/releases/tag/v2.9.0",
                DownloadUrl: downloadUrl,
                AssetName: "SwiftSub-v2.9.0-windows-x64-Setup.exe",
                AssetSize: (ulong)payload.Length,
                Sha256Url: shaUrl,
                PublishedAt: "2026-12-04T00:00:00Z",
                Notes: "支持软件内一键下载更新与 SHA-256 校验");

            Assert.True(vm.HasReleaseUpdate);
            Assert.True(vm.CanStartInAppDownload);
            Assert.Equal($"https://ghfast.top/{downloadUrl}", vm.EffectiveDownloadUrl);
            vm.CopyDownloadUrl();
            Assert.Equal(vm.EffectiveDownloadUrl, clipboard.LastCopiedText);

            // Reset to official (direct localhost) for local server download test
            vm.SelectUpdateMirrorPreset("official");
            Assert.Equal(string.Empty, engine.GetAppSettings().UpdateMirrorUrl);
            Assert.Equal(downloadUrl, vm.EffectiveDownloadUrl);

            // 2. Real in-app download + SHA-256 verification via Rust FFI
            var readyTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.UpdateReadyForInstall += (_, path) => readyTcs.TrySetResult(path);

            vm.StartUpdateDownload();
            var installerPath = await readyTcs.Task.WaitAsync(TimeSpan.FromSeconds(8));

            Assert.True(vm.IsUpdateReady);
            Assert.True(vm.UpdateSha256Verified);
            Assert.True(File.Exists(installerPath));
            Assert.Equal(payload, await File.ReadAllBytesAsync(installerPath));

            await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
            shell.PrepareCloseAndShutdown();
        }
        finally
        {
            TryCleanup(dataDir);
        }
    }
}
