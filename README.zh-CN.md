<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="src/NetClip.App/Assets/netclip-logo-dark.svg" />
  <source media="(prefers-color-scheme: light)" srcset="src/NetClip.App/Assets/netclip-logo.svg" />
  <img src="src/NetClip.App/Assets/netclip-logo.svg" alt="NetClip Logo" width="112" />
</picture>

# NetClip

**一款本地优先的 Windows 剪贴板管理工具——支持即时历史搜索、离线隐私保存与可选局域网多设备同步。**

[![CI](https://github.com/lyxlucky/netclip/actions/workflows/ci.yml/badge.svg)](https://github.com/lyxlucky/netclip/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/lyxlucky/netclip?color=0D9488&label=Release)](https://github.com/lyxlucky/netclip/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-0D9488.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Windows-10%20%7C%2011%20x64-0078D6.svg)](https://github.com/lyxlucky/netclip/releases)

[English](README.md) &nbsp;|&nbsp; **简体中文**

[界面预览](#界面预览) · [核心功能](#核心功能) · [安装与更新](#安装与更新) · [常用快捷键](#常用快捷键) · [项目架构与性能基准](#项目架构) · [开发、测试与打包](#开发测试与打包)

<br />

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="assets/screenshots/workbench-dark-latex.png" />
  <source media="(prefers-color-scheme: light)" srcset="assets/screenshots/workbench-light.png" />
  <img src="assets/screenshots/workbench-light.png" alt="NetClip 主窗口界面预览" width="960" />
</picture>

</div>

---

**NetClip** 是一款轻量、本地优先的 Windows 10 / 11 剪贴板管理工具。你平时复制的文本、截图、网页链接、文件列表与数学公式全部保存在本机，随时搜索、查看详情并一键粘贴；如果在多台电脑之间协作，还可以按需开启同一局域网内的加密同步，无需注册云端账号。

---

## 界面预览

<table>
  <tr>
    <td width="50%" valign="top">
      <a href="assets/screenshots/workbench-light.png">
        <img src="assets/screenshots/workbench-light.png" alt="NetClip 主窗口浅色主题" width="100%" />
      </a>
      <br />
      <strong>主窗口（浅色主题）</strong><br />
      <sub>左侧智能分类与拖拽分组、中间完整剪贴记录时间线、右侧清晰的详情预览，左下角实时显示局域网设备同步状态。</sub>
    </td>
    <td width="50%" valign="top">
      <a href="assets/screenshots/workbench-dark-latex.png">
        <img src="assets/screenshots/workbench-dark-latex.png" alt="NetClip 深色主题与离线数学公式预览" width="100%" />
      </a>
      <br />
      <strong>深色主题与离线数学公式预览</strong><br />
      <sub>无需联网即可清晰渲染数学公式，自动适配深浅主题配色，支持一键复制或保存为高清公式图片。</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <a href="assets/screenshots/quick-paste.png">
        <img src="assets/screenshots/quick-paste.png" alt="NetClip 快捷粘贴窗口" width="100%" />
      </a>
      <br />
      <strong>光标旁快捷粘贴（<code>Ctrl + ~</code>）</strong><br />
      <sub>在任意应用中按下快捷键即可在输入位置旁即时呼出，支持 <code>Ctrl+1..9</code> 数字直贴、快速筛选与底部实时预览。</sub>
    </td>
    <td width="50%" valign="top">
      <a href="assets/screenshots/settings-center.png">
        <img src="assets/screenshots/settings-center.png" alt="NetClip 设置中心与自动分类规则" width="100%" />
      </a>
      <br />
      <strong>设置中心与自动分类规则</strong><br />
      <sub>集中管理深色 / 浅色 / 跟随系统主题、窗口材质（柔和透明 / 磨砂透明 / 纯色）、快捷键、网页链接预览、局域网设备同步与本地历史路径。</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <a href="assets/screenshots/tray-popover.png">
        <img src="assets/screenshots/tray-popover.png" alt="NetClip 系统托盘快捷菜单" width="100%" />
      </a>
      <br />
      <strong>系统托盘快捷菜单</strong><br />
      <sub>快速查看今日统计、一键粘贴最近剪贴记录或纯文本、查看在线局域网设备数量、随时暂停自动记录，并在有新版本时温和提示。</sub>
    </td>
    <td width="50%" valign="top">
      <a href="assets/screenshots/about-autoupdate.png">
        <img src="assets/screenshots/about-autoupdate.png" alt="NetClip 关于与应用内自动更新" width="100%" />
      </a>
      <br />
      <strong>关于与应用内自动更新</strong><br />
      <sub>自动检查新版本、校验安装包完整性，一键完成下载、升级与自动重启。</sub>
    </td>
  </tr>
</table>

---

## 核心功能

### 1. 随时呼出的快捷粘贴与清晰主窗口
- **快捷粘贴（`Ctrl + ~`）**：在任意 Windows 应用（浏览器、办公文档、聊天软件或编辑器）中按下快捷键，立即在输入光标旁呼出最近剪贴记录，完美适配多显示器缩放。支持 `Ctrl+1..9` 一键直贴、按类型或置顶筛选，以及粘贴前快速预览。
- **主窗口（`Ctrl + Alt + V`）**：左侧提供智能分类与拖拽自定义分组，中间流畅浏览全部剪贴记录，右侧提供针对不同内容的**详情预览**：
  - **文本与代码**：支持语法高亮、一键纯文本粘贴、常用文本整理以及两条记录对比；进阶开发者还可按需展开原始格式与模板工具。
  - **图片与截图**：支持大图缩放查看、像素取色，以及内置**图片识字（提取文字）**——支持 Windows 本地免费离线识字，也可按需配置高精度在线服务。
  - **网页链接**：按需展示网页标题与封面摘要、自动识别并一键移除追踪参数复制纯净链接，同时保护含敏感参数或内网地址的隐私安全。
  - **数学公式**：完全离线高清渲染数学公式，自动适配深浅主题，一键复制或保存为清晰图片，编辑时支持实时分栏预览。
  - **文件列表**：自动检查文件是否仍在原路径，支持快速打开所在文件夹、转换常用路径格式，以及一键重新定位已移动的文件。

### 2. 日常整理与高效粘贴工具
- **置顶与永不自动清理**：将常用剪贴记录**置顶**到列表顶部，或开启**永不自动清理**，防止重要内容被自动过期或数量上限清除。
- **快捷暂存位（1–9）**：把高频复用的固定文案、邮箱或网址存入 1–9 号专属暂存位，一键随时呼出粘贴。
- **特殊粘贴与顺序粘贴**：支持纯文本粘贴、去除空行、合并为单行、大小写转换、清理网页链接追踪参数、插入当前日期时间，以及将多条记录加入顺序粘贴队列逐条粘贴；代码格式化、编解码、动态模板等开发向功能收纳在「开发者工具」子菜单中，既顺手又不打扰日常使用。
- **自动分类规则**：首次使用即预设贴近日常办公的示例分组（如**常用链接**、**日常文案**、**工作资料**），并可按需自定义自动归类规则。

### 3. 局域网多设备同步（可选）
- **无需云端账号**：在同一个局域网内的多台 Windows 电脑之间直接共享文本与图片剪贴记录，数据不经过第三方服务器。
- **轻松完成配对**：直接点选局域网内自动发现的**局域网设备**，或粘贴配对码一键填入连接信息。
- **同步密码全程加密**：使用你设定的**同步密码**加密传输剪贴内容，支持为每台设备独立设置同步方向，随时**测试连接**与**检测在线状态**。

### 4. 隐私保护、本地历史与个性外观
- **本地优先存储**：所有剪贴记录、图片与偏好设置均保存在本机**本地历史**中，随时可**整理存储空间**、备份恢复数据，或从 Ditto 导入原有历史。
- **透明可控的自动记录**：随时一键暂停或恢复**自动记录**（状态清晰显示为「记录中 / 已暂停」），并默认自动跳过 1Password、KeePassXC、Bitwarden 等常见密码管理器复制的敏感内容。
- **随心定制外观**：支持**深色 / 浅色 / 跟随系统**主题、**柔和透明 / 磨砂透明 / 纯色**窗口材质、自定义强调色，以及字体、字号与行密度调节。

---

## 安装与更新

前往 [**GitHub Releases**](https://github.com/lyxlucky/netclip/releases) 下载对应版本：

| 版本选择 | 适用场景 | 更新方式 |
| :--- | :--- | :--- |
| **`NetClip-Setup-win-x64.exe`** *（推荐）* | 标准 Windows 安装版。默认仅为当前用户安装，无需管理员权限；安装向导中也支持按需切换为「为所有用户安装」。 | **应用内一键自动更新**：自动检查新版本、校验安装包完整性，并在一键升级后自动重启。 |
| **`NetClip-win-x64-self-contained.zip`** | 绿色便携版，解压即用，无需安装任何额外运行环境。 | 检测到新版本后给出提示，点击即可前往下载页获取新版。 |
| **`NetClip-win-x64-net10.zip`** | 轻量便携版（约 37 MB），适合电脑上已安装 .NET 10 运行环境的用户。 | 检测到新版本后给出提示，点击即可前往下载页获取新版。 |

> **便携模式**：如果希望将所有本地历史和设置直接保存在程序文件夹内，请展开下方[技术规格说明](#实测性能基准与技术规格)查看配置方式。

---

## 常用快捷键

| 快捷键 | 功能说明 |
| :--- | :--- |
| `Ctrl + ~` / `Alt + V` | 在任意应用中呼出快捷粘贴 *（可在设置中自定义）* |
| `Ctrl + Alt + V` | 打开主窗口 |
| `Ctrl + 1` – `Ctrl + 9` | 快速粘贴前 9 条剪贴记录 |
| `Enter` / `Shift + Enter` | 立即粘贴 / 纯文本粘贴 |
| `Space` | 打开图片大图预览与提取文字 |
| `Ctrl + F` | 聚焦搜索框，按内容、来源应用或类型即时筛选 |
| `Ctrl + E` / `Ctrl + P` | 编辑剪贴记录 / 置顶或取消置顶 |
| `Ctrl + M` / `Ctrl + Z` | 合并粘贴所选记录 / 5 秒内撤销删除 |
| `Ctrl + ,` / `Esc` | 打开设置 / 清空搜索或关闭窗口 |

---

## 项目架构

*以下章节面向开源贡献者、安全审计人员与需要从源码编译的开发者。*

```text
netclip/
├── Directory.Build.props                # 统一 .NET 10 / Nullable / 确定性构建配置
├── Directory.Packages.props             # 中央包管理（CPM），统一锁定生产与测试依赖版本
├── coverlet.runsettings                 # Coverlet 覆盖率采集过滤规则
├── NetClip.sln
├── assets/
│   └── screenshots/                     # 文档使用的真实渲染界面截图
├── installer/
│   ├── NetClip.iss                      # Inno Setup 6 安装包脚本（默认当前用户，支持应用内升级与中英文）
│   └── Languages/ChineseSimplified.isl  # Inno Setup 6 简体中文界面语言文件
├── scripts/
│   ├── build-installer.ps1              # 本地一键构建自包含 Inno Setup 安装包与 SHA256SUMS.txt
│   └── test.ps1                         # 分层测试执行 + Coverlet/ReportGenerator 覆盖率门禁脚本
├── src/
│   ├── NetClip.Core/                    # 领域模型、错误映射器与展示格式化器、公式/链接解析、语法词法、模板与对比
│   ├── NetClip.Infrastructure/          # SQLite WAL/FTS5 持久化、链接预览缓存、局域网加密同步、备份与脱敏日志
│   ├── NetClip.Platform.Windows/        # Win32 原生剪贴板网关、WinRT OCR、MSAA 光标跟随、DPAPI、热键与 UWP 识别
│   └── NetClip.App/                     # Avalonia 12 多窗口桌面 UI、Skia 数学公式渲染与缓存
├── tests/
│   ├── NetClip.TestKit/                 # 共享测试底座（Workspace Fixture、NSubstitute、FakeTimeProvider、Bogus）
│   ├── NetClip.Tests/                   # xUnit v3 单元、集成、并发压测、CsCheck 模糊测试与 Verify 快照测试
│   ├── NetClip.Tests.Ui/                # Avalonia 12 Headless + Skia 真实渲染、拖拽与键盘交互测试
│   └── NetClip.Tests.Architecture/      # NetArchTest 分层依赖、Never-Log 与工程规范守卫测试
└── benchmarks/
    └── NetClip.Benchmarks/              # BenchmarkDotNet 核心热路径性能与内存分配基准
```

---

## 实测性能基准与技术规格

<details>
<summary><strong>展开查看实测性能基准</strong>（Intel Core i5-12600KF、Windows 11 x64、.NET 10 Release、10,000 条 SQLite WAL/FTS5）</summary>

<br />

| 负载 / 性能指标 | 实测数据 | 备注说明 |
| :--- | ---: | :--- |
| **大文本流式 SHA-256（~456 KB）** | **215.6 μs** | 托管分配仅 **393 B**（0 Gen0 / 零 LOH 大对象堆分配） |
| **10,000 条库时间线首页分页**（`Limit=100`） | **0.45 ms P50** | P95 仅 0.80 ms，远低于 16.6 ms 帧预算 |
| **10,000 条库中文三元组 FTS5 检索** | **3.80 ms P50** | 12 线程混合并发压测 **0 `SQLITE_BUSY` 错误** |
| **10,000 条库 `GetStatsAsync()`** | **2.31 ms Mean** | **2.59 ms P99**（统计覆盖索引 + 在途合并，P99 提速 16×） |
| **LAN 3.0 AES-256-GCM（1 MB PNG 载荷）** | **2,717 MB/s** | 硬件 AES-NI 加速；PBKDF2 O(1) 缓存命中 **~1 μs** |
| **离线 Skia LaTeX 渲染（2x DPI，热态）** | **1.81 – 9.81 ms** | 覆盖简单 `$E=mc^2$` 至复杂积分矩阵 + LRU 缓存 |
| **托盘静默热启动（`--minimized`，5k 库）** | **746.8 ms** | 惰性窗口与 ViewModel 初始化 |
| **托盘静默常驻内存（`--minimized`，5k 库）** | **62.7 MB Private** | Working Set 121.6 MB（自包含单文件版） |

</details>

<details>
<summary><strong>展开查看底层安全、加密协议与存储实现规格</strong></summary>

<br />

- **局域网同步 3.0 协议**：基于临时 NIST P-256 `ECDHE-PSK` 前向安全握手（`NC3H` ≤ 4 KB 预认证上限）+ `AES-256-GCM` + `PBKDF2-SHA256`（600,000 次迭代），每次会话派生独立双向密钥（`C2S`/`S2C`），每帧使用独立 128-bit HKDF 随机盐与 96-bit Nonce，内置时间戳窗口 + Nonce 去重防重放、零 Base64 二进制分帧（`NC3B`/`NC3P`）、多网卡定向子网 UDP 发现，以及 Windows DPAPI 本地凭据加密。
- **原生 Win32 剪贴板与光标集成**：单锁原子化读取 `ExcludeClipboardContentFromMonitorProcessing` / `CanUploadToCloudClipboard` 隐私标记、`GetClipboardSequenceNumber()` 零开销自写回抑制、无损保留 PNG 透明通道与 Office 富文本格式、UIPI 提权窗口粘贴提示，以及 `GetGUIThreadInfo` + MSAA `OBJID_CARET` 多屏 `PerMonitorV2` DPI 光标跟随。
- **网页链接预览安全防线**：本地结构化解析 + 按需无状态无 Cookie 256 KB `</head>` 流式抓取，内置 8 层 SSRF、DNS Rebinding、私网 IP、敏感参数、SVG 与像素炸弹防线，缩略图经 Skia 重编码缓存。
- **离线公式渲染与文字识别**：离线数学公式基于 `CSharpMath.Rendering` + `SkiaSharp 3` + 嵌入 Latin Modern Math 字体渲染（支持 1x/2x/3x PNG 与 `CF_DIB`）；离线识字基于 Windows 原生 WinRT `Windows.Media.Ocr`，并支持按需配置云端识字引擎。
- **持久化与 Never-Log 隐私红线**：SQLite WAL + FTS5 三元组中文全文索引、独立 `url_previews` TTL/LRU 缓存表、防 Zip Slip / Zip Bomb 的 `.ncbak` 备份归档，以及架构守卫强制约束的 Never-Log 脱敏规则（剪贴正文、公式源码、链接路径/参数与网页标题绝不写入日志）。
- **便携标记与发布包校验**：在 `NetClip.exe` 同目录放置名为 `portable.flag` 的空文件即可启用便携数据目录。每次发布均附带 `SHA256SUMS.txt`（可在 PowerShell 运行 `Get-FileHash NetClip-Setup-win-x64.exe -Algorithm SHA256` 校验）；应用内自动更新强制校验 HTTPS GitHub 域名/重定向白名单、SHA-256 摘要与 PE 文件头。

</details>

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

# 运行全量分层测试（xUnit v3 / Avalonia Headless Skia UI / 架构守卫 / 模糊与快照测试）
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

- 卸载时自动清理 `HKCU\...\Run\NetClip` 开机自启项，并默认保留 `%LocalAppData%\NetClip` 本地历史数据（交互式卸载会询问是否清除）。
- 推送 `v*` Git Tag 时，[`.github/workflows/release.yml`](.github/workflows/release.yml) 会自动执行测试、编译并发布 `NetClip-Setup-win-x64.exe`、两个便携 `.zip` 及 `SHA256SUMS.txt`。

---

## 本地数据目录

所有剪贴板历史、配置与图片默认保存在本地目录（可在设置中迁移路径）：

- **历史数据文件**：`%LocalAppData%\NetClip\netclip.db`
- **图片存储**：`%LocalAppData%\NetClip\images\`
- **网页链接预览缓存**：`%LocalAppData%\NetClip\cache\url_previews\` *（可在设置中按配额与保留天数清理）*
- **诊断运行日志（Never-Log 脱敏）**：`%LocalAppData%\NetClip\logs\`

---

## 开源协议

本项目基于 [MIT License](LICENSE) 开源。

<div align="center">
<sub>切换语言：<a href="README.md">English</a> · <strong>简体中文</strong></sub>
</div>
