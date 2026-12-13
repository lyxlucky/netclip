# NetClip 设置中心（SettingsWindow）六大 Tab 页签深度审计与 UI/UX 优化报告

> **审计日期**：2026-12-06  
> **审计基线**：.NET 10 + Avalonia 12.1.2 + FluentTheme（继 `docs/ui-ux-audit-report.md` Stage U1–U3、`docs/tray-ui-ux-audit-report.md` 及 `SettingsGeneralTabTests` 完成后的当前代码基线）  
> **审计范围**：
> - 设置中心视图与交互：`src/NetClip.App/Views/SettingsWindow.axaml`（1,991 行）、`src/NetClip.App/Views/SettingsWindow.axaml.cs`（390 行）
> - 设置状态管理与子弹窗：`src/NetClip.App/ViewModels/SettingsViewModel.cs`（2,333 行）、`src/NetClip.App/ViewModels/GroupAndRuleViewModels.cs`、`src/NetClip.App/Views/LanPeerPairingDialog.axaml`、`src/NetClip.App/ViewModels/LanPeerPairingViewModel.cs`
> - 核心模型、校验与运行时消费链路：`src/NetClip.Core/Models/AppSettings.cs`、`src/NetClip.Core/Services/AppSettingsSanitizer.cs`、`HotkeyParser.cs`、`SemanticClassifier.cs`、`ClipboardHistoryService.cs`、`PasteExecutionCoordinator.cs`
> - 应用层与平台/基础设施接线：`src/NetClip.App/App.axaml.cs`、`ThemeAppearanceService.cs`、`InWindowShortcutMatcher.cs`、`Controls/HotkeyRecorderBox.cs`、`Views/QuickPasteWindow.axaml.cs`、`Views/MainWindow.axaml.cs`、`ViewModels/MainWindowViewModel.{cs,Latex.cs,UrlPreview.cs}`、`Infrastructure/Data/{DataTransferService,SqliteSettingsRepository,StoragePathResolver}.cs`、`Infrastructure/Sync/{LanSyncService,LanCryptoHelper}.cs`、`Infrastructure/UrlPreview/UrlPreviewService.cs`、`Infrastructure/Logging/NetClipLoggingRuntime.cs`、`Platform.Windows/{WindowsStartupService,WindowsGlobalHotkeyService}.cs`
> - 样式与设计参考稿：`src/NetClip.App/Styles/{DesignTokens,Controls}.axaml`、`docs/stitch_avalonia_clipboard_manager/{03_settings_center,05_appearance_general,06_storage_maintenance,11_settings_dark,13_appearance_dark,14_storage_dark,20_hotkeys_shortcuts,21_hotkeys_dark,24_lan_peer_pairing,netclip_fluent_design_system.md}`
>
> **参考标准**：WCAG 2.2 AA 无障碍与键盘导航规范、Windows 11 Fluent Design System v2、Avalonia 12 最佳实践、UI/UX Pro Max 桌面表单与交互规范

---

## 一、执行摘要与健康度总览

### 1.1 设置中心架构与运行链路概览

NetClip 的设置中心由单一无边框窗口 `SettingsWindow`（`1060×740`，`MinWidth="880"` / `MinHeight="580"`）与单一巨型 `SettingsViewModel`（2,333 行）承载全部 **6 个左侧导航页签**。前期针对 Tab 1（常规与规则）及全局外观引擎已进行过专项加固（对应 `SettingsGeneralTabTests.cs`），因此 Tab 1 在无障碍标注、文本换行、草稿脏态追踪与规则沙盒方面成熟度明显高于 Tab 2–6；但在全页签逐行代码追踪中，仍核实出多处**功能断裂、前后端契约失步、状态反馈失真、信息架构混乱与无障碍大面积缺口**。

```mermaid
flowchart LR
    Shell["SettingsWindow Shell\n顶栏 + 240px 侧栏 + Ctrl+K 搜索 + 底栏"]
    Draft["草稿缓冲模式\n(需点「应用 / 保存并关闭」)"]
    Immediate["立即落库/系统写入模式\n(绕过草稿与「取消」)"]

    T1["Tab 1 常规与规则\n自启/托盘/去重 + Auto-Rules"]
    T2["Tab 2 快捷键与热键\n4 全局热键 + 5 窗口内快捷键"]
    T3["Tab 3 监听过滤与隐私\n忽略进程 + 模拟粘贴 + 终端规则 + URL 隐私"]
    T4["Tab 4 局域网同步与加密\n监听/密钥/策略 + 已配对节点"]
    T5["Tab 5 外观与快捷弹窗\n主题/强调色/材质/字体/弹窗/LaTeX"]
    T6["Tab 6 存储配额与清理\nKPI/迁移/配额/维护/诊断日志"]

    Shell --> T1 & T2 & T3 & T4 & T5 & T6
    T1 -. "Auto-Rules / 修复自启" .-> Immediate
    T4 -. "配对节点增删启停" .-> Immediate
    T6 -. "VACUUM / 迁移 / 清理" .-> Immediate
    T1 & T2 & T3 & T4 & T5 & T6 --> Draft

    Draft --> Save["SaveSettingsCoreAsync\nSqliteSettingsRepository + 服务联动"]
    Save -. "冲突状态 readonly 不回流" .-> T2
    Save -. "监听状态/错误卡漏刷新" .-> T4
    Save -. "KPI 指标漏刷新" .-> T6
```

### 1.2 分页签多维度健康度评分卡

| 审计模块 | 综合评分 | 现状亮点 | 主要缺陷与短板 |
| :--- | :---: | :--- | :--- |
| **共享外壳与跨页签体验** | ★★★☆☆ (3.1/5) | 支持 `Ctrl+1..6` / `Ctrl+Tab` / `Ctrl+S` / `Ctrl+K`、未保存放弃确认、最大化去圆角、跨页签状态徽章 | **42 处**直接赋值 `StatusBannerText` 破坏语义色；`Ctrl+K` 搜索不能键盘选/不定位卡片/按 `Esc` 误关窗；JSON 导入丢弃 `autoRules`；草稿与立即持久化混排 |
| **Tab 1：常规与规则** | ★★★★☆ (3.8/5) | 12/12 表单控件全无障碍标注、内置实时规则测试沙盒、启动路径异常检测、`TextWrapping` 完整 | 开机自启硬编码 `--minimized` 与 `StartMinimizedToTray` 冲突；`DisabledByTaskManager` 修复缺闭环；规则删除无确认；`SourceApp` 表单左列空洞；热键概览「全部恢复默认」越界 |
| **Tab 2：快捷键与热键** | ★★☆☆☆ (2.1/5) | 支持行内录制高亮、NetClip/Ditto 方案切换、Win 键开关 | **3 项 P0**：`InWindowQuickPasteRange` 为假录制项（0 消费）；OEM 标点/`F13–F24` 录制产出 `"Ctrl+"` 保存时静默解绑；冲突态 `readonly` 永不刷新且无重复热键校验；搜索框不筛 5 项窗口内热键；窄窗搜索框压至 30px |
| **Tab 3：监听过滤与隐私** | ★★★☆☆ (2.9/5) | Windows 隐私格式 Fail-Closed 保护清晰、URL SSRF 与敏感参数策略完整 | 粘贴行为与终端规则错放隐私页；`.exe` 未归一化导致终端规则被旧项遮蔽失效；L1 内存缓存绕过新隐私策略；离线禁用/关闭自动粘贴后子项未禁用；缺回车添加与空态；0 处进程选择器 |
| **Tab 4：局域网同步与加密** | ★★☆☆☆ (2.2/5) | 具备短配对码复制、防火墙脚本、多网卡首选、白名单/心跳/日志全套能力 | **2 项 P0**：短密钥保存未校验致 UI 与后台密钥静默分裂；点「应用」后监听状态/红卡不刷新且 `PORT_BIND_FAILED` 重试无效；新增配对读旧配置而非草稿；删节点/换密钥无确认；5 列密钥行窄窗压扁 |
| **Tab 5：外观与快捷弹窗** | ★★★☆☆ (3.0/5) | 实时预览 + 取消自动回滚完善，覆盖浅/深/系统、Mica/Acrylic/Solid、字体、密度与 LaTeX | 开系统色同步后点自定义 HEX 假预览；纯色模式读数与文案矛盾；色板双按钮切显隐致 4px 跳动且丢焦点；副标题硬编码 `Ctrl + ~`；缺实时微预览卡；11/12 控件缺无障碍名 |
| **Tab 6：存储配额与清理** | ★★★☆☆ (2.8/5) | SQLite 在线备份迁移、VACUUM + 孤儿图清理、脱敏诊断包与结构化日志基础扎实 | 迁移后「打开目录」仍开旧目录、便携模式未前置禁用；启动日志覆盖/30 分钟降级状态完全不可见且重启复燃；降配额立即删数据无预警且 KPI 不刷新；耗时 I/O 无忙态锁 |

### 1.3 缺陷严重级别统计

本次全量逐页签代码审计共核实 **32 项明确缺陷**（均附精确文件行号与可复现链路）：

| 严重级别 | 数量 | 分布明细 |
| :--- | :---: | :--- |
| **P0 — 严重缺陷**（核心功能失效、数据/密钥静默错乱、死按钮） | **5 项** | Tab 2（3 项：`TAB2-P0-1` ~ `3`）、Tab 4（2 项：`TAB4-P0-1` ~ `2`） |
| **P1 — 高优先级缺陷**（状态失真、边界错误、架构/校验缺口、显著体验受损） | **19 项** | 共享外壳（4）、Tab 1（2）、Tab 2（2）、Tab 3（3）、Tab 4（2）、Tab 5（3）、Tab 6（3） |
| **P2 — 中优先级缺陷**（UI/UX 打磨、响应式拥挤、无障碍达标、视觉一致性与工程化） | **8 项** | 共享外壳（2）、Tab 1–6 各 1 项 |
| **合计** | **32 项** | — |

---

## 二、跨页签系统性问题与共享外壳审计（Shell & Cross-Tab）

### 2.1 P1 — 共享外壳与跨页签架构缺陷

#### [SET-P1-1] 42 处直接赋值 `StatusBannerText` 绕过 `SetStatus()` 导致语义色错乱，叠加底栏硬裁切与错误按钮文案
- **代码位置**：
  - `src/NetClip.App/ViewModels/SettingsViewModel.cs:695-699`（`SetStatus` 定义），以及 **36 处**绕过调用（如 `1222, 1228, 1417, 1423, 1434, 1440, 1464, 1481, 1499, 1598, 1613, 1622, 1634, 1648, 1728, 1761, 1775, 1779, 1792, 1800, 1803, 1810, 1825, 1846, 1850, 1872, 1887, 1893, 1900, 1906, 1961, 1965, 1972, 2154, 2164, 2188`）
  - `src/NetClip.App/Views/SettingsWindow.axaml.cs:266, 290, 315, 339, 362, 387`（**6 处** `catch` 块直接写 `vm.StatusBannerText = ...`）
  - `src/NetClip.App/Views/SettingsWindow.axaml:1929-1959`（底栏状态条布局）
  - `src/NetClip.App/ViewModels/SettingsViewModel.cs:1613, 1646, 1949, 2101`（过时按钮名称 `"保存并应用"`）
- **问题根因与表现**：
  1. **语义色串台**：`SettingsViewModel` 专门引入了 `SettingsStatusSeverity`（Info / Success / Warning / Error）驱动底栏圆点与文本色，但全类仅有少数方法调用 `SetStatus(msg, severity)`，其余 **42 处**均直接写 `StatusBannerText = ...` 而未更新 `StatusSeverity`。一旦用户先前触发过一次 `Error`（红）或 `Success`（绿），此后执行导出、压缩、校验失败、握手失败或文件 I/O 异常时，就会出现**“绿色报错文字”或“红色成功提示”**。
  2. **窄窗文本硬裁切**：底栏 `Grid.Column="1"` 内使用 `<StackPanel Orientation="Horizontal">` 包裹 `TextBlock`（`MaxWidth="360"`, `TextTrimming="CharacterEllipsis"`）。在 `MinWidth="880"` 时左右两栏占去约 `602px`，中栏实际可用仅约 `250px`，水平 `StackPanel` 放宽测量至 `360px`，导致文本在列边界被**生硬切断而非省略号截断**。
  3. **按钮文案名实不符**：4 处状态提示引导用户「点击『保存并应用』生效」，但底栏真实按钮是「应用」与「保存并关闭」，根本不存在名为「保存并应用」的按钮。
  4. **状态条永不消退**：切换页签后旧状态提示仍滞留底栏（既无自动淡出，也无关闭按钮），容易让用户误判当前页签状态。
- **修复建议**：
  - 将 `StatusBannerText` 的 `set` 设为 `private`（或全部统一改走 `SetStatus(message, severity)`），彻底杜绝绕过严重级别；
  - 将底栏中栏改为 `Grid ColumnDefinitions="Auto,*"`（移除硬编码 `MaxWidth="360"`），使 `TextTrimming="CharacterEllipsis"` 随窗口宽度自适应生效，并增加轻量清除按钮或 Info/Success 级 6 秒自动淡出；
  - 将 4 处 `"保存并应用"` 统一修正为 `"应用" 或 "保存并关闭"`。

#### [SET-P1-2] 持久化心智模型分裂：「草稿提交」与「立即落库」混排在同一窗口，且缺少破坏性操作防误触
- **代码位置**：
  - 立即落库：`SettingsViewModel.cs:864-877`（`RepairStartupRegistration`）、`1412-1553`（Auto-Rules 增删改/启停/排序）、`1765-1826`（LAN 节点启停/移除/测试写库）
  - 草稿缓冲：`SettingsViewModel.cs:765-856, 2198-2278`（`HasUnsavedChanges` / `ApplyOnly` / `SaveAndApply` / `Cancel`）
- **问题表现**：
  1. 同一设置窗口底部常驻「取消 / 应用 / 保存并关闭」，建立的预期是“点击保存前可随时取消回滚”。但 Tab 1 的自动归组规则、Tab 4 的已配对节点均直接读写 SQLite，用户删除一条规则或配对节点后点「取消」并不能撤销。
  2. 更危险的是，Tab 1「删除规则」（`SettingsWindow.axaml:484-490`）与 Tab 4「移除节点」（`SettingsWindow.axaml:1377-1383`）均**无二次确认、无撤销条**，一键误触即永久丢失规则或对端 AES-256 共享密钥。
- **修复建议**：
  - 在视觉上明确区分两类持久化语义：对实时生效的独立资源卡片（自动归组规则、已配对信任节点、数据库维护）在卡片标题旁标注轻量徽章 `实时生效`；
  - 为「删除自动归组规则」「移除局域网同步节点」「已有节点时重新生成共享密钥」补齐内联两步确认（复用已有的「确认 / 取消」风格）或 5 秒撤销条。

#### [SET-P1-3] 跨页签设置搜索（`Ctrl+K`）缺少键盘操控、按 `Esc` 误关窗口、不滚动定位目标且挤压侧栏
- **代码位置**：
  - `src/NetClip.App/Views/SettingsWindow.axaml:69-106, 109-177`
  - `src/NetClip.App/Views/SettingsWindow.axaml.cs:171-177, 212-227`
  - `src/NetClip.App/ViewModels/SettingsViewModel.cs:24, 94-169`
- **问题根因与表现**：
  1. **键盘流断裂**：用户按 `Ctrl+K` 聚焦 `SettingsSearchBox` 并输入关键词后，无法按 `↓`/`↑` 选中结果、无法按 `Enter` 直接跳转首条命中项，必须切回鼠标点击。
  2. **按 `Esc` 误关整个设置窗**：`OnSettingsKeyDownBubble`（line 212-227）仅排除了“正在录制热键”和“ComboBox 下拉已展开”，**未检查 `IsSearchingSettings`、`IsAutoRuleEditorOpen`、`IsConfirmingResetAllDefaults`、`ConfirmingClearUnpinned`、`IsConfirmingDiscardChanges`**。当搜索框内有文字时按 `Esc`，会直接触发 `CancelCommand` 关闭窗口或弹出放弃确认，违背桌面搜索优先清空搜索词的交互惯例。
  3. **`Subtitle` 字段写而未显**：`SettingsSearchEntry` 为全部 21 条索引项撰写了详尽副标题（`SettingsViewModel.cs:96-116`），但 `DataTemplate`（`SettingsWindow.axaml:94-98`）仅渲染了 `Title` 与 `TabLabel`，白白浪费检索区分度。
  4. **跳转只切页签不定位卡片**：`JumpToSearchResult` 仅调用 `SelectTab(entry.TabKey)` 并把滚动条归零（`ResetContentScroll`），搜索位于长页签底部的设置项（如 Tab 3「URL 链接预览」、Tab 5「LaTeX 公式」、Tab 6「诊断与运行日志」）时，跳转后依然停在页签顶部，用户还得自行滚到底部寻找。
  5. **窄高窗口挤压导航项**：`NavSidebarPanel`（`Grid.Row="1"`）未包在 `ScrollViewer` 内，在 `MinHeight="580"` 下展开 `MaxHeight="220"` 的搜索结果面板时，底部导航按钮会被压缩裁切。
- **修复建议**：
  - 实现分层 `Esc` 退栈优先级：`热键录制 > 下拉框展开 > 清空设置搜索 > 收起规则编辑器/二次确认态 > 取消/关闭窗口`；
  - 搜索框支持 `↓`/`↑` 移动高亮、`Enter` 跳转选中项（默认首条），并在结果项中展示 `Subtitle`（单行省略）；
  - 为每个 `SectionCard` 绑定锚点 Key（`Tag` 或 `x:Name`），`JumpToSearchResult` 切页后通过 `BringIntoView()` 滚动到目标卡片并给予 `600ms` 强调色描边闪烁定位；
  - 将 `SettingsSearchResults` 改为覆盖式 `Popup` 或为 `NavSidebarPanel` 外包 `ScrollViewer`。

#### [SET-P1-4] 导出配置 JSON 写入 `autoRules` 但导入时静默丢弃；8 处 `NumericUpDown` 清空输入存在空值校验缺口
- **代码位置**：
  - `src/NetClip.Infrastructure/Data/DataTransferService.cs:135-150, 191-242`
  - `src/NetClip.App/Views/SettingsWindow.axaml:1017, 1201, 1266, 1752, 1759, 1766, 1775, 1782`
- **问题表现**：
  1. **配置导出/导入不对等**：`ExportSettingsJsonAsync` 精心构造了 Schema v2 `SettingsConfigEnvelope`，将数据库中的 `AutoRules`（含名称、条件类型、正则、来源过滤、目标分组名、启停与优先级）完整导出到 JSON（`SettingsGeneralTabTests.cs:154-155` 亦验证了导出存在 3 条规则）；但 `ImportSettingsJsonAsync` 仅反序列化了 `settings` 字段并直接返回 `AppSettings`，**完全无视 `autoRules` 节点**！用户换机导入配置 JSON 时，所有自定义自动归组规则均静默丢失且界面提示“已加载配置 JSON”。
  2. **`NumericUpDown` 非空 `int` 双向绑定隐患**：Avalonia `NumericUpDown.Value` 为 `decimal?`，而 ViewModel 8 个绑定属性均为非空 `int`。当用户用 `Backspace` 清空输入框准备重新键入数字时，Avalonia 向 `int` 回写 `null` 会触发 `DataValidationErrors` 红框错误且 VM 保留旧值，用户若未察觉直接保存，将提交旧值而非预期值。
- **修复建议**：
  - 扩展 `ImportSettingsJsonAsync` 返回 `(AppSettings Settings, IReadOnlyList<ExportAutoRuleDto> AutoRules)`，导入时按 `TargetGroupName` 匹配（缺失时可选自动建组）并提示用户确认合并/覆盖自动归组规则；
  - 为 8 个 `NumericUpDown` 封装安全 `decimal?` 绑定属性或在失焦时自动回填合法范围值，消除清空输入时的红色异常框。

---

### 2.2 P2 — 共享外壳无障碍、响应式与工程化缺陷

#### [SET-P2-1] 无障碍（WCAG 2.2 AA）覆盖极度失衡：Tab 2–6 表单控件 `AutomationProperties` 缺失率高达 89.4%
- **代码位置**：`src/NetClip.App/Views/SettingsWindow.axaml` 全文（实测逐控件统计）
- **实测覆盖率统计**：

| 区域 | 表单控件总数（`ToggleSwitch` / `ComboBox` / `NumericUpDown` / `Slider` / `TextBox` / `CheckBox`） | 已具可读名称 | 缺失无障碍名称 | 缺失率 |
| :--- | :---: | :---: | :---: | :---: |
| Shell / 侧边栏搜索 | 1 | 1 | 0 | 0% |
| Tab 1：常规与规则 | 12 | 12 | 0 | **0%** |
| Tab 2：快捷键与热键 | 4 | 0 | 4 | **100%** |
| Tab 3：监听过滤与隐私 | 11 | 2 | 9 | **81.8%** |
| Tab 4：局域网同步与加密 | 11 | 0 | 11 | **100%** |
| Tab 5：外观与快捷弹窗 | 12 | 1（仅 `CheckBox`） | 11 | **91.7%** |
| Tab 6：存储配额与清理 | 9 | 2（仅 2 个 `CheckBox`） | 7 | **77.8%** |
| **Tab 2–6 合计** | **47** | **5** | **42** | **89.4%** |

- **其他无障碍问题**：
  - 所有侧边栏、Tab 1 热键行、Tab 4 节点行的 `7×7px` 状态圆点均无文字兜底或 `AutomationProperties.Name`，色盲用户与读屏器难以识别状态；
  - Tab 5 字体/LaTeX 步进器的 `-` / `+` 按钮缺少 `AutomationProperties.Name`（读屏仅播报“减号/加号”）；
  - 全部设置项的 `ToggleSwitch` 仅右侧开关本体可点，点击左侧标题与说明行无响应（偏离 Windows 11 设置卡片及 Stitch `<label>` 整行点击规范）。
- **修复建议**：补齐 Tab 2–6 全部 42 个表单控件与步进按钮的 `AutomationProperties.Name` / `LabeledBy`；封装可复用 `SettingToggleRow` 组件支持整行点击与统一读屏语义。

#### [SET-P2-2] 响应式换行缺口、2 处 `ComboBox` 样式遗漏与 1,991 行巨型单文件架构债
- **代码位置**：
  - `SettingsWindow.axaml:1205`（Tab 4 `AvailableLanHosts` ComboBox）、`1869`（Tab 6 `LogLevelOptions` ComboBox）均漏加 `Classes="FluentCombo"`；
  - 全文件 79 处 `Classes="BodySm"` 描述文本中，有 **61 处**未显式设置 `TextWrapping="Wrap"`（主要集中在 Tab 2–6，例如 `1096, 1108, 1116, 1124, 1189, 1246, 1254, 1262, 1274, 1282, 1596, 1604, 1623, 1631, 1641, 1679`），在 `MinWidth="880"`（单卡片净宽约 560px，减去右侧控件仅剩 320–480px）时出现右侧文本硬截断；
  - `SettingsWindow.axaml`（1,991 行）将 6 个页签全部平铺于单一 `<Panel>` 并通过 `IsVisible` 切换，首次开窗即全量构造全部 6 页签上百个控件；`SettingsViewModel.cs` 膨胀至 2,333 行，耦合 7 个服务与 100+ 属性。
- **修复建议**：为 2 处 ComboBox 补齐 `Classes="FluentCombo"`；在 `Controls.axaml` 为设置卡片内 `TextBlock.BodySm` 默认开启换行或逐行补齐 `TextWrapping="Wrap"`；按 6 个 Tab 拆分为独立 `UserControl` 与子 ViewModel，并改为按需实例化（`ContentControl` + `DataTemplate`）。

---

## 三、六大 Tab 页签逐页深度审计

### 3.1 Tab 1：常规与规则（`general`）

> Tab 1 经过前期专项治理，基础质量在六个页签中最高（无障碍 12/12 达标、已去重、含实时沙盒），但仍存在以下功能冲突与边界缺陷。

#### [TAB1-P1-1] 「开机自启」硬编码 `--minimized` 与「静默最小化到托盘」开关冲突，且异常状态修复闭环不全
- **代码位置**：
  - `src/NetClip.Platform.Windows/WindowsStartupService.cs:28-29, 146`
  - `src/NetClip.App/App.axaml.cs:660-663`
  - `src/NetClip.App/ViewModels/SettingsViewModel.cs:181-199, 864-877, 972-978`
  - `src/NetClip.App/Views/SettingsWindow.axaml:216-255`
- **问题根因与表现**：
  1. **两个相邻开关语义打架**：`WindowsStartupService.SetLaunchAtStartup(true)` 在注册表 `Run` 键值硬编码写入 `"NetClip.exe" --minimized`。启动时 `App.axaml.cs:662` 判断 `!StartMinimizedRequested && !settings.StartMinimizedToTray`，导致即使用户显式关闭了第二行的「启动时静默最小化到系统托盘」，开机登录仍被 `--minimized` 强制静默最小化。
  2. **任务管理器禁用态修复体验割裂**：当 `StartupState == DisabledByTaskManager` 且配置内 `LaunchAtStartup == true` 时，提示文案写着“请开启开关并保存以尝试恢复”，但此时开关本身已经处于**开启态**且 `HasUnsavedChanges == false`，用户不知如何操作；而右侧「修复自启路径」按钮仅绑定了 `IsStartupPathMismatch`（line 236），对 `DisabledByTaskManager` 隐藏。
  3. **外部删注册表导致假开启**：若 `StartupState == Disabled`（例如用户或安全软件清理了注册表 Run 项），而持久化配置或导入 JSON 中 `LaunchAtStartup == true`，`LoadFromSettings`（line 977）落入 `_ => sanitized.LaunchAtStartup`，开关仍显示“已开启”且 `_savedSnapshot` 也记为 `true`，用户误以为自启生效。
- **修复建议**：
  - 让开机自启注册表命令不强绑 `--minimized`（或随 `StartMinimizedToTray` 动态同步），由 `AppSettings.StartMinimizedToTray` 统一决定启动显隐；
  - 将 `Disabled` 态直接映射为 `LaunchAtStartup = false`（或弹出“注册表缺失，点击修复”告警）；
  - 将「修复」按钮扩展支持 `DisabledByTaskManager`（文案动态为「一键恢复自启」/「修复自启路径」）。

#### [TAB1-P1-2] 自动归组规则编辑器与列表边界缺陷：表单空洞、缺无分组引导、标题溢出与 `UrlContains` 语义偏差
- **代码位置**：
  - `src/NetClip.App/Views/SettingsWindow.axaml:394-414, 443-457, 484-490`
  - `src/NetClip.Core/Services/SemanticClassifier.cs:109-110`
- **问题表现**：
  1. **表单半边空洞**：当条件类型选为「来源应用进程名」（`AutoRuleConditionType.SourceApp`）时，`IsAutoRuleSourceAppVisible = false` 隐藏了 `Grid Column 0`，而 `Column 1`（「命中后归入目标分组」）仍停留在右侧 50% 宽度，左侧留下大片空白。
  2. **零分组死胡同**：若用户在工作台删光了自定义分组（`AvailableGroups.Count == 0`），点「新建规则」后目标分组下拉为空且无提示、无快捷建组入口，填完表单点击添加才在底栏报错。
  3. **长规则名/长分组名截断失效**：规则列表行（line 443-455）把规则名 `TitleMd`、条件徽章、目标分组徽章塞在同一水平 `StackPanel` 内且无 `TextTrimming`，名称较长时会顶出左侧区域与右侧 5 个按钮碰撞。
  4. **`UrlContains` 条件未校验内容是否为链接**：`SemanticClassifier.cs:109-110` 仅执行 `text.Contains(rule.Pattern, OrdinalIgnoreCase)`，未校验 `semanticKind == SemanticClipKind.Link` 或包含 `http(s)://`，导致普通聊天文本里出现 `github.com` 也会误命中“URL 包含关键词”。
- **修复建议**：
  - 当隐藏 `SourceAppFilter` 时让目标分组列跨 2 列（或改为 `WrapPanel` / 单列自适应）；当 `AvailableGroups.Count == 0` 时展示提示并允许内联新建分组；
  - 将规则标题行改为 `Grid ColumnDefinitions="*,Auto,Auto"` 并对规则名启用 `TextTrimming="CharacterEllipsis"`；
  - 在 `UrlContains` 中增加 `semanticKind == SemanticClipKind.Link || UrlExtractionHelper.ContainsHttpUrl(text)` 校验（或将文案明确为“文本/URL 包含关键词”）。

#### [TAB1-P2-1] 优先级按钮用字符箭头且首末未禁用；热键概览「全部恢复默认」越界重置隐藏项
- **代码位置**：`SettingsWindow.axaml:459-469, 507-508`、`SettingsViewModel.cs:1323-1343`
- **问题表现**：
  - 规则排序按钮直接用 `Content="↑"` / `Content="↓"` 文本字符而非统一矢量 `PathIcon`，且第 1 条的「上移」与末条的「下移」仍呈可点击态（无禁用反馈）；
  - Tab 1「全局快捷键概览」卡片的「全部恢复默认」按钮绑定了 `ResetAllHotkeysToDefaultCommand`，点击后除了重置当前可见的 4 项全局热键，还会**静默重置 Tab 2 中未展示的 5 项窗口内快捷键、`SingleDigitQuickPaste` 和 `AllowWinKeyModifier`**，超出卡片标题范围。
- **修复建议**：替换为矢量 `IconArrowUpward` / `IconArrowDownward` 并为首/末条绑定 `CanMoveUp` / `CanMoveDown`；Tab 1 该按钮改为明确文案「重置全部热键」或仅重置 4 项全局热键。

---

### 3.2 Tab 2：快捷键与热键（`hotkeys`）

> **Tab 2 是本次审计发现功能缺陷最集中的页签，包含 3 项 P0 级阻断缺陷。**

#### [TAB2-P0-1] 「快速粘贴列表第 1–9 项」（`InWindowQuickPasteRange`）为完全未接线的假录制项
- **代码位置**：
  - `src/NetClip.App/Views/SettingsWindow.axaml:815-835`
  - `src/NetClip.App/ViewModels/SettingsViewModel.cs:383, 1295, 2009`
  - `src/NetClip.App/Views/QuickPasteWindow.axaml.cs:456-467`
- **问题根因**：
  1. Tab 2「窗口内操作与导航快捷键」第一行提供「快速粘贴列表第 1–9 项」（默认显示 `Ctrl + 1 .. 9`），并附带可点击的「录制」按钮（`CommandParameter="in_quick"`）。
  2. 用户点击「录制」并按下任意组合键（例如 `Alt + 1` 或 `Alt + Q`）后，`CommitRecordedHotkey` 直接把 `InWindowQuickRange` 覆盖为 `"Alt + Q"` 并写入 SQLite 的 `AppSettings.InWindowQuickPasteRange`。
  3. **然而经全代码库检索，`InWindowQuickPasteRange` 仅存在于 `AppSettings`、`AppSettingsSanitizer` 和 `SettingsViewModel` 中，在 `QuickPasteWindow.axaml.cs`、`MainWindow.axaml.cs` 及所有运行时服务中 0 处读取！**`QuickPasteWindow.axaml.cs:462` 写死了 `if (e.KeyModifiers == KeyModifiers.Control || allowSingleDigit)`，无论用户录制成什么，运行时永远只认 `Ctrl + 1..9`。
- **用户影响**：用户以为已将快贴修饰键改为了 `Alt + 1..9`（避免与浏览器/编辑器冲突），但实际完全不生效，且按键帽已被破坏成单个按键（如 `Alt + Q`）。
- **修复建议**：
  - 该设置本质上是**修饰键选择**而非单键录制，应改为枚举下拉或分段选择器：`Ctrl + 1..9`、`Alt + 1..9`、`Ctrl + Alt + 1..9`、`禁用组合键（仅依赖单数字键）`，并在 `QuickPasteWindow.axaml.cs:456-467`（及列表序号提示 `QuickIndexLabel`）真正按配置匹配与展示。

#### [TAB2-P0-2] OEM 标点键与 `F13–F24` / `PageUp` / `PageDown` 录制与解析断裂，保存时静默清空热键
- **代码位置**：
  - `src/NetClip.App/Controls/HotkeyRecorderBox.cs:470, 494-521`（`TryMapKey` & `TryBuildGestureFromKey`）
  - `src/NetClip.Core/Services/HotkeyParser.cs:102-141`（`FormatGesture` & `NormalizeKeyName`）
  - `src/NetClip.App/Services/InWindowShortcutMatcher.cs:48-74`
  - `src/NetClip.Platform.Windows/WindowsGlobalHotkeyService.cs:358-395`（已完整支持）
  - `src/NetClip.App/ViewModels/SettingsViewModel.cs:1983-1986, 2318-2326`（`ParseOrClear`）
- **复现链路（100% 必现）**：
  1. 在 Tab 2 录制任意全局热键或窗口内热键，按下 `Ctrl + ,`、`Ctrl + ;`、`Ctrl + -`、`Ctrl + =`、`Ctrl + [`、`Ctrl + ]`、`Ctrl + /`、`Ctrl + PageDown` 或 `Ctrl + F13` 等常见开发者组合键；
  2. `HotkeyRecorderBox.TryMapKey` 成功映射出 `normalizedKey = ","`（或 `"-"` / `"PageDown"` / `"F13"`），随后第 470 行调用 `HotkeyParser.FormatGesture(Control, ",")`；
  3. **`HotkeyParser.NormalizeKeyName` 仅识别 `A–Z`、`0–9`、`F1–F12`、`Space`、`Enter`、`Insert`、`Home`、`End`、`~`**，其余全部返回 `string.Empty`！导致 `FormatGesture` 返回残缺字符串 **`"Ctrl+"`**；
  4. `CommitRecordedHotkey("Ctrl+")` 把残缺值写入属性，界面按键帽显示为怪异的 **`Ctrl`**；
  5. 点击保存时，`BuildSettingsDraft()` 调用 `ParseOrClear("Ctrl+")` → `HotkeyParser.TryParseGesture` 返回 `false` → **热键被静默清空为 `(None, "")`（彻底解绑）**！
  6. 同样，窗口内快捷键的 `InWindowShortcutMatcher.TryParse` 也缺失 `-`/`=`/`[`/`]`/`;`/`'`/`,`/`.`/`/`/`\` 的 OEM 映射，导致即使手动保存了标点键，窗口内依然匹配失败并悄悄回退默认值。
- **修复建议**：
  - 统一 `HotkeyParser.NormalizeKeyName`、`HotkeyRecorderBox.TryMapKey`、`InWindowShortcutMatcher.TryParse` 与 `WindowsGlobalHotkeyService.TryMapVirtualKey` 的支持键集合（单一权威键表，支持 `F1–F24`、`PageUp/PageDown`、`Delete/Tab` 及全部常见 OEM 标点键）；
  - 在 `HotkeyParser.FormatGesture` 中若 `NormalizeKeyName(key)` 为空直接返回 `string.Empty`，严禁拼出 `"Ctrl+"` 残缺串，并在录制不支持的键时在状态条明确提示。

#### [TAB2-P0-3] 全局热键冲突状态全生命周期冻结（`readonly` 字段），且缺少同应用重复热键与内置热键遮蔽校验
- **代码位置**：
  - `src/NetClip.App/ViewModels/SettingsViewModel.cs:46, 50-54, 437-451, 740-749, 1309-1320, 2230-2263`
  - `src/NetClip.App/App.axaml.cs:267-271, 439-445, 900-953`
  - `src/NetClip.App/Views/MainWindow.axaml.cs:159-228`、`QuickPasteWindow.axaml.cs:358-453`
- **问题根因与表现**：
  1. **冲突态永久冻结**：`SettingsViewModel` 的 `_activeHotkeyConflictCount` 及 4 个 `_***HotkeyConflict` 均为 **`private readonly`** 构造期快照，且注入的 `IGlobalHotkeyService? _hotkeyService` 全类 **0 处调用**。
     - 当用户原热键有冲突，在 Tab 2 改绑新热键并点击「应用」后，即使 Win32 已注册成功，Tab 1 圆点、侧栏红点与 Tab 2 汇总条仍**永久显示冲突**；
     - 反之，若用户新录制了一个**已被其他软件占用的热键**（如被 PowerToys/微信占用的组合键），点击「应用」后异步 `SyncAllGlobalHotkeysAsync` 发生 Win32 `1409` 失败并回滚，而设置窗口毫无感知，照常显示绿色成功提示“设置已应用并生效”和绿点“无系统冲突”！
  2. **同应用重复绑定零拦截**：用户可将「呼出快捷粘贴」与「打开主窗口」同时设为 `Ctrl+Alt+V`，或将「合并粘贴」与「置顶」同时设为 `Ctrl+P`，界面无任何报错；保存后同组内第二个热键必然注册失败或被第一个分支吞掉。
  3. **与硬编码窗口内热键静默冲突**：工作台与快捷弹窗把 `Ctrl+F`、`Ctrl+,`、`Ctrl+E`、`Ctrl+Z`、`Alt+R`、`Alt+C`、`Alt+T`、`Ctrl+Space`、`F3`、`Enter`、`Esc`、`Delete` 写死在自定义热键判断之前（如 `MainWindow.axaml.cs:159-178`）。用户若将「置顶」录制成 `Ctrl+E`，运行时永远先命中“编辑剪辑”，自定义快捷键沦为死键。
- **修复建议**：
  - 将 5 个冲突字段改为可变状态，并在 `App.axaml.cs` 的 `SyncAllGlobalHotkeysAsync` 完成后（或在 `SettingsViewModel` 监听热键注册回调）实时回写 `SettingsViewModel.UpdateHotkeyConflictState(...)`；若保存触发了新的 Win32 1409 冲突，阻止「保存并关闭」自动关窗并给出明确冲突行提示；
  - 在 `CommitRecordedHotkey` 中增加**同应用内重复热键校验**与**窗口内保留热键提醒**（支持一键交换/替换或阻断提示）。

#### [TAB2-P1-1] 页内搜索框完全不筛选 5 项窗口内快捷键（违背其自身 Placeholder 示例）
- **代码位置**：
  - `src/NetClip.App/Views/SettingsWindow.axaml:639-640, 815-924`
  - `src/NetClip.App/ViewModels/SettingsViewModel.cs:360-378`
- **问题表现**：
  - 搜索框 `PlaceholderText="搜索动作名称或按键（如 Ctrl+Shift+V、合并粘贴）..."` 明确诱导用户搜索 `"合并粘贴"`；
  - 但 `SettingsViewModel` 仅定义了 4 个全局热键的 `Show*HotkeyRow` 属性，下方 5 项窗口内快捷键（含「合并粘贴多选条目」）**完全没有绑定 `IsVisible`**；
  - 输入 `"合并粘贴"` 时，上方 4 项全局热键全部隐藏留下一个只有标题的空卡片，下方 5 项窗口内快捷键却全部原封不动显示；输入无匹配词时也没有“未找到匹配快捷键”的空状态提示。
- **修复建议**：为 5 项窗口内快捷键补齐 `ShowInWindow*Row` 可见性绑定；当某分组 0 项命中时自动隐藏整个分组卡片；当 9 项全部 0 命中时渲染空状态提示与「清除搜索」按钮。

#### [TAB2-P1-2] 预设切换与计数汇总逻辑错乱，Tab 2 本身缺逐行冲突标识，`AllowWinKeyModifier` 误伤窗口内热键
- **代码位置**：
  - `src/NetClip.App/ViewModels/SettingsViewModel.cs:390, 1116-1137, 1267-1280, 1309-1320`
  - `src/NetClip.App/Views/SettingsWindow.axaml:657-808`
  - `src/NetClip.App/Views/SettingsWindow.axaml.cs:149-154`
- **问题表现**：
  1. **预设与汇总不一致**：`ApplyPreset` 仅重置 4 个全局热键，未同步还原 `InWindow*` 窗口内热键，且未调用 `UpdateHotkeySummary()`；`ClearHotkey` 同样漏调 `UpdateHotkeySummary()`，导致清除热键后顶部仍显示“9 项热键已注册”。
  2. **计数文案误导且前后矛盾**：字段初值为 `"10 项热键已注册"`（line 390），计算方法 `UpdateHotkeySummary`（line 1311）却是 `5 + 4 = 9`，且把不走 Win32 `RegisterHotKey` 的 5 项窗口内快捷键也计入“已注册”。
  3. **Tab 2 无逐行冲突红点**：Tab 1 概览页每行都有绿/红/灰状态点，唯独 Tab 2 热键专属页没有逐行状态点！顶部显示“检测到 1 项系统占用冲突”时，用户在 Tab 2 根本看不出是哪一行冲突。
  4. **`AllowWinKeyModifier` 错拦窗口内热键且遗漏单条剪辑热键**：`SettingsWindow.axaml.cs:149` 未判断 `!vm.IsRecordingInWindow`，导致录制窗口内快捷键按 Win 键时也报“作为全局热键修饰符”；同时 `ClipEditorDialog` 的 `HotkeyRecorderBox` 完全不检查 `AllowWinKeyModifier`。
- **修复建议**：将顶部汇总明确拆分为 `全局热键 X/4 已注册（Y 冲突） · 窗口内 5 项`；在 Tab 2 全局热键 4 行补齐逐行状态徽章（已注册 / 已被占用 / 未绑定）；修复 `ClearHotkey` / `ApplyPreset` 同步刷新与 `AllowWinKeyModifier` 作用域。

#### [TAB2-P2-1] 顶栏 4 列同行在 `MinWidth=880` 严重挤压搜索框；窗口内快捷键缺恢复/清除动作
- **代码位置**：`src/NetClip.App/Views/SettingsWindow.axaml:633-652, 811-925`
- **问题表现**：
  - 顶栏把 `ComboBox(MinWidth=160)` + `全部恢复默认(~96px)` + `搜索框(*)` + `状态徽章(~200–250px)` 挤在同一行，在 `MinWidth="880"`（卡片净宽 560px）时搜索框被压缩到仅剩 **30–80px**，根本无法阅读输入内容（对照设计稿 `20_hotkeys_shortcuts/code.html:217-241`，设计稿刻意分为两行：首行标题+方案+恢复默认，次行全宽搜索栏+状态徽章）；
  - 窗口内快捷键 5 行不支持清除或单行恢复默认，修改错后只能点「全部恢复默认」连带清掉全局热键。
- **修复建议**：还原设计稿 Screen 20 的双行顶栏结构；为所有热键行补充悬停/常驻的单行「恢复默认」图标按钮。

---

### 3.3 Tab 3：监听过滤与隐私（`privacy`）

#### [TAB3-P1-1] 进程名 `.exe` 未规范化去重导致「按应用定制粘贴规则」新规则静默失效及忽略进程重复
- **代码位置**：
  - `src/NetClip.App/ViewModels/SettingsViewModel.cs:1346-1361, 1593-1614`
  - `src/NetClip.Core/Services/AppSettingsSanitizer.cs:67-79`
  - `src/NetClip.Core/Models/AppSettings.cs:210-234`
- **复现链路（100% 必现）**：
  1. 默认配置中 `CustomPasteRules` 已包含 `putty -> Shift+Insert`、`WindowsTerminal -> Ctrl+Shift+V`（不带 `.exe`）。
  2. 用户在 Tab 3 输入框键入 **`putty.exe`** 并选择 `Ctrl + Shift + V` 点击「添加规则」：
     - `AddCustomPasteRule` 仅按 `r.ProcessName` 完整字面量判重（`"putty" != "putty.exe"`），于是两者并存；
     - `AppSettingsSanitizer` 同样按字面量 `GroupBy(r => r.ProcessName)` 保留了两条规则；
     - 运行时 `AppSettings.ResolvePasteShortcut`（line 221-231）遍历 `CustomPasteRules` 时均剥离 `.exe` 比对，**先命中排在前面的旧规则 `putty -> Shift+Insert` 并立即返回**，导致用户新添加的 `putty.exe -> Ctrl+Shift+V` **永远不会生效**！
  3. 同理，默认 `IgnoredApps` 为 `1Password.exe`（带 `.exe`），用户若输入 `1Password`（不带 `.exe`）会在列表中产生视觉重复标签。
- **修复建议**：抽离统一的 `ProcessNameNormalizer.NormalizeKey(name)`（统一去除 `.exe` 用于判重与覆盖更新，展示风格在两个列表中保持一致），同步应用于 `SettingsViewModel` 与 `AppSettingsSanitizer`。

#### [TAB3-P1-2] 修改 URL 隐私黑名单/策略后，工作台 L1 内存缓存绕过 `UrlPrivacyGuard` 继续暴露旧预览
- **代码位置**：
  - `src/NetClip.App/ViewModels/MainWindowViewModel.UrlPreview.cs:158-174`
  - `src/NetClip.Infrastructure/UrlPreview/UrlPreviewService.cs:91-106, 168-190`
- **问题根因**：
  - `UrlPreviewService.GetOrFetchAsync` 在查缓存前先跑了 `UrlPrivacyGuard.Evaluate`（正确）；
  - 但 `MainWindowViewModel.UrlPreview.cs:158` 为了零延迟渲染，在进入 `UrlPrivacyGuard.Evaluate`（line 173）**之前**先调用了 `_urlPreviewService.TryGetMemoryCached(parsed.OriginalUrl)` 并直接 `return`！
  - 结果：用户选中过某条内网/敏感/某域名链接（已进入 L1 内存缓存），随后到 Tab 3 将该域名加入「忽略预览域名黑名单」或开启「自动跳过含敏感参数链接」「禁止访问私网」，返回工作台重新选中该链接时，依然直接命中内存缓存渲染出网页标题和封面图，隐私拦截形同虚设（直到重启或清空缓存）。
- **修复建议**：将 `UrlPrivacyGuard.Evaluate` 提前到 `TryGetMemoryCached` 之前；同时在 `UrlPreviewService` 监听或于保存隐私变更时按需清理/重验 L1 内存缓存。

#### [TAB3-P1-3] 信息架构归属错位与父子开关缺少联动禁用
- **代码位置**：`src/NetClip.App/Views/SettingsWindow.axaml:1001-1167`
- **问题表现**：
  1. **分类心智错位**：「模拟粘贴行为控制」（自动粘贴、默认纯文本、粘贴延迟 ms）与「按应用定制粘贴快捷键规则」属于**粘贴交互与效率配置**，与 Tab 3 标题「监听过滤与隐私」几乎无关，用户极难第一时间找到（只能依赖 Tab 1 的跳转链接或 `Ctrl+K` 搜索）。
  2. **缺少联动禁用与状态说明**：
     - 将「选中剪辑后自动向目标窗口发送粘贴按键」（`AutoPasteOnSelect`）关闭后，下方的「焦点还原后发送粘贴按键延迟 (ms)」与「按应用定制粘贴快捷键规则」依然保持完全高亮可编辑，未提示在关闭自动粘贴时延迟与自定义粘贴快捷键仅对显式自动粘贴动作或不再触发；
     - 将「网页链接预览加载方式」设为 **「完全禁用（离线模式）」** 后，下方 3 个开关和整个忽略域名黑名单区仍然完全高亮可操作，未给出 `IsEnabled` 弱化或“离线模式下不发外网请求，以下联网策略暂不触发”的清晰提示。
- **修复建议**：
  - 长期将「模拟粘贴与终端适配」独立或并入 Tab 1「常规与粘贴」/ Tab 2「快捷键与粘贴」（并在原位保留搜索别名）；
  - 为 URL 预览子项绑定 `IsEnabled="{Binding IsUrlRemotePreviewEnabled}"`（当非 `Disabled` 模式时启用），对离线态给予清晰弱化与说明。

#### [TAB3-P2-1] 列表编辑器交互粗糙：不支持回车添加、缺空态/恢复默认、缺运行进程拾取、`20×20` 过小按钮
- **代码位置**：`src/NetClip.App/Views/SettingsWindow.axaml:968-998, 1032-1070, 1134-1165`
- **问题表现**：
  - 3 处添加输入框（`NewIgnoredAppText`、`NewPasteRuleProcessName`、`NewIgnoredPreviewDomainText`）均未绑定 `Enter` 键提交，必须鼠标点右侧按钮；
  - 删除全部忽略进程或终端规则后无空态提示，也无「恢复推荐默认名单」按钮（用户删错默认 3 款密码管理器或 4 款终端后只能手敲恢复）；
  - 缺少“从当前运行窗口/最近捕获来源应用快速添加”的下拉建议（`IClipboardHistoryService.GetTopSourceAppsAsync` 已经现成存在，未接入 Tab 3！）；
  - 忽略域名标签的 `×` 按钮尺寸为 `Width="20" Height="20"`（line 1147），低于 WCAG 2.2 最小 `24×24px` 点击区底线（而同页忽略进程标签已修到 `24×24px`）。
- **修复建议**：为 3 个输入添加 `KeyDown` 回车触发；接入 `GetTopSourceAppsAsync` 提供一键快捷添加芯片；补充空态与「恢复推荐默认」按钮；将忽略域名移除键放大至 `24×24px`。

---

### 3.4 Tab 4：局域网同步与加密（`lan`）

> **Tab 4 是另一大高风险功能缺陷集中区，包含 2 项 P0 级阻断缺陷。**

#### [TAB4-P0-1] 共享密钥长度（≥12 位）保存前未校验，导致 UI 与后台守护进程密钥静默分裂
- **代码位置**：
  - `src/NetClip.App/ViewModels/SettingsViewModel.cs:2019, 2230-2243`
  - `src/NetClip.Infrastructure/Sync/LanSyncService.cs:188-190`
  - `src/NetClip.Infrastructure/Sync/LanCryptoHelper.cs:26`（`MinSharedKeyLength = 12`）
- **复现链路（100% 必现）**：
  1. 用户在 Tab 4 启用局域网同步，并在「本机 AES-256-GCM 共享配对密钥」输入框手动输入一个短口令（例如 `"netclip123"`，长度 10 < 12）。
  2. 点击「应用」或「保存并关闭」：`SaveSettingsCoreAsync` **未校验长度**，直接把 `"netclip123"` 持久化到 SQLite。
  3. 紧接着调用 `_lanSyncService.StartAsync(..., "netclip123", ...)`：`LanSyncService.cs:188-190` 检测到长度 `< 12`，于是**在内存中静默随机生成了一把全新密钥**用于真实 TCP 监听，既未回写 SQLite，也未通知 `SettingsViewModel`！
  4. **灾难后果**：Tab 4 页面仍显示 `"netclip123"`（指纹 A），后台实际用随机密钥（指纹 B）校验入站连接；对端不论输入 `"netclip123"` 还是重新配置，**所有握手 100% 失败报 `AUTH_TAG_MISMATCH`**，且排查极难定位。
- **修复建议**：
  - 在 `SettingsViewModel` 增加内联实时校验属性 `LanSharedKeyValidationError`（当 `LanSyncEnabled` 且 `Trim().Length < LanCryptoHelper.MinSharedKeyLength` 时在输入框下方红字报错，并实时显示当前字符数 `X / ≥12`）；
  - 在 `SaveSettingsCoreAsync` 落库前阻断无效密钥并自动切换至 Tab 4 标红提示，严禁持久化非法密钥或触发内存静默替换。

#### [TAB4-P0-2] 点击「应用」后监听状态/侧栏徽章/错误卡全不刷新；`PORT_BIND_FAILED` 错误卡「立即重试连接」为死按钮
- **代码位置**：
  - `src/NetClip.App/ViewModels/SettingsViewModel.cs:1739-1754, 1829-1854, 2240-2263`
  - `src/NetClip.App/Views/SettingsWindow.axaml:1178-1188, 1290-1325`
  - `src/NetClip.Infrastructure/Sync/LanSyncService.cs:225`
- **问题根因与表现**：
  1. **点击「应用」后 UI 停留在旧状态**：`SaveSettingsCoreAsync` 启动或停止 `_lanSyncService` 后，成功分支直接发出 `SettingsApplied` 返回，**完全没有刷新 `IsLanListenerRunning`、`LanListenerStatusText` 或清空旧 `ActiveLanError`**！
     - 开启局域网同步点「应用」→ 顶部状态胶囊仍显示灰点 **“未启动监听”**，左侧 Tab 4 绿色运行徽章不亮；
     - 关闭局域网同步点「应用」→ 顶部仍亮绿点 **“监听运行中 · 192.168.x.x:23443”**；
     - 修改冲突端口并点「应用」启动成功 → 红色异常卡片与侧栏红点**永不消失**。
  2. **`PORT_BIND_FAILED` 错误卡按钮全错位/死机**：当本机端口被占用时，`LanSyncService` 生成 `LanSyncErrorState(PeerId: 0, Endpoint: "0.0.0.0:23443", ErrorCode: "PORT_BIND_FAILED", ...)`。此时红卡渲染：
     - 标题错写成 **“无法与对端节点建立加密通道”**（实为本机端口绑定失败）；
     - 「核对同步密钥」按钮打开的是“新增配对设备”弹窗；
     - **「立即重试连接」按钮调用 `RetryLanPeerConnectionAsync`，第 1832 行查 `LanPeers.FirstOrDefault(p => p.Id == 0)` 必然返回 `null` 后直接 `return`**，点击完全无任何反馈与动作！
- **修复建议**：
  - 在 `SaveSettingsCoreAsync` 完成 `StartAsync`/`StopAsync` 后统一调用 `SyncLanRuntimeStatus()` 同步 `IsLanListenerRunning`、`LanListenerStatusText`、`ActiveLanError` 及 `LanPeersSummaryText`；
  - 对 `ActiveLanError.ErrorCode == "PORT_BIND_FAILED"` 区分文案（标题「本地监听端口绑定失败」，左键改为「切换至随机可用端口」，右键「重试启动监听」真正调用 `_lanSyncService.StartAsync(...)` 并刷新状态）。

#### [TAB4-P1-1] 打开「新增局域网同步设备」读取已保存旧配置而非 Tab 4 草稿；`LanPreferredBindHost` 语义与绑定行为不符
- **代码位置**：
  - `src/NetClip.App/App.axaml.cs:448-457, 515-522`
  - `src/NetClip.App/ViewModels/SettingsViewModel.cs:1630-1649, 1707-1716`
  - `src/NetClip.Infrastructure/Sync/LanSyncService.cs:200`
- **问题表现**：
  1. 用户在 Tab 4 刚重新生成密钥或修改 TCP 端口（尚未点「应用」），立刻点击「+ 新增局域网同步设备」：`App.axaml.cs:518-519` 直接读取已落库的 `_historyService.CurrentSettings`，导致配对弹窗预填的是**旧密钥（甚至空密钥）与旧端口**，极易造成配对失败。
  2. 设置模型字段叫 `LanPreferredBindHost`，但 `LanSyncService.StartAsync`（line 200）始终监听 `IPAddress.Any`，实际该下拉框仅影响“生成本机短配对码时的对外 IP 选择”与状态栏文本；且当通过其他入口打开配对弹窗时，弹窗未感知该偏好 IP。
- **修复建议**：打开配对弹窗时优先传递 Tab 4 当前草稿中的端口与有效密钥（若有未保存改动，在弹窗或按钮旁提示先应用本地监听配置）；在 UI 明确说明该下拉框仅用于指定配对码公布 IP（监听默认覆盖全部局域网接口），并添加“刷新网卡列表”小按钮。

#### [TAB4-P1-2] 危险操作零确认；「自动广播 PNG」与「单条体积上限 MB」并排引发语义误导；主开关未联动禁用子项
- **代码位置**：`src/NetClip.App/Views/SettingsWindow.axaml:1191-1286, 1377-1383`、`SettingsViewModel.cs:1807-1826`、`LanSyncService.cs:161-170`
- **问题表现**：
  1. 点击已配对节点行末删除图标立即删除节点（无确认）；点击「重新生成」共享密钥时若已存在配对节点，无任何警告提醒“重新生成并保存后需同步更新对端密钥”。
  2. 第 1259–1269 行把「自动广播 PNG 截图」开关与「单条体积上限 (MB)」数值框合并在同一行，而 `LanSyncService.ShouldBroadcastCapturedClip`（line 166）中 `LanMaxAutoSyncSizeMB` **同时限制超大文本和图片**。用户极易误以为关闭 PNG 开关或该 MB 限制只针对截图。
  3. 关闭「局域网端到端加密同步」总开关，或关闭「本地复制后自动广播」后，下游子策略均未联动禁用或视觉弱化。
- **修复建议**：将「自动广播 PNG 截图」与「自动广播单条体积上限 (MB)」拆为两行清晰表达；增加 `IsLanAutoBroadcastSubOptionsEnabled` 联动控制；为删节点和有节点时重置密钥增加内联确认。

#### [TAB4-P2-1] 窄窗密钥行严重压扁、节点行无截断与空态、握手探测缺防重入锁、传输日志无滚动与清理
- **代码位置**：`src/NetClip.App/Views/SettingsWindow.axaml:1219-1233, 1336-1406`、`SettingsViewModel.cs:1757-1804`
- **问题表现**：
  - 第 1219 行将共享密钥 `TextBox` 与 4 个按钮（`显示`、`重新生成`、`复制本机配对码`、`防火墙放行命令`）硬塞进 5 列单行，在 `MinWidth="880"` 时 `TextBox` 被压窄至约 `140px`，仅能露出不足 12 个字符；
  - `LanPeers` 为空时卡片下方一片空白（缺少“尚未配对信任设备 · 点击右上角新增或粘贴 NC2 配对码”引导空态）；节点行设备名与端点处于水平 `StackPanel` 中无 `TextTrimming`，长主机名会挤压右侧 4 个操作按钮；
  - `ProbeAllLanPeersCommand` 与 `TestLanPeerCommand` 无 `IsBusy` 锁与按钮禁用态，允许连续点击并发探测；
  - `RecentLanTransferLogs` 最多 15 条直接平铺无 `MaxHeight` + `ScrollViewer`，无“清空记录 / 复制日志”操作，且单行超长时无截断/换行。
- **修复建议**：将密钥行拆为两层（上行：`密钥输入框 + 显示/隐藏 + 重新生成`；下行：`复制本机配对码 + 防火墙放行命令` 动作条）；节点行改用 `Grid ColumnDefinitions="*,Auto"` 截断并补空态卡片；补齐探测忙态；为传输日志添加 `MaxHeight="180"` 滚动容器与复制/折叠能力。

---

### 3.5 Tab 5：外观与快捷弹窗（`appearance`）

#### [TAB5-P1-1] 开启「自动同步 Windows 系统强调色」后点自定义 HEX 出现假预览；非法 HEX 直接保存静默丢失
- **代码位置**：
  - `src/NetClip.App/ViewModels/SettingsViewModel.cs:1206-1229`
  - `src/NetClip.App/Services/ThemeAppearanceService.cs:111-121`
  - `src/NetClip.App/Views/SettingsWindow.axaml:1438-1493`
- **问题根因与表现**：
  1. **假预览反馈**：对比 `SelectAccentPreset`（line 1209 主动设置 `SyncWindowsAccentColor = false`），`ApplyCustomAccentColor`（line 1214-1229）**遗漏了 `SyncWindowsAccentColor = false`**！当用户已勾选“自动同步 Windows 系统强调色”时，输入自定义 HEX `#FF5500` 点「应用」，`ThemeAppearanceService.ApplyAll` 看到 `SyncWindowsAccentColor == true` 继续使用系统色，界面纹丝不动，底栏却提示“已预览主题强调色 `#FF5500`”。
  2. **缺少禁用联动**：勾选 `SyncWindowsAccentColor` 时，上方 4 个色板、HEX 输入框与「应用」按钮未弱化或标注“当前由 Windows 系统强调色接管”，易令用户困惑。
  3. **非法 HEX 静默吞掉**：HEX 输入框直接双向绑定 `AccentColorHex`。若用户键入 `#12345` 或 `red` 后未点「应用」直接点「保存并关闭」，`AppSettingsSanitizer` 静默重置为默认 `#900708`，用户以为保存成功实则被静默回退。
- **修复建议**：在 `ApplyCustomAccentColor` 校验通过后同步设置 `SyncWindowsAccentColor = false`；添加内联 HEX 格式校验（支持实时色块预览与失焦/输入红字报错）；勾选系统色同步时显示“当前跟随系统强调色”徽章或弱化手动区（点任意色板/应用自定义色时自动切回手动并提示）。

#### [TAB5-P1-2] 纯色模式不透明度读数自相矛盾、弹窗位置文案硬编码 `Ctrl + ~`、自定义字体回显空白
- **代码位置**：
  - `src/NetClip.App/Views/SettingsWindow.axaml:1500-1519, 1530-1539, 1584`
  - `src/NetClip.App/Services/ThemeAppearanceService.cs:305-317`
- **问题表现**：
  1. **读数矛盾**：切至「纯色无透明 (最高性能)」时，下方子标签提示 `纯色模式固定 100%`，但右上角醒目的百分比读数仍绑在 `WindowOpacityPercent` 上显示 `92%`（或上次拖动的值）。
  2. **快捷键文案硬编码**：第 1584 行写死 `"按下 Ctrl + ~ 时窗口在多显示器中的定位方式"`，当用户在 Tab 2 修改了呼出热键（如改为 `Alt + Q`）后文案失真。
  3. **字体下拉框容错缺失**：`UiFontFamily` / `MonoFontFamily` 使用 `SelectedItem` 绑定到仅含 3 项的固定列表。若用户通过配置 JSON 导入了其他字体名称，下拉框呈现空白且后台静默回退到 `Reddit Sans` / `Reddit Mono`。
- **修复建议**：右上角读数改为计算属性 `EffectiveOpacityDisplay`（纯色模式返回 `"100%"`）；第 1584 行改为动态绑定 `QuickPasteHotkeySpaced`；导入或加载非预设字体时归一化或动态追加到可选项并说明回退机制。

#### [TAB5-P1-3] 强调色圆点双 `Button` 显隐切换造成 4px 布局跳动与键盘焦点丢失；LaTeX 子选项未随主开关联动
- **代码位置**：`src/NetClip.App/Views/SettingsWindow.axaml:1440-1484, 1620-1683`
- **问题根因与表现**：
  1. 4 个强调色各写了**两个互斥显隐的 `<Button>`**（选中态外包 `Border Padding=2 BorderThickness=2` + `24×24` 按钮 = `32px`；未选中态为 `28×28` 按钮）。点击或用键盘 `Space`/`Enter` 切换强调色时，原获得焦点的按钮被 `IsVisible=False` 隐藏，导致**键盘焦点瞬间丢失**，同时整行相邻元素横向跳动 `4px`！
  2. 关闭「启用 LaTeX 数学公式渲染预览」（`EnableLatexPreview`）后，下方 4 个子项（裸公式识别、默认字号、DPI 倍率、透明背景导出）未禁用或收折；并且 `AutoDetectBareLatex` 仍会在后台捕获阶段继续给条目打 `Latex` 语义标签，交互预期不清晰。
- **修复建议**：每个强调色改用**单个固定 `32×32` 按钮** + `Classes.active` 控制外环边框色（零跳动、键盘焦点不丢、符合 WCAG 2.2 点击热区）；`EnableLatexPreview` 关闭时将下方 4 项绑定 `IsEnabled="{Binding EnableLatexPreview}"` 并降低透明度至 `0.55`。

#### [TAB5-P2-1] 缺少外观/排版实时微预览卡、双字号步进器样式分裂、残留 2 个死 ViewModel 属性
- **代码位置**：
  - `src/NetClip.App/Views/SettingsWindow.axaml:1548-1553, 1644-1652`
  - `src/NetClip.App/ViewModels/SettingsViewModel.cs:598, 665, 811, 815, 1070, 1081, 2042, 2046`
- **问题表现**：
  - 调整 `ListFontSize`、`RowDensity`、`UiFontFamily`、`MonoFontFamily`、`AccentColorHex`、`LatexDefaultFontSize` 时，设置窗口内没有任何预览样本，用户只能盲调后再回工作台/快捷弹窗确认效果；
  - 同一页签内两个字号步进器样式分裂：列表字号用 `BtnSecondary` + `Keycap`，LaTeX 字号用 `BtnSubtle` + 自绘 `Border`，且到达上下限（`11`/`18`、`12`/`36`）时 `-` / `+` 按钮未禁用；
  - `TrayBadgeAndSoundEnabled` 和 `AutoCompressLargeImages` 已在前期移除 UI，但 ViewModel 属性与脏检查列表仍残留死代码。
- **修复建议**：在 Card 3 底部增加一块轻量**实时样式预览条**（展示 1 条示例文本 + 1 条示例等宽代码 + 1 个强调色徽章，动态响应字号/行高/字体/主题/强调色）；统一两个步进器控件样式并补齐上下限禁用态；清理 2 个死属性。

---

### 3.6 Tab 6：存储配额与清理（`storage`）

#### [TAB6-P1-1] 数据库迁移成功后「打开目录」仍打开旧目录、便携模式未前置禁用且缺重启/恢复默认路径闭环
- **代码位置**：
  - `src/NetClip.App/ViewModels/SettingsViewModel.cs:1857-1864, 1952-1973`
  - `src/NetClip.App/Views/SettingsWindow.axaml:1729-1740`
  - `src/NetClip.Infrastructure/Data/StoragePathResolver.cs:139-172, 291-295`
- **问题根因与表现**：
  1. **「打开目录」货不对板**：迁移成功后第 1969 行将 `DatabaseFilePath` 更新为新路径（例如 `D:\Data\NetClip\netclip.db`），但 `OpenDatabaseFolderCommand`（line 1859）仍读 `_storagePaths.DatabasePath`（启动时的旧路径）！用户看着输入框里的新路径点「打开目录」，资源管理器却打开了旧的 `%LocalAppData%\NetClip`。
  2. **便携模式延迟报错**：处于 `portable.flag` 便携模式时，「迁移路径」按钮未禁用、无徽章提示；用户先浏览文件夹挑选目标目录点确定后，才被告知“不支持迁移”。
  3. **缺少重启与恢复默认闭环**：迁移生效需要重启应用，但迁移完成后无持久横幅标注“待重启切换至新路径”，也无一键「重启 NetClip」或「恢复默认路径」（底层 `StoragePathResolver.SaveCustomDatabasePath(null)` 已支持）入口。
- **修复建议**：
  - `OpenDatabaseFolder` 优先打开 `DatabaseFilePath` 所在目录（并在待重启时区分显示当前活跃路径与下次启动目标路径）；
  - 为便携模式展示 `便携模式 (portable.flag)` 只读徽章并禁用「迁移路径」按钮（ToolTip 说明原因）；
  - 迁移成功后展示内联提示条提供「立即重启生效」；配置了自定义路径时提供「恢复默认路径」动作。

#### [TAB6-P1-2] 诊断与运行日志隐藏真实运行时状态：启动参数覆盖静默失效、30 分钟自动降级失同步、`LogRetentionDays` 孤立
- **代码位置**：
  - `src/NetClip.App/Views/SettingsWindow.axaml:1858-1899`
  - `src/NetClip.App/ViewModels/SettingsViewModel.cs:702-719, 1086-1089, 2231-2234`
  - `src/NetClip.Infrastructure/Logging/NetClipLoggingRuntime.cs:55-63, 217-269, 410-436`
  - `src/NetClip.Core/Models/AppSettings.cs:135`
- **问题根因与表现**：
  1. **启动覆盖静默吞改**：`NetClipLoggingRuntime` 在存在命令行/环境变量 `--log-level` 或 `NETCLIP_LOG_LEVEL` 时（`IsLevelOverriddenByStartup == true`），`ApplySettings` 会完全忽略设置页所选级别。但 Tab 6 未向用户展示 `IsLevelOverriddenByStartup`、`EffectiveLevel` 或 `EffectiveLevelSource`，用户在下拉框改完级别保存，以为已生效实则完全被覆盖。
  2. **30 分钟自动降级失同步且重启复燃**：开启 `Debug` 并勾选「30 分钟自动降回标准级别」后：
     - Tab 6 不显示当前自动降级剩余时间（`DebugAutoRevertAtUtc`）；
     - 30 分钟到期后，运行时 `OnAutoRevertTimerElapsed` 仅在内存把 `_effectiveLevel` 降回 `Information`，**从未更新 SQLite 中的 `AppSettings.LogLevel`**！导致设置页仍显示 `Debug`，且**下次重启 NetClip 后又会自动以 `Debug` 模式启动**！
  3. **无效复选框未禁用**：当级别选为 `Warning` 或 `Information` 时，「开启 Debug / Trace 后 30 分钟自动降回标准级别」复选框仍保持启用。
  4. **`LogRetentionDays` 孤立配置**：`AppSettings.LogRetentionDays`（默认 14 天）在模型与 Sanitizer 中存在，但既没有 Tab 6 UI 控件，也未接入 `NetClipLoggingBootstrapOptions.RetentionDays`。
- **修复建议**：
  - 在 Card 4 顶部展示实时有效日志状态徽章（例如 `当前生效: Information` / `CLI 覆盖: Debug` / `Debug · 约 24 分钟后自动降回`），启动覆盖时禁用级别下拉并说明来源；
  - 在 `LoggingStateChanged` 触发 `AutoReverted` 时持久化写回 `AppSettings.LogLevel = Information`，彻底解决重启复燃；
  - 将 `AutoRevertDebugLogAfter30Min` 绑定 `IsEnabled="{Binding IsDebugLogSelected}"`；
  - 评估在 Card 4 暴露或清理 `LogRetentionDays` 并接入日志初始化参数。

#### [TAB6-P1-3] 调低保留上限/过期天数保存时无预警永久删历史且「应用」后 KPI 不刷新；`MaxHistoryItems` 下限不一致
- **代码位置**：
  - `src/NetClip.Core/Services/ClipboardHistoryService.cs:1175-1181`
  - `src/NetClip.App/ViewModels/SettingsViewModel.cs:2230-2263`
  - `src/NetClip.App/Views/SettingsWindow.axaml:1752` vs `src/NetClip.Core/Services/AppSettingsSanitizer.cs:22`
- **问题表现**：
  1. **静默大面积删记录**：当用户将「最大历史保留条数」从 `5000` 调低至 `200`，或把「未置顶自动过期天数」从 `0` 改为 `7` 并点「应用 / 保存并关闭」时，`UpdateSettingsAsync` 会**立刻永久删除**所有超出与过期记录及其图片文件，界面事前零警告，事后既不告知删了多少条，也不刷新 Tab 6 的 3 张存储 KPI 卡片！
  2. **前后端下限冲突**：Tab 6 `NumericUpDown` 写死 `Minimum="100"`（line 1752），而 `AppSettingsSanitizer.Sanitize` 允许下限 `20`（line 22）。若导入了 `MaxHistoryItems = 50` 的配置，`NumericUpDown` 自动钳位到 `100` 导致刚打开/刚导入即触发 `HasUnsavedChanges = true`。
- **修复建议**：
  - 统一 `MaxHistoryItems` 最小值为 `100`（或双端统一为 `50`）；
  - 当调低 `MaxHistoryItems` 或收紧 `AutoExpireDays` 时，在配额卡片底部展示温和警示提示（“保存后将立即按新配额清理超出/过期的非置顶记录”）；
  - 在 `SaveSettingsCoreAsync`（非关窗 `ApplyOnly`）完成后异步刷新存储 KPI 卡片。

#### [TAB6-P2-1] 耗时维护操作缺防重入忙态指示、三张 KPI 卡片高度不齐、日志级别下拉样式漏配
- **代码位置**：`src/NetClip.App/Views/SettingsWindow.axaml:1696-1727, 1806-1853, 1869-1871, 1890-1897`
- **问题表现**：
  - `VACUUM`、`.ncbak` 全量导出、从备份恢复、清空 URL 预览缓存、导出脱敏诊断包均为重 I/O 异步任务，但均无 `IsMaintenanceBusy` 锁与按钮禁用/进度反馈，大数据库时易被用户重复点击并发触发；
  - 「从备份恢复」直接合并导入外部文件却无确认说明；「清理历史日志」在无文件可删时直接写 `StatusBannerText`（易沿用前一次的红/绿语义色）；
  - KPI 卡片 2 比卡片 1/3 多出第 4 行 `UrlPreviewCacheSummaryDisplay`，导致三张并排卡片底部留白不齐、在窄窗下折行更显参差；
  - 第 1869 行 `LogLevelOptions` 的 `ComboBox` 遗漏 `Classes="FluentCombo"`。
- **修复建议**：引入 `IsMaintenanceBusy`（配合轻量化进度条与按钮禁用态）；将 URL 预览缓存独立成一行摘要或升级为 2×2 / 4 列均衡 KPI；为日志级别 `ComboBox` 补齐 `Classes="FluentCombo"` 与 `AutomationProperties.Name`。

---

## 四、UI/UX 与信息架构系统级优化方案

结合 **Windows 11 Fluent Design System v2**、`netclip_fluent_design_system.md` 及 **UI/UX Pro Max（Avalonia 12 + UX Guidelines）** 规范，建议对设置中心实施以下 4 项体系化升级：

### 4.1 信息架构（IA）精简与边界清晰化

| 优化主题 | 当前痛点 | 目标设计方案 |
| :--- | :--- | :--- |
| **持久化边界可视化** | 草稿项与实时落库项混在同一窗口，取消预期模糊 | 实时生效卡片（Auto-Rules、LAN 节点、维护操作）右上角统一挂载轻量徽章 `实时生效`；底栏「未保存更改」仅反映草稿项，并显示变更数量（如 `3 项未保存`） |
| **粘贴设置归属理顺** | 模拟粘贴与终端快捷键藏在「监听过滤与隐私」中 | 将「模拟粘贴与终端适配」独立成明确分区或调整 Tab 3 命名为「捕获、粘贴与隐私」（短期最低成本），或将粘贴行为迁至 Tab 1/Tab 2，让信息寻路直觉化 |
| **主从开关视觉联动** | 关闭父开关（如 URL 离线禁用、LaTeX 关闭、LAN 关闭、系统强调色同步）后子控件仍高亮 | 遵循“渐进式披露 / 条件禁用”原则：父开关关闭时，子选项容器统一 `IsEnabled=False` + `Opacity=0.55`，并在顶部给出一行简洁原因说明 |
| **关键页签双行工具栏** | Tab 2 顶栏 4 控件同行、Tab 4 密钥行 5 控件同行在 `880px` 严重拥挤 | 按 Stitch Screen 20 规范拆分双行工具栏；Tab 4 密钥行拆为“密钥输入与显隐/重置”+“配对码与防火墙快捷动作条” |

### 4.2 高价值交互微体验升级

1. **Tab 5 增加「实时外观微预览卡」（WYSIWYG）**：
   - 在字体与密度卡片下方嵌入一块紧凑的 2 行微预览区（模拟 1 条选中剪辑 + 1 条代码剪辑 + 强调色芯片），用户调整主题、强调色、表面不透明度、UI/等宽字体、列表字号、行高密度时**无需离开设置窗即可即时确认观感**；
   - 在 LaTeX 卡片内同样可嵌入一行小公式样本（如 $E = mc^2$ 或 $\frac{-b \pm \sqrt{b^2-4ac}}{2a}$），调节默认字号与透明背景时实时可见效果。
2. **全链路键盘流 & 分层 `Esc` 退栈**：
   - 搜索框 `Ctrl+K` 支持 `↓`/`↑` 选择、`Enter` 跳转并滚动高亮目标卡片；
   - `Esc` 严格按模态层级退出：`热键录制 → 下拉框 → 设置搜索框 → 内联规则编辑/二次确认条 → 取消/关窗`；
   - Tab 3 的 3 个列表输入框全部支持 `Enter` 提交，并接入 `GetTopSourceAppsAsync` 提供“最近剪贴板来源应用”快捷点选芯片，大幅减少手敲进程名出错。
3. **语义化状态反馈闭环**：
   - 所有操作强制走 `SetStatus(message, severity)`；
   - Info / Success 类提示支持 6 秒自动消退（Warning / Error 保持常驻直至用户修复或手动关闭），切换页签时自动清理非错误态旧消息。

### 4.3 响应式与无障碍（WCAG 2.2 AA）整改基线

- **最小视口 `880×580` 零裁切验收**：
  - 为所有 61 处 `BodySm` 说明补齐 `TextWrapping="Wrap"`；
  - 消除 Tab 1 规则行、Tab 4 节点行、底栏状态条共 3 处水平 `StackPanel` 截断失效（全部改为 `Grid ColumnDefinitions="*,Auto"`）；
  - 侧边栏搜索结果改用浮层 `Popup` 或为导航区加 `ScrollViewer`，杜绝 `MinHeight="580"` 挤压导航按钮。
- **无障碍 100% 覆盖**：
  - 补齐 Tab 2–6 全部 **42 个**缺失 `AutomationProperties.Name` 的表单控件及 4 个步进器按钮；
  - 将 Tab 3 忽略域名标签删除键由 `20×20px` 放大至 `24×24px`；
  - 替换 Tab 5 强调色双按钮为单按钮 `32×32` + `Classes.active` 外环，保障键盘焦点连续不丢失；
  - 为纯色状态点提供相邻短文本标签或 `AutomationProperties.Name`（避免仅靠颜色传达状态，满足 WCAG 1.4.1）。

### 4.4 工程化与可维护性拆分建议

- **按 Tab 拆分视图与子 ViewModel**：将 1,991 行 `SettingsWindow.axaml` 拆分为 6 个独立视图（`SettingsGeneralTabView.axaml`、`SettingsHotkeysTabView.axaml`、`SettingsPrivacyTabView.axaml`、`SettingsLanSyncTabView.axaml`、`SettingsAppearanceTabView.axaml`、`SettingsStorageTabView.axaml`）与对应子 ViewModel，由 `SettingsViewModel` 作为轻量协调器管理导航、搜索、脏态与统一保存提交。
- **按需延迟实例化**：主内容区改用 `ContentControl` 或缓存模板按首次访问实例化各页签，显著降低 `SettingsWindow` 首次开窗布局开销。
- **补齐 Tab 2–6 单元测试**：当前仅有 `SettingsGeneralTabTests.cs` 深度覆盖 Tab 1，建议新增 `SettingsHotkeysTabTests.cs`、`SettingsPrivacyAndLanTabTests.cs`、`SettingsAppearanceAndStorageTabTests.cs` 覆盖本次全部 P0/P1 修复回归。

---

## 五、分阶段修复与体验升级路线图（Checklist）

### Stage S1 — P0 阻断级功能缺陷修复（建议立即执行）
- [x] **`[TAB2-P0-1]`** 将 `InWindowQuickPasteRange` 从假录制项重构为真实生效的修饰键选项（`Ctrl / Alt / Ctrl+Alt / 禁用`），并接入 `QuickPasteWindow` 按键监听与列表序号展示
- [x] **`[TAB2-P0-2]`** 统一 `HotkeyParser.NormalizeKeyName`、`HotkeyRecorderBox.TryMapKey`、`InWindowShortcutMatcher` 与 `WindowsGlobalHotkeyService` 键映射表（完整支持 `F1–F24`、`PageUp/PageDown` 与全部 OEM 标点键），杜绝 `"Ctrl+"` 残缺串及静默解绑
- [x] **`[TAB2-P0-3]`** 将 `SettingsViewModel` 热键冲突态改为可动态刷新并接入 `SyncAllGlobalHotkeysAsync` 回调；补齐同应用重复热键与内置保留热键冲突校验
- [x] **`[TAB4-P0-1]`** 增加 Tab 4 共享密钥长度（≥12 位）实时内联校验与保存前阻断，杜绝 UI 与后台守护进程密钥静默分裂
- [x] **`[TAB4-P0-2]`** 在 `SaveSettingsCoreAsync` 启停局域网监听后实时同步 `IsLanListenerRunning` / `LanListenerStatusText` / `ActiveLanError`；修复 `PORT_BIND_FAILED`（`PeerId == 0`）错误卡文案及「重试启动监听」动作

### Stage S2 — P1 核心状态同步、校验与信息架构完善
- [x] **`[SET-P1-1]`** 统一全部 42 处直接赋值 `StatusBannerText` 为 `SetStatus(msg, severity)`；修复底栏状态条 `Grid` 省略号截断；修正 4 处 `"保存并应用"` 过时文案
- [x] **`[SET-P1-2]`** 为实时生效卡片标注 `实时生效` 徽章；为删除 Auto-Rule、移除 LAN 节点与重置共享密钥补齐二次确认
- [x] **`[SET-P1-3]`** 增强 `Ctrl+K` 跨页签搜索：支持 `↑`/`↓`/`Enter` 键盘跳转、渲染 `Subtitle`、分层 `Esc` 退栈、跳转后滚动定位并高亮目标卡片、修复窄高窗口挤压侧栏
- [x] **`[SET-P1-4]`** 补齐 `DataTransferService.ImportSettingsJsonAsync` 导入 v2 `autoRules`；修复 8 处 `NumericUpDown` 清空输入绑定校验
- [x] **`[TAB1-P1-1]`** 解除 `WindowsStartupService` 硬编码 `--minimized` 与 `StartMinimizedToTray` 的冲突；完善 `DisabledByTaskManager` / `Disabled` 态回显与一键恢复
- [x] **`[TAB1-P1-2]`** 修复 Auto-Rules `SourceApp` 表单空洞、无分组引导、规则名水平 `StackPanel` 截断失效与 `UrlContains` 条件匹配严谨性
- [x] **`[TAB2-P1-1]`** 为 Tab 2 的 5 项窗口内快捷键接入页内搜索过滤，并补齐空匹配态与空分组自动隐藏
- [x] **`[TAB2-P1-2]`** 修复 `ApplyPreset` / `ClearHotkey` 计数同步、修正“9/10 项已注册”文案与逐行冲突指示点，修复 `AllowWinKeyModifier` 作用域
- [x] **`[TAB3-P1-1]`** 统一进程名去 `.exe` 归一化去重，修复 `CustomPasteRules` 规则遮蔽失效与 `IgnoredApps` 重复标签
- [x] **`[TAB3-P1-2]`** 在 `MainWindowViewModel.UrlPreview` 中将 `UrlPrivacyGuard.Evaluate` 提前至 `TryGetMemoryCached` 之前，确保隐私黑名单即时生效
- [x] **`[TAB3-P1-3]`** 为 Tab 3 URL 离线禁用与 `AutoPasteOnSelect` 关闭补齐子项联动禁用与状态提示，并规划粘贴行为页签归属优化
- [x] **`[TAB4-P1-1]`** 修复打开配对弹窗读取 Tab 4 未保存草稿；明确 `LanPreferredBindHost` 用途文案并支持刷新网卡
- [x] **`[TAB4-P1-2]`** 拆分「自动广播 PNG」与「单条体积上限 MB」为独立两行，补齐 LAN 主开关/自动广播子项联动禁用
- [x] **`[TAB5-P1-1]`** 修复 `ApplyCustomAccentColor` 自动关闭 `SyncWindowsAccentColor`；为系统色同步添加状态提示与自定义 HEX 实时校验
- [x] **`[TAB5-P1-2]`** 修复纯色模式右上角不透明度读数显示 `100%`、动态绑定 `QuickPasteHotkeySpaced` 及非预设字体回显
- [x] **`[TAB5-P1-3]`** 重构强调色圆点为单按钮 `32×32` 消除 4px 跳动与丢焦点；为 `EnableLatexPreview` 补齐子项联动禁用
- [x] **`[TAB6-P1-1]`** 修复迁移后 `OpenDatabaseFolder` 打开新路径、便携模式前置禁用迁移按钮并补齐重启/恢复默认路径闭环
- [x] **`[TAB6-P1-2]`** 展示日志启动覆盖态与 30 分钟降级倒计时，自动降级写回 SQLite 防重启复燃，禁用非 Debug 态复选框并处理 `LogRetentionDays`
- [x] **`[TAB6-P1-3]`** 统一 `MaxHistoryItems` 下限；收紧配额时增加清理提醒并在 `ApplyOnly` 后刷新 KPI 卡片

### Stage S3 — P2 UI/UX 精修、无障碍达标与工程化演进
- [x] **`[SET-P2-1]`** 补齐 Tab 2–6 全部 42 个表单控件及步进按钮 `AutomationProperties.Name` / `LabeledBy`，支持开关整行点击与非纯色状态兜底
- [x] **`[SET-P2-2]`** 全量补齐 61 处 `BodySm` 的 `TextWrapping="Wrap"` 与 2 处 `ComboBox` 的 `Classes="FluentCombo"`
- [x] **`[TAB1-P2-1]`** Auto-Rules 排序按钮改用矢量图标并禁用首/末边界；收敛 Tab 1 热键概览重置范围或明确文案
- [x] **`[TAB2-P2-1]`** Tab 2 顶栏按 Screen 20 拆分为双行，消除 `880px` 窄窗搜索框挤压；补齐窗口内热键单行重置
- [x] **`[TAB3-P2-1]`** Tab 3 列表输入支持 `Enter` 添加、补空态与「恢复推荐默认」、接入最近来源应用快选、放大忽略域名移除键至 `24×24px`
- [x] **`[TAB4-P2-1]`** 拆分 Tab 4 共享密钥 5 列行为双行；节点行补截断与空态卡片；补齐探测忙态锁；传输日志增加限高滚动与复制/清空
- [x] **`[TAB5-P2-1]`** 新增外观与 LaTeX 实时微预览卡；统一两个字号步进器样式并禁用上下限边界；清理 `TrayBadgeAndSoundEnabled` / `AutoCompressLargeImages` 死属性
- [x] **`[TAB6-P2-1]`** 为数据库压缩/备份/恢复/诊断包增加 `IsMaintenanceBusy` 防重入与进度条；均衡三张存储 KPI 卡片高度
- [x] **工程化拆分与测试门禁**：拆分 `SettingsWindow.axaml` / `SettingsViewModel.cs` 为 6 个独立 Tab 模块并按需延迟加载，补充 Tab 2–6 自动化单元测试
