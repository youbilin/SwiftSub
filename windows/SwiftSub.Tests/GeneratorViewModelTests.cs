using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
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

[Collection("RustEngine")]
public sealed class GeneratorViewModelTests(ITestOutputHelper output)
{
    [Fact]
    public void AppLaunchOptions_ParsesMinimizedDemoAndDataDirFlags()
    {
        var parsed = AppLaunchOptions.Parse(["--minimized", "--demo", "--data-dir", @"C:\Temp\SwiftSub"]);
        Assert.True(parsed.StartMinimized);
        Assert.True(parsed.DemoMode);
        Assert.Equal(@"C:\Temp\SwiftSub", parsed.DataDirOverride);

        var eqParsed = AppLaunchOptions.Parse(["--background", "--data-dir=D:\\Data"]);
        Assert.True(eqParsed.StartMinimized);
        Assert.False(eqParsed.DemoMode);
        Assert.Equal(@"D:\Data", eqParsed.DataDirOverride);
    }

    [Fact]
    public void MainShellViewModel_ThemeCycle_TabSelection_And_EventBusDispatch()
    {
        using var mock = new MockEngineClient();
        var theme = new NullThemeService();
        using var shell = new MainShellViewModel(mock, new ImmediateDispatcherService(), theme);

        shell.StartEngine(new EngineBootOptions("mock", "swiftsub.exe", false, "2.0.0"));
        Assert.True(shell.IsEngineStarted);
        Assert.Equal(ShellTab.Generator, shell.SelectedTab);

        shell.SelectTab(ShellTab.Configs);
        Assert.Equal(ShellTab.Configs, shell.SelectedTab);

        Assert.Equal(ThemeMode.System, shell.ThemeMode);
        shell.CycleTheme();
        Assert.Equal(ThemeMode.Light, shell.ThemeMode);
        Assert.Equal(ThemeMode.Light, theme.CurrentTheme);
        shell.CycleTheme();
        Assert.Equal(ThemeMode.Dark, shell.ThemeMode);
        Assert.Equal(ThemeMode.Dark, theme.CurrentTheme);
        shell.CycleTheme();
        Assert.Equal(ThemeMode.System, shell.ThemeMode);

        // Event bus: Toast & RefreshStateChanged
        mock.EmitEvent(new EngineEvent.Toast(ToastSeverity.Success, "导入成功"));
        Assert.True(shell.IsToastOpen);
        Assert.Equal(ToastSeverity.Success, shell.ToastSeverity);
        Assert.Equal("导入成功", shell.ToastMessage);

        mock.EmitEvent(new EngineEvent.RefreshStateChanged([1], []));
        Assert.True(shell.IsRefreshingSubscriptions);
        mock.EmitEvent(new EngineEvent.RefreshStateChanged([], []));
        Assert.False(shell.IsRefreshingSubscriptions);
    }

    [Fact]
    public void GeneratorViewModel_100Nodes_SearchExpandChainSaveUndo_Under100ms()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), $"swiftsub-m3-vm-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dataDir);

        try
        {
            using var engine = new RustEngineClient();
            var clipboard = new NullClipboardService();
            using var shell = new MainShellViewModel(engine, new ImmediateDispatcherService(), new NullThemeService());
            shell.StartEngine(new EngineBootOptions(dataDir, Path.Combine(dataDir, "swiftsub.exe"), false, "2.0.0-m3"));

            using var vm = new GeneratorViewModel(engine, shell, clipboard);
            vm.InitializeFromEngine();

            // Sidebar width clamping & persistence
            vm.PersistSidebarWidth(600, containerWidth: 1000);
            Assert.Equal(420, vm.SidebarWidth); // clamp(1000 * 0.42 = 420, 280..440)
            vm.PersistSidebarWidth(120, containerWidth: 1000);
            Assert.Equal(GeneratorViewModel.MinSidebarWidth, vm.SidebarWidth);
            vm.PersistSidebarWidth(320, containerWidth: 1000);
            Assert.Equal(320, vm.SidebarWidth);
            Assert.Equal("320", engine.GetUiPreference(GeneratorViewModel.SidebarWidthPrefKey));

            // Import 100 nodes
            var sb = new StringBuilder();
            for (int i = 1; i <= 100; i++)
            {
                var region = i % 2 == 0 ? "香港" : "日本";
                sb.AppendLine(CultureInfo.InvariantCulture, $"trojan://pw{i:D3}@h{i:D3}.example.com:{10000 + i}#{Uri.EscapeDataString($"{region}-{i:D3}")}");
            }

            var added = vm.AddSubscriptionOrNodes(sb.ToString(), "M3-100");
            Assert.NotNull(added);
            Assert.Equal(100u, added.AddedNodes);
            Assert.True(vm.ShowNodeSearch);
            Assert.Equal("100/100", vm.NodeCountBadge);

            // Measure interactive operations under 100 nodes (M3 DoD: < 100 ms per click)
            var sw = Stopwatch.StartNew();
            vm.NodeSearchQuery = "香港";
            var searchMs = sw.Elapsed.TotalMilliseconds;
            Assert.Equal(50u, vm.FilteredNodeCount);

            vm.NodeSearchQuery = string.Empty;
            Assert.Equal(100u, vm.FilteredNodeCount);

            // Create policy group + expand + load detail
            vm.NewGroupName = "M3 流媒体";
            vm.NewGroupKind = GroupKind.Select;
            sw.Restart();
            vm.CreatePolicyGroup();
            var createGroupMs = sw.Elapsed.TotalMilliseconds;

            var streamingCard = vm.PolicyGroups.First(g => g.Name == "M3 流媒体");
            Assert.True(streamingCard.IsExpanded);

            // Layered Esc dismissal priority: AddGroupPanel -> EditSettings -> EditChain -> ExpandedGroup
            vm.IsAddGroupPanelOpen = true;
            streamingCard.IsEditingSettings = true;
            Assert.True(vm.TryDismissInlineOverlay());
            Assert.False(vm.IsAddGroupPanelOpen);
            Assert.True(streamingCard.IsEditingSettings);

            Assert.True(vm.TryDismissInlineOverlay());
            Assert.False(streamingCard.IsEditingSettings);
            Assert.True(streamingCard.IsExpanded);

            Assert.True(vm.TryDismissInlineOverlay());
            Assert.False(streamingCard.IsExpanded);
            Assert.Null(vm.ExpandedGroupId);
            Assert.False(vm.TryDismissInlineOverlay());

            // Chain composer + Swap + Save
            vm.ChainEntryKey = vm.AvailableChainNodes[0].Key;
            vm.ChainLandingKey = vm.AvailableChainNodes[1].Key;
            vm.SwapChainEndpoints();
            Assert.Equal(vm.AvailableChainNodes[1].Key, vm.ChainEntryKey);
            Assert.Equal(vm.AvailableChainNodes[0].Key, vm.ChainLandingKey);

            vm.ChainName = "M3 链式测试";
            vm.SaveChain();
            Assert.Contains(vm.Chains, c => c.Name == "M3 链式测试");

            // Save config & copy local subscription URL
            sw.Restart();
            vm.SaveCurrent();
            var saveMs = sw.Elapsed.TotalMilliseconds;

            Assert.True(vm.HasSavedConfig);
            Assert.True(vm.HasLocalUrl);
            vm.CopyLocalUrl();
            Assert.Equal(vm.LocalSubscriptionUrl, clipboard.LastCopiedText);

            // Preview generation
            var preview = vm.BuildGenerationPreview();
            Assert.NotNull(preview);
            Assert.True(preview.ProxyCount >= 100u);

            // Applying a preset populates WorkspaceUndo; Ctrl+Z restores the previous custom group
            engine.ApplyTemplate(new TemplateTarget.BuiltinPreset(Preset.Minimal));
            vm.RefreshWorkspace();
            Assert.DoesNotContain(vm.PolicyGroups, g => g.Name == "M3 流媒体");
            Assert.True(vm.UndoAvailable);
            vm.Undo();
            Assert.Contains(vm.PolicyGroups, g => g.Name == "M3 流媒体");

            output.WriteLine(
                $"M3 100-Node ViewModel Timings: search={searchMs:F2} ms, createGroup+expand={createGroupMs:F2} ms, save={saveMs:F2} ms");

            Assert.True(searchMs < 100.0, $"Expected 100-node search < 100 ms, got {searchMs:F2} ms");
            Assert.True(createGroupMs < 100.0, $"Expected 100-node group create+expand < 100 ms, got {createGroupMs:F2} ms");

            shell.PrepareCloseAndShutdown();
        }
        finally
        {
            try
            {
                if (Directory.Exists(dataDir))
                {
                    Directory.Delete(dataDir, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public void InPlaceReconciliation_ZeroCollectionChurn_OnNodeToggleAndTabRevisit()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), $"swiftsub-ux-reg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dataDir);

        try
        {
            using var engine = new RustEngineClient();
            var clipboard = new NullClipboardService();
            using var shell = new MainShellViewModel(engine, new ImmediateDispatcherService(), new NullThemeService());
            shell.StartEngine(new EngineBootOptions(dataDir, Path.Combine(dataDir, "swiftsub.exe"), false, "2.0.0"));

            using var vm = new GeneratorViewModel(engine, shell, clipboard);
            using var configsVm = new ConfigsLibraryViewModel(engine, shell, vm, clipboard);
            using var appSettingsVm = new AppAndUpdateSettingsViewModel(engine, shell, clipboard);

            vm.InitializeFromEngine();
            vm.AddSubscriptionOrNodes(
                "trojan://pw1@a.example.com:443#HK-01\ntrojan://pw2@b.example.com:443#JP-02",
                "TestSub");
            vm.SaveCurrent();
            configsVm.Refresh();

            var originalNodeRef = vm.Nodes[0];
            var originalGroupRef = vm.PolicyGroups[0];

            var nodeCollectionEvents = 0;
            var groupCollectionEvents = 0;
            var configCollectionEvents = 0;
            vm.Nodes.CollectionChanged += (_, _) => nodeCollectionEvents++;
            vm.PolicyGroups.CollectionChanged += (_, _) => groupCollectionEvents++;
            configsVm.Configs.CollectionChanged += (_, _) => configCollectionEvents++;

            // Toggling one node updates Enabled in-place without clearing Nodes or PolicyGroups
            vm.ToggleNodeEnabled(originalNodeRef.Key, !originalNodeRef.Enabled);
            Assert.Same(originalNodeRef, vm.Nodes[0]);
            Assert.Same(originalGroupRef, vm.PolicyGroups[0]);
            Assert.Equal(0, nodeCollectionEvents);
            Assert.Equal(0, groupCollectionEvents);

            // Repeated tab revisits calling Refresh() fire ZERO CollectionChanged events when unchanged
            for (int i = 0; i < 10; i++)
            {
                configsVm.Refresh();
                vm.RefreshAll();
            }

            Assert.Equal(0, configCollectionEvents);
            Assert.Equal(0, nodeCollectionEvents);
            Assert.Equal(0, groupCollectionEvents);

            // Forced Ctrl+F search opens even with <= 10 nodes and Esc dismisses it cleanly
            Assert.False(vm.ShowNodeSearch);
            vm.IsNodeSearchForcedOpen = true;
            Assert.True(vm.ShowNodeSearch);
            Assert.True(vm.TryDismissInlineOverlay());
            Assert.False(vm.ShowNodeSearch);

            // Shell theme cycling keeps AppAndUpdateSettingsViewModel in sync
            appSettingsVm.Load();
            shell.CycleTheme();
            Assert.Equal(shell.ThemeMode, appSettingsVm.ThemeMode);

            shell.PrepareCloseAndShutdown();
        }
        finally
        {
            try
            {
                if (Directory.Exists(dataDir))
                {
                    Directory.Delete(dataDir, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public void CollectionSync_ReconcileViewModels_And_ReconcileByKey_PreserveIdentityOnReorderAndScale()
    {
        var items = new System.Collections.ObjectModel.ObservableCollection<MutableBox>();
        var initial = Enumerable.Range(0, 500).Select(i => (Key: $"k{i}", Value: i)).ToList();

        CollectionSync.ReconcileViewModels(
            items,
            initial,
            b => b.Key,
            s => s.Key,
            s => new MutableBox(s.Key, s.Value),
            (b, s) => b.Value = s.Value,
            StringComparer.Ordinal);

        Assert.Equal(500, items.Count);
        var ref0 = items[0];
        var ref250 = items[250];
        var ref499 = items[499];

        // Reverse order, drop odd items below 20, insert 2 new items
        var next = initial
            .Where(s => s.Value >= 20 || s.Value % 2 == 0)
            .Reverse()
            .ToList();
        next.Insert(0, ("new-head", 9001));
        next.Add(("new-tail", 9002));

        CollectionSync.ReconcileViewModels(
            items,
            next,
            b => b.Key,
            s => s.Key,
            s => new MutableBox(s.Key, s.Value),
            (b, s) => b.Value = s.Value,
            StringComparer.Ordinal);

        Assert.Equal(next.Count, items.Count);
        Assert.Equal("new-head", items[0].Key);
        Assert.Equal("new-tail", items[^1].Key);
        Assert.Same(ref499, items[1]);
        Assert.Same(ref250, items.Single(x => x.Key == "k250"));
        Assert.Same(ref0, items[^2]);

        // ReconcileByKey reorder + update check
        var records = new System.Collections.ObjectModel.ObservableCollection<string>(["a", "b", "c", "d"]);
        CollectionSync.ReconcileByKey(records, ["d", "b", "e", "a"], s => s, StringComparer.Ordinal);
        Assert.Equal(["d", "b", "e", "a"], records);
    }

    [Fact]
    public void CollectionSync_SubsequenceFastPath_ClearFilterFrom10To1000PreservesSurvivingIdentity()
    {
        var items = new System.Collections.ObjectModel.ObservableCollection<MutableBox>();
        var full = Enumerable.Range(0, 1000).Select(i => (Key: $"k{i:D4}", Value: i)).ToList();
        var filtered = full.Where(x => x.Value % 100 == 0).ToList(); // 10 items

        CollectionSync.ReconcileViewModels(
            items,
            filtered,
            b => b.Key,
            s => s.Key,
            s => new MutableBox(s.Key, s.Value),
            (b, s) => b.Value = s.Value,
            StringComparer.Ordinal);

        Assert.Equal(10, items.Count);
        var survivingRefs = items.ToDictionary(x => x.Key, x => x, StringComparer.Ordinal);

        var sw = Stopwatch.StartNew();
        CollectionSync.ReconcileViewModels(
            items,
            full,
            b => b.Key,
            s => s.Key,
            s => new MutableBox(s.Key, s.Value),
            (b, s) => b.Value = s.Value,
            StringComparer.Ordinal);
        var elapsedMs = sw.Elapsed.TotalMilliseconds;

        Assert.Equal(1000, items.Count);
        for (int i = 0; i < 1000; i++)
        {
            Assert.Equal($"k{i:D4}", items[i].Key);
            if (survivingRefs.TryGetValue(items[i].Key, out var prevRef))
            {
                Assert.Same(prevRef, items[i]);
            }
        }

        output.WriteLine($"CollectionSync subsequence restore 10->1000 took {elapsedMs:F2} ms");
        Assert.True(elapsedMs < 200.0, $"Expected fast subsequence reconcile < 200ms, got {elapsedMs:F2} ms");
    }

    [Fact]
    public void MainShellViewModel_RecoversFromDispatcherRefusal_And_IgnoresPostDisposeEvents()
    {
        var queue = new Queue<Action>();
        var flakyDispatcher = new ToggleableDispatcherService(queue) { AcceptEnqueue = false };
        using var engine = new MockEngineClient();
        var shell = new MainShellViewModel(engine, flakyDispatcher, new NullThemeService());
        shell.StartEngine(new EngineBootOptions("mock", "swiftsub.exe", false, AppMetadata.Version));

        var received = new List<EngineEvent>();
        shell.EngineEventDispatched += (_, ev) => received.Add(ev);

        // First event fails TryEnqueue; drain flag must reset so subsequent events still dispatch once dispatcher accepts.
        engine.EmitEvent(new EngineEvent.Toast(ToastSeverity.Info, "queued-while-refused"));
        Assert.Empty(queue);

        flakyDispatcher.AcceptEnqueue = true;
        engine.EmitEvent(new EngineEvent.Toast(ToastSeverity.Success, "queued-after-recover"));
        Assert.Single(queue);
        queue.Dequeue()();

        Assert.Equal(2, received.Count);
        Assert.Equal("queued-after-recover", shell.ToastMessage);

        // Disposing drops any subsequent late events cleanly.
        shell.Dispose();
        engine.EmitEvent(new EngineEvent.Toast(ToastSeverity.Error, "late-after-dispose"));
        Assert.Empty(queue);
        Assert.Equal(2, received.Count);
    }

    [Fact]
    public void MainShellViewModel_CoalescesDuplicateStateChangedEventsInSameDispatchBatch()
    {
        var queue = new Queue<Action>();
        var deferredDispatcher = new QueuedDispatcherService(queue);
        using var engine = new MockEngineClient();
        using var shell = new MainShellViewModel(engine, deferredDispatcher, new NullThemeService());
        shell.StartEngine(new EngineBootOptions("mock", "swiftsub.exe", false, "2.0.1"));

        var received = new List<EngineEvent>();
        shell.EngineEventDispatched += (_, ev) => received.Add(ev);

        // Emit a burst of redundant StateChanged events plus two distinct Toasts before UI drains
        engine.EmitEvent(new EngineEvent.StateChanged(StateDomain.NodesAndSubscriptions, 1));
        engine.EmitEvent(new EngineEvent.StateChanged(StateDomain.GeneratorWorkspace, 2));
        engine.EmitEvent(new EngineEvent.StateChanged(StateDomain.NodesAndSubscriptions, 3));
        engine.EmitEvent(new EngineEvent.Toast(ToastSeverity.Info, "first"));
        engine.EmitEvent(new EngineEvent.StateChanged(StateDomain.SavedConfigs, 4));
        engine.EmitEvent(new EngineEvent.StateChanged(StateDomain.SavedConfigs, 5));
        engine.EmitEvent(new EngineEvent.Toast(ToastSeverity.Success, "second"));

        // Only a single drain callback should be scheduled for the whole burst
        Assert.Single(queue);
        while (queue.Count > 0)
        {
            queue.Dequeue()();
        }

        // Duplicate NodesAndSubscriptions, covered GeneratorWorkspace, and duplicate SavedConfigs are coalesced;
        // both Toasts are preserved in exact order.
        Assert.Equal(4, received.Count);
        Assert.Equal(new EngineEvent.StateChanged(StateDomain.NodesAndSubscriptions, 1), received[0]);
        Assert.Equal(new EngineEvent.Toast(ToastSeverity.Info, "first"), received[1]);
        Assert.Equal(new EngineEvent.StateChanged(StateDomain.SavedConfigs, 4), received[2]);
        Assert.Equal(new EngineEvent.Toast(ToastSeverity.Success, "second"), received[3]);
    }

    private sealed class MutableBox(string key, int value)
    {
        public string Key { get; } = key;
        public int Value { get; set; } = value;
    }

    private sealed class QueuedDispatcherService(Queue<Action> queue) : IDispatcherService
    {
        public bool TryEnqueue(Action action)
        {
            queue.Enqueue(action);
            return true;
        }
    }

    private sealed class ToggleableDispatcherService(Queue<Action> queue) : IDispatcherService
    {
        public bool AcceptEnqueue { get; set; } = true;

        public bool TryEnqueue(Action action)
        {
            if (!AcceptEnqueue)
            {
                return false;
            }

            queue.Enqueue(action);
            return true;
        }
    }
}
