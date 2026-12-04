using Gen = SwiftSub.Native.Generated;
using SwiftSub.Native.Models;

namespace SwiftSub.Native.Internal;

internal static class FfiConverters
{
    public static SwiftSubEngineException MapException(Gen.SwiftSubException ex) => ex switch
    {
        Gen.SwiftSubException.Validation v => new SwiftSubEngineException(
            EngineErrorKind.Validation, v.message, field: v.field, line: v.line, innerException: ex),
        Gen.SwiftSubException.ExternalFileConflict c => new SwiftSubEngineException(
            EngineErrorKind.ExternalFileConflict, c.message, configId: c.configId, configName: c.configName, innerException: ex),
        Gen.SwiftSubException.DraftCorrupted d => new SwiftSubEngineException(
            EngineErrorKind.DraftCorrupted, d.message, configId: d.configId, innerException: ex),
        Gen.SwiftSubException.ReferenceConflict r => new SwiftSubEngineException(
            EngineErrorKind.ReferenceConflict, r.message, referencedBy: r.referencedBy, innerException: ex),
        Gen.SwiftSubException.Network n => new SwiftSubEngineException(
            EngineErrorKind.Network, n.message, statusCode: n.statusCode, innerException: ex),
        Gen.SwiftSubException.Storage s => new SwiftSubEngineException(
            EngineErrorKind.Storage, s.message, innerException: ex),
        Gen.SwiftSubException.Server s => new SwiftSubEngineException(
            EngineErrorKind.Server, s.message, innerException: ex),
        Gen.SwiftSubException.Platform p => new SwiftSubEngineException(
            EngineErrorKind.Platform, p.message, innerException: ex),
        Gen.SwiftSubException.Busy b => new SwiftSubEngineException(
            EngineErrorKind.Busy, b.message, innerException: ex),
        Gen.SwiftSubException.NotFound n => new SwiftSubEngineException(
            EngineErrorKind.NotFound, n.message, innerException: ex),
        Gen.SwiftSubException.Internal i => new SwiftSubEngineException(
            EngineErrorKind.Internal, i.message, innerException: ex),
        _ => new SwiftSubEngineException(
            EngineErrorKind.Internal, ex.Message, innerException: ex),
    };

    // -------------------------------------------------------------------------
    // Enum conversions
    // -------------------------------------------------------------------------

    public static ImportInputKind FromDto(Gen.ImportInputKindDto d) => (ImportInputKind)(int)d;
    public static ThemeMode FromDto(Gen.ThemeModeDto d) => (ThemeMode)(int)d;
    public static Gen.ThemeModeDto ToDto(ThemeMode m) => (Gen.ThemeModeDto)(int)m;
    public static FetchProxyMode FromDto(Gen.FetchProxyModeDto d) => (FetchProxyMode)(int)d;
    public static Gen.FetchProxyModeDto ToDto(FetchProxyMode m) => (Gen.FetchProxyModeDto)(int)m;
    public static GroupKind FromDto(Gen.GroupKindDto d) => (GroupKind)(int)d;
    public static Gen.GroupKindDto ToDto(GroupKind k) => (Gen.GroupKindDto)(int)k;
    public static Preset FromDto(Gen.PresetDto d) => (Preset)(int)d;
    public static Gen.PresetDto ToDto(Preset p) => (Gen.PresetDto)(int)p;
    public static Gen.BatchToggleModeDto ToDto(BatchToggleMode m) => (Gen.BatchToggleModeDto)(int)m;
    public static StateDomain FromDto(Gen.StateDomain d) => (StateDomain)(int)d;
    public static ToastSeverity FromDto(Gen.ToastSeverity s) => (ToastSeverity)(int)s;
    public static OpenSavedConfigRoute FromDto(Gen.OpenSavedConfigRouteDto r) => (OpenSavedConfigRoute)(int)r;
    public static UpdateDownloadStage FromDto(Gen.UpdateDownloadStageDto s) => (UpdateDownloadStage)(int)s;

    // -------------------------------------------------------------------------
    // Events
    // -------------------------------------------------------------------------

    public static EngineEvent FromDto(Gen.EngineEvent ev) => ev switch
    {
        Gen.EngineEvent.StateChanged s => new EngineEvent.StateChanged(FromDto(s.Domain), s.Revision),
        Gen.EngineEvent.Toast t => new EngineEvent.Toast(FromDto(t.Severity), t.Message),
        Gen.EngineEvent.RefreshStateChanged r => new EngineEvent.RefreshStateChanged(r.ActiveSubIds, r.QueuedSubIds),
        Gen.EngineEvent.LanInterfacesUpdated l => new EngineEvent.LanInterfacesUpdated(
            Array.ConvertAll(l.Interfaces, FromDto), l.Refreshing),
        Gen.EngineEvent.RuleContentLoaded r => new EngineEvent.RuleContentLoaded(
            r.RequestId, r.RuleId, FromDto(r.Result)),
        Gen.EngineEvent.BuiltinRulesUpdateFinished b => new EngineEvent.BuiltinRulesUpdateFinished(
            b.Ok, b.UpdatedAt, b.Message),
        Gen.EngineEvent.MihomoCheckFinished m => new EngineEvent.MihomoCheckFinished(m.Ok, m.Summary),
        Gen.EngineEvent.UpdateCheckFinished u => new EngineEvent.UpdateCheckFinished(
            u.Result is null ? null : FromDto(u.Result), u.Error),
        Gen.EngineEvent.UpdateDownloadProgress p => new EngineEvent.UpdateDownloadProgress(
            FromDto(p.Stage),
            p.DownloadedBytes,
            p.TotalBytes,
            p.SpeedBytesPerSec,
            p.InstallerPath,
            p.Sha256Verified,
            p.Message),
        Gen.EngineEvent.ClashImportVerified c => new EngineEvent.ClashImportVerified(
            c.ConfigId, c.Pulled, c.Message),
        _ => new EngineEvent.Toast(ToastSeverity.Info, ev.ToString()),
    };

    // -------------------------------------------------------------------------
    // Core / Boot / Settings DTOs
    // -------------------------------------------------------------------------

    public static ImportInputPreview FromDto(Gen.ImportInputPreviewDto d) =>
        new(FromDto(d.Kind), d.DetectedCount, d.Summary);

    public static QrSvgResult FromDto(Gen.QrSvgResultDto d) =>
        new(d.Svg, d.ModuleSize);

    public static Gen.EngineBootOptionsDto ToDto(EngineBootOptions o) =>
        new(o.DataDir, o.ExePath, o.DemoMode, o.AppVersion);

    public static LanInterfaceInfo FromDto(Gen.LanInterfaceDto d) =>
        new(d.Name, d.Ip, d.IsVirtual, d.Score);

    public static ServerStatus FromDto(Gen.ServerStatusDto d) =>
        new(
            d.Running,
            d.Port,
            d.FixedPort,
            d.BindLan,
            d.LanPrivateOnly,
            d.SelectedLanHost,
            d.ActiveLanHost,
            Array.ConvertAll(d.LanInterfaces, FromDto),
            d.Error);

    public static AppSettings FromDto(Gen.AppSettingsDto d) =>
        new(
            d.DataDir,
            FromDto(d.ThemeMode),
            d.CloseToTray,
            d.AutoStart,
            FromDto(d.FetchProxyMode),
            d.FetchProxyUrl,
            d.ServerFixedPort,
            d.ServerBindLan,
            d.ServerLanHost,
            d.ServerLanPrivateOnly,
            d.MihomoBinaryPath,
            d.UpdateRepo,
            d.UpdateMirrorUrl,
            d.BackupRestorePending);

    public static EngineBootResult FromDto(Gen.EngineBootResultDto d) =>
        new(d.StoreWarning, d.RestoreNotice, d.RecoveredDraft, FromDto(d.ServerStatus), FromDto(d.Settings));

    public static RuleContentLoadResult FromDto(Gen.RuleContentLoadDto d) =>
        new(d.Ok, d.Content, d.IsLocalOverride, d.UpdatedAt, d.Error);

    public static ReleaseInfo FromDto(Gen.ReleaseInfoDto d) =>
        new(
            d.CurrentVersion,
            d.LatestVersion,
            d.HasUpdate,
            d.ReleaseUrl,
            d.DownloadUrl,
            d.AssetName,
            d.AssetSize,
            d.Sha256Url,
            d.PublishedAt,
            d.Notes);

    // -------------------------------------------------------------------------
    // Domain 1 DTOs
    // -------------------------------------------------------------------------

    public static BackupPreview FromDto(Gen.BackupPreviewDto d) =>
        new(d.Path, d.Encrypted, d.Subscriptions, d.SavedConfigs, d.Templates);

    public static DnsForm FromDto(Gen.DnsFormDto d) =>
        new(
            new Dictionary<string, bool>(d.Flags),
            new Dictionary<string, string>(d.Fields),
            new Dictionary<string, string>(d.Lists),
            new Dictionary<string, string>(d.Maps),
            d.EnhancedMode,
            d.FakeIpFilterMode,
            d.BaselineYaml);

    public static Gen.DnsFormDto ToDto(DnsForm f) =>
        new(
            new Dictionary<string, bool>(f.Flags),
            new Dictionary<string, string>(f.Fields),
            new Dictionary<string, string>(f.Lists),
            new Dictionary<string, string>(f.Maps),
            f.EnhancedMode,
            f.FakeIpFilterMode,
            f.BaselineYaml);

    public static GenerationDefaults FromDto(Gen.GenerationDefaultsDto d) =>
        new(
            d.MixedPort,
            d.AllowLan,
            d.TestUrl,
            d.TestInterval,
            d.TestTolerance,
            FromDto(d.DnsForm),
            d.DnsYaml,
            d.RuleProviderBaseUrl,
            d.RulesUpdatedAt);

    public static Gen.SaveGenerationDefaultsInputDto ToDto(SaveGenerationDefaultsInput i) =>
        new(
            i.MixedPort,
            i.AllowLan,
            i.TestUrl,
            i.TestInterval,
            i.TestTolerance,
            i.DnsYaml,
            i.DnsForm is null ? null : ToDto(i.DnsForm));

    public static RuleSourceState FromDto(Gen.RuleSourceStateDto d) =>
        new(d.BaseUrl, d.RulesUpdatedAt, d.Updating);

    // -------------------------------------------------------------------------
    // Domain 2 DTOs
    // -------------------------------------------------------------------------

    public static NodeRow FromDto(Gen.NodeRowDto d) =>
        new(d.Key, d.IsChain, d.Name, d.ProtocolBadge, d.RegionLabel, d.SourceName, d.Enabled, d.HasWarning, d.WarningSummary, d.ChainRoute);

    public static NodesSidebarSnapshot FromDto(Gen.NodesSidebarSnapshotDto d) =>
        new(Array.ConvertAll(d.Items, FromDto), d.TotalCount, d.EnabledCount, d.FilteredCount, d.RefreshingSubIds);

    public static Gen.AddSourceInputDto ToDto(AddSourceInput i) =>
        new(i.RawText, i.CustomName);

    public static AddSourceResult FromDto(Gen.AddSourceResultDto d) =>
        new(d.AddedSubscriptions, d.AddedNodes, d.DuplicateNodes, d.Summary);

    public static SubscriptionHealth FromDto(Gen.SubscriptionHealthDto d) =>
        new(
            d.Id,
            d.Name,
            d.Url,
            d.Enabled,
            d.NodeCount,
            d.TrafficUpload,
            d.TrafficDownload,
            d.TrafficTotal,
            d.ExpireAt,
            d.LastOkAt,
            d.LastError,
            d.RefreshMinutes,
            d.IsRefreshing);

    public static RefreshLogEntry FromDto(Gen.RefreshLogDto d) =>
        new(d.Id, d.SubId, d.Ok, d.Message, d.CreatedAt);

    public static SubscriptionsDialogSnapshot FromDto(Gen.SubscriptionsDialogDto d) =>
        new(Array.ConvertAll(d.Subscriptions, FromDto), Array.ConvertAll(d.Logs, FromDto));

    public static Gen.BatchRenameInputDto ToDto(BatchRenameInput i) =>
        new([.. i.NodeKeys], i.Prefix, i.Find, i.Replace);

    public static NodeEditDetail FromDto(Gen.NodeEditDetailDto d) =>
        new(d.Key, d.Name, d.ProxyYaml, d.ShareLink);

    // -------------------------------------------------------------------------
    // Domain 3 DTOs
    // -------------------------------------------------------------------------

    public static PolicyGroupSummary FromDto(Gen.PolicyGroupSummaryDto d) =>
        new(
            d.Id,
            d.Name,
            d.Description,
            FromDto(d.Kind),
            d.IsBuiltin,
            d.IsFilterGroup,
            d.IsSystemTarget,
            d.Enabled,
            d.IncludeAllNodes,
            d.MemberCount,
            d.RuleSetCount,
            d.ManualRuleCount,
            d.CanDelete,
            d.CanDisable);

    public static ChainSummary FromDto(Gen.ChainSummaryDto d) =>
        new(d.Name, d.EntryNode, d.EntryName, d.LandingNode, d.LandingName, d.Hops, d.Enabled, d.HasWarning, d.WarningSummary);

    public static FilterGroupSummary FromDto(Gen.FilterGroupSummaryDto d) =>
        new(d.Name, d.Regions, d.Sources, d.IncludeKeywords, d.ExcludeKeywords, d.Enabled);

    public static RestorableBuiltinGroup FromDto(Gen.RestorableBuiltinGroupDto d) =>
        new(d.ModuleId, d.Name, d.Description, d.Category);

    public static GeneratorWorkspaceSnapshot FromDto(Gen.GeneratorWorkspaceSnapshotDto d) =>
        new(
            d.ConfigName,
            d.SavedConfigId,
            d.SaveAndPullStatus,
            d.LocalSubscriptionUrl,
            d.LanSubscriptionUrl,
            d.DnsOverride,
            FromDto(d.Preset),
            d.SelectedTemplateId,
            d.UndoAvailable,
            d.UndoLabel,
            d.RuleRepairNeeded,
            d.RawCustomRules,
            Array.ConvertAll(d.Groups, FromDto),
            Array.ConvertAll(d.FilterGroups, FromDto),
            Array.ConvertAll(d.Chains, FromDto),
            Array.ConvertAll(d.RestorableBuiltins, FromDto),
            d.Warnings);

    public static GroupMemberCandidate FromDto(Gen.GroupMemberCandidateDto d) =>
        new(d.Name, d.KindLabel, d.Included, d.Enabled);

    public static RuleSetItem FromDto(Gen.RuleSetItemDto d) =>
        new(d.Id, d.Name, d.Url, d.Behavior, d.Format, d.Target, d.NoResolve, d.Source, d.Enabled, d.HasLocalOverride);

    public static ManualRuleItem FromDto(Gen.ManualRuleItemDto d) =>
        new(d.Index, d.Line, d.Target, d.Enabled);

    public static PolicyGroupDetail FromDto(Gen.PolicyGroupDetailDto d) =>
        new(
            FromDto(d.Summary),
            d.TestUrl,
            d.TestInterval,
            d.TestTolerance,
            d.Strategy,
            d.SelectedMembers,
            Array.ConvertAll(d.Candidates, FromDto),
            Array.ConvertAll(d.RuleSets, FromDto),
            Array.ConvertAll(d.ManualRules, FromDto));

    public static Gen.UpdatePolicyGroupInputDto ToDto(UpdatePolicyGroupInput i) =>
        new(i.GroupId, i.Name, i.Description, ToDto(i.Kind), i.TestUrl, i.TestInterval, i.TestTolerance, i.Strategy);

    public static Gen.UpsertFilterGroupInputDto ToDto(UpsertFilterGroupInput i) =>
        new(i.OriginalName, i.Name, [.. i.Regions], [.. i.Sources], [.. i.IncludeKeywords], [.. i.ExcludeKeywords]);

    public static Gen.UpsertChainInputDto ToDto(UpsertChainInput i) =>
        new(i.OriginalName, i.Name, [.. i.Hops], i.EntryNode, i.EntryName, i.LandingNode, i.LandingName);

    public static RuleCatalogCandidate FromDto(Gen.RuleCatalogCandidateDto d) =>
        new(d.Id, d.Name, d.Url, d.Behavior, d.Format, d.NoResolve, d.Source, d.AddedInTarget, d.CurrentTarget);

    public static Gen.UpdateRuleSetMetaInputDto ToDto(UpdateRuleSetMetaInput i) =>
        new(i.Id, i.Name, i.Url, i.Behavior, i.Format, i.Target, i.NoResolve);

    public static GenerationPreview FromDto(Gen.GenerationPreviewDto d) =>
        new(d.Yaml, d.ProxyCount, d.GroupCount, d.RuleCount, d.Warnings, d.TraceJson);

    // -------------------------------------------------------------------------
    // Domain 4 DTOs
    // -------------------------------------------------------------------------

    public static BuiltinPresetCard FromDto(Gen.BuiltinPresetCardDto d) =>
        new(FromDto(d.Preset), d.Name, d.IsSelected);

    public static CustomTemplateCard FromDto(Gen.CustomTemplateCardDto d) =>
        new(d.Id, d.Name, d.GroupCount, d.RuleSetCount, d.ManualRuleCount, d.IsSelected, d.UpdatedAt);

    public static TemplatesList FromDto(Gen.TemplatesListDto d) =>
        new(Array.ConvertAll(d.Builtins, FromDto), Array.ConvertAll(d.Custom, FromDto));

    public static Gen.TemplateTargetDto ToDto(TemplateTarget t) => t switch
    {
        TemplateTarget.BuiltinPreset b => new Gen.TemplateTargetDto.BuiltinPreset(ToDto(b.Preset)),
        TemplateTarget.CustomTemplate c => new Gen.TemplateTargetDto.CustomTemplate(c.TemplateId),
        _ => throw new ArgumentOutOfRangeException(nameof(t)),
    };

    public static Gen.OpenTemplateModeDto ToDto(OpenTemplateMode m) => m switch
    {
        OpenTemplateMode.Blank b => new Gen.OpenTemplateModeDto.Blank(b.Name),
        OpenTemplateMode.CopyPreset c => new Gen.OpenTemplateModeDto.CopyPreset(ToDto(c.Preset), c.Name),
        OpenTemplateMode.FromCurrent f => new Gen.OpenTemplateModeDto.FromCurrent(f.Name),
        OpenTemplateMode.EditCustom e => new Gen.OpenTemplateModeDto.EditCustom(e.TemplateId),
        _ => throw new ArgumentOutOfRangeException(nameof(m)),
    };

    public static TemplateGroupRow FromDto(Gen.TemplateGroupRowDto d) =>
        new(d.Name, FromDto(d.Kind), d.CustomIndex, d.BuiltinModuleId, d.IsCore, d.IsAux, d.RuleCount);

    public static TemplateEditorSnapshot FromDto(Gen.TemplateEditorSnapshotDto d) =>
        new(
            d.EditId,
            d.Name,
            FromDto(d.BasePreset),
            Array.ConvertAll(d.Groups, FromDto),
            d.EnabledModules,
            Array.ConvertAll(d.RuleSets, FromDto),
            Array.ConvertAll(d.ManualRules, FromDto));

    public static Gen.TemplateEditorActionDto ToDto(TemplateEditorAction a) => a switch
    {
        TemplateEditorAction.SetName x => new Gen.TemplateEditorActionDto.SetName(x.Name),
        TemplateEditorAction.CreateGroup x => new Gen.TemplateEditorActionDto.CreateGroup(x.Name, ToDto(x.Kind)),
        TemplateEditorAction.RenameGroup x => new Gen.TemplateEditorActionDto.RenameGroup(x.CustomIndex, x.NewName),
        TemplateEditorAction.DeleteGroup x => new Gen.TemplateEditorActionDto.DeleteGroup(x.CustomIndex),
        TemplateEditorAction.ToggleBuiltinModule x => new Gen.TemplateEditorActionDto.ToggleBuiltinModule(x.ModuleId, x.Enabled),
        TemplateEditorAction.AddCatalogRule x => new Gen.TemplateEditorActionDto.AddCatalogRule(x.TargetGroup, x.RuleId),
        TemplateEditorAction.AddCustomRuleUrl x => new Gen.TemplateEditorActionDto.AddCustomRuleUrl(x.TargetGroup, x.Url),
        TemplateEditorAction.UpdateRuleSetMeta x => new Gen.TemplateEditorActionDto.UpdateRuleSetMeta(ToDto(x.Input)),
        TemplateEditorAction.ToggleRuleSet x => new Gen.TemplateEditorActionDto.ToggleRuleSet(x.RuleId, x.Enabled),
        TemplateEditorAction.RemoveRuleSet x => new Gen.TemplateEditorActionDto.RemoveRuleSet(x.RuleId),
        TemplateEditorAction.UpsertManualRule x => new Gen.TemplateEditorActionDto.UpsertManualRule(x.EditIndex, x.TargetGroup, x.Line),
        TemplateEditorAction.DeleteManualRule x => new Gen.TemplateEditorActionDto.DeleteManualRule(x.Index),
        _ => throw new ArgumentOutOfRangeException(nameof(a)),
    };

    // -------------------------------------------------------------------------
    // Domain 5 DTOs
    // -------------------------------------------------------------------------

    public static SavedConfigCard FromDto(Gen.SavedConfigCardDto d) =>
        new(
            d.Id,
            d.Name,
            d.IsGenerated,
            d.IsCurrentGenerated,
            d.InvalidYaml,
            d.ProxyCount,
            d.GroupCount,
            d.RuleCount,
            d.SummaryText,
            d.UpdatedAt,
            d.PullStatus,
            d.LocalUrl,
            d.LanUrl);

    public static ConfigRevision FromDto(Gen.ConfigRevisionDto d) =>
        new(d.Id, d.ConfigId, d.Name, d.Reason, d.CreatedAt, d.ProxyCount, d.GroupCount, d.RuleCount);

    public static OpenSavedConfigResult FromDto(Gen.OpenSavedConfigResultDto d) =>
        new(FromDto(d.Route), d.ConfigId, d.ExternalChange, d.CorruptDraft, d.Warning);

    public static SavedDocNode FromDto(Gen.SavedDocNodeDto d) =>
        new(d.Name, d.Protocol, d.Server, d.Port, d.Enabled, d.IsChain, d.DialerProxy);

    public static SavedDocGroup FromDto(Gen.SavedDocGroupDto d) =>
        new(d.Name, d.Kind, d.Members, d.TestUrl, d.TestInterval, d.Enabled);

    public static SavedEditorSnapshot FromDto(Gen.SavedEditorSnapshotDto d) =>
        new(
            d.ConfigId,
            d.Name,
            d.Dirty,
            d.ExternalChange,
            d.CorruptDraft,
            d.CanUndo,
            d.CanRedo,
            d.Error,
            Array.ConvertAll(d.Nodes, FromDto),
            Array.ConvertAll(d.Groups, FromDto),
            d.Rules,
            d.DisabledRules,
            d.MixedPort,
            d.Mode,
            d.LogLevel,
            d.AllowLan,
            d.DnsEnabled);

    public static Gen.SavedEditorActionDto ToDto(SavedEditorAction a) => a switch
    {
        SavedEditorAction.SetName x => new Gen.SavedEditorActionDto.SetName(x.Name),
        SavedEditorAction.ToggleNode x => new Gen.SavedEditorActionDto.ToggleNode(x.Name, x.Enabled),
        SavedEditorAction.DeleteNode x => new Gen.SavedEditorActionDto.DeleteNode(x.Name),
        SavedEditorAction.EditNode x => new Gen.SavedEditorActionDto.EditNode(x.OriginalName, x.NewName, x.Server, x.Port),
        SavedEditorAction.ReorderNode x => new Gen.SavedEditorActionDto.ReorderNode(x.FromName, x.ToName),
        SavedEditorAction.AddGroup x => new Gen.SavedEditorActionDto.AddGroup(x.Name),
        SavedEditorAction.ToggleGroup x => new Gen.SavedEditorActionDto.ToggleGroup(x.Name, x.Enabled),
        SavedEditorAction.DeleteGroup x => new Gen.SavedEditorActionDto.DeleteGroup(x.Name),
        SavedEditorAction.EditGroup x => new Gen.SavedEditorActionDto.EditGroup(x.OriginalName, x.NewName, x.Kind, x.TestUrl, x.TestInterval),
        SavedEditorAction.SetGroupMember x => new Gen.SavedEditorActionDto.SetGroupMember(x.GroupName, x.Member, x.Included),
        SavedEditorAction.ReorderGroup x => new Gen.SavedEditorActionDto.ReorderGroup(x.FromName, x.ToName),
        SavedEditorAction.ReorderGroupMember x => new Gen.SavedEditorActionDto.ReorderGroupMember(x.GroupName, x.FromMember, x.ToMember),
        SavedEditorAction.AddRule x => new Gen.SavedEditorActionDto.AddRule(x.Line),
        SavedEditorAction.SetRuleTarget x => new Gen.SavedEditorActionDto.SetRuleTarget(x.Index, x.Target),
        SavedEditorAction.ToggleRule x => new Gen.SavedEditorActionDto.ToggleRule(x.Index, x.Enabled),
        SavedEditorAction.DeleteRule x => new Gen.SavedEditorActionDto.DeleteRule(x.Index),
        SavedEditorAction.AddRuleSetUrl x => new Gen.SavedEditorActionDto.AddRuleSetUrl(x.TargetGroup, x.Url),
        SavedEditorAction.SetBasicSettings x => new Gen.SavedEditorActionDto.SetBasicSettings(x.MixedPort, x.Mode, x.LogLevel, x.AllowLan, x.DnsEnabled),
        _ => throw new ArgumentOutOfRangeException(nameof(a)),
    };
}
