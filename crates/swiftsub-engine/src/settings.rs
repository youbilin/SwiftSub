//! Application settings, theme mode, generation defaults, and validation helpers.
//!
//! Preserves 100% compatibility with v1.1.0 SQLite `settings` keys.

use std::path::PathBuf;
use std::sync::Mutex;

use serde::{Deserialize, Serialize};
use swiftsub_core::catalog::Preset;
use swiftsub_core::generator::DnsOptions;
use swiftsub_core::model::Proxy;
use swiftsub_core::normalize::build_nodes;
use swiftsub_core::{GenerateOptions, generate_profile};
use swiftsub_fetch::{FetchOptions, ProxyMode};
use swiftsub_store::{SavedConfig, Store};

use crate::platform;

pub(crate) fn default_test_tolerance() -> u32 {
    50
}

pub(crate) fn lock_store(store: &Mutex<Store>) -> std::sync::MutexGuard<'_, Store> {
    store.lock().unwrap_or_else(|poison| poison.into_inner())
}

/// Application theme preference persisted under `settings.theme`.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum AppThemeMode {
    System,
    Light,
    Dark,
}

impl AppThemeMode {
    pub fn as_str(self) -> &'static str {
        match self {
            Self::System => "system",
            Self::Light => "light",
            Self::Dark => "dark",
        }
    }

    pub fn from_setting(raw: Option<&str>) -> Self {
        match raw {
            Some("dark") => Self::Dark,
            Some("system") => Self::System,
            _ => Self::Light,
        }
    }

    pub fn resolve_light(self, system_is_light: bool) -> bool {
        match self {
            Self::System => system_is_light,
            Self::Light => true,
            Self::Dark => false,
        }
    }
}

/// Subscription & rule-set fetch proxy preference (`settings.fetch_proxy_mode`).
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum FetchProxyMode {
    System,
    Direct,
    Custom,
}

impl FetchProxyMode {
    pub fn as_str(self) -> &'static str {
        match self {
            Self::System => "system",
            Self::Direct => "direct",
            Self::Custom => "custom",
        }
    }

    pub fn from_setting(raw: Option<&str>) -> Self {
        match raw {
            Some("direct") => Self::Direct,
            Some("custom") => Self::Custom,
            _ => Self::System,
        }
    }
}

/// Global settings snapshot backed by SQLite `settings`.
#[derive(Clone, Debug)]
pub struct AppSettings {
    pub data_dir: PathBuf,
    pub theme_mode: AppThemeMode,
    pub close_to_tray: bool,
    pub auto_start: bool,
    pub fetch_proxy_mode: FetchProxyMode,
    pub fetch_proxy_url: String,
    pub server_fixed_port: Option<u16>,
    pub server_bind_lan: bool,
    pub server_lan_host: Option<String>,
    pub server_lan_private_only: bool,
    pub mihomo_binary_path: Option<PathBuf>,
    pub update_repo: String,
    pub update_mirror_url: String,
    pub backup_restore_pending: bool,
}

impl AppSettings {
    pub const DEFAULT_UPDATE_REPO: &'static str = "youbilin/SwiftSub";

    pub fn load(store: &Store, data_dir: PathBuf) -> Self {
        let theme_mode =
            AppThemeMode::from_setting(store.get_setting("theme").ok().flatten().as_deref());
        let close_to_tray =
            store.get_setting("close_to_tray").ok().flatten().as_deref() == Some("true");
        let server_fixed_port = store
            .get_setting("server_fixed_port")
            .ok()
            .flatten()
            .and_then(|v| v.trim().parse::<u16>().ok())
            .filter(|&p| p > 0);
        let server_bind_lan = store
            .get_setting("server_bind_lan")
            .ok()
            .flatten()
            .as_deref()
            == Some("true");
        let server_lan_host = store
            .get_setting("server_lan_host")
            .ok()
            .flatten()
            .map(|s| s.trim().to_string())
            .filter(|s| !s.is_empty());
        let server_lan_private_only = store
            .get_setting("server_lan_private_only")
            .ok()
            .flatten()
            .as_deref()
            != Some("false");
        let fetch_proxy_mode = FetchProxyMode::from_setting(
            store
                .get_setting("fetch_proxy_mode")
                .ok()
                .flatten()
                .as_deref(),
        );
        let fetch_proxy_url = store
            .get_setting("fetch_proxy_url")
            .ok()
            .flatten()
            .unwrap_or_default();
        let mihomo_binary_path = store
            .get_setting("mihomo_binary_path")
            .ok()
            .flatten()
            .map(|p| PathBuf::from(p.trim()))
            .filter(|p| p.is_file())
            .or_else(platform::detect_mihomo_binary);
        let update_repo = store
            .get_setting("update_repo")
            .ok()
            .flatten()
            .map(|s| s.trim().to_string())
            .filter(|s| !s.is_empty())
            .unwrap_or_else(|| Self::DEFAULT_UPDATE_REPO.to_string());
        let update_mirror_url = store
            .get_setting("update_mirror_url")
            .ok()
            .flatten()
            .map(|s| s.trim().to_string())
            .unwrap_or_default();
        let backup_restore_pending = data_dir.join("restore-pending.db").exists();

        Self {
            data_dir,
            theme_mode,
            close_to_tray,
            auto_start: platform::is_auto_start_enabled(),
            fetch_proxy_mode,
            fetch_proxy_url,
            server_fixed_port,
            server_bind_lan,
            server_lan_host,
            server_lan_private_only,
            mihomo_binary_path,
            update_repo,
            update_mirror_url,
            backup_restore_pending,
        }
    }

    /// Build `FetchOptions` honoring the user's configured proxy mode.
    pub fn fetch_options(&self) -> FetchOptions {
        let proxy = match self.fetch_proxy_mode {
            FetchProxyMode::Direct => ProxyMode::Direct,
            FetchProxyMode::Custom if !self.fetch_proxy_url.trim().is_empty() => {
                ProxyMode::Custom(self.fetch_proxy_url.trim().to_string())
            }
            _ => ProxyMode::System,
        };
        FetchOptions {
            proxy,
            ..FetchOptions::default()
        }
    }
}

/// Validates an optional GitHub update mirror prefix URL (empty means official GitHub).
pub fn validate_update_mirror_url(raw: &str) -> Result<String, String> {
    let trimmed = raw.trim();
    if trimmed.is_empty() {
        return Ok(String::new());
    }
    if trimmed.chars().any(char::is_whitespace) {
        return Err("更新镜像地址不能包含空格".into());
    }
    let probe = trimmed.replace("{url}", "https://github.com/example/repo");
    let parsed = url::Url::parse(&probe).map_err(|_| "更新镜像地址格式无效")?;
    if !matches!(parsed.scheme(), "http" | "https") || parsed.host_str().is_none() {
        return Err("更新镜像地址必须是有效的 http:// 或 https:// 地址".into());
    }
    Ok(trimmed.to_string())
}

/// Global generation defaults persisted under `settings.generation_defaults`.
#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct GenerationDefaults {
    pub dns: DnsOptions,
    pub test_url: String,
    pub test_interval: u32,
    #[serde(default = "default_test_tolerance")]
    pub test_tolerance: u32,
    pub mixed_port: u16,
    pub allow_lan: bool,
}

impl GenerationDefaults {
    pub fn from_options(options: &GenerateOptions) -> Self {
        Self {
            dns: options.dns.clone(),
            test_url: options.test_url.clone(),
            test_interval: options.test_interval,
            test_tolerance: options.test_tolerance,
            mixed_port: options.mixed_port,
            allow_lan: options.allow_lan,
        }
    }

    pub fn from_store(store: &Mutex<Store>) -> Option<Self> {
        store
            .lock()
            .ok()?
            .get_setting("generation_defaults")
            .ok()
            .flatten()
            .and_then(|s| serde_json::from_str(&s).ok())
    }

    pub fn apply(&self, options: &mut GenerateOptions) {
        if options.dns_override {
            options.dns = self.dns.clone();
        }
        options.test_url = self.test_url.clone();
        options.test_interval = self.test_interval;
        options.test_tolerance = self.test_tolerance;
        options.mixed_port = self.mixed_port;
        options.allow_lan = self.allow_lan;
    }

    pub fn validate(&self) -> Result<(), String> {
        let mut options = GenerateOptions {
            preset: Preset::Minimal,
            dns_override: true,
            ..Default::default()
        };
        self.apply(&mut options);
        let nodes = build_nodes(
            vec![Proxy::new("direct", "设置校验节点", "127.0.0.1", 1)],
            "validation",
            "validation",
        );
        generate_profile(&nodes, &options)
            .map(|_| ())
            .map_err(|error| error.to_string())
    }
}

/// Summary counts for a saved Clash/Mihomo YAML config card.
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct ConfigSummary {
    pub proxies: usize,
    pub groups: usize,
    pub rules: usize,
    pub generated: bool,
    pub invalid: bool,
}

impl ConfigSummary {
    pub fn from_config(config: &SavedConfig) -> Self {
        let generated = config
            .source_json
            .as_deref()
            .and_then(|source| serde_json::from_str::<serde_json::Value>(source).ok())
            .is_some_and(|source| source.get("routing").is_some());
        let Ok(root) = serde_yaml_ng::from_str::<serde_yaml_ng::Mapping>(&config.yaml) else {
            return Self {
                generated,
                invalid: true,
                ..Default::default()
            };
        };
        let count = |key: &str| {
            root.get(serde_yaml_ng::Value::String(key.into()))
                .and_then(serde_yaml_ng::Value::as_sequence)
                .map_or(0, Vec::len)
        };
        Self {
            proxies: count("proxies"),
            groups: count("proxy-groups"),
            rules: count("rules"),
            generated,
            invalid: false,
        }
    }

    pub fn text(&self) -> String {
        if self.invalid {
            "配置内容需要检查".into()
        } else {
            format!(
                "{} 个节点 · {} 个策略组 · {} 条规则",
                self.proxies, self.groups, self.rules
            )
        }
    }
}

pub fn summarize_yaml_counts(yaml: &str) -> (usize, usize, usize) {
    let Ok(root) = serde_yaml_ng::from_str::<serde_yaml_ng::Mapping>(yaml) else {
        return (0, 0, 0);
    };
    let count = |key: &str| {
        root.get(serde_yaml_ng::Value::String(key.into()))
            .and_then(serde_yaml_ng::Value::as_sequence)
            .map_or(0, Vec::len)
    };
    (count("proxies"), count("proxy-groups"), count("rules"))
}

pub fn format_bytes_human(bytes: u64) -> String {
    const KB: f64 = 1024.0;
    const MB: f64 = KB * 1024.0;
    const GB: f64 = MB * 1024.0;
    const TB: f64 = GB * 1024.0;
    let b = bytes as f64;
    if b >= TB {
        format!("{:.2} TB", b / TB)
    } else if b >= GB {
        format!("{:.2} GB", b / GB)
    } else if b >= MB {
        format!("{:.1} MB", b / MB)
    } else if b >= KB {
        format!("{:.0} KB", b / KB)
    } else {
        format!("{bytes} B")
    }
}

pub fn validate_proxy_url(raw: &str) -> Result<String, String> {
    let trimmed = raw.trim();
    if trimmed.is_empty() {
        return Err("请输入自定义代理地址".into());
    }
    let parsed = url::Url::parse(trimmed).map_err(|_| {
        "代理地址格式无效，示例：http://127.0.0.1:7897 或 socks5://127.0.0.1:7897".to_string()
    })?;
    if !matches!(
        parsed.scheme(),
        "http" | "https" | "socks5" | "socks5h" | "socks4"
    ) || parsed.host_str().is_none()
    {
        return Err("仅支持 http / https / socks5 / socks5h 代理地址".into());
    }
    Ok(trimmed.to_string())
}

#[cfg(test)]
mod tests {
    use super::*;
    use swiftsub_core::model::{PolicyGroupSpec, Rule};

    #[test]
    fn resolves_theme_modes_consistently() {
        assert_eq!(AppThemeMode::from_setting(Some("dark")), AppThemeMode::Dark);
        assert_eq!(
            AppThemeMode::from_setting(Some("system")),
            AppThemeMode::System
        );
        assert_eq!(
            AppThemeMode::from_setting(Some("light")),
            AppThemeMode::Light
        );
        assert_eq!(AppThemeMode::from_setting(None), AppThemeMode::Light);
        assert!(AppThemeMode::System.resolve_light(true));
        assert!(!AppThemeMode::System.resolve_light(false));
        assert!(AppThemeMode::Light.resolve_light(false));
        assert!(!AppThemeMode::Dark.resolve_light(true));
    }

    #[test]
    fn validates_fetch_proxy_urls() {
        assert!(validate_proxy_url("http://127.0.0.1:7897").is_ok());
        assert!(validate_proxy_url("socks5://127.0.0.1:7897").is_ok());
        assert!(validate_proxy_url("socks5h://127.0.0.1:1080").is_ok());
        assert!(validate_proxy_url("").is_err());
        assert!(validate_proxy_url("ftp://example.com:21").is_err());
        assert!(validate_proxy_url("not-a-url").is_err());
    }

    #[test]
    fn formats_traffic_bytes_readably() {
        assert_eq!(format_bytes_human(512), "512 B");
        assert_eq!(format_bytes_human(2048), "2 KB");
        assert_eq!(format_bytes_human(5 * 1024 * 1024), "5.0 MB");
        assert_eq!(format_bytes_human(10 * 1024 * 1024 * 1024), "10.00 GB");
    }

    #[test]
    fn global_defaults_validate_independently_of_unfinished_routing() {
        let mut options = GenerateOptions::default();
        options
            .custom_rules
            .push(Rule::new("aaa", "example.org", "missing"));
        let mut defaults = GenerationDefaults::from_options(&options);
        defaults.validate().unwrap();
        defaults.test_interval = 0;
        assert!(defaults.validate().is_err());
        defaults.test_interval = 300;
        defaults.dns.fake_ip_range = "198.18.0.1/99".into();
        assert!(defaults.validate().is_err());
    }

    #[test]
    fn global_defaults_only_override_dns_when_enabled_and_preserve_group_overrides() {
        let mut options = GenerateOptions::default();
        let original_dns = options.dns.clone();
        let mut defaults = GenerationDefaults::from_options(&options);
        defaults.dns.domestic = vec!["https://example.org/dns-query".into()];
        defaults.test_url = "https://example.org/204".into();
        defaults.test_interval = 600;
        options.policy_groups.push(PolicyGroupSpec {
            name: "Custom".into(),
            test_interval: Some(123),
            ..Default::default()
        });
        defaults.apply(&mut options);
        assert_eq!(options.dns, original_dns);
        assert_eq!(options.test_interval, 600);
        assert_eq!(options.policy_groups[0].test_interval, Some(123));
        options.dns_override = true;
        let roundtrip: GenerationDefaults =
            serde_json::from_str(&serde_json::to_string(&defaults).unwrap()).unwrap();
        roundtrip.apply(&mut options);
        assert_eq!(options.dns, defaults.dns);
    }
}
