# SwiftSub 文档导航

## 现行参考文档

- [LINK_COMPATIBILITY.md](LINK_COMPATIBILITY.md)：各代理协议分享链接参数解析与 Mihomo 导出兼容说明（含 Xray / Mihomo 回环复核记录）。
- [ROUTING_TEMPLATES.md](ROUTING_TEMPLATES.md)：内置分流模板、规则源目录及策略组编排说明。
- [EXTENSIONS.md](EXTENSIONS.md)：高级扩展配置（DNS、自定义监听、链式代理与顶层扩展 YAML）说明。

## v2.0 架构与工程规范（WinUI 3 + Rust UniFFI 0.32）

- [winui3-refactor/README.md](winui3-refactor/README.md)：架构总览、工程红线与阅读导航。
- [winui3-refactor/01-ARCHITECTURE.md](winui3-refactor/01-ARCHITECTURE.md)：系统总体分层架构、`swiftsub-engine` 模块职责、线程模型与 SQLite v4 / `settings` 键值兼容规范。
- [winui3-refactor/02-ADR-TECH-DECISIONS.md](winui3-refactor/02-ADR-TECH-DECISIONS.md)：6 项核心架构决策（UniFFI 0.32、.NET 10 LTS + Windows App SDK 2.7、Unpackaged + Inno Setup 6、胖引擎瘦外壳、桌面集成与 VS 热重载策略）。
- [winui3-refactor/03-FFI-CONTRACT-SPEC.md](winui3-refactor/03-FFI-CONTRACT-SPEC.md)：`swiftsub-ffi` UniFFI 0.32 完整接口契约、异常体系、事件总线与六大业务域方法全集。
- [winui3-refactor/04-UI-UX-AND-XAML-DESIGN.md](winui3-refactor/04-UI-UX-AND-XAML-DESIGN.md)：WinUI 3 / Fluent Design 2 视觉体系、3 页面 + 4 设置子页 + 17 弹窗 XAML 映射、快捷键与拖拽规范。
- [winui3-refactor/05-DEVELOPMENT-ROADMAP.md](winui3-refactor/05-DEVELOPMENT-ROADMAP.md)：M0–M6 里程碑 WBS 开发计划、DoD 与 v1.1.0 全量功能对齐检查矩阵。
- [winui3-refactor/06-BUILD-CI-AND-TESTING.md](winui3-refactor/06-BUILD-CI-AND-TESTING.md)：混合目录规范、本地开发环境清单、MSBuild ↔ Cargo/UniFFI 联动、四层测试金字塔与安装包升级方案。
- [winui3-refactor/07-RISKS-AND-MIGRATION.md](winui3-refactor/07-RISKS-AND-MIGRATION.md)：12 项高危风险登记册与 v1.1.0 → v2.0.0 无损覆盖升级验证清单。

## 历史过程归档

- 原 v1.1.0 GPUI 实现（`crates/swiftsub-app`）已完整归档于 Git 标签 `v1.1.0-gpui-baseline` 与 `v1.1.0-gpui-final`。
- 开发演进过程中的阶段性方案、布局审核与早期版本验收记录已归档至 [`archive/`](archive/) 目录，仅供追溯历史决策使用；实际产品行为与数据目录约定以仓库根目录 [README.md](../README.md) 及当前源码为准。
