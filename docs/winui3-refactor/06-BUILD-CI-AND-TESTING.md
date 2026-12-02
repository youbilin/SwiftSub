# 工程目录规范、构建流水线、质量测试与发布打包指南

> 文档版本：v1.0 · 编写日期：2026-12-03  
> 覆盖范围：本地开发环境、混合目录结构、MSBuild ↔ Cargo/UniFFI 自动化、四层测试金字塔、CI/CD 与 Inno Setup 6

---

## 1. 目标混合仓库目录规范

采用 **Monorepo 并行共存布局**：Rust 工作区保持在 `crates/`，全新 WinUI 3 前端置于 `windows/`，重构期间原 `crates/swiftsub-app`（GPUI 版）零干扰保留，方便随时对照运行。

```text
SwiftSub/
├── Cargo.toml                          # Workspace: core, fetch, store, server, engine, ffi, (app 过渡保留)
├── rust-toolchain.toml                 # 锁定 Rust 1.99.0 + rustfmt + clippy
├── assets/
│   ├── swiftsub.svg                    # 品牌源矢量图标
│   ├── swiftsub.ico                    # 窗口、托盘与安装包图标
│   └── swiftsub-32.rgba                # (旧 GPUI 使用)
├── crates/
│   ├── swiftsub-core/                  # [不变] 协议解析、规则/DNS/MRS、YAML & sing-box 生成
│   ├── swiftsub-fetch/                 # [不变] HTTP 抓取、代理、Userinfo、GitHub Release
│   ├── swiftsub-store/                 # [不变] SQLite WAL、Schema v4、原子文件与 20 版本历史
│   ├── swiftsub-server/                # [不变] 多线程本地/局域网 HTTP、私网守卫、网卡评分
│   ├── swiftsub-engine/                # [新增] 从 swiftsub-app 抽离的纯 Rust 应用状态机与调度引擎
│   ├── swiftsub-ffi/                   # [新增] UniFFI 0.32 cdylib 门面 -> 输出 swiftsub_ffi.dll
│   └── swiftsub-app/                   # [过渡保留] 原 GPUI v1.1.0 应用，M6 验收后归档下线
├── windows/
│   ├── Directory.Build.props           # 统一 .NET 10 / C# 14 / Nullable / Analyzers / 版本号
│   ├── Directory.Packages.props        # 中央 NuGet 包版本管理 (CPM)
│   ├── SwiftSub.slnx                   # Visual Studio 解决方案
│   ├── SwiftSub.Native/                # UniFFI 生成的 SwiftSubFfi.g.cs + IEngineClient 抽象层
│   │   ├── Generated/                  # (.gitignore 或受控提交，含 API Checksum 校验)
│   │   ├── IEngineClient.cs
│   │   └── RustEngineClient.cs
│   ├── SwiftSub.ViewModels/            # 纯 C# MVVM 层（不依赖 XAML，可 100% 单元测试）
│   │   ├── Generator/
│   │   ├── Configs/
│   │   ├── Settings/
│   │   ├── Dialogs/
│   │   └── Services/                   # IDispatcherService / IFileDialogService / IClipboardService 接口
│   ├── SwiftSub.WinUI/                 # WinUI 3 Unpackaged WinExe 外壳
│   │   ├── Program.cs                  # DISABLE_XAML_GENERATED_MAIN 自定义入口（单实例锁）
│   │   ├── App.xaml / App.xaml.cs
│   │   ├── Shell/MainWindow.xaml
│   │   ├── Styles/ThemeResources.xaml
│   │   ├── Controls/                   # PolicyGroupAccordionCard, ChainComposerPanel 等可复用控件
│   │   ├── Views/{Generator,Configs,Settings}/
│   │   ├── Dialogs/                    # 17 个标准 ContentDialog
│   │   └── Services/                   # TrayService, FileDialogService, ClipboardService, ThemeService
│   └── SwiftSub.Tests/                 # xUnit 测试：FFI 真 DLL 契约测试 + ViewModel 单元测试
├── installer/
│   ├── swiftsub.iss                    # Inno Setup 6 安装包脚本（升级打包 WinUI 3 发布目录 + DLL）
│   └── installed.marker
├── scripts/
│   ├── build-ffi.ps1                   # [新增] 构建 swiftsub_ffi.dll + 生成 SwiftSubFfi.g.cs
│   ├── publish-winui.ps1               # [新增] Release 一键构建 Rust + .NET 10 + Inno Setup
│   ├── cargo-msvc.bat
│   ├── validate-presets.py
│   ├── validate-loopback.py
│   ├── validate-desktop-smoke.py       # 适配支持 WinUI 3 SwiftSub.exe
│   └── capture-previews.py
└── docs/
    └── winui3-refactor/                # 本套开发前技术文档集
```

---

## 2. 本地开发环境配置清单（含本机现状核查）

> **本机环境实测快照（2026-12-03）**：
> - ✅ **已就绪**：`rustc 1.99.0`、`cargo 1.99.0`（已对齐 `rust-toolchain.toml`）
> - ⚠️ **待安装/补齐**：`.NET 10 SDK`、Visual Studio 2022/2026（含 WinUI 与 C++ 工作负载）、`uniffi-bindgen-cs`、Inno Setup 6

### 安装步骤（推荐按序执行）
1. **安装 Visual Studio（Community / Pro / Enterprise 2022 17.12+ 或 VS 2026）**，勾选两个工作负载：
   - **WinUI 应用程序开发（WinUI application development）**（自动附带 Windows App SDK 模板与 Windows 10/11 SDK `10.0.19041+` / `10.0.26100`）
   - **使用 C++ 的桌面开发（Desktop development with C++）**（提供 Rust MSVC 链接器 `link.exe` 与 `vcvars64.bat`）
2. **安装 .NET 10 LTS SDK（x64）**，确认 `dotnet --list-sdks` 输出 `10.0.xxx`。
3. **安装匹配 UniFFI 0.32.0 的 C# 绑定生成器**：
   ```powershell
   cargo install uniffi-bindgen-cs --git https://github.com/NordSecurity/uniffi-bindgen-cs --tag v0.12.0+v0.32.0 --locked
   ```
   验证：`uniffi-bindgen-cs --version` 正常返回。
4. **（仅本地打包安装程序需要）安装 Inno Setup 6**：`winget install JRSoftware.InnoSetup`。

---

## 3. MSBuild ↔ Cargo/UniFFI 自动化构建与热重载提速方案

### 3.1 `scripts/build-ffi.ps1` 职责
- 参数：`-Configuration Debug|Release`、`-Arch x64|arm64`、`-Force`。
- 步骤：
  1. 调用 `scripts/cargo-msvc.bat build [-r] --locked -p swiftsub-ffi --target <triple>`；
  2. 调用 `uniffi-bindgen-cs --library target/<triple>/<profile>/swiftsub_ffi.dll --config crates/swiftsub-ffi/uniffi.toml --out-dir windows/SwiftSub.Native/Generated`；
  3. 复制 `swiftsub_ffi.dll`（Debug 同步复制 `swiftsub_ffi.pdb` 便于跨语言原生调试）到 `windows/SwiftSub.Native/Native/<Arch>/`。

### 3.2 `SwiftSub.Native.csproj` 条件联动配置（关键：不拖慢 XAML Hot Reload）

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0-windows10.0.19041.0</TargetFramework>
    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
    <Nullable>enable</Nullable>
    <NativeDllPath>Native\$(Platform)\swiftsub_ffi.dll</NativeDllPath>
  </PropertyGroup>

  <!-- 仅在 DLL 缺失、Release/CI 模式或显式传入 -p:RebuildRust=true 时触发 Cargo -->
  <Target Name="BuildRustFfi"
          BeforeTargets="BeforeBuild"
          Condition="!Exists('$(NativeDllPath)') Or '$(Configuration)' == 'Release' Or '$(RebuildRust)' == 'true'">
    <Exec Command="powershell -NoProfile -ExecutionPolicy Bypass -File ..\..\scripts\build-ffi.ps1 -Configuration $(Configuration) -Arch $(Platform)" />
  </Target>

  <ItemGroup>
    <Content Include="$(NativeDllPath)" CopyToOutputDirectory="PreserveNewest" Link="swiftsub_ffi.dll" />
  </ItemGroup>
</Project>
```

**日常研发流**：
- **纯调 UI / XAML / C# ViewModel**：在 VS 直接 `F5`，因 `swiftsub_ffi.dll` 已存在，跳过 Cargo，**1–2 秒启动并立享 XAML Hot Reload + Live Visual Tree**。
- **修改了 Rust 引擎或 FFI 接口**：运行 `.\scripts\build-ffi.ps1`（或 `dotnet build -p:RebuildRust=true`），一键重编 DLL 并刷新 `SwiftSubFfi.g.cs`。
- **联合单步调试 Rust + C#**：在 Visual Studio 项目属性开启 **「启用本机代码调试（Enable native code debugging）」**，配合 `swiftsub_ffi.pdb` 即可从 C# ViewModel 直接 `F11` 单步步入 Rust 源码！

### 3.3 `SwiftSub.WinUI.csproj` 核心属性参考

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net10.0-windows10.0.19041.0</TargetFramework>
    <TargetPlatformMinVersion>10.0.19041.0</TargetPlatformMinVersion>
    <RuntimeIdentifiers>win-x64;win-arm64</RuntimeIdentifiers>
    <Platforms>x64;ARM64</Platforms>
    <UseWinUI>true</UseWinUI>
    <WindowsPackageType>None</WindowsPackageType>
    <WindowsAppSDKSelfContained>true</WindowsAppSDKSelfContained>
    <SelfContained>true</SelfContained>
    <PublishSingleFile>false</PublishSingleFile>
    <ApplicationIcon>..\..\assets\swiftsub.ico</ApplicationIcon>
    <ApplicationManifest>app.manifest</ApplicationManifest>
    <DefineConstants>$(DefineConstants);DISABLE_XAML_GENERATED_MAIN</DefineConstants>
  </PropertyGroup>
</Project>
```

---

## 4. 四层自动化质量测试金字塔

| 层级 | 测试载体 | 运行命令 | 覆盖范围与门禁要求 |
|---|---|---|---|
| **L1：Rust 核心与引擎单测 + 协议实测** | `swiftsub-{core,fetch,store,server,engine}` + `validate-presets.py` + `validate-loopback.py` | `cargo fmt --check`<br>`cargo clippy --workspace --all-targets --locked -- -D warnings`<br>`cargo test --workspace --locked`<br>`python scripts/validate-presets.py ...` | 100% 协议解析、规则/环路/DNS 校验、MRS 解码、SQLite v4 事务、并发刷新、100 节点三预设真实 `mihomo -t` 校验 |
| **L2：FFI 契约与 C# ViewModel 单测** | `windows/SwiftSub.Tests`（xUnit） | `dotnet test windows/SwiftSub.slnx -c Release` | ① 加载真实 `swiftsub_ffi.dll` 测试全部 6 大域接口、错误异常映射、Callback 事件与停机收敛；② 注入 Mock 引擎测试 100% ViewModel 状态流转、表单校验、快捷键决策与防重入 |
| **L3：桌面端启动/重启/HTTP 冒烟** | `scripts/validate-desktop-smoke.py` | `python scripts/validate-desktop-smoke.py --binary windows/SwiftSub.WinUI/bin/x64/Release/.../SwiftSub.exe` | 隔离目录注入 100 节点 SQLite v3 数据库 → 后台静默启动 → 校验 `/health`、`/sub/{token}` 与 `/sub/{config_id}` 字节一致 → Schema 升级 v4 → 优雅 `WM_CLOSE` → 重启后全部输出与 `client-pull` 计数一致 |
| **L4：视觉、DPI、性能与升级实机验收** | `scripts/capture-previews.py` + 手工巡检矩阵 | 里程碑发布前执行 | 100%/125%/150% DPI × 浅色/深色 × 1024×680/1180×760 无裁切；100 节点点击 `< 100ms`、冷启动 `< 1.5s`；v1.1.0 真实数据目录覆盖安装实测 |

---

## 5. CI/CD 与 Inno Setup 6 安装包升级方案

### 5.1 GitHub Actions 双轨流水线（`.github/workflows/validate.yml` & `release.yml`）
在现有 `windows-latest` Runner 上叠加 .NET 10 步骤：
1. `dtolnay/rust-toolchain`（`1.99.0` + `rustfmt`, `clippy`）+ `Swatinem/rust-cache@v2`
2. `actions/setup-dotnet@v4`（`10.0.x`）+ NuGet 缓存
3. 缓存/安装 `uniffi-bindgen-cs v0.12.0+v0.32.0`
4. **Rust 门禁**：`fmt` → `clippy -D warnings` → `test --workspace` → 100 节点基准 → 下载 Mihomo v1.19.34 运行 `validate-presets.py`
5. **FFI 与 C# 门禁**：`build-ffi.ps1 -Configuration Release -Arch x64` → 检查生成的 `SwiftSubFfi.g.cs` 无意外漂移 → `dotnet test`（含真实 DLL 集成测试）
6. **发布打包与冒烟**：`dotnet publish windows/SwiftSub.WinUI -c Release -r win-x64` → 运行 `validate-desktop-smoke.py` → `iscc /DMyAppVersion=<ver> installer/swiftsub.iss` → 生成 `SHA256SUMS.txt` 并上传 Release。

### 5.2 `installer/swiftsub.iss` 升级要点
- **严格保留原 `AppId={{7D2D6E48-4C46-4F1D-A6C2-58B3B8D8C101}`**，确保 v2.0.0 覆盖安装时自动识别并替换 v1.1.0，不产生重复卸载项。
- **升级前清理旧进程**：`StopRunningSwiftSub()` 同时兼容终止旧版 `swiftsub.exe` 与新版 `SwiftSub.exe`（Windows 不区分大小写，保持输出可执行文件名统一为 `swiftsub.exe` 最稳妥，连快捷方式、防火墙规则和注册表 `Run` 键值都零变更！）。
- **`[Files]` 清单调整**：将 `dotnet publish` 输出目录（含 `swiftsub.exe`、`swiftsub_ffi.dll`、WinAppSDK 自包含运行库与资源文件 `*.pri`/`Assets/`）递归打包至 `{app}`，开启 `Compression=lzma2/max` 与 `SolidCompression=yes`，并继续保留 `.installed` 标记文件与 `%APPDATA%\SwiftSub` 用户数据零删除约定。
- **卸载清理**：保留移除 `HKCU\...\Run\SwiftSub` 注册表项，**绝不删除** `%APPDATA%\SwiftSub` 用户配置目录。
