//! Thread-safe generation cache, subscription parse cache, YAML validation,
//! and lock-free profile generation helpers.

use std::collections::{HashMap, HashSet, VecDeque};
use std::sync::{Arc, Mutex};

use swiftsub_core::model::{Node, Proxy};
use swiftsub_core::normalize::build_nodes;
use swiftsub_core::parser::{ImportReportItem, ParseOutput, parse_content};
use swiftsub_core::region::detect_region;
use swiftsub_core::{GenerateOptions, GeneratedProfile, generate_profile};
use swiftsub_store::{Store, Subscription as StoredSubscription};

use crate::saved_document::SavedDocument;

pub fn generate_and_save(
    store: &Mutex<Store>,
    profile_id: i64,
    nodes: &[Node],
    options: &GenerateOptions,
) -> Result<GeneratedProfile, String> {
    let profile = generate_profile(nodes, options).map_err(|error| error.to_string())?;
    store
        .lock()
        .map_err(|error| error.to_string())?
        .save_profile_yaml(profile_id, &profile.yaml)
        .map_err(|error| error.to_string())?;
    Ok(profile)
}

pub fn validate_yaml(yaml: &str) -> Result<(), String> {
    let value: serde_yaml_ng::Value =
        serde_yaml_ng::from_str(yaml).map_err(|e| format!("YAML 格式错误：{e}"))?;
    let map = value.as_mapping().ok_or("配置必须是 YAML 对象")?;
    if !map.contains_key("proxies") && !map.contains_key("proxy-providers") {
        return Err("配置需要 proxies 或 proxy-providers".into());
    }
    for key in ["proxies", "proxy-groups", "rules", "listeners"] {
        if map.get(key).is_some_and(|v| !v.is_sequence()) {
            return Err(format!("{key} 必须是列表"));
        }
    }
    for key in ["proxy-providers", "rule-providers", "dns"] {
        if map.get(key).is_some_and(|v| !v.is_mapping()) {
            return Err(format!("{key} 必须是对象"));
        }
    }
    SavedDocument::parse(yaml, None)?.validate()
}

pub fn generate_yaml_output(nodes: &[Node], options: &GenerateOptions) -> Result<String, String> {
    if !nodes.iter().any(|node| node.enabled) {
        return Err("请先添加并启用节点".into());
    }
    let yaml = generate_profile(nodes, options)
        .map_err(|error| error.to_string())?
        .yaml;
    validate_yaml(&yaml)?;
    Ok(yaml)
}

type CachedParse = (String, Result<ParseOutput, String>);
type CachedGeneration = (String, Result<GeneratedProfile, String>);

/// Thread-safe LRU-4 cache for `generate_profile` results.
#[derive(Default)]
pub struct GenerationCache(Mutex<VecDeque<CachedGeneration>>);

impl GenerationCache {
    pub fn generate(
        &self,
        nodes: &[Node],
        options: &GenerateOptions,
    ) -> Result<GeneratedProfile, String> {
        let mut options = options.clone();
        if let Some(modules) = &mut options.enabled_modules {
            modules.sort();
        }
        options.disabled_rule_sets.sort();
        let node_values: Vec<_> = nodes
            .iter()
            .map(|node| {
                (
                    node.proxy.fields(),
                    &node.source_key,
                    &node.source_id,
                    &node.source_name,
                    node.region.label(),
                    node.enabled,
                    node.listen_port,
                )
            })
            .collect();
        let key = serde_json::to_string(&(&options, node_values)).map_err(|e| e.to_string())?;
        if let Ok(cache) = self.0.lock()
            && let Some((_, result)) = cache.iter().find(|(previous, _)| previous == &key)
        {
            return result.clone();
        }
        let result = generate_profile(nodes, &options).map_err(|e| e.to_string());
        if let Ok(mut cache) = self.0.lock() {
            if cache.len() >= 4 {
                cache.pop_front();
            }
            cache.push_back((key, result.clone()));
        }
        result
    }
}

/// Thread-safe parse cache keyed by subscription ID and raw payload content.
#[derive(Clone, Default)]
pub struct ParseCache(Arc<Mutex<HashMap<i64, CachedParse>>>);

impl ParseCache {
    pub fn parse(&self, id: i64, payload: &str) -> Result<ParseOutput, String> {
        if let Ok(cache) = self.0.lock()
            && let Some((previous, parsed)) = cache.get(&id)
            && previous == payload
        {
            return parsed.clone();
        }
        let parsed = parse_content(payload).map_err(|error| error.to_string());
        if let Ok(mut cache) = self.0.lock() {
            cache.insert(id, (payload.to_owned(), parsed.clone()));
        }
        parsed
    }

    pub fn retain(&self, subscriptions: &[StoredSubscription]) {
        if let Ok(mut cache) = self.0.lock() {
            cache.retain(|id, _| subscriptions.iter().any(|sub| sub.id == *id));
        }
    }
}

/// Result of rebuilding effective nodes across subscriptions with overrides and deletions applied.
pub struct RebuiltNodes {
    pub nodes: Vec<Node>,
    pub reports: Vec<(String, ImportReportItem)>,
    pub warnings: Vec<String>,
}

/// Pure engine helper to rebuild normalized nodes from stored subscriptions and node overrides.
#[allow(clippy::too_many_arguments)]
pub fn rebuild_nodes_from_store(
    store: &Mutex<Store>,
    subscriptions: &[StoredSubscription],
    membership: Option<&HashSet<i64>>,
    parsed_sources: &ParseCache,
    deleted_nodes: &HashSet<String>,
    disabled_nodes: &HashSet<String>,
    node_order: &[String],
) -> Result<RebuiltNodes, String> {
    let overrides_by_source = {
        let store = store.lock().map_err(|error| error.to_string())?;
        let mut overrides = HashMap::new();
        for subscription in subscriptions {
            let values = store
                .list_node_overrides(subscription.id)
                .map_err(|error| format!("节点编辑状态读取失败：{error}"))?;
            overrides.insert(subscription.id, values);
        }
        overrides
    };

    let mut reports = Vec::new();
    let mut all_nodes = Vec::new();
    let mut seen = HashSet::new();
    let mut warnings = Vec::new();

    for subscription in subscriptions.iter().filter(|subscription| {
        subscription.enabled && membership.is_none_or(|ids| ids.contains(&subscription.id))
    }) {
        let Some(payload) = subscription.payload.as_deref() else {
            continue;
        };
        match parsed_sources.parse(subscription.id, payload) {
            Ok(parsed) => {
                reports.extend(
                    parsed
                        .report
                        .iter()
                        .cloned()
                        .map(|item| (subscription.name.clone(), item)),
                );
                for warning in parsed.warnings {
                    warnings.push(format!("{} · {}", subscription.name, warning.message));
                }
                let mut nodes = build_nodes(
                    parsed.proxies,
                    subscription.id.to_string(),
                    subscription.name.clone(),
                );
                let overrides = &overrides_by_source[&subscription.id];
                for node in &mut nodes {
                    let source_key = node.source_key.clone();
                    if deleted_nodes.contains(&source_key) {
                        continue;
                    }
                    if let Some(value) = overrides.get(&source_key) {
                        if let Some(extras) = &value.extras
                            && let Ok(edited) = Proxy::from_yaml_text(extras)
                        {
                            node.proxy = edited;
                        }
                        if let Some(alias) = &value.alias {
                            node.set_name(alias.clone());
                        }
                        if let Some(enabled) = value.enabled {
                            node.enabled = enabled;
                        }
                        node.listen_port = value.listen_port;
                    }
                    if disabled_nodes.contains(&source_key) {
                        node.enabled = false;
                    }
                    node.region = detect_region(node.name());
                    if seen.insert(node.proxy.identity_key()) {
                        all_nodes.push(node.clone());
                    }
                }
            }
            Err(error) => warnings.push(format!("{}：{error}", subscription.name)),
        }
    }

    if !node_order.is_empty() {
        let positions: HashMap<&str, usize> = node_order
            .iter()
            .enumerate()
            .map(|(index, key)| (key.as_str(), index))
            .collect();
        all_nodes.sort_by_key(|node| {
            positions
                .get(node.source_key.as_str())
                .copied()
                .unwrap_or(usize::MAX)
        });
    }

    Ok(RebuiltNodes {
        nodes: all_nodes,
        reports,
        warnings,
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use swiftsub_core::catalog::Preset;

    fn nodes() -> Vec<Node> {
        let mut proxy = Proxy::new("trojan", "test", "example.org", 443);
        proxy.insert("password", "test-only");
        build_nodes(vec![proxy], "1", "test")
    }

    #[test]
    fn invalid_generation_keeps_last_successful_database_output() {
        let store = Mutex::new(Store::open_in_memory().unwrap());
        let profile = store.lock().unwrap().get_or_create_profile("test").unwrap();
        let valid =
            generate_and_save(&store, profile.id, &nodes(), &GenerateOptions::default()).unwrap();
        let invalid = GenerateOptions {
            mixed_port: 0,
            ..Default::default()
        };
        assert!(generate_and_save(&store, profile.id, &nodes(), &invalid).is_err());
        assert!(generate_and_save(&store, profile.id, &[], &GenerateOptions::default()).is_err());
        assert_eq!(
            store
                .lock()
                .unwrap()
                .get_profile_by_token(&profile.token)
                .unwrap()
                .unwrap()
                .last_yaml
                .as_deref(),
            Some(valid.yaml.as_str())
        );
        assert!(generate_and_save(&store, -1, &nodes(), &GenerateOptions::default()).is_err());
    }

    #[test]
    fn changed_payload_invalidates_parse_cache() {
        let cache = ParseCache::default();
        let first = "trojan://password@first.example:443#first";
        let second = "trojan://password@second.example:443#second";
        assert_eq!(cache.parse(1, first).unwrap().proxies[0].name(), "first");
        assert_eq!(cache.parse(1, second).unwrap().proxies[0].name(), "second");
        assert_eq!(cache.parse(2, first).unwrap().proxies[0].name(), "first");
        cache.retain(&[]);
        assert!(cache.0.lock().unwrap().is_empty());
    }

    #[test]
    fn hundred_node_cache_tracks_node_and_routing_changes_and_measures_reuse() {
        let links = (0..100)
            .map(|i| format!("trojan://test-only@node-{i}.example.org:443#HK-{i}"))
            .collect::<Vec<_>>()
            .join("\n");
        let mut nodes = build_nodes(parse_content(&links).unwrap().proxies, "test", "test");
        let mut options = GenerateOptions {
            preset: Preset::Minimal,
            ..Default::default()
        };
        let cache = GenerationCache::default();
        let first = cache.generate(&nodes, &options).unwrap();
        let original_key = cache.0.lock().unwrap().back().unwrap().0.clone();
        for _ in 0..5 {
            let result = cache.generate(&nodes, &options).unwrap();
            assert_eq!(result.yaml, first.yaml);
        }
        assert_eq!(cache.0.lock().unwrap().back().unwrap().0, original_key);
        nodes[0].set_name("renamed");
        assert_eq!(
            cache.generate(&nodes, &options).unwrap().yaml,
            generate_profile(&nodes, &options).unwrap().yaml
        );
        assert_ne!(cache.0.lock().unwrap().back().unwrap().0, original_key);
        nodes[1].enabled = false;
        assert_eq!(cache.generate(&nodes, &options).unwrap().stats.proxies, 99);
        options.dns_override = true;
        options.dns.domestic = vec!["https://dns.example.org/dns-query".into()];
        assert_eq!(
            cache.generate(&nodes, &options).unwrap().yaml,
            generate_profile(&nodes, &options).unwrap().yaml
        );
        options.extra_yaml = "x-cache-test: true".into();
        assert!(
            cache
                .generate(&nodes, &options)
                .unwrap()
                .yaml
                .contains("x-cache-test")
        );
        options.mixed_port = 0;
        assert!(cache.generate(&nodes, &options).is_err());
        options.mixed_port = 7890;
        assert!(cache.generate(&nodes, &options).is_ok());
    }
}
