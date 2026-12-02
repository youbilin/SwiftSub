//! Pure Rust DNS form <-> `DnsOptions` <-> YAML lossless converter.
//!
//! Preserves all unknown extension fields inside `baseline` across form edits,
//! mirroring v1.1.0 `app/workspace/dns.rs` without any GPUI state entities.

use std::collections::HashMap;

use serde::{Deserialize, Serialize};
use serde_yaml_ng::{Mapping, Value};
use swiftsub_core::generator::DnsOptions;

pub const DNS_FLAGS: [(&str, &str); 8] = [
    ("enable", "启用 DNS"),
    ("ipv6", "IPv6"),
    ("prefer-h3", "优先 HTTP/3"),
    ("respect-rules", "DNS 连接遵循分流规则"),
    ("use-hosts", "使用 Hosts"),
    ("use-system-hosts", "使用系统 Hosts"),
    ("direct-nameserver-follow-policy", "直连 DNS 遵循解析策略"),
    ("fallback-lazy-query", "延迟查询备用 DNS"),
];

pub const DNS_FIELDS: [(&str, &str); 3] = [
    ("listen", "监听地址"),
    ("fake-ip-range", "Fake IP · IPv4"),
    ("fake-ip-range6", "Fake IP · IPv6"),
];

pub const DNS_LISTS: [(&str, &str); 6] = [
    ("nameserver", "解析 DNS"),
    ("default-nameserver", "默认 DNS"),
    ("proxy-server-nameserver", "节点域名 DNS"),
    ("direct-nameserver", "直连 DNS"),
    ("fallback", "备用 DNS"),
    ("fake-ip-filter", "Fake IP 过滤"),
];

pub const DNS_MAPS: [(&str, &str); 4] = [
    ("nameserver-policy", "域名解析策略"),
    ("proxy-server-nameserver-policy", "节点域名解析策略"),
    ("fallback-filter", "备用 DNS 筛选"),
    ("hosts", "Hosts"),
];

/// Pure data representation of the DNS editor form (zero UI dependencies).
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct DnsFormState {
    pub flags: HashMap<String, bool>,
    pub fields: HashMap<String, String>,
    pub lists: HashMap<String, String>,
    pub maps: HashMap<String, String>,
    pub enhanced_mode: String,
    pub fake_ip_filter_mode: String,
    /// Serialized YAML baseline carrying unknown extension keys so form roundtrips are lossless.
    #[serde(default)]
    pub baseline_yaml: String,
}

impl Default for DnsFormState {
    fn default() -> Self {
        Self::from_options(&DnsOptions::default())
    }
}

impl DnsFormState {
    pub fn from_options(options: &DnsOptions) -> Self {
        let baseline = options.to_value();
        let dns = &baseline["dns"];

        let flags = DNS_FLAGS
            .into_iter()
            .map(|(key, _)| {
                (
                    key.to_string(),
                    dns.get(key).and_then(Value::as_bool).unwrap_or(false),
                )
            })
            .collect();

        let enhanced_mode = dns
            .get("enhanced-mode")
            .and_then(Value::as_str)
            .unwrap_or("redir-host")
            .to_string();

        let fake_ip_filter_mode = dns
            .get("fake-ip-filter-mode")
            .and_then(Value::as_str)
            .unwrap_or("blacklist")
            .to_string();

        let fields = DNS_FIELDS
            .into_iter()
            .map(|(key, _)| {
                let value = dns
                    .get(key)
                    .and_then(Value::as_str)
                    .unwrap_or("")
                    .to_string();
                (key.to_string(), value)
            })
            .collect();

        let lists = DNS_LISTS
            .into_iter()
            .map(|(key, _)| {
                let text = dns
                    .get(key)
                    .and_then(Value::as_sequence)
                    .map(|entries| {
                        entries
                            .iter()
                            .filter_map(Value::as_str)
                            .collect::<Vec<_>>()
                            .join("\n")
                    })
                    .unwrap_or_default();
                (key.to_string(), text)
            })
            .collect();

        let maps = DNS_MAPS
            .into_iter()
            .map(|(key, _)| {
                let value = if key == "hosts" {
                    baseline.get(key)
                } else {
                    dns.get(key)
                };
                let text = value
                    .map(serde_yaml_ng::to_string)
                    .transpose()
                    .ok()
                    .flatten()
                    .unwrap_or_else(|| "{}\n".into());
                (key.to_string(), text)
            })
            .collect();

        let baseline_yaml = options.to_yaml().unwrap_or_default();

        Self {
            flags,
            fields,
            lists,
            maps,
            enhanced_mode,
            fake_ip_filter_mode,
            baseline_yaml,
        }
    }

    pub fn from_yaml(yaml: &str) -> Result<Self, String> {
        let options = DnsOptions::from_yaml(yaml).map_err(|error| error.to_string())?;
        Ok(Self::from_options(&options))
    }

    pub fn to_value(&self) -> Result<Value, String> {
        let mut value = if self.baseline_yaml.trim().is_empty() {
            DnsOptions::default().to_value()
        } else {
            serde_yaml_ng::from_str(&self.baseline_yaml)
                .unwrap_or_else(|_| DnsOptions::default().to_value())
        };
        let dns = value
            .get_mut("dns")
            .and_then(Value::as_mapping_mut)
            .ok_or("DNS 必须是对象")?;

        for (key, _) in DNS_FLAGS {
            let flag = self.flags.get(key).copied().unwrap_or(false);
            if dns.contains_key(key) || flag || key != "fallback-lazy-query" {
                dns.insert(key.into(), Value::Bool(flag));
            }
        }
        for (key, _) in DNS_FIELDS {
            let text = self.fields.get(key).map(|s| s.trim()).unwrap_or("");
            if text.is_empty() {
                dns.remove(key);
            } else {
                dns.insert(key.into(), text.into());
            }
        }
        dns.insert("enhanced-mode".into(), self.enhanced_mode.clone().into());
        dns.insert(
            "fake-ip-filter-mode".into(),
            self.fake_ip_filter_mode.clone().into(),
        );
        for (key, _) in DNS_LISTS {
            let raw = self.lists.get(key).map(String::as_str).unwrap_or("");
            let entries = raw
                .lines()
                .map(str::trim)
                .filter(|line| !line.is_empty())
                .map(|line| Value::String(line.into()))
                .collect();
            dns.insert(key.into(), Value::Sequence(entries));
        }
        let mut hosts = Mapping::new();
        for (key, _) in DNS_MAPS {
            let text = self.maps.get(key).map(String::as_str).unwrap_or("");
            let parsed: Value = if text.trim().is_empty() {
                Value::Mapping(Mapping::new())
            } else {
                serde_yaml_ng::from_str(text)
                    .map_err(|error| format!("{key} YAML 格式错误：{error}"))?
            };
            let map = parsed
                .as_mapping()
                .ok_or_else(|| format!("{key} 必须是 YAML 对象"))?;
            if key == "hosts" {
                hosts = map.clone();
            } else if dns.contains_key(key) || !map.is_empty() {
                dns.insert(key.into(), parsed);
            }
        }
        if let Some(map) = value.as_mapping_mut() {
            map.insert("hosts".into(), Value::Mapping(hosts));
        }
        Ok(value)
    }

    pub fn to_options(&self) -> Result<DnsOptions, String> {
        let yaml =
            serde_yaml_ng::to_string(&self.to_value()?).map_err(|error| error.to_string())?;
        DnsOptions::from_yaml(&yaml).map_err(|error| error.to_string())
    }

    pub fn to_yaml(&self) -> Result<String, String> {
        let options = self.to_options()?;
        options.to_yaml().map_err(|error| error.to_string())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn dns_form_and_yaml_roundtrip_preserves_unknown_fields() {
        let mut options = DnsOptions::default();
        let yaml = options.to_yaml().unwrap();
        let mut form = DnsFormState::from_yaml(&yaml).unwrap();
        form.flags.insert("ipv6".into(), true);
        form.lists
            .insert("nameserver".into(), "https://1.1.1.1/dns-query".into());
        let converted_yaml = form.to_yaml().unwrap();
        options = DnsOptions::from_yaml(&converted_yaml).unwrap();
        assert!(options.to_yaml().unwrap().contains("1.1.1.1/dns-query"));
        let reparsed = DnsFormState::from_yaml(&converted_yaml).unwrap();
        assert_eq!(reparsed.flags.get("ipv6"), Some(&true));
    }
}
