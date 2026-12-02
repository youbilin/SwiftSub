//! Pure ordering & drag-and-drop reorder algorithms for workspace nodes,
//! chains, policy groups, and filter groups.

use std::collections::{HashMap, HashSet};

use swiftsub_core::catalog;
use swiftsub_core::model::{ChainSpec, CustomGroupSpec, Node, PolicyGroupSpec};

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct WorkspaceGroupItem {
    pub name: String,
    pub index: Option<usize>,
    pub module: Option<&'static str>,
    pub filter: Option<usize>,
    pub enabled: bool,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum WorkspaceNodeKind {
    Node(usize),
    Chain(usize),
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct WorkspaceNodeItem {
    pub key: String,
    pub kind: WorkspaceNodeKind,
}

pub fn chain_order_key(name: &str) -> String {
    format!("chain:{name}")
}

pub fn positions(order: &[String]) -> HashMap<&str, usize> {
    order
        .iter()
        .enumerate()
        .map(|(index, key)| (key.as_str(), index))
        .collect()
}

pub fn group_items(
    groups: &[PolicyGroupSpec],
    filters: &[CustomGroupSpec],
    modules: &HashSet<String>,
    order: &[String],
) -> Vec<WorkspaceGroupItem> {
    let mut items = Vec::new();
    for (index, group) in groups.iter().enumerate() {
        if !group.builtin && !group.removed {
            items.push(WorkspaceGroupItem {
                name: group.name.clone(),
                index: Some(index),
                module: None,
                filter: None,
                enabled: !group.disabled,
            });
        }
    }
    for module in catalog::MODULES
        .iter()
        .filter(|module| !matches!(module.kind, catalog::ModuleKind::Region(_)))
    {
        let index = groups
            .iter()
            .position(|group| group.builtin_name() == Some(module.name));
        let spec = index.map(|index| &groups[index]);
        if spec.is_some_and(|group| group.removed)
            || (!modules.contains(module.id)
                && !matches!(module.id, "select" | "auto" | "final")
                && spec.is_none())
        {
            continue;
        }
        items.push(WorkspaceGroupItem {
            name: spec.map_or(module.name, |group| &group.name).to_string(),
            index,
            module: Some(module.id),
            filter: None,
            enabled: !spec.is_some_and(|group| group.disabled),
        });
    }
    for (index, filter) in filters.iter().enumerate() {
        items.push(WorkspaceGroupItem {
            name: filter.name.clone(),
            index: None,
            module: None,
            filter: Some(index),
            enabled: !filter.disabled,
        });
    }
    let ranks = positions(order);
    items.sort_by_key(|item| ranks.get(item.name.as_str()).copied().unwrap_or(usize::MAX));
    items
}

pub fn node_items(
    nodes: &[Node],
    chains: &[ChainSpec],
    order: &[String],
) -> Vec<WorkspaceNodeItem> {
    let mut items: Vec<_> = nodes
        .iter()
        .enumerate()
        .map(|(index, node)| WorkspaceNodeItem {
            key: node.source_key.clone(),
            kind: WorkspaceNodeKind::Node(index),
        })
        .chain(
            chains
                .iter()
                .enumerate()
                .map(|(index, chain)| WorkspaceNodeItem {
                    key: chain_order_key(&chain.name),
                    kind: WorkspaceNodeKind::Chain(index),
                }),
        )
        .collect();
    let ranks = positions(order);
    items.sort_by_key(|item| ranks.get(item.key.as_str()).copied().unwrap_or(usize::MAX));
    items
}

/// Moving down uses the target's original position, including the adjacent case.
/// Hidden items retain their slots until they become available again.
pub fn moved_order(
    saved: &[String],
    visible: &[String],
    dragged: &str,
    target: &str,
) -> Option<Vec<String>> {
    let from = visible.iter().position(|key| key == dragged)?;
    let to = visible.iter().position(|key| key == target)?;
    if from == to {
        return None;
    }
    let mut moved = visible.to_vec();
    let key = moved.remove(from);
    moved.insert(to, key);
    let visible: HashSet<_> = visible.iter().collect();
    let mut replacement = moved.into_iter();
    let mut order = Vec::new();
    let mut seen = HashSet::new();
    for key in saved {
        if !seen.insert(key) {
            continue;
        }
        if visible.contains(key) {
            if let Some(key) = replacement.next() {
                order.push(key);
            }
        } else {
            order.push(key.clone());
        }
    }
    order.extend(replacement);
    Some(order)
}

#[cfg(test)]
mod tests {
    use super::*;
    use swiftsub_core::model::{NodeFilter, Proxy};
    use swiftsub_core::normalize::build_nodes;

    fn keys(names: &[&str]) -> Vec<String> {
        names.iter().map(|name| (*name).into()).collect()
    }

    #[test]
    fn adjacent_and_long_moves_work_in_both_directions() {
        let visible = keys(&["a", "b", "c", "d"]);
        assert_eq!(
            moved_order(&visible, &visible, "a", "b"),
            Some(keys(&["b", "a", "c", "d"]))
        );
        assert_eq!(
            moved_order(&visible, &visible, "b", "a"),
            Some(keys(&["b", "a", "c", "d"]))
        );
        assert_eq!(
            moved_order(&visible, &visible, "a", "d"),
            Some(keys(&["b", "c", "d", "a"]))
        );
        assert_eq!(
            moved_order(&visible, &visible, "d", "a"),
            Some(keys(&["d", "a", "b", "c"]))
        );
        assert_eq!(moved_order(&visible, &visible, "a", "a"), None);
        assert_eq!(moved_order(&visible, &visible, "a", "missing"), None);
        assert_eq!(moved_order(&visible, &visible, "missing", "a"), None);
    }

    #[test]
    fn hidden_source_slots_survive_reordering_and_new_items_are_retained() {
        let saved = keys(&["a", "hidden", "a", "b", "missing"]);
        let visible = keys(&["a", "b", "new"]);
        let order = moved_order(&saved, &visible, "a", "b").unwrap();
        assert_eq!(order, keys(&["b", "hidden", "a", "missing", "new"]));
        let json = serde_json::to_string(&order).unwrap();
        assert_eq!(serde_json::from_str::<Vec<String>>(&json).unwrap(), order);
    }

    #[test]
    fn renamed_and_disabled_groups_share_one_order_with_filters() {
        let groups = vec![
            PolicyGroupSpec {
                id: "builtin:节点选择".into(),
                name: "手动出口".into(),
                builtin: true,
                ..Default::default()
            },
            PolicyGroupSpec {
                name: "工作".into(),
                disabled: true,
                ..Default::default()
            },
            PolicyGroupSpec {
                id: "builtin:自动选择".into(),
                name: "测速".into(),
                builtin: true,
                removed: true,
                disabled: true,
                ..Default::default()
            },
        ];
        let filters = vec![CustomGroupSpec::new("筛选", NodeFilter::default())];
        let items = group_items(
            &groups,
            &filters,
            &HashSet::new(),
            &keys(&["筛选", "工作", "手动出口", "漏网之鱼"]),
        );
        assert_eq!(
            items
                .iter()
                .map(|item| item.name.as_str())
                .collect::<Vec<_>>(),
            ["筛选", "工作", "手动出口", "漏网之鱼"]
        );
        assert_eq!(items[0].filter, Some(0));
        assert!(!items[1].enabled);
        assert_eq!(items[2].index, Some(0));
        assert_eq!(items[2].module, Some("select"));
    }

    #[test]
    fn node_and_chain_order_keeps_source_identity_and_disabled_nodes() {
        let mut nodes = build_nodes(
            vec![
                Proxy::new("direct", "A", "127.0.0.1", 1),
                Proxy::new("direct", "B", "127.0.0.2", 1),
            ],
            "test",
            "test",
        );
        nodes[1].enabled = false;
        let chain = ChainSpec::new(
            "Chain",
            &nodes[0].source_key,
            "A",
            &nodes[1].source_key,
            "B",
        );
        let order = vec![
            nodes[1].source_key.clone(),
            chain_order_key(&chain.name),
            nodes[0].source_key.clone(),
        ];
        let items = node_items(&nodes, &[chain], &order);
        assert_eq!(
            items.iter().map(|item| &item.key).collect::<Vec<_>>(),
            order.iter().collect::<Vec<_>>()
        );
        assert!(matches!(items[0].kind, WorkspaceNodeKind::Node(1)));
        assert!(matches!(items[1].kind, WorkspaceNodeKind::Chain(0)));
        assert!(matches!(items[2].kind, WorkspaceNodeKind::Node(0)));
    }
}
