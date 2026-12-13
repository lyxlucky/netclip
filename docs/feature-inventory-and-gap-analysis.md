# NetClip 项目功能全景分析与缺失功能评估报告

> **分析日期**：2026-12-08  
> **代码基线**：`.NET 10.0` + `Avalonia 12.1.2` + `SkiaSharp 3.119.4` + `SQLite WAL/FTS5 (Schema v11)` · Git HEAD `8915427`  
> **审计范围**：全量源代码逐层实测（`NetClip.Core`、`NetClip.Infrastructure`、`NetClip.Platform.Windows`、`NetClip.App`、`tests/*`、`benchmarks/*`、`installer/`、`scripts/`、`.github/workflows/`、`README*.md`）  
> **代码规模**：生产代码 **200 文件 / 62,804 行**（`Core` 52/9,966、`Infrastructure` 33/13,213、`Platform.Windows` 14/4,193、`App` 101/35,432）；测试代码 **138 文件 / 32,880 行 / 593 个测试方法**（`Unit/Integration/Property/Snapshot/Stress` 502、`Avalonia Headless UI` 41、`Architecture` 35、`FlaUI E2E` 15）。

---

## 目录

1. [执行摘要与全景概览](#一执行摘要与全景概览)
2. [当前项目已有功能全景盘点](#二当前项目已有功能全景盘点)
3. [当前项目还缺什么功能（分层缺口深度分析）](#三当前项目还缺什么功能分层缺口深度分析)
4. [文档与代码实现不一致核对表](#四文档与代码实现不一致核对表)
5. [优先级演进建议路线图](#五优先级演进建议路线图)

---

## 一、执行摘要与全景概览

### 1.1 总体定位与成熟度评价

**NetClip** 当前已经演进为一个**工程质量极高、开发者导向鲜明的 Windows 10/11 本地优先剪贴板工作台**。它在剪贴板基础捕获之外，重点构建了多项竞品少见的硬核能力：

- **开发者多模态检视器**：离线 `Skia + CSharpMath` LaTeX 公式渲染与实时分栏编辑、8 层 SSRF/DNS Rebinding 防护的双层 URL 预览、零依赖代码/JSON/SQL/CLI/Diff 语法高亮、图片像素取色与 4 引擎（WinRT 离线 + 百度/腾讯/阿里云）混合 OCR。
- **高安全局域网加密同步 3.0**：基于临时 P-256 ECDHE-PSK + PBKDF2（600,000 次迭代）+ AES-256-GCM 的前向安全同步协议，支持零 Base64 膨胀二进制图片帧传输与多网卡 UDP 发现。
- **极强的工程化护城河**：严格四层架构隔离、593 个分层测试（含属性模糊测试、快照测试、Headless Skia UI、FlaUI 真实桌面 E2E、NetArchTest 架构与 Never-Log 守卫）、Inno Setup 6 静默校验更新与 2,249 条 1:1 中英双语热切换。

与此同时，代码库在快速迭代中也形成了五类明确缺口：**（1）部分后端已建成但 UI/热键未接线的“半成品”与跨窗状态断链**；**（2）对标 Ditto / CopyQ / Paste / EcoPaste / Raycast 的高频生产力空白**（如 OCR 结果不可检索、无持久化回收站、无多标签、无全局 Snippet 展开、图片缺少裁剪标注）；**（3）局域网同步覆盖面与跨网/移动端生态缺口**；**（4）数据库静态加密、WinRT OCR 原生化与跨平台（macOS/Linux/ARM64）短板**；**（5）分发代码签名、便携自动更新及 README 与代码现实的 9 处失步**。

### 1.2 四层系统架构全景

```mermaid
flowchart TB
    subgraph App["NetClip.App（101 文件 · 35,432 行 · Avalonia 12 Fluent v2 UI）"]
        Win["9 大顶层窗口/弹窗 + 嵌入式工作台 + 7 大懒加载设置页"]
        Ctrl["6 个自绘控件（LatexFormulaView / UrlPreviewCard / SyntaxHighlightedTextBlock / HotkeyRecorderBox 等）"]
        AppSvc["外观与字体引擎 / Skia LaTeX 渲染与缓存 / 异步位图缓存 / 热键编排 / 多屏定位 / 单实例"]
    end

    subgraph Core["NetClip.Core（52 文件 · 9,966 行 · 纯领域层，零 UI/IO 依赖）"]
        Dom["领域模型（ClipboardEntry / AppSettings / AutoRule / LanPeer / Ocr / Latex / UrlPreview）"]
        CoreSvc["历史调度 / 24 项特殊粘贴 / 模板展开 / 语义分类 / LaTeX 检测 / URL 隐私守卫 / 词法高亮 / Diff / 流式哈希"]
        I18n["本地化引擎（zh-CN / en-US 各 2,249 条 1:1 键 + FrozenDictionary）"]
    end

    subgraph Infra["NetClip.Infrastructure（33 文件 · 13,213 行 · 持久化与外部协议）"]
        DB["SQLite WAL + FTS5（Schema v11）/ 在线备份迁移 / .ncbak & Ditto.db 导入导出"]
        Sync["LAN Sync 3.0（ECDHE-PSK + AES-256-GCM + NC3B 二进制帧 + 多网卡 UDP）"]
        Ext["URL 安全抓取（8 层 SSRF 防护）/ 3 引擎零 SDK 云端 OCR / GitHub Release 校验更新 / Serilog Never-Log 日志"]
    end

    subgraph WinPlat["NetClip.Platform.Windows（14 文件 · 4,193 行 · Win32 原生集成）"]
        Clip["原子 Win32 剪贴板网关（PNG/DIBV5/HTML/RTF/HDROP + 隐私标记）/ 消息泵监听"]
        Sys["前景窗口与 UIPI 检测 / MSAA 光标跟随 / 全局热键 / DPAPI / WinRT OCR / 开机自启 / DWM 圆角与强调色"]
    end

    App --> Core
    App --> Infra
    App --> WinPlat
    Infra --> Core
    WinPlat --> Core
```

### 1.3 核心能力域成熟度矩阵

| 能力域 | 当前状态 | 现状简评 | 主要缺失 / 短板 |
| :--- | :---: | :--- | :--- |
| **剪贴板捕获、隐私过滤与粘贴** | ✅ 高度成熟 | 单锁 Win32 原子读写、隐私格式拦截、UIPI 提权探测、终端按应用粘贴规则、MSAA 光标跟随 | 仅支持 HTML/RTF 两种富文本；缺少 UIA `TextPattern` 光标回退；>4K 图片缺 `CF_DIB` 回退 |
| **多窗口 UI 与快捷键体系** | ✅ 高度成熟 | 9 窗口 + 7 设置页、自定义强调色与 Mica/Acrylic、动态系统字体扫描、`Ctrl+滚轮` 缩放 | QuickPaste 与 Workbench 功能不对称；粘贴队列跨窗分裂；工作台窗口尺寸未持久化 |
| **开发者多模态检视器** | ✅ 核心亮点 | 代码/Diff 语法高亮、离线 LaTeX 渲染与分栏编辑、双层 URL 安全预览、图片取色与灯箱 | 缺 Markdown/HTML/SVG/色块可视化渲染；编辑器缺语法高亮与查找替换；图片缺裁剪/标注/打码 |
| **OCR 文字识别** | ⚠️ 能力较强但链路不全 | 支持 WinRT 离线 + 百度/腾讯/阿里云 4 引擎、预处理与连接测试 | OCR 文本仅内存缓存不落库、不可检索、重启丢失；WinRT 通过拉起 `powershell.exe` 实现；缺公式 OCR 与自动回退 |
| **检索、分组、规则与批处理** | ⚠️ 后端强于前端 | FTS5 中文三元组、正则/通配符、自动归组规则与测试沙盒、24 项特殊粘贴、模板展开 | 多项后端高级筛选（应用/时间/富文本/热键）与通配符开关未暴露到新版 UI；缺多标签与持久化回收站 |
| **复制缓冲区 & 片段库** | 🔴 断线 / 缺失 | `CopyBufferSlot 1..3` 后端与表已存在；`TemplateExpander` 支持 10 类变量 | CopyBuffer 在 UI 和全局热键中 **0 接线**；无独立 Snippet 管理与全局缩写自动展开 |
| **局域网加密同步（LAN 3.0）** | ✅ 安全扎实 / 范围受限 | ECDHE-PSK 前向安全、二进制 PNG 传输、配对码、心跳漫游、白名单、方向控制 | 不支持 `Files`；不同步编辑/删除/置顶/分组；无双向历史补齐；无云端/WAN 同步与移动端 |
| **存储持久化、迁移与备份** | ✅ 高度成熟 | SQLite WAL+FTS5 v11、三存储模式、在线热迁移、`.ncbak` 防 Zip Slip/Bomb、`Ditto.db` 导入 | 数据库与图片落盘无静态加密；`Ditto.db` 导入在引导后无入口且不导入图片/文件；纯 JSON 导出丢图 |
| **安全、隐私与合规日志** | ✅ 架构领先 | DPAPI 保护 7 项密钥、Never-Log 脱敏日志与架构测试、System32 DLL 防劫持、8 层 SSRF 防护 | 非 Windows 密钥明文落盘；无本地应用锁/保险箱；UDP 发现与 `NC2-` 配对码未加密 |
| **安装包、自动更新与分发** | ⚠️ Windows x64 完备 | Inno Setup 6 免 UAC 安装、GitHub Release + SHA-256 强制校验静默更新 | **无代码签名**（SmartScreen 拦截）；便携版无原地自动更新；无增量更新与 ARM64 产物 |
| **跨平台支持（macOS/Linux）** | 🔴 仅基础回退 | `CrossPlatformFallbacks` 允许编译运行与轮询监听 | 热键、自动粘贴、前景应用、隐私检查、富文本、自启、DPAPI、离线 OCR 均为空实现 |
| **测试、CI 与工程化** | ✅ 行业标杆 | 593 分层测试、覆盖率门禁（行≥76%/Core≥85%）、Analyzer + Husky + 架构测试 | 存量技术债棘轮（39 处空 catch、11 超长文件）；Benchmarks 未入 CI 回归门禁；README 9 处滞后 |

---

## 二、当前项目已有功能全景盘点

### 2.1 剪贴板捕获、隐私防护与智能粘贴

- **原生 Win32 原子剪贴板网关**（`NetClip.Platform.Windows/WindowsClipboardGateway.cs`、`WindowsClipboardMonitor.cs`）：
  - 基于独立 STA 线程 `HWND_MESSAGE` 消息泵（`WindowsMessageWindow.cs`）监听 `WM_CLIPBOARDUPDATE`，90ms 防抖；借助 `GetClipboardSequenceNumber()` 零开销抑制自写回。
  - 单次 `OpenClipboard` 锁内原子化完成隐私检查与数据读取，格式优先级为 **`CF_HDROP` 文件列表（上限 10,000 项） → `CF_UNICODETEXT`（附带最高 16 MB 的 `HTML Format` / `Rich Text Format`） → `"PNG"`（32-bit RGBA 透明通道，上限 64 MB / 16384px） → `CF_DIBV5` / `CF_DIB`**。
  - **隐私标记 Fail-Closed 保护**：自动拦截 `ExcludeClipboardContentFromMonitorProcessing`、`Clipboard Viewer Ignore` 与 `CanIncludeInClipboardHistory == 0`；识别 `CanUploadToCloudClipboard == 0` 自动禁止局域网广播（`AllowLanBroadcast = false`）；写回敏感条目时自动回写全部 4 种 Windows 隐私与禁云同步标记。
  - **来源进程屏蔽**：内置默认忽略 `1Password.exe`、`KeePassXC.exe`、`Bitwarden.exe`，支持按进程名自定义扩展并能从近期捕获来源一键加黑；支持自动穿透 Win11 UWP `ApplicationFrameHost` 识别真实子 `CoreWindow` 进程。
- **智能粘贴与目标窗口协同**（`WindowsForegroundWindowService.cs`、`PasteExecutionCoordinator.cs`）：
  - 通过 `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` 持续追踪外部目标窗口句柄，自动过滤任务栏/开始菜单/壳层窗口。
  - **光标与多屏精准定位**：支持 `CenterScreen`、`AtCaret`（Win32 `GetGUIThreadInfo` + MSAA `OBJID_CARET`）、`AtCursor`、`RememberLast` 四种弹窗定位模式与多屏 `PerMonitorV2` DPI 适配。
  - **按应用自定义粘贴按键**：支持 `Ctrl+V`、`Shift+Insert`、`Ctrl+Shift+V`，内置终端默认规则（`WindowsTerminal` → `Ctrl+Shift+V`；`putty` / `mintty` / `xshell` → `Shift+Insert`）。
  - **UIPI 提权窗口探测**：通过 `OpenProcessToken` + `TokenElevation` 检测目标是否为管理员权限窗口，避免盲贴失败并向用户提示。
  - **防修饰键卡死与误触**：`SendInput` 注入前释放左右修饰键并用虚拟掩码键（`0xFF`）抑制 Win/Alt 菜单误弹出；可配置粘贴延迟（`0–1000 ms`）、默认纯文本粘贴、去重并置顶策略（`AutoDeduplicateAndPromote`）及定时免打扰暂停（5 分钟 / 15 分钟 / 1 小时 / 无限期）。

### 2.2 多窗口 Fluent v2 桌面工作流

当前共实现 **9 个顶层窗口/对话框 + 1 个嵌入式主工作台 + 7 个懒加载设置页签**：

| 窗口 / 视图 | 代码位置 | 核心功能 |
| :--- | :--- | :--- |
| **三栏桌面工作台** | `MainWindow.axaml` + `WorkbenchView.axaml` | 可拖拽分栏（`GridSplitter`）；顶部监听开关/新建剪辑/粘贴队列/多选批处理栏；左侧主导航（全部/置顶/今日/局域网）、自定义分组（新建/行内重命名/删除/拖入归类）、语义类型筛选与 LAN 状态卡；中间虚拟化分页时间线与多选复选框；右侧 4 模式多模态检视器；底部 5 秒撤销删除条 |
| **快捷粘贴弹窗** | `QuickPasteWindow.axaml` | 全局热键呼出并跟随输入光标；独立 ViewModel 实例避免与工作台状态污染；`Ctrl+1..9` / 单数字直贴；置顶锁定（`Alt+T` / `Ctrl+Space`）；`Aa` 实时排版浮层（字号/字重/密度/摘要 1–3 行）；`Ctrl+滚轮`/`Ctrl+±/0` 实时缩放；`F3` 折叠/展开底部自适应多模态预览条；5 枚快捷筛选胶囊与分组下拉 |
| **动态系统托盘浮窗 & 原生菜单** | `TrayPopoverWindow.axaml` + `App.axaml.cs` | 监听/暂停/定时 DND 倒计时状态头、热键冲突/LAN 异常无噪告警横幅、可选最近 3 条剪辑一键直贴/纯文本粘贴、左右自适应展开的 LAN 节点级联子菜单、内联两步清空非置顶确认（9 秒自动取消）、更新徽章；配合动态状态托盘图标与 10 项原生右键菜单 |
| **7 页全局设置中心** | `SettingsWindow.axaml` + `Views/Settings/*.axaml` | 懒加载 7 大页签（常规与规则、快捷键、监听过滤与隐私、局域网同步与加密、外观与快捷弹窗、存储配额与清理、**OCR 引擎**）；`Ctrl+K` 跨页搜索并定位高亮目标卡片；`Ctrl+1..7` / `Ctrl+Tab` / `Ctrl+S`；草稿脏态追踪与放弃确认；配置 `v2` JSON 导出/导入（含规则合并/覆盖策略） |
| **剪辑新建与编辑器** | `ClipEditorDialog.axaml` | 新建手动文本或编辑已有剪辑；支持别名（Alias）、单条专属全局热键录制、分组选择与行内建组、`NeverAutoDelete` 标记；内置 JSON/SQL 格式化、去空行、Base64 编解码、LaTeX `$$...$$` 包裹及 **250ms 防抖实时分栏 LaTeX 预览** |
| **图片大图灯箱** | `QuickPasteLightboxWindow.axaml` | 全分辨率 PNG 浏览、25%–400% 缩放/自适应/滚轮/拖拽平移、棋盘格透明底、自动触发 OCR 侧边栏（支持绕过缓存重跑、文本选择与 `Ctrl+Shift+C` 复制）、元信息展示、另存 PNG、直接粘贴/复制图片 |
| **局域网设备配对弹窗** | `LanPeerPairingDialog.axaml` | UDP 自动扫描发现局域网在线设备、`NC2-` 短配对码导入解析、手动录入 Host/Port/共享密钥与 SHA-256 指纹校验、实时测试握手与延迟显示、同步方向（双向/仅发送/仅接收）选择 |
| **首次运行引导页** | `OnboardingWindow.axaml` | 实时中英语言切换、检查更新、3 项快捷开关卡片（开机自启/密码管理器护盾/LAN 同步）、快捷键速查、**`Ditto.db` 导入入口**、跳过并最小化至托盘 |
| **关于与自动更新弹窗** | `AboutDialog.axaml` | 品牌/版本/安装模式（`InnoUser`/`InnoMachine`/`Portable`/`Dev`）与运行时环境信息、GitHub Releases 检查与 Release Notes 预览、带进度条和取消的应用内安全下载升级、数据/日志目录与仓库直达 |

### 2.3 多模态检视器（核心差异化能力）

1. **代码 / JSON / SQL / CLI / Diff 检视器**（`SyntaxTokenizer.cs`、`TextDiffService.cs`、`SyntaxHighlightedTextBlock.cs`）：
   - 12 种词法 Token、上限 48 KB / 5,000 Token 的 O(N) 零依赖高亮器，支持 JSON、SQL、通用代码（C#/JS/TS/Python/Rust/Go）、CLI、LaTeX、URL 与 Unified Diff。
   - 文本检视器提供 **预览 / 源码 / Hex 十六进制 / 格式列表** 4 个视图页签、自动换行开关、模板一键展开按钮，以及勾选任意 2 条文本后的 **LCS 行级 Unified Diff 对比**（每侧上限 600 行，展示 `+新增 / -删除` 统计）。
2. **离线 LaTeX 数学公式检视器**（`LatexFormulaDetector.cs`、`LatexNormalizer.cs`、`SkiaLatexRenderer.cs`、`AsyncLatexRenderCache.cs`、`LatexFormulaView.axaml`）：
   - O(N) 单趟定界符扫描，支持 `$$...$$`、`\[...\]`、`\(...\)`、`$...$`（带货币/Shell/代码误判否决）、19 种允许数学环境（`align`、`matrix`、`cases` 等）及可开关的裸公式启发式打分；自动跳过 Markdown 代码块；具备扫描长度（16 KB）、单公式长度（4 KB）、括号深度（32）与嵌入数量（24）安全上限。
   - 基于 `CSharpMath.Rendering` + `SkiaSharp 3` + 嵌入 Latin Modern Math 字体 **100% 离线光栅化**，带 64 项异步 LRU + 在途去重缓存；自适应浅/深主题前景色，支持 **1x / 2x / 3x / 4x DPI** 透明或纯底色高清 PNG 另存与 `PNG + CF_DIB` 一键复制。
3. **隐私优先双层 URL 预览器**（`UrlCanonicalizer.cs`、`UrlPrivacyGuard.cs`、`UrlPreviewService.cs`、`IpAddressSafetyValidator.cs`、`HtmlMetadataExtractor.cs`、`PreviewImageSanitizer.cs`、`UrlPreviewCard.axaml`）：
   - **L1 离线结构化拆解（0 网络请求）**：即时提取协议/域名/路径/查询参数、识别 Punycode IDN 及拉丁+西里尔/希腊混排同形异义域名欺骗、剥离 40+ 追踪参数及 `utm_*`、识别 8 大常见开发者站点徽章（GitHub、arXiv、NuGet、npm、Bilibili、YouTube、Stack Overflow、Microsoft Docs），一键复制纯净链接或 Markdown 链接。
   - **L2 按需安全富媒体抓取**：支持 `OnSelect`（选中 250ms 防抖）/ `Manual` / `Disabled` 三种模式；内置 **8 层纵深防护**（拦截 `UserInfo`、44+ 敏感参数与 JWT/敏感路径熔断、DNS 解析后通过 `ConnectCallback` 逐 IP 校验防 DNS Rebinding & 私网/IMDS SSRF、最多 3 跳且禁 HTTPS 降级重定向、无 Cookie/无代理/无 Referer、256 KB 遇到 `</head>` 即停流式解析、拦截 SVG 与像素炸弹并用 Skia 重编码安全 PNG）；配有 128 项内存 + SQLite `url_previews` + 磁盘配额/TTL 双层缓存。
4. **图片检视器与 4 引擎混合 OCR**（`ImageInspectionHelper.cs`、`OcrRouterService.cs`、`OcrImagePreprocessor.cs`、`WindowsMediaOcrService.cs`、`BaiduOcrProvider.cs`、`TencentOcrProvider.cs`、`AliyunOcrProvider.cs`）：
   - 工作台检视器与灯箱均支持 25%–400% 缩放、滚轮/拖拽平移、透明棋盘底与 **`#RRGGBB` 精准像素取色器**。
   - OCR 路由支持 **Windows 离线 WinRT OCR** 与 **百度智能云、腾讯云、阿里云** 3 家零 SDK 云端 OCR（分别实现 OAuth2 令牌缓存与失效重试、TC3-HMAC-SHA256、ACS3-HMAC-SHA256 V3 签名）；提供智能图片缩放与 PNG/JPEG 体积自适应预处理、合成测试图在线连通性校验及 128 条会话 LRU 缓存。
5. **`CF_HDROP` 文件列表检视器**（`ShellFileHelper.cs`、`WorkbenchView.axaml`）：
   - 后台异步校验路径是否存在，展示文件/目录列表，支持直接打开文件、打开所在目录、复制路径，以及文件失效后的**断链重定位**。

### 2.4 生产力工具链：检索、分类、转换、模板与批处理

- **多模式检索**（`SqliteClipboardRepository.cs`、`QueryPrefixParser.cs`、`SearchHighlight.cs`）：
  - SQLite FTS5 `trigram` 分词引擎支持中文毫秒级子串检索（覆盖正文、预览、来源应用、别名、局域网设备名）；支持 `Contains` / `Wildcard` / `Regex`、大小写敏感、行内 `/regex/`（自动规避 `/usr/local/bin/` 等 Unix 路径误判）与 `type:` 快捷前缀（`json`、`sql/code/xaml/cmd/cli`、`png/img/image`、`file/files/hdrop/path`、`text/txt`、`lan/sync`、`latex/math/formula/tex`、`url/link/web`）；支持按最近使用 / 最新创建 / 粘贴次数排序与命中关键词高亮。
- **自动分类规则引擎**（`SemanticClassifier.cs`、`SettingsGeneralTabView.axaml`）：
  - 自动将剪贴板分类为 8 种 `SemanticClipKind`（`Text`、`Code`、`Json`、`Cli`、`Link`、`Image`、`Files`、`Latex`）。
  - 支持用户配置按优先级执行的 `AutoRule`（条件：`Json` / `Regex` / `UrlContains` / `SourceApp` + 可选多来源应用过滤），设置页内建正则合法性校验与**实时规则测试沙盒**。
- **特殊粘贴与动态模板**（`SpecialPasteTransformer.cs`、`TemplateExpander.cs`、`ClipboardContextMenuFactory.cs`）：
  - `SpecialPasteTransform` 共 **24 个枚举项**（纯文本 + 23 种右键分组转换，含大小写 6 项、排版/JSON-SQL 格式化/Base64 安全互转/Posix 路径/Slug/纯 ASCII 8 项、LaTeX 定界符包裹剥离与 URL 去追踪 4 项、追加换行与粘贴置顶 3 项、动态生成 GUID/时间戳与模板展开 3 项）。
  - `TemplateExpander` 支持 **10 类占位符**（`{{date}}`/`{{date:FMT}}`、`{{time}}`、`{{datetime}}`、`{{iso8601}}`、`{{unix}}`、`{{uuid}}`/`{{guid}}`、`{{random:N}}` CSPRNG、`{{clipboard}}`、`{{machine}}`、`{{user}}`）。
- **批处理与快捷工作流**：
  - 工作台支持复选框多选后的合并粘贴、入队顺序粘贴、批量归组、勾选导出 JSON、双条 Diff 对比、批量删除与 5 秒内 `Ctrl+Z` 撤销删除（带 6 秒延迟图片物理删除保护期）；支持单条剪辑绑定独立全局热键与 `NeverAutoDelete` 永久防清理保护。

### 2.5 局域网端到端加密同步 3.0（LAN Sync）

- **前向安全密码学握手与帧协议**（`LanCryptoHelper.cs`、`LanSyncService.cs`）：
  - PBKDF2-HMAC-SHA256（**600,000 次迭代**，64 项零化安全内存缓存）+ HMAC `KeyId` O(1) 路由。
  - Phase 1（`NC3H`，≤4 KB 预认证上限，5s 超时）：临时 NIST P-256 ECDHE + PSK 双向认证，16B 双向 Challenge、`±60s` 时间窗口与 4,096 条 Fail-Closed Nonce 防重放、自反射拦截，派生 `C2S`/`S2C` 单向会话密钥。
  - Phase 2（`NC3P` JSON / `NC3B` 二进制 PNG，≤64 MB）：每帧独立 16B 随机盐 + HKDF-SHA256 + AES-256-GCM（12B Nonce + 16B Tag + 会话绑定 AAD），彻底消除图片 33% Base64 膨胀。
- **网络运维与体验能力**（`LanNetworkHelper.cs`、`LanPairingCodeHelper.cs`）：
  - 多网卡定向子网 IPv4 UDP 广播（`port + 1`，自动过滤 24 类虚拟网卡关键字优先物理网卡）。
  - `NC2-` 紧凑 Base64Url 短配对码（含 FNV-1a-32 校验）与 Windows 防火墙 `netsh` 放行命令一键复制。
  - 16 并发入站限流、4 并发异步广播、30 秒周期心跳与基于 `DeviceId` 的 DHCP IP 自动漫游、指数退避（30s–300s）、内存级离线重试队列（每节点最多 3 条 / 15 分钟 TTL）、配对白名单开关、每节点双向/仅发送/仅接收方向控制与 50 条最近传输日志。

### 2.6 存储持久化、备份迁移与数据导入

- **SQLite WAL + FTS5（Schema v11）**（`SchemaMigrator.cs`、`SqliteConnectionFactory.cs`、`SqliteClipboardRepository.cs`）：
  - 11 个增量事务化版本迁移，覆盖索引优化（`idx_entries_stats_cover`）与在途 `GetStatsAsync` 请求合并；支持 6 小时周期自动过期清理与超限溢出清理（自动保护置顶/入组/热键/`NeverAutoDelete` 条目）；支持 `VACUUM` 压缩与孤儿 PNG/残留 `.tmp` 垃圾回收。
- **三存储模式与在线热迁移**（`StoragePathResolver.cs`）：
  - 支持标准模式（`%LocalAppData%\NetClip`）、自定义路径（`storage.json` 指针，支持环境变量展开）与便携模式（`portable.flag`）；路径迁移基于 SQLite Online Backup API（含 4 次锁重试）与图片目录复制并原子切换指针。
- **备份与迁移**（`DataTransferService.cs`）：
  - 完整 `.ncbak` / `.zip`（含 `manifest.json` + `images/*.png`，带 64 MB 解压上限、PNG 魔数校验与路径穿越防护）、JSON 导出/导入、脱敏 `netclip-config v2` 配置迁移（含 `AutoRules`）及 `Ditto.db` 数据库导入。

### 2.7 外观、动态排版与本地化

- **双主题与玻璃材质**（`ThemeAppearanceService.cs`、`DesignTokens.axaml`、`Controls.axaml`）：
  - Light Fluent / Dark Mica / 跟随系统；4 套强调色预设 + 自定义 HEX + Windows 强调色同步；Mica / Acrylic / Solid 材质与表面画刷级半透明（文字 100% 清晰）；深浅自适应 SVG/PNG/ICO 品牌 Logo。
- **系统字体扫描与实时排版引擎**（`FontCatalogService.cs`、`AppSettings.cs`）：
  - 异步枚举本机 Skia 字体并自动识别中文字形与等宽编程字体；支持独立配置界面字体、CJK 回退字体、等宽字体、列表字号（10–24px）、等宽字号（10–24px）、字重、行密度与快捷弹窗摘要行数（1–3 行），并支持 `Ctrl+滚轮`/`Ctrl+±/0` 全局动态联动。
- **双语实时热切换**（`LocalizationService.cs`、`TrExtension.cs`）：
  - `zh-CN` / `en-US`（及 `Auto`）完整 2,249 条键值 1:1 对齐，支持界面零重启热切换，由架构测试强制保证无缺失键、无占位符偏差、AXAML 无硬编码中文。

### 2.8 自动更新、诊断日志与工程化质量保障

- **安装包与应用内自动更新**（`installer/NetClip.iss`、`GitHubUpdateCheckService.cs`）：
  - Inno Setup 6 中英双语安装包（默认当前用户免 UAC，支持切换全用户）；应用内更新强制校验 HTTPS GitHub 白名单域名/重定向、`SHA256SUMS.txt` 或 GitHub Digest 常量时间哈希比对、PE `MZ` 文件头，以及 `/WAITPID` 优雅退锁静默覆盖重启。
- **脱敏结构化日志与诊断包**（`NetClipLoggingHost.cs`、`SensitivePropertyRedactionEnricher.cs`、`DiagnosticsBundleService.cs`）：
  - Serilog 异步按日滚动日志 + 可选 CLEF JSONL、29 类敏感字段正则脱敏与 4 大模型解构策略、Debug 日志 30 分钟自动降级、CLI/ENV 日志覆盖、一键导出不含数据库和图片的脱敏诊断 `.zip`。
- **五层质量防线与 CI/CD**（`.github/workflows/ci.yml`、`release.yml`、`scripts/test.ps1`、`lint.ps1`、`.husky/`）：
  - 编译期严格警告清零 + `Meziantou.Analyzer` / `AsyncFixer` / `IDisposableAnalyzers` + `NuGetAudit` 漏洞门禁；593 个分层测试（Unit / Integration / CsCheck 模糊 / Verify 快照 / 并发压测 / Avalonia Headless Skia UI / FlaUI 桌面 E2E / NetArchTest 架构合规）；Coverlet 分程序集覆盖率门禁（总行 ≥76%、Core/Infra ≥85%、Platform.Windows ≥82%、App ≥68%）。

---

## 三、当前项目还缺什么功能（分层缺口深度分析）

为便于评估优先级，以下将缺失能力分为 **五个层次**：从“后端已写好但前端断线”的立即可收口项，到核心剪贴板产品功能空白、跨设备同步与安全隐私短板，再到分发运维与工程化技术债。

### 3.1 「已建后端但未接线 / 跨窗断链」的半成品清单（投入最低、见效最快）

这些能力在 `Core` / `Infrastructure` / `ViewModel` 中已有大量实现代码，但在当前 Fluent v2 UI 中完全不可达或行为断裂：

| # | 缺失 / 断链项 | 现状与代码证据 | 用户影响 |
| :---: | :--- | :--- | :--- |
| **1** | **独立复制缓冲区（Copy Buffers 1–3）全线失联** | `copy_buffers` 表（Schema v5）、`ClipboardHistoryService.cs:1105-1187`、`PasteExecutionCoordinator.PasteCopyBufferToTargetAsync`、`HotkeyActionIds.CopyBuffer*`、`MainWindowViewModel.CopyBuffers` 均已实现，但 `IsFluentWindowMode=true` 跳过加载，`*.axaml` 引用数为 **0**，`GlobalHotkeyOrchestrator` 未注册对应热键，`SettingsHotkeysTabView` 未暴露 `EnableCopyBufferHotkeys` | Ditto 老用户高频使用的 3 槽位独立剪贴板功能完全不可用，且残留死代码 |
| **2** | **顺序粘贴队列跨窗分裂 & 无法管理/清空** | `App.axaml.cs` 为工作台和快捷弹窗创建了两个独立 `MainWindowViewModel`，各自维护私有 `_pasteQueue`（`MainWindowViewModel.Fluent.cs:962`）；在 QuickPaste 右键入队后工作台看不到、QuickPaste 自身无出队按钮；`ClearPasteQueueCommand`（`:1010`）在全部 AXAML 中 **0 绑定** | 从快捷弹窗入队的条目“凭空消失”；入队后无法查看顺序、移除单条或一键清空队列 |
| **3** | **`Ditto.db` 导入在首次引导后彻底无入口** | `ImportDittoDatabaseAsync` 仅接入 `OnboardingWindow.axaml.cs:88`；`SettingsWindow.axaml.cs:584` 恢复对话框仅允许 `.ncbak`/`.zip`/`.json`；`RequestOpenOnboardingCommand` 在 UI 中 **0 绑定** | 跳过引导页的老用户之后无法再从 Ditto 迁移历史数据 |
| **4** | **既有高级筛选与 HTML/RTF 原始源码检视被隐藏** | `MainWindowViewModel.cs` 内建的来源应用筛选（`SourceAppFilterOptions`）、时间范围（7天/30天）、仅富文本（`FilterRichFormatOnly`）、仅带热键（`FilterHasHotkeyOnly`）、通配符模式切换（`ToggleWildcardSearchCommand`）、富文本解码检视（`LoadSelectedEntryRichSourceAsync`）在 Fluent v2 下均 `axaml=0` 且被 `RefreshAsync` 跳过 | 无法按来源应用/时间段/是否含富文本/是否有热键筛选；工作台“格式”页签只能看格式名，无法查看解码后的 HTML/RTF 源码 |
| **5** | **多选拖拽归组、右键归组目标与单条热键冲突缺陷** | ① `WorkbenchView.OnGroupButtonDrop` 调用 `AssignEntryOrSelectionToGroupAsync`，其检查从未被 `WorkbenchClipList` 填充的旧 `SelectedEntries` 而非 `IsChecked`，导致勾选多条后拖拽仅移动 1 条；② 右键菜单“移动到分组”绑定 `AssignCheckedToGroupCommand`，勾选 A/B 后右键 C 会误移 A/B；③ `ClipEditorDialog` 录制单条热键无冲突检查，且 `GlobalHotkeyOrchestrator.cs:191` 静默丢弃注册失败 | 批量归类行为反直觉；单条自定义热键与系统或其他条目冲突时静默失效且无提示 |
| **6** | **6 项死配置 / 半接线设置项** | ① `AppSettings.AutoCompressLargeImages`（0 引用）；② `AppSettings.TrayBadgeAndSoundEnabled`（0 引用）；③ `AppSettings.LanPreferredBindHost` 仅用于生成配对码，`LanSyncService.cs:208,271` 仍硬编码绑定 `IPAddress.Any`；④ `SavedWorkbenchX/Y/Width/Height` 从未由 `MainWindow.axaml.cs` 保存；⑤ `ResetWindowBoundsCommand` 未暴露到设置页；⑥ `ClipEditorViewModel.IsPinned` 未绑定到对话框 UI | 设置项/配置模型名实不符；工作台重启后不记忆窗口大小和位置；多网卡环境无法真正限制 LAN 监听网卡 |
| **7** | **其他已写未绑定的实用命令** | `RevealImageInExplorerCommand` / `RevealFilePathInExplorerCommand`、`ToggleNeverAutoDeleteCommand`、`MergePasteCommaCommand` / `MergePasteSpaceCommand`、`RequestOpenAboutCommand`（工作台/快捷弹窗均无入口）均存在但未接入 UI/右键菜单 | 缺少“在资源管理器中显示图片/文件”、右键直设防清理、逗号/空格合并粘贴等便捷操作 |

---

### 3.2 核心剪贴板与生产力工作流缺失功能（产品竞争力缺口）

对标主流桌面剪贴板标杆产品（**Ditto、CopyQ、Paste、Maccy、EcoPaste、Raycast Clipboard、Windows Win+V**），NetClip 在以下高频用户场景仍存在明显功能空白：

#### 1. OCR 文字持久化、历史可检索与增强识别
- **OCR 结果不落库、不可检索**：`OcrRouterService` 仅维护 128 条内存级会话 LRU 缓存，`clipboard_entries` 与 FTS5 索引均无 `ocr_text` 字段。截图识别出的文字重启即丢失，也无法通过搜索框搜到截图中的报错信息或文档文字。
- **缺少捕获时后台自动 OCR（可选开关）**：当前严格按需触发，无法做到“截图即索引、随搜随得”。
- **云端 OCR 失败无自动降级回退**：云端超时/欠费/断网时直接报错，未提供自动回退至 Windows 离线 OCR 的容错开关。
- **离线 OCR 语言不可选 & 缺本地跨平台引擎**：`WindowsMediaOcrService` 硬编码 `TryCreateFromUserProfileLanguages()`，无法在设置中选择指定识别语言包，也不支持本地 Tesseract / PaddleOCR（含离线表格/手写/数学公式 LaTeX OCR，如 Pix2Text / RapidLaTeXOCR）。

#### 2. 持久化回收站（软删除与可逆清空）
- 当前仅有 5 秒内存撤销条（`_pendingUndoSnapshots`）；超过 5 秒或关闭程序即永久删除；从托盘或设置页执行「清空全部非置顶」**没有任何撤销或恢复机制**。
- 缺少独立的「回收站 / 最近删除」视图（例如自动保留 7 天后再物理清理，支持单条还原与彻底清空）。

#### 3. 多标签体系（Multi-Tag）与置顶/分组体验增强
- **单分组限制**：每条剪辑仅允许 1 个 `GroupId`，无法像标签（Tags）那样同时归属多个维度（如 `#SQL` + `#生产环境` + `#常用`）。
- **分组元数据无法自定义**：`ClipGroup` 模型与数据库已包含 `IconKey`、`AccentKind`、`Description` 字段，但新建/编辑分组 UI 仅支持改名且工作台写死 `IconFolder`。
- **置顶与分组不支持手动拖拽排序**：置顶条目只能按时间/使用次数排序，缺少自定义顺序的 Pinboard（常用固定面板）。

#### 4. 独立 Snippet 代码片段库与全局缩写自动展开
- 虽然已有 `TemplateExpander`（10 类动态变量），但用户必须先在工作台/右键手动点击「展开模板」才能生效。
- **缺失能力**：
  - 独立的「常用片段（Snippets）」管理区与快速插入面板；
  - 类似 Espanso / Raycast Snippets 的**全局关键词缩写触发自动展开**（如输入 `;date`、`;sig` 自动替换）；
  - 交互式表单填充变量（如 `{{input:分支名}}`、`{{choice:dev|staging|prod}}`）及 `ClipEditorDialog` 内的占位符可视化插入菜单。

#### 5. 高级检索语法与大文本搜索补齐
- `QueryPrefixParser` 目前只支持 `type:` 与 `/regex/`，缺少 **`app:`**（README 已误写但未实现）、**`group:`**、**`pinned:true`**、**`before:` / `after:`** 时间范围、**`len:>1000`**、**引号精确短语**及 **布尔 `NOT` / `-排除词`** 语法。
- FTS5 仅索引前 **65,536 字符**，超长日志/代码 64 KB 之后的内容在 `Contains` 模式下静默搜不到且无截断提示。

#### 6. 图片轻编辑与视觉工具增强
- 当前图片检视器/灯箱仅支持浏览、缩放、OCR 与 `#RRGGBB` 取色。
- **缺失高频图片能力**：
  - **快速裁剪、旋转/翻转、尺寸缩放**；
  - **轻量标注与隐私打码**（矩形框、箭头、高亮、文字、**马赛克/模糊敏感区域**，对开发者分享报错截图极高价值）；
  - **格式转换与开发者导出**（导出 JPEG/WebP、可调质量、一键复制为 **Base64 / `data:image/png;base64,...` Data URI**、上传图床插件钩子）；
  - **取色器多格式输出**（除 `#RRGGBB` 外支持 `RGB`、`HSL`、`RGBA`、`OKLCH` 与历史取色板）；
  - **文本内色值可视化预览**（复制 `#0D9488`、`rgb(...)`、`hsl(...)` 时自动显示真实色块并支持色系互转，类似 Raycast / Maccy / EcoPaste）。

#### 7. 多模态内容渲染与编辑器深度补强
- **富文本与特殊格式预览缺失**：
  - 缺少 **Markdown 渲染预览**（开发者频繁复制 README / AI 对话回复）；
  - 缺少 **HTML 渲染预览**、**SVG 矢量图预览**、**JSON 可折叠树形视图**、**CSV / TSV / Excel 表格化预览**；
  - 仅捕获 `HTML Format` 与 `Rich Text Format`，不支持 SVG、自定义格式保留或任意二进制剪贴板载荷。
- **编辑器（`ClipEditorDialog`）偏基础**：当前仅是纯等宽 `TextBox`，缺少语法高亮、行号、查找/替换（`Ctrl+F` / `Ctrl+H`）、JSON 校验错误定位与预览分栏（除 LaTeX 外）。
- **开发者文本转换仍有缺口**：缺少高频的 **`snake_case`、`PascalCase`、`kebab-case`、`SCREAMING_SNAKE_CASE`**、**URL 编解码**、**JWT Header/Payload 离线解码检视**、**Unix 时间戳 ↔ 本地日期互转**、**JSON 压缩 / 转义字符串互转**、**HTML 实体编解码**、**按行排序 / 去重 / 统计字数行数**。
- **拖拽与批处理增强**：
  - 不支持将外部文本/图片/文件**拖入 NetClip** 直接创建剪辑；不支持从 `QuickPasteWindow` 拖出；
  - 工作台批量操作缺少：**自定义合并分隔符**（逗号/空格/自定义模板）、**批量置顶/取消置顶**、**批量防清理**、**批量发送至局域网**、**`Shift+Click` 范围连选**与 **`Ctrl+A` 全选快捷键**。

#### 8. QuickPaste 与 Workbench 功能不对称缺口

| 能力 | Workbench（工作台） | QuickPaste（快捷弹窗） | 建议补齐方向 |
| :--- | :---: | :---: | :--- |
| `Text` / `Link` / `LaTeX` 格式筛选胶囊 | ✅ | ❌（仅 5 枚：`All/Pinned/Code/Image/Files`） | 同步补齐或支持自定义常用胶囊 |
| `Aa` 快速排版浮层 | ❌ | ✅ | 视需要同步或提供字号状态指示 |
| `Ctrl+F` 聚焦搜索框 | ✅ | ❌ | 补齐 `QuickPasteWindow` 快捷键 |
| `Esc` 清空搜索 / 最小化隐藏 | ❌ | ✅ | 为 `MainWindow` 补齐分层 `Esc` |
| `Ctrl+1..9` 快捷直贴 | ❌ | ✅ | 可选支持或在帮助文档明确区分 |
| 多选与 `Ctrl+M` 合并粘贴 | ✅ | ❌（无复选框，仅贴 1 条） | 支持 `Ctrl+Click` 多选或隐藏无效提示 |
| 悬停气泡完整预览 | ❌ | ✅ | 统一受 `HoverBubblePreviewEnabled` 控制 |
| 右键“仅复制（不自动粘贴）” | ❌ | ❌ | 双窗右键菜单补齐「仅写入剪贴板」 |

---

### 3.3 同步、云端与跨设备生态缺失

1. **局域网同步 3.0 的业务边界限制**（`LanSyncService.cs`）：
   - **不支持 `Files`（`CF_HDROP`）局域网文件互传**：发送与接收端均显式以 `UNSUPPORTED_TYPE` 拒绝（局域网小文件/截图附件互传是非常自然的延伸需求）。
   - **仅同步“新增推送”，不同步状态变更**：文本编辑、删除、置顶、别名、分组、自动规则、单条热键均不会在设备间同步。
   - **无断线重连双向增量补齐（Sync Catch-up）**：离线重试队列仅存在内存中（单节点最多 3 条、15 分钟过期，重启即丢），设备休眠或出差回来后无法拉取错过的历史。
   - **发现与配对安全可进一步加强**：UDP 发现包 `NETCLIP_HERE_V1|...` 明文广播设备名、端口、OS 与持久 `LocalDeviceId`；`NC2-` 短配对码内含明文 PSK 且无时效限制（可升级为一次性短码 / 局域网二维码配对 / SPAKE2 零知识口令协商）。
   - **`LanPreferredBindHost` 未实际生效**：TCP/UDP 仍绑定 `0.0.0.0`，多网卡/公共 Wi-Fi 场景下无法真正将监听隔离至指定内网网卡（如仅 Tailscale/公司内网网卡）。
2. **跨网与云端端到端加密同步完全缺失**：
   - 无 **WebDAV / S3 兼容对象存储（R2/MinIO/OSS）/ 自托管中继 / Git 私有仓库** 的端到端加密（E2EE）跨网同步能力，用户离开同一局域网（如居家 ↔ 公司电脑）无法同步剪贴板与分组。
3. **无移动端伴侣与跨端接力**：
   - 缺少 iOS / Android 伴侣端、局域网轻量 Web 接收/发送页（扫码互传文本与图片）或命令行 CLI 工具（如 `netclip copy` / `netclip paste` / `netclip search`）供脚本与终端管道集成。
4. **插件与自动化扩展机制缺失**：
   - 尚无脚本/命令钩子（如 CopyQ 式自定义命令、PowerShell/Python 转换管道）或第三方集成扩展点（如 PowerToys Run / Flow Launcher / Listary 检索插件）。

---

### 3.4 安全、隐私与底层平台能力缺口

1. **数据库与本地图片缺少静态加密（Encryption at Rest）**：
   - `netclip.db` 与 `images/*.png` 均以标准明文 SQLite / PNG 落盘；当前 DPAPI 仅加密 `app_settings` 中的 7 个密钥和 `sync_peers.shared_key`。本机任意同用户进程或磁盘备份均可直接读取全部历史记录（含曾复制的凭据片段、业务代码、截图）。
   - **缺失能力**：可选 **SQLCipher 数据库加密** + 图片落盘加密、主密码/Windows Hello 生物识别解锁、隐私锁屏与「敏感条目阅后即焚 / 自动超时擦除（如 60 秒后从历史和系统剪贴板双清除）」。
2. **便携/换机场景 DPAPI 密钥不可迁移**：
   - `WindowsDpapiSecretProtector` 绑定 `CurrentUser` 与本机凭证，U 盘便携模式跨机器使用或重装系统后，LAN PSK 与 3 家云端 OCR 密钥全部解密失败并清空，缺乏基于用户口令的加密配置导出/便携密钥保险箱选项。
3. **WinRT 离线 OCR 架构短板**（`WindowsMediaOcrService.cs`）：
   - 当前通过写 `%TEMP%` 临时 PNG 并每次冷启动 **`powershell.exe -ExecutionPolicy Bypass -EncodedCommand ...`** 间接反射调用 `Windows.Media.Ocr`。
   - 缺陷：存在冷启动延迟与临时明文图片落盘；**硬编码 12 秒超时**忽略设置页的 `OcrRequestTimeoutSeconds`；在企业 **AppLocker / WDAC / PowerShell Constrained Language Mode** 环境下可能直接失效。建议引入 `Microsoft.Windows.SDK.NET.Ref`（TFM `net10.0-windows10.0.19041.0`）或独立轻量 CsWinRT 原生调用替代 PowerShell 子进程。
4. **Win32 底层体验边角缺口**：
   - **光标跟随缺少 UI Automation（`TextPattern`）回退**：`WindowsForegroundWindowService` 使用 `GetGUIThreadInfo` + MSAA `OBJID_CARET`，在部分不暴露旧版 MSAA 光标的现代 Chromium / WebView2 / WPF / Electron 编辑器中定位可能回退到窗口中心或鼠标处。
   - **>4K 图片写回缺失 `CF_DIB` 兼容**：`SkiaLatexRenderer.ConvertPngToDib` 拒绝超过 `3840×2160` 的图片，而网关允许捕获高达 `16384×16384` 的 PNG，导致超高清长截图写回时只写 `"PNG"`，旧版 Win32 应用（如画图/老 Office）无法粘贴。
   - **URL 预览硬编码 `UseProxy = false`**：虽然有利于防 SSRF，但在依赖系统/企业 HTTP 代理的网络环境下 L2 预览会全部失败，缺少受控的系统代理可选开关。
   - **备份导出与导入完整性缺口**：
     - 纯 JSON 导出/导入会丢失全部图片（`ImagePath` 置空）；
     - `Ditto.db` 导入仅支持文本/HTML/RTF/分组，**不支持导入 Ditto 的图片、`CF_HDROP` 文件、单条热键与 `QuickPasteText` 别名**，且扁平化嵌套分组；
     - 在线目录迁移未同步迁移 URL 预览缓存图片。
5. **跨平台（macOS / Linux）与 Windows ARM64 实质缺失**：
   - 虽然基于 Avalonia 12 构建，但 `NetClip.Platform.Windows` 是唯一平台实现。非 Windows 平台退回 `CrossPlatformFallbacks` 后：**无全局热键、无自动粘贴、无来源应用识别、无隐私格式排除、无 HTML/RTF 富文本、无开机自启、无离线 OCR**，且 **`NullSecretProtector` 会将 LAN PSK 与全部 6 个云端 OCR 密钥以明文存入 SQLite**。
   - CI 与 Release 仅针对 `win-x64`，尚未提供 **`win-arm64`**（Surface Copilot+ PC / Snapdragon X 设备）、macOS 或 Linux 构建产物。

---

### 3.5 分发、运维、国际化、无障碍与工程化短板

1. **缺失 Authenticode 代码签名**：
   - `NetClip.exe` 与 `NetClip-Setup-win-x64.exe` 均未做数字签名（`NetClip.iss` 无 `SignTool`、Release 流水线无签名步骤）。用户下载运行会触发 Windows Defender SmartScreen 拦截；同时应用内更新只能校验 `SHA-256` 和 `MZ` 头，无法执行 `WinVerifyTrust` 签名链验证。
2. **自动更新与分发体验短板**（`GitHubUpdateCheckService.cs`、`release.yml`）：
   - **便携版无原地自动更新**（仅提示跳转浏览器），且发布的便携 `.zip` 未附带 `portable.flag`（解压直接运行默认仍写入 `%LocalAppData%`）；
   - 无增量差量更新（每次更新需重新下载完整自包含安装包）、无 Beta/Pre-release 更新通道切换、无国内加速镜像或 Winget / Scoop / Chocolatey 包管理器官方清单；
   - `CompareSemVer` 按字典序比较预发布后缀（导致 `beta.10 < beta.2`），不符合 SemVer 2.0 规范。
3. **国际化覆盖与英文模式细节**：
   - 仅支持 `zh-CN` 与 `en-US`（缺少繁体中文、日语、韩语等常见桌面语言）；
   - `FontCatalogService.cs:265-296` 与 `AppSettings.DefaultUiFontFamily` 中硬编码了带中文括号的字体名称（如 `"Microsoft YaHei UI (微软雅黑 UI)"`），在纯英文界面下会泄露中文文本。
4. **无障碍（Accessibility）与读屏体验仍有缺口**：
   - 7 个设置页签已达到极高无障碍水准（191 处 `AutomationProperties.Name`），但自定义控件 `LatexFormulaView.axaml`、`UrlPreviewCard.axaml` 为 **0 标注**；`WorkbenchView`（9 处缺口）、`ClipEditorDialog`（5 处）、`LanPeerPairingDialog`（5 处）、`OnboardingWindow`（3 处）、`QuickPasteWindow`（2 处）仍有架构棘轮记录的 **24 处未收口缺口**；
   - 全应用缺少 `LiveRegion` 动态播报（Toast 提示、5 秒撤销条、OCR 完成状态）与 Windows 高对比度主题专项适配。
5. **诊断日志刷新窗口与隐私微项**：
   - `NetClipLoggingRuntime.Flush()` 未在运行期真正刷空异步 Serilog 队列，立即导出诊断包可能遗漏最后 2 秒内的日志；诊断包 `settings-redacted.json` 仍保留了 `LanPreferredBindHost`、`LanDeviceName` 与窗口坐标。
6. **存量工程技术债棘轮**（源自 `CodeStyleAndHygieneRulesTests.cs`）：
   - 39 个文件存在历史空 `catch` 块；11 个核心文件超过 1,000 行（如 `MainWindowViewModel.cs` 残留大量旧单窗体死代码）；4 个文件仍有 26 处未迁移至 `[LoggerMessage]` 的直调日志；`NetClip.Benchmarks` 在 CI 中仅做编译检查，尚未接入自动性能回归基准监控。

---

## 四、文档与代码实现不一致核对表

审计过程中发现 `README.md` 与 `README.zh-CN.md` 存在 **9 处与当前源码事实不符**之处，建议同步修正以维护文档可信度：

| # | 文档位置 | 文档当前描述 | 当前代码真实实现 |
| :---: | :--- | :--- | :--- |
| 1 | `README*.md:72,75,113` | “6 页全局设置中心 / 6-Tab Settings Center” | 实际为 **7 页签**（新增第 7 页 `SettingsOcrTabView` OCR 引擎设置） |
| 2 | `README*.md:36,62,108,123` | 宣称“全链路零云端本地隐私”且仅提及 WinRT 离线 OCR | 已集成 **百度/腾讯/阿里云 3 家云端 OCR**；且 L2 URL 预览（`OnSelect`）与启动检查 GitHub 更新默认开启 |
| 3 | `README*.md:116` | 声称支持 `PascalCase` / `snake_case`（中文版“驼峰/蛇形命名”） | `SpecialPasteTransform` 仅含 `CamelCase`，**不含 `PascalCase` 或 `snake_case`** |
| 4 | `README*.md:175` | 快捷键表声称搜索支持 `app:code` 前缀 | `QueryPrefixParser.cs` **仅解析 `type:` 与 `/regex/`**，全库无 `app:` 解析逻辑 |
| 5 | `README*.md:170` | 快捷粘贴默认热键写为 `Ctrl + ~ / Alt + V` | `NetClip` 与 `Ditto` 预设默认值均为 **`Ctrl + ~`**，`Alt + V` 并非默认热键 |
| 6 | `README*.md:58,107` | LaTeX 导出倍率描述为 `1x/2x/3x PNG` | 实际支持 **`1x / 2x / 3x / 4x`** 四档 DPI 倍率 |
| 7 | `README.md:106`（英文版） | 描述 Diff 为 `side-by-side Unified Diff` | `WorkbenchView.axaml` 实际渲染为**单栏行内 Unified Diff** |
| 8 | `README*.md:175-178` | `Ctrl+F`、`Esc`、`Ctrl+M` 未区分窗口适用范围，且遗漏多组已实现快捷键 | `Ctrl+F` 仅工作台有效；`Esc` 仅快捷弹窗有效；`Ctrl+M` 在快捷弹窗无多选；遗漏 `Ctrl+Shift+V`/`P`、`F3`、`Alt+R/C/T`、`Ctrl+K`、`Ctrl+1..7` 等 |
| 9 | `README*.md:204-207` | 项目架构树遗漏 `tests/NetClip.Tests.E2E/` | 仓库已包含完整的 FlaUI UIA3 桌面 E2E 测试工程与 Page Objects |

---

## 五、优先级演进建议路线图

结合投入产出比、架构健康度与用户体感，建议按四个阶段推进补齐：

### 阶段一（P0 — 断链收口、存量 Bug 修复与文档对齐，1–2 周）
- **修复跨窗与交互断链**：
  - 将 `SequentialPasteQueue` 提升为 DI 单例服务，消除工作台与快捷弹窗的队列分裂，并在两窗补齐队列预览/出队/清空按钮；
  - 修复工作台多选拖拽归组（读取 `IsChecked`）与右键「移动到分组」目标错位；
  - 为 `ClipEditorDialog` 单条热键补齐冲突校验与 `GlobalHotkeyOrchestrator` 失败反馈；
  - 在「设置 → 存储」恢复备份中开放 `Ditto.db` 导入，并在工作台/设置中提供重新打开引导页与关于页的入口；
  - 持久化工作台窗口几何坐标（`SavedWorkbench*`），将 `LanPreferredBindHost` 真正接入 `LanSyncService` 监听绑定，清理或真正实现 `AutoCompressLargeImages`、`TrayBadgeAndSoundEnabled` 与 `MainWindowViewModel.cs` 旧单窗体死代码。
- **同步修正 `README.md` / `README.zh-CN.md`** 全部 9 处失步点，并修复英文模式字体名称中文泄露与 `CompareSemVer` 预发布排序。

### 阶段二（P1 — 高频生产力核心能力跃升，3–4 周）
- **OCR 持久化与全文可检索**：Schema v12 为 `clipboard_entries` 与 FTS5 新增 `ocr_text` 列；提供可选的截图后台自动 OCR、云端失败自动回退离线 OCR，以及离线 WinRT 语言选择；同时将 `WindowsMediaOcrService` 从 `powershell.exe` 子进程重构为原生 CsWinRT API 调用。
- **检索、筛选与标签升级**：
  - 扩展 `QueryPrefixParser` 支持 `app:`、`group:`、`pinned:`、`before:`/`after:`、`-排除词`，并将工作台高级筛选栏与通配符模式切换重新接入 Fluent v2 UI；
  - 引入**持久化回收站（软删除 + 7 天自动清理）**，让单条删除与清空非置顶均可安全恢复；
  - 引入**多标签系统（Tags）**、分组图标/颜色自定义与置顶列表拖拽排序。
- **开发者体验补齐**：
  - 接线 **Copy Buffers 1–3** 快捷槽位与热键（或明确下线清理）；
  - 补齐 `snake_case` / `PascalCase` / `kebab-case` / URL 编解码 / JWT 解析 / 时间戳互转 / 行排序去重等转换；
  - 检视器增加 **HTML/RTF 原始源码与渲染预览、Markdown 预览、色值色块预览（`#HEX`/`RGB`/`HSL`）**；
  - 补齐 QuickPaste 与 Workbench 的快捷键/筛选对称性及右键「仅复制」「资源管理器定位」「合并分隔符选择」。

### 阶段三（P2 — 视觉编辑、片段库、安全加固与分发成熟化，4–6 周）
- **图片轻编辑工具**：灯箱/检视器内嵌裁剪、矩形/箭头/文字标注、敏感信息马赛克打码、JPEG/WebP 导出与 Base64 Data URI 复制。
- **独立 Snippet 片段库**：支持分类管理、占位符可视化插入、交互式变量填充（`{{input:...}}`）与可选的全局缩写自动展开。
- **数据安全升级**：可选 SQLCipher 数据库加密 + 图片落盘加密、主密码/Windows Hello 解锁、敏感条目定时自动擦除（阅后即焚）及加密便携配置导出。
- **分发与工程升级**：引入代码签名（如 SignPath 开源免费证书 / EV 证书）与自动更新 `WinVerifyTrust` 校验；补齐便携版原地自动更新、Winget/Scoop 清单、`win-arm64` 构建，并逐步清零 24 处非设置页无障碍缺口与历史空 `catch` 棘轮。

### 阶段四（P3 — 跨设备同步生态与跨平台演进，长期规划）
- **局域网同步 4.0**：支持小文件/目录受控加密传输、编辑/删除/置顶/分组状态同步与基于游标的断线增量双向补齐；升级配对方式（一次性二维码 / SPAKE2）并隐藏发现包敏感元数据。
- **端到端加密云同步（BYOS）**：支持用户自备 WebDAV / S3 (R2/MinIO/OSS) / Git 仓库进行零知识 E2EE 跨网同步。
- **跨平台与开放生态**：补齐 macOS / Linux 原生剪贴板、全局热键、安全密钥存储（Keychain / libsecret）与原生粘贴实现；提供轻量 CLI 工具与局域网 Web 扫码互传页（覆盖手机端互传需求）。
