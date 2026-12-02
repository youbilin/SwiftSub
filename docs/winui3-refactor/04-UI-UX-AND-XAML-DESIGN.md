# WinUI 3 界面设计、信息架构与 XAML 组件规范

> 文档版本：v1.0 · 编写日期：2026-12-03  
> 技术栈：WinUI 3（Windows App SDK 2.7+）· Fluent Design 2 · MicaBackdrop · CommunityToolkit.Mvvm / Controls

---

## 1. 设计原则与视觉升级定位

SwiftSub v1.1.0 经过多轮精简迭代，已经形成了极具辨识度、低操作摩擦的 UX 哲学（详见 `docs/archive/HAND_DRAWN_UI_REDESIGN.md` 与 `UX_CONVENIENCE_PLAN.md`）。本次 WinUI 3 重构**完整继承现有信息架构与极简操作路径**，同时用 Windows 11 原生 Fluent Design 2 全面升级质感与交互流畅度：

1. **保持 3 个顶层导航不变**：`生成` / `配置` / `设置`，绝不把后台子功能拆成繁杂的一级菜单。
2. **就地编辑，短路径完成**：节点增删改启停在左侧栏直接完成；策略组展开即编辑成员、规则与参数；保存与「导入到 Clash」一键直达。
3. **原生 Windows 11 材质与光影**：窗口启用 `<MicaBackdrop Kind="Base"/>` + 原生 `<TitleBar>`，卡片使用半透明层次画刷与细腻描边，自动适配 Windows 11 圆角与阴影体系。
4. **虚拟化与流畅优先**：所有长列表（节点列表、候选成员、规则库、规则正文、刷新日志）全面采用 WinUI 3 虚拟化 `ListView` / `ItemsRepeater`，彻底消除历史截断限制，100–1,000 节点下滚动保持 60/120fps。
5. **无障碍与键盘友好**：全量控件提供 `AutomationProperties.Name` 与 `ToolTipService.ToolTip`，完整还原所有快捷键与焦点流转。

---

## 2. 视觉设计系统（Theme Tokens & Typography）

### 2.1 三态外观与品牌色板

应用支持 `跟随系统`（`ElementTheme.Default`）/ `浅色`（`ElementTheme.Light`）/ `深色`（`ElementTheme.Dark`），动态绑定在 `MainWindow` 根 `Grid.RequestedTheme`。

在 `Styles/ThemeResources.xaml` 中定义 `ResourceDictionary.ThemeDictionaries`，将原 `ui/theme.rs` 语义 Token 无损映射并融合 WinUI 3 Mica 层次：

| 语义 Token | Light 主题值 | Dark 主题值 | 用途 |
|---|---|---|---|
| `SwiftBrandAccentBrush` | `#3B6EF5` | `#5B8CFF` | 主按钮、激活态边框、选中指示条、品牌图标 |
| `SwiftBrandAccentHoverBrush` | `#2F5EE0` | `#4A7BF0` | 主按钮悬停 |
| `SwiftBrandAccentSoftBrush` | `#E8EFFF` | `#17233D` | 选中芯片、徽章底色、展开组标题底色 |
| `SwiftSurfaceCardBrush` | `#F5FFFFFF`（微透叠加 Mica） | `#CC191D25` | 面板与折叠卡片背景 |
| `SwiftSurfaceInsetBrush` | `#F0F3F8` | `#10141B` | 展开手风琴内部子容器底色 |
| `SwiftBorderSubtleBrush` | `#E1E4EA` | `#262B36` | 面板分割线、常规卡片边框 |
| `SwiftBorderItemBrush` | `#CDD5E1` | `#354052` | 行内元素与子项卡片边框 |
| `SwiftBorderExpandedBrush` | `#3B6EF5`（1.5px） | `#5B8CFF`（1.5px） | 展开态策略组高亮外框 |
| `SwiftTextPrimaryBrush` | `#1F2937` | `#E6E8EE` | 正文与标题 |
| `SwiftTextMutedBrush` | `#5F6C82` | `#8A93A6` | 次要说明、摘要计数、时间戳 |
| `SwiftWarningBrush` / `Bg` | `#B45309` / `#FFF7E6` | `#FFB020` / `#2A2110` | 到期提醒、停用端点警告、外部文件冲突 |
| `SwiftDangerBrush` / `Bg` | `#D92D2D` / `#FDECEC` | `#FF5C5C` / `#2A171A` | 删除操作、校验错误、流量 >=90% 告警 |

### 2.2 字体与 DPI 规范
- **UI 正文字体**：`Microsoft YaHei UI`（Windows 中文渲染最清晰），回退 `Segoe UI Variable Text`；基准字号 `14px`（标题 `16–20px`、辅助摘要 `12px`）。
- **等宽代码字体**：`Cascadia Mono, Consolas`（用于 YAML 编辑器、手写规则、DNS 配置、订阅 URL、防火墙命令），基准字号 `13px`。
- **窗口约束**：默认 `1180 × 760`（DIP），最小 `1024 × 680`（通过 `OverlappedPresenter` 或 Win32 `WM_GETMINMAXINFO` 强制限制最小尺寸），全面在 **100% / 125% / 150% DPI** 下验收无裁切与无横向溢出。

---

## 3. 顶层窗口壳层与页面布局设计

### 3.1 MainWindow 骨架（`Shell/MainWindow.xaml`）

```text
┌─────────────────────────────────────────────────────────────────────────┐
│ [S] SwiftSub  v2.0.0     (Native WinUI 3 TitleBar · Mica)     ─  □  ×   │
├─────────────────────────────────────────────────────────────────────────┤
│ [ 生成 ]   [ 配置 ]   [ 设置 ]                                          │
├─────────────────────────────────────────────────────────────────────────┤
│                                                                         │
│                     <Frame x:Name="ContentFrame" />                     │
│                (GeneratorPage / ConfigsPage / SettingsPage)             │
│                                                                         │
│                                              ┌────────────────────────┐ │
│                                              │  Global Toast InfoBar  │ │
│                                              └────────────────────────┘ │
└─────────────────────────────────────────────────────────────────────────┘
```

- **TitleBar**：原生 `<TitleBar>`，设置 `ExtendsContentIntoTitleBar = true; SetTitleBar(AppTitleBar);`，左侧展示 `assets/swiftsub.svg` 转换的矢量/高分图标 + `SwiftSub` + `v2.0.0` 徽章；原生支持 Windows 11 Snap Layout（贴靠布局）与任意空白区域拖拽。
- **主导航条**：使用 `Segmented` 控件或定制的 Pill 风格 `NavigationView`（`PaneDisplayMode="Top"`），直接呈现 `生成` / `配置` / `设置` 三个固定入口，无冗余折叠菜单。
- **全局提示（Toast）**：右下角浮动 `InfoBar` 队列（自动 3 秒淡出，含 `Severity` 语义色），长错误与校验失败同时在触发区域就地展示，不依赖短暂 Toast。

### 3.2 页面一：生成工作台（`Views/Generator/GeneratorPage.xaml`）

```text
┌─────────────────────────────────────────────────────────────────────────┐
│ 新建配置  未保存 · 点击「保存」生成本地订阅   [🔗][🌐] [存为新配置][保存][导入到 Clash]│
├───────────────────────┬─────────────────────────────────────────────────┤
│ [+ 添加节点/订阅][📈][☑]10│ [ 策略组 ] [ 链式 ]  [+]       DNS 覆写 [ ○ ]  │
│ [ 搜索节点...       ] │ ─────────────────────────────────────────────── │
│ ┌───────────────────┐ │ ┌─────────────────────────────────────────────┐ │
│ │ ⋮⋮ 香港 01 [VLESS]○│ │ │ ⋮⋮ ▸ 节点选择         手动选择     ✎ 🗑 [●] │ │
│ │ ⋮⋮ 香港 02 [TROJN]○│ │ ├─────────────────────────────────────────────┤ │
│ │ ⋮⋮ 日本 01   [HY2]○│◄┼►│ ⋮⋮ ▾ AI 服务         手动选择·3规则 ✎ 🗑 [●] │ │
│ │ ⋮⋮ 链式 01  [链式]○│ │ │  [节点][规则] [+新增规则]                  │ │
│ │   (悬停显 QR/✎/🗑) │ │ │  [使用全部节点 ○]  已选 10/10   [清空]      │ │
│ │  Virtualized      │ │ │  ┌───────────────────────────────────────┐  │ │
│ │  ListView         │ │ │  │ ⋮⋮ 香港 01 · IPLC              ✎ ✕ [●]│  │ │
│ └───────────────────┘ │ │  └───────────────────────────────────────┘  │ │
│                       │ └─────────────────────────────────────────────┘ │
└───────────────────────┴─────────────────────────────────────────────────┘
         ▲ GridSplitter (260px ~ clamp(W*0.42, 280..440))
```

**关键交互与控件规格**：
- **顶部操作条**：
  - 左侧：配置名 + 真实保存/客户端拉取状态（`等待首次拉取` / `等待拉取当前版本` / `当前版本已拉取 · 时间`）+ 辅助图标（`预览/诊断` 按钮、已保存时显示复制本机链接图标与局域网地址按钮）。
  - 右侧：`存为新配置`（次级）、`保存`（`AccentButtonStyle`，`Ctrl+S`）、`导入到 Clash`（防重入 `ProgressRing`）。
  - 下方按需显示错误 `InfoBar`（完整换行，不截断）。
- **左侧节点侧栏（`NodeSidebarControl`）**：
  - 顶部栏：`+ 添加节点 / 订阅`、`订阅状态与刷新日志` 图标按钮、批量运维 `DropDownButton`（`MenuFlyout`：启用筛选节点 / 停用筛选节点 / 反转启停状态 / 批量重命名…）、总数计数。
  - 搜索框：节点+链式数 `> 10` 或搜索非空时显示 `AutoSuggestBox` / `TextBox`（带清除按钮）。
  - 节点列表：虚拟化 `ListView`（`CanReorderItems="True"`、`AllowDrop="True"`），行模板区分普通节点（短协议徽章 `SS`/`SSR`/`HY2`/`HY`/`WG`/`VLESS` 等）与链式节点（`链式` 徽章）；**PointerEntered / PointerExited 驱动悬停操作条**（二维码/复制链接、编辑、删除）+ 右侧 `ToggleSwitch`。
- **右侧分流编排区**：
  - 顶部栏：`Segmented` 切换 `策略组` / `链式`、`+` 新建组按钮（就地展开新建组/恢复内置组/按条件筛选组面板）、右侧 `DNS 覆写` `ToggleSwitch`。
  - 规则草稿损坏时顶部嵌入**就地规则修复条**（等宽 `TextBox` + `恢复上次有效规则` + `应用修正`）。
  - **策略组手风琴卡片（可复用控件 `PolicyGroupAccordionCard`）**：
    - 折叠态：拖拽手柄 + 展开箭头 + 组名 + 摘要（类型 · 节点数 · 规则数）+ 编辑图标 + 删除图标 + `ToggleSwitch`。
    - 展开态：突出蓝色外框 + 浅色标题栏 + 内部子项容器；顶部提供 `节点` / `规则` 切换、`新增规则` 按钮、编辑模式下的组参数面板（名称、说明、类型下拉、非手动组的测速 URL/间隔/容差或负载策略、`恢复默认`、`保存`）。
    - `节点` 标签页：`使用全部节点` 开关、计数摘要、批量操作按钮（搜索时显示 `全选筛选`/`取消筛选`，否则 `清空节点`）、搜索框（`> 8` 节点显示）、已选成员可拖拽重排列表 + 候选成员开关列表。
    - `规则` 标签页：归属规则集行（点击名称弹正文预览编辑弹窗、编辑图标就地展开元数据表单、删除、开关）+ 手写规则行（编辑、删除、开关）。
  - **筛选组卡片**与 **辅助系统目标卡片（`DIRECT`/`REJECT`/`REJECT-DROP`，仅在有规则时展示）** 统一排布在同一列表。
  - **链式代理面板（`ChainComposerPanel`）**：入口 `ComboBox` + 交换按钮 + 出口 `ComboBox` + 已有链式列表（标注停用/缺失端点告警色）+ 名称输入框 + `保存`/`更新链式`。

### 3.3 页面二：我的配置库与独立可视化编辑器（`Views/Configs/`）

1. **配置库列表页（`ConfigsLibraryPage.xaml`）**：
   - 顶栏：`我的配置` + `共 N 份` + `局域网导入` `ToggleSwitch` + `+ 导入 YAML` 按钮。
   - 配置卡片：`生成配置`/`YAML 配置` 标签、`当前` 徽章、节点/策略组/规则摘要、更新时间、按钮组（`编辑`、`导入到 Clash`、删除图标、历史版本图标、复制本机地址、开启局域网时显示 `局域网地址` + 二维码图标）。
   - 点击「编辑」自动分流：
     - `生成配置` → 切换至 `生成` 页并加载对应草稿。
     - `YAML 配置` → 进入 `SavedConfigEditorPage`（与生成页采用**完全一致的左右分栏视觉布局与可复用控件**，顶部返回按钮 + 配置名输入 + 状态 + 历史/链接/局域网/QR/`sing-box` 导出/`内核校验`/`编辑完整 YAML`/`存为新配置`/`保存`/`导入到 Clash`）。
   - 若检测到磁盘 YAML 外部修改或草稿损坏，顶部展示黄色/红色 `InfoBar` 并内嵌 `载入外部文件修改` / `恢复已保存配置` 一键按钮。

### 3.4 页面三：系统与服务设置（`Views/Settings/`）

顶部分段标签栏（`基础与DNS` / `规则来源` / `模板` / `应用与更新`）+ 最右侧快捷深浅切换图标按钮。全面采用 `CommunityToolkit.WinUI.Controls.SettingsCard` 与 `SettingsExpander`，打造标准 Windows 11 设置体验：

1. **`基础与DNS`（`BasicDnsSettingsView.xaml`）**：
   - 顶部提供 `表单` / `YAML` 双模式切换 + `保存`；混合端口 `NumberBox` + `allow-lan` 开关。
   - 表单模式：启用 DNS、处理模式（`fake-ip`/`redir-host`）、过滤模式（`blacklist`/`whitelist`/`rule`）、解析 DNS 与默认 DNS 多行输入；可折叠 `SettingsExpander` 承载「高级 DNS 与 Hosts」（7 个开关 + 3 个标量输入 + 4 个列表输入 + 4 个 YAML 映射区）。
   - YAML 模式：大尺寸等宽文本编辑器。
   - 独立分区「全局测速」：测速 URL、周期（秒）、容差（毫秒）+ `保存`。
2. **`规则来源`（`RuleSourcesSettingsView.xaml`）**：
   - 下载镜像 `ComboBox`（`GitHub` / `jsDelivr` / `Fastly` / `TestingCF` / `自定义`）、基础地址输入、上次更新时间/错误、`更新内置规则`（带进度指示）与 `保存`。
3. **`模板`（`TemplatesSettingsView.xaml`）**：
   - 列表态：`导入当前`、`新建`；内置预设卡片（`精简`/`标准`/`完整`，`应用`/`使用中` + `复制`）；自定义模板列表（组/规则摘要、`应用`/`使用中`、`编辑`、删除）。
   - 独立模板编辑器态（`TemplateEditorView.xaml`）：顶栏 `← 返回` + 模板名称 + `保存`；`+ 新建组` 内联创建条 + `内置组` 搜索芯片栏；极简手风琴策略组卡片，组内直接管理规则集（3 标签内联添加器：`规则库`/`链接`/`手写`）与手写规则。
4. **`应用与更新`（`AppAndUpdateSettingsView.xaml`）**：
   - **应用行为**：托盘保活开关、数据目录 + `打开目录`、外观主题 3 态分段器、开机自启开关、数据备份（`导出完整备份` / `从备份恢复` + 待重启横幅）、Mihomo 内核路径 + `选择内核`。
   - **网络抓取代理**：3 态分段器（跟随系统 / 直连 / 自定义代理）+ 条件展开代理 URL 输入与保存。
   - **本地与局域网订阅**：服务运行状态徽章、局域网导入开关、物理网卡下拉（显示网卡名/IP/虚拟标签）+ `刷新网卡`、固定监听端口输入 + `应用端口`、私网安全限制开关、一键复制 Windows 防火墙放行命令、各配置订阅地址管理表（本机/局域网复制、二维码、轮换 Token）。
   - **版本与更新**：当前版本、GitHub 仓库、`检查更新`、新版本发布卡片与下载链接。

---

## 4. 全量 17 个模态弹窗（`ContentDialog`）清单

所有原 GPUI 弹窗均重构为标准 WinUI 3 `ContentDialog`（支持原生圆角、阴影、遮罩、键盘 `Enter`/`Esc` 与屏幕居中，最大高度受窗口 90% 约束内部可滚动）：

| # | 弹窗名称 | 对应 XAML 文件 | 核心交互亮点 |
|---|---|---|---|
| 1 | 添加节点 / 订阅 | `AddSourceDialog.xaml` | 多行粘贴自动识别类型与数量、`粘贴剪贴板`、`从 YAML 提取节点`、`Ctrl+Enter` 快捷提交 |
| 2 | 编辑工作区节点 | `EditWorkspaceNodeDialog.xaml` | 节点名称 + 完整代理 YAML 等宽编辑器，实时字段校验 |
| 3 | 创建 / 编辑筛选组 | `FilterGroupDialog.xaml` | `Region::ALL` 18 地区多选芯片（`ItemsWrapGrid`）、来源多选、包含/排除关键词 |
| 4 | 存为新配置 | `SaveConfigAsDialog.xaml` | 命名输入框自动聚焦、回车提交 |
| 5 | 工作区规则选择器 | `WorkspaceRulePickerDialog.xaml` | 3 标签（`规则库` 129 条虚拟化全浏览 + 来源筛选 + 点击预览正文 + 单条直添/跨组移入提示 + 批量多选；`自定义链接`；`手写规则`） |
| 6 | 规则正文查看 / 编辑器 | `RuleContentDialog.xaml` | 虚拟化只读搜索视图 ↔ 编辑模式（内置查找）、`更新来源`/`恢复来源`/`撤回正文修改`/`应用修改` |
| 7 | 删除配置确认 | `ConfirmDeleteDialog.xaml` | 明确提示同步删除磁盘文件与撤销订阅地址，危险样式主按钮 |
| 8 | 二维码分享 | `QrCodeDialog.xaml` | 使用 `SvgImageSource` 直接从内存流渲染高清无锯齿矢量二维码、节点凭据安全警告条、`导出 SVG`、`复制链接` |
| 9 | 配置历史版本与回滚 | `ConfigHistoryDialog.xaml` | 展示最近 20 个版本、变更原因、时间与摘要，一键 `恢复此版本`（不改订阅地址） |
| 10 | 备份恢复确认 | `BackupRestoreConfirmDialog.xaml` | 预览备份内订阅/配置/模板数量、告知原库保留为 `.bak`、口令输入框（加密备份时） |
| 11 | 批量重命名节点 | `BatchRenameDialog.xaml` | 展示影响数量、前缀/查找/替换三输入与实时预览前 3 条改名效果 |
| 12 | 订阅健康与刷新日志 | `SubscriptionLogsDialog.xaml` | `全部刷新`、各订阅流量 `ProgressBar`（>=90% 红色、<=7 天到期橙色）、单条刷新/删除、最近 40 条日志 |
| 13 | 保存配置 — 另存副本 | `SaveCopyDialog.xaml` | 默认填充 `原名称 副本` |
| 14 | 保存配置 — 编辑节点 | `EditSavedNodeDialog.xaml` | 名称、服务器、端口表单（无服务器端口协议自动隐藏） |
| 15 | 保存配置 — 从来源导入节点 | `SavedNodeImportDialog.xaml` | 按订阅源增量同步或导入新 YAML |
| 16 | 保存配置 — 规则选择器 | `SavedRulePickerDialog.xaml` | 规则库多选开关 + 自定义目标与规则/链接 |
| 17 | 保存配置 — 完整 YAML 编辑 | `SavedRawYamlDialog.xaml` | 全高可查找等宽编辑器、`导出文件`、`保存`（含生成页按需预览/诊断弹窗复用同款只读查看器） |

---

## 5. 全局快捷键与焦点路由规范

通过 `MainWindow` 根元素的 `PreviewKeyDown` / `KeyboardAccelerator` 实现与 v1.1.0 100% 一致的快捷键体验：

| 快捷键 | 作用域与生效条件 | 行为 |
|---|---|---|
| `Ctrl+S` | 无阻塞性 `ContentDialog` 打开时 | `生成` 页 → 保存当前配置；`保存配置编辑器` → 保存 YAML 编辑；`独立模板编辑器` → 保存模板 |
| `Ctrl+Z` | 无弹窗且焦点不在表单输入框时 | `生成` 页 → `workspace_undo()`；`保存配置编辑器` → `saved_editor_undo(false)` |
| `Ctrl+Y` / `Ctrl+Shift+Z` | `保存配置编辑器` 且焦点不在名称框 | `saved_editor_undo(true)`（重做） |
| `Ctrl+Enter` | `AddSourceDialog` 打开时 | 提交添加节点/订阅 |
| `Ctrl+F` | 按上下文优先级自动定位搜索框 | ① 完整 YAML / 规则正文编辑弹窗内打开查找栏 → ② 规则选择器聚焦规则搜索 → ③ 策略组展开且成员 > 12 聚焦成员搜索 → ④ 聚焦左侧节点搜索框 |
| `Esc` | 分层退出（只关最上层，绝不误丢草稿） | 编辑器内查找栏 → 当前顶层 `ContentDialog` → 内联组设置/元数据编辑面板 → 独立模板编辑器 6 级回退 → 收起当前展开策略组 |

---

## 6. 拖拽排序与 SVG/YAML 控件技术方案

1. **四类拖拽排序（原生 WinUI 3 `ListView`）**：
   - `Nodes`（普通节点 + 链式混排）、`Groups`（内置/自定义/筛选组统排）、`Members`（组内成员排序）、`SavedDocument`（`proxies`/`proxy-groups`/`member`/`rules`）。
   - 统一采用 `ListView` 开启 `CanReorderItems="True"` + `AllowDrop="True"`，监听 `ObservableCollection.CollectionChanged`（或 `DragItemsCompleted`）将 `(fromId, toId)` 提交给 Rust 引擎，彻底告别手写鼠标坐标命中计算，同时获得 Windows 11 原生平滑位移让位动画！
2. **二维码高清矢量渲染**：
   - Rust `encode_qr_svg(content)` 返回标准 `<svg>` 字符串 → C# 写入 `InMemoryRandomAccessStream` → `SvgImageSource.SetSourceAsync(stream)` 绑定到 `<Image Width="220" Height="220" />`，任何 DPI 缩放下边缘锐利零锯齿。
3. **YAML 与长规则正文编辑器**：
   - 常规与大文本编辑（规则正文、DNS YAML、完整配置 YAML）首版采用定制样式的原生 WinUI 3 `TextBox`（`AcceptsReturn="True"`、`FontFamily="Cascadia Mono, Consolas"`、外置轻量 `Ctrl+F` 查找高亮工具条）；只读浏览超万行规则正文时改用虚拟化 `ListView` 逐行渲染，内存占用恒定 `< 5 MB`。
   - 后续迭代（v2.1+）可平滑评估接入 `WinUIEdit`（Scintilla 原生 WinUI 3 控件）提供 YAML 语法着色与行号槽，不阻塞 v2.0 交付。
