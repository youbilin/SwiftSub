# 详细开发计划、里程碑排期（WBS）与功能对齐清单

> 文档版本：v1.0 · 编写日期：2026-12-03  
> 策略：**先引擎抽离、再 FFI 闭环、后分层点亮 UI**；全程保留原 GPUI `swiftsub-app` 可运行作为对照基线，直至 M6 验收完成。

---

## 1. 里程碑全景甘特与依赖拓扑

```mermaid
gantt
    title SwiftSub WinUI 3 + Rust 核心重构开发计划（建议 8–10 周）
    dateFormat  YYYY-MM-DD
    axisFormat  W%W

    section M0 基建与环境
    开发环境 / Solution 骨架 / MSBuild-Cargo 联动 :m0, 2026-12-07, 4d

    section M1 Rust 引擎抽离
    纯 Rust 模块直迁 (saved_document / rule_catalog / qr) :m1a, after m0, 4d
    Workspace / Refresh / Backup / Platform 解耦抽离     :m1b, after m1a, 8d

    section M2 FFI 契约闭环
    swiftsub-ffi UniFFI 0.32 实现 + C# 绑定生成          :m2a, after m1b, 5d
    C# xUnit 直调真实 DLL 端到端契约测试                 :m2b, after m2a, 3d

    section M3 WinUI 3 外壳与生成页
    MainWindow / Mica / TitleBar / 三态主题 / DI 骨架     :m3a, after m2a, 5d
    生成页：节点侧栏 + 批量运维 + 订阅日志 + 添加弹窗      :m3b, after m3a, 6d
    生成页：策略组手风琴 + 链式 + 规则库/正文 + 保存/导入  :m3c, after m3b, 8d

    section M4 配置库与模板编辑器
    我的配置卡片 + SavedDocument 可视化编辑 + 历史回滚    :m4a, after m3c, 7d
    独立分流模板手风琴编辑器                             :m4b, after m4a, 4d

    section M5 设置与系统级集成
    完整 DNS 双模式 + 规则来源更新 + 抓取代理 + 局域网     :m5a, after m4b, 5d
    H.NotifyIcon 托盘 + 单实例 + 自启 + 备份恢复 + Mihomo  :m5b, after m5a, 5d

    section M6 验收、压测与发布
    100/1000 节点性能基准 + DPI/主题巡检 + 冒烟脚本改造   :m6a, after m5b, 5d
    Inno Setup 6 安装包 + CI 升级 + v1.1.0 覆盖升级验收   :m6b, after m6a, 4d
```

> 注：以上按 1 位全栈开发（Rust + C#）稳健节奏估算约 8–10 周；若 Rust 引擎与 WinUI 3 UI 视图由两位开发并行，在 M2 契约冻结后可压缩至 **5–6 周**（C# 侧可先用 Mock `IEngineClient` 并行雕琢 XAML 视图）。

---

## 2. 分阶段 WBS 任务拆解与完成定义（DoD）

### M0：工程基建与开发环境就绪（3–4 天）
**目标**：打通本地构建与 Visual Studio 调试链路，跑通最小「C# WinUI 3 调用 Rust `swiftsub_ffi.dll` 返回版本号」Hello World。

| 任务编号 | 任务内容 | 交付物 |
|---|---|---|
| M0-1 | 安装与验证开发环境（.NET 10 SDK、VS WinUI 工作负载、`uniffi-bindgen-cs v0.12.0+v0.32.0`、Inno Setup 6） | 本地环境校验通过 |
| M0-2 | 创建 `crates/swiftsub-engine` 与 `crates/swiftsub-ffi` 骨架并加入根 `Cargo.toml` workspace | `cargo check --workspace` 通过 |
| M0-3 | 创建 `windows/SwiftSub.slnx` 解决方案与 4 个 C# 工程（`SwiftSub.Native`、`SwiftSub.ViewModels`、`SwiftSub.WinUI`、`SwiftSub.Tests`） | `dotnet build` 通过 |
| M0-4 | 编写 `scripts/build-ffi.ps1` 与 MSBuild Pre-Build Target（支持 Debug 增量跳过、CI 强制校验） | 一键 F5 自动加载 `swiftsub_ffi.dll` |
| M0-5 | 验证最小 UniFFI 往返调用 + Visual Studio XAML Hot Reload + Live Visual Tree 可用性 | 冒烟测试录屏/日志确认 |

**M0 验收标准（DoD）**：在 Visual Studio 中按 F5 启动空壳 WinUI 3 窗口并显示 Rust 返回的 `swiftsub-core` 版本号；修改 XAML 文本可在 1 秒内热重载生效且不重编 Rust。

---

### M1：Rust 应用引擎抽离 — `swiftsub-engine`（10–12 天）
**目标**：将 `crates/swiftsub-app` 中的全部业务逻辑抽离至零 GPUI 依赖的 `crates/swiftsub-engine`，所有原应用测试迁移并 100% 通过。

| 任务编号 | 任务内容 | 交付物 |
|---|---|---|
| M1-1 | 无损迁入零耦合模块：`saved_document/`（含 763 行测试）、`rule_catalog.rs`、`qr.rs`、`labels.rs`、`ordering.rs`、`generation.rs`、`publication.rs`、`upgrades.rs` | 模块单测全绿 |
| M1-2 | 迁入系统辅助 `platform.rs`：`SingleInstanceGuard`、开机自启、`lan_firewall_command`、`detect_mihomo_binary`、`run_mihomo_check`、`open_clash_verge`、`resolve_data_dir` | Windows 单元测试全绿 |
| M1-3 | 抽离 `WorkspaceSession`：移除全部 `Entity<InputState>`/`Window`/`Context` 耦合，清理 10 个历史死字段，完整保留工作区草稿、10 步+ 撤销栈、规则正文缓存与覆写、DNS 表单↔YAML 互转 | 工作区回归测试全绿 |
| M1-4 | 抽离 `TemplateEditorSession`：独立模板编辑会话、内置组切换、按组规则增删改与环路校验 | 模板编辑回归测试全绿 |
| M1-5 | 抽离 `SavedConfigService` & `SavedEditorSession`：配置库增删改查、外部文件变更检测、损坏草稿保留与恢复、32 步 Undo/Redo、20 版本历史回滚、Token 轮换、多源同步冲突合并 | 保存配置事务测试全绿 |
| M1-6 | 抽离后台任务引擎：以纯 `std::thread` + `Condvar` 替代 GPUI `cx.spawn`，实现 500ms/2s/30s/60s 调度线程、最大并发 2 订阅抓取队列（含 150ms 合并与指数退避）、4 线程规则更新、Clash 拉取 15s 轮询、加密备份导入/导出 | 并发刷新与停机收敛测试全绿 |
| M1-7 | 构建无头 `EngineRuntime` 统一协调器与事件广播器（`EventSink` trait） | `swiftsub-engine` 覆盖原 `swiftsub-app` 全部 167+ 项业务测试，0 Clippy 警告 |

**M1 验收标准（DoD）**：`cargo test -p swiftsub-engine --locked` 全部通过；`cargo tree -p swiftsub-engine` 确认 **0 处依赖 `gpui`/`rfd`/`tray-icon`**；与原 `swiftsub-app` 共用同一份 `swiftsub.db` 互操作无异常。

---

### M2：FFI 桥接层与集成契约验证 — `swiftsub-ffi` + `SwiftSub.Native`（7–8 天）
**目标**：冻结 Rust ↔ C# 契约，生成强类型 C# 绑定，并通过 C# 真实调用 DLL 验证全业务流。

| 任务编号 | 任务内容 | 交付物 |
|---|---|---|
| M2-1 | 实现 `crates/swiftsub-ffi` 全部 DTO、错误枚举（`SwiftSubError`）、回调接口（`EngineEventListener`）及 `SwiftSubEngine` 六大域方法 | `swiftsub_ffi.dll` 编译成功 |
| M2-2 | 配置 `uniffi-bindgen-cs` 生成 `SwiftSubFfi.g.cs` 并封装 `IEngineClient` + `RustEngineClient` + `MockEngineClient` | `SwiftSub.Native` 编译 0 警告 |
| M2-3 | 编写 `SwiftSub.Native.Tests`（xUnit）集成测试：加载真实 `swiftsub_ffi.dll`，在隔离临时目录验证「启动 → 导入 100 节点 → 改组/加规则 → 保存配置 → 验证 HTTP 200 & ETag → 轮换 Token → 回滚历史 → 备份恢复 → 优雅停机」全链路 | C# 集成测试 100% 通过 |
| M2-4 | 压力与内存泄漏检测：连续 1,000 次 FFI 往返调用与回调推送，监测工作集内存与句柄数无泄漏 | 基准记录入档 |

**M2 验收标准（DoD）**：FFI 契约文档与实际生成签名 100% 对齐；C# 侧可零 UI 驱动所有 6 大业务域核心操作；崩溃/Panic 边界测试确认 Rust 异常正确映射为 C# `SwiftSubException` 而非进程闪退。

---

### M3：WinUI 3 外壳、主题体系与主「生成」工作台（16–19 天）
**目标**：完成高颜值原生 Windows 11 壳层与最高频的核心工作流（「导入节点 → 编排策略组/链式/规则 → 保存 → 导入到 Clash」）。

| 任务编号 | 任务内容 | 交付物 |
|---|---|---|
| M3-1 | 壳层与基础设施：自定义 `Program.Main`（命令行参数解析 + Rust 单实例锁）、`MainWindow`（`MicaBackdrop` + 原生 `TitleBar` + 最小尺寸约束）、三态主题资源字典、DI 容器、Toast `InfoBar` 队列、全局快捷键路由 | 基础壳层与主题切换可用 |
| M3-2 | 生成页顶部条 + 左侧可调节点侧栏（`GridSplitter` + 虚拟化 `ListView` 拖拽混排 + 悬停操作条 + 搜索 + 批量操作菜单） | 节点管理全功能对齐 |
| M3-3 | 节点相关弹窗：`AddSourceDialog`（实时格式检测 + 剪贴板 + YAML 提取）、`EditWorkspaceNodeDialog`、`BatchRenameDialog`、`SubscriptionLogsDialog`（流量进度条与到期告警）、`QrCodeDialog`（矢量 SVG 渲染与导出） | 5 个弹窗全部可用 |
| M3-4 | 可复用 `PolicyGroupAccordionCard` 控件：折叠摘要、拖拽排序、展开切换「节点 / 规则」、全选/反选/清空/成员拖拽、就地组参数表单、筛选组卡片 + `FilterGroupDialog`、系统目标卡片 | 策略组全交互对齐 |
| M3-5 | `ChainComposerPanel` 链式组装器（入口/出口/互换/校验告警/编辑回填）+ `WorkspaceRulePickerDialog`（129 条目录全浏览、跨组移入提示、自定义链接、手写规则）+ `RuleContentDialog`（只读搜索与编辑覆写） | 链式与规则全交互对齐 |
| M3-6 | 规则损坏修复条、`SaveConfigAsDialog`、按需 YAML/诊断预览弹窗、保存与 `导入到 Clash` 闭环验证、`Ctrl+Z` 撤销 | 生成页端到端闭环 |

**M3 验收标准（DoD）**：新用户可在 5 分钟内完成「添加节点 → 调整策略组/规则 → 保存 → 一键导入 Clash Verge」全流程；100 节点下交互响应 `< 100 ms`，深浅主题及 100%/150% DPI 无溢出。

---

### M4：我的配置库、独立可视化编辑器与独立模板编辑器（10–11 天）
**目标**：补齐「配置」页与「独立模板编辑器」全量体验，高度复用 M3 沉淀的自定义控件。

| 任务编号 | 任务内容 | 交付物 |
|---|---|---|
| M4-1 | `ConfigsLibraryPage`：配置卡片、类型/当前标签、局域网开关、导入 YAML、`ConfirmDeleteDialog`、`ConfigHistoryDialog`（20 版本回滚）、本机/局域网复制与二维码 | 配置库管理全功能对齐 |
| M4-2 | `SavedConfigEditorPage`：复用节点/策略组/链式控件，对接 `SavedEditorSession`（32 步 Undo/Redo）、外部文件变更与损坏草稿恢复横幅、`sing-box` 导出、`内核校验` | 独立配置可视化编辑对齐 |
| M4-3 | 保存配置专属弹窗：`SaveCopyDialog`、`EditSavedNodeDialog`、`SavedNodeImportDialog`（源同步）、`SavedRulePickerDialog`、`SavedRawYamlDialog` | 全部 17 个弹窗 100% 落地 |
| M4-4 | `TemplatesSettingsView` + `TemplateEditorView`：预设列表、导入当前/新建/复制/应用、手风琴策略组与按组内联规则管理、6 级 `Esc` 回退 | 独立模板编辑器全功能对齐 |

**M4 验收标准（DoD）**：普通 YAML 配置导入、修改、外部文件冲突检测、历史回滚（保持订阅 URL 不变）与独立模板编排全部实测通过。

---

### M5：设置页全量与 Windows 系统级深度集成（9–10 天）
**目标**：完成剩余全部设置分区与生产级 Windows 桌面驻留体验。

| 任务编号 | 任务内容 | 交付物 |
|---|---|---|
| M5-1 | `BasicDnsSettingsView`：混合端口、`allow-lan`、完整 DNS 表单 ↔ YAML 双模式无损切换与展开式高级 DNS/Hosts、全局测速设置 | 完整 DNS 双模式对齐 |
| M5-2 | `RuleSourcesSettingsView`：镜像选择、自定义基址、4 线程批量内置规则更新与缓存状态展示 | 规则源设置对齐 |
| M5-3 | `AppAndUpdateSettingsView`：应用行为（数据目录/外观/备份导出与 `BackupRestoreConfirmDialog`/Mihomo 内核选择）、网络抓取代理、本地与局域网服务（网卡下拉/固定端口/私网守卫/防火墙命令/Token 轮换）、GitHub 版本检查 | 设置页 4 分栏 100% 完整 |
| M5-4 | 桌面驻留集成：`H.NotifyIcon.WinUI` 托盘图标与右键菜单（打开/复制当前订阅/刷新全部/退出）、关闭到托盘 + Efficiency Mode、开机静默自启（`--background`）、单实例唤醒前置窗口 | 托盘与自启全链路验证 |

**M5 验收标准（DoD）**：关闭窗口隐藏到托盘后本地与局域网 HTTP 订阅持续 200 OK；重复双击图标秒级唤醒原窗口；备份导出/恢复重启后全部配置与历史完整复原。

---

### M6：性能压测、质量门禁、安装包与正式切换（8–9 天）
**目标**：达到商业级发布水准，安全完成 v1.1.0 → v2.0.0 升级交接。

| 任务编号 | 任务内容 | 交付物 |
|---|---|---|
| M6-1 | 适配 `scripts/validate-desktop-smoke.py` 与 `scripts/capture-previews.py` 指向新版 WinUI 3 `SwiftSub.exe`，全量跑通 100 节点启动/重启/HTTP/SQLite v4/拉取记录回归 | 冒烟测试与高分宣传截图就绪 |
| M6-2 | 视觉与性能终审：100/1000 节点交互延迟测量、冷启动耗时、空闲内存与托盘 Efficiency Mode 内存、100%/125%/150% DPI × 浅色/深色 × 1024×680/1180×760 矩阵检查 | 性能与视觉验收报告 |
| M6-3 | 升级 `installer/swiftsub.iss` 与 `.github/workflows/{validate,release}.yml`（Rust + .NET 10 双轨 CI + Mihomo `-t` + 桌面冒烟 + Inno Setup 打包） | 自动化发布流水线全绿 |
| M6-4 | **v1.1.0 → v2.0.0 实机覆盖安装验证**：在已含真实复杂数据的 v1.1.0 环境覆盖安装新版，验证配置/订阅/历史/自启/托盘无缝衔接 | 升级验收通过 |
| M6-5 | 归档旧 GPUI `crates/swiftsub-app`（打归档 Tag `v1.1.0-gpui-final` 后再决定移出默认构建），更新根 `README.md` 与 `docs/README.md` | 正式发布 v2.0.0 |

---

## 3. v1.1.0 全量功能对齐检查矩阵（Feature Parity Checklist）

开发及验收阶段逐项打勾，确保零遗漏：

| 分类 | 功能项 | 归属里程碑 | 验证方式 |
|---|---|---|---|
| **协议与导出** | 全协议解析（VLESS REALITY/XHTTP、Trojan、Hy2、TUIC v4/v5、SS/SSR/插件、VMess、AnyTLS、Snell、Hy1、Juicity、WG、SSH、HTTP/SOCKS） | M1 | Rust 单元测试 + Xray 回环 |
| **协议与导出** | 单节点分享链接导出 + 矢量二维码弹窗 + SVG 导出 | M1/M3 | C# 集成测试 + 实机扫码 |
| **协议与导出** | sing-box 1.11+ JSON 导出 + 本机 Mihomo `-t` 校验 | M1/M4/M5 | Rust 测试 + 真实 `mihomo -t` |
| **节点与订阅** | 统一添加弹窗（URL / 多行链接 / Base64 / YAML 提取）+ 剪贴板粘贴 | M3 | 端到端 UI 验证 |
| **节点与订阅** | 并发限流 2 刷新队列、150ms 合并、指数退避、304 缓存、流量进度与到期告警、刷新日志 | M1/M3 | Rust 并发测试 + UI 验证 |
| **节点与订阅** | 筛选节点批量启用/停用/反转、批量重命名（联动引用）、普通+链式混排拖拽 | M3 | ViewModel 单测 + 实机操作 |
| **分流与模板** | 策略组手风琴（默认启用全部节点、使用全部节点开关、全选/反选筛选、成员拖拽、组参数与测速覆写） | M3 | 实机操作 + Mihomo `-t` |
| **分流与模板** | 多跳链式代理（2–16 跳 / 入口↔出口互换）、筛选代理组、4 大规则源 129 条目录全浏览、MRS 解码与正文覆写 | M3 | 100 节点集成测试 |
| **分流与模板** | 独立分流模板编辑器（新建/复制预设/导入当前/按组编辑规则/应用并支持撤销） | M4 | 模板往返一致性测试 |
| **配置库** | 独立 `configs/<ID>.yaml` 原子保存、外部文件冲突保护、20 版本历史回滚（保留 URL）、轮换 Token | M1/M4 | `swiftsub-store` + C# 集成测试 |
| **配置库** | 已保存配置可视化编辑器（保留未知字段、32 步 Undo/Redo、来源同步合并、完整 YAML 弹窗） | M4 | `saved_document` + UI 验证 |
| **DNS 与网络** | 完整 DNS 表单/YAML 双模式 + Hosts、全局抓取代理（系统/直连/自定义 HTTP&SOCKS5） | M5 | 双模式往返 + Mihomo `-t` |
| **本地/LAN 分发** | 多线程 HTTP、ETag/304、HEAD、拉取状态持久化、固定端口、私网守卫、物理网卡异步评分、防火墙命令、Clash 一键导入验证 | M1/M5 | 桌面冒烟 + 手机局域网扫码 |
| **桌面与安全** | 数据目录隔离单实例互斥与唤醒、关闭到托盘 + 效率模式、开机静默自启、三态主题、SQLite 备份/加密导出与预览恢复、GitHub 更新检查 | M5/M6 | 实机重启 + 覆盖升级测试 |
