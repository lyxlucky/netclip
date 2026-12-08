# Changelog / 更新日志

All notable changes to **NetClip** are documented in this file.  
本项目的所有重要变更均记录于此，遵循 [Semantic Versioning](https://semver.org/) 规范。

## [v1.1.1] - 2026-12-08

### 简体中文

#### 性能优化 (Performance)
- **语法高亮与大文本检视重构**：将 `SyntaxHighlightedTextBlock` 从基于 `TextBlock.Inlines` 逐 Token 创建 `Run` 节点改为基于 Avalonia `TextLayout` + `ValueSpan<TextRunProperties>` 及 Span 级分词（`SyntaxTokenizer.TokenizeSpans`），彻底消除选中 40KB+ 代码/JSON 或切换主题时约 3 秒的界面卡顿与 GB 级内存分配；同时延迟/限制折叠态 LaTeX 源码预览、QuickPaste 预览条与 Hex 检视器的大文本绑定。
- **QuickPaste 温启动与列表回收**：新增 `ClipboardHistoryService.HistoryVersion` 版本追踪，历史未变化时通过 `RefreshIfStaleAsync` 跳过重复刷新；改为就地更新 `Entries` 集合、池化复用离屏 `ListBox` 行视觉树并关闭列表行按钮过渡动画，大幅降低重复呼出开销。
- **SQLite 万级数据与语义分类优化**：新增 Schema V12 部分覆盖索引（`idx_entries_source_app_cover`），消除来源应用统计全表扫描与临时排序；正则与区分大小写搜索重构为两阶段轻量投影查询；`SemanticClassifier` 改为基于 `ReadOnlySpan<char>` 与池化流式 `Utf8JsonReader` 解析 JSON，避免大文本 DOM 分配。

#### 问题修复 (Fixes)
- **系统托盘弹窗定位与贴边锚定**：修复首次左键打开 `TrayPopoverWindow` 时因 `CW_USEDEFAULT` 尺寸事件导致的向上跳变（300–460px）；通过首帧隐身布局与锁定锚点上下文精准对齐任务栏，统一 `12 DIP` 阴影留白实现 `WorkingArea` 紧贴边锚定，修正高屏溢出贴底策略与跨屏防漂移，新增 `SHAppBarMessage` 自动隐藏任务栏感知，并补充 `QuickPasteWindow` 混合 DPI 定位验证。
- **工作台与 QuickPaste 搜索体验**：主窗口或 QuickPaste 窗口隐藏至托盘/后台时自动清空搜索词并取消待执行防抖、立即恢复完整历史；重新显示主窗口时自动聚焦搜索框，并支持按 `Esc` 快捷清空当前搜索内容。
- **测试与 CI 稳定性**：改进局域网发现测试的空闲 TCP+UDP 端口对探测（`IPAddress.Any`）与瞬态端口竞争重试，消除 Windows CI 上的偶发 `WSAECONNRESET` 失败，并补充语法高亮分配、SQLite 索引计划、列表回收、托盘锚定与搜索交互的永久回归测试。

### English

#### Performance
- **Syntax Highlighting & Large Preview Rendering**: Replaced `TextBlock.Inlines` per-token `Run` nodes in `SyntaxHighlightedTextBlock` with Avalonia `TextLayout` + `ValueSpan<TextRunProperties>` and span-based `SyntaxTokenizer.TokenizeSpans`, eliminating ~3s UI stalls and multi-GB allocations when selecting 40KB+ code/JSON or switching themes; gated collapsed LaTeX raw preview, QuickPaste preview bar, and Hex inspector bindings.
- **QuickPaste Warm Reopen & Row Recycling**: Tracked `ClipboardHistoryService.HistoryVersion` to skip unchanged warm refreshes via `RefreshIfStaleAsync`, updated `Entries` in place, pooled detached `ListBox` row visual trees, and disabled row button transitions.
- **SQLite 10K Scalability & Semantic Classification**: Added Schema V12 partial covering index (`idx_entries_source_app_cover`) for top source-app queries, refactored regex/case-sensitive search into two-phase lightweight projection (`SqliteClipboardRepository.Search.cs`), and switched `SemanticClassifier` to `ReadOnlySpan<char>` + pooled streaming `Utf8JsonReader`.

#### Bug Fixes
- **System Tray Popover Positioning & Edge Anchoring**: Fixed the 300–460px first-open vertical jump on `TrayPopoverWindow` by cloaking initial `Show()` and snapping to realized `ClientSize` from a locked anchor context; unified `12 DIP` shadow padding for flush `WorkingArea` placement, grounded overflow launches, prevented cross-monitor cursor teleportation, added `SHAppBarMessage` auto-hide taskbar detection, and added mixed-DPI verification for `QuickPasteWindow`.
- **Search UX**: Automatically clear active search input and restore full history when hiding `MainWindow` or `QuickPasteWindow`, auto-focus the search box when presenting `MainWindow`, and allow `Esc` to clear active search queries.
- **Testing & CI Stability**: Probed free TCP+UDP port pairs with retry handling in LAN discovery tests to avoid Windows CI `WSAECONNRESET` contention, and added permanent performance/allocation/UI/anchoring regression tests.

**Full Changelog**: https://github.com/lyxlucky/netclip/compare/v1.1.0...v1.1.1

---

## [v1.1.0] - 2026-12-07

### 简体中文
- **全栈中英文双语与实时热切换**：新增完整 `zh-CN` / `en-US` 本地化与运行期热切换，统一 CJK 自动回退与语言感知模糊等级解析。
- **云端 OCR 扩展**：新增百度、腾讯、阿里云 OCR 提供商及独立设置页与运行时状态切换。
- **深色模式品牌资产与界面打磨**：新增深色模式 NetClip Logo 资产并支持主题实时切换；修复设置页缓存 Tab 的 `DataContext` 绑定警告。
- **质量工程与稳定性加固**：建立五层代码合规门禁、新增 FlaUI UIA3 桌面端 E2E 测试套件，将全栈测试覆盖率提升至 87.7%，并修复 13 项覆盖 OCR、剪贴板监听、局域网同步、导入导出、自动更新与快捷键的缺陷。

### English
- **Full-Stack i18n (zh-CN / en-US)**: Added complete Chinese and English localization with live hot-switching and unified CJK fallback.
- **Cloud OCR Providers**: Added Baidu, Tencent, and Aliyun Cloud OCR integrations with a dedicated Settings tab and runtime controls.
- **Dark Mode Branding & UI Polish**: Added theme-aware dark-mode NetClip logo assets and eliminated cached settings tab binding warnings.
- **Quality Gates, E2E & Hardening**: Established five-layer compliance gates, added a FlaUI UIA3 desktop E2E test suite, raised test coverage to 87.7%, and resolved 13 production bugs across OCR, clipboard monitoring, LAN sync, import/export, updater, and shortcuts.

**Full Changelog**: https://github.com/lyxlucky/netclip/compare/v1.0.0...v1.1.0

---

## [v1.0.0] - 2026-12-06

### 简体中文
- NetClip 首个正式版本发布：基于 Avalonia 12 + .NET 10 + SQLite WAL/FTS5 的 Windows 10/11 本地优先剪贴板工作台。
- 支持光标跟随 QuickPaste、三栏工作台、零依赖语法高亮、离线 Skia LaTeX 数学公式渲染、隐私优先 URL 预览、WinRT 离线 OCR、ECDHE-PSK + AES-256-GCM 局域网加密同步，以及基于 Inno Setup 6 与 SHA-256 校验的应用内自动更新。

### English
- Initial public release of NetClip: a local-first Windows 10/11 clipboard manager and developer workbench built with Avalonia 12, .NET 10, and SQLite WAL/FTS5.
- Includes caret-following QuickPaste, three-column workbench, zero-dependency syntax highlighting, offline Skia LaTeX rendering, privacy-first URL previews, offline WinRT OCR, ECDHE-PSK + AES-256-GCM encrypted LAN sync, and Inno Setup 6 installer with SHA-256 verified in-app auto-update.

**Full Changelog**: https://github.com/lyxlucky/netclip/commits/v1.0.0
