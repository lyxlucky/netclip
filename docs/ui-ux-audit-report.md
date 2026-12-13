# NetClip UI/UX 全面现状分析、缺陷审计与体验增强报告

> **审计日期**：2026-12-05  
> **最后更新**：2026-12-05（**Stage U1 / P0（5 项）、Stage U2 / P1（10 项）与 Stage U3 / P2 及核心增强已全部修复并通过验收**，Release `0 Error / 0 Warning`，单元测试 **`140 / 140` 通过**）  
> **审计基线**：.NET 10 + Avalonia 12.1.2 + FluentTheme（继 `docs/project-audit-report.md` P0–P3 完成后的最新代码基线）  
> **审计范围**：`src/NetClip.App/` 全部 9 个视图（8 个窗口 + 1 个工作台复合视图）、样式令牌（`DesignTokens.axaml` / `Controls.axaml`）、外观引擎（`ThemeAppearanceService.cs`）、自定义控件（`SyntaxHighlightedTextBlock` / `HotkeyRecorderBox` / `SearchHighlight`）、右键菜单工厂、全部 Fluent v2 ViewModels 及 `docs/stitch_avalonia_clipboard_manager/` 设计规范  
> **参考标准**：WCAG 2.2 AA/AAA 对比度与键盘无障碍规范、Windows 11 Fluent Design System v2、Avalonia 12 最佳实践、本项目设计系统文档（`netclip_fluent_design_system.md`）

---

## 一、执行摘要与 UI/UX 健康度总览

### 1.1 当前 UI/UX 概况

NetClip 已经基于 **Avalonia 12 + Fluent v2 设计语言** 建立起一套辨识度高、面向开发者与高频键盘用户的多窗口桌面剪贴板工作台：

| 维度 | 当前实现概况 |
| :--- | :--- |
| **设计系统与视觉资产** | 内嵌 Google 字体（`Red Hat Display` 标题、`Reddit Sans` 正文、`Reddit Mono` 代码/热键）+ 中文回退（微软雅黑 UI / Cascadia Code）；全量 60+ 枚 24×24 Material Symbols Outlined 纯矢量 `StreamGeometry` 图标（零 Emoji 图标）；完整 Light Fluent (`#F8F9FA`) 与 Dark Mica (`#111415`) 双主题令牌 |
| **多窗口信息架构** | 共 **9 个视图**：快捷粘贴浮窗 `QuickPasteWindow` (`860×640`)、三栏桌面工作台 `MainWindow` + `WorkbenchView` (`1240×800`)、6 页全局设置中心 `SettingsWindow` (`1060×740`)、剪辑编辑弹窗 `ClipEditorDialog` (`660×560`)、截图大图与离线 OCR 灯箱 `QuickPasteLightboxWindow` (`1020×640`)、局域网配对弹窗 `LanPeerPairingDialog` (`640×580`)、动态宽度托盘菜单 `TrayPopoverWindow` (`320px/590px`)、首次启动引导 `OnboardingWindow` (`820×520`) |
| **核心交互能力** | 全局热键与 MSAA 光标跟随、数字键 `Ctrl+1..9` / 单数字直贴、三栏多模态检视器（语法高亮/源码/Hex/格式列表/行级 Diff、PNG 缩放/取色/WinRT OCR、HDROP 路径异步探测与格式转换）、拖拽归组、无限滚动分页、双窗口独立 ViewModel 隔离 |
| **视觉对比度基线** | 主正文与主背景对比度优秀（Light `16.26:1`、Dark `14.37:1`；Light 主色 `#900708` on `#FFFFFF` 达 `9.46:1`；Dark 主色 `#FFB4AA` on `#111415` 达 `10.89:1`） |

### 1.2 分维度健康度评分卡

| 评估维度 | 当前评分 | 现状亮点 | 主要短板 |
| :--- | :---: | :--- | :--- |
| **视觉一致性与设计还原** | ★★★★☆ (4.0/5) | 浅/深双主题主色与层级克制统一、字体与矢量图标规范 | 强调色与透明度引擎因 `ResourceInclude` 误判静默失效；6 个浮窗阴影被裁剪；暗色状态色对比度不达标 |
| **键盘流与核心交互效率** | ★★★☆☆ (3.2/5) | 快捷键体系丰富、支持自定义窗口内按键 | 快捷弹窗上下键无 `ScrollIntoView`；`Esc` 未先清搜索；编辑器按 `Esc` 误关窗口；无撤销/Toast 反馈 |
| **信息架构与文案专业度** | ★★★☆☆ (3.0/5) | 三栏检视器功能覆盖全面 | 生产界面残留 3 处“场景 A/B/C”及 `IOcrService`；设置 Tab 1 与 Tab 2/3/4 高度重复；关于页复用引导页导致覆盖配置 |
| **组件健壮性与响应式布局** | ★★★☆☆ (2.8/5) | 支持 5 个无边框窗口边缘缩放、异步位图 LRU 缓存 | 4 处水平 `StackPanel` 内截断失效；工作台无 `GridSplitter`；代码行号混入正文破坏复制；PNG 放大模糊且画布限高 260px |
| **微动效与反馈状态层** | ★★☆☆☆ (2.2/5) | 基础 Hover/Active 样式清晰 | 全站 0 处 `Transitions`（违背设计文档 80ms/160ms 规范）；缺 `:disabled`/`:pressed`；焦点环引发 2px 布局跳动 |
| **无障碍（Accessibility）** | ★★☆☆☆ (2.0/5) | 15 个主要图标按钮已补 `AutomationProperties.Name` | 20+ 图标与色块按钮仍缺名称；表单控件无 `LabeledBy`；存在 18×18/22×22 过小点击区；托盘菜单不可键盘操作 |

### 1.3 缺陷严重级别统计

本次代码级逐视图审计共识别 **20 项明确 UI/UX 缺陷**：
- **P0（严重 / 功能失效或误改丢失数据）**：**5 项**
- **P1（高优先级 / 显著影响日常观感与效率）**：**10 项**
- **P2（中优先级 / 交互打磨、响应式与无障碍）**：**5 项**

---

## 二、已核实 UI/UX 缺陷清单（附精确代码定位）

### 2.1 P0 — 严重缺陷（建议立即修复）

#### [UI-P0-1] 主题强调色切换与窗口表面透明度调节在运行时完全静默失效
- **代码位置**：
  - `src/NetClip.App/App.axaml:7-9`
  - `src/NetClip.App/Services/ThemeAppearanceService.cs:124-129, 189-203`
- **问题根因**：
  `App.axaml` 通过 `<ResourceInclude Source="avares://NetClip/Styles/DesignTokens.axaml" />` 挂载资源字典。在 Avalonia 12 中，`MergedDictionaries` 中的元素类型为 `Avalonia.Markup.Xaml.Styling.ResourceInclude`（仅实现 `IResourceProvider`，真实 `ResourceDictionary` 位于 `ResourceInclude.Loaded` 属性中），并不继承 `ResourceDictionary`。而 `ThemeAppearanceService` 在 `ApplySurfaceOpacity` 和 `UpdateThemeDict` 中直接判断：
  ```csharp
  if (provider is not ResourceDictionary dict) continue;
  ```
  导致循环每次都跳过 `DesignTokens.axaml`。
- **用户影响**：设置页「外观与快捷弹窗」中的 **4 个预设强调色、自定义 HEX、自动同步 Windows 系统强调色** 以及 **60%–100% 弹窗透明度滑块** 在运行时全部无实际视觉变化。
- **修复建议**：解包 `(provider as ResourceInclude)?.Loaded as ResourceDictionary ?? provider as ResourceDictionary`，并补充 Avalonia Headless 单元测试验证资源画刷实际更新。

#### [UI-P0-2] “关于 NetClip & 检查更新”复用首次引导窗，无关闭按钮且会静默覆盖用户配置
- **代码位置**：
  - `src/NetClip.App/Views/TrayPopoverWindow.axaml.cs:190-194`
  - `src/NetClip.App/Views/OnboardingWindow.axaml:42-52, 168-185`
  - `src/NetClip.App/ViewModels/OnboardingViewModel.cs:23-25, 29, 87-113`
- **问题根因**：
  1. 老用户从托盘点击「关于 NetClip & 检查更新」会打开 `OnboardingWindow`，但其 `OnboardingViewModel` 的 3 个复选框（`LaunchAtStartup`、`EnablePasswordManagerShield`、`EnableLanDiscovery`）硬编码默认为 `true`，未读取用户当前设置。
  2. 标题栏无 `×` 关闭按钮，用户点击底部「开始使用 NetClip」或「跳过引导并最小化到托盘」都会执行 `FinishAsync()`，**直接覆写用户的自启开关、局域网开关，并将 `IgnoredApps` 重置为默认 3 项（清空用户手工添加的敏感进程名单）**。
  3. 检查更新获取到 `LatestReleaseUrl` 后，XAML 未提供任何可点击的下载/查看更新按钮。
- **修复建议**：拆出独立的轻量 `AboutDialog`（展示版本号、技术栈、日志目录快捷入口、检查更新与“前往下载”链接）；首次引导窗口仅用于首次启动并补充关闭按钮与回显当前设置。

#### [UI-P0-3] 托盘弹窗「清空全部非置顶历史」无二次确认，一键误触直接清空
- **代码位置**：
  - `src/NetClip.App/Views/TrayPopoverWindow.axaml:179-184`
  - `src/NetClip.App/Views/TrayPopoverWindow.axaml.cs:196-200`
- **问题根因**：工作台与设置页均实现了两步确认，唯独托盘菜单中紧邻「退出 NetClip」的危险操作直接调用 `vm.ClearUnpinnedDirectCommand.Execute(null)`，且窗口立刻 `Hide()` 无撤销入口。
- **用户影响**：用户在托盘想点“退出”时极易误触上一行，瞬间丢失全部未置顶剪贴板历史且无法撤销。
- **修复建议**：在托盘菜单内改为内联两步确认（首次点击切换为“再次点击确认清空”且保持菜单不自动关闭），或改为打开工作台/弹出确认对话框。

#### [UI-P0-4] `ClipEditorDialog` 在隧道阶段拦截 `Esc`，导致取消热键录制时直接关窗丢弃编辑内容
- **代码位置**：
  - `src/NetClip.App/Views/ClipEditorDialog.axaml.cs:18, 45-49`
  - `src/NetClip.App/Controls/HotkeyRecorderBox.cs:25, 277-281`
- **问题根因**：`ClipEditorDialog` 使用 `RoutingStrategies.Tunnel` 监听 `KeyDownEvent`，在子控件 `HotkeyRecorderBox` 处理 `Key.Escape` 之前就执行了 `Close(null)`，未检查 `HotkeyRecorderBox.IsAnyRecording`。
- **修复建议**：在 `OnDialogKeyDown` 处理 `Escape` 前增加 `if (HotkeyRecorderBox.IsAnyRecording) return;`；同时在表单内容有修改时，关闭前提示确认。

#### [UI-P0-5] `QuickPasteWindow` 键盘上下导航缺失 `ScrollIntoView`，且 `Esc` 未优先清空搜索词
- **代码位置**：
  - `src/NetClip.App/Views/QuickPasteWindow.axaml.cs:274-294`
- **问题根因**：
  1. 当焦点位于 `QuickSearchBox` 时，`Up`/`Down` 键通过 `Tunnel` 驱动 `vm.MoveSelection(±1)`，但未调用 `QuickClipList.ScrollIntoView(vm.SelectedEntry)`。当条目超过首屏可见行数（约 7–8 条）后，选中行移出视口，用户完全看不到当前选中项（违反 WCAG 2.2 *Focus Not Obscured*）。
  2. `Escape` 无条件关闭窗口，与 `README.md` 及常规桌面快搜习惯（“有搜索词先清空，空搜索再关闭”）不符。
- **修复建议**：`MoveSelection` 后立即调用 `QuickClipList.ScrollIntoView(vm.SelectedEntry)`；`Escape` 检测到 `!string.IsNullOrEmpty(vm.SearchText)` 时优先清空搜索并保持搜索框聚焦。

---

### 2.2 P1 — 高优先级缺陷

#### [UI-P1-1] `QuickPasteWindow` 缺失 Status Toast、5 秒撤销删除条及 `Ctrl+Z`，且管理员窗口粘贴提示不可见
- **代码位置**：
  - `src/NetClip.App/Views/QuickPasteWindow.axaml`
  - `src/NetClip.App/Views/QuickPasteWindow.axaml.cs`
  - `src/NetClip.App/App.axaml.cs:585-588`
- **问题表现**：
  - `MainWindow.axaml` 底部有 `ShowStatusToast` 与 `HasUndoableDeletion` 撤销条，而 `QuickPasteWindow` 两者皆无且未绑定 `Ctrl+Z`；在快捷弹窗按 `Del` 或点删除按钮后无任何提示也无法撤销。
  - `OnPasteBlockedByElevation` 仅通知 `_mainViewModel`；当工作台处于隐藏状态、用户通过 `QuickPasteWindow` 向管理员终端/IDE 粘贴被 UIPI 拦截时，用户看不到任何反馈。
- **修复建议**：在 `QuickPasteWindow` 底部叠加与 `MainWindow` 一致的轻量化 Toast + 撤销删除条并支持 `Ctrl+Z`；`OnPasteBlockedByElevation` 同时通知活跃窗口（或两者隐藏时触发系统通知/托盘提示）。

#### [UI-P1-2] 4 处核心列表将 `TextTrimming="CharacterEllipsis"` 置于水平 `StackPanel` 中导致省略号截断失效
- **代码位置**：
  - `src/NetClip.App/Views/QuickPasteWindow.axaml:233-250`（`SingleLineSummary`）
  - `src/NetClip.App/Views/WorkbenchView.axaml:328-332`（侧边栏自定义分组名）
  - `src/NetClip.App/Views/WorkbenchView.axaml:379-384`（侧边栏 LAN 节点名）
  - `src/NetClip.App/Views/WorkbenchView.axaml:494-512`（工作台剪辑标题 `WorkbenchDisplayTitle`）
- **问题根因**：在 Avalonia 布局系统中，水平 `StackPanel` 测量子元素时传入 `double.PositiveInfinity` 宽度，导致 `TextTrimming="CharacterEllipsis"` 永远不会触发，超长内容直接溢出或被父容器硬切。
- **修复建议**：将上述 4 处水平 `StackPanel` 替换为 `Grid ColumnDefinitions="Auto,*" ColumnSpacing="..."`，使正文 `TextBlock` 获得确定剩余宽度以正常触发省略号截断。

#### [UI-P1-3] `QuickPasteWindow` 列表第 10+ 项整体左移错位、选中行隐藏置顶/删除/预览、未选中行不显示置顶状态
- **代码位置**：`src/NetClip.App/Views/QuickPasteWindow.axaml:196-217, 260-291`
- **问题表现**：
  1. `Column 0` 仅在 `QuickIndex <= 9` 时可见，第 10 项起 `Auto` 列塌缩为 `0px`，导致第 10 项起整行图标和文字向左偏移约 `46px`，列表视觉纵线断裂。
  2. 行被选中（`IsSelectedInList`）后，右侧操作区仅显示「粘贴 / 纯文本 / ⋮」，原本的「预览 / 置顶 / 删除」图标反而消失；且未选中行固定显示空心 `IconKeepOutline`，无法分辨该条目是否已置顶。
  3. `SingleLineSummary` 对所有内容强制使用 `MonoFontFamily`，导致中文普通文本也以等宽体渲染，弱化了代码与自然语言的视觉区分（设计系统规定正文应使用 `Reddit Sans`，仅代码/路径用 `Reddit Mono`）。
- **修复建议**：序号列设为固定宽度（如 `Width="52"`）或使用 `Opacity="0"` 占位保持列对齐；已置顶条目始终在标题或图标处展示实心红钉 `IconKeep`；按 `IsMonoPreview` 区分正文与代码字体。

#### [UI-P1-4] `QuickPasteWindow` 底部双预览条存在缩略图裁切溢出、空栏占位与重复按钮
- **代码位置**：`src/NetClip.App/Views/QuickPasteWindow.axaml:336-395`
- **问题表现**：
  1. 右侧图片框 `Height="74"`、`Padding="8"`、`BorderThickness="1"`，可用高度仅 `56px`，但内部缩略图写死 `Height="64"`，导致截图被上下裁剪。
  2. 当无任何图片历史时，右栏依然占据 `1*` 宽度显示空白方框；当选中文本时，右栏展示另一条不相关图片，容易引起用户误解“当前选中项带图片”。
  3. 右栏「放大 (Space)」与「OCR」按钮绑定完全相同的 `RequestOpenLightboxCommand` 与参数，语义重复。
- **修复建议**：改为**上下文自适应预览条**——选中文本时整行展示高亮/多行文本预览；选中图片时展示完整清晰缩略图 + 尺寸 + 独立「大图预览」/「一键 OCR 复制」；选中文件时展示路径与有效性摘要。

#### [UI-P1-5] 深色模式下固定状态色对比度严重低于 WCAG 标准，且暗色 `SuccessTextBrush` 语义错位
- **代码位置**：
  - `src/NetClip.App/Styles/DesignTokens.axaml:17-22, 209`
  - `src/NetClip.App/Controls/SyntaxHighlightedTextBlock.cs:30, 43`
- **WCAG 2.1 实测数据**：

| Token / 场景 | 前景色 | 背景色 | 实测对比度 | WCAG 标准 | 结论 |
| :--- | :---: | :---: | :---: | :---: | :---: |
| Dark `SuccessBrush` 状态点 | `#146C2E` | `#191C1D` / `#1D2021` | **2.62:1 / 2.51:1** | ≥ 3.0:1（图形）/ 4.5:1（文本） | ❌ 不达标 |
| Dark `WarningBrush` 暂停点 | `#8C5000` | `#191C1D` | **2.66:1** | ≥ 3.0:1 | ❌ 不达标 |
| Dark `InfoBrush` | `#004978` | `#191C1D` | **1.82:1** | ≥ 3.0:1 / 4.5:1 | ❌ 严重不达标 |
| Light 代码行号 `LightLineNum` | `#8A939E` | `#FFFFFF` | **3.11:1** | ≥ 4.5:1 | ❌ 偏低 |
| Dark 代码行号 `DarkLineNum` | `#6E7681` | `#0C0F10` | **4.19:1** | ≥ 4.5:1 | ⚠️ 略低 |
| Light `MutedTextBrush` | `#757778` | `#F8F9FA` | **4.27:1** | ≥ 4.5:1 | ⚠️ 略低 |
| Dark `SuccessTextBrush` | `#9ECBFA` | `#111415` | 11.4:1 | 绿色成功语义 | ❌ 与蓝色 `SecondaryBrush` 同色，丢失成功语义 |

- **修复建议**：将 `SuccessBrush` / `WarningBrush` / `InfoBrush` 移入 `ThemeDictionaries`（Dark 建议分别使用 `#57D17B`、`#F5B959`、`#7CC4FF`）；Dark `SuccessTextBrush` 改用高对比薄荷绿 `#7EE787`；调深 Light 行号至 `#636C76`（`5.3:1`）并调亮 Dark 行号至 `#7D8590`（`5.2:1`）。

#### [UI-P1-6] 6 个无边框浮窗的 `BoxShadow` 被窗口边界完全裁剪，缺少悬浮层级感
- **代码位置**：
  - `QuickPasteWindow.axaml:19-24`、`ClipEditorDialog.axaml:18-23`、`LanPeerPairingDialog.axaml:17-22`、`OnboardingWindow.axaml:15-20`、`QuickPasteLightboxWindow.axaml:19-24`、`TrayPopoverWindow.axaml:21-32, 80-86`（`SettingsWindow.axaml` 则完全未设置阴影）
- **问题根因**：上述 `WindowDecorations="None"` 窗口均把 `BoxShadow` 写在 `Margin="0"` 且 `ClipToBounds="True"` 的最外层 `Border` 上，阴影全部绘制在窗口客户区之外而被系统直接裁掉，浮窗仅靠 1px 细边与桌面背景分离。
- **修复建议**：在 Windows 11 平台优先启用原生 DWM 阴影（通过 `DwmExtendFrameIntoClientArea` / 非客户端框架）或对非最大化浮窗外层预留透明阴影缓冲区（如 `Padding="16,12,16,20"` 并相应调整 `BorderlessWindowResizeHelper` 命中区域）。

#### [UI-P1-7] 工作台代码检视器把行号直接拼接到正文，导致划词复制代码时混入行号
- **代码位置**：
  - `src/NetClip.App/ViewModels/MainWindowViewModel.Fluent.cs:331`
  - `src/NetClip.App/Views/WorkbenchView.axaml:739-752`
- **问题表现**：`InspectorNumberedCode` 将 `" 1  SELECT ..."` 拼为单一字符串渲染在 `SyntaxHighlightedTextBlock` 中；开发者拖动选中几行代码按 `Ctrl+C` 时，剪贴板里会夹带每行开头的行号与空格，迫使用户切换至“源码”标签再复制。
- **修复建议**：在「预览」视图使用两列布局（左列不可选中的等宽行号 `TextBlock` + 右列纯代码 `SyntaxHighlightedTextBlock`，仅在关闭自动换行或逐行渲染时对齐），保证划词复制永远是干净代码。

#### [UI-P1-8] 工作台 PNG 检视器三项体验缺陷（放大糊图、画布锁死 260px、关闭 OCR 留 60% 空白）
- **代码位置**：
  - `src/NetClip.App/ViewModels/ClipboardEntryViewModel.cs:206`
  - `src/NetClip.App/Views/WorkbenchView.axaml:909-985`
- **问题表现**：
  1. `InspectorZoomPreviewImage` 绑定了 `decodeWidth: 760` 的 `SelectedEntry.FullImage`，当用户将 2K/4K 截图放大至 150%–400% 时，实际是在拉伸一张 760px 低清图，文字与像素严重糊化。
  2. 图片预览容器写死 `Height="260"`，在大屏/最大化窗口下无法利用垂直空间。
  3. 下方工具输出区 `Grid ColumnDefinitions="1.5*,1*"` 在用户关闭 OCR 面板（`IsImageOcrPanelActive = false`）时，左列依然保留 `1.5*`（60%）空白，右侧取色卡悬在右下角 40% 窄列中；且画布上 `Cursor="Cross"` 始终常驻（即使未开启像素取色）。
- **修复建议**：进入缩放模式时按需加载全分辨率位图；画布高度改为自适应（`MinHeight="240"` 且放于 `*` 行）；动态折叠 OCR 列宽或改用垂直/自适应布局；仅在 `IsEyedropperActive == true` 时切换为十字光标。

#### [UI-P1-9] 生产界面泄漏多处设计稿规格标题、C# 接口名及过时交互文案
- **代码位置与清单**：
  1. `WorkbenchView.axaml:553` — `"场景 A · 搜索无匹配"`（Stitch 线框稿标注，应改为 `"搜索无匹配"`）
  2. `WorkbenchView.axaml:1171` — `"场景 B · 文件路径失效"`（应改为 `"文件路径不可访问"`）
  3. `SettingsWindow.axaml:646` — `"场景 C · 局域网同步异常"`（应改为 `"局域网同步连接异常"`）
  4. `WorkbenchView.axaml:953` — `"OCR 识别文本 (IOcrService)"`（暴露内部 C# 接口名，应改为 `"Windows 离线 OCR 识别文本"`）
  5. `OnboardingWindow.axaml:149` — `"Ctrl+1..6 直贴"`（与实际 `Ctrl+1..9` 能力不符）
  6. `QuickPasteLightboxWindow.axaml:170` — `"Esc 返回快捷弹窗"`（从工作台打开灯箱时应显示 `"Esc 关闭预览"`）
  7. `ClipEditorDialog.axaml:80` — `"永久置顶 (永不自动清理)"`（P1 已将 `NeverAutoDelete` 与 `IsPinned` 解耦，文案未同步更新，应拆分为或改为 `"永不自动清理（免过期/免淘汰）"`）

#### [UI-P1-10] 设置中心残留 2 个假开关、信息架构重复、窗口内热键录制无反馈、短配对码无法生成
- **代码位置**：
  - `src/NetClip.App/Views/SettingsWindow.axaml:150-298, 324, 490-494, 627, 748-780, 894-903, 995-998`
  - `src/NetClip.App/ViewModels/SettingsViewModel.cs:197, 247, 525-535`
  - `src/NetClip.App/ViewModels/LanPeerPairingViewModel.cs:225`
- **具体问题**：
  1. **残留假开关**：`TrayBadgeAndSoundEnabled`（全项目 0 消费）与 `AutoCompressLargeImages`（仅影响 `ImageCompressionStatusLabel` 文字显示，未做任何压缩）仍然挂在设置页中，损害用户信任。
  2. **描述与实现不符**：`HoverBubblePreviewEnabled` 描述称“在快捷弹窗列表右侧浮动展示多行源码或截图缩略图”，实际仅为普通纯文本 `ToolTip`（无截图缩略图、非右侧停靠）。
  3. **Tab 信息重复**：Tab 1「常规与规则」完整重复了 Tab 3「忽略敏感进程名单」卡片与 Tab 4「局域网同步节点」列表，用户易困惑两处修改是否同步。
  4. **窗口内快捷键录制盲区**：Tab 2 下半部 5 项窗口内快捷键点击「录制」后，既无 `HotkeyRow.recording` 视觉高亮，也无“请按键...”提示、取消键与清除键；顶部热键汇总圆点 `<Ellipse Fill="{DynamicResource SuccessBrush}" />` 硬编码绿色，出现系统热键冲突时不会变黄/变红。
  5. **短配对码闭环缺失 & 密钥显隐不一致**：`LanPeerPairingViewModel.BuildLocalPairingCode()` 已写好但全 UI 0 调用，用户无法从本机复制 `NC2-...` 配对码；设置 Tab 4 明文显示共享密钥，而 `LanPeerPairingDialog` 用黑点遮罩且无显示/隐藏眼睛按钮。
  6. **交互细节缺失**：选择「纯色无透明」时透明度滑块未禁用；预设色板 Tooltip 硬编码 `"深绯红 (当前)"`；无未保存更改标识与 `Ctrl+S` 快捷保存；按 `Alt+F4` 关闭窗口时未调用 `Cancel()` 恢复实时预览的外观。

---

### 2.3 P2 — 中优先级缺陷

#### [UI-P2-1] 交互状态层与微动效缺失，键盘焦点环导致 2px 布局抖动
- **代码位置**：`src/NetClip.App/Styles/Controls.axaml:88-330, 704-718`
- **问题表现**：
  - `netclip_fluent_design_system.md` 明确规定状态切换 `80ms ease-out`、面板入场 `160ms` / 离场 `110ms`，但 `Controls.axaml` 与全部 View 中 **0 处使用 Avalonia `Transitions`**，所有状态均为 0ms 硬跳变。
  - `BtnSecondaryFilled`、`BtnSubtle`、`BtnLinkSecondary`、`BtnTertiary`、`BtnDestructive`、`BtnIcon` 均缺少 `:pressed` 反馈态；所有自定义按钮类均未定义 `:disabled` 视觉样式（透明度和禁用光标）。
  - `Button:focus-visible` 动态设置 `BorderThickness="2"`、`ListBoxItem:focus-visible` 改为四边 `1.5`、`ThemeCard.active` 边框从 `1` 变 `2`，会在聚焦/选中瞬间压缩内部内容导致 1–2px 抖动。
  - `CheckBox:focus-visible` 与 `ToggleSwitch:focus-visible` 仅在外层设置 `BorderBrush`（外层无边框宽度），视觉上几乎看不到焦点环。
- **修复建议**：为按钮/列表项添加 80ms `BrushTransition`；改用固定 `BorderThickness`（透明边框占位）或 `FocusAdorner` 绘制外轮廓焦点框以零抖动呈现；补齐所有按钮 `:pressed` 与 `:disabled` 样式；为 `CheckBox` / `ToggleSwitch` 定制模板内焦点框。

#### [UI-P2-2] 多项已有后端/控件能力未接入视图（搜索高亮、非法正则报错、分页加载进度）
- **代码位置**：
  - `src/NetClip.App/Controls/SearchHighlight.cs`（全项目 0 XAML 引用）
  - `src/NetClip.App/ViewModels/MainWindowViewModel.cs:112, 232, 504`（`HasInvalidRegex`、`IsLoadingMore`、`LoadMoreButtonText` 在视图中 0 引用）
- **问题表现**：输入搜索词后列表不高亮命中片段；开启正则模式输入非法表达式（如 `(unclosed`）时列表直接显示“未找到匹配”而非明确指出正则语法错误；向下滚动加载更多历史时无加载状态提示，用户也不知道当前加载了 `100 / 3,420` 条。

#### [UI-P2-3] 响应式与窗口形态打磨不足（无 `GridSplitter`、折行零间距、最大化圆角残留、`HotkeyRecorderBox` 无法撑满）
- **代码位置**：
  - `WorkbenchView.axaml:95, 190`、`MainWindow.axaml:21`、`QuickPasteWindow.axaml:152-173, 405-437`
  - `HotkeyRecorderBox.cs:190-198`、`LanPeerPairingDialog.axaml:11, 184`
- **问题表现**：
  - 工作台三栏 `220,1*,1.35*` 无 `GridSplitter`，用户无法按屏幕尺寸调节列宽。
  - `QuickPasteWindow` 格式过滤芯片与 `WorkbenchView` 顶栏 `WrapPanel` 按钮均只设了右边距 `Margin="0,0,6,0"` 漏掉下边距，窗口缩窄折行时上下两行紧贴粘连。
  - `MainWindow` 最大化后外框仍保留 `CornerRadius="8"` 与 `1px` 边框，且最大化按钮图标始终为 `IconCropSquare`（不切换为还原图标）。
  - `QuickPasteWindow` 在 `MinWidth="680"` 时底栏状态文案无 `TextTrimming`，易被右侧 4 个按钮挤压裁切。
  - `HotkeyRecorderBox` 根布局采用水平 `StackPanel`，导致在 `ClipEditorDialog` 网格列中无法拉伸与左侧 `TextBox` 对齐；`LanPeerPairingDialog` 握手失败反馈文字始终使用蓝色 `SecondaryBrush` 而非错误色 `ErrorBrush`。

#### [UI-P2-4] 无障碍（WCAG 2.2）覆盖不完整且存在多处过小点击热区
- **代码位置**：全项目 Views
- **问题表现**：
  - 仅 15 个图标按钮配置了 `AutomationProperties.Name`；其余 20+ 纯图标/色块按钮（如 `ClipEditorDialog` / `LanPeerPairingDialog` 关闭键、工作台“新建分组”/“清除搜索”/“复制此路径”、快捷弹窗行内“⋮/置顶/删除”、设置页“移除进程 ×”/“移除节点”/“清除热键”/4 枚强调色圆点、`MainWindow` 关闭撤销条 `×`）对屏幕阅读器不可读；全部表单输入缺少 `AutomationProperties.LabeledBy`。
  - 多处按钮尺寸低于桌面 28–32px / WCAG 24×24px 底线：`SettingsWindow` 忽略进程标签删除键 `18×18`、`WorkbenchView` 清除搜索键 `22×22`、`QuickPasteWindow` 清除搜索键 `24×24`。
  - `TrayPopoverWindow` 缺少 `KeyDown` 处理（无法按 `Esc` 关闭或用上下键导航菜单）。

#### [UI-P2-5] 右键「特殊粘贴」21 项单级平铺过长，且非文本条目未禁用文本转换、快捷键文案硬编码
- **代码位置**：`src/NetClip.App/Services/ClipboardContextMenuFactory.cs:25-39, 106-137`
- **问题表现**：
  - 「特殊粘贴」单级子菜单包含 21 项 + 4 条分隔线，在 1080p@150% 缩放下极易超出屏幕高度且难以扫视。
  - 右键点击图片或文件条目时，「特殊粘贴」中的全部文本转换（如转大写、格式化 SQL、Base64）仍然处于可用状态。
  - 右键菜单中 `Shift+Enter`、`Ctrl+P` 等快捷键展示为硬编码字符串，不会跟随用户在设置页修改的窗口内快捷键同步更新。

---

## 三、高价值 UI/UX 增强建议（Enhancement Opportunities）

以下增强方向面向 NetClip“Windows 11 开发者高性能剪贴板工作台”核心定位，按用户感知价值与实施性价比分组：

### 3.1 搜索与快捷粘贴体验升级（最高频入口）

1. **搜索命中高亮 + 前缀语法引导 + 实时正则校验**：
   - 将已建好的 `SearchHighlight` 附加属性接入 `QuickPasteWindow` 与 `WorkbenchView` 列表正文，命中关键词使用柔和强调色底纹高亮。
   - 搜索框内联绑定 `HasInvalidRegex`：正则语法非法时边框切为 `ErrorBrush`，并在搜索框下方/右侧展示简短错误原因气泡（如“未闭合括号 `(`”）。
   - 在搜索框为空且聚焦时，可提供一行轻量筛选提示芯片（如 `type:json` / `type:sql` / `app:code` / `lan:` 一键插入），显著降低高级检索学习门槛。
2. **上下文自适应预览条 + 极简紧凑模式**：
   - 将 `QuickPasteWindow` 底部固定双栏改为按选中条目类型自适应渲染（文本显示 4–5 行语法着色预览；图片显示无裁切缩略图 + 分辨率 + 「大图预览」/「一键 OCR」；文件显示路径列表与有效计数）。
   - 支持用户一键收起底部预览条（并持久化偏好），满足极速键盘党“一屏看 12+ 条历史”的诉求。
3. **语义化富视觉微预览**：
   - **色值剪辑**（`#RRGGBB` / `rgb(...)` / `hsl(...)`）：在列表行和检视器中自动附带一枚 `14×14` 真实色块预览（极受前端/设计开发者欢迎）。
   - **URL 剪辑**：提取域名徽章并在检视器/右键菜单提供「在默认浏览器打开」快捷动作。
   - **剪辑列表分页状态条**：在 `QuickPasteWindow` / `WorkbenchView` 列表底部增加轻量状态提示（“正在加载更多...” / “已展示 100 / 2,450 条 · 继续滚动加载”）。

### 3.2 工作台与开发者检视器增强

1. **可调三栏布局与窗口状态记忆**：
   - 在侧边栏/列表、列表/检视器之间加入 4px 宽 `GridSplitter`（悬停高亮细线），并持久化三栏比例及工作台窗口大小/位置/最大化状态。
2. **工具栏降噪与上下文操作浮条**：
   - 当前顶栏堆积 11 个按钮，视觉重心分散。建议将批量操作（「合并粘贴」「顺序队列」「移入分组」「导出选中」「删除选中」）在有勾选条目时聚合到列表顶/底部的**上下文批量操作栏**，顶栏只保留「新建剪辑」「差异对比」「清空非置顶」等高频全局动作，同时为无选中项的动作补齐禁用态。
3. **代码检视器进阶体验**：
   - 拆分独立不可选中的行号槽 + 正文区；
   - 增加检视器内快速过滤/定位关键词（`Ctrl+Shift+F`）与“展开全部行”（当前超长文本截断后无一键展开按钮）；
   - 「压缩」/「格式化」按钮按当前 `SemanticClipKind` 智能显隐或动态改名（如 JSON 显示“美化 / 压缩 JSON”，SQL 显示“格式化 SQL”，含 `{{...}}` 时高亮提示“展开模板”）。
4. **图片检视器与灯箱专业化**：
   - 透明通道 PNG 背景改用经典浅/深棋盘格纹理（直观展现 Alpha 透明区域）；
   - 缩放 >100% 时支持**鼠标左键拖拽平移（Drag-to-Pan）**（非取色模式）与 Ctrl+滚轮缩放；
   - 灯箱支持快捷键直接「复制 OCR 文本」（如 `Ctrl+Shift+C`）及 `←`/`→` 切换上一张/下一张截图，无需关闭再重开。

### 3.3 局域网同步与多设备协作体验闭环

1. **一键分享本机短配对码（`NC2-...`）**：
   - 在设置页 Tab 4「局域网同步与加密」和 `LanPeerPairingDialog` 中增加「复制本机配对码」按钮（调用已有 `LanPeerPairingViewModel.BuildLocalPairingCode` + 本机首选局域网 IPv4），实现两台机器 5 秒零手敲配对。
2. **密钥安全展示与对端状态可视化**：
   - 共享密钥输入框统一默认掩码并配备“显示/隐藏”眼睛图标与“复制密钥”按钮；
   - 侧边栏与配对弹窗的对端节点显示上次同步时间、双向/单向方向图标与错误详情 Tooltip。

### 3.4 视觉精致度、微动效与 Win11 原生体验

1. **遵循设计系统的克制微动效**：
   - 为按钮、侧边栏 `NavItem`、芯片、列表行添加 `80ms` 背景与边框 `BrushTransition`；
   - 为浮动 Toast、撤销条、托盘 LAN 子菜单与内联新建分组卡片添加 `140–160ms` 淡入/微位移，且统一检测系统动画开关以尊重“减弱动态效果”。
2. **设置中心信息架构重组**：
   - 清理 Tab 1 与 Tab 2/3/4 的重复卡片：Tab 1 专注「启动、去重、粘贴行为与快捷入口概览（仅摘要+跳转）」，完整列表与编辑收口至对应专题 Tab；
   - 移除或真正实现 2 个假开关（`TrayBadgeAndSoundEnabled`、`AutoCompressLargeImages`），做到“界面上每个开关都 100% 真实生效”；
   - 增加「未保存更改」底栏提示点、支持 `Ctrl+S` 保存、关闭/取消时若有未保存改动给出确认，并在 `OnClosing` 兜底回滚外观预览。
3. **右键「特殊粘贴」二级分组**：
   - 将 21 项拆分为 4 组逻辑清晰的子分类（**大小写转换 (6)**、**空白与代码整理 (8)**、**粘贴增强 (3)**、**动态生成与模板 (3)**），同时在顶部保留最近使用的 2–3 项“常用转换”。

### 3.5 UI 工程化与可持续维护建议

1. **拆分巨型 XAML 文件**：
   - `WorkbenchView.axaml`（1,217 行）拆分为 `WorkbenchTitleBar`、`WorkbenchSidebar`、`ClipListPane`、`TextInspectorView`、`ImageInspectorView`、`FileInspectorView`；
   - `SettingsWindow.axaml`（1,086 行）按 6 个 Tab 拆分为独立 `UserControl`；
   - `Controls.axaml`（721 行）按 `Typography.axaml`、`Buttons.axaml`、`Inputs.axaml`、`Lists.axaml` 模块化拆分并用 `StyleInclude` 引入。
2. **引入 UI 自动化回归测试（`Avalonia.Headless.XUnit`）**：
   - 针对本次发现的典型纯 UI 回归（`ResourceInclude` 主题色/透明度不生效、Tunnel `Esc` 误关窗口、列表 `ScrollIntoView`、状态色对比度、无障碍名称完整性）建立自动化测试门禁。
3. **清理冗余 UI 依赖与死代码**：
   - 移除未使用的 `Avalonia.Fonts.Inter` 包引用；清理 `MainWindowViewModel.cs` 中旧单窗体模式遗留字段与命令。

---

## 四、建议分阶段跟进路线图（Checklist）

> 便于后续按阶段排期推进与打勾验收。

### Stage U1 — P0 缺陷止血与核心交互修复 ✅ **已完成（2026-12-05）**
- [x] 修复 `ThemeAppearanceService` 解包 `ResourceInclude.Loaded`，使强调色与表面透明度真正生效
- [x] 拆分独立 `AboutDialog`（含新版 Release 跳转链接），不再复用 `OnboardingWindow`，为 `OnboardingWindow` 补齐关闭按钮与设置回显
- [x] 为 `TrayPopoverWindow`「清空全部非置顶历史」增加二次确认防误触（并支持 `Esc` 取消/关闭）
- [x] 修复 `ClipEditorDialog` 按 `Esc` 忽略 `HotkeyRecorderBox.IsAnyRecording` 导致误关窗的问题（同时优先收起内联新建分组条）
- [x] 为 `QuickPasteWindow` 上下键与 `PageUp`/`PageDown` 导航补齐 `ScrollIntoView`，并让 `Esc` 优先清空非空搜索词
- [x] 新增 `tests/NetClip.Tests/UiP0FixesTests.cs`（5 项回归测试），全量 `117 / 117` 通过，Release (`TreatWarningsAsErrors=true`) `0 Error / 0 Warning`

### Stage U2 — P1 视觉/布局缺陷清理与文案修正 ✅ **已完成（2026-12-05）**
- [x] 为 `QuickPasteWindow` 补齐 Status Toast、5 秒撤销删除条及 `Ctrl+Z`，修复 UIPI 提示同时广播至 `_quickPasteViewModel` 与 `_mainViewModel`
- [x] 修复 4 处水平 `StackPanel` 内 `TextTrimming` 截断失效，改用 `Grid ColumnDefinitions="Auto,*"`
- [x] 修复 `QuickPasteWindow` 第 10+ 项固定 54px 序号轨对齐、选中行保留置顶/删除/预览、未选中行区分已置顶实心红钉及正文/等宽字体分离（`ClipSummary` / `mono`）
- [x] 重构 `QuickPasteWindow` 底部预览条为上下文自适应预览（文本 / 无裁切 96×58 缩略图 + 独立一键 OCR 复制 / 文件引用列表）
- [x] 将 `SuccessBrush`/`WarningBrush`/`InfoBrush` 迁入 Light/Dark 主题字典修复 WCAG 对比度，修正 Dark `SuccessTextBrush` 为 `#7EE787` 绿色语义及代码行号对比度（`>5.2:1`）
- [x] 接入 Windows 11 原生 DWM 圆角与投影（`ThemeAppearanceService.NativeRoundedShadowHook` -> `TryEnableRoundedGlassWindow`）并为 `TrayPopoverWindow` 预留 `14/12/14/18px` 阴影缓冲区
- [x] 拆分工作台代码检视器非可选中行号槽与干净正文区（`BuildSeparatedCodeAndLineNumbers`），自动换行时隐藏行号槽杜绝行号漂移与划词带行号
- [x] 修复工作台 PNG 检视器放大按需全分辨率解码（`decodeWidth: 0`）、自适应 `*` 画布高度、可折叠全宽 OCR 卡片及条件十字光标（仅取色开启时生效）
- [x] 清理全部 7 处设计稿/接口名/过期文案（“场景 A/B/C”、`IOcrService`、`Ctrl+1..6`、“永久置顶”等）
- [x] 整治设置中心与配对弹窗：移除 2 个假开关、去重 Tab 1 卡片、补全窗口内 5 项热键录制高亮与真实冲突红点、露出「复制本机配对码 (`NC2-...`)」、统一密钥掩码与显隐切换、纯色模式禁用透明度滑块、`Ctrl+S` 保存与 `OnClosing` 预览回滚
- [x] 新增 `tests/NetClip.Tests/UiP1FixesTests.cs`（4 项回归测试），全量 `121 / 121` 通过，Release (`TreatWarningsAsErrors=true`) `0 Error / 0 Warning`

### Stage U3 — P2 动效、响应式、无障碍与高价值增强 ✅ **已完成（2026-12-05）**
- [x] 在 `Controls.axaml` 引入 80ms `BrushTransition`/`DoubleTransition` 动效、补齐全套 `:pressed`/`:disabled` 状态层、用零抖动 `FocusAdorner` 替换布局跳动焦点边框并固定 `ThemeCard` 2px 边框宽度
- [x] 接入 `SearchHighlight` 关键词高亮（高对比 `PrimaryContainerBrush`）、`HasInvalidRegex` + `RegexErrorMessage` 实时内联报错提示及列表底部分页加载进度/手动加载条
- [x] 工作台加入两条可拖拽 `GridSplitter`（`PaneSplitter`）调宽、最大化动态去圆角与还原图标切换（`IconFilterNone`）、修复窄窗 `WrapPanel` 折行下边距、修复 `HotkeyRecorderBox` `Grid` 拉伸与 `F13–F24`/OEM 键映射
- [x] 补齐全部剩余纯图标按钮的 `AutomationProperties.Name`，放大过小点击热区至 `24–28px`，为 `TrayPopoverWindow` 补齐 `↑`/`↓` 方向键菜单焦点循环导航
- [x] 将右键「特殊粘贴」21 项重组为 4 个逻辑二级分类（大小写转换 / 空白与代码整理 / 粘贴增强 / 动态生成与模板），非文本条目自动禁用文本转换，并动态同步设置中自定义的快捷键文案
- [x] 落地高价值体验增强：HEX/RGB 色值 `14×14` 实时色块微预览、HTTP/HTTPS 链接一键浏览器打开（工作台顶栏 + 右键菜单）、PNG 透明通道棋盘格画布（`CheckerboardBrush`）与缩放拖拽平移（工作台 + 灯箱）、灯箱 `Ctrl+Shift+C` 一键复制 OCR 文本
- [x] 新增 `tests/NetClip.Tests/UiP2FixesTests.cs`（19 项回归测试），全量 **`140 / 140` 通过**，Release (`TreatWarningsAsErrors=true`) `0 Error / 0 Warning`

> 后续可选工程演进（非缺陷）：拆分巨型 XAML 为子组件、引入 `Avalonia.Headless.XUnit` 无头视图级测试。
