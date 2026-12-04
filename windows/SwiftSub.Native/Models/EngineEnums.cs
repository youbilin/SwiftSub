using System.Diagnostics.CodeAnalysis;

namespace SwiftSub.Native.Models;

public enum ImportInputKind
{
    Empty,
    SubscriptionUrls,
    ClashYaml,
    NodeLinksOrBase64,
    Unknown,
}

public enum ThemeMode
{
    System,
    Light,
    Dark,
}

public enum FetchProxyMode
{
    System,
    Direct,
    Custom,
}

public enum GroupKind
{
    Select,
    UrlTest,
    Fallback,
    LoadBalance,
    Relay,
}

public enum Preset
{
    Minimal,
    Standard,
    Full,
}

public enum BatchToggleMode
{
    Enable,
    Disable,
    Invert,
}

public enum StateDomain
{
    GeneratorWorkspace,
    NodesAndSubscriptions,
    SavedConfigs,
    SavedEditor,
    Templates,
    Settings,
    ServerAndLan,
}

public enum ToastSeverity
{
    Info,
    Success,
    Warning,
    Error,
}

public enum OpenSavedConfigRoute
{
    GeneratorWorkspace,
    SavedVisualEditor,
}

public enum UpdateDownloadStage
{
    Downloading,
    Verifying,
    Ready,
    Failed,
    Cancelled,
}

[SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "Discriminated union variants matching Rust/UniFFI enum.")]
public abstract record EngineEvent
{
    private EngineEvent() { }

    public sealed record StateChanged(StateDomain Domain, ulong Revision) : EngineEvent;
    public sealed record Toast(ToastSeverity Severity, string Message) : EngineEvent;
    public sealed record RefreshStateChanged(IReadOnlyList<long> ActiveSubIds, IReadOnlyList<long> QueuedSubIds) : EngineEvent;
    public sealed record LanInterfacesUpdated(IReadOnlyList<LanInterfaceInfo> Interfaces, bool Refreshing) : EngineEvent;
    public sealed record RuleContentLoaded(ulong RequestId, string RuleId, RuleContentLoadResult Result) : EngineEvent;
    public sealed record BuiltinRulesUpdateFinished(bool Ok, long? UpdatedAt, string Message) : EngineEvent;
    public sealed record MihomoCheckFinished(bool Ok, string Summary) : EngineEvent;
    public sealed record UpdateCheckFinished(ReleaseInfo? Result, string? Error) : EngineEvent;
    public sealed record UpdateDownloadProgress(
        UpdateDownloadStage Stage,
        ulong DownloadedBytes,
        ulong? TotalBytes,
        ulong SpeedBytesPerSec,
        string? InstallerPath,
        bool Sha256Verified,
        string Message) : EngineEvent;
    public sealed record ClashImportVerified(string ConfigId, bool Pulled, string Message) : EngineEvent;
}

[SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "Discriminated union variants matching Rust/UniFFI enum.")]
public abstract record TemplateTarget
{
    private TemplateTarget() { }

    public sealed record BuiltinPreset(Preset Preset) : TemplateTarget;
    public sealed record CustomTemplate(long TemplateId) : TemplateTarget;
}

[SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "Discriminated union variants matching Rust/UniFFI enum.")]
public abstract record OpenTemplateMode
{
    private OpenTemplateMode() { }

    public sealed record Blank(string Name) : OpenTemplateMode;
    public sealed record CopyPreset(Preset Preset, string Name) : OpenTemplateMode;
    public sealed record FromCurrent(string Name) : OpenTemplateMode;
    public sealed record EditCustom(long TemplateId) : OpenTemplateMode;
}

[SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "Discriminated union variants matching Rust/UniFFI enum.")]
public abstract record TemplateEditorAction
{
    private TemplateEditorAction() { }

    public sealed record SetName(string Name) : TemplateEditorAction;
    public sealed record CreateGroup(string Name, GroupKind Kind) : TemplateEditorAction;
    public sealed record RenameGroup(uint CustomIndex, string NewName) : TemplateEditorAction;
    public sealed record DeleteGroup(uint CustomIndex) : TemplateEditorAction;
    public sealed record ToggleBuiltinModule(string ModuleId, bool Enabled) : TemplateEditorAction;
    public sealed record AddCatalogRule(string TargetGroup, string RuleId) : TemplateEditorAction;
    public sealed record AddCustomRuleUrl(string TargetGroup, string Url) : TemplateEditorAction;
    public sealed record UpdateRuleSetMeta(UpdateRuleSetMetaInput Input) : TemplateEditorAction;
    public sealed record ToggleRuleSet(string RuleId, bool Enabled) : TemplateEditorAction;
    public sealed record RemoveRuleSet(string RuleId) : TemplateEditorAction;
    public sealed record UpsertManualRule(uint? EditIndex, string TargetGroup, string Line) : TemplateEditorAction;
    public sealed record DeleteManualRule(uint Index) : TemplateEditorAction;
}

[SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "Discriminated union variants matching Rust/UniFFI enum.")]
public abstract record SavedEditorAction
{
    private SavedEditorAction() { }

    public sealed record SetName(string Name) : SavedEditorAction;
    public sealed record ToggleNode(string Name, bool Enabled) : SavedEditorAction;
    public sealed record DeleteNode(string Name) : SavedEditorAction;
    public sealed record EditNode(string OriginalName, string NewName, string Server, ushort? Port) : SavedEditorAction;
    public sealed record ReorderNode(string FromName, string ToName) : SavedEditorAction;
    public sealed record AddGroup(string Name) : SavedEditorAction;
    public sealed record ToggleGroup(string Name, bool Enabled) : SavedEditorAction;
    public sealed record DeleteGroup(string Name) : SavedEditorAction;
    public sealed record EditGroup(string OriginalName, string NewName, string Kind, string TestUrl, string TestInterval) : SavedEditorAction;
    public sealed record SetGroupMember(string GroupName, string Member, bool Included) : SavedEditorAction;
    public sealed record ReorderGroup(string FromName, string ToName) : SavedEditorAction;
    public sealed record ReorderGroupMember(string GroupName, string FromMember, string ToMember) : SavedEditorAction;
    public sealed record AddRule(string Line) : SavedEditorAction;
    public sealed record SetRuleTarget(uint Index, string Target) : SavedEditorAction;
    public sealed record ToggleRule(uint Index, bool Enabled) : SavedEditorAction;
    public sealed record DeleteRule(uint Index) : SavedEditorAction;
    public sealed record AddRuleSetUrl(string TargetGroup, string Url) : SavedEditorAction;
    public sealed record SetBasicSettings(string MixedPort, string Mode, string LogLevel, bool AllowLan, bool DnsEnabled) : SavedEditorAction;
}
