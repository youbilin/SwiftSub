//! Saved configuration library service, atomic YAML saving, external-edit conflict
//! protection, revision history rollback, and headless `SavedEditorSession` (32-step Undo/Redo).

use std::collections::{HashMap, HashSet};
use std::path::Path;

use serde::{Deserialize, Serialize};
use serde_yaml_ng::Value;
use swiftsub_core::model::Proxy;
use swiftsub_store::{
    ConfigRevision, NodeOverride, SavedConfig, SavedConfigWrite, Store,
    Subscription as StoredSubscription,
};

use crate::generation::validate_yaml;
use crate::saved_document::{EditorMetadata, SavedDocument};
use crate::settings::summarize_yaml_counts;

const MAX_UNDO_STEPS: usize = 32;

#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct GeneratedAssociation {
    pub id: String,
    pub name: String,
    pub yaml: String,
    pub source_json: Option<String>,
}

pub fn association_json(config: &SavedConfig) -> Result<String, String> {
    serde_json::to_string(&GeneratedAssociation {
        id: config.id.clone(),
        name: config.name.clone(),
        yaml: config.yaml.clone(),
        source_json: config.source_json.clone(),
    })
    .map_err(|e| e.to_string())
}

pub fn restore_association(json: &str, configs: &[SavedConfig]) -> Result<SavedConfig, String> {
    let baseline: GeneratedAssociation =
        serde_json::from_str(json).map_err(|e| format!("保存目标读取失败：{e}"))?;
    let mut config = configs
        .iter()
        .find(|config| config.id == baseline.id)
        .cloned()
        .ok_or("上次保存的配置已删除，请另存为新配置")?;
    // Restore the historical baseline so later manual edits still trigger conflict protection.
    config.name = baseline.name;
    config.yaml = baseline.yaml;
    config.source_json = baseline.source_json;
    Ok(config)
}

/// Build a Clash Verge `clash://install-config` deep-link URI with `name` first and `url` last.
pub fn clash_import_uri(subscription_url: &str, name: &str) -> String {
    let mut uri = url::Url::parse("clash://install-config").expect("static URI");
    uri.query_pairs_mut()
        .append_pair("name", name)
        .append_pair("url", subscription_url);
    uri.into()
}

pub fn save_generated_yaml(
    store: &Store,
    directory: &Path,
    previous: Option<&SavedConfig>,
    name: &str,
    yaml: &str,
    source: &str,
) -> Result<SavedConfig, String> {
    let name = name.trim();
    if name.is_empty() {
        return Err("请输入配置名称".into());
    }
    validate_yaml(yaml)?;
    if let Some(previous) = previous {
        let current = store
            .list_saved_configs()
            .map_err(|error| error.to_string())?
            .into_iter()
            .find(|config| config.id == previous.id)
            .ok_or("原配置已删除，请存为新配置")?;
        if current.yaml != previous.yaml
            || current.name != previous.name
            || current.source_json != previous.source_json
        {
            return Err("这份配置已在「我的配置」中修改，请另存为新配置，避免覆盖修改".into());
        }
        for prefix in ["yaml-editor", "visual-form", "visual-meta"] {
            if store
                .get_setting(&format!("{prefix}:{}", current.id))
                .map_err(|error| error.to_string())?
                .is_some_and(|draft| !draft.trim().is_empty())
            {
                return Err(
                    "这份配置还有未完成的编辑，请先在「我的配置」中处理，或另存为新配置".into(),
                );
            }
        }
        if std::fs::read_to_string(current.path(directory)).is_ok_and(|text| text != current.yaml) {
            return Err("配置文件已被外部修改，请另存为新配置，避免覆盖修改".into());
        }
        // Repeated save/import keeps one subscription and avoids redundant history entries.
        if current.name == name
            && current.yaml == yaml
            && current.source_json.as_deref() == Some(source)
            && std::fs::read_to_string(current.path(directory)).is_ok_and(|text| text == yaml)
        {
            return Ok(current);
        }
    }
    store
        .save_yaml_config(
            directory,
            previous.map(|config| config.id.as_str()),
            name,
            yaml,
            Some(source),
        )
        .map_err(|error| error.to_string())
}

#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct SavedYamlDraft {
    pub name: String,
    pub yaml: String,
    #[serde(default)]
    pub file_baseline: Option<String>,
}

#[derive(Deserialize)]
#[serde(untagged)]
enum StoredDraft {
    Current(SavedYamlDraft),
    Legacy((String, String)),
}

pub fn read_yaml_draft(store: &Store, id: &str) -> Result<Option<SavedYamlDraft>, String> {
    let Some(json) = store
        .get_setting(&format!("yaml-editor:{id}"))
        .map_err(|error| error.to_string())?
        .filter(|json| !json.trim().is_empty())
    else {
        return Ok(None);
    };
    match serde_json::from_str::<StoredDraft>(&json)
        .map_err(|error| format!("YAML 草稿读取失败，原数据已保留：{error}"))?
    {
        StoredDraft::Current(draft) => Ok(Some(draft)),
        StoredDraft::Legacy((name, yaml)) => Ok(Some(SavedYamlDraft {
            name,
            yaml,
            file_baseline: None,
        })),
    }
}

#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct SavedFormDraft {
    pub yaml: String,
    pub group: Option<String>,
    pub group_values: (String, String, String, String),
    pub group_baseline: Option<(String, String, String, String)>,
    pub node: Option<String>,
    pub node_values: (String, String, String),
    pub node_baseline: Option<(String, String, String)>,
    pub basic: (String, String, String, bool, bool),
    pub basic_baseline: Option<(String, String, String, bool, bool)>,
}

pub struct SavedVisualDrafts {
    pub meta: Option<(String, EditorMetadata)>,
    pub form: Option<SavedFormDraft>,
}

pub fn read_visual_drafts(store: &Store, id: &str) -> Result<SavedVisualDrafts, String> {
    fn read<T: serde::de::DeserializeOwned>(store: &Store, key: &str) -> Result<Option<T>, String> {
        store
            .get_setting(key)
            .map_err(|error| error.to_string())?
            .filter(|json| !json.trim().is_empty())
            .map(|json| {
                serde_json::from_str(&json)
                    .map_err(|error| format!("节点与策略组草稿读取失败，原数据已保留：{error}"))
            })
            .transpose()
    }
    Ok(SavedVisualDrafts {
        meta: read(store, &format!("visual-meta:{id}"))?,
        form: read(store, &format!("visual-form:{id}"))?,
    })
}

pub fn saved_edit_source(
    existing: &SavedConfig,
    yaml: &str,
    visual: Option<&SavedDocument>,
    raw: bool,
    pending: bool,
) -> Result<Option<String>, String> {
    if yaml == existing.yaml && !pending {
        return Ok(existing.source_json.clone());
    }
    if raw {
        // YAML edits replace disabled-item metadata but retain unrelated extension metadata.
        let doc = SavedDocument::parse(yaml, None)?;
        doc.validate()?;
        return doc.source_json(existing.source_json.as_deref()).map(Some);
    }
    visual
        .ok_or_else(|| "没有可编辑的配置，请检查 YAML".to_string())?
        .source_json(existing.source_json.as_deref())
        .map(Some)
}

#[derive(Clone, Debug, Default, Serialize, Deserialize, PartialEq, Eq)]
pub struct RuleVisibility {
    pub disabled_sets: HashSet<String>,
    pub disabled_manual: Vec<String>,
}

#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct DraftNode {
    pub source_id: i64,
    pub source_key: String,
    pub yaml: String,
    pub enabled: bool,
    pub listen_port: Option<u16>,
}

#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct GenerationDraft {
    pub source_json: String,
    pub workspace_json: Option<String>,
    pub rule_content_json: Option<String>,
    pub yaml: Option<String>,
    #[serde(default)]
    pub deleted_nodes: HashSet<String>,
    #[serde(default)]
    pub node_order: Vec<String>,
    #[serde(default)]
    pub rule_visibility: RuleVisibility,
    #[serde(default)]
    pub nodes: Vec<DraftNode>,
}

pub fn draft_node_overrides(
    store: &Store,
    nodes: &[DraftNode],
    subscriptions: &[StoredSubscription],
) -> Result<Vec<NodeOverride>, String> {
    let mut overrides = Vec::new();
    let mut previous = HashMap::new();
    for node in nodes.iter().filter(|node| {
        subscriptions
            .iter()
            .any(|subscription| subscription.id == node.source_id)
    }) {
        if let std::collections::hash_map::Entry::Vacant(entry) = previous.entry(node.source_id) {
            entry.insert(
                store
                    .list_node_overrides(node.source_id)
                    .map_err(|error| error.to_string())?,
            );
        }
        let proxy = Proxy::from_yaml_text(&node.yaml).map_err(|error| error.to_string())?;
        let existing = previous
            .get(&node.source_id)
            .and_then(|items| items.get(&node.source_key));
        overrides.push(NodeOverride {
            sub_id: node.source_id,
            node_key: node.source_key.clone(),
            alias: Some(proxy.name().into()),
            enabled: Some(node.enabled),
            listen_port: node.listen_port,
            sort_order: existing.and_then(|item| item.sort_order),
            extras: Some(node.yaml.clone()),
        });
    }
    Ok(overrides)
}

pub fn save_temporary_config(
    store: &Store,
    directory: &Path,
    previous: Option<&SavedConfig>,
    name: &str,
    draft: &GenerationDraft,
) -> Result<SavedConfig, String> {
    let json = serde_json::to_string(draft).map_err(|error| error.to_string())?;
    let existing = if let Some(previous) = previous {
        let current = store
            .list_saved_configs()
            .map_err(|error| error.to_string())?
            .into_iter()
            .find(|config| config.id == previous.id)
            .ok_or("配置已删除，请存为新配置")?;
        if current.yaml != previous.yaml
            || current.name != previous.name
            || current.source_json != previous.source_json
        {
            return Err("此配置已被其他操作修改，草稿已保留，请重新打开或存为新配置".into());
        }
        Some(current)
    } else {
        None
    };
    let config = match (draft.yaml.as_deref(), existing) {
        (None, Some(config)) => config,
        (yaml, previous) => {
            let yaml = yaml.unwrap_or(
                "mixed-port: 7890\nproxies: []\nproxy-groups: []\nrules:\n  - MATCH,DIRECT\n",
            );
            save_generated_yaml(
                store,
                directory,
                previous.as_ref(),
                name,
                yaml,
                &draft.source_json,
            )?
        }
    };
    store
        .set_setting(&format!("generation-draft:{}", config.id), &json)
        .map_err(|error| error.to_string())?;
    if !config.path(directory).exists() {
        std::fs::create_dir_all(directory).map_err(|error| error.to_string())?;
        std::fs::write(config.path(directory), &config.yaml).map_err(|error| error.to_string())?;
    }
    Ok(config)
}

#[derive(Clone, Debug)]
pub struct RevisionSummary {
    pub revision: ConfigRevision,
    pub proxies: usize,
    pub groups: usize,
    pub rules: usize,
}

pub fn list_revision_summaries(
    store: &Store,
    config_id: &str,
) -> Result<Vec<RevisionSummary>, String> {
    let list = store
        .config_history(config_id)
        .map_err(|error| error.to_string())?;
    Ok(list
        .into_iter()
        .map(|revision| {
            let (proxies, groups, rules) = summarize_yaml_counts(&revision.yaml);
            RevisionSummary {
                revision,
                proxies,
                groups,
                rules,
            }
        })
        .collect())
}

pub fn rollback_config_revision(
    store: &Store,
    configs_dir: &Path,
    config_id: &str,
    revision_id: i64,
) -> Result<SavedConfig, String> {
    let revisions = store
        .config_history(config_id)
        .map_err(|error| error.to_string())?;
    let revision = revisions
        .into_iter()
        .find(|rev| rev.id == revision_id)
        .ok_or("找不到指定的历史版本")?;
    let saved = store
        .save_config_batch(
            configs_dir,
            &[SavedConfigWrite {
                id: Some(config_id),
                name: &revision.name,
                yaml: &revision.yaml,
                source_json: revision.source_json.as_deref(),
                reason: "恢复历史版本",
                file_baseline: None,
            }],
        )
        .map_err(|error| error.to_string())?;
    for prefix in ["visual-meta", "visual-form", "yaml-editor"] {
        let _ = store.set_setting(&format!("{prefix}:{config_id}"), "");
    }
    saved
        .into_iter()
        .next()
        .ok_or_else(|| "历史版本恢复未返回配置记录".into())
}

/// Headless visual editor session over a `SavedDocument` with 32-step Undo/Redo,
/// external file modification detection, and corrupt draft preservation/recovery.
#[derive(Clone, Debug)]
pub struct SavedEditorSession {
    pub config_id: String,
    pub name: String,
    pub original: SavedConfig,
    pub raw_yaml: String,
    pub document: Option<SavedDocument>,
    pub raw_edited: bool,
    pub dirty: bool,
    pub file_baseline: Option<String>,
    pub external_change: bool,
    pub corrupt_draft: bool,
    pub error: Option<String>,
    pub undo: Vec<SavedDocument>,
    pub redo: Vec<SavedDocument>,
}

impl SavedEditorSession {
    pub fn open(store: &Store, configs_dir: &Path, config: SavedConfig) -> Result<Self, String> {
        let mut corrupt_draft = false;
        let mut error = None;

        let yaml_draft = match read_yaml_draft(store, &config.id) {
            Ok(draft) => draft,
            Err(err) => {
                corrupt_draft = true;
                error = Some(err);
                None
            }
        };
        let visual_drafts = match read_visual_drafts(store, &config.id) {
            Ok(drafts) => Some(drafts),
            Err(err) => {
                corrupt_draft = true;
                if error.is_none() {
                    error = Some(err);
                }
                None
            }
        };

        let (name, raw_yaml, file_baseline, dirty) = match yaml_draft {
            Some(draft) => {
                let dirty = draft.name != config.name || draft.yaml != config.yaml;
                (draft.name, draft.yaml, draft.file_baseline, dirty)
            }
            None => (config.name.clone(), config.yaml.clone(), None, false),
        };

        let mut document = match SavedDocument::parse(&raw_yaml, config.source_json.as_deref()) {
            Ok(mut doc) => {
                if let Some(ref drafts) = visual_drafts
                    && let Some((ref meta_yaml, ref meta)) = drafts.meta
                    && meta_yaml == &raw_yaml
                {
                    doc.metadata = meta.clone();
                }
                Some(doc)
            }
            Err(err) => {
                if error.is_none() {
                    error = Some(err);
                }
                None
            }
        };

        if let Some(ref mut doc) = document
            && doc.validate().is_err()
        {
            // Keep document open for repair while surfacing validation message.
            if error.is_none() {
                error = doc.validate().err();
            }
        }

        let mut session = Self {
            config_id: config.id.clone(),
            name,
            original: config,
            raw_yaml,
            document,
            raw_edited: false,
            dirty,
            file_baseline,
            external_change: false,
            corrupt_draft,
            error,
            undo: Vec::new(),
            redo: Vec::new(),
        };
        let _ = session.check_external_file(configs_dir);
        Ok(session)
    }

    pub fn check_external_file(&mut self, configs_dir: &Path) -> Result<bool, String> {
        let path = self.original.path(configs_dir);
        match std::fs::read(&path) {
            Ok(content) => {
                let baseline = self.file_baseline.as_deref().unwrap_or(&self.original.yaml);
                self.external_change = content != baseline.as_bytes();
                if !self.external_change
                    && self.file_baseline.as_deref() == Some(self.original.yaml.as_str())
                {
                    self.file_baseline = None;
                }
                Ok(self.external_change)
            }
            Err(err) if err.kind() == std::io::ErrorKind::NotFound => {
                self.external_change = false;
                Ok(false)
            }
            Err(err) => Err(format!("配置文件读取失败：{err}")),
        }
    }

    /// Mutates the underlying `SavedDocument` transactionally, pushing onto the 32-step Undo stack.
    pub fn mutate<F>(&mut self, edit: F) -> Result<(), String>
    where
        F: FnOnce(&mut SavedDocument) -> Result<(), String>,
    {
        let doc = self
            .document
            .as_mut()
            .ok_or_else(|| "当前 YAML 无法解析为可视化文档，请先在完整 YAML 中修复".to_string())?;
        let previous = doc.clone();
        doc.transaction(edit)?;
        let next_yaml = doc.yaml()?;
        if self.undo.len() >= MAX_UNDO_STEPS {
            self.undo.remove(0);
        }
        self.undo.push(previous);
        self.redo.clear();
        self.raw_yaml = next_yaml;
        self.raw_edited = false;
        self.dirty = true;
        self.error = None;
        Ok(())
    }

    pub fn undo(&mut self) -> Result<bool, String> {
        let Some(previous) = self.undo.pop() else {
            return Ok(false);
        };
        if let Some(current) = self.document.replace(previous) {
            if self.redo.len() >= MAX_UNDO_STEPS {
                self.redo.remove(0);
            }
            self.redo.push(current);
        }
        if let Some(doc) = &self.document {
            self.raw_yaml = doc.yaml()?;
        }
        self.raw_edited = false;
        self.dirty = true;
        self.error = None;
        Ok(true)
    }

    pub fn redo(&mut self) -> Result<bool, String> {
        let Some(next) = self.redo.pop() else {
            return Ok(false);
        };
        if let Some(current) = self.document.replace(next) {
            if self.undo.len() >= MAX_UNDO_STEPS {
                self.undo.remove(0);
            }
            self.undo.push(current);
        }
        if let Some(doc) = &self.document {
            self.raw_yaml = doc.yaml()?;
        }
        self.raw_edited = false;
        self.dirty = true;
        self.error = None;
        Ok(true)
    }

    pub fn can_undo(&self) -> bool {
        !self.undo.is_empty()
    }

    pub fn can_redo(&self) -> bool {
        !self.redo.is_empty()
    }

    pub fn apply_raw_yaml(&mut self, yaml: String) -> Result<(), String> {
        validate_yaml(&yaml)?;
        let next_doc = SavedDocument::parse(&yaml, None)?;
        if let Some(previous) = self.document.replace(next_doc) {
            if self.undo.len() >= MAX_UNDO_STEPS {
                self.undo.remove(0);
            }
            self.undo.push(previous);
            self.redo.clear();
        }
        self.raw_yaml = yaml;
        self.raw_edited = true;
        self.dirty = true;
        self.error = None;
        Ok(())
    }

    pub fn import_from_source(
        &mut self,
        source_id: i64,
        nodes: Vec<Value>,
        replace_removed: bool,
    ) -> Result<(), String> {
        self.mutate(|doc| doc.sync_source_nodes(source_id, nodes, replace_removed))
    }

    pub fn checkpoint(&self, store: &Store) -> Result<(), String> {
        if self.corrupt_draft {
            // Never overwrite a corrupt draft until the user explicitly discards it.
            return Ok(());
        }
        let yaml_key = format!("yaml-editor:{}", self.config_id);
        let meta_key = format!("visual-meta:{}", self.config_id);
        if !self.dirty && self.file_baseline.is_none() {
            if store
                .get_setting(&yaml_key)
                .map_err(|e| e.to_string())?
                .is_some_and(|v| !v.is_empty())
            {
                store
                    .set_setting(&yaml_key, "")
                    .map_err(|e| e.to_string())?;
            }
            return Ok(());
        }
        let draft = SavedYamlDraft {
            name: self.name.clone(),
            yaml: self.raw_yaml.clone(),
            file_baseline: self.file_baseline.clone(),
        };
        let encoded = serde_json::to_string(&draft).map_err(|e| e.to_string())?;
        store
            .set_setting(&yaml_key, &encoded)
            .map_err(|e| e.to_string())?;

        if let Some(doc) = &self.document {
            let meta_json = serde_json::to_string(&(&self.raw_yaml, &doc.metadata))
                .map_err(|e| e.to_string())?;
            store
                .set_setting(&meta_key, &meta_json)
                .map_err(|e| e.to_string())?;
        }
        Ok(())
    }

    pub fn reload_external(&mut self, store: &Store, configs_dir: &Path) -> Result<(), String> {
        let yaml = std::fs::read_to_string(self.original.path(configs_dir))
            .map_err(|error| format!("配置文件读取失败：{error}"))?;
        for prefix in ["yaml-editor", "visual-form", "visual-meta"] {
            if let Some(draft) = store
                .get_setting(&format!("{prefix}:{}", self.config_id))
                .map_err(|error| error.to_string())?
                .filter(|draft| !draft.is_empty())
            {
                store
                    .set_setting(
                        &format!(
                            "preserved-{prefix}:{}:{}",
                            self.config_id,
                            uuid::Uuid::new_v4()
                        ),
                        &draft,
                    )
                    .map_err(|error| error.to_string())?;
            }
        }
        self.file_baseline = (yaml != self.original.yaml).then(|| yaml.clone());
        self.external_change = false;
        self.corrupt_draft = false;
        self.raw_yaml = yaml.clone();
        self.document = SavedDocument::parse(&yaml, self.original.source_json.as_deref()).ok();
        self.raw_edited = false;
        self.dirty = self.file_baseline.is_some();
        self.undo.clear();
        self.redo.clear();
        self.error = None;
        self.checkpoint(store)?;
        Ok(())
    }

    pub fn discard_corrupt_draft(
        &mut self,
        store: &Store,
        configs_dir: &Path,
    ) -> Result<(), String> {
        for prefix in ["yaml-editor", "visual-meta", "visual-form"] {
            let key = format!("{prefix}:{}", self.config_id);
            if let Some(draft) = store
                .get_setting(&key)
                .map_err(|error| error.to_string())?
                .filter(|draft| !draft.trim().is_empty())
            {
                store
                    .set_setting(
                        &format!(
                            "preserved-{prefix}:{}:{}",
                            self.config_id,
                            uuid::Uuid::new_v4()
                        ),
                        &draft,
                    )
                    .map_err(|error| error.to_string())?;
            }
            store
                .set_setting(&key, "")
                .map_err(|error| error.to_string())?;
        }
        let fresh = Self::open(store, configs_dir, self.original.clone())?;
        *self = fresh;
        Ok(())
    }

    pub fn save(
        &mut self,
        store: &Store,
        configs_dir: &Path,
        save_as_new: bool,
        new_name: Option<String>,
        accept_external: bool,
    ) -> Result<SavedConfig, String> {
        let name = new_name.unwrap_or_else(|| self.name.clone());
        let name = name.trim().to_string();
        if name.is_empty() {
            return Err("请输入配置名称".into());
        }
        validate_yaml(&self.raw_yaml)?;
        if !save_as_new && !accept_external && self.check_external_file(configs_dir)? {
            return Err(
                "配置文件已被外部修改，原文件与当前草稿均已保留。可载入文件修改或另存一份".into(),
            );
        }
        let source_json = saved_edit_source(
            &self.original,
            &self.raw_yaml,
            self.document.as_ref(),
            self.raw_edited,
            self.dirty,
        )?;
        let baseline_text = if accept_external {
            std::fs::read_to_string(self.original.path(configs_dir)).ok()
        } else {
            self.file_baseline.clone()
        };
        let saved = store
            .save_config_batch(
                configs_dir,
                &[SavedConfigWrite {
                    id: if save_as_new {
                        None
                    } else {
                        Some(self.config_id.as_str())
                    },
                    name: &name,
                    yaml: &self.raw_yaml,
                    source_json: source_json.as_deref(),
                    reason: if save_as_new {
                        "另存为副本"
                    } else {
                        "编辑配置"
                    },
                    file_baseline: baseline_text.as_deref(),
                }],
            )
            .map_err(|error| error.to_string())?
            .into_iter()
            .next()
            .ok_or_else(|| "保存配置未返回记录".to_string())?;

        if !save_as_new {
            for prefix in ["yaml-editor", "visual-meta", "visual-form"] {
                let _ = store.set_setting(&format!("{prefix}:{}", self.config_id), "");
            }
            self.original = saved.clone();
            self.name = saved.name.clone();
            self.file_baseline = None;
            self.external_change = false;
            self.corrupt_draft = false;
            self.dirty = false;
            self.raw_edited = false;
            self.error = None;
        }
        Ok(saved)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::generation::generate_yaml_output;
    use swiftsub_core::GenerateOptions;
    use swiftsub_core::catalog::Preset;
    use swiftsub_core::normalize::build_nodes;
    use swiftsub_store::NewSubscription;

    struct TestDirectory(std::path::PathBuf);

    impl TestDirectory {
        fn new() -> Self {
            Self(std::env::temp_dir().join(format!(
                "swiftsub-engine-saved-{}-{}",
                std::process::id(),
                uuid::Uuid::new_v4().simple()
            )))
        }
    }

    impl Drop for TestDirectory {
        fn drop(&mut self) {
            let _ = std::fs::remove_dir_all(&self.0);
        }
    }

    #[test]
    fn generated_save_uses_current_nodes_and_keeps_one_record_on_repeat_and_update() {
        let directory = TestDirectory::new();
        let store = Store::open_in_memory().unwrap();
        let mut nodes = build_nodes(
            (0..100)
                .map(|index| {
                    Proxy::new(
                        "trojan",
                        format!("Node-{index}"),
                        format!("node-{index}.example.org"),
                        443,
                    )
                })
                .collect(),
            "test",
            "test",
        );
        for node in &mut nodes {
            node.proxy.fields_mut().insert(
                "password".into(),
                serde_yaml_ng::Value::String("test-password".into()),
            );
        }
        nodes[0].enabled = false;
        let options = GenerateOptions {
            preset: Preset::Minimal,
            ..Default::default()
        };
        let yaml = generate_yaml_output(&nodes, &options).unwrap();
        let source = r#"{"routing":{"preset":"minimal"}}"#;
        let first =
            save_generated_yaml(&store, &directory.0, None, "  日常配置  ", &yaml, source).unwrap();
        let parsed: serde_yaml_ng::Value = serde_yaml_ng::from_str(&first.yaml).unwrap();
        assert_eq!(parsed["proxies"].as_sequence().unwrap().len(), 99);
        assert_eq!(first.name, "日常配置");
        let repeated = save_generated_yaml(
            &store,
            &directory.0,
            Some(&first),
            &first.name,
            &yaml,
            source,
        )
        .unwrap();
        assert_eq!(repeated.id, first.id);
        assert_eq!(store.config_history(&first.id).unwrap().len(), 1);
        nodes[1].set_name("Updated node");
        let changed_yaml = generate_yaml_output(&nodes, &options).unwrap();
        let updated = save_generated_yaml(
            &store,
            &directory.0,
            Some(&repeated),
            &first.name,
            &changed_yaml,
            source,
        )
        .unwrap();
        assert_eq!(updated.id, first.id);
        assert_ne!(updated.yaml, first.yaml);
        assert_eq!(updated.yaml, changed_yaml);
        assert_eq!(store.list_saved_configs().unwrap().len(), 1);
        assert_eq!(
            std::fs::read_to_string(updated.path(&directory.0)).unwrap(),
            changed_yaml
        );
    }

    #[test]
    fn generated_output_rejects_no_enabled_nodes_and_invalid_save_without_writes() {
        let options = GenerateOptions::default();
        assert!(
            generate_yaml_output(&[], &options)
                .unwrap_err()
                .contains("启用节点")
        );
        let mut nodes = build_nodes(
            vec![Proxy::new("direct", "test", "127.0.0.1", 1)],
            "test",
            "test",
        );
        nodes[0].enabled = false;
        assert!(generate_yaml_output(&nodes, &options).is_err());
        let directory = TestDirectory::new();
        let store = Store::open_in_memory().unwrap();
        assert!(
            save_generated_yaml(&store, &directory.0, None, "test", "proxies: wrong", "{}")
                .is_err()
        );
        assert!(save_generated_yaml(&store, &directory.0, None, " ", "proxies: []", "{}").is_err());
        assert!(store.list_saved_configs().unwrap().is_empty());
        assert!(!directory.0.exists());
    }

    #[test]
    fn restart_restores_same_save_target_and_keeps_historical_conflict_baseline() {
        let directory = TestDirectory::new();
        std::fs::create_dir_all(&directory.0).unwrap();
        let database = directory.0.join("test.sqlite3");
        let first;
        {
            let store = Store::open(&database).unwrap();
            first = save_generated_yaml(&store, &directory.0, None, "日常", "proxies: []", "{}")
                .unwrap();
            store
                .set_setting("generated-target:1", &association_json(&first).unwrap())
                .unwrap();
        }
        let store = Store::open(&database).unwrap();
        let association = store.get_setting("generated-target:1").unwrap().unwrap();
        let restored =
            restore_association(&association, &store.list_saved_configs().unwrap()).unwrap();
        assert_eq!(restored.id, first.id);
        let repeated = save_generated_yaml(
            &store,
            &directory.0,
            Some(&restored),
            "日常",
            "proxies: []",
            "{}",
        )
        .unwrap();
        assert_eq!(repeated.id, first.id);
        assert_eq!(store.config_history(&first.id).unwrap().len(), 1);
        store
            .save_yaml_config(
                &directory.0,
                Some(&first.id),
                "手动修改",
                "proxies: []\n# manual",
                None,
            )
            .unwrap();
        let restored =
            restore_association(&association, &store.list_saved_configs().unwrap()).unwrap();
        assert_eq!(restored.name, "日常");
        let error = save_generated_yaml(
            &store,
            &directory.0,
            Some(&restored),
            "日常",
            "proxies: []",
            "{}",
        )
        .unwrap_err();
        assert!(error.contains("避免覆盖"));
        assert_eq!(store.list_saved_configs().unwrap()[0].name, "手动修改");
        assert_eq!(store.list_saved_configs().unwrap().len(), 1);
        assert!(
            restore_association(&association, &[])
                .unwrap_err()
                .contains("已删除")
        );
        assert!(restore_association("invalid", &store.list_saved_configs().unwrap()).is_err());
    }

    #[test]
    fn saving_does_not_overwrite_external_file_edits() {
        let directory = TestDirectory::new();
        let store = Store::open_in_memory().unwrap();
        let first =
            save_generated_yaml(&store, &directory.0, None, "test", "proxies: []", "{}").unwrap();
        let manual = "proxies: []\n# edited outside SwiftSub";
        std::fs::write(first.path(&directory.0), manual).unwrap();
        assert!(
            save_generated_yaml(
                &store,
                &directory.0,
                Some(&first),
                "test",
                "proxies: []",
                "{}"
            )
            .unwrap_err()
            .contains("外部修改")
        );
        assert_eq!(
            std::fs::read_to_string(first.path(&directory.0)).unwrap(),
            manual
        );
        assert_eq!(store.config_history(&first.id).unwrap().len(), 1);
    }

    #[test]
    fn generated_save_preserves_saved_editor_drafts_external_edits_and_deleted_records() {
        let directory = TestDirectory::new();
        let store = Store::open_in_memory().unwrap();
        let first =
            save_generated_yaml(&store, &directory.0, None, "test", "proxies: []", "{}").unwrap();
        for prefix in ["yaml-editor", "visual-form", "visual-meta"] {
            let key = format!("{prefix}:{}", first.id);
            store.set_setting(&key, "unfinished text").unwrap();
            let error = save_generated_yaml(
                &store,
                &directory.0,
                Some(&first),
                "test",
                "proxies: []\nrules: []",
                "{}",
            )
            .unwrap_err();
            assert!(error.contains("未完成"), "{error}");
            assert_eq!(
                store.get_setting(&key).unwrap().as_deref(),
                Some("unfinished text")
            );
            assert_eq!(store.list_saved_configs().unwrap()[0].yaml, first.yaml);
            store.set_setting(&key, "").unwrap();
        }
        let manual_yaml = "proxies: []\n# manual edit\nrules: []";
        store
            .save_yaml_config(&directory.0, Some(&first.id), "renamed", manual_yaml, None)
            .unwrap();
        let error = save_generated_yaml(
            &store,
            &directory.0,
            Some(&first),
            "test",
            "proxies: []",
            "{}",
        )
        .unwrap_err();
        assert!(error.contains("避免覆盖"));
        assert_eq!(
            std::fs::read_to_string(first.path(&directory.0)).unwrap(),
            manual_yaml
        );
        store.delete_saved_config(&directory.0, &first.id).unwrap();
        let error = save_generated_yaml(
            &store,
            &directory.0,
            Some(&first),
            "test",
            "proxies: []",
            "{}",
        )
        .unwrap_err();
        assert!(error.contains("已删除"));
        assert!(store.list_saved_configs().unwrap().is_empty());
    }

    #[test]
    fn verge_import_preserves_unicode_name_and_nested_subscription_url() {
        let name = "工作 & 游戏 + 100% #1";
        let nested = "http://127.0.0.1:8765/p/id/config.yaml?token=a+b%2Fc&x=1#section";
        let uri = clash_import_uri(nested, name);
        let parsed = url::Url::parse(&uri).unwrap();
        let pairs: Vec<_> = parsed.query_pairs().collect();
        assert_eq!(parsed.scheme(), "clash");
        assert_eq!(parsed.host_str(), Some("install-config"));
        assert_eq!(pairs[0].0, "name");
        assert_eq!(pairs[0].1, name);
        assert_eq!(pairs[1].0, "url");
        assert_eq!(pairs[1].1, nested);
        assert_eq!(pairs.len(), 2);
        let raw_tail = parsed.query().unwrap().split_once("url=").unwrap().1;
        assert!(!raw_tail.contains('&'));
        assert!(!raw_tail.contains('+'));
    }

    #[test]
    fn validates_yaml_before_saving_without_reformatting_it() {
        for text in [
            "",
            "a: [",
            "- a",
            "proxies: wrong",
            "proxy-providers: []",
            "rules: []",
            "proxies: []\nrules: ['FINAL,DIRECT']",
        ] {
            assert!(validate_yaml(text).is_err(), "{text}");
        }
        for text in [
            "# keep comment\nproxies: []\nrules: ['MATCH,DIRECT']",
            "proxy-providers: {}\nproxy-groups: []",
        ] {
            assert!(validate_yaml(text).is_ok(), "{text}");
        }
    }

    #[test]
    fn old_yaml_drafts_restore_and_file_baselines_survive_restart() {
        let store = Store::open_in_memory().unwrap();
        store
            .set_setting("yaml-editor:test", "[\"name\",\"proxies: []\"]")
            .unwrap();
        assert_eq!(
            read_yaml_draft(&store, "test").unwrap().unwrap().name,
            "name"
        );
        let draft = SavedYamlDraft {
            name: "external".into(),
            yaml: "unfinished".into(),
            file_baseline: Some("external version".into()),
        };
        store
            .set_setting("yaml-editor:test", &serde_json::to_string(&draft).unwrap())
            .unwrap();
        assert_eq!(
            read_yaml_draft(&store, "test")
                .unwrap()
                .unwrap()
                .file_baseline,
            draft.file_baseline
        );
        store.set_setting("yaml-editor:test", "{broken").unwrap();
        assert!(read_yaml_draft(&store, "test").is_err());
        assert_eq!(
            store.get_setting("yaml-editor:test").unwrap().as_deref(),
            Some("{broken")
        );
    }

    #[test]
    fn visual_and_raw_copies_preserve_appropriate_metadata_without_stale_recipes() {
        let yaml = "proxies:\n  - {name: first, type: http, server: example.org, port: 443}\n  - {name: second, type: http, server: example.net, port: 443}\nproxy-groups:\n  - {name: Select, type: select, proxies: [first, second]}\nrules: ['MATCH,DIRECT']\n";
        let existing = SavedConfig {
            id: "test".into(),
            name: "test".into(),
            yaml: yaml.into(),
            source_json: Some(
                r#"{"routing":{"old":true},"membership":[1],"filename":"old.yaml","external":{"keep":true}}"#
                    .into(),
            ),
            created_at: 0,
            updated_at: 0,
        };
        let mut doc = SavedDocument::parse(yaml, existing.source_json.as_deref()).unwrap();
        doc.transaction(|doc| doc.toggle_node("first", false))
            .unwrap();
        let edited = doc.yaml().unwrap();
        let source = saved_edit_source(&existing, &edited, Some(&doc), false, true)
            .unwrap()
            .unwrap();
        let mut reopened = SavedDocument::parse(&edited, Some(&source)).unwrap();
        assert_eq!(reopened.metadata.disabled_nodes.len(), 1);
        reopened
            .transaction(|doc| doc.toggle_node("first", true))
            .unwrap();
        assert!(reopened.names("proxies").contains(&"first".into()));
        let source: serde_json::Value = serde_json::from_str(&source).unwrap();
        assert_eq!(source["external"]["keep"], true);
        assert!(source.get("routing").is_none());
        let raw_source = saved_edit_source(&existing, &edited, Some(&doc), true, true)
            .unwrap()
            .unwrap();
        let raw_doc = SavedDocument::parse(&edited, Some(&raw_source)).unwrap();
        assert!(raw_doc.metadata.disabled_nodes.is_empty());
        let raw_source: serde_json::Value = serde_json::from_str(&raw_source).unwrap();
        assert_eq!(raw_source["external"]["keep"], true);
        assert_eq!(
            saved_edit_source(&existing, yaml, None, true, false).unwrap(),
            existing.source_json
        );
    }

    #[test]
    fn malformed_visual_drafts_are_reported_and_remain_intact() {
        let store = Store::open_in_memory().unwrap();
        for prefix in ["visual-form", "visual-meta"] {
            let key = format!("{prefix}:test");
            store.set_setting(&key, "{unfinished").unwrap();
            assert!(read_visual_drafts(&store, "test").is_err());
            assert_eq!(
                store.get_setting(&key).unwrap().as_deref(),
                Some("{unfinished")
            );
            store.set_setting(&key, "").unwrap();
        }
    }

    #[test]
    fn configuration_drafts_restore_their_own_node_edits_and_switches() {
        let store = Store::open_in_memory().unwrap();
        let source_id = store
            .add_subscription(&NewSubscription::url("fixture", "https://example.org/sub"))
            .unwrap();
        store
            .set_node_override_alias(source_id, "stable", "Other configuration")
            .unwrap();
        let node = DraftNode {
            source_id,
            source_key: "stable".into(),
            yaml: Proxy::new("direct", "Saved name", "saved.example.org", 8443)
                .to_yaml_text()
                .unwrap(),
            enabled: false,
            listen_port: Some(12000),
        };
        let json = serde_json::to_string(&vec![node]).unwrap();
        let nodes: Vec<DraftNode> = serde_json::from_str(&json).unwrap();
        let overrides =
            draft_node_overrides(&store, &nodes, &store.list_subscriptions().unwrap()).unwrap();
        store
            .save_routing_profile_with_node_overrides(&HashMap::new(), None, None, &overrides)
            .unwrap();
        let restored = store
            .list_node_overrides(source_id)
            .unwrap()
            .remove("stable")
            .unwrap();
        assert_eq!(restored.alias.as_deref(), Some("Saved name"));
        assert_eq!(restored.enabled, Some(false));
        assert_eq!(restored.listen_port, Some(12000));
        assert_eq!(
            Proxy::from_yaml_text(restored.extras.as_deref().unwrap())
                .unwrap()
                .server(),
            "saved.example.org"
        );
        assert!(
            draft_node_overrides(&store, &nodes, &[])
                .unwrap()
                .is_empty()
        );
    }

    #[test]
    fn temporary_save_updates_its_own_file_and_retains_incomplete_draft() {
        let store = Store::open_in_memory().unwrap();
        let directory = TestDirectory::new();
        let mut draft = GenerationDraft {
            source_json: "{}".into(),
            workspace_json: Some("unfinished input".into()),
            rule_content_json: None,
            yaml: None,
            deleted_nodes: HashSet::new(),
            node_order: Vec::new(),
            rule_visibility: Default::default(),
            nodes: Vec::new(),
        };
        let first = save_temporary_config(&store, &directory.0, None, "配置 1", &draft).unwrap();
        assert!(first.path(&directory.0).exists());
        validate_yaml(&first.yaml).unwrap();
        draft.workspace_json = Some("still unfinished".into());
        draft.yaml = Some("mixed-port: 7891\nproxies: []\nrules: ['MATCH,DIRECT']\n".into());
        let second =
            save_temporary_config(&store, &directory.0, Some(&first), "配置 1", &draft).unwrap();
        assert_eq!(first.id, second.id);
        assert_eq!(store.list_saved_configs().unwrap().len(), 1);
        assert_eq!(
            std::fs::read_to_string(first.path(&directory.0)).unwrap(),
            second.yaml
        );
        assert_ne!(first.yaml, second.yaml);
        draft.yaml = None;
        let third =
            save_temporary_config(&store, &directory.0, Some(&second), "配置 1", &draft).unwrap();
        assert_eq!(third.yaml, second.yaml);
        assert_eq!(
            std::fs::read_to_string(third.path(&directory.0)).unwrap(),
            second.yaml
        );
        let saved: GenerationDraft = serde_json::from_str(
            &store
                .get_setting(&format!("generation-draft:{}", first.id))
                .unwrap()
                .unwrap(),
        )
        .unwrap();
        assert_eq!(saved.workspace_json.as_deref(), Some("still unfinished"));
    }

    #[test]
    fn saved_editor_session_supports_32_step_undo_redo_and_external_conflict_recovery() {
        let directory = TestDirectory::new();
        let store = Store::open_in_memory().unwrap();
        let yaml = "proxies:\n  - {name: HK-1, type: http, server: hk.example.org, port: 443}\nproxy-groups:\n  - {name: Select, type: select, proxies: [HK-1]}\nrules:\n  - MATCH,Select\n";
        let config = store
            .save_yaml_config(&directory.0, None, "主配置", yaml, None)
            .unwrap();
        let mut session = SavedEditorSession::open(&store, &directory.0, config.clone()).unwrap();
        assert!(!session.can_undo());
        session
            .mutate(|doc| doc.add_rule("DOMAIN-SUFFIX,added-rule.test,Select"))
            .unwrap();
        assert!(session.can_undo());
        assert!(session.raw_yaml.contains("added-rule.test"));
        assert!(session.undo().unwrap());
        assert!(!session.raw_yaml.contains("added-rule.test"));
        assert!(session.can_redo());
        assert!(session.redo().unwrap());
        assert!(session.raw_yaml.contains("added-rule.test"));

        // External file edit blocks normal save until reloaded or accepted.
        let external = "proxies:\n  - {name: JP-1, type: http, server: jp.example.org, port: 443}\nproxy-groups:\n  - {name: Select, type: select, proxies: [JP-1]}\nrules:\n  - MATCH,Select\n";
        std::fs::write(config.path(&directory.0), external).unwrap();
        assert!(
            session
                .save(&store, &directory.0, false, None, false)
                .unwrap_err()
                .contains("外部修改")
        );
        session.reload_external(&store, &directory.0).unwrap();
        assert!(session.raw_yaml.contains("JP-1"));
        let saved = session
            .save(&store, &directory.0, false, None, true)
            .unwrap();
        assert!(saved.yaml.contains("JP-1"));
    }
}
