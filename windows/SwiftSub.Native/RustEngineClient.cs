using System.Diagnostics.CodeAnalysis;
using Gen = SwiftSub.Native.Generated;
using SwiftSub.Native.Internal;
using SwiftSub.Native.Models;

namespace SwiftSub.Native;

/// <summary>
/// Production <see cref="IEngineClient"/> backed by the native Rust <c>swiftsub_ffi.dll</c>.
/// </summary>
public sealed class RustEngineClient : IEngineClient
{
    private readonly Lock _lifecycleLock = new();
    private Gen.SwiftSubEngine? _engine;
    private bool _disposed;

    public bool IsStarted
    {
        get
        {
            lock (_lifecycleLock)
            {
                return _engine is not null;
            }
        }
    }

    public event EventHandler<EngineEvent>? EventReceived;

    // -------------------------------------------------------------------------
    // Process-level free helpers & M0 smoke helpers
    // -------------------------------------------------------------------------

    public string GetCoreVersion() =>
        Call(() => Gen.SwiftsubFfiMethods.CoreVersion());

    public EngineRuntimeInfo GetRuntimeInfo() =>
        Call(() =>
        {
            var dto = Gen.SwiftsubFfiMethods.GetEngineRuntimeInfo();
            return new EngineRuntimeInfo(dto.CoreVersion, dto.SupportedRegionCount);
        });

    public string PingErrorMapping(bool triggerValidationError) =>
        Call(() => Gen.SwiftsubFfiMethods.PingErrorMapping(triggerValidationError));

    public string ResolveDataDir(string exeDir) =>
        Call(() => Gen.SwiftsubFfiMethods.ResolveDataDir(exeDir));

    public ISingleInstanceGuard? AcquireSingleInstance(string dataDir) =>
        Call<ISingleInstanceGuard?>(() =>
        {
            var handle = Gen.SwiftsubFfiMethods.AcquireSingleInstance(dataDir);
            return handle is null ? null : new NativeSingleInstanceGuard(handle);
        });

    public ImportInputPreview InspectImportInput(string rawText) =>
        Call(() => FfiConverters.FromDto(Gen.SwiftsubFfiMethods.InspectImportInput(rawText)));

    public QrSvgResult EncodeQrSvg(string content) =>
        Call(() => FfiConverters.FromDto(Gen.SwiftsubFfiMethods.EncodeQrSvg(content)));

    public string? DetectMihomoBinary() =>
        Call(() => Gen.SwiftsubFfiMethods.DetectMihomoBinary());

    public string BuildLanFirewallCommand(string exePath, ushort port) =>
        Call(() => Gen.SwiftsubFfiMethods.BuildLanFirewallCommand(exePath, port));

    // -------------------------------------------------------------------------
    // Engine Lifecycle
    // -------------------------------------------------------------------------

    public EngineBootResult Start(EngineBootOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_lifecycleLock)
        {
            if (_engine is not null)
            {
                throw new SwiftSubEngineException(EngineErrorKind.Busy, "Engine has already been started.");
            }

            var bridge = new EventListenerBridge(this);
            var engine = Call(() => Gen.SwiftSubEngine.Start(FfiConverters.ToDto(options), bridge));
            _engine = engine;
            return Call(() => FfiConverters.FromDto(engine.GetBootResult()));
        }
    }

    public EngineBootResult GetBootResult() =>
        CallEngine(e => FfiConverters.FromDto(e.GetBootResult()));

    public void PrepareClose() =>
        CallEngine(e => e.PrepareClose());

    public void Shutdown()
    {
        Gen.SwiftSubEngine? engine;
        lock (_lifecycleLock)
        {
            engine = _engine;
            _engine = null;
        }

        if (engine is null)
        {
            return;
        }

        try
        {
            Call(() => engine.Shutdown());
        }
        finally
        {
            engine.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Shutdown();
    }

    // -------------------------------------------------------------------------
    // UI Preferences
    // -------------------------------------------------------------------------

    public string? GetUiPreference(string key) =>
        CallEngine(e => e.GetUiPreference(key));

    public void SetUiPreference(string key, string value) =>
        CallEngine(e => e.SetUiPreference(key, value));

    // -------------------------------------------------------------------------
    // Domain 1: Settings, Backup, DNS, Rule Sources
    // -------------------------------------------------------------------------

    public AppSettings GetAppSettings() =>
        CallEngine(e => FfiConverters.FromDto(e.GetAppSettings()));

    public void SetThemeMode(ThemeMode mode) =>
        CallEngine(e => e.SetThemeMode(FfiConverters.ToDto(mode)));

    public void SetCloseToTray(bool enabled) =>
        CallEngine(e => e.SetCloseToTray(enabled));

    public void SetAutoStart(bool enabled) =>
        CallEngine(e => e.SetAutoStart(enabled));

    public void SetFetchProxy(FetchProxyMode mode, string? customUrl) =>
        CallEngine(e => e.SetFetchProxy(FfiConverters.ToDto(mode), customUrl));

    public void SetMihomoBinaryPath(string? path) =>
        CallEngine(e => e.SetMihomoBinaryPath(path));

    public string SetUpdateMirror(string mirrorUrl) =>
        CallEngine(e => e.SetUpdateMirror(mirrorUrl));

    public void CheckForUpdates() =>
        CallEngine(e => e.CheckForUpdates());

    public void DownloadAppUpdate(string downloadUrl, string assetName, string? sha256Url) =>
        CallEngine(e => e.DownloadAppUpdate(downloadUrl, assetName, sha256Url));

    public void CancelAppUpdateDownload() =>
        CallEngine(e => e.CancelAppUpdateDownload());

    public void ExportBackup(string destPath, string? passphrase) =>
        CallEngine(e => e.ExportBackup(destPath, passphrase));

    public BackupPreview InspectBackup(string srcPath, string? passphrase) =>
        CallEngine(e => FfiConverters.FromDto(e.InspectBackup(srcPath, passphrase)));

    public BackupPreview StageBackupRestore(string srcPath, string? passphrase) =>
        CallEngine(e => FfiConverters.FromDto(e.StageBackupRestore(srcPath, passphrase)));

    public GenerationDefaults GetGenerationDefaults() =>
        CallEngine(e => FfiConverters.FromDto(e.GetGenerationDefaults()));

    public GenerationDefaults SaveGenerationDefaults(SaveGenerationDefaultsInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return CallEngine(e => FfiConverters.FromDto(e.SaveGenerationDefaults(FfiConverters.ToDto(input))));
    }

    public string ConvertDnsFormToYaml(DnsForm form)
    {
        ArgumentNullException.ThrowIfNull(form);
        return CallEngine(e => e.ConvertDnsFormToYaml(FfiConverters.ToDto(form)));
    }

    public DnsForm ConvertDnsYamlToForm(string yaml) =>
        CallEngine(e => FfiConverters.FromDto(e.ConvertDnsYamlToForm(yaml)));

    public RuleSourceState SaveRuleProviderMirror(string baseUrl) =>
        CallEngine(e => FfiConverters.FromDto(e.SaveRuleProviderMirror(baseUrl)));

    public void TriggerBuiltinRulesUpdate() =>
        CallEngine(e => e.TriggerBuiltinRulesUpdate());

    // -------------------------------------------------------------------------
    // Domain 2: Subscriptions & Nodes
    // -------------------------------------------------------------------------

    public NodesSidebarSnapshot GetNodesSnapshot(string? searchQuery = null) =>
        CallEngine(e => FfiConverters.FromDto(e.GetNodesSnapshot(searchQuery)));

    public AddSourceResult AddSubscriptionOrNodes(AddSourceInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return CallEngine(e => FfiConverters.FromDto(e.AddSubscriptionOrNodes(FfiConverters.ToDto(input))));
    }

    public SubscriptionsDialogSnapshot GetSubscriptionsAndLogs(uint logLimit = 50) =>
        CallEngine(e => FfiConverters.FromDto(e.GetSubscriptionsAndLogs(logLimit)));

    public void RefreshSubscription(long subId) =>
        CallEngine(e => e.RefreshSubscription(subId));

    public uint RefreshAllSubscriptions() =>
        CallEngine(e => e.RefreshAllSubscriptions());

    public void DeleteSubscription(long subId) =>
        CallEngine(e => e.DeleteSubscription(subId));

    public void ToggleNodeEnabled(string nodeKey, bool enabled) =>
        CallEngine(e => e.ToggleNodeEnabled(nodeKey, enabled));

    public uint BatchToggleNodes(IReadOnlyList<string> nodeKeys, BatchToggleMode mode)
    {
        ArgumentNullException.ThrowIfNull(nodeKeys);
        return CallEngine(e => e.BatchToggleNodes([.. nodeKeys], FfiConverters.ToDto(mode)));
    }

    public uint BatchRenameNodes(BatchRenameInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return CallEngine(e => e.BatchRenameNodes(FfiConverters.ToDto(input)));
    }

    public void DeleteNode(string nodeKey) =>
        CallEngine(e => e.DeleteNode(nodeKey));

    public void ReorderWorkspaceNode(string fromKey, string toKey) =>
        CallEngine(e => e.ReorderWorkspaceNode(fromKey, toKey));

    public NodeEditDetail GetNodeEditDetail(string nodeKey) =>
        CallEngine(e => FfiConverters.FromDto(e.GetNodeEditDetail(nodeKey)));

    public void SaveNodeEdit(string nodeKey, string newName, string proxyYaml) =>
        CallEngine(e => e.SaveNodeEdit(nodeKey, newName, proxyYaml));

    public string ExportNodeShareLink(string nodeKey) =>
        CallEngine(e => e.ExportNodeShareLink(nodeKey));

    // -------------------------------------------------------------------------
    // Domain 3: Generator Workspace
    // -------------------------------------------------------------------------

    public GeneratorWorkspaceSnapshot GetGeneratorSnapshot() =>
        CallEngine(e => FfiConverters.FromDto(e.GetGeneratorSnapshot()));

    public PolicyGroupDetail GetPolicyGroupDetail(string groupId, string? memberSearch = null) =>
        CallEngine(e => FfiConverters.FromDto(e.GetPolicyGroupDetail(groupId, memberSearch)));

    public string CreatePolicyGroup(string name, GroupKind kind) =>
        CallEngine(e => e.CreatePolicyGroup(name, FfiConverters.ToDto(kind)));

    public void UpdatePolicyGroupSettings(UpdatePolicyGroupInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        CallEngine(e => e.UpdatePolicyGroupSettings(FfiConverters.ToDto(input)));
    }

    public void TogglePolicyGroup(string groupId, bool enabled) =>
        CallEngine(e => e.TogglePolicyGroup(groupId, enabled));

    public void DeletePolicyGroup(string groupId) =>
        CallEngine(e => e.DeletePolicyGroup(groupId));

    public void ReorderPolicyGroup(string fromId, string toId) =>
        CallEngine(e => e.ReorderPolicyGroup(fromId, toId));

    public void ResetBuiltinGroupDefaults(string groupId) =>
        CallEngine(e => e.ResetBuiltinGroupDefaults(groupId));

    public void RestoreBuiltinGroup(string moduleId) =>
        CallEngine(e => e.RestoreBuiltinGroup(moduleId));

    public void SetGroupIncludeAllNodes(string groupId, bool includeAll) =>
        CallEngine(e => e.SetGroupIncludeAllNodes(groupId, includeAll));

    public void SetGroupMember(string groupId, string member, bool included) =>
        CallEngine(e => e.SetGroupMember(groupId, member, included));

    public void BatchSetGroupMembers(string groupId, IReadOnlyList<string> members, bool included)
    {
        ArgumentNullException.ThrowIfNull(members);
        CallEngine(e => e.BatchSetGroupMembers(groupId, [.. members], included));
    }

    public void ReorderGroupMember(string groupId, string fromMember, string toMember) =>
        CallEngine(e => e.ReorderGroupMember(groupId, fromMember, toMember));

    public void UpsertFilterGroup(UpsertFilterGroupInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        CallEngine(e => e.UpsertFilterGroup(FfiConverters.ToDto(input)));
    }

    public void DeleteFilterGroup(string name) =>
        CallEngine(e => e.DeleteFilterGroup(name));

    public void UpsertChain(UpsertChainInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        CallEngine(e => e.UpsertChain(FfiConverters.ToDto(input)));
    }

    public void ToggleChain(string name, bool enabled) =>
        CallEngine(e => e.ToggleChain(name, enabled));

    public void DeleteChain(string name) =>
        CallEngine(e => e.DeleteChain(name));

    public IReadOnlyList<RuleCatalogCandidate> SearchRuleCatalog(
        string targetGroup,
        string? sourceFilter = null,
        string? query = null) =>
        CallEngine(e => Array.ConvertAll(e.SearchRuleCatalog(targetGroup, sourceFilter, query), FfiConverters.FromDto));

    public void AddCatalogRulesToGroup(string targetGroup, IReadOnlyList<string> ruleIds, bool moveExisting)
    {
        ArgumentNullException.ThrowIfNull(ruleIds);
        CallEngine(e => e.AddCatalogRulesToGroup(targetGroup, [.. ruleIds], moveExisting));
    }

    public RuleSetItem AddCustomRuleUrl(string targetGroup, string url) =>
        CallEngine(e => FfiConverters.FromDto(e.AddCustomRuleUrl(targetGroup, url)));

    public void UpdateRuleSetMetadata(UpdateRuleSetMetaInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        CallEngine(e => e.UpdateRuleSetMetadata(FfiConverters.ToDto(input)));
    }

    public void ToggleRuleSet(string ruleId, bool enabled) =>
        CallEngine(e => e.ToggleRuleSet(ruleId, enabled));

    public void RemoveRuleSet(string ruleId) =>
        CallEngine(e => e.RemoveRuleSet(ruleId));

    public ulong RequestRuleContent(string ruleId, bool forceRefresh) =>
        CallEngine(e => e.RequestRuleContent(ruleId, forceRefresh));

    public void SaveRuleContentOverride(string ruleId, string content, bool draftOnly) =>
        CallEngine(e => e.SaveRuleContentOverride(ruleId, content, draftOnly));

    public void RevertRuleContentOverride(string ruleId) =>
        CallEngine(e => e.RevertRuleContentOverride(ruleId));

    public void UpsertManualRule(uint? editIndex, string? targetHint, string line) =>
        CallEngine(e => e.UpsertManualRule(editIndex, targetHint, line));

    public void ToggleManualRule(uint index, bool enabled) =>
        CallEngine(e => e.ToggleManualRule(index, enabled));

    public void DeleteManualRule(uint index) =>
        CallEngine(e => e.DeleteManualRule(index));

    public void ApplyRuleRepair(string customRulesText) =>
        CallEngine(e => e.ApplyRuleRepair(customRulesText));

    public void RevertRuleRepair() =>
        CallEngine(e => e.RevertRuleRepair());

    public void SetWorkspaceDnsOverride(bool enabled) =>
        CallEngine(e => e.SetWorkspaceDnsOverride(enabled));

    public bool WorkspaceUndo() =>
        CallEngine(e => e.WorkspaceUndo());

    public GenerationPreview GetGenerationPreview() =>
        CallEngine(e => FfiConverters.FromDto(e.GetGenerationPreview()));

    // -------------------------------------------------------------------------
    // Domain 4: Independent Template Editor
    // -------------------------------------------------------------------------

    public TemplatesList ListTemplates() =>
        CallEngine(e => FfiConverters.FromDto(e.ListTemplates()));

    public void ApplyTemplate(TemplateTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        CallEngine(e => e.ApplyTemplate(FfiConverters.ToDto(target)));
    }

    public void DeleteCustomTemplate(long templateId) =>
        CallEngine(e => e.DeleteCustomTemplate(templateId));

    public TemplateEditorSnapshot OpenTemplateEditor(OpenTemplateMode mode)
    {
        ArgumentNullException.ThrowIfNull(mode);
        return CallEngine(e => FfiConverters.FromDto(e.OpenTemplateEditor(FfiConverters.ToDto(mode))));
    }

    public TemplateEditorSnapshot TemplateEditorMutate(TemplateEditorAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return CallEngine(e => FfiConverters.FromDto(e.TemplateEditorMutate(FfiConverters.ToDto(action))));
    }

    public long SaveTemplateEditor() =>
        CallEngine(e => e.SaveTemplateEditor());

    public void CloseTemplateEditor() =>
        CallEngine(e => e.CloseTemplateEditor());

    // -------------------------------------------------------------------------
    // Domain 5: Saved Configs Library & Visual Editor
    // -------------------------------------------------------------------------

    public IReadOnlyList<SavedConfigCard> ListSavedConfigs() =>
        CallEngine(e => Array.ConvertAll(e.ListSavedConfigs(), FfiConverters.FromDto));

    public SavedConfigCard SaveGeneratedConfig(bool saveAsNew, string? name = null) =>
        CallEngine(e => FfiConverters.FromDto(e.SaveGeneratedConfig(saveAsNew, name)));

    public SavedConfigCard ImportYamlConfigFile(string filePath, string? name = null) =>
        CallEngine(e => FfiConverters.FromDto(e.ImportYamlConfigFile(filePath, name)));

    public void DeleteSavedConfig(string configId) =>
        CallEngine(e => e.DeleteSavedConfig(configId));

    public SavedConfigCard RotateSavedConfigToken(string configId) =>
        CallEngine(e => FfiConverters.FromDto(e.RotateSavedConfigToken(configId)));

    public IReadOnlyList<ConfigRevision> ListConfigRevisions(string configId) =>
        CallEngine(e => Array.ConvertAll(e.ListConfigRevisions(configId), FfiConverters.FromDto));

    public SavedConfigCard RollbackConfigRevision(string configId, long revisionId) =>
        CallEngine(e => FfiConverters.FromDto(e.RollbackConfigRevision(configId, revisionId)));

    public string ExportSingboxJson(string destPath, string? configId = null) =>
        CallEngine(e => e.ExportSingboxJson(destPath, configId));

    public void RunMihomoCheck(string yaml) =>
        CallEngine(e => e.RunMihomoCheck(yaml));

    public OpenSavedConfigResult OpenSavedConfigForEdit(string configId) =>
        CallEngine(e => FfiConverters.FromDto(e.OpenSavedConfigForEdit(configId)));

    public SavedEditorSnapshot GetSavedEditorSnapshot() =>
        CallEngine(e => FfiConverters.FromDto(e.GetSavedEditorSnapshot()));

    public SavedEditorSnapshot SavedEditorMutate(SavedEditorAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return CallEngine(e => FfiConverters.FromDto(e.SavedEditorMutate(FfiConverters.ToDto(action))));
    }

    public SavedEditorSnapshot SavedEditorUndo(bool redo) =>
        CallEngine(e => FfiConverters.FromDto(e.SavedEditorUndo(redo)));

    public string SavedEditorGetRawYaml() =>
        CallEngine(e => e.SavedEditorGetRawYaml());

    public SavedEditorSnapshot SavedEditorApplyRawYaml(string yaml) =>
        CallEngine(e => FfiConverters.FromDto(e.SavedEditorApplyRawYaml(yaml)));

    public SavedEditorSnapshot SavedEditorReloadExternal() =>
        CallEngine(e => FfiConverters.FromDto(e.SavedEditorReloadExternal()));

    public SavedEditorSnapshot SavedEditorDiscardCorruptDraft() =>
        CallEngine(e => FfiConverters.FromDto(e.SavedEditorDiscardCorruptDraft()));

    public SavedConfigCard SavedEditorSave(bool saveAsNew, string? newName = null, bool acceptExternal = false) =>
        CallEngine(e => FfiConverters.FromDto(e.SavedEditorSave(saveAsNew, newName, acceptExternal)));

    public SavedEditorSnapshot SavedEditorImportFromSource(long subId, bool replaceRemoved) =>
        CallEngine(e => FfiConverters.FromDto(e.SavedEditorImportFromSource(subId, replaceRemoved)));

    // -------------------------------------------------------------------------
    // Domain 6: Local / LAN HTTP Server & Clash Verge Import
    // -------------------------------------------------------------------------

    public ServerStatus GetServerStatus() =>
        CallEngine(e => FfiConverters.FromDto(e.GetServerStatus()));

    public ServerStatus SetServerFixedPort(ushort? port) =>
        CallEngine(e => FfiConverters.FromDto(e.SetServerFixedPort(port)));

    public ServerStatus SetServerLanEnabled(bool enabled) =>
        CallEngine(e => FfiConverters.FromDto(e.SetServerLanEnabled(enabled)));

    public ServerStatus SetServerLanHost(string? host) =>
        CallEngine(e => FfiConverters.FromDto(e.SetServerLanHost(host)));

    public ServerStatus SetServerLanPrivateOnly(bool enabled) =>
        CallEngine(e => FfiConverters.FromDto(e.SetServerLanPrivateOnly(enabled)));

    public void RefreshLanInterfaces() =>
        CallEngine(e => e.RefreshLanInterfaces());

    public void ImportToClashVerge(string? configId = null) =>
        CallEngine(e => e.ImportToClashVerge(configId));

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private Gen.SwiftSubEngine RequireEngine()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_lifecycleLock)
        {
            return _engine ?? throw new SwiftSubEngineException(
                EngineErrorKind.Internal,
                "SwiftSubEngine has not been started. Call Start(...) first.");
        }
    }

    private T CallEngine<T>(Func<Gen.SwiftSubEngine, T> action)
    {
        var engine = RequireEngine();
        return Call(() => action(engine));
    }

    private void CallEngine(Action<Gen.SwiftSubEngine> action)
    {
        var engine = RequireEngine();
        Call(() => action(engine));
    }

    private static T Call<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Gen.SwiftSubException ex)
        {
            throw FfiConverters.MapException(ex);
        }
    }

    private static void Call(Action action)
    {
        try
        {
            action();
        }
        catch (Gen.SwiftSubException ex)
        {
            throw FfiConverters.MapException(ex);
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Never let C# event subscribers throw across the native UniFFI callback boundary.")]
    private void DispatchNativeEvent(Gen.EngineEvent nativeEvent)
    {
        var handler = EventReceived;
        if (handler is null)
        {
            return;
        }

        EngineEvent mapped;
        try
        {
            mapped = FfiConverters.FromDto(nativeEvent);
        }
        catch
        {
            return;
        }

        foreach (var entry in handler.GetInvocationList())
        {
            try
            {
                ((EventHandler<EngineEvent>)entry).Invoke(this, mapped);
            }
            catch
            {
                // Isolate subscriber exceptions so callbacks never fail sibling listeners or unwind into Rust.
            }
        }
    }

    private sealed class EventListenerBridge(RustEngineClient owner) : Gen.EngineEventListener
    {
        public void OnEvent(Gen.EngineEvent @event) => owner.DispatchNativeEvent(@event);
    }

    private sealed class NativeSingleInstanceGuard(Gen.SingleInstanceHandle handle) : ISingleInstanceGuard
    {
        private readonly Gen.SingleInstanceHandle _handle = handle;
        private bool _disposed;

        public bool PollWakeup()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _handle.PollWakeup();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _handle.Dispose();
        }
    }
}
