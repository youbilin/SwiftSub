# 风险登记册、兼容性保障与平滑迁移方案

> 文档版本：v1.0 · 编写日期：2026-12-03  
> 适用范围：SwiftSub v1.1.0（GPUI）→ v2.0.0（WinUI 3 + Rust 核心 DLL）全周期风险管控

---

## 1. 关键工程风险登记册（Risk Register）

| 编号 | 风险描述 | 概率 | 影响 | 缓解措施与应急预案 |
|---|---|---|---|---|
| **R-01** | **跨 FFI 回调死锁或跨线程操作 WinUI 控件崩溃**（Rust 后台线程持锁触发 Callback，C# 回调线程直接修改 `ObservableCollection` 或反调 Rust） | 高 | 极高 | ① Rust 触发 `EngineEventListener::on_event` 前必须释放全部内部锁；② C# 监听实现只调用 `DispatcherQueue.TryEnqueue(...)` 异步入队后立即返回；③ M2 集成测试专门加入多线程并发压力测试。 |
| **R-02** | **Rust Panic 击穿 `extern "C"` FFI 边界导致进程静默闪退** | 中 | 极高 | ① 全工作区开启严格 Clippy 禁止随意 `unwrap`；② `swiftsub-ffi` 顶层入口使用防御性结果映射 + `catch_unwind` 兜底转换为 `SwiftSubError::Internal`；③ 崩溃前已保存草稿可通过 2s 刷盘机制自动恢复。 |
| **R-03** | **`uniffi` 与 `uniffi-bindgen-cs` 版本不匹配导致 API Checksum 启动报错** | 中 | 高 | 锁定 `uniffi = "=0.32.0"` 与 `uniffi-bindgen-cs` tag `v0.12.0+v0.32.0`；由唯一脚本 `scripts/build-ffi.ps1` 同时产出 `.dll` 与 `.g.cs`；CI 中 `SwiftSub.Tests` 直接加载真 DLL 校验 Checksum。 |
| **R-04** | **WinUI 3 Unpackaged 自包含发布包体积膨胀**（可能超过 100 MB 裸体积） | 高 | 中 | ① 启用 Inno Setup 6 `lzma2/max` 固实压缩，可将 130 MB 裸目录压至 ~45–60 MB 安装包；② 剔除不需要的卫星本地化语言资源目录（仅保留 `zh-CN` / `en-US`）；③ `swiftsub_ffi.dll` 启用 `lto = "thin"` + `strip = true`；④ 后续可按需评估 .NET Partial Trimming。 |
| **R-05** | **Visual Studio XAML Hot Reload 因重编 Rust 而失效或卡顿** | 中 | 中 | `SwiftSub.Native.csproj` 默认在 `swiftsub_ffi.dll` 已存在时跳过 Cargo 构建，日常调 XAML 零耗时；同时提供 `--demo` 隔离种子数据，方便 F5 直接调样式。 |
| **R-06** | **WinUI 3 非打包应用调用 `FileOpenPicker` / `FileSavePicker` 抛 `COMException`** | 高 | 中 | 严格通过统一 `IFileDialogService` 封装，在调用 `PickSingleFileAsync()` 前强制执行 `WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd)`，禁止在 ViewModel 中裸调 Picker。 |
| **R-07** | **大节点列表（500–1,000 节点）`ObservableCollection` 频繁全量 Reset 导致 UI 卡顿** | 中 | 中 | ① 使用增量 Diff 同步集合（或替换绑定的只读投影集合 + 虚拟化 `ListView`）；② 搜索框加 120ms 防抖；③ 策略组折叠时仅传输 `PolicyGroupSummaryDto`，展开再按需加载成员详情。 |
| **R-08** | **原生 DLL 搜索路径安全（DLL 劫持风险）与缺少 VC++ 运行库** | 低 | 高 | ① `SwiftSub.Native` 使用 `[DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory)]` 仅从程序安装目录加载 `swiftsub_ffi.dll`；② Rust 编译配置检查是否需随包或在 Inno Setup 提示 VC++ Redistributable（Windows App SDK 同样依赖 VCRuntime，安装包可内置检测）。 |
| **R-09** | **新旧版本（v1.1.0 GPUI 与 v2.0.0 WinUI 3）并存误双开导致 SQLite 锁争用或端口冲突** | 中 | 高 | 复用与 v1.1.0 **逐字符一致**的命名互斥锁 `Local\SwiftSub-Instance-{sha256_prefix}` 与唤醒事件 `Local\SwiftSub-Wakeup-{key}`，并在 `Program.Main` 入口最早期（加载 WinUI 之前）执行，确保跨版本也绝对单实例互斥。 |
| **R-10** | **原 `swiftsub-app` 业务逻辑抽离过程中遗漏隐式边界行为**（如 v1.1.0 修复的：删除手动节点后重加订阅恢复、禁用规则改目标、保留无 Userinfo 头时的旧流量、防删除引用形成自环） | 中 | 高 | M1 抽离阶段将原 `crates/swiftsub-app` 全部现有单元测试一字不漏迁移到 `crates/swiftsub-engine`，并在 M6 使用 `05-DEVELOPMENT-ROADMAP.md` 中的 Feature Parity Checklist 逐项实测核销。 |
| **R-11** | **Windows 10（1809–22H2）不支持 Windows 11 Mica 材质与圆角** | 低 | 低 | Windows App SDK `<MicaBackdrop />` 在 Windows 10 上会自动平滑降级为纯色背景，但需在 Win10 虚拟机或降级模式下检查 `ThemeResources.xaml` 中的卡片不透明度，确保浅色/深色模式下文本对比度均满足 WCAG AA（≥ 4.5:1）。 |
| **R-12** | **系统托盘 `H.NotifyIcon.WinUI` 在 Explorer 重启或安装覆盖后残留幽灵图标** | 低 | 中 | 在 `App.OnExit` / `MainWindow.Closed` 及 `AppDomain.CurrentDomain.ProcessExit` 显式调用 `TaskbarIcon.Dispose()`；使用稳定 GUID 标识托盘图标防止任务栏重复沉淀条目。 |

---

## 2. v1.1.0 → v2.0.0 老用户无缝升级与兼容性验证清单

在正式发布 v2.0.0 前，必须使用一份**真实复杂状态的 v1.1.0 数据目录**（含：多远程订阅 + 手动节点 + 重命名/停用覆盖 + 链式代理 + 筛选组 + 自定义模板 + 3 份独立 `configs/<UUID>.yaml` 含历史版本 + 局域网固定端口 + 抓取代理 + 开机自启 + 未提交草稿）执行以下全项迁移验收：

1. **安装覆盖**：在 v1.1.0 托盘运行状态下双击 `SwiftSub-v2.0.0-windows-x64-Setup.exe` → 安装器自动优雅关闭旧 `swiftsub.exe` → 覆盖安装到同一目录 → 系统“应用和功能”中只存在 1 个 SwiftSub 条目。
2. **首次启动与数据保留**：
   - `%APPDATA%\SwiftSub\swiftsub.db`（Schema v4）零报错打开，无任何数据重置或丢失。
   - 所有节点别名、启用状态、删除记录、混排顺序与 v1.1.0 完全一致。
   - 所有 `configs/<UUID>.yaml` 文件哈希与原文件逐字节一致，且 `http://127.0.0.1:<原端口>/sub/<原UUID>/<原UUID>.yaml` 返回 **HTTP 200** 且 ETag 不变（Clash Verge 侧无需重新导入订阅！）。
   - 20 版本历史记录完整可见，任选一条旧版本可成功回滚。
3. **设置与驻留延续**：
   - 原固定监听端口、局域网开关、私网限制、抓取代理、主题模式、关闭到托盘开关全部自动读取生效。
   - 原注册表自启项 `"<install_dir>\swiftsub.exe" --background` 直接兼容，重启登录可静默进入托盘。
4. **回滚预案（安全兜底）**：
   - 由于 SQLite Schema 保持 v4 且所有新增纯 UI 键使用独立 `ui_*` 前缀，**老用户即使降级重装 v1.1.0 安装包，仍可直接读取 `swiftsub.db` 与 `configs/*.yaml` 正常工作**，实现真正的双向零风险迁移！

---

## 3. 正式开发启动前的 Ready-to-Code 核对项

在编写第一行重构代码（进入 M0）前，请确认以下 5 项前置准备全部就绪：

- [ ] 确认已审阅并认可 [02-ADR-TECH-DECISIONS.md](02-ADR-TECH-DECISIONS.md) 中的 6 项技术决策（尤其是 **UniFFI 0.32 替代 cxx**、**.NET 10 LTS + Windows App SDK 2.x** 与 **Unpackaged + Inno Setup 6**）。
- [ ] 本地开发机完成 [06-BUILD-CI-AND-TESTING.md](06-BUILD-CI-AND-TESTING.md) 第 2 节工具链安装（Visual Studio WinUI/C++ 工作负载、.NET 10 SDK、`uniffi-bindgen-cs v0.12.0+v0.32.0`）。
- [ ] 在 Git 中为当前稳定版打基线保护标签（如 `v1.1.0-gpui-baseline`），并切出独立重构分支（如 `feat/winui3-refactor`）。
- [ ] 冻结 `crates/swiftsub-core`、`swiftsub-fetch`、`swiftsub-store`、`swiftsub-server` 的非必要破坏性改动，确保 M1 引擎抽离期间底层契约稳定。
- [ ] 启动 **M0：工程基建与最小 UniFFI ↔ WinUI 3 链路验证**。
