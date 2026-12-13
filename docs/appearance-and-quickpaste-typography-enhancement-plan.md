# 外观与快捷弹窗界面字体功能增强与改进实施计划

> 文档版本：v1.0  
> 适用项目：NetClip (Avalonia 12.1.2 / .NET 10 / SkiaSharp 3.119.4)  
> 文档路径：`docs/appearance-and-quickpaste-typography-enhancement-plan.md`

---

## 1. 背景与现状排查

对当前代码库（`SettingsAppearanceTabView.axaml`、`SettingsViewModel.Appearance.cs`、`ThemeAppearanceService.cs`、`DesignTokens.axaml`、`Controls.axaml`、`QuickPasteWindow.axaml`、`WorkbenchView.axaml`、`ClipEditorDialog.axaml`）进行全面审计后，识别出以下核心短板：

1. **可选字体受限且缺乏系统检测**：界面与等宽字体各仅写死 3 个预设，无法枚举或搜索本机已安装字体；已通过 `Avalonia.Fonts.Inter` 内置的 `Inter` 字体未暴露；下拉项无所见即所得（WYSIWYG）渲染，选中未安装字体（如 `JetBrains Mono`、`Noto Sans SC`）时静默回退且无任何提示。
2. **中英混排与标题字体脱节**：`HeadlineFontFamily` 在 `ThemeAppearanceService.ApplyAll` 中从未更新，导致快捷弹窗标题栏、设置卡片标题与工作台标题无法随界面字体同步变化；选择西文字体时也无法自定义中文 / CJK 回退字体（硬编码 `Microsoft YaHei UI`）。
3. **字号联动不完整与大字号裁切**：
   - `ListFontSize` 范围受限于 `11–18 px`，且缺少独立的代码/预览等宽字号控制；
   - 快捷弹窗底部文本/代码/文件预览区、工作台源码检视器与行号槽、LaTeX 源码区、剪辑编辑器均硬编码 `FontSize="12"`；
   - 快捷弹窗副标题复用 `BodySm` 固定 `LineHeight="17"`，大字号下出现字符上下紧贴/裁切；
   - 快捷弹窗底部预览条固定 `Height="76"`，放大字号时内容被截断。
4. **快捷弹窗缺少就地排版交互**：快捷弹窗不支持 `Ctrl + +/-/0` 或 `Ctrl + 滚轮` 即时调字号，也没有快速调整字号、密度与摘要行数的浮层入口；设置页字体卡片缺少独立的「恢复默认字体」能力与自定义测试样本预览。

---

## 2. 总体架构设计

```mermaid
flowchart TD
    subgraph Core["NetClip.Core (配置模型与净化)"]
        AS["AppSettings\nUiFontFamily / CjkFallbackFontFamily / MonoFontFamily\nListFontSize(10..24) / MonoFontSize(10..24)\nListFontWeight / RowDensity / QuickPasteSummaryMaxLines"]
        SAN["AppSettingsSanitizer\n区间裁剪 + 字段规范化 + AreEquivalent"]
    end

    subgraph Services["NetClip.App.Services (字体目录与外观引擎)"]
        FC["IFontCatalogProvider / FontCatalogService\nSKFontManager.Default 异步扫描\n等宽检测 + CJK 字形检测 + 安装状态缓存"]
        TAS["ThemeAppearanceService\nApplyAll() 统一刷新 12 项 DynamicResource\nHeadline / App / Mono 字体链 + 自适应行高"]
    end

    subgraph SettingsUI["设置页 · 外观与快捷弹窗"]
        SVM["SettingsViewModel.Appearance\n筛选 / WYSIWYG 列表 / 缺失告警 / 单卡片重置"]
        SV["SettingsAppearanceTabView\n字体选择器 + 字号/字重/行数 + 自定义样本微预览"]
    end

    subgraph RuntimeUI["全应用实时联动视图"]
        QP["QuickPasteWindow\nCtrl+±/0 & Ctrl+滚轮缩放 + Aa 快捷浮层\n自适应列表/多行摘要/底部预览条"]
        WB["WorkbenchView\n主列表 + 检视器代码与行号对齐 + LaTeX 源码"]
        CE["ClipEditorDialog\n代码编辑区动态字号与等宽字体"]
    end

    AS --> SAN
    FC --> SVM
    SVM --> SV
    SVM -->|"实时草稿预览"| TAS
    SVM -->|"保存持久化"| AS
    QP -->|"即时缩放 (UI 立即生效 + 250ms 防抖保存)"| AS
    AS -->|"SettingsChanged 广播"| TAS
    TAS -->|"DynamicResource 实时推送"| QP
    TAS -->|"DynamicResource 实时推送"| WB
    TAS -->|"DynamicResource 实时推送"| CE
    TAS -->|"DynamicResource 实时推送"| SV
```

---

## 3. 详细实施模块与变更清单

### 3.1 核心配置模型与净化层 (`NetClip.Core`)

- **修改 `src/NetClip.Core/Models/AppSettings.cs`**
  - 新增 `ListFontWeightPreset` 枚举：`Regular = 0`、`Medium = 1`、`SemiBold = 2`。
  - 统一声明排版常量：
    - `DefaultUiFontFamily = "Reddit Sans + 微软雅黑 UI"`
    - `DefaultMonoFontFamily = "Reddit Mono"`
    - `DefaultCjkFallbackDisplay = "自动 (微软雅黑 UI)"`
    - `MinListFontSize = 10` / `MaxListFontSize = 24` / `DefaultListFontSize = 13`
    - `MinMonoFontSize = 10` / `MaxMonoFontSize = 24` / `DefaultMonoFontSize = 12`
    - `MinQuickPasteSummaryMaxLines = 1` / `MaxQuickPasteSummaryMaxLines = 3` / `DefaultQuickPasteSummaryMaxLines = 1`
  - 在 `AppSettings` 中新增字段（默认值确保与旧数据库及 v1/v2 配置 JSON 100% 向后兼容）：
    - `public string CjkFallbackFontFamily { get; init; } = string.Empty;`
    - `public int MonoFontSize { get; init; } = DefaultMonoFontSize;`
    - `public ListFontWeightPreset ListFontWeight { get; init; } = ListFontWeightPreset.Regular;`
    - `public int QuickPasteSummaryMaxLines { get; init; } = DefaultQuickPasteSummaryMaxLines;`

- **修改 `src/NetClip.Core/Services/AppSettingsSanitizer.cs`**
  - 对 `CjkFallbackFontFamily` 做空白与 `"自动 (微软雅黑 UI)"` 归零规范化；
  - 将 `ListFontSize` 裁剪至 `[10, 24]`、`MonoFontSize` 裁剪至 `[10, 24]`、`QuickPasteSummaryMaxLines` 裁剪至 `[1, 3]`；
  - 校验 `ListFontWeight` 枚举合法性并回退默认值。

### 3.2 系统字体发现服务与动态外观引擎 (`NetClip.App/Services`)

- **新增 `src/NetClip.App/Services/FontCatalogService.cs`**
  - 定义 `FontSourceKind`（`Auto` / `Bundled` / `Recommended` / `System` / `Missing`）、`FontFamilyDescriptor`、`FontChoiceItem` 与可注入接口 `IFontCatalogProvider`。
  - 实现 `SkiaFontCatalogProvider`：
    - 通过 `SKFontManager.Default.FontFamilies` 在后台线程枚举本机字体，过滤 `@` 竖排伪字体并去重排序；
    - 通过 `SKTypeface.ContainsGlyph('中') && ContainsGlyph('文')` 精确识别中文字体；
    - 通过 `IsFixedPitch` + ASCII 字形宽度对比（`'i'`/`'W'`/`'0'`）+ 已知等宽名启发式规则精准识别等宽编程字体。
  - 实现 `FontCatalogService`：
    - 线程安全异步缓存与按需刷新（`GetSnapshotAsync(bool forceRefresh = false)`）；
    - 构建界面字体、中文字体、等宽字体三组分类排序选项（内置 → 推荐 → 本机已安装 → 缺失当前项），并支持别名安装检测（如 `Noto Sans SC 思源黑体`、`Inter` 等）。

- **修改 `src/NetClip.App/Services/ThemeAppearanceService.cs`**
  - 保留既有单参方法 `ResolveUiFontFamily(string?)` 与 `ResolveMonoFontFamily(string?)`，扩展带 CJK 回退的重载及 `ResolveHeadlineFontFamily(string?, string?)`：
    - 支持内置 `Inter`（`fonts:Inter#Inter`）；
    - 默认预设下 `HeadlineFontFamily` 保持 `Red Hat Display` + 用户 CJK 回退；切换任意其他界面字体后 `HeadlineFontFamily` 同步切换至该界面字体 + 用户 CJK 回退；
    - `MonoFontFamily` 保持拉丁等宽字体栈优先，末尾注入用户 CJK 回退以兼顾中文代码注释的清晰渲染；
    - 自动去重并防御异常字体名。
  - 新增纯函数 `ComputeTypographyMetrics(AppSettings)` 并在 `ApplyAll` 中同步刷新全部 12 项动态资源：
    - `AppFontFamily`、`HeadlineFontFamily`、`MonoFontFamily`
    - `DynamicListFontSize`、`DynamicListLineHeight`（`Math.Round(ListFontSize * 1.42)`）
    - `DynamicListSubFontSize`、`DynamicListSubLineHeight`（`Math.Round(SubFontSize * 1.42)`）
    - `DynamicPreviewFontSize`、`DynamicPreviewLineHeight`（`Math.Round(PreviewFontSize * 1.45)`）
    - `DynamicMonoFontSize`、`DynamicMonoLineHeight`（`Math.Round(MonoFontSize * 1.50)`）
    - `DynamicListFontWeight`、`DynamicQuickPasteSummaryMaxLines`、`DynamicQuickPasteSummaryWrapping`、`DynamicQuickPreviewBoxHeight`（`76..148 px` 自适应）。

- **修改 `src/NetClip.App/Services/InWindowShortcutMatcher.cs`**
  - 将 `Ctrl + +` / `Ctrl + -` / `Ctrl + 0`（含小键盘）纳入 `ReservedShortcuts`，避免用户自定义窗口内快捷键时冲突。

### 3.3 设计令牌与全局控件样式 (`NetClip.App/Styles`)

- **修改 `src/NetClip.App/Styles/DesignTokens.axaml`**
  - 声明上述全部动态排版资源键的默认值，确保设计期与首帧无缺失资源。

- **修改 `src/NetClip.App/Styles/Controls.axaml`**
  - 升级 `TextBlock.ClipSummary` 绑定 `DynamicListFontWeight` 与 `DynamicListLineHeight`；
  - 新增 `TextBlock.ClipMeta`（绑定 `DynamicListSubFontSize` 与 `DynamicListSubLineHeight`，替代列表副标题对 `BodySm` 固定 17px 行高的依赖）；
  - 新增 `TextBlock.QuickPreviewBody` / `TextBlock.QuickPreviewBody.mono`，统一驱动快捷弹窗底部纯文本/代码预览条的字体、字号与自适应行高；
  - 新增字体状态徽章样式（内置 / 已安装 / 缺失告警）。

### 3.4 设置页「外观与快捷弹窗」ViewModel 与视图

- **修改 `src/NetClip.App/ViewModels/SettingsViewModel.cs`**
  - 构造函数支持可选 `IFontCatalogProvider?`；
  - `DirtyTrackedPropertyNames`、`LoadFromSettings`、`BuildSettingsDraft` 全量接入 4 个新字段；
  - 扩充 `AllSearchableSettings` 跨页签检索关键词；
  - `RefreshDynamicMetricsAsync` 中异步触发系统字体扫描。

- **修改 `src/NetClip.App/ViewModels/Settings/SettingsViewModel.Appearance.cs`**
  - 管理异步字体目录加载状态、字体筛选关键词、`ShowInstalledFontsOnly`、`FilteredUiFontItems` / `FilteredCjkFontItems` / `FilteredMonoFontItems` 及防滤丢选保护（`_isUpdatingFontFilter`）；
  - 暴露字体安装状态徽章与缺失回退警告文本、支持搜索框未命中时一键设为自定义字体；
  - 扩展 `ListFontSize` 范围至 `10..24 px`，新增 `MonoFontSize`（`10..24 px`）、`ListFontWeight`、`QuickPasteSummaryMaxLines` 绑定与命令；
  - 新增 `RefreshSystemFontsCommand` 与单卡片 `ResetTypographyToDefaultsCommand`；
  - 升级实时微预览属性，支持用户自定义样本文本及标题/列表/代码三组同步预览；
  - 保持 `UiFontOptions` / `MonoFontOptions` 与现有单测完全兼容。

- **修改 `src/NetClip.App/Views/Settings/SettingsAppearanceTabView.axaml`**
  - 就地升级 Card 3 (`Tag="card_appearance_typography"`)：
    - 顶栏增加系统字体计数、刷新图标按钮与「恢复默认字体」按钮；
    - 紧凑字体筛选栏 + 仅显示已安装切换 + 未命中自定义应用提示条；
    - 三组带 WYSIWYG 项模板和状态徽章的 `FluentCombo` 字体选择器（界面主字体、中文/CJK 回退字体、代码等宽字体）及缺失告警条；
    - 列表字号、代码预览字号步进器，行高密度、列表字重与快捷弹窗摘要行数切换器；
    - 升级版实时微预览卡片（可自定义样本 + 标题行 + 快捷弹窗多行选中样本 + 代码与中文注释混排样本）。
  - 严格确保全部交互控件具备 `AutomationProperties.Name`，全部 `ComboBox` 使用 `FluentCombo` 样式类。

### 3.5 快捷弹窗即时缩放、`Aa` 排版浮层与多行摘要

- **修改 `src/NetClip.App/ViewModels/ClipboardEntryViewModel.cs`**
  - 构造时预计算 `MultiLineSummary`（最多前 4 条非空行），新增 `QuickPasteDisplaySummary` 与 `UpdateQuickPasteSummaryLines(int maxLines)`，平滑切换单行/多行摘要。

- **修改 `src/NetClip.App/ViewModels/MainWindowViewModel.cs` & `MainWindowViewModel.Fluent.cs`**
  - 新增 `AdjustTypographyZoom`、`ResetQuickTypographyZoom`、`SetQuickRowDensityCommand`、`SetQuickSummaryMaxLinesCommand`、`OpenAppearanceTypographySettingsCommand` 等命令；
  - 缩放时立即通过 `ThemeAppearanceService.ApplyAll` 更新 UI、展示浮动 Toast，并通过 250ms 防抖将新配置持久化至 SQLite；
  - `SyncFromSettings` 同步刷新快捷浮层绑定与列表项摘要模式。

- **修改 `src/NetClip.App/Views/QuickPasteWindow.axaml` & `.axaml.cs`**
  - 标题栏新增 `Aa` 快捷排版按钮及内置 `Flyout`（列表字号、代码字号、行密度、摘要行数、重置、跳转全部字体设置），确保弹出浮层不触发 `OnWindowDeactivated` 隐藏；
  - 列表项摘要与元信息切换至动态字号/字重/自适应行高/多行折行绑定；
  - 底部文本/代码/文件预览区改用自适应高度 `DynamicQuickPreviewBoxHeight` + 内部 `ScrollViewer` + 动态字号/行高；
  - 拦截 `Ctrl + +/-/0` 与 `Ctrl + 鼠标滚轮` 执行即时缩放。

### 3.6 全应用其余视图联动与跨窗口同步

- **修改 `src/NetClip.App/Views/WorkbenchView.axaml`**：主列表摘要/元信息自适应行高与字重；检视器行号槽与 `SyntaxHighlightedTextBlock` 同步绑定 `DynamicMonoFontSize` 与 `DynamicMonoLineHeight` 保持严格对齐；LaTeX 源码区与混合文本段同步联动。
- **修改 `src/NetClip.App/Views/MainWindow.axaml.cs`**：同步支持 `Ctrl + +/-/0` 与非图片区域的 `Ctrl + 滚轮` 缩放。
- **修改 `src/NetClip.App/Views/ClipEditorDialog.axaml`**：代码编辑区改用 `DynamicMonoFontSize`。
- **修改 `src/NetClip.App/App.axaml.cs` & `SettingsWindow.axaml.cs`**：支持 `"appearance:card_appearance_typography"` 带锚点打开设置页并高亮定位；当设置窗口无未保存改动时自动同步外部（如快捷弹窗缩放）写入的设置变更。

---

## 4. 风险点与边界保护

1. **筛选时下拉框误清空选中项**：在刷新 `Filtered*FontItems` 期间启用 `_isUpdatingFontFilter` 保护，防止 Avalonia `ComboBox` 在项集合重建时将 `SelectedItem` 写回 `null`。
2. **首次打开设置页零卡顿**：系统字体枚举放入后台线程执行，设置页首帧先渲染内置与推荐字体，扫描完成后再平滑并入本机字体列表。
3. **既有测试契约兼容**：
   - 更新 `SettingsAppearanceAndStorageTabTests` 中 `ListFontSize` 的边界测试值（`11..18` → `10..24`）；
   - 保持 `SettingsStageS2P1Tests` 中 `UiFontOptions` / `MonoFontOptions` / `ResolveUiFontFamily` 全部既有断言通过；
   - 保持 `SettingsAppearanceAndStorageTabTests` 中 100% WCAG `AutomationProperties.Name` 与 `FluentCombo` 审计通过。

---

## 5. 验证计划

### 自动化测试
- 新增 `tests/NetClip.Tests/TypographyEnhancementTests.cs`，覆盖：
  - 旧版配置 JSON 向后兼容反序列化、`AppSettingsSanitizer` 裁剪与 SQLite/导出导入往返；
  - `FontCatalogService` 模拟目录分类、别名安装检测、缺失字体标记及真实 `SkiaFontCatalogProvider` 烟雾测试；
  - `ThemeAppearanceService` 中英混排配对、标题字体联动、等宽回退链及 `ComputeTypographyMetrics` 行高防裁切；
  - `SettingsViewModel.Appearance` 筛选防丢选、仅显示已安装、单卡片重置、脏状态追踪；
  - `MainWindowViewModel` 实时缩放裁剪/防抖持久化、`ClipboardEntryViewModel` 多行摘要、`InWindowShortcutMatcher` 保留快捷键冲突检测；
  - XAML 硬编码字号消除与 WCAG 无障碍审计。
- 执行：
  ```powershell
  dotnet build NetClip.sln
  dotnet test NetClip.sln --nologo
  ```

### 手动验收
1. 设置页「外观与快捷弹窗」中验证系统字体扫描、刷新、搜索过滤、WYSIWYG 下拉预览、缺失字体告警、中英混排、标题字体联动、自定义样本实时微预览及单卡片重置；
2. 快捷弹窗验证 `Ctrl + +/-/0`、`Ctrl + 滚轮` 实时缩放与防抖持久化、`Aa` 快捷排版浮层不触发失焦隐藏、1/2/3 行摘要切换、24px 大字号下列表与底部预览区无裁切；
3. 主工作台与剪辑编辑器验证源码与行号在 `10–24 px` 全区间对齐，以及从快捷弹窗 `Aa` 浮层一键直达设置页字体卡片高亮定位。
