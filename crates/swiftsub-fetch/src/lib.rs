use std::io::{Read, Write};
use std::path::Path;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Mutex, OnceLock};
use std::time::Duration;

use reqwest::blocking::Client;
use reqwest::header::{ACCEPT, ETAG, IF_MODIFIED_SINCE, IF_NONE_MATCH, LAST_MODIFIED};
use reqwest::{Proxy, StatusCode, redirect::Policy};

const MAX_CONTENT_BYTES: usize = 10 * 1024 * 1024;
const DEFAULT_USER_AGENT: &str = "clash.meta/1.19.0";

#[derive(Clone, Debug, PartialEq, Eq)]
pub enum ProxyMode {
    Direct,
    System,
    Custom(String),
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct FetchOptions {
    pub user_agent: String,
    pub timeout: Duration,
    pub proxy: ProxyMode,
}

impl Default for FetchOptions {
    fn default() -> Self {
        Self {
            user_agent: DEFAULT_USER_AGENT.to_string(),
            timeout: Duration::from_secs(20),
            proxy: ProxyMode::System,
        }
    }
}

#[derive(Clone, Debug, Default)]
pub struct CacheValidators {
    pub etag: Option<String>,
    pub last_modified: Option<String>,
}

#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct SubscriptionInfo {
    pub upload: u64,
    pub download: u64,
    pub total: u64,
    pub expire: Option<i64>,
}

impl SubscriptionInfo {
    pub fn used(&self) -> u64 {
        self.upload.saturating_add(self.download)
    }

    pub fn remaining(&self) -> u64 {
        self.total.saturating_sub(self.used())
    }

    pub fn to_header_value(&self) -> String {
        let mut value = format!(
            "upload={}; download={}; total={}",
            self.upload, self.download, self.total
        );
        if let Some(expire) = self.expire {
            value.push_str(&format!("; expire={expire}"));
        }
        value
    }
}

#[derive(Clone, Debug)]
pub struct FetchResult {
    pub content: String,
    pub final_url: String,
    pub etag: Option<String>,
    pub last_modified: Option<String>,
    pub info: Option<SubscriptionInfo>,
    pub update_interval_hours: Option<u32>,
}

#[derive(Clone, Debug)]
pub enum FetchOutcome {
    Fetched(FetchResult),
    NotModified {
        info: Option<SubscriptionInfo>,
        etag: Option<String>,
        last_modified: Option<String>,
        update_interval_hours: Option<u32>,
    },
}

#[derive(Debug, thiserror::Error)]
pub enum FetchError {
    #[error("response read error: {0}")]
    Read(#[from] std::io::Error),
    #[error("HTTP {0}: {1}")]
    HttpStatus(u16, String),
    #[error("network error: {0}")]
    Network(#[from] reqwest::Error),
    #[error("subscription response is too large (limit {} MB)", MAX_CONTENT_BYTES / 1024 / 1024)]
    TooLarge,
    #[error("subscription response is empty")]
    Empty,
}

pub fn fetch_subscription(
    url: &str,
    options: &FetchOptions,
    cache: &CacheValidators,
) -> Result<FetchOutcome, FetchError> {
    let client = build_client(options)?;

    let mut request = client.get(url).header(ACCEPT, "*/*");
    if let Some(etag) = &cache.etag
        && !etag.is_empty()
    {
        request = request.header(IF_NONE_MATCH, etag);
    }
    if let Some(last_modified) = &cache.last_modified
        && !last_modified.is_empty()
    {
        request = request.header(IF_MODIFIED_SINCE, last_modified);
    }

    let response = request.send()?;
    let status = response.status();
    let headers = response.headers().clone();
    let final_url = response.url().to_string();

    let info = headers
        .get("subscription-userinfo")
        .and_then(|value| value.to_str().ok())
        .and_then(parse_subscription_info);
    let etag = headers
        .get(ETAG)
        .and_then(|value| value.to_str().ok())
        .map(str::to_string);
    let last_modified = headers
        .get(LAST_MODIFIED)
        .and_then(|value| value.to_str().ok())
        .map(str::to_string);
    let update_interval_hours = headers
        .get("profile-update-interval")
        .and_then(|value| value.to_str().ok())
        .and_then(|value| value.trim().parse::<u32>().ok())
        .filter(|hours| *hours > 0);

    if status == StatusCode::NOT_MODIFIED {
        return Ok(FetchOutcome::NotModified {
            info,
            etag,
            last_modified,
            update_interval_hours,
        });
    }

    if !status.is_success() {
        let mut bytes = Vec::new();
        let _ = response.take(1024).read_to_end(&mut bytes);
        let message = String::from_utf8_lossy(&bytes);
        return Err(FetchError::HttpStatus(
            status.as_u16(),
            message.chars().take(200).collect(),
        ));
    }

    if let Some(length) = headers
        .get(reqwest::header::CONTENT_LENGTH)
        .and_then(|value| value.to_str().ok())
        .and_then(|value| value.parse::<usize>().ok())
        && length > MAX_CONTENT_BYTES
    {
        return Err(FetchError::TooLarge);
    }

    let charset = headers
        .get(reqwest::header::CONTENT_TYPE)
        .and_then(|value| value.to_str().ok())
        .and_then(|value| {
            value.split(';').find_map(|part| {
                let (key, value) = part.trim().split_once('=')?;
                key.eq_ignore_ascii_case("charset")
                    .then(|| value.trim().trim_matches('"'))
            })
        });
    let bytes = read_bounded(response, MAX_CONTENT_BYTES)?;
    let encoding = charset
        .and_then(|value| encoding_rs::Encoding::for_label(value.as_bytes()))
        .unwrap_or(encoding_rs::UTF_8);
    let (content, _, _) = encoding.decode(&bytes);
    let content = content.into_owned();
    if content.trim().is_empty() {
        return Err(FetchError::Empty);
    }
    if content.len() > MAX_CONTENT_BYTES {
        return Err(FetchError::TooLarge);
    }

    Ok(FetchOutcome::Fetched(FetchResult {
        content,
        final_url,
        etag,
        last_modified,
        info,
        update_interval_hours,
    }))
}

fn build_client(options: &FetchOptions) -> Result<Client, FetchError> {
    static CLIENTS: OnceLock<Mutex<Vec<(FetchOptions, Client)>>> = OnceLock::new();
    let cacheable = !matches!(options.proxy, ProxyMode::System);
    let clients = CLIENTS.get_or_init(|| Mutex::new(Vec::new()));
    if cacheable
        && let Ok(cache) = clients.lock()
        && let Some((_, client)) = cache.iter().find(|(key, _)| key == options)
    {
        return Ok(client.clone());
    }
    let timeout = options.timeout.max(Duration::from_secs(3));
    let mut builder = Client::builder()
        .user_agent(options.user_agent.clone())
        .timeout(timeout)
        .connect_timeout(Duration::from_secs(10))
        .redirect(Policy::limited(10));

    builder = match &options.proxy {
        ProxyMode::Direct => builder.no_proxy(),
        ProxyMode::System => builder,
        ProxyMode::Custom(url) => {
            let proxy = Proxy::all(url).map_err(|error| {
                FetchError::HttpStatus(0, format!("invalid proxy '{url}': {error}"))
            })?;
            builder.proxy(proxy)
        }
    };

    let client = builder.build().map_err(FetchError::Network)?;
    if cacheable && let Ok(mut cache) = clients.lock() {
        if let Some((_, existing)) = cache.iter().find(|(key, _)| key == options) {
            return Ok(existing.clone());
        }
        if cache.len() >= 8 {
            cache.remove(0);
        }
        cache.push((options.clone(), client.clone()));
    }
    Ok(client)
}

/// Fetch binary rule sets without passing their bytes through charset decoding.
pub fn fetch_rule_bytes(url: &str, options: &FetchOptions) -> Result<Vec<u8>, FetchError> {
    let response = build_client(options)?.get(url).send()?;
    if !response.status().is_success() {
        return Err(FetchError::HttpStatus(
            response.status().as_u16(),
            "规则集读取失败".into(),
        ));
    }
    if let Some(length) = response
        .headers()
        .get(reqwest::header::CONTENT_LENGTH)
        .and_then(|value| value.to_str().ok())
        .and_then(|value| value.parse::<usize>().ok())
        && length > MAX_CONTENT_BYTES
    {
        return Err(FetchError::TooLarge);
    }
    let bytes = read_bounded(response, MAX_CONTENT_BYTES)?;
    if bytes.is_empty() {
        return Err(FetchError::Empty);
    }
    Ok(bytes)
}

fn read_bounded(reader: impl Read, limit: usize) -> Result<Vec<u8>, FetchError> {
    let mut bytes = Vec::new();
    reader.take(limit as u64 + 1).read_to_end(&mut bytes)?;
    if bytes.len() > limit {
        return Err(FetchError::TooLarge);
    }
    Ok(bytes)
}

pub fn parse_subscription_info(raw: &str) -> Option<SubscriptionInfo> {
    let mut info = SubscriptionInfo::default();
    let mut found = false;

    for part in raw.split(';') {
        let Some((key, value)) = part.trim().split_once('=') else {
            continue;
        };
        let key = key.trim().to_lowercase();
        let value = value.trim();
        match key.as_str() {
            "upload" => {
                if let Ok(value) = value.parse() {
                    info.upload = value;
                    found = true;
                }
            }
            "download" => {
                if let Ok(value) = value.parse() {
                    info.download = value;
                    found = true;
                }
            }
            "total" => {
                if let Ok(value) = value.parse() {
                    info.total = value;
                    found = true;
                }
            }
            "expire" => {
                if let Ok(value) = value.parse::<i64>() {
                    info.expire = (value > 0).then_some(value);
                    found = true;
                }
            }
            _ => {}
        }
    }

    found.then_some(info)
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct ReleaseInfo {
    pub version: String,
    pub title: String,
    pub notes: String,
    pub html_url: String,
    pub download_url: Option<String>,
    pub asset_name: Option<String>,
    pub asset_size: Option<u64>,
    pub sha256_url: Option<String>,
    pub published_at: Option<String>,
    pub has_update: bool,
}

#[derive(serde::Deserialize)]
struct GithubReleaseResponse {
    tag_name: String,
    #[serde(default)]
    name: Option<String>,
    #[serde(default)]
    body: Option<String>,
    html_url: String,
    #[serde(default)]
    published_at: Option<String>,
    #[serde(default)]
    assets: Vec<GithubReleaseAsset>,
}

#[derive(serde::Deserialize)]
struct GithubReleaseAsset {
    name: String,
    browser_download_url: String,
    #[serde(default)]
    size: Option<u64>,
}

fn current_windows_arch() -> &'static str {
    if cfg!(target_arch = "aarch64") {
        "arm64"
    } else {
        "x64"
    }
}

fn asset_priority_score(name: &str, preferred_arch: &str) -> Option<u8> {
    let lower = name.to_ascii_lowercase();
    let other_arch = if preferred_arch == "arm64" {
        "x64"
    } else {
        "arm64"
    };
    let matches_preferred = lower.contains(preferred_arch)
        || (preferred_arch == "x64" && (lower.contains("amd64") || lower.contains("x86_64")));
    let matches_other = lower.contains(other_arch)
        || (other_arch == "x64" && (lower.contains("amd64") || lower.contains("x86_64")));
    if matches_other && !matches_preferred {
        return None;
    }

    let is_setup = lower.contains("setup") || lower.contains("installer");
    if lower.ends_with(".exe") {
        return Some(match (is_setup, matches_preferred) {
            (true, true) => 100,
            (true, false) => 90,
            (false, true) => 80,
            (false, false) => 70,
        });
    }
    if lower.ends_with(".msi") {
        return Some(if matches_preferred { 65 } else { 60 });
    }
    if lower.ends_with(".zip") {
        return Some(if matches_preferred { 45 } else { 40 });
    }
    None
}

fn select_best_asset<'a>(
    assets: &'a [GithubReleaseAsset],
    preferred_arch: &str,
) -> Option<&'a GithubReleaseAsset> {
    assets
        .iter()
        .filter_map(|asset| asset_priority_score(&asset.name, preferred_arch).map(|s| (s, asset)))
        .max_by_key(|(score, _)| *score)
        .map(|(_, asset)| asset)
}

/// Applies an optional GitHub download mirror prefix (e.g. `https://ghfast.top/` or `https://mirror/{url}`).
pub fn apply_github_mirror(url: &str, mirror_prefix: Option<&str>) -> String {
    let Some(raw) = mirror_prefix.map(str::trim).filter(|m| !m.is_empty()) else {
        return url.to_string();
    };
    if raw.contains("{url}") {
        return raw.replace("{url}", url);
    }
    format!("{}/{}", raw.trim_end_matches('/'), url)
}

/// Parses standard `SHA256SUMS.txt` lines (`<64-hex>  <filename>` or `<64-hex> *<filename>`).
pub fn parse_sha256sums(text: &str) -> Vec<(String, String)> {
    let mut entries = Vec::new();
    for raw_line in text.trim_start_matches('\u{feff}').lines() {
        let line = raw_line.trim();
        if line.is_empty() || line.starts_with('#') {
            continue;
        }
        let mut parts = line.splitn(2, char::is_whitespace);
        let Some(hash) = parts.next() else {
            continue;
        };
        let Some(rest) = parts.next() else {
            continue;
        };
        let hash = hash.trim().to_ascii_lowercase();
        let name = rest.trim().trim_start_matches('*').trim();
        if hash.len() == 64 && hash.bytes().all(|b| b.is_ascii_hexdigit()) && !name.is_empty() {
            entries.push((hash, name.to_string()));
        }
    }
    entries
}

fn parse_semver(raw: &str) -> Option<(u64, u64, u64, bool)> {
    let trimmed = raw.trim().trim_start_matches(['v', 'V']);
    let without_build = trimmed.split('+').next().unwrap_or_default();
    let (core, is_stable) = match without_build.split_once('-') {
        Some((core, _)) => (core, false),
        None => (without_build, true),
    };
    let mut parts = core.split('.');
    let major = parts.next()?.parse::<u64>().ok()?;
    let minor = parts.next().unwrap_or("0").parse::<u64>().ok()?;
    let patch = parts.next().unwrap_or("0").parse::<u64>().ok()?;
    Some((major, minor, patch, is_stable))
}

pub fn is_newer_version(latest: &str, current: &str) -> bool {
    match (parse_semver(latest), parse_semver(current)) {
        (Some(l), Some(c)) => l > c,
        _ => {
            let l = latest.trim().trim_start_matches(['v', 'V']);
            let c = current.trim().trim_start_matches(['v', 'V']);
            !l.is_empty() && l != c
        }
    }
}

fn parse_github_release_json(body: &str, current_version: &str) -> Result<ReleaseInfo, String> {
    parse_github_release_json_for_arch(body, current_version, current_windows_arch())
}

fn parse_github_release_json_for_arch(
    body: &str,
    current_version: &str,
    preferred_arch: &str,
) -> Result<ReleaseInfo, String> {
    let parsed: GithubReleaseResponse =
        serde_json::from_str(body).map_err(|error| format!("更新接口返回格式无效：{error}"))?;
    let version = parsed
        .tag_name
        .trim()
        .trim_start_matches(['v', 'V'])
        .to_string();
    let title = parsed
        .name
        .filter(|name| !name.trim().is_empty())
        .unwrap_or_else(|| parsed.tag_name.clone());
    let selected = select_best_asset(&parsed.assets, preferred_arch);
    let download_url = selected.map(|a| a.browser_download_url.clone());
    let asset_name = selected.map(|a| a.name.clone());
    let asset_size = selected.and_then(|a| a.size);
    let sha256_url = parsed
        .assets
        .iter()
        .find(|asset| {
            let lower = asset.name.to_ascii_lowercase();
            lower == "sha256sums.txt" || lower == "sha256sums"
        })
        .map(|asset| asset.browser_download_url.clone());
    let has_update = is_newer_version(&version, current_version);
    Ok(ReleaseInfo {
        version,
        title,
        notes: parsed.body.unwrap_or_default().trim().to_string(),
        html_url: parsed.html_url,
        download_url,
        asset_name,
        asset_size,
        sha256_url,
        published_at: parsed.published_at,
        has_update,
    })
}

fn extract_tag_from_release_url(url: &str) -> Option<String> {
    let (_, after) = url.split_once("/releases/tag/")?;
    let tag = after
        .split(['?', '#', '/', '"', '\'', '<', '>', ' ', '\r', '\n'])
        .next()?
        .trim();
    if tag.is_empty() {
        None
    } else {
        Some(tag.to_string())
    }
}

fn extract_asset_names_from_html(html: &str, tag: &str) -> Vec<String> {
    let needle = format!("/releases/download/{tag}/");
    let mut names = Vec::new();
    let mut cursor = html;
    while let Some((_, rest)) = cursor.split_once(&needle) {
        if let Some(raw_name) = rest
            .split(['"', '\'', '?', '#', '<', '>', ' ', '\r', '\n'])
            .next()
        {
            let name = raw_name.trim();
            if !name.is_empty() && !name.contains('/') && !names.iter().any(|n| n == name) {
                names.push(name.to_string());
            }
        }
        cursor = rest;
    }
    names
}

/// Fetches a small UTF-8 text payload (such as `SHA256SUMS.txt`) honoring `FetchOptions`.
pub fn fetch_text_bounded(
    url: &str,
    max_bytes: usize,
    options: &FetchOptions,
) -> Result<String, String> {
    let client = build_client(options).map_err(|error| format!("创建网络客户端失败：{error}"))?;
    let response = client
        .get(url)
        .send()
        .map_err(|error| format!("请求失败：{error}"))?;
    let status = response.status();
    if !status.is_success() {
        return Err(format!(
            "HTTP {} {}",
            status.as_u16(),
            status.canonical_reason().unwrap_or("")
        ));
    }
    let bytes = read_bounded(response, max_bytes).map_err(|error| format!("读取失败：{error}"))?;
    String::from_utf8(bytes).map_err(|_| "返回内容不是有效 UTF-8 文本".to_string())
}

/// Streams a binary update package to `dest_path` with real-time progress reporting and cancellation.
pub fn download_file_streaming<F>(
    url: &str,
    dest_path: &Path,
    options: &FetchOptions,
    max_bytes: u64,
    cancel: &AtomicBool,
    mut on_progress: F,
) -> Result<u64, String>
where
    F: FnMut(u64, Option<u64>),
{
    if cancel.load(Ordering::Relaxed) {
        return Err("已取消下载".into());
    }
    let mut builder = Client::builder()
        .user_agent(options.user_agent.clone())
        .connect_timeout(Duration::from_secs(15))
        .timeout(Duration::from_secs(600))
        .redirect(Policy::limited(10));
    builder = match &options.proxy {
        ProxyMode::Direct => builder.no_proxy(),
        ProxyMode::System => builder,
        ProxyMode::Custom(proxy_url) => {
            let proxy = Proxy::all(proxy_url).map_err(|e| format!("代理配置无效：{e}"))?;
            builder.proxy(proxy)
        }
    };
    let client = builder
        .build()
        .map_err(|error| format!("创建下载客户端失败：{error}"))?;
    let mut response = client
        .get(url)
        .send()
        .map_err(|error| format!("连接下载服务器失败：{error}"))?;
    let status = response.status();
    if !status.is_success() {
        return Err(format!(
            "下载服务器返回 HTTP {} {}",
            status.as_u16(),
            status.canonical_reason().unwrap_or("")
        ));
    }
    let total_bytes = response.content_length();
    if let Some(total) = total_bytes
        && total > max_bytes
    {
        return Err(format!(
            "安装包体积 ({total} 字节) 超过安全上限 ({max_bytes} 字节)"
        ));
    }
    let mut file = std::fs::File::create(dest_path)
        .map_err(|error| format!("创建临时安装包文件失败：{error}"))?;
    let mut downloaded: u64 = 0;
    let mut buffer = [0u8; 64 * 1024];
    on_progress(0, total_bytes);
    loop {
        if cancel.load(Ordering::Relaxed) {
            return Err("已取消下载".into());
        }
        let n = response
            .read(&mut buffer)
            .map_err(|error| format!("下载中断：{error}"))?;
        if n == 0 {
            break;
        }
        downloaded = downloaded.saturating_add(n as u64);
        if downloaded > max_bytes {
            return Err("安装包大小超过安全上限".into());
        }
        file.write_all(&buffer[..n])
            .map_err(|error| format!("写入安装包失败：{error}"))?;
        on_progress(downloaded, total_bytes);
    }
    file.flush()
        .map_err(|error| format!("刷新安装包磁盘缓存失败：{error}"))?;
    if downloaded == 0 {
        return Err("下载的安装包内容为空".into());
    }
    if let Some(expected) = total_bytes
        && downloaded != expected
    {
        return Err(format!(
            "安装包下载不完整（已接收 {downloaded} / {expected} 字节）"
        ));
    }
    Ok(downloaded)
}

fn check_github_release_fallback(
    repo: &str,
    current_version: &str,
    mirror_url: Option<&str>,
    opts: &FetchOptions,
) -> Result<ReleaseInfo, String> {
    let client = build_client(opts).map_err(|error| format!("创建网络客户端失败：{error}"))?;
    let canonical_latest = format!("https://github.com/{repo}/releases/latest");
    let mut candidates = Vec::new();
    if let Some(mirror) = mirror_url.map(str::trim).filter(|m| !m.is_empty()) {
        candidates.push(apply_github_mirror(&canonical_latest, Some(mirror)));
    }
    candidates.push(canonical_latest.clone());

    let mut resolved_tag: Option<String> = None;
    let mut last_err = String::new();
    for url in &candidates {
        match client.get(url).send() {
            Ok(resp) if resp.status().is_success() => {
                let final_url = resp.url().to_string();
                if let Some(tag) = extract_tag_from_release_url(&final_url) {
                    resolved_tag = Some(tag);
                    break;
                }
                if let Ok(bytes) = read_bounded(resp, 512 * 1024)
                    && let Ok(html) = String::from_utf8(bytes)
                    && let Some(tag) = extract_tag_from_release_url(&html)
                {
                    resolved_tag = Some(tag);
                    break;
                }
            }
            Ok(resp) if resp.status() == StatusCode::NOT_FOUND => {
                return Err(format!("仓库 {repo} 暂未发布 Release 版本"));
            }
            Ok(resp) => {
                last_err = format!("HTTP {}", resp.status().as_u16());
            }
            Err(err) => {
                last_err = err.to_string();
            }
        }
    }

    let tag = resolved_tag.ok_or_else(|| {
        if last_err.is_empty() {
            "无法解析最新版本号".to_string()
        } else {
            format!("无法连接更新服务：{last_err}")
        }
    })?;
    let version = tag.trim().trim_start_matches(['v', 'V']).to_string();
    let html_url = format!("https://github.com/{repo}/releases/tag/{tag}");
    let sha_official = format!("https://github.com/{repo}/releases/download/{tag}/SHA256SUMS.txt");

    let mut sha_urls = Vec::new();
    if let Some(mirror) = mirror_url.map(str::trim).filter(|m| !m.is_empty()) {
        sha_urls.push(apply_github_mirror(&sha_official, Some(mirror)));
    }
    sha_urls.push(sha_official.clone());

    let mut candidate_names: Vec<String> = Vec::new();
    let mut sha256_url: Option<String> = None;
    for url in &sha_urls {
        if let Ok(text) = fetch_text_bounded(url, 64 * 1024, opts) {
            let entries = parse_sha256sums(&text);
            if !entries.is_empty() {
                sha256_url = Some(sha_official.clone());
                candidate_names.extend(entries.into_iter().map(|(_, name)| name));
                break;
            }
        }
    }

    if candidate_names.is_empty() {
        let expanded_official = format!("https://github.com/{repo}/releases/expanded_assets/{tag}");
        let mut expanded_urls = Vec::new();
        if let Some(mirror) = mirror_url.map(str::trim).filter(|m| !m.is_empty()) {
            expanded_urls.push(apply_github_mirror(&expanded_official, Some(mirror)));
        }
        expanded_urls.push(expanded_official);
        for url in &expanded_urls {
            if let Ok(html) = fetch_text_bounded(url, 512 * 1024, opts) {
                let found = extract_asset_names_from_html(&html, &tag);
                if !found.is_empty() {
                    if found
                        .iter()
                        .any(|n| n.eq_ignore_ascii_case("SHA256SUMS.txt"))
                    {
                        sha256_url = Some(sha_official.clone());
                    }
                    candidate_names = found;
                    break;
                }
            }
        }
    }

    let synthetic_assets: Vec<GithubReleaseAsset> = candidate_names
        .into_iter()
        .map(|name| GithubReleaseAsset {
            browser_download_url: format!(
                "https://github.com/{repo}/releases/download/{tag}/{name}"
            ),
            name,
            size: None,
        })
        .collect();
    let selected = select_best_asset(&synthetic_assets, current_windows_arch());

    Ok(ReleaseInfo {
        has_update: is_newer_version(&version, current_version),
        version,
        title: tag,
        notes: String::new(),
        html_url,
        download_url: selected.map(|a| a.browser_download_url.clone()),
        asset_name: selected.map(|a| a.name.clone()),
        asset_size: None,
        sha256_url,
        published_at: None,
    })
}

/// Check the latest published release from GitHub Releases API (`owner/repo`),
/// automatically falling back to rate-limit-free `releases/latest` + `SHA256SUMS.txt`
/// (and optional mirror prefix) when the REST API is rate-limited or unreachable.
pub fn check_github_release_with_mirror(
    repo: &str,
    current_version: &str,
    mirror_url: Option<&str>,
    options: &FetchOptions,
) -> Result<ReleaseInfo, String> {
    let repo = repo.trim().trim_matches('/');
    if !repo.contains('/') || repo.split('/').count() != 2 {
        return Err("仓库格式应为 owner/repo".into());
    }
    let url = format!("https://api.github.com/repos/{repo}/releases/latest");
    let mut opts = options.clone();
    opts.timeout = Duration::from_secs(12);
    opts.user_agent = format!("SwiftSub/{current_version}");
    let client = build_client(&opts).map_err(|error| format!("创建网络客户端失败：{error}"))?;
    let api_err = match client
        .get(&url)
        .header(ACCEPT, "application/vnd.github+json")
        .send()
    {
        Ok(response) => {
            let status = response.status();
            if status == StatusCode::NOT_FOUND {
                return Err(format!("仓库 {repo} 暂未发布 Release 版本"));
            }
            if status.is_success() {
                let bytes = read_bounded(response, 1024 * 1024)
                    .map_err(|error| format!("读取更新信息失败：{error}"))?;
                let text = String::from_utf8(bytes).map_err(|_| "更新信息编码无效".to_string())?;
                return parse_github_release_json(&text, current_version);
            }
            format!(
                "更新服务返回 HTTP {} {}",
                status.as_u16(),
                status.canonical_reason().unwrap_or("")
            )
        }
        Err(error) => format!("无法连接更新服务：{error}"),
    };

    check_github_release_fallback(repo, current_version, mirror_url, &opts).map_err(|_| api_err)
}

/// Check the latest published release from GitHub Releases API (`owner/repo`).
pub fn check_github_release(
    repo: &str,
    current_version: &str,
    options: &FetchOptions,
) -> Result<ReleaseInfo, String> {
    check_github_release_with_mirror(repo, current_version, None, options)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn bounded_reader_stops_before_consuming_the_response() {
        let mut input = std::io::Cursor::new(vec![b'a'; 100]);
        assert!(matches!(
            read_bounded(&mut input, 10),
            Err(FetchError::TooLarge)
        ));
        assert_eq!(input.position(), 11);
        assert_eq!(
            read_bounded(std::io::Cursor::new(b"exact"), 5).unwrap(),
            b"exact"
        );
    }

    #[test]
    fn parses_subscription_userinfo() {
        let info =
            parse_subscription_info("upload=1024; download=2048; total=1048576; expire=1700000000")
                .unwrap();
        assert_eq!(info.upload, 1024);
        assert_eq!(info.download, 2048);
        assert_eq!(info.total, 1_048_576);
        assert_eq!(info.expire, Some(1_700_000_000));
        assert_eq!(info.used(), 3072);
        assert_eq!(info.remaining(), 1_045_504);
    }

    #[test]
    fn formats_response_header() {
        let info = SubscriptionInfo {
            upload: 1,
            download: 2,
            total: 3,
            expire: Some(4),
        };
        assert_eq!(
            info.to_header_value(),
            "upload=1; download=2; total=3; expire=4"
        );
    }

    #[test]
    fn ignores_invalid_userinfo() {
        assert!(parse_subscription_info("foo=bar").is_none());
        assert!(parse_subscription_info("").is_none());
    }

    #[test]
    fn parses_github_release_and_compares_versions() {
        assert!(is_newer_version("v0.2.0", "0.1.0"));
        assert!(is_newer_version("1.0.0", "0.9.9"));
        assert!(!is_newer_version("v0.1.0", "0.1.0"));
        assert!(!is_newer_version("0.0.9", "0.1.0"));

        let body = r#"{
            "tag_name": "v0.2.0",
            "name": "v0.2.0 正式版",
            "body": "支持局域网导入与更新检查",
            "html_url": "https://github.com/youbilin/SwiftSub/releases/tag/v0.2.0",
            "published_at": "2026-11-26T12:00:00Z",
            "assets": [
                {"name": "swiftsub-windows-x64.zip", "browser_download_url": "https://example.com/a.zip"},
                {"name": "swiftsub-setup.exe", "browser_download_url": "https://example.com/setup.exe"}
            ]
        }"#;
        let info = parse_github_release_json(body, "0.1.0").unwrap();
        assert_eq!(info.version, "0.2.0");
        assert!(info.has_update);
        assert_eq!(
            info.download_url.as_deref(),
            Some("https://example.com/setup.exe")
        );
        assert_eq!(info.asset_name.as_deref(), Some("swiftsub-setup.exe"));
    }

    #[test]
    fn selects_matching_arch_installer_and_sha256sums_and_rewrites_mirror() {
        let body = r#"{
            "tag_name": "v2.1.0",
            "name": "v2.1.0",
            "body": "新增软件内自动更新",
            "html_url": "https://github.com/youbilin/SwiftSub/releases/tag/v2.1.0",
            "published_at": "2026-12-04T00:00:00Z",
            "assets": [
                {"name": "SwiftSub-v2.1.0-windows-arm64-Setup.exe", "size": 50000000, "browser_download_url": "https://github.com/youbilin/SwiftSub/releases/download/v2.1.0/SwiftSub-v2.1.0-windows-arm64-Setup.exe"},
                {"name": "SwiftSub-v2.1.0-windows-x64-Setup.exe", "size": 52000000, "browser_download_url": "https://github.com/youbilin/SwiftSub/releases/download/v2.1.0/SwiftSub-v2.1.0-windows-x64-Setup.exe"},
                {"name": "SHA256SUMS.txt", "size": 120, "browser_download_url": "https://github.com/youbilin/SwiftSub/releases/download/v2.1.0/SHA256SUMS.txt"}
            ]
        }"#;
        let x64 = parse_github_release_json_for_arch(body, "2.0.2", "x64").unwrap();
        assert_eq!(
            x64.asset_name.as_deref(),
            Some("SwiftSub-v2.1.0-windows-x64-Setup.exe")
        );
        assert_eq!(x64.asset_size, Some(52_000_000));
        assert!(
            x64.sha256_url
                .as_deref()
                .is_some_and(|u| u.ends_with("SHA256SUMS.txt"))
        );

        let arm = parse_github_release_json_for_arch(body, "2.0.2", "arm64").unwrap();
        assert_eq!(
            arm.asset_name.as_deref(),
            Some("SwiftSub-v2.1.0-windows-arm64-Setup.exe")
        );

        let url = x64.download_url.as_deref().unwrap();
        assert_eq!(apply_github_mirror(url, None), url);
        assert_eq!(
            apply_github_mirror(url, Some("https://ghfast.top/")),
            format!("https://ghfast.top/{url}")
        );
        assert_eq!(
            apply_github_mirror(url, Some("https://mirror.example.com/get?u={url}")),
            format!("https://mirror.example.com/get?u={url}")
        );

        let sums = parse_sha256sums(
            "\u{feff}0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  SwiftSub-v2.1.0-windows-x64-Setup.exe\n",
        );
        assert_eq!(sums.len(), 1);
        assert_eq!(sums[0].1, "SwiftSub-v2.1.0-windows-x64-Setup.exe");

        assert_eq!(
            extract_tag_from_release_url(
                "https://github.com/youbilin/SwiftSub/releases/tag/v2.1.0"
            )
            .as_deref(),
            Some("v2.1.0")
        );
        let html_assets = extract_asset_names_from_html(
            r#"<a href="/youbilin/SwiftSub/releases/download/v2.1.0/SwiftSub-v2.1.0-windows-x64-Setup.exe">dl</a>"#,
            "v2.1.0",
        );
        assert_eq!(html_assets, vec!["SwiftSub-v2.1.0-windows-x64-Setup.exe"]);
    }
}

#[cfg(test)]
mod http_tests {
    use std::thread;
    use std::time::Duration;

    use tiny_http::{Header, Response, Server, StatusCode};

    fn raw_response(response: Vec<u8>) -> (String, thread::JoinHandle<()>) {
        use std::io::{Read, Write};
        let listener = std::net::TcpListener::bind("127.0.0.1:0").unwrap();
        let url = format!("http://{}/subscription", listener.local_addr().unwrap());
        let handle = thread::spawn(move || {
            let (mut stream, _) = listener.accept().unwrap();
            stream
                .set_read_timeout(Some(Duration::from_secs(3)))
                .unwrap();
            stream
                .set_write_timeout(Some(Duration::from_secs(3)))
                .unwrap();
            let mut headers = Vec::new();
            let mut byte = [0];
            while !headers.ends_with(b"\r\n\r\n") {
                if stream.read(&mut byte).unwrap() == 0 {
                    return;
                }
                headers.push(byte[0]);
            }
            let _ = stream.write_all(&response);
        });
        (url, handle)
    }

    #[test]
    fn limits_chunked_responses_without_content_length() {
        let body = vec![b'a'; MAX_CONTENT_BYTES + 1];
        let mut response = format!(
            "HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n{:X}\r\n",
            body.len()
        )
        .into_bytes();
        response.extend(body);
        response.extend(b"\r\n0\r\n\r\n");
        let (url, handle) = raw_response(response);
        let result = fetch_subscription(
            &url,
            &FetchOptions {
                proxy: ProxyMode::Direct,
                ..Default::default()
            },
            &CacheValidators::default(),
        );
        assert!(matches!(result, Err(FetchError::TooLarge)));
        handle.join().unwrap();
    }

    #[test]
    fn bounded_fetch_preserves_declared_charset() {
        let mut response = b"HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=windows-1252\r\nContent-Length: 4\r\nConnection: close\r\n\r\n".to_vec();
        response.extend(b"caf\xe9");
        let (url, handle) = raw_response(response);
        let result = fetch_subscription(
            &url,
            &FetchOptions {
                proxy: ProxyMode::Direct,
                ..Default::default()
            },
            &CacheValidators::default(),
        )
        .unwrap();
        let FetchOutcome::Fetched(result) = result else {
            panic!("expected body");
        };
        assert_eq!(result.content, "café");
        handle.join().unwrap();
    }

    use super::*;

    fn start_server(
        status: u16,
        body: &'static str,
        extra_headers: Vec<(&'static str, &'static str)>,
    ) -> (String, std::net::SocketAddr, thread::JoinHandle<()>) {
        let server = Server::http("127.0.0.1:0").unwrap();
        let addr = server.server_addr().to_ip().unwrap();
        let url = format!("http://{addr}/subscription");
        let handle = thread::spawn(move || {
            if let Ok(Some(request)) = server.recv_timeout(Duration::from_secs(5)) {
                let mut response = Response::from_string(body).with_status_code(StatusCode(status));
                for (name, value) in extra_headers {
                    response
                        .add_header(Header::from_bytes(name.as_bytes(), value.as_bytes()).unwrap());
                }
                let _ = request.respond(response);
            }
        });
        (url, addr, handle)
    }

    #[test]
    fn fetches_subscription_and_parses_headers() {
        let (url, _addr, handle) = start_server(
            200,
            "proxies: []\n",
            vec![
                (
                    "subscription-userinfo",
                    "upload=100; download=200; total=1000; expire=1700000000",
                ),
                ("profile-update-interval", "12"),
                ("etag", "\"etag-1\""),
            ],
        );

        let outcome = fetch_subscription(
            &url,
            &FetchOptions {
                proxy: ProxyMode::Direct,
                ..Default::default()
            },
            &CacheValidators::default(),
        )
        .unwrap();

        let FetchOutcome::Fetched(result) = outcome else {
            panic!("expected fetched response");
        };
        assert_eq!(result.content, "proxies: []\n");
        assert_eq!(result.etag.as_deref(), Some("\"etag-1\""));
        assert_eq!(result.update_interval_hours, Some(12));
        let info = result.info.unwrap();
        assert_eq!(info.used(), 300);
        assert_eq!(info.remaining(), 700);
        assert_eq!(info.expire, Some(1_700_000_000));

        handle.join().unwrap();
    }

    #[test]
    fn reports_not_modified() {
        let (url, _addr, handle) = start_server(304, "", vec![("etag", "\"same\"")]);

        let outcome = fetch_subscription(
            &url,
            &FetchOptions {
                proxy: ProxyMode::Direct,
                ..Default::default()
            },
            &CacheValidators {
                etag: Some("\"same\"".into()),
                last_modified: None,
            },
        )
        .unwrap();

        assert!(matches!(outcome, FetchOutcome::NotModified { .. }));
        handle.join().unwrap();
    }

    #[test]
    fn reports_http_errors() {
        let (url, _addr, handle) = start_server(500, "boom", vec![]);
        let error = fetch_subscription(
            &url,
            &FetchOptions {
                proxy: ProxyMode::Direct,
                ..Default::default()
            },
            &CacheValidators::default(),
        )
        .unwrap_err();

        assert!(matches!(error, FetchError::HttpStatus(500, _)));
        handle.join().unwrap();
    }

    #[test]
    fn prerelease_upgrades_to_stable_same_version() {
        assert!(is_newer_version("1.1.0", "1.1.0-rc.1"));
        assert!(!is_newer_version("1.1.0-rc.1", "1.1.0"));
        assert!(is_newer_version("v1.2.0", "1.1.0"));
    }

    #[test]
    fn rejects_empty_body_and_invalid_custom_proxy() {
        let (url, _addr, handle) = start_server(200, "   \r\n  ", vec![]);
        let err = fetch_subscription(
            &url,
            &FetchOptions {
                proxy: ProxyMode::Direct,
                ..Default::default()
            },
            &CacheValidators::default(),
        )
        .unwrap_err();
        assert!(matches!(err, FetchError::Empty));
        handle.join().unwrap();

        let proxy_err = fetch_subscription(
            "http://127.0.0.1:1/sub",
            &FetchOptions {
                proxy: ProxyMode::Custom("://bad-proxy".into()),
                ..Default::default()
            },
            &CacheValidators::default(),
        )
        .unwrap_err();
        assert!(matches!(proxy_err, FetchError::HttpStatus(0, _)));
    }

    #[test]
    fn handles_malformed_github_release_json_and_prerelease_versions() {
        assert!(parse_github_release_json("not-json", "0.2.0").is_err());
        assert!(is_newer_version("v0.3.0-rc.1", "0.2.0"));
        assert!(!is_newer_version("v0.2.0", "0.2.0"));
        assert!(!is_newer_version("0.1.9", "0.2.0"));
        assert!(check_github_release("invalid-repo", "0.2.0", &FetchOptions::default()).is_err());
    }
}
