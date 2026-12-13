# NetClip

A local-first Windows clipboard manager for everyday productivity users and power users, featuring instant history search, offline local storage, and optional LAN device sync.

## Language

### Core Concepts

**Clip (剪贴记录 / 记录)**:
A single saved entry captured from the system clipboard—text, image, web link, file list, or math formula.
_Avoid_: 剪辑, 条目, 载荷, payload

**Main Window (主窗口)**:
The full multi-pane window for browsing, searching, organizing, and editing clipboard history.
_Avoid_: 工作台, 三栏工作台, Workbench, 完整管理主窗口

**Quick Paste (快捷粘贴 / 快捷窗口)**:
The lightweight floating list summoned by hotkey to immediately find and paste a recent clip.
_Avoid_: 悬浮窗, 快捷粘贴弹窗, 悬浮粘贴列表

**Preview (详情预览 / 预览面板)**:
The pane showing the full content and basic details of a selected clip.
_Avoid_: 检视器, Inspector, 文件列表检视器, 图片截图检视器

**Clipboard Recording (自动记录)**:
The background state of automatically saving copied items into history (active: 记录中, paused: 已暂停), along with its 复制时间 (Copied Time) and 来源应用 (Source App).
_Avoid_: 剪贴板监听, 监听中, 捕获, 捕获时间, 来源进程

**Pinned (置顶)**:
A clip anchored to the top of the list and exempt from automatic cleanup.
_Avoid_: 固定, 置顶常驻

**Never Auto-Delete (永不自动清理)**:
A clip-level protection flag preventing expiry or capacity eviction without pinning the clip to the top.
_Avoid_: 免清理保护 (when conflated with Pinned)

**Quick Slot (快捷暂存位)**:
One of the numbered dedicated paste slots (1–9) holding a manually stored clip for one-key recall.
_Avoid_: 独立缓冲区, 缓冲区 B1–B9, Copy Buffer

### LAN Sync

**LAN Device (局域网设备 / 设备)**:
Another computer on the local network paired with this machine to share clipboard history.
_Avoid_: 节点, 对端, 对端节点, 信任节点, Peer, Ditto Friends

**Sync Password (同步密码)**:
The shared secret used by paired LAN devices to authenticate and encrypt clipboard transfers.
_Avoid_: AES-256-GCM 共享配对密钥, 共享密钥, HMAC 指纹

**Test Connection (测试连接)**:
An on-demand check verifying that a paired LAN device is reachable and shares the same sync password.
_Avoid_: 测试握手, 加密握手, Handshake

**Check Online Status (检测在线状态)**:
A status check verifying which paired LAN devices are currently reachable on the local network.
_Avoid_: 心跳探测, Heartbeat

### Content & Features

**Image Text Extraction (图片识字 / 提取文字)**:
Recognizing and copying text from an image clip ("OCR" appears only in cloud engine configuration or search keywords).
_Avoid_: OCR (in primary UI navigation and action buttons), WinRT Windows.Media.Ocr

**Web Link (网页链接 / 网址)**:
A web address clip with optional title preview and tracking-parameter removal.
_Avoid_: URL (in everyday labels), L1 本地结构化解析, SSRF

**Math Formula (数学公式)**:
A rendered mathematical expression clip ("LaTeX" appears only in formula settings or source copy).
_Avoid_: LaTeX (as primary filter/entry label), application/x-tex

**Local History Storage (本地历史 / 数据文件)**:
Where saved clips and images are stored on disk, with space reclamation called **整理存储空间 (Clean Up Space)**.
_Avoid_: SQLite, 数据库, VACUUM, 孤儿图片, 32-bit RGBA, 位图, DIB

**Window Style (窗口材质 / 主题)**:
Visual surface presets using everyday names: 柔和透明 (Soft Transparency), 磨砂透明 (Frosted Glass), 纯色 (Solid); themes: 深色 (Dark), 浅色 (Light), 跟随系统 (Follow System).
_Avoid_: Mica, Acrylic, Fluent, 云母, 亚克力
