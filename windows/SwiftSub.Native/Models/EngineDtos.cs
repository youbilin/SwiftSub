namespace SwiftSub.Native.Models;

public sealed record ImportInputPreview(
    ImportInputKind Kind,
    uint DetectedCount,
    string Summary);

public sealed record QrSvgResult(
    string Svg,
    uint ModuleSize);

public sealed record EngineBootOptions(
    string DataDir,
    string ExePath,
    bool DemoMode,
    string AppVersion);

public sealed record LanInterfaceInfo(
    string Name,
    string Ip,
    bool IsVirtual,
    int Score);

public sealed record ServerStatus(
    bool Running,
    ushort Port,
    ushort? FixedPort,
    bool BindLan,
    bool LanPrivateOnly,
    string? SelectedLanHost,
    string? ActiveLanHost,
    IReadOnlyList<LanInterfaceInfo> LanInterfaces,
    string? Error);

public sealed record AppSettings(
    string DataDir,
    ThemeMode ThemeMode,
    bool CloseToTray,
    bool AutoStart,
    FetchProxyMode FetchProxyMode,
    string FetchProxyUrl,
    ushort? ServerFixedPort,
    bool ServerBindLan,
    string? ServerLanHost,
    bool ServerLanPrivateOnly,
    string? MihomoBinaryPath,
    string UpdateRepo,
    string UpdateMirrorUrl,
    bool BackupRestorePending);

public sealed record EngineBootResult(
    string? StoreWarning,
    string? RestoreNotice,
    bool RecoveredDraft,
    ServerStatus ServerStatus,
    AppSettings Settings);

public sealed record RuleContentLoadResult(
    bool Ok,
    string Content,
    bool IsLocalOverride,
    long? UpdatedAt,
    string? Error);

public sealed record ReleaseInfo(
    string CurrentVersion,
    string LatestVersion,
    bool HasUpdate,
    string ReleaseUrl,
    string? DownloadUrl,
    string? AssetName,
    ulong? AssetSize,
    string? Sha256Url,
    string? PublishedAt,
    string Notes);

// -----------------------------------------------------------------------------
// Domain 1: Settings, Backup, DNS, Rule Sources
// -----------------------------------------------------------------------------

public sealed record BackupPreview(
    string Path,
    bool Encrypted,
    uint Subscriptions,
    uint SavedConfigs,
    uint Templates);

public sealed record DnsForm(
    IReadOnlyDictionary<string, bool> Flags,
    IReadOnlyDictionary<string, string> Fields,
    IReadOnlyDictionary<string, string> Lists,
    IReadOnlyDictionary<string, string> Maps,
    string EnhancedMode,
    string FakeIpFilterMode,
    string BaselineYaml);

public sealed record GenerationDefaults(
    ushort MixedPort,
    bool AllowLan,
    string TestUrl,
    uint TestInterval,
    uint TestTolerance,
    DnsForm DnsForm,
    string DnsYaml,
    string RuleProviderBaseUrl,
    long? RulesUpdatedAt);

public sealed record SaveGenerationDefaultsInput(
    ushort MixedPort,
    bool AllowLan,
    string TestUrl,
    uint TestInterval,
    uint TestTolerance,
    string? DnsYaml,
    DnsForm? DnsForm);

public sealed record RuleSourceState(
    string BaseUrl,
    long? RulesUpdatedAt,
    bool Updating);

// -----------------------------------------------------------------------------
// Domain 2: Subscriptions & Nodes
// -----------------------------------------------------------------------------

public sealed record NodeRow(
    string Key,
    bool IsChain,
    string Name,
    string ProtocolBadge,
    string RegionLabel,
    string SourceName,
    bool Enabled,
    bool HasWarning,
    string? WarningSummary,
    string? ChainRoute);

public sealed record NodesSidebarSnapshot(
    IReadOnlyList<NodeRow> Items,
    uint TotalCount,
    uint EnabledCount,
    uint FilteredCount,
    IReadOnlyList<long> RefreshingSubIds);

public sealed record AddSourceInput(
    string RawText,
    string? CustomName = null);

public sealed record AddSourceResult(
    uint AddedSubscriptions,
    uint AddedNodes,
    uint DuplicateNodes,
    string Summary);

public sealed record SubscriptionHealth(
    long Id,
    string Name,
    string? Url,
    bool Enabled,
    uint NodeCount,
    ulong TrafficUpload,
    ulong TrafficDownload,
    ulong TrafficTotal,
    long? ExpireAt,
    long? LastOkAt,
    string? LastError,
    uint RefreshMinutes,
    bool IsRefreshing);

public sealed record RefreshLogEntry(
    long Id,
    long? SubId,
    bool Ok,
    string? Message,
    long CreatedAt);

public sealed record SubscriptionsDialogSnapshot(
    IReadOnlyList<SubscriptionHealth> Subscriptions,
    IReadOnlyList<RefreshLogEntry> Logs);

public sealed record BatchRenameInput(
    IReadOnlyList<string> NodeKeys,
    string Prefix,
    string Find,
    string Replace);

public sealed record NodeEditDetail(
    string Key,
    string Name,
    string ProxyYaml,
    string? ShareLink);

// -----------------------------------------------------------------------------
// Domain 3: Generator Workspace
// -----------------------------------------------------------------------------

public sealed record PolicyGroupSummary(
    string Id,
    string Name,
    string Description,
    GroupKind Kind,
    bool IsBuiltin,
    bool IsFilterGroup,
    bool IsSystemTarget,
    bool Enabled,
    bool IncludeAllNodes,
    uint MemberCount,
    uint RuleSetCount,
    uint ManualRuleCount,
    bool CanDelete,
    bool CanDisable);

public sealed record ChainSummary(
    string Name,
    string EntryNode,
    string EntryName,
    string LandingNode,
    string LandingName,
    IReadOnlyList<string> Hops,
    bool Enabled,
    bool HasWarning,
    string? WarningSummary);

public sealed record FilterGroupSummary(
    string Name,
    IReadOnlyList<string> Regions,
    IReadOnlyList<string> Sources,
    IReadOnlyList<string> IncludeKeywords,
    IReadOnlyList<string> ExcludeKeywords,
    bool Enabled);

public sealed record RestorableBuiltinGroup(
    string ModuleId,
    string Name,
    string Description,
    string Category);

public sealed record GeneratorWorkspaceSnapshot(
    string ConfigName,
    string? SavedConfigId,
    string SaveAndPullStatus,
    string? LocalSubscriptionUrl,
    string? LanSubscriptionUrl,
    bool DnsOverride,
    Preset Preset,
    long? SelectedTemplateId,
    bool UndoAvailable,
    string? UndoLabel,
    bool RuleRepairNeeded,
    string RawCustomRules,
    IReadOnlyList<PolicyGroupSummary> Groups,
    IReadOnlyList<FilterGroupSummary> FilterGroups,
    IReadOnlyList<ChainSummary> Chains,
    IReadOnlyList<RestorableBuiltinGroup> RestorableBuiltins,
    IReadOnlyList<string> Warnings);

public sealed record GroupMemberCandidate(
    string Name,
    string KindLabel,
    bool Included,
    bool Enabled);

public sealed record RuleSetItem(
    string Id,
    string Name,
    string Url,
    string Behavior,
    string Format,
    string Target,
    bool NoResolve,
    string Source,
    bool Enabled,
    bool HasLocalOverride);

public sealed record ManualRuleItem(
    uint Index,
    string Line,
    string Target,
    bool Enabled);

public sealed record PolicyGroupDetail(
    PolicyGroupSummary Summary,
    string? TestUrl,
    uint? TestInterval,
    uint? TestTolerance,
    string? Strategy,
    IReadOnlyList<string> SelectedMembers,
    IReadOnlyList<GroupMemberCandidate> Candidates,
    IReadOnlyList<RuleSetItem> RuleSets,
    IReadOnlyList<ManualRuleItem> ManualRules);

public sealed record UpdatePolicyGroupInput(
    string GroupId,
    string Name,
    string Description,
    GroupKind Kind,
    string? TestUrl,
    uint? TestInterval,
    uint? TestTolerance,
    string? Strategy);

public sealed record UpsertFilterGroupInput(
    string? OriginalName,
    string Name,
    IReadOnlyList<string> Regions,
    IReadOnlyList<string> Sources,
    IReadOnlyList<string> IncludeKeywords,
    IReadOnlyList<string> ExcludeKeywords);

public sealed record UpsertChainInput(
    string? OriginalName,
    string Name,
    IReadOnlyList<string> Hops,
    string EntryNode,
    string EntryName,
    string LandingNode,
    string LandingName);

public sealed record RuleCatalogCandidate(
    string Id,
    string Name,
    string Url,
    string Behavior,
    string Format,
    bool NoResolve,
    string Source,
    bool AddedInTarget,
    string? CurrentTarget);

public sealed record UpdateRuleSetMetaInput(
    string Id,
    string Name,
    string Url,
    string Behavior,
    string Format,
    string Target,
    bool NoResolve);

public sealed record GenerationPreview(
    string Yaml,
    uint ProxyCount,
    uint GroupCount,
    uint RuleCount,
    IReadOnlyList<string> Warnings,
    string TraceJson);

// -----------------------------------------------------------------------------
// Domain 4: Independent Template Editor
// -----------------------------------------------------------------------------

public sealed record BuiltinPresetCard(
    Preset Preset,
    string Name,
    bool IsSelected);

public sealed record CustomTemplateCard(
    long Id,
    string Name,
    uint GroupCount,
    uint RuleSetCount,
    uint ManualRuleCount,
    bool IsSelected,
    long UpdatedAt);

public sealed record TemplatesList(
    IReadOnlyList<BuiltinPresetCard> Builtins,
    IReadOnlyList<CustomTemplateCard> Custom);

public sealed record TemplateGroupRow(
    string Name,
    GroupKind Kind,
    uint? CustomIndex,
    string? BuiltinModuleId,
    bool IsCore,
    bool IsAux,
    uint RuleCount);

public sealed record TemplateEditorSnapshot(
    long? EditId,
    string Name,
    Preset BasePreset,
    IReadOnlyList<TemplateGroupRow> Groups,
    IReadOnlyList<string> EnabledModules,
    IReadOnlyList<RuleSetItem> RuleSets,
    IReadOnlyList<ManualRuleItem> ManualRules);

// -----------------------------------------------------------------------------
// Domain 5: Saved Configs Library & Visual Editor
// -----------------------------------------------------------------------------

public sealed record SavedConfigCard(
    string Id,
    string Name,
    bool IsGenerated,
    bool IsCurrentGenerated,
    bool InvalidYaml,
    uint ProxyCount,
    uint GroupCount,
    uint RuleCount,
    string SummaryText,
    long UpdatedAt,
    string PullStatus,
    string? LocalUrl,
    string? LanUrl);

public sealed record ConfigRevision(
    long Id,
    string ConfigId,
    string Name,
    string Reason,
    long CreatedAt,
    uint ProxyCount,
    uint GroupCount,
    uint RuleCount);

public sealed record OpenSavedConfigResult(
    OpenSavedConfigRoute Route,
    string ConfigId,
    bool ExternalChange,
    bool CorruptDraft,
    string? Warning);

public sealed record SavedDocNode(
    string Name,
    string Protocol,
    string Server,
    ushort? Port,
    bool Enabled,
    bool IsChain,
    string? DialerProxy);

public sealed record SavedDocGroup(
    string Name,
    string Kind,
    IReadOnlyList<string> Members,
    string? TestUrl,
    uint? TestInterval,
    bool Enabled);

public sealed record SavedEditorSnapshot(
    string ConfigId,
    string Name,
    bool Dirty,
    bool ExternalChange,
    bool CorruptDraft,
    bool CanUndo,
    bool CanRedo,
    string? Error,
    IReadOnlyList<SavedDocNode> Nodes,
    IReadOnlyList<SavedDocGroup> Groups,
    IReadOnlyList<string> Rules,
    IReadOnlyList<string> DisabledRules,
    ushort? MixedPort,
    string Mode,
    string LogLevel,
    bool AllowLan,
    bool DnsEnabled);
