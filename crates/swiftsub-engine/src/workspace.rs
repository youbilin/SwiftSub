//! Headless `WorkspaceSession` state machine (zero GPUI entities).
//!
//! Cleans up all 10 legacy dead fields from v1.1.0 (`chain_search`,
//! `subscription_filename_input`, `profile_name_input`, `advanced_draft`,
//! `domestic_dns`, `foreign_dns`, `fake_ip_range`, `chain_hops`, `config_search`,
//! `mixed_port`) while preserving 100% SQLite `settings` & draft compatibility.

use std::collections::{HashMap, HashSet};
use std::path::Path;
use std::sync::Mutex;

use serde::{Deserialize, Serialize};
use swiftsub_core::catalog;
use swiftsub_core::generator::{
    RuleSetBinding, default_builtin_policy_group_members, ordered_node_and_chain_names,
    resolve_policy_group_members,
};
use swiftsub_core::model::{
    ChainSpec, CustomGroupSpec, GroupKind, Node, NodeFilter, PolicyGroupSpec, Proxy, Rule,
};
use swiftsub_core::normalize::proxies_to_clash_yaml;
use swiftsub_core::parser::ImportReportItem;
use swiftsub_core::region::detect_region;
use swiftsub_core::{GenerateOptions, GeneratedProfile, ProfileStats};
use swiftsub_store::{NodeOverride, SavedConfig, Store, Subscription as StoredSubscription};

use crate::generation::{
    GenerationCache, ParseCache, generate_and_save, generate_yaml_output, rebuild_nodes_from_store,
};
use crate::labels::rule_set_label;
use crate::ordering::{
    WorkspaceGroupItem, WorkspaceNodeItem, chain_order_key, group_items, moved_order, node_items,
    positions,
};
use crate::rule_catalog;
use crate::rules::{
    WorkspaceRuleChoice, clear_rule_content_draft, collect_rule_body_changes,
    read_rule_content_drafts, rule_cache_key, save_rule_content_drafts,
};
use crate::saved_configs::{
    RuleVisibility, association_json, restore_association, save_generated_yaml,
};
use crate::settings::{GenerationDefaults, lock_store};
use crate::template::{
    ProfileConfig, TemplateSnapshot, parse_custom_rule_lines, parse_manual_rule_batch,
    rename_chain_node, retarget_rule_lines, retarget_snapshot, rule_set_binding_from_url,
    validate_profile_recipe,
};

/// Single-step undo record for major workspace routing actions (e.g., applying a template).
#[derive(Clone, Debug)]
pub struct RoutingUndo {
    pub before: TemplateSnapshot,
    pub after: TemplateSnapshot,
    pub label: String,
}

pub fn snapshots_match(first: &TemplateSnapshot, second: &TemplateSnapshot) -> bool {
    serde_json::to_value(first).ok() == serde_json::to_value(second).ok()
}

/// Compatible serialization format for `settings["draft:{profile_id}"]`.
#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct SavedDraft {
    pub snapshot: TemplateSnapshot,
    #[serde(default)]
    pub node_order: Option<Vec<String>>,
    #[serde(default)]
    pub name: String,
    #[serde(default)]
    pub edit_id: Option<i64>,
    #[serde(default)]
    pub raw_rules: String,
    #[serde(default)]
    pub raw_advanced: String,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum BatchToggleMode {
    Enable,
    Disable,
    Invert,
}

#[derive(Clone, Debug)]
pub struct UpdatePolicyGroupInput {
    pub group_id: String,
    pub name: String,
    pub description: String,
    pub kind: GroupKind,
    pub test_url: Option<String>,
    pub test_interval: Option<u32>,
    pub test_tolerance: Option<u32>,
    pub strategy: Option<String>,
}

#[derive(Clone, Debug)]
pub struct UpsertFilterGroupInput {
    pub original_name: Option<String>,
    pub name: String,
    pub filter: NodeFilter,
}

#[derive(Clone, Debug)]
pub struct UpsertChainInput {
    pub original_name: Option<String>,
    pub name: String,
    pub hops: Vec<String>,
    pub entry_node: String,
    pub entry_name: String,
    pub landing_node: String,
    pub landing_name: String,
}

#[derive(Clone, Debug)]
pub struct BatchRenameInput {
    pub node_keys: Vec<String>,
    pub prefix: String,
    pub find: String,
    pub replace: String,
}

/// Borrowed O(1)-per-group membership counter built once per snapshot (zero String allocations).
pub struct MemberCountIndex<'a> {
    active_nodes: HashSet<&'a str>,
    disabled: HashSet<&'a str>,
}

impl MemberCountIndex<'_> {
    pub fn count_for_spec(&self, spec: &PolicyGroupSpec) -> usize {
        let mut count = 0usize;
        if spec.include_all_nodes {
            let mut excluded: HashSet<&str> = HashSet::new();
            for member in &spec.excluded_members {
                if self.active_nodes.contains(member.as_str()) {
                    excluded.insert(member.as_str());
                }
            }
            count += self.active_nodes.len().saturating_sub(excluded.len());
        }
        let mut seen_explicit: HashSet<&str> = HashSet::with_capacity(spec.members.len());
        for member in &spec.members {
            let m = member.as_str();
            if self.disabled.contains(m) || !seen_explicit.insert(m) {
                continue;
            }
            if spec.include_all_nodes && self.active_nodes.contains(m) {
                continue;
            }
            count += 1;
        }
        count
    }
}

/// Complete headless Generator workspace state.
pub struct WorkspaceSession {
    pub profile_id: i64,
    pub profile_token: String,
    pub profile_name: String,
    pub profile_membership: Option<HashSet<i64>>,
    pub subscription_filename: String,

    pub options: GenerateOptions,
    pub global_defaults: Option<GenerationDefaults>,
    pub enabled_modules: HashSet<String>,
    pub disabled_rule_sets: HashSet<String>,
    pub custom_rule_sets: Vec<RuleSetBinding>,
    pub rule_set_targets: HashMap<String, String>,
    pub policy_groups: Vec<PolicyGroupSpec>,
    pub group_order: Vec<String>,
    pub rule_order: Vec<String>,
    pub custom_groups: Vec<CustomGroupSpec>,
    pub chains: Vec<ChainSpec>,

    pub raw_custom_rules: String,
    pub rule_repair_needed: bool,
    pub rule_visibility: RuleVisibility,

    pub nodes: Vec<Node>,
    pub node_order: Vec<String>,
    pub deleted_nodes: HashSet<String>,
    pub disabled_nodes: HashSet<String>,

    pub preview: String,
    pub stats: ProfileStats,
    pub generation_report: String,
    pub gen_warnings: Vec<String>,
    pub parse_warnings: Vec<String>,
    pub source_import_report: Vec<(String, ImportReportItem)>,

    pub generated_saved_config: Option<SavedConfig>,
    pub generated_config_name: String,
    pub selected_template_id: Option<i64>,
    pub routing_undo: Option<RoutingUndo>,
    pub recovered_draft: bool,

    pub rule_content_cache: HashMap<String, Vec<String>>,
    pub rule_cache_times: HashMap<String, i64>,
    pub rules_updated_at: Option<i64>,

    last_draft_checkpoint: Option<(String, String)>,
}

impl Default for WorkspaceSession {
    fn default() -> Self {
        let options = GenerateOptions::default();
        let enabled_modules = catalog::modules_for_preset(options.preset)
            .into_iter()
            .map(|m| m.id.to_string())
            .collect();
        Self {
            profile_id: 0,
            profile_token: String::new(),
            profile_name: "默认配置".into(),
            profile_membership: None,
            subscription_filename: "swiftsub.yaml".into(),
            options,
            global_defaults: None,
            enabled_modules,
            disabled_rule_sets: HashSet::new(),
            custom_rule_sets: Vec::new(),
            rule_set_targets: HashMap::new(),
            policy_groups: Vec::new(),
            group_order: Vec::new(),
            rule_order: Vec::new(),
            custom_groups: Vec::new(),
            chains: Vec::new(),
            raw_custom_rules: String::new(),
            rule_repair_needed: false,
            rule_visibility: RuleVisibility::default(),
            nodes: Vec::new(),
            node_order: Vec::new(),
            deleted_nodes: HashSet::new(),
            disabled_nodes: HashSet::new(),
            preview: String::new(),
            stats: ProfileStats::default(),
            generation_report: String::new(),
            gen_warnings: Vec::new(),
            parse_warnings: Vec::new(),
            source_import_report: Vec::new(),
            generated_saved_config: None,
            generated_config_name: "日常配置".into(),
            selected_template_id: None,
            routing_undo: None,
            recovered_draft: false,
            rule_content_cache: HashMap::new(),
            rule_cache_times: HashMap::new(),
            rules_updated_at: None,
            last_draft_checkpoint: None,
        }
    }
}

impl WorkspaceSession {
    /// Loads persisted workspace state from SQLite `Store` (compatible with v1.1.0 Schema v4).
    pub fn load_from_store(
        store: &Mutex<Store>,
        saved_configs: &[SavedConfig],
    ) -> Result<(Self, Option<String>), String> {
        let mut session = Self::default();
        let mut warning: Option<String> = None;

        let (profile, defaults, deleted, order, rule_url, rules_updated_at) = {
            let guard = lock_store(store);
            let active_id = guard
                .get_setting("active_profile")
                .ok()
                .flatten()
                .and_then(|s| s.parse::<i64>().ok());
            let profiles = guard.list_profiles().map_err(|e| e.to_string())?;
            let profile = if let Some(id) = active_id {
                profiles
                    .into_iter()
                    .find(|p| p.id == id)
                    .or_else(|| guard.get_or_create_profile("默认配置").ok())
            } else {
                profiles
                    .into_iter()
                    .next()
                    .or_else(|| guard.get_or_create_profile("默认配置").ok())
            }
            .ok_or("无法初始化默认工作区配置")?;

            let _ = guard.set_setting("active_profile", &profile.id.to_string());
            let defaults = guard
                .get_setting("generation_defaults")
                .ok()
                .flatten()
                .and_then(|s| serde_json::from_str::<GenerationDefaults>(&s).ok());
            let deleted: HashSet<String> = guard
                .get_setting("deleted_nodes")
                .ok()
                .flatten()
                .and_then(|s| serde_json::from_str(&s).ok())
                .unwrap_or_default();
            let order: Vec<String> = guard
                .get_setting("node_order")
                .ok()
                .flatten()
                .and_then(|s| serde_json::from_str(&s).ok())
                .unwrap_or_default();
            let rule_url = guard
                .get_setting("rule_provider_base_url")
                .ok()
                .flatten()
                .filter(|s| !s.trim().is_empty());
            let rules_updated_at = guard
                .get_setting("builtin-rules-updated-at")
                .ok()
                .flatten()
                .and_then(|s| s.parse::<i64>().ok());
            (
                profile,
                defaults,
                deleted,
                order,
                rule_url,
                rules_updated_at,
            )
        };

        session.profile_id = profile.id;
        session.profile_token = profile.token.clone();
        session.profile_name = profile.name.clone();
        session.preview = profile.last_yaml.clone().unwrap_or_default();
        session.global_defaults = defaults;
        session.deleted_nodes = deleted;
        session.node_order = order;
        session.rules_updated_at = rules_updated_at;
        if let Some(url) = rule_url {
            session.options.rule_provider_base_url = url;
        }

        if let Some(data) = profile.options_json.as_deref() {
            match serde_json::from_str::<ProfileConfig>(data) {
                Ok(mut config) => {
                    if let Some(order) = config.node_order {
                        session.node_order = order;
                    }
                    session.profile_membership = config.membership;
                    session.subscription_filename = config.filename;
                    config.routing.remove_legacy_regions();
                    session.apply_snapshot_fields(config.routing.clone());
                    if let Err(err) = config.routing.generate_options(&session.options) {
                        session.rule_repair_needed =
                            parse_custom_rule_lines(&session.raw_custom_rules).is_err();
                        warning = Some(format!("工作区分流需要修正，原设置已保留：{err}"));
                    }
                }
                Err(err) => {
                    warning = Some(format!("配置读取失败：{err}"));
                }
            }
        }

        // Restore rule visibility, saved config association, selected template, and unfinished draft.
        {
            let guard = lock_store(store);
            if let Ok(Some(json)) =
                guard.get_setting(&format!("rule-visibility:{}", session.profile_id))
                && !json.is_empty()
                && let Ok(vis) = serde_json::from_str::<RuleVisibility>(&json)
            {
                session.rule_visibility = vis;
            }
            if let Ok(Some(json)) =
                guard.get_setting(&format!("generated-target:{}", session.profile_id))
                && !json.is_empty()
            {
                match restore_association(&json, saved_configs) {
                    Ok(target) => {
                        session.generated_config_name = target.name.clone();
                        session.generated_saved_config = Some(target);
                    }
                    Err(err) => {
                        if warning.is_none() {
                            warning = Some(err);
                        }
                    }
                }
            }
            session.selected_template_id = guard
                .get_setting(&format!("selected-template:{}", session.profile_id))
                .ok()
                .flatten()
                .and_then(|v| v.parse::<i64>().ok());

            if let Ok(Some(saved)) = guard.get_setting(&format!("draft:{}", session.profile_id))
                && !saved.is_empty()
            {
                match serde_json::from_str::<SavedDraft>(&saved) {
                    Ok(mut draft) => {
                        draft.snapshot.remove_legacy_regions();
                        session.apply_snapshot_fields(draft.snapshot);
                        if let Some(order) = draft.node_order {
                            session.node_order = order;
                        }
                        if !draft.raw_rules.is_empty() {
                            session.raw_custom_rules = draft.raw_rules;
                        }
                        session.rule_repair_needed =
                            parse_custom_rule_lines(&session.raw_custom_rules).is_err();
                        session.recovered_draft = true;
                    }
                    Err(err) => {
                        warning = Some(format!("草稿无法读取，原数据已保留：{err}"));
                    }
                }
            }
        }

        Ok((session, warning))
    }

    pub fn apply_snapshot_fields(&mut self, snapshot: TemplateSnapshot) {
        self.options.preset = snapshot.preset;
        self.options.dns = snapshot.dns;
        self.options.dns_override = snapshot.dns_override;
        self.options.rule_set_overrides = snapshot.rule_set_overrides;
        self.options.listeners = snapshot.listeners;
        self.options.extra_yaml = snapshot.extra_yaml;
        if !snapshot.rule_provider_base_url.is_empty() {
            self.options.rule_provider_base_url = snapshot.rule_provider_base_url;
        }
        self.options.test_url = snapshot.test_url;
        self.options.test_interval = snapshot.test_interval;
        self.options.test_tolerance = snapshot.test_tolerance;
        self.options.mixed_port = snapshot.mixed_port;
        self.options.allow_lan = snapshot.allow_lan;
        self.enabled_modules = snapshot.enabled_modules.into_iter().collect();
        self.disabled_rule_sets = snapshot.disabled_rule_sets.into_iter().collect();
        self.custom_rule_sets = snapshot.custom_rule_sets;
        self.rule_set_targets = snapshot.rule_set_targets;
        self.policy_groups = snapshot.policy_groups;
        self.group_order = snapshot.group_order;
        self.rule_order = snapshot.rule_order;
        self.custom_groups = snapshot.custom_groups;
        self.chains = snapshot.chains;
        self.raw_custom_rules = snapshot.custom_rule_lines.join("\n");
        self.options.custom_rules =
            parse_custom_rule_lines(&self.raw_custom_rules).unwrap_or_default();
        self.rule_repair_needed = parse_custom_rule_lines(&self.raw_custom_rules).is_err();
    }

    pub fn active_template_snapshot(&self) -> TemplateSnapshot {
        let mut enabled_modules: Vec<String> = self.enabled_modules.iter().cloned().collect();
        enabled_modules.sort();
        let mut disabled_rule_sets: Vec<String> = self.disabled_rule_sets.iter().cloned().collect();
        disabled_rule_sets.sort();
        let custom_rule_lines: Vec<String> = self
            .raw_custom_rules
            .lines()
            .map(str::trim)
            .filter(|l| !l.is_empty())
            .map(str::to_string)
            .collect();
        TemplateSnapshot {
            preset: self.options.preset,
            enabled_modules,
            disabled_rule_sets,
            custom_rule_sets: self.custom_rule_sets.clone(),
            custom_rule_lines,
            rule_order: self.rule_order.clone(),
            dns: self.options.dns.clone(),
            dns_override: self.options.dns_override,
            rule_set_overrides: self.options.rule_set_overrides.clone(),
            listeners: self.options.listeners.clone(),
            extra_yaml: self.options.extra_yaml.clone(),
            rule_provider_base_url: self.options.rule_provider_base_url.clone(),
            policy_groups: self.policy_groups.clone(),
            group_order: self.group_order.clone(),
            rule_set_targets: self.rule_set_targets.clone(),
            custom_groups: self.custom_groups.clone(),
            chains: self.chains.clone(),
            test_url: self.options.test_url.clone(),
            test_interval: self.options.test_interval,
            test_tolerance: self.options.test_tolerance,
            mixed_port: self.options.mixed_port,
            allow_lan: self.options.allow_lan,
        }
    }

    pub fn current_profile_config(&self) -> ProfileConfig {
        ProfileConfig {
            routing: self.active_template_snapshot(),
            membership: self.profile_membership.clone(),
            node_order: Some(self.node_order.clone()),
            filename: self.subscription_filename.clone(),
        }
    }

    pub fn build_generate_options(&self) -> Result<GenerateOptions, String> {
        let snapshot = self.active_template_snapshot();
        let mut options = snapshot.generate_options(&self.options)?;
        options.node_order = self.node_order.clone();
        if let Some(defaults) = &self.global_defaults {
            defaults.apply(&mut options);
        }
        Ok(options)
    }

    pub fn projected_options(&self, store: &Mutex<Store>) -> Result<GenerateOptions, String> {
        let mut options = self.build_generate_options()?;
        let drafts = {
            let guard = lock_store(store);
            read_rule_content_drafts(&guard, self.profile_id)?
        };
        let choices = self.rule_choices();
        for change in collect_rule_body_changes(choices, &drafts).map_err(|err| err.message)? {
            options
                .rule_set_overrides
                .insert(change.binding.id, change.payload);
        }
        Ok(options)
    }

    pub fn projected_profile(
        &self,
        store: &Mutex<Store>,
        cache: &GenerationCache,
    ) -> Result<GeneratedProfile, String> {
        let options = self.projected_options(store)?;
        cache.generate(&self.nodes, &options)
    }

    pub fn save_active_profile(&self, store: &Mutex<Store>) -> Result<(), String> {
        if self.profile_id <= 0 {
            return Ok(());
        }
        let json =
            serde_json::to_string(&self.current_profile_config()).map_err(|e| e.to_string())?;
        let guard = store.lock().map_err(|e| e.to_string())?;
        if let Some(previous) = guard
            .get_profile_by_token(&self.profile_token)
            .map_err(|e| e.to_string())?
            && let Some(previous_json) = previous.options_json
        {
            validate_profile_recipe(&previous_json).map_err(|error| {
                format!("工作区原设置无法读取，已保留原设置和上次输出；请先修正分流：{error}")
            })?;
        }
        guard
            .save_profile_options(self.profile_id, &json)
            .map_err(|e| e.to_string())?;
        let _ = guard.set_setting(
            "node_order",
            &serde_json::to_string(&self.node_order).unwrap_or_default(),
        );
        let _ = guard.set_setting(
            "deleted_nodes",
            &serde_json::to_string(&self.deleted_nodes).unwrap_or_default(),
        );
        Ok(())
    }

    pub fn checkpoint_draft(&mut self, store: &Mutex<Store>) -> Result<(), String> {
        if self.profile_id <= 0 {
            return Ok(());
        }
        let vis_json = serde_json::to_string(&self.rule_visibility).map_err(|e| e.to_string())?;
        let draft = SavedDraft {
            snapshot: self.active_template_snapshot(),
            node_order: Some(self.node_order.clone()),
            name: self.profile_name.clone(),
            edit_id: None,
            raw_rules: self.raw_custom_rules.clone(),
            raw_advanced: String::new(),
        };
        let draft_json = serde_json::to_string(&draft).map_err(|e| e.to_string())?;
        let draft_key = format!("draft:{}", self.profile_id);
        let vis_key = format!("rule-visibility:{}", self.profile_id);
        let sel_key = format!("selected-template:{}", self.profile_id);
        let sel_val = self
            .selected_template_id
            .map(|id| id.to_string())
            .unwrap_or_default();

        if self
            .last_draft_checkpoint
            .as_ref()
            .is_some_and(|(k, v)| k == &draft_key && v == &draft_json)
        {
            return Ok(());
        }

        let guard = lock_store(store);
        if guard
            .get_setting(&vis_key)
            .map_err(|e| e.to_string())?
            .as_deref()
            != Some(vis_json.as_str())
        {
            guard
                .set_setting(&vis_key, &vis_json)
                .map_err(|e| e.to_string())?;
        }
        if guard
            .get_setting(&sel_key)
            .map_err(|e| e.to_string())?
            .as_deref()
            != Some(sel_val.as_str())
        {
            guard
                .set_setting(&sel_key, &sel_val)
                .map_err(|e| e.to_string())?;
        }
        if guard
            .get_setting(&draft_key)
            .map_err(|e| e.to_string())?
            .as_deref()
            != Some(draft_json.as_str())
        {
            guard
                .set_setting(&draft_key, &draft_json)
                .map_err(|e| e.to_string())?;
        }
        self.last_draft_checkpoint = Some((draft_key, draft_json));
        Ok(())
    }

    pub fn clear_saved_draft(&mut self, store: &Mutex<Store>) {
        if self.profile_id <= 0 {
            return;
        }
        let key = format!("draft:{}", self.profile_id);
        let _ = lock_store(store).set_setting(&key, "");
        self.last_draft_checkpoint = None;
    }

    pub fn apply_node_order(&mut self) {
        let ranks = positions(&self.node_order);
        self.nodes.sort_by_key(|node| {
            ranks
                .get(node.source_key.as_str())
                .copied()
                .unwrap_or(usize::MAX)
        });
        self.chains.sort_by_key(|chain| {
            ranks
                .get(chain_order_key(&chain.name).as_str())
                .copied()
                .unwrap_or(usize::MAX)
        });
    }

    pub fn rebuild_nodes(
        &mut self,
        store: &Mutex<Store>,
        subscriptions: &[StoredSubscription],
        parsed_sources: &ParseCache,
    ) -> Result<(), String> {
        let rebuilt = rebuild_nodes_from_store(
            store,
            subscriptions,
            self.profile_membership.as_ref(),
            parsed_sources,
            &self.deleted_nodes,
            &self.disabled_nodes,
            &self.node_order,
        )?;
        self.nodes = rebuilt.nodes;
        self.apply_node_order();
        self.source_import_report = rebuilt.reports;
        self.parse_warnings = rebuilt.warnings;
        self.regenerate(store)
    }

    pub fn regenerate(&mut self, store: &Mutex<Store>) -> Result<(), String> {
        if !self.rule_repair_needed {
            let _ = self.save_active_profile(store);
        }
        if self.nodes.is_empty() {
            self.gen_warnings = self.parse_warnings.clone();
            self.gen_warnings
                .push("没有可用节点，继续提供上次成功配置".into());
            self.restore_last_output(store);
            return Ok(());
        }
        let options = match self.build_generate_options() {
            Ok(options) => options,
            Err(err) => {
                self.restore_last_output(store);
                self.gen_warnings = vec![format!("生成或保存失败，继续提供上次成功配置：{err}")];
                return Ok(());
            }
        };
        match generate_and_save(store, self.profile_id, &self.nodes, &options) {
            Ok(profile) => {
                self.generation_report =
                    serde_json::to_string_pretty(&profile.trace).unwrap_or_default();
                self.preview = profile.yaml;
                self.stats = profile.stats;
                self.gen_warnings = profile.warnings;
            }
            Err(err) => {
                self.restore_last_output(store);
                self.gen_warnings = vec![format!("生成或保存失败，继续提供上次成功配置：{err}")];
            }
        }
        Ok(())
    }

    fn restore_last_output(&mut self, store: &Mutex<Store>) {
        if let Ok(Some(profile)) = lock_store(store).get_profile_by_token(&self.profile_token) {
            self.preview = profile.last_yaml.unwrap_or_default();
        }
    }

    pub fn resolved_group_name<'a>(&'a self, name: &'a str) -> &'a str {
        self.policy_groups
            .iter()
            .find(|group| group.builtin_name() == Some(name))
            .map(|group| group.name.as_str())
            .unwrap_or(name)
    }

    pub fn builtin_name<'a>(&'a self, name: &'a str) -> &'a str {
        self.policy_groups
            .iter()
            .find(|group| group.name == name)
            .and_then(PolicyGroupSpec::builtin_name)
            .unwrap_or(name)
    }

    pub fn group_items(&self) -> Vec<WorkspaceGroupItem> {
        group_items(
            &self.policy_groups,
            &self.custom_groups,
            &self.enabled_modules,
            &self.group_order,
        )
    }

    pub fn node_items(&self) -> Vec<WorkspaceNodeItem> {
        node_items(&self.nodes, &self.chains, &self.node_order)
    }

    pub fn default_builtin_spec(&self, module: &catalog::Module) -> PolicyGroupSpec {
        let is_core_active = |builtin_name: &str| {
            !self
                .policy_groups
                .iter()
                .any(|g| g.builtin_name() == Some(builtin_name) && (g.disabled || g.removed))
        };
        let select_name = is_core_active(rule_catalog::SELECT_GROUP)
            .then(|| self.resolved_group_name(rule_catalog::SELECT_GROUP));
        let auto_name = is_core_active("自动选择").then(|| self.resolved_group_name("自动选择"));
        let kind = match module.kind {
            catalog::ModuleKind::Auto => GroupKind::UrlTest,
            _ => GroupKind::Select,
        };
        PolicyGroupSpec {
            id: format!("builtin:{}", module.name),
            name: module.name.to_string(),
            kind,
            members: default_builtin_policy_group_members(module.kind, select_name, auto_name),
            include_all_nodes: catalog::default_includes_all_nodes(module),
            builtin: true,
            ..Default::default()
        }
    }

    pub fn effective_policy_group_spec(&self, group_id_or_name: &str) -> Option<PolicyGroupSpec> {
        let lookup = group_id_or_name
            .strip_prefix("builtin:")
            .unwrap_or(group_id_or_name);
        if let Some(spec) = self.policy_groups.iter().find(|g| {
            g.id == group_id_or_name
                || g.name == group_id_or_name
                || g.builtin_name() == Some(lookup)
        }) {
            return Some(spec.clone());
        }
        catalog::MODULES
            .iter()
            .find(|m| {
                !matches!(m.kind, catalog::ModuleKind::Region(_))
                    && (m.id == lookup || m.name == lookup)
            })
            .map(|module| self.default_builtin_spec(module))
    }

    pub fn member_count_index(&self) -> MemberCountIndex<'_> {
        let active_nodes: HashSet<&str> = self
            .nodes
            .iter()
            .filter(|n| n.enabled)
            .map(Node::name)
            .chain(
                self.chains
                    .iter()
                    .filter(|c| !c.disabled)
                    .map(|c| c.name.as_str()),
            )
            .collect();
        let disabled: HashSet<&str> = self
            .nodes
            .iter()
            .filter(|n| !n.enabled)
            .map(Node::name)
            .chain(
                self.chains
                    .iter()
                    .filter(|c| c.disabled)
                    .map(|c| c.name.as_str()),
            )
            .chain(
                self.custom_groups
                    .iter()
                    .filter(|g| g.disabled)
                    .map(|g| g.name.as_str()),
            )
            .chain(
                self.policy_groups
                    .iter()
                    .filter(|g| g.disabled || g.removed)
                    .map(|g| g.name.as_str()),
            )
            .collect();
        MemberCountIndex {
            active_nodes,
            disabled,
        }
    }

    pub fn selected_members_for_spec(&self, spec: &PolicyGroupSpec) -> Vec<String> {
        let ordered_nodes =
            ordered_node_and_chain_names(&self.nodes, &self.chains, &self.node_order);
        let node_ranks: HashMap<&str, usize> = ordered_nodes
            .iter()
            .enumerate()
            .map(|(index, name)| (name.as_str(), index))
            .collect();
        let mut members = resolve_policy_group_members(spec, &ordered_nodes, &node_ranks);
        let disabled: HashSet<&str> = self
            .nodes
            .iter()
            .filter(|n| !n.enabled)
            .map(Node::name)
            .chain(
                self.chains
                    .iter()
                    .filter(|c| c.disabled)
                    .map(|c| c.name.as_str()),
            )
            .chain(
                self.custom_groups
                    .iter()
                    .filter(|g| g.disabled)
                    .map(|g| g.name.as_str()),
            )
            .chain(
                self.policy_groups
                    .iter()
                    .filter(|g| g.disabled || g.removed)
                    .map(|g| g.name.as_str()),
            )
            .collect();
        members.retain(|member| !disabled.contains(member.as_str()));
        members
    }

    pub fn selected_members(&self, group_index: usize) -> Vec<String> {
        let Some(group) = self.policy_groups.get(group_index) else {
            return Vec::new();
        };
        self.selected_members_for_spec(group)
    }

    fn is_node_or_chain_name(&self, name: &str) -> bool {
        self.nodes.iter().any(|n| n.name() == name) || self.chains.iter().any(|c| c.name == name)
    }

    fn would_create_group_cycle(&self, group_name: &str, candidate: &str) -> bool {
        if group_name == candidate {
            return true;
        }
        let mut edges: HashMap<String, Vec<String>> = HashMap::new();
        for item in self.group_items() {
            if item.filter.is_some() || !item.enabled {
                continue;
            }
            if let Some(spec) = self.effective_policy_group_spec(&item.name) {
                edges.insert(item.name, spec.members);
            }
        }
        if !edges.contains_key(candidate) {
            return false;
        }
        let mut stack = vec![candidate.to_string()];
        let mut visited = HashSet::new();
        while let Some(current) = stack.pop() {
            if current == group_name {
                return true;
            }
            if !visited.insert(current.clone()) {
                continue;
            }
            if let Some(next_members) = edges.get(&current) {
                for next in next_members {
                    if edges.contains_key(next) || next == group_name {
                        stack.push(next.clone());
                    }
                }
            }
        }
        false
    }

    pub fn active_rule_targets(&self) -> Vec<String> {
        let mut targets: Vec<String> = ["DIRECT", "REJECT", "REJECT-DROP"]
            .into_iter()
            .map(str::to_string)
            .collect();
        targets.extend(
            catalog::MODULES
                .iter()
                .filter(|module| {
                    (self.enabled_modules.contains(module.id)
                        || matches!(module.id, "select" | "auto" | "final"))
                        && !matches!(module.kind, catalog::ModuleKind::Region(_))
                        && !self.policy_groups.iter().any(|group| {
                            group.builtin_name() == Some(module.name)
                                && (group.disabled || group.removed)
                        })
                })
                .map(|module| self.resolved_group_name(module.name).to_string()),
        );
        targets.extend(
            self.policy_groups
                .iter()
                .filter(|group| !group.disabled && !group.removed)
                .map(|group| group.name.clone()),
        );
        targets.extend(
            self.custom_groups
                .iter()
                .filter(|group| !group.disabled)
                .map(|group| group.name.clone()),
        );
        targets.extend(
            self.chains
                .iter()
                .filter(|group| !group.disabled)
                .map(|group| group.name.clone()),
        );
        let mut seen = HashSet::new();
        targets.retain(|target| seen.insert(target.clone()));
        targets
    }

    pub fn rule_choices(&self) -> Vec<WorkspaceRuleChoice> {
        let mut choices = Vec::new();
        let mut seen = HashSet::new();
        let active_targets: HashSet<_> = self.active_rule_targets().into_iter().collect();

        for binding in &self.custom_rule_sets {
            seen.insert(binding.id.clone());
            let source = rule_catalog::SOURCES
                .iter()
                .find(|source| {
                    source
                        .entries
                        .iter()
                        .any(|entry| format!("{}-{}", source.id, entry.id) == binding.id)
                })
                .map(|source| source.name)
                .unwrap_or("自定义链接");
            choices.push(WorkspaceRuleChoice {
                binding: binding.clone(),
                source: source.into(),
                active: !self.disabled_rule_sets.contains(&binding.id)
                    && active_targets.contains(&binding.target),
            });
        }

        for module in catalog::MODULES
            .iter()
            .filter(|module| !matches!(module.kind, catalog::ModuleKind::Region(_)))
        {
            for spec in module.rule_sets {
                if !seen.insert(spec.id.into()) {
                    continue;
                }
                let target = self
                    .rule_set_targets
                    .get(spec.id)
                    .cloned()
                    .unwrap_or_else(|| self.resolved_group_name(module.name).into());
                let active = !self.disabled_rule_sets.contains(spec.id)
                    && active_targets.contains(&target)
                    && (self.enabled_modules.contains(module.id)
                        || target != self.resolved_group_name(module.name));
                choices.push(WorkspaceRuleChoice {
                    binding: RuleSetBinding {
                        id: spec.id.into(),
                        name: rule_set_label(spec.id),
                        url: format!(
                            "{}/{}",
                            self.options.rule_provider_base_url.trim_end_matches('/'),
                            spec.path
                        ),
                        behavior: spec.behavior.as_str().into(),
                        format: "mrs".into(),
                        target,
                        no_resolve: spec.no_resolve,
                    },
                    source: "内置规则".into(),
                    active,
                });
            }
        }

        for source in rule_catalog::SOURCES {
            for entry in source.entries {
                let id = format!("{}-{}", source.id, entry.id);
                if !seen.insert(id) {
                    continue;
                }
                choices.push(WorkspaceRuleChoice {
                    binding: rule_catalog::binding_for(
                        source,
                        entry,
                        rule_catalog::mirror_from_base(&self.options.rule_provider_base_url),
                        &self.options.rule_provider_base_url,
                        &self.enabled_modules,
                    ),
                    source: source.name.into(),
                    active: false,
                });
            }
        }
        choices
    }

    pub fn restore_deleted_node_keys(&mut self, store: &Mutex<Store>, keys: &[String]) {
        let mut changed = false;
        for key in keys {
            changed |= self.deleted_nodes.remove(key);
        }
        if changed {
            let _ = lock_store(store).set_setting(
                "deleted_nodes",
                &serde_json::to_string(&self.deleted_nodes).unwrap_or_default(),
            );
        }
    }

    fn node_override_for(node: &Node) -> Result<NodeOverride, String> {
        let sub_id = node
            .source_id
            .parse::<i64>()
            .map_err(|_| format!("节点来源 ID 无效：{}", node.source_id))?;
        let extras = node.proxy.to_yaml_text().map_err(|e| e.to_string())?;
        Ok(NodeOverride {
            sub_id,
            node_key: node.source_key.clone(),
            alias: Some(node.name().to_string()),
            enabled: Some(node.enabled),
            listen_port: node.listen_port,
            sort_order: None,
            extras: Some(extras),
        })
    }

    pub fn toggle_node_enabled(
        &mut self,
        store: &Mutex<Store>,
        node_key: &str,
        enabled: bool,
    ) -> Result<(), String> {
        let index = self
            .nodes
            .iter()
            .position(|n| n.source_key == node_key)
            .ok_or("找不到指定节点")?;
        if !enabled {
            let node_ref = self.nodes[index].clone();
            for chain in &mut self.chains {
                if crate::template::chain_uses_node(chain, &node_ref) {
                    chain.disabled = true;
                }
            }
        }
        self.nodes[index].enabled = enabled;
        if enabled {
            self.disabled_nodes.remove(node_key);
        } else {
            self.disabled_nodes.insert(node_key.to_string());
        }
        let ov = Self::node_override_for(&self.nodes[index])?;
        lock_store(store)
            .save_routing_profile_with_node_overrides(&HashMap::new(), None, None, &[ov])
            .map_err(|e| e.to_string())?;
        self.regenerate(store)
    }

    pub fn batch_toggle_nodes(
        &mut self,
        store: &Mutex<Store>,
        node_keys: &[String],
        mode: BatchToggleMode,
    ) -> Result<u32, String> {
        let keys: HashSet<&str> = node_keys.iter().map(String::as_str).collect();
        let mut overrides = Vec::new();
        for node in &mut self.nodes {
            if !keys.contains(node.source_key.as_str()) {
                continue;
            }
            let next = match mode {
                BatchToggleMode::Enable => true,
                BatchToggleMode::Disable => false,
                BatchToggleMode::Invert => !node.enabled,
            };
            if node.enabled != next {
                node.enabled = next;
                if next {
                    self.disabled_nodes.remove(&node.source_key);
                } else {
                    self.disabled_nodes.insert(node.source_key.clone());
                }
                overrides.push(Self::node_override_for(node)?);
            }
        }
        let count = overrides.len() as u32;
        if count > 0 {
            lock_store(store)
                .save_routing_profile_with_node_overrides(&HashMap::new(), None, None, &overrides)
                .map_err(|e| e.to_string())?;
            self.regenerate(store)?;
        }
        Ok(count)
    }

    pub fn batch_rename_nodes(
        &mut self,
        store: &Mutex<Store>,
        input: &BatchRenameInput,
    ) -> Result<u32, String> {
        if input.prefix.is_empty() && input.find.is_empty() {
            return Err("请填写统一前缀或查找文本".into());
        }
        let keys: HashSet<&str> = input.node_keys.iter().map(String::as_str).collect();
        if keys.is_empty() {
            return Err("当前没有匹配的节点".into());
        }
        let previous_nodes = self.nodes.clone();
        let mut snapshot = self.active_template_snapshot();
        let mut used_names: HashSet<String> = self
            .nodes
            .iter()
            .filter(|n| !keys.contains(n.source_key.as_str()))
            .map(|n| n.name().to_string())
            .collect();
        let mut changed = Vec::new();
        let mut rename_pairs = Vec::new();
        for node in &mut self.nodes {
            if !keys.contains(node.source_key.as_str()) {
                continue;
            }
            let old = node.name().to_string();
            let mut next = if input.find.is_empty() {
                old.clone()
            } else {
                old.replace(&input.find, &input.replace)
            };
            if !input.prefix.is_empty() && !next.starts_with(&input.prefix) {
                next = format!("{}{next}", input.prefix);
            }
            let next = next.trim().to_string();
            if next.is_empty() {
                self.nodes = previous_nodes;
                return Err(format!("节点「{old}」替换后名称为空"));
            }
            let mut unique = next.clone();
            let mut suffix = 2;
            while !used_names.insert(unique.clone()) {
                unique = format!("{next} #{suffix}");
                suffix += 1;
            }
            if unique != old {
                let old_node = node.clone();
                node.set_name(unique.clone());
                node.region = detect_region(&unique);
                for chain in &mut snapshot.chains {
                    rename_chain_node(chain, &old_node, &unique);
                }
                rename_pairs.push((old, unique));
                changed.push(node.clone());
            }
        }
        if changed.is_empty() {
            return Ok(0);
        }
        let placeholders: Vec<(String, String, String)> = rename_pairs
            .into_iter()
            .enumerate()
            .map(|(idx, (old, new))| (old, format!("__swiftsub_rename_{idx}__"), new))
            .collect();
        for (old, tmp, _) in &placeholders {
            retarget_snapshot(&mut snapshot, old, tmp);
            retarget_rule_lines(&mut self.rule_visibility.disabled_manual, old, tmp);
        }
        for (_, tmp, new) in &placeholders {
            retarget_snapshot(&mut snapshot, tmp, new);
            retarget_rule_lines(&mut self.rule_visibility.disabled_manual, tmp, new);
        }
        let mut overrides = Vec::with_capacity(changed.len());
        for node in &changed {
            overrides.push(Self::node_override_for(node)?);
        }
        lock_store(store)
            .save_routing_profile_with_node_overrides(&HashMap::new(), None, None, &overrides)
            .map_err(|e| e.to_string())?;
        self.apply_snapshot_fields(snapshot);
        self.regenerate(store)?;
        Ok(changed.len() as u32)
    }

    pub fn save_node_edit(
        &mut self,
        store: &Mutex<Store>,
        node_key: &str,
        new_name: &str,
        proxy_yaml: &str,
    ) -> Result<(), String> {
        let new_name = new_name.trim();
        if new_name.is_empty() {
            return Err("节点名称不能为空".into());
        }
        let index = self
            .nodes
            .iter()
            .position(|n| n.source_key == node_key)
            .ok_or("找不到指定节点")?;
        let mut edited_proxy = Proxy::from_yaml_text(proxy_yaml).map_err(|e| e.to_string())?;
        edited_proxy.set_name(new_name.to_string());
        if let Some(issue) = edited_proxy.fatal_issue() {
            return Err(format!("节点配置无效：{issue}"));
        }
        if self
            .nodes
            .iter()
            .enumerate()
            .any(|(i, n)| i != index && n.name() == new_name)
        {
            return Err(format!("节点名称「{new_name}」已存在"));
        }
        let old_node = self.nodes[index].clone();
        let old_name = old_node.name().to_string();
        let mut snapshot = self.active_template_snapshot();
        if old_name != new_name {
            retarget_snapshot(&mut snapshot, &old_name, new_name);
            retarget_rule_lines(
                &mut self.rule_visibility.disabled_manual,
                &old_name,
                new_name,
            );
            for chain in &mut snapshot.chains {
                rename_chain_node(chain, &old_node, new_name);
            }
        }
        self.nodes[index].proxy = edited_proxy;
        self.nodes[index].region = detect_region(new_name);
        let ov = Self::node_override_for(&self.nodes[index])?;
        lock_store(store)
            .save_routing_profile_with_node_overrides(&HashMap::new(), None, None, &[ov])
            .map_err(|e| e.to_string())?;
        self.apply_snapshot_fields(snapshot);
        self.regenerate(store)
    }

    pub fn reorder_node(
        &mut self,
        store: &Mutex<Store>,
        from_key: &str,
        to_key: &str,
    ) -> Result<(), String> {
        let visible: Vec<String> = self.node_items().into_iter().map(|i| i.key).collect();
        let Some(order) = moved_order(&self.node_order, &visible, from_key, to_key) else {
            return Ok(());
        };
        self.node_order = order;
        self.apply_node_order();
        self.regenerate(store)
    }

    pub fn export_node_share_link(&self, node_key: &str) -> Result<String, String> {
        let node = self
            .nodes
            .iter()
            .find(|n| n.source_key == node_key)
            .ok_or("找不到指定节点")?;
        node.proxy
            .to_share_link()
            .ok_or_else(|| format!("协议 {} 暂不支持导出标准分享链接", node.proxy.kind()))
    }

    pub fn create_policy_group(
        &mut self,
        store: &Mutex<Store>,
        name: &str,
        kind: GroupKind,
    ) -> Result<String, String> {
        let name = name.trim().to_string();
        if name.is_empty() {
            return Err("请输入策略组名称".into());
        }
        if matches!(
            name.as_str(),
            "DIRECT" | "REJECT" | "REJECT-DROP" | "PASS" | "COMPATIBLE" | "GLOBAL"
        ) || self
            .policy_groups
            .iter()
            .any(|g| !g.removed && g.name == name)
            || self.custom_groups.iter().any(|g| g.name == name)
            || self.chains.iter().any(|c| c.name == name)
            || self.nodes.iter().any(|n| n.name() == name)
            || catalog::MODULES.iter().any(|m| m.name == name)
        {
            return Err(format!("策略组「{name}」已存在或与系统/节点名称冲突"));
        }
        let id = format!("custom-{}", uuid::Uuid::new_v4().simple());
        let default_members = if kind == GroupKind::Select {
            vec!["DIRECT".into(), "REJECT".into()]
        } else {
            Vec::new()
        };
        self.policy_groups.push(PolicyGroupSpec {
            id: id.clone(),
            name: name.clone(),
            kind,
            members: default_members,
            include_all_nodes: true,
            ..Default::default()
        });
        self.group_order.push(name);
        self.regenerate(store)?;
        Ok(id)
    }

    pub fn restore_builtin_group(
        &mut self,
        store: &Mutex<Store>,
        module_id: &str,
    ) -> Result<(), String> {
        let module = catalog::module(module_id).ok_or("未知内置策略组")?;
        self.enabled_modules.insert(module.id.to_string());
        if let Some(group) = self
            .policy_groups
            .iter_mut()
            .find(|g| g.builtin_name() == Some(module.name))
        {
            group.removed = false;
            group.disabled = false;
        }
        self.regenerate(store)
    }

    fn ensure_policy_group_spec(&mut self, group_id_or_name: &str) -> Result<usize, String> {
        let lookup = group_id_or_name
            .strip_prefix("builtin:")
            .unwrap_or(group_id_or_name);
        if let Some(idx) = self.policy_groups.iter().position(|g| {
            g.id == group_id_or_name
                || g.name == group_id_or_name
                || g.builtin_name() == Some(lookup)
        }) {
            return Ok(idx);
        }
        if let Some(module) = catalog::MODULES.iter().find(|m| {
            !matches!(m.kind, catalog::ModuleKind::Region(_))
                && (m.id == lookup || m.name == lookup)
        }) {
            let spec = self.default_builtin_spec(module);
            self.policy_groups.push(spec);
            return Ok(self.policy_groups.len() - 1);
        }
        Err(format!("找不到策略组：{group_id_or_name}"))
    }

    pub fn update_policy_group_settings(
        &mut self,
        store: &Mutex<Store>,
        input: UpdatePolicyGroupInput,
    ) -> Result<(), String> {
        let new_name = input.name.trim().to_string();
        if new_name.is_empty() {
            return Err("策略组名称不能为空".into());
        }
        let idx = self.ensure_policy_group_spec(&input.group_id)?;
        let old_name = self.policy_groups[idx].name.clone();
        if old_name != new_name {
            if matches!(
                new_name.as_str(),
                "DIRECT" | "REJECT" | "REJECT-DROP" | "PASS" | "COMPATIBLE" | "GLOBAL"
            ) || self
                .policy_groups
                .iter()
                .enumerate()
                .any(|(i, g)| i != idx && !g.removed && g.name == new_name)
                || self.custom_groups.iter().any(|g| g.name == new_name)
                || self.chains.iter().any(|c| c.name == new_name)
                || self.nodes.iter().any(|n| n.name() == new_name)
            {
                return Err(format!("策略组「{new_name}」已存在或与系统/节点名称冲突"));
            }
            let mut snapshot = self.active_template_snapshot();
            snapshot.policy_groups[idx].name = new_name.clone();
            retarget_snapshot(&mut snapshot, &old_name, &new_name);
            retarget_rule_lines(
                &mut self.rule_visibility.disabled_manual,
                &old_name,
                &new_name,
            );
            self.apply_snapshot_fields(snapshot);
        }
        let group = &mut self.policy_groups[idx];
        group.description = input.description;
        group.kind = input.kind;
        group.test_url = input.test_url.filter(|s| !s.trim().is_empty());
        group.test_interval = input.test_interval;
        group.tolerance = input.test_tolerance;
        group.strategy = input.strategy.filter(|s| !s.trim().is_empty());
        self.regenerate(store)
    }

    pub fn reset_builtin_group_defaults(
        &mut self,
        store: &Mutex<Store>,
        group_id: &str,
    ) -> Result<(), String> {
        let idx = self.ensure_policy_group_spec(group_id)?;
        let builtin_name = self.policy_groups[idx]
            .builtin_name()
            .ok_or("仅内置策略组支持恢复默认参数")?
            .to_string();
        let module = catalog::MODULES
            .iter()
            .find(|m| m.name == builtin_name)
            .ok_or("找不到内置模块定义")?;
        let group = &mut self.policy_groups[idx];
        group.kind = match module.kind {
            catalog::ModuleKind::Auto => GroupKind::UrlTest,
            _ => GroupKind::Select,
        };
        group.description.clear();
        group.test_url = None;
        group.test_interval = None;
        group.tolerance = None;
        group.strategy = None;
        self.regenerate(store)
    }

    pub fn toggle_policy_group(
        &mut self,
        store: &Mutex<Store>,
        group_id: &str,
        enabled: bool,
    ) -> Result<(), String> {
        let idx = self.ensure_policy_group_spec(group_id)?;
        if !enabled
            && self.policy_groups[idx]
                .builtin_name()
                .is_some_and(|n| n == rule_catalog::SELECT_GROUP)
        {
            return Err("核心「节点选择」策略组不可停用".into());
        }
        self.policy_groups[idx].disabled = !enabled;
        self.regenerate(store)
    }

    pub fn delete_policy_group(
        &mut self,
        store: &Mutex<Store>,
        group_id: &str,
    ) -> Result<(), String> {
        let idx = self.ensure_policy_group_spec(group_id)?;
        if self.policy_groups[idx]
            .builtin_name()
            .is_some_and(|n| matches!(n, "节点选择" | "自动选择" | "漏网之鱼"))
        {
            return Err("核心基础策略组不可删除".into());
        }
        let old_name = self.policy_groups[idx].name.clone();
        let fallback = self
            .resolved_group_name(rule_catalog::SELECT_GROUP)
            .to_string();
        let mut snapshot = self.active_template_snapshot();
        if snapshot.policy_groups[idx].builtin {
            snapshot.policy_groups[idx].removed = true;
            snapshot.policy_groups[idx].disabled = true;
            if let Some(bn) = snapshot.policy_groups[idx].builtin_name()
                && let Some(module) = catalog::MODULES.iter().find(|m| m.name == bn)
            {
                snapshot.enabled_modules.retain(|id| id != module.id);
            }
        } else {
            snapshot.policy_groups.remove(idx);
        }
        for group in &mut snapshot.policy_groups {
            group.excluded_members.retain(|m| m != &old_name);
        }
        retarget_snapshot(&mut snapshot, &old_name, &fallback);
        retarget_rule_lines(
            &mut self.rule_visibility.disabled_manual,
            &old_name,
            &fallback,
        );
        self.apply_snapshot_fields(snapshot);
        self.regenerate(store)
    }

    pub fn reorder_policy_group(
        &mut self,
        store: &Mutex<Store>,
        from_name: &str,
        to_name: &str,
    ) -> Result<(), String> {
        let visible: Vec<String> = self.group_items().into_iter().map(|i| i.name).collect();
        let Some(order) = moved_order(&self.group_order, &visible, from_name, to_name) else {
            return Ok(());
        };
        self.group_order = order;
        self.regenerate(store)
    }

    pub fn set_group_include_all_nodes(
        &mut self,
        store: &Mutex<Store>,
        group_id: &str,
        include_all: bool,
    ) -> Result<(), String> {
        let idx = self.ensure_policy_group_spec(group_id)?;
        let node_or_chain_names: HashSet<String> = self
            .nodes
            .iter()
            .map(|n| n.name().to_string())
            .chain(self.chains.iter().map(|c| c.name.clone()))
            .collect();
        let group = &mut self.policy_groups[idx];
        group.include_all_nodes = include_all;
        group.excluded_members.clear();
        group.members.retain(|m| !node_or_chain_names.contains(m));
        self.regenerate(store)
    }

    pub fn set_group_member(
        &mut self,
        store: &Mutex<Store>,
        group_id: &str,
        member: &str,
        included: bool,
    ) -> Result<(), String> {
        let idx = self.ensure_policy_group_spec(group_id)?;
        let group_name = self.policy_groups[idx].name.clone();
        if member == group_name {
            return Err("策略组不能引用自身".into());
        }
        if included && self.would_create_group_cycle(&group_name, member) {
            return Err(format!(
                "不能添加「{member}」：会与「{group_name}」形成循环引用"
            ));
        }
        let is_node_or_chain = self.is_node_or_chain_name(member);
        let group = &mut self.policy_groups[idx];
        if included {
            group.excluded_members.retain(|m| m != member);
            if !(group.include_all_nodes && is_node_or_chain)
                && !group.members.iter().any(|m| m == member)
            {
                group.members.push(member.to_string());
            }
        } else if group.include_all_nodes && is_node_or_chain {
            group.members.retain(|m| m != member);
            if !group.excluded_members.iter().any(|m| m == member) {
                group.excluded_members.push(member.to_string());
            }
        } else {
            group.members.retain(|m| m != member);
            group.excluded_members.retain(|m| m != member);
        }
        self.regenerate(store)
    }

    pub fn batch_set_group_members(
        &mut self,
        store: &Mutex<Store>,
        group_id: &str,
        members: &[String],
        included: bool,
    ) -> Result<(), String> {
        let idx = self.ensure_policy_group_spec(group_id)?;
        let group_name = self.policy_groups[idx].name.clone();
        let node_or_chain_names: HashSet<String> = self
            .nodes
            .iter()
            .map(|n| n.name().to_string())
            .chain(self.chains.iter().map(|c| c.name.clone()))
            .collect();
        let cycle_blocked: HashSet<&str> = if included {
            members
                .iter()
                .filter(|m| {
                    m.as_str() == group_name || self.would_create_group_cycle(&group_name, m)
                })
                .map(String::as_str)
                .collect()
        } else {
            HashSet::new()
        };
        let group = &mut self.policy_groups[idx];
        if included {
            let add_set: HashSet<&str> = members
                .iter()
                .filter(|m| !cycle_blocked.contains(m.as_str()))
                .map(String::as_str)
                .collect();
            group
                .excluded_members
                .retain(|m| !add_set.contains(m.as_str()));
            for member in members {
                if cycle_blocked.contains(member.as_str()) {
                    continue;
                }
                if !(group.include_all_nodes && node_or_chain_names.contains(member))
                    && !group.members.iter().any(|m| m == member)
                {
                    group.members.push(member.clone());
                }
            }
        } else {
            let remove_set: HashSet<&str> = members.iter().map(String::as_str).collect();
            group.members.retain(|m| !remove_set.contains(m.as_str()));
            if group.include_all_nodes {
                for member in members {
                    if node_or_chain_names.contains(member)
                        && !group.excluded_members.iter().any(|m| m == member)
                    {
                        group.excluded_members.push(member.clone());
                    }
                }
            } else {
                group
                    .excluded_members
                    .retain(|m| !remove_set.contains(m.as_str()));
            }
        }
        self.regenerate(store)
    }

    pub fn reorder_group_member(
        &mut self,
        store: &Mutex<Store>,
        group_id: &str,
        from_member: &str,
        to_member: &str,
    ) -> Result<(), String> {
        let idx = self.ensure_policy_group_spec(group_id)?;
        let members = self.selected_members(idx);
        let Some(order) = moved_order(&members, &members, from_member, to_member) else {
            return Ok(());
        };
        self.policy_groups[idx].members = order;
        self.regenerate(store)
    }

    pub fn upsert_filter_group(
        &mut self,
        store: &Mutex<Store>,
        input: UpsertFilterGroupInput,
    ) -> Result<(), String> {
        let name = input.name.trim().to_string();
        if name.is_empty() {
            return Err("请输入筛选组名称".into());
        }
        if let Some(orig) = input.original_name {
            let idx = self
                .custom_groups
                .iter()
                .position(|g| g.name == orig)
                .ok_or("找不到指定筛选组")?;
            if orig != name {
                let mut snapshot = self.active_template_snapshot();
                snapshot.custom_groups[idx].name = name.clone();
                snapshot.custom_groups[idx].filter = input.filter;
                retarget_snapshot(&mut snapshot, &orig, &name);
                self.apply_snapshot_fields(snapshot);
            } else {
                self.custom_groups[idx].filter = input.filter;
            }
        } else {
            if self.custom_groups.iter().any(|g| g.name == name)
                || self
                    .policy_groups
                    .iter()
                    .any(|g| !g.removed && g.name == name)
                || self.chains.iter().any(|c| c.name == name)
                || self.nodes.iter().any(|n| n.name() == name)
            {
                return Err(format!("分组名称「{name}」已存在或与节点名称冲突"));
            }
            self.custom_groups
                .push(CustomGroupSpec::new(name.clone(), input.filter));
            self.group_order.push(name);
        }
        self.regenerate(store)
    }

    pub fn delete_filter_group(&mut self, store: &Mutex<Store>, name: &str) -> Result<(), String> {
        let idx = self
            .custom_groups
            .iter()
            .position(|g| g.name == name)
            .ok_or("找不到指定筛选组")?;
        let fallback = self
            .resolved_group_name(rule_catalog::SELECT_GROUP)
            .to_string();
        let mut snapshot = self.active_template_snapshot();
        snapshot.custom_groups.remove(idx);
        retarget_snapshot(&mut snapshot, name, &fallback);
        self.apply_snapshot_fields(snapshot);
        self.regenerate(store)
    }

    pub fn upsert_chain(
        &mut self,
        store: &Mutex<Store>,
        input: UpsertChainInput,
    ) -> Result<(), String> {
        let name = input.name.trim().to_string();
        if name.is_empty() {
            return Err("请输入链式代理名称".into());
        }
        if input.entry_node == input.landing_node && input.hops.len() < 2 {
            return Err("入口节点与出口节点不能相同".into());
        }
        if input.hops.len() > 16 {
            return Err("链式代理最多支持 16 跳".into());
        }
        let mut chain = ChainSpec::new(
            name.clone(),
            input.entry_node,
            input.entry_name,
            input.landing_node,
            input.landing_name,
        );
        if input.hops.len() >= 2 {
            let mut seen = HashSet::new();
            for hop in &input.hops {
                if !seen.insert(hop.as_str()) {
                    return Err(format!("链式代理节点不能重复：{hop}"));
                }
            }
            chain.hops = input.hops;
        }
        if matches!(
            name.as_str(),
            "DIRECT" | "REJECT" | "REJECT-DROP" | "PASS" | "COMPATIBLE" | "GLOBAL"
        ) || name.contains([',', '\n', '\r'])
        {
            return Err(format!("链式代理名称无效：{name}"));
        }
        let name_changed = input.original_name.as_deref() != Some(name.as_str());
        if name_changed
            && (self.chains.iter().any(|c| c.name == name)
                || self.nodes.iter().any(|n| n.name() == name)
                || self
                    .policy_groups
                    .iter()
                    .any(|g| !g.removed && g.name == name)
                || self.custom_groups.iter().any(|g| g.name == name)
                || self.group_items().iter().any(|item| item.name == name))
        {
            return Err(format!("链式代理「{name}」已存在或与节点/策略组重名"));
        }
        if let Some(orig) = input.original_name {
            let idx = self
                .chains
                .iter()
                .position(|c| c.name == orig)
                .ok_or("找不到指定链式代理")?;
            if orig != name {
                let mut snapshot = self.active_template_snapshot();
                snapshot.chains[idx] = chain;
                retarget_snapshot(&mut snapshot, &orig, &name);
                self.apply_snapshot_fields(snapshot);
                let old_key = chain_order_key(&orig);
                let new_key = chain_order_key(&name);
                for key in &mut self.node_order {
                    if *key == old_key {
                        *key = new_key.clone();
                    }
                }
            } else {
                self.chains[idx] = chain;
            }
        } else {
            self.chains.push(chain);
            if !self.node_order.is_empty() {
                self.node_order.push(chain_order_key(&name));
            }
        }
        self.regenerate(store)
    }

    pub fn toggle_chain(
        &mut self,
        store: &Mutex<Store>,
        name: &str,
        enabled: bool,
    ) -> Result<(), String> {
        let chain = self
            .chains
            .iter_mut()
            .find(|c| c.name == name)
            .ok_or("找不到指定链式代理")?;
        chain.disabled = !enabled;
        self.regenerate(store)
    }

    pub fn delete_chain(&mut self, store: &Mutex<Store>, name: &str) -> Result<(), String> {
        let idx = self
            .chains
            .iter()
            .position(|c| c.name == name)
            .ok_or("找不到指定链式代理")?;
        let fallback = self
            .resolved_group_name(rule_catalog::SELECT_GROUP)
            .to_string();
        let mut snapshot = self.active_template_snapshot();
        snapshot.chains.remove(idx);
        for group in &mut snapshot.policy_groups {
            group.excluded_members.retain(|m| m != name);
        }
        retarget_snapshot(&mut snapshot, name, &fallback);
        self.apply_snapshot_fields(snapshot);
        self.node_order.retain(|k| k != &chain_order_key(name));
        self.regenerate(store)
    }

    pub fn set_dns_override(&mut self, store: &Mutex<Store>, enabled: bool) -> Result<(), String> {
        self.options.dns_override = enabled;
        self.regenerate(store)
    }

    pub fn add_catalog_rules_to_group(
        &mut self,
        store: &Mutex<Store>,
        target_group: &str,
        rule_ids: &[String],
    ) -> Result<(), String> {
        let id_set: HashSet<&str> = rule_ids.iter().map(String::as_str).collect();
        let choices: Vec<_> = self
            .rule_choices()
            .into_iter()
            .filter(|c| id_set.contains(c.binding.id.as_str()))
            .collect();
        if choices.is_empty() {
            return Ok(());
        }
        // Activate target built-in module if needed without turning on its other rules.
        let bn = self.builtin_name(target_group).to_string();
        if let Some(module) = catalog::MODULES.iter().find(|m| m.name == bn)
            && self.enabled_modules.insert(module.id.to_string())
        {
            for spec in module.rule_sets {
                self.disabled_rule_sets.insert(spec.id.to_string());
            }
        }
        if let Some(group) = self
            .policy_groups
            .iter_mut()
            .find(|g| g.name == target_group)
        {
            group.disabled = false;
            group.removed = false;
        }
        for choice in choices {
            let id = choice.binding.id.clone();
            if let Some(binding) = self.custom_rule_sets.iter_mut().find(|b| b.id == id) {
                binding.target = target_group.to_string();
            } else if catalog::MODULES
                .iter()
                .any(|m| m.rule_sets.iter().any(|s| s.id == id))
            {
                self.rule_set_targets
                    .insert(id.clone(), target_group.to_string());
            } else {
                let mut binding = choice.binding;
                binding.target = target_group.to_string();
                self.custom_rule_sets.push(binding);
            }
            self.disabled_rule_sets.remove(&id);
            self.rule_visibility.disabled_sets.remove(&id);
        }
        self.regenerate(store)
    }

    pub fn add_custom_rule_url(
        &mut self,
        store: &Mutex<Store>,
        target_group: &str,
        url: &str,
    ) -> Result<RuleSetBinding, String> {
        let mut binding = rule_set_binding_from_url(url)?;
        binding.target = target_group.to_string();
        let base_id = binding.id.clone();
        let mut suffix = 2;
        while self.custom_rule_sets.iter().any(|b| b.id == binding.id) {
            binding.id = format!("{base_id}-{suffix}");
            suffix += 1;
        }
        self.disabled_rule_sets.remove(&binding.id);
        self.custom_rule_sets.push(binding.clone());
        self.regenerate(store)?;
        Ok(binding)
    }

    pub fn update_rule_set_metadata(
        &mut self,
        store: &Mutex<Store>,
        updated: RuleSetBinding,
    ) -> Result<(), String> {
        if updated.name.trim().is_empty()
            || !url::Url::parse(&updated.url)
                .is_ok_and(|u| matches!(u.scheme(), "http" | "https") && u.host_str().is_some())
            || (updated.behavior == "classical" && updated.format == "mrs")
        {
            return Err(
                "请填写名称与有效的 HTTP / HTTPS 链接；classical 规则使用 YAML 或文本格式".into(),
            );
        }
        if let Some(existing) = self
            .custom_rule_sets
            .iter_mut()
            .find(|b| b.id == updated.id)
        {
            *existing = updated;
        } else {
            self.custom_rule_sets.push(updated);
        }
        self.regenerate(store)
    }

    pub fn toggle_rule_set(
        &mut self,
        store: &Mutex<Store>,
        rule_id: &str,
        enabled: bool,
    ) -> Result<(), String> {
        if enabled {
            self.disabled_rule_sets.remove(rule_id);
            self.rule_visibility.disabled_sets.remove(rule_id);
        } else {
            self.disabled_rule_sets.insert(rule_id.to_string());
            self.rule_visibility
                .disabled_sets
                .insert(rule_id.to_string());
        }
        self.regenerate(store)
    }

    pub fn remove_rule_set(&mut self, store: &Mutex<Store>, rule_id: &str) -> Result<(), String> {
        self.custom_rule_sets.retain(|b| b.id != rule_id);
        self.rule_set_targets.remove(rule_id);
        self.disabled_rule_sets.insert(rule_id.to_string());
        self.rule_visibility.disabled_sets.remove(rule_id);
        self.regenerate(store)
    }

    pub fn upsert_manual_rule(
        &mut self,
        store: &Mutex<Store>,
        edit_index: Option<usize>,
        target_hint: Option<&str>,
        raw_line: &str,
    ) -> Result<(), String> {
        let targets = self.active_rule_targets();
        let parsed_rules = parse_manual_rule_batch(raw_line, target_hint, &targets)?;
        if edit_index.is_some() && parsed_rules.len() != 1 {
            return Err("编辑单条规则时请只保留一行规则".into());
        }
        let mut lines: Vec<String> = self
            .raw_custom_rules
            .lines()
            .map(str::trim)
            .filter(|l| !l.is_empty())
            .map(str::to_string)
            .collect();
        if let Some(idx) = edit_index {
            let slot = lines.get_mut(idx).ok_or("找不到指定手写规则")?;
            *slot = parsed_rules[0].to_line();
        } else {
            for rule in parsed_rules {
                lines.push(rule.to_line());
            }
        }
        let next_raw = lines.join("\n");
        let next_parsed = parse_custom_rule_lines(&next_raw)?;
        self.raw_custom_rules = next_raw;
        self.options.custom_rules = next_parsed;
        self.rule_repair_needed = false;
        self.regenerate(store)
    }

    pub fn toggle_manual_rule(
        &mut self,
        store: &Mutex<Store>,
        index: usize,
        enabled: bool,
    ) -> Result<(), String> {
        if enabled {
            if index >= self.rule_visibility.disabled_manual.len() {
                return Err("找不到已停用的手写规则".into());
            }
            let line = self.rule_visibility.disabled_manual.remove(index);
            if self.raw_custom_rules.trim().is_empty() {
                self.raw_custom_rules = line;
            } else {
                self.raw_custom_rules.push('\n');
                self.raw_custom_rules.push_str(&line);
            }
        } else {
            let mut lines: Vec<String> = self
                .raw_custom_rules
                .lines()
                .map(str::trim)
                .filter(|l| !l.is_empty())
                .map(str::to_string)
                .collect();
            if index >= lines.len() {
                return Err("找不到指定手写规则".into());
            }
            let removed = lines.remove(index);
            self.raw_custom_rules = lines.join("\n");
            self.rule_visibility.disabled_manual.push(removed);
        }
        self.options.custom_rules = parse_custom_rule_lines(&self.raw_custom_rules)?;
        self.rule_repair_needed = false;
        self.regenerate(store)
    }

    pub fn delete_manual_rule(&mut self, store: &Mutex<Store>, index: usize) -> Result<(), String> {
        let mut lines: Vec<String> = self
            .raw_custom_rules
            .lines()
            .map(str::trim)
            .filter(|l| !l.is_empty())
            .map(str::to_string)
            .collect();
        if index >= lines.len() {
            return Err("找不到指定手写规则".into());
        }
        lines.remove(index);
        self.raw_custom_rules = lines.join("\n");
        self.options.custom_rules = parse_custom_rule_lines(&self.raw_custom_rules)?;
        self.rule_repair_needed = false;
        self.regenerate(store)
    }

    pub fn apply_rule_repair(
        &mut self,
        store: &Mutex<Store>,
        custom_rules_text: String,
    ) -> Result<(), String> {
        let parsed = parse_custom_rule_lines(&custom_rules_text)?;
        self.raw_custom_rules = custom_rules_text;
        self.options.custom_rules = parsed;
        self.rule_repair_needed = false;
        self.regenerate(store)
    }

    pub fn revert_rule_repair(&mut self, store: &Mutex<Store>) -> Result<(), String> {
        self.raw_custom_rules = self
            .options
            .custom_rules
            .iter()
            .map(Rule::to_line)
            .collect::<Vec<_>>()
            .join("\n");
        self.rule_repair_needed = false;
        self.regenerate(store)
    }

    pub fn save_rule_content_override(
        &mut self,
        store: &Mutex<Store>,
        rule_id: &str,
        content: &str,
        draft_only: bool,
    ) -> Result<(), String> {
        let choice = self
            .rule_choices()
            .into_iter()
            .find(|c| c.binding.id == rule_id)
            .ok_or("找不到指定规则集")?;
        if draft_only {
            let guard = lock_store(store);
            let mut drafts = read_rule_content_drafts(&guard, self.profile_id)?;
            drafts.insert(rule_cache_key(&choice.binding), content.to_string());
            return save_rule_content_drafts(&guard, self.profile_id, &drafts);
        }
        let payload =
            swiftsub_core::generator::parse_rule_set_payload(content, &choice.binding.behavior)
                .map_err(|e| e.to_string())?;
        self.options
            .rule_set_overrides
            .insert(rule_id.to_string(), payload);
        {
            let guard = lock_store(store);
            clear_rule_content_draft(&guard, self.profile_id, &choice.binding)?;
        }
        self.regenerate(store)
    }

    pub fn revert_rule_content_override(
        &mut self,
        store: &Mutex<Store>,
        rule_id: &str,
    ) -> Result<(), String> {
        if let Some(choice) = self
            .rule_choices()
            .into_iter()
            .find(|c| c.binding.id == rule_id)
        {
            let guard = lock_store(store);
            clear_rule_content_draft(&guard, self.profile_id, &choice.binding)?;
            self.rule_content_cache
                .remove(&rule_cache_key(&choice.binding));
        }
        self.options.rule_set_overrides.remove(rule_id);
        self.regenerate(store)
    }

    pub fn apply_template_snapshot(
        &mut self,
        store: &Mutex<Store>,
        mut snapshot: TemplateSnapshot,
        selected_template_id: Option<i64>,
        undo_label: String,
    ) -> Result<(), String> {
        snapshot.remove_legacy_regions();
        // Validate before applying.
        let _ = snapshot.generate_options(&self.options)?;
        let before = self.active_template_snapshot();
        self.apply_snapshot_fields(snapshot);
        self.selected_template_id = selected_template_id;
        let after = self.active_template_snapshot();
        self.routing_undo = Some(RoutingUndo {
            before,
            after,
            label: undo_label,
        });
        self.regenerate(store)
    }

    pub fn undo_available(&self) -> bool {
        self.routing_undo
            .as_ref()
            .is_some_and(|u| snapshots_match(&self.active_template_snapshot(), &u.after))
    }

    pub fn undo(&mut self, store: &Mutex<Store>) -> Result<Option<String>, String> {
        if !self.undo_available() {
            return Ok(None);
        }
        let Some(undo) = self.routing_undo.take() else {
            return Ok(None);
        };
        let label = undo.label.clone();
        self.apply_snapshot_fields(undo.before);
        self.regenerate(store)?;
        Ok(Some(label))
    }

    /// Commits pending valid rule-content drafts, generates YAML, and saves to `configs/<UUID>.yaml`.
    pub fn save_generated_config(
        &mut self,
        store: &Mutex<Store>,
        configs_dir: &Path,
        save_as_new: bool,
        name: Option<String>,
    ) -> Result<SavedConfig, String> {
        // Apply any active rule content drafts before saving.
        let drafts = {
            let guard = lock_store(store);
            read_rule_content_drafts(&guard, self.profile_id)?
        };
        let changes =
            collect_rule_body_changes(self.rule_choices(), &drafts).map_err(|err| err.message)?;
        if !changes.is_empty() {
            let mut next_drafts = drafts;
            for change in changes {
                self.options
                    .rule_set_overrides
                    .insert(change.binding.id, change.payload);
                next_drafts.remove(&change.key);
            }
            let guard = lock_store(store);
            save_rule_content_drafts(&guard, self.profile_id, &next_drafts)?;
        }

        let options = self.build_generate_options()?;
        let yaml = generate_yaml_output(&self.nodes, &options)?;
        let source =
            serde_json::to_string(&self.current_profile_config()).map_err(|e| e.to_string())?;
        let target_name = name
            .map(|n| n.trim().to_string())
            .filter(|n| !n.is_empty())
            .unwrap_or_else(|| self.generated_config_name.clone());
        let previous = if save_as_new {
            None
        } else {
            self.generated_saved_config.as_ref()
        };
        let saved = {
            let guard = lock_store(store);
            let saved =
                save_generated_yaml(&guard, configs_dir, previous, &target_name, &yaml, &source)?;
            let assoc = association_json(&saved)?;
            guard
                .set_setting(&format!("generated-target:{}", self.profile_id), &assoc)
                .map_err(|e| e.to_string())?;
            saved
        };
        self.generated_config_name = saved.name.clone();
        self.generated_saved_config = Some(saved.clone());
        self.clear_saved_draft(store);
        self.regenerate(store)?;
        Ok(saved)
    }

    pub fn export_singbox_json(&self) -> Result<String, String> {
        let options = self.build_generate_options()?;
        swiftsub_core::generator::generate_singbox_json(&self.nodes, &options)
            .map_err(|e| e.to_string())
    }

    pub fn proxies_yaml_snapshot(&self) -> Result<String, String> {
        let proxies: Vec<Proxy> = self.nodes.iter().map(|n| n.proxy.clone()).collect();
        proxies_to_clash_yaml(&proxies).map_err(|e| e.to_string())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use swiftsub_core::catalog::Preset;
    use swiftsub_core::parser::parse_content;
    use swiftsub_store::{NewSubscription, SubscriptionKind, TrafficSnapshot};

    #[test]
    fn undo_never_overwrites_following_member_or_rule_changes() {
        let snapshot: TemplateSnapshot = serde_json::from_value(serde_json::json!({
            "preset": "minimal",
            "enabled_modules": [],
            "rule_provider_base_url": "https://example.org",
            "test_url": "https://example.org",
            "test_interval": 300,
            "mixed_port": 7890,
            "allow_lan": false
        }))
        .unwrap();
        assert!(snapshots_match(&snapshot, &snapshot.clone()));
        let mut changed = snapshot.clone();
        changed
            .custom_rule_lines
            .push("DOMAIN,example.org,DIRECT".into());
        assert!(!snapshots_match(&snapshot, &changed));
        changed = snapshot.clone();
        changed.policy_groups.push(PolicyGroupSpec {
            name: "new".into(),
            ..Default::default()
        });
        assert!(!snapshots_match(&snapshot, &changed));
    }

    #[test]
    fn workspace_session_full_node_group_rule_undo_and_save_flow() {
        let dir = std::env::temp_dir().join(format!(
            "swiftsub-ws-test-{}",
            uuid::Uuid::new_v4().simple()
        ));
        std::fs::create_dir_all(&dir).unwrap();
        let store = Mutex::new(Store::open_in_memory().unwrap());
        let sub_id = {
            let guard = store.lock().unwrap();
            let id = guard
                .add_subscription(&NewSubscription::manual(
                    "manual",
                    SubscriptionKind::Links,
                    "",
                ))
                .unwrap();
            let payload =
                "trojan://pass@hk.example.org:443#HK-01\ntrojan://pass@jp.example.org:443#JP-01";
            guard
                .save_fetch_success(id, payload, None, None, &TrafficSnapshot::default(), 2)
                .unwrap();
            id
        };
        let subs = store.lock().unwrap().list_subscriptions().unwrap();
        let (mut ws, warn) = WorkspaceSession::load_from_store(&store, &[]).unwrap();
        assert!(warn.is_none());
        let cache = ParseCache::default();
        ws.rebuild_nodes(&store, &subs, &cache).unwrap();
        assert_eq!(ws.nodes.len(), 2);

        // Batch toggle & rename
        let keys: Vec<String> = ws.nodes.iter().map(|n| n.source_key.clone()).collect();
        let renamed = ws
            .batch_rename_nodes(
                &store,
                &BatchRenameInput {
                    node_keys: keys.clone(),
                    prefix: "[主力] ".into(),
                    find: String::new(),
                    replace: String::new(),
                },
            )
            .unwrap();
        assert_eq!(renamed, 2);
        assert!(ws.nodes[0].name().starts_with("[主力] "));

        // Create policy group & manual rule
        let group_id = ws
            .create_policy_group(&store, "AI 专线", GroupKind::Select)
            .unwrap();
        assert!(!group_id.is_empty());
        ws.upsert_manual_rule(&store, None, Some("AI 专线"), "DOMAIN-SUFFIX,openai.com")
            .unwrap();
        assert!(ws.preview.contains("openai.com"));

        // Save generated config
        let saved = ws
            .save_generated_config(&store, &dir.join("configs"), false, Some("工作配置".into()))
            .unwrap();
        assert_eq!(saved.name, "工作配置");
        assert!(saved.yaml.contains("openai.com"));
        assert!(saved.path(&dir.join("configs")).exists());

        // Apply template and verify Undo works cleanly
        let preset_snap = TemplateSnapshot::from_preset(Preset::Minimal, &ws.options);
        ws.apply_template_snapshot(&store, preset_snap, None, "应用精简预设".into())
            .unwrap();
        assert!(ws.undo_available());
        let undone = ws.undo(&store).unwrap();
        assert_eq!(undone.as_deref(), Some("应用精简预设"));
        assert!(ws.preview.contains("openai.com"));

        let _ = sub_id;
        let _ = parse_content(&saved.yaml).unwrap();
        let _ = std::fs::remove_dir_all(&dir);
    }
}
