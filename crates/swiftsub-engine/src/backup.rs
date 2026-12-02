//! Full SQLite backup export (`VACUUM INTO`), optional passphrase encryption,
//! integrity inspection/preview, and staging `restore-pending.db` for restart apply.
//!
//! Plain `.db` exports (when `passphrase` is `None` or empty) are 100% compatible
//! with SwiftSub v1.1.0. Passphrase-protected exports use an authenticated
//! PBKDF2-HMAC-SHA256 + SHA-256-CTR + HMAC-SHA256 (Encrypt-then-MAC) envelope.

use std::path::{Path, PathBuf};

use sha2::{Digest, Sha256};
use swiftsub_store::Store;

const ENC_MAGIC: &[u8; 12] = b"SWIFTSUBENC1";
const SALT_LEN: usize = 16;
const NONCE_LEN: usize = 16;
const MAC_LEN: usize = 32;
const PBKDF2_ITERS: u32 = 100_000;

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct BackupPreview {
    pub path: PathBuf,
    pub encrypted: bool,
    pub subscriptions: usize,
    pub saved_configs: usize,
    pub templates: usize,
}

fn hmac_sha256(key: &[u8], data: &[u8]) -> [u8; 32] {
    let mut block = [0u8; 64];
    if key.len() > 64 {
        let hashed = Sha256::digest(key);
        block[..32].copy_from_slice(&hashed);
    } else {
        block[..key.len()].copy_from_slice(key);
    }
    let mut ipad = [0x36u8; 64];
    let mut opad = [0x5cu8; 64];
    for i in 0..64 {
        ipad[i] ^= block[i];
        opad[i] ^= block[i];
    }
    let mut inner = Sha256::new();
    inner.update(ipad);
    inner.update(data);
    let inner_hash = inner.finalize();

    let mut outer = Sha256::new();
    outer.update(opad);
    outer.update(inner_hash);
    outer.finalize().into()
}

fn pbkdf2_hmac_sha256(passphrase: &[u8], salt: &[u8], iterations: u32) -> [u8; 64] {
    let mut out = [0u8; 64];
    for block_idx in 1u32..=2 {
        let mut msg = Vec::with_capacity(salt.len() + 4);
        msg.extend_from_slice(salt);
        msg.extend_from_slice(&block_idx.to_be_bytes());
        let mut u = hmac_sha256(passphrase, &msg);
        let mut t = u;
        for _ in 1..iterations {
            u = hmac_sha256(passphrase, &u);
            for (dst, src) in t.iter_mut().zip(u.iter()) {
                *dst ^= *src;
            }
        }
        let start = ((block_idx - 1) as usize) * 32;
        out[start..start + 32].copy_from_slice(&t);
    }
    out
}

fn xor_keystream(enc_key: &[u8; 32], nonce: &[u8; NONCE_LEN], data: &[u8]) -> Vec<u8> {
    let mut out = Vec::with_capacity(data.len());
    for (counter, chunk) in data.chunks(32).enumerate() {
        let mut hasher = Sha256::new();
        hasher.update(enc_key);
        hasher.update(nonce);
        hasher.update((counter as u64).to_be_bytes());
        let stream = hasher.finalize();
        for (byte, mask) in chunk.iter().zip(stream.iter()) {
            out.push(byte ^ mask);
        }
    }
    out
}

fn encrypt_bytes(plain: &[u8], passphrase: &str) -> Vec<u8> {
    let salt: [u8; SALT_LEN] = *uuid::Uuid::new_v4().as_bytes();
    let nonce: [u8; NONCE_LEN] = *uuid::Uuid::new_v4().as_bytes();
    let key_material = pbkdf2_hmac_sha256(passphrase.as_bytes(), &salt, PBKDF2_ITERS);
    let mut enc_key = [0u8; 32];
    let mut mac_key = [0u8; 32];
    enc_key.copy_from_slice(&key_material[..32]);
    mac_key.copy_from_slice(&key_material[32..]);

    let ciphertext = xor_keystream(&enc_key, &nonce, plain);
    let mut body = Vec::with_capacity(ENC_MAGIC.len() + SALT_LEN + NONCE_LEN + ciphertext.len());
    body.extend_from_slice(ENC_MAGIC);
    body.extend_from_slice(&salt);
    body.extend_from_slice(&nonce);
    body.extend_from_slice(&ciphertext);
    let mac = hmac_sha256(&mac_key, &body);
    body.extend_from_slice(&mac);
    body
}

fn decrypt_bytes(blob: &[u8], passphrase: &str) -> Result<Vec<u8>, String> {
    let header_len = ENC_MAGIC.len() + SALT_LEN + NONCE_LEN;
    if blob.len() < header_len + MAC_LEN || &blob[..ENC_MAGIC.len()] != ENC_MAGIC {
        return Err("不是有效的 SwiftSub 加密备份文件".into());
    }
    let body = &blob[..blob.len() - MAC_LEN];
    let provided_mac = &blob[blob.len() - MAC_LEN..];
    let salt = &body[ENC_MAGIC.len()..ENC_MAGIC.len() + SALT_LEN];
    let mut nonce = [0u8; NONCE_LEN];
    nonce.copy_from_slice(&body[ENC_MAGIC.len() + SALT_LEN..header_len]);
    let ciphertext = &body[header_len..];

    let key_material = pbkdf2_hmac_sha256(passphrase.as_bytes(), salt, PBKDF2_ITERS);
    let mut enc_key = [0u8; 32];
    let mut mac_key = [0u8; 32];
    enc_key.copy_from_slice(&key_material[..32]);
    mac_key.copy_from_slice(&key_material[32..]);

    let expected_mac = hmac_sha256(&mac_key, body);
    let diff = expected_mac
        .iter()
        .zip(provided_mac.iter())
        .fold(0u8, |acc, (a, b)| acc | (a ^ b));
    if diff != 0 {
        return Err("备份解密失败：口令错误或文件已损坏".into());
    }
    Ok(xor_keystream(&enc_key, &nonce, ciphertext))
}

fn is_encrypted_file(path: &Path) -> Result<bool, String> {
    use std::io::Read;
    let mut file = std::fs::File::open(path).map_err(|e| format!("无法打开备份文件：{e}"))?;
    let mut magic = [0u8; 12];
    let read = file
        .read(&mut magic)
        .map_err(|e| format!("读取备份文件失败：{e}"))?;
    Ok(read == ENC_MAGIC.len() && &magic == ENC_MAGIC)
}

/// Atomically exports the SQLite database via `VACUUM INTO`, optionally encrypting it with `passphrase`.
pub fn export_backup(
    store: &Store,
    dest_path: &Path,
    passphrase: Option<&str>,
) -> Result<(), String> {
    if let Some(parent) = dest_path.parent()
        && !parent.as_os_str().is_empty()
    {
        std::fs::create_dir_all(parent).map_err(|e| format!("创建目标目录失败：{e}"))?;
    }
    let tmp_db = dest_path.with_extension(format!("db.tmp-{}", uuid::Uuid::new_v4().simple()));
    let tmp_str = tmp_db.to_string_lossy().to_string();
    let result = store
        .backup_to(&tmp_str)
        .map_err(|error| error.to_string())
        .and_then(|()| {
            let pass = passphrase.map(str::trim).filter(|s| !s.is_empty());
            if let Some(pass) = pass {
                let plain = std::fs::read(&tmp_db).map_err(|e| e.to_string())?;
                let _ = std::fs::remove_file(&tmp_db);
                let encrypted = encrypt_bytes(&plain, pass);
                let tmp_enc =
                    dest_path.with_extension(format!("enc.tmp-{}", uuid::Uuid::new_v4().simple()));
                std::fs::write(&tmp_enc, encrypted).map_err(|e| e.to_string())?;
                if dest_path.exists() {
                    let _ = std::fs::remove_file(dest_path);
                }
                std::fs::rename(&tmp_enc, dest_path).map_err(|e| e.to_string())
            } else {
                if dest_path.exists() {
                    let _ = std::fs::remove_file(dest_path);
                }
                std::fs::rename(&tmp_db, dest_path).map_err(|e| e.to_string())
            }
        });
    if result.is_err() {
        let _ = std::fs::remove_file(&tmp_db);
    }
    result
}

/// Materializes a backup file (decrypting into a temp file if encrypted) and validates it.
fn materialize_validated_db(
    src_path: &Path,
    passphrase: Option<&str>,
) -> Result<(PathBuf, bool, bool), String> {
    let encrypted = is_encrypted_file(src_path)?;
    if encrypted {
        let pass = passphrase
            .map(str::trim)
            .filter(|s| !s.is_empty())
            .ok_or("此备份已加密，请输入解密口令")?;
        let blob = std::fs::read(src_path).map_err(|e| format!("读取备份文件失败：{e}"))?;
        let plain = decrypt_bytes(&blob, pass)?;
        let temp = std::env::temp_dir().join(format!(
            "swiftsub-decrypt-{}.db",
            uuid::Uuid::new_v4().simple()
        ));
        std::fs::write(&temp, plain).map_err(|e| format!("写入临时解密文件失败：{e}"))?;
        Ok((temp, true, true))
    } else {
        Ok((src_path.to_path_buf(), false, false))
    }
}

/// Inspects a backup file (plain or encrypted) and previews counts without modifying live data.
pub fn inspect_backup(src_path: &Path, passphrase: Option<&str>) -> Result<BackupPreview, String> {
    let (db_path, encrypted, cleanup) = materialize_validated_db(src_path, passphrase)?;
    let result = (|| {
        let store = Store::open(&db_path).map_err(|e| format!("无法打开备份文件：{e}"))?;
        store
            .validate_database()
            .map_err(|e| format!("备份文件完整性校验失败：{e}"))?;
        let subscriptions = store.list_subscriptions().map_err(|e| e.to_string())?.len();
        let saved_configs = store.list_saved_configs().map_err(|e| e.to_string())?.len();
        let templates = store
            .list_custom_templates()
            .map_err(|e| e.to_string())?
            .len();
        Ok(BackupPreview {
            path: src_path.to_path_buf(),
            encrypted,
            subscriptions,
            saved_configs,
            templates,
        })
    })();
    if cleanup {
        let _ = std::fs::remove_file(&db_path);
        let _ = std::fs::remove_file(format!("{}-wal", db_path.display()));
        let _ = std::fs::remove_file(format!("{}-shm", db_path.display()));
    }
    result
}

/// Validates and stages a backup into `{data_dir}/restore-pending.db` for restart apply.
pub fn stage_backup_restore(
    data_dir: &Path,
    src_path: &Path,
    passphrase: Option<&str>,
) -> Result<BackupPreview, String> {
    let (db_path, encrypted, cleanup) = materialize_validated_db(src_path, passphrase)?;
    let target = data_dir.join("restore-pending.db");
    let result = (|| {
        let preview = {
            let store = Store::open(&db_path).map_err(|e| format!("无法打开备份文件：{e}"))?;
            store
                .validate_database()
                .map_err(|e| format!("备份文件完整性校验失败：{e}"))?;
            BackupPreview {
                path: src_path.to_path_buf(),
                encrypted,
                subscriptions: store.list_subscriptions().map_err(|e| e.to_string())?.len(),
                saved_configs: store.list_saved_configs().map_err(|e| e.to_string())?.len(),
                templates: store
                    .list_custom_templates()
                    .map_err(|e| e.to_string())?
                    .len(),
            }
        };
        std::fs::create_dir_all(data_dir).map_err(|e| format!("创建数据目录失败：{e}"))?;
        std::fs::copy(&db_path, &target).map_err(|e| format!("写入待恢复文件失败：{e}"))?;
        Ok(preview)
    })();
    if cleanup {
        let _ = std::fs::remove_file(&db_path);
        let _ = std::fs::remove_file(format!("{}-wal", db_path.display()));
        let _ = std::fs::remove_file(format!("{}-shm", db_path.display()));
    }
    result
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::platform::apply_pending_backup_restore;
    use swiftsub_store::NewSubscription;

    #[test]
    fn plain_and_encrypted_backup_roundtrip_and_reject_wrong_passphrase() {
        let root = std::env::temp_dir().join(format!(
            "swiftsub-backup-test-{}",
            uuid::Uuid::new_v4().simple()
        ));
        std::fs::create_dir_all(&root).unwrap();
        let store = Store::open(root.join("swiftsub.db")).unwrap();
        store
            .add_subscription(&NewSubscription::url("sub1", "https://example.org/sub"))
            .unwrap();
        store.set_setting("marker", "v2-backup").unwrap();

        let plain_path = root.join("plain.db");
        export_backup(&store, &plain_path, None).unwrap();
        let plain_preview = inspect_backup(&plain_path, None).unwrap();
        assert!(!plain_preview.encrypted);
        assert_eq!(plain_preview.subscriptions, 1);

        let enc_path = root.join("secret.swiftsub");
        export_backup(&store, &enc_path, Some("strong-pass-123")).unwrap();
        assert!(inspect_backup(&enc_path, None).is_err());
        assert!(inspect_backup(&enc_path, Some("wrong-pass")).is_err());
        let enc_preview = inspect_backup(&enc_path, Some("strong-pass-123")).unwrap();
        assert!(enc_preview.encrypted);
        assert_eq!(enc_preview.subscriptions, 1);

        let restore_dir = root.join("restored");
        stage_backup_restore(&restore_dir, &enc_path, Some("strong-pass-123")).unwrap();
        let notice = apply_pending_backup_restore(&restore_dir);
        assert!(notice.is_some());
        let restored = Store::open(restore_dir.join("swiftsub.db")).unwrap();
        assert_eq!(
            restored.get_setting("marker").unwrap().as_deref(),
            Some("v2-backup")
        );
        assert_eq!(restored.list_subscriptions().unwrap().len(), 1);
        drop(restored);
        drop(store);
        let _ = std::fs::remove_dir_all(&root);
    }
}
