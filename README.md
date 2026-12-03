# NetClip

[![CI](https://github.com/lyxlucky/netclip/actions/workflows/ci.yml/badge.svg)](https://github.com/lyxlucky/netclip/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-0D9488.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4.svg)](https://dotnet.microsoft.com/)
[![Avalonia 12](https://img.shields.io/badge/Avalonia-12.1-0D9488.svg)](https://avaloniaui.net/)

一款基于 **Avalonia 12 + SQLite** 构建的轻量、高速、键盘优先的桌面剪贴板历史管理工具。

---

## 核心特性

- **多类型剪贴板支持**：自动记录纯文本、图片（本地 PNG 落盘 + 缩略图预览）以及文件/文件夹路径列表。
- **Windows 原生事件监听**：通过轻量 Win32 `HWND_MESSAGE` 消息窗口监听 `WM_CLIPBOARDUPDATE`，零轮询占用，同步识别来源应用进程名；非 Windows 平台保留跨平台轮询降级实现。
- **紧凑悬浮面板 & 系统托盘常驻**：默认无边框圆角悬浮窗，失焦自动隐藏，支持单实例互斥保护与深色/浅色主题跟随系统切换。
- **毫秒级中英文检索**：SQLite WAL 模式持久化，结合 `FTS5 (trigram)` 索引与转义 `LIKE` 双路径策略，支持 1~2 字中文短词、长文本、文件名及来源应用实时搜索。
- **智能去重与隐私保护**：
  - 按内容类型隔离的 SHA-256 精确去重，重复复制仅刷新置顶时间而不产生冗余条目；
  - 自写回防循环抑制机制，自动粘贴不会重复捕获自身写回内容；
  - 置顶条目受上限清理与“清空未置顶”保护，删除条目同步清理孤儿图片文件；
  - 内置密码管理器进程黑名单（如 `KeePass`、`KeePassXC`、`1Password`、`Bitwarden`、`Enpass`），可在设置中自由增删。
- **自动写回并模拟粘贴**：呼出前自动记录前台窗口句柄，选中条目后自动隐藏面板、恢复原窗口焦点并发送 `Ctrl+V`。

---

## 键盘快捷键

| 快捷键 | 功能说明 |
| :--- | :--- |
| `Alt + V` | 全局呼出 / 隐藏悬浮面板（可在设置中自定义） |
| `↑` / `↓` | 在历史列表中上下切换选中项 |
| `Enter` | 写回剪贴板并自动粘贴到原窗口 |
| `Shift + Enter` | 仅写回剪贴板，不模拟粘贴 |
| `Ctrl + 1` ~ `Ctrl + 9` | 快速粘贴前 9 条历史记录 |
| `Ctrl + F` | 聚焦搜索框 |
| `Ctrl + E` / `F2` | 编辑当前条目文本内容或图片/文件备注（`Ctrl+S` 保存，`Ctrl+Enter` 保存并粘贴） |
| `Ctrl + Right` / `Space` | 展开或收起右侧详情预览面板 |
| `Ctrl + P` | 置顶 / 取消置顶当前选中项 |
| `Delete` | 删除当前选中项 |
| `Esc` | 有搜索词时清空搜索框，否则隐藏面板 |

---

## 项目架构

```text
netclip/
├── Directory.Build.props                # 统一 .NET 10 / Nullable / 确定性构建配置
├── NetClip.sln
├── src/
│   ├── NetClip.Core/                    # 领域模型、抽象接口、SHA-256 去重与核心业务编排
│   ├── NetClip.Infrastructure/          # SQLite WAL + FTS5 持久化、版本迁移与图片存储
│   ├── NetClip.Platform.Windows/        # Win32 P/Invoke（消息窗口、热键、剪贴板监听、自动粘贴）
│   └── NetClip.App/                     # Avalonia 12 MVVM 桌面应用、托盘与主题样式
└── tests/
    └── NetClip.Tests/                   # xUnit 单元测试（核心服务、SQLite 检索、ViewModel）
```

---

## 开发与构建

### 环境要求

- [.NET 10.0 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Windows 10 / 11 (x64)

### 本地运行与测试

```powershell
# 编译 Release
dotnet build NetClip.sln --configuration Release

# 运行全部单元测试
dotnet test NetClip.sln --configuration Release --verbosity normal

# 直接运行桌面应用
dotnet run --project src/NetClip.App/NetClip.App.csproj -c Release
```

### 发布单文件可执行程序

```powershell
# 依赖本机 .NET 10 运行时的轻量单文件版（约 31 MB）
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

---

## 本地数据存储

所有剪贴板记录、设置与图片文件均保存在本地，无任何云端上传：

- 数据库：`%LocalAppData%\NetClip\netclip.db`
- 图片缓存：`%LocalAppData%\NetClip\images\`

---

## 开源协议

本项目基于 [MIT License](LICENSE) 开源。
