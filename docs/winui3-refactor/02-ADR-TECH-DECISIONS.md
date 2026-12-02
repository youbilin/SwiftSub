# 关键技术选型与架构决策记录（ADRs）

> 文档版本：v1.0 · 编写日期：2026-12-03  
> 适用范围：SwiftSub v2.0（C# WinUI 3 外壳 + Rust 核心引擎重构）

本文档记录本次重构在 FFI 互操作、前端框架、打包分发、职责边界与 Windows 系统集成上的核心架构决策，明确备选方案对比、决策理由及约束条件，避免开发过程中反复摇摆。

---

## ADR-001：Rust ↔ C# 互操作层采用 UniFFI（`uniffi 0.32` + `uniffi-bindgen-cs`）

### 背景
SwiftSub 的核心价值全部沉淀在现有 Rust 工作区中（`swiftsub-core`、`swiftsub-fetch`、`swiftsub-store`、`swiftsub-server` 以及原 `swiftsub-app` 中的 `saved_document`、`rule_catalog`、`qr`、后台刷新调度、配置发布引擎等）。重构前端为 C# WinUI 3 后，需要一条类型安全、高吞吐、低维护成本、支持异步回调与结构化错误的 FFI 通道，将 Rust 核心编译为 Windows 原生 `swiftsub_ffi.dll` 供 C# 调用。

### 候选方案对比

| 维度 | 方案 A：**UniFFI (`uniffi 0.32` + `uniffi-bindgen-cs`)**（采纳） | 方案 B：`cxx` + C++/CLI 或 C++/WinRT 桥接 | 方案 C：`csbindgen` + 手写 C ABI / JSON-RPC |
|---|---|---|---|
| **目标语言匹配度** | **直接生成 idiomatic C#**（PascalCase Record、`enum`、强类型异常、`SafeHandle`、`[LibraryImport]`） | `cxx` 仅支持 Rust ↔ C++；接 C# 需再写一层 C++/CLI 或 C++/WinRT 桥接，维护两套胶水代码 | 仅生成原始 `extern "C"` 函数签名，复杂嵌套结构与错误需全部手工编解码 |
| **类型与内存安全** | 自动生成 `FfiConverter`、零拷贝 UTF-8 字符串与 `&[u8]` 传参、对象引用计数自动释放 | Rust↔C++ 安全，但 C++↔C# 仍需手工管理封送与生命周期 | 需手写大量 `unsafe` 指针、`free_string`、`Box::into_raw` 防泄漏逻辑 |
| **异步与事件推送** | 原生支持 **Callback Interface**（Rust 后台线程主动通知 C# UI）与 `async` 接口 | 需手写函数指针回调 + GCHandle 固定，易出现卸载竞态 | 需手写回调注册表、手动 `GCHandle` 生命周期管理 |
| **构建链路复杂度** | `cargo build` + `uniffi-bindgen-cs` 单步生成 `.cs` + `.dll` | 需同时引入 MSVC C++ 编译器、C++/CLI 项目或 WinRT MIDL 编译链 | 较简单，仅需 `build.rs` 触发 `csbindgen` |
| **多端扩展性** | 同一套 Rust 接口未来可直接生成 Swift / Kotlin 绑定 | 强绑定 C++/Windows 生态 | 仅面向 C# |
| **生态成熟度（2026-12）** | `NordSecurity/uniffi-bindgen-cs v0.12.0+v0.32.0`（2026-11 发布），原生输出 .NET 8/10 `[LibraryImport]` | 成熟，但定位是 C++ 项目 | 成熟，但适合极少扁平 API 或游戏引擎高频数值调用 |

### 决策
**采纳方案 A：`uniffi = "0.32"`（Rust proc-macro 模式，无需手写冗长 `.udl` 文件）+ `uniffi-bindgen-cs v0.12.0+v0.32.0`**。

### 关键工程约束与补充策略
1. **版本严格锁定**：`Cargo.toml` 锁定 `uniffi = "=0.32.0"`，开发环境与 CI 锁定 `uniffi-bindgen-cs` tag `v0.12.0+v0.32.0`，利用 UniFFI 启动期 API Checksum 校验防止 DLL 与 C# 绑定版本漂移。
2. **粗粒度 Facade + 强类型 DTO**：不把 `swiftsub-core` 内部 100+ 细碎类型直接暴露到 FFI，而是由 `swiftsub-ffi` 提供统一的应用级门面对象 `SwiftSubEngine` 与面向视图的扁平 DTO（`#[derive(uniffi::Record)]` / `#[derive(uniffi::Enum)]`）。对于极深层、结构自由的扩展字段（如 `extra_yaml`、原始 DNS YAML 映射、诊断 JSON 追溯），直接以 `String` 文本透传，避免把任意动态 YAML AST 硬编码成 FFI 类型。
3. **禁止跨 FFI Panic**：所有暴露方法必须在 Rust 入口做防御性校验；对于 `Result<T, SwiftSubError>` 统一映射为 C# `SwiftSubException` 子类，绝不允许未捕获 panic 击穿 DLL 边界导致 CLR 崩溃。
4. **单线程安全回调**：Rust 侧通过 UniFFI Callback Interface 推送轻量事件（如 `EngineEvent::StateUpdated { domain, revision }`），C# 侧回调实现只负责把事件转发到 `DispatcherQueue.TryEnqueue(...)`，不在 Rust 后台线程里执行重型 UI 操作或反向重入锁。

---

## ADR-002：前端技术栈选型 — .NET 10 LTS + C# 14 + Windows App SDK 2.x (WinUI 3)

### 背景
需要为 SwiftSub 选择一套生命周期长、工具链成熟、Visual Studio 调试体验一流且贴合 Windows 11 原生美学的桌面 UI 技术栈。

### 决策

| 组件 | 选型 | 版本基线 | 决策依据 |
|---|---|---|---|
| **运行时与语言** | **.NET 10 LTS + C# 14** | `net10.0-windows10.0.19041.0` | .NET 8 / .NET 9 已于 2026 年 11 月结束官方支持；.NET 10 为最新 LTS（支持至 2028-11），性能、启动速度与 `[LibraryImport]` 生成代码最优 |
| **UI 框架** | **WinUI 3 (Windows App SDK)** | `Microsoft.WindowsAppSDK 2.7.x`（稳定通道） | Windows 官方主推现代原生 UI 框架，原生 `MicaBackdrop`、`TitleBar`、虚拟化 `ListView`、高 DPI 矢量字体与 Fluent 动效；最低兼容 Windows 10 1809+（建议目标 `10.0.19041.0` / Win10 2004+） |
| **MVVM 框架** | **CommunityToolkit.Mvvm** | `8.4.2+` | 微软官方推荐，源码生成器零反射开销；**强制采用 C# `partial` 属性**（`[ObservableProperty] public partial string Name { get; set; }`），彻底消除 WinRT/CsWinRT `MVVMTK0045` 兼容告警 |
| **扩展控件库** | **Windows Community Toolkit** | `8.2.x`（`SettingsControls`、`Sizers`、`Segmented`） | 提供 Windows 11 原生风格 `SettingsCard`/`SettingsExpander`、可拖拽分栏 `GridSplitter` 与分段选择器 `Segmented` |
| **依赖注入** | **Microsoft.Extensions.DependencyInjection** | `10.0.x` | 轻量、标准化的 ViewModel 与服务生命周期管理，便于单测注入 Mock Engine |
| **系统托盘** | **H.NotifyIcon.WinUI** | `2.4.1+` | 专为 WinUI 3 打造，支持 `.NET 10`、原生 `MenuFlyout` 托盘右键菜单、左键单击/双击唤醒与 Windows 11 **Efficiency Mode（效率模式）** 后台省电 |

### 后果与注意
- 所有 ViewModel 逻辑抽离到独立的 `SwiftSub.ViewModels` 类库（仅依赖 `CommunityToolkit.Mvvm` 与 `SwiftSub.Native` 抽象接口，不依赖 UI 线程控件），确保 90%+ 前端交互状态机可直接运行 `dotnet test`。
- 禁止在 XAML 中使用旧式反射 `{Binding}` 作为默认写法，**全量优先使用编译期强类型 `{x:Bind}`**，兼顾编译检查、性能与剪裁兼容性。

---

## ADR-003：分发与安装形态 — Unpackaged（非打包）+ Inno Setup 6

### 背景
SwiftSub v1.1.0 已通过 `installer/swiftsub.iss` 发布标准 Windows 安装包（`SwiftSub-v1.1.0-windows-x64-Setup.exe`），用户数据存储在 `%APPDATA%\SwiftSub`，支持便携模式（无 `.installed` 标记时可回退便携目录）以及 `HKCU\...\Run` 静默开机自启。

### 候选方案对比

| 维度 | 方案 A：**Unpackaged + Self-Contained + Inno Setup 6**（采纳） | 方案 B：MSIX Packaged（打包应用） | 方案 C：Unpackaged Framework-Dependent + 在线/内置运行时安装器 |
|---|---|---|---|
| **覆盖升级 v1.1.0** | **完美无缝覆盖**：复用相同 Inno Setup `AppId`，自动停止旧进程、替换文件、100% 保留 `%APPDATA%\SwiftSub` | 无法直接覆盖旧版 Inno Setup 安装，会导致系统同时存在新旧两个 SwiftSub | 可覆盖升级，但首次安装需额外触发 Windows App SDK Runtime 安装器 |
| **便携模式与隔离数据目录** | **100% 兼容**（`SWIFTSUB_DATA_DIR` 环境变量 + `.installed` 标记 + 桌面冒烟测试脚本） | MSIX 文件系统虚拟化会重定向 AppData，破坏现有目录约定与测试脚本 | 兼容 |
| **代码签名门槛** | 无强制要求（与现有 GitHub Release 流程一致） | MSIX 强制要求受信任证书签名，否则用户无法直接双击安装 | 无强制要求 |
| **安装包体积** | 启用 LZMA2/max 固实压缩后约 **45–65 MB**（含 .NET 10 精简运行时 + WinAppSDK + `swiftsub_ffi.dll`） | 较小（共享框架），但首次仍需下载依赖 | 安装包较小（~20 MB），但强依赖目标机预装运行时 |

### 决策
**采纳方案 A：`WindowsPackageType=None`（Unpackaged）+ `WindowsAppSDKSelfContained=true` + `SelfContained=true`（非 SingleFile，采用干净的目录展开布局配合 Inno Setup 6 LZMA2 固实压缩）**。

> **为什么不开启 `PublishSingleFile=true`？**  
> WinUI 3 的 `PublishSingleFile` 实际上会在每次冷启动/首次运行时把全部 DLL 解压到 `%TEMP%`，不仅拉长启动耗时，还可能触发杀毒软件误报；而本产品本身已通过 Inno Setup 6 安装到 `{autopf}\SwiftSub`，目录展开 + LZMA2 固实压缩既能拿到最优安装包体积，又能实现**零解压秒级冷启动**。

---

## ADR-004：架构职责边界 — 胖 Rust 引擎、瘦 C# 外壳（Thin UI / Fat Engine）

### 背景
在混合技术栈中，最致命的反模式是“业务逻辑一半写在 Rust、一半重写在 C#”，导致校验规则不一致、状态撕裂、测试翻倍。

### 职责划分铁律

| 领域 | 归属层 | 具体职责 |
|---|---|---|
| **协议解析 / 规范化 / 分享链接导出** | Rust (`swiftsub-core`) | 全协议 URI / Base64 / Clash YAML 解析、去重、地区识别、sing-box JSON 生成 |
| **分流生成 / 规则校验 / MRS 解码 / DNS** | Rust (`swiftsub-core`) | `generate_profile`、环路检测、`validate_rule_definitions`、`decode_mrs_payload`、`DnsOptions` |
| **可视化 YAML AST 编辑 (`saved_document`)** | Rust (`swiftsub-engine`) | 保留未知字段的 YAML AST 增删改查、引用联动、禁用快照、三方合并同步 |
| **规则目录、二维码 SVG、订阅抓取、HTTP 分发** | Rust (`swiftsub-engine` / `fetch` / `server`) | 4 大规则源目录、QR SVG 编码、HTTP 并发刷新队列、本地/局域网 `LocalServer`、网卡评分 |
| **持久化、事务、历史回滚、加密备份** | Rust (`swiftsub-store` / `swiftsub-engine`) | SQLite WAL、Schema v4、原子文件保存、20 版本历史、Argon2 + ChaCha20 加密备份 |
| **应用级业务状态机、撤销栈、草稿恢复** | Rust (`swiftsub-engine`) | 工作区草稿自动落盘、模板编辑会话、配置编辑撤销栈、`mihomo -t` 校验、GitHub 更新检查 |
| **UI 布局、XAML 视图、视觉主题、动画** | C# (`SwiftSub.WinUI`) | Mica 窗口、自定义 TitleBar、三态主题切换、拖拽交互视觉反馈、虚拟化列表展示 |
| **视图状态投影、表单输入缓冲、筛选防抖** | C# (`SwiftSub.ViewModels`) | 绑定属性、命令防重入、搜索防抖、模态弹窗控制、本地化文案、快捷键路由 |
| **纯窗口/Shell 交互** | C# (`SwiftSub.WinUI.Services`) | 托盘图标与菜单、窗口显隐/置顶、WinUI 剪贴板、`FileOpenPicker`/`FileSavePicker`、打开外部链接/目录 |

### 唯一例外说明
- **单实例互斥锁**：必须在进程入口最早阶段（甚至在加载 WinUI 窗口前）执行，且必须复用与 v1.1.0 完全一致的命名规则 `Local\SwiftSub-Instance-{sha256_prefix(canonical_data_dir)}` 和唤醒事件 `Local\SwiftSub-Wakeup-{key}`。实现方式：**由 Rust `swiftsub_ffi` 暴露 `acquire_single_instance(data_dir)` / `poll_wakeup()`**（或 C# 在 `Program.Main` 优先调用 Rust 函数），确保新旧版本之间也能 100% 互斥防双开！

---

## ADR-005：桌面系统集成规范（WinUI 3 特有陷阱规避）

1. **自定义 `Program.Main`**：在 `.csproj` 中配置 `DISABLE_XAML_GENERATED_MAIN`，手写 `Program.cs` 入口：
   - 先解析命令行参数（`--background`、`--page=...`、`--open-template=...`、`--settings-tab=...`）与 `SWIFTSUB_DATA_DIR`；
   - 立即通过 Rust `swiftsub_ffi` 获取单实例锁，若已有实例则发送唤醒事件并直接退出（< 20ms，不初始化 XAML 树、不碰 SQLite）；
   - 启动 `Microsoft.UI.Xaml.Application.Start(...)`。
2. **文件选择器 HWND 初始化**：WinUI 3 非打包应用中，`FileOpenPicker` / `FileSavePicker` / `FolderPicker` 必须调用 `WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd)`，统一封装在 `IFileDialogService` 中避免 `COMException`。
3. **系统托盘与关闭拦截**：监听 `AppWindow.Closing`，当 `close_to_tray == true` 且非显式退出时设置 `args.Cancel = true` 并调用 `WindowExtensions.Hide(enableEfficiencyMode: true)`，保持 Rust `LocalServer` 与后台定时刷新持续在线；点击托盘或收到唤醒事件时恢复窗口并退出效率模式。
4. **Clash Verge 协议唤醒**：沿用 Rust 侧已验证的 `clash://install-config?name=<encoded>&url=<encoded>` 构造逻辑（名称前置、嵌套 URL 置尾，兼容 `clash-verge://`），确保与 Clash Verge Rev 解析规则完全一致。

---

## ADR-006：Visual Studio 实时预览与热重载开发体验保障

### 澄清与现实约束
- 与传统 WPF 不同，**WinUI 3 在 Visual Studio 中不提供静态设计期 XAML 画布（Static Designer）**；其官方商业级所见即所得体验来自运行期的 **XAML Hot Reload + Live Visual Tree + Live Property Explorer + C# Hot Reload**。
- 为最大化开发效率并避免每次调 UI 样式都要等待 Rust 重编译，建立两项工程保障：
  1. **增量条件构建**：MSBuild Pre-Build Target 仅在检测到 `swiftsub_ffi.dll` 缺失或显式开启 `RebuildRust=true` 时触发 Cargo 编译；日常修改 XAML/C# 保持 **秒级 F5 启动 + 毫秒级 XAML Hot Reload**。
  2. **Debug 设计态预览模式（`--design-demo`）**：内置一套固定种子数据（复用 `crates/swiftsub-app/assets/demo.yaml` 与 2 份示例配置、2 份模板），开发者一键 F5 即可在隔离临时目录里直接看到完整的满数据界面，配合 VS XAML Hot Reload 实时微调布局、边距、圆角与深浅配色，零污染真实本地数据库。
