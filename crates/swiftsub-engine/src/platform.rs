//! OS & Windows platform helpers without any GUI / HWND / tray dependencies.
//!
//! Preserves 100% compatibility with v1.1.0:
//! - Single-instance mutex name: `Local\SwiftSub-Instance-{sha256_prefix(canonical_data_dir)}`
//! - Wakeup event name: `Local\SwiftSub-Wakeup-{key}`
//! - Data directory resolution (`SWIFTSUB_DATA_DIR` -> `.installed` -> portable `data/` -> `%APPDATA%\SwiftSub`)
//! - Auto-start registry entry (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run\SwiftSub`)
//! - Startup `restore-pending.db` WAL checkpoint & atomic replacement

use std::path::{Path, PathBuf};

#[cfg(windows)]
use sha2::{Digest, Sha256};

use swiftsub_store::Store;

#[cfg(windows)]
mod win32 {
    use std::ffi::c_void;

    pub const ERROR_ALREADY_EXISTS: u32 = 183;
    pub const WAIT_OBJECT_0: u32 = 0;
    pub const EVENT_MODIFY_STATE: u32 = 0x0002;

    #[link(name = "kernel32")]
    unsafe extern "system" {
        pub fn GetLastError() -> u32;
        pub fn CreateMutexW(
            attributes: *const c_void,
            initial_owner: i32,
            name: *const u16,
        ) -> *mut c_void;
        pub fn CreateEventW(
            attributes: *const c_void,
            manual_reset: i32,
            initial_state: i32,
            name: *const u16,
        ) -> *mut c_void;
        pub fn OpenEventW(
            desired_access: u32,
            inherit_handle: i32,
            name: *const u16,
        ) -> *mut c_void;
        pub fn SetEvent(handle: *mut c_void) -> i32;
        pub fn WaitForSingleObject(handle: *mut c_void, milliseconds: u32) -> u32;
        pub fn CloseHandle(handle: *mut c_void) -> i32;
    }

    #[link(name = "shell32")]
    unsafe extern "system" {
        pub fn ShellExecuteW(
            hwnd: *mut c_void,
            operation: *const u16,
            file: *const u16,
            params: *const u16,
            directory: *const u16,
            show: i32,
        ) -> isize;
    }

    pub fn to_wide(text: &str) -> Vec<u16> {
        text.encode_utf16().chain(std::iter::once(0)).collect()
    }
}

/// Process-level single-instance lock scoped to a data directory.
///
/// Separate data directories (such as isolated smoke-test fixtures) can run side by side,
/// while launching a second process against the same data directory wakes the existing
/// window and exits cleanly before touching SQLite or local ports.
pub struct SingleInstanceGuard {
    #[cfg(windows)]
    mutex: isize,
    #[cfg(windows)]
    wakeup: isize,
}

// Handles are kernel objects safe to poll/close from another thread (synchronized externally).
unsafe impl Send for SingleInstanceGuard {}
unsafe impl Sync for SingleInstanceGuard {}

impl SingleInstanceGuard {
    pub fn acquire(data_dir: &Path) -> Option<Self> {
        #[cfg(windows)]
        {
            let key = instance_key(data_dir);
            let mutex_name = win32::to_wide(&format!("Local\\SwiftSub-Instance-{key}"));
            let event_name = win32::to_wide(&format!("Local\\SwiftSub-Wakeup-{key}"));
            let mutex = unsafe { win32::CreateMutexW(std::ptr::null(), 0, mutex_name.as_ptr()) };
            if mutex.is_null() {
                return Some(Self {
                    mutex: 0,
                    wakeup: 0,
                });
            }
            if unsafe { win32::GetLastError() } == win32::ERROR_ALREADY_EXISTS {
                let existing =
                    unsafe { win32::OpenEventW(win32::EVENT_MODIFY_STATE, 0, event_name.as_ptr()) };
                if !existing.is_null() {
                    unsafe {
                        win32::SetEvent(existing);
                        win32::CloseHandle(existing);
                    }
                }
                unsafe {
                    win32::CloseHandle(mutex);
                }
                return None;
            }
            let wakeup =
                unsafe { win32::CreateEventW(std::ptr::null(), 0, 0, event_name.as_ptr()) };
            Some(Self {
                mutex: mutex as isize,
                wakeup: wakeup as isize,
            })
        }
        #[cfg(not(windows))]
        {
            let _ = data_dir;
            Some(Self {})
        }
    }

    pub fn poll_wakeup(&self) -> bool {
        #[cfg(windows)]
        {
            self.wakeup != 0
                && unsafe { win32::WaitForSingleObject(self.wakeup as *mut _, 0) }
                    == win32::WAIT_OBJECT_0
        }
        #[cfg(not(windows))]
        {
            false
        }
    }
}

impl Drop for SingleInstanceGuard {
    fn drop(&mut self) {
        #[cfg(windows)]
        unsafe {
            if self.wakeup != 0 {
                win32::CloseHandle(self.wakeup as *mut _);
            }
            if self.mutex != 0 {
                win32::CloseHandle(self.mutex as *mut _);
            }
        }
    }
}

#[cfg(windows)]
fn instance_key(data_dir: &Path) -> String {
    let canonical = std::fs::canonicalize(data_dir).unwrap_or_else(|_| data_dir.to_path_buf());
    let normalized = canonical
        .to_string_lossy()
        .replace('/', "\\")
        .trim_end_matches('\\')
        .to_ascii_lowercase();
    let digest = Sha256::digest(normalized.as_bytes());
    let mut hex = String::with_capacity(16);
    for byte in &digest[..8] {
        use std::fmt::Write as _;
        let _ = write!(&mut hex, "{byte:02x}");
    }
    hex
}

/// Resolve the active SwiftSub data directory given an optional executable directory.
/// Matches v1.1.0 `app::data_dir()` semantics exactly.
pub fn resolve_data_dir(exe_dir: Option<&Path>) -> PathBuf {
    if let Ok(explicit) = std::env::var("SWIFTSUB_DATA_DIR") {
        let explicit = explicit.trim();
        if !explicit.is_empty() {
            return PathBuf::from(explicit);
        }
    }
    let portable = portable_data_dir(exe_dir);
    if let Some(dir) = portable {
        if let Ok(location) = std::fs::read_to_string(dir.join("location.txt")) {
            let location = location.trim();
            if !location.is_empty() {
                return PathBuf::from(location);
            }
        }
        return dir;
    }
    let fallback = fallback_appdata_dir();
    if let Ok(location) = std::fs::read_to_string(fallback.join("location.txt")) {
        let location = location.trim();
        if !location.is_empty() {
            return PathBuf::from(location);
        }
    }
    fallback
}

/// Convenience wrapper using `std::env::current_exe()`.
pub fn data_dir() -> PathBuf {
    let exe_dir = std::env::current_exe()
        .ok()
        .and_then(|p| p.parent().map(Path::to_path_buf));
    resolve_data_dir(exe_dir.as_deref())
}

fn portable_data_dir(exe_dir: Option<&Path>) -> Option<PathBuf> {
    let exe_dir = exe_dir?;
    if exe_dir.join(".installed").exists() {
        return None;
    }
    let candidate = exe_dir.join("data");
    if std::fs::create_dir_all(&candidate).is_ok() {
        let probe = candidate.join(".write-probe");
        if std::fs::write(&probe, b"").is_ok() {
            let _ = std::fs::remove_file(&probe);
            return Some(candidate);
        }
    }
    None
}

fn fallback_appdata_dir() -> PathBuf {
    if let Ok(appdata) = std::env::var("APPDATA") {
        PathBuf::from(appdata).join("SwiftSub")
    } else {
        PathBuf::from(".swiftsub")
    }
}

/// Apply a staged `restore-pending.db` backup before the main SQLite database is opened.
/// Preserves the previous database as `swiftsub.db.bak`.
pub fn apply_pending_backup_restore(data_dir: &Path) -> Option<String> {
    let pending = data_dir.join("restore-pending.db");
    if !pending.exists() {
        return None;
    }
    let validated = Store::open(&pending).and_then(|store| store.validate_database());
    if let Err(error) = validated {
        let _ = std::fs::remove_file(&pending);
        return Some(format!("待恢复备份校验失败，已保留原数据：{error}"));
    }
    let db_path = data_dir.join("swiftsub.db");
    let bak_path = data_dir.join("swiftsub.db.bak");
    if db_path.exists() {
        // Flush any uncheckpointed WAL transactions into swiftsub.db before backing it up.
        if let Ok(live) = Store::open(&db_path) {
            drop(live);
        }
        let _ = std::fs::remove_file(&bak_path);
        if let Err(error) = std::fs::rename(&db_path, &bak_path) {
            return Some(format!("备份旧数据失败，未执行恢复：{error}"));
        }
    }
    for suffix in ["-wal", "-shm"] {
        let _ = std::fs::remove_file(data_dir.join(format!("swiftsub.db{suffix}")));
        let _ = std::fs::remove_file(data_dir.join(format!("restore-pending.db{suffix}")));
    }
    match std::fs::rename(&pending, &db_path) {
        Ok(()) => {
            // Remove stale YAML files from before restore so repair_saved_config_files
            // materializes the restored database cleanly without false external-edit conflicts.
            let configs_dir = data_dir.join("configs");
            if let Ok(entries) = std::fs::read_dir(&configs_dir) {
                for entry in entries.flatten() {
                    let path = entry.path();
                    if path.extension().and_then(|e| e.to_str()) == Some("yaml") {
                        let _ = std::fs::remove_file(path);
                    }
                }
            }
            Some("已从备份恢复全部数据（原数据库已保留为 swiftsub.db.bak）".into())
        }
        Err(error) => {
            if bak_path.exists() && !db_path.exists() {
                let _ = std::fs::rename(&bak_path, &db_path);
            }
            Some(format!("应用备份失败，已回退原数据：{error}"))
        }
    }
}

#[cfg(windows)]
fn registry_command() -> std::process::Command {
    use std::os::windows::process::CommandExt;
    let mut cmd = std::process::Command::new("reg.exe");
    cmd.creation_flags(0x08000000);
    cmd
}

#[cfg(windows)]
const AUTO_START_RUN_KEY: &str = r"HKCU\Software\Microsoft\Windows\CurrentVersion\Run";
#[cfg(windows)]
const AUTO_START_VALUE_NAME: &str = "SwiftSub";

/// Returns whether Windows user-level background auto-start is currently registered.
pub fn is_auto_start_enabled() -> bool {
    #[cfg(windows)]
    {
        registry_command()
            .args(["query", AUTO_START_RUN_KEY, "/v", AUTO_START_VALUE_NAME])
            .output()
            .is_ok_and(|output| output.status.success())
    }
    #[cfg(not(windows))]
    {
        false
    }
}

/// Enable or disable Windows login auto-start (`--background`, minimized to tray) for `exe_path`.
pub fn set_auto_start_for_exe(enabled: bool, exe_path: Option<&Path>) -> Result<(), String> {
    #[cfg(windows)]
    {
        if enabled {
            let exe = match exe_path {
                Some(path) if !path.as_os_str().is_empty() => path.to_path_buf(),
                _ => std::env::current_exe()
                    .map_err(|error| format!("无法获取当前程序路径：{error}"))?,
            };
            let command = format!("\"{}\" --background", exe.display());
            let output = registry_command()
                .args([
                    "add",
                    AUTO_START_RUN_KEY,
                    "/v",
                    AUTO_START_VALUE_NAME,
                    "/t",
                    "REG_SZ",
                    "/d",
                    &command,
                    "/f",
                ])
                .output()
                .map_err(|error| format!("调用注册表失败：{error}"))?;
            if output.status.success() {
                Ok(())
            } else {
                Err("写入开机自启注册表项失败".into())
            }
        } else {
            let output = registry_command()
                .args([
                    "delete",
                    AUTO_START_RUN_KEY,
                    "/v",
                    AUTO_START_VALUE_NAME,
                    "/f",
                ])
                .output()
                .map_err(|error| format!("调用注册表失败：{error}"))?;
            if output.status.success() || !is_auto_start_enabled() {
                Ok(())
            } else {
                Err("移除开机自启注册表项失败".into())
            }
        }
    }
    #[cfg(not(windows))]
    {
        let _ = (enabled, exe_path);
        Err("当前平台暂不支持开机自启".into())
    }
}

pub fn set_auto_start(enabled: bool) -> Result<(), String> {
    set_auto_start_for_exe(enabled, None)
}

/// Build a ready-to-run Windows Firewall inbound allow command for a given executable and port.
pub fn lan_firewall_command_for_exe(exe_path: Option<&str>, port: u16) -> String {
    let exe = exe_path
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .map(str::to_string)
        .unwrap_or_else(|| {
            std::env::current_exe()
                .map(|path| path.display().to_string())
                .unwrap_or_else(|_| "swiftsub.exe".to_string())
        });
    format!(
        "netsh advfirewall firewall add rule name=\"SwiftSub LAN ({port})\" dir=in action=allow program=\"{exe}\" protocol=TCP localport={port} profile=private"
    )
}

pub fn lan_firewall_command(port: u16) -> String {
    lan_firewall_command_for_exe(None, port)
}

/// Auto-detect an installed Mihomo / Clash Verge core binary on the local machine.
pub fn detect_mihomo_binary() -> Option<PathBuf> {
    let mut candidates = Vec::new();
    if let Ok(path_var) = std::env::var("PATH") {
        for dir in std::env::split_paths(&path_var) {
            for name in ["mihomo.exe", "verge-mihomo.exe", "mihomo"] {
                candidates.push(dir.join(name));
            }
        }
    }
    #[cfg(windows)]
    {
        for env_key in ["ProgramFiles", "LOCALAPPDATA"] {
            if let Ok(base) = std::env::var(env_key) {
                let base = PathBuf::from(base);
                for rel in [
                    "Clash Verge/verge-mihomo.exe",
                    "Clash Verge/verge-mihomo-alpha.exe",
                    "Clash Verge/mihomo.exe",
                    "Programs/Clash Verge/verge-mihomo.exe",
                    "Mihomo Party/resources/sidecar/mihomo.exe",
                ] {
                    candidates.push(base.join(rel));
                }
            }
        }
    }
    candidates.into_iter().find(|path| path.is_file())
}

/// Query the OS preference for light application theme (`AppsUseLightTheme` on Windows).
pub fn system_prefers_light() -> Option<bool> {
    #[cfg(windows)]
    {
        let output = registry_command()
            .args([
                "query",
                r"HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "/v",
                "AppsUseLightTheme",
            ])
            .output()
            .ok()?;
        if !output.status.success() {
            return None;
        }
        let stdout = String::from_utf8_lossy(&output.stdout);
        for line in stdout.lines() {
            if line.contains("AppsUseLightTheme") {
                let value = line.split_whitespace().last()?;
                return match value {
                    "0x1" | "1" => Some(true),
                    "0x0" | "0" => Some(false),
                    _ => None,
                };
            }
        }
        None
    }
    #[cfg(not(windows))]
    {
        None
    }
}

/// Validate a generated Clash/Mihomo YAML using a local `mihomo` binary (`mihomo -t`, 15s timeout).
pub fn run_mihomo_check(mihomo_path: &Path, yaml: &str) -> Result<String, String> {
    if !mihomo_path.is_file() {
        return Err(format!("找不到 Mihomo 内核文件：{}", mihomo_path.display()));
    }
    let work_dir = std::env::temp_dir().join(format!(
        "swiftsub-mihomo-check-{}",
        uuid::Uuid::new_v4().simple()
    ));
    std::fs::create_dir_all(&work_dir).map_err(|e| format!("创建临时目录失败：{e}"))?;
    let cfg_path = work_dir.join("config.yaml");
    if let Err(e) = std::fs::write(&cfg_path, yaml) {
        let _ = std::fs::remove_dir_all(&work_dir);
        return Err(format!("写入临时配置失败：{e}"));
    }

    let mut cmd = std::process::Command::new(mihomo_path);
    cmd.args(["-t", "-d"])
        .arg(&work_dir)
        .arg("-f")
        .arg(&cfg_path)
        .stdout(std::process::Stdio::piped())
        .stderr(std::process::Stdio::piped());
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        cmd.creation_flags(0x08000000);
    }
    let mut child = match cmd.spawn() {
        Ok(child) => child,
        Err(e) => {
            let _ = std::fs::remove_dir_all(&work_dir);
            return Err(format!("无法执行 Mihomo 内核：{e}"));
        }
    };
    let deadline = std::time::Instant::now() + std::time::Duration::from_secs(15);
    let timed_out = loop {
        match child.try_wait() {
            Ok(Some(_)) => break false,
            Ok(None) => {
                if std::time::Instant::now() >= deadline {
                    let _ = child.kill();
                    break true;
                }
                std::thread::sleep(std::time::Duration::from_millis(40));
            }
            Err(_) => break false,
        }
    };
    let output = child.wait_with_output();
    let _ = std::fs::remove_dir_all(&work_dir);

    if timed_out {
        return Err("Mihomo 内核校验超时（超过 15 秒）".into());
    }
    let output = output.map_err(|e| format!("读取 Mihomo 输出失败：{e}"))?;
    let stdout = String::from_utf8_lossy(&output.stdout).trim().to_string();
    let stderr = String::from_utf8_lossy(&output.stderr).trim().to_string();
    let detail = if !stderr.is_empty() { stderr } else { stdout };
    if output.status.success() {
        Ok(if detail.is_empty() {
            "Mihomo 内核语法校验通过".into()
        } else {
            detail
                .lines()
                .last()
                .unwrap_or("Mihomo 内核校验通过")
                .to_string()
        })
    } else {
        let excerpt: String = detail.chars().take(280).collect();
        Err(format!("Mihomo 内核校验未通过：{excerpt}"))
    }
}

/// Open the registered Verge handler, with support for its legacy Clash scheme.
pub fn open_clash_verge(uri: &str) -> Result<(), String> {
    #[cfg(windows)]
    {
        let operation = win32::to_wide("open");
        for candidate in [
            uri.to_string(),
            uri.replacen("clash://", "clash-verge://", 1),
        ] {
            let scheme = candidate.split_once("://").map(|p| p.0).unwrap_or("clash");
            if !registry_command()
                .args([
                    "query",
                    &format!(r"HKCR\{scheme}\shell\open\command"),
                    "/ve",
                ])
                .output()
                .is_ok_and(|output| output.status.success())
            {
                continue;
            }
            let file = win32::to_wide(&candidate);
            let result = unsafe {
                win32::ShellExecuteW(
                    std::ptr::null_mut(),
                    operation.as_ptr(),
                    file.as_ptr(),
                    std::ptr::null(),
                    std::ptr::null(),
                    1,
                )
            };
            if result > 32 {
                return Ok(());
            }
        }
        Err("未能打开 Clash Verge，请先启动客户端并启用链接关联".into())
    }
    #[cfg(not(windows))]
    {
        let _ = uri;
        Err("当前平台暂不支持直接导入，请复制订阅地址".into())
    }
}

/// Open an external http/https URL in the system default browser.
pub fn open_external_url(url: &str) -> Result<(), String> {
    if !(url.starts_with("https://") || url.starts_with("http://")) {
        return Err("仅支持打开 http/https 链接".into());
    }
    #[cfg(windows)]
    {
        let operation = win32::to_wide("open");
        let file = win32::to_wide(url);
        let result = unsafe {
            win32::ShellExecuteW(
                std::ptr::null_mut(),
                operation.as_ptr(),
                file.as_ptr(),
                std::ptr::null(),
                std::ptr::null(),
                1,
            )
        };
        if result > 32 {
            Ok(())
        } else {
            Err("无法调用系统浏览器打开链接".into())
        }
    }
    #[cfg(not(windows))]
    {
        let _ = url;
        Err("当前平台暂不支持自动打开浏览器".into())
    }
}

/// Open a local directory in the system file manager.
pub fn open_folder(path: &Path) -> Result<(), String> {
    let _ = std::fs::create_dir_all(path);
    #[cfg(windows)]
    {
        let operation = win32::to_wide("open");
        let file = win32::to_wide(&path.to_string_lossy());
        let result = unsafe {
            win32::ShellExecuteW(
                std::ptr::null_mut(),
                operation.as_ptr(),
                file.as_ptr(),
                std::ptr::null(),
                std::ptr::null(),
                1,
            )
        };
        if result > 32 {
            Ok(())
        } else {
            Err("无法打开目录".into())
        }
    }
    #[cfg(not(windows))]
    {
        let _ = path;
        Err("当前平台暂不支持打开目录".into())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[cfg(windows)]
    #[test]
    fn single_instance_blocks_duplicate_and_signals_wakeup() {
        let dir = std::env::temp_dir().join(format!("swiftsub-lock-{}", uuid::Uuid::new_v4()));
        std::fs::create_dir_all(&dir).unwrap();
        let other = std::env::temp_dir().join(format!("swiftsub-lock-{}", uuid::Uuid::new_v4()));
        std::fs::create_dir_all(&other).unwrap();

        let primary = SingleInstanceGuard::acquire(&dir).expect("primary lock should succeed");
        assert!(!primary.poll_wakeup());

        let isolated = SingleInstanceGuard::acquire(&other).expect("other dir lock should succeed");
        assert!(!isolated.poll_wakeup());

        assert!(SingleInstanceGuard::acquire(&dir).is_none());
        assert!(primary.poll_wakeup());
        assert!(!primary.poll_wakeup());

        drop(primary);
        let reacquired = SingleInstanceGuard::acquire(&dir)
            .expect("lock should be acquirable after primary exits");
        drop(reacquired);
        drop(isolated);
        let _ = std::fs::remove_dir_all(&dir);
        let _ = std::fs::remove_dir_all(&other);
    }

    #[test]
    fn applies_pending_backup_restore_and_preserves_bak() {
        let root = std::env::temp_dir().join(format!(
            "swiftsub-restore-{}",
            uuid::Uuid::new_v4().simple()
        ));
        std::fs::create_dir_all(&root).unwrap();
        let original = Store::open(root.join("swiftsub.db")).unwrap();
        original.set_setting("marker", "old").unwrap();
        drop(original);

        let backup = Store::open(root.join("restore-pending.db")).unwrap();
        backup.set_setting("marker", "restored").unwrap();
        drop(backup);

        let notice = apply_pending_backup_restore(&root);
        assert!(notice.is_some());
        assert!(!root.join("restore-pending.db").exists());
        assert!(root.join("swiftsub.db.bak").exists());

        let active = Store::open(root.join("swiftsub.db")).unwrap();
        assert_eq!(
            active.get_setting("marker").unwrap().as_deref(),
            Some("restored")
        );
        drop(active);
        let _ = std::fs::remove_dir_all(&root);
    }
}
