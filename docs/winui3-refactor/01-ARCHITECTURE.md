# 系统总体架构与 Rust 引擎抽离方案

> 文档版本：v1.0 · 编写日期：2026-12-03  
> 关联文档：[02-ADR-TECH-DECISIONS.md](02-ADR-TECH-DECISIONS.md) · [03-FFI-CONTRACT-SPEC.md](03-FFI-CONTRACT-SPEC.md)

---

## 1. 现状诊断与重构动因

在 SwiftSub v1.1.0 中，工作区由 5 个 Crate 组成，其中底层 4 个 Crate（`core`/`fetch`/`store`/`server`）高度内聚且完全独立，但顶层 `swiftsub-app` 同时承担了**应用业务编排（~14,000 行）**、**领域编辑器（`saved_document` 1,971 行 + `rule_catalog` 1,012 行）**与 **GPUI 渲染层（~8,600 行）**三重职责：

- 业务方法普遍携带 `window: &mut Window, cx: &mut Context<Self>`，只为读写 82 个 `Entity<InputState>`/`Entity<TextareaState>` 及调用 `cx.spawn`/`cx.notify()`。
- `app/` 存在两处反向依赖 `ui/`（`ui::rule_set_label` 静态映射表与 `ui::AppThemeMode` 枚举）。
- 文件选择对话框（`rfd`）与剪贴板读写直接嵌入在业务方法中，阻塞了无头引擎抽离。

本次重构的核心工程动作分为两步：**先垂直解耦 Rust 应用引擎，再用 WinUI 3 替换纯 UI 外壳**。

---

## 2. 目标分层架构

```mermaid
flowchart TB
    subgraph CS["C# / .NET 10 LTS — Windows Native UI Shell (windows/)"]
        direction TB
        WINUI["SwiftSub.WinUI (WinExe / Unpackaged)<br/>XAML Views · MicaBackdrop · TitleBar · Theme<br/>Drag&Drop · Shortcuts · H.NotifyIcon · FilePicker · Clipboard"]
        VM["SwiftSub.ViewModels (Class Library)<br/>CommunityToolkit.Mvvm (partial ObservableProperty)<br/>页面/弹窗 ViewModel · 表单输入缓冲 · 防抖 · 本地化"]
        NATIVE["SwiftSub.Native (Class Library)<br/>uniffi-bindgen-cs 自动生成 [LibraryImport] 强类型绑定<br/>IEngineClient 接口抽象（支持 Debug/测试 Mock）"]
        WINUI --> VM
        VM --> NATIVE
    end

    subgraph FFI["FFI Boundary (C ABI + UniFFI 0.32 Checksum)"]
        DLL["swiftsub_ffi.dll (cdylib)<br/>SwiftSubEngine Facade · DTO 转换 · Error 映射<br/>EngineEventListener Callback Interface"]
    end

    subgraph RS["Rust Workspace — Core & Application Engine (crates/)"]
        direction TB
        ENG["swiftsub-engine (纯 Rust 应用引擎)<br/>Workspace 状态机 · TemplateEditor 会话 · SavedDocument AST<br/>RuleCatalog · QrEncoder · RefreshScheduler · PublicationWorker<br/>Backup/Restore · Mihomo -t Runner · SingleInstanceGuard"]
        CORE["swiftsub-core<br/>全协议解析 · 规范化<br/>策略组/规则/DNS · MRS<br/>YAML & sing-box 生成"]
        FETCH["swiftsub-fetch<br/>订阅抓取 · 代理<br/>Userinfo · GitHub Release"]
        STORE["swiftsub-store<br/>SQLite WAL · Schema v4<br/>原子文件保存 · 20 版本历史"]
        SERVER["swiftsub-server<br/>多线程 HTTP 订阅服务<br/>ETag/304 · 私网守卫<br/>Windows 物理网卡评分"]

        ENG --> CORE
        ENG --> FETCH
        ENG --> STORE
        ENG --> SERVER
    end

    NATIVE <-->|"同步指令调用 / 异步事件回调"| DLL
    DLL --> ENG

    subgraph OS["Local Storage & External Clients"]
        DB[("%APPDATA%\\SwiftSub<br/>swiftsub.db & configs/*.yaml")]
        CLASH["Clash Verge / Mihomo<br/>(127.0.0.1 & clash://)"]
        LAN["局域网手机 / 平板 / 软路由<br/>(0.0.0.0:port & QR Code)"]
    end

    STORE <--> DB
    SERVER <--> CLASH
    SERVER <--> LAN
```

### 各层绝对职责边界

| 层级 | 工程产物 | 允许依赖 | 严禁出现 |
|---|---|---|---|
| **Core Crates** (`core`/`fetch`/`store`/`server`) | Rust `rlib` | 纯标准库与各自领域依赖 | UI、引擎状态、FFI 宏 |
| **Engine Crate** (`swiftsub-engine`) | Rust `rlib` | Core Crates、`serde`、`qrcodegen`、`chrono`、`sha2`、`uuid`、`url`、`windows-sys`（仅单实例/注册表/Shell 辅助） | `gpui`、`rfd`、`tray-icon`、任何窗口句柄 `HWND` 或 GUI 对话框 |
| **FFI Crate** (`swiftsub-ffi`) | Rust `cdylib` (`swiftsub_ffi.dll`) | `swiftsub-engine`、`uniffi = "=0.32.0"` | 业务逻辑实现（仅做参数校验、DTO 映射、panic 拦截与事件转发） |
| **Native Binding** (`SwiftSub.Native`) | .NET 10 DLL | 自动生成的 `swiftsub_ffi.cs` + `IEngineClient` 适配层 | WinUI/XAML 类型、UI 线程调度 |
| **ViewModels** (`SwiftSub.ViewModels`) | .NET 10 DLL | `CommunityToolkit.Mvvm`、`SwiftSub.Native`、服务接口 | `Microsoft.UI.Xaml.*` 控件直接引用（通过 `IDispatcherService` / `IFileDialogService` / `IClipboardService` 注入） |
| **WinUI Shell** (`SwiftSub.WinUI`) | `SwiftSub.exe` | `WindowsAppSDK`、`H.NotifyIcon.WinUI`、`CommunityToolkit.WinUI.*`、`SwiftSub.ViewModels` | 直接操作 SQLite、拼装 Clash YAML、发送网络请求 |

---

## 3. 原 `swiftsub-app` 逐文件抽离与迁徙映射表

基于对 `crates/swiftsub-app/src/` 全部 38 个源文件的完整依赖审计，制定精确迁徙路线：

### 3.1 直接无损迁入 `swiftsub-engine`（零 GPUI 依赖，可优先完成）

| 原文件路径 | 行数 | 目标位置 (`crates/swiftsub-engine/src/`) | 备注 |
|---|---|---|---|
| `saved_document/mod.rs` + `validate.rs` + `tests.rs` | 2,734 | `saved_document/` | 100% 纯 Rust，保留全部 763 行单元测试 |
| `rule_catalog.rs` | 1,012 | `rule_catalog.rs` | 100% 纯 Rust，4 大来源 71 条目录 + 镜像刷新 |
| `qr.rs` | 74 | `qr.rs` | 纯 Rust 二维码 SVG & runs 编码 |
| `app/publication.rs` | 350 | `publication.rs` | 独立 OS 线程后台发布器，直接复用 |
| `app/generation.rs`（缓存与生成核心） | ~200 | `generation.rs` | `GenerationCache`、`ParseCache`、`generate_and_save` |
| `app/ordering.rs`（排序算法核心） | ~270 | `ordering.rs` | 节点/链式混排、策略组与成员重排纯函数 |
| `app/upgrades/mod.rs` | 113 | `upgrades.rs` | `client-pull:{token}` 持久化与拉取状态计算 |
| `ui.rs:980-1014` (`rule_set_label`) | 35 | `labels.rs` | 消除 `app -> ui` 反向依赖 |
| `ui/theme.rs:7-38` (`AppThemeMode`) | 32 | `settings.rs` | 仅保留语义枚举，具体色板迁至 WinUI `ThemeDictionaries` |
| `desktop.rs:82-180, 337-673` | ~420 | `platform.rs` | `SingleInstanceGuard`、开机自启注册表、防火墙命令、Mihomo 探测与 `-t` 校验、Clash Verge 协议启动、`system_prefers_light` |

### 3.2 解耦 `Entity`/`Window`/`Context` 后迁入 `swiftsub-engine`

| 原文件路径 | 原耦合点 | 引擎化重构方式 |
|---|---|---|
| `app.rs`（核心状态与命令） | `SwiftSubApp` 内 26 个 `Entity`、`cx.notify()`、`cx.spawn`、`rfd` | 拆分为 `EngineState`（`RwLock`/`Mutex` 保护），所有输入改由命令 DTO 传入；文件对话框改由 C# 选完路径后传 `PathBuf` |
| `app/workspace.rs` + `workspace/{dns,drafts,rules,rule_updates,undo,template_editor}.rs` | 38 个 `Entity`、GPUI 定时器 | 转为纯数据模型 `WorkspaceSession`、`DnsConfigState`、`TemplateEditorSession`、`RoutingUndoStack`；DNS 表单↔YAML 转换保留在 Rust 中确保校验 100% 一致 |
| `app/saved_configs.rs` + `saved_configs/files.rs` + `saved_editor.rs` | 13 个 `Entity`、`rfd`、剪贴板 | 转为 `SavedConfigService` 与 `SavedEditorSession`（含 32 步 Undo/Redo 栈、外部文件变更检测、冲突恢复、多源同步） |
| `app/refresh.rs` | `cx.spawn` + `background_executor` | 改为 Rust 内部调度线程（`std::thread` + `Condvar`/通道，**无需引入重型 Tokio 运行时**，与现有同步 `reqwest::blocking` 和 `tiny_http` 完美契合） |
| `app/phase2.rs` | 5 个 `Entity`、`rfd`、加密备份/恢复 | 备份导出/恢复校验/预置 `restore-pending.db`、启动期 WAL checkpoint 与替换、固定端口切换、私网护栏、sing-box JSON 生成全部留在 Rust；仅文件选择弹窗交由 C# |
| `app/profiles.rs` + `app/layout.rs` | `Entity` 状态同步 | 合并入 `WorkspaceSession` 与 `ConfigLibrary`；**清理 10 个历史未渲染死输入字段**（`chain_search`、`subscription_filename_input`、`profile_name_input`、`advanced_draft`、`domestic_dns`、`foreign_dns`、`fake_ip_range`、`chain_hops`、`config_search`、`mixed_port`） |

### 3.3 迁入 C# WinUI 3 外壳（`windows/`）

| 原文件路径 | 目标 C# 模块 | 迁移说明 |
|---|---|---|
| `ui.rs`、`ui/theme.rs`、`ui/icons.rs` | `SwiftSub.WinUI/Shell/` + `Styles/ThemeResources.xaml` | 原生 `TitleBar`、`MicaBackdrop`、`Segoe Fluent Icons` + SVG 图标、`ThemeDictionaries` |
| `ui/layout.rs`、`ui/workspace.rs`、`ui/workspace/inline_rules.rs` | `SwiftSub.WinUI/Views/Generator/` + `Controls/` | 生成页分栏布局、虚拟化 `ListView` 节点侧栏、可复用策略组手风琴卡片、内联规则选择器与正文弹窗 |
| `ui/saved_configs.rs` | `SwiftSub.WinUI/Views/Configs/` | 配置卡片库 + 保存配置可视化编辑器（复用策略组与规则选择器控件） |
| `ui/workspace/settings.rs`、`ui/workspace/template_editor.rs`、`ui/phase2.rs` | `SwiftSub.WinUI/Views/Settings/` + `Dialogs/` | `SettingsCard`/`SettingsExpander` 设置页、独立模板编辑器、全套 17 个 `ContentDialog` |
| `desktop.rs:189-302` (`DesktopIntegration`) | `SwiftSub.WinUI/Services/TrayService.cs` + `WindowService.cs` | `H.NotifyIcon.WinUI` 托盘、`AppWindow.Closing` 拦截、Efficiency Mode 省电 |
| `app/lifecycle.rs`（窗口关闭与定时器） | `SwiftSub.WinUI/App.xaml.cs` + Rust 后台定时线程 | 窗口生命周期交 C#，2s 自动草稿刷盘/拉取持久化/30s 网卡探测/60s 订阅调度全部由 Rust 引擎内置定时器驱动 |

---

## 4. 并发、线程与事件推送模型

为杜绝 FFI 死锁、跨线程 UI 异常与卡顿，制定严格的线程拓扑：

```mermaid
sequenceDiagram
    participant UI as WinUI 3 UI Thread<br/>(DispatcherQueue)
    participant BG as .NET ThreadPool<br/>(Task.Run)
    participant FFI as swiftsub_ffi.dll<br/>(SwiftSubEngine)
    participant WK as Rust Worker Threads<br/>(Scheduler / Fetch / HTTP / Publish)

    Note over UI,FFI: 场景 A：快速同步操作（< 5ms，如切开关、拖拽排序、本地校验）
    UI->>FFI: Engine.ToggleNode(key, enabled)
    FFI-->>UI: ActionResult { Revision, Snapshot }

    Note over UI,WK: 场景 B：耗时 / 网络 / 磁盘 I/O 操作（如添加订阅、刷新、Mihomo -t、备份）
    UI->>BG: Task.Run(() => Engine.RefreshAllSubscriptions())
    BG->>FFI: 提交队列任务（非阻塞立即返回）
    FFI->>WK: 唤醒 Fetch Worker (最大并发 2)
    FFI-->>BG: Ok(QueuedCount)
    WK->>WK: HTTP 请求 + 150ms 防抖聚合 + 重建配置 + 推送 LocalServer
    WK-->>FFI: emit EngineEvent::NodesUpdated(rev)
    FFI->>UI: Callback.OnEvent(evt) -> DispatcherQueue.TryEnqueue(...)
    UI->>FFI: 拉取最新视图快照 (GetGeneratorSnapshot)
```

### 并发安全铁律
1. **锁顺序与短持锁**：Rust 内部严格禁止在持有 `Store`（SQLite `Mutex`）期间执行网络请求、文件大写入、配置生成或触发 UniFFI 回调（延续 v1.1.0 已验证的无锁生成原则）。
2. **回调零重入**：Rust 触发 `EngineEventListener::on_event(event)` 前必须先释放所有内部 `Mutex`/`RwLock`；C# 收到回调后**必须立即通过 `DispatcherQueue.TryEnqueue` 投递后立刻返回**，绝不在回调线程内同步反调 Rust 引擎或访问 WinUI 控件。
3. **后台任务定时模型迁移（替代原 GPUI `cx.spawn` 循环）**：
   - `swiftsub-scheduler` 守护线程（`Condvar::wait_timeout(500ms)`，可立即被 `shutdown()` 唤醒退出）：
     - 每 **2s**：持久化 `client-pull:{token}`、检查脏标记并自动刷盘草稿（`draft:{profile_id}`、`yaml-editor:{id}`、`visual-meta:{id}`、`visual-form:{id}`）
     - 每 **30s**（仅 `bind_lan == true`）：异步刷新物理网卡列表 `list_lan_interfaces()`
     - 启动 **3s** 后，随后每 **60s**：检查到期订阅与 24h 内置规则更新
   - `swiftsub-fetch-0 / 1`（2 个常驻工作线程）：订阅拉取队列（防并发重复请求、版本号防旧响应覆盖、指数退避 `3600s * 2^(n-1)` 上限 `86400s`、150ms 合并重载）
   - `swiftsub-publish`（复用原 `PublicationWorker` 线程）：非活动 Profile 异步重建并热更新 `ProfilePublisher`
   - `swiftsub-http-accept` + `swiftsub-http-0..3`（复用原 `swiftsub-server` 线程池）：本机/局域网 HTTP 订阅分发
   - 按需短命后台线程：单规则集抓取、4 线程批量内置规则更新、Mihomo `-t` 校验（15s 超时）、GitHub 更新检查、Clash Verge 拉取轮询（250ms × 60 次 = 15s）

---

## 5. 数据目录与 SQLite Schema v4 100% 兼容规范

### 5.1 数据目录解析规则（保持与 v1.1.0 完全一致）
1. 若环境变量 `SWIFTSUB_DATA_DIR` 非空 → 使用该目录（隔离测试与脚本强依赖）。
2. 若程序所在目录存在 `.installed` 标记文件（Inno Setup 安装写入）→ 使用 `%APPDATA%\SwiftSub`。
3. 否则便携模式逻辑沿用 v1.1.0 `app::data_dir()`（优先检测可执行文件同级 `data/` 或回退 `%APPDATA%\SwiftSub`）。

### 5.2 启动期备份恢复（必须在打开 SQLite 前执行）
沿用 `apply_pending_backup_restore(&data_dir)`：检测到 `restore-pending.db` → 校验完整性和外键 → 对现有 `swiftsub.db` 执行 `PRAGMA wal_checkpoint(TRUNCATE)` → 备份为 `swiftsub.db.bak` → 清理 `-wal`/`-shm` 与 `configs/*.yaml` → 原子重命名替换 → 正常启动并自动调用 `repair_saved_config_files()` 重建所有 `configs/<UUID>.yaml`。

### 5.3 数据库表与全量 `settings` 键值兼容清单
- **数据库 Schema**：继续锁定 `PRAGMA user_version = 4`，表结构（`settings`、`subscriptions`、`node_overrides`、`templates`、`profiles`、`saved_configs`、`refresh_logs`、`config_revisions`）不做破坏性变更。
- **全部现行 `settings` 键值 100% 保留读写语义**：
  - **全局配置（17 项）**：`theme`、`close_to_tray`、`server_port`、`server_fixed_port`、`server_bind_lan`、`server_lan_host`、`server_lan_private_only`、`fetch_proxy_mode`、`fetch_proxy_url`、`mihomo_binary_path`、`update_repo`、`active_profile`、`manual_subscription_id`、`subscription_filename`、`rule_provider_base_url`、`generation_defaults`、`builtin-rules-updated-at`。
  - **工作区路由（24 项）**：`deleted_nodes`、`node_order`、`routing_snapshot`、`preset`、`enabled_modules`、`disabled_rule_sets`、`custom_rule_sets`、`custom_rule_lines`、`policy_groups`、`rule_set_targets`、`rule_order`、`group_order`、`custom_groups`、`chains`、`dns`、`dns_override`、`rule_set_overrides`、`listeners`、`extra_yaml`、`test_url`、`test_interval`、`test_tolerance`、`mixed_port`、`allow_lan`。
  - **作用域动态键（14 类）**：`draft:{profile_id}`、`rule-visibility:{profile_id}`、`rule-content-drafts:{profile_id}`、`generated-target:{profile_id}`、`generated-name:{profile_id}`、`selected-template:{profile_id}`、`saved-output-migrated:{profile_id}`、`generation-draft:{config_id}`、`yaml-editor:{config_id}`、`visual-meta:{config_id}`、`visual-form:{config_id}`、`preserved-{kind}:{config_id}:{uuid}`、`builtin-rule-cache:{id}|{url}|{behavior}`、`client-pull:{token}`。
  - **WinUI 3 新增纯 UI 偏好键（可选，加 `ui_` 前缀防冲突）**：`ui_sidebar_width`（持久化用户拖动的节点栏宽度）、`ui_window_bounds`（持久化窗口尺寸与位置）。
