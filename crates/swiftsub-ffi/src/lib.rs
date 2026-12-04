//! UniFFI 0.32 C# FFI facade (`swiftsub_ffi.dll`) for SwiftSub v2.0.
//!
//! Strictly implements `docs/winui3-refactor/03-FFI-CONTRACT-SPEC.md`:
//! - Zero business logic in FFI: delegates all logic to `swiftsub-engine`.
//! - Every entry point is wrapped with `guard_ffi` (`catch_unwind`) so no Rust panic
//!   can ever cross `extern "C"`.

mod convert;
pub mod dto;

use std::collections::HashSet;
use std::path::PathBuf;
use std::sync::{Arc, Mutex};

use swiftsub_core::catalog::{self, Preset};
use swiftsub_core::generator::{DnsOptions, RuleSetBinding};
use swiftsub_core::model::{GroupKind, NodeFilter, Rule};
use swiftsub_core::region::Region;
use swiftsub_engine::dns::DnsFormState;
use swiftsub_engine::labels::workspace_category;
use swiftsub_engine::ordering::WorkspaceNodeKind;
use swiftsub_engine::platform::{self, SingleInstanceGuard};
use swiftsub_engine::runtime::{
    EngineBootOptions, EngineBootResult, EngineRuntime, StateDomain as EngDomain,
};
use swiftsub_engine::settings::GenerationDefaults;
use swiftsub_engine::template::{
    TemplateSnapshot, inspect_import_input as engine_inspect_import, rule_set_binding_from_url,
    template_summary_counts,
};
use swiftsub_engine::template_editor::{OpenTemplateMode, TemplateEditorSession};
use swiftsub_engine::workspace::{
    BatchRenameInput, UpdatePolicyGroupInput, UpsertChainInput, UpsertFilterGroupInput,
};

use crate::convert::*;
pub use crate::dto::*;

uniffi::setup_scaffolding!();

// -----------------------------------------------------------------------------
// Section 3: Free Functions & Single-Instance Handle
// -----------------------------------------------------------------------------

#[derive(uniffi::Object)]
pub struct SingleInstanceHandle {
    guard: Mutex<SingleInstanceGuard>,
}

#[uniffi::export]
impl SingleInstanceHandle {
    /// Non-blocking poll checking whether a second process requested window activation.
    pub fn poll_wakeup(&self) -> bool {
        guard_ffi(|| {
            let guard = self.guard.lock().unwrap_or_else(|p| p.into_inner());
            Ok(guard.poll_wakeup())
        })
        .unwrap_or(false)
    }
}

/// Returns the Rust `swiftsub-core` version string.
#[uniffi::export]
pub fn core_version() -> String {
    guard_ffi(|| Ok(swiftsub_engine::core_version().to_string())).unwrap_or_default()
}

/// Returns basic runtime metadata from `swiftsub-engine` / `swiftsub-core`.
#[uniffi::export]
pub fn get_engine_runtime_info() -> Result<EngineRuntimeInfoDto, SwiftSubError> {
    guard_ffi(|| {
        let info = swiftsub_engine::runtime_info();
        Ok(EngineRuntimeInfoDto {
            core_version: info.core_version,
            supported_region_count: info.supported_region_count,
        })
    })
}

/// Smoke helper to verify typed `SwiftSubError` propagation across UniFFI.
#[uniffi::export]
pub fn ping_error_mapping(trigger_validation_error: bool) -> Result<String, SwiftSubError> {
    guard_ffi(|| {
        if trigger_validation_error {
            return Err(SwiftSubError::Validation {
                field: Some("ping".to_string()),
                line: Some(1),
                message: "simulated validation error from swiftsub_ffi".to_string(),
            });
        }
        Ok(format!("pong:{}", swiftsub_engine::core_version()))
    })
}

/// Resolves the active SwiftSub data directory (`SWIFTSUB_DATA_DIR` -> `.installed` -> portable -> AppData).
#[uniffi::export]
pub fn resolve_data_dir(exe_dir: String) -> String {
    guard_ffi(|| {
        let trimmed = exe_dir.trim();
        let path = if trimmed.is_empty() {
            platform::data_dir()
        } else {
            platform::resolve_data_dir(Some(std::path::Path::new(trimmed)))
        };
        Ok(path.display().to_string())
    })
    .unwrap_or_default()
}

/// Acquires the data-directory-scoped single-instance mutex; wakes the existing process and returns `None` if already running.
#[uniffi::export]
pub fn acquire_single_instance(data_dir: String) -> Option<Arc<SingleInstanceHandle>> {
    guard_ffi(|| {
        let path = PathBuf::from(data_dir);
        Ok(SingleInstanceGuard::acquire(&path).map(|g| {
            Arc::new(SingleInstanceHandle {
                guard: Mutex::new(g),
            })
        }))
    })
    .ok()
    .flatten()
}

/// Real-time classification of pasted import text (URLs / multi-line links / Base64 / Clash YAML).
#[uniffi::export]
pub fn inspect_import_input(raw_text: String) -> ImportInputPreviewDto {
    guard_ffi(|| {
        let preview = engine_inspect_import(&raw_text);
        Ok(ImportInputPreviewDto {
            kind: convert_import_kind(preview.kind),
            detected_count: preview.detected_count,
            summary: preview.summary,
        })
    })
    .unwrap_or(ImportInputPreviewDto {
        kind: ImportInputKindDto::Unknown,
        detected_count: 0,
        summary: String::new(),
    })
}

/// Pure-local QR code SVG encoder for LAN subscription URLs or single-node share links.
#[uniffi::export]
pub fn encode_qr_svg(content: String) -> Result<QrSvgResultDto, SwiftSubError> {
    guard_ffi(|| {
        let encoded = swiftsub_engine::qr::encode_qr(&content).map_err(map_engine_err)?;
        Ok(QrSvgResultDto {
            svg: encoded.svg,
            module_size: encoded.size as u32,
        })
    })
}

/// Auto-detects a local Mihomo / Clash Verge core binary.
#[uniffi::export]
pub fn detect_mihomo_binary() -> Option<String> {
    guard_ffi(|| Ok(platform::detect_mihomo_binary().map(|p| p.display().to_string())))
        .ok()
        .flatten()
}

/// Builds the Windows Administrator Firewall inbound allow command for LAN sharing.
#[uniffi::export]
pub fn build_lan_firewall_command(exe_path: String, port: u16) -> String {
    guard_ffi(|| {
        Ok(platform::lan_firewall_command_for_exe(
            Some(&exe_path),
            port,
        ))
    })
    .unwrap_or_default()
}

// -----------------------------------------------------------------------------
// Section 4 & 5: SwiftSubEngine Main Facade (Six Business Domains)
// -----------------------------------------------------------------------------

#[derive(uniffi::Object)]
pub struct SwiftSubEngine {
    runtime: Arc<EngineRuntime>,
    boot: EngineBootResult,
}

#[uniffi::export]
impl SwiftSubEngine {
    /// Initializes the headless Rust engine (pending backup restore -> SQLite v4 -> workspace -> HTTP server & scheduler).
    #[uniffi::constructor]
    pub fn start(
        options: EngineBootOptionsDto,
        listener: Box<dyn EngineEventListener>,
    ) -> Result<Arc<Self>, SwiftSubError> {
        guard_ffi(|| {
            let sink = CallbackSink::new(listener);
            let (runtime, boot) = EngineRuntime::start(
                EngineBootOptions {
                    data_dir: PathBuf::from(options.data_dir),
                    exe_path: PathBuf::from(options.exe_path),
                    demo_mode: options.demo_mode,
                    app_version: options.app_version,
                },
                sink,
            )
            .map_err(map_engine_err)?;
            Ok(Arc::new(Self { runtime, boot }))
        })
    }

    /// Returns the boot result snapshot produced during [`SwiftSubEngine::start`].
    pub fn get_boot_result(&self) -> EngineBootResultDto {
        guard_ffi(|| {
            Ok(EngineBootResultDto {
                store_warning: self.boot.store_warning.clone(),
                restore_notice: self.boot.restore_notice.clone(),
                recovered_draft: self.boot.recovered_draft,
                server_status: convert_server_status(&self.boot.server_status),
                settings: convert_settings(&self.boot.settings),
            })
        })
        .unwrap_or_else(|_| EngineBootResultDto {
            store_warning: None,
            restore_notice: None,
            recovered_draft: false,
            server_status: self.get_server_status(),
            settings: self.get_app_settings(),
        })
    }

    /// Flushes client pulls and editor/workspace drafts before closing the application.
    pub fn prepare_close(&self) -> Result<(), SwiftSubError> {
        guard_ffi(|| self.runtime.prepare_close().map_err(map_engine_err))
    }

    /// Gracefully stops background scheduler, fetch workers, publication worker, and HTTP server.
    pub fn shutdown(&self) {
        let _ = guard_ffi(|| {
            self.runtime.shutdown();
            Ok(())
        });
    }

    // -------------------------------------------------------------------------
    // UI Preferences (`ui_*` prefix, never colliding with v1.1.0 keys)
    // -------------------------------------------------------------------------

    pub fn get_ui_preference(&self, key: String) -> Option<String> {
        guard_ffi(|| {
            if !key.starts_with("ui_") {
                return Ok(None);
            }
            let store = self
                .runtime
                .store()
                .lock()
                .unwrap_or_else(|p| p.into_inner());
            Ok(store.get_setting(&key).ok().flatten())
        })
        .ok()
        .flatten()
    }

    pub fn set_ui_preference(&self, key: String, value: String) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            if !key.starts_with("ui_") {
                return Err(SwiftSubError::Validation {
                    field: Some("key".into()),
                    line: None,
                    message: "UI 偏好键必须以 ui_ 开头".into(),
                });
            }
            let store = self
                .runtime
                .store()
                .lock()
                .unwrap_or_else(|p| p.into_inner());
            store
                .set_setting(&key, &value)
                .map_err(|e| SwiftSubError::Storage {
                    message: e.to_string(),
                })
        })
    }

    // -------------------------------------------------------------------------
    // Domain 1: Settings, Backup/Restore, Mihomo, Updates, DNS, Rule Sources
    // -------------------------------------------------------------------------

    pub fn get_app_settings(&self) -> AppSettingsDto {
        guard_ffi(|| Ok(convert_settings(&self.runtime.get_app_settings()))).unwrap_or_else(|_| {
            AppSettingsDto {
                data_dir: String::new(),
                theme_mode: ThemeModeDto::Light,
                close_to_tray: false,
                auto_start: false,
                fetch_proxy_mode: FetchProxyModeDto::System,
                fetch_proxy_url: String::new(),
                server_fixed_port: None,
                server_bind_lan: false,
                server_lan_host: None,
                server_lan_private_only: true,
                mihomo_binary_path: None,
                update_repo: "youbilin/SwiftSub".into(),
                update_mirror_url: String::new(),
                backup_restore_pending: false,
            }
        })
    }

    pub fn set_theme_mode(&self, mode: ThemeModeDto) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .set_theme_mode(convert_theme_from_dto(mode))
                .map_err(map_engine_err)
        })
    }

    pub fn set_close_to_tray(&self, enabled: bool) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .set_close_to_tray(enabled)
                .map_err(map_engine_err)
        })
    }

    pub fn set_auto_start(&self, enabled: bool) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .set_auto_start(enabled)
                .map_err(|m| SwiftSubError::Platform { message: m })
        })
    }

    pub fn set_fetch_proxy(
        &self,
        mode: FetchProxyModeDto,
        custom_url: Option<String>,
    ) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .set_fetch_proxy(convert_proxy_mode_from_dto(mode), custom_url)
                .map_err(map_engine_err)
        })
    }

    pub fn set_mihomo_binary_path(&self, path: Option<String>) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .set_mihomo_binary_path(path)
                .map_err(map_engine_err)
        })
    }

    pub fn run_mihomo_check(&self, yaml: String) -> Result<(), SwiftSubError> {
        guard_ffi(|| self.runtime.run_mihomo_check(yaml).map_err(map_engine_err))
    }

    pub fn set_update_mirror(&self, mirror_url: String) -> Result<String, SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .set_update_mirror(mirror_url)
                .map_err(map_engine_err)
        })
    }

    pub fn check_for_updates(&self) -> Result<(), SwiftSubError> {
        guard_ffi(|| self.runtime.check_for_updates().map_err(map_engine_err))
    }

    pub fn download_app_update(
        &self,
        download_url: String,
        asset_name: String,
        sha256_url: Option<String>,
    ) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .download_app_update(download_url, asset_name, sha256_url)
                .map_err(map_engine_err)
        })
    }

    pub fn cancel_app_update_download(&self) {
        let _ = guard_ffi(|| {
            self.runtime.cancel_app_update_download();
            Ok(())
        });
    }

    pub fn export_backup(
        &self,
        dest_path: String,
        passphrase: Option<String>,
    ) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .export_backup(std::path::Path::new(&dest_path), passphrase.as_deref())
                .map_err(map_engine_err)
        })
    }

    pub fn inspect_backup(
        &self,
        src_path: String,
        passphrase: Option<String>,
    ) -> Result<BackupPreviewDto, SwiftSubError> {
        guard_ffi(|| {
            let p = self
                .runtime
                .inspect_backup(std::path::Path::new(&src_path), passphrase.as_deref())
                .map_err(map_engine_err)?;
            Ok(BackupPreviewDto {
                path: p.path.display().to_string(),
                encrypted: p.encrypted,
                subscriptions: p.subscriptions as u32,
                saved_configs: p.saved_configs as u32,
                templates: p.templates as u32,
            })
        })
    }

    pub fn stage_backup_restore(
        &self,
        src_path: String,
        passphrase: Option<String>,
    ) -> Result<BackupPreviewDto, SwiftSubError> {
        guard_ffi(|| {
            let p = self
                .runtime
                .stage_backup_restore(std::path::Path::new(&src_path), passphrase.as_deref())
                .map_err(map_engine_err)?;
            Ok(BackupPreviewDto {
                path: p.path.display().to_string(),
                encrypted: p.encrypted,
                subscriptions: p.subscriptions as u32,
                saved_configs: p.saved_configs as u32,
                templates: p.templates as u32,
            })
        })
    }

    pub fn get_generation_defaults(&self) -> GenerationDefaultsDto {
        guard_ffi(|| {
            let (defaults, base_url, updated_at) = self.runtime.get_generation_defaults();
            let dns_form = DnsFormState::from_options(&defaults.dns);
            let dns_yaml = defaults.dns.to_yaml().unwrap_or_default();
            Ok(GenerationDefaultsDto {
                mixed_port: defaults.mixed_port,
                allow_lan: defaults.allow_lan,
                test_url: defaults.test_url,
                test_interval: defaults.test_interval,
                test_tolerance: defaults.test_tolerance,
                dns_form: convert_dns_form_to_dto(dns_form),
                dns_yaml,
                rule_provider_base_url: base_url,
                rules_updated_at: updated_at,
            })
        })
        .unwrap_or_else(|_| {
            let dns = DnsOptions::default();
            let form = DnsFormState::from_options(&dns);
            GenerationDefaultsDto {
                mixed_port: 7897,
                allow_lan: false,
                test_url: "https://www.gstatic.com/generate_204".into(),
                test_interval: 300,
                test_tolerance: 50,
                dns_form: convert_dns_form_to_dto(form),
                dns_yaml: dns.to_yaml().unwrap_or_default(),
                rule_provider_base_url: String::new(),
                rules_updated_at: None,
            }
        })
    }

    pub fn save_generation_defaults(
        &self,
        input: SaveGenerationDefaultsInputDto,
    ) -> Result<GenerationDefaultsDto, SwiftSubError> {
        guard_ffi(|| {
            let dns = if let Some(yaml) = input.dns_yaml {
                DnsOptions::from_yaml(&yaml).map_err(|e| map_engine_err(e.to_string()))?
            } else if let Some(form) = input.dns_form {
                convert_dns_form_from_dto(form)
                    .to_options()
                    .map_err(map_engine_err)?
            } else {
                self.runtime.get_generation_defaults().0.dns
            };
            let defaults = GenerationDefaults {
                dns,
                test_url: input.test_url,
                test_interval: input.test_interval,
                test_tolerance: input.test_tolerance,
                mixed_port: input.mixed_port,
                allow_lan: input.allow_lan,
            };
            self.runtime
                .save_generation_defaults(defaults)
                .map_err(map_engine_err)?;
            Ok(self.get_generation_defaults())
        })
    }

    pub fn convert_dns_form_to_yaml(&self, form: DnsFormDto) -> Result<String, SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .convert_dns_form_to_yaml(&convert_dns_form_from_dto(form))
                .map_err(map_engine_err)
        })
    }

    pub fn convert_dns_yaml_to_form(&self, yaml: String) -> Result<DnsFormDto, SwiftSubError> {
        guard_ffi(|| {
            let form = self
                .runtime
                .convert_dns_yaml_to_form(&yaml)
                .map_err(map_engine_err)?;
            Ok(convert_dns_form_to_dto(form))
        })
    }

    pub fn save_rule_provider_mirror(
        &self,
        base_url: String,
    ) -> Result<RuleSourceStateDto, SwiftSubError> {
        guard_ffi(|| {
            let saved = self
                .runtime
                .save_rule_provider_mirror(base_url)
                .map_err(map_engine_err)?;
            let state = self
                .runtime
                .state()
                .read()
                .unwrap_or_else(|p| p.into_inner());
            Ok(RuleSourceStateDto {
                base_url: saved,
                rules_updated_at: state.workspace.rules_updated_at,
                updating: state.rule_updates_busy,
            })
        })
    }

    pub fn trigger_builtin_rules_update(&self) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .trigger_builtin_rules_update()
                .map_err(map_engine_err)
        })
    }

    // -------------------------------------------------------------------------
    // Domain 2: Subscriptions & Nodes
    // -------------------------------------------------------------------------

    pub fn get_nodes_snapshot(&self, search_query: Option<String>) -> NodesSidebarSnapshotDto {
        guard_ffi(|| {
            let query = search_query.unwrap_or_default().trim().to_lowercase();
            let state = self
                .runtime
                .state()
                .read()
                .unwrap_or_else(|p| p.into_inner());
            let ws = &state.workspace;
            let ordered = ws.node_items();
            let total_count = ordered.len() as u32;
            let enabled_count = ws.nodes.iter().filter(|n| n.enabled).count() as u32
                + ws.chains.iter().filter(|c| !c.disabled).count() as u32;

            let mut items = Vec::with_capacity(ordered.len());
            for item in ordered {
                match item.kind {
                    WorkspaceNodeKind::Node(idx) => {
                        let node = &ws.nodes[idx];
                        let name = node.name().to_string();
                        let proto = node.proxy.kind().to_string();
                        let region = node.region.label().to_string();
                        if !query.is_empty()
                            && !name.to_lowercase().contains(&query)
                            && !proto.to_lowercase().contains(&query)
                            && !node.source_name.to_lowercase().contains(&query)
                            && !region.to_lowercase().contains(&query)
                        {
                            continue;
                        }
                        let fatal = node.proxy.fatal_issue();
                        items.push(NodeRowDto {
                            key: node.source_key.clone(),
                            is_chain: false,
                            name,
                            protocol_badge: short_protocol_badge(&proto),
                            region_label: region,
                            source_name: node.source_name.clone(),
                            enabled: node.enabled,
                            has_warning: fatal.is_some(),
                            warning_summary: fatal,
                            chain_route: None,
                        });
                    }
                    WorkspaceNodeKind::Chain(idx) => {
                        let chain = &ws.chains[idx];
                        if !query.is_empty() && !chain.name.to_lowercase().contains(&query) {
                            continue;
                        }
                        let route = format!("{} → {}", chain.entry_name, chain.landing_name);
                        let missing = !ws.nodes.iter().any(|n| {
                            n.enabled
                                && (n.source_key == chain.entry_node
                                    || n.name() == chain.entry_node)
                        }) || !ws.nodes.iter().any(|n| {
                            n.enabled
                                && (n.source_key == chain.landing_node
                                    || n.name() == chain.landing_node)
                        });
                        items.push(NodeRowDto {
                            key: item.key,
                            is_chain: true,
                            name: chain.name.clone(),
                            protocol_badge: "链式".into(),
                            region_label: "链式".into(),
                            source_name: "链式代理".into(),
                            enabled: !chain.disabled,
                            has_warning: missing,
                            warning_summary: missing
                                .then(|| "链式入口或出口节点已停用或缺失".to_string()),
                            chain_route: Some(route),
                        });
                    }
                }
            }
            let filtered_count = items.len() as u32;
            Ok(NodesSidebarSnapshotDto {
                items,
                total_count,
                enabled_count,
                filtered_count,
                refreshing_sub_ids: Vec::new(),
            })
        })
        .unwrap_or(NodesSidebarSnapshotDto {
            items: Vec::new(),
            total_count: 0,
            enabled_count: 0,
            filtered_count: 0,
            refreshing_sub_ids: Vec::new(),
        })
    }

    pub fn add_subscription_or_nodes(
        &self,
        input: AddSourceInputDto,
    ) -> Result<AddSourceResultDto, SwiftSubError> {
        guard_ffi(|| {
            let res = self
                .runtime
                .add_subscription_or_nodes(&input.raw_text, input.custom_name)
                .map_err(map_engine_err)?;
            Ok(AddSourceResultDto {
                added_subscriptions: res.added_subscriptions,
                added_nodes: res.added_nodes,
                duplicate_nodes: res.duplicate_nodes,
                summary: res.summary,
            })
        })
    }

    pub fn refresh_subscription(&self, sub_id: i64) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .refresh_subscription(sub_id)
                .map_err(map_engine_err)
        })
    }

    pub fn refresh_all_subscriptions(&self) -> Result<u32, SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .refresh_all_subscriptions()
                .map_err(map_engine_err)
        })
    }

    pub fn delete_subscription(&self, sub_id: i64) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .delete_subscription(sub_id)
                .map_err(map_engine_err)
        })
    }

    pub fn get_subscriptions_and_logs(
        &self,
        log_limit: u32,
    ) -> Result<SubscriptionsDialogDto, SwiftSubError> {
        guard_ffi(|| {
            let subs = {
                let state = self
                    .runtime
                    .state()
                    .read()
                    .unwrap_or_else(|p| p.into_inner());
                state
                    .subscriptions
                    .iter()
                    .map(|s| SubscriptionHealthDto {
                        id: s.id,
                        name: s.name.clone(),
                        url: s.url.clone(),
                        enabled: s.enabled,
                        node_count: s.node_count as u32,
                        traffic_upload: s.traffic_upload,
                        traffic_download: s.traffic_download,
                        traffic_total: s.traffic_total,
                        expire_at: s.expire_at,
                        last_ok_at: s.last_ok_at,
                        last_error: s.last_error.clone(),
                        refresh_minutes: s.refresh_minutes,
                        is_refreshing: false,
                    })
                    .collect()
            };
            let logs = self
                .runtime
                .list_refresh_logs(log_limit.max(1))
                .map_err(map_engine_err)?
                .into_iter()
                .map(|l| RefreshLogDto {
                    id: l.id,
                    sub_id: l.sub_id,
                    ok: l.ok,
                    message: l.message,
                    created_at: l.at,
                })
                .collect();
            Ok(SubscriptionsDialogDto {
                subscriptions: subs,
                logs,
            })
        })
    }

    pub fn toggle_node_enabled(
        &self,
        node_key: String,
        enabled: bool,
    ) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .toggle_node_enabled(&node_key, enabled)
                .map_err(map_engine_err)
        })
    }

    pub fn batch_toggle_nodes(
        &self,
        node_keys: Vec<String>,
        mode: BatchToggleModeDto,
    ) -> Result<u32, SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .batch_toggle_nodes(&node_keys, convert_batch_toggle_from_dto(mode))
                .map_err(map_engine_err)
        })
    }

    pub fn batch_rename_nodes(&self, input: BatchRenameInputDto) -> Result<u32, SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .batch_rename_nodes(&BatchRenameInput {
                    node_keys: input.node_keys,
                    prefix: input.prefix,
                    find: input.find,
                    replace: input.replace,
                })
                .map_err(map_engine_err)
        })
    }

    pub fn get_node_edit_detail(
        &self,
        node_key: String,
    ) -> Result<NodeEditDetailDto, SwiftSubError> {
        guard_ffi(|| {
            let state = self
                .runtime
                .state()
                .read()
                .unwrap_or_else(|p| p.into_inner());
            let node = state
                .workspace
                .nodes
                .iter()
                .find(|n| n.source_key == node_key)
                .ok_or_else(|| SwiftSubError::NotFound {
                    message: "找不到指定节点".into(),
                })?;
            let proxy_yaml = node
                .proxy
                .to_yaml_text()
                .map_err(|e| map_engine_err(e.to_string()))?;
            Ok(NodeEditDetailDto {
                key: node.source_key.clone(),
                name: node.name().to_string(),
                proxy_yaml,
                share_link: node.proxy.to_share_link(),
            })
        })
    }

    pub fn save_node_edit(
        &self,
        node_key: String,
        new_name: String,
        proxy_yaml: String,
    ) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .save_node_edit(&node_key, &new_name, &proxy_yaml)
                .map_err(map_engine_err)
        })
    }

    pub fn delete_node(&self, node_key: String) -> Result<(), SwiftSubError> {
        guard_ffi(|| self.runtime.delete_node(&node_key).map_err(map_engine_err))
    }

    pub fn reorder_workspace_node(
        &self,
        from_key: String,
        to_key: String,
    ) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .reorder_workspace_node(&from_key, &to_key)
                .map_err(map_engine_err)
        })
    }

    pub fn export_node_share_link(&self, node_key: String) -> Result<String, SwiftSubError> {
        guard_ffi(|| {
            let state = self
                .runtime
                .state()
                .read()
                .unwrap_or_else(|p| p.into_inner());
            state
                .workspace
                .export_node_share_link(&node_key)
                .map_err(map_engine_err)
        })
    }

    // -------------------------------------------------------------------------
    // Domain 3: Generator Workspace
    // -------------------------------------------------------------------------

    pub fn get_generator_snapshot(&self) -> GeneratorWorkspaceSnapshotDto {
        guard_ffi(|| {
            let state = self
                .runtime
                .state()
                .read()
                .unwrap_or_else(|p| p.into_inner());
            let ws = &state.workspace;
            let rule_choices = ws.rule_choices();
            let manual_rules =
                swiftsub_engine::template::parse_custom_rule_lines(&ws.raw_custom_rules)
                    .unwrap_or_default();

            let member_counts = ws.member_count_index();
            let mut groups = Vec::new();
            for item in ws.group_items() {
                let rs_count = rule_choices
                    .iter()
                    .filter(|c| c.active && c.binding.target == item.name)
                    .count() as u32;
                let manual_count = manual_rules
                    .iter()
                    .filter(|r| r.target == item.name)
                    .count() as u32;

                if let Some(fidx) = item.filter {
                    let fg = &ws.custom_groups[fidx];
                    groups.push(PolicyGroupSummaryDto {
                        id: format!("filter:{}", fg.name),
                        name: fg.name.clone(),
                        description: "按条件筛选节点".into(),
                        kind: GroupKindDto::Select,
                        is_builtin: false,
                        is_filter_group: true,
                        is_system_target: false,
                        enabled: !fg.disabled,
                        include_all_nodes: false,
                        member_count: 0,
                        rule_set_count: rs_count,
                        manual_rule_count: manual_count,
                        can_delete: true,
                        can_disable: true,
                    });
                    continue;
                }

                let spec = item.index.map(|i| &ws.policy_groups[i]);
                let module = item.module.and_then(catalog::module);
                let effective = spec
                    .cloned()
                    .or_else(|| module.map(|m| ws.default_builtin_spec(m)));
                let is_builtin = item.module.is_some();
                let is_core = item
                    .module
                    .is_some_and(|id| matches!(id, "select" | "auto" | "final"));
                let kind = effective
                    .as_ref()
                    .map(|s| s.kind)
                    .unwrap_or(GroupKind::Select);
                let include_all = effective.as_ref().is_some_and(|s| s.include_all_nodes);
                let member_count = effective
                    .as_ref()
                    .map(|s| member_counts.count_for_spec(s) as u32)
                    .unwrap_or(0);
                let id = spec
                    .map(|s| {
                        if s.id.is_empty() {
                            s.name.clone()
                        } else {
                            s.id.clone()
                        }
                    })
                    .or_else(|| module.map(|m| format!("builtin:{}", m.name)))
                    .unwrap_or_else(|| item.name.clone());

                groups.push(PolicyGroupSummaryDto {
                    id,
                    name: item.name,
                    description: spec
                        .map(|s| s.description.clone())
                        .filter(|d| !d.is_empty())
                        .or_else(|| module.map(|m| m.description.to_string()))
                        .unwrap_or_default(),
                    kind: convert_group_kind_to_dto(kind),
                    is_builtin,
                    is_filter_group: false,
                    is_system_target: false,
                    enabled: item.enabled,
                    include_all_nodes: include_all,
                    member_count,
                    rule_set_count: rs_count,
                    manual_rule_count: manual_count,
                    can_delete: !is_core,
                    can_disable: item.module != Some("select"),
                });
            }

            // Auxiliary system target cards (DIRECT / REJECT / REJECT-DROP) when they own rules
            for sys in ["DIRECT", "REJECT", "REJECT-DROP"] {
                let rs_count = rule_choices
                    .iter()
                    .filter(|c| c.active && c.binding.target == sys)
                    .count() as u32;
                let manual_count = manual_rules.iter().filter(|r| r.target == sys).count() as u32;
                if rs_count > 0 || manual_count > 0 {
                    groups.push(PolicyGroupSummaryDto {
                        id: format!("system:{sys}"),
                        name: sys.into(),
                        description: "系统内置动作".into(),
                        kind: GroupKindDto::Select,
                        is_builtin: true,
                        is_filter_group: false,
                        is_system_target: true,
                        enabled: true,
                        include_all_nodes: false,
                        member_count: 0,
                        rule_set_count: rs_count,
                        manual_rule_count: manual_count,
                        can_delete: false,
                        can_disable: false,
                    });
                }
            }

            let filter_groups = ws
                .custom_groups
                .iter()
                .map(|fg| FilterGroupSummaryDto {
                    name: fg.name.clone(),
                    regions: fg
                        .filter
                        .regions
                        .iter()
                        .map(|r| r.label().to_string())
                        .collect(),
                    sources: fg.filter.sources.clone(),
                    include_keywords: fg.filter.include_keywords.clone(),
                    exclude_keywords: fg.filter.exclude_keywords.clone(),
                    enabled: !fg.disabled,
                })
                .collect();

            let chains = ws
                .chains
                .iter()
                .map(|c| {
                    let missing = !ws.nodes.iter().any(|n| {
                        n.enabled && (n.source_key == c.entry_node || n.name() == c.entry_node)
                    }) || !ws.nodes.iter().any(|n| {
                        n.enabled && (n.source_key == c.landing_node || n.name() == c.landing_node)
                    });
                    ChainSummaryDto {
                        name: c.name.clone(),
                        entry_node: c.entry_node.clone(),
                        entry_name: c.entry_name.clone(),
                        landing_node: c.landing_node.clone(),
                        landing_name: c.landing_name.clone(),
                        hops: c.hops.clone(),
                        enabled: !c.disabled,
                        has_warning: missing,
                        warning_summary: missing.then(|| "入口或出口节点已停用或缺失".to_string()),
                    }
                })
                .collect();

            let active_modules: HashSet<&str> =
                ws.enabled_modules.iter().map(String::as_str).collect();
            let restorable_builtins = catalog::MODULES
                .iter()
                .filter(|m| !matches!(m.kind, catalog::ModuleKind::Region(_)))
                .filter(|m| {
                    !matches!(m.id, "select" | "auto" | "final")
                        && (!active_modules.contains(m.id)
                            || ws
                                .policy_groups
                                .iter()
                                .any(|g| g.builtin_name() == Some(m.name) && g.removed))
                })
                .map(|m| RestorableBuiltinGroupDto {
                    module_id: m.id.to_string(),
                    name: m.name.to_string(),
                    description: m.description.to_string(),
                    category: workspace_category(m.id).to_string(),
                })
                .collect();

            let (saved_id, status, local_url, lan_url) = match &ws.generated_saved_config {
                Some(cfg) => {
                    let pull =
                        state
                            .pulls
                            .profile_pull_status(state.server.as_ref(), &cfg.id, &cfg.yaml);
                    let local = state
                        .server
                        .as_ref()
                        .map(|s| s.profile_url(&cfg.id, &format!("{}.yaml", cfg.id)));
                    let lan = state.server.as_ref().and_then(|s| {
                        if !s.is_lan_enabled() {
                            return None;
                        }
                        let host = EngineRuntime::active_lan_host_from_state(&state)?;
                        Some(s.profile_url_for_host(&host, &cfg.id, &format!("{}.yaml", cfg.id)))
                    });
                    (Some(cfg.id.clone()), pull, local, lan)
                }
                None => (None, "未保存 · 点击「保存」生成本地订阅".into(), None, None),
            };

            Ok(GeneratorWorkspaceSnapshotDto {
                config_name: ws.generated_config_name.clone(),
                saved_config_id: saved_id,
                save_and_pull_status: status,
                local_subscription_url: local_url,
                lan_subscription_url: lan_url,
                dns_override: ws.options.dns_override,
                preset: convert_preset_to_dto(ws.options.preset),
                selected_template_id: ws.selected_template_id,
                undo_available: ws.undo_available(),
                undo_label: ws.routing_undo.as_ref().map(|u| u.label.clone()),
                rule_repair_needed: ws.rule_repair_needed,
                raw_custom_rules: ws.raw_custom_rules.clone(),
                groups,
                filter_groups,
                chains,
                restorable_builtins,
                warnings: ws.gen_warnings.clone(),
            })
        })
        .unwrap_or(GeneratorWorkspaceSnapshotDto {
            config_name: String::new(),
            saved_config_id: None,
            save_and_pull_status: String::new(),
            local_subscription_url: None,
            lan_subscription_url: None,
            dns_override: false,
            preset: PresetDto::Standard,
            selected_template_id: None,
            undo_available: false,
            undo_label: None,
            rule_repair_needed: false,
            raw_custom_rules: String::new(),
            groups: Vec::new(),
            filter_groups: Vec::new(),
            chains: Vec::new(),
            restorable_builtins: Vec::new(),
            warnings: Vec::new(),
        })
    }

    pub fn get_policy_group_detail(
        &self,
        group_id: String,
        member_search: Option<String>,
    ) -> Result<PolicyGroupDetailDto, SwiftSubError> {
        guard_ffi(|| {
            let query = member_search.unwrap_or_default().trim().to_lowercase();
            let snap = self.get_generator_snapshot();
            let summary = snap
                .groups
                .into_iter()
                .find(|g| g.id == group_id || g.name == group_id)
                .ok_or_else(|| SwiftSubError::NotFound {
                    message: format!("找不到策略组：{group_id}"),
                })?;

            let state = self
                .runtime
                .state()
                .read()
                .unwrap_or_else(|p| p.into_inner());
            let ws = &state.workspace;
            let spec_idx = ws
                .policy_groups
                .iter()
                .position(|g| g.id == summary.id || g.name == summary.name);
            let spec = spec_idx.map(|i| &ws.policy_groups[i]);
            let effective_spec = if summary.is_system_target || summary.is_filter_group {
                None
            } else {
                spec.cloned()
                    .or_else(|| ws.effective_policy_group_spec(&summary.id))
                    .or_else(|| ws.effective_policy_group_spec(&summary.name))
            };

            let selected_members = effective_spec
                .as_ref()
                .map(|s| ws.selected_members_for_spec(s))
                .unwrap_or_default();
            let selected_set: HashSet<&str> = selected_members.iter().map(String::as_str).collect();

            let mut candidates = Vec::new();
            let mut seen_candidates = HashSet::new();
            for item in ws.node_items() {
                match item.kind {
                    WorkspaceNodeKind::Node(idx) => {
                        let n = &ws.nodes[idx];
                        let name = n.name().to_string();
                        if !seen_candidates.insert(name.clone()) {
                            continue;
                        }
                        if !query.is_empty() && !name.to_lowercase().contains(&query) {
                            continue;
                        }
                        candidates.push(GroupMemberCandidateDto {
                            included: n.enabled && selected_set.contains(name.as_str()),
                            name,
                            kind_label: "节点".into(),
                            enabled: n.enabled,
                        });
                    }
                    WorkspaceNodeKind::Chain(idx) => {
                        let c = &ws.chains[idx];
                        if !seen_candidates.insert(c.name.clone()) {
                            continue;
                        }
                        if !query.is_empty() && !c.name.to_lowercase().contains(&query) {
                            continue;
                        }
                        candidates.push(GroupMemberCandidateDto {
                            included: !c.disabled && selected_set.contains(c.name.as_str()),
                            name: c.name.clone(),
                            kind_label: "链式".into(),
                            enabled: !c.disabled,
                        });
                    }
                }
            }
            for sys in ["DIRECT", "REJECT", "REJECT-DROP"] {
                if !seen_candidates.insert(sys.to_string()) {
                    continue;
                }
                if !query.is_empty() && !sys.to_lowercase().contains(&query) {
                    continue;
                }
                candidates.push(GroupMemberCandidateDto {
                    included: selected_set.contains(sys),
                    name: sys.into(),
                    kind_label: "系统".into(),
                    enabled: true,
                });
            }
            for fg in &ws.custom_groups {
                if fg.name == summary.name || !seen_candidates.insert(fg.name.clone()) {
                    continue;
                }
                if !query.is_empty() && !fg.name.to_lowercase().contains(&query) {
                    continue;
                }
                candidates.push(GroupMemberCandidateDto {
                    included: !fg.disabled && selected_set.contains(fg.name.as_str()),
                    name: fg.name.clone(),
                    kind_label: "筛选组".into(),
                    enabled: !fg.disabled,
                });
            }
            for g in ws.group_items() {
                if g.filter.is_some()
                    || g.name == summary.name
                    || !seen_candidates.insert(g.name.clone())
                {
                    continue;
                }
                if !query.is_empty() && !g.name.to_lowercase().contains(&query) {
                    continue;
                }
                candidates.push(GroupMemberCandidateDto {
                    included: g.enabled && selected_set.contains(g.name.as_str()),
                    name: g.name,
                    kind_label: "策略组".into(),
                    enabled: g.enabled,
                });
            }

            let rule_sets = ws
                .rule_choices()
                .into_iter()
                .filter(|c| {
                    c.binding.target == summary.name
                        && (c.active || ws.rule_visibility.disabled_sets.contains(&c.binding.id))
                })
                .map(|c| RuleSetItemDto {
                    has_local_override: ws.options.rule_set_overrides.contains_key(&c.binding.id),
                    id: c.binding.id,
                    name: c.binding.name,
                    url: c.binding.url,
                    behavior: c.binding.behavior,
                    format: c.binding.format,
                    target: c.binding.target,
                    no_resolve: c.binding.no_resolve,
                    source: c.source,
                    enabled: c.active,
                })
                .collect();

            let mut manual_rules = Vec::new();
            for (idx, line) in ws
                .raw_custom_rules
                .lines()
                .map(str::trim)
                .filter(|l| !l.is_empty())
                .enumerate()
            {
                if let Ok(rule) = Rule::parse(line)
                    && rule.target == summary.name
                {
                    manual_rules.push(ManualRuleItemDto {
                        index: idx as u32,
                        line: line.to_string(),
                        target: rule.target,
                        enabled: true,
                    });
                }
            }
            for (idx, line) in ws.rule_visibility.disabled_manual.iter().enumerate() {
                if let Ok(rule) = Rule::parse(line)
                    && rule.target == summary.name
                {
                    manual_rules.push(ManualRuleItemDto {
                        index: idx as u32,
                        line: line.clone(),
                        target: rule.target,
                        enabled: false,
                    });
                }
            }

            Ok(PolicyGroupDetailDto {
                summary,
                test_url: spec.and_then(|s| s.test_url.clone()),
                test_interval: spec.and_then(|s| s.test_interval),
                test_tolerance: spec.and_then(|s| s.tolerance),
                strategy: spec.and_then(|s| s.strategy.clone()),
                selected_members,
                candidates,
                rule_sets,
                manual_rules,
            })
        })
    }

    pub fn create_policy_group(
        &self,
        name: String,
        kind: GroupKindDto,
    ) -> Result<String, SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .create_policy_group(&name, convert_group_kind_from_dto(kind))
                .map_err(map_engine_err)
        })
    }

    pub fn restore_builtin_group(&self, module_id: String) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    ws.restore_builtin_group(store, &module_id)
                })
                .map_err(map_engine_err)
        })
    }

    pub fn update_policy_group_settings(
        &self,
        input: UpdatePolicyGroupInputDto,
    ) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .update_policy_group_settings(UpdatePolicyGroupInput {
                    group_id: input.group_id,
                    name: input.name,
                    description: input.description,
                    kind: convert_group_kind_from_dto(input.kind),
                    test_url: input.test_url,
                    test_interval: input.test_interval,
                    test_tolerance: input.test_tolerance,
                    strategy: input.strategy,
                })
                .map_err(map_engine_err)
        })
    }

    pub fn reset_builtin_group_defaults(&self, group_id: String) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    ws.reset_builtin_group_defaults(store, &group_id)
                })
                .map_err(map_engine_err)
        })
    }

    pub fn toggle_policy_group(
        &self,
        group_id: String,
        enabled: bool,
    ) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    ws.toggle_policy_group(store, &group_id, enabled)
                })
                .map_err(map_engine_err)
        })
    }

    pub fn delete_policy_group(&self, group_id: String) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    ws.delete_policy_group(store, &group_id)
                })
                .map_err(map_engine_err)
        })
    }

    pub fn reorder_policy_group(
        &self,
        from_id: String,
        to_id: String,
    ) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    let from_name = resolve_group_target_name(ws, &from_id);
                    let to_name = resolve_group_target_name(ws, &to_id);
                    ws.reorder_policy_group(store, &from_name, &to_name)
                })
                .map_err(map_engine_err)
        })
    }

    pub fn set_group_include_all_nodes(
        &self,
        group_id: String,
        include_all: bool,
    ) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    ws.set_group_include_all_nodes(store, &group_id, include_all)
                })
                .map_err(map_engine_err)
        })
    }

    pub fn set_group_member(
        &self,
        group_id: String,
        member: String,
        included: bool,
    ) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    ws.set_group_member(store, &group_id, &member, included)
                })
                .map_err(map_engine_err)
        })
    }

    pub fn batch_set_group_members(
        &self,
        group_id: String,
        members: Vec<String>,
        included: bool,
    ) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    ws.batch_set_group_members(store, &group_id, &members, included)
                })
                .map_err(map_engine_err)
        })
    }

    pub fn reorder_group_member(
        &self,
        group_id: String,
        from_member: String,
        to_member: String,
    ) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    ws.reorder_group_member(store, &group_id, &from_member, &to_member)
                })
                .map_err(map_engine_err)
        })
    }

    pub fn upsert_filter_group(
        &self,
        input: UpsertFilterGroupInputDto,
    ) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            let regions: Vec<Region> = input
                .regions
                .iter()
                .filter_map(|label| Region::ALL.iter().copied().find(|r| r.label() == label))
                .collect();
            self.runtime
                .upsert_filter_group(UpsertFilterGroupInput {
                    original_name: input.original_name,
                    name: input.name,
                    filter: NodeFilter {
                        regions,
                        sources: input.sources,
                        include_keywords: input.include_keywords,
                        exclude_keywords: input.exclude_keywords,
                    },
                })
                .map_err(map_engine_err)
        })
    }

    pub fn delete_filter_group(&self, name: String) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    ws.delete_filter_group(store, &name)
                })
                .map_err(map_engine_err)
        })
    }

    pub fn upsert_chain(&self, input: UpsertChainInputDto) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .upsert_chain(UpsertChainInput {
                    original_name: input.original_name,
                    name: input.name,
                    hops: input.hops,
                    entry_node: input.entry_node,
                    entry_name: input.entry_name,
                    landing_node: input.landing_node,
                    landing_name: input.landing_name,
                })
                .map_err(map_engine_err)
        })
    }

    pub fn toggle_chain(&self, name: String, enabled: bool) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    ws.toggle_chain(store, &name, enabled)
                })
                .map_err(map_engine_err)
        })
    }

    pub fn delete_chain(&self, name: String) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    ws.delete_chain(store, &name)
                })
                .map_err(map_engine_err)
        })
    }

    pub fn set_workspace_dns_override(&self, enabled: bool) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    ws.set_dns_override(store, enabled)
                })
                .map_err(map_engine_err)
        })
    }

    pub fn search_rule_catalog(
        &self,
        target_group: String,
        source_filter: Option<String>,
        query: Option<String>,
    ) -> Vec<RuleCatalogCandidateDto> {
        guard_ffi(|| {
            let q = query.unwrap_or_default().trim().to_lowercase();
            let sf = source_filter.unwrap_or_default().trim().to_string();
            let state = self
                .runtime
                .state()
                .read()
                .unwrap_or_else(|p| p.into_inner());
            let resolved_target = resolve_group_target_name(&state.workspace, &target_group);
            let choices = state.workspace.rule_choices();
            Ok(choices
                .into_iter()
                .filter(|c| sf.is_empty() || c.source == sf)
                .filter(|c| {
                    q.is_empty()
                        || c.binding.id.to_lowercase().contains(&q)
                        || c.binding.name.to_lowercase().contains(&q)
                        || c.source.to_lowercase().contains(&q)
                })
                .map(|c| {
                    let added_in_target = c.active && c.binding.target == resolved_target;
                    let current_target = c.active.then(|| c.binding.target.clone());
                    RuleCatalogCandidateDto {
                        id: c.binding.id,
                        name: c.binding.name,
                        url: c.binding.url,
                        behavior: c.binding.behavior,
                        format: c.binding.format,
                        no_resolve: c.binding.no_resolve,
                        source: c.source,
                        added_in_target,
                        current_target,
                    }
                })
                .collect())
        })
        .unwrap_or_default()
    }

    pub fn add_catalog_rules_to_group(
        &self,
        target_group: String,
        rule_ids: Vec<String>,
        move_existing: bool,
    ) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            let (resolved_target, filtered_ids) = {
                let state = self
                    .runtime
                    .state()
                    .read()
                    .unwrap_or_else(|p| p.into_inner());
                let resolved = resolve_group_target_name(&state.workspace, &target_group);
                let ids = if move_existing {
                    rule_ids
                } else {
                    let choices = state.workspace.rule_choices();
                    rule_ids
                        .into_iter()
                        .filter(|id| {
                            !choices.iter().any(|c| {
                                c.active && c.binding.id == *id && c.binding.target != resolved
                            })
                        })
                        .collect()
                };
                (resolved, ids)
            };
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    ws.add_catalog_rules_to_group(store, &resolved_target, &filtered_ids)
                })
                .map_err(map_engine_err)
        })
    }

    pub fn add_custom_rule_url(
        &self,
        target_group: String,
        url: String,
    ) -> Result<RuleSetItemDto, SwiftSubError> {
        guard_ffi(|| {
            let b = self
                .runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    let resolved = resolve_group_target_name(ws, &target_group);
                    ws.add_custom_rule_url(store, &resolved, &url)
                })
                .map_err(map_engine_err)?;
            Ok(RuleSetItemDto {
                id: b.id,
                name: b.name,
                url: b.url,
                behavior: b.behavior,
                format: b.format,
                target: b.target,
                no_resolve: b.no_resolve,
                source: "自定义链接".into(),
                enabled: true,
                has_local_override: false,
            })
        })
    }

    pub fn update_rule_set_metadata(
        &self,
        input: UpdateRuleSetMetaInputDto,
    ) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    ws.update_rule_set_metadata(
                        store,
                        RuleSetBinding {
                            id: input.id,
                            name: input.name,
                            url: input.url,
                            behavior: input.behavior,
                            format: input.format,
                            target: input.target,
                            no_resolve: input.no_resolve,
                        },
                    )
                })
                .map_err(map_engine_err)
        })
    }

    pub fn toggle_rule_set(&self, rule_id: String, enabled: bool) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    ws.toggle_rule_set(store, &rule_id, enabled)
                })
                .map_err(map_engine_err)
        })
    }

    pub fn remove_rule_set(&self, rule_id: String) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    ws.remove_rule_set(store, &rule_id)
                })
                .map_err(map_engine_err)
        })
    }

    pub fn upsert_manual_rule(
        &self,
        edit_index: Option<u32>,
        target_hint: Option<String>,
        line: String,
    ) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    let resolved_hint = target_hint
                        .as_deref()
                        .map(|hint| resolve_group_target_name(ws, hint));
                    ws.upsert_manual_rule(
                        store,
                        edit_index.map(|i| i as usize),
                        resolved_hint.as_deref(),
                        &line,
                    )
                })
                .map_err(map_engine_err)
        })
    }

    pub fn toggle_manual_rule(&self, index: u32, enabled: bool) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    ws.toggle_manual_rule(store, index as usize, enabled)
                })
                .map_err(map_engine_err)
        })
    }

    pub fn delete_manual_rule(&self, index: u32) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    ws.delete_manual_rule(store, index as usize)
                })
                .map_err(map_engine_err)
        })
    }

    pub fn apply_rule_repair(&self, custom_rules_text: String) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    ws.apply_rule_repair(store, custom_rules_text)
                })
                .map_err(map_engine_err)
        })
    }

    pub fn revert_rule_repair(&self) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    ws.revert_rule_repair(store)
                })
                .map_err(map_engine_err)
        })
    }

    pub fn request_rule_content(
        &self,
        rule_id: String,
        force_refresh: bool,
    ) -> Result<u64, SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .request_rule_content(rule_id, force_refresh)
                .map_err(map_engine_err)
        })
    }

    pub fn save_rule_content_override(
        &self,
        rule_id: String,
        content: String,
        draft_only: bool,
    ) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    ws.save_rule_content_override(store, &rule_id, &content, draft_only)
                })
                .map_err(map_engine_err)
        })
    }

    pub fn revert_rule_content_override(&self, rule_id: String) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| {
                    ws.revert_rule_content_override(store, &rule_id)
                })
                .map_err(map_engine_err)
        })
    }

    pub fn workspace_undo(&self) -> Result<bool, SwiftSubError> {
        guard_ffi(|| {
            let undone = self
                .runtime
                .mutate_workspace(EngDomain::GeneratorWorkspace, |ws, store| ws.undo(store))
                .map_err(map_engine_err)?;
            Ok(undone.is_some())
        })
    }

    pub fn get_generation_preview(&self) -> Result<GenerationPreviewDto, SwiftSubError> {
        guard_ffi(|| {
            let state = self
                .runtime
                .state()
                .read()
                .unwrap_or_else(|p| p.into_inner());
            let profile = state
                .workspace
                .projected_profile(self.runtime.store(), self.runtime.generation_cache())
                .map_err(map_engine_err)?;
            let trace_json = serde_json::to_string_pretty(&profile.trace).unwrap_or_default();
            Ok(GenerationPreviewDto {
                yaml: profile.yaml,
                proxy_count: profile.stats.proxies as u32,
                group_count: profile.stats.groups as u32,
                rule_count: profile.stats.rules as u32,
                warnings: profile.warnings,
                trace_json,
            })
        })
    }

    pub fn save_generated_config(
        &self,
        save_as_new: bool,
        name: Option<String>,
    ) -> Result<SavedConfigCardDto, SwiftSubError> {
        guard_ffi(|| {
            let saved = self
                .runtime
                .save_generated_config(save_as_new, name)
                .map_err(map_engine_err)?;
            let cards = self.runtime.list_saved_config_cards();
            let card = cards
                .iter()
                .find(|c| c.config.id == saved.id)
                .ok_or_else(|| SwiftSubError::NotFound {
                    message: "保存的配置未找到".into(),
                })?;
            Ok(convert_saved_card(card))
        })
    }

    pub fn export_singbox_json(
        &self,
        dest_path: String,
        config_id: Option<String>,
    ) -> Result<String, SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .export_singbox_json(std::path::Path::new(&dest_path), config_id.as_deref())
                .map_err(map_engine_err)
        })
    }

    // -------------------------------------------------------------------------
    // Domain 4: Independent Template Editor
    // -------------------------------------------------------------------------

    pub fn list_templates(&self) -> TemplatesListDto {
        guard_ffi(|| {
            let (custom_list, active_preset, selected_id) = self.runtime.list_templates();
            let builtins = [Preset::Minimal, Preset::Standard, Preset::Full]
                .into_iter()
                .map(|p| BuiltinPresetCardDto {
                    preset: convert_preset_to_dto(p),
                    name: p.label().to_string(),
                    is_selected: selected_id.is_none() && active_preset == p,
                })
                .collect();
            let custom = custom_list
                .into_iter()
                .map(|t| {
                    let (g, rs, m) = template_summary_counts(&t.config_json);
                    CustomTemplateCardDto {
                        id: t.id,
                        name: t.name,
                        group_count: g as u32,
                        rule_set_count: rs as u32,
                        manual_rule_count: m as u32,
                        is_selected: selected_id == Some(t.id),
                        updated_at: t.created_at,
                    }
                })
                .collect();
            Ok(TemplatesListDto { builtins, custom })
        })
        .unwrap_or(TemplatesListDto {
            builtins: Vec::new(),
            custom: Vec::new(),
        })
    }

    pub fn apply_template(&self, target: TemplateTargetDto) -> Result<(), SwiftSubError> {
        guard_ffi(|| match target {
            TemplateTargetDto::BuiltinPreset { preset } => self
                .runtime
                .apply_preset(convert_preset_from_dto(preset))
                .map_err(map_engine_err),
            TemplateTargetDto::CustomTemplate { template_id } => self
                .runtime
                .apply_custom_template(template_id)
                .map_err(map_engine_err),
        })
    }

    pub fn open_template_editor(
        &self,
        mode: OpenTemplateModeDto,
    ) -> Result<TemplateEditorSnapshotDto, SwiftSubError> {
        guard_ffi(|| {
            let engine_mode = match mode {
                OpenTemplateModeDto::Blank { name } => OpenTemplateMode::Blank { name },
                OpenTemplateModeDto::CopyPreset { preset, name } => OpenTemplateMode::CopyPreset {
                    preset: convert_preset_from_dto(preset),
                    name,
                },
                OpenTemplateModeDto::FromCurrent { name } => {
                    let state = self
                        .runtime
                        .state()
                        .read()
                        .unwrap_or_else(|p| p.into_inner());
                    OpenTemplateMode::FromCurrent {
                        name,
                        snapshot: state.workspace.active_template_snapshot(),
                    }
                }
                OpenTemplateModeDto::EditCustom { template_id } => {
                    let state = self
                        .runtime
                        .state()
                        .read()
                        .unwrap_or_else(|p| p.into_inner());
                    let tpl = state
                        .custom_templates
                        .iter()
                        .find(|t| t.id == template_id)
                        .ok_or_else(|| SwiftSubError::NotFound {
                            message: "找不到指定模板".into(),
                        })?;
                    let snap: TemplateSnapshot = serde_json::from_str(&tpl.config_json)
                        .map_err(|e| map_engine_err(format!("模板解析失败：{e}")))?;
                    OpenTemplateMode::EditCustom {
                        id: template_id,
                        name: tpl.name.clone(),
                        snapshot: snap,
                    }
                }
            };
            self.runtime
                .open_template_editor(engine_mode)
                .map_err(map_engine_err)?;
            self.snapshot_template_editor()
        })
    }

    pub fn template_editor_mutate(
        &self,
        action: TemplateEditorActionDto,
    ) -> Result<TemplateEditorSnapshotDto, SwiftSubError> {
        guard_ffi(|| {
            {
                let mut state = self
                    .runtime
                    .state()
                    .write()
                    .unwrap_or_else(|p| p.into_inner());
                let editor =
                    state
                        .template_editor
                        .as_mut()
                        .ok_or_else(|| SwiftSubError::NotFound {
                            message: "没有打开的模板编辑器".into(),
                        })?;
                match action {
                    TemplateEditorActionDto::SetName { name } => editor.set_name(name),
                    TemplateEditorActionDto::CreateGroup { name, kind } => {
                        editor
                            .create_group(&name, convert_group_kind_from_dto(kind))
                            .map_err(map_engine_err)?;
                    }
                    TemplateEditorActionDto::RenameGroup {
                        custom_index,
                        new_name,
                    } => {
                        editor
                            .rename_group(custom_index as usize, &new_name)
                            .map_err(map_engine_err)?;
                    }
                    TemplateEditorActionDto::DeleteGroup { custom_index } => {
                        editor
                            .delete_group(custom_index as usize)
                            .map_err(map_engine_err)?;
                    }
                    TemplateEditorActionDto::ToggleBuiltinModule { module_id, enabled } => {
                        editor
                            .toggle_builtin_module(&module_id, enabled)
                            .map_err(map_engine_err)?;
                    }
                    TemplateEditorActionDto::AddCatalogRule {
                        target_group,
                        rule_id,
                    } => {
                        editor
                            .add_catalog_rule_to_group(&target_group, &rule_id)
                            .map_err(map_engine_err)?;
                    }
                    TemplateEditorActionDto::AddCustomRuleUrl { target_group, url } => {
                        editor
                            .add_custom_rule_url(&target_group, &url)
                            .map_err(map_engine_err)?;
                    }
                    TemplateEditorActionDto::UpdateRuleSetMeta { input } => {
                        editor
                            .update_rule_set_metadata(RuleSetBinding {
                                id: input.id,
                                name: input.name,
                                url: input.url,
                                behavior: input.behavior,
                                format: input.format,
                                target: input.target,
                                no_resolve: input.no_resolve,
                            })
                            .map_err(map_engine_err)?;
                    }
                    TemplateEditorActionDto::ToggleRuleSet { rule_id, enabled } => {
                        editor.toggle_rule_set(&rule_id, enabled);
                    }
                    TemplateEditorActionDto::RemoveRuleSet { rule_id } => {
                        editor.remove_rule_set(&rule_id);
                    }
                    TemplateEditorActionDto::UpsertManualRule {
                        edit_index,
                        target_group,
                        line,
                    } => {
                        editor
                            .upsert_manual_rule(
                                edit_index.map(|i| i as usize),
                                &target_group,
                                &line,
                            )
                            .map_err(map_engine_err)?;
                    }
                    TemplateEditorActionDto::DeleteManualRule { index } => {
                        editor
                            .delete_manual_rule(index as usize)
                            .map_err(map_engine_err)?;
                    }
                }
            }
            self.snapshot_template_editor()
        })
    }

    pub fn save_template_editor(&self) -> Result<i64, SwiftSubError> {
        guard_ffi(|| self.runtime.save_template_editor().map_err(map_engine_err))
    }

    pub fn close_template_editor(&self) {
        let _ = guard_ffi(|| {
            self.runtime.close_template_editor();
            Ok(())
        });
    }

    pub fn delete_custom_template(&self, template_id: i64) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .delete_custom_template(template_id)
                .map_err(map_engine_err)
        })
    }

    // -------------------------------------------------------------------------
    // Domain 5: Saved Configs Library & Visual Editor
    // -------------------------------------------------------------------------

    pub fn list_saved_configs(&self) -> Vec<SavedConfigCardDto> {
        guard_ffi(|| {
            Ok(self
                .runtime
                .list_saved_config_cards()
                .iter()
                .map(convert_saved_card)
                .collect())
        })
        .unwrap_or_default()
    }

    pub fn import_yaml_config_file(
        &self,
        file_path: String,
        name: Option<String>,
    ) -> Result<SavedConfigCardDto, SwiftSubError> {
        guard_ffi(|| {
            let saved = self
                .runtime
                .import_yaml_config_file(std::path::Path::new(&file_path), name)
                .map_err(map_engine_err)?;
            let cards = self.runtime.list_saved_config_cards();
            let card = cards
                .iter()
                .find(|c| c.config.id == saved.id)
                .ok_or_else(|| SwiftSubError::NotFound {
                    message: "导入的配置未找到".into(),
                })?;
            Ok(convert_saved_card(card))
        })
    }

    pub fn delete_saved_config(&self, config_id: String) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .delete_saved_config(&config_id)
                .map_err(map_engine_err)
        })
    }

    pub fn rotate_saved_config_token(
        &self,
        config_id: String,
    ) -> Result<SavedConfigCardDto, SwiftSubError> {
        guard_ffi(|| {
            let rotated = self
                .runtime
                .rotate_saved_config_token(&config_id)
                .map_err(map_engine_err)?;
            let cards = self.runtime.list_saved_config_cards();
            let card = cards
                .iter()
                .find(|c| c.config.id == rotated.id)
                .ok_or_else(|| SwiftSubError::NotFound {
                    message: "轮换后的配置未找到".into(),
                })?;
            Ok(convert_saved_card(card))
        })
    }

    pub fn list_config_revisions(
        &self,
        config_id: String,
    ) -> Result<Vec<ConfigRevisionDto>, SwiftSubError> {
        guard_ffi(|| {
            let revs = self
                .runtime
                .list_config_revisions(&config_id)
                .map_err(map_engine_err)?;
            Ok(revs
                .into_iter()
                .map(|r| ConfigRevisionDto {
                    id: r.revision.id,
                    config_id: r.revision.config_id,
                    name: r.revision.name,
                    reason: r.revision.reason,
                    created_at: r.revision.created_at,
                    proxy_count: r.proxies as u32,
                    group_count: r.groups as u32,
                    rule_count: r.rules as u32,
                })
                .collect())
        })
    }

    pub fn rollback_config_revision(
        &self,
        config_id: String,
        revision_id: i64,
    ) -> Result<SavedConfigCardDto, SwiftSubError> {
        guard_ffi(|| {
            let updated = self
                .runtime
                .rollback_config_revision(&config_id, revision_id)
                .map_err(map_engine_err)?;
            let cards = self.runtime.list_saved_config_cards();
            let card = cards
                .iter()
                .find(|c| c.config.id == updated.id)
                .ok_or_else(|| SwiftSubError::NotFound {
                    message: "回滚后的配置未找到".into(),
                })?;
            Ok(convert_saved_card(card))
        })
    }

    pub fn open_saved_config_for_edit(
        &self,
        config_id: String,
    ) -> Result<OpenSavedConfigResultDto, SwiftSubError> {
        guard_ffi(|| {
            let is_generated = {
                let state = self
                    .runtime
                    .state()
                    .read()
                    .unwrap_or_else(|p| p.into_inner());
                let cfg = state
                    .saved_configs
                    .iter()
                    .find(|c| c.id == config_id)
                    .ok_or_else(|| SwiftSubError::NotFound {
                        message: "找不到指定配置".into(),
                    })?;
                swiftsub_engine::settings::ConfigSummary::from_config(cfg).generated
            };
            if is_generated {
                return Ok(OpenSavedConfigResultDto {
                    route: OpenSavedConfigRouteDto::GeneratorWorkspace,
                    config_id,
                    external_change: false,
                    corrupt_draft: false,
                    warning: None,
                });
            }
            self.runtime
                .open_saved_editor(&config_id)
                .map_err(map_engine_err)?;
            let state = self
                .runtime
                .state()
                .read()
                .unwrap_or_else(|p| p.into_inner());
            let editor = state
                .saved_editor
                .as_ref()
                .ok_or_else(|| SwiftSubError::Internal {
                    message: "配置编辑器未能打开".into(),
                })?;
            Ok(OpenSavedConfigResultDto {
                route: OpenSavedConfigRouteDto::SavedVisualEditor,
                config_id,
                external_change: editor.external_change,
                corrupt_draft: editor.corrupt_draft,
                warning: editor.error.clone(),
            })
        })
    }

    pub fn get_saved_editor_snapshot(&self) -> Result<SavedEditorSnapshotDto, SwiftSubError> {
        guard_ffi(|| {
            let state = self
                .runtime
                .state()
                .read()
                .unwrap_or_else(|p| p.into_inner());
            let editor = state
                .saved_editor
                .as_ref()
                .ok_or_else(|| SwiftSubError::NotFound {
                    message: "没有打开的保存配置编辑器".into(),
                })?;
            Ok(convert_saved_editor_snapshot(editor))
        })
    }

    pub fn saved_editor_mutate(
        &self,
        action: SavedEditorActionDto,
    ) -> Result<SavedEditorSnapshotDto, SwiftSubError> {
        guard_ffi(|| {
            let snap = {
                let mut state = self
                    .runtime
                    .state()
                    .write()
                    .unwrap_or_else(|p| p.into_inner());
                let editor =
                    state
                        .saved_editor
                        .as_mut()
                        .ok_or_else(|| SwiftSubError::NotFound {
                            message: "没有打开的保存配置编辑器".into(),
                        })?;
                match action {
                    SavedEditorActionDto::SetName { name } => {
                        editor.name = name;
                        editor.dirty = true;
                    }
                    SavedEditorActionDto::ToggleNode { name, enabled } => {
                        editor
                            .mutate(|doc| doc.toggle_node(&name, enabled))
                            .map_err(map_engine_err)?;
                    }
                    SavedEditorActionDto::DeleteNode { name } => {
                        editor
                            .mutate(|doc| doc.remove_node(&name))
                            .map_err(map_engine_err)?;
                    }
                    SavedEditorActionDto::EditNode {
                        original_name,
                        new_name,
                        server,
                        port,
                    } => {
                        let port_str = port.map(|p| p.to_string()).unwrap_or_default();
                        editor
                            .mutate(|doc| {
                                doc.update_node(&original_name, &new_name, &server, &port_str)
                            })
                            .map_err(map_engine_err)?;
                    }
                    SavedEditorActionDto::ReorderNode { from_name, to_name } => {
                        editor
                            .mutate(|doc| {
                                let names = doc.names("proxies");
                                let from = names
                                    .iter()
                                    .position(|n| n == &from_name)
                                    .ok_or("找不到源节点")?;
                                let to = names
                                    .iter()
                                    .position(|n| n == &to_name)
                                    .ok_or("找不到目标节点")?;
                                doc.move_item("proxies", from, to)
                            })
                            .map_err(map_engine_err)?;
                    }
                    SavedEditorActionDto::AddGroup { name } => {
                        editor
                            .mutate(|doc| doc.add_group(&name, None).map(|_| ()))
                            .map_err(map_engine_err)?;
                    }
                    SavedEditorActionDto::ToggleGroup { name, enabled } => {
                        editor
                            .mutate(|doc| doc.toggle_group(&name, enabled))
                            .map_err(map_engine_err)?;
                    }
                    SavedEditorActionDto::DeleteGroup { name } => {
                        editor
                            .mutate(|doc| doc.remove_group(&name))
                            .map_err(map_engine_err)?;
                    }
                    SavedEditorActionDto::EditGroup {
                        original_name,
                        new_name,
                        kind,
                        test_url,
                        test_interval,
                    } => {
                        editor
                            .mutate(|doc| {
                                doc.update_group(
                                    &original_name,
                                    &new_name,
                                    &kind,
                                    &test_url,
                                    &test_interval,
                                )
                            })
                            .map_err(map_engine_err)?;
                    }
                    SavedEditorActionDto::SetGroupMember {
                        group_name,
                        member,
                        included,
                    } => {
                        editor
                            .mutate(|doc| doc.member(&group_name, &member, included))
                            .map_err(map_engine_err)?;
                    }
                    SavedEditorActionDto::ReorderGroup { from_name, to_name } => {
                        editor
                            .mutate(|doc| {
                                let names = doc.names("proxy-groups");
                                let from = names
                                    .iter()
                                    .position(|n| n == &from_name)
                                    .ok_or("找不到源策略组")?;
                                let to = names
                                    .iter()
                                    .position(|n| n == &to_name)
                                    .ok_or("找不到目标策略组")?;
                                doc.move_item("proxy-groups", from, to)
                            })
                            .map_err(map_engine_err)?;
                    }
                    SavedEditorActionDto::ReorderGroupMember {
                        group_name,
                        from_member,
                        to_member,
                    } => {
                        editor
                            .mutate(|doc| {
                                let members = doc.members(&group_name);
                                let from = members
                                    .iter()
                                    .position(|m| m == &from_member)
                                    .ok_or("找不到源成员")?;
                                let to = members
                                    .iter()
                                    .position(|m| m == &to_member)
                                    .ok_or("找不到目标成员")?;
                                doc.move_member(&group_name, from, to)
                            })
                            .map_err(map_engine_err)?;
                    }
                    SavedEditorActionDto::AddRule { line } => {
                        editor
                            .mutate(|doc| doc.add_rule(&line))
                            .map_err(map_engine_err)?;
                    }
                    SavedEditorActionDto::SetRuleTarget { index, target } => {
                        editor
                            .mutate(|doc| doc.set_rule_target(index as usize, &target))
                            .map_err(map_engine_err)?;
                    }
                    SavedEditorActionDto::ToggleRule { index, enabled } => {
                        editor
                            .mutate(|doc| doc.set_rule_enabled(index as usize, enabled))
                            .map_err(map_engine_err)?;
                    }
                    SavedEditorActionDto::DeleteRule { index } => {
                        editor
                            .mutate(|doc| {
                                let mut rules = doc.items("rules");
                                let idx = index as usize;
                                if idx >= rules.len() {
                                    return Err("找不到指定规则".into());
                                }
                                rules.remove(idx);
                                doc.set_items("rules", rules);
                                Ok(())
                            })
                            .map_err(map_engine_err)?;
                    }
                    SavedEditorActionDto::AddRuleSetUrl { target_group, url } => {
                        let mut binding =
                            rule_set_binding_from_url(&url).map_err(map_engine_err)?;
                        binding.target = target_group.clone();
                        editor
                            .mutate(|doc| {
                                doc.set_scoped_binding(&binding, true, Some(&target_group))
                            })
                            .map_err(map_engine_err)?;
                    }
                    SavedEditorActionDto::SetBasicSettings {
                        mixed_port,
                        mode,
                        log_level,
                        allow_lan,
                        dns_enabled,
                    } => {
                        editor
                            .mutate(|doc| {
                                doc.set_basic(
                                    &mixed_port,
                                    &mode,
                                    &log_level,
                                    allow_lan,
                                    dns_enabled,
                                )
                            })
                            .map_err(map_engine_err)?;
                    }
                }
                convert_saved_editor_snapshot(editor)
            };
            Ok(snap)
        })
    }

    pub fn saved_editor_undo(&self, redo: bool) -> Result<SavedEditorSnapshotDto, SwiftSubError> {
        guard_ffi(|| {
            let mut state = self
                .runtime
                .state()
                .write()
                .unwrap_or_else(|p| p.into_inner());
            let editor = state
                .saved_editor
                .as_mut()
                .ok_or_else(|| SwiftSubError::NotFound {
                    message: "没有打开的保存配置编辑器".into(),
                })?;
            if redo {
                editor.redo().map_err(map_engine_err)?;
            } else {
                editor.undo().map_err(map_engine_err)?;
            }
            Ok(convert_saved_editor_snapshot(editor))
        })
    }

    pub fn saved_editor_get_raw_yaml(&self) -> Result<String, SwiftSubError> {
        guard_ffi(|| {
            let state = self
                .runtime
                .state()
                .read()
                .unwrap_or_else(|p| p.into_inner());
            let editor = state
                .saved_editor
                .as_ref()
                .ok_or_else(|| SwiftSubError::NotFound {
                    message: "没有打开的保存配置编辑器".into(),
                })?;
            Ok(editor.raw_yaml.clone())
        })
    }

    pub fn saved_editor_apply_raw_yaml(
        &self,
        yaml: String,
    ) -> Result<SavedEditorSnapshotDto, SwiftSubError> {
        guard_ffi(|| {
            let mut state = self
                .runtime
                .state()
                .write()
                .unwrap_or_else(|p| p.into_inner());
            let editor = state
                .saved_editor
                .as_mut()
                .ok_or_else(|| SwiftSubError::NotFound {
                    message: "没有打开的保存配置编辑器".into(),
                })?;
            editor.apply_raw_yaml(yaml).map_err(map_engine_err)?;
            Ok(convert_saved_editor_snapshot(editor))
        })
    }

    pub fn saved_editor_save(
        &self,
        save_as_new: bool,
        new_name: Option<String>,
        accept_external: bool,
    ) -> Result<SavedConfigCardDto, SwiftSubError> {
        guard_ffi(|| {
            let saved = {
                let mut state = self
                    .runtime
                    .state()
                    .write()
                    .unwrap_or_else(|p| p.into_inner());
                let configs_dir = state.settings.data_dir.join("configs");
                let editor =
                    state
                        .saved_editor
                        .as_mut()
                        .ok_or_else(|| SwiftSubError::NotFound {
                            message: "没有打开的保存配置编辑器".into(),
                        })?;
                let saved = {
                    let store = self
                        .runtime
                        .store()
                        .lock()
                        .unwrap_or_else(|p| p.into_inner());
                    editor
                        .save(&store, &configs_dir, save_as_new, new_name, accept_external)
                        .map_err(|msg| match map_engine_err(msg) {
                            SwiftSubError::ExternalFileConflict { message, .. } => {
                                SwiftSubError::ExternalFileConflict {
                                    config_id: editor.config_id.clone(),
                                    config_name: editor.name.clone(),
                                    message,
                                }
                            }
                            SwiftSubError::DraftCorrupted { message, .. } => {
                                SwiftSubError::DraftCorrupted {
                                    config_id: editor.config_id.clone(),
                                    message,
                                }
                            }
                            other => other,
                        })?
                };
                state.saved_configs = self
                    .runtime
                    .store()
                    .lock()
                    .unwrap_or_else(|p| p.into_inner())
                    .list_saved_configs()
                    .map_err(|e| SwiftSubError::Storage {
                        message: e.to_string(),
                    })?;
                saved
            };
            self.runtime.publish_profiles();
            let cards = self.runtime.list_saved_config_cards();
            let card = cards
                .iter()
                .find(|c| c.config.id == saved.id)
                .ok_or_else(|| SwiftSubError::NotFound {
                    message: "保存后的配置未找到".into(),
                })?;
            Ok(convert_saved_card(card))
        })
    }

    pub fn saved_editor_reload_external(&self) -> Result<SavedEditorSnapshotDto, SwiftSubError> {
        guard_ffi(|| {
            let mut state = self
                .runtime
                .state()
                .write()
                .unwrap_or_else(|p| p.into_inner());
            let configs_dir = state.settings.data_dir.join("configs");
            let editor = state
                .saved_editor
                .as_mut()
                .ok_or_else(|| SwiftSubError::NotFound {
                    message: "没有打开的保存配置编辑器".into(),
                })?;
            let store = self
                .runtime
                .store()
                .lock()
                .unwrap_or_else(|p| p.into_inner());
            editor
                .reload_external(&store, &configs_dir)
                .map_err(map_engine_err)?;
            Ok(convert_saved_editor_snapshot(editor))
        })
    }

    pub fn saved_editor_discard_corrupt_draft(
        &self,
    ) -> Result<SavedEditorSnapshotDto, SwiftSubError> {
        guard_ffi(|| {
            let mut state = self
                .runtime
                .state()
                .write()
                .unwrap_or_else(|p| p.into_inner());
            let configs_dir = state.settings.data_dir.join("configs");
            let editor = state
                .saved_editor
                .as_mut()
                .ok_or_else(|| SwiftSubError::NotFound {
                    message: "没有打开的保存配置编辑器".into(),
                })?;
            let store = self
                .runtime
                .store()
                .lock()
                .unwrap_or_else(|p| p.into_inner());
            editor
                .discard_corrupt_draft(&store, &configs_dir)
                .map_err(map_engine_err)?;
            Ok(convert_saved_editor_snapshot(editor))
        })
    }

    pub fn saved_editor_import_from_source(
        &self,
        sub_id: i64,
        replace_removed: bool,
    ) -> Result<SavedEditorSnapshotDto, SwiftSubError> {
        guard_ffi(|| {
            let mut state = self
                .runtime
                .state()
                .write()
                .unwrap_or_else(|p| p.into_inner());
            let payload = state
                .subscriptions
                .iter()
                .find(|s| s.id == sub_id)
                .and_then(|s| s.payload.clone())
                .ok_or_else(|| SwiftSubError::NotFound {
                    message: "找不到该订阅源或订阅源暂无节点内容".into(),
                })?;
            let parsed = self
                .runtime
                .parsed_sources()
                .parse(sub_id, &payload)
                .map_err(map_engine_err)?;
            let values: Vec<serde_yaml_ng::Value> = parsed
                .proxies
                .into_iter()
                .map(|p| {
                    let mut map = serde_yaml_ng::Mapping::new();
                    for (k, v) in p.fields() {
                        map.insert(serde_yaml_ng::Value::String(k.clone()), v.clone());
                    }
                    serde_yaml_ng::Value::Mapping(map)
                })
                .collect();
            let editor = state
                .saved_editor
                .as_mut()
                .ok_or_else(|| SwiftSubError::NotFound {
                    message: "没有打开的保存配置编辑器".into(),
                })?;
            editor
                .import_from_source(sub_id, values, replace_removed)
                .map_err(map_engine_err)?;
            Ok(convert_saved_editor_snapshot(editor))
        })
    }

    // -------------------------------------------------------------------------
    // Domain 6: Local / LAN HTTP Server & Clash Verge Import
    // -------------------------------------------------------------------------

    pub fn get_server_status(&self) -> ServerStatusDto {
        guard_ffi(|| Ok(convert_server_status(&self.runtime.get_server_status()))).unwrap_or(
            ServerStatusDto {
                running: false,
                port: 0,
                fixed_port: None,
                bind_lan: false,
                lan_private_only: true,
                selected_lan_host: None,
                active_lan_host: None,
                lan_interfaces: Vec::new(),
                error: None,
            },
        )
    }

    pub fn set_server_lan_enabled(&self, enabled: bool) -> Result<ServerStatusDto, SwiftSubError> {
        guard_ffi(|| {
            let status = self
                .runtime
                .set_server_lan_enabled(enabled)
                .map_err(map_engine_err)?;
            Ok(convert_server_status(&status))
        })
    }

    pub fn set_server_fixed_port(
        &self,
        port: Option<u16>,
    ) -> Result<ServerStatusDto, SwiftSubError> {
        guard_ffi(|| {
            let status = self
                .runtime
                .set_server_fixed_port(port)
                .map_err(map_engine_err)?;
            Ok(convert_server_status(&status))
        })
    }

    pub fn set_server_lan_private_only(
        &self,
        enabled: bool,
    ) -> Result<ServerStatusDto, SwiftSubError> {
        guard_ffi(|| {
            let status = self
                .runtime
                .set_server_lan_private_only(enabled)
                .map_err(map_engine_err)?;
            Ok(convert_server_status(&status))
        })
    }

    pub fn set_server_lan_host(
        &self,
        host: Option<String>,
    ) -> Result<ServerStatusDto, SwiftSubError> {
        guard_ffi(|| {
            let status = self
                .runtime
                .set_server_lan_host(host)
                .map_err(map_engine_err)?;
            Ok(convert_server_status(&status))
        })
    }

    pub fn refresh_lan_interfaces(&self) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .refresh_lan_interfaces()
                .map_err(map_engine_err)
        })
    }

    pub fn import_to_clash_verge(&self, config_id: Option<String>) -> Result<(), SwiftSubError> {
        guard_ffi(|| {
            self.runtime
                .import_to_clash_verge(config_id)
                .map_err(|m| SwiftSubError::Platform { message: m })
        })
    }
}

impl SwiftSubEngine {
    fn snapshot_template_editor(&self) -> Result<TemplateEditorSnapshotDto, SwiftSubError> {
        let state = self
            .runtime
            .state()
            .read()
            .unwrap_or_else(|p| p.into_inner());
        let editor = state
            .template_editor
            .as_ref()
            .ok_or_else(|| SwiftSubError::NotFound {
                message: "没有打开的模板编辑器".into(),
            })?;
        Ok(build_template_editor_snapshot(editor))
    }
}

fn resolve_group_target_name(
    ws: &swiftsub_engine::workspace::WorkspaceSession,
    raw: &str,
) -> String {
    let trimmed = raw.trim();
    if let Some(group) = ws
        .policy_groups
        .iter()
        .find(|g| !g.removed && (g.id == trimmed || g.name == trimmed))
        .or_else(|| {
            ws.policy_groups
                .iter()
                .find(|g| g.id == trimmed || g.name == trimmed)
        })
    {
        return group.name.clone();
    }
    if let Some(rest) = trimmed.strip_prefix("filter:") {
        return rest.to_string();
    }
    if let Some(rest) = trimmed.strip_prefix("builtin:") {
        return ws.resolved_group_name(rest).to_string();
    }
    if let Some(rest) = trimmed.strip_prefix("system:") {
        return rest.to_string();
    }
    if let Some(module) = catalog::module(trimmed) {
        return ws.resolved_group_name(module.name).to_string();
    }
    trimmed.to_string()
}

fn build_template_editor_snapshot(editor: &TemplateEditorSession) -> TemplateEditorSnapshotDto {
    let groups = editor
        .group_rows()
        .into_iter()
        .map(|r| TemplateGroupRowDto {
            name: r.name,
            kind: convert_group_kind_to_dto(r.kind),
            custom_index: r.custom_index.map(|i| i as u32),
            builtin_module_id: r.builtin_module_id.map(str::to_string),
            is_core: r.is_core,
            is_aux: r.is_aux,
            rule_count: r.rule_count as u32,
        })
        .collect();
    let mut enabled_modules: Vec<String> = editor.enabled_modules.iter().cloned().collect();
    enabled_modules.sort();
    let rule_sets = editor
        .all_rule_choices()
        .into_iter()
        .filter(|c| c.active || c.is_custom)
        .map(|c| RuleSetItemDto {
            id: c.binding.id,
            name: c.binding.name,
            url: c.binding.url,
            behavior: c.binding.behavior,
            format: c.binding.format,
            target: c.binding.target,
            no_resolve: c.binding.no_resolve,
            source: c.source,
            enabled: c.enabled,
            has_local_override: false,
        })
        .collect();
    let manual_rules = editor
        .manual_rules
        .iter()
        .enumerate()
        .map(|(idx, r)| ManualRuleItemDto {
            index: idx as u32,
            line: r.to_line(),
            target: r.target.clone(),
            enabled: true,
        })
        .collect();
    TemplateEditorSnapshotDto {
        edit_id: editor.edit_id,
        name: editor.name.clone(),
        base_preset: convert_preset_to_dto(editor.base_preset),
        groups,
        enabled_modules,
        rule_sets,
        manual_rules,
    }
}

fn short_protocol_badge(proto: &str) -> String {
    match proto.to_ascii_lowercase().as_str() {
        "shadowsocks" | "ss" => "SS".into(),
        "ssr" => "SSR".into(),
        "hysteria2" => "HY2".into(),
        "hysteria" => "HY".into(),
        "wireguard" => "WG".into(),
        "vless" => "VLESS".into(),
        "vmess" => "VMESS".into(),
        "trojan" => "TROJAN".into(),
        "tuic" => "TUIC".into(),
        "anytls" => "ANYTLS".into(),
        "snell" => "SNELL".into(),
        "juicity" => "JUICITY".into(),
        other => other.to_ascii_uppercase(),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::Mutex as StdMutex;

    struct TestListener(Arc<StdMutex<Vec<EngineEvent>>>);
    impl EngineEventListener for TestListener {
        fn on_event(&self, event: EngineEvent) {
            self.0.lock().unwrap().push(event);
        }
    }

    #[test]
    fn core_version_matches_engine() {
        assert_eq!(core_version(), swiftsub_engine::core_version());
    }

    #[test]
    fn runtime_info_roundtrip() {
        let dto = get_engine_runtime_info().expect("runtime info should succeed");
        assert_eq!(dto.core_version, swiftsub_engine::core_version());
        assert_eq!(dto.supported_region_count, 18);
    }

    #[test]
    fn ping_error_mapping_returns_ok_and_validation_err() {
        let ok = ping_error_mapping(false).expect("ok ping");
        assert!(ok.starts_with("pong:"));

        let err = ping_error_mapping(true).expect_err("expected validation error");
        match err {
            SwiftSubError::Validation {
                field,
                line,
                message,
            } => {
                assert_eq!(field.as_deref(), Some("ping"));
                assert_eq!(line, Some(1));
                assert!(message.contains("simulated"));
            }
            other => panic!("unexpected error variant: {other:?}"),
        }
    }

    #[test]
    fn guard_ffi_catches_panics() {
        let err = guard_ffi::<(), _>(|| panic!("boom")).expect_err("panic must be caught");
        match err {
            SwiftSubError::Internal { message } => assert_eq!(message, "boom"),
            other => panic!("expected Internal error, got {other:?}"),
        }
    }

    #[test]
    fn full_ffi_engine_smoke_across_six_domains() {
        let temp = tempfile::tempdir().unwrap();
        let events = Arc::new(StdMutex::new(Vec::new()));
        let engine = SwiftSubEngine::start(
            EngineBootOptionsDto {
                data_dir: temp.path().display().to_string(),
                exe_path: "swiftsub.exe".into(),
                demo_mode: false,
                app_version: "2.0.0".into(),
            },
            Box::new(TestListener(Arc::clone(&events))),
        )
        .unwrap();

        let boot = engine.get_boot_result();
        assert!(boot.server_status.running);

        let add = engine
            .add_subscription_or_nodes(AddSourceInputDto {
                raw_text:
                    "trojan://pass@hk.example.org:443#HK-01\ntrojan://pass@us.example.org:443#US-01"
                        .into(),
                custom_name: None,
            })
            .unwrap();
        assert_eq!(add.added_nodes, 2);

        let nodes = engine.get_nodes_snapshot(None);
        assert_eq!(nodes.total_count, 2);

        let gid = engine
            .create_policy_group("测试专线".into(), GroupKindDto::Select)
            .unwrap();
        assert!(!gid.is_empty());

        let saved = engine
            .save_generated_config(false, Some("FFI配置".into()))
            .unwrap();
        assert_eq!(saved.name, "FFI配置");

        let qr = encode_qr_svg(saved.local_url.clone().unwrap()).unwrap();
        assert!(qr.svg.starts_with("<svg "));

        engine.prepare_close().unwrap();
        engine.shutdown();
        assert!(!events.lock().unwrap().is_empty());
    }

    #[test]
    fn reorder_policy_group_by_id_persists_through_save_and_restart() {
        let temp = tempfile::tempdir().unwrap();
        let data_dir = temp.path().display().to_string();
        let expected_order: Vec<String>;

        {
            let events = Arc::new(StdMutex::new(Vec::new()));
            let engine = SwiftSubEngine::start(
                EngineBootOptionsDto {
                    data_dir: data_dir.clone(),
                    exe_path: "swiftsub.exe".into(),
                    demo_mode: false,
                    app_version: "2.0.3".into(),
                },
                Box::new(TestListener(events)),
            )
            .unwrap();

            engine
                .add_subscription_or_nodes(AddSourceInputDto {
                    raw_text: "trojan://pass@hk.example.org:443#HK-01".into(),
                    custom_name: None,
                })
                .unwrap();

            let custom_id = engine
                .create_policy_group("办公专线".into(), GroupKindDto::Select)
                .unwrap();
            let before = engine.get_generator_snapshot();
            let builtin_a = before
                .groups
                .iter()
                .find(|g| g.id.starts_with("builtin:"))
                .unwrap()
                .clone();
            let builtin_b = before
                .groups
                .iter()
                .filter(|g| g.id.starts_with("builtin:"))
                .nth(2)
                .unwrap()
                .clone();

            // Reorder two builtin groups using their UI card IDs ("builtin:...")
            engine
                .reorder_policy_group(builtin_b.id.clone(), builtin_a.id.clone())
                .unwrap();
            let after_builtin = engine.get_generator_snapshot();
            let pos_b = after_builtin
                .groups
                .iter()
                .position(|g| g.id == builtin_b.id)
                .unwrap();
            let pos_a = after_builtin
                .groups
                .iter()
                .position(|g| g.id == builtin_a.id)
                .unwrap();
            assert!(pos_b < pos_a);

            // Reorder custom group ("custom-...") after builtin_b
            engine
                .reorder_policy_group(custom_id.clone(), builtin_b.id.clone())
                .unwrap();
            let after_custom = engine.get_generator_snapshot();
            assert_eq!(after_custom.groups[0].id, builtin_b.id);
            assert_eq!(after_custom.groups[1].id, custom_id);
            expected_order = after_custom
                .groups
                .iter()
                .filter(|g| !g.is_system_target)
                .map(|g| g.name.clone())
                .collect();

            // Save generated config and confirm order does NOT revert
            engine
                .save_generated_config(false, Some("排序验证".into()))
                .unwrap();
            let after_save = engine.get_generator_snapshot();
            let after_save_names: Vec<String> = after_save
                .groups
                .iter()
                .filter(|g| !g.is_system_target)
                .map(|g| g.name.clone())
                .collect();
            assert_eq!(after_save_names, expected_order);

            // Confirm generated YAML preserves exact proxy-groups order
            let preview = engine.get_generation_preview().unwrap();
            let yaml_doc: serde_yaml_ng::Value = serde_yaml_ng::from_str(&preview.yaml).unwrap();
            let yaml_groups: Vec<String> = yaml_doc["proxy-groups"]
                .as_sequence()
                .unwrap()
                .iter()
                .map(|g| g["name"].as_str().unwrap().to_string())
                .collect();
            assert_eq!(yaml_groups[0], builtin_b.name);
            assert_eq!(yaml_groups[1], "办公专线");

            engine.prepare_close().unwrap();
            engine.shutdown();
        }

        // Restart engine from disk and confirm order persisted in SQLite
        {
            let events = Arc::new(StdMutex::new(Vec::new()));
            let engine = SwiftSubEngine::start(
                EngineBootOptionsDto {
                    data_dir,
                    exe_path: "swiftsub.exe".into(),
                    demo_mode: false,
                    app_version: "2.0.3".into(),
                },
                Box::new(TestListener(events)),
            )
            .unwrap();
            let reopened = engine.get_generator_snapshot();
            let reopened_names: Vec<String> = reopened
                .groups
                .iter()
                .filter(|g| !g.is_system_target)
                .map(|g| g.name.clone())
                .collect();
            assert_eq!(reopened_names, expected_order);
            engine.shutdown();
        }
    }

    #[test]
    fn upsert_manual_rule_accepts_multiline_batch_atomically() {
        let temp = tempfile::tempdir().unwrap();
        let events = Arc::new(StdMutex::new(Vec::new()));
        let engine = SwiftSubEngine::start(
            EngineBootOptionsDto {
                data_dir: temp.path().display().to_string(),
                exe_path: "swiftsub.exe".into(),
                demo_mode: false,
                app_version: "2.0.3".into(),
            },
            Box::new(TestListener(events)),
        )
        .unwrap();

        let gid = engine
            .create_policy_group("自定义测试".into(), GroupKindDto::Select)
            .unwrap();

        // Batch add with ID target hint + mixed omitted/explicit targets + no-resolve
        engine
            .upsert_manual_rule(
                None,
                Some(gid.clone()),
                "DOMAIN-SUFFIX,openai.com\n- 'IP-CIDR,1.1.1.1/32,no-resolve'\nDOMAIN,claude.ai,DIRECT"
                    .into(),
            )
            .unwrap();

        let detail = engine.get_policy_group_detail(gid.clone(), None).unwrap();
        assert_eq!(detail.manual_rules.len(), 2);
        assert!(detail.manual_rules[0].line == "DOMAIN-SUFFIX,openai.com,自定义测试");
        assert!(detail.manual_rules[1].line == "IP-CIDR,1.1.1.1/32,自定义测试,no-resolve");

        // Atomic failure: invalid second line leaves existing rules untouched
        let err = engine.upsert_manual_rule(
            None,
            Some(gid.clone()),
            "DOMAIN-SUFFIX,good.example\nINVALID-KIND,bad.example".into(),
        );
        assert!(err.is_err());
        let detail_after_err = engine.get_policy_group_detail(gid, None).unwrap();
        assert_eq!(detail_after_err.manual_rules.len(), 2);

        engine.shutdown();
    }

    #[test]
    fn policy_group_exclusions_left_order_default_direct_reject_and_chain_no_extra_group() {
        let temp = tempfile::tempdir().unwrap();
        let data_dir = temp.path().display().to_string();

        let events = Arc::new(StdMutex::new(Vec::new()));
        let engine = SwiftSubEngine::start(
            EngineBootOptionsDto {
                data_dir: data_dir.clone(),
                exe_path: "swiftsub.exe".into(),
                demo_mode: false,
                app_version: "2.0.5".into(),
            },
            Box::new(TestListener(events)),
        )
        .unwrap();

        engine
            .add_subscription_or_nodes(AddSourceInputDto {
                raw_text: "\
trojan://p1@hk.example.org:443#HK-01
trojan://p2@jp.example.org:443#JP-01
trojan://p3@us.example.org:443#US-Landing
trojan://p4@sg.example.org:443#SG-01"
                    .into(),
                custom_name: None,
            })
            .unwrap();

        let nodes = engine.get_nodes_snapshot(None);
        let hk_key = nodes
            .items
            .iter()
            .find(|n| n.name == "HK-01")
            .unwrap()
            .key
            .clone();
        let jp_key = nodes
            .items
            .iter()
            .find(|n| n.name == "JP-01")
            .unwrap()
            .key
            .clone();
        let landing_key = nodes
            .items
            .iter()
            .find(|n| n.name == "US-Landing")
            .unwrap()
            .key
            .clone();
        let sg_key = nodes
            .items
            .iter()
            .find(|n| n.name == "SG-01")
            .unwrap()
            .key
            .clone();

        // Create a chained proxy (HK-01 -> US-Landing)
        engine
            .upsert_chain(UpsertChainInputDto {
                original_name: None,
                name: "美落地链".into(),
                hops: Vec::new(),
                entry_node: hk_key.clone(),
                entry_name: "HK-01".into(),
                landing_node: landing_key.clone(),
                landing_name: "US-Landing".into(),
            })
            .unwrap();

        // Default built-in select group includes DIRECT & REJECT + all nodes & chain
        let initial_detail = engine
            .get_policy_group_detail("builtin:节点选择".into(), None)
            .unwrap();
        assert!(initial_detail.summary.include_all_nodes);
        assert!(
            initial_detail
                .candidates
                .iter()
                .any(|c| c.name == "DIRECT" && c.included)
        );
        assert!(
            initial_detail
                .candidates
                .iter()
                .any(|c| c.name == "REJECT" && c.included)
        );
        assert!(
            initial_detail
                .candidates
                .iter()
                .any(|c| c.name == "US-Landing" && c.included)
        );

        // Toggle OFF US-Landing while include_all_nodes remains ON!
        engine
            .set_group_member("builtin:节点选择".into(), "US-Landing".into(), false)
            .unwrap();
        let after_exclude = engine
            .get_policy_group_detail("builtin:节点选择".into(), None)
            .unwrap();
        assert!(after_exclude.summary.include_all_nodes);
        assert!(
            after_exclude
                .candidates
                .iter()
                .any(|c| c.name == "US-Landing" && !c.included)
        );
        assert!(
            !after_exclude
                .selected_members
                .contains(&"US-Landing".to_string())
        );
        assert!(
            after_exclude
                .selected_members
                .contains(&"DIRECT".to_string())
        );
        assert!(
            after_exclude
                .selected_members
                .contains(&"REJECT".to_string())
        );
        assert!(
            after_exclude
                .selected_members
                .contains(&"自动选择".to_string())
        );

        // Adding a new node automatically includes it while US-Landing remains excluded
        engine
            .add_subscription_or_nodes(AddSourceInputDto {
                raw_text: "trojan://p5@tw.example.org:443#TW-01".into(),
                custom_name: None,
            })
            .unwrap();
        let after_new_node = engine
            .get_policy_group_detail("builtin:节点选择".into(), None)
            .unwrap();
        assert!(
            after_new_node
                .selected_members
                .contains(&"TW-01".to_string())
        );
        assert!(
            !after_new_node
                .selected_members
                .contains(&"US-Landing".to_string())
        );

        // Reorder left sidebar: move chain to top, SG-01 before JP-01
        engine
            .reorder_workspace_node("chain:美落地链".into(), hk_key.clone())
            .unwrap();
        engine
            .reorder_workspace_node(sg_key.clone(), jp_key.clone())
            .unwrap();

        let reordered_detail = engine
            .get_policy_group_detail("builtin:节点选择".into(), None)
            .unwrap();
        let candidate_node_names: Vec<String> = reordered_detail
            .candidates
            .iter()
            .filter(|c| c.kind_label == "节点" || c.kind_label == "链式")
            .map(|c| c.name.clone())
            .collect();
        assert_eq!(
            candidate_node_names,
            vec!["美落地链", "HK-01", "SG-01", "JP-01", "US-Landing", "TW-01"]
        );

        // Create a custom Select group -> DIRECT & REJECT included by default, proxy first
        let custom_id = engine
            .create_policy_group("流媒体".into(), GroupKindDto::Select)
            .unwrap();
        let custom_detail = engine.get_policy_group_detail(custom_id, None).unwrap();
        assert!(custom_detail.summary.include_all_nodes);
        assert!(
            custom_detail
                .selected_members
                .contains(&"DIRECT".to_string())
        );
        assert!(
            custom_detail
                .selected_members
                .contains(&"REJECT".to_string())
        );
        assert_eq!(custom_detail.selected_members[0], "美落地链");

        // Cycle protection: 节点选择 cannot include AI 服务 (which references 节点选择)
        let cycle_err = engine.set_group_member("builtin:节点选择".into(), "AI 服务".into(), true);
        assert!(cycle_err.is_err());

        // Inspect generated YAML
        let preview = engine.get_generation_preview().unwrap();
        let doc: serde_yaml_ng::Value = serde_yaml_ng::from_str(&preview.yaml).unwrap();
        let proxies = doc["proxies"].as_sequence().unwrap();
        let chain_proxy = proxies
            .iter()
            .find(|p| p["name"].as_str() == Some("美落地链"))
            .expect("chain proxy should be in proxies");
        assert_eq!(chain_proxy["dialer-proxy"].as_str(), Some("HK-01"));

        let yaml_groups = doc["proxy-groups"].as_sequence().unwrap();
        assert!(
            !yaml_groups
                .iter()
                .any(|g| g["name"].as_str() == Some("美落地链")),
            "chain must not create an extra single-node policy group in Clash Verge"
        );
        let select_group = yaml_groups
            .iter()
            .find(|g| g["name"].as_str() == Some("节点选择"))
            .unwrap();
        let select_members: Vec<&str> = select_group["proxies"]
            .as_sequence()
            .unwrap()
            .iter()
            .map(|v| v.as_str().unwrap())
            .collect();
        assert_eq!(
            select_members,
            vec![
                "自动选择",
                "美落地链",
                "HK-01",
                "SG-01",
                "JP-01",
                "TW-01",
                "DIRECT",
                "REJECT"
            ]
        );

        // Renaming excluded landing node preserves exclusion
        engine
            .batch_rename_nodes(BatchRenameInputDto {
                node_keys: vec![landing_key],
                prefix: String::new(),
                find: "US-Landing".into(),
                replace: "US-Exit".into(),
            })
            .unwrap();
        let after_rename = engine
            .get_policy_group_detail("builtin:节点选择".into(), None)
            .unwrap();
        assert!(
            !after_rename
                .selected_members
                .contains(&"US-Exit".to_string())
        );

        // Restoring include_all_nodes clears exclusions
        engine
            .set_group_include_all_nodes("builtin:节点选择".into(), true)
            .unwrap();
        let after_restore = engine
            .get_policy_group_detail("builtin:节点选择".into(), None)
            .unwrap();
        assert!(
            after_restore
                .selected_members
                .contains(&"US-Exit".to_string())
        );

        engine.prepare_close().unwrap();
        engine.shutdown();
    }
}
