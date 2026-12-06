<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="src/NetClip.App/Assets/netclip-logo-dark.svg" />
  <source media="(prefers-color-scheme: light)" srcset="src/NetClip.App/Assets/netclip-logo.svg" />
  <img src="src/NetClip.App/Assets/netclip-logo.svg" alt="NetClip Logo" width="112" />
</picture>

# NetClip

**面向 Windows 10/11 开发者打造的本地优先、键盘驱动、端到端加密剪贴板工作台。**

[![CI](https://github.com/lyxlucky/netclip/actions/workflows/ci.yml/badge.svg)](https://github.com/lyxlucky/netclip/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/lyxlucky/netclip?color=0D9488&label=Release)](https://github.com/lyxlucky/netclip/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-0D9488.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4.svg)](https://dotnet.microsoft.com/)
[![Avalonia 12](https://img.shields.io/badge/Avalonia-12.1-0D9488.svg)](https://avaloniaui.net/)
[![Platform](https://img.shields.io/badge/Windows-10%20%7C%2011%20x64-0078D6.svg)](https://github.com/lyxlucky/netclip/releases)

[English](README.md) &nbsp;|&nbsp; **简体中文**

[界面预览](#界面预览) · [核心特性](#核心特性) · [安装与自动更新](#安装与自动更新) · [实测性能基准](#实测性能基准) · [常用快捷键](#常用快捷键) · [开发、测试与打包](#开发测试与打包)

<br />

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="assets/screenshots/workbench-dark-latex.png" />
  <source media="(prefers-color-scheme: light)" srcset="assets/screenshots/workbench-light.png" />
  <img src="assets/screenshots/workbench-light.png" alt="NetClip 工作台界面预览" width="960" />
</picture>

</div>

---

**NetClip** 是一款基于 **Avalonia 12 + .NET 10 + SQLite WAL/FTS5** 构建的高性能 Windows 桌面剪贴板管理器与开发者工作台。全链路坚持零云端本地隐私，提供毫秒级键盘流工作体验、多模态检视器（代码、离线 LaTeX 公式、隐私优先双层 URL 预览、WinRT 离线 OCR 截图、文件列表）以及基于 **ECDHE-PSK + AES-256-GCM** 的局域网端到端加密同步。

---

## 界面预览

<table>
  <tr>
    <td width="50%" valign="top">
      <a href="assets/screenshots/workbench-light.png">
        <img src="assets/screenshots/workbench-light.png" alt="NetClip 浅色 Fluent 三栏工作台" width="100%" />
      </a>
      <br />
      <strong>三栏桌面工作台（Light Fluent）</strong><br />
      <sub>左侧智能视图与拖拽分组、中间无限滚动时间线、右侧零依赖语法高亮与 Hex/原始格式检视器，左下角实时呈现局域网加密同步节点状态。</sub>
    </td>
    <td width="50%" valign="top">
      <a href="assets/screenshots/workbench-dark-latex.png">
        <img src="assets/screenshots/workbench-dark-latex.png" alt="NetClip 深色工作台与离线 Skia LaTeX 数学公式渲染" width="100%" />
      </a>
      <br />
      <strong>深色模式 & 离线 LaTeX 数学公式检视器</strong><br />
      <sub>基于 <code>CSharpMath.Rendering</code> + <code>SkiaSharp 3</code> + 嵌入 Latin Modern Math 字体 100% 离线渲染，自适应深浅前景色并支持 1x/2x/3x 高清 PNG 与 <code>CF_DIB</code> 一键复制。</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <a href="assets/screenshots/quick-paste.png">
        <img src="assets/screenshots/quick-paste.png" alt="NetClip 快捷粘贴弹窗" width="100%" />
      </a>
      <br />
      <strong>光标跟随快捷粘贴（<code>Ctrl + ~</code>）</strong><br />
      <sub>全局热键呼出并精准跟随输入光标，内置 <code>Ctrl+1..9</code> 数字直贴、正则与语义标签过滤，以及底部实时内容预览。</sub>
    </td>
    <td width="50%" valign="top">
      <a href="assets/screenshots/settings-center.png">
        <img src="assets/screenshots/settings-center.png" alt="NetClip 六页全局设置与自动规则中心" width="100%" />
      </a>
      <br />
      <strong>6 页全局设置与自动规则中心</strong><br />
      <sub>统一管理主题材质、表面透明度、自定义强调色、全局快捷键录制与冲突检测、URL 预览隐私策略、局域网加密配置及数据目录在线迁移。</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <a href="assets/screenshots/tray-popover.png">
        <img src="assets/screenshots/tray-popover.png" alt="NetClip 动态系统托盘弹出面板" width="100%" />
      </a>
      <br />
      <strong>动态系统托盘弹出面板</strong><br />
      <sub>一目了然查看今日/总计统计、最近剪辑一键直贴与纯文本粘贴、局域网在线节点数量，并在检测到新版 GitHub Release 时展示无打扰更新徽章。</sub>
    </td>
    <td width="50%" valign="top">
      <a href="assets/screenshots/about-autoupdate.png">
        <img src="assets/screenshots/about-autoupdate.png" alt="NetClip 关于与 SHA-256 校验应用内自动更新" width="100%" />
      </a>
      <br />
      <strong>关于 & 应用内安全自动更新</strong><br />
      <sub>内置版本检查、HTTPS GitHub 域名/重定向白名单、<code>SHA256SUMS.txt</code> 强制哈希校验、PE 文件头校验，以及 Inno Setup 无感覆盖升级重启。</sub>
    </td>
  </tr>
</table>

---

## 核心特性

### 1. Windows 11 Fluent v2 多窗口工作流
- **快捷粘贴弹窗（QuickPaste）**：全局热键呼出，支持 **Win32 `GetGUIThreadInfo` + MSAA `OBJID_CARET`** 精准光标跟随（适配 VS Code / Chrome / Edge / Electron / Office / 终端）、多屏 DPI（`PerMonitorV2`）与坐标记忆；内置 `Ctrl+1..9` 数字直贴、正则/大小写/置顶过滤与实时预览。
- **三栏桌面工作台（Workbench）**：左侧智能分类与自定义分组（支持拖拽归类、重命名、右键菜单），中间虚拟化无限滚动剪辑流，右侧多模态检视器：
  - **代码 / JSON / SQL / CLI 检视器**：内置零依赖语法高亮、行号、Hex 十六进制、原始格式列表、一键压缩/转义/展开模板与**双剪辑行级差异对比（Diff）**；
  - **离线 LaTeX 数学公式检视器 & 实时编辑器**：基于 **`CSharpMath.Rendering` + `SkiaSharp 3` + 嵌入 Latin Modern Math 字体**，100% 离线高清渲染独立公式（`$...$`、`$$...$$`、`\[...\]`、`\( ... \)`、`\begin{align}...\end{align}` 与高置信度裸公式）及混合正文公式；支持 Light/Dark 双主题自适应着色、1x/2x/3x 高清 PNG / `CF_DIB` 一键复制与另存，并在 `ClipEditorDialog` 内置 250ms 防抖实时分栏公式预览；
  - **隐私优先双层 URL 链接预览器**：
    - **L1 离线结构化拆解**（零网络请求）：即时解析域名/路径/查询参数、IDN 混淆域名告警、敏感参数自动掩码、一键剥离追踪参数复制纯净链接或 Markdown 链接；
    - **L2 按需安全网页富媒体预览**：250ms 选中防抖、6 态状态机、8 层 SSRF/DNS Rebinding/私网 IP/敏感参数/SVG/像素炸弹防线、无状态无 Cookie 256 KB `</head>` 流式抓取与 Skia 重编码安全缩略图缓存；
  - **PNG 截图检视器 & 大图灯箱**：内置 **Windows 10/11 原生 WinRT `Windows.Media.Ocr` 离线中英文识别**、真实可滚动缩放与 `Uniform` 精确坐标像素取色器；
  - **`CF_HDROP` 文件列表检视器**：后台异步路径有效性探测（带 UNC 路径超时保护）、Win/Unix/Quoted 路径一键转换与断链重定位。
- **动态系统托盘面板 & 6 页全局设置中心**：Light Fluent / Dark Mica / 跟随系统主题、表面画刷级半透明（文字 100% 清晰）、自定义强调色、全局与窗口内快捷键录制、冲突检测与**应用内自动更新**。

### 2. 生产力进阶工具
- **23 种特殊粘贴转换**：大小写转换、驼峰/蛇形命名、Trim/去空行/合单行、JSON/SQL 格式化、Base64 安全编解码、Posixify 路径、URL Slug、ASCII 过滤、追加换行、GUID/时间戳生成，以及 **LaTeX 定界符包裹/剥离（`$...$` / `$$...$$` / 去定界符）与 URL 追踪参数一键清理**。
- **动态模板变量（Snippets）**：支持 `{{date}}`、`{{date:yyyy/MM/dd}}`、`{{time}}`、`{{datetime}}`、`{{iso8601}}`、`{{unix}}`、`{{uuid}}`、`{{random:8}}`、`{{clipboard}}`、`{{machine}}`、`{{user}}` 即时展开粘贴。
- **顺序粘贴队列（Sequential Paste Queue）**：多选剪辑一键入队，按 FIFO 顺序逐条粘贴并自动推进队列。
- **剪辑差异对比（Unified Diff）**：一键比对勾选的两条文本剪辑（或当前项与最新剪辑），彩色呈现 `+新增 / -删除` 统计与行级差异。

### 3. 局域网端到端加密同步 3.0（Ditto Friends）
- **ECDHE-PSK 前向安全握手 + AES-256-GCM + PBKDF2-SHA256 (600,000 次迭代) + HKDF 每帧随机盐**：两阶段认证协议（`NC3H` ≤ 4 KB 预认证上限 + O(1) `KeyId` 内存缓存查找），每次会话通过临时 NIST P-256 ECDHE 与 PSK 派生双向独立会话密钥（`C2S`/`S2C`），每帧使用独立 128-bit 随机盐与 96-bit Nonce，内建双向 Challenge 绑定、时间戳窗口 + Nonce 去重防重放、防自反射及未认证大包 OOM/CPU DoS 防护。
- **二进制零膨胀协议（`NC3B` / `NC3P` v3）**：截图 PNG 直接以加密二进制帧传输（消除 33% Base64 膨胀），并行广播带并发限流，并确保曾经从局域网接收的内容在本机重新复制后仍可正常二次广播。
- **多网卡定向子网 UDP 发现 & 短配对码（`NC2-...`）**：自动遍历所有活动 IPv4 网卡定向广播，支持一键复制/粘贴短配对码快速完成设备配对；共享密钥落盘使用 **Windows DPAPI** 加密保护。

### 4. 安全、隐私与高性能持久化
- **原生 Win32 剪贴板网关**：单锁原子化读取 `ExcludeClipboardContentFromMonitorProcessing` / `CanUploadToCloudClipboard` 隐私标记、`GetClipboardSequenceNumber()` 零开销自写回抑制、完整保留 PNG 透明通道与 Office 富文本载荷、UIPI 提权窗口粘贴检测提示。
- **SQLite WAL + FTS5 (Schema v11)**：三元组中文毫秒级检索、统计覆盖索引（`idx_entries_stats_cover`）与在途查询合并、独立 `url_previews` 过期与 LRU 缓存表（不随 `.ncbak` / JSON 备份导出）、流式零 LOH SHA-256 去重、后台有界 LRU 异步位图与 LaTeX 渲染缓存、定时过期清理、**`Ditto.db` 导入**以及带 Zip Slip / Zip Bomb 防护的 **`.ncbak` 备份迁移**。
- **严格 Never-Log 隐私红线**：全链路诊断日志严格脱敏剪贴板正文、LaTeX 源码、URL 路径/查询参数与网页标题（由架构守卫测试强制约束）。

---

## 安装与自动更新

前往 [**GitHub Releases**](https://github.com/lyxlucky/netclip/releases) 下载对应版本：

| 分发产物 | 适用场景 | 自动更新行为 |
| :--- | :--- | :--- |
| **`NetClip-Setup-win-x64.exe`** *（推荐）* | 自包含 **Inno Setup 6** 安装程序，默认**当前用户安装**（`%LocalAppData%\Programs\NetClip`），**免 UAC 提权**；交互式安装亦可按需切换为「为所有用户安装」。 | **完整应用内静默升级**：HTTPS GitHub 域名与重定向白名单 → `SHA256SUMS.txt` 强制校验 → PE 文件头检验 → 优雅释放互斥锁/SQLite/LAN → 静默覆盖升级并自动重启。 |
| **`NetClip-win-x64-self-contained.zip`** | 自包含绿色便携单文件包（内置 .NET 10 运行时，开箱即用）。 | 检测到新版本后提示，点击跳转到 GitHub Releases 下载页。 |
| **`NetClip-win-x64-net10.zip`** | 轻量单文件便携包（约 37 MB，需本机已安装 .NET 10 Desktop Runtime）。 | 检测到新版本后提示，点击跳转到 GitHub Releases 下载页。 |

> **便携模式**：在 `NetClip.exe` 同目录放置一个名为 `portable.flag` 的空文件，即可将数据库、截图、缓存与日志全部保存在程序目录下，不写入 `%LocalAppData%\NetClip`。
>
> **下载完整性校验**：每次发布均附带 `SHA256SUMS.txt`，可在 PowerShell 中运行 `Get-FileHash NetClip-Setup-win-x64.exe -Algorithm SHA256` 核对校验和。

---

## 实测性能基准

在真实硬件环境（**Intel Core i5-12600KF**、Windows 11 x64、**.NET 10 Release**）通过 `BenchmarkDotNet`、10,000 条规模 SQLite WAL/FTS5 压测与真实单文件进程采集所得：

| 负载 / 性能指标 | 实测数据 | 备注说明 |
| :--- | ---: | :--- |
| **大文本流式 SHA-256（~456 KB）** | **215.6 μs** | 托管分配仅 **393 B**（0 Gen0 / 零 LOH 大对象堆分配） |
| **10,000 条库时间线首页分页**（`Limit=100`） | **0.45 ms P50** | P95 仅 0.80 ms，远低于 16.6 ms 帧预算 |
| **10,000 条库中文三元组 FTS5 检索** | **3.80 ms P50** | 12 线程混合并发压测 **0 `SQLITE_BUSY` 错误** |
| **10,000 条库 `GetStatsAsync()`（Schema v11）** | **2.31 ms Mean** | **2.59 ms P99**（统计覆盖索引 + 在途合并，P99 提速 16×） |
| **LAN 3.0 AES-256-GCM（1 MB PNG 载荷）** | **2,717 MB/s** | 硬件 AES-NI 加速；PBKDF2 O(1) 缓存命中 **~1 μs** |
| **离线 Skia LaTeX 渲染（2x DPI，热态）** | **1.81 – 9.81 ms** | 覆盖简单 `$E=mc^2$` 至复杂积分矩阵 + LRU 缓存 |
| **托盘静默热启动（`--minimized`，5k 库）** | **746.8 ms** | 惰性窗口与 ViewModel 初始化 |
| **托盘静默常驻内存（`--minimized`，5k 库）** | **62.7 MB Private** | Working Set 121.6 MB（自包含单文件版） |

---

## 常用快捷键

| 快捷键 | 功能说明 |
| :--- | :--- |
| `Ctrl + ~` / `Alt + V` | 全局呼出快捷粘贴弹窗 *（可在设置中自定义）* |
| `Ctrl + Alt + V` | 全局呼出完整管理工作台 |
| `Ctrl + 1` – `Ctrl + 9` | 快捷粘贴前 9 条剪辑 |
| `Enter` / `Shift + Enter` | 立即粘贴 / 纯文本粘贴 |
| `Space` | 图片大图灯箱与离线 WinRT OCR 预览 |
| `Ctrl + F` | 聚焦搜索框（支持 `/正则/`、`*通配符*`、`type:json`、`type:latex`、`type:url`、`app:code`） |
| `Ctrl + E` / `Ctrl + P` | 编辑剪辑（含 LaTeX 实时分栏预览） / 置顶或取消置顶 |
| `Ctrl + M` / `Ctrl + Z` | 合并粘贴勾选剪辑 / 5 秒内撤销删除 |
| `Ctrl + ,` / `Esc` | 打开全局设置 / 清空搜索或关闭弹窗 |

---

## 项目架构

```text
netclip/
├── Directory.Build.props                # 统一 .NET 10 / Nullable / 确定性构建配置
├── Directory.Packages.props             # 中央包管理（CPM），统一锁定生产与测试依赖版本
├── coverlet.runsettings                 # Coverlet 覆盖率采集过滤规则
├── NetClip.sln
├── assets/
│   └── screenshots/                     # Avalonia + Skia 真实渲染的 README 界面截图
├── installer/
│   ├── NetClip.iss                      # Inno Setup 6 安装包脚本（默认当前用户免 UAC，支持静默升级与中英文）
│   └── Languages/ChineseSimplified.isl  # Inno Setup 6 简体中文界面语言文件
├── scripts/
│   ├── build-installer.ps1              # 本地一键构建自包含 Inno Setup 安装包与 SHA256SUMS.txt
│   └── test.ps1                         # 分层测试执行 + Coverlet/ReportGenerator 覆盖率门禁脚本
├── src/
│   ├── NetClip.Core/                    # 领域模型、流式哈希、LaTeX/URL 解析与隐私守卫、语法词法器、模板展开、Diff
│   ├── NetClip.Infrastructure/          # SQLite WAL/FTS5 (v11)、URL 安全预览与缓存、LAN 3.0 加密同步、备份、脱敏日志
│   ├── NetClip.Platform.Windows/        # Win32 原生剪贴板网关、WinRT OCR、MSAA 光标跟随、DPAPI、热键、UWP 识别
│   └── NetClip.App/                     # Avalonia 12 Fluent v2 多窗口 UI、Skia LaTeX 渲染与缓存、6 态 URL 预览卡
├── tests/
│   ├── NetClip.TestKit/                 # 共享测试底座（Workspace Fixture、NSubstitute、FakeTimeProvider、Bogus）
│   ├── NetClip.Tests/                   # xUnit v3 单元、集成、并发压测、CsCheck 模糊测试与 Verify 快照测试
│   ├── NetClip.Tests.Ui/                # Avalonia 12 Headless + Skia 真实渲染、拖拽与键盘交互测试
│   └── NetClip.Tests.Architecture/      # NetArchTest 分层依赖、Never-Log 与工程规范守卫测试
└── benchmarks/
    └── NetClip.Benchmarks/              # BenchmarkDotNet 核心热路径性能与内存分配基准
```

---

## 开发、测试与打包

### 环境要求
- [.NET 10.0 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Windows 10 (1809+) / Windows 11 (x64)
- *（可选，仅构建安装包需要）* [Inno Setup 6](https://jrsoftware.org/isdl.php) — 可通过 `winget install --id JRSoftware.InnoSetup -e` 安装

### 编译与测试

```powershell
# Release 编译（严格警告视为错误）
dotnet build NetClip.sln --configuration Release -p:TreatWarningsAsErrors=true

# 运行全量分层测试（620+ xUnit v3 / Avalonia Headless Skia UI / 架构守卫 / 模糊与快照测试）
dotnet test NetClip.sln --configuration Release --no-build --verbosity normal

# 运行全量测试 + Coverlet/ReportGenerator 覆盖率报告 + CI 门禁校验（总行 ≥ 70%，Core ≥ 85%）
powershell -ExecutionPolicy Bypass -File scripts/test.ps1 -Configuration Release -Coverage -MinLineCoverage 70 -MinCoreCoverage 85

# 本地运行
dotnet run --project src/NetClip.App/NetClip.App.csproj -c Release
```

### 本地单文件打包

```powershell
# 依赖本机 .NET 10 运行时的轻量单文件版（约 37 MB）
dotnet publish src/NetClip.App/NetClip.App.csproj -c Release -r win-x64 `
  --self-contained false `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:DebugType=none -p:DebugSymbols=false `
  -o publish/win-x64

# 完全自包含单文件版（无需目标机器安装 .NET 运行时）
dotnet publish src/NetClip.App/NetClip.App.csproj -c Release -r win-x64 `
  --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:DebugType=none -p:DebugSymbols=false `
  -o publish/win-x64-standalone
```

### 构建 Windows 安装包（Inno Setup 6）

```powershell
# 一键构建自包含版 Inno Setup 安装包（dist/NetClip-Setup-win-x64.exe）并生成 dist/SHA256SUMS.txt
powershell -ExecutionPolicy Bypass -File scripts/build-installer.ps1 -Version 1.0.0
```

- 卸载时自动清理 `HKCU\...\Run\NetClip` 开机自启项，并默认保留 `%LocalAppData%\NetClip` 剪贴板历史数据（交互式卸载会询问是否清除）。
- 推送 `v*` Git Tag 时，[`.github/workflows/release.yml`](.github/workflows/release.yml) 会自动执行测试、编译并发布 `NetClip-Setup-win-x64.exe`、两个便携 `.zip` 及 `SHA256SUMS.txt`。

---

## 本地数据存储

所有剪贴板历史、配置与截图均保存在本地目录（可在设置中在线迁移路径）：

- **SQLite 数据库**：`%LocalAppData%\NetClip\netclip.db`
- **截图存储**：`%LocalAppData%\NetClip\images\`
- **URL 预览缩略图缓存**：`%LocalAppData%\NetClip\cache\url_previews\` *（可在设置中按配额/TTL 清理）*
- **运行日志（Never-Log 脱敏）**：`%LocalAppData%\NetClip\logs\`

---

## 开源协议

本项目基于 [MIT License](LICENSE) 开源。

<div align="center">
<sub>切换语言：<a href="README.md">English</a> · <strong>简体中文</strong></sub>
</div>
