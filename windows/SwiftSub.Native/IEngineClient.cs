using SwiftSub.Native.Models;

namespace SwiftSub.Native;

/// <summary>
/// Public abstraction over the native Rust engine (<c>swiftsub_ffi.dll</c>).
/// Covers process-level helpers, engine lifecycle, event bus, UI preferences, and all 6 business domains.
/// </summary>
public interface IEngineClient : IDisposable
{
    // -------------------------------------------------------------------------
    // Process-level free helpers & M0 smoke helpers
    // -------------------------------------------------------------------------

    string GetCoreVersion();

    EngineRuntimeInfo GetRuntimeInfo();

    string PingErrorMapping(bool triggerValidationError);

    string ResolveDataDir(string exeDir);

    ISingleInstanceGuard? AcquireSingleInstance(string dataDir);

    ImportInputPreview InspectImportInput(string rawText);

    QrSvgResult EncodeQrSvg(string content);

    string? DetectMihomoBinary();

    string BuildLanFirewallCommand(string exePath, ushort port);

    // -------------------------------------------------------------------------
    // Engine Lifecycle & Event Bus
    // -------------------------------------------------------------------------

    bool IsStarted { get; }

    /// <summary>
    /// Fires on Rust background worker threads. Subscribers MUST NOT block or invoke heavy work directly;
    /// UI consumers must enqueue onto <c>DispatcherQueue</c> and return immediately.
    /// </summary>
    event EventHandler<EngineEvent>? EventReceived;

    EngineBootResult Start(EngineBootOptions options);

    EngineBootResult GetBootResult();

    void PrepareClose();

    void Shutdown();

    // -------------------------------------------------------------------------
    // UI Preferences (SQLite settings persistence)
    // -------------------------------------------------------------------------

    string? GetUiPreference(string key);

    void SetUiPreference(string key, string value);

    // -------------------------------------------------------------------------
    // Domain 1: Settings, Backup, DNS, Rule Sources
    // -------------------------------------------------------------------------

    AppSettings GetAppSettings();

    void SetThemeMode(ThemeMode mode);

    void SetCloseToTray(bool enabled);

    void SetAutoStart(bool enabled);

    void SetFetchProxy(FetchProxyMode mode, string? customUrl);

    void SetMihomoBinaryPath(string? path);

    string SetUpdateMirror(string mirrorUrl);

    void CheckForUpdates();

    void DownloadAppUpdate(string downloadUrl, string assetName, string? sha256Url);

    void CancelAppUpdateDownload();

    void ExportBackup(string destPath, string? passphrase);

    BackupPreview InspectBackup(string srcPath, string? passphrase);

    BackupPreview StageBackupRestore(string srcPath, string? passphrase);

    GenerationDefaults GetGenerationDefaults();

    GenerationDefaults SaveGenerationDefaults(SaveGenerationDefaultsInput input);

    string ConvertDnsFormToYaml(DnsForm form);

    DnsForm ConvertDnsYamlToForm(string yaml);

    RuleSourceState SaveRuleProviderMirror(string baseUrl);

    void TriggerBuiltinRulesUpdate();

    // -------------------------------------------------------------------------
    // Domain 2: Subscriptions & Nodes
    // -------------------------------------------------------------------------

    NodesSidebarSnapshot GetNodesSnapshot(string? searchQuery = null);

    AddSourceResult AddSubscriptionOrNodes(AddSourceInput input);

    SubscriptionsDialogSnapshot GetSubscriptionsAndLogs(uint logLimit = 50);

    void RefreshSubscription(long subId);

    uint RefreshAllSubscriptions();

    void DeleteSubscription(long subId);

    void ToggleNodeEnabled(string nodeKey, bool enabled);

    uint BatchToggleNodes(IReadOnlyList<string> nodeKeys, BatchToggleMode mode);

    uint BatchRenameNodes(BatchRenameInput input);

    void DeleteNode(string nodeKey);

    void ReorderWorkspaceNode(string fromKey, string toKey);

    NodeEditDetail GetNodeEditDetail(string nodeKey);

    void SaveNodeEdit(string nodeKey, string newName, string proxyYaml);

    string ExportNodeShareLink(string nodeKey);

    // -------------------------------------------------------------------------
    // Domain 3: Generator Workspace
    // -------------------------------------------------------------------------

    GeneratorWorkspaceSnapshot GetGeneratorSnapshot();

    PolicyGroupDetail GetPolicyGroupDetail(string groupId, string? memberSearch = null);

    string CreatePolicyGroup(string name, GroupKind kind);

    void UpdatePolicyGroupSettings(UpdatePolicyGroupInput input);

    void TogglePolicyGroup(string groupId, bool enabled);

    void DeletePolicyGroup(string groupId);

    void ReorderPolicyGroup(string fromId, string toId);

    void ResetBuiltinGroupDefaults(string groupId);

    void RestoreBuiltinGroup(string moduleId);

    void SetGroupIncludeAllNodes(string groupId, bool includeAll);

    void SetGroupMember(string groupId, string member, bool included);

    void BatchSetGroupMembers(string groupId, IReadOnlyList<string> members, bool included);

    void ReorderGroupMember(string groupId, string fromMember, string toMember);

    void UpsertFilterGroup(UpsertFilterGroupInput input);

    void DeleteFilterGroup(string name);

    void UpsertChain(UpsertChainInput input);

    void ToggleChain(string name, bool enabled);

    void DeleteChain(string name);

    IReadOnlyList<RuleCatalogCandidate> SearchRuleCatalog(string targetGroup, string? sourceFilter = null, string? query = null);

    void AddCatalogRulesToGroup(string targetGroup, IReadOnlyList<string> ruleIds, bool moveExisting);

    RuleSetItem AddCustomRuleUrl(string targetGroup, string url);

    void UpdateRuleSetMetadata(UpdateRuleSetMetaInput input);

    void ToggleRuleSet(string ruleId, bool enabled);

    void RemoveRuleSet(string ruleId);

    ulong RequestRuleContent(string ruleId, bool forceRefresh);

    void SaveRuleContentOverride(string ruleId, string content, bool draftOnly);

    void RevertRuleContentOverride(string ruleId);

    void UpsertManualRule(uint? editIndex, string? targetHint, string line);

    void ToggleManualRule(uint index, bool enabled);

    void DeleteManualRule(uint index);

    void ApplyRuleRepair(string customRulesText);

    void RevertRuleRepair();

    void SetWorkspaceDnsOverride(bool enabled);

    bool WorkspaceUndo();

    GenerationPreview GetGenerationPreview();

    // -------------------------------------------------------------------------
    // Domain 4: Independent Template Editor
    // -------------------------------------------------------------------------

    TemplatesList ListTemplates();

    void ApplyTemplate(TemplateTarget target);

    void DeleteCustomTemplate(long templateId);

    TemplateEditorSnapshot OpenTemplateEditor(OpenTemplateMode mode);

    TemplateEditorSnapshot TemplateEditorMutate(TemplateEditorAction action);

    long SaveTemplateEditor();

    void CloseTemplateEditor();

    // -------------------------------------------------------------------------
    // Domain 5: Saved Configs Library & Visual Editor
    // -------------------------------------------------------------------------

    IReadOnlyList<SavedConfigCard> ListSavedConfigs();

    SavedConfigCard SaveGeneratedConfig(bool saveAsNew, string? name = null);

    SavedConfigCard ImportYamlConfigFile(string filePath, string? name = null);

    void DeleteSavedConfig(string configId);

    SavedConfigCard RotateSavedConfigToken(string configId);

    IReadOnlyList<ConfigRevision> ListConfigRevisions(string configId);

    SavedConfigCard RollbackConfigRevision(string configId, long revisionId);

    string ExportSingboxJson(string destPath, string? configId = null);

    void RunMihomoCheck(string yaml);

    OpenSavedConfigResult OpenSavedConfigForEdit(string configId);

    SavedEditorSnapshot GetSavedEditorSnapshot();

    SavedEditorSnapshot SavedEditorMutate(SavedEditorAction action);

    SavedEditorSnapshot SavedEditorUndo(bool redo);

    string SavedEditorGetRawYaml();

    SavedEditorSnapshot SavedEditorApplyRawYaml(string yaml);

    SavedEditorSnapshot SavedEditorReloadExternal();

    SavedEditorSnapshot SavedEditorDiscardCorruptDraft();

    SavedConfigCard SavedEditorSave(bool saveAsNew, string? newName = null, bool acceptExternal = false);

    SavedEditorSnapshot SavedEditorImportFromSource(long subId, bool replaceRemoved);

    // -------------------------------------------------------------------------
    // Domain 6: Local / LAN HTTP Server & Clash Verge Import
    // -------------------------------------------------------------------------

    ServerStatus GetServerStatus();

    ServerStatus SetServerFixedPort(ushort? port);

    ServerStatus SetServerLanEnabled(bool enabled);

    ServerStatus SetServerLanHost(string? host);

    ServerStatus SetServerLanPrivateOnly(bool enabled);

    void RefreshLanInterfaces();

    void ImportToClashVerge(string? configId = null);
}
