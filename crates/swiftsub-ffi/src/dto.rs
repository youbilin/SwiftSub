//! UniFFI 0.32 DTOs, unified error enum, and callback event bus matching
//! `docs/winui3-refactor/03-FFI-CONTRACT-SPEC.md`.

use std::collections::HashMap;

/// Unified FFI error model matching `03-FFI-CONTRACT-SPEC.md` Section 2.
#[derive(Debug, thiserror::Error, uniffi::Error)]
pub enum SwiftSubError {
    #[error("{message}")]
    Validation {
        field: Option<String>,
        line: Option<u32>,
        message: String,
    },

    #[error("{message}")]
    ExternalFileConflict {
        config_id: String,
        config_name: String,
        message: String,
    },

    #[error("{message}")]
    DraftCorrupted { config_id: String, message: String },

    #[error("{message}")]
    ReferenceConflict {
        referenced_by: Vec<String>,
        message: String,
    },

    #[error("{message}")]
    Network {
        status_code: Option<u16>,
        message: String,
    },

    #[error("{message}")]
    Storage { message: String },

    #[error("{message}")]
    Server { message: String },

    #[error("{message}")]
    Platform { message: String },

    #[error("{message}")]
    Busy { message: String },

    #[error("{message}")]
    NotFound { message: String },

    #[error("{message}")]
    Internal { message: String },
}

#[derive(Clone, Debug, PartialEq, Eq, uniffi::Record)]
pub struct EngineRuntimeInfoDto {
    pub core_version: String,
    pub supported_region_count: u32,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, uniffi::Enum)]
pub enum ImportInputKindDto {
    Empty,
    SubscriptionUrls,
    ClashYaml,
    NodeLinksOrBase64,
    Unknown,
}

#[derive(Clone, Debug, PartialEq, Eq, uniffi::Record)]
pub struct ImportInputPreviewDto {
    pub kind: ImportInputKindDto,
    pub detected_count: u32,
    pub summary: String,
}

#[derive(Clone, Debug, PartialEq, Eq, uniffi::Record)]
pub struct QrSvgResultDto {
    pub svg: String,
    pub module_size: u32,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct EngineBootOptionsDto {
    pub data_dir: String,
    pub exe_path: String,
    pub demo_mode: bool,
    pub app_version: String,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, uniffi::Enum)]
pub enum ThemeModeDto {
    System,
    Light,
    Dark,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, uniffi::Enum)]
pub enum FetchProxyModeDto {
    System,
    Direct,
    Custom,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, uniffi::Enum)]
pub enum GroupKindDto {
    Select,
    UrlTest,
    Fallback,
    LoadBalance,
    Relay,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, uniffi::Enum)]
pub enum PresetDto {
    Minimal,
    Standard,
    Full,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, uniffi::Enum)]
pub enum BatchToggleModeDto {
    Enable,
    Disable,
    Invert,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, uniffi::Enum)]
pub enum StateDomain {
    GeneratorWorkspace,
    NodesAndSubscriptions,
    SavedConfigs,
    SavedEditor,
    Templates,
    Settings,
    ServerAndLan,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, uniffi::Enum)]
pub enum ToastSeverity {
    Info,
    Success,
    Warning,
    Error,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct LanInterfaceDto {
    pub name: String,
    pub ip: String,
    pub is_virtual: bool,
    pub score: i32,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct ServerStatusDto {
    pub running: bool,
    pub port: u16,
    pub fixed_port: Option<u16>,
    pub bind_lan: bool,
    pub lan_private_only: bool,
    pub selected_lan_host: Option<String>,
    pub active_lan_host: Option<String>,
    pub lan_interfaces: Vec<LanInterfaceDto>,
    pub error: Option<String>,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct AppSettingsDto {
    pub data_dir: String,
    pub theme_mode: ThemeModeDto,
    pub close_to_tray: bool,
    pub auto_start: bool,
    pub fetch_proxy_mode: FetchProxyModeDto,
    pub fetch_proxy_url: String,
    pub server_fixed_port: Option<u16>,
    pub server_bind_lan: bool,
    pub server_lan_host: Option<String>,
    pub server_lan_private_only: bool,
    pub mihomo_binary_path: Option<String>,
    pub update_repo: String,
    pub update_mirror_url: String,
    pub backup_restore_pending: bool,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct EngineBootResultDto {
    pub store_warning: Option<String>,
    pub restore_notice: Option<String>,
    pub recovered_draft: bool,
    pub server_status: ServerStatusDto,
    pub settings: AppSettingsDto,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct RuleContentLoadDto {
    pub ok: bool,
    pub content: String,
    pub is_local_override: bool,
    pub updated_at: Option<i64>,
    pub error: Option<String>,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct ReleaseInfoDto {
    pub current_version: String,
    pub latest_version: String,
    pub has_update: bool,
    pub release_url: String,
    pub download_url: Option<String>,
    pub asset_name: Option<String>,
    pub asset_size: Option<u64>,
    pub sha256_url: Option<String>,
    pub published_at: Option<String>,
    pub notes: String,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, uniffi::Enum)]
pub enum UpdateDownloadStageDto {
    Downloading,
    Verifying,
    Ready,
    Failed,
    Cancelled,
}

#[derive(Clone, Debug, uniffi::Enum)]
pub enum EngineEvent {
    StateChanged {
        domain: StateDomain,
        revision: u64,
    },
    Toast {
        severity: ToastSeverity,
        message: String,
    },
    RefreshStateChanged {
        active_sub_ids: Vec<i64>,
        queued_sub_ids: Vec<i64>,
    },
    LanInterfacesUpdated {
        interfaces: Vec<LanInterfaceDto>,
        refreshing: bool,
    },
    RuleContentLoaded {
        request_id: u64,
        rule_id: String,
        result: RuleContentLoadDto,
    },
    BuiltinRulesUpdateFinished {
        ok: bool,
        updated_at: Option<i64>,
        message: String,
    },
    MihomoCheckFinished {
        ok: bool,
        summary: String,
    },
    UpdateCheckFinished {
        result: Option<ReleaseInfoDto>,
        error: Option<String>,
    },
    UpdateDownloadProgress {
        stage: UpdateDownloadStageDto,
        downloaded_bytes: u64,
        total_bytes: Option<u64>,
        speed_bytes_per_sec: u64,
        installer_path: Option<String>,
        sha256_verified: bool,
        message: String,
    },
    ClashImportVerified {
        config_id: String,
        pulled: bool,
        message: String,
    },
}

#[uniffi::export(callback_interface)]
pub trait EngineEventListener: Send + Sync {
    fn on_event(&self, event: EngineEvent);
}

// -----------------------------------------------------------------------------
// Domain 1: Settings, Backup, DNS, Rule Sources
// -----------------------------------------------------------------------------

#[derive(Clone, Debug, uniffi::Record)]
pub struct BackupPreviewDto {
    pub path: String,
    pub encrypted: bool,
    pub subscriptions: u32,
    pub saved_configs: u32,
    pub templates: u32,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct DnsFormDto {
    pub flags: HashMap<String, bool>,
    pub fields: HashMap<String, String>,
    pub lists: HashMap<String, String>,
    pub maps: HashMap<String, String>,
    pub enhanced_mode: String,
    pub fake_ip_filter_mode: String,
    pub baseline_yaml: String,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct GenerationDefaultsDto {
    pub mixed_port: u16,
    pub allow_lan: bool,
    pub test_url: String,
    pub test_interval: u32,
    pub test_tolerance: u32,
    pub dns_form: DnsFormDto,
    pub dns_yaml: String,
    pub rule_provider_base_url: String,
    pub rules_updated_at: Option<i64>,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct SaveGenerationDefaultsInputDto {
    pub mixed_port: u16,
    pub allow_lan: bool,
    pub test_url: String,
    pub test_interval: u32,
    pub test_tolerance: u32,
    pub dns_yaml: Option<String>,
    pub dns_form: Option<DnsFormDto>,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct RuleSourceStateDto {
    pub base_url: String,
    pub rules_updated_at: Option<i64>,
    pub updating: bool,
}

// -----------------------------------------------------------------------------
// Domain 2: Subscriptions & Nodes
// -----------------------------------------------------------------------------

#[derive(Clone, Debug, uniffi::Record)]
pub struct NodeRowDto {
    pub key: String,
    pub is_chain: bool,
    pub name: String,
    pub protocol_badge: String,
    pub region_label: String,
    pub source_name: String,
    pub enabled: bool,
    pub has_warning: bool,
    pub warning_summary: Option<String>,
    pub chain_route: Option<String>,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct NodesSidebarSnapshotDto {
    pub items: Vec<NodeRowDto>,
    pub total_count: u32,
    pub enabled_count: u32,
    pub filtered_count: u32,
    pub refreshing_sub_ids: Vec<i64>,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct AddSourceInputDto {
    pub raw_text: String,
    pub custom_name: Option<String>,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct AddSourceResultDto {
    pub added_subscriptions: u32,
    pub added_nodes: u32,
    pub duplicate_nodes: u32,
    pub summary: String,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct SubscriptionHealthDto {
    pub id: i64,
    pub name: String,
    pub url: Option<String>,
    pub enabled: bool,
    pub node_count: u32,
    pub traffic_upload: u64,
    pub traffic_download: u64,
    pub traffic_total: u64,
    pub expire_at: Option<i64>,
    pub last_ok_at: Option<i64>,
    pub last_error: Option<String>,
    pub refresh_minutes: u32,
    pub is_refreshing: bool,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct RefreshLogDto {
    pub id: i64,
    pub sub_id: Option<i64>,
    pub ok: bool,
    pub message: Option<String>,
    pub created_at: i64,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct SubscriptionsDialogDto {
    pub subscriptions: Vec<SubscriptionHealthDto>,
    pub logs: Vec<RefreshLogDto>,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct BatchRenameInputDto {
    pub node_keys: Vec<String>,
    pub prefix: String,
    pub find: String,
    pub replace: String,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct NodeEditDetailDto {
    pub key: String,
    pub name: String,
    pub proxy_yaml: String,
    pub share_link: Option<String>,
}

// -----------------------------------------------------------------------------
// Domain 3: Generator Workspace
// -----------------------------------------------------------------------------

#[derive(Clone, Debug, uniffi::Record)]
pub struct PolicyGroupSummaryDto {
    pub id: String,
    pub name: String,
    pub description: String,
    pub kind: GroupKindDto,
    pub is_builtin: bool,
    pub is_filter_group: bool,
    pub is_system_target: bool,
    pub enabled: bool,
    pub include_all_nodes: bool,
    pub member_count: u32,
    pub rule_set_count: u32,
    pub manual_rule_count: u32,
    pub can_delete: bool,
    pub can_disable: bool,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct ChainSummaryDto {
    pub name: String,
    pub entry_node: String,
    pub entry_name: String,
    pub landing_node: String,
    pub landing_name: String,
    pub hops: Vec<String>,
    pub enabled: bool,
    pub has_warning: bool,
    pub warning_summary: Option<String>,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct FilterGroupSummaryDto {
    pub name: String,
    pub regions: Vec<String>,
    pub sources: Vec<String>,
    pub include_keywords: Vec<String>,
    pub exclude_keywords: Vec<String>,
    pub enabled: bool,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct RestorableBuiltinGroupDto {
    pub module_id: String,
    pub name: String,
    pub description: String,
    pub category: String,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct GeneratorWorkspaceSnapshotDto {
    pub config_name: String,
    pub saved_config_id: Option<String>,
    pub save_and_pull_status: String,
    pub local_subscription_url: Option<String>,
    pub lan_subscription_url: Option<String>,
    pub dns_override: bool,
    pub preset: PresetDto,
    pub selected_template_id: Option<i64>,
    pub undo_available: bool,
    pub undo_label: Option<String>,
    pub rule_repair_needed: bool,
    pub raw_custom_rules: String,
    pub groups: Vec<PolicyGroupSummaryDto>,
    pub filter_groups: Vec<FilterGroupSummaryDto>,
    pub chains: Vec<ChainSummaryDto>,
    pub restorable_builtins: Vec<RestorableBuiltinGroupDto>,
    pub warnings: Vec<String>,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct GroupMemberCandidateDto {
    pub name: String,
    pub kind_label: String,
    pub included: bool,
    pub enabled: bool,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct RuleSetItemDto {
    pub id: String,
    pub name: String,
    pub url: String,
    pub behavior: String,
    pub format: String,
    pub target: String,
    pub no_resolve: bool,
    pub source: String,
    pub enabled: bool,
    pub has_local_override: bool,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct ManualRuleItemDto {
    pub index: u32,
    pub line: String,
    pub target: String,
    pub enabled: bool,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct PolicyGroupDetailDto {
    pub summary: PolicyGroupSummaryDto,
    pub test_url: Option<String>,
    pub test_interval: Option<u32>,
    pub test_tolerance: Option<u32>,
    pub strategy: Option<String>,
    pub selected_members: Vec<String>,
    pub candidates: Vec<GroupMemberCandidateDto>,
    pub rule_sets: Vec<RuleSetItemDto>,
    pub manual_rules: Vec<ManualRuleItemDto>,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct UpdatePolicyGroupInputDto {
    pub group_id: String,
    pub name: String,
    pub description: String,
    pub kind: GroupKindDto,
    pub test_url: Option<String>,
    pub test_interval: Option<u32>,
    pub test_tolerance: Option<u32>,
    pub strategy: Option<String>,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct UpsertFilterGroupInputDto {
    pub original_name: Option<String>,
    pub name: String,
    pub regions: Vec<String>,
    pub sources: Vec<String>,
    pub include_keywords: Vec<String>,
    pub exclude_keywords: Vec<String>,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct UpsertChainInputDto {
    pub original_name: Option<String>,
    pub name: String,
    pub hops: Vec<String>,
    pub entry_node: String,
    pub entry_name: String,
    pub landing_node: String,
    pub landing_name: String,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct RuleCatalogCandidateDto {
    pub id: String,
    pub name: String,
    pub url: String,
    pub behavior: String,
    pub format: String,
    pub no_resolve: bool,
    pub source: String,
    pub added_in_target: bool,
    pub current_target: Option<String>,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct UpdateRuleSetMetaInputDto {
    pub id: String,
    pub name: String,
    pub url: String,
    pub behavior: String,
    pub format: String,
    pub target: String,
    pub no_resolve: bool,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct GenerationPreviewDto {
    pub yaml: String,
    pub proxy_count: u32,
    pub group_count: u32,
    pub rule_count: u32,
    pub warnings: Vec<String>,
    pub trace_json: String,
}

// -----------------------------------------------------------------------------
// Domain 4: Independent Template Editor
// -----------------------------------------------------------------------------

#[derive(Clone, Debug, uniffi::Record)]
pub struct BuiltinPresetCardDto {
    pub preset: PresetDto,
    pub name: String,
    pub is_selected: bool,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct CustomTemplateCardDto {
    pub id: i64,
    pub name: String,
    pub group_count: u32,
    pub rule_set_count: u32,
    pub manual_rule_count: u32,
    pub is_selected: bool,
    pub updated_at: i64,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct TemplatesListDto {
    pub builtins: Vec<BuiltinPresetCardDto>,
    pub custom: Vec<CustomTemplateCardDto>,
}

#[derive(Clone, Debug, uniffi::Enum)]
pub enum TemplateTargetDto {
    BuiltinPreset { preset: PresetDto },
    CustomTemplate { template_id: i64 },
}

#[derive(Clone, Debug, uniffi::Enum)]
pub enum OpenTemplateModeDto {
    Blank { name: String },
    CopyPreset { preset: PresetDto, name: String },
    FromCurrent { name: String },
    EditCustom { template_id: i64 },
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct TemplateGroupRowDto {
    pub name: String,
    pub kind: GroupKindDto,
    pub custom_index: Option<u32>,
    pub builtin_module_id: Option<String>,
    pub is_core: bool,
    pub is_aux: bool,
    pub rule_count: u32,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct TemplateEditorSnapshotDto {
    pub edit_id: Option<i64>,
    pub name: String,
    pub base_preset: PresetDto,
    pub groups: Vec<TemplateGroupRowDto>,
    pub enabled_modules: Vec<String>,
    pub rule_sets: Vec<RuleSetItemDto>,
    pub manual_rules: Vec<ManualRuleItemDto>,
}

#[derive(Clone, Debug, uniffi::Enum)]
pub enum TemplateEditorActionDto {
    SetName {
        name: String,
    },
    CreateGroup {
        name: String,
        kind: GroupKindDto,
    },
    RenameGroup {
        custom_index: u32,
        new_name: String,
    },
    DeleteGroup {
        custom_index: u32,
    },
    ToggleBuiltinModule {
        module_id: String,
        enabled: bool,
    },
    AddCatalogRule {
        target_group: String,
        rule_id: String,
    },
    AddCustomRuleUrl {
        target_group: String,
        url: String,
    },
    UpdateRuleSetMeta {
        input: UpdateRuleSetMetaInputDto,
    },
    ToggleRuleSet {
        rule_id: String,
        enabled: bool,
    },
    RemoveRuleSet {
        rule_id: String,
    },
    UpsertManualRule {
        edit_index: Option<u32>,
        target_group: String,
        line: String,
    },
    DeleteManualRule {
        index: u32,
    },
}

// -----------------------------------------------------------------------------
// Domain 5: Saved Configs Library & Visual Editor
// -----------------------------------------------------------------------------

#[derive(Clone, Debug, uniffi::Record)]
pub struct SavedConfigCardDto {
    pub id: String,
    pub name: String,
    pub is_generated: bool,
    pub is_current_generated: bool,
    pub invalid_yaml: bool,
    pub proxy_count: u32,
    pub group_count: u32,
    pub rule_count: u32,
    pub summary_text: String,
    pub updated_at: i64,
    pub pull_status: String,
    pub local_url: Option<String>,
    pub lan_url: Option<String>,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct ConfigRevisionDto {
    pub id: i64,
    pub config_id: String,
    pub name: String,
    pub reason: String,
    pub created_at: i64,
    pub proxy_count: u32,
    pub group_count: u32,
    pub rule_count: u32,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, uniffi::Enum)]
pub enum OpenSavedConfigRouteDto {
    GeneratorWorkspace,
    SavedVisualEditor,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct OpenSavedConfigResultDto {
    pub route: OpenSavedConfigRouteDto,
    pub config_id: String,
    pub external_change: bool,
    pub corrupt_draft: bool,
    pub warning: Option<String>,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct SavedDocNodeDto {
    pub name: String,
    pub protocol: String,
    pub server: String,
    pub port: Option<u16>,
    pub enabled: bool,
    pub is_chain: bool,
    pub dialer_proxy: Option<String>,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct SavedDocGroupDto {
    pub name: String,
    pub kind: String,
    pub members: Vec<String>,
    pub test_url: Option<String>,
    pub test_interval: Option<u32>,
    pub enabled: bool,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct SavedEditorSnapshotDto {
    pub config_id: String,
    pub name: String,
    pub dirty: bool,
    pub external_change: bool,
    pub corrupt_draft: bool,
    pub can_undo: bool,
    pub can_redo: bool,
    pub error: Option<String>,
    pub nodes: Vec<SavedDocNodeDto>,
    pub groups: Vec<SavedDocGroupDto>,
    pub rules: Vec<String>,
    pub disabled_rules: Vec<String>,
    pub mixed_port: Option<u16>,
    pub mode: String,
    pub log_level: String,
    pub allow_lan: bool,
    pub dns_enabled: bool,
}

#[derive(Clone, Debug, uniffi::Enum)]
pub enum SavedEditorActionDto {
    SetName {
        name: String,
    },
    ToggleNode {
        name: String,
        enabled: bool,
    },
    DeleteNode {
        name: String,
    },
    EditNode {
        original_name: String,
        new_name: String,
        server: String,
        port: Option<u16>,
    },
    ReorderNode {
        from_name: String,
        to_name: String,
    },
    AddGroup {
        name: String,
    },
    ToggleGroup {
        name: String,
        enabled: bool,
    },
    DeleteGroup {
        name: String,
    },
    EditGroup {
        original_name: String,
        new_name: String,
        kind: String,
        test_url: String,
        test_interval: String,
    },
    SetGroupMember {
        group_name: String,
        member: String,
        included: bool,
    },
    ReorderGroup {
        from_name: String,
        to_name: String,
    },
    ReorderGroupMember {
        group_name: String,
        from_member: String,
        to_member: String,
    },
    AddRule {
        line: String,
    },
    SetRuleTarget {
        index: u32,
        target: String,
    },
    ToggleRule {
        index: u32,
        enabled: bool,
    },
    DeleteRule {
        index: u32,
    },
    AddRuleSetUrl {
        target_group: String,
        url: String,
    },
    SetBasicSettings {
        mixed_port: String,
        mode: String,
        log_level: String,
        allow_lan: bool,
        dns_enabled: bool,
    },
}
