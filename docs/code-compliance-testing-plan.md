# NetClip 代码规范性测试现状评估报告与实施计划

> **文档状态**：评估报告与实施计划初稿（待确认选型与分阶段实施）  
> **基准时间**：2026-12-07  
> **适用代码基线**：.NET 10（SDK `10.0.401`）+ Avalonia 12.1.2 + CommunityToolkit.Mvvm 8.4.2 + SQLite + Serilog + xUnit v3  
> **覆盖范围**：`NetClip.Core`、`NetClip.Infrastructure`、`NetClip.Platform.Windows`、`NetClip.App`、5 个测试/测试工具项目（`NetClip.Tests*` / `NetClip.TestKit`）、`NetClip.Benchmarks`、`scripts/`、`installer/`、`.github/workflows/`  
> **核心目标**：构建**五层纵深、低误报、可渐进收口（Ratchet 棘轮机制）**的代码规范性测试防线，将编码风格、编译期静态安全与可靠性、AXAML/脚本契约、依赖卫生、提交纪律与架构红线全面转化为自动化可执行测试与 CI 硬门禁。

---

## 目录

1. [工程规模与现状基线](#一工程规模与现状基线)
2. [当前工程代码规范性深度诊断](#二当前工程代码规范性深度诊断)
3. [目标架构：五层代码规范性测试防线](#三目标架构五层代码规范性测试防线)
4. [核心工具选型对比与推荐](#四核心工具选型对比与推荐)
5. [分阶段详细实施方案与文件变更清单](#五分阶段详细实施方案与文件变更清单)
6. [验证方案与反向门禁测试](#六验证方案与反向门禁测试)
7. [待确认的关键选型决策](#七待确认的关键选型决策)

---

## 一、工程规模与现状基线

当前解决方案 `NetClip.sln` 包含 **10 个项目**（4 个生产项目 + 5 个测试/测试工具项目 + 1 个基准测试项目），实测代码规模约 **10.1 万行**：

| 模块分区 | C# 文件 / 行数 | AXAML 文件 / 行数 | 其他脚本/资产 | 当前规范护栏状态 |
| :--- | :---: | :---: | :---: | :--- |
| `src/NetClip.Core` | 52 / 11,136 | — | 2 份 i18n JSON | 纯净领域层，有分层依赖与 i18n 守卫 |
| `src/NetClip.Infrastructure` | 33 / 14,885 | — | — | 有 `Service/Repository` `sealed` 守卫与脱敏守卫 |
| `src/NetClip.Platform.Windows` | 14 / 4,773 | — | — | 有 `System32` DLL 搜索路径守卫 |
| `src/NetClip.App` | 79 / 30,056 | 22 / 9,557 | SVG/PNG/ICO | 有主题 Token 对称性、Settings WCAG 守卫 |
| `tests/*`（5 个项目） | 123 / 30,707 | 1 / 23 | — | 有 `TestCategories` Trait 守卫、`NSubstitute` 分析器 |
| `benchmarks/NetClip.Benchmarks` | 5 / 170 | — | — | 仅包含在 Release 编译门禁中 |
| `scripts/` & `installer/` & `.github/` | — | — | 2 `.ps1` / 1 `.iss` / 2 `.yml` | **零静态规范检查** |
| **合计** | **306 / 91,727** | **23 / 9,580** | **7+** | **缺少统一工程底座、分析器深度门禁与格式校验** |

---

## 二、当前工程代码规范性深度诊断

### 2.1 已有工程优势（应通过测试永久锁定）

全库静态基线扫描表明，NetClip 的现有工程纪律远高于同类桌面项目，多项指标已达到 **100% 或近 100% 合规**，具备“零成本直接升格为强制门禁”的绝佳基础：

1. **架构守护测试初具规模**：`tests/NetClip.Tests.Architecture/NetClip.Tests.Architecture.csproj` 已内置 5 个高价值守护测试类：
   - 分层依赖：`LayerDependencyRulesTests.cs`
   - 异步/生命周期与测试 Trait 校验：`AsyncAndLifecycleRulesTests.cs`
   - 双语国际化对称性与 AXAML 硬编码中文拦截：`LocalizationGuardrailTests.cs`
   - 隐私脱敏、DLL 劫持防护与明暗主题 Token 对称：`PrivacyAndSecurityRulesTests.cs`
   - Settings 页无障碍与动态排版 Token 校验：`UiAccessibilityAndDesignGuardrailTests.cs`
2. **极高的自然代码一致性（实测指标）**：
   - **File-scoped namespace**：`305 / 306`（仅 `tests/NetClip.Tests.E2E/AssemblyInfo.cs` 为纯程序集特性文件无命名空间）
   - **私有字段 `_camelCase` 命名**：`619 / 619`（`0` 违例）
   - **生产代码接口 `I` 前缀**：`33 / 33`（`0` 违例）
   - **非 UI 异步方法 `Async` 后缀**：`0` 违例
   - **生产层非 UI 具体类 `sealed` 覆盖**：除 20 个 Avalonia 视图/控件 `partial` 类外，其余具体生产类已几乎 100% `sealed`
   - **零抑制与零技术债注释**：`0` 处 `#pragma warning disable`、`0` 处 `[SuppressMessage]`、`0` 处 `TODO/FIXME/HACK`、`0` 个 Tab、`0` 处行尾多余空白、`0` 个 UTF-8 BOM
   - **高性能结构化日志**：全库已采用 **164 处 `[LoggerMessage]` 源生成日志**，`0` 处 `_logger.Log*($"...")` 字符串插值反模式
   - **AXAML 编译绑定**：`src/NetClip.App/NetClip.App.csproj` 开启 `<AvaloniaUseCompiledBindingsByDefault>true</AvaloniaUseCompiledBindingsByDefault>`，全部 `19 / 19` 个含 `{Binding}` 的 View/Control `.axaml` 均声明了 `x:DataType`
   - **中央包管理（CPM）极净**：`Directory.Packages.props` 声明 35 个包，`35 / 35` 全部被引用，`0` 个孤儿包，`0` 处 `.csproj` 内联 `Version`
   - **`NetClip.Core.Services` 纯净时间抽象**：服务层 `0` 处直接调用 `DateTime(Offset).(Utc)Now`（已全面注入 `TimeProvider`）

### 2.2 实测暴露的 8 大规范性缺口（Gap Analysis）

尽管人工纪律极高，但**缺少自动化工具与规则锁死**，目前已暴露出 8 类明确的规范性风险与门禁盲区：

| # | 规范缺口维度 | 工程现状实证 | 风险与影响 |
| :---: | :--- | :--- | :--- |
| **G1** | **工程规范底座完全缺失** | 根目录无 `.editorconfig`、无 `.gitattributes`、无 `global.json`、无 `.vscode/` 推荐配置 | 跨设备/多 IDE 协作极易漂移；已出现换行符分裂：**1 个 `.cs`**（`src/NetClip.Core/Localization/LKeys.cs`）和 **4 个 `.axaml`**（`Controls.axaml`、`DesignTokens.axaml`、`ClipEditorDialog.axaml`、`WorkbenchView.axaml`）为 CRLF，其余 305 个 `.cs` / 19 个 `.axaml` 为 LF |
| **G2** | **Roslyn 深度静态分析未开启** | `Directory.Build.props` 未配置 `<AnalysisLevel>`（停留在 `latest-default`），未开启 `<EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>` | `.NET 10` 内置大量 `CA*` 推荐规则与全部 `IDE*` 代码风格规则在 `dotnet build` 与 CI 中完全处于静默状态 |
| **G3** | **无自动化格式校验** | `.NET 10` 已内置 `dotnet format 10.0.401`，但未接入 `.github/workflows/ci.yml` 或本地脚本（亦为 `docs/project-audit-report.md` L327 遗留未闭环项） | 缩进、空行、`using` 排序、语法偏好无法在 PR/CI 阶段自动验证 |
| **G4** | **CI 依赖漏洞扫描为“假门禁”** | `.github/workflows/ci.yml`（L32-L33）与 `.github/workflows/release.yml`（L46）运行 `dotnet list ... --vulnerable`，该命令发现漏洞时**仍返回退出码 `0`**；且 `dotnet restore` 未启用警告转错误 | 高危传递依赖漏洞即便被打印在日志中，也不会阻断 CI 构建与 Release 发布 |
| **G5** | **缺少领域专项编译期分析器** | 测试层仅有 `NSubstitute.Analyzers.CSharp` 与 `xunit.analyzers`，生产层缺少针对 `IDisposable`/Win32/SQLite 泄漏、异步死锁陷阱、现代 .NET 可靠性的专项分析器 | 实测 `src/` 仍存在 **7 处同步等待/阻塞调用**（含 `AppSessionOrchestrator.cs:715`、`ProcessRestartHelper.cs:210`、`WindowsMessageWindow.cs:119` 等）与 **66 处旧式 `[DllImport]`**（0 处 `[LibraryImport]`） |
| **G6** | **架构/规范测试存在结构性盲区与存量债务** | `src/` 存在 **137 处空 `catch` / 140 处裸 `catch`**（热点：`LanSyncService.cs` 22 处、`AppSessionOrchestrator.cs` 20 处）、**47 处直接 `DateTime(Offset).(Utc)Now`**（`Infrastructure`/`App` 为主）、**5 个 >1,500 行超大文件**（`MainWindowViewModel.cs` 2,909 行）、**20 处非 `[LoggerMessage]` 直接日志调用** | 尚无 CPM 卫生测试、无 `Console/Debug` 输出测试、无正则超时测试、无空 `catch`/文件膨胀的防回归基线 |
| **G7** | **非 Settings 视图 AXAML 规范未覆盖** | `UiAccessibilityAndDesignGuardrailTests.cs` 仅检查 `Settings*TabView.axaml` 与少量定点绑定；未检查全视图 `x:DataType`、非样式硬编码色值，以及 `WorkbenchView`、`QuickPasteWindow`、`ClipEditorDialog`、`LanPeerPairingDialog` 等视图的表单控件/纯图标按钮无障碍覆盖 | 新增界面或修改 `WorkbenchView` 时容易出现硬编码色值破坏暗黑模式、漏配 `x:DataType` 破坏编译绑定或漏配无障碍属性 |
| **G8** | **脚本与提交前本地防线空白** | `scripts/test.ps1` 与 `scripts/build-installer.ps1` 声明兼容 PowerShell 5.1 与 7+，但未接入 `PSScriptAnalyzer`；本地 `.git/hooks` 无任何 Hook | PowerShell 5.1 语法破坏（如误用 PS7 三元运算符/管道链）只能在旧环境运行时才暴露；格式/提交消息问题需等到推上 CI 才发现 |

### 2.3 存量热点明细参考

1. **生产代码大文件 Top 10**：
   - `src/NetClip.App/ViewModels/MainWindowViewModel.cs`（2,909 行）
   - `src/NetClip.Infrastructure/Sync/LanSyncService.cs`（2,425 行）
   - `src/NetClip.Core/Localization/LKeys.cs`（2,257 行，常量字典表，豁免普通文件行数上限）
   - `src/NetClip.App/ViewModels/MainWindowViewModel.Fluent.cs`（1,994 行）
   - `src/NetClip.Infrastructure/Data/SqliteClipboardRepository.cs`（1,864 行）
   - `src/NetClip.Core/Services/ClipboardHistoryService.cs`（1,556 行）
   - `src/NetClip.App/ViewModels/SettingsViewModel.cs`（1,363 行）
   - `src/NetClip.App/App.axaml.cs`（1,294 行）
   - `src/NetClip.Infrastructure/Updates/GitHubUpdateCheckService.cs`（1,230 行）
   - `src/NetClip.Infrastructure/UrlPreview/UrlPreviewService.cs`（1,141 行）
2. **空 `catch` 集中分布 Top 5**（共 137 处，分布在 39 个文件）：
   - `src/NetClip.Infrastructure/Sync/LanSyncService.cs`（22 处）
   - `src/NetClip.App/Services/AppSessionOrchestrator.cs`（20 处）
   - `src/NetClip.Infrastructure/Logging/NetClipLoggingRuntime.cs`（9 处）
   - `src/NetClip.Infrastructure/UrlPreview/UrlPreviewService.cs`（8 处）
   - `src/NetClip.App/Services/SingleInstanceGuard.cs`（7 处）
3. **非 `[LoggerMessage]` 直接 `_logger.Log*` 调用分布**（共 20 处）：
   - `src/NetClip.Infrastructure/Updates/GitHubUpdateCheckService.cs`（13 处）
   - `src/NetClip.App/Services/AvaloniaClipboardGateway.cs`（5 处）
   - `src/NetClip.Infrastructure/Logging/DiagnosticsBundleService.cs`（2 处）

---

## 三、目标架构：五层代码规范性测试防线

为避免“规则过重导致开发阻力”或“规则过松沦为摆设”，本方案设计**五层递进防线**，确保问题在最早的环节被拦截，同时与现有 `NetClip.Tests.Architecture` 和 `scripts/test.ps1` 体系无缝融合：

```mermaid
flowchart LR
    L1["L1 仓库与编辑器底座<br/>.editorconfig / .gitattributes<br/>global.json / .vscode"]
    L2["L2 本地提交前拦截<br/>Git Hooks (pre-commit / commit-msg)<br/>scripts/lint.ps1 (-Fix)"]
    L3["L3 编译期静态分析<br/>NET10 Analyzers (CA*/IDE*)<br/>Meziantou + AsyncFixer + IDisposable<br/>NuGetAudit 真阻断"]
    L4["L4 可执行规范测试套件<br/>NetClip.Tests.Architecture<br/>命名/卫生/AXAML/CPM + Ratchet 棘轮"]
    L5["L5 CI & Release 质量门禁<br/>dotnet format --verify-no-changes<br/>PSScriptAnalyzer + WarningsAsErrors<br/>Architecture & Coverage Gate"]

    L1 --> L2 --> L3 --> L4 --> L5
```

### 3.1 规则分级治理原则（三档策略）

针对 NetClip 的真实代码特征，所有规则按**三档策略**落地，杜绝盲目全开导致的“千条误报风暴”：

| 分级档位 | 执行级别 | 适用规则示例 | 落地方式 |
| :--- | :---: | :--- | :--- |
| **Tier A：零成本立即锁死** | `Error`（编译/测试直接失败） | UTF-8 无 BOM、LF 行尾、4 空格无 Tab、File-scoped namespace、`private _camelCase`、`I` 前缀接口、`Async` 后缀、非 UI 具体类 `sealed`、CPM 零孤儿包/零内联版本、日志零插值、`x:DataType` 100%、`new Regex` 必带超时、`NetClip.Core.Services` 禁用 `DateTime.Now/UtcNow`、`NuGetAudit` 中高危漏洞 | 当前已 100%（或仅 1~5 处微调）合规，立即锁定防倒退 |
| **Tier B：精选规则小幅收口** | `Warning`（CI `WarningsAsErrors` 阻断） | `.NET 10 AnalysisLevel=latest-recommended`、`EnforceCodeStyleInBuild=true`、`dotnet format` 空白/风格、`PSScriptAnalyzer`、`Meziantou`/`AsyncFixer`/`IDisposableAnalyzers` 核心可靠性与安全规则 | 配合 `.editorconfig` 精准配置项目白名单，对少量真实告警一次性清理 |
| **Tier C：棘轮基线（Ratchet）** | 测试锁定**存量上限**（只降不升） | `src/` 空 `catch` / 裸 `catch`（按文件基线锁定，新文件强制 `0`）、非 `[LoggerMessage]` 直接日志调用（上限 `<= 20`）、`Infrastructure/App` 直接 `DateTime`、超大文件行数上限、非 Settings 视图交互控件无障碍缺口、`[DllImport]` → `[LibraryImport]` 渐进迁移 | 不一次性破坏现有稳定业务代码，但**绝对禁止技术债继续恶化** |

### 3.2 NetClip 专属防误伤白名单

1. **`CA1707`（标识符含下划线）**：必须在 `.editorconfig` 中对 `src/NetClip.Core/Localization/LKeys.cs`（2,257 行 `Section_Key` 常量）、`src/NetClip.Platform.Windows/Native/**/*.cs`（`WM_*`/`VK_*`/`CF_*` Win32 常量）以及 `tests/**/*.cs`（524+ 个 `Method_Scenario_Expected` 测试方法）精准豁免。
2. **C# 中的中文字面量**：`src/NetClip.App/ViewModels/SettingsViewModel.cs`（L130-L141）与 `SettingsViewModel.Hotkeys.cs`（L41-L49）中的中文字符串属于双语模糊检索词库，`src/NetClip.App/Services/FontCatalogService.cs`（L265-L296）为系统字体别名，**不应**对其施加无差别硬编码中文拦截。
3. **Avalonia 视图特例**：`src/NetClip.App/Views/**`、`Controls/**`、`App.axaml.cs` 的 `partial` 类豁免 `sealed` 检查并保留 UI 事件处理器 `async void` 豁免；`src/NetClip.App/Views/Settings/SettingsAppearanceTabView.axaml`（L97-L116）中的 8 处主题强调色预设色板在“非样式硬编码 HEX 色值”守卫中显式白名单。
4. **引导期日志兜底**：`src/NetClip.Infrastructure/Logging/NetClipLoggingRuntime.cs:89` 在日志系统尚未建立时的 1 处 `Debug.WriteLine` 纳入精确文件级白名单，其余生产代码禁用 `Console.Write*`/`Debug.Write*`。

---

## 四、核心工具选型对比与推荐

| 能力域 | 候选项对比 | 推荐方案 | 选型理由 |
| :--- | :--- | :--- | :--- |
| **C# 格式化器** | **A. `dotnet format`**（SDK 内置）<br/>**B. `CSharpier`**（独立工具，无配置强制排版） | **A. `dotnet format`** | 零额外工具链；原生读取 `.editorconfig`；不破坏现有 9 万行代码的自然排版结构，不会制造巨大无意义 `git blame` 污染。 |
| **Roslyn 第三方分析器** | **A. `Meziantou.Analyzer` + `AsyncFixer` + `IDisposableAnalyzers`**<br/>**B. 仅 `.NET 10` 内置分析器**<br/>**C. `StyleCop.Analyzers`** | **A（首选）**<br/>或 B（极简） | NetClip 涉及大量 Win32 句柄、SQLite 连接、Skia/Avalonia 位图和异步通信，`IDisposableAnalyzers` + `AsyncFixer` + `Meziantou.Analyzer` 命中率最高；**明确排除 `StyleCop.Analyzers`**（强制 `this.`、文件头、全 XML 注释，与当前现代 C# 风格严重冲突）。 |
| **AXAML 规范检验** | **A. 扩展 `NetClip.Tests.Architecture`（`XDocument` 确定性断言）**<br/>**B. `XAMLStyler.Console`** | **A（必选）** + 可选 B | `XDocument` 语义守卫可校验 `x:DataType`、设计 Token、无障碍、国际化等高价值业务规范，执行时间 `< 200ms` 且零外部依赖。 |
| **PowerShell 校验** | **A. `PSScriptAnalyzer`（含 PS 5.1/7 兼容规则）**<br/>**B. 人工审查** | **A. `PSScriptAnalyzer`** | 直接保障 `scripts/test.ps1` 与 `scripts/build-installer.ps1` 所承诺的 PowerShell 5.1 + 7+ 双向兼容性。 |
| **本地 Git Hooks** | **A. `Husky.Net`（加入 `.config/dotnet-tools.json`）**<br/>**B. 原生 `.githooks/` + `scripts/setup-hooks.ps1`**<br/>**C. 不引入本地 Hook** | **A（或 B）** | 仓库已有 `.config/dotnet-tools.json` 本地工具体系，纯 .NET 零 Node.js 依赖；若追求零外部 NuGet 工具，选 B 原生 `.githooks/` 同样干净。 |

---

## 五、分阶段详细实施方案与文件变更清单

### Phase 1：工程规范底座、编译期内置分析、NuGet 审计真阻断与统一 Lint 入口

1. **`[NEW] .editorconfig`**
   - **全局文件规范（`[*]`）**：`charset = utf-8`（无 BOM）、`end_of_line = lf`、`indent_style = space`、`indent_size = 4`、`trim_trailing_whitespace = true`、`insert_final_newline = true`；
   - **XML/AXAML/JSON/YAML（`[*.{axaml,xaml,csproj,props,targets,runsettings,json,yml,yaml}]`）**：`indent_size = 2`；
   - **PowerShell / Inno Setup（`[*.{ps1,psm1,iss}]`）**：`indent_size = 4`；
   - **C# 风格规则（`[*.cs]`）**：
     - `csharp_style_namespace_declarations = file_scoped:error`
     - `csharp_style_var_for_built_in_types = true:suggestion`、`csharp_style_var_when_type_is_apparent = true:suggestion`、`csharp_style_var_elsewhere = true:suggestion`
     - `dotnet_sort_system_directives_first = true`、`csharp_using_directive_placement = outside_namespace:error`
     - `csharp_prefer_braces = true:warning`、`dotnet_style_qualification_for_* = false:warning`
     - **命名规则**：接口 `I` 前缀（`error`）、私有字段 `_camelCase`（`error`）、常量/类型/属性/方法 `PascalCase`（`warning`）
     - **异步与可靠性规则**：`CA2007`（按层差异化）、`CA2016`（CancellationToken 传递）、`CA1848`（推荐 `LoggerMessage`，先设为 `suggestion` 配合棘轮测试）、`SYSLIB1054`（`[LibraryImport]` 设为 `suggestion` 渐进迁移）
   - **路径级精准豁免**：
     - `[src/NetClip.Core/Localization/LKeys.cs]` & `[src/NetClip.Platform.Windows/Native/**/*.cs]`：`dotnet_diagnostic.CA1707.severity = none`
     - `[tests/**/*.cs]` & `[benchmarks/**/*.cs]`：豁免 `CA1707`、`CA2007`、`CA1822`、`CA1062`、`CA1852`、`CA1031`、`IDE0058` 等测试高噪规则。

2. **`[NEW] .gitattributes`**
   - 锁定 `.cs`/`.axaml`/`.csproj`/`.props`/`.targets`/`.json`/`.yml`/`.yaml`/`.md`/`.svg` 为 `eol=lf`，`.sln`/`.ps1`/`.iss`/`.isl` 为 `eol=crlf`，图片为 `binary`；
   - 同步将当前 5 个漂移为 CRLF 的文件（`LKeys.cs`、`Controls.axaml`、`DesignTokens.axaml`、`ClipEditorDialog.axaml`、`WorkbenchView.axaml`）规范化为 LF。

3. **`[NEW] global.json`**
   - 锁定 `.NET 10` SDK 主次版本（`10.0.100` + `rollForward: latestFeature` + `allowPrerelease: false`），消除本机多 SDK（`8.0.417` / `10.0.401`）与 CI runner 的漂移。

4. **`[NEW] .vscode/extensions.json` & `.vscode/settings.json`**
   - 利用 `.gitignore`（L26-L30）已放行路径，推荐 `ms-dotnettools.csdevkit`、`AvaloniaTeam.vscode-avalonia`、`editorconfig.editorconfig`、`ms-vscode.powershell`，并配置默认保存自动格式化与遵循 `.editorconfig`。

5. **`[MODIFY] Directory.Build.props`**
   ```xml
   <Project>
     <PropertyGroup>
       <TargetFramework>net10.0</TargetFramework>
       <Nullable>enable</Nullable>
       <ImplicitUsings>enable</ImplicitUsings>
       <LangVersion>latest</LangVersion>
       <Deterministic>true</Deterministic>
       <ContinuousIntegrationBuild Condition="'$(CI)' == 'true' or '$(GITHUB_ACTIONS)' == 'true'">true</ContinuousIntegrationBuild>

       <!-- Static Analysis & Code Style Enforcement -->
       <EnableNETAnalyzers>true</EnableNETAnalyzers>
       <AnalysisLevel>latest-recommended</AnalysisLevel>
       <EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>

       <!-- NuGet Vulnerability Audit (real gate in CI/Release) -->
       <NuGetAudit>true</NuGetAudit>
       <NuGetAuditMode>all</NuGetAuditMode>
       <NuGetAuditLevel>moderate</NuGetAuditLevel>
       <WarningsAsErrors>$(WarningsAsErrors);NU1902;NU1903;NU1904</WarningsAsErrors>

       <TreatWarningsAsErrors Condition="'$(TreatWarningsAsErrors)' == ''">false</TreatWarningsAsErrors>
     </PropertyGroup>
   </Project>
   ```

6. **`[NEW] scripts/lint.ps1`**
   - 与 `scripts/test.ps1` 风格保持一致，严格兼容 Windows PowerShell 5.1 与 PowerShell 7+；
   - 参数：`-Mode All|Format|Analyzers|Architecture|Scripts|Audit`、`-Fix`、`-Configuration Release|Debug`、`-NoRestore`；
   - 统一串联 `NuGetAudit`、`dotnet format --verify-no-changes`、`TreatWarningsAsErrors` 编译期分析、`NetClip.Tests.Architecture` 以及 `PSScriptAnalyzer`。

7. **`[MODIFY] .github/workflows/ci.yml` & `.github/workflows/release.yml`**
   - `ci.yml` 补齐 `NuGetAudit` 真阻断、`dotnet format NetClip.sln --verify-no-changes --no-restore`、`PSScriptAnalyzer` 校验 `scripts/*.ps1`，并保持 Release `-p:TreatWarningsAsErrors=true` 与覆盖率门禁；
   - `release.yml` 同步接入格式校验与 `NuGetAudit` 强门禁。

---

### Phase 2：扩展 `NetClip.Tests.Architecture` 可执行代码规范性测试套件

1. **`[MODIFY] tests/NetClip.TestKit/Traits/TestCategories.cs` & `scripts/test.ps1`**
   - 保持所有新规范测试携带 `[Trait(TestCategories.Key, TestCategories.Architecture)]`，同时补充 `TestCategories.Compliance` 常量并在 `scripts/test.ps1` 支持 `-Category Compliance`（且自动包含在 `All` / `Fast` / `Architecture` 中）。

2. **`[NEW] tests/NetClip.Tests.Architecture/CodeStyleAndHygieneRulesTests.cs`**

| 测试用例 | 守护目标 | 判定策略 |
| :--- | :--- | :--- |
| `AllSourceAndAxamlFiles_MustUseUtf8WithoutBomAndLfLineEndings` | 全库 `.cs` / `.axaml` 必须为 UTF-8 无 BOM + LF 行尾，且无 Tab 缩进 | **硬门禁（0 容忍）** |
| `CentralPackageManagement_MustHaveNoUnusedOrInlineVersions` | `Directory.Packages.props` 零孤儿包；全库 `.csproj` 禁止内联 `Version=` | **硬门禁（0 容忍）** |
| `AllProductionInterfaces_MustStartWithI` | 全部 4 个生产程序集接口必须以 `I` 开头（扩展现有仅检 `Core.Abstractions`） | **硬门禁（0 容忍）** |
| `AllNonUiConcreteProductionClasses_MustBeSealed` | 除 `Views`/`Controls`/`App` 及抽象/静态类外，所有具体生产类必须 `sealed` | **硬门禁（0 容忍）** |
| `NonUiAsyncMethods_MustEndWithAsyncSuffix` | 生产代码非 UI 事件处理器的 `async Task/ValueTask` 方法必须以 `Async` 结尾 | **硬门禁（0 容忍）** |
| `ProductionCode_MustNotUseConsoleOrDebugWrite` | 禁止生产代码使用 `Console.Write*` / `Debug.Write*`（精确白名单 `NetClipLoggingRuntime.cs` 引导期 1 处） | **硬门禁** |
| `ProductionCode_MustNotContainUnjustifiedWarningSuppressions` | 禁止新增 `#pragma warning disable`；若使用 `[SuppressMessage]` 必须提供非空 `Justification` | **硬门禁（0 容忍）** |
| `ProductionLogging_MustNeverUseStringInterpolation_AndRespectDirectCallRatchet` | 严禁 `_logger.Log*($"...")` 插值；非 `[LoggerMessage]` 直接日志调用总量不超过当前棘轮上限（`<= 20`） | **0 插值 + 棘轮** |
| `CoreServices_MustUseTimeProvider_InsteadOfDirectSystemClock` | `NetClip.Core/Services` 严禁直接调用 `DateTime(Offset).(Utc)Now` | **硬门禁（0 容忍）** |
| `DynamicRegexInstantiations_MustAlwaysSpecifyMatchTimeout` | 生产代码中所有 `new Regex(...)` 必须传入超时参数（防 ReDoS） | **硬门禁（0 容忍）** |
| `EmptyCatchBlocks_MustNotExceedPerFileRatchetBaseline` | 记录当前 39 个含空 `catch` 文件的基线计数：**新文件严格为 0，存量文件只减不增** | **按文件棘轮基线** |
| `ProductionSourceFiles_MustNotExceedLineCountCeilingOrRatchet` | 新建生产 `.cs` 文件行数上限（`<= 1,000` 行），存量超长文件锁定按文件行数上限（只减不增） | **按文件棘轮基线** |

3. **`[NEW] tests/NetClip.Tests.Architecture/AxamlComplianceGuardrailTests.cs`**
   - `AllBoundViewsAndControls_MustDeclareCompiledBindingDataType`：所有使用 `{Binding ...}` 的 View/Control `.axaml` 必须声明 `x:DataType`（锁定当前 `19/19` 100% 合规）；
   - `NonStyleAxamlFiles_MustNotContainInlineHexColors`：除 `Styles/*.axaml` 与白名单 `SettingsAppearanceTabView.axaml` 预设色板外，禁止视图硬编码 `#RRGGBB` / `#AARRGGBB`，强制使用 `DesignTokens.axaml` 主题资源；
   - `NonSettingsViews_InteractiveFormControlsAndIconButtons_MustRespectAccessibilityRatchet`：对 `WorkbenchView`、`QuickPasteWindow`、`ClipEditorDialog`、`LanPeerPairingDialog` 等非 Settings 视图的表单输入控件与无文本纯图标按钮建立按文件无障碍缺口棘轮基线，防止无障碍退化。

---

### Phase 3：第三方深度 Roslyn 分析器 + PowerShell 校验 + 本地 Git Hooks

1. **`[MODIFY] Directory.Packages.props` & `Directory.Build.props`**（若确认引入第三方分析器）
   - 在 `Directory.Packages.props` 新增 `Meziantou.Analyzer`、`AsyncFixer`、`IDisposableAnalyzers`；
   - 在 `Directory.Build.props` 通过 `PrivateAssets="all"` 统一挂载（不影响最终单文件发布体积）；
   - 通过 `.editorconfig` 依据全库试编译结果精准校准严重级别，保证 Release `TreatWarningsAsErrors=true` 100% 绿灯。
2. **`[NEW] scripts/PSScriptAnalyzerSettings.psd1`**
   - 启用 `PSUseCompatibleSyntax`（目标版本 `5.1`、`7.0`、`7.4`）、未用变量检测、禁止别名滥用等规则，排除交互式输出所需的 `PSAvoidUsingWriteHost`。
3. **`[NEW]` 本地 Git Hooks（按选型二选一）**
   - **方案 A（推荐，`Husky.Net`）**：更新 `.config/dotnet-tools.json` 新增 `husky`，新增 `.husky/task-runner.json`、`.husky/pre-commit`（增量暂存 `.cs` 格式 + 编码/行尾校验）、`.husky/commit-msg`（Conventional Commits 校验）；
   - **方案 B（原生 `.githooks/`）**：新增 `.githooks/pre-commit`、`.githooks/commit-msg` 与一键安装脚本 `scripts/setup-hooks.ps1`。

---

## 六、验证方案与反向门禁测试

### 6.1 自动化验证命令

```powershell
# 1. 验证 NuGet 还原与 NuGetAudit 真门禁（应 0 漏洞错误）
dotnet restore NetClip.sln

# 2. 验证统一代码规范测试脚本（覆盖 Audit + Format + Analyzers + Architecture + Scripts）
powershell -ExecutionPolicy Bypass -File scripts/lint.ps1 -Mode All -Configuration Release

# 3. 验证纯格式零漂移（与 CI 完全一致）
dotnet format NetClip.sln --verify-no-changes --no-restore

# 4. 验证 Release 全方案 WarningsAsErrors=true + EnforceCodeStyleInBuild=true 零警告编译
dotnet build NetClip.sln --configuration Release --no-restore -p:TreatWarningsAsErrors=true

# 5. 验证完整架构与规范性测试套件（Architecture + Fast）
powershell -ExecutionPolicy Bypass -File scripts/test.ps1 -Configuration Release -Category Architecture -NoBuild
powershell -ExecutionPolicy Bypass -File scripts/test.ps1 -Configuration Release -Category Fast -NoBuild
```

### 6.2 门禁有效性反向测试（Negative Verification）

为确保所有门禁“真能抓到问题而非空转”，实施完成后在临时未提交状态逐项制造违规并验证必败，随后还原：
1. **格式违例**：在某 `.cs` 文件引入错误缩进或未排序 `using`，验证 `dotnet format --verify-no-changes` 返回非零退出码；
2. **编译期分析器违例**：在 `src/` 写入非 `_camelCase` 私有字段或异步阻塞反模式，验证 `dotnet build -p:TreatWarningsAsErrors=true` 编译报错；
3. **棘轮违例**：在新文件中写入空 `catch {}`，验证 `CodeStyleAndHygieneRulesTests` 精准指出新增文件路径并失败；
4. **AXAML 违例**：在非样式视图中写入硬编码 `Background="#123456"`，验证 `AxamlComplianceGuardrailTests` 失败；
5. **Commit Hook 违例**（如启用）：模拟非 Conventional Commit 消息（如 `"update code"`），验证 `commit-msg` 拦截并提示正确格式。

### 6.3 人工复核项

1. 在 VS Code / Visual Studio 中打开任意 `.cs` 与 `.axaml` 文件，确认 `.editorconfig` 自动生效；
2. 审阅 `git diff --stat`，确认无非预期全库大面积格式化噪声。

---

## 七、待确认的关键选型决策

1. **第三方 Roslyn 分析器策略**：
   - **（推荐）选项 A**：启用 `.NET 10` 内置 `latest-recommended` + `EnforceCodeStyleInBuild=true`，并引入 `Meziantou.Analyzer` + `AsyncFixer` + `IDisposableAnalyzers`。
   - **选项 B（零新增包）**：仅启用 `.NET 10` SDK 内置分析器 + `dotnet format` + 扩展 `NetClip.Tests.Architecture`。
2. **C# 格式化工具**：
   - **（推荐）选项 A**：SDK 内置 `dotnet format`（与 `.editorconfig` 一致、低侵入）。
   - **选项 B**：引入 `CSharpier`（强制统一排版，会重排全库约 300 个 `.cs` 文件）。
3. **本地 Git Hooks**：
   - **（推荐）选项 A**：`Husky.Net`（接入现有 `.config/dotnet-tools.json`）。
   - **选项 B**：零依赖原生 `.githooks/` + `scripts/setup-hooks.ps1`。
   - **选项 C**：暂不引入本地 Git Hooks，仅保留 `scripts/lint.ps1` + CI 门禁。
4. **存量技术债治理方式**：
   - **（推荐）选项 A**：本次统一 5 个 CRLF 文件为 LF，其余存量全部纳入**棘轮基线测试（只降不升、严禁新增）**，不改动业务逻辑。
   - **选项 B**：同步批量重构部分存量（如清理空 `catch` 或迁移 `GitHubUpdateCheckService` 日志至 `[LoggerMessage]`）。
5. **实施范围**：
   - **（推荐）选项 A**：一次性落地全部三阶段（Phase 1 + 2 + 3）。
   - **选项 B**：先落地 Phase 1 + Phase 2。
