//! Independent routing template editor session (pure Rust, zero GPUI state).
//!
//! Supports all 4 opening modes (Blank / CopyPreset / FromCurrent / EditCustom),
//! policy group CRUD, built-in module toggling, per-group rule set & manual rule
//! management, and full cycle/target validation before saving to SQLite.

use std::collections::{HashMap, HashSet};

use swiftsub_core::catalog::{self, Preset};
use swiftsub_core::generator::RuleSetBinding;
use swiftsub_core::model::{GroupKind, PolicyGroupSpec, Proxy, Rule};
use swiftsub_core::normalize::build_nodes;
use swiftsub_core::{GenerateOptions, generate_profile};
use swiftsub_store::Store;

use crate::labels::rule_set_label;
use crate::rule_catalog;
use crate::template::{
    TemplateSnapshot, contextual_rule, parse_custom_rule_lines, retarget_rule_lines,
    rule_set_binding_from_url,
};

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct TemplateGroupRow {
    pub name: String,
    pub kind: GroupKind,
    pub custom_index: Option<usize>,
    pub builtin_module_id: Option<&'static str>,
    pub is_core: bool,
    pub is_aux: bool,
    pub rule_count: usize,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct TemplateRuleChoice {
    pub binding: RuleSetBinding,
    pub source: String,
    pub active: bool,
    pub enabled: bool,
    pub is_custom: bool,
}

#[derive(Clone, Debug)]
pub enum OpenTemplateMode {
    Blank {
        name: String,
    },
    CopyPreset {
        preset: Preset,
        name: String,
    },
    FromCurrent {
        name: String,
        snapshot: TemplateSnapshot,
    },
    EditCustom {
        id: i64,
        name: String,
        snapshot: TemplateSnapshot,
    },
}

#[derive(Clone, Debug)]
pub struct TemplateEditorSession {
    pub edit_id: Option<i64>,
    pub name: String,
    pub base_preset: Preset,
    pub enabled_modules: HashSet<String>,
    pub disabled_rule_sets: HashSet<String>,
    pub rule_set_targets: HashMap<String, String>,
    pub policy_groups: Vec<PolicyGroupSpec>,
    pub custom_rule_sets: Vec<RuleSetBinding>,
    pub manual_rules: Vec<Rule>,
    pub base_snapshot: TemplateSnapshot,
}

impl TemplateEditorSession {
    pub fn open(mode: OpenTemplateMode, base_options: &GenerateOptions) -> Self {
        let (edit_id, name, mut snapshot) = match mode {
            OpenTemplateMode::Blank { name } => (
                None,
                name,
                TemplateSnapshot::from_preset(Preset::Minimal, base_options),
            ),
            OpenTemplateMode::CopyPreset { preset, name } => (
                None,
                name,
                TemplateSnapshot::from_preset(preset, base_options),
            ),
            OpenTemplateMode::FromCurrent { name, snapshot } => (None, name, snapshot),
            OpenTemplateMode::EditCustom { id, name, snapshot } => (Some(id), name, snapshot),
        };
        snapshot.remove_legacy_regions();
        let manual_rules =
            parse_custom_rule_lines(&snapshot.custom_rule_lines.join("\n")).unwrap_or_default();
        let mut enabled_modules: HashSet<String> =
            snapshot.enabled_modules.iter().cloned().collect();
        for required in ["select", "auto", "final"] {
            enabled_modules.insert(required.to_string());
        }
        let policy_groups = snapshot
            .policy_groups
            .iter()
            .filter(|g| !g.builtin && !g.removed)
            .cloned()
            .collect();

        Self {
            edit_id,
            name,
            base_preset: snapshot.preset,
            enabled_modules,
            disabled_rule_sets: snapshot.disabled_rule_sets.iter().cloned().collect(),
            rule_set_targets: snapshot.rule_set_targets.clone(),
            policy_groups,
            custom_rule_sets: snapshot.custom_rule_sets.clone(),
            manual_rules,
            base_snapshot: snapshot,
        }
    }

    pub fn base_rule_provider_url(&self) -> &str {
        if self.base_snapshot.rule_provider_base_url.trim().is_empty() {
            "https://fastly.jsdelivr.net/gh/MetaCubeX/meta-rules-dat@meta"
        } else {
            &self.base_snapshot.rule_provider_base_url
        }
    }

    pub fn set_name(&mut self, name: String) {
        self.name = name;
    }

    pub fn available_targets(&self) -> Vec<String> {
        let mut targets: Vec<String> = ["DIRECT", "REJECT", "REJECT-DROP"]
            .into_iter()
            .map(str::to_string)
            .collect();
        for module in catalog::MODULES
            .iter()
            .filter(|m| !matches!(m.kind, catalog::ModuleKind::Region(_)))
        {
            if self.enabled_modules.contains(module.id)
                || matches!(module.id, "select" | "auto" | "final")
            {
                targets.push(module.name.to_string());
            }
        }
        for group in &self.policy_groups {
            if !group.disabled && !group.removed {
                targets.push(group.name.clone());
            }
        }
        let mut seen = HashSet::new();
        targets.retain(|t| seen.insert(t.clone()));
        targets
    }

    pub fn all_rule_choices(&self) -> Vec<TemplateRuleChoice> {
        let mut choices = Vec::new();
        let mut seen = HashSet::new();
        let base_url = self.base_rule_provider_url();
        let active_targets: HashSet<String> = self.available_targets().into_iter().collect();

        for binding in &self.custom_rule_sets {
            seen.insert(binding.id.clone());
            let source = rule_catalog::SOURCES
                .iter()
                .find(|s| {
                    s.entries
                        .iter()
                        .any(|e| format!("{}-{}", s.id, e.id) == binding.id)
                })
                .map(|s| s.name)
                .unwrap_or("自定义链接");
            let enabled = !self.disabled_rule_sets.contains(&binding.id);
            choices.push(TemplateRuleChoice {
                binding: binding.clone(),
                source: source.into(),
                active: enabled && active_targets.contains(&binding.target),
                enabled,
                is_custom: true,
            });
        }
        for module in catalog::MODULES
            .iter()
            .filter(|m| !matches!(m.kind, catalog::ModuleKind::Region(_)))
        {
            for spec in module.rule_sets {
                if !seen.insert(spec.id.to_string()) {
                    continue;
                }
                let target = self
                    .rule_set_targets
                    .get(spec.id)
                    .cloned()
                    .unwrap_or_else(|| module.name.to_string());
                let enabled = !self.disabled_rule_sets.contains(spec.id);
                let active = enabled
                    && active_targets.contains(&target)
                    && (self.enabled_modules.contains(module.id) || target != module.name);
                choices.push(TemplateRuleChoice {
                    binding: RuleSetBinding {
                        id: spec.id.into(),
                        name: rule_set_label(spec.id),
                        url: format!("{}/{}", base_url.trim_end_matches('/'), spec.path),
                        behavior: spec.behavior.as_str().into(),
                        format: "mrs".into(),
                        target,
                        no_resolve: spec.no_resolve,
                    },
                    source: "内置规则".into(),
                    active,
                    enabled,
                    is_custom: false,
                });
            }
        }
        for source in rule_catalog::SOURCES {
            for entry in source.entries {
                let id = format!("{}-{}", source.id, entry.id);
                if !seen.insert(id) {
                    continue;
                }
                choices.push(TemplateRuleChoice {
                    binding: rule_catalog::binding_for(
                        source,
                        entry,
                        rule_catalog::mirror_from_base(base_url),
                        base_url,
                        &self.enabled_modules,
                    ),
                    source: source.name.into(),
                    active: false,
                    enabled: false,
                    is_custom: false,
                });
            }
        }
        choices
    }

    pub fn group_rows(&self) -> Vec<TemplateGroupRow> {
        let choices = self.all_rule_choices();
        let count_for = |target: &str| {
            let rs = choices
                .iter()
                .filter(|c| c.active && c.binding.target == target)
                .count();
            let manual = self
                .manual_rules
                .iter()
                .filter(|r| r.target == target)
                .count();
            rs + manual
        };

        let mut rows = Vec::new();
        for (idx, group) in self.policy_groups.iter().enumerate() {
            rows.push(TemplateGroupRow {
                name: group.name.clone(),
                kind: group.kind,
                custom_index: Some(idx),
                builtin_module_id: None,
                is_core: false,
                is_aux: false,
                rule_count: count_for(&group.name),
            });
        }
        for module in catalog::MODULES
            .iter()
            .filter(|m| !matches!(m.kind, catalog::ModuleKind::Region(_)))
        {
            if !self.enabled_modules.contains(module.id)
                && !matches!(module.id, "select" | "auto" | "final")
            {
                continue;
            }
            let kind = match module.kind {
                catalog::ModuleKind::Auto => GroupKind::UrlTest,
                _ => GroupKind::Select,
            };
            rows.push(TemplateGroupRow {
                name: module.name.to_string(),
                kind,
                custom_index: None,
                builtin_module_id: Some(module.id),
                is_core: matches!(module.id, "select" | "auto" | "final"),
                is_aux: false,
                rule_count: count_for(module.name),
            });
        }
        for aux in ["DIRECT", "REJECT", "REJECT-DROP"] {
            let count = count_for(aux);
            if count > 0 {
                rows.push(TemplateGroupRow {
                    name: aux.to_string(),
                    kind: GroupKind::Select,
                    custom_index: None,
                    builtin_module_id: None,
                    is_core: false,
                    is_aux: true,
                    rule_count: count,
                });
            }
        }
        rows
    }

    pub fn create_group(&mut self, name: &str, kind: GroupKind) -> Result<String, String> {
        let name = name.trim().to_string();
        if name.is_empty() {
            return Err("请输入策略组名称".into());
        }
        if matches!(name.as_str(), "DIRECT" | "REJECT" | "REJECT-DROP")
            || self.policy_groups.iter().any(|g| g.name == name)
            || catalog::MODULES.iter().any(|m| m.name == name)
        {
            return Err(format!("策略组「{name}」已存在或与系统名称冲突"));
        }
        self.policy_groups.push(PolicyGroupSpec {
            id: format!("custom-{}", uuid::Uuid::new_v4().simple()),
            name: name.clone(),
            kind,
            include_all_nodes: true,
            ..Default::default()
        });
        Ok(name)
    }

    pub fn rename_group(&mut self, custom_index: usize, new_name: &str) -> Result<(), String> {
        let new_name = new_name.trim().to_string();
        if new_name.is_empty() {
            return Err("策略组名称不能为空".into());
        }
        let old_name = self
            .policy_groups
            .get(custom_index)
            .ok_or("策略组不存在")?
            .name
            .clone();
        if old_name == new_name {
            return Ok(());
        }
        if matches!(new_name.as_str(), "DIRECT" | "REJECT" | "REJECT-DROP")
            || self
                .policy_groups
                .iter()
                .enumerate()
                .any(|(idx, g)| idx != custom_index && g.name == new_name)
            || catalog::MODULES.iter().any(|m| m.name == new_name)
        {
            return Err(format!("策略组「{new_name}」已存在或与系统名称冲突"));
        }
        self.policy_groups[custom_index].name = new_name.clone();
        for binding in &mut self.custom_rule_sets {
            if binding.target == old_name {
                binding.target = new_name.clone();
            }
        }
        for target in self.rule_set_targets.values_mut() {
            if *target == old_name {
                *target = new_name.clone();
            }
        }
        for rule in &mut self.manual_rules {
            if rule.target == old_name {
                rule.target = new_name.clone();
            }
        }
        Ok(())
    }

    pub fn delete_group(&mut self, custom_index: usize) -> Result<(), String> {
        if custom_index >= self.policy_groups.len() {
            return Err("策略组不存在".into());
        }
        let removed = self.policy_groups.remove(custom_index).name;
        let fallback = rule_catalog::SELECT_GROUP.to_string();
        for binding in &mut self.custom_rule_sets {
            if binding.target == removed {
                binding.target = fallback.clone();
            }
        }
        for target in self.rule_set_targets.values_mut() {
            if *target == removed {
                *target = fallback.clone();
            }
        }
        for rule in &mut self.manual_rules {
            if rule.target == removed {
                rule.target = fallback.clone();
            }
        }
        Ok(())
    }

    pub fn toggle_builtin_module(&mut self, module_id: &str, enabled: bool) -> Result<(), String> {
        if matches!(module_id, "select" | "auto" | "final") && !enabled {
            return Err("核心基础策略组不可移除".into());
        }
        let module = catalog::module(module_id).ok_or("未知内置模块")?;
        if enabled {
            self.enabled_modules.insert(module_id.to_string());
        } else {
            self.enabled_modules.remove(module_id);
            let fallback = rule_catalog::SELECT_GROUP.to_string();
            for binding in &mut self.custom_rule_sets {
                if binding.target == module.name {
                    binding.target = fallback.clone();
                }
            }
            for target in self.rule_set_targets.values_mut() {
                if *target == module.name {
                    *target = fallback.clone();
                }
            }
            for rule in &mut self.manual_rules {
                if rule.target == module.name {
                    rule.target = fallback.clone();
                }
            }
        }
        Ok(())
    }

    pub fn add_catalog_rule_to_group(&mut self, target: &str, rule_id: &str) -> Result<(), String> {
        let choice = self
            .all_rule_choices()
            .into_iter()
            .find(|c| c.binding.id == rule_id)
            .ok_or("找不到指定规则集")?;
        if let Some(existing) = self.custom_rule_sets.iter_mut().find(|b| b.id == rule_id) {
            existing.target = target.to_string();
        } else if catalog::MODULES
            .iter()
            .any(|m| m.rule_sets.iter().any(|s| s.id == rule_id))
        {
            self.rule_set_targets
                .insert(rule_id.to_string(), target.to_string());
        } else {
            let mut binding = choice.binding;
            binding.target = target.to_string();
            self.custom_rule_sets.push(binding);
        }
        self.disabled_rule_sets.remove(rule_id);
        Ok(())
    }

    pub fn add_custom_rule_url(
        &mut self,
        target: &str,
        url: &str,
    ) -> Result<RuleSetBinding, String> {
        let mut binding = rule_set_binding_from_url(url)?;
        binding.target = target.to_string();
        let base_id = binding.id.clone();
        let mut suffix = 2;
        while self.custom_rule_sets.iter().any(|b| b.id == binding.id) {
            binding.id = format!("{base_id}-{suffix}");
            suffix += 1;
        }
        self.disabled_rule_sets.remove(&binding.id);
        self.custom_rule_sets.push(binding.clone());
        Ok(binding)
    }

    pub fn update_rule_set_metadata(&mut self, updated: RuleSetBinding) -> Result<(), String> {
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
        Ok(())
    }

    pub fn toggle_rule_set(&mut self, rule_id: &str, enabled: bool) {
        if enabled {
            self.disabled_rule_sets.remove(rule_id);
        } else {
            self.disabled_rule_sets.insert(rule_id.to_string());
        }
    }

    pub fn remove_rule_set(&mut self, rule_id: &str) {
        self.custom_rule_sets.retain(|b| b.id != rule_id);
        self.rule_set_targets.remove(rule_id);
        self.disabled_rule_sets.insert(rule_id.to_string());
    }

    pub fn upsert_manual_rule(
        &mut self,
        edit_index: Option<usize>,
        target: &str,
        raw: &str,
    ) -> Result<(), String> {
        let trimmed = raw.trim();
        if trimmed.is_empty() {
            return Err("请输入规则内容".into());
        }
        let line = if Rule::parse(trimmed).is_ok() {
            trimmed.to_string()
        } else {
            contextual_rule(trimmed, target)
        };
        let rule = Rule::parse(&line).map_err(|e| format!("规则格式无效：{e}"))?;
        let targets = self.available_targets();
        if !targets.iter().any(|t| t == &rule.target) {
            return Err(format!("规则目标「{}」不存在或未启用", rule.target));
        }
        if let Some(idx) = edit_index {
            let slot = self.manual_rules.get_mut(idx).ok_or("规则不存在")?;
            *slot = rule;
        } else {
            self.manual_rules.push(rule);
        }
        Ok(())
    }

    pub fn delete_manual_rule(&mut self, index: usize) -> Result<(), String> {
        if index >= self.manual_rules.len() {
            return Err("规则不存在".into());
        }
        self.manual_rules.remove(index);
        Ok(())
    }

    /// Compiles and validates the current session into a `TemplateSnapshot`.
    pub fn build_validated_snapshot(&self) -> Result<TemplateSnapshot, String> {
        if self.name.trim().is_empty() {
            return Err("请输入模板名称".into());
        }
        let mut snapshot = self.base_snapshot.clone();
        snapshot.preset = self.base_preset;
        snapshot.enabled_modules = self.enabled_modules.iter().cloned().collect();
        snapshot.enabled_modules.sort();
        snapshot.disabled_rule_sets = self.disabled_rule_sets.iter().cloned().collect();
        snapshot.disabled_rule_sets.sort();
        snapshot.rule_set_targets = self.rule_set_targets.clone();
        snapshot.policy_groups = self.policy_groups.clone();
        snapshot.custom_rule_sets = self.custom_rule_sets.clone();
        snapshot.custom_rule_lines = self.manual_rules.iter().map(Rule::to_line).collect();
        let mut rule_order = snapshot.rule_order.clone();
        retarget_rule_lines(&mut rule_order, "", "");
        snapshot.rule_order = rule_order;

        let options = snapshot.generate_options(&GenerateOptions::default())?;
        let probe_nodes = build_nodes(
            vec![Proxy::new("direct", "校验节点", "127.0.0.1", 1)],
            "validation",
            "validation",
        );
        generate_profile(&probe_nodes, &options).map_err(|e| e.to_string())?;
        Ok(snapshot)
    }

    /// Validates and persists the template into SQLite `templates`, returning the saved ID.
    pub fn save(&mut self, store: &Store) -> Result<i64, String> {
        let snapshot = self.build_validated_snapshot()?;
        let json = serde_json::to_string(&snapshot).map_err(|e| e.to_string())?;
        let trimmed = self.name.trim();
        let id = match self.edit_id {
            Some(id) => {
                store
                    .update_custom_template(id, trimmed, &json)
                    .map_err(|e| e.to_string())?;
                id
            }
            None => store
                .add_custom_template(trimmed, &json)
                .map_err(|e| e.to_string())?,
        };
        self.edit_id = Some(id);
        self.base_snapshot = snapshot;
        Ok(id)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn template_editor_roundtrips_custom_groups_rules_and_saves_to_store() {
        let store = Store::open_in_memory().unwrap();
        let mut session = TemplateEditorSession::open(
            OpenTemplateMode::CopyPreset {
                preset: Preset::Minimal,
                name: "我的分流".into(),
            },
            &GenerateOptions::default(),
        );
        let group = session
            .create_group("开发专线", GroupKind::UrlTest)
            .unwrap();
        assert_eq!(group, "开发专线");
        session
            .upsert_manual_rule(None, "开发专线", "DOMAIN-SUFFIX,github.com")
            .unwrap();
        session.rename_group(0, "工程专线").unwrap();
        assert_eq!(session.manual_rules[0].target, "工程专线");

        let id = session.save(&store).unwrap();
        let templates = store.list_custom_templates().unwrap();
        assert_eq!(templates.len(), 1);
        assert_eq!(templates[0].id, id);
        assert_eq!(templates[0].name, "我的分流");
        assert!(templates[0].config_json.contains("工程专线"));
    }

    #[test]
    fn template_editor_rejects_empty_name_and_core_module_removal() {
        let mut session = TemplateEditorSession::open(
            OpenTemplateMode::Blank { name: "   ".into() },
            &GenerateOptions::default(),
        );
        assert!(session.toggle_builtin_module("select", false).is_err());
        assert!(session.build_validated_snapshot().is_err());
    }
}
