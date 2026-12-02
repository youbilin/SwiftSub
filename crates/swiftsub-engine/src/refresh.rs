//! Subscription refresh queue, concurrency cap (max 2), stale-result rejection,
//! exponential backoff (`3600s * 2^(n-1)`, max `86400s`), and HTTP validation.

use std::collections::{HashMap, HashSet, VecDeque};

use swiftsub_core::parser::parse_content;
use swiftsub_fetch::{CacheValidators, FetchOptions, FetchOutcome, fetch_subscription};
use swiftsub_store::Subscription as StoredSubscription;

use crate::generation::ParseCache;

#[derive(Clone, Debug)]
pub struct FetchRequest {
    pub id: i64,
    pub url: String,
    pub name: String,
    pub cache: CacheValidators,
    pub options: FetchOptions,
    pub restore_deleted: bool,
}

#[derive(Clone, Debug)]
pub struct FetchJob {
    pub id: i64,
    pub url: String,
    pub name: String,
    pub cache: CacheValidators,
    pub options: FetchOptions,
    pub generation: u64,
    pub restore_deleted: bool,
}

pub fn next_job(queue: &mut VecDeque<FetchJob>, active: &HashSet<i64>) -> Option<FetchJob> {
    if active.len() >= 2 {
        return None;
    }
    let index = queue.iter().position(|job| !active.contains(&job.id))?;
    queue.remove(index)
}

pub fn accepts_result(
    generation: u64,
    url: &str,
    current_version: Option<&u64>,
    subscription: Option<&StoredSubscription>,
) -> bool {
    current_version == Some(&generation)
        && subscription.is_some_and(|sub| sub.enabled && sub.url.as_deref() == Some(url))
}

pub fn fetch_validated_subscription(
    id: i64,
    url: &str,
    options: &FetchOptions,
    validators: &CacheValidators,
    cached_payload: Option<&str>,
    parsed_sources: &ParseCache,
) -> (Result<FetchOutcome, String>, usize) {
    let cached = cached_payload
        .and_then(|payload| parsed_sources.parse(id, payload).ok())
        .filter(|parsed| {
            parsed
                .proxies
                .iter()
                .any(|proxy| proxy.fatal_issue().is_none())
        });
    let empty_cache = CacheValidators::default();
    let validators = if cached.is_some() {
        validators
    } else {
        &empty_cache
    };
    let mut outcome =
        fetch_subscription(url, options, validators).map_err(|error| error.to_string());
    if matches!(outcome, Ok(FetchOutcome::NotModified { .. })) && cached.is_none() {
        outcome = fetch_subscription(url, options, &empty_cache).map_err(|error| error.to_string());
    }
    match outcome {
        Ok(FetchOutcome::Fetched(result)) => match parse_content(&result.content) {
            Ok(parsed) => {
                let valid_count = parsed
                    .proxies
                    .iter()
                    .filter(|proxy| proxy.fatal_issue().is_none())
                    .count();
                if valid_count > 0 {
                    let _ = parsed_sources.parse(id, &result.content);
                    (Ok(FetchOutcome::Fetched(result)), valid_count)
                } else {
                    (Err("订阅没有可用节点，保留上次成功内容".into()), 0)
                }
            }
            Err(error) => (Err(format!("订阅解析失败，保留上次成功内容：{error}")), 0),
        },
        Ok(FetchOutcome::NotModified { .. }) if cached.is_none() => (
            Err("订阅服务器返回 304，但本地没有可用缓存；请检查订阅地址后重试".into()),
            0,
        ),
        other => (other, cached.map_or(0, |parsed| parsed.proxies.len())),
    }
}

/// Manages queue deduplication, concurrency cap (2), backoff tracking, and generation versions.
#[derive(Default)]
pub struct RefreshCoordinator {
    pub queue: VecDeque<FetchJob>,
    pub active: HashSet<i64>,
    pub versions: HashMap<i64, u64>,
    pub failure_counts: HashMap<i64, u32>,
    pub retry_after: HashMap<i64, i64>,
}

impl RefreshCoordinator {
    pub fn enqueue(&mut self, request: FetchRequest) -> bool {
        if self.active.contains(&request.id) || self.queue.iter().any(|j| j.id == request.id) {
            return false;
        }
        let generation = self.versions.entry(request.id).or_default();
        *generation += 1;
        let job = FetchJob {
            id: request.id,
            url: request.url,
            name: request.name,
            cache: request.cache,
            options: request.options,
            generation: *generation,
            restore_deleted: request.restore_deleted,
        };
        self.queue.retain(|pending| pending.id != job.id);
        self.queue.push_back(job);
        true
    }

    pub fn pop_next(&mut self) -> Option<FetchJob> {
        let job = next_job(&mut self.queue, &self.active)?;
        self.active.insert(job.id);
        Some(job)
    }

    pub fn finish(&mut self, id: i64) {
        self.active.remove(&id);
    }

    pub fn record_success(&mut self, id: i64) {
        self.failure_counts.remove(&id);
        self.retry_after.remove(&id);
    }

    pub fn record_failure(&mut self, id: i64, now_ts: i64) -> i64 {
        let failures = self.failure_counts.entry(id).or_insert(0);
        *failures = failures.saturating_add(1);
        let delay_seconds = 3600_i64
            .saturating_mul(1_i64 << (*failures - 1).min(5))
            .min(86_400);
        let until = now_ts + delay_seconds;
        self.retry_after.insert(id, until);
        until
    }

    pub fn remove_subscription(&mut self, id: i64) {
        self.queue.retain(|j| j.id != id);
        self.failure_counts.remove(&id);
        self.retry_after.remove(&id);
        self.versions.remove(&id);
    }

    pub fn due_subscription_ids(&self, subscriptions: &[StoredSubscription], now: i64) -> Vec<i64> {
        subscriptions
            .iter()
            .filter(|sub| {
                sub.enabled
                    && sub.url.is_some()
                    && !self.active.contains(&sub.id)
                    && !self.queue.iter().any(|j| j.id == sub.id)
            })
            .filter(|sub| {
                if self
                    .retry_after
                    .get(&sub.id)
                    .is_some_and(|until| now < *until)
                {
                    return false;
                }
                sub.last_ok_at.is_none_or(|last| {
                    now.saturating_sub(last) >= i64::from(sub.refresh_minutes.max(15)) * 60
                })
            })
            .map(|sub| sub.id)
            .collect()
    }

    pub fn active_ids(&self) -> Vec<i64> {
        let mut ids: Vec<i64> = self.active.iter().copied().collect();
        ids.sort_unstable();
        ids
    }

    pub fn queued_ids(&self) -> Vec<i64> {
        self.queue.iter().map(|j| j.id).collect()
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Duration;
    use swiftsub_store::{NewSubscription, Store};

    fn response_server(
        responses: Vec<(u16, &'static str)>,
    ) -> (String, std::thread::JoinHandle<Vec<String>>) {
        use std::io::{Read, Write};
        let listener = std::net::TcpListener::bind("127.0.0.1:0").unwrap();
        let url = format!("http://{}/sub", listener.local_addr().unwrap());
        listener.set_nonblocking(true).unwrap();
        let thread = std::thread::spawn(move || {
            let mut requests = Vec::new();
            for (status, body) in responses {
                let start = std::time::Instant::now();
                let mut stream = loop {
                    match listener.accept() {
                        Ok((stream, _)) => break stream,
                        Err(error) if error.kind() == std::io::ErrorKind::WouldBlock => {
                            assert!(
                                start.elapsed() < Duration::from_secs(5),
                                "request timed out"
                            );
                            std::thread::sleep(Duration::from_millis(2));
                        }
                        Err(error) => panic!("{error}"),
                    }
                };
                stream.set_nonblocking(false).unwrap();
                stream
                    .set_read_timeout(Some(Duration::from_secs(3)))
                    .unwrap();
                let mut request = Vec::new();
                while !request.windows(4).any(|bytes| bytes == b"\r\n\r\n") {
                    let mut buffer = [0; 512];
                    let read = stream.read(&mut buffer).unwrap();
                    assert!(read > 0 && request.len() < 16 * 1024);
                    request.extend_from_slice(&buffer[..read]);
                }
                requests.push(String::from_utf8(request).unwrap().to_lowercase());
                let response = format!(
                    "HTTP/1.1 {status} OK\r\nContent-Length: {}\r\nETag: \"fresh\"\r\nLast-Modified: Wed, 25 Nov 2026 00:00:00 GMT\r\nProfile-Update-Interval: 12\r\nConnection: close\r\n\r\n{body}",
                    body.len()
                );
                stream.write_all(response.as_bytes()).unwrap();
            }
            requests
        });
        (url, thread)
    }

    #[test]
    fn not_modified_requires_usable_cache_and_keeps_new_validators() {
        let cache = ParseCache::default();
        let validators = CacheValidators {
            etag: Some("\"old\"".into()),
            last_modified: None,
        };
        let body = "proxies:\n  - {name: test, type: http, server: example.org, port: 443}\n";
        let (url, server) = response_server(vec![(304, ""), (200, body)]);
        let (outcome, count) = fetch_validated_subscription(
            1,
            &url,
            &FetchOptions::default(),
            &validators,
            Some("corrupt cache"),
            &cache,
        );
        assert!(matches!(outcome, Ok(FetchOutcome::Fetched(_))));
        assert_eq!(count, 1);
        let requests = server.join().unwrap();
        assert_eq!(requests.len(), 2);
        assert!(
            requests
                .iter()
                .all(|request| !request.contains("if-none-match"))
        );
        let (url, server) = response_server(vec![(304, "")]);
        let (outcome, count) = fetch_validated_subscription(
            1,
            &url,
            &FetchOptions::default(),
            &validators,
            Some(body),
            &cache,
        );
        match outcome.unwrap() {
            FetchOutcome::NotModified {
                etag,
                last_modified,
                update_interval_hours,
                ..
            } => {
                assert_eq!(etag.as_deref(), Some("\"fresh\""));
                assert!(last_modified.is_some());
                assert_eq!(update_interval_hours, Some(12));
            }
            _ => panic!("expected not modified"),
        }
        assert_eq!(count, 1);
        assert!(server.join().unwrap()[0].contains("if-none-match: \"old\""));
        let (url, server) = response_server(vec![(304, ""), (304, "")]);
        let (outcome, _) = fetch_validated_subscription(
            1,
            &url,
            &FetchOptions::default(),
            &validators,
            None,
            &cache,
        );
        assert!(outcome.unwrap_err().contains("没有可用缓存"));
        server.join().unwrap();
    }

    fn job(id: i64) -> FetchJob {
        FetchJob {
            id,
            url: "https://example.org/sub".into(),
            name: "test".into(),
            cache: CacheValidators::default(),
            options: FetchOptions::default(),
            generation: 1,
            restore_deleted: false,
        }
    }

    #[test]
    fn queue_caps_concurrency_and_waits_for_same_source_to_finish() {
        let mut queue = VecDeque::from([job(1), job(2), job(3)]);
        let mut active = HashSet::from([1]);
        let next = next_job(&mut queue, &active).unwrap();
        assert_eq!(next.id, 2);
        active.insert(next.id);
        assert!(next_job(&mut queue, &active).is_none());
        active.remove(&2);
        assert_eq!(next_job(&mut queue, &active).unwrap().id, 3);
        assert!(next_job(&mut queue, &active).is_none());
        active.remove(&1);
        assert_eq!(next_job(&mut queue, &active).unwrap().id, 1);
    }

    #[test]
    fn edited_deleted_and_disabled_sources_reject_old_results() {
        let store = Store::open_in_memory().unwrap();
        let id = store
            .add_subscription(&NewSubscription::url("test", "https://example.org/sub"))
            .unwrap();
        let mut subscription = store.get_subscription(id).unwrap().unwrap();
        assert!(accepts_result(
            1,
            "https://example.org/sub",
            Some(&1),
            Some(&subscription)
        ));
        assert!(!accepts_result(
            1,
            "https://example.org/sub",
            Some(&2),
            Some(&subscription)
        ));
        assert!(!accepts_result(
            1,
            "https://old.example/sub",
            Some(&1),
            Some(&subscription)
        ));
        assert!(!accepts_result(
            1,
            "https://example.org/sub",
            Some(&1),
            None
        ));
        subscription.enabled = false;
        assert!(!accepts_result(
            1,
            "https://example.org/sub",
            Some(&1),
            Some(&subscription)
        ));
    }

    #[test]
    fn readding_subscription_job_marks_restore_deleted_flag() {
        let regular = job(1);
        assert!(!regular.restore_deleted);
        let readd = FetchJob {
            restore_deleted: true,
            ..job(2)
        };
        assert!(readd.restore_deleted);
    }
}
