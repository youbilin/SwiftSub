using SwiftSub.Native.Models;

namespace SwiftSub.Native;

/// <summary>
/// In-memory mock implementation of <see cref="IEngineClient"/> for ViewModel unit tests and UI previews.
/// </summary>
public class MockEngineClient : IEngineClient
{
    private readonly Dictionary<string, string> _prefs = new(StringComparer.Ordinal);

    public string CoreVersion { get; set; } = "1.1.0-mock";
    public uint SupportedRegionCount { get; set; } = 18;
    public bool IsStarted { get; protected set; }

    public event EventHandler<EngineEvent>? EventReceived;

    public void EmitEvent(EngineEvent ev) => EventReceived?.Invoke(this, ev);

    public virtual string GetCoreVersion() => CoreVersion;

    public virtual EngineRuntimeInfo GetRuntimeInfo() =>
        new(CoreVersion, SupportedRegionCount);

    public virtual string PingErrorMapping(bool triggerValidationError)
    {
        if (triggerValidationError)
        {
            throw new SwiftSubEngineException(
                EngineErrorKind.Validation,
                "simulated validation error from mock",
                field: "ping",
                line: 1);
        }

        return $"pong:{CoreVersion}";
    }

    public virtual string ResolveDataDir(string exeDir) => Path.Combine(exeDir, "mock-data");

    public virtual ISingleInstanceGuard? AcquireSingleInstance(string dataDir) => new MockSingleInstanceGuard();

    public virtual ImportInputPreview InspectImportInput(string rawText) =>
        string.IsNullOrWhiteSpace(rawText)
            ? new(ImportInputKind.Empty, 0, "请输入订阅链接或节点")
            : new(ImportInputKind.NodeLinksOrBase64, 1, "mock preview");

    public virtual QrSvgResult EncodeQrSvg(string content) =>
        new($"<svg><!-- {content} --></svg>", 21);

    public virtual string? DetectMihomoBinary() => null;

    public virtual string BuildLanFirewallCommand(string exePath, ushort port) =>
        $"netsh advfirewall firewall add rule name=\"SwiftSub\" dir=in action=allow program=\"{exePath}\" protocol=TCP localport={port}";

    public virtual EngineBootResult Start(EngineBootOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        IsStarted = true;
        return GetBootResult();
    }

    public virtual EngineBootResult GetBootResult() =>
        new(null, null, false, GetServerStatus(), GetAppSettings());

    public virtual void PrepareClose() { }

    public virtual void Shutdown() => IsStarted = false;

    public virtual void Dispose()
    {
        Shutdown();
        GC.SuppressFinalize(this);
    }

    public virtual string? GetUiPreference(string key) =>
        _prefs.TryGetValue(key, out var val) ? val : null;

    public virtual void SetUiPreference(string key, string value) =>
        _prefs[key] = value;

    public virtual AppSettings GetAppSettings() =>
        new("mock-data", ThemeMode.System, true, false, FetchProxyMode.System, string.Empty, null, false, null, true, null, "youbilin/SwiftSub", string.Empty, false);

    public virtual void SetThemeMode(ThemeMode mode) { }
    public virtual void SetCloseToTray(bool enabled) { }
    public virtual void SetAutoStart(bool enabled) { }
    public virtual void SetFetchProxy(FetchProxyMode mode, string? customUrl) { }
    public virtual void SetMihomoBinaryPath(string? path) { }
    public virtual string SetUpdateMirror(string mirrorUrl) => mirrorUrl;
    public virtual void CheckForUpdates() { }
    public virtual void DownloadAppUpdate(string downloadUrl, string assetName, string? sha256Url) { }
    public virtual void CancelAppUpdateDownload() { }
    public virtual void ExportBackup(string destPath, string? passphrase) { }
    public virtual BackupPreview InspectBackup(string srcPath, string? passphrase) => new(srcPath, passphrase is not null, 0, 0, 0);
    public virtual BackupPreview StageBackupRestore(string srcPath, string? passphrase) => new(srcPath, passphrase is not null, 0, 0, 0);

    public virtual GenerationDefaults GetGenerationDefaults() =>
        new(7890, false, "https://www.gstatic.com/generate_204", 300, 50,
            new DnsForm(new Dictionary<string, bool>(), new Dictionary<string, string>(), new Dictionary<string, string>(), new Dictionary<string, string>(), "fake-ip", "blacklist", string.Empty),
            string.Empty, string.Empty, null);

    public virtual GenerationDefaults SaveGenerationDefaults(SaveGenerationDefaultsInput input) => GetGenerationDefaults();
    public virtual string ConvertDnsFormToYaml(DnsForm form) => "enable: true\n";
    public virtual DnsForm ConvertDnsYamlToForm(string yaml) => GetGenerationDefaults().DnsForm;
    public virtual RuleSourceState SaveRuleProviderMirror(string baseUrl) => new(baseUrl, null, false);
    public virtual void TriggerBuiltinRulesUpdate() { }

    public virtual NodesSidebarSnapshot GetNodesSnapshot(string? searchQuery = null) => new([], 0, 0, 0, []);
    public virtual AddSourceResult AddSubscriptionOrNodes(AddSourceInput input) => new(0, 0, 0, "mock");
    public virtual SubscriptionsDialogSnapshot GetSubscriptionsAndLogs(uint logLimit = 50) => new([], []);
    public virtual void RefreshSubscription(long subId) { }
    public virtual uint RefreshAllSubscriptions() => 0;
    public virtual void DeleteSubscription(long subId) { }
    public virtual void ToggleNodeEnabled(string nodeKey, bool enabled) { }
    public virtual uint BatchToggleNodes(IReadOnlyList<string> nodeKeys, BatchToggleMode mode) => 0;
    public virtual uint BatchRenameNodes(BatchRenameInput input) => 0;
    public virtual void DeleteNode(string nodeKey) { }
    public virtual void ReorderWorkspaceNode(string fromKey, string toKey) { }
    public virtual NodeEditDetail GetNodeEditDetail(string nodeKey) => new(nodeKey, nodeKey, string.Empty, null);
    public virtual void SaveNodeEdit(string nodeKey, string newName, string proxyYaml) { }
    public virtual string ExportNodeShareLink(string nodeKey) => string.Empty;

    public virtual GeneratorWorkspaceSnapshot GetGeneratorSnapshot() =>
        new("SwiftSub", null, string.Empty, null, null, false, Preset.Standard, null, false, null, false, string.Empty, [], [], [], [], []);

    public virtual PolicyGroupDetail GetPolicyGroupDetail(string groupId, string? memberSearch = null) =>
        new(new PolicyGroupSummary(groupId, groupId, string.Empty, GroupKind.Select, false, false, false, true, true, 0, 0, 0, true, true), null, null, null, null, [], [], [], []);

    public virtual string CreatePolicyGroup(string name, GroupKind kind) => name;
    public virtual void UpdatePolicyGroupSettings(UpdatePolicyGroupInput input) { }
    public virtual void TogglePolicyGroup(string groupId, bool enabled) { }
    public virtual void DeletePolicyGroup(string groupId) { }
    public virtual void ReorderPolicyGroup(string fromId, string toId) { }
    public virtual void ResetBuiltinGroupDefaults(string groupId) { }
    public virtual void RestoreBuiltinGroup(string moduleId) { }
    public virtual void SetGroupIncludeAllNodes(string groupId, bool includeAll) { }
    public virtual void SetGroupMember(string groupId, string member, bool included) { }
    public virtual void BatchSetGroupMembers(string groupId, IReadOnlyList<string> members, bool included) { }
    public virtual void ReorderGroupMember(string groupId, string fromMember, string toMember) { }
    public virtual void UpsertFilterGroup(UpsertFilterGroupInput input) { }
    public virtual void DeleteFilterGroup(string name) { }
    public virtual void UpsertChain(UpsertChainInput input) { }
    public virtual void ToggleChain(string name, bool enabled) { }
    public virtual void DeleteChain(string name) { }
    public virtual IReadOnlyList<RuleCatalogCandidate> SearchRuleCatalog(string targetGroup, string? sourceFilter = null, string? query = null) => [];
    public virtual void AddCatalogRulesToGroup(string targetGroup, IReadOnlyList<string> ruleIds, bool moveExisting) { }
    public virtual RuleSetItem AddCustomRuleUrl(string targetGroup, string url) => new("mock", "mock", url, "domain", "yaml", targetGroup, false, "custom", true, false);
    public virtual void UpdateRuleSetMetadata(UpdateRuleSetMetaInput input) { }
    public virtual void ToggleRuleSet(string ruleId, bool enabled) { }
    public virtual void RemoveRuleSet(string ruleId) { }
    public virtual ulong RequestRuleContent(string ruleId, bool forceRefresh) => 1;
    public virtual void SaveRuleContentOverride(string ruleId, string content, bool draftOnly) { }
    public virtual void RevertRuleContentOverride(string ruleId) { }
    public virtual void UpsertManualRule(uint? editIndex, string? targetHint, string line) { }
    public virtual void ToggleManualRule(uint index, bool enabled) { }
    public virtual void DeleteManualRule(uint index) { }
    public virtual void ApplyRuleRepair(string customRulesText) { }
    public virtual void RevertRuleRepair() { }
    public virtual void SetWorkspaceDnsOverride(bool enabled) { }
    public virtual bool WorkspaceUndo() => false;
    public virtual GenerationPreview GetGenerationPreview() => new("proxies: []\n", 0, 0, 0, [], "{}");

    public virtual TemplatesList ListTemplates() => new([], []);
    public virtual void ApplyTemplate(TemplateTarget target) { }
    public virtual void DeleteCustomTemplate(long templateId) { }
    public virtual TemplateEditorSnapshot OpenTemplateEditor(OpenTemplateMode mode) => new(null, "Mock", Preset.Standard, [], [], [], []);
    public virtual TemplateEditorSnapshot TemplateEditorMutate(TemplateEditorAction action) => new(null, "Mock", Preset.Standard, [], [], [], []);
    public virtual long SaveTemplateEditor() => 1;
    public virtual void CloseTemplateEditor() { }

    public virtual IReadOnlyList<SavedConfigCard> ListSavedConfigs() => [];
    public virtual SavedConfigCard SaveGeneratedConfig(bool saveAsNew, string? name = null) => new("mock-id", name ?? "Mock", true, true, false, 0, 0, 0, string.Empty, 0, string.Empty, null, null);
    public virtual SavedConfigCard ImportYamlConfigFile(string filePath, string? name = null) => new("mock-id", name ?? "Imported", false, false, false, 0, 0, 0, string.Empty, 0, string.Empty, null, null);
    public virtual void DeleteSavedConfig(string configId) { }
    public virtual SavedConfigCard RotateSavedConfigToken(string configId) => new(configId, "Mock", true, true, false, 0, 0, 0, string.Empty, 0, string.Empty, null, null);
    public virtual IReadOnlyList<ConfigRevision> ListConfigRevisions(string configId) => [];
    public virtual SavedConfigCard RollbackConfigRevision(string configId, long revisionId) => new(configId, "Mock", true, true, false, 0, 0, 0, string.Empty, 0, string.Empty, null, null);
    public virtual string ExportSingboxJson(string destPath, string? configId = null) => destPath;
    public virtual void RunMihomoCheck(string yaml) { }
    public virtual OpenSavedConfigResult OpenSavedConfigForEdit(string configId) => new(OpenSavedConfigRoute.SavedVisualEditor, configId, false, false, null);
    public virtual SavedEditorSnapshot GetSavedEditorSnapshot() => new("mock-id", "Mock", false, false, false, false, false, null, [], [], [], [], 7890, "rule", "info", false, true);
    public virtual SavedEditorSnapshot SavedEditorMutate(SavedEditorAction action) => GetSavedEditorSnapshot();
    public virtual SavedEditorSnapshot SavedEditorUndo(bool redo) => GetSavedEditorSnapshot();
    public virtual string SavedEditorGetRawYaml() => string.Empty;
    public virtual SavedEditorSnapshot SavedEditorApplyRawYaml(string yaml) => GetSavedEditorSnapshot();
    public virtual SavedEditorSnapshot SavedEditorReloadExternal() => GetSavedEditorSnapshot();
    public virtual SavedEditorSnapshot SavedEditorDiscardCorruptDraft() => GetSavedEditorSnapshot();
    public virtual SavedConfigCard SavedEditorSave(bool saveAsNew, string? newName = null, bool acceptExternal = false) => new("mock-id", newName ?? "Mock", false, false, false, 0, 0, 0, string.Empty, 0, string.Empty, null, null);
    public virtual SavedEditorSnapshot SavedEditorImportFromSource(long subId, bool replaceRemoved) => GetSavedEditorSnapshot();

    public virtual ServerStatus GetServerStatus() => new(true, 7899, null, false, true, null, null, [], null);
    public virtual ServerStatus SetServerFixedPort(ushort? port) => GetServerStatus();
    public virtual ServerStatus SetServerLanEnabled(bool enabled) => GetServerStatus();
    public virtual ServerStatus SetServerLanHost(string? host) => GetServerStatus();
    public virtual ServerStatus SetServerLanPrivateOnly(bool enabled) => GetServerStatus();
    public virtual void RefreshLanInterfaces() { }
    public virtual void ImportToClashVerge(string? configId = null) { }

    private sealed class MockSingleInstanceGuard : ISingleInstanceGuard
    {
        public bool PollWakeup() => false;
        public void Dispose() { }
    }
}
