# NetClip LaTeX 公式支持与 URL 预览功能开发文档

> **文档状态**：架构设计定稿（待分阶段实施）  
> **基准时间**：2026-12-06  
> **适用代码基线**：.NET 10.0 + Avalonia 12.1.2 + SkiaSharp 3.119.4 + SQLite WAL/FTS5（Schema v9 → v10）  
> **覆盖范围**：`NetClip.Core`、`NetClip.Infrastructure`、`NetClip.Platform.Windows`、`NetClip.App`、`NetClip.Tests`  
> **核心技术选型与架构红线**：
> - **LaTeX 离线排版与光栅化**：`CSharpMath.Rendering`（纯 `netstandard2.0` + 内置 Latin Modern Math OpenType MATH 字体）+ 复用 `Avalonia.Skia 12.1.2` 已携带的 `SkiaSharp 3.119.4` 编写薄渲染桥接层 `SkiaLatexRenderer`（零 WebView2、零新增原生 DLL、完全规避 Avalonia 12 / SkiaSharp 3 二进制兼容风险）
> - **URL 预览双层架构**：**L1 本地零网络结构化解析**（0ms 即时展示协议/域名/路径/脱敏参数/去追踪清理）+ **L2 隐私优先按需抓取**（默认 `OnSelect` 选中停留 250ms 后才触发，绝不在后台剪贴板捕获时盲目外联；内置 `SocketsHttpHandler.ConnectCallback` 防 DNS Rebinding / SSRF、敏感参数熔断、256 KB 流式 `<head>` 截断、Skia 图片重编码净化、SQLite v10 + 独立磁盘缓存双层治理）
> - **隐私与工程一致性**：全面遵循 NetClip Never-Log 脱敏红线、`[LoggerMessage]` 编译期零分配日志、CompiledBindings（`AvaloniaUseCompiledBindingsByDefault=true`）与 CI `TreatWarningsAsErrors=true` 零警告要求

---

## 目录

1. [现状架构盘点与集成边界](#一现状架构盘点与集成边界)
2. [LaTeX 公式支持详细设计](#二latex-公式支持详细设计)
3. [URL 预览功能详细设计](#三url-预览功能详细设计)
4. [领域模型、配置与检索体系统一扩展](#四领域模型配置与检索体系统一扩展)
5. [UI/UX 交互设计与 Fluent v2 视觉规范](#五uiux-交互设计与-fluent-v2-视觉规范)
6. [可观测性、结构化日志与隐私红线对齐](#六可观测性结构化日志与隐私红线对齐)
7. [性能 SLA、内存预算与单文件发布治理](#七性能-sla内存预算与单文件发布治理)
8. [分阶段实施路线图与文件变更清单](#八分阶段实施路线图与文件变更清单)
9. [测试策略、安全验收矩阵与风险应对](#九测试策略安全验收矩阵与风险应对)

---

## 一、现状架构盘点与集成边界

### 1.1 当前四层架构与扩展锚点

基于当前代码库实测（.NET 10.0 / Avalonia 12.1.2 / SQLite Schema v9），NetClip 各工程的职责与本次双功能的精准扩展锚点如下：

| 工程 | 现状核心职责与关键文件 | 已具备的相关基础能力 | 本次扩展锚点与新增职责 |
| :--- | :--- | :--- | :--- |
| **`NetClip.Core`** | 纯领域层（仅依赖 `MEL.Abstractions`）：`ClipboardContentType.cs`、`SemanticClassifier.cs`、`QueryPrefixParser.cs`、`SpecialPasteTransformer.cs`、`SyntaxTokenizer.cs`、`AppSettings.cs`、`AppSettingsSanitizer.cs`、`ClipboardHistoryService.cs`、`CoreLogEvents.cs` | 已有 `SemanticClipKind.Link = 4`、`SemanticClassifier.UrlRegex()`、`SyntaxTokenKind.Url`、`SpecialPasteTransform`（0–19）、`CoreLogEvents`（3001–3032） | 追加 `SemanticClipKind.Latex = 7`；新增 `LatexFormulaDetector`、`LatexNormalizer`、`UrlCanonicalizer`、`UrlPrivacyGuard`、`UrlExtractionHelper`；扩展 `QueryPrefixParser`、`SyntaxTokenizer`、`SpecialPasteTransformer`、`ClipboardStats`、`AppSettings` 及服务抽象接口（`ILatexRenderService`、`IUrlPreviewService`、`IUrlPreviewRepository`） |
| **`NetClip.Infrastructure`** | 数据与外部服务层（SQLite + Serilog）：`SchemaMigrator.cs`（v9）、`SqliteClipboardRepository.cs`、`StoragePathResolver.cs`、`LocalImageStorageService.cs`、`DataTransferService.cs`、`GitHubUpdateCheckService.cs`、`SensitivePropertyRedactionEnricher.cs`、`DiagnosticsBundleService.cs` | 已有增量式事务化迁移框架、`StoragePathResolver`（便携/自定义/标准三模式）、`HttpClient` 离线容错范式、Serilog 结构化脱敏管道 | 升级 `SchemaMigrator` 至 **v10**（新增 `url_previews` 缓存表）；扩展 `ResolvedStoragePaths` 增加 `UrlPreviewCacheDirectory`；新增 `SqliteUrlPreviewRepository`、`IpAddressSafetyValidator`、`HtmlMetadataExtractor`、`UrlPreviewService`（含 SSRF/DNS Rebinding 防护与磁盘缓存配额清理）；加固 `SensitivePropertyRedactionEnricher` 与 `DiagnosticsBundleService` |
| **`NetClip.Platform.Windows`** | Win32 原生集成：`WindowsClipboardGateway.cs`、`WindowsClipboardPrivacyInspector.cs`、`WindowsMediaOcrService.cs` | `WindowsClipboardGateway.WriteAsync` 已完整支持将 `ClipboardContentType.Image`（32-bit RGBA PNG + CF_DIB）原子写回系统剪贴板并记录序列号防自回环 | **零侵入**：LaTeX 导出「复制为高清 PNG」直接复用 `IClipboardHistoryService` 新增的 `CopyTransientImageAsync(...)` → 既有 `IClipboardGateway.WriteAsync` 链路 |
| **`NetClip.App`** | Avalonia 12 Fluent v2 UI：`App.axaml.cs`、`ClipboardEntryViewModel.cs`、`MainWindowViewModel.cs` / `.Fluent.cs`、`WorkbenchView.axaml`、`QuickPasteWindow.axaml`、`ClipEditorDialog.axaml`、`SettingsWindow.axaml`、`AsyncBitmapCache.cs`、`SyntaxHighlightedTextBlock.cs`、`DesignTokens.axaml` | 已在 `ClipboardEntryViewModel` 提取 `DetectedUrl` / `HasOpenableUrl`；`WorkbenchView` 已有 4 页签 Text Inspector 与「打开链接」按钮；`QuickPasteWindow` 已有底部 76px 自适应预览条；传递依赖已含 **`SkiaSharp 3.119.4`** | 注册 LaTeX / URL Preview DI 单例；实现 `SkiaLatexRenderer`、`AsyncLatexRenderCache`、`LatexFormulaView` 与 `UrlPreviewCard` 控件；扩展 Workbench Inspector 预览页签、QuickPaste 底部自适应条、ClipEditor 公式实时预览、右键菜单与 SettingsWindow 3 个现有页签 |
| **`NetClip.Tests`** | xUnit 回归与安全套件（24 个测试文件） | 已有 `SemanticAndAutoRuleTests`、`P0SecurityAndStabilityTests`、`SqliteClipboardRepositoryTests`、`LoggingAndDiagnosticsTests` 等 | 新增 LaTeX 检测/防误判/渲染、URL 隐私/SSRF/DNS Rebinding/HTML 解析/v10 迁移/缓存淘汰、以及 ViewModel 与 Never-Log 脱敏回归测试 |

### 1.2 架构审计发现的既有前置缺口（顺带收敛修复）

在结合代码基线梳理过程中，发现以下 5 处与本次需求直接相关的前置细节，将在 **Phase 0** 中同步修复：

1. **`DesignTokens.axaml` 缺少 `IconLink` 矢量资源**：`src/NetClip.App/Converters/ClipboardConverters.cs` 第 37 行将 `SemanticClipKind.Link` 映射至 `"IconLink"`，但 `DesignTokens.axaml`（L21–L88）中尚未定义 `IconLink`（由 `IconLightMode` 直接跳至 `IconMergeType`），导致链接图标解析返回 `null`。
2. **`ClipboardEntryViewModel.LeadingIconKey` 遗漏 `SemanticClipKind.Link`**：第 91–99 行 `switch` 未处理 `SemanticClipKind.Link`，导致 QuickPaste 列表中所有 URL 条目回退显示普通文档图标 `IconDescription`。
3. **`QueryPrefixParser.cs` 缺少 `type:url` / `type:link` 与 `type:latex` / `type:math`**：当前仅支持 `json`、`sql/code/xaml/cmd/cli`、`png/img/image`、`file/files/hdrop/path`、`text/txt`、`lan/sync`。
4. **`SqliteClipboardRepository.GetStatsAsync()` 分桶硬编码**：第 511 行 `semantic_kind IN (0, 4, 6)` 聚合计算 `TextLinkCount`，新增 `SemanticClipKind.Latex = 7` 后须同步更新 SQL 统计并扩展 `ClipboardStats` 的 `LinkCount` 与 `LatexCount`（使用默认参数 `= 0` 保证调用兼容）。
5. **文档基线版本差异**：`README.md` 局部仍标注 Schema v7/v8，实际 `SchemaMigrator.LatestSchemaVersion` 已为 **v9**；本次数据库演进版本号应严格定为 **v10**。

### 1.3 总体数据流与分层集成架构

```mermaid
flowchart TB
    subgraph Core["NetClip.Core (纯领域层 · 零 UI/网络依赖)"]
        SC["SemanticClassifier"]
        LD["LatexFormulaDetector & LatexNormalizer"]
        UC["UrlCanonicalizer & UrlPrivacyGuard"]
        UE["UrlExtractionHelper"]
        SP["SpecialPasteTransformer (+4 项转换)"]
        ST["SyntaxTokenizer (+LaTeX 着色)"]
        QP["QueryPrefixParser (+type:latex / type:url)"]
        SC --> LD
    end

    subgraph Infra["NetClip.Infrastructure (持久化与安全网络层)"]
        SM["SchemaMigrator (v9 -> v10 url_previews)"]
        UR["SqliteUrlPreviewRepository"]
        SSRF["IpAddressSafetyValidator & ConnectCallback"]
        HTML["HtmlMetadataExtractor (流式 256KB /head 截断)"]
        IMG["PreviewImageSanitizer (MagicBytes + Skia 降采样)"]
        UPS["UrlPreviewService (L1 内存 + L2 SQLite + 限流)"]
        RED["SensitivePropertyRedactionEnricher (Never-Log)"]
        UPS --> UC
        UPS --> UR
        UPS --> SSRF
        UPS --> HTML
        UPS --> IMG
        UR --> SM
    end

    subgraph App["NetClip.App (Avalonia 12 + SkiaSharp 3 UI 层)"]
        LR["SkiaLatexRenderer (CSharpMath.Rendering + SkiaSharp 3)"]
        LC["AsyncLatexRenderCache (64 项 LRU + In-Flight 去重)"]
        BC["AsyncBitmapCache (复用 96 项 LRU 解码封面/图标)"]
        VM["MainWindowViewModel & ClipboardEntryViewModel"]
        WB["WorkbenchView (文本检视器预览增强)"]
        QPW["QuickPasteWindow (底部 76px 自适应预览条)"]
        CE["ClipEditorDialog (公式实时分栏预览)"]
        SET["SettingsWindow (Tab3 隐私 / Tab5 外观 / Tab6 缓存)"]
        VM --> LD
        VM --> UE
        VM --> LR
        VM --> UPS
        LR --> LC
        WB --> VM
        QPW --> VM
        CE --> LR
        WB --> BC
        QPW --> BC
    end

    CLIP["Win32 剪贴板捕获 / 手动新建 / LAN 同步写入"] --> SC
```

---

## 二、LaTeX 公式支持详细设计

### 2.1 技术选型与 Avalonia 12 / SkiaSharp 3 兼容性评估

NetClip 当前运行在 **`.NET 10.0` + `Avalonia 12.1.2`**，经核查 `NetClip.deps.json`，`Avalonia.Skia 12.1.2` 已强制传递引入 **`SkiaSharp 3.119.4`** 与 `HarfBuzzSharp 8.3.1.3`。在此约束下，对主流 .NET LaTeX 渲染方案进行全面评估：

| 评估维度 | 方案 A：`CSharpMath.Rendering` + 自研 `SkiaSharp 3` 薄渲染桥接（**推荐首选**） | 方案 B：`Sylinko.CSharpMath.Avalonia` v12.0.0（**备选评估**） | 方案 C：`XamlMath.Shared` 2.1.0 + 自研 Avalonia/Skia 渲染桥接 | 方案 D：`WebView2` + KaTeX 离线包 |
| :--- | :--- | :--- | :--- | :--- |
| **Avalonia 12 & SkiaSharp 3 兼容性** | **极佳**：`CSharpMath.Rendering` 仅目标 `netstandard2.0`，**零 UI / 零 SkiaSharp 依赖**；桥接层直接编译针对工程内现有 `SkiaSharp 3.119.4`，永不出现 `MissingMethodException` 或版本降级 | **良好**：社区活跃维护分支，已跟进 Avalonia 12；但强耦合第三方包对 Avalonia/Skia 升级节奏的跟进，须验证无 `NU1605` 及漏洞警告 | **良好**：`XamlMath.Shared` 零外部依赖；但需自行实现完整字形绘制后端，开发量略大于方案 A | 需额外引入 WebView2 COM 互操作层，与 Avalonia Mica / Borderless 窗口易出现句柄叠加闪烁与焦点抢占 |
| **排版质量与语法覆盖** | **高**：移植自 `iosMath`，内置完整 **Latin Modern Math** OpenType MATH 表，同时支持独立公式（`MathPainter`）与**图文混排**（`TextPainter`，可混合中英文段落与 `$...$` / `$$...$$`） | 与方案 A 同源（均基于 `CSharpMath.Rendering` 内核） | **中高**：基于 Computer Modern 字体表，常见数学公式排版优秀，但原生**不支持图文混排**，矩阵与现代宏覆盖弱于 CSharpMath | **最高**：完整 KaTeX 生态，但代价远超剪贴板工具定位 |
| **导出高清 PNG 能力** | **原生一体**：直接绘制到 `SKSurface` 输出 2x/3x 透明或纯色底 32-bit RGBA PNG 字节流，一键写回剪贴板 | 需在控件外额外构造离屏绘制或截图 | 需自建 Skia 光栅化路径 | 依赖浏览器截屏 Canvas 导出，异步链路重、延迟高 |
| **内存与单文件体积增量** | 极轻量：纯托管约 **1.2–1.8 MB**（含内嵌数学字体），零原生 DLL，运行时内存增量 < 12 MB | 约 1.5–2.2 MB | 约 1.0–1.5 MB | 常驻 EdgeWebView2 多进程额外占用 **80–150 MB 内存**，破坏轻量工具定位 |
| **开源协议与安全审计** | MIT 协议，无 JS 执行面、无网络行为 | MIT 协议（需在 CI 中经 `dotnet list package --vulnerable` 审计） | MIT 协议 | 涉及 Chromium 进程安全边界与本地资源托管 |

> **最终选型结论**：
> 1. **主方案采用方案 A**：仅在 `src/NetClip.App/NetClip.App.csproj` 引入 `CSharpMath.Rendering`（`0.5.1` 稳定版，或在实施前实测 `1.0.0` 正式/候选版）并显式引用 `SkiaSharp`（版本严格锁定与 `Avalonia.Skia 12.1.2` 一致的 `3.119.4`，避免额外体积或版本冲突）。在 `NetClip.App/Services/Latex/` 下实现约 200 行的 `SkiaLatexGraphicsContext : IGraphicsContext<SKColor, SKPoint>` 与 `SkiaLatexRenderer`（封装 `CSharpMath.Rendering.FrontEnd.MathPainter` 与 `TextPainter`）。
> 2. **实施期校验门禁**：若需直接复用控件手势/排版特性，可在 Phase 2 开头先用独立 POC 评估 `Sylinko.CSharpMath.Avalonia` v12.0.0 是否满足 `TreatWarningsAsErrors=true`、`dotnet list package --vulnerable --include-transitive` 零漏洞与 `PublishSingleFile=true`；无论底层采用自研 Skia 桥接还是封装库，UI 层统一通过 `NetClip.Core.Abstractions.ILatexRenderService` 解耦，确保未来可无痛替换引擎（包括未来可选插件化扩展 KaTeX / Typst）。

### 2.2 LaTeX 识别、语义分类与防误判引擎（`NetClip.Core`）

#### 2.2.1 语义分类优先级调整

在 `src/NetClip.Core/Models/ClipboardContentType.cs` 追加枚举值（保持 0–6 原整数值绝对不变）：

```csharp
public enum SemanticClipKind
{
    Text = 0,
    Code = 1,
    Json = 2,
    Cli = 3,
    Link = 4,
    Image = 5,
    Files = 6,
    Latex = 7 // 新增：独立数学公式剪辑
}
```

`SemanticClassifier.Classify(ClipboardContentType contentType, string? textContent)` 判定顺序调整为：

1. `Image` / `Files` 直接返回；
2. `IsValidJson(text)` → `SemanticClipKind.Json`；
3. `text.Length <= 2048 && UrlRegex().IsMatch(sample)` → `SemanticClipKind.Link`；
4. `CliRegex().IsMatch(sample)` → `SemanticClipKind.Cli`；
5. **`LatexFormulaDetector.IsStandaloneFormula(sample)` → `SemanticClipKind.Latex`**（置于 `LooksLikeCode` 之前，因为多行 `\begin{align}...\end{align}` 或带 `{}` / `=` 的 LaTeX 易被代码启发式规则误捕获）；
6. `LooksLikeCode(sample)` → `SemanticClipKind.Code`；
7. 默认 `SemanticClipKind.Text`（即使归类为 `Text`，如果包含嵌入式 `$...$` / `$$...$$`，Workbench 检视器仍通过 `LatexFormulaDetector.Analyze()` 识别为混合公式文本并提供渲染切换）。

#### 2.2.2 三类内容形态与精确识别规则

在 `src/NetClip.Core/Services/LatexFormulaDetector.cs` 实现纯函数、零副作用的检测与切分引擎：

```csharp
namespace NetClip.Core.Models;

public enum LatexMatchKind
{
    None = 0,
    StandaloneDelimited = 1,   // $$...$$ / \[...\] / \(...\) / 整段 $...$ / \begin{env}...\end{env}
    StandaloneBare = 2,        // 无定界符的纯数学表达式，如 \frac{-b \pm \sqrt{b^2-4ac}}{2a}
    EmbeddedInText = 3         // 普通文本中夹杂 1 个或多个行内/块级公式
}

public sealed record LatexSegment(
    bool IsFormula,
    bool IsDisplayMode,        // true = 块级居中 ($$, \[, \begin{...}); false = 行内 ($, \()
    string RawText,            // 含定界符的原文切片
    string NormalizedFormula,  // 去除外层定界符后的纯 TeX 表达式
    int StartIndex,
    int Length);

public sealed record LatexDetectionResult(
    LatexMatchKind MatchKind,
    int ConfidenceScore,       // 0..100
    IReadOnlyList<LatexSegment> Segments,
    bool TruncatedByLimit)
{
    public bool HasLatex => MatchKind != LatexMatchKind.None && Segments.Any(s => s.IsFormula);
    public bool IsStandalone => MatchKind is LatexMatchKind.StandaloneDelimited or LatexMatchKind.StandaloneBare;
    public int FormulaCount => Segments.Count(s => s.IsFormula);
}
```

**核心识别算法与反误判规则（逐条强约束）**：

1. **显式数学定界符（高置信度 90–100）**：
   - 块级：`$$ ... $$`、`\[ ... \]`、`\begin{env} ... \end{env}`（环境白名单：`equation`、`equation*`、`align`、`align*`、`aligned`、`gather`、`gather*`、`multline`、`cases`、`dcases`、`matrix`、`pmatrix`、`bmatrix`、`Bmatrix`、`vmatrix`、`Vmatrix`、`smallmatrix`、`split`、`array`）。
   - 行内：`\(...\)`、以及遵循 **Pandoc / MathJax 严谨定界原则**的 `$ ... $`：
     - 忽略转义 `\$`；
     - 左 `$` 后紧跟的字符**不得为空白字符**（拦截 `$ 100`）；
     - 右 `$` 前紧邻的字符**不得为空白字符**；
     - 右 `$` 后紧跟的字符**不得为 ASCII 数字**（拦截 `$5 to $10` 与 `$5.99` 价格区间）；
     - 行内 `$ ... $` 不允许跨越空行（`\n\s*\n`），且内部不可仅由纯数字/货币/逗号组成（如 `$1,200$` 直接拒绝）。
   - **独立判定**：去除首尾空白后，若整段文本恰好被一对块级/行内数学定界符完整包裹（或仅由连续的数学环境构成），则判为 `StandaloneDelimited`。

2. **无定界符“裸公式”启发式评分（仅在 `AutoDetectBareLatex = true` 且文本 ≤ 2048 字符时启用）**：
   - **前置负向否决（任一命中即判 `None`）**：
     - 命中 Windows 路径特征（`[A-Za-z]:\\` 或 `\\\\server\\share`）；
     - 命中代码强特征（`public class`、`using System`、`SELECT ... FROM`、`function(`、`import ... from`、`const `、`#!/`、XML/HTML 标签 `<div` / `<Grid`）；
     - 命中编程语言转义/正则密集特征（无数学命令，仅含 `\n`、`\r`、`\t`、`\"`、`\d`、`\w`、`\s`、`\b`）；
     - 命中 Markdown 代码围栏 `` ``` ``（代码块内部不按裸公式处理）。
   - **正向权重计分（总分 ≥ 60 且至少包含 1 个数学宏命令才判定为 `StandaloneBare`）**：
     - 高权重结构命令（+40 分/类）：`\frac`、`\dfrac`、`\tfrac`、`\sqrt`、`\sum`、`\prod`、`\int`、`\iint`、`\oint`、`\lim`、`\binom`、`\overline`、`\underline`、`\hat`、`\vec`、`\mathbb`、`\mathcal`、`\mathbf`、`\mathrm`、`\text`、`\left` / `\right`；
     - 希腊字母与标准算符（+20 分/类，最多累计 +40）：`\alpha`..`\omega`、`\Alpha`..`\Omega`、`\partial`、`\nabla`、`\infty`、`\approx`、`\neq`、`\leq`、`\geq`、`\equiv`、`\cdot`、`\times`、`\pm`、`\mp`、`\to`、`\rightarrow`、`\Rightarrow`、`\in`、`\notin`、`\subset`、`\cup`、`\cap`、`\forall`、`\exists`、`\sin`、`\cos`、`\tan`、`\log`、`\ln`、`\exp`；
     - 数学上下标/分组结构（+15 分）：`_{...}`、`^{...}`、`x_i`、`x^2` 配合 `=` / `+` / `-`。

3. **安全护栏（防 TeX-Bomb / ReDoS / OOM）**：
   - **扫描截断**：`MaxLatexScanChars = 16 * 1024`，超出部分不参与扫描，保护热路径 P99 < 1.5 ms；
   - **单公式上限**：`MaxSingleFormulaChars = 4096`，超出不送渲染器，显示「公式过长（> 4,096 字符），已切换为源码视图」；
   - **花括号嵌套上限**：线性扫描检查 `{` / `}` 最大深度 ≤ `32`，拦截恶意构造的深层嵌套公式导致的栈溢出；
   - **混合文档公式数上限**：单条混合文本最多渲染前 `24` 段公式，超出部分折叠为纯文本并提示总数；
   - **零回溯正则**：全部使用 `[GeneratedRegex(..., RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]` 或 `RegexOptions.NonBacktracking` 手写线性状态机（推荐定界符扫描器直接用 `ReadOnlySpan<char>` 线性单遍扫描，O(N) 零回溯且零额外字符串分配）。

### 2.3 渲染管线、主题适配与缓存架构

#### 2.3.1 跨层接口定义（`NetClip.Core/Abstractions/ILatexRenderService.cs`）

```csharp
namespace NetClip.Core.Abstractions;

public enum LatexBackgroundMode
{
    Transparent = 0,
    ThemeSurface = 1,
    PaperLight = 2,
    PaperDark = 3
}

public sealed record LatexRenderOptions(
    float FontSize = 18f,
    float DpiScale = 2f,
    string ForegroundColorHex = "#191C1D",
    string? BackgroundColorHex = null,
    bool IsDisplayMode = true,
    int MaxWidthPixels = 1600,
    int PaddingPixels = 16);

public sealed record LatexRenderResult(
    bool Succeeded,
    byte[]? PngBytes,
    int PixelWidth,
    int PixelHeight,
    string? ErrorMessage,
    double ElapsedMs)
{
    public static LatexRenderResult Failure(string errorMessage, double elapsedMs = 0)
        => new(false, null, 0, 0, errorMessage, elapsedMs);
}

public interface ILatexRenderService
{
    Task<LatexRenderResult> RenderToPngAsync(
        string latexExpression,
        LatexRenderOptions options,
        CancellationToken ct = default);
}
```

> **架构亮点**：`ILatexRenderService` 返回与平台/UI 框架无关的 `PngBytes`（`byte[]`）与尺寸，使 `NetClip.Core` 与单元测试完全不依赖 Avalonia 渲染线程；在 `NetClip.App` 中由 `AsyncLatexRenderCache` 将渲染结果直接缓存为 Avalonia `Bitmap` 供 UI 绑定，同时保留原始 `PngBytes` 路径供「复制为高清 PNG」「另存为 PNG」复用。

#### 2.3.2 `SkiaLatexRenderer` 实现要点（`NetClip.App/Services/Latex/`）

1. **预处理规范化（`LatexNormalizer`）**：
   - 统一剥离外层 `$` / `$$` / `\(` / `\[`；
   - 将少量常见但 CSharpMath 需适配的别名做安全标准化（如 `\bm{x}` → `\boldsymbol{x}`、`\leqslant` → `\leq`、`\geqslant` → `\geq`、`\mathbb{R}` 保留、`\\` 换行与 `align` 对齐符 `&` 兼容处理）；
   - 将不支持的文档级包装（如 `\begin{equation}` / `\end{equation}` 编号环境）转换为纯数学体送入 `MathPainter`，避免因 `\begin{equation}` 报错而无法渲染。
2. **后台线程光栅化与画布上限**：
   - 全程在 `Task.Run(..., ct)` 后台线程池执行，绝不占用 Avalonia UI 线程；
   - 先使用 `MathPainter.Measure()` 计算逻辑边界 `RectF`，结合 `DpiScale`（1x–4x）与 `PaddingPixels` 计算画布像素尺寸，硬钳制最大位图尺寸 **`MaxBitmapWidth = 3840`, `MaxBitmapHeight = 2160`**（单图解码内存 ≤ 32 MB，防超长公式 OOM）；
   - 通过 `SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul))` 绘制背景（透明或指定主题背景色）与公式矢量路径，编码为无损 PNG（`SKEncodedImageFormat.Png`）。
3. **有界内存 LRU 缓存（`AsyncLatexRenderCache`）**：
   - 参照现有 `src/NetClip.App/Services/AsyncBitmapCache.cs` 的经典设计（`Dictionary + LinkedList` 有界 LRU + `ConcurrentDictionary<string, Task<LatexRenderCacheEntry?>>` In-Flight 去重）；
   - 容量上限 `maxEntries = 64`，CacheKey = `"{FormulaSha256Hex}|{DisplayMode}|{FontSize:F1}|{DpiScale:F2}|{ForegroundHex}|{BgHex}"`；
   - **切主题无闪烁**：Light Fluent（前景色 `#191C1D`）与 Dark Mica（前景色 `#E1E3E4`）自然命中各自 CacheKey，主题切换时监听 `ActualThemeVariantChanged` 异步重绘。
4. **语法失败平滑降级**：
   - 当 `MathPainter.ErrorMessage` 非空或抛出解析异常时，返回 `LatexRenderResult.Failure(painter.ErrorMessage, elapsedMs)`；
   - UI 在渲染区顶部展示紧凑的 `WarningBrush` 错误提示条（含具体未识别宏名或括号不匹配提示），下方自动展示带 TeX 语法高亮的源码，保证零崩溃、可立即点击「编辑」修正。

### 2.4 LaTeX 专属生产力交互与剪贴板写回

1. **特殊粘贴转换（`SpecialPasteTransformer` 扩展）**：
   - `WrapLatexInline = 20`：将公式规范化为单行 `$...$`（若已有 `$$` 或 `\(` 先剥离再重包）；
   - `WrapLatexDisplay = 21`：将公式规范化为块级 `$$\n...\n$$`；
   - `StripLatexDelimiters = 22`：剥离所有外层定界符，仅保留纯 TeX 表达式。
2. **「复制为高清 PNG 图片」闭环（零自回环）**：
   - 在 `IClipboardHistoryService` 新增 `Task<bool> CopyTransientImageAsync(byte[] pngBytes, int width, int height, CancellationToken ct = default)`；
   - 内部计算图片 SHA-256，调用 `SuppressNextCapture(hash, ClipboardContentType.Image, DefaultSuppressionWindow)` 后经 `_clipboardGateway.WriteAsync(...)` 写入系统剪贴板（同时写 PNG 保留透明通道 + CF_DIB 兼容 Word/PowerPoint/微信/QQ/飞书），**不会**把临时导出的公式图再次捕获污染剪贴板历史！
3. **`SyntaxTokenizer` TeX 语法着色**：
   - 在 `SyntaxTokenizer.TokenizeLine` 增加 `SemanticClipKind.Latex` 分支：`TokenizeLatexLine` 识别：
     - `%...` 注释 → `SyntaxTokenKind.Comment`；
     - `\command` 宏命令（如 `\frac`、`\sum`、`\begin`）→ `SyntaxTokenKind.Keyword`；
     - `$`、`$$`、`\[`、`\]`、`\(`、`\)`、`&`、`\\` → `SyntaxTokenKind.Flag`；
     - `{`、`}`、`[`、`]`、`_`、`^` → `SyntaxTokenKind.JsonKey`（复用深蓝/浅蓝高对比度色值，无需新增画刷）；
     - 数字常量 → `SyntaxTokenKind.Number`。

---

## 三、URL 预览功能详细设计

### 3.1 双层预览架构与隐私优先原则

NetClip 是**本地优先、安全敏感型剪贴板工具**，用户日常复制的链接中混杂大量含一次性登录 Token 的链接、预签名云存储 URL、内部管理后台地址与隐私邮件链接。因此 URL 预览必须遵循以下三大铁律：

1. **绝不在剪贴板后台捕获瞬间自动联网**：剪贴板监听线程（`ClipboardHistoryService.CaptureCurrentClipboardAsync`）严格保持零外网 I/O，只做本地 `SemanticClassifier.Classify()` 分类；
2. **离线同样有完整预览价值（L1 本地即时结构化解析）**：即使处于离线环境、禁用外网抓取或命中隐私拦截规则，依然 0ms 呈现高可读性的 URL 结构化预览卡；
3. **联网抓取默认按需触发 + 250ms 防抖（L2 远端元数据抓取）**：提供 `UrlPreviewFetchMode` 三态配置：
   - `OnSelect`（**默认推荐**）：用户在 Workbench 或 QuickPaste 中**选中**链接条目停留 ≥ 250ms 后，若未命中本地缓存且通过隐私/SSRF 检查，才发起后台抓取；键盘快速上下翻阅时自动 `Cancel()` 取消未发送任务；
   - `Manual`（严格手动）：默认只显示 L1 本地解析卡，点击「加载网页预览」按钮后才联网；
   - `Disabled`（完全离线）：全局禁止所有 URL 预览网络请求，隐藏加载按钮，仅保留 L1 本地解析与打开链接功能。

#### L1 本地结构化解析能力（`NetClip.Core/Services/UrlCanonicalizer.cs`）

对任意合法 `http://` 或 `https://` 链接，本地零网络耗时解析为 `ParsedUrlDetails`：

- **安全协议状态**：`IsHttps`（HTTPS 绿锁标识 / HTTP 明文橙色提示）、IDN 国际化域名 Punycode 解码展示（同时若检测到混合脚本同形异义攻击特征保留 Punycode 警示）；
- **主机与路径结构**：`Host`、`Port`（非默认端口显式高亮）、`PathSegments`、`Fragment`；
- **Query 参数拆解与追踪参数识别**：
  - 将查询参数拆分为 `(Key, Value, IsSensitive, IsTrackingParam)` 列表；
  - 敏感参数值在 UI 默认显示掩码 `••••••`（可单行点击眼睛图标临时显影）；
  - 自动统计可清理追踪参数数量（`utm_*`、`fbclid`、`gclid`、`msclkid`、`spm`、`vd_source`、`igshid`、`si`、`ref_src`、`mc_cid`、`mc_eid` 等），提供一键「复制纯净链接」；
- **知名站点零网络语义徽章（本地规则，零请求）**：
  - `github.com/{owner}/{repo}/pull/{n}` → 徽章 `GitHub PR #{n}`；`/issues/{n}` → `GitHub Issue #{n}`；
  - `arxiv.org/abs/{id}` → `arXiv 论文 {id}`；
  - `nuget.org/packages/{pkg}` / `npmjs.com/package/{pkg}` → `NuGet / npm 包`；
  - `bilibili.com/video/BV...` / `youtube.com/watch` → `视频链接`。

### 3.2 安全威胁模型与 SSRF / 隐私纵深防御

对标 NetClip 局域网同步 3.0 的安全审计标准，为 URL 预览建立 **8 层纵深防御体系**：

| 防线层级 | 防御目标 / 威胁场景 | 强制实施策略 | 落点模块 |
| :--- | :--- | :--- | :--- |
| **L1 协议与格式白名单** | 阻止 `file://` 本地文件读取、`javascript:`、`data:`、`gopher://`、`ftp://` 与带凭据 URL 泄漏 | 仅允许 `Uri.UriSchemeHttp` / `Uri.UriSchemeHttps`；拒绝含 `UserInfo`（`user:pass@host`）；URL 总长度上限 `2048` 字符 | `UrlCanonicalizer` |
| **L2 敏感参数静态熔断** | 防止自动抓取触发一次性魔法登录链接、密码重置链接、退订链接或泄漏 AWS 预签名/JWT/API Key | 检测 Query/Path 中的高敏参数名（`token`、`access_token`、`id_token`、`auth`、`secret`、`key`、`apikey`、`api_key`、`sig`、`signature`、`x-amz-signature`、`x-goog-signature`、`password`、`passwd`、`session`、`sid`、`ticket`、`code`、`magic`、`reset`、`verify`、`invite`、`unsubscribe`）或 JWT 模式（`eyJ[A-Za-z0-9_-]+\.eyJ...`）；命中则跳过自动抓取，UI 展示拦截原因（仅允许用户显式二次确认后手动加载） | `UrlPrivacyGuard` |
| **L3 域名策略与内网名称阻断** | 阻止泄露企业内网主机名、隐私域名黑名单（如邮箱/密码库/内部系统） | 拒绝无点号单标签主机名（如 `http://intranet/`）、`.localhost`、`.local`、`.internal`、`.lan`、`.home.arpa`；支持用户配置 `UrlPreviewIgnoredDomains`（支持精确域与 `*.example.com` 通配符） | `UrlPrivacyGuard` |
| **L4 连接层 IP 校验（防 SSRF & DNS Rebinding）** | 防止通过公网域名解析至内网 IP 或通过 DNS Rebinding 探测本机端口（`127.0.0.1`）、局域网设备（`192.168.x.x`）或云元数据接口（`169.254.169.254`） | **核心实现**：自定义 `SocketsHttpHandler.ConnectCallback` —— 自行调用 `Dns.GetHostAddressesAsync(host, ct)`，逐一通过 `IpAddressSafetyValidator.IsPublicRoutable(ip)` 校验（阻断所有私网/回环/链路本地/CGNAT/多播/保留段及 `IPAddress.MapToIPv4()` 解包后的 IPv4-mapped IPv6 `::ffff:127.0.0.1`），随后**直接对已验证的 `IPAddress` 建立 `Socket.ConnectAsync`**，彻底根除 TOCTOU DNS Rebinding！（当系统代理启用且无法解析远端 IP 时，给出显式策略开关与日志提示，默认仅直连受控公网或遵循明确安全校验） | `IpAddressSafetyValidator` + `UrlPreviewService` |
| **L5 手工重定向校验** | 防止公网 302 跳转至 `http://127.0.0.1:23443/`（含 NetClip 自身 LAN 同步端口！）或 HTTPS→HTTP 协议降级 | `SocketsHttpHandler.AllowAutoRedirect = false`；应用层循环最多跟踪 **3 跳**；每一跳解析 `Location` 相对/绝对 URI 后，完整重跑 L1–L4 校验，禁止 HTTPS 降级为 HTTP 及重定向环路 | `UrlPreviewService` |
| **L6 无痕无状态 HTTP 客户端** | 防止携带用户 Cookie / Windows NTLM 凭据 / Referer 造成隐私泄漏或 NTLM Relay | `UseCookies = false`、`UseDefaultCredentials = false`、`AutomaticDecompression = DecompressionMethods.GZip \| Deflate \| Brotli`；仅发送干净最小头（`User-Agent: NetClip-LinkPreview/1.0`、`Accept`、`Accept-Language`），绝不附带 `Referer` / `Authorization` / `Cookie` | `UrlPreviewService` |
| **L7 流式体积、超时与并发护栏** | 防止大文件下载 OOM、Slowloris 慢速连接耗尽线程池、批量滚动引发请求风暴 | 使用 `HttpCompletionOption.ResponseHeadersRead`；检查 `Content-Type`，非 `text/html` / `application/xhtml+xml`（如 PDF、ZIP、二进制流、直接图片链接）立即读取头信息返回 `NonHtmlResource` 卡片并关闭流；HTML 正文流式读取硬上限 **256 KB**，检测到 `</head>` 即刻中止下载；连接超时 `2.5s`、总超时 `5s`；全局并发信号量 `SemaphoreSlim(3)` + 同一规范化 URL 的 In-Flight `Task` 去重 | `UrlPreviewService` + `HtmlMetadataExtractor` |
| **L8 预览图重编码净化与文本清洗** | 防止恶意图片解压炸弹（100MP PNG）、伪装扩展名、SVG XXE/脚本漏洞、Unicode BiDi 视觉欺骗 | Favicon ≤ `256 KB`、OG 封面图 ≤ `2 MB`，图片 URL 须同样通过 L1–L6 SSRF 校验；校验文件头 Magic Bytes（仅允许 PNG/JPEG/WebP/GIF/ICO，**严格拒收远程 SVG**）；通过 SkiaSharp 先读 `SKCodec.Info` 拦截宽/高 > `4096 px` 或像素总数 > `16M` 的畸形图，再统一降采样重编码为纯净 PNG（Favicon 32×32，封面宽 ≤ 480px）落盘（彻底剥离第三方 EXIF/ICC 载荷）；文本侧清洗控制字符与 BiDi 覆盖字符（U+202A–U+202E、U+2066–U+2069）并截断长度（Title ≤ 200、Desc ≤ 400、SiteName ≤ 80） | `PreviewImageSanitizer` + `HtmlMetadataExtractor` |

**L4 阻断的非公网 IP 网段完整清单（`IpAddressSafetyValidator`）**：
- IPv4：`0.0.0.0/8`（当前网络）、`10.0.0.0/8`（RFC 1918）、`100.64.0.0/10`（CGNAT RFC 6598）、`127.0.0.0/8`（回环）、`169.254.0.0/16`（链路本地 / 云元数据）、`172.16.0.0/12`（RFC 1918）、`192.0.0.0/24`（IETF 协议分配）、`192.0.2.0/24` / `198.51.100.0/24` / `203.0.113.0/24`（文档测试网）、`192.168.0.0/16`（RFC 1918）、`198.18.0.0/15`（基准测试）、`224.0.0.0/4`（多播）、`240.0.0.0/4`（保留与广播）。
- IPv6：`::/128`（未指定）、`::1/128`（回环）、`::ffff:0:0/96`（解包为 IPv4 后递归应用上述 IPv4 规则）、`64:ff9b::/96`（NAT64 前缀解包校验）、`fc00::/7`（ULA 唯一本地地址）、`fe80::/10`（链路本地）、`ff00::/8`（多播）、`2001:db8::/32`（文档保留）。

### 3.3 零依赖流式 HTML 元数据提取器（`HtmlMetadataExtractor`）

为了避免引入 `AngleSharp` / `HtmlAgilityPack` 带来的包体积与安全审计维护负担，在 `NetClip.Infrastructure/UrlPreview/HtmlMetadataExtractor.cs` 实现轻量流式 `<head>` 提取器：

1. **字符集探测**：优先读取 HTTP `Content-Type: ...; charset=...`，若未声明则在前 4 KB 字节中扫描 `<meta charset="...">` 或 `<meta http-equiv="Content-Type" content="...charset=...">`（通过 `CodePagesEncodingProvider` 注册支持常见中文编码 `GB18030` / `GBK`，回退 `UTF-8`）。
2. **元数据提取优先级**：
   - **标题（Title）**：`og:title` → `twitter:title` → `<title>...</title>`；
   - **摘要（Description）**：`og:description` → `twitter:description` → `<meta name="description">`；
   - **站点名（SiteName）**：`og:site_name` → `application-name` → 归一化 Host；
   - **封面图（ThumbnailUrl）**：`og:image:secure_url` → `og:image` → `twitter:image`（解析相对路径为基于 `finalUrl` 的绝对 URL）；
   - **站点图标（FaviconUrl）**：`<link rel="icon">` / `<link rel="shortcut icon">` / `<link rel="apple-touch-icon">` → 回退 `{scheme}://{authority}/favicon.ico`；
   - **规范链接（CanonicalUrl）**：`<link rel="canonical">`。
3. **容错与清洗**：支持单引号/双引号/无引号属性、属性乱序、大小写不敏感、多行换行 `<title>`；执行 `WebUtility.HtmlDecode()`、空白折叠、控制字符与 BiDi 字符过滤。

### 3.4 SQLite Schema v10、存储目录与缓存治理

#### 3.4.1 Schema v10 迁移脚本（`src/NetClip.Infrastructure/Data/SchemaMigrator.cs`）

将 `LatestSchemaVersion` 从 `9` 升级至 **`10`**，新增 `ApplyVersion10Async`（不触碰 `clipboard_entries` 主表，无需重建 FTS5，升级耗时 < 5 ms）：

```sql
CREATE TABLE IF NOT EXISTS url_previews (
    url_hash             TEXT    PRIMARY KEY,
    canonical_url        TEXT    NOT NULL,
    final_url            TEXT    NULL,
    host                 TEXT    NOT NULL,
    status               INTEGER NOT NULL DEFAULT 0, -- 0=Pending, 1=Succeeded, 2=Failed, 3=BlockedByPolicy, 4=NonHtmlResource
    http_status_code     INTEGER NULL,
    content_type         TEXT    NULL,
    content_length       INTEGER NULL,
    title                TEXT    NULL,
    description          TEXT    NULL,
    site_name            TEXT    NULL,
    favicon_path         TEXT    NULL,               -- 相对文件名，位于 cache/url_previews/
    thumbnail_path       TEXT    NULL,               -- 相对文件名，位于 cache/url_previews/
    thumbnail_width      INTEGER NULL,
    thumbnail_height     INTEGER NULL,
    error_code           TEXT    NULL,
    fetched_at_utc       TEXT    NOT NULL,
    expires_at_utc       TEXT    NOT NULL,
    last_accessed_at_utc TEXT    NOT NULL
);

CREATE INDEX IF NOT EXISTS idx_url_previews_expires
    ON url_previews (expires_at_utc);

CREATE INDEX IF NOT EXISTS idx_url_previews_last_accessed
    ON url_previews (last_accessed_at_utc);
```

> **URL 规范化与哈希键设计**：`url_hash = SHA256(CanonicalizeForCacheKey(url))`，规范化包含：Scheme 与 Host 小写、移除默认端口（`:80` / `:443`）、移除 `#fragment`、剥离已知追踪参数（`utm_*` 等），使同一篇文章携带不同营销追踪后缀时直接复用同一条缓存，避免冗余网络抓取与磁盘占用。

#### 3.4.2 缓存目录物理隔离与跨系统边界

在 `src/NetClip.Infrastructure/Data/StoragePathResolver.cs` 中扩展 `ResolvedStoragePaths`：

```csharp
public sealed record ResolvedStoragePaths(
    bool IsPortableMode,
    string DataDirectory,
    string DatabasePath,
    string ImagesDirectory,
    string LogsDirectory,
    string? ConfiguredCustomDatabasePath,
    string UrlPreviewCacheDirectory = ""); // 默认值兼容既有测试构造调用
```

- 标准模式：`%LocalAppData%\NetClip\cache\url_previews\`
- 自定义数据库目录：`{CustomDataDir}\cache\url_previews\`
- 便携模式：`{AppBaseDir}\data\cache\url_previews\`

**与 NetClip 既有子系统的清晰边界**：

| 既有子系统 | 对 `url_previews` 表与 `cache/url_previews/` 的处理策略 | 设计理由 |
| :--- | :--- | :--- |
| **`LocalImageStorageService` 孤儿截图清理** | **完全隔离**，互不扫描对方目录 | 防止误删未在 `clipboard_entries.image_path` 中引用的 URL 缩略图/图标 |
| **`DataTransferService`（`.ncbak` / JSON 导出恢复）** | **显式排除**，不导出 `url_previews` 及预览图缓存 | 预览缓存属可再生网络派生数据，排除后保持备份精简、确定性且避免泄漏浏览元数据 |
| **`StoragePathResolver.MigrateStorageDataAsync`** | 迁移 DB 后在新目录创建空 `cache\url_previews\`，不搬运旧缩略图文件；读取缺失图片时平滑重建 | 加快在线迁移速度，避免大量小文件 I/O 失败阻塞数据库迁移 |
| **`LanSyncService`（局域网加密同步 v3）** | **不同步预览缓存**；对端收到 URL 剪辑后遵循对端本机 `UrlPreviewFetchMode` 隐私策略按需解析/加载 | 尊重每台设备的独立网络环境与隐私开关 |
| **`DiagnosticsBundleService`（脱敏诊断包）** | **绝不包含** `url_previews` 行数据与缓存图片；`environment.json` 仅记录缓存条数与总字节数 | 严格遵守零隐私泄漏红线 |

#### 3.4.3 缓存过期、配额与负缓存策略

- **L1 内存缓存**：`UrlPreviewService` 内部维护 128 项有界 LRU 内存缓存，二次点击切换毫秒级返回；
- **L2 SQLite + 磁盘缓存**：
  - 成功结果（`Succeeded` / `NonHtmlResource`）：默认 TTL = `AppSettings.UrlPreviewCacheTtlDays`（默认 **7 天**）；
  - 失败结果（`Failed`：超时 / DNS 失败 / 5xx / 404）：写入 **10 分钟短周期负缓存**（防止对失效链接反复请求），点击卡片「刷新」按钮可立即穿透重抓；
  - 磁盘配额守卫：当 `cache/url_previews/` 总字节数超出 `AppSettings.UrlPreviewMaxCacheMB`（默认 **50 MB**）时，按 `last_accessed_at_utc ASC` 批量淘汰最旧缓存行及对应 PNG 文件，并同步清理无数据库引用的孤儿缓存文件与超 10 分钟的 `.tmp` 残余文件；
  - 定时维护：随应用启动后台异步延迟 15 秒执行一次轻量过期/孤儿清理（参照 `App.axaml.cs` 现有启动孤儿截图清理模式）。

---

## 四、领域模型、配置与检索体系统一扩展

### 4.1 `NetClip.Core` 公共模型与接口清单

| 文件路径 | 变更类型 | 核心定义 |
| :--- | :--- | :--- |
| `src/NetClip.Core/Models/ClipboardContentType.cs` | 修改 | `SemanticClipKind` 追加 `Latex = 7` |
| `src/NetClip.Core/Models/ClipboardQuery.cs` | 修改 | `ClipboardStats` 追加可选参数 `int LinkCount = 0, int LatexCount = 0` |
| `src/NetClip.Core/Models/LatexModels.cs` | 新增 | `LatexMatchKind`、`LatexSegment`、`LatexDetectionResult`、`LatexBackgroundMode`、`LatexRenderOptions`、`LatexRenderResult` |
| `src/NetClip.Core/Models/UrlPreviewModels.cs` | 新增 | `UrlPreviewFetchMode`、`UrlPreviewStatus`、`UrlQueryParamItem`、`ParsedUrlDetails`、`UrlPreviewRecord`、`UrlPreviewCacheStats` |
| `src/NetClip.Core/Abstractions/ILatexRenderService.cs` | 新增 | `ILatexRenderService` 及 `NullLatexRenderService` 占位实现 |
| `src/NetClip.Core/Abstractions/IUrlPreviewService.cs` | 新增 | `IUrlPreviewService`（`GetPreviewAsync`、`RefreshPreviewAsync`、`GetCacheStatsAsync`、`ClearCacheAsync`、`PruneCacheAsync`）、`IUrlPreviewRepository` |
| `src/NetClip.Core/Abstractions/IClipboardHistoryService.cs` | 修改 | 新增 `CopyTransientImageAsync(byte[] pngBytes, int width, int height, CancellationToken ct = default)` |
| `src/NetClip.Core/Services/SpecialPasteTransformer.cs` | 修改 | 新增枚举值：`WrapLatexInline = 20`、`WrapLatexDisplay = 21`、`StripLatexDelimiters = 22`、`CleanUrlTrackingParams = 23` |

### 4.2 `AppSettings` 与 `AppSettingsSanitizer` 扩展矩阵

在 `src/NetClip.Core/Models/AppSettings.cs` 中新增两个配置分区，并在 `AppSettingsSanitizer.Sanitize()` 与 `AreEquivalent()` 中同步纳管：

| 配置项 | 类型 | 默认值 | 校验 / 钳制规则 | 隐私导出 / 诊断脱敏规则 |
| :--- | :--- | :--- | :--- | :--- |
| `EnableLatexPreview` | `bool` | `true` | — | 原样保留 |
| `AutoDetectBareLatex` | `bool` | `true` | — | 原样保留 |
| `LatexDefaultFontSize` | `int` | `18` | `Math.Clamp(v, 12, 36)` | 原样保留 |
| `LatexExportDpiScale` | `int` | `2` | `Math.Clamp(v, 1, 4)` | 原样保留 |
| `LatexExportTransparentBackground` | `bool` | `false` | — | 原样保留 |
| `UrlPreviewFetchMode` | `UrlPreviewFetchMode` | `OnSelect` | `Enum.IsDefined(...)` 回退 `OnSelect` | 原样保留 |
| `UrlPreviewLoadImages` | `bool` | `true` | — | 原样保留 |
| `UrlPreviewSkipSensitiveUrls` | `bool` | `true` | — | 原样保留 |
| `UrlPreviewBlockPrivateNetworks` | `bool` | `true` | — | 原样保留 |
| `UrlPreviewCacheTtlDays` | `int` | `7` | `Math.Clamp(v, 1, 90)` | 原样保留 |
| `UrlPreviewMaxCacheMB` | `int` | `50` | `Math.Clamp(v, 10, 500)` | 原样保留 |
| `UrlPreviewIgnoredDomains` | `IReadOnlyList<string>` | `DefaultIgnoredPreviewDomains`（空数组或常见隐私提示） | Trim + Lowercase + 去重，拒绝非法通配符 | 配置导出保留；**诊断包 `settings-redacted.json` 脱敏为数量摘要**（与 `IgnoredApps` 同标准） |

> **关键提醒**：`AppSettingsSanitizer.AreEquivalent()`（`AppSettingsSanitizer.cs:99`）通过屏蔽集合属性再对比 `record` 标量相等性来判断配置是否变更，新增 `UrlPreviewIgnoredDomains` 集合属性时**必须**在 `AreEquivalent()` 中同步加入 `scalarA` / `scalarB` 归零与 `SequenceEqual(..., OrdinalIgnoreCase)` 比对，否则「未保存更改」状态判断会误报！

### 4.3 搜索语法与筛选体系扩展

1. **`QueryPrefixParser.Parse()` 扩展**：
   - `type:latex`、`type:math`、`type:formula`、`type:tex` → `semanticFilter = [SemanticClipKind.Latex]`；
   - `type:url`、`type:link`、`type:web` → `semanticFilter = [SemanticClipKind.Link]`。
2. **`MainWindowViewModel.BuildQuery()` 扩展**：
   - `ActiveNavKey` / `QuickChipFilter` 新增 `"link"`（映射 `[SemanticClipKind.Link]`）与 `"latex"`（映射 `[SemanticClipKind.Latex]`）；
   - `WorkbenchView.axaml` 左侧「内容格式」WrapPanel 扩展至 6 枚紧凑 Chip：`纯文本`、`代码/JSON`、`公式 LaTeX`、`链接 URL`、`图片 PNG`、`文件列表`；
   - `QuickPasteWindow.axaml` 保持精简布局，按需通过 `type:url` / `type:latex` 或新增紧凑芯片过滤，避免换行侵占列表高度。
3. **`SqliteClipboardRepository.GetStatsAsync()` 同步修正**：
   - 新增两个聚合列：`SUM(CASE WHEN semantic_kind = 4 THEN 1 ELSE 0 END)`（`LinkCount`）与 `SUM(CASE WHEN semantic_kind = 7 THEN 1 ELSE 0 END)`（`LatexCount`）；
   - 原 `TextLinkCount` 调整为 `semantic_kind IN (0, 4, 6, 7)` 或保持纯文本兼容统计语义并在单元测试中锁定断言。

---

## 五、UI/UX 交互设计与 Fluent v2 视觉规范

### 5.1 DesignTokens 图标补齐与徽章规范

在 `src/NetClip.App/Styles/DesignTokens.axaml` 补齐缺失及新增的 24×24 Material Symbols Outlined 矢量路径：

- **`IconLink`**（修复既有缺失）：链接链条图标，用于 `SemanticClipKind.Link` 与 URL 预览卡；
- **`IconFunctions`**（新增）：数学求和符号 `Σ`，用于 `SemanticClipKind.Latex` 与公式检视器；
- **`IconPublic`**（新增）：地球图标，用于无 Favicon 时的站点默认占位；
- **`IconLock`** / **`IconGppMaybe`**（新增）：HTTPS 安全锁标 / HTTP 或敏感拦截警告标；
- **`IconLinkOff`**（新增）：链接离线/预览失败/拦截态图标。

列表条目元数据映射更新（`ImageInspectionHelper.cs` + `ClipboardEntryViewModel.cs` + `ClipboardConverters.cs`）：

| `SemanticClipKind` | `ShortFormatBadge` | `MimeLabel` | `LeadingIconKey` | `FormatSemanticBadgeLabel` |
| :--- | :--- | :--- | :--- | :--- |
| `Link (4)` | `URL` | `text/uri-list` | `IconLink`（修正原缺口） | `网页链接` |
| `Latex (7)` | `LaTeX` | `application/x-tex` | `IconFunctions` | `LaTeX 公式` |

> **60fps 列表滚动保障**：列表项模板（`WorkbenchClipList` / `QuickClipList`）**绝不**在滚动绑定期间触发网络请求或动态光栅化 LaTeX；仅展示轻量 `ShortFormatBadge` 与矢量图标（若 URL 预览缓存已在内存中命中 Favicon，可选零阻塞显示 14×14 迷你图标）。

### 5.2 Workbench 右侧多模态检视器扩展（`WorkbenchView.axaml`）

遵循最小侵入原则，复用现有 **INSPECTOR A（Text Inspector）** 的顶部 4 页签壳层（`预览 / 源码 / Hex / 格式列表`）与底部操作栏，仅在「预览」页签内容区实现语义自适应视图切换（切至 `源码 / Hex / 格式列表` 或开启 `差异对比` 时仍无缝使用 `SyntaxHighlightedTextBlock`）：

#### 5.2.1 LaTeX 公式检视视图（`IsInspectorLatexPreviewVisible`）

```text
+-------------------------------------------------------------------+
| [预览*] [源码] [Hex] [格式列表]      [缩放 - 100% +] [复制 PNG] [复制] |
+-------------------------------------------------------------------+
| application/x-tex · 块级公式 · 2x DPI   [跟随主题|白底|透明] [另存PNG] |
+-------------------------------------------------------------------+
|                                                                   |
|                 ∞           √π                                    |
|                ∫  e^(-x²) dx = ——                                 |
|                 0            2                                    |
|              (可滚轮/按钮缩放 50%..300% · 支持拖拽平移)               |
|                                                                   |
+-------------------------------------------------------------------+
| ⚠ (仅解析报错时显示) 语法提示: 未知宏 \foo，已回退显示原始源码          |
+-------------------------------------------------------------------+
| ▸ 原始 LaTeX 源码 (可折叠 · 复用 SyntaxHighlightedTextBlock 着色)   |
|   \int_{0}^{\infty} e^{-x^2} dx = \frac{\sqrt{\pi}}{2}            |
+-------------------------------------------------------------------+
| [来源进程 | 捕获时间 | 体积/粘贴次数 | 所属分组 | SHA-256 校验摘要]   |
+-------------------------------------------------------------------+
| [特殊粘贴 ▾ (含 $..$ / $$..$$ / 去定界符)]  [纯文本粘贴] [立即粘贴]  |
+-------------------------------------------------------------------+
```

- **混合文本内嵌公式模式**：当普通文本（`SemanticClipKind.Text`）被 `LatexFormulaDetector` 识别出 `EmbeddedInText` 时，预览栏顶部出现轻量药丸切换按钮：`[纯文本]` / `[公式渲染 (N)]`。切入公式渲染视图后，通过 `ItemsControl` 按 `LatexSegment` 顺序交替呈现普通文本 `SelectableTextBlock` 与公式 `LatexFormulaView` 卡片（点击任意公式卡片可直接复制该单条公式的源码或高清 PNG）。

#### 5.2.2 URL 富媒体预览与本地结构化拆解视图（`IsInspectorUrlPreviewVisible`）

```text
+-------------------------------------------------------------------+
| [预览*] [源码] [Hex] [格式列表]   [刷新] [复制 MD] [去追踪链接] [打开] |
+-------------------------------------------------------------------+
| text/uri-list · HTTPS 安全连接 · 缓存命中 (2小时前)                  |
+-------------------------------------------------------------------+
| +---------------------------------------------------------------+ |
| |                 [ 16:9 OG 封面缩略图 (可选展示) ]                | |
| +---------------------------------------------------------------+ |
| | [Favicon] GitHub · github.com                       [200 OK]  | |
| | AvaloniaUI/Avalonia: Develop Desktop, Embedded, Mobile...     | |
| | Cross-platform .NET UI framework supporting Windows, macOS... | |
| +---------------------------------------------------------------+ |
| | ▾ URL 结构化解析 (L1 离线可用)               [已发现 2 个追踪参数] | |
| |   协议: HTTPS    主机: github.com    路径: /AvaloniaUI/Avalonia  | |
| |   参数: tab = readme-ov-file   |   utm_source = twitter (追踪)  | |
| |   参数: token = •••••••• (敏感) [显隐]                           | |
| +---------------------------------------------------------------+ |
| | 原始链接: https://github.com/AvaloniaUI/Avalonia?utm_source=... | |
| +---------------------------------------------------------------+ |
```

**URL 预览卡 6 态 UI 状态机**：

| 状态 | 视觉表现 | 主操作按钮 |
| :--- | :--- | :--- |
| **`Idle / ManualWait`**（手动模式未加载） | 顶部轻量提示条「当前为手动预览模式，尚未发起网络请求」+ 下方完整展示 L1 本地结构化解析 | `加载网页预览` |
| **`Loading`**（正在抓取） | 固定高度占位骨架卡片（防排版跳动）+ 细进度条 + L1 本地解析保持立即可用 | `取消` |
| **`Succeeded`**（HTML 元数据就绪） | OG 封面图（若有且开启图片加载）+ Favicon + SiteName + 粗体标题（最多 2 行）+ 摘要（最多 3 行）+ HTTP 状态与缓存时间 + L1 折叠拆解 | `打开链接` / `复制 Markdown` / `刷新` |
| **`NonHtmlResource`**（PDF / 图片 / 二进制文件） | 文件类型图标 + `Content-Type` 徽章 + `Content-Length` 体积提示（「远端资源为 PDF 文档 · 4.2 MB，未自动下载正文」）+ L1 拆解 | `打开链接` / `复制纯净链接` |
| **`BlockedByPolicy`**（敏感参数 / 内网地址 / 忽略域名） | 琥珀色盾牌提示卡，明确列出拦截原因（如「检测到敏感参数 `token`」或「已拦截内网地址 `192.168.1.10`」）+ L1 拆解（敏感参数值打码） | 敏感参数支持二次确认 `仍要手动加载`；内网阻断在开启严格模式时隐藏加载按钮 |
| **`Failed`**（离线 / 超时 / DNS 失败 / HTTP 4xx/5xx） | 紧凑错误横幅（展示友好中文原因与状态码）+ 下方完整保留 L1 结构化解析与原始链接 | `重试加载` / `打开链接` |

- **混合文本内嵌 URL 兼容**：普通文本（非 `SemanticClipKind.Link`）若通过 `UrlExtractionHelper.ExtractUrls()` 提取出 1–3 个 `http(s)://` 链接，在检视器底部元数据卡片上方展示紧凑折叠栏「检测到 N 个网页链接（点击展开预览）」，用户手动展开时按需触发单条预览，不喧宾夺主。

### 5.3 QuickPaste 快捷弹窗自适应预览条（`QuickPasteWindow.axaml`）

复用现有 `Grid.Row="3"` 的 `Height="76"` 底部实时预览条（`F3` 显隐，当前含 Text / Image / Files 3 个互斥分支），平滑扩展至 5 个互斥分支：

1. **纯文本 / 代码分支**（`IsQuickPreviewStandardText`）：保持现有 4 行预览；
2. **LaTeX 公式分支**（`IsQuickPreviewLatex`）：左侧/居中展示渲染后的自适应高度公式图（`Stretch="Uniform"`，最大高 60px），右侧紧凑操作组：`[复制 PNG]`、`[公式放大 (Space)]`；
3. **URL 链接分支**（`IsQuickPreviewUrl`）：左侧 96×58 封面缩略图（无封面时展示 32×32 Favicon 居中卡片），中间 2 行展示「标题（加载前先显示 Host + 站点徽章）」与「Host · 摘要/路径」，右侧操作组：`[打开链接]`、`[复制 MD]`；
4. **图片分支**（`IsSelectedEntryImage`）：保持不变；
5. **文件分支**（`IsSelectedEntryFiles`）：保持不变。

> **快捷弹窗聚焦体验保护**：QuickPaste 列表上下键快速切换条目时，URL 抓取与 LaTeX 渲染均施加 **250ms / 80ms 轻量防抖** 并携带 `CancellationTokenSource` 取消上一次未完成任务，确保键盘快速连按 `↓` 零卡顿、零无效网络并发！

### 5.4 剪辑编辑器（`ClipEditorDialog.axaml`）与右键菜单（`ClipboardContextMenuFactory.cs`）

1. **`ClipEditorDialog` 实时公式预览**：
   - 工具栏新增 `[公式预览]` 切换按钮（当 `LatexFormulaDetector.HasLatex` 为 `true` 时自动高亮或展开）与 `[包裹 $$]` 快捷按钮；
   - 开启预览后，正文编辑框下方以 `GridSplitter` 分割出 `MinHeight="110"` 的实时公式渲染区，输入防抖 `250ms` 调用 `ILatexRenderService` 实时刷新，语法报错即时提示。
2. **`ClipboardContextMenuFactory` 上下文菜单扩展**：
   - 当 `target.IsLatex`（或 `target.HasEmbeddedLatex`）：
     - 在「纯文本粘贴」下方增加 `复制为高清 PNG 图片`（`IconImage`）；
     - 在「特殊粘贴 → 空白与代码整理」或新增子分组「公式与链接整理」下挂接：`包裹为行内公式 ($...$)`、`包裹为块级公式 ($$...$$)`、`剥离 LaTeX 定界符`。
   - 当 `target.HasOpenableUrl`：
     - 保留现有 `在默认浏览器中打开链接`；
     - 新增 `复制纯净链接（去除追踪参数）` 与 `复制为 Markdown 链接`（当缓存已含标题时使用 `[Title](Url)`，否则回退 `[Host](Url)`）。

### 5.5 设置中心（`SettingsWindow.axaml` & `SettingsViewModel.cs`）落位设计

维持现有 **6 页签导航结构**，不破坏既有快捷键（`Ctrl+1`..`Ctrl+6`），按职责精准融入 3 个现有页签并同步更新 `AllSearchableSettings` 跨页签搜索索引：

1. **Tab 3「监听过滤与隐私」**：新增卡片 **`URL 链接预览与外网隐私策略`**
   - 下拉框：网页链接预览加载方式（`选中条目时按需加载（推荐）` / `仅手动点击加载` / `完全禁用（离线模式）`）
   - 开关：自动跳过含敏感参数（token / secret / 预签名）的链接（默认开）
   - 开关：禁止预览访问本机与局域网私网地址（SSRF 防护，默认开，带安全徽章）
   - 开关：允许加载并本地缓存网页封面图与站点图标（默认开）
   - 芯片列表 + 输入框：忽略预览域名黑名单（如 `*.corp.local`、`mail.google.com`）
2. **Tab 5「外观与快捷弹窗」**：新增卡片 **`LaTeX 数学公式渲染`**
   - 开关：启用 LaTeX 数学公式渲染预览（默认开）
   - 开关：自动识别无 `$...$` 定界符的纯数学表达式（默认开）
   - 步进器：检视器默认公式字号（`12 px` – `36 px`，默认 `18 px`）
   - 分段按钮：复制/导出公式图片清晰度（`1x` / `2x 推荐` / `3x` / `4x`）
   - 开关：复制/导出公式 PNG 时使用透明背景（默认关，跟随当前主题背景便于贴入聊天软件阅读）
3. **Tab 6「存储配额与清理」**：
   - KPI 概览卡片副标题或新增辅助信息行展示 `URL 预览缓存体积与条数`；
   - 配额区补充：`URL 预览缓存过期天数（1–90 天，默认 7）`、`URL 预览缓存空间上限（10–500 MB，默认 50）`；
   - 维护区新增按钮：**`清空 URL 预览缓存`**（异步清理 `url_previews` 表与 `cache/url_previews/`，即时更新统计并弹出状态横幅）。

---

## 六、可观测性、结构化日志与隐私红线对齐

严格沿用 `docs/logging-instrumentation-plan.md` 与现行代码库的 `[LoggerMessage]` 源生成规范，分配完全无冲突的 EventId 号段：

### 6.1 新增 EventId 编码矩阵

| 号段 | 归属文件 / 工程 | 事件名称与级别 | 记录字段（严格脱敏） |
| :--- | :--- | :--- | :--- |
| **`3040`** | `CoreLogEvents.cs` (`NetClip.Core`) | `LatexFormulaDetected` (`Debug`) | `MatchKind`, `FormulaCount`, `ConfidenceScore`, `CharLength`, `Truncated` |
| **`3041`** | `CoreLogEvents.cs` (`NetClip.Core`) | `LatexDetectionGuardTriggered` (`Warning`) | `Reason`（如 `brace_depth_exceeded` / `length_limit`）, `CharLength` |
| **`3045`** | `CoreLogEvents.cs` (`NetClip.Core`) | `UrlPreviewPolicyEvaluated` (`Debug`) | `UrlHost`, `UrlHash8`, `Allowed`, `BlockedReason` |
| **`7070`** | `AppLogEvents.cs` (`NetClip.App`) | `LatexRenderCompleted` (`Debug`) | `FormulaHash8`, `DisplayMode`, `PixelWidth`, `PixelHeight`, `CacheHit`, `ElapsedMs` |
| **`7071`** | `AppLogEvents.cs` (`NetClip.App`) | `LatexRenderSlow` (`Warning`) | `FormulaHash8`, `CharLength`, `ElapsedMs`（阈值 > 80ms） |
| **`7072`** | `AppLogEvents.cs` (`NetClip.App`) | `LatexRenderSyntaxFailed` (`Debug`) | `FormulaHash8`, `CharLength`, `ErrorSummary`（仅截断错误类型，不含原文） |
| **`7073`** | `AppLogEvents.cs` (`NetClip.App`) | `LatexRenderUnexpectedError` (`Warning`) | `Exception`, `FormulaHash8`, `ElapsedMs` |
| **`7074`** | `AppLogEvents.cs` (`NetClip.App`) | `LatexPngCopiedToClipboard` (`Information`) | `PixelWidth`, `PixelHeight`, `PngBytes`, `DpiScale` |
| **`8101`** | `UrlPreviewLogEvents.cs` (`NetClip.Infrastructure`) | `UrlPreviewCacheHit` (`Debug`) | `UrlHost`, `UrlHash8`, `CacheLayer` (`Memory`/`Sqlite`), `Status` |
| **`8102`** | `UrlPreviewLogEvents.cs` (`NetClip.Infrastructure`) | `UrlPreviewFetchCompleted` (`Information`) | `UrlHost`, `UrlHash8`, `HttpStatusCode`, `ContentType`, `HasTitle`, `HasThumbnail`, `RedirectCount`, `ElapsedMs` |
| **`8103`** | `UrlPreviewLogEvents.cs` (`NetClip.Infrastructure`) | `UrlPreviewFetchFailed` (`Warning`) | `UrlHost`, `UrlHash8`, `ErrorCode`, `HttpStatusCode`, `ElapsedMs` |
| **`8104`** | `UrlPreviewLogEvents.cs` (`NetClip.Infrastructure`) | `UrlPreviewFetchTimedOut` (`Warning`) | `UrlHost`, `UrlHash8`, `ElapsedMs` |
| **`8110`** | `UrlPreviewLogEvents.cs` (`NetClip.Infrastructure`) | `UrlPreviewBlockedBySsrfGuard` (`Warning`) | `UrlHost`, `UrlHash8`, `BlockedReason`（如 `private_ipv4`/`loopback`/`dns_rebinding`/`redirect_downgrade`） |
| **`8111`** | `UrlPreviewLogEvents.cs` (`NetClip.Infrastructure`) | `UrlPreviewBlockedByPrivacyGuard` (`Information`) | `UrlHost`, `UrlHash8`, `BlockedReason`（如 `sensitive_query_param`/`ignored_domain`/`userinfo_present`） |
| **`8112`** | `UrlPreviewLogEvents.cs` (`NetClip.Infrastructure`) | `UrlPreviewBodyTruncated` (`Debug`) | `UrlHost`, `UrlHash8`, `LimitBytes`, `HeadClosedEarly` |
| **`8113`** | `UrlPreviewLogEvents.cs` (`NetClip.Infrastructure`) | `UrlPreviewImageRejected` (`Warning`) | `UrlHost`, `AssetKind` (`favicon`/`thumbnail`), `Reason`（如 `svg_blocked`/`oversized`/`invalid_magic`/`pixel_bomb`） |
| **`8120`** | `UrlPreviewLogEvents.cs` (`NetClip.Infrastructure`) | `UrlPreviewCacheMaintenanceCompleted` (`Information`) | `Operation`, `DeletedRows`, `DeletedFiles`, `ReclaimedBytes`, `ElapsedMs` |

### 6.2 Never-Log 隐私脱敏护栏升级

1. **升级 `SensitivePropertyRedactionEnricher.cs`**：
   在现有 `SensitivePropertyNameRegex()` 中追加拦截关键词：
   `rawurl|fullurl|canonicalurl|finalurl|querystring|latexcontent|formulasource|latexexpression|pagetitle|pagedescription`
   确保即便开发者误将完整 URL、页面标题或 LaTeX 源码作为结构化日志参数传入，Serilog Enricher 也会在落盘前统一替换为 `[REDACTED]`。
2. **禁止打印完整 URL 与正文**：所有 `8100` 系列日志仅允许记录归一化后的 `UrlHost`（主机名）与 `LogCorrelation.Hash8(urlHash)`，严禁记录 URL Path、QueryString、Fragment、网页标题或摘要。
3. **升级 `DiagnosticsBundleService.cs`**：
   - `settings-redacted.json` 对 `UrlPreviewIgnoredDomains` 脱敏为 `[ $"({count} configured ignored preview domain rules redacted)" ]`；
   - `environment.json` 仅新增非敏感聚合诊断项：`LatexPreviewEnabled`、`UrlPreviewFetchMode`、`UrlPreviewCacheEntries`、`UrlPreviewCacheBytes`。

---

## 七、性能 SLA、内存预算与单文件发布治理

### 7.1 性能与资源 SLA 目标

| 关键路径 | 目标指标 | 保障手段 |
| :--- | :--- | :--- |
| 剪贴板捕获分类增量延迟（`SemanticClassifier.Classify`） | **P99 < 1.5 ms** | `MaxHeuristicScanChars = 16 KB` 硬截断 + `ReadOnlySpan<char>` 线性单遍扫描，零回溯正则 |
| LaTeX 单公式首次光栅化（后台线程） | **P95 < 25 ms** | `Task.Run` 离屏 Skia 渲染 + 字形指标复用，UI 线程零阻塞 |
| LaTeX 渲染缓存命中（重复选中/滚动回看） | **P99 < 0.5 ms** | `AsyncLatexRenderCache` 64 项有界 LRU 内存命中 |
| URL L1 本地结构化解析 | **P99 < 0.5 ms** | 纯内存 `Uri` + 字典查表，零磁盘/网络 I/O |
| URL L2 本地 SQLite 缓存命中 | **P95 < 5 ms** | 主键 `url_hash` 点查 + L1 128 项内存 LRU |
| URL 远端抓取全链路硬超时 | **≤ 5,000 ms**（连接 ≤ 2,500 ms） | `CancellationTokenSource.CancelAfter` + 流式读取到 `</head>` 即停 + 256 KB 上限 |
| 内存增量上限 | **≤ 15 MB**（稳态） | LaTeX 缓存 64 项（≤ 12 MB）+ URL 元数据内存缓存 128 项（≤ 1 MB）+ 图片解码复用 `AsyncBitmapCache`（96 项有界 LRU） |
| 磁盘缓存配额 | **≤ 50 MB**（可调 10–500 MB） | `cache/url_previews/` 独立目录 + 自动 TTL/LRU 淘汰 |
| 单文件发布体积增量（`win-x64`） | **≤ 2.0 MB** | 仅引入 `CSharpMath.Rendering`（零 WebView2、零 AngleSharp、零新增原生 DLL） |

### 7.2 工程与 CI 编译门禁要求

- **CompiledBindings 强校验**：项目启用 `<AvaloniaUseCompiledBindingsByDefault>true</AvaloniaUseCompiledBindingsByDefault>`，所有新增 XAML 模板与控件必须显式声明 `x:DataType`，禁止无类型绑定或反射绑定导致编译失败；
- **零警告构建**：严格通过 `dotnet build NetClip.sln --configuration Release -p:TreatWarningsAsErrors=true`，注意 `CSharpMath.Rendering`（`netstandard2.0`）若产生任何可空性/弃用警告需在桥接层局部清理；
- **依赖漏洞审计**：CI 执行 `dotnet list NetClip.sln package --vulnerable --include-transitive`，引入任何 NuGet 包后须确认零 High/Critical/Moderate 传递漏洞；
- **单文件自解压兼容性**：验证 `CSharpMath.Rendering` 内嵌字体资源从程序集清单流（`Assembly.GetManifestResourceStream`）读取，不依赖磁盘散落文件，确保 `PublishSingleFile=true` 后公式渲染 100% 正常。

---

## 八、分阶段实施路线图与文件变更清单

按照「先共享基座 → 再 LaTeX 垂直闭环 → 再 URL 安全抓取与 UI 垂直闭环 → 最后安全对抗与回归收口」的顺序拆分 **6 个独立可编译、可测试的阶段**：

### Phase 0：共享基座、Schema v10 与既有缺口修补（预计 0.5–1 天）
- 修补 `DesignTokens.axaml` 缺失的 `IconLink` 并补充 `IconFunctions`、`IconPublic`、`IconLock`、`IconGppMaybe`、`IconLinkOff`；修正 `ClipboardEntryViewModel.LeadingIconKey` 对 `SemanticClipKind.Link` 的映射；
- 扩展 `SemanticClipKind.Latex = 7`、`ClipboardStats`、`SqliteClipboardRepository.GetStatsAsync()`、`QueryPrefixParser`（`type:latex`/`type:url`）、`MainWindowViewModel.BuildQuery()`；
- 扩展 `AppSettings` 与 `AppSettingsSanitizer`（含 `AreEquivalent` 集合比对）；
- 升级 `SchemaMigrator` 至 **v10**（新增 `url_previews` 表与双索引），扩展 `ResolvedStoragePaths`（`UrlPreviewCacheDirectory`）；
- 加固 `SensitivePropertyRedactionEnricher` 与 `DiagnosticsBundleService`。

### Phase 1：LaTeX 检测、规范化、语法着色与特殊粘贴（预计 1 天）
- 在 `NetClip.Core` 实现 `LatexModels.cs`、`LatexFormulaDetector.cs`、`LatexNormalizer.cs`、`ILatexRenderService.cs`；
- 集成至 `SemanticClassifier.Classify()`，验证与 JSON / URL / CLI / Code / 货币 / 路径 / 正则零冲突；
- 扩展 `SyntaxTokenizer`（`TokenizeLatexLine`）与 `SpecialPasteTransformer`（`WrapLatexInline` / `WrapLatexDisplay` / `StripLatexDelimiters`）；
- 补齐 `CoreLogEvents`（`3040–3041`）与全量检测/防误判单元测试。

### Phase 2：LaTeX SkiaSharp 3 离屏渲染与全窗口 UI 集成（预计 1.5–2 天）
- 在 `NetClip.App` 引入 `CSharpMath.Rendering` 并锁定 `SkiaSharp 3.119.4`；
- 实现 `SkiaLatexGraphicsContext`、`SkiaLatexRenderer`、`AsyncLatexRenderCache` 及自定义控件 `LatexFormulaView`（支持主题响应、缩放、错误降级提示、混合分段视图）；
- 在 `IClipboardHistoryService` / `ClipboardHistoryService` 实现 `CopyTransientImageAsync`（带自写回抑制）；
- 集成至 `WorkbenchView`（Text Inspector 预览页签增强 + 格式筛选 Chip）、`QuickPasteWindow`（底部自适应公式预览分支）、`ClipEditorDialog`（实时公式分栏预览）与 `ClipboardContextMenuFactory`；
- 补齐 `AppLogEvents`（`7070–7074`）与单文件发布冒烟验证。

### Phase 3：URL 本地结构化解析、SSRF 安全抓取与缓存基础设施（预计 2 天）
- 在 `NetClip.Core` 实现 `UrlPreviewModels.cs`、`UrlCanonicalizer.cs`、`UrlPrivacyGuard.cs`、`UrlExtractionHelper.cs`、`IUrlPreviewService.cs`、`IUrlPreviewRepository.cs`，以及 `SpecialPasteTransform.CleanUrlTrackingParams`；
- 在 `NetClip.Infrastructure` 实现 `IpAddressSafetyValidator.cs`、`HtmlMetadataExtractor.cs`、`PreviewImageSanitizer.cs`、`SqliteUrlPreviewRepository.cs`、`UrlPreviewService.cs` 与 `UrlPreviewLogEvents.cs`（`8101–8120`）；
- 完成 `SocketsHttpHandler.ConnectCallback` 防 DNS Rebinding、手工 3 跳重定向校验、256 KB 流式 `</head>` 截断、10 分钟负缓存与 50 MB 磁盘 LRU 清理；
- 在 `App.axaml.cs` 完成 DI 注册及启动后延迟缓存清理钩子。

### Phase 4：URL 预览 UI、快捷操作与设置中心完整收口（预计 1.5–2 天）
- 在 `NetClip.App` 实现 `UrlPreviewCard` 控件（完整覆盖 6 态状态机 + L1 可折叠参数拆解面板 + 敏感参数掩码切换）；
- 集成至 `WorkbenchView`（URL 预览页签 + 普通文本嵌入链接折叠条）、`QuickPasteWindow`（底部 76px 紧凑 URL 预览分支 + 250ms 防抖）、`ClipboardContextMenuFactory`（复制纯净链接 / 复制 Markdown 链接）；
- 在 `SettingsWindow.axaml` 与 `SettingsViewModel.cs` 的 Tab 3（隐私）、Tab 5（外观/LaTeX）、Tab 6（存储/缓存清理）落地全部设置项，并注册进 `AllSearchableSettings` 跨页签搜索索引。

### Phase 5：安全专项对抗测试、性能基准与回归收口（预计 1 天）
- 编写并运行全量新增 xUnit 测试套件（含本地环回 HTTP Mock 测试服务器验证重定向/编码/超限/坏图，与纯单测验证全部 SSRF/DNS Rebinding/敏感参数/Never-Log 场景）；
- 执行 Release `TreatWarningsAsErrors=true` 编译、全量测试与 `win-x64` 单文件打包体积及实机启动/渲染验证；
- 同步更新 `README.md` 特性与 Schema v10 说明。

### 8.1 完整文件变更清单

| 工程 | 文件路径 | 操作 | 核心职责 |
| :--- | :--- | :--- | :--- |
| `NetClip.Core` | `Models/ClipboardContentType.cs` | 修改 | `SemanticClipKind` 新增 `Latex = 7` |
| `NetClip.Core` | `Models/ClipboardQuery.cs` | 修改 | `ClipboardStats` 增加 `LinkCount`、`LatexCount` |
| `NetClip.Core` | `Models/AppSettings.cs` | 修改 | 增加 LaTeX 渲染与 URL 预览配置项 |
| `NetClip.Core` | `Models/LatexModels.cs` | 新增 | LaTeX 检测与渲染领域模型 |
| `NetClip.Core` | `Models/UrlPreviewModels.cs` | 新增 | URL 解析、预览记录、状态与缓存统计模型 |
| `NetClip.Core` | `Abstractions/ILatexRenderService.cs` | 新增 | 平台无关 LaTeX 光栅化服务抽象与空实现 |
| `NetClip.Core` | `Abstractions/IUrlPreviewService.cs` | 新增 | URL 预览服务与仓储抽象接口 |
| `NetClip.Core` | `Abstractions/IClipboardHistoryService.cs` | 修改 | 新增 `CopyTransientImageAsync` |
| `NetClip.Core` | `Services/LatexFormulaDetector.cs` | 新增 | 定界符/裸公式/混合公式检测与防误判引擎 |
| `NetClip.Core` | `Services/LatexNormalizer.cs` | 新增 | 定界符剥离与常用宏安全规范化 |
| `NetClip.Core` | `Services/UrlCanonicalizer.cs` | 新增 | URL 规范化、缓存哈希、L1 结构拆解与去追踪参数 |
| `NetClip.Core` | `Services/UrlPrivacyGuard.cs` | 新增 | 敏感参数/JWT/内网主机名/域名黑名单静态拦截 |
| `NetClip.Core` | `Services/UrlExtractionHelper.cs` | 新增 | 从普通文本中安全提取最多 3 个去重 HTTP(S) 链接 |
| `NetClip.Core` | `Services/SemanticClassifier.cs` | 修改 | 集成独立 LaTeX 语义分类优先级 |
| `NetClip.Core` | `Services/QueryPrefixParser.cs` | 修改 | 支持 `type:latex`/`type:math` 与 `type:url`/`type:link` |
| `NetClip.Core` | `Services/SyntaxTokenizer.cs` | 修改 | 新增 `TokenizeLatexLine` TeX 语法着色 |
| `NetClip.Core` | `Services/SpecialPasteTransformer.cs` | 修改 | 新增 4 项 LaTeX/URL 特殊粘贴转换 |
| `NetClip.Core` | `Services/AppSettingsSanitizer.cs` | 修改 | 钳制与等价性对比纳管全部新配置 |
| `NetClip.Core` | `Services/ClipboardHistoryService.cs` | 修改 | 实现 `CopyTransientImageAsync`（带自写回抑制） |
| `NetClip.Core` | `Logging/CoreLogEvents.cs` | 修改 | 新增 EventId `3040–3045` |
| `NetClip.Infrastructure` | `Data/SchemaMigrator.cs` | 修改 | 升级 `LatestSchemaVersion = 10`，新增 `url_previews` 表 |
| `NetClip.Infrastructure` | `Data/StoragePathResolver.cs` | 修改 | 新增 `UrlPreviewCacheDirectory` 目录解析 |
| `NetClip.Infrastructure` | `Data/SqliteClipboardRepository.cs` | 修改 | 更新 `GetStatsAsync()` 统计 `LinkCount`/`LatexCount` |
| `NetClip.Infrastructure` | `UrlPreview/IpAddressSafetyValidator.cs` | 新增 | IPv4/IPv6/IPv4-mapped 全量私网与保留段阻断 |
| `NetClip.Infrastructure` | `UrlPreview/HtmlMetadataExtractor.cs` | 新增 | 零依赖流式 256 KB `<head>` OG/Twitter/Title 提取与清洗 |
| `NetClip.Infrastructure` | `UrlPreview/PreviewImageSanitizer.cs` | 新增 | Magic Bytes 校验、拒收 SVG、像素炸弹拦截与 Skia 重编码 |
| `NetClip.Infrastructure` | `UrlPreview/SqliteUrlPreviewRepository.cs` | 新增 | `url_previews` 读写、过期淘汰与统计查询 |
| `NetClip.Infrastructure` | `UrlPreview/UrlPreviewService.cs` | 新增 | L1/L2 缓存、ConnectCallback 防 DNS Rebinding、3 跳重定向与并发治理 |
| `NetClip.Infrastructure` | `Logging/UrlPreviewLogEvents.cs` | 新增 | 新增 EventId `8101–8120` 源生成日志 |
| `NetClip.Infrastructure` | `Logging/SensitivePropertyRedactionEnricher.cs` | 修改 | 扩展 URL/LaTeX 敏感字段脱敏正则 |
| `NetClip.Infrastructure` | `Logging/DiagnosticsBundleService.cs` | 修改 | 脱敏 `UrlPreviewIgnoredDomains` 并补充聚合计数 |
| `NetClip.App` | `NetClip.App.csproj` | 修改 | 引入 `CSharpMath.Rendering` 并对齐 `SkiaSharp 3.119.4` |
| `NetClip.App` | `App.axaml.cs` | 修改 | DI 注册 LaTeX 与 URL Preview 服务，挂载启动缓存清理 |
| `NetClip.App` | `Services/Latex/SkiaLatexGraphicsContext.cs` | 新增 | `CSharpMath.Rendering` 到 `SkiaSharp 3` 的绘制桥接 |
| `NetClip.App` | `Services/Latex/SkiaLatexRenderer.cs` | 新增 | 离屏光栅化、主题配色与高清 PNG 编码 |
| `NetClip.App` | `Services/Latex/AsyncLatexRenderCache.cs` | 新增 | 64 项有界 LRU + In-Flight 去重位图缓存 |
| `NetClip.App` | `Services/ImageInspectionHelper.cs` | 修改 | 补齐 `LaTeX` Badge 与 `application/x-tex` MIME |
| `NetClip.App` | `Services/ClipboardContextMenuFactory.cs` | 修改 | 增加公式导出 PNG/定界符转换、纯净链接与 Markdown 链接菜单 |
| `NetClip.App` | `Services/AppLogEvents.cs` | 修改 | 新增 EventId `7070–7074` |
| `NetClip.App` | `Controls/LatexFormulaView.axaml(.cs)` | 新增 | 可复用 LaTeX 单公式与混合分段渲染控件 |
| `NetClip.App` | `Controls/UrlPreviewCard.axaml(.cs)` | 新增 | 6 态 URL 富媒体预览卡与 L1 结构化拆解控件 |
| `NetClip.App` | `Converters/ClipboardConverters.cs` | 修改 | `SemanticKindToIcon` 与 `FormatSemanticBadgeLabel` 支持 `Latex` |
| `NetClip.App` | `Styles/DesignTokens.axaml` | 修改 | 修复缺失的 `IconLink` 并补充数学/链接相关图标 |
| `NetClip.App` | `ViewModels/ClipboardEntryViewModel.cs` | 修改 | 增加 `IsLatex`、`HasEmbeddedLatex`、`ExtractedUrls`、修正 `LeadingIconKey` |
| `NetClip.App` | `ViewModels/MainWindowViewModel.cs` / `.Fluent.cs` | 修改 | 接入 `ILatexRenderService`/`IUrlPreviewService`、检视器状态机、防抖取消与快捷命令 |
| `NetClip.App` | `ViewModels/ClipEditorViewModel.cs` | 修改 | 实时公式预览属性与防抖渲染逻辑 |
| `NetClip.App` | `ViewModels/SettingsViewModel.cs` | 修改 | 绑定 LaTeX / URL 预览配置项、缓存清理命令与跨页签搜索条目 |
| `NetClip.App` | `Views/WorkbenchView.axaml` | 修改 | 左侧筛选 Chip 扩展 + Text Inspector 预览页签嵌入 LaTeX/URL 视图 |
| `NetClip.App` | `Views/QuickPasteWindow.axaml` | 修改 | 底部自适应预览条新增 LaTeX 与 URL 紧凑预览分支 |
| `NetClip.App` | `Views/ClipEditorDialog.axaml` | 修改 | 工具栏「公式预览」按钮与实时渲染分栏区 |
| `NetClip.App` | `Views/SettingsWindow.axaml` | 修改 | Tab 3 / Tab 5 / Tab 6 对应设置卡片 |
| `NetClip.Tests` | `LatexDetectionAndRenderingTests.cs` | 新增 | LaTeX 检测、防误判、规范化、着色、特殊粘贴与光栅化测试 |
| `NetClip.Tests` | `UrlPreviewSecurityAndCacheTests.cs` | 新增 | SSRF/私网 IP/敏感参数/HTML 流式解析/图片净化/v10 迁移/缓存淘汰测试 |
| `NetClip.Tests` | `LatexAndUrlPreviewUiTests.cs` | 新增 | ViewModel 状态流转、防抖取消、Settings 等价性、Never-Log 脱敏回归测试 |

---

## 九、测试策略、安全验收矩阵与风险应对

### 9.1 关键边界与对抗测试用例矩阵

#### A. LaTeX 检测、防误判与渲染验收用例

| 用例编号 | 输入样例 | 期望分类 / 检测结果 | 验收标准 |
| :--- | :--- | :--- | :--- |
| `TEX-01` | `$$\int_0^\infty e^{-x^2} dx = \frac{\sqrt{\pi}}{2}$$` | `SemanticClipKind.Latex` / `StandaloneDelimited` | 块级渲染成功，输出非空 PNG，宽高合法 |
| `TEX-02` | `\frac{-b \pm \sqrt{b^2 - 4ac}}{2a}` | `SemanticClipKind.Latex` / `StandaloneBare` | 裸公式识别命中，关闭 `AutoDetectBareLatex` 时回退 `Text` |
| `TEX-03` | `根据质能方程 $E = mc^2$ 可得能量守恒。` | `SemanticClipKind.Text` / `EmbeddedInText` | 拆分出 3 段（文本 + 公式 + 文本），支持混合渲染切换 |
| `TEX-04` | `价格从 $100 涨到了 $250.50，约节省 $50` | `SemanticClipKind.Text` / `None` | **严禁误判为 LaTeX** |
| `TEX-05` | `$env:PATH = "$HOME\bin"; echo $(git status)` | `SemanticClipKind.Cli` 或 `Text` / `None` | PowerShell / Bash 变量 **严禁误判** |
| `TEX-06` | `C:\Users\alpha\frac\sum\test.txt` | `SemanticClipKind.Text` / `None` | Windows 路径反斜杠 **严禁误判** |
| `TEX-07` | `^\d{3}-\w+\s+\btest\b$` | `SemanticClipKind.Text` / `None` | 正则表达式 **严禁误判** |
| `TEX-08` | `{"formula": "\\frac{1}{2}", "ok": true}` | `SemanticClipKind.Json` / `None` | JSON 优先级高于 LaTeX |
| `TEX-09` | 深层嵌套 `{{{{...}}}}`（深度 > 32）或 50 KB 大文本 | 触发安全上限护栏 | 耗时 < 5 ms，不抛 `StackOverflowException`，平滑降级源码 |
| `TEX-10` | 含未闭合括号 `\frac{1}{2` 或未知宏 `\nonexistent{x}` | `LatexRenderResult.Succeeded == false` | 展示顶部诊断提示条 + 下方高亮源码，UI 零崩溃 |
| `TEX-11` | `WrapLatexInline` / `WrapLatexDisplay` / `StripLatexDelimiters` | 幂等转换 | 重复包裹不会出现 `$$$$x$$$$` 嵌套退化 |
| `TEX-12` | Light ↔ Dark 主题切换 | 重新绑定前景色并命中对应主题缓存 | 无暗底黑字或亮底白字不可读现象 |

#### B. URL 预览安全、缓存与容错验收用例

| 用例编号 | 测试场景 | 期望行为 | 验收标准 |
| :--- | :--- | :--- | :--- |
| `URL-SEC-01` | `http://127.0.0.1:23443/`、`http://[::1]/`、`http://[::ffff:127.0.0.1]/` | `BlockedByPolicy`（`loopback`） | 零实际 Socket 连接发出，记录 EventId `8110` |
| `URL-SEC-02` | `http://169.254.169.254/latest/meta-data/`、`http://10.0.0.1/`、`http://192.168.1.1/`、`http://intranet.local/` | `BlockedByPolicy`（`private_network`） | 阻断所有 RFC 1918 / Link-Local / CGNAT / `.local` |
| `URL-SEC-03` | 模拟 DNS 解析先返回公网 IP 后被 302 跳转至 `http://127.0.0.1/` 或 HTTPS→HTTP 降级 | 重定向拦截 `BlockedByPolicy` | `AllowAutoRedirect = false` 每跳复核，超过 3 跳返回 `too_many_redirects` |
| `URL-SEC-04` | `https://example.com/auth?token=abc123&next=/home` | 自动模式跳过（`BlockedByPolicy`） | 不发出外网请求；L1 拆解面板 `token` 值显示 `••••••` |
| `URL-SEC-05` | `file:///C:/Windows/win.ini`、`javascript:alert(1)`、`https://user:pass@example.com/` | 拒绝处理 | `TryDetectOpenableUrl` / `UrlCanonicalizer` 直接拒收 |
| `URL-SEC-06` | 5 MB 超大 HTML 响应（`<head>` 位于前 8 KB） | 读至 `</head>` 提前截断，最高不超过 256 KB | 流式中止读取，内存峰值极低，正确解析 OG 标题 |
| `URL-SEC-07` | GBK 编码中文网页 + HTML 实体 `&amp;&#x4E2D;` + BiDi 注入字符 `\u202E` | 正确解码中文并剔除 `\u202E` | 标题无乱码、无视觉反转欺骗 |
| `URL-SEC-08` | 响应 `Content-Type: application/pdf`（20 MB） | 返回 `NonHtmlResource` 卡片 | 仅读响应头，不下载 20 MB 正文 |
| `URL-SEC-09` | `og:image` 指向 `.svg` 或 10000×10000 像素 PNG 炸弹 | 忽略封面图（记录 EventId `8113`），保留文本元数据卡片 | 不崩溃、不 OOM，无 SVG 解析风险 |
| `URL-CACHE-01` | 同一 URL 携带不同 `utm_source` 参数二次选中 | 命中同一 `url_hash` 缓存 | 不重复发起 HTTP 请求 |
| `URL-CACHE-02` | Schema v9 老库启动升级至 v10 | `PRAGMA user_version == 10`，存量 `clipboard_entries` 与 FTS5 零丢失 | 事务原子提交，已有全部回归测试 100% 通过 |
| `URL-PRIV-01` | 开启 `Debug` 日志执行完整 LaTeX + URL 预览流程 | 扫描 `InMemoryLoggerProvider` 输出 | 日志中**零出现**完整 URL Path/Query、网页标题正文或 LaTeX 原文 |

### 9.2 风险登记册与降级预案

| 风险项 | 可能性 | 影响 | 缓解与降级预案 |
| :--- | :--- | :--- | :--- |
| **`CSharpMath.Rendering` 在 `.NET 10` 单文件发布下嵌入字体加载异常** | 低 | 高 | Phase 2 优先执行 `PublishSingleFile=true` 实机验证；若嵌入资源流路径受裁剪影响，在 `.csproj` 中配置保留程序集资源并加单文件集成检查 |
| **部分科研 LaTeX 宏包（如 `mhchem` `\ce{}`、`tikz`、自定义 `\newcommand`）无法被 CSharpMath 渲染** | 中 | 中 | 在 `LatexNormalizer` 维护高频安全宏别名映射；遇不支持宏时平滑降级为诊断提示 + 高亮源码，绝不影响剪辑复制粘贴；保留 `ILatexRenderService` 抽象以便未来挂载扩展渲染后端 |
| **目标网站启用 Cloudflare / 反爬拦截返回 403 或 SPA 前端动态渲染无 SSR `<meta>`** | 高 | 低 | 403 / 无标题时自然展示 L1 本地结构化解析（域名 + 路径 + 参数 + 知名站点本地徽章），并写入 10 分钟负缓存避免无效重试 |
| **企业内网代理（HTTP Proxy）环境下 `ConnectCallback` 行为差异** | 中 | 中 | 当检测到系统配置了显式代理且请求经代理隧道转发时，仍严格执行 L1/L2/L3/L5/L6/L7/L8 防护并明确提示用户；同时支持在设置中关闭 URL 预览或维护允许/忽略域名列表 |
| **QuickPaste 快速键控滚动引发 UI 卡顿或并发请求堆积** | 中 | 中 | 统一采用 80ms（LaTeX）/ 250ms（URL）防抖 + 切换选中即 `Cancel()` 上一任务 `CTS` + 全局 `SemaphoreSlim(3)` 并发护栏，列表区零同步 I/O |

---

## 附录：验收完成定义（Definition of Done）

1. `dotnet build NetClip.sln --configuration Release -p:TreatWarningsAsErrors=true` 零警告通过；
2. `dotnet list NetClip.sln package --vulnerable --include-transitive` 零漏洞依赖；
3. `dotnet test NetClip.sln --configuration Release --no-build` 全部存量与新增单元/安全/迁移测试 100% 通过；
4. `win-x64` 单文件发布产物可正常启动，验证 Light Fluent 与 Dark Mica 双主题下 LaTeX 渲染、高清 PNG 复制、URL 6 态预览、L1 离线拆解、SSRF/敏感参数拦截、设置保存与缓存清理均符合本设计文档规范。
