# NetClip

[![CI](https://github.com/lyxlucky/netclip/actions/workflows/ci.yml/badge.svg)](https://github.com/lyxlucky/netclip/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-0D9488.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4.svg)](https://dotnet.microsoft.com/)
[![Avalonia 12](https://img.shields.io/badge/Avalonia-12.1-0D9488.svg)](https://avaloniaui.net/)

**NetClip** 是一款面向 Windows 11 开发者打造的本地优先、键盘驱动、支持局域网端到端加密同步的高性能剪贴板工作台（基于 **Avalonia 12 + .NET 10 + SQLite WAL/FTS5**）。

---

## 核心特性

### 1. Windows 11 Fluent v2 多窗口工作流
- **快捷粘贴弹窗（QuickPaste）**：全局热键呼出，支持 **Win32 `GetGUIThreadInfo` + MSAA `OBJID_CARET`** 精准光标跟随（适配 VS Code / Chrome / Edge / Electron / Office / 终端）、多屏 DPI（`PerMonitorV2`）与坐标记忆；内置数字键直贴、正则/大小写/置顶过滤与缩略图预览。
- **三栏桌面工作台（Workbench）**：左侧智能分类与自定义分组（支持拖拽归类、重命名、右键菜单），中间无限滚动剪辑流，右侧多模态检视器：
  - **代码 / JSON / SQL / CLI 检视器**：内置零依赖语法高亮、行号、Hex 十六进制、原始格式列表、一键压缩/转义/展开模板与**双剪辑行级差异对比（Diff）**；
  - **离线 LaTeX 数学公式检视器 & 实时编辑器**：基于 **`CSharpMath.Rendering` + `SkiaSharp 3` + 嵌入 Latin Modern Math 字体**，100% 离线高清渲染独立公式（`$...$`、`$$...$$`、`\[...\]`、`\( ... \)`、`\begin{align}...\end{align}` 与高置信度裸公式）及混合正文公式；支持 Light/Dark 双主题自适应着色、1x/2x/3x 高清 PNG / `CF_DIB` 一键复制与另存，并在 `ClipEditorDialog` 内置 250ms 防抖实时分栏公式预览；
  - **隐私优先双层 URL 链接预览器**：**L1 离线结构化拆解**（零网络请求即时解析域名/路径/查询参数、IDN 混淆域名告警、敏感参数自动掩码、一键剥离追踪参数复制纯净链接或 Markdown 链接）+ **L2 按需安全网页富媒体预览**（250ms 选中防抖、6 态状态机、8 层 SSRF/DNS Rebinding/私网 IP/敏感参数/SVG/像素炸弹防线、无状态无 Cookie 256 KB `</head>` 流式抓取与 Skia 重编码安全缩略图缓存）；
  - **PNG 截图检视器 & 大图灯箱**：内置 **Windows 10/11 原生 WinRT `Windows.Media.Ocr` 离线中英文识别**、真实可滚动缩放与 `Uniform` 精确坐标像素取色器；
  - **CF_HDROP 文件列表检视器**：后台异步路径有效性探测（带 UNC 路径超时保护）、Win/Unix/Quoted 路径一键转换与断链重定位。
- **动态系统托盘菜单 & 6 页全局设置中心**：Light Fluent / Dark Mica / 跟随系统主题、表面画刷级半透明（文字 100% 清晰）、自定义强调色、全局与窗口内快捷键录制、冲突检测与**应用内自动更新**（启动后台检查、HTTPS/GitHub 域名白名单、SHA-256 强制校验与 Inno Setup 静默覆盖升级重启；便携模式自动降级为打开 GitHub Releases 下载页）。

### 2. 生产力进阶工具
- **23 种特殊粘贴转换**：大小写转换、驼峰命名、Trim/去空行/合单行、JSON/SQL 格式化、Base64 安全编解码、Posixify、URL Slug、ASCII 过滤、追加换行、GUID/时间戳生成，以及 **LaTeX 定界符包裹/剥离（`$...$` / `$$...$$` / 去定界符）与 URL 追踪参数一键清理**。
- **动态模板变量（Snippets）**：支持 `{{date}}`、`{{date:yyyy/MM/dd}}`、`{{time}}`、`{{datetime}}`、`{{iso8601}}`、`{{unix}}`、`{{uuid}}`、`{{random:8}}`、`{{clipboard}}`、`{{machine}}`、`{{user}}` 即时展开粘贴。
- **顺序粘贴队列（Sequential Paste Queue）**：多选剪辑一键入队，按 FIFO 顺序逐条粘贴并自动推进队列。
- **剪辑差异对比（Unified Diff）**：一键比对勾选的两条文本剪辑（或当前项与最新剪辑），彩色呈现 `+新增 / -删除` 统计与行级差异。

### 3. 局域网端到端加密同步 3.0（Ditto Friends）
- **ECDHE-PSK 前向安全握手 + AES-256-GCM + PBKDF2-SHA256 (600,000 次迭代) + HKDF 每帧随机盐**：两阶段认证协议（`NC3H` ≤ 4 KB 预认证上限 + O(1) `KeyId` 内存缓存查找），每次会话通过临时 NIST P-256 ECDHE 与 PSK 派生双向独立会话密钥（`C2S`/`S2C`），每帧使用独立 128-bit 随机盐与 96-bit Nonce，内建双向 Challenge 绑定、时间戳窗口 + Nonce 去重防重放、防自反射及未认证大包 OOM/CPU DoS 防护。
- **二进制零膨胀协议（`NC3B` / `NC3P` v3）**：截图 PNG 直接以加密二进制帧传输（消除 33% Base64 膨胀），并行广播带并发限流，并确保曾经从局域网接收的内容在本机重新复制后仍可正常二次广播。
- **多网卡定向子网 UDP 发现 & 短配对码（`NC2-...`）**：自动遍历所有活动 IPv4 网卡定向广播，支持一键复制/粘贴短配对码快速完成设备配对；共享密钥落盘使用 **Windows DPAPI** 加密保护。

### 4. 安全、隐私与高性能持久化
- **原生 Win32 剪贴板网关**：单锁原子化读取 `ExcludeClipboardContentFromMonitorProcessing` / `CanUploadToCloudClipboard` 隐私标记、`GetClipboardSequenceNumber()` 零开销自写回抑制、完整保留 PNG 透明通道与 Office 富文本载荷、UIPI 提权窗口粘贴检测提示。
- **SQLite WAL + FTS5 (Schema v11)**：三元组中文毫秒级检索、高频复合与统计覆盖索引、独立 `url_previews` 过期与 LRU 缓存表（不随 `.ncbak` / JSON 备份导出）、流式零 LOH SHA-256 去重、后台有界 LRU 异步位图与 LaTeX 渲染缓存、定时过期清理、`Ditto.db` 导入以及带 Zip Slip / Zip Bomb 防护的 `.ncbak` 备份迁移；全链路遵循 **Never-Log** 原则，严格脱敏剪贴板正文、LaTeX 源码、URL 路径/查询参数与网页标题。

---

## 常用快捷键

| 快捷键 | 功能说明 |
| :--- | :--- |
| `Ctrl + ~` / `Alt + V` | 全局呼出快捷粘贴弹窗（可在设置中自定义） |
| `Ctrl + Alt + V` | 全局呼出完整管理工作台 |
| `Ctrl + 1` ~ `Ctrl + 9` | 快捷粘贴前 9 条剪辑 |
| `Enter` / `Shift + Enter` | 立即粘贴 / 纯文本粘贴 |
| `Space` | 图片大图灯箱与离线 OCR 预览 |
| `Ctrl + F` | 聚焦搜索框（支持 `/正则/`、`*通配符*`、`type:json`、`type:latex`、`type:url`、`app:code`） |
| `Ctrl + E` / `Ctrl + P` | 编辑剪辑 / 置顶或取消置顶 |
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
├── installer/
│   ├── NetClip.iss                      # Inno Setup 6 安装包脚本（默认当前用户免 UAC，支持静默自动升级与中文/英文）
│   └── Languages/ChineseSimplified.isl  # Inno Setup 6 简体中文界面覆盖文件
├── scripts/
│   ├── build-installer.ps1              # 本地一键构建自包含 Inno Setup 安装包与 SHA256SUMS.txt
│   └── test.ps1                         # 分层测试执行 + Coverlet/ReportGenerator 覆盖率门禁脚本
├── src/
│   ├── NetClip.Core/                    # 领域模型、流式哈希、LaTeX 检测/规范化、URL 规范化/隐私守卫、语法词法器、模板展开、Diff
│   ├── NetClip.Infrastructure/          # SQLite WAL/FTS5 (v11)、URL 安全预览与缓存、LAN 3.0 加密同步、备份迁移、脱敏日志
│   ├── NetClip.Platform.Windows/        # Win32 原生剪贴板网关、WinRT OCR、MSAA 光标跟随、DPAPI、热键、UWP 识别
│   └── NetClip.App/                     # Avalonia 12 Fluent v2 多窗口 UI、Skia LaTeX 渲染与 LRU 缓存、6 态 URL 预览卡
├── tests/
│   ├── NetClip.TestKit/                 # 共享测试底座（Workspace Fixture、NSubstitute、FakeTimeProvider、Bogus Builders）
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

### 编译与测试

```powershell
# Release 编译（严格警告视为错误）
dotnet build NetClip.sln --configuration Release -p:TreatWarningsAsErrors=true

# 运行全量分层测试（600+ xUnit v3 / Avalonia Headless / 架构守卫 / 模糊与快照测试）
dotnet test NetClip.sln --configuration Release --no-build --verbosity normal

# 运行全量测试 + Coverlet/ReportGenerator 覆盖率报告 + CI 门禁校验
powershell -ExecutionPolicy Bypass -File scripts/test.ps1 -Configuration Release -Coverage -MinLineCoverage 70 -MinCoreCoverage 85

# 本地运行
dotnet run --project src/NetClip.App/NetClip.App.csproj -c Release
```

### 本地单文件打包

```powershell
# 依赖本机 .NET 10 运行时的轻量单文件版（约 34 MB）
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

### Windows 安装包（Inno Setup 6）

需先在本机安装 [Inno Setup 6](https://jrsoftware.org/isdl.php)（例如 `winget install --id JRSoftware.InnoSetup -e`），随后执行：

```powershell
# 一键构建自包含版 Inno Setup 安装包（dist/NetClip-Setup-win-x64.exe）并生成 dist/SHA256SUMS.txt
powershell -ExecutionPolicy Bypass -File scripts/build-installer.ps1 -Version 1.0.0
```

- 默认采用**当前用户安装**（`%LocalAppData%\Programs\NetClip`），无需 UAC 提权，可直接配合应用内自动更新完成 SHA-256 校验与静默覆盖升级；交互式安装时也可按需切换为「为所有用户安装」。
- 卸载时自动清理 `HKCU\...\Run\NetClip` 开机自启项，并默认保留 `%LocalAppData%\NetClip` 剪贴板历史数据（交互式卸载会询问是否清除）。
- 推送 `v*` Git Tag 时，[release.yml](.github/workflows/release.yml) 会自动构建并发布 `NetClip-Setup-win-x64.exe`、两个便携 `.zip` 及 `SHA256SUMS.txt`。

---

## 本地数据存储

所有剪贴板历史、配置与截图均保存在本地目录（可在设置中在线迁移路径）：

- 数据库：`%LocalAppData%\NetClip\netclip.db`
- 截图存储：`%LocalAppData%\NetClip\images\`
- URL 预览缩略图缓存：`%LocalAppData%\NetClip\cache\url_previews\`（可在设置中按配额/TTL 清理）
- 运行日志：`%LocalAppData%\NetClip\logs\`

---

## 开源协议

本项目基于 [MIT License](LICENSE) 开源。
