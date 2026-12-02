//! Rule catalog choices, rule-content drafts, local overrides, MRS decoding,
//! and 4-thread concurrent built-in rule cache updates.

use std::collections::{HashMap, HashSet};
use std::sync::Mutex;
use std::sync::atomic::{AtomicUsize, Ordering};

use serde::{Deserialize, Serialize};
use swiftsub_core::catalog;
use swiftsub_core::generator::{RuleSetBinding, decode_mrs_payload, parse_rule_set_payload};
use swiftsub_fetch::{
    CacheValidators, FetchOptions, FetchOutcome, fetch_rule_bytes, fetch_subscription,
};
use swiftsub_store::{SavedConfig, Store};

use crate::rule_catalog;

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct WorkspaceRuleChoice {
    pub binding: RuleSetBinding,
    pub source: String,
    pub active: bool,
}

#[derive(Clone, Debug)]
pub struct RuleBodyChange {
    pub binding: RuleSetBinding,
    pub key: String,
    pub payload: Vec<String>,
}

#[derive(Clone, Debug)]
pub struct RuleBodyError {
    pub binding: RuleSetBinding,
    pub text: String,
    pub message: String,
}

#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct CachedRules {
    pub payload: Vec<String>,
    pub updated_at: i64,
}

/// Canonical cache/draft key matching v1.1.0 `builtin-rule-cache:{id}|{url}|{behavior}`.
pub fn rule_cache_key(binding: &RuleSetBinding) -> String {
    format!("{}|{}|{}", binding.id, binding.url, binding.behavior)
}

pub fn read_rule_content_drafts(
    store: &Store,
    profile_id: i64,
) -> Result<HashMap<String, String>, String> {
    let json = store
        .get_setting(&format!("rule-content-drafts:{profile_id}"))
        .map_err(|error| error.to_string())?;
    match json.filter(|json| !json.trim().is_empty()) {
        Some(json) => serde_json::from_str(&json)
            .map_err(|error| format!("规则正文草稿读取失败，原数据已保留：{error}")),
        None => Ok(HashMap::new()),
    }
}

pub fn save_rule_content_drafts(
    store: &Store,
    profile_id: i64,
    drafts: &HashMap<String, String>,
) -> Result<(), String> {
    let json = serde_json::to_string(drafts).map_err(|error| error.to_string())?;
    let key = format!("rule-content-drafts:{profile_id}");
    if store
        .get_setting(&key)
        .map_err(|error| error.to_string())?
        .as_deref()
        != Some(&json)
    {
        store
            .set_setting(&key, &json)
            .map_err(|error| error.to_string())?;
    }
    Ok(())
}

pub fn clear_rule_content_draft(
    store: &Store,
    profile_id: i64,
    binding: &RuleSetBinding,
) -> Result<(), String> {
    let mut drafts = read_rule_content_drafts(store, profile_id)?;
    if drafts.remove(&rule_cache_key(binding)).is_none() {
        return Ok(());
    }
    save_rule_content_drafts(store, profile_id, &drafts)
}

/// Only bindings still participating in this output can consume a matching source draft.
pub fn collect_rule_body_changes(
    choices: Vec<WorkspaceRuleChoice>,
    drafts: &HashMap<String, String>,
) -> Result<Vec<RuleBodyChange>, Box<RuleBodyError>> {
    let mut changes = Vec::new();
    for choice in choices.into_iter().filter(|choice| choice.active) {
        let binding = choice.binding;
        let key = rule_cache_key(&binding);
        let Some(text) = drafts.get(&key) else {
            continue;
        };
        let payload = parse_rule_set_payload(text, &binding.behavior).map_err(|error| {
            Box::new(RuleBodyError {
                message: format!("规则集「{}」：{error}", binding.name),
                binding: binding.clone(),
                text: text.clone(),
            })
        })?;
        changes.push(RuleBodyChange {
            binding,
            key,
            payload,
        });
    }
    Ok(changes)
}

pub fn read_cache(store: &Store, key: &str) -> Option<CachedRules> {
    serde_json::from_str(
        &store
            .get_setting(&format!("builtin-rule-cache:{key}"))
            .ok()??,
    )
    .ok()
}

pub fn save_cache(store: &Store, key: &str, payload: Vec<String>) -> Result<CachedRules, String> {
    let cache = CachedRules {
        payload,
        updated_at: swiftsub_store::now_ts(),
    };
    let json = serde_json::to_string(&cache).map_err(|error| error.to_string())?;
    store
        .set_setting(&format!("builtin-rule-cache:{key}"), &json)
        .map_err(|error| error.to_string())?;
    Ok(cache)
}

pub fn is_builtin_rule(id: &str) -> bool {
    catalog::MODULES
        .iter()
        .any(|module| module.rule_sets.iter().any(|set| set.id == id))
        || rule_catalog::SOURCES.iter().any(|source| {
            source
                .entries
                .iter()
                .any(|entry| format!("{}-{}", source.id, entry.id) == id)
        })
}

/// Downloads and decodes a rule set payload (supports `.mrs` binary decoding with `.yaml`/`.txt` fallback).
pub fn fetch_rule_payload(
    binding: &RuleSetBinding,
    options: &FetchOptions,
) -> Result<Vec<String>, String> {
    let mut urls = vec![binding.url.clone()];
    if binding.format == "mrs" {
        if let Ok(bytes) = fetch_rule_bytes(&binding.url, options)
            && let Ok(payload) = decode_mrs_payload(&bytes, &binding.behavior)
        {
            return Ok(payload);
        }
        let mut url = url::Url::parse(&binding.url).map_err(|e| e.to_string())?;
        let stem = url
            .path()
            .strip_suffix(".mrs")
            .ok_or("MRS 地址缺少 .mrs 后缀")?
            .to_string();
        url.set_path(&format!("{stem}.yaml"));
        urls = vec![url.to_string()];
        url.set_path(&format!("{stem}.txt"));
        urls.push(url.to_string());
    }
    let mut last_error = String::new();
    for url in urls {
        match fetch_subscription(&url, options, &CacheValidators::default()) {
            Ok(FetchOutcome::Fetched(result)) => {
                match parse_rule_set_payload(&result.content, &binding.behavior) {
                    Ok(payload) => return Ok(payload),
                    Err(error) => last_error = error.to_string(),
                }
            }
            Ok(_) => last_error = "来源没有返回内容".into(),
            Err(error) => last_error = error.to_string(),
        }
    }
    Err(format!(
        "读取规则集失败：{last_error}。可重新读取，或在规则信息中检查来源链接。"
    ))
}

/// Fetches up to 4 rule sets concurrently using scoped OS threads (no async runtime needed).
pub fn fetch_many(
    bindings: Vec<RuleSetBinding>,
    options: &FetchOptions,
) -> Vec<(String, Result<Vec<String>, String>)> {
    let next = AtomicUsize::new(0);
    let results = Mutex::new(Vec::new());
    std::thread::scope(|scope| {
        for _ in 0..bindings.len().min(4) {
            scope.spawn(|| {
                loop {
                    let index = next.fetch_add(1, Ordering::Relaxed);
                    let Some(binding) = bindings.get(index) else {
                        break;
                    };
                    let result = fetch_rule_payload(binding, options);
                    results
                        .lock()
                        .unwrap_or_else(|poison| poison.into_inner())
                        .push((rule_cache_key(binding), result));
                }
            });
        }
    });
    results
        .into_inner()
        .unwrap_or_else(|poison| poison.into_inner())
}

/// Collects all unique built-in rule set bindings actively referenced by the workspace
/// and any saved YAML configurations.
pub fn collect_installed_builtin_bindings(
    workspace_choices: &[WorkspaceRuleChoice],
    saved_configs: &[SavedConfig],
) -> Vec<RuleSetBinding> {
    let mut bindings: Vec<_> = workspace_choices
        .iter()
        .filter(|choice| choice.active && is_builtin_rule(&choice.binding.id))
        .map(|choice| choice.binding.clone())
        .collect();

    for config in saved_configs {
        let Ok(root) = serde_yaml_ng::from_str::<serde_yaml_ng::Value>(&config.yaml) else {
            continue;
        };
        let Some(providers) = root
            .get("rule-providers")
            .and_then(serde_yaml_ng::Value::as_mapping)
        else {
            continue;
        };
        for (id, provider) in providers {
            let Some(id) = id.as_str().filter(|id| is_builtin_rule(id)) else {
                continue;
            };
            let Some(url) = provider.get("url").and_then(serde_yaml_ng::Value::as_str) else {
                continue;
            };
            bindings.push(RuleSetBinding {
                id: id.into(),
                name: id.into(),
                url: url.into(),
                behavior: provider
                    .get("behavior")
                    .and_then(serde_yaml_ng::Value::as_str)
                    .unwrap_or("domain")
                    .into(),
                format: provider
                    .get("format")
                    .and_then(serde_yaml_ng::Value::as_str)
                    .unwrap_or("yaml")
                    .into(),
                target: "DIRECT".into(),
                no_resolve: false,
            });
        }
    }

    let mut seen = HashSet::new();
    bindings.retain(|binding| seen.insert(rule_cache_key(binding)));
    bindings
}

#[cfg(test)]
mod tests {
    use super::*;

    fn choice(id: &str, active: bool) -> WorkspaceRuleChoice {
        WorkspaceRuleChoice {
            binding: RuleSetBinding {
                id: id.into(),
                name: id.into(),
                url: format!("https://example.org/{id}.yaml"),
                behavior: "domain".into(),
                format: "yaml".into(),
                target: "节点选择".into(),
                no_resolve: false,
            },
            source: "test".into(),
            active,
        }
    }

    #[test]
    fn save_collects_closed_editors_but_leaves_dormant_and_foreign_source_drafts() {
        let first = choice("first", true);
        let second = choice("second", true);
        let disabled = choice("disabled", false);
        let mut drafts = HashMap::new();
        drafts.insert(rule_cache_key(&first.binding), "+.example.org".into());
        drafts.insert(rule_cache_key(&second.binding), "example.net".into());
        drafts.insert(rule_cache_key(&disabled.binding), "bad,rule".into());
        drafts.insert(
            "first|https://old.example/first.yaml|domain".into(),
            "bad,rule".into(),
        );
        drafts.insert(
            "removed|https://example.org/removed.yaml|domain".into(),
            "bad,rule".into(),
        );
        let changes = collect_rule_body_changes(vec![first, second, disabled], &drafts)
            .ok()
            .unwrap();
        assert_eq!(changes.len(), 2);
        assert_eq!(drafts.len(), 5);
    }

    #[test]
    fn invalid_active_body_reports_exact_owner_and_preserves_every_draft() {
        let first = choice("first", true);
        let bad = choice("bad", true);
        let drafts = HashMap::from([
            (rule_cache_key(&first.binding), "example.org".into()),
            (
                rule_cache_key(&bad.binding),
                "DOMAIN,example.org,PROXY".into(),
            ),
        ]);
        let error = collect_rule_body_changes(vec![first, bad], &drafts)
            .err()
            .unwrap();
        assert_eq!(error.binding.id, "bad");
        assert!(error.message.contains("bad"));
        assert_eq!(error.text, "DOMAIN,example.org,PROXY");
        assert_eq!(drafts.len(), 2);
    }

    #[test]
    fn cancelling_body_preserves_corrupt_and_unrelated_source_drafts() {
        let store = Store::open_in_memory().unwrap();
        let profile = store.get_or_create_profile("test").unwrap();
        let setting = format!("rule-content-drafts:{}", profile.id);
        let binding = RuleSetBinding {
            id: "test".into(),
            name: "test".into(),
            url: "https://example.org/test.yaml".into(),
            behavior: "domain".into(),
            format: "yaml".into(),
            target: "DIRECT".into(),
            no_resolve: false,
        };
        let corrupt = "{\"original-draft\":";
        store.set_setting(&setting, corrupt).unwrap();
        assert!(clear_rule_content_draft(&store, profile.id, &binding).is_err());
        assert_eq!(
            store.get_setting(&setting).unwrap().as_deref(),
            Some(corrupt)
        );
        let current = rule_cache_key(&binding);
        let foreign = "test|https://old.example/test.yaml|domain";
        let drafts = HashMap::from([
            (current.clone(), "example.org".to_string()),
            (foreign.to_string(), "unfinished,body".to_string()),
        ]);
        store
            .set_setting(&setting, &serde_json::to_string(&drafts).unwrap())
            .unwrap();
        clear_rule_content_draft(&store, profile.id, &binding).unwrap();
        let remaining = read_rule_content_drafts(&store, profile.id).unwrap();
        assert!(!remaining.contains_key(&current));
        assert_eq!(remaining.get(foreign), drafts.get(foreign));
    }

    #[test]
    fn refreshed_cache_is_scoped_to_source_and_preserves_authored_rules() {
        let store = Store::open_in_memory().unwrap();
        store
            .set_setting("authored-rules", "keep my edits")
            .unwrap();
        let binding = RuleSetBinding {
            id: "cn".into(),
            name: "CN".into(),
            url: "https://example.org/cn.yaml".into(),
            behavior: "domain".into(),
            format: "yaml".into(),
            target: "DIRECT".into(),
            no_resolve: false,
        };
        let key = rule_cache_key(&binding);
        save_cache(&store, &key, vec!["+.first.example".into()]).unwrap();
        save_cache(&store, &key, vec!["+.updated.example".into()]).unwrap();
        assert_eq!(
            read_cache(&store, &key).unwrap().payload,
            ["+.updated.example"]
        );
        let other = RuleSetBinding {
            url: "https://another.example/cn.yaml".into(),
            ..binding
        };
        assert!(read_cache(&store, &rule_cache_key(&other)).is_none());
        assert_eq!(
            store.get_setting("authored-rules").unwrap().as_deref(),
            Some("keep my edits")
        );
    }
}
