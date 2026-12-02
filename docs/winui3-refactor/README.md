# SwiftSub WinUI 3 重构开发前技术文档集

> 基线版本：SwiftSub v1.1.0（Rust + GPUI 0.9.1）  
> 目标版本：SwiftSub v2.0.0（**C# WinUI 3 外壳 + Rust 核心引擎 DLL**）  
> 编写日期：2026-12-03

---

## 1. 为什么采用「C# WinUI 3 + Rust 核心引擎」商业级混合架构？

SwiftSub v1.1.0 已经在 Rust 侧沉淀了经过真实 Mihomo v1.19.34 `-t` 与 Xray v26.11.9 回环测试验证的核心能力（全协议解析、策略组与规则引擎、MRS 二进制解码、保留未知字段的 YAML AST 编辑器、高并发本地/局域网 HTTP 分发、Windows 物理网卡评分、SQLite 事务与 20 版本历史回滚）。

但原前端采用的 `gpui-kit = "=0.9.1"` 属于 pre-1.0 生态，存在以下工程瓶颈：
1. **UI 研发效率受限**：缺少可视化工具链与热重载，大量手写布局/表单/输入状态（82 个 `InputState`/`TextareaState` 实体）与业务逻辑混杂在 `crates/swiftsub-app/`（超 22,000 行代码）。
2. **原生 Windows 体验短板**：系统 IME 输入法兼容、高 DPI 字体微调、原生 Mica 材质、虚拟化拖拽排序、辅助功能（UI Automation）与 Windows 11 控件体系维护成本高。
3. **测试解耦不足**：应用状态机强绑定 `gpui_kit::Window` / `Context<Self>`，难以做无头端到端业务回归。

**商业级最优解**：
- **前端外壳（C# 14 / .NET 10 LTS / WinUI 3 / XAML）**：专注原生 Windows 11 视觉体验（Mica、原生 `TitleBar`、Fluent 动效、虚拟化列表、标准控件与 Visual Studio XAML Hot Reload + Live Visual Tree）。
- **核心引擎（Rust `swiftsub-engine` + `swiftsub-ffi` → `swiftsub_ffi.dll`）**：将所有协议解析、规则生成、YAML AST、SQLite 存储、HTTP 订阅抓取与分发、加密备份、Mihomo `-t` 校验全部收敛在纯 Rust 库中，通过 **UniFFI 0.32（`uniffi-bindgen-cs`）** 编译为原生 `.dll` 与强类型 C# `[LibraryImport]` 绑定供前端调用。

---

## 2. 不可违背的工程红线（Invariants）

在整个重构周期中，以下六条原则具有最高优先级：

1. **零数据破坏与 100% 向后兼容**：完全复用 `%APPDATA%\SwiftSub` 目录、`swiftsub.db`（Schema v4）、全部 `settings` 键值、独立 `configs/<UUID>.yaml` 文件以及单实例互斥锁名 `Local\SwiftSub-Instance-{key}`。v1.1.0 老用户覆盖安装 v2.0.0 后，所有订阅、节点编辑、保存配置、历史版本、模板、局域网设置无缝延续。
2. **零云端 · 零遥测**：维持纯本地架构，不引入任何远程分析、崩溃上传或第三方在线转换服务。
3. **胖引擎、瘦外壳（Thin UI / Fat Rust Engine）**：不在 C# 中重写任何协议解析、YAML 序列化、规则校验、DNS 合并或 SQLite 读写逻辑；C# 仅负责视图展示、输入交互缓冲、快捷键路由与 Windows Shell 集成。
4. **旧版并行保活**：重构全过程保留原有 `crates/swiftsub-app`（GPUI 版）可独立编译运行，直至 M6 全量验收通过后再归档移除，确保任何时候都能对照参考与安全回退。
5. **100% 功能对齐（Feature Parity）**：覆盖 v1.1.0 全部 3 个一级页面、4 个设置子页、17 个模态弹窗、快捷键与拖拽排序交互，同时借重构契机清理历史遗留的 10 个死输入状态，提升交互一致性。
6. **核心性能与质量门禁不降级**：100 节点配置生成保持 `< 2 ms`（Rust 核心）、常用界面点击响应 `< 100 ms`、全部 Rust 单元/集成测试 + Mihomo `-t` 校验 + C# FFI/ViewModel 单元测试 + 桌面启动重启冒烟测试全绿方可合入。

---

## 3. 文档目录与阅读顺序

| 序号 | 文档 | 核心内容 | 建议读者 |
|---|---|---|---|
| 01 | [01-ARCHITECTURE.md](01-ARCHITECTURE.md) | 总体分层架构、`swiftsub-app` 逐文件抽离清单、并发与线程模型、SQLite Schema v4 与 55+ `settings` 键值兼容规范 | 全体成员（必读） |
| 02 | [02-ADR-TECH-DECISIONS.md](02-ADR-TECH-DECISIONS.md) | 6 项核心架构决策（UniFFI vs cxx vs csbindgen、.NET 10 + WinAppSDK 2.x、Unpackaged + Inno Setup 6、职责边界、桌面集成与 VS Hot Reload 工作流） | 架构师 / 技术负责人 |
| 03 | [03-FFI-CONTRACT-SPEC.md](03-FFI-CONTRACT-SPEC.md) | `swiftsub-ffi` UniFFI 0.32 完整接口契约：对象生命周期、异常体系、Callback 事件总线、6 大业务域 DTO 与方法全集 | Rust & C# 联调必读 |
| 04 | [04-UI-UX-AND-XAML-DESIGN.md](04-UI-UX-AND-XAML-DESIGN.md) | Fluent Design 2 视觉体系、三态主题色板、3 页面 + 4 设置子页 + 17 弹窗 XAML 组件映射、快捷键路由与拖拽排序规范 | WinUI 3 前端开发 |
| 05 | [05-DEVELOPMENT-ROADMAP.md](05-DEVELOPMENT-ROADMAP.md) | M0–M6 里程碑排期、WBS 任务拆解、交付物与 DoD、v1.1.0 全量功能对齐检查矩阵（Feature Parity Checklist） | 项目管理 / 全体成员 |
| 06 | [06-BUILD-CI-AND-TESTING.md](06-BUILD-CI-AND-TESTING.md) | 仓库目录结构、本地开发环境配置（含现状差量）、MSBuild ↔ Cargo/UniFFI 自动构建配置、四层测试金字塔、CI/CD 与 Inno Setup 6 升级方案 | 开发 / 测试 / DevOps |
| 07 | [07-RISKS-AND-MIGRATION.md](07-RISKS-AND-MIGRATION.md) | 12 项高危技术风险登记册及缓解预案、v1.1.0 → v2.0.0 平滑覆盖升级验证与回滚预案 | 架构师 / QA / 发布负责人 |

---

## 4. 关键现状数据速览（基于 v1.1.0 源码盘点）

- **Rust 现有 4 个可零破坏复用基础 Crate**：`swiftsub-core`、`swiftsub-fetch`、`swiftsub-store`、`swiftsub-server`。
- **原 `swiftsub-app` 内可直接零改动抽离的纯 Rust 核心**：
  - `saved_document/`（1,971 行实现 + 763 行测试）：0 GPUI 依赖
  - `rule_catalog.rs`（1,012 行，4 大规则源 71 条扩展规则 + 58 条内置）：0 GPUI 依赖
  - `qr.rs`（74 行，纯 Rust 二维码 SVG/Run 编码）：0 GPUI 依赖
  - `publication.rs`、`generation.rs`、`ordering.rs`、备份恢复/校验、Mihomo `-t` 执行与单实例互斥锁：可直接解耦抽离
- **原 `swiftsub-app` 需解耦迁出 GPUI 依赖的业务状态**：约 11,000 行应用状态机、工作区草稿、模板编辑器引擎、保存配置生命周期与刷新调度器。
- **原 `swiftsub-app` 需由 C# WinUI 3 重建的纯展示层**：`src/ui/`（约 8,600 行）+ `desktop.rs` 托盘窗口隐藏逻辑 + 82 个表单输入状态（清理 10 个历史死字段后精简为 ~72 个强类型 `[ObservableProperty]`）。
