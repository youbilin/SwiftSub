//! Conversion helpers, panic boundary guards, and `EventSink` -> `EngineEventListener` adapter.

use std::panic::{AssertUnwindSafe, catch_unwind};
use std::sync::Arc;

use swiftsub_core::catalog::Preset;
use swiftsub_core::model::GroupKind;
use swiftsub_engine::dns::DnsFormState;
use swiftsub_engine::runtime::{
    EngineEvent as EngEvent, EventSink, ServerStatusSnapshot, StateDomain as EngDomain,
    ToastSeverity as EngSeverity, UpdateDownloadStage as EngUpdateStage,
};
use swiftsub_engine::saved_configs::SavedEditorSession;
use swiftsub_engine::saved_document::{text as yaml_text, unsigned as yaml_unsigned};
use swiftsub_engine::settings::{AppSettings, AppThemeMode, FetchProxyMode};
use swiftsub_engine::template::ImportInputKind;
use swiftsub_engine::workspace::BatchToggleMode;

use crate::dto::*;

/// Executes `f` inside `catch_unwind`, guaranteeing zero Rust panics ever cross `extern "C"`.
pub fn guard_ffi<T, F>(f: F) -> Result<T, SwiftSubError>
where
    F: FnOnce() -> Result<T, SwiftSubError>,
{
    match catch_unwind(AssertUnwindSafe(f)) {
        Ok(res) => res,
        Err(payload) => {
            let msg = if let Some(s) = payload.downcast_ref::<&str>() {
                (*s).to_string()
            } else if let Some(s) = payload.downcast_ref::<String>() {
                s.clone()
            } else {
                "unexpected panic across FFI boundary".to_string()
            };
            Err(SwiftSubError::Internal { message: msg })
        }
    }
}

/// Classifies an engine error string into the most specific [`SwiftSubError`] variant.
pub fn map_engine_err(message: String) -> SwiftSubError {
    if message.contains("外部修改") {
        return SwiftSubError::ExternalFileConflict {
            config_id: String::new(),
            config_name: String::new(),
            message,
        };
    }
    if message.contains("草稿读取失败") || message.contains("草稿无法读取") {
        return SwiftSubError::DraftCorrupted {
            config_id: String::new(),
            message,
        };
    }
    if message.contains("找不到")
        || message.contains("未找到")
        || message.contains("不存在")
        || message.contains("已删除")
        || message.to_lowercase().contains("not found")
    {
        return SwiftSubError::NotFound { message };
    }
    if message.contains("正在进行中") || message.contains("正在更新中") {
        return SwiftSubError::Busy { message };
    }
    if message.contains("端口") && message.contains("占用") {
        return SwiftSubError::Server { message };
    }
    if message.contains("HTTP") || message.contains("拉取") || message.contains("请求") {
        return SwiftSubError::Network {
            status_code: None,
            message,
        };
    }
    if message.contains("数据库") || message.contains("SQL") || message.contains("文件失败")
    {
        return SwiftSubError::Storage { message };
    }
    SwiftSubError::Validation {
        field: None,
        line: None,
        message,
    }
}

/// Bridges `swiftsub_engine::runtime::EventSink` to UniFFI's `EngineEventListener`.
pub struct CallbackSink {
    listener: Box<dyn EngineEventListener>,
}

impl CallbackSink {
    pub fn new(listener: Box<dyn EngineEventListener>) -> Arc<Self> {
        Arc::new(Self { listener })
    }
}

impl EventSink for CallbackSink {
    fn on_event(&self, event: EngEvent) {
        let dto = convert_event(event);
        // Never allow a misbehaving foreign callback to unwind into Rust worker threads.
        let _ = catch_unwind(AssertUnwindSafe(|| {
            self.listener.on_event(dto);
        }));
    }
}

fn convert_domain(d: EngDomain) -> StateDomain {
    match d {
        EngDomain::GeneratorWorkspace => StateDomain::GeneratorWorkspace,
        EngDomain::NodesAndSubscriptions => StateDomain::NodesAndSubscriptions,
        EngDomain::SavedConfigs => StateDomain::SavedConfigs,
        EngDomain::SavedEditor => StateDomain::SavedEditor,
        EngDomain::Templates => StateDomain::Templates,
        EngDomain::Settings => StateDomain::Settings,
        EngDomain::ServerAndLan => StateDomain::ServerAndLan,
    }
}

fn convert_severity(s: EngSeverity) -> ToastSeverity {
    match s {
        EngSeverity::Info => ToastSeverity::Info,
        EngSeverity::Success => ToastSeverity::Success,
        EngSeverity::Warning => ToastSeverity::Warning,
        EngSeverity::Error => ToastSeverity::Error,
    }
}

pub fn convert_lan_interface(i: &swiftsub_server::LanInterface) -> LanInterfaceDto {
    let score = (if i.has_gateway { 100 } else { 0 }) - (if i.is_virtual { 50 } else { 0 });
    LanInterfaceDto {
        name: i.name.clone(),
        ip: i.ip.to_string(),
        is_virtual: i.is_virtual,
        score,
    }
}

fn convert_event(e: EngEvent) -> EngineEvent {
    match e {
        EngEvent::StateChanged { domain, revision } => EngineEvent::StateChanged {
            domain: convert_domain(domain),
            revision,
        },
        EngEvent::Toast { severity, message } => EngineEvent::Toast {
            severity: convert_severity(severity),
            message,
        },
        EngEvent::RefreshStateChanged {
            active_sub_ids,
            queued_sub_ids,
        } => EngineEvent::RefreshStateChanged {
            active_sub_ids,
            queued_sub_ids,
        },
        EngEvent::LanInterfacesUpdated {
            interfaces,
            refreshing,
        } => EngineEvent::LanInterfacesUpdated {
            interfaces: interfaces.iter().map(convert_lan_interface).collect(),
            refreshing,
        },
        EngEvent::RuleContentLoaded {
            request_id,
            rule_id,
            result,
        } => EngineEvent::RuleContentLoaded {
            request_id,
            rule_id,
            result: RuleContentLoadDto {
                ok: result.ok,
                content: result.content,
                is_local_override: result.is_local_override,
                updated_at: result.updated_at,
                error: result.error,
            },
        },
        EngEvent::BuiltinRulesUpdateFinished {
            ok,
            updated_at,
            message,
        } => EngineEvent::BuiltinRulesUpdateFinished {
            ok,
            updated_at,
            message,
        },
        EngEvent::MihomoCheckFinished { ok, summary } => {
            EngineEvent::MihomoCheckFinished { ok, summary }
        }
        EngEvent::UpdateCheckFinished {
            current_version,
            result,
            error,
        } => EngineEvent::UpdateCheckFinished {
            result: result.map(|r| ReleaseInfoDto {
                current_version,
                latest_version: r.version,
                has_update: r.has_update,
                release_url: r.html_url,
                download_url: r.download_url,
                asset_name: r.asset_name,
                asset_size: r.asset_size,
                sha256_url: r.sha256_url,
                published_at: r.published_at,
                notes: r.notes,
            }),
            error,
        },
        EngEvent::UpdateDownloadProgress {
            stage,
            downloaded_bytes,
            total_bytes,
            speed_bytes_per_sec,
            installer_path,
            sha256_verified,
            message,
        } => EngineEvent::UpdateDownloadProgress {
            stage: match stage {
                EngUpdateStage::Downloading => UpdateDownloadStageDto::Downloading,
                EngUpdateStage::Verifying => UpdateDownloadStageDto::Verifying,
                EngUpdateStage::Ready => UpdateDownloadStageDto::Ready,
                EngUpdateStage::Failed => UpdateDownloadStageDto::Failed,
                EngUpdateStage::Cancelled => UpdateDownloadStageDto::Cancelled,
            },
            downloaded_bytes,
            total_bytes,
            speed_bytes_per_sec,
            installer_path,
            sha256_verified,
            message,
        },
        EngEvent::ClashImportVerified {
            config_id,
            pulled,
            message,
        } => EngineEvent::ClashImportVerified {
            config_id,
            pulled,
            message,
        },
    }
}

pub fn convert_theme_to_dto(t: AppThemeMode) -> ThemeModeDto {
    match t {
        AppThemeMode::System => ThemeModeDto::System,
        AppThemeMode::Light => ThemeModeDto::Light,
        AppThemeMode::Dark => ThemeModeDto::Dark,
    }
}

pub fn convert_theme_from_dto(t: ThemeModeDto) -> AppThemeMode {
    match t {
        ThemeModeDto::System => AppThemeMode::System,
        ThemeModeDto::Light => AppThemeMode::Light,
        ThemeModeDto::Dark => AppThemeMode::Dark,
    }
}

pub fn convert_proxy_mode_to_dto(m: FetchProxyMode) -> FetchProxyModeDto {
    match m {
        FetchProxyMode::System => FetchProxyModeDto::System,
        FetchProxyMode::Direct => FetchProxyModeDto::Direct,
        FetchProxyMode::Custom => FetchProxyModeDto::Custom,
    }
}

pub fn convert_proxy_mode_from_dto(m: FetchProxyModeDto) -> FetchProxyMode {
    match m {
        FetchProxyModeDto::System => FetchProxyMode::System,
        FetchProxyModeDto::Direct => FetchProxyMode::Direct,
        FetchProxyModeDto::Custom => FetchProxyMode::Custom,
    }
}

pub fn convert_group_kind_to_dto(k: GroupKind) -> GroupKindDto {
    match k {
        GroupKind::Select => GroupKindDto::Select,
        GroupKind::UrlTest => GroupKindDto::UrlTest,
        GroupKind::Fallback => GroupKindDto::Fallback,
        GroupKind::LoadBalance => GroupKindDto::LoadBalance,
        GroupKind::Relay => GroupKindDto::Relay,
    }
}

pub fn convert_group_kind_from_dto(k: GroupKindDto) -> GroupKind {
    match k {
        GroupKindDto::Select => GroupKind::Select,
        GroupKindDto::UrlTest => GroupKind::UrlTest,
        GroupKindDto::Fallback => GroupKind::Fallback,
        GroupKindDto::LoadBalance => GroupKind::LoadBalance,
        GroupKindDto::Relay => GroupKind::Relay,
    }
}

pub fn convert_preset_to_dto(p: Preset) -> PresetDto {
    match p {
        Preset::Minimal => PresetDto::Minimal,
        Preset::Standard => PresetDto::Standard,
        Preset::Full => PresetDto::Full,
    }
}

pub fn convert_preset_from_dto(p: PresetDto) -> Preset {
    match p {
        PresetDto::Minimal => Preset::Minimal,
        PresetDto::Standard => Preset::Standard,
        PresetDto::Full => Preset::Full,
    }
}

pub fn convert_batch_toggle_from_dto(m: BatchToggleModeDto) -> BatchToggleMode {
    match m {
        BatchToggleModeDto::Enable => BatchToggleMode::Enable,
        BatchToggleModeDto::Disable => BatchToggleMode::Disable,
        BatchToggleModeDto::Invert => BatchToggleMode::Invert,
    }
}

pub fn convert_import_kind(k: ImportInputKind) -> ImportInputKindDto {
    match k {
        ImportInputKind::Empty => ImportInputKindDto::Empty,
        ImportInputKind::SubscriptionUrls => ImportInputKindDto::SubscriptionUrls,
        ImportInputKind::ClashYaml => ImportInputKindDto::ClashYaml,
        ImportInputKind::NodeLinksOrBase64 => ImportInputKindDto::NodeLinksOrBase64,
        ImportInputKind::Unknown => ImportInputKindDto::Unknown,
    }
}

pub fn convert_server_status(s: &ServerStatusSnapshot) -> ServerStatusDto {
    ServerStatusDto {
        running: s.running,
        port: s.port,
        fixed_port: s.fixed_port,
        bind_lan: s.bind_lan,
        lan_private_only: s.lan_private_only,
        selected_lan_host: s.selected_lan_host.clone(),
        active_lan_host: s.active_lan_host.clone(),
        lan_interfaces: s.lan_interfaces.iter().map(convert_lan_interface).collect(),
        error: s.error.clone(),
    }
}

pub fn convert_settings(s: &AppSettings) -> AppSettingsDto {
    AppSettingsDto {
        data_dir: s.data_dir.display().to_string(),
        theme_mode: convert_theme_to_dto(s.theme_mode),
        close_to_tray: s.close_to_tray,
        auto_start: s.auto_start,
        fetch_proxy_mode: convert_proxy_mode_to_dto(s.fetch_proxy_mode),
        fetch_proxy_url: s.fetch_proxy_url.clone(),
        server_fixed_port: s.server_fixed_port,
        server_bind_lan: s.server_bind_lan,
        server_lan_host: s.server_lan_host.clone(),
        server_lan_private_only: s.server_lan_private_only,
        mihomo_binary_path: s
            .mihomo_binary_path
            .as_ref()
            .map(|p| p.display().to_string()),
        update_repo: s.update_repo.clone(),
        update_mirror_url: s.update_mirror_url.clone(),
        backup_restore_pending: s.backup_restore_pending,
    }
}

pub fn convert_dns_form_to_dto(f: DnsFormState) -> DnsFormDto {
    DnsFormDto {
        flags: f.flags,
        fields: f.fields,
        lists: f.lists,
        maps: f.maps,
        enhanced_mode: f.enhanced_mode,
        fake_ip_filter_mode: f.fake_ip_filter_mode,
        baseline_yaml: f.baseline_yaml,
    }
}

pub fn convert_dns_form_from_dto(f: DnsFormDto) -> DnsFormState {
    DnsFormState {
        flags: f.flags,
        fields: f.fields,
        lists: f.lists,
        maps: f.maps,
        enhanced_mode: f.enhanced_mode,
        fake_ip_filter_mode: f.fake_ip_filter_mode,
        baseline_yaml: f.baseline_yaml,
    }
}

pub fn convert_saved_card(c: &swiftsub_engine::runtime::SavedConfigCard) -> SavedConfigCardDto {
    SavedConfigCardDto {
        id: c.config.id.clone(),
        name: c.config.name.clone(),
        is_generated: c.summary.generated,
        is_current_generated: c.is_current_generated,
        invalid_yaml: c.summary.invalid,
        proxy_count: c.summary.proxies as u32,
        group_count: c.summary.groups as u32,
        rule_count: c.summary.rules as u32,
        summary_text: c.summary.text(),
        updated_at: c.config.updated_at,
        pull_status: c.pull_status.clone(),
        local_url: c.local_url.clone(),
        lan_url: c.lan_url.clone(),
    }
}

pub fn convert_saved_editor_snapshot(session: &SavedEditorSession) -> SavedEditorSnapshotDto {
    let mut nodes = Vec::new();
    let mut groups = Vec::new();
    let mut rules = Vec::new();
    let mut disabled_rules = Vec::new();
    let mut mixed_port = None;
    let mut mode = "rule".to_string();
    let mut log_level = "info".to_string();
    let mut allow_lan = false;
    let mut dns_enabled = true;

    if let Some(doc) = &session.document {
        for p in doc.items("proxies") {
            let name = yaml_text(&p, "name");
            let dialer = {
                let d = yaml_text(&p, "dialer-proxy");
                (!d.is_empty()).then_some(d)
            };
            nodes.push(SavedDocNodeDto {
                name,
                protocol: yaml_text(&p, "type"),
                server: yaml_text(&p, "server"),
                port: yaml_unsigned(p.get("port")).and_then(|v| u16::try_from(v).ok()),
                enabled: true,
                is_chain: dialer.is_some(),
                dialer_proxy: dialer,
            });
        }
        for disabled in &doc.metadata.disabled_nodes {
            let p = &disabled.value;
            let dialer = {
                let d = yaml_text(p, "dialer-proxy");
                (!d.is_empty()).then_some(d)
            };
            nodes.push(SavedDocNodeDto {
                name: yaml_text(p, "name"),
                protocol: yaml_text(p, "type"),
                server: yaml_text(p, "server"),
                port: yaml_unsigned(p.get("port")).and_then(|v| u16::try_from(v).ok()),
                enabled: false,
                is_chain: dialer.is_some(),
                dialer_proxy: dialer,
            });
        }
        for g in doc.items("proxy-groups") {
            let name = yaml_text(&g, "name");
            let members = g
                .get("proxies")
                .and_then(serde_yaml_ng::Value::as_sequence)
                .map(|seq| {
                    seq.iter()
                        .filter_map(serde_yaml_ng::Value::as_str)
                        .map(str::to_string)
                        .collect()
                })
                .unwrap_or_default();
            let url = {
                let u = yaml_text(&g, "url");
                (!u.is_empty()).then_some(u)
            };
            let interval = yaml_unsigned(g.get("interval")).and_then(|v| u32::try_from(v).ok());
            groups.push(SavedDocGroupDto {
                name,
                kind: yaml_text(&g, "type"),
                members,
                test_url: url,
                test_interval: interval,
                enabled: true,
            });
        }
        for disabled in &doc.metadata.disabled_groups {
            let g = &disabled.value;
            let members = g
                .get("proxies")
                .and_then(serde_yaml_ng::Value::as_sequence)
                .map(|seq| {
                    seq.iter()
                        .filter_map(serde_yaml_ng::Value::as_str)
                        .map(str::to_string)
                        .collect()
                })
                .unwrap_or_default();
            let url = {
                let u = yaml_text(g, "url");
                (!u.is_empty()).then_some(u)
            };
            let interval = yaml_unsigned(g.get("interval")).and_then(|v| u32::try_from(v).ok());
            groups.push(SavedDocGroupDto {
                name: yaml_text(g, "name"),
                kind: yaml_text(g, "type"),
                members,
                test_url: url,
                test_interval: interval,
                enabled: false,
            });
        }
        rules = doc.rules();
        disabled_rules = doc
            .metadata
            .disabled_rules
            .iter()
            .map(|r| r.line.clone())
            .collect();
        mixed_port = yaml_unsigned(doc.root.get("mixed-port")).and_then(|v| u16::try_from(v).ok());
        let root_mode = yaml_text(&doc.root, "mode");
        if !root_mode.is_empty() {
            mode = root_mode;
        }
        let root_log = yaml_text(&doc.root, "log-level");
        if !root_log.is_empty() {
            log_level = root_log;
        }
        allow_lan = doc
            .root
            .get("allow-lan")
            .and_then(serde_yaml_ng::Value::as_bool)
            .unwrap_or(false);
        dns_enabled = doc
            .root
            .get("dns")
            .and_then(|d| d.get("enable"))
            .and_then(serde_yaml_ng::Value::as_bool)
            .unwrap_or(true);
    }

    SavedEditorSnapshotDto {
        config_id: session.config_id.clone(),
        name: session.name.clone(),
        dirty: session.dirty,
        external_change: session.external_change,
        corrupt_draft: session.corrupt_draft,
        can_undo: session.can_undo(),
        can_redo: session.can_redo(),
        error: session.error.clone(),
        nodes,
        groups,
        rules,
        disabled_rules,
        mixed_port,
        mode,
        log_level,
        allow_lan,
        dns_enabled,
    }
}
