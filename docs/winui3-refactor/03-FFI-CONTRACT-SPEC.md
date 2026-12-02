# Rust ↔ C# FFI 接口契约与 UniFFI 0.32 设计规范

> 文档版本：v1.0 · 编写日期：2026-12-03  
> 技术基线：`uniffi = "=0.32.0"`（proc-macro 模式）+ `NordSecurity/uniffi-bindgen-cs v0.12.0+v0.32.0`  
> 编译产物：`swiftsub_ffi.dll`（Windows x64 / ARM64 `cdylib`）+ `SwiftSubFfi.g.cs`（`.NET 10` `[LibraryImport]`）

---

## 1. Crate 配置与绑定生成规范

### 1.1 `crates/swiftsub-ffi/Cargo.toml`

```toml
[package]
name = "swiftsub-ffi"
version.workspace = true
edition.workspace = true
license.workspace = true

[lib]
name = "swiftsub_ffi"
crate-type = ["cdylib", "rlib"]

[dependencies]
swiftsub-core = { path = "../swiftsub-core" }
swiftsub-engine = { path = "../swiftsub-engine" }
thiserror.workspace = true
uniffi = "=0.32.0"

[dev-dependencies]
tempfile = "3"
```

### 1.2 `crates/swiftsub-ffi/uniffi.toml`

```toml
[bindings.csharp]
namespace = "SwiftSub.Native.Generated"
cdylib_name = "swiftsub_ffi"
access_modifier = "internal" # 由 SwiftSub.Native 门面层做 Clean Wrapper / IEngineClient 抽象
```

> **设计说明**：将自动生成的绑定设为 `internal`，由 `SwiftSub.Native` 暴露强类型 `IEngineClient` 接口与 `RustEngineClient` 实现。这样 `SwiftSub.ViewModels` 单元测试可以 100% Mock 引擎，Debug 模式也可以注入 Mock 数据快速预览 XAML。

---

## 2. 统一错误模型（`SwiftSubError`）

UniFFI 会将带字段的 `#[derive(uniffi::Error)]` 映射为 C# 强类型异常继承树（`SwiftSubException` 及其子类），让 ViewModel 可按错误类型精确落位错误提示（对应字段旁、顶部横幅或冲突恢复操作条）。

```rust
#[derive(Debug, thiserror::Error, uniffi::Error)]
pub enum SwiftSubError {
    #[error("{message}")]
    Validation {
        /// 字段标识，例如 "group.name" / "dns.listen" / "custom_rules" / "port"
        field: Option<String>,
        /// 1-based 行号（解析规则或节点链接失败时定位具体行）
        line: Option<u32>,
        message: String,
    },

    #[error("{message}")]
    ExternalFileConflict {
        config_id: String,
        config_name: String,
        message: String,
    },

    #[error("{message}")]
    DraftCorrupted {
        config_id: String,
        message: String,
    },

    #[error("{message}")]
    ReferenceConflict {
        /// 被引用的目标列表（如策略组名、链式名、监听名）
        referenced_by: Vec<String>,
        message: String,
    },

    #[error("{message}")]
    Network {
        status_code: Option<u16>,
        message: String,
    },

    #[error("{message}")]
    Storage { message: String },

    #[error("{message}")]
    Server { message: String },

    #[error("{message}")]
    Platform { message: String },

    #[error("{message}")]
    Busy { message: String },

    #[error("{message}")]
    NotFound { message: String },

    #[error("{message}")]
    Internal { message: String },
}
```

### 防 Panic 边界规范
- 任何可能 panic 的边缘逻辑（如极端畸形输入、第三方库调用）必须在 `swiftsub-ffi` 入口做防御性检查或经 `std::panic::catch_unwind` 兜底转换为 `SwiftSubError::Internal`。
- 严禁在 FFI 层出现 `.unwrap()` / `.expect()`。

---

## 3. 进程级自由函数与单实例锁

在 `Program.cs` 启动 WinUI 窗口前，优先通过自由函数完成数据目录解析与单实例互斥（保持与 v1.1.0 `Local\SwiftSub-Instance-{sha256_prefix}` 100% 兼容）：

```rust
#[derive(uniffi::Object)]
pub struct SingleInstanceHandle { /* 持有 Win32 Mutex + Wakeup Event 句柄 */ }

#[uniffi::export]
impl SingleInstanceHandle {
    /// 非阻塞轮询是否有第二个进程请求唤醒窗口（自动复位事件）
    pub fn poll_wakeup(&self) -> bool;
}

/// 解析数据目录（顺序：SWIFTSUB_DATA_DIR -> .installed 标记 -> 便携/AppData 回退）
#[uniffi::export]
pub fn resolve_data_dir(exe_dir: String) -> String;

/// 获取按数据目录隔离的单实例锁；若已有实例运行则自动唤醒对方并返回 None
#[uniffi::export]
pub fn acquire_single_instance(data_dir: String) -> Option<Arc<SingleInstanceHandle>>;

/// 实时识别粘贴文本类型（URL / 多行节点 / Base64 / Clash YAML）与有效条目数，用于添加弹窗实时反馈
#[uniffi::export]
pub fn inspect_import_input(raw_text: String) -> ImportInputPreview;

/// 纯本地生成二维码 SVG（用于局域网 URL 或节点分享链接）
#[uniffi::export]
pub fn encode_qr_svg(content: String) -> Result<QrSvgResult, SwiftSubError>;

/// 自动探测本机 Mihomo / Clash Verge 内核路径
#[uniffi::export]
pub fn detect_mihomo_binary() -> Option<String>;

/// 构造 Windows 管理员防火墙入站放行命令
#[uniffi::export]
pub fn build_lan_firewall_command(exe_path: String, port: u16) -> String;
```

---

## 4. 引擎主对象与异步事件推送总线

### 4.1 引擎生命周期对象（`SwiftSubEngine`）

```rust
#[derive(uniffi::Record)]
pub struct EngineBootOptions {
    pub data_dir: String,
    /// 当前可执行文件路径（用于开机自启注册表与防火墙命令）
    pub exe_path: String,
    /// 是否以 --demo 演示数据启动
    pub demo_mode: bool,
    /// 当前应用版本号（例如 "2.0.0"，用于 GitHub 更新检查）
    pub app_version: String,
}

#[derive(uniffi::Record)]
pub struct EngineBootResult {
    pub store_warning: Option<String>,
    pub restore_notice: Option<String>,
    pub recovered_draft: bool,
    pub server_status: ServerStatusDto,
    pub settings: AppSettingsDto,
}

#[derive(uniffi::Object)]
pub struct SwiftSubEngine { /* Arc<EngineRuntime> */ }

#[uniffi::export]
impl SwiftSubEngine {
    /// 初始化引擎：应用待恢复备份 -> 打开 SQLite v4 -> 恢复工作区与配置 -> 启动 HTTP 服务与后台调度
    #[uniffi::constructor]
    pub fn start(
        options: EngineBootOptions,
        listener: Box<dyn EngineEventListener>,
    ) -> Result<Arc<Self>, SwiftSubError>;

    /// 关闭前安全落盘：持久化拉取记录 + 自动保存配置编辑器 + 保存草稿快照
    /// 返回 Err 时 UI 应阻止关闭并展示原因
    pub fn prepare_close(&self) -> Result<(), SwiftSubError>;

    /// 优雅停机：停止后台调度线程、等待发布线程收敛、关闭 LocalServer 监听
    pub fn shutdown(&self);
}
```

### 4.2 回调事件接口（Rust → C# 单向轻量通知）

```rust
#[derive(uniffi::Enum)]
pub enum StateDomain {
    GeneratorWorkspace,
    NodesAndSubscriptions,
    SavedConfigs,
    SavedEditor,
    Templates,
    Settings,
    ServerAndLan,
}

#[derive(uniffi::Enum)]
pub enum ToastSeverity {
    Info,
    Success,
    Warning,
    Error,
}

#[derive(uniffi::Enum)]
pub enum EngineEvent {
    /// 某一业务域数据已变化；UI 线程收到后按需增量拉取快照（附带单调递增版本号防止乱序）
    StateChanged {
        domain: StateDomain,
        revision: u64,
    },
    Toast {
        severity: ToastSeverity,
        message: String,
    },
    /// 订阅刷新进度/队列变化
    RefreshStateChanged {
        active_sub_ids: Vec<i64>,
        queued_sub_ids: Vec<i64>,
    },
    /// 局域网网卡扫描完成
    LanInterfacesUpdated {
        interfaces: Vec<LanInterfaceDto>,
        refreshing: bool,
    },
    /// 规则集正文异步抓取完成或失败
    RuleContentLoaded {
        request_id: u64,
        rule_id: String,
        result: RuleContentLoadDto,
    },
    /// 批量内置规则更新完成
    BuiltinRulesUpdateFinished {
        ok: bool,
        updated_at: Option<i64>,
        message: String,
    },
    /// Mihomo -t 本地校验结果
    MihomoCheckFinished {
        ok: bool,
        summary: String,
    },
    /// GitHub 版本检查完成
    UpdateCheckFinished {
        result: Option<ReleaseInfoDto>,
        error: Option<String>,
    },
    /// Clash Verge 导入拉取验证完成（250ms x 60 轮询结果）
    ClashImportVerified {
        config_id: String,
        pulled: bool,
        message: String,
    },
}

#[uniffi::export(callback_interface)]
pub trait EngineEventListener: Send + Sync {
    fn on_event(&self, event: EngineEvent);
}
```

> **性能要点**：Rust 侧推送的 `StateChanged` 事件只携带 `domain + revision`（几十字节），绝不把上万行 YAML 通过事件反复序列化；C# ViewModel 仅在当前正处于对应页面时才按需拉取该页快照，非可见页面仅标记 `IsDirty = true`，切换过去时再拉取，彻底杜绝后台无效渲染！

---

## 5. 六大业务域完整 FFI 接口清单

所有方法均挂载在 `SwiftSubEngine` 上，除特别标注外均为低延迟本地操作（`< 5ms`）；标注 `[AsyncJob]` 的方法在 Rust 内部提交后台线程池并立即返回，结果通过 `EngineEvent` 回传；标注 `[HeavyIO]` 的方法由 C# 通过 `Task.Run(...)` 在 .NET 线程池调用，避免阻塞 UI 线程。

### 5.1 域一：系统设置、备份恢复、内核校验与更新

| 方法签名 | 模式 | 职责说明 |
|---|---|---|
| `get_app_settings() -> AppSettingsDto` | 同步 | 获取完整全局设置（主题、托盘、代理、端口、LAN、Mihomo 路径、更新仓库、是否有待重启恢复） |
| `set_theme_mode(mode: ThemeModeDto) -> Result<(), SwiftSubError>` | 同步 | 持久化 `theme`（`System`/`Light`/`Dark`） |
| `set_close_to_tray(enabled: bool) -> Result<(), SwiftSubError>` | 同步 | 持久化 `close_to_tray` |
| `set_auto_start(enabled: bool) -> Result<(), SwiftSubError>` | 同步 | 读写 `HKCU\...\Run\SwiftSub`（带 `--background`） |
| `set_fetch_proxy(mode: FetchProxyModeDto, custom_url: Option<String>) -> Result<(), SwiftSubError>` | 同步 | 校验并保存抓取代理，立即生效 |
| `set_mihomo_binary_path(path: Option<String>) -> Result<(), SwiftSubError>` | 同步 | 校验并保存 Mihomo 内核路径 |
| `run_mihomo_check(yaml: String) -> Result<(), SwiftSubError>` | `[AsyncJob]` | 后台执行 `mihomo -t`（15s 超时），完成后推送 `MihomoCheckFinished` |
| `check_for_updates() -> Result<(), SwiftSubError>` | `[AsyncJob]` | 调用 GitHub Releases API，推送 `UpdateCheckFinished` |
| `export_backup(dest_path: String, passphrase: Option<String>) -> Result<(), SwiftSubError>` | `[HeavyIO]` | SQLite `VACUUM INTO` 原子导出；非空口令启用 Argon2 + ChaCha20-Poly1305 加密 |
| `inspect_backup(src_path: String, passphrase: Option<String>) -> Result<BackupPreviewDto, SwiftSubError>` | `[HeavyIO]` | 校验完整性/解密并预览订阅数、配置数、模板数 |
| `stage_backup_restore(src_path: String, passphrase: Option<String>) -> Result<(), SwiftSubError>` | `[HeavyIO]` | 校验并写入 `restore-pending.db`，提示用户重启生效 |
| `get_generation_defaults() -> GenerationDefaultsDto` | 同步 | 读取「基础与 DNS」+「全局测速」+「规则来源镜像」默认配置 |
| `save_generation_defaults(input: SaveGenerationDefaultsInput) -> Result<GenerationDefaultsDto, SwiftSubError>` | 同步 | 校验并保存 `mixed_port`/`allow_lan`/完整 `DnsOptions`（表单或 YAML）/测速参数 |
| `convert_dns_form_to_yaml(form: DnsFormDto) -> Result<String, SwiftSubError>` | 同步 | 表单 → YAML 双模式无损互转（保留未知扩展字段） |
| `convert_dns_yaml_to_form(yaml: String) -> Result<DnsFormDto, SwiftSubError>` | 同步 | YAML → 表单解析与强校验 |
| `save_rule_provider_mirror(base_url: String) -> Result<RuleSourceStateDto, SwiftSubError>` | 同步 | 校验并保存规则镜像基础地址，自动刷新托管规则集 URL |
| `trigger_builtin_rules_update() -> Result<(), SwiftSubError>` | `[AsyncJob]` | 4 线程并发下载当前及已保存配置用到的内置规则集，更新 `builtin-rule-cache:*` |

### 5.2 域二：订阅源、节点管理与批量运维

| 方法签名 | 模式 | 职责说明 |
|---|---|---|
| `get_nodes_snapshot(search_query: Option<String>) -> NodesSidebarSnapshotDto` | 同步 | 返回按 `node_order` 混排的普通节点 + 链式节点列表、筛选统计、刷新状态 |
| `add_subscription_or_nodes(input: AddSourceInput) -> Result<AddSourceResultDto, SwiftSubError>` | `[HeavyIO]` | 统一入口：自动识别 URL（拉取并解析）/ 多行节点 / Base64 / Clash YAML 提取节点，返回解析报告与新增节点 Key |
| `refresh_subscription(sub_id: i64) -> Result<(), SwiftSubError>` | `[AsyncJob]` | 加入最大并发 2 的刷新队列（同 ID 去重防并发） |
| `refresh_all_subscriptions() -> Result<u32, SwiftSubError>` | `[AsyncJob]` | 全部启用远程订阅入队 |
| `delete_subscription(sub_id: i64) -> Result<(), SwiftSubError>` | 同步 | 删除订阅源及其覆盖记录，重建节点列表与输出 |
| `get_subscriptions_and_logs(log_limit: u32) -> SubscriptionsDialogDto` | 同步 | 订阅健康卡片（流量进度、临近到期告警、上次错误）+ 最近 40 条刷新日志 |
| `toggle_node_enabled(node_key: String, enabled: bool) -> Result<(), SwiftSubError>` | 同步 | 启停单个节点并持久化 `node_overrides` |
| `batch_toggle_nodes(node_keys: Vec<String>, mode: BatchToggleModeDto) -> Result<u32, SwiftSubError>` | 同步 | 批量启用 / 停用 / 反转当前筛选节点（单事务提交） |
| `batch_rename_nodes(input: BatchRenameInput) -> Result<u32, SwiftSubError>` | 同步 | 前缀 / 查找替换批量重命名，事务内联动更新策略组/链式/规则引用 |
| `get_node_edit_detail(node_key: String) -> Result<NodeEditDetailDto, SwiftSubError>` | 同步 | 获取节点当前名称、完整代理 YAML 与分享链接 |
| `save_node_edit(node_key: String, new_name: String, proxy_yaml: String) -> Result<(), SwiftSubError>` | 同步 | 校验代理 YAML、单事务保存别名+字段覆盖并联动重命名引用 |
| `delete_node(node_key: String) -> Result<(), SwiftSubError>` | 同步 | 删除手动节点或加入 `deleted_nodes` 并修复受影响引用（支持 Undo） |
| `reorder_workspace_node(from_key: String, to_key: String) -> Result<(), SwiftSubError>` | 同步 | 拖拽混排普通节点与链式节点，更新 `node_order` |
| `export_node_share_link(node_key: String) -> Result<String, SwiftSubError>` | 同步 | 调用 `Proxy::to_share_link()`（不支持的协议返回带原因错误或回退 YAML） |

### 5.3 域三：生成工作台（策略组、链式、规则、预览与保存）

| 方法签名 | 模式 | 职责说明 |
|---|---|---|
| `get_generator_snapshot() -> GeneratorWorkspaceSnapshotDto` | 同步 | 返回当前活动配置信息、保存/拉取状态、策略组列表（含准确成员/规则计数）、筛选组、链式列表、`dns_override`、规则报错修复状态、模板选中项 |
| `get_policy_group_detail(group_id: String, member_search: Option<String>) -> Result<PolicyGroupDetailDto, SwiftSubError>` | 同步 | 展开策略组时按需加载：组参数、已选成员（有序）、候选成员列表（区分节点/链式/筛选组/策略组）、归属规则集与手写规则 |
| `create_policy_group(name: String, kind: GroupKindDto) -> Result<String, SwiftSubError>` | 同步 | 新建自定义策略组（默认启用全部节点，对齐 v1.1.0） |
| `restore_builtin_group(module_id: String) -> Result<(), SwiftSubError>` | 同步 | 恢复未启用的内置模块策略组 |
| `update_policy_group_settings(input: UpdatePolicyGroupInput) -> Result<(), SwiftSubError>` | 同步 | 就地改名（保留 `builtin:<name>` 身份并联动全部引用）、说明、类型、测速 URL/周期/容差、负载策略 |
| `reset_builtin_group_defaults(group_id: String) -> Result<(), SwiftSubError>` | 同步 | 恢复内置组默认参数（保留用户新名称） |
| `toggle_policy_group(group_id: String, enabled: bool) -> Result<(), SwiftSubError>` | 同步 | 启停策略组（保留成员与规则，停用仍可编辑） |
| `delete_policy_group(group_id: String) -> Result<(), SwiftSubError>` | 同步 | 删除组并自动将引用重定向至 `节点选择`（防自环） |
| `reorder_policy_group(from_id: String, to_id: String) -> Result<(), SwiftSubError>` | 同步 | 统一拖拽排序内置组、自定义组与筛选组 |
| `set_group_include_all_nodes(group_id: String, include_all: bool) -> Result<(), SwiftSubError>` | 同步 | 一键「使用全部节点」切换 |
| `set_group_member(group_id: String, member: String, included: bool) -> Result<(), SwiftSubError>` | 同步 | 添加/移除单个组成员 |
| `batch_set_group_members(group_id: String, members: Vec<String>, included: bool) -> Result<(), SwiftSubError>` | 同步 | 「全选筛选」/「取消筛选」/「清空节点」批量成员操作 |
| `reorder_group_member(group_id: String, from_member: String, to_member: String) -> Result<(), SwiftSubError>` | 同步 | 组内成员拖拽排序 |
| `upsert_filter_group(input: UpsertFilterGroupInput) -> Result<(), SwiftSubError>` | 同步 | 新建或编辑按地区/来源/包含/排除关键词筛选的代理组 |
| `delete_filter_group(name: String) -> Result<(), SwiftSubError>` | 同步 | 删除筛选组并修复引用 |
| `upsert_chain(input: UpsertChainInput) -> Result<(), SwiftSubError>` | 同步 | 创建或更新链式代理（2–16 跳 / 入口→出口，校验去重与无环） |
| `toggle_chain(name: String, enabled: bool) -> Result<(), SwiftSubError>` | 同步 | 启停链式节点 |
| `delete_chain(name: String) -> Result<(), SwiftSubError>` | 同步 | 删除链式节点并修复引用 |
| `set_workspace_dns_override(enabled: bool) -> Result<(), SwiftSubError>` | 同步 | 切换生成页 `DNS 覆写` 开关 |
| `search_rule_catalog(target_group: String, source_filter: Option<String>, query: Option<String>) -> Vec<RuleCatalogCandidateDto>` | 同步 | 完整浏览 129 条规则目录（返回已添加状态、当前归属组、来源与推荐标记） |
| `add_catalog_rules_to_group(target_group: String, rule_ids: Vec<String>, move_existing: bool) -> Result<(), SwiftSubError>` | 同步 | 单条直接添加或批量添加到目标组，显式处理跨组移动 |
| `add_custom_rule_url(target_group: String, url: String) -> Result<(), SwiftSubError>` | 同步 | 解析并添加自定义 `.mrs`/`.yaml`/`.txt` 规则集链接 |
| `update_rule_set_metadata(input: UpdateRuleSetMetaInput) -> Result<(), SwiftSubError>` | 同步 | 修改规则集名称、URL、behavior、format、`no-resolve`、目标组 |
| `toggle_rule_set(rule_id: String, enabled: bool) -> Result<(), SwiftSubError>` | 同步 | 启停规则集 |
| `remove_rule_set(rule_id: String) -> Result<(), SwiftSubError>` | 同步 | 从工作区移除规则集 |
| `upsert_manual_rule(edit_index: Option<u32>, line: String) -> Result<(), SwiftSubError>` | 同步 | 新增或编辑手写 Mihomo 规则（校验语法与目标存在性） |
| `toggle_manual_rule(index: u32, enabled: bool) -> Result<(), SwiftSubError>` | 同步 | 启停手写规则 |
| `delete_manual_rule(index: u32) -> Result<(), SwiftSubError>` | 同步 | 删除手写规则 |
| `apply_rule_repair(custom_rules_text: String) -> Result<(), SwiftSubError>` | 同步 | 修复损坏的自定义规则草稿或恢复上次有效规则（`revert_rule_repair()`） |
| `request_rule_content(rule_id: String, force_refresh: bool) -> Result<u64, SwiftSubError>` | `[AsyncJob]` | 加载规则正文（优先本地覆写/缓存，否则异步下载并 MRS 解码），返回 `request_id` |
| `save_rule_content_override(rule_id: String, content: String, draft_only: bool) -> Result<(), SwiftSubError>` | 同步 | 保存规则正文本地覆写或未提交草稿（不改远端源） |
| `revert_rule_content_override(rule_id: String) -> Result<(), SwiftSubError>` | 同步 | 撤回本地覆写恢复上游规则源 |
| `workspace_undo() -> Result<bool, SwiftSubError>` | 同步 | 工作区撤销（`Ctrl+Z`） |
| `get_generation_preview() -> Result<GenerationPreviewDto, SwiftSubError>` | 同步 | 返回当前完整 YAML、统计（`ProfileStats`）、告警、生成追溯 JSON 与导入诊断报告 |
| `save_generated_config(save_as_new: bool, name: Option<String>) -> Result<SavedConfigSummaryDto, SwiftSubError>` | 同步 | 一键保存当前工作区（含自动合并有效正文草稿）或「存为新配置」 |
| `export_singbox_json(dest_path: String, config_id: Option<String>) -> Result<String, SwiftSubError>` | `[HeavyIO]` | 生成 sing-box 1.11+ JSON 并原子写入目标文件 |

### 5.4 域四：独立分流模板编辑器

| 方法签名 | 模式 | 职责说明 |
|---|---|---|
| `list_templates() -> TemplatesListDto` | 同步 | 返回 3 套内置预设（`精简`/`标准`/`完整`）与所有自定义模板（含组/规则集/手写规则计数与当前选中状态） |
| `apply_template(target: TemplateTargetDto) -> Result<(), SwiftSubError>` | 同步 | 应用预设或自定义模板到当前生成工作区（保留节点，仅替换分流并记录 Undo 点） |
| `open_template_editor(mode: OpenTemplateModeDto) -> Result<TemplateEditorSnapshotDto, SwiftSubError>` | 同步 | 支持 4 种打开方式：新建空白 / 复制内置预设 / 从当前生成页导入 / 编辑已有自定义模板 |
| `template_editor_mutate(action: TemplateEditorActionDto) -> Result<TemplateEditorSnapshotDto, SwiftSubError>` | 同步 | 统一命令接口：改模板名、新建/改名/删/启停策略组、切换内置组芯片、按组添加/编辑/启停/删除规则集与手写规则 |
| `save_template_editor() -> Result<i64, SwiftSubError>` | 同步 | 校验无环与有效引用后原子写入 `templates` 表，返回模板 ID |
| `close_template_editor()` | 同步 | 退出独立模板编辑会话并释放临时草稿 |
| `delete_custom_template(template_id: i64) -> Result<(), SwiftSubError>` | 同步 | 删除自定义模板 |

### 5.5 域五：我的配置库与独立可视化编辑器（`SavedDocument`）

| 方法签名 | 模式 | 职责说明 |
|---|---|---|
| `list_saved_configs() -> Vec<SavedConfigCardDto>` | 同步 | 返回所有已保存配置卡片（ID、名称、类型、节点/组/规则缓存摘要、更新时间、拉取状态、本机与局域网 URL） |
| `import_yaml_config_file(file_path: String, name: Option<String>) -> Result<SavedConfigCardDto, SwiftSubError>` | `[HeavyIO]` | 校验并导入完整外部 Clash YAML 为独立保存配置（完整保留 providers 与未知字段） |
| `delete_saved_config(config_id: String) -> Result<(), SwiftSubError>` | 同步 | 事务删除 DB 记录与 `configs/<ID>.yaml`，从 `LocalServer` 撤销路由（返回 404） |
| `rotate_saved_config_token(config_id: String) -> Result<SavedConfigCardDto, SwiftSubError>` | 同步 | 轮换配置 UUID Token（保留 YAML 与 20 版本历史），立即更新 `LocalServer` |
| `list_config_revisions(config_id: String) -> Result<Vec<ConfigRevisionDto>, SwiftSubError>` | 同步 | 读取最近 20 个历史版本（时间、变更原因、节点/组/规则摘要） |
| `rollback_config_revision(config_id: String, revision_id: i64) -> Result<(), SwiftSubError>` | 同步 | 回滚到指定历史版本（沿用原配置 ID 与订阅地址，自动记录恢复前版本） |
| `open_saved_config_for_edit(config_id: String) -> Result<OpenSavedConfigResultDto, SwiftSubError>` | 同步 | 自动分流：生成配置载入 Generator 工作区（恢复 `generation-draft:{id}`）；纯 YAML 配置打开 `SavedEditorSession`（检测外部文件变更与损坏草稿） |
| `get_saved_editor_snapshot() -> Result<SavedEditorSnapshotDto, SwiftSubError>` | 同步 | 返回已保存配置可视化编辑器完整状态（节点、策略组、链式、规则、外部变更警告、Undo/Redo 可用性） |
| `saved_editor_mutate(action: SavedEditorActionDto) -> Result<SavedEditorSnapshotDto, SwiftSubError>` | 同步 | 执行 `SavedDocument::transaction(...)` 并压入 32 步 Undo 栈（增删改启停重排节点/链式/组/成员/规则/规则集/基础 Mihomo 参数） |
| `saved_editor_undo(redo: bool) -> Result<SavedEditorSnapshotDto, SwiftSubError>` | 同步 | 可视化编辑器撤销/重做（`Ctrl+Z` / `Ctrl+Y`） |
| `saved_editor_get_raw_yaml() -> Result<String, SwiftSubError>` | 同步 | 读取完整 YAML 文本供高级 YAML 编辑弹窗使用 |
| `saved_editor_apply_raw_yaml(yaml: String) -> Result<SavedEditorSnapshotDto, SwiftSubError>` | 同步 | 校验并应用手工修改的完整 YAML |
| `saved_editor_save(save_as_new: bool, new_name: Option<String>, accept_external: bool) -> Result<SavedConfigCardDto, SwiftSubError>` | 同步 | 校验、原子写入 DB + 磁盘 YAML、记录历史版本并热发布至 `LocalServer` |
| `saved_editor_reload_external() -> Result<SavedEditorSnapshotDto, SwiftSubError>` | 同步 | 载入外部程序对 `configs/<ID>.yaml` 的修改 |
| `saved_editor_discard_corrupt_draft() -> Result<SavedEditorSnapshotDto, SwiftSubError>` | 同步 | 保留备份键后恢复上次已保存的有效配置 |
| `saved_editor_import_from_source(sub_id: i64, replace_removed: bool) -> Result<SavedEditorSnapshotDto, SwiftSubError>` | 同步 | 从已有订阅源同步节点到当前配置（保留本地别名、停用状态与三方字段合并） |

### 5.6 域六：本地与局域网 HTTP 订阅分发与 Clash 导入

| 方法签名 | 模式 | 职责说明 |
|---|---|---|
| `get_server_status() -> ServerStatusDto` | 同步 | 返回当前监听端口、是否绑定局域网、私网限制状态、选中网卡、活跃网卡列表与各配置订阅地址 |
| `set_server_lan_enabled(enabled: bool) -> Result<ServerStatusDto, SwiftSubError>` | 同步 | 切换 `0.0.0.0` / `127.0.0.1` 监听，失败自动回滚旧服务 |
| `set_server_fixed_port(port: Option<u16>) -> Result<ServerStatusDto, SwiftSubError>` | 同步 | 设置固定监听端口或恢复自动选口，立即重启服务验证可用性 |
| `set_server_lan_private_only(enabled: bool) -> Result<ServerStatusDto, SwiftSubError>` | 同步 | 切换私网访问守卫（RFC1918 / Tailscale / ULA） |
| `set_server_lan_host(host: Option<String>) -> Result<ServerStatusDto, SwiftSubError>` | 同步 | 指定局域网优先广播 IP 或自动评分选择 |
| `refresh_lan_interfaces() -> Result<(), SwiftSubError>` | `[AsyncJob]` | 异步调用 Windows `GetAdaptersAddresses` 重新评分物理网卡 |
| `import_to_clash_verge(config_id: Option<String>) -> Result<(), SwiftSubError>` | `[AsyncJob]` | 若 `config_id` 为 None 则先保存当前工作区；热发布至 `LocalServer` -> 构造 `clash://install-config?name=...&url=...` 唤起客户端 -> 后台轮询 15s 验证实际 GET/304 拉取并推送 `ClashImportVerified` |

---

## 6. 核心 DTO 结构示例（Rust 定义 → C# 生成形态）

### Rust 侧（`crates/swiftsub-ffi/src/dto.rs`）

```rust
#[derive(Clone, Debug, uniffi::Enum)]
pub enum GroupKindDto {
    Select,
    UrlTest,
    Fallback,
    LoadBalance,
    Relay,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct NodeRowDto {
    pub key: String,
    pub is_chain: bool,
    pub name: String,
    pub protocol_badge: String,
    pub region_label: String,
    pub source_name: String,
    pub enabled: bool,
    pub has_warning: bool,
    pub warning_summary: Option<String>,
    /// 链式节点的路线描述，例如 "香港 01 → 美国 01"
    pub chain_route: Option<String>,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct PolicyGroupSummaryDto {
    pub id: String,
    pub name: String,
    pub description: String,
    pub kind: GroupKindDto,
    pub is_builtin: bool,
    pub is_filter_group: bool,
    pub is_system_target: bool, // DIRECT / REJECT / REJECT-DROP
    pub enabled: bool,
    pub include_all_nodes: bool,
    pub member_count: u32,
    pub rule_set_count: u32,
    pub manual_rule_count: u32,
    pub can_delete: bool,
    pub can_disable: bool,
}
```

### C# 侧自动生成结果与 ViewModel 消费示例

```csharp
// 由 uniffi-bindgen-cs v0.12.0+v0.32.0 自动生成（PascalCase + [LibraryImport]）
internal record PolicyGroupSummaryDto(
    string Id,
    string Name,
    string Description,
    GroupKindDto Kind,
    bool IsBuiltin,
    bool IsFilterGroup,
    bool IsSystemTarget,
    bool Enabled,
    bool IncludeAllNodes,
    uint MemberCount,
    uint RuleSetCount,
    uint ManualRuleCount,
    bool CanDelete,
    bool CanDisable
);
```

---

## 7. 性能与版本契约保障

1. **快照版本号去重**：每次变更递增 `AtomicU64` 版本号；若 50ms 内触发多次刷新事件，C# 端合并为单次快照拉取。
2. **展开按需加载**：策略组折叠状态仅传输 `PolicyGroupSummaryDto`（每组 ~150 字节）；仅当用户展开某一组时调用 `get_policy_group_detail(group_id)` 拉取其成员与规则，保证 46 个完整预设策略组 + 1,000 节点下主列表渲染耗时 `< 10 ms`。
3. **契约回归校验**：CI 中新增 `SwiftSub.Native.Tests`（xUnit），直接加载真实编译出的 `swiftsub_ffi.dll` 执行全量接口端到端冒烟，一旦 Rust 签名修改而未重新生成 C# 绑定，编译或 Checksum 校验即刻失败。
