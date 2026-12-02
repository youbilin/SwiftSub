//! Client pull-history persistence (`client-pull:{token}`) and status formatting.

use std::collections::HashMap;
use std::sync::Mutex;

use swiftsub_server::LocalServer;
use swiftsub_store::{Profile, SavedConfig, Store};

use crate::settings::lock_store;
use crate::template::format_timestamp;

#[derive(Default, Debug, Clone)]
pub struct PullHistoryTracker {
    pub profile_pulls: HashMap<String, (i64, String)>,
}

impl PullHistoryTracker {
    pub fn load(&mut self, store: &Mutex<Store>, profiles: &[Profile], saved: &[SavedConfig]) {
        let store = lock_store(store);
        for token in profiles
            .iter()
            .map(|profile| &profile.token)
            .chain(saved.iter().map(|config| &config.id))
        {
            if let Ok(Some(value)) = store.get_setting(&format!("client-pull:{token}"))
                && let Ok(pull) = serde_json::from_str::<(i64, String)>(&value)
            {
                self.profile_pulls.insert(token.clone(), pull);
            }
        }
    }

    /// Persists newly observed pulls from `LocalServer` into SQLite.
    /// Returns `Ok(true)` if any pull record changed.
    pub fn persist_from_server(
        &mut self,
        store: &Mutex<Store>,
        server: &LocalServer,
    ) -> Result<bool, String> {
        let pulls = server.profile_pulls();
        let store = lock_store(store);
        let mut changed = false;
        for (token, pull) in pulls {
            let value = (pull.at, pull.etag);
            if self.profile_pulls.get(&token) == Some(&value) {
                continue;
            }
            let encoded = serde_json::to_string(&value).map_err(|error| error.to_string())?;
            store
                .set_setting(&format!("client-pull:{token}"), &encoded)
                .map_err(|error| format!("拉取时间保存失败：{error}"))?;
            self.profile_pulls.insert(token, value);
            changed = true;
        }
        Ok(changed)
    }

    pub fn profile_pull_status(
        &self,
        server: Option<&LocalServer>,
        token: &str,
        yaml: &str,
    ) -> String {
        let Some(server) = server else {
            return "本地订阅服务未启动".into();
        };
        let current = server.published_etag(token);
        if !server.published_matches(token, yaml) {
            return "本地订阅更新中 · 当前修改尚未发布".into();
        }
        let live = server.profile_pull(token).map(|pull| (pull.at, pull.etag));
        let previous = self.profile_pulls.get(token);
        let pull = live.as_ref().or(previous);
        match pull {
            Some((at, etag)) => format!(
                "{} · 最近拉取 {}",
                if current.as_ref() == Some(etag) {
                    "当前版本已拉取"
                } else {
                    "等待拉取当前版本"
                },
                format_timestamp(Some(*at))
            ),
            None => "等待首次拉取".into(),
        }
    }
}
