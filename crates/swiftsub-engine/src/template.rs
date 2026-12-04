//! Routing template snapshots, profile recipes, reference retargeting,
//! manual node payload merging, and input classification helpers.

use std::collections::{HashMap, HashSet};

use chrono::{Local, TimeZone};
use serde::{Deserialize, Serialize};
use swiftsub_core::GenerateOptions;
use swiftsub_core::catalog::{self, Preset};
use swiftsub_core::generator::{DnsOptions, ListenerSpec, RuleSetBinding};
use swiftsub_core::model::{ChainSpec, CustomGroupSpec, Node, PolicyGroupSpec, Proxy, Rule};
use swiftsub_core::normalize::{dedupe_proxies, proxies_to_clash_yaml};
use swiftsub_core::parser::{looks_like_clash_yaml, parse_content};
use swiftsub_fetch::SubscriptionInfo;
use swiftsub_store::Subscription as StoredSubscription;

use crate::rule_catalog;
use crate::settings::default_test_tolerance;

/// Serializable routing template snapshot stored in SQLite `templates`,
/// `profiles.options_json`, and `settings.routing_snapshot`.
#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct TemplateSnapshot {
    pub preset: Preset,
    pub enabled_modules: Vec<String>,
    #[serde(default)]
    pub disabled_rule_sets: Vec<String>,
    #[serde(default)]
    pub custom_rule_sets: Vec<RuleSetBinding>,
    #[serde(default)]
    pub custom_rule_lines: Vec<String>,
    #[serde(default)]
    pub rule_order: Vec<String>,
    #[serde(default)]
    pub dns: DnsOptions,
    #[serde(default)]
    pub dns_override: bool,
    #[serde(default)]
    pub rule_set_overrides: HashMap<String, Vec<String>>,
    #[serde(default)]
    pub listeners: Vec<ListenerSpec>,
    #[serde(default)]
    pub extra_yaml: String,
    #[serde(default)]
    pub rule_provider_base_url: String,
    #[serde(default)]
    pub policy_groups: Vec<PolicyGroupSpec>,
    #[serde(default)]
    pub group_order: Vec<String>,
    #[serde(default)]
    pub rule_set_targets: HashMap<String, String>,
    #[serde(default)]
    pub custom_groups: Vec<CustomGroupSpec>,
    #[serde(default)]
    pub chains: Vec<ChainSpec>,
    pub test_url: String,
    pub test_interval: u32,
    #[serde(default = "default_test_tolerance")]
    pub test_tolerance: u32,
    pub mixed_port: u16,
    pub allow_lan: bool,
}

impl TemplateSnapshot {
    pub fn from_options(options: &GenerateOptions) -> Self {
        let enabled_modules = options.enabled_modules.clone().unwrap_or_else(|| {
            catalog::modules_for_preset(options.preset)
                .into_iter()
                .map(|m| m.id.to_string())
                .collect()
        });
        Self {
            preset: options.preset,
            enabled_modules,
            disabled_rule_sets: options.disabled_rule_sets.clone(),
            custom_rule_sets: options.custom_rule_sets.clone(),
            custom_rule_lines: options.custom_rules.iter().map(Rule::to_line).collect(),
            rule_order: options.rule_order.clone(),
            dns: options.dns.clone(),
            dns_override: options.dns_override,
            rule_set_overrides: options.rule_set_overrides.clone(),
            listeners: options.listeners.clone(),
            extra_yaml: options.extra_yaml.clone(),
            rule_provider_base_url: options.rule_provider_base_url.clone(),
            policy_groups: options.policy_groups.clone(),
            group_order: options.group_order.clone(),
            rule_set_targets: options.rule_set_targets.clone(),
            custom_groups: options.custom_groups.clone(),
            chains: options.chains.clone(),
            test_url: options.test_url.clone(),
            test_interval: options.test_interval,
            test_tolerance: options.test_tolerance,
            mixed_port: options.mixed_port,
            allow_lan: options.allow_lan,
        }
    }

    pub fn from_preset(preset: Preset, base: &GenerateOptions) -> Self {
        let modules: Vec<String> = catalog::modules_for_preset(preset)
            .into_iter()
            .map(|module| module.id.to_string())
            .collect();
        Self {
            preset,
            enabled_modules: modules,
            disabled_rule_sets: Vec::new(),
            custom_rule_sets: Vec::new(),
            custom_rule_lines: Vec::new(),
            rule_order: Vec::new(),
            dns: base.dns.clone(),
            dns_override: base.dns_override,
            rule_set_overrides: HashMap::new(),
            listeners: Vec::new(),
            extra_yaml: String::new(),
            rule_provider_base_url: base.rule_provider_base_url.clone(),
            policy_groups: Vec::new(),
            group_order: Vec::new(),
            rule_set_targets: HashMap::new(),
            custom_groups: Vec::new(),
            chains: Vec::new(),
            test_url: base.test_url.clone(),
            test_interval: base.test_interval,
            test_tolerance: base.test_tolerance,
            mixed_port: base.mixed_port,
            allow_lan: base.allow_lan,
        }
    }

    pub fn generate_options(&self, base: &GenerateOptions) -> Result<GenerateOptions, String> {
        let mut options = base.clone();
        options.preset = self.preset;
        options.enabled_modules = Some(self.enabled_modules.clone());
        options.disabled_rule_sets = self.disabled_rule_sets.clone();
        options.custom_rule_sets = self.custom_rule_sets.clone();
        options.custom_rules = parse_custom_rule_lines(&self.custom_rule_lines.join("\n"))?;
        options.custom_groups = self.custom_groups.clone();
        options.chains = self.chains.clone();
        options.policy_groups = self.policy_groups.clone();
        options.group_order = self.group_order.clone();
        options.rule_order = self.rule_order.clone();
        options.dns = self.dns.clone();
        options.dns_override = self.dns_override;
        options.rule_set_overrides = self.rule_set_overrides.clone();
        options.listeners = self.listeners.clone();
        options.extra_yaml = self.extra_yaml.clone();
        options.rule_set_targets = self.rule_set_targets.clone();
        options.test_url = self.test_url.clone();
        options.test_interval = self.test_interval;
        options.test_tolerance = self.test_tolerance;
        options.mixed_port = self.mixed_port;
        options.allow_lan = self.allow_lan;
        if !self.rule_provider_base_url.is_empty() {
            options.rule_provider_base_url = self.rule_provider_base_url.clone();
        }
        options.remove_legacy_region_groups();
        Ok(options)
    }

    pub fn remove_legacy_regions(&mut self) {
        if let Ok(options) = self.generate_options(&GenerateOptions::default()) {
            self.enabled_modules = options.enabled_modules.unwrap_or_default();
            self.policy_groups = options.policy_groups;
            self.custom_rule_sets = options.custom_rule_sets;
            self.custom_rule_lines = options.custom_rules.iter().map(Rule::to_line).collect();
            self.rule_set_targets = options.rule_set_targets;
            self.listeners = options.listeners;
        }
    }
}

/// Exportable/importable template JSON envelope (`swiftsub-routing-template` v1).
#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct TemplateFile {
    pub format: String,
    pub version: u32,
    pub name: String,
    pub config: TemplateSnapshot,
}

impl TemplateFile {
    pub fn decode(text: &str) -> Result<Self, String> {
        let file: Self = serde_json::from_str(text).map_err(|e| format!("模板文件无效：{e}"))?;
        if file.format != "swiftsub-routing-template" || file.version != 1 {
            return Err(format!(
                "不支持的模板格式 / 版本：{} v{}",
                file.format, file.version
            ));
        }
        if file.name.trim().is_empty() {
            return Err("模板名称不能为空".into());
        }
        Ok(file)
    }
}

/// Per-profile persisted recipe stored in `profiles.options_json`.
#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct ProfileConfig {
    pub routing: TemplateSnapshot,
    #[serde(default)]
    pub membership: Option<HashSet<i64>>,
    #[serde(default)]
    pub node_order: Option<Vec<String>>,
    #[serde(default = "default_filename")]
    pub filename: String,
}

fn default_filename() -> String {
    "swiftsub.yaml".into()
}

pub fn validate_profile_recipe(json: &str) -> Result<ProfileConfig, String> {
    let config: ProfileConfig = serde_json::from_str(json).map_err(|error| error.to_string())?;
    config
        .routing
        .generate_options(&GenerateOptions::default())?;
    Ok(config)
}

pub fn profile_userinfo(
    subscriptions: &[StoredSubscription],
    membership: Option<&HashSet<i64>>,
) -> Option<String> {
    let mut info = SubscriptionInfo::default();
    let mut has_data = false;
    for s in subscriptions
        .iter()
        .filter(|s| s.enabled && membership.is_none_or(|ids| ids.contains(&s.id)))
    {
        info.upload = info.upload.saturating_add(s.traffic_upload);
        info.download = info.download.saturating_add(s.traffic_download);
        info.total = info.total.saturating_add(s.traffic_total);
        has_data |= s.traffic_upload > 0 || s.traffic_download > 0 || s.traffic_total > 0;
        if let Some(expire) = s.expire_at.filter(|e| *e > 0) {
            info.expire = Some(info.expire.map_or(expire, |old| old.min(expire)));
            has_data = true;
        }
    }
    has_data.then(|| info.to_header_value())
}

pub fn rule_set_binding_from_url(url: &str) -> Result<RuleSetBinding, String> {
    let url = url.trim();
    if !(url.starts_with("http://") || url.starts_with("https://")) {
        return Err("规则集链接必须以 http:// 或 https:// 开头".to_string());
    }
    if url.chars().any(char::is_whitespace) {
        return Err("规则集链接不能包含空格".to_string());
    }
    let path = url.split(['?', '#']).next().unwrap_or(url);
    let filename = path.rsplit('/').next().unwrap_or_default();
    let (stem, extension) = filename
        .rsplit_once('.')
        .map(|(stem, extension)| (stem, extension.to_lowercase()))
        .unwrap_or((filename, String::new()));
    let format = match extension.as_str() {
        "mrs" => "mrs",
        "yaml" | "yml" => "yaml",
        "txt" | "list" => "text",
        _ => return Err("仅支持 .mrs、.yaml、.yml、.txt 或 .list 规则集".to_string()),
    };
    let behavior = if format == "mrs" {
        if url.to_lowercase().contains("/geoip/") {
            "ipcidr"
        } else {
            "domain"
        }
    } else {
        "classical"
    };
    let mut id: String = stem
        .to_lowercase()
        .chars()
        .map(|character| {
            if character.is_ascii_alphanumeric() || matches!(character, '-' | '_' | '.') {
                character
            } else {
                '-'
            }
        })
        .collect();
    while id.starts_with('-') || id.starts_with('.') {
        id.remove(0);
    }
    if id.is_empty() {
        id = "ruleset".to_string();
    }
    let name = if stem.is_empty() {
        "自定义规则集".to_string()
    } else {
        stem.to_string()
    };
    Ok(RuleSetBinding {
        id: format!("url-{id}"),
        name,
        url: url.to_string(),
        behavior: behavior.to_string(),
        format: format.to_string(),
        target: rule_catalog::SELECT_GROUP.to_string(),
        no_resolve: false,
    })
}

pub fn parse_custom_rule_lines(text: &str) -> Result<Vec<Rule>, String> {
    let mut rules = Vec::new();
    for (index, line) in text.lines().enumerate() {
        let line = line.trim();
        if line.is_empty() || line.starts_with('#') {
            continue;
        }
        match Rule::parse(line) {
            Ok(rule) => rules.push(rule),
            Err(error) => {
                return Err(format!(
                    "自定义规则第 {} 行格式无效：{line}。{error}",
                    index + 1
                ));
            }
        }
    }
    Ok(rules)
}

pub fn template_summary_counts(config_json: &str) -> (usize, usize, usize) {
    let Ok(snapshot) = serde_json::from_str::<TemplateSnapshot>(config_json) else {
        return (0, 0, 0);
    };
    let disabled: HashSet<&str> = snapshot
        .disabled_rule_sets
        .iter()
        .map(String::as_str)
        .collect();
    let custom_ids: HashSet<&str> = snapshot
        .custom_rule_sets
        .iter()
        .map(|b| b.id.as_str())
        .collect();
    let builtin_rule_sets = snapshot
        .enabled_modules
        .iter()
        .filter_map(|id| catalog::module(id))
        .filter(|m| !matches!(m.kind, catalog::ModuleKind::Region(_)))
        .flat_map(|module| module.rule_sets.iter())
        .filter(|spec| !disabled.contains(spec.id) && !custom_ids.contains(spec.id))
        .count();
    let custom_rule_sets = snapshot
        .custom_rule_sets
        .iter()
        .filter(|b| !disabled.contains(b.id.as_str()))
        .count();
    let active_modules = snapshot
        .enabled_modules
        .iter()
        .filter_map(|id| catalog::module(id))
        .filter(|m| !matches!(m.kind, catalog::ModuleKind::Region(_)))
        .count();
    let custom_policy_groups = snapshot
        .policy_groups
        .iter()
        .filter(|g| !g.builtin && !g.removed && !g.disabled)
        .count();
    let custom_groups = snapshot
        .custom_groups
        .iter()
        .filter(|g| !g.disabled)
        .count();
    let manual = snapshot
        .custom_rule_lines
        .iter()
        .filter(|line| {
            let trimmed = line.trim();
            !trimmed.is_empty() && !trimmed.starts_with('#')
        })
        .count();
    (
        active_modules + custom_policy_groups + custom_groups,
        builtin_rule_sets + custom_rule_sets,
        manual,
    )
}

pub fn contextual_rule(text: &str, target: &str) -> String {
    if let Ok(mut rule) = Rule::parse_body(text) {
        rule.target = target.into();
        return rule.to_line();
    }
    format!("{text},{target}")
}

/// Normalizes a single pasted rule line by trimming whitespace, ignoring comments/blank lines,
/// stripping optional leading YAML list bullets (`- `), and removing matching outer quotes.
pub fn normalize_rule_input_line(raw: &str) -> Option<String> {
    let mut text = raw.trim();
    if text.is_empty() || text.starts_with('#') || text.starts_with("//") {
        return None;
    }
    if let Some(rest) = text.strip_prefix("- ").or_else(|| text.strip_prefix("-\t")) {
        text = rest.trim();
    }
    if text.len() >= 2
        && ((text.starts_with('\'') && text.ends_with('\''))
            || (text.starts_with('"') && text.ends_with('"')))
    {
        text = text[1..text.len() - 1].trim();
    }
    if text.is_empty() || text.starts_with('#') || text.starts_with("//") {
        return None;
    }
    Some(text.to_string())
}

/// Parses and validates one or more manual/custom rule lines atomically.
/// Supports omitted target auto-binding via `target_hint`, `no-resolve`/`src` flags,
/// YAML list bullets (`- `), and quoted lines.
pub fn parse_manual_rule_batch(
    raw_text: &str,
    target_hint: Option<&str>,
    active_targets: &[String],
) -> Result<Vec<Rule>, String> {
    let candidates: Vec<(usize, String)> = raw_text
        .lines()
        .enumerate()
        .filter_map(|(idx, line)| normalize_rule_input_line(line).map(|cleaned| (idx + 1, cleaned)))
        .collect();
    if candidates.is_empty() {
        return Err("请输入规则内容".into());
    }
    let multi = candidates.len() > 1;
    let mut rules = Vec::with_capacity(candidates.len());
    for (line_no, cleaned) in candidates {
        let prefix = |msg: String| {
            if multi {
                format!("第 {line_no} 行{msg}")
            } else {
                msg
            }
        };
        let rule = match Rule::parse(&cleaned) {
            Ok(parsed)
                if !matches!(parsed.target.as_str(), "no-resolve" | "src")
                    && (Rule::parse_body(&cleaned).is_err()
                        || active_targets.iter().any(|t| t == &parsed.target)) =>
            {
                parsed
            }
            _ => {
                if let Some(target) = target_hint {
                    let expanded = contextual_rule(&cleaned, target);
                    Rule::parse(&expanded).map_err(|e| prefix(format!("规则格式无效：{e}")))?
                } else {
                    Rule::parse(&cleaned).map_err(|e| prefix(format!("规则格式无效：{e}")))?
                }
            }
        };
        if !active_targets.iter().any(|t| t == &rule.target) {
            return Err(prefix(format!("规则目标「{}」不存在或未启用", rule.target)));
        }
        rules.push(rule);
    }
    Ok(rules)
}

pub fn retarget_rule_lines(lines: &mut [String], old: &str, new: &str) {
    for line in lines {
        if let Ok(mut rule) = Rule::parse(line)
            && rule.target == old
        {
            rule.target = new.into();
            *line = rule.to_line();
        }
    }
}

pub fn retarget_snapshot(snapshot: &mut TemplateSnapshot, old: &str, new: &str) {
    for name in &mut snapshot.group_order {
        if name == old {
            *name = new.into();
        }
    }
    for group in &mut snapshot.policy_groups {
        let mut next = Vec::with_capacity(group.members.len());
        let mut seen = HashSet::new();
        for member in group.members.drain(..) {
            let replaced = if member == old {
                if group.name == new {
                    continue;
                }
                new.to_string()
            } else {
                member
            };
            if seen.insert(replaced.clone()) {
                next.push(replaced);
            }
        }
        if !group.include_all_nodes && next.is_empty() && !group.disabled && !group.removed {
            next.push("DIRECT".into());
        }
        group.members = next;

        let mut next_excluded = Vec::with_capacity(group.excluded_members.len());
        let mut seen_excluded = HashSet::new();
        for member in group.excluded_members.drain(..) {
            let replaced = if member == old {
                if group.name == new {
                    continue;
                }
                new.to_string()
            } else {
                member
            };
            if seen_excluded.insert(replaced.clone()) {
                next_excluded.push(replaced);
            }
        }
        group.excluded_members = next_excluded;
    }
    for binding in &mut snapshot.custom_rule_sets {
        if binding.target == old {
            binding.target = new.into();
        }
    }
    for target in snapshot.rule_set_targets.values_mut() {
        if target == old {
            *target = new.into();
        }
    }
    retarget_rule_lines(&mut snapshot.custom_rule_lines, old, new);
    retarget_rule_lines(&mut snapshot.rule_order, old, new);
    for listener in &mut snapshot.listeners {
        if listener.proxy == old {
            listener.proxy = new.into();
        }
    }
}

pub fn chain_uses_node(chain: &ChainSpec, node: &Node) -> bool {
    let selectors = if chain.hops.is_empty() {
        vec![chain.entry_node.as_str(), chain.landing_node.as_str()]
    } else {
        chain.hops.iter().map(String::as_str).collect()
    };
    selectors
        .iter()
        .any(|selector| *selector == node.source_key || *selector == node.name())
}

pub fn rename_chain_node(chain: &mut ChainSpec, node: &Node, new: &str) {
    if chain.entry_node == node.source_key || chain.entry_node == node.name() {
        chain.entry_node = node.source_key.clone();
        chain.entry_name = new.into();
    }
    if chain.landing_node == node.source_key || chain.landing_node == node.name() {
        chain.landing_node = node.source_key.clone();
        chain.landing_name = new.into();
    }
    for hop in &mut chain.hops {
        if hop == node.name() {
            *hop = node.source_key.clone();
        }
    }
}

pub fn builtin_group_options(
    base: &GenerateOptions,
    enabled: &HashSet<String>,
    name: &str,
) -> GenerateOptions {
    let mut modules: Vec<_> = enabled.iter().cloned().collect();
    if let Some(module) = catalog::MODULES.iter().find(|module| module.name == name)
        && !modules.iter().any(|id| id == module.id)
    {
        modules.push(module.id.into());
    }
    GenerateOptions {
        preset: base.preset,
        enabled_modules: Some(modules),
        ..Default::default()
    }
}

pub fn split_keywords(value: &str) -> Vec<String> {
    value
        .split([',', '，', ';', '；'])
        .map(str::trim)
        .filter(|keyword| !keyword.is_empty())
        .map(str::to_string)
        .collect()
}

pub fn is_node_link(text: &str) -> bool {
    text.split_once("://")
        .is_some_and(|(scheme, _)| !matches!(scheme.to_lowercase().as_str(), "http" | "https"))
}

/// Real-time classification preview for the Add Source dialog.
#[derive(Clone, Debug, PartialEq, Eq)]
pub enum ImportInputKind {
    Empty,
    SubscriptionUrls,
    ClashYaml,
    NodeLinksOrBase64,
    Unknown,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct ImportInputPreview {
    pub kind: ImportInputKind,
    pub detected_count: u32,
    pub summary: String,
}

/// Inspect raw pasted text (URL / multi-line links / Base64 / Clash YAML) without network I/O.
pub fn inspect_import_input(raw_text: &str) -> ImportInputPreview {
    let trimmed = raw_text.trim();
    if trimmed.is_empty() {
        return ImportInputPreview {
            kind: ImportInputKind::Empty,
            detected_count: 0,
            summary: "粘贴订阅链接、节点分享链接、Base64 或 Clash YAML".into(),
        };
    }
    if looks_like_clash_yaml(trimmed)
        && let Ok(parsed) = parse_content(trimmed)
    {
        let count = parsed.proxies.len() as u32;
        return ImportInputPreview {
            kind: ImportInputKind::ClashYaml,
            detected_count: count,
            summary: format!("识别为 Clash YAML 配置（可提取 {count} 个节点）"),
        };
    }
    let lines: Vec<&str> = trimmed
        .lines()
        .map(str::trim)
        .filter(|l| !l.is_empty() && !l.starts_with('#'))
        .collect();
    let http_urls = lines
        .iter()
        .filter(|l| l.starts_with("http://") || l.starts_with("https://"))
        .count();
    if !lines.is_empty() && http_urls == lines.len() {
        return ImportInputPreview {
            kind: ImportInputKind::SubscriptionUrls,
            detected_count: http_urls as u32,
            summary: format!("识别为 {http_urls} 条远程订阅链接"),
        };
    }
    if let Ok(parsed) = parse_content(trimmed)
        && !parsed.proxies.is_empty()
    {
        let count = parsed.proxies.len() as u32;
        return ImportInputPreview {
            kind: ImportInputKind::NodeLinksOrBase64,
            detected_count: count,
            summary: format!("识别到 {count} 个节点"),
        };
    }
    ImportInputPreview {
        kind: ImportInputKind::Unknown,
        detected_count: 0,
        summary: "暂未识别出有效订阅链接或节点".into(),
    }
}

pub fn merge_manual_proxies_restoring_deleted(
    existing_payload: Option<&str>,
    new_proxies: Vec<Proxy>,
    deleted_nodes: &mut HashSet<String>,
    visible_keys: &HashSet<String>,
) -> Result<(String, usize, usize, usize), String> {
    let mut existing = Vec::new();
    if let Some(payload) = existing_payload.filter(|payload| !payload.trim().is_empty()) {
        existing.extend(
            parse_content(payload)
                .map_err(|error| error.to_string())?
                .proxies,
        );
    }
    existing.retain(|proxy| !deleted_nodes.contains(&proxy.identity_key()));
    let (mut kept, _) = dedupe_proxies(existing);
    let mut active_keys: HashSet<String> = kept
        .iter()
        .map(Proxy::identity_key)
        .chain(visible_keys.iter().cloned())
        .collect();
    let mut added = 0usize;
    let mut duplicates = 0usize;
    for proxy in new_proxies {
        let key = proxy.identity_key();
        deleted_nodes.remove(&key);
        if active_keys.insert(key) {
            kept.push(proxy);
            added += 1;
        } else {
            duplicates += 1;
        }
    }
    let payload = proxies_to_clash_yaml(&kept).map_err(|error| error.to_string())?;
    Ok((payload, added, duplicates, kept.len()))
}

pub fn remove_manual_proxy_from_payload(
    existing_payload: Option<&str>,
    key: &str,
    deleted_nodes: &HashSet<String>,
) -> Result<Option<(String, usize)>, String> {
    let Some(payload) = existing_payload.filter(|payload| !payload.trim().is_empty()) else {
        return Ok(None);
    };
    let mut proxies = parse_content(payload)
        .map_err(|error| error.to_string())?
        .proxies;
    let before = proxies.len();
    proxies.retain(|proxy| {
        let id = proxy.identity_key();
        id != key && !deleted_nodes.contains(&id)
    });
    if proxies.len() == before {
        return Ok(None);
    }
    let updated = proxies_to_clash_yaml(&proxies).map_err(|error| error.to_string())?;
    Ok(Some((updated, proxies.len())))
}

pub fn default_subscription_name(url: &str) -> String {
    let host = url
        .split_once("://")
        .map(|(_, rest)| rest)
        .unwrap_or(url)
        .split('/')
        .next()
        .unwrap_or("订阅")
        .trim_start_matches("www.");
    if host.is_empty() {
        "新订阅".to_string()
    } else {
        host.to_string()
    }
}

pub fn format_timestamp(timestamp: Option<i64>) -> String {
    let Some(timestamp) = timestamp else {
        return "从未更新".to_string();
    };
    let Some(datetime) = Local.timestamp_opt(timestamp, 0).single() else {
        return "—".to_string();
    };
    datetime.format("%m-%d %H:%M").to_string()
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::generation::validate_yaml;
    use serde_json::json;
    use swiftsub_core::generate_profile;
    use swiftsub_core::normalize::build_nodes;

    fn legacy_snapshot() -> serde_json::Value {
        json!({
            "preset":"standard", "enabled_modules":["select","auto","final","netflix"],
            "custom_groups":[], "chains":[], "test_url":"https://example.com/204",
            "test_interval":123, "mixed_port":7897, "allow_lan":false
        })
    }

    #[test]
    fn old_templates_load_without_new_policy_fields() {
        let snapshot: TemplateSnapshot = serde_json::from_value(legacy_snapshot()).unwrap();
        assert!(snapshot.policy_groups.is_empty());
        assert!(snapshot.group_order.is_empty());
        assert!(snapshot.rule_set_targets.is_empty());
        assert!(
            snapshot
                .generate_options(&GenerateOptions::default())
                .is_ok()
        );
    }

    #[test]
    fn template_roundtrip_preserves_policy_groups_members_and_all_rule_targets() {
        let mut json = legacy_snapshot();
        json["policy_groups"] = json!([
            {"name":"流媒体", "kind":"select", "members":["自动选择","DIRECT"], "include_all_nodes":false},
            {"name":"测速专线", "kind":"url-test", "members":[], "include_all_nodes":true}
        ]);
        json["rule_set_targets"] = json!({"netflix":"流媒体", "netflix-ip":"测速专线"});
        json["custom_rule_sets"] = json!([{
            "id":"bm-netflix", "name":"Netflix", "url":"https://example.com/Netflix.yaml",
            "format":"yaml", "behavior":"classical", "target":"流媒体", "no_resolve":false
        }]);
        json["custom_rule_lines"] = json!(["DOMAIN-SUFFIX,example.org,测速专线"]);
        json["group_order"] = json!(["流媒体", "测速专线", "漏网之鱼"]);
        let snapshot: TemplateSnapshot = serde_json::from_value(json).unwrap();
        let restored: TemplateSnapshot =
            serde_json::from_str(&serde_json::to_string(&snapshot).unwrap()).unwrap();
        assert_eq!(snapshot.policy_groups, restored.policy_groups);
        assert_eq!(snapshot.group_order, restored.group_order);
        assert_eq!(snapshot.rule_set_targets, restored.rule_set_targets);
        let parsed = parse_content("trojan://pass@example.com:443#test").unwrap();
        let nodes = build_nodes(parsed.proxies, "fixture", "fixture");
        let profile = generate_profile(
            &nodes,
            &restored
                .generate_options(&GenerateOptions::default())
                .unwrap(),
        )
        .unwrap();
        assert_eq!(
            profile
                .groups
                .iter()
                .take(3)
                .map(|group| group.name.as_str())
                .collect::<Vec<_>>(),
            ["流媒体", "测速专线", "漏网之鱼"]
        );
        for rule in [
            "RULE-SET,netflix,流媒体",
            "RULE-SET,netflix-ip,测速专线,no-resolve",
            "RULE-SET,bm-netflix,流媒体",
            "DOMAIN-SUFFIX,example.org,测速专线",
        ] {
            assert!(profile.yaml.contains(rule), "{rule}");
        }
        assert_eq!(
            template_summary_counts(&serde_json::to_string(&restored).unwrap()),
            (6, 3, 1)
        );
        assert!(profile.yaml.contains("interval: 123"));
    }

    #[test]
    fn stale_template_target_is_rejected_without_fallback_or_mutating_source_options() {
        let mut json = legacy_snapshot();
        json["rule_set_targets"] = json!({"netflix":"已删除策略组"});
        let snapshot: TemplateSnapshot = serde_json::from_value(json).unwrap();
        let base = GenerateOptions::default();
        let parsed = parse_content("trojan://pass@example.com:443#test").unwrap();
        let nodes = build_nodes(parsed.proxies, "fixture", "fixture");
        let error =
            generate_profile(&nodes, &snapshot.generate_options(&base).unwrap()).unwrap_err();
        assert!(error.to_string().contains("已删除策略组"));
        assert!(base.rule_set_targets.is_empty());
        assert!(base.policy_groups.is_empty());
    }

    #[test]
    fn template_file_roundtrip_and_version_rejection() {
        let config: TemplateSnapshot = serde_json::from_value(legacy_snapshot()).unwrap();
        let file = TemplateFile {
            format: "swiftsub-routing-template".into(),
            version: 1,
            name: "测试模板".into(),
            config,
        };
        let text = serde_json::to_string(&file).unwrap();
        let restored = TemplateFile::decode(&text).unwrap();
        assert_eq!(restored.name, "测试模板");
        assert_eq!(restored.config.test_interval, 123);
        let mut invalid: serde_json::Value = serde_json::from_str(&text).unwrap();
        invalid["version"] = json!(2);
        assert!(TemplateFile::decode(&invalid.to_string()).is_err());
        invalid["version"] = json!(1);
        invalid["format"] = json!("other");
        assert!(TemplateFile::decode(&invalid.to_string()).is_err());
        assert!(TemplateFile::decode("{}").is_err());
    }

    #[test]
    fn manual_node_delete_and_readd_does_not_report_duplicate_or_stay_hidden() {
        let link = "trojan://pass@node-a.example.org:443#HK-01";
        let first_proxies = parse_content(link).unwrap().proxies;
        let key = first_proxies[0].identity_key();
        let mut deleted = HashSet::new();
        let visible = HashSet::new();

        let (payload, added, duplicates, total) = merge_manual_proxies_restoring_deleted(
            None,
            first_proxies.clone(),
            &mut deleted,
            &visible,
        )
        .unwrap();
        assert_eq!((added, duplicates, total), (1, 0, 1));

        let (_, added_dup, dup_count, total_dup) = merge_manual_proxies_restoring_deleted(
            Some(&payload),
            first_proxies.clone(),
            &mut deleted,
            &HashSet::from([key.clone()]),
        )
        .unwrap();
        assert_eq!((added_dup, dup_count, total_dup), (0, 1, 1));

        let (after_delete, remaining) =
            remove_manual_proxy_from_payload(Some(&payload), &key, &deleted)
                .unwrap()
                .unwrap();
        assert_eq!(remaining, 0);

        let (readded_payload, added_again, dup_again, total_again) =
            merge_manual_proxies_restoring_deleted(
                Some(&after_delete),
                first_proxies,
                &mut deleted,
                &HashSet::new(),
            )
            .unwrap();
        assert_eq!((added_again, dup_again, total_again), (1, 0, 1));
        assert_eq!(parse_content(&readded_payload).unwrap().proxies.len(), 1);
        assert!(!deleted.contains(&key));
    }

    #[test]
    fn legacy_deleted_manual_node_in_deleted_set_can_be_readded_cleanly() {
        let link = "trojan://pass@legacy.example.org:443#Legacy-01";
        let proxies = parse_content(link).unwrap().proxies;
        let key = proxies[0].identity_key();
        let payload = proxies_to_clash_yaml(&proxies).unwrap();
        let mut deleted = HashSet::from([key.clone()]);

        let (merged, added, duplicates, total) = merge_manual_proxies_restoring_deleted(
            Some(&payload),
            proxies,
            &mut deleted,
            &HashSet::new(),
        )
        .unwrap();
        assert_eq!((added, duplicates, total), (1, 0, 1));
        assert!(!deleted.contains(&key));
        assert_eq!(parse_content(&merged).unwrap().proxies.len(), 1);
    }

    #[test]
    fn contextual_rules_keep_no_resolve_and_bind_only_current_target() {
        let line = contextual_rule("IP-CIDR,192.0.2.0/24,no-resolve", "出口");
        let rule = Rule::parse(&line).unwrap();
        assert_eq!(rule.target, "出口");
        assert!(rule.no_resolve);
        assert_eq!(
            contextual_rule("DOMAIN-SUFFIX,example.org", "AI"),
            "DOMAIN-SUFFIX,example.org,AI"
        );
    }

    #[test]
    fn renamed_targets_keep_global_rule_positions_and_options() {
        let mut order = vec![
            "DOMAIN-SUFFIX,example.org,旧组".into(),
            "IP-CIDR,192.0.2.0/24,其他,no-resolve".into(),
            "MATCH,旧组".into(),
        ];
        retarget_rule_lines(&mut order, "旧组", "新组");
        assert_eq!(
            order,
            [
                "DOMAIN-SUFFIX,example.org,新组",
                "IP-CIDR,192.0.2.0/24,其他,no-resolve",
                "MATCH,新组"
            ]
        );
    }

    #[test]
    fn group_rename_preserves_invalid_rules_for_visible_repair() {
        let mut lines = vec![
            "aaa".into(),
            "# keep comment".into(),
            "DOMAIN-SUFFIX,example.org,旧组".into(),
        ];
        retarget_rule_lines(&mut lines, "旧组", "新组");
        assert_eq!(lines[0], "aaa");
        assert_eq!(lines[1], "# keep comment");
        assert_eq!(lines[2], "DOMAIN-SUFFIX,example.org,新组");
        let error = parse_custom_rule_lines(&lines.join("\n")).unwrap_err();
        assert!(error.contains("自定义规则第 1 行"));
        assert!(error.contains("aaa"));
    }

    #[test]
    fn opening_builtin_group_ignores_unrelated_invalid_routing() {
        let base = GenerateOptions {
            extra_yaml: "aaa: [".into(),
            rule_set_overrides: [("openai".into(), vec!["".into()])].into(),
            custom_rules: vec![Rule::match_all("不存在的组")],
            ..Default::default()
        };
        let nodes = build_nodes(
            vec![Proxy::new("direct", "校验节点", "127.0.0.1", 1)],
            "validation",
            "validation",
        );
        let options = builtin_group_options(&base, &HashSet::new(), "AI 服务");
        let generated = generate_profile(&nodes, &options).unwrap();
        assert!(generated.groups.iter().any(|group| group.name == "AI 服务"));
        assert!(
            generated
                .groups
                .iter()
                .any(|group| group.name == "节点选择")
        );
    }

    #[test]
    fn renaming_and_editing_a_chain_endpoint_keeps_stable_keys_and_repairs_references() {
        let mut nodes = build_nodes(
            vec![
                Proxy::new("direct", "Entry", "entry.example.org", 1),
                Proxy::new("direct", "Exit", "exit.example.org", 2),
            ],
            "fixture",
            "fixture",
        );
        let old = nodes[0].clone();
        let mut chain = ChainSpec::new(
            "Chain",
            old.source_key.clone(),
            old.name(),
            nodes[1].source_key.clone(),
            nodes[1].name(),
        );
        chain.hops = vec![old.name().into(), nodes[1].source_key.clone()];
        let mut snapshot: TemplateSnapshot = serde_json::from_value(json!({
            "preset": "minimal",
            "enabled_modules": [],
            "test_url": "https://example.org",
            "test_interval": 300,
            "mixed_port": 7890,
            "allow_lan": false
        }))
        .unwrap();
        snapshot.policy_groups.push(PolicyGroupSpec {
            name: "Explicit".into(),
            members: vec![old.name().into(), "Chain".into()],
            ..Default::default()
        });
        snapshot
            .custom_rule_lines
            .push("DOMAIN,example.org,Entry".into());
        snapshot.rule_order.push("DOMAIN,example.org,Entry".into());
        snapshot.chains.push(chain);
        retarget_snapshot(&mut snapshot, old.name(), "Edited");
        for chain in &mut snapshot.chains {
            rename_chain_node(chain, &old, "Edited");
        }
        nodes[0].set_name("Edited");
        nodes[0].proxy.insert("server", "edited.example.org");
        assert_ne!(nodes[0].proxy.identity_key(), old.proxy.identity_key());
        assert_eq!(nodes[0].source_key, old.source_key);
        assert_eq!(snapshot.chains[0].hops[0], old.source_key);
        assert_eq!(snapshot.rule_order[0], "DOMAIN,example.org,Edited");
        let generated = generate_profile(
            &nodes,
            &snapshot
                .generate_options(&GenerateOptions::default())
                .unwrap(),
        )
        .unwrap();
        assert!(
            generated
                .groups
                .iter()
                .find(|group| group.name == "Explicit")
                .unwrap()
                .proxies
                .iter()
                .any(|member| member == "Edited")
        );
        assert!(generated.yaml.contains("dialer-proxy: Edited"));
        validate_yaml(&generated.yaml).unwrap();
    }

    #[test]
    fn retarget_snapshot_never_creates_self_cycle_in_fallback_group() {
        let mut snapshot: TemplateSnapshot = serde_json::from_value(json!({
            "preset": "minimal",
            "enabled_modules": [],
            "test_url": "https://example.org",
            "test_interval": 300,
            "mixed_port": 7897,
            "allow_lan": false
        }))
        .unwrap();
        snapshot.policy_groups.push(PolicyGroupSpec {
            id: "builtin:节点选择".into(),
            name: "节点选择".into(),
            builtin: true,
            members: vec!["自动选择".into(), "Node-A".into(), "DIRECT".into()],
            include_all_nodes: false,
            ..Default::default()
        });
        retarget_snapshot(&mut snapshot, "Node-A", "节点选择");
        let members = &snapshot.policy_groups[0].members;
        assert!(!members.contains(&"节点选择".to_string()));
        assert_eq!(members, &vec!["自动选择".to_string(), "DIRECT".to_string()]);
    }

    #[test]
    fn parse_manual_rule_batch_handles_multiline_yaml_bullets_options_and_errors() {
        let targets = vec![
            "DIRECT".to_string(),
            "REJECT".to_string(),
            "AI 服务".to_string(),
            "节点选择".to_string(),
        ];
        let input = "\
            # comment line\n\
            - DOMAIN-SUFFIX,openai.com\n\
            - 'DOMAIN,api.anthropic.com,AI 服务'\n\
            \"IP-CIDR,192.0.2.0/24,no-resolve\"\n\
            IP-CIDR,198.51.100.0/24,DIRECT,src,no-resolve\n\
            // another comment\n\
            \n\
            DOMAIN-KEYWORD,claude\n";
        let rules = parse_manual_rule_batch(input, Some("AI 服务"), &targets).unwrap();
        let lines: Vec<String> = rules.iter().map(Rule::to_line).collect();
        assert_eq!(
            lines,
            vec![
                "DOMAIN-SUFFIX,openai.com,AI 服务",
                "DOMAIN,api.anthropic.com,AI 服务",
                "IP-CIDR,192.0.2.0/24,AI 服务,no-resolve",
                "IP-CIDR,198.51.100.0/24,DIRECT,src,no-resolve",
                "DOMAIN-KEYWORD,claude,AI 服务",
            ]
        );

        let err = parse_manual_rule_batch(
            "DOMAIN-SUFFIX,ok.com\nDOMAIN-SUFFIX,bad.com,不存在的组",
            Some("AI 服务"),
            &targets,
        )
        .unwrap_err();
        assert!(err.contains("第 2 行"), "{err}");
        assert!(err.contains("不存在的组"), "{err}");

        assert!(
            parse_manual_rule_batch("  \n# only comments\n", Some("AI 服务"), &targets).is_err()
        );
    }
}
