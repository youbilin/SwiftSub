<div align="center">

<img src="assets/swiftsub.svg" width="96" height="96" alt="SwiftSub Logo" />

# SwiftSub

**Local-First Clash / Mihomo & sing-box Subscription Studio and LAN Distribution Server**

*原生 Windows 11 WinUI 3 外壳 + Rust 核心引擎 DLL（UniFFI 0.32） · 纯本地零云端托管 · 全协议 Mihomo 精准转换 · 策略组级模板编排 · 局域网多设备扫码订阅*

[![Release](https://img.shields.io/github/v/release/youbilin/SwiftSub?style=flat-square&color=3B6EF5&label=Release)](https://github.com/youbilin/SwiftSub/releases/latest)
[![Validate Windows](https://img.shields.io/github/actions/workflow/status/youbilin/SwiftSub/validate.yml?branch=main&style=flat-square&label=CI%20%2F%20Mihomo%20Validation)](https://github.com/youbilin/SwiftSub/actions/workflows/validate.yml)
[![Rust](https://img.shields.io/badge/Core-Rust%201.99%20%2B%20UniFFI%200.32-orange?style=flat-square&logo=rust)](rust-toolchain.toml)
[![WinUI 3](https://img.shields.io/badge/UI-.NET%2010%20%2B%20WinUI%203-0078D6?style=flat-square&logo=windows)](windows/SwiftSub.slnx)
[![License](https://img.shields.io/badge/License-Apache--2.0-22C55E?style=flat-square)](LICENSE)

[**下载 Windows 安装包 (v2.0.0)**](https://github.com/youbilin/SwiftSub/releases/latest) · [**界面预览**](#-界面预览) · [**核心优势**](#-为什么选择-swiftsub) · [**协议矩阵**](#-核心功能) · [**局域网分发**](#-3-本机与局域网订阅分发) · [**开发构建**](#-工程架构与开发构建)

</div>

---

## 简介

**SwiftSub v2.0** 是面向 **Clash Verge / Mihomo** 与 **sing-box** 用户的原生 Windows 桌面端订阅转换、可视化分流编排与局域网分发工作台。

v2.0 采用 **「C# WinUI 3（Fluent Design 2 / Mica）薄外壳 + Rust 胖核心引擎 DLL（UniFFI 0.32）」** 混合架构：全部协议解析、规则校验、YAML AST 编辑、SQLite 事务与高并发 HTTP 分发均留在原生 Rust 引擎（`swiftsub_ffi.dll`）中运行，前端采用 `.NET 10 LTS` + `Windows App SDK 2.7` 提供丝滑的原生 Windows 11 视觉体验、虚拟化长列表、拖拽排序与系统托盘效率模式（Efficiency Mode）。

导入机场订阅链接、多行节点分享链接、Base64 订阅或已有 Clash YAML 后，即可在原生图形界面中完成**节点批量运维、链式代理组装、策略组与按组规则编排、多源规则目录管理及完整 DNS 配置**；保存后自动通过内置高并发 HTTP 服务发布为**固定本机与局域网订阅地址**，支持 Clash 一键导入与手机/平板/软路由扫码订阅。

> **零云端 · 零泄露 · v1.1.0 无损升级**：所有订阅凭据、节点信息、SQLite v4 数据库与独立 `configs/<UUID>.yaml` 配置完全存储在本地 `%APPDATA%\SwiftSub` 目录，**不经过任何第三方转换后端、无账号、无遥测**。v1.1.0 老用户覆盖安装 v2.0.0 安装包后，所有订阅、配置哈希、HTTP ETag、20 版本历史与自启配置均 100% 无损保留。

---

## 界面预览

<table>
  <tr>
    <td width="50%">
      <a href="docs/assets/preview-generator.png">
        <img src="docs/assets/preview-generator.png" alt="主工作台 — 节点管理与策略组编排" />
      </a>
      <br />
      <sub><strong>主工作台</strong> — 多协议虚拟化节点侧栏、批量运维、链式代理与实时策略组/规则编排</sub>
    </td>
    <td width="50%">
      <a href="docs/assets/preview-templates.png">
        <img src="docs/assets/preview-templates.png" alt="独立分流模板编辑器" />
      </a>
      <br />
      <sub><strong>独立分流模板编辑器</strong> — 极简手风琴策略组，组内直接管理规则集、链接与手写规则</sub>
    </td>
  </tr>
  <tr>
    <td width="50%">
      <a href="docs/assets/preview-configs.png">
        <img src="docs/assets/preview-configs.png" alt="我的配置库与局域网分发" />
      </a>
      <br />
      <sub><strong>我的配置库</strong> — 独立 YAML 持久化、32 步撤销重做、20 版本历史回滚与局域网扫码分发</sub>
    </td>
    <td width="50%">
      <a href="docs/assets/preview-settings.png">
        <img src="docs/assets/preview-settings.png" alt="应用行为、抓取代理与局域网服务设置" />
      </a>
      <br />
      <sub><strong>系统与服务设置</strong> — 跟随系统三态外观、DNS 双模式、抓取代理、固定端口、加密备份与托盘保活</sub>
    </td>
  </tr>
</table>

---

## 为什么选择 SwiftSub

| 维度 | 在线订阅转换服务 | 手工维护 Clash YAML | **SwiftSub v2.0** |
|---|---|---|---|
| **节点隐私与安全** | 订阅链接与密钥需上传第三方服务器 | 本地可控 | **100% 本地解析与托管，私网访问拦截，加密备份，零外泄** |
| **最新协议参数准确性** | 后端更新滞后，易漏参或导错字段 | 手写易拼错、难排查 | **深度对齐 Mihomo Schema，覆盖 REALITY / XHTTP / Hy2 / TUIC / ECH** |
| **模板与规则复用** | 参数拼接繁琐，无法精细调整 | 跨配置复制易断引用 | **独立模板编辑器支持按策略组增删改规则 + 4 大规则源目录 + 环路校验** |
| **多设备订阅分发** | 依赖外网服务稳定性 | 需手动传文件 | **内置多线程 HTTP 服务，智能跳过 TUN/虚拟网卡，矢量二维码扫码导入** |
| **原生桌面体验** | 依赖浏览器 / 远端服务 | 需搭配外部编辑器 | **WinUI 3 + Mica 原生质感 + Rust 引擎（千节点检索 < 3ms），托盘效率模式常驻** |

---

## 工作流一览

```mermaid
flowchart LR
    A["订阅链接 / 节点链接<br/>Base64 / Clash YAML"] --> B["swiftsub-core<br/>协议解析 · 去重 · 校验"]
    B --> C["WinUI 3 + MVVM 工作台<br/>节点 · 链式 · 策略组 · 模板 · DNS"]
    C <-->|UniFFI 0.32| D["swiftsub-engine / swiftsub_ffi.dll<br/>无头应用引擎 · 并发刷新 · 事务持久化"]
    D --> E["本地存储 %APPDATA%/SwiftSub<br/>swiftsub.db (v4) & configs/*.yaml"]
    D --> F["swiftsub-server<br/>127.0.0.1 & 0.0.0.0 (LAN)<br/>ETag / 304 / 智能网卡识别"]
    F --> G["本机 Clash Verge<br/>clash:// 一键导入"]
    F --> H["局域网设备<br/>高清 SVG 扫码订阅"]
```

---

## 核心功能

### 1. 协议解析与导出支持

SwiftSub 对常见分享链接与 Mihomo Schema 逐项对齐，自动处理 IPv6 地址方括号与字段类型规范化，避免静默丢参：

| 协议 | 支持的分享格式与导出字段 |
|---|---|
| **VLESS** | `REALITY`（`pbk`/`publicKey`、`sid`、`support-x25519mlkem768` 默认开启、显式拦截未支持的 `pqv` 防降级）、`flow`、`encryption`、`packet-encoding`、`XHTTP / SplitHTTP`（`mode`、`extra` / `xmux`）、`WS`（`?ed=` 自动拆分 `max-early-data`）、`HTTPUpgrade`、`gRPC`、`H2`、`HTTP`、`ECH`、`TFO` |
| **Trojan** | 严格输出 Mihomo 规范的 `sni` 字段、完整保留含冒号密码、Trojan `REALITY`、`WS / gRPC / HTTP / H2 / XHTTP`、`alpn`、`client-fingerprint`、`ECH`、`TFO` |
| **Hysteria2** | 兼容 `hy2://` 与 `hysteria2://`、`sni`、自动过滤非法 `obfs=none`、`obfs-password`、纯数字 `up/down` 自动补全 `Mbps`、`ports`/`mport`、`hop-interval`、`cwnd`、`pinSHA256`/`fingerprint`、`alpn`、`ECH`、`TFO` |
| **TUIC** | TUIC v5（`uuid:password`）与 v4（`token`）、`congestion-controller`、`udp-relay-mode`、`sni`、`disable-sni`、`reduce-rtt`、`heartbeat-interval`、`request-timeout`、`alpn`、`client-fingerprint`、`ECH`、`TFO` |
| **Shadowsocks / SSR** | SIP002 & Legacy Base64、`obfs`、`v2ray-plugin`（布尔型 `mux`、`skip-cert-verify`、`fingerprint`）、`shadow-tls`、`restls`、`udp-over-tcp`（`uot`）、`TFO`；SSR 完整协议与混淆参数 |
| **VMess** | 标准 V2RayN JSON 与 Shadowrocket URI、`WS`（含 `?ed=`）、`gRPC`、`H2`、`HTTP`、`XHTTP`、`packet-encoding`、`ECH`、`TFO` |
| **多格式与扩展协议** | `AnyTLS`、`Snell`（v1–v3）、`Hysteria`（v1）、`Juicity`、`WireGuard`（`wg://`）、`SSH`、`HTTP / HTTPS`、`SOCKS4 / SOCKS5`；支持反向导出**单节点分享链接 / 矢量二维码**与 **sing-box 1.11+ JSON**；导入 Clash YAML 原样保留 `mieru`、`masque`、`direct`、`dns`、`reject` 及未知扩展字段 |

### 2. 独立分流模板、批量运维与本地内核预检

- **极简独立模板编辑器**（**设置 → 模板**）：模板与具体节点解耦。支持一键新建、复制内置预设（精简 / 标准 / 完整）或从当前生成页导入；所有策略组以手风琴卡片呈现，点击任意策略组即可直接启停、编辑或新增该组名下的规则集与手写规则。
- **多源规则目录**：内置 MetaCubeX、blackmatrix7、Loyalsoldier、ACL4SSR 129 条常用规则目录，支持 `.mrs` / `.yaml` / `.txt` 正文查看、检索与本地覆写。
- **批量节点运维与分享**：虚拟化节点侧栏支持普通节点与链式节点混排拖拽、筛选节点批量启停/反转与批量重命名（自动联动策略组与规则引用）；悬停任意节点即可复制分享链接或弹出高清矢量二维码（支持导出 SVG）；内置订阅流量进度、临近到期告警与刷新日志面板。
- **独立配置可视化编辑器与历史回滚**：对任意导入的外部 YAML 配置提供 32 步 Undo/Redo、外部文件修改冲突检测、损坏草稿保护、20 版本历史回滚（不改订阅地址）与本机 Mihomo `-t` 校验。
- **完整 DNS 与网络抓取代理**：表单 / YAML 双模式无损管理 Mihomo `dns`、`hosts` 与测速参数；支持配置全局抓取代理（跟随系统 / 直连 / 自定义 HTTP & SOCKS5 代理）。

### 3. 本机与局域网订阅分发

- **独立持久化订阅 & 高并发服务**：每份配置拥有固定 ID、独立 YAML 文件与订阅地址，内置多线程 HTTP 服务，支持 `ETag` / `If-None-Match`（HTTP 304）、`HEAD` 探测、拉取追踪与一键**重置订阅地址（轮换 Token）**。
- **局域网智能网卡识别、扫码导入与安全护栏**：
  - 支持**固定监听端口**或自动避让冲突端口（`17899–17920`）；默认开启**仅允许私网访问**（RFC1918 / Tailscale，自动 `403` 拦截公网来源）；一键复制 Windows 防火墙放行命令与**手机扫码导入二维码（支持 SVG 导出）**。
  - Windows 原生调用 `GetAdaptersAddresses` 异步评分物理网卡：**自动剔除 Mihomo/Clash TUN 网段（`198.18.0.0/15`）、回环、APIPA 与 VMware / Hyper-V 虚拟网卡**，精准锁定物理 Wi-Fi / 以太网 IP。
- **原生 Windows 驻留体验**：按数据目录隔离的单实例互斥锁（新旧版本亦完全互斥，重复打开自动唤醒托盘窗口）、关闭到托盘保活 + Windows Efficiency Mode、开机静默自启（`--background`）、跟随系统/浅色/深色三态外观，以及支持 Argon2 + ChaCha20 加密的完整 `.ssbak` 备份导出与预览恢复。

---

## 安装与快速上手

1. **下载安装**：前往 [Releases](https://github.com/youbilin/SwiftSub/releases/latest) 下载安装程序 `SwiftSub-v2.0.0-windows-x64-Setup.exe`，运行安装向导完成安装（与 v1.1.0 共用相同 `AppId`，支持直接覆盖升级、桌面/开始菜单快捷方式与干净卸载；用户数据持久化于 `%APPDATA%\SwiftSub`，升级与卸载均完整保留）。
2. **导入节点**：在 **「生成」** 页左侧点击 **「添加节点 / 订阅」**，粘贴机场订阅地址、多行分享链接或从 YAML 提取节点。
3. **编排策略组与模板**：
   - 在 **「设置 → 模板」** 新建或编辑自定义模板，点击任意策略组管理规则后一键 **「应用」**；
   - 在 **「生成」** 页右侧微调策略组、规则或链式节点，按 `Ctrl+S` 或点击 **「保存」**。
4. **多端订阅导入**：
   - **本机**：点击 **「导入到 Clash」** 或复制本机订阅地址 `http://127.0.0.1:<端口>/sub/<ID>/<ID>.yaml`；
   - **手机 / 平板 / 软路由**：开启 **「局域网导入」**，点击二维码图标扫码导入或复制局域网订阅地址。

---

## 工程架构与开发构建

仓库采用 **Rust 核心工作区 + .NET 10 WinUI 3 外壳** Monorepo 结构（原 v1.1.0 GPUI 实现已完整归档于 Git Tag `v1.1.0-gpui-baseline` / `v1.1.0-gpui-final`）：

```text
crates/
├── swiftsub-core/       协议解析、节点规范化、策略组/规则引擎、MRS 解码、DNS、YAML & sing-box JSON 生成
├── swiftsub-fetch/      订阅抓取、代理配置、Userinfo 解析、GitHub Releases 更新检查
├── swiftsub-store/      SQLite WAL 持久化、Schema v4 迁移、独立配置文件事务与 20 版本历史回滚
├── swiftsub-server/     高并发本机/局域网 HTTP 订阅服务、私网守卫、ETag 协商、Windows 网卡评分
├── swiftsub-engine/     无头应用状态机、工作区/模板/配置编辑会话、并发刷新调度与加密备份引擎
└── swiftsub-ffi/        UniFFI 0.32 cdylib 门面 -> 输出 swiftsub_ffi.dll
windows/
├── SwiftSub.slnx        Visual Studio 解决方案（.NET 10 LTS + C# 14 + Windows App SDK 2.7）
├── SwiftSub.Native/     UniFFI 生成的 SwiftSubFfi.g.cs + IEngineClient / RustEngineClient / MockEngineClient
├── SwiftSub.ViewModels/ 纯 C# MVVM 层（CommunityToolkit.Mvvm partial 属性，零 XAML 依赖）
├── SwiftSub.WinUI/      WinUI 3 Unpackaged WinExe（MicaBackdrop、TitleBar、H.NotifyIcon 托盘、17 弹窗）
└── SwiftSub.Tests/      xUnit 真 DLL 契约测试、ViewModel 单测、1000 节点压测与 v1.1.0 升级测试
scripts/
├── build-ffi.ps1        编译 swiftsub_ffi.dll + 生成/漂移校验 SwiftSubFfi.g.cs
├── publish-winui.ps1    一键发布自包含 WinUI 3 目录 + 编译 Inno Setup 6 安装包与 SHA256SUMS.txt
└── validate-desktop-smoke.py  100 节点 SQLite v3->v4 启动/重启 HTTP 冒烟验证
installer/
└── swiftsub.iss         Inno Setup 6 Windows 安装程序脚本
```

### 环境要求

- Windows 10 (19041+) / Windows 11 x64
- Rust `1.99.0`（[rust-toolchain.toml](rust-toolchain.toml) 已锁定）与 Visual Studio Build Tools（C++ 桌面开发）
- .NET 10 LTS SDK 与 Windows App SDK 工作负载
- `uniffi-bindgen-cs`（匹配 UniFFI 0.32.0）：
  ```powershell
  cargo install uniffi-bindgen-cs --git https://github.com/NordSecurity/uniffi-bindgen-cs --tag v0.12.0+v0.32.0 --locked
  ```
- Inno Setup 6（仅构建安装程序 `Setup.exe` 时需要）

### 构建与质量验证

```powershell
# 1. Rust 格式、严格 Clippy 与全量单测
cargo fmt --all -- --check
.\scripts\cargo-msvc.bat clippy --workspace --all-targets --locked -- -D warnings
.\scripts\cargo-msvc.bat test --workspace --locked

# 2. 编译 swiftsub_ffi.dll 并校验 C# UniFFI 绑定零漂移
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-ffi.ps1 -Configuration Release -Arch x64 -CheckDrift

# 3. 构建 WinUI 3 解决方案并运行真 DLL 集成与压测（xUnit）
dotnet build windows\SwiftSub.slnx -c Release -p:Platform=x64
dotnet test windows\SwiftSub.Tests\SwiftSub.Tests.csproj -c Release -p:Platform=x64 --no-build

# 4. 一键发布自包含目录并打包 Inno Setup 6 安装程序（输出 dist\SwiftSub-v2.0.0-windows-x64-Setup.exe）
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\publish-winui.ps1 -Version 2.0.0 -Arch x64

# 5. 运行发布版 100 节点启动/重启冒烟测试
python scripts\validate-desktop-smoke.py --binary dist\publish\win-x64\swiftsub.exe
```

GitHub Actions 工作流（[.github/workflows/validate.yml](.github/workflows/validate.yml) 与 [.github/workflows/release.yml](.github/workflows/release.yml)）自动执行 Rust 门禁、100 节点预设基准与 **真实 Mihomo 内核 `-t` 校验**、UniFFI 绑定漂移检查、`.NET 10` WinUI 3 构建与真 DLL 集成测试、桌面启动/重启冒烟测试以及 Windows 安装包自动化发布。

---

## 隐私、安全与许可

- **隐私边界**：除用户主动点击刷新订阅、更新规则源或检查更新外，程序不发起任何外部网络连接；默认仅监听 `127.0.0.1`，开启「局域网导入」后默认仅允许私网与虚拟组网地址访问。
- **免责声明**：本项目仅提供本地配置转换、规则编排与局域网分发工具，不提供任何代理节点或网络转发服务。
- **开源许可**：采用 [Apache License 2.0](LICENSE) 开源。部分产品交互思路参考 [SubBoost](https://github.com/SubBoost/subboost)（AGPL-3.0），本仓库为完全独立实现，不包含其任何源代码或资源。
