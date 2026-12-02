//! Pure Rust application engine for SwiftSub v2.0 (zero GPUI / `rfd` / `tray-icon` dependencies).
//!
//! Contains all domain logic, state machines, YAML AST visual editing, rule catalog,
//! QR SVG encoding, background subscription refresh & publication, encrypted backup/restore,
//! and Windows single-instance / Mihomo / Clash Verge helpers.

pub mod backup;
pub mod dns;
pub mod generation;
pub mod labels;
pub mod ordering;
pub mod platform;
pub mod publication;
pub mod qr;
pub mod refresh;
pub mod rule_catalog;
pub mod rules;
pub mod runtime;
pub mod saved_configs;
pub mod saved_document;
pub mod settings;
pub mod template;
pub mod template_editor;
pub mod upgrades;
pub mod workspace;

/// Returns the workspace / `swiftsub-core` crate version string.
pub fn core_version() -> &'static str {
    env!("CARGO_PKG_VERSION")
}

/// Basic runtime metadata proving `swiftsub-engine` links and executes `swiftsub-core`.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct EngineRuntimeInfo {
    pub core_version: String,
    pub supported_region_count: u32,
}

/// Collects static runtime metadata from `swiftsub-core`.
pub fn runtime_info() -> EngineRuntimeInfo {
    EngineRuntimeInfo {
        core_version: core_version().to_string(),
        supported_region_count: swiftsub_core::Region::ALL.len() as u32,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn runtime_info_exposes_core_version_and_regions() {
        let info = runtime_info();
        assert_eq!(info.core_version, env!("CARGO_PKG_VERSION"));
        assert!(!info.core_version.is_empty());
        assert_eq!(info.supported_region_count, 18);
    }
}
