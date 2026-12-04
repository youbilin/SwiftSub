//! Headless `EngineRuntime` unified coordinator and `EventSink` event bus.
//!
//! Concurrency invariants (per `01-ARCHITECTURE.md` Section 4):
//! 1. NEVER hold `Store` or `EngineState` locks during network I/O, Mihomo subprocesses,
//!    or `EventSink::on_event(...)` delivery.
//! 2. Background scheduling uses pure `std::thread` + `Condvar` (zero Tokio runtime)
//!    and converges cleanly on `shutdown()`.

use std::collections::{HashMap, HashSet};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Condvar, Mutex, RwLock};
use std::thread::JoinHandle;
use std::time::{Duration, Instant};

use swiftsub_core::catalog::Preset;
use swiftsub_core::model::{GroupKind, Node, Proxy};
use swiftsub_core::normalize::build_nodes;
use swiftsub_core::parser::{looks_like_clash_yaml, parse_content};
use swiftsub_fetch::{
    CacheValidators, FetchOutcome, ReleaseInfo, apply_github_mirror,
    check_github_release_with_mirror, download_file_streaming, fetch_text_bounded,
    parse_sha256sums,
};
use swiftsub_server::{
    LanInterface, LocalServer, ProfileSnapshot, ServerConfig, list_lan_interfaces,
};
use swiftsub_store::{
    CustomTemplate, NewSubscription, RefreshLog, SavedConfig, Store,
    Subscription as StoredSubscription, SubscriptionKind, TrafficSnapshot,
};

use crate::backup::{self, BackupPreview};
use crate::dns::DnsFormState;
use crate::generation::{GenerationCache, ParseCache, validate_yaml};
use crate::platform;
use crate::publication::{PublicationWorker, PublishJob};
use crate::refresh::{
    FetchRequest, RefreshCoordinator, accepts_result, fetch_validated_subscription,
};
use crate::rules::{
    collect_installed_builtin_bindings, fetch_many, fetch_rule_payload, read_cache,
    read_rule_content_drafts, rule_cache_key, save_cache,
};
use crate::saved_configs::{
    RevisionSummary, SavedEditorSession, clash_import_uri, list_revision_summaries,
    rollback_config_revision,
};
use crate::settings::{
    AppSettings, AppThemeMode, ConfigSummary, FetchProxyMode, GenerationDefaults, lock_store,
    validate_proxy_url, validate_update_mirror_url,
};
use crate::template::{
    ProfileConfig, TemplateSnapshot, default_subscription_name,
    merge_manual_proxies_restoring_deleted, profile_userinfo, remove_manual_proxy_from_payload,
};
use crate::template_editor::{OpenTemplateMode, TemplateEditorSession};
use crate::upgrades::PullHistoryTracker;
use crate::workspace::{
    BatchRenameInput, BatchToggleMode, UpdatePolicyGroupInput, UpsertChainInput,
    UpsertFilterGroupInput, WorkspaceSession,
};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum StateDomain {
    GeneratorWorkspace,
    NodesAndSubscriptions,
    SavedConfigs,
    SavedEditor,
    Templates,
    Settings,
    ServerAndLan,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum ToastSeverity {
    Info,
    Success,
    Warning,
    Error,
}

#[derive(Clone, Debug)]
pub struct RuleContentLoadResult {
    pub ok: bool,
    pub content: String,
    pub is_local_override: bool,
    pub updated_at: Option<i64>,
    pub error: Option<String>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum UpdateDownloadStage {
    Downloading,
    Verifying,
    Ready,
    Failed,
    Cancelled,
}

#[derive(Clone, Debug)]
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
        interfaces: Vec<LanInterface>,
        refreshing: bool,
    },
    RuleContentLoaded {
        request_id: u64,
        rule_id: String,
        result: RuleContentLoadResult,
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
        current_version: String,
        result: Option<ReleaseInfo>,
        error: Option<String>,
    },
    UpdateDownloadProgress {
        stage: UpdateDownloadStage,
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

pub trait EventSink: Send + Sync {
    fn on_event(&self, event: EngineEvent);
}

/// No-op event sink useful for headless tests and CLI utilities.
pub struct NullEventSink;

impl EventSink for NullEventSink {
    fn on_event(&self, _event: EngineEvent) {}
}

#[derive(Clone, Debug)]
pub struct EngineBootOptions {
    pub data_dir: PathBuf,
    pub exe_path: PathBuf,
    pub demo_mode: bool,
    pub app_version: String,
}

#[derive(Clone, Debug)]
pub struct ServerStatusSnapshot {
    pub running: bool,
    pub port: u16,
    pub fixed_port: Option<u16>,
    pub bind_lan: bool,
    pub lan_private_only: bool,
    pub selected_lan_host: Option<String>,
    pub active_lan_host: Option<String>,
    pub lan_interfaces: Vec<LanInterface>,
    pub error: Option<String>,
}

#[derive(Clone, Debug)]
pub struct EngineBootResult {
    pub store_warning: Option<String>,
    pub restore_notice: Option<String>,
    pub recovered_draft: bool,
    pub server_status: ServerStatusSnapshot,
    pub settings: AppSettings,
}

#[derive(Clone, Debug)]
pub struct AddSourceResult {
    pub added_subscriptions: u32,
    pub added_nodes: u32,
    pub duplicate_nodes: u32,
    pub summary: String,
}

#[derive(Clone, Debug)]
pub struct SavedConfigCard {
    pub config: SavedConfig,
    pub summary: ConfigSummary,
    pub pull_status: String,
    pub local_url: Option<String>,
    pub lan_url: Option<String>,
    pub is_current_generated: bool,
}

pub struct EngineState {
    pub settings: AppSettings,
    pub workspace: WorkspaceSession,
    pub subscriptions: Vec<StoredSubscription>,
    pub saved_configs: Vec<SavedConfig>,
    pub custom_templates: Vec<CustomTemplate>,
    pub saved_editor: Option<SavedEditorSession>,
    pub template_editor: Option<TemplateEditorSession>,
    pub pulls: PullHistoryTracker,
    pub server: Option<LocalServer>,
    pub server_error: Option<String>,
    pub lan_interfaces: Vec<LanInterface>,
    pub lan_refreshing: bool,
    pub mihomo_checking: bool,
    pub rule_updates_busy: bool,
    pub update_downloading: bool,
    pub rule_content_request_seq: u64,
    pub exe_path: PathBuf,
    pub app_version: String,
    pub store_warning: Option<String>,
    pub restore_notice: Option<String>,
}

pub struct EngineRuntime {
    store: Arc<Mutex<Store>>,
    state: Arc<RwLock<EngineState>>,
    refresh: Arc<(Mutex<RefreshCoordinator>, Condvar)>,
    scheduler_stop: Arc<(Mutex<bool>, Condvar)>,
    publication: Arc<PublicationWorker>,
    parsed_sources: ParseCache,
    generation_cache: GenerationCache,
    sink: Arc<dyn EventSink>,
    revision: Arc<AtomicU64>,
    shutdown_flag: Arc<AtomicBool>,
    reload_pending: Arc<AtomicBool>,
    update_cancel: Arc<AtomicBool>,
    threads: Mutex<Vec<JoinHandle<()>>>,
}

impl EngineRuntime {
    /// Boots the complete headless engine:
    /// 1. Applies staged `restore-pending.db` backup if present
    /// 2. Opens SQLite v4 and repairs `configs/*.yaml`
    /// 3. Restores workspace, subscriptions, saved configs, templates, and pull history
    /// 4. Starts `LocalServer`, `PublicationWorker`, 2 fetch workers, and the scheduler thread
    pub fn start(
        options: EngineBootOptions,
        sink: Arc<dyn EventSink>,
    ) -> Result<(Arc<Self>, EngineBootResult), String> {
        let data_dir = options.data_dir.clone();
        std::fs::create_dir_all(&data_dir).map_err(|e| format!("无法创建数据目录：{e}"))?;
        let configs_dir = data_dir.join("configs");
        std::fs::create_dir_all(&configs_dir).map_err(|e| format!("无法创建配置目录：{e}"))?;

        let restore_notice = platform::apply_pending_backup_restore(&data_dir);
        let db_path = data_dir.join("swiftsub.db");
        let store = Store::open(&db_path).map_err(|e| format!("无法打开数据库：{e}"))?;
        let mut store_warning = None;
        if let Err(err) = store.repair_saved_config_files(&configs_dir) {
            store_warning = Some(format!("配置文件自检提示：{err}"));
        }

        let settings = AppSettings::load(&store, data_dir.clone());
        let subscriptions = store.list_subscriptions().map_err(|e| e.to_string())?;
        let saved_configs = store.list_saved_configs().map_err(|e| e.to_string())?;
        let custom_templates = store.list_custom_templates().map_err(|e| e.to_string())?;
        let profiles = store.list_profiles().map_err(|e| e.to_string())?;

        let store = Arc::new(Mutex::new(store));
        let (mut workspace, ws_warning) =
            WorkspaceSession::load_from_store(&store, &saved_configs)?;
        if store_warning.is_none() {
            store_warning = ws_warning;
        }
        let parsed_sources = ParseCache::default();
        let _ = workspace.rebuild_nodes(&store, &subscriptions, &parsed_sources);

        let mut pulls = PullHistoryTracker::default();
        pulls.load(&store, &profiles, &saved_configs);

        let lan_interfaces = if settings.server_bind_lan {
            list_lan_interfaces()
        } else {
            Vec::new()
        };

        let mut state = EngineState {
            settings: settings.clone(),
            workspace,
            subscriptions,
            saved_configs,
            custom_templates,
            saved_editor: None,
            template_editor: None,
            pulls,
            server: None,
            server_error: None,
            lan_interfaces,
            lan_refreshing: false,
            mihomo_checking: false,
            rule_updates_busy: false,
            update_downloading: false,
            rule_content_request_seq: 0,
            exe_path: options.exe_path,
            app_version: options.app_version,
            store_warning: store_warning.clone(),
            restore_notice: restore_notice.clone(),
        };

        Self::start_server_locked(&store, &mut state);
        let server_status = Self::server_status_from_state(&state);
        let recovered_draft = state.workspace.recovered_draft;
        let boot_settings = state.settings.clone();

        let runtime = Arc::new(Self {
            store,
            state: Arc::new(RwLock::new(state)),
            refresh: Arc::new((Mutex::new(RefreshCoordinator::default()), Condvar::new())),
            scheduler_stop: Arc::new((Mutex::new(false), Condvar::new())),
            publication: Arc::new(PublicationWorker::default()),
            parsed_sources,
            generation_cache: GenerationCache::default(),
            sink,
            revision: Arc::new(AtomicU64::new(1)),
            shutdown_flag: Arc::new(AtomicBool::new(false)),
            reload_pending: Arc::new(AtomicBool::new(false)),
            update_cancel: Arc::new(AtomicBool::new(false)),
            threads: Mutex::new(Vec::new()),
        });

        runtime.publish_profiles();
        runtime.spawn_background_workers();

        let boot_result = EngineBootResult {
            store_warning,
            restore_notice,
            recovered_draft,
            server_status,
            settings: boot_settings,
        };
        Ok((runtime, boot_result))
    }

    pub fn store(&self) -> &Arc<Mutex<Store>> {
        &self.store
    }

    pub fn state(&self) -> &Arc<RwLock<EngineState>> {
        &self.state
    }

    pub fn parsed_sources(&self) -> &ParseCache {
        &self.parsed_sources
    }

    pub fn generation_cache(&self) -> &GenerationCache {
        &self.generation_cache
    }

    pub fn next_revision(&self) -> u64 {
        self.revision.fetch_add(1, Ordering::SeqCst) + 1
    }

    fn emit(&self, event: EngineEvent) {
        self.sink.on_event(event);
    }

    fn emit_domain_changed(&self, domain: StateDomain) {
        let rev = self.next_revision();
        self.emit(EngineEvent::StateChanged {
            domain,
            revision: rev,
        });
    }

    fn emit_toast(&self, severity: ToastSeverity, message: impl Into<String>) {
        self.emit(EngineEvent::Toast {
            severity,
            message: message.into(),
        });
    }

    fn emit_refresh_state(&self) {
        let (active_sub_ids, queued_sub_ids) = {
            let guard = self
                .refresh
                .0
                .lock()
                .unwrap_or_else(|poison| poison.into_inner());
            (guard.active_ids(), guard.queued_ids())
        };
        self.emit(EngineEvent::RefreshStateChanged {
            active_sub_ids,
            queued_sub_ids,
        });
    }

    fn start_server_locked(store: &Mutex<Store>, state: &mut EngineState) {
        let preferred_port = state.settings.server_fixed_port.unwrap_or_else(|| {
            lock_store(store)
                .get_setting("server_port")
                .ok()
                .flatten()
                .and_then(|s| s.parse::<u16>().ok())
                .unwrap_or(17899)
        });
        let config = ServerConfig {
            port: preferred_port,
            token: state.workspace.profile_token.clone(),
            bind_lan: state.settings.server_bind_lan,
            lan_private_only: state.settings.server_lan_private_only,
            ..Default::default()
        };
        let initial = ProfileSnapshot {
            yaml: state.workspace.preview.clone(),
            userinfo_header: profile_userinfo(
                &state.subscriptions,
                state.workspace.profile_membership.as_ref(),
            ),
            update_interval_hours: 24,
        };
        match LocalServer::start(config, initial) {
            Ok(server) => {
                let bound = server.local_addr().port();
                let _ = lock_store(store).set_setting("server_port", &bound.to_string());
                state.server = Some(server);
                state.server_error = None;
            }
            Err(err) => {
                if state.settings.server_fixed_port.is_none() && preferred_port != 0 {
                    let fallback = ServerConfig {
                        port: 0,
                        token: state.workspace.profile_token.clone(),
                        bind_lan: state.settings.server_bind_lan,
                        lan_private_only: state.settings.server_lan_private_only,
                        ..Default::default()
                    };
                    let snap = ProfileSnapshot {
                        yaml: state.workspace.preview.clone(),
                        userinfo_header: profile_userinfo(
                            &state.subscriptions,
                            state.workspace.profile_membership.as_ref(),
                        ),
                        update_interval_hours: 24,
                    };
                    match LocalServer::start(fallback, snap) {
                        Ok(server) => {
                            let bound = server.local_addr().port();
                            let _ =
                                lock_store(store).set_setting("server_port", &bound.to_string());
                            state.server = Some(server);
                            state.server_error = None;
                            return;
                        }
                        Err(e2) => {
                            state.server_error = Some(e2.to_string());
                            return;
                        }
                    }
                }
                state.server_error = Some(err.to_string());
            }
        }
    }

    pub fn active_lan_host_from_state(state: &EngineState) -> Option<String> {
        if let Some(selected) = &state.settings.server_lan_host
            && state
                .lan_interfaces
                .iter()
                .any(|i| i.ip.to_string() == *selected)
        {
            return Some(selected.clone());
        }
        state.lan_interfaces.first().map(|i| i.ip.to_string())
    }

    pub fn server_status_from_state(state: &EngineState) -> ServerStatusSnapshot {
        let port = state
            .server
            .as_ref()
            .map(|s| s.local_addr().port())
            .or(state.settings.server_fixed_port)
            .unwrap_or(0);
        ServerStatusSnapshot {
            running: state.server.is_some(),
            port,
            fixed_port: state.settings.server_fixed_port,
            bind_lan: state.settings.server_bind_lan,
            lan_private_only: state.settings.server_lan_private_only,
            selected_lan_host: state.settings.server_lan_host.clone(),
            active_lan_host: Self::active_lan_host_from_state(state),
            lan_interfaces: state.lan_interfaces.clone(),
            error: state.server_error.clone(),
        }
    }

    pub fn get_server_status(&self) -> ServerStatusSnapshot {
        let state = self.state.read().unwrap_or_else(|p| p.into_inner());
        Self::server_status_from_state(&state)
    }

    pub fn publish_profiles(&self) {
        let job = {
            let state = self.state.read().unwrap_or_else(|p| p.into_inner());
            let Some(server) = &state.server else {
                return;
            };
            let snapshots = {
                let store = lock_store(&self.store);
                let (Ok(profiles), Ok(configs)) =
                    (store.list_profiles(), store.list_saved_configs())
                else {
                    return;
                };
                let mut published = HashMap::new();
                for profile in profiles {
                    let membership = profile
                        .options_json
                        .as_deref()
                        .and_then(|json| serde_json::from_str::<ProfileConfig>(json).ok())
                        .and_then(|config| config.membership);
                    published.insert(
                        profile.token,
                        ProfileSnapshot {
                            yaml: profile.last_yaml.unwrap_or_default(),
                            userinfo_header: profile_userinfo(
                                &state.subscriptions,
                                membership.as_ref(),
                            ),
                            update_interval_hours: 24,
                        },
                    );
                }
                for config in configs {
                    published.insert(
                        config.id,
                        ProfileSnapshot {
                            yaml: config.yaml,
                            update_interval_hours: 1,
                            ..Default::default()
                        },
                    );
                }
                published
            };
            PublishJob {
                store: Arc::clone(&self.store),
                publisher: server.publisher(),
                active_profile: state.workspace.profile_id,
                subscriptions: state.subscriptions.clone(),
                node_order: state.workspace.node_order.clone(),
                parsed_sources: self.parsed_sources.clone(),
                snapshots,
            }
        };
        self.publication.submit(job);
    }

    fn spawn_background_workers(self: &Arc<Self>) {
        let mut threads = self.threads.lock().unwrap_or_else(|p| p.into_inner());

        // 1. Scheduler thread (500ms tick -> 2s pulls/checkpoints, 30s LAN, 3s+60s due subs/rules)
        {
            let rt = Arc::clone(self);
            if let Ok(handle) = std::thread::Builder::new()
                .name("swiftsub-scheduler".into())
                .spawn(move || rt.scheduler_loop())
            {
                threads.push(handle);
            }
        }

        // 2. Two resident subscription fetch worker threads
        for worker_idx in 0..2 {
            let rt = Arc::clone(self);
            if let Ok(handle) = std::thread::Builder::new()
                .name(format!("swiftsub-fetch-{worker_idx}"))
                .spawn(move || rt.fetch_worker_loop())
            {
                threads.push(handle);
            }
        }
    }

    fn scheduler_loop(self: Arc<Self>) {
        let mut ticks: u64 = 0;
        loop {
            {
                let (lock, cvar) = &*self.scheduler_stop;
                let guard = lock.lock().unwrap_or_else(|p| p.into_inner());
                if *guard || self.shutdown_flag.load(Ordering::SeqCst) {
                    break;
                }
                let (guard, _) = cvar
                    .wait_timeout(guard, Duration::from_millis(500))
                    .unwrap_or_else(|p| p.into_inner());
                if *guard || self.shutdown_flag.load(Ordering::SeqCst) {
                    break;
                }
            }
            ticks += 1;

            if let Some(error) = self.publication.take_error() {
                self.emit_toast(
                    ToastSeverity::Warning,
                    format!("后台配置更新失败，继续提供上次成功配置：{error}"),
                );
            }

            // Every 2s: persist client pulls + checkpoint drafts
            if ticks.is_multiple_of(4) {
                let mut pull_changed = false;
                {
                    let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
                    let EngineState {
                        pulls,
                        server,
                        workspace,
                        saved_editor,
                        ..
                    } = &mut *state;
                    if let Some(server) = server.as_ref()
                        && let Ok(changed) = pulls.persist_from_server(&self.store, server)
                    {
                        pull_changed = changed;
                    }
                    let _ = workspace.checkpoint_draft(&self.store);
                    if let Some(editor) = saved_editor.as_ref() {
                        let guard = lock_store(&self.store);
                        let _ = editor.checkpoint(&guard);
                    }
                }
                if pull_changed {
                    self.emit_domain_changed(StateDomain::SavedConfigs);
                    self.emit_domain_changed(StateDomain::GeneratorWorkspace);
                }
            }

            // Every 30s when bind_lan == true: scan LAN interfaces
            if ticks.is_multiple_of(60) {
                let should_scan = {
                    let state = self.state.read().unwrap_or_else(|p| p.into_inner());
                    state.settings.server_bind_lan && !state.lan_refreshing
                };
                if should_scan {
                    let _ = self.refresh_lan_interfaces();
                }
            }

            // At 3s (tick 6), then every 60s (120 ticks): check due subscriptions & 24h builtin rules
            if ticks == 6 || (ticks > 6 && (ticks - 6).is_multiple_of(120)) {
                let (due_ids, rules_due) = {
                    let now = swiftsub_store::now_ts();
                    let state = self.state.read().unwrap_or_else(|p| p.into_inner());
                    let refresh = self.refresh.0.lock().unwrap_or_else(|p| p.into_inner());
                    let due = refresh.due_subscription_ids(&state.subscriptions, now);
                    let rules_due = !state.rule_updates_busy
                        && state
                            .workspace
                            .rules_updated_at
                            .is_some_and(|at| now.saturating_sub(at) >= 86_400)
                        && !collect_installed_builtin_bindings(
                            &state.workspace.rule_choices(),
                            &state.saved_configs,
                        )
                        .is_empty();
                    (due, rules_due)
                };
                for id in due_ids {
                    let _ = self.refresh_subscription(id);
                }
                if rules_due {
                    let _ = self.trigger_builtin_rules_update();
                }
            }
        }
    }

    fn fetch_worker_loop(self: Arc<Self>) {
        loop {
            let job = {
                let (lock, cvar) = &*self.refresh;
                let mut guard = lock.lock().unwrap_or_else(|p| p.into_inner());
                loop {
                    if self.shutdown_flag.load(Ordering::SeqCst) {
                        return;
                    }
                    if let Some(job) = guard.pop_next() {
                        break job;
                    }
                    guard = cvar.wait(guard).unwrap_or_else(|p| p.into_inner());
                }
            };
            self.emit_refresh_state();

            let cached_payload = {
                let state = self.state.read().unwrap_or_else(|p| p.into_inner());
                state
                    .subscriptions
                    .iter()
                    .find(|s| s.id == job.id)
                    .and_then(|s| s.payload.clone())
            };

            // Perform network HTTP fetch completely lock-free!
            let (outcome, node_count) = fetch_validated_subscription(
                job.id,
                &job.url,
                &job.options,
                &job.cache,
                cached_payload.as_deref(),
                &self.parsed_sources,
            );

            let toast_to_emit: Option<(ToastSeverity, String)> = {
                let current_accepted = {
                    let state = self.state.read().unwrap_or_else(|p| p.into_inner());
                    let refresh = self.refresh.0.lock().unwrap_or_else(|p| p.into_inner());
                    accepts_result(
                        job.generation,
                        &job.url,
                        refresh.versions.get(&job.id),
                        state.subscriptions.iter().find(|s| s.id == job.id),
                    )
                };

                if !current_accepted {
                    None
                } else {
                    match outcome {
                        Ok(FetchOutcome::Fetched(result)) => {
                            let traffic = result.info.as_ref().map(|info| TrafficSnapshot {
                                upload: info.upload,
                                download: info.download,
                                total: info.total,
                                expire_at: info.expire,
                            });
                            let save_res = {
                                let store = lock_store(&self.store);
                                store
                                    .save_fetch_success_optional(
                                        job.id,
                                        &result.content,
                                        result.etag.as_deref(),
                                        result.last_modified.as_deref(),
                                        traffic.as_ref(),
                                        node_count,
                                    )
                                    .map(|()| {
                                        if let Some(hours) = result.update_interval_hours {
                                            let minutes =
                                                hours.saturating_mul(60).clamp(15, 10_080);
                                            let _ = store
                                                .set_subscription_refresh_minutes(job.id, minutes);
                                        }
                                        let _ = store.log_refresh(Some(job.id), true, None);
                                    })
                            };
                            match save_res {
                                Ok(()) => {
                                    self.refresh
                                        .0
                                        .lock()
                                        .unwrap_or_else(|p| p.into_inner())
                                        .record_success(job.id);
                                    if job.restore_deleted
                                        && let Ok(parsed) =
                                            self.parsed_sources.parse(job.id, &result.content)
                                    {
                                        let keys: Vec<String> = parsed
                                            .proxies
                                            .iter()
                                            .map(Proxy::identity_key)
                                            .collect();
                                        let mut state =
                                            self.state.write().unwrap_or_else(|p| p.into_inner());
                                        state
                                            .workspace
                                            .restore_deleted_node_keys(&self.store, &keys);
                                    }
                                    Some((
                                        ToastSeverity::Success,
                                        format!("{} 已更新，共 {node_count} 个节点", job.name),
                                    ))
                                }
                                Err(err) => Some((
                                    ToastSeverity::Error,
                                    format!("订阅保存失败，保留上次内容：{err}"),
                                )),
                            }
                        }
                        Ok(FetchOutcome::NotModified {
                            info,
                            etag,
                            last_modified,
                            update_interval_hours,
                        }) => {
                            let traffic = info.map(|info| TrafficSnapshot {
                                upload: info.upload,
                                download: info.download,
                                total: info.total,
                                expire_at: info.expire,
                            });
                            let save_res = {
                                let store = lock_store(&self.store);
                                store
                                    .save_fetch_not_modified(
                                        job.id,
                                        traffic.as_ref(),
                                        etag.as_deref(),
                                        last_modified.as_deref(),
                                    )
                                    .map(|()| {
                                        if let Some(hours) = update_interval_hours {
                                            let minutes =
                                                hours.saturating_mul(60).clamp(15, 10_080);
                                            let _ = store
                                                .set_subscription_refresh_minutes(job.id, minutes);
                                        }
                                        let _ = store.log_refresh(
                                            Some(job.id),
                                            true,
                                            Some("not modified"),
                                        );
                                    })
                            };
                            match save_res {
                                Ok(()) => {
                                    self.refresh
                                        .0
                                        .lock()
                                        .unwrap_or_else(|p| p.into_inner())
                                        .record_success(job.id);
                                    Some((
                                        ToastSeverity::Info,
                                        format!("{} 已是最新版本", job.name),
                                    ))
                                }
                                Err(err) => {
                                    Some((ToastSeverity::Error, format!("订阅状态保存失败：{err}")))
                                }
                            }
                        }
                        Err(message) => {
                            {
                                let store = lock_store(&self.store);
                                let _ = store.save_fetch_error(job.id, &message);
                                let _ = store.log_refresh(Some(job.id), false, Some(&message));
                            }
                            self.refresh
                                .0
                                .lock()
                                .unwrap_or_else(|p| p.into_inner())
                                .record_failure(job.id, swiftsub_store::now_ts());
                            Some((
                                ToastSeverity::Error,
                                format!("{} 更新失败：{message}", job.name),
                            ))
                        }
                    }
                }
            };

            {
                let (lock, cvar) = &*self.refresh;
                let mut guard = lock.lock().unwrap_or_else(|p| p.into_inner());
                guard.finish(job.id);
                cvar.notify_all();
            }

            if let Some((sev, msg)) = toast_to_emit {
                self.emit_toast(sev, msg);
            }
            self.emit_refresh_state();
            self.schedule_coalesced_reload();
        }
    }

    fn schedule_coalesced_reload(self: &Arc<Self>) {
        if self.reload_pending.swap(true, Ordering::SeqCst) {
            return;
        }
        let rt = Arc::clone(self);
        let _ = std::thread::Builder::new()
            .name("swiftsub-reload-debounce".into())
            .spawn(move || {
                std::thread::sleep(Duration::from_millis(150));
                rt.reload_pending.store(false, Ordering::SeqCst);
                if rt.shutdown_flag.load(Ordering::SeqCst) {
                    return;
                }
                let _ = rt.reload_subscriptions_and_rebuild();
            });
    }

    pub fn reload_subscriptions_and_rebuild(&self) -> Result<(), String> {
        let subscriptions = lock_store(&self.store)
            .list_subscriptions()
            .map_err(|e| e.to_string())?;
        self.parsed_sources.retain(&subscriptions);
        {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            state.subscriptions = subscriptions;
            let EngineState {
                workspace,
                subscriptions,
                ..
            } = &mut *state;
            workspace.rebuild_nodes(&self.store, subscriptions, &self.parsed_sources)?;
        }
        self.publish_profiles();
        self.emit_domain_changed(StateDomain::NodesAndSubscriptions);
        self.emit_domain_changed(StateDomain::GeneratorWorkspace);
        Ok(())
    }

    // -------------------------------------------------------------------------
    // Lifecycle
    // -------------------------------------------------------------------------

    /// Flushes client pull history, active saved editor draft, and workspace draft before exit.
    pub fn prepare_close(&self) -> Result<(), String> {
        let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
        let EngineState {
            pulls,
            server,
            workspace,
            saved_editor,
            ..
        } = &mut *state;
        if let Some(server) = server.as_ref() {
            pulls.persist_from_server(&self.store, server)?;
        }
        if let Some(editor) = saved_editor.as_ref() {
            let guard = lock_store(&self.store);
            editor.checkpoint(&guard)?;
        }
        workspace.checkpoint_draft(&self.store)?;
        Ok(())
    }

    /// Gracefully stops scheduler, fetch workers, publication worker, and HTTP server.
    pub fn shutdown(&self) {
        if self.shutdown_flag.swap(true, Ordering::SeqCst) {
            return;
        }
        self.update_cancel.store(true, Ordering::SeqCst);
        {
            let (lock, cvar) = &*self.scheduler_stop;
            *lock.lock().unwrap_or_else(|p| p.into_inner()) = true;
            cvar.notify_all();
        }
        {
            let (lock, cvar) = &*self.refresh;
            let _guard = lock.lock().unwrap_or_else(|p| p.into_inner());
            cvar.notify_all();
        }
        let handles: Vec<JoinHandle<()>> = {
            let mut list = self.threads.lock().unwrap_or_else(|p| p.into_inner());
            std::mem::take(&mut *list)
        };
        for handle in handles {
            let _ = handle.join();
        }
        self.publication.shutdown();
        let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
        if let Some(mut server) = state.server.take() {
            server.stop();
        }
    }

    // -------------------------------------------------------------------------
    // Domain 1: Settings, Backup/Restore, Mihomo, Updates, DNS & Rule Sources
    // -------------------------------------------------------------------------

    pub fn get_app_settings(&self) -> AppSettings {
        self.state
            .read()
            .unwrap_or_else(|p| p.into_inner())
            .settings
            .clone()
    }

    pub fn set_theme_mode(&self, mode: AppThemeMode) -> Result<(), String> {
        lock_store(&self.store)
            .set_setting("theme", mode.as_str())
            .map_err(|e| e.to_string())?;
        self.state
            .write()
            .unwrap_or_else(|p| p.into_inner())
            .settings
            .theme_mode = mode;
        self.emit_domain_changed(StateDomain::Settings);
        Ok(())
    }

    pub fn set_close_to_tray(&self, enabled: bool) -> Result<(), String> {
        lock_store(&self.store)
            .set_setting("close_to_tray", if enabled { "true" } else { "false" })
            .map_err(|e| e.to_string())?;
        self.state
            .write()
            .unwrap_or_else(|p| p.into_inner())
            .settings
            .close_to_tray = enabled;
        self.emit_domain_changed(StateDomain::Settings);
        Ok(())
    }

    pub fn set_auto_start(&self, enabled: bool) -> Result<(), String> {
        let exe = self
            .state
            .read()
            .unwrap_or_else(|p| p.into_inner())
            .exe_path
            .clone();
        platform::set_auto_start_for_exe(enabled, Some(&exe))?;
        self.state
            .write()
            .unwrap_or_else(|p| p.into_inner())
            .settings
            .auto_start = enabled;
        self.emit_domain_changed(StateDomain::Settings);
        Ok(())
    }

    pub fn set_fetch_proxy(
        &self,
        mode: FetchProxyMode,
        custom_url: Option<String>,
    ) -> Result<(), String> {
        let validated_url = if mode == FetchProxyMode::Custom {
            let raw = custom_url.as_deref().unwrap_or_default();
            Some(validate_proxy_url(raw)?)
        } else {
            custom_url.map(|s| s.trim().to_string())
        };
        {
            let store = lock_store(&self.store);
            store
                .set_setting("fetch_proxy_mode", mode.as_str())
                .map_err(|e| e.to_string())?;
            if let Some(ref url) = validated_url {
                store
                    .set_setting("fetch_proxy_url", url)
                    .map_err(|e| e.to_string())?;
            }
        }
        {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            state.settings.fetch_proxy_mode = mode;
            if let Some(url) = validated_url {
                state.settings.fetch_proxy_url = url;
            }
        }
        self.emit_domain_changed(StateDomain::Settings);
        Ok(())
    }

    pub fn set_mihomo_binary_path(&self, path: Option<String>) -> Result<(), String> {
        let resolved = match path.map(|s| s.trim().to_string()).filter(|s| !s.is_empty()) {
            Some(p) => {
                let pb = PathBuf::from(&p);
                if !pb.is_file() {
                    return Err(format!("找不到 Mihomo 内核文件：{p}"));
                }
                lock_store(&self.store)
                    .set_setting("mihomo_binary_path", &p)
                    .map_err(|e| e.to_string())?;
                Some(pb)
            }
            None => {
                lock_store(&self.store)
                    .set_setting("mihomo_binary_path", "")
                    .map_err(|e| e.to_string())?;
                platform::detect_mihomo_binary()
            }
        };
        self.state
            .write()
            .unwrap_or_else(|p| p.into_inner())
            .settings
            .mihomo_binary_path = resolved;
        self.emit_domain_changed(StateDomain::Settings);
        Ok(())
    }

    pub fn run_mihomo_check(self: &Arc<Self>, yaml: String) -> Result<(), String> {
        if yaml.trim().is_empty() {
            return Err("当前没有可校验的 YAML 内容".into());
        }
        let binary = {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            if state.mihomo_checking {
                return Err("内核校验正在进行中，请稍候".into());
            }
            let bin = match &state.settings.mihomo_binary_path {
                Some(p) if p.is_file() => p.clone(),
                _ => match platform::detect_mihomo_binary() {
                    Some(p) => {
                        state.settings.mihomo_binary_path = Some(p.clone());
                        p
                    }
                    None => {
                        return Err(
                            "未自动检测到本地 Mihomo / Clash Verge 内核，请在设置中指定 mihomo.exe"
                                .into(),
                        );
                    }
                },
            };
            state.mihomo_checking = true;
            bin
        };
        let rt = Arc::clone(self);
        std::thread::Builder::new()
            .name("swiftsub-mihomo-check".into())
            .spawn(move || {
                let res = platform::run_mihomo_check(&binary, &yaml);
                rt.state
                    .write()
                    .unwrap_or_else(|p| p.into_inner())
                    .mihomo_checking = false;
                match res {
                    Ok(summary) => rt.emit(EngineEvent::MihomoCheckFinished { ok: true, summary }),
                    Err(summary) => {
                        rt.emit(EngineEvent::MihomoCheckFinished { ok: false, summary })
                    }
                }
            })
            .map_err(|e| e.to_string())?;
        Ok(())
    }

    pub fn set_update_mirror(&self, mirror_url: String) -> Result<String, String> {
        let validated = validate_update_mirror_url(&mirror_url)?;
        lock_store(&self.store)
            .set_setting("update_mirror_url", &validated)
            .map_err(|e| e.to_string())?;
        self.state
            .write()
            .unwrap_or_else(|p| p.into_inner())
            .settings
            .update_mirror_url = validated.clone();
        self.emit_domain_changed(StateDomain::Settings);
        Ok(validated)
    }

    pub fn check_for_updates(self: &Arc<Self>) -> Result<(), String> {
        let (repo, version, mirror_url, fetch_opts) = {
            let state = self.state.read().unwrap_or_else(|p| p.into_inner());
            (
                state.settings.update_repo.clone(),
                state.app_version.clone(),
                state.settings.update_mirror_url.clone(),
                state.settings.fetch_options(),
            )
        };
        let rt = Arc::clone(self);
        std::thread::Builder::new()
            .name("swiftsub-update-check".into())
            .spawn(move || {
                let mirror = (!mirror_url.trim().is_empty()).then_some(mirror_url.as_str());
                match check_github_release_with_mirror(&repo, &version, mirror, &fetch_opts) {
                    Ok(info) => rt.emit(EngineEvent::UpdateCheckFinished {
                        current_version: version,
                        result: Some(info),
                        error: None,
                    }),
                    Err(err) => rt.emit(EngineEvent::UpdateCheckFinished {
                        current_version: version,
                        result: None,
                        error: Some(err),
                    }),
                }
            })
            .map_err(|e| e.to_string())?;
        Ok(())
    }

    pub fn cancel_app_update_download(&self) {
        self.update_cancel.store(true, Ordering::SeqCst);
    }

    pub fn download_app_update(
        self: &Arc<Self>,
        download_url: String,
        asset_name: String,
        sha256_url: Option<String>,
    ) -> Result<(), String> {
        const MAX_UPDATE_BYTES: u64 = 256 * 1024 * 1024;

        let trimmed_url = download_url.trim().to_string();
        let parsed_url = url::Url::parse(&trimmed_url).map_err(|_| "更新下载地址格式无效")?;
        if !matches!(parsed_url.scheme(), "http" | "https") || parsed_url.host_str().is_none() {
            return Err("更新下载地址必须是有效的 http/https URL".into());
        }

        let safe_name = sanitize_update_asset_name(&asset_name, &trimmed_url)?;

        let (updates_dir, mirror_url, mut fetch_opts) = {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            if state.update_downloading {
                return Err("更新安装包正在下载中，请稍候".into());
            }
            state.update_downloading = true;
            let mut opts = state.settings.fetch_options();
            opts.user_agent = format!("SwiftSub/{}", state.app_version);
            (
                state.settings.data_dir.join("updates"),
                state.settings.update_mirror_url.clone(),
                opts,
            )
        };
        fetch_opts.timeout = Duration::from_secs(600);

        if let Err(err) = std::fs::create_dir_all(&updates_dir) {
            self.state
                .write()
                .unwrap_or_else(|p| p.into_inner())
                .update_downloading = false;
            return Err(format!("无法创建更新缓存目录：{err}"));
        }

        self.update_cancel.store(false, Ordering::SeqCst);
        let rt = Arc::clone(self);
        let spawn_res = std::thread::Builder::new()
            .name("swiftsub-update-download".into())
            .spawn(move || {
                struct DownloadGuard(Arc<EngineRuntime>);
                impl Drop for DownloadGuard {
                    fn drop(&mut self) {
                        self.0
                            .state
                            .write()
                            .unwrap_or_else(|p| p.into_inner())
                            .update_downloading = false;
                    }
                }
                let _guard = DownloadGuard(Arc::clone(&rt));

                let final_path = updates_dir.join(&safe_name);
                let part_path = updates_dir.join(format!("{safe_name}.part"));
                let _ = std::fs::remove_file(&part_path);

                let mut candidate_urls: Vec<(bool, String)> = Vec::new();
                let mirror_opt = (!mirror_url.trim().is_empty()).then_some(mirror_url.as_str());
                if let Some(m) = mirror_opt {
                    candidate_urls.push((true, apply_github_mirror(&trimmed_url, Some(m))));
                }
                candidate_urls.push((false, trimmed_url.clone()));

                let mut downloaded_size: Option<u64> = None;
                let mut last_err = String::new();

                for (idx, (is_mirror, url)) in candidate_urls.iter().enumerate() {
                    if rt.update_cancel.load(Ordering::Relaxed) {
                        let _ = std::fs::remove_file(&part_path);
                        rt.emit(EngineEvent::UpdateDownloadProgress {
                            stage: UpdateDownloadStage::Cancelled,
                            downloaded_bytes: 0,
                            total_bytes: None,
                            speed_bytes_per_sec: 0,
                            installer_path: None,
                            sha256_verified: false,
                            message: "已取消更新下载".into(),
                        });
                        return;
                    }

                    let source_label = if *is_mirror {
                        "镜像源"
                    } else if idx > 0 {
                        "官方源（镜像回退）"
                    } else {
                        "官方源"
                    };

                    rt.emit(EngineEvent::UpdateDownloadProgress {
                        stage: UpdateDownloadStage::Downloading,
                        downloaded_bytes: 0,
                        total_bytes: None,
                        speed_bytes_per_sec: 0,
                        installer_path: None,
                        sha256_verified: false,
                        message: format!("正在通过{source_label}连接下载…"),
                    });

                    let start_time = Instant::now();
                    let mut last_emit = Instant::now()
                        .checked_sub(Duration::from_millis(200))
                        .unwrap_or_else(Instant::now);
                    let rt_prog = Arc::clone(&rt);
                    let res = download_file_streaming(
                        url,
                        &part_path,
                        &fetch_opts,
                        MAX_UPDATE_BYTES,
                        &rt.update_cancel,
                        |downloaded, total| {
                            if last_emit.elapsed() >= Duration::from_millis(120)
                                || total.is_some_and(|t| downloaded >= t)
                            {
                                last_emit = Instant::now();
                                let elapsed = start_time.elapsed().as_secs_f64().max(0.05);
                                let speed = (downloaded as f64 / elapsed) as u64;
                                rt_prog.emit(EngineEvent::UpdateDownloadProgress {
                                    stage: UpdateDownloadStage::Downloading,
                                    downloaded_bytes: downloaded,
                                    total_bytes: total,
                                    speed_bytes_per_sec: speed,
                                    installer_path: None,
                                    sha256_verified: false,
                                    message: format!("正在通过{source_label}下载安装包…"),
                                });
                            }
                        },
                    );

                    match res {
                        Ok(bytes) => {
                            if safe_name.to_ascii_lowercase().ends_with(".exe")
                                && !file_has_mz_header(&part_path)
                            {
                                let _ = std::fs::remove_file(&part_path);
                                last_err = format!(
                                    "{source_label}返回的文件不是有效的 Windows 安装程序（可能是镜像错误页）"
                                );
                                continue;
                            }
                            downloaded_size = Some(bytes);
                            break;
                        }
                        Err(err) => {
                            let _ = std::fs::remove_file(&part_path);
                            if rt.update_cancel.load(Ordering::Relaxed) {
                                rt.emit(EngineEvent::UpdateDownloadProgress {
                                    stage: UpdateDownloadStage::Cancelled,
                                    downloaded_bytes: 0,
                                    total_bytes: None,
                                    speed_bytes_per_sec: 0,
                                    installer_path: None,
                                    sha256_verified: false,
                                    message: "已取消更新下载".into(),
                                });
                                return;
                            }
                            last_err = err;
                        }
                    }
                }

                let Some(total_written) = downloaded_size else {
                    rt.emit(EngineEvent::UpdateDownloadProgress {
                        stage: UpdateDownloadStage::Failed,
                        downloaded_bytes: 0,
                        total_bytes: None,
                        speed_bytes_per_sec: 0,
                        installer_path: None,
                        sha256_verified: false,
                        message: format!("下载更新失败：{last_err}"),
                    });
                    return;
                };

                rt.emit(EngineEvent::UpdateDownloadProgress {
                    stage: UpdateDownloadStage::Verifying,
                    downloaded_bytes: total_written,
                    total_bytes: Some(total_written),
                    speed_bytes_per_sec: 0,
                    installer_path: None,
                    sha256_verified: false,
                    message: "下载完成，正在校验安装包完整性…".into(),
                });

                let mut sha256_verified = false;
                if let Some(ref sha_url) = sha256_url
                    && !sha_url.trim().is_empty()
                {
                    let mut sha_opts = fetch_opts.clone();
                    sha_opts.timeout = Duration::from_secs(15);
                    let mut sha_candidates = vec![sha_url.trim().to_string()];
                    if let Some(m) = mirror_opt {
                        sha_candidates.push(apply_github_mirror(sha_url.trim(), Some(m)));
                    }
                    let mut expected_hash: Option<String> = None;
                    for u in &sha_candidates {
                        if let Ok(text) = fetch_text_bounded(u, 64 * 1024, &sha_opts)
                            && let Some((hash, _)) = parse_sha256sums(&text)
                                .into_iter()
                                .find(|(_, name)| name.eq_ignore_ascii_case(&safe_name))
                        {
                            expected_hash = Some(hash);
                            break;
                        }
                    }

                    if let Some(expected) = expected_hash {
                        match compute_file_sha256(&part_path) {
                            Ok(actual) if actual.eq_ignore_ascii_case(&expected) => {
                                sha256_verified = true;
                            }
                            Ok(actual) => {
                                let _ = std::fs::remove_file(&part_path);
                                rt.emit(EngineEvent::UpdateDownloadProgress {
                                    stage: UpdateDownloadStage::Failed,
                                    downloaded_bytes: 0,
                                    total_bytes: None,
                                    speed_bytes_per_sec: 0,
                                    installer_path: None,
                                    sha256_verified: false,
                                    message: format!(
                                        "安装包 SHA-256 校验失败（期望 {}…，实际 {}…），已删除损坏文件",
                                        &expected[..12.min(expected.len())],
                                        &actual[..12.min(actual.len())]
                                    ),
                                });
                                return;
                            }
                            Err(err) => {
                                let _ = std::fs::remove_file(&part_path);
                                rt.emit(EngineEvent::UpdateDownloadProgress {
                                    stage: UpdateDownloadStage::Failed,
                                    downloaded_bytes: 0,
                                    total_bytes: None,
                                    speed_bytes_per_sec: 0,
                                    installer_path: None,
                                    sha256_verified: false,
                                    message: format!("计算安装包校验值失败：{err}"),
                                });
                                return;
                            }
                        }
                    }
                }

                let _ = std::fs::remove_file(&final_path);
                if let Err(err) = std::fs::rename(&part_path, &final_path) {
                    let _ = std::fs::remove_file(&part_path);
                    rt.emit(EngineEvent::UpdateDownloadProgress {
                        stage: UpdateDownloadStage::Failed,
                        downloaded_bytes: 0,
                        total_bytes: None,
                        speed_bytes_per_sec: 0,
                        installer_path: None,
                        sha256_verified: false,
                        message: format!("保存安装包失败：{err}"),
                    });
                    return;
                }

                let msg = if sha256_verified {
                    format!("安装包 {safe_name} 已下载并完成 SHA-256 校验，可立即安装")
                } else {
                    format!("安装包 {safe_name} 已下载完成，可立即安装")
                };
                rt.emit(EngineEvent::UpdateDownloadProgress {
                    stage: UpdateDownloadStage::Ready,
                    downloaded_bytes: total_written,
                    total_bytes: Some(total_written),
                    speed_bytes_per_sec: 0,
                    installer_path: Some(final_path.display().to_string()),
                    sha256_verified,
                    message: msg,
                });
            });

        if let Err(err) = spawn_res {
            self.state
                .write()
                .unwrap_or_else(|p| p.into_inner())
                .update_downloading = false;
            return Err(format!("无法启动更新下载线程：{err}"));
        }
        Ok(())
    }

    pub fn export_backup(&self, dest_path: &Path, passphrase: Option<&str>) -> Result<(), String> {
        let store = lock_store(&self.store);
        backup::export_backup(&store, dest_path, passphrase)
    }

    pub fn inspect_backup(
        &self,
        src_path: &Path,
        passphrase: Option<&str>,
    ) -> Result<BackupPreview, String> {
        backup::inspect_backup(src_path, passphrase)
    }

    pub fn stage_backup_restore(
        &self,
        src_path: &Path,
        passphrase: Option<&str>,
    ) -> Result<BackupPreview, String> {
        let data_dir = self
            .state
            .read()
            .unwrap_or_else(|p| p.into_inner())
            .settings
            .data_dir
            .clone();
        let preview = backup::stage_backup_restore(&data_dir, src_path, passphrase)?;
        self.state
            .write()
            .unwrap_or_else(|p| p.into_inner())
            .settings
            .backup_restore_pending = true;
        self.emit_domain_changed(StateDomain::Settings);
        Ok(preview)
    }

    pub fn get_generation_defaults(&self) -> (GenerationDefaults, String, Option<i64>) {
        let state = self.state.read().unwrap_or_else(|p| p.into_inner());
        let defaults = state
            .workspace
            .global_defaults
            .clone()
            .unwrap_or_else(|| GenerationDefaults::from_options(&state.workspace.options));
        (
            defaults,
            state.workspace.options.rule_provider_base_url.clone(),
            state.workspace.rules_updated_at,
        )
    }

    pub fn save_generation_defaults(
        &self,
        defaults: GenerationDefaults,
    ) -> Result<GenerationDefaults, String> {
        defaults.validate()?;
        let json = serde_json::to_string(&defaults).map_err(|e| e.to_string())?;
        lock_store(&self.store)
            .set_setting("generation_defaults", &json)
            .map_err(|e| e.to_string())?;
        {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            state.workspace.global_defaults = Some(defaults.clone());
            defaults.apply(&mut state.workspace.options);
            let _ = state.workspace.regenerate(&self.store);
        }
        self.publish_profiles();
        self.emit_domain_changed(StateDomain::Settings);
        self.emit_domain_changed(StateDomain::GeneratorWorkspace);
        Ok(defaults)
    }

    pub fn convert_dns_form_to_yaml(&self, form: &DnsFormState) -> Result<String, String> {
        form.to_yaml()
    }

    pub fn convert_dns_yaml_to_form(&self, yaml: &str) -> Result<DnsFormState, String> {
        DnsFormState::from_yaml(yaml)
    }

    pub fn save_rule_provider_mirror(&self, base_url: String) -> Result<String, String> {
        let trimmed = base_url.trim().trim_end_matches('/').to_string();
        let parsed = url::Url::parse(&trimmed).map_err(|_| "规则镜像地址格式无效")?;
        if !matches!(parsed.scheme(), "http" | "https") || parsed.host_str().is_none() {
            return Err("规则镜像地址必须是有效的 http/https URL".into());
        }
        lock_store(&self.store)
            .set_setting("rule_provider_base_url", &trimmed)
            .map_err(|e| e.to_string())?;
        {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            state.workspace.options.rule_provider_base_url = trimmed.clone();
            for binding in &mut state.workspace.custom_rule_sets {
                crate::rule_catalog::refresh_binding_url(binding, &trimmed);
            }
            let _ = state.workspace.regenerate(&self.store);
        }
        self.publish_profiles();
        self.emit_domain_changed(StateDomain::Settings);
        self.emit_domain_changed(StateDomain::GeneratorWorkspace);
        Ok(trimmed)
    }

    pub fn trigger_builtin_rules_update(self: &Arc<Self>) -> Result<(), String> {
        let (bindings, fetch_opts) = {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            if state.rule_updates_busy {
                return Err("内置规则正在更新中".into());
            }
            let choices = state.workspace.rule_choices();
            let mut bindings = collect_installed_builtin_bindings(&choices, &state.saved_configs);
            if bindings.is_empty() {
                bindings = choices
                    .into_iter()
                    .filter(|c| c.source == "内置规则")
                    .map(|c| c.binding)
                    .collect();
            }
            state.rule_updates_busy = true;
            (bindings, state.settings.fetch_options())
        };
        let rt = Arc::clone(self);
        std::thread::Builder::new()
            .name("swiftsub-builtin-rules".into())
            .spawn(move || {
                let mut updated = Vec::new();
                let mut errors = Vec::new();
                for (key, result) in fetch_many(bindings, &fetch_opts) {
                    let saved = result.and_then(|payload| {
                        let store = lock_store(&rt.store);
                        save_cache(&store, &key, payload)
                    });
                    match saved {
                        Ok(cache) => updated.push((key, cache)),
                        Err(err) => errors.push(err),
                    }
                }
                let updated_at = if errors.is_empty() && !updated.is_empty() {
                    let now = swiftsub_store::now_ts();
                    let _ = lock_store(&rt.store)
                        .set_setting("builtin-rules-updated-at", &now.to_string());
                    Some(now)
                } else {
                    None
                };
                let count = updated.len();
                {
                    let mut state = rt.state.write().unwrap_or_else(|p| p.into_inner());
                    state.rule_updates_busy = false;
                    for (key, cache) in updated {
                        state
                            .workspace
                            .rule_cache_times
                            .insert(key.clone(), cache.updated_at);
                        state
                            .workspace
                            .rule_content_cache
                            .insert(key, cache.payload);
                    }
                    if let Some(ts) = updated_at {
                        state.workspace.rules_updated_at = Some(ts);
                    }
                }
                if errors.is_empty() {
                    rt.emit(EngineEvent::BuiltinRulesUpdateFinished {
                        ok: true,
                        updated_at,
                        message: format!("已更新 {count} 个内置规则集"),
                    });
                } else {
                    rt.emit(EngineEvent::BuiltinRulesUpdateFinished {
                        ok: false,
                        updated_at,
                        message: format!(
                            "已更新 {count} 个规则集，{} 个未完成；保留原有内容。{}",
                            errors.len(),
                            errors[0]
                        ),
                    });
                }
                rt.emit_domain_changed(StateDomain::Settings);
            })
            .map_err(|e| e.to_string())?;
        Ok(())
    }

    // -------------------------------------------------------------------------
    // Domain 2: Subscriptions & Nodes
    // -------------------------------------------------------------------------

    pub fn add_subscription_or_nodes(
        self: &Arc<Self>,
        raw_text: &str,
        custom_name: Option<String>,
    ) -> Result<AddSourceResult, String> {
        let trimmed = raw_text.trim();
        if trimmed.is_empty() {
            return Err("请输入订阅链接、节点链接或 Clash YAML".into());
        }
        let lines: Vec<&str> = trimmed
            .lines()
            .map(str::trim)
            .filter(|l| !l.is_empty() && !l.starts_with('#'))
            .collect();
        let all_http = !lines.is_empty()
            && !looks_like_clash_yaml(trimmed)
            && lines
                .iter()
                .all(|l| l.starts_with("http://") || l.starts_with("https://"));

        if all_http {
            let mut added_subs = 0u32;
            let mut enqueue_ids = Vec::new();
            let fetch_opts = self
                .state
                .read()
                .unwrap_or_else(|p| p.into_inner())
                .settings
                .fetch_options();
            for (idx, url) in lines.iter().enumerate() {
                let name = if idx == 0
                    && let Some(ref custom) = custom_name
                    && !custom.trim().is_empty()
                {
                    custom.trim().to_string()
                } else {
                    default_subscription_name(url)
                };
                let existing_id = {
                    let state = self.state.read().unwrap_or_else(|p| p.into_inner());
                    state
                        .subscriptions
                        .iter()
                        .find(|s| s.url.as_deref() == Some(*url))
                        .map(|s| s.id)
                };
                let id = if let Some(id) = existing_id {
                    id
                } else {
                    let id = lock_store(&self.store)
                        .add_subscription(&NewSubscription::url(&name, *url))
                        .map_err(|e| e.to_string())?;
                    added_subs += 1;
                    id
                };
                enqueue_ids.push((id, (*url).to_string(), name));
            }
            self.reload_subscriptions_and_rebuild()?;
            for (id, url, name) in enqueue_ids {
                self.enqueue_fetch(FetchRequest {
                    id,
                    url,
                    name,
                    cache: CacheValidators::default(),
                    options: fetch_opts.clone(),
                    restore_deleted: true,
                });
            }
            return Ok(AddSourceResult {
                added_subscriptions: added_subs,
                added_nodes: 0,
                duplicate_nodes: 0,
                summary: format!("已添加 {added_subs} 条订阅并开始后台拉取"),
            });
        }

        // Direct nodes / Base64 / Clash YAML extraction into manual subscription.
        let parsed = parse_content(trimmed).map_err(|e| format!("节点解析失败：{e}"))?;
        if parsed.proxies.is_empty() {
            return Err("未解析出有效节点".into());
        }
        let (added, duplicates) = {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            let manual_id = {
                let store = lock_store(&self.store);
                let existing = store
                    .get_setting("manual_subscription_id")
                    .ok()
                    .flatten()
                    .and_then(|s| s.parse::<i64>().ok())
                    .filter(|id| state.subscriptions.iter().any(|s| s.id == *id));
                match existing {
                    Some(id) => id,
                    None => {
                        let id = store
                            .add_subscription(&NewSubscription::manual(
                                "手动节点",
                                SubscriptionKind::Links,
                                "",
                            ))
                            .map_err(|e| e.to_string())?;
                        store
                            .set_setting("manual_subscription_id", &id.to_string())
                            .map_err(|e| e.to_string())?;
                        id
                    }
                }
            };
            let existing_payload = state
                .subscriptions
                .iter()
                .find(|s| s.id == manual_id)
                .and_then(|s| s.payload.clone());
            let visible_keys: HashSet<String> = state
                .workspace
                .nodes
                .iter()
                .map(|n| n.proxy.identity_key())
                .collect();
            let (merged_yaml, added, duplicates, total) = merge_manual_proxies_restoring_deleted(
                existing_payload.as_deref(),
                parsed.proxies,
                &mut state.workspace.deleted_nodes,
                &visible_keys,
            )?;
            let store = lock_store(&self.store);
            store
                .save_fetch_success(
                    manual_id,
                    &merged_yaml,
                    None,
                    None,
                    &TrafficSnapshot::default(),
                    total,
                )
                .map_err(|e| e.to_string())?;
            store
                .set_setting(
                    "deleted_nodes",
                    &serde_json::to_string(&state.workspace.deleted_nodes).unwrap_or_default(),
                )
                .map_err(|e| e.to_string())?;
            (added as u32, duplicates as u32)
        };
        self.reload_subscriptions_and_rebuild()?;
        Ok(AddSourceResult {
            added_subscriptions: 0,
            added_nodes: added,
            duplicate_nodes: duplicates,
            summary: if duplicates > 0 {
                format!("已导入 {added} 个节点（跳过 {duplicates} 个重复节点）")
            } else {
                format!("已导入 {added} 个节点")
            },
        })
    }

    fn enqueue_fetch(&self, request: FetchRequest) -> bool {
        let queued = {
            let (lock, cvar) = &*self.refresh;
            let mut guard = lock.lock().unwrap_or_else(|p| p.into_inner());
            let ok = guard.enqueue(request);
            if ok {
                cvar.notify_one();
            }
            ok
        };
        if queued {
            self.emit_refresh_state();
        }
        queued
    }

    pub fn refresh_subscription(&self, sub_id: i64) -> Result<(), String> {
        let req = {
            let state = self.state.read().unwrap_or_else(|p| p.into_inner());
            let sub = state
                .subscriptions
                .iter()
                .find(|s| s.id == sub_id)
                .ok_or("找不到指定订阅")?;
            let url = sub.url.clone().ok_or("该订阅没有远程地址，无需刷新")?;
            let mut options = state.settings.fetch_options();
            if let Some(ua) = &sub.user_agent {
                options.user_agent = ua.clone();
            }
            FetchRequest {
                id: sub_id,
                url,
                name: sub.name.clone(),
                cache: CacheValidators {
                    etag: sub.etag.clone(),
                    last_modified: sub.last_modified.clone(),
                },
                options,
                restore_deleted: false,
            }
        };
        self.enqueue_fetch(req);
        Ok(())
    }

    pub fn refresh_all_subscriptions(&self) -> Result<u32, String> {
        let ids: Vec<i64> = {
            let state = self.state.read().unwrap_or_else(|p| p.into_inner());
            state
                .subscriptions
                .iter()
                .filter(|s| s.enabled && s.url.is_some())
                .map(|s| s.id)
                .collect()
        };
        let mut count = 0u32;
        for id in ids {
            if self.refresh_subscription(id).is_ok() {
                count += 1;
            }
        }
        Ok(count)
    }

    pub fn delete_subscription(&self, sub_id: i64) -> Result<(), String> {
        let (sub_name, keys_to_clean) = {
            let state = self.state.read().unwrap_or_else(|p| p.into_inner());
            let sub = state
                .subscriptions
                .iter()
                .find(|s| s.id == sub_id)
                .cloned()
                .ok_or("找不到指定订阅")?;
            let other_keys: HashSet<String> = state
                .subscriptions
                .iter()
                .filter(|o| o.id != sub_id)
                .filter_map(|o| {
                    o.payload
                        .as_deref()
                        .and_then(|p| self.parsed_sources.parse(o.id, p).ok())
                })
                .flat_map(|parsed| parsed.proxies.into_iter().map(|p| p.identity_key()))
                .collect();
            let keys: Vec<String> = sub
                .payload
                .as_deref()
                .and_then(|p| self.parsed_sources.parse(sub_id, p).ok())
                .map(|parsed| {
                    parsed
                        .proxies
                        .iter()
                        .map(Proxy::identity_key)
                        .filter(|k| !other_keys.contains(k))
                        .collect()
                })
                .unwrap_or_default();
            (sub.name, keys)
        };
        lock_store(&self.store)
            .delete_subscription(sub_id)
            .map_err(|e| format!("删除订阅失败：{e}"))?;
        {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            state
                .workspace
                .restore_deleted_node_keys(&self.store, &keys_to_clean);
            for key in &keys_to_clean {
                state.workspace.disabled_nodes.remove(key);
                state.workspace.node_order.retain(|k| k != key);
            }
            if let Some(ids) = &mut state.workspace.profile_membership {
                ids.remove(&sub_id);
            }
        }
        self.refresh
            .0
            .lock()
            .unwrap_or_else(|p| p.into_inner())
            .remove_subscription(sub_id);
        self.reload_subscriptions_and_rebuild()?;
        self.emit_toast(ToastSeverity::Info, format!("已删除订阅「{sub_name}」"));
        Ok(())
    }

    pub fn list_refresh_logs(&self, limit: u32) -> Result<Vec<RefreshLog>, String> {
        lock_store(&self.store)
            .recent_refresh_logs(limit)
            .map_err(|e| e.to_string())
    }

    pub fn delete_node(&self, node_key: &str) -> Result<(), String> {
        let manual_updated = {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            let node = state
                .workspace
                .nodes
                .iter()
                .find(|n| n.source_key == node_key)
                .cloned()
                .ok_or("找不到指定节点")?;
            let id_key = node.proxy.identity_key();
            let manual_id = lock_store(&self.store)
                .get_setting("manual_subscription_id")
                .ok()
                .flatten()
                .and_then(|s| s.parse::<i64>().ok());
            let mut removed_from_manual = false;
            if let Some(mid) = manual_id
                && node.source_id == mid.to_string()
            {
                let payload = state
                    .subscriptions
                    .iter()
                    .find(|s| s.id == mid)
                    .and_then(|s| s.payload.as_deref());
                if let Some((updated, count)) = remove_manual_proxy_from_payload(
                    payload,
                    &id_key,
                    &state.workspace.deleted_nodes,
                )? {
                    lock_store(&self.store)
                        .save_fetch_success(
                            mid,
                            &updated,
                            None,
                            None,
                            &TrafficSnapshot::default(),
                            count,
                        )
                        .map_err(|e| e.to_string())?;
                    removed_from_manual = true;
                }
            }
            if !removed_from_manual {
                state
                    .workspace
                    .deleted_nodes
                    .insert(node.source_key.clone());
                let _ = lock_store(&self.store).set_setting(
                    "deleted_nodes",
                    &serde_json::to_string(&state.workspace.deleted_nodes).unwrap_or_default(),
                );
            }
            state.workspace.disabled_nodes.remove(&node.source_key);
            state.workspace.node_order.retain(|k| k != &node.source_key);
            let removed_name = node.name().to_string();
            for group in &mut state.workspace.policy_groups {
                group.excluded_members.retain(|m| m != &removed_name);
                group.members.retain(|m| m != &removed_name);
                if !group.include_all_nodes
                    && group.members.is_empty()
                    && !group.disabled
                    && !group.removed
                {
                    group.members.push("DIRECT".into());
                }
            }
            removed_from_manual
        };
        if manual_updated {
            self.reload_subscriptions_and_rebuild()?;
        } else {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            let EngineState {
                workspace,
                subscriptions,
                ..
            } = &mut *state;
            workspace.rebuild_nodes(&self.store, subscriptions, &self.parsed_sources)?;
            drop(state);
            self.publish_profiles();
            self.emit_domain_changed(StateDomain::NodesAndSubscriptions);
            self.emit_domain_changed(StateDomain::GeneratorWorkspace);
        }
        Ok(())
    }

    pub fn mutate_workspace<T, F>(&self, domain: StateDomain, f: F) -> Result<T, String>
    where
        F: FnOnce(&mut WorkspaceSession, &Mutex<Store>) -> Result<T, String>,
    {
        let res = {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            f(&mut state.workspace, &self.store)?
        };
        self.publish_profiles();
        self.emit_domain_changed(domain);
        Ok(res)
    }

    pub fn toggle_node_enabled(&self, node_key: &str, enabled: bool) -> Result<(), String> {
        self.mutate_workspace(StateDomain::NodesAndSubscriptions, |ws, store| {
            ws.toggle_node_enabled(store, node_key, enabled)
        })
    }

    pub fn batch_toggle_nodes(
        &self,
        node_keys: &[String],
        mode: BatchToggleMode,
    ) -> Result<u32, String> {
        self.mutate_workspace(StateDomain::NodesAndSubscriptions, |ws, store| {
            ws.batch_toggle_nodes(store, node_keys, mode)
        })
    }

    pub fn batch_rename_nodes(&self, input: &BatchRenameInput) -> Result<u32, String> {
        self.mutate_workspace(StateDomain::NodesAndSubscriptions, |ws, store| {
            ws.batch_rename_nodes(store, input)
        })
    }

    pub fn save_node_edit(
        &self,
        node_key: &str,
        new_name: &str,
        proxy_yaml: &str,
    ) -> Result<(), String> {
        self.mutate_workspace(StateDomain::NodesAndSubscriptions, |ws, store| {
            ws.save_node_edit(store, node_key, new_name, proxy_yaml)
        })
    }

    pub fn reorder_workspace_node(&self, from_key: &str, to_key: &str) -> Result<(), String> {
        self.mutate_workspace(StateDomain::NodesAndSubscriptions, |ws, store| {
            ws.reorder_node(store, from_key, to_key)
        })
    }

    pub fn create_policy_group(&self, name: &str, kind: GroupKind) -> Result<String, String> {
        self.mutate_workspace(StateDomain::GeneratorWorkspace, |ws, store| {
            ws.create_policy_group(store, name, kind)
        })
    }

    pub fn update_policy_group_settings(
        &self,
        input: UpdatePolicyGroupInput,
    ) -> Result<(), String> {
        self.mutate_workspace(StateDomain::GeneratorWorkspace, |ws, store| {
            ws.update_policy_group_settings(store, input)
        })
    }

    pub fn upsert_filter_group(&self, input: UpsertFilterGroupInput) -> Result<(), String> {
        self.mutate_workspace(StateDomain::GeneratorWorkspace, |ws, store| {
            ws.upsert_filter_group(store, input)
        })
    }

    pub fn upsert_chain(&self, input: UpsertChainInput) -> Result<(), String> {
        self.mutate_workspace(StateDomain::GeneratorWorkspace, |ws, store| {
            ws.upsert_chain(store, input)
        })
    }

    pub fn request_rule_content(
        self: &Arc<Self>,
        rule_id: String,
        force_refresh: bool,
    ) -> Result<u64, String> {
        let (request_id, binding, local_override, cached, fetch_opts) = {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            let choice = state
                .workspace
                .rule_choices()
                .into_iter()
                .find(|c| c.binding.id == rule_id)
                .ok_or("找不到指定规则集")?;
            state.rule_content_request_seq += 1;
            let req_id = state.rule_content_request_seq;
            let key = rule_cache_key(&choice.binding);
            let local = state
                .workspace
                .options
                .rule_set_overrides
                .get(&rule_id)
                .cloned();
            let draft =
                read_rule_content_drafts(&lock_store(&self.store), state.workspace.profile_id)
                    .ok()
                    .and_then(|d| d.get(&key).cloned());
            let cached = if force_refresh {
                None
            } else {
                state
                    .workspace
                    .rule_content_cache
                    .get(&key)
                    .cloned()
                    .map(|p| (p, state.workspace.rule_cache_times.get(&key).copied()))
                    .or_else(|| {
                        read_cache(&lock_store(&self.store), &key)
                            .map(|c| (c.payload, Some(c.updated_at)))
                    })
            };
            let resolved_local = draft.or_else(|| local.map(|p| p.join("\n")));
            (
                req_id,
                choice.binding,
                resolved_local,
                cached,
                state.settings.fetch_options(),
            )
        };

        if !force_refresh {
            if let Some(content) = local_override {
                self.emit(EngineEvent::RuleContentLoaded {
                    request_id,
                    rule_id,
                    result: RuleContentLoadResult {
                        ok: true,
                        content,
                        is_local_override: true,
                        updated_at: None,
                        error: None,
                    },
                });
                return Ok(request_id);
            }
            if let Some((payload, updated_at)) = cached {
                self.emit(EngineEvent::RuleContentLoaded {
                    request_id,
                    rule_id,
                    result: RuleContentLoadResult {
                        ok: true,
                        content: payload.join("\n"),
                        is_local_override: false,
                        updated_at,
                        error: None,
                    },
                });
                return Ok(request_id);
            }
        }

        let rt = Arc::clone(self);
        std::thread::Builder::new()
            .name("swiftsub-rule-fetch".into())
            .spawn(move || {
                let key = rule_cache_key(&binding);
                match fetch_rule_payload(&binding, &fetch_opts) {
                    Ok(payload) => {
                        let cached = {
                            let store = lock_store(&rt.store);
                            save_cache(&store, &key, payload.clone()).ok()
                        };
                        let updated_at = cached.as_ref().map(|c| c.updated_at);
                        let local_content = {
                            let mut state = rt.state.write().unwrap_or_else(|p| p.into_inner());
                            if let Some(ts) = updated_at {
                                state.workspace.rule_cache_times.insert(key.clone(), ts);
                            }
                            state
                                .workspace
                                .rule_content_cache
                                .insert(key, payload.clone());
                            state
                                .workspace
                                .options
                                .rule_set_overrides
                                .get(&rule_id)
                                .map(|p| p.join("\n"))
                        };
                        let (content, is_local_override) = match local_content {
                            Some(local) => (local, true),
                            None => (payload.join("\n"), false),
                        };
                        rt.emit(EngineEvent::RuleContentLoaded {
                            request_id,
                            rule_id,
                            result: RuleContentLoadResult {
                                ok: true,
                                content,
                                is_local_override,
                                updated_at,
                                error: None,
                            },
                        });
                    }
                    Err(err) => {
                        rt.emit(EngineEvent::RuleContentLoaded {
                            request_id,
                            rule_id,
                            result: RuleContentLoadResult {
                                ok: false,
                                content: String::new(),
                                is_local_override: false,
                                updated_at: None,
                                error: Some(err),
                            },
                        });
                    }
                }
            })
            .map_err(|e| e.to_string())?;
        Ok(request_id)
    }

    pub fn save_generated_config(
        &self,
        save_as_new: bool,
        name: Option<String>,
    ) -> Result<SavedConfig, String> {
        let saved = {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            let configs_dir = state.settings.data_dir.join("configs");
            let saved = state.workspace.save_generated_config(
                &self.store,
                &configs_dir,
                save_as_new,
                name,
            )?;
            state.saved_configs = lock_store(&self.store)
                .list_saved_configs()
                .map_err(|e| e.to_string())?;
            saved
        };
        self.publish_profiles();
        self.emit_domain_changed(StateDomain::SavedConfigs);
        self.emit_domain_changed(StateDomain::GeneratorWorkspace);
        Ok(saved)
    }

    // -------------------------------------------------------------------------
    // Domain 4: Independent Template Editor
    // -------------------------------------------------------------------------

    pub fn list_templates(&self) -> (Vec<CustomTemplate>, Preset, Option<i64>) {
        let state = self.state.read().unwrap_or_else(|p| p.into_inner());
        (
            state.custom_templates.clone(),
            state.workspace.options.preset,
            state.workspace.selected_template_id,
        )
    }

    pub fn apply_preset(&self, preset: Preset) -> Result<(), String> {
        let label = format!("应用预设：{}", preset.label());
        self.mutate_workspace(StateDomain::GeneratorWorkspace, |ws, store| {
            let snap = TemplateSnapshot::from_preset(preset, &ws.options);
            ws.apply_template_snapshot(store, snap, None, label)
        })
    }

    pub fn apply_custom_template(&self, template_id: i64) -> Result<(), String> {
        let (name, snap) = {
            let state = self.state.read().unwrap_or_else(|p| p.into_inner());
            let tpl = state
                .custom_templates
                .iter()
                .find(|t| t.id == template_id)
                .ok_or("找不到指定模板")?;
            let snap: TemplateSnapshot =
                serde_json::from_str(&tpl.config_json).map_err(|e| format!("模板解析失败：{e}"))?;
            (tpl.name.clone(), snap)
        };
        self.mutate_workspace(StateDomain::GeneratorWorkspace, |ws, store| {
            ws.apply_template_snapshot(store, snap, Some(template_id), format!("应用模板：{name}"))
        })
    }

    pub fn open_template_editor(&self, mode: OpenTemplateMode) -> Result<(), String> {
        let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
        let session = TemplateEditorSession::open(mode, &state.workspace.options);
        state.template_editor = Some(session);
        drop(state);
        self.emit_domain_changed(StateDomain::Templates);
        Ok(())
    }

    pub fn save_template_editor(&self) -> Result<i64, String> {
        let id = {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            let editor = state
                .template_editor
                .as_mut()
                .ok_or("没有打开的模板编辑器")?;
            let id = editor.save(&lock_store(&self.store))?;
            state.custom_templates = lock_store(&self.store)
                .list_custom_templates()
                .map_err(|e| e.to_string())?;
            id
        };
        self.emit_domain_changed(StateDomain::Templates);
        Ok(id)
    }

    pub fn close_template_editor(&self) {
        self.state
            .write()
            .unwrap_or_else(|p| p.into_inner())
            .template_editor = None;
        self.emit_domain_changed(StateDomain::Templates);
    }

    pub fn delete_custom_template(&self, template_id: i64) -> Result<(), String> {
        lock_store(&self.store)
            .delete_custom_template(template_id)
            .map_err(|e| e.to_string())?;
        {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            state.custom_templates.retain(|t| t.id != template_id);
            if state.workspace.selected_template_id == Some(template_id) {
                state.workspace.selected_template_id = None;
            }
        }
        self.emit_domain_changed(StateDomain::Templates);
        Ok(())
    }

    // -------------------------------------------------------------------------
    // Domain 5: Saved Configs Library & SavedEditorSession
    // -------------------------------------------------------------------------

    pub fn list_saved_config_cards(&self) -> Vec<SavedConfigCard> {
        let state = self.state.read().unwrap_or_else(|p| p.into_inner());
        let lan_host = Self::active_lan_host_from_state(&state);
        let current_gen_id = state
            .workspace
            .generated_saved_config
            .as_ref()
            .map(|c| c.id.as_str());
        state
            .saved_configs
            .iter()
            .map(|config| {
                let summary = ConfigSummary::from_config(config);
                let pull_status = state.pulls.profile_pull_status(
                    state.server.as_ref(),
                    &config.id,
                    &config.yaml,
                );
                let local_url = state
                    .server
                    .as_ref()
                    .map(|s| s.profile_url(&config.id, &format!("{}.yaml", config.id)));
                let lan_url = state.server.as_ref().and_then(|s| {
                    if !s.is_lan_enabled() {
                        return None;
                    }
                    let host = lan_host.as_deref()?;
                    Some(s.profile_url_for_host(host, &config.id, &format!("{}.yaml", config.id)))
                });
                SavedConfigCard {
                    is_current_generated: current_gen_id == Some(config.id.as_str()),
                    config: config.clone(),
                    summary,
                    pull_status,
                    local_url,
                    lan_url,
                }
            })
            .collect()
    }

    pub fn import_yaml_config_file(
        &self,
        file_path: &Path,
        name: Option<String>,
    ) -> Result<SavedConfig, String> {
        let yaml =
            std::fs::read_to_string(file_path).map_err(|e| format!("读取 YAML 文件失败：{e}"))?;
        validate_yaml(&yaml)?;
        let default_name = file_path
            .file_stem()
            .and_then(|s| s.to_str())
            .unwrap_or("导入配置")
            .to_string();
        let target_name = name
            .map(|n| n.trim().to_string())
            .filter(|n| !n.is_empty())
            .unwrap_or(default_name);
        let saved = {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            let configs_dir = state.settings.data_dir.join("configs");
            let saved = lock_store(&self.store)
                .save_yaml_config(&configs_dir, None, &target_name, &yaml, None)
                .map_err(|e| e.to_string())?;
            state.saved_configs = lock_store(&self.store)
                .list_saved_configs()
                .map_err(|e| e.to_string())?;
            saved
        };
        self.publish_profiles();
        self.emit_domain_changed(StateDomain::SavedConfigs);
        Ok(saved)
    }

    pub fn delete_saved_config(&self, config_id: &str) -> Result<(), String> {
        {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            let configs_dir = state.settings.data_dir.join("configs");
            lock_store(&self.store)
                .delete_saved_config(&configs_dir, config_id)
                .map_err(|e| e.to_string())?;
            state.saved_configs.retain(|c| c.id != config_id);
            if state
                .saved_editor
                .as_ref()
                .is_some_and(|e| e.config_id == config_id)
            {
                state.saved_editor = None;
            }
            if state
                .workspace
                .generated_saved_config
                .as_ref()
                .is_some_and(|c| c.id == config_id)
            {
                state.workspace.generated_saved_config = None;
            }
        }
        self.publish_profiles();
        self.emit_domain_changed(StateDomain::SavedConfigs);
        Ok(())
    }

    pub fn rotate_saved_config_token(&self, config_id: &str) -> Result<SavedConfig, String> {
        let rotated = {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            let configs_dir = state.settings.data_dir.join("configs");
            let rotated = lock_store(&self.store)
                .rotate_saved_config_id(&configs_dir, config_id)
                .map_err(|e| e.to_string())?;
            {
                let store = lock_store(&self.store);
                for prefix in [
                    "yaml-editor",
                    "visual-meta",
                    "visual-form",
                    "generation-draft",
                ] {
                    let _ = store.set_setting(&format!("{prefix}:{config_id}"), "");
                }
            }
            if let Some(editor) = &mut state.saved_editor
                && editor.config_id == config_id
            {
                editor.config_id = rotated.id.clone();
                editor.original = rotated.clone();
            }
            if state
                .workspace
                .generated_saved_config
                .as_ref()
                .is_some_and(|c| c.id == config_id)
            {
                state.workspace.generated_saved_config = Some(rotated.clone());
                if let Ok(assoc) = crate::saved_configs::association_json(&rotated) {
                    let _ = lock_store(&self.store).set_setting(
                        &format!("generated-target:{}", state.workspace.profile_id),
                        &assoc,
                    );
                }
            }
            state.saved_configs = lock_store(&self.store)
                .list_saved_configs()
                .map_err(|e| e.to_string())?;
            rotated
        };
        self.publish_profiles();
        self.emit_domain_changed(StateDomain::SavedConfigs);
        Ok(rotated)
    }

    pub fn list_config_revisions(&self, config_id: &str) -> Result<Vec<RevisionSummary>, String> {
        list_revision_summaries(&lock_store(&self.store), config_id)
    }

    pub fn rollback_config_revision(
        &self,
        config_id: &str,
        revision_id: i64,
    ) -> Result<SavedConfig, String> {
        let updated = {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            let configs_dir = state.settings.data_dir.join("configs");
            let updated = rollback_config_revision(
                &lock_store(&self.store),
                &configs_dir,
                config_id,
                revision_id,
            )?;
            state.saved_configs = lock_store(&self.store)
                .list_saved_configs()
                .map_err(|e| e.to_string())?;
            if state
                .saved_editor
                .as_ref()
                .is_some_and(|e| e.config_id == config_id)
            {
                state.saved_editor = Some(SavedEditorSession::open(
                    &lock_store(&self.store),
                    &configs_dir,
                    updated.clone(),
                )?);
            }
            updated
        };
        self.publish_profiles();
        self.emit_domain_changed(StateDomain::SavedConfigs);
        self.emit_domain_changed(StateDomain::SavedEditor);
        Ok(updated)
    }

    pub fn open_saved_editor(&self, config_id: &str) -> Result<(), String> {
        {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            let config = state
                .saved_configs
                .iter()
                .find(|c| c.id == config_id)
                .cloned()
                .ok_or("找不到指定配置")?;
            let configs_dir = state.settings.data_dir.join("configs");
            let session = SavedEditorSession::open(&lock_store(&self.store), &configs_dir, config)?;
            state.saved_editor = Some(session);
        }
        self.emit_domain_changed(StateDomain::SavedEditor);
        Ok(())
    }

    pub fn export_singbox_json(
        &self,
        dest_path: &Path,
        config_id: Option<&str>,
    ) -> Result<String, String> {
        let json = {
            let state = self.state.read().unwrap_or_else(|p| p.into_inner());
            if let Some(id) = config_id {
                let yaml = state
                    .saved_editor
                    .as_ref()
                    .filter(|e| e.config_id == id)
                    .map(|e| e.raw_yaml.clone())
                    .or_else(|| {
                        state
                            .saved_configs
                            .iter()
                            .find(|c| c.id == id)
                            .map(|c| c.yaml.clone())
                    })
                    .ok_or("找不到指定配置")?;
                let parsed = parse_content(&yaml).map_err(|e| format!("无法提取节点：{e}"))?;
                let nodes: Vec<Node> = build_nodes(parsed.proxies, "saved", "saved");
                swiftsub_core::generator::generate_singbox_json(&nodes, &state.workspace.options)
                    .map_err(|e| e.to_string())?
            } else {
                state.workspace.export_singbox_json()?
            }
        };
        if let Some(parent) = dest_path.parent()
            && !parent.as_os_str().is_empty()
        {
            std::fs::create_dir_all(parent).map_err(|e| e.to_string())?;
        }
        std::fs::write(dest_path, &json).map_err(|e| format!("写入 sing-box 文件失败：{e}"))?;
        Ok(json)
    }

    // -------------------------------------------------------------------------
    // Domain 6: Local / LAN HTTP Server & Clash Verge Import
    // -------------------------------------------------------------------------

    pub fn set_server_lan_enabled(&self, enabled: bool) -> Result<ServerStatusSnapshot, String> {
        let status = {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            if state.settings.server_bind_lan == enabled {
                return Ok(Self::server_status_from_state(&state));
            }
            let prev = state.settings.server_bind_lan;
            state.settings.server_bind_lan = enabled;
            if let Some(mut srv) = state.server.take() {
                srv.stop();
            }
            Self::start_server_locked(&self.store, &mut state);
            if state.server.is_none() {
                let err = state
                    .server_error
                    .clone()
                    .unwrap_or_else(|| "切换局域网监听失败".into());
                state.settings.server_bind_lan = prev;
                Self::start_server_locked(&self.store, &mut state);
                return Err(err);
            }
            let _ = lock_store(&self.store)
                .set_setting("server_bind_lan", if enabled { "true" } else { "false" });
            if enabled && state.lan_interfaces.is_empty() {
                state.lan_interfaces = list_lan_interfaces();
            }
            Self::server_status_from_state(&state)
        };
        self.publish_profiles();
        self.emit_domain_changed(StateDomain::ServerAndLan);
        Ok(status)
    }

    pub fn set_server_fixed_port(&self, port: Option<u16>) -> Result<ServerStatusSnapshot, String> {
        if port == Some(0) {
            return Err("端口须为 1–65535 的整数".into());
        }
        let status = {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            let prev = state.settings.server_fixed_port;
            state.settings.server_fixed_port = port;
            if let Some(mut srv) = state.server.take() {
                srv.stop();
            }
            Self::start_server_locked(&self.store, &mut state);
            if state.server.is_none() {
                let err = state
                    .server_error
                    .clone()
                    .unwrap_or_else(|| "端口已被其他程序占用".into());
                state.settings.server_fixed_port = prev;
                Self::start_server_locked(&self.store, &mut state);
                return Err(format!("绑定固定端口失败（已恢复原端口）：{err}"));
            }
            let persisted = port.map(|p| p.to_string()).unwrap_or_default();
            let _ = lock_store(&self.store).set_setting("server_fixed_port", &persisted);
            Self::server_status_from_state(&state)
        };
        self.publish_profiles();
        self.emit_domain_changed(StateDomain::ServerAndLan);
        Ok(status)
    }

    pub fn set_server_lan_private_only(
        &self,
        enabled: bool,
    ) -> Result<ServerStatusSnapshot, String> {
        let status = {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            if state.settings.server_lan_private_only == enabled {
                return Ok(Self::server_status_from_state(&state));
            }
            let prev = state.settings.server_lan_private_only;
            state.settings.server_lan_private_only = enabled;
            if state.settings.server_bind_lan {
                if let Some(mut srv) = state.server.take() {
                    srv.stop();
                }
                Self::start_server_locked(&self.store, &mut state);
                if state.server.is_none() {
                    let err = state
                        .server_error
                        .clone()
                        .unwrap_or_else(|| "服务重启失败".into());
                    state.settings.server_lan_private_only = prev;
                    Self::start_server_locked(&self.store, &mut state);
                    return Err(err);
                }
            }
            let _ = lock_store(&self.store).set_setting(
                "server_lan_private_only",
                if enabled { "true" } else { "false" },
            );
            Self::server_status_from_state(&state)
        };
        self.publish_profiles();
        self.emit_domain_changed(StateDomain::ServerAndLan);
        Ok(status)
    }

    pub fn set_server_lan_host(
        &self,
        host: Option<String>,
    ) -> Result<ServerStatusSnapshot, String> {
        let cleaned = host.map(|h| h.trim().to_string()).filter(|h| !h.is_empty());
        lock_store(&self.store)
            .set_setting("server_lan_host", cleaned.as_deref().unwrap_or(""))
            .map_err(|e| e.to_string())?;
        let status = {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            state.settings.server_lan_host = cleaned;
            Self::server_status_from_state(&state)
        };
        self.emit_domain_changed(StateDomain::ServerAndLan);
        Ok(status)
    }

    pub fn refresh_lan_interfaces(self: &Arc<Self>) -> Result<(), String> {
        {
            let mut state = self.state.write().unwrap_or_else(|p| p.into_inner());
            if state.lan_refreshing {
                return Ok(());
            }
            state.lan_refreshing = true;
        }
        let rt = Arc::clone(self);
        std::thread::Builder::new()
            .name("swiftsub-lan-scan".into())
            .spawn(move || {
                let interfaces = list_lan_interfaces();
                {
                    let mut state = rt.state.write().unwrap_or_else(|p| p.into_inner());
                    state.lan_interfaces = interfaces.clone();
                    state.lan_refreshing = false;
                }
                rt.emit(EngineEvent::LanInterfacesUpdated {
                    interfaces,
                    refreshing: false,
                });
                rt.emit_domain_changed(StateDomain::ServerAndLan);
            })
            .map_err(|e| e.to_string())?;
        Ok(())
    }

    pub fn import_to_clash_verge(
        self: &Arc<Self>,
        config_id: Option<String>,
    ) -> Result<(), String> {
        let target_config = match config_id {
            Some(id) => {
                let state = self.state.read().unwrap_or_else(|p| p.into_inner());
                state
                    .saved_configs
                    .iter()
                    .find(|c| c.id == id)
                    .cloned()
                    .ok_or("找不到指定配置")?
            }
            None => self.save_generated_config(false, None)?,
        };
        self.publish_profiles();

        let (sub_url, baseline_etag, baseline_pull_at) = {
            let state = self.state.read().unwrap_or_else(|p| p.into_inner());
            let server = state.server.as_ref().ok_or("本地订阅服务未启动")?;
            let url = server.profile_url(&target_config.id, &format!("{}.yaml", target_config.id));
            let etag = server.published_etag(&target_config.id);
            let pull_at = server.profile_pull(&target_config.id).map(|p| p.at);
            (url, etag, pull_at)
        };

        let uri = clash_import_uri(&sub_url, &target_config.name);
        platform::open_clash_verge(&uri)?;

        // Poll up to 15s (60 x 250ms) for actual GET/304 pull confirmation.
        let rt = Arc::clone(self);
        let cid = target_config.id.clone();
        std::thread::Builder::new()
            .name("swiftsub-clash-verify".into())
            .spawn(move || {
                let start = Instant::now();
                for _ in 0..60 {
                    if rt.shutdown_flag.load(Ordering::SeqCst) {
                        return;
                    }
                    std::thread::sleep(Duration::from_millis(250));
                    let pulled = {
                        let state = rt.state.read().unwrap_or_else(|p| p.into_inner());
                        state.server.as_ref().is_some_and(|srv| {
                            srv.profile_pull(&cid).is_some_and(|pull| {
                                baseline_pull_at.is_none_or(|old| pull.at > old)
                                    || baseline_etag.as_ref() == Some(&pull.etag)
                            })
                        })
                    };
                    if pulled {
                        rt.emit(EngineEvent::ClashImportVerified {
                            config_id: cid,
                            pulled: true,
                            message: format!(
                                "Clash Verge 已成功拉取配置（用时 {:.1}s）",
                                start.elapsed().as_secs_f32()
                            ),
                        });
                        return;
                    }
                }
                rt.emit(EngineEvent::ClashImportVerified {
                    config_id: cid,
                    pulled: false,
                    message: "已唤起 Clash Verge，但 15 秒内未检测到客户端拉取请求；可手动复制本机订阅地址导入".into(),
                });
            })
            .map_err(|e| e.to_string())?;
        Ok(())
    }
}

impl Drop for EngineRuntime {
    fn drop(&mut self) {
        self.shutdown();
    }
}

fn sanitize_update_asset_name(raw_name: &str, fallback_url: &str) -> Result<String, String> {
    let candidate = if !raw_name.trim().is_empty() {
        raw_name.trim()
    } else {
        fallback_url
            .split(['?', '#'])
            .next()
            .unwrap_or_default()
            .rsplit('/')
            .next()
            .unwrap_or_default()
    };
    let file_name = Path::new(candidate)
        .file_name()
        .and_then(|s| s.to_str())
        .map(str::trim)
        .unwrap_or_default();
    if file_name.is_empty()
        || file_name == "."
        || file_name == ".."
        || file_name.contains(['/', '\\', ':'])
    {
        return Err("更新安装包文件名无效".into());
    }
    let lower = file_name.to_ascii_lowercase();
    if !(lower.ends_with(".exe") || lower.ends_with(".msi") || lower.ends_with(".zip")) {
        return Err("仅支持下载 .exe、.msi 或 .zip 格式的更新包".into());
    }
    Ok(file_name.to_string())
}

fn file_has_mz_header(path: &Path) -> bool {
    use std::io::Read as _;
    let Ok(mut file) = std::fs::File::open(path) else {
        return false;
    };
    let mut magic = [0u8; 2];
    file.read_exact(&mut magic).is_ok() && magic == *b"MZ"
}

fn compute_file_sha256(path: &Path) -> Result<String, String> {
    use sha2::{Digest, Sha256};
    use std::io::Read as _;
    let mut file =
        std::fs::File::open(path).map_err(|error| format!("无法打开下载的安装包：{error}"))?;
    let mut hasher = Sha256::new();
    let mut buf = [0u8; 64 * 1024];
    loop {
        let n = file
            .read(&mut buf)
            .map_err(|error| format!("读取安装包失败：{error}"))?;
        if n == 0 {
            break;
        }
        hasher.update(&buf[..n]);
    }
    let digest = hasher.finalize();
    let mut hex = String::with_capacity(64);
    for byte in digest {
        use std::fmt::Write as _;
        let _ = write!(&mut hex, "{byte:02x}");
    }
    Ok(hex)
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::{Read, Write};

    struct RecordingSink(Mutex<Vec<EngineEvent>>);

    impl EventSink for RecordingSink {
        fn on_event(&self, event: EngineEvent) {
            self.0.lock().unwrap().push(event);
        }
    }

    fn http_get(port: u16, path: &str) -> String {
        let mut stream = std::net::TcpStream::connect(("127.0.0.1", port)).unwrap();
        stream
            .set_read_timeout(Some(Duration::from_secs(3)))
            .unwrap();
        write!(
            stream,
            "GET {path} HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n"
        )
        .unwrap();
        let mut resp = String::new();
        stream.read_to_string(&mut resp).unwrap();
        resp
    }

    #[test]
    fn engine_runtime_end_to_end_lifecycle_http_save_rotate_rollback_and_clean_shutdown() {
        let dir = std::env::temp_dir().join(format!(
            "swiftsub-rt-test-{}",
            uuid::Uuid::new_v4().simple()
        ));
        let sink = Arc::new(RecordingSink(Mutex::new(Vec::new())));
        let (rt, boot) = EngineRuntime::start(
            EngineBootOptions {
                data_dir: dir.clone(),
                exe_path: PathBuf::from("swiftsub.exe"),
                demo_mode: false,
                app_version: "2.0.0".into(),
            },
            sink.clone(),
        )
        .unwrap();
        assert!(boot.server_status.running);
        let port = boot.server_status.port;
        assert!(port > 0);

        // 1. Add 10 nodes
        let links = (0..10)
            .map(|i| format!("trojan://pass@node-{i}.example.org:443#HK-{i}"))
            .collect::<Vec<_>>()
            .join("\n");
        let add_res = rt.add_subscription_or_nodes(&links, None).unwrap();
        assert_eq!(add_res.added_nodes, 10);

        // 2. Save generated config and verify HTTP 200
        let saved = rt
            .save_generated_config(false, Some("端到端配置".into()))
            .unwrap();
        let resp = http_get(port, &format!("/sub/{}/{}.yaml", saved.id, saved.id));
        assert!(resp.starts_with("HTTP/1.1 200"));
        assert!(resp.contains("HK-0"));

        // 3. Rotate token -> old ID returns 404, new ID returns 200
        let old_id = saved.id.clone();
        let rotated = rt.rotate_saved_config_token(&old_id).unwrap();
        assert_ne!(rotated.id, old_id);
        let old_resp = http_get(port, &format!("/sub/{old_id}/{old_id}.yaml"));
        assert!(old_resp.starts_with("HTTP/1.1 404"));
        let new_resp = http_get(port, &format!("/sub/{}/{}.yaml", rotated.id, rotated.id));
        assert!(new_resp.starts_with("HTTP/1.1 200"));

        // 4. Open saved editor, mutate, save, then rollback revision
        rt.open_saved_editor(&rotated.id).unwrap();
        {
            let mut state = rt.state().write().unwrap();
            let configs_dir = state.settings.data_dir.join("configs");
            let editor = state.saved_editor.as_mut().unwrap();
            editor
                .mutate(|doc| doc.add_rule("DOMAIN-SUFFIX,rollback.example.org,DIRECT"))
                .unwrap();
            editor
                .save(&lock_store(rt.store()), &configs_dir, false, None, false)
                .unwrap();
        }
        let revs = rt.list_config_revisions(&rotated.id).unwrap();
        assert!(revs.len() >= 2);
        let original_rev = revs.last().unwrap().revision.id;
        let rolled = rt
            .rollback_config_revision(&rotated.id, original_rev)
            .unwrap();
        assert!(!rolled.yaml.contains("rollback.example.org"));

        // 5. Verify events were delivered without deadlocking & prepare_close + shutdown converge cleanly
        assert!(!sink.0.lock().unwrap().is_empty());
        rt.prepare_close().unwrap();
        rt.shutdown();
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn in_app_update_download_verifies_sha256_and_rejects_corrupt_payload() {
        use sha2::{Digest, Sha256};

        let dir = std::env::temp_dir().join(format!(
            "swiftsub-upd-test-{}",
            uuid::Uuid::new_v4().simple()
        ));
        std::fs::create_dir_all(&dir).unwrap();

        let payload: Vec<u8> = [b"MZ\x90\x00".as_slice(), &[0x42u8; 2048]].concat();
        let mut expected_hex = String::new();
        for b in Sha256::digest(&payload) {
            use std::fmt::Write as _;
            let _ = write!(&mut expected_hex, "{b:02x}");
        }
        let good_sums = format!("{expected_hex}  SwiftSub-v2.1.0-windows-x64-Setup.exe\n");
        let bad_sums =
            "0000000000000000000000000000000000000000000000000000000000000000  SwiftSub-v2.1.0-windows-x64-Setup.exe\n"
                .to_string();

        let listener = std::net::TcpListener::bind("127.0.0.1:0").unwrap();
        let port = listener.local_addr().unwrap().port();
        let server_payload = payload.clone();
        let server_good = good_sums.clone();
        let server_bad = bad_sums.clone();
        let server_thread = std::thread::spawn(move || {
            for _ in 0..4 {
                let Ok((mut stream, _)) = listener.accept() else {
                    break;
                };
                let _ = stream.set_read_timeout(Some(Duration::from_secs(3)));
                let mut req = vec![0u8; 4096];
                let n = stream.read(&mut req).unwrap_or(0);
                let head = String::from_utf8_lossy(&req[..n]);
                let path = head
                    .lines()
                    .next()
                    .and_then(|l| l.split_whitespace().nth(1))
                    .unwrap_or("/");
                let body: &[u8] = match path {
                    "/setup.exe" => &server_payload,
                    "/good.sha256" => server_good.as_bytes(),
                    "/bad.sha256" => server_bad.as_bytes(),
                    _ => b"",
                };
                let resp_head = format!(
                    "HTTP/1.1 200 OK\r\nContent-Length: {}\r\nConnection: close\r\n\r\n",
                    body.len()
                );
                let _ = stream.write_all(resp_head.as_bytes());
                let _ = stream.write_all(body);
            }
        });

        let sink = Arc::new(RecordingSink(Mutex::new(Vec::new())));
        let (rt, _) = EngineRuntime::start(
            EngineBootOptions {
                data_dir: dir.clone(),
                exe_path: dir.join("swiftsub.exe"),
                demo_mode: false,
                app_version: "2.0.2".into(),
            },
            sink.clone(),
        )
        .unwrap();
        rt.set_fetch_proxy(FetchProxyMode::Direct, None).unwrap();

        // Validate & persist update mirror URL
        assert!(rt.set_update_mirror("not a url".into()).is_err());
        assert_eq!(
            rt.set_update_mirror("https://ghfast.top/".into()).unwrap(),
            "https://ghfast.top/"
        );
        assert_eq!(rt.set_update_mirror(String::new()).unwrap(), "");

        // 1. Valid download + SHA-256 verification succeeds
        rt.download_app_update(
            format!("http://127.0.0.1:{port}/setup.exe"),
            "SwiftSub-v2.1.0-windows-x64-Setup.exe".into(),
            Some(format!("http://127.0.0.1:{port}/good.sha256")),
        )
        .unwrap();

        let deadline = Instant::now() + Duration::from_secs(5);
        let ready = loop {
            let found = sink.0.lock().unwrap().iter().find_map(|ev| match ev {
                EngineEvent::UpdateDownloadProgress {
                    stage: UpdateDownloadStage::Ready,
                    installer_path,
                    sha256_verified,
                    ..
                } => Some((installer_path.clone(), *sha256_verified)),
                _ => None,
            });
            if let Some(res) = found {
                break res;
            }
            assert!(
                Instant::now() < deadline,
                "timed out waiting for Ready event"
            );
            std::thread::sleep(Duration::from_millis(20));
        };
        assert!(ready.1);
        let saved_path = PathBuf::from(ready.0.unwrap());
        assert_eq!(std::fs::read(&saved_path).unwrap(), payload);

        // 2. Corrupt SHA-256 fails and deletes the .part file
        sink.0.lock().unwrap().clear();
        rt.download_app_update(
            format!("http://127.0.0.1:{port}/setup.exe"),
            "SwiftSub-v2.1.0-windows-x64-Setup.exe".into(),
            Some(format!("http://127.0.0.1:{port}/bad.sha256")),
        )
        .unwrap();

        let deadline2 = Instant::now() + Duration::from_secs(5);
        let failed_msg = loop {
            let found = sink.0.lock().unwrap().iter().find_map(|ev| match ev {
                EngineEvent::UpdateDownloadProgress {
                    stage: UpdateDownloadStage::Failed,
                    message,
                    ..
                } => Some(message.clone()),
                _ => None,
            });
            if let Some(msg) = found {
                break msg;
            }
            assert!(
                Instant::now() < deadline2,
                "timed out waiting for Failed event"
            );
            std::thread::sleep(Duration::from_millis(20));
        };
        assert!(failed_msg.contains("SHA-256"), "{failed_msg}");

        rt.shutdown();
        let _ = server_thread.join();
        let _ = std::fs::remove_dir_all(&dir);
    }
}
