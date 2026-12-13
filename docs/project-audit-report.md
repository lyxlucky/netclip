# NetClip 项目深度技术审计与演进建议报告

> **审计基准时间**：2026-12-05  
> **最后更新**：2026-12-05 23:10（**P0、P1、P2、P3 四个阶段已全部完成并通过验收**）  
> **审计范围**：全量代码审计（`NetClip.Core`、`NetClip.Infrastructure`、`NetClip.Platform.Windows`、`NetClip.App` 全部 ViewModel/Views/Services/Styles、`NetClip.Tests` 15 个测试集、CI/CD 与打包配置、文档）  
> **当前构建基线**：.NET 10 + Avalonia 12.1.2 + SQLite WAL/FTS5 (Schema v7)，Debug/Release (`TreatWarningsAsErrors=true`) 编译 `0 Error / 0 Warning`，单元测试 **`112 / 112` 通过**。

---

## 一、执行摘要与项目健康度评估

### 1.1 总体评价

NetClip 已完成面向 26 张 Stitch 设计稿（Light Fluent / Dark Mica）的 UI/UX 视觉重塑，具备较清晰的分层骨架（`Core` / `Infrastructure` / `Platform.Windows` / `App`）、SQLite WAL + FTS5 中文三元组检索、AES-256-GCM 局域网同步原型与多窗口工作流。

然而，在经历了从“旧单窗体架构”向“Fluent v2 多窗口架构”的大幅重构后，代码库暴露出**较为显著的架构断层、安全隐患、并发/Win32 互操作缺陷、功能接线遗漏及测试盲区**。这些问题若不系统收敛，将在真实日常使用（尤其是长驻托盘、多屏高 DPI、局域网互传、大剪贴板内容、管理员窗口粘贴）中引发安全风险、数据丢失或进程静默崩溃。

### 1.2 维度健康度评分卡

| 评估维度 | 健康度 | 核心现状与主要短板 |
| :--- | :---: | :--- |
| **UI / 视觉还原度** | ★★★★☆ (4.5/5) | 26 套浅/深双主题视觉还原极高；残留无边框窗口无法缩放、透明度实现方式、无障碍缺失等体验问题 |
| **功能完整度** | ★★☆☆☆ (2.5/5) | 拖拽断线、分页硬上限 100 条、迁移路径不拷数据、10+ 设置项为假开关、OCR/更新为占位 |
| **安全与隐私** | ★★☆☆☆ (2.0/5) | 局域网同步存在弱 KDF/重放/反射/未认证 64MB OOM DoS；PSK 明文存储导出；导入路径穿越与 Zip Bomb；隐私检查 TOCTOU |
| **稳定性与 Win32 底层** | ★★☆☆☆ (2.5/5) | 消息泵死锁隐患、主窗口被永久置顶、`OpenClipboard(0)` 违约、`async void` 无异常保护、热键 ID 耗尽 |
| **性能与内存** | ★★★☆☆ (3.0/5) | UI 线程同步图片解码与 UNC 磁盘 I/O、大文本 LOH 分配爆炸、ReDoS 隐患、每次刷新 5 次无用 DB 查询 |
| **架构整洁度** | ★★☆☆☆ (2.5/5) | 遗留 ~1,800 行旧单窗体代码、隐藏自动规则副作用、QuickPaste/Workbench 共享单例 VM 导致状态互串 |
| **测试与工程化** | ★★☆☆☆ (2.5/5) | 81 个测试大量覆盖已下线旧路径，6 个新 Fluent v2 ViewModel 与全部 View 为 0 测试；README 过时；无自动更新与签名安装包 |

### 1.3 问题严重级别分布

- **Critical（严重 / 必须立即修复）**：**11 项**（含安全高危 3 项、崩溃/死锁 3 项、核心功能失效/契约违约 5 项）
- **High（高优先级）**：**32 项**（数据静默丢失、权限与粘贴失效、内存/UI 冻结、假开关、搜索错误）
- **Medium（中优先级）**：**24 项**（并发与资源管理、Win11 细节、性能与索引、无障碍）
- **Low（低优先级 / 工程打磨）**：**11 项**（日志、死样式/无用依赖、元数据、代码规范）

---

## 二、安全与隐私缺陷（Security & Privacy）

### [Critical-S1] 局域网同步加密方案存在弱 KDF 与空密钥回退漏洞
- **位置**：`src/NetClip.Infrastructure/Sync/LanCryptoHelper.cs:15-19, 41-71`、`src/NetClip.Infrastructure/Sync/LanSyncService.cs:354`
- **根因**：
  1. `DeriveKey` 仅使用单次无盐 `SHA256("NetClip-AES256GCM-v1:" + sharedKey)`，用户自定义口令极易在截获单个密文帧后被离线 GPU 暴力破解。
  2. `Encrypt`/`Decrypt` 未拒绝空密钥，也未在完成后使用 `CryptographicOperations.ZeroMemory` 擦除派生密钥内存。
  3. `SendClipToPeerAsync`（line 354）在 `peer.SharedKey` 为空时回退到 `_sharedKey`；若服务尚未 `StartAsync`（`_sharedKey == ""`），将直接使用公开固定常量密钥 `SHA256("NetClip-AES256GCM-v1:")` 加密明文剪贴板！
- **建议**：拒绝长度 `< 16` 或空白密钥；使用 PBKDF2-HMAC-SHA256（≥600,000 次迭代）或 Argon2id + 域分离盐派生密钥；`finally` 中清零密钥缓冲。

### [Critical-S2] 局域网同步协议缺失防重放、双向认证、AAD 绑定与对端权限校验
- **位置**：`src/NetClip.Infrastructure/Sync/LanSyncService.cs:262-288, 480-561, 699-706`、`LanCryptoHelper.cs:41-71`
- **根因**：
  1. **无限期重放攻击**：`WireEnvelope.TimestampUtc` 从未校验，无会话密钥协商与 Nonce 缓存，局域网监听者可永久重放历史 `CLIP_PUSH` 或 `HANDSHAKE_ACK`。
  2. **反射攻击与缺失 AAD**：`AesGcm` 未绑定任何 `associatedData`（协议头/方向/版本号），且双方共用静态对称密钥，攻击者可将发送方自己的报文原样反射回去并被接收。
  3. **绕过 `SendOnly` 与已删除设备限制**：`HandleIncomingClientAsync` 未校验来源 IP 是否在授权列表、也未拦截 `Direction == LanSyncDirection.SendOnly` 的节点推送。移除设备后，只要旧密钥未更换，该设备仍可无限写入本地剪贴板。
  4. **未认证明文 `NCER` 错误伪造**：`ReadEncryptedFrameAsync`（lines 699–706）无条件信任明文 `NCER` 帧，将攻击者伪造的 `errorCode`/`errorMessage` 写入 SQLite 并展示在 UI 中。
- **建议**：升级为 TLS 1.3（配对交换自签名证书指纹）或 Noise_PSK2（临时 X25519 + PSK）派生单向会话密钥；短期内至少强制 `|now - TimestampUtc| <= 30s` + Nonce 去重缓存 + AAD 绑定方向与协议头 + 校验对端 `Direction != SendOnly` + 对 `NCER` 仅接受预定义错误码枚举。

### [Critical-S3] 局域网 TCP 监听存在未认证 64 MB 预分配 OOM 与 Slowloris DoS 漏洞
- **位置**：`src/NetClip.Infrastructure/Sync/LanSyncService.cs:25, 84, 440-499, 646-673`
- **根因**：
  1. TCP 监听绑定 `IPAddress.Any`（`0.0.0.0`，公共 Wi-Fi 下同样暴露）。
  2. `RunTcpAcceptLoopAsync` 对每个连接无上限 `Task.Run`，且传入守护线程生命周期 `ct`，**无单连接读写超时**。
  3. `ReadRawFrameAsync`（lines 654–670）读取 `length`（最高 `64 MB`）后，**甚至在校验 `magic == "NCLP"`（line 667）和身份认证之前，就直接 `new byte[length]` 并尝试读满 64 MB**。
  4. 随后每次收包都查询 SQLite 并对所有已存 Peer 密钥逐个尝试 AES-GCM 解密。
- **影响**：局域网任意主机开启 50 个连接各发送 8 字节伪造头（声称 64 MB）即可瞬间触发 3.2 GB LOH 分配导致进程 OOM 崩溃，或永久耗尽连接资源。
- **建议**：先校验 `magic` 再分配内存；增加单连接超时（头部 5s / 正文 30s）与 `SemaphoreSlim` 最大并发连接上限（如 16）；要求先完成 ≤4 KB 认证握手帧再允许接收大负载；在帧头携带非敏感 `keyId` 提示（纳入 AAD）避免逐密钥试解与每包查库。

### [Critical-S4] 局域网同步密钥（PSK）在 SQLite 与配置导出 JSON 中全明文存储
- **位置**：`src/NetClip.Core/Models/AppSettings.cs:110`、`SqliteSettingsRepository.cs:47-55`、`SqliteLanPeerRepository.cs:74`、`DataTransferService.cs:104-110`
- **影响**：本机任意进程、云盘同步副本、便携 U 盘或导出的 `config.json` 都会直接暴露全部局域网 AES-256 共享密钥。
- **建议**：通过 `ISecretProtector` 在 Windows 上使用 DPAPI（`ProtectedData.Protect(..., DataProtectionScope.CurrentUser)`）加密存储（带 `dpapi:v1:` 前缀平滑迁移）；`ExportSettingsJsonAsync` 默认脱敏置空 `LanSyncSharedKey`。

### [High-S5] `.ncbak` / `.zip` 备份导入存在路径穿越（任意 `.png` 写入）与 Zip Bomb 漏洞
- **位置**：`src/NetClip.Infrastructure/Data/DataTransferService.cs:346-373, 474-483`、`LocalImageStorageService.cs:16-29`
- **根因**：
  1. `ApplyManifestAsync` 将不可信的 `dto.ContentHash` 直接传入 `SavePngAsync`，后者直接执行 `Path.Combine(ImagesDirectory, $"{contentHash}.png")`，无字符白名单或目录逃逸校验（`../../...` 或绝对路径均可任意写文件，且未验证 PNG 魔数）。
  2. `ImportZipAsync` 解压 `manifest.json` 和 `images/*` 时无任何解压后体积上限，且导入条目未校验 `MaxClipSizeBytes`，极易受 Zip Bomb 攻击。
  3. 缺失图片或 JSON 导入时，将未清洗的 `dto.ImageFileName` 原样写入数据库，破坏引用计数一致性。
- **建议**：在 `SavePngAsync` 严格校验 `^[0-9a-f]{64}$`（或导入时基于字节重算 SHA-256）；验证 PNG 头 `89 50 4E 47 0D 0A 1A 0A`；对 ZIP 流读取实施严格字节配额上限。

### [High-S6] 剪贴板隐私过滤存在 TOCTOU 竞态与缺失 `CanUploadToCloudClipboard` / DLP 检查
- **位置**：`src/NetClip.Platform.Windows/WindowsClipboardPrivacyInspector.cs:15-63`、`ClipboardHistoryService.cs:156-170`
- **根因**：
  1. 隐私格式检查与实际读取剪贴板分属不同线程与不同 `OpenClipboard` 会话，且未校验 `GetClipboardSequenceNumber()` 一致性，密码管理器在间隙写入的密文可能被意外捕获。
  2. 来源进程黑名单（`IgnoredApps`）在 90ms 防抖**之后**才读取前台窗口；KeePassXC / 1Password / Bitwarden 等复制后自动最小化/隐藏的软件已非前台窗口，从而绕过黑名单。
  3. 未检测 Windows 标准格式 `CanUploadToCloudClipboard`（DWORD `0` 表示禁止网络同步——对启用了局域网广播的 NetClip 至关重要）及企业 DLP 标记 `DataObjectAttributes`。
- **建议**：在 `WM_CLIPBOARDUPDATE` 到达瞬间记录 `GetClipboardOwner()`（回退 `GetForegroundWindow()`）和 `GetClipboardSequenceNumber()`；在同一 `OpenClipboard` 会话中完成隐私检查与数据读取；识别 `CanUploadToCloudClipboard=0` 并禁止对该条执行局域网广播。

### [Medium-S7] Win32 P/Invoke 缺少 DLL 搜索路径限制（便携模式 DLL 劫持风险）
- **位置**：`src/NetClip.Platform.Windows/Native/Win32Api.cs:5-319`
- **根因**：未标注 `[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]`，便携版在 `Downloads` 等可写目录运行时，`dwmapi.dll`、`advapi32.dll` 等非 KnownDLL 存在劫持风险。
- **建议**：添加程序集级 `DefaultDllImportSearchPaths(DllImportSearchPath.System32)` 并逐步迁移至 .NET 10 源生成 `[LibraryImport]`。

---

## 三、稳定性、死锁、并发与生命周期缺陷（Stability & Lifecycle）

### [Critical-L1] `WindowsMessageWindow.Invoke<T>` 存在永久死锁/挂起风险，且 `WndProc` 无异常保护
- **位置**：`src/NetClip.Platform.Windows/WindowsMessageWindow.cs:47-74, 130-169, 171-187`、`WindowsClipboardMonitor.cs:12-13, 53-74`
- **根因**：
  1. **TOCTOU 死锁**：调用方通过 `_disposed || _hwnd == 0` 检查后，若 `Dispose()` 销毁窗口再执行 `PostMessageW`，`PostMessageW` 返回值被忽略，`tcs.Task.GetAwaiter().GetResult()` 将**永久阻塞**。
  2. **队列遗留任务未终结**：消息循环退出时未排空 `_pendingActions` 并置为异常，等待线程永久挂起。
  3. **`WndProc` 裸奔**：`ClipboardUpdated`、`HotkeyTriggered` 与 `action()` 在原生回调函数 `WndProc` 内直接调用且无 `try/catch`，异常跨出 Win32 边界会导致消息泵静默死亡或进程崩溃。
  4. **Timer 释放竞态**：`WindowsClipboardMonitor` 中 `_isStarted`/`_disposed` 非线程安全，`Dispose()` 释放 `_debounceTimer` 时 `OnRawClipboardUpdated` 调用 `_debounceTimer.Change(...)` 会在 `WndProc` 内抛出 `ObjectDisposedException`。
  5. **`AddClipboardFormatListener` 失败被静默忽略**（`WindowsClipboardMonitor.cs:31-32`）。
- **建议**：用锁保护入队与 `PostMessageW` 并检查返回值；消息循环退出后遍历 `_pendingActions` 以 `ObjectDisposedException` 结束；`WndProc` 外层包裹 `try/catch` + 日志；用锁同步 `_debounceTimer` 生命周期；校验 `AddClipboardFormatListener` 返回值。

### [Critical-L2] 15+ 处 UI `async void` 事件处理器无异常捕获，任何 I/O 错误直接杀崩常驻进程
- **位置**：
  - `src/NetClip.App/App.axaml.cs:202-226, 264-268, 513-516`
  - `src/NetClip.App/Views/MainWindow.axaml.cs:40-42, 162-215`
  - `src/NetClip.App/Views/SettingsWindow.axaml.cs:24, 72-151`
  - `src/NetClip.App/Views/LanPeerPairingDialog.axaml.cs:30`、`OnboardingWindow.axaml.cs:47`、`QuickPasteLightboxWindow.axaml.cs:22`
- **根因**：导出/导入坏文件、文件被占用、无权限保存图片等异常在 `async void` 中直接抛到 UI 线程，而 `OnUiThreadUnhandledException` 仅写日志未设置 `e.Handled = true` 且无任何错误提示。
- **影响**：选择损坏的 `.ncbak`/`.json` 或保存图片到受保护目录，整个托盘程序无声闪退。
- **建议**：封装统一 `RunUiActionSafelyAsync(Func<Task>, string context)` 助手，所有 UI 回调统一捕获异常并展示明确状态提示与日志。

### [Critical-L3] `OpenClipboard(0)` + `EmptyClipboard()` 违反 Win32 所有权契约
- **位置**：`src/NetClip.Platform.Windows/WindowsRichClipboardFormatService.cs:77-94, 177-190`
- **根因**：Win32 文档明确指出 `OpenClipboard(NULL)` 后调用 `EmptyClipboard()` 会将剪贴板所有者设为 `NULL`，违背规范并与 Avalonia OLE 剪贴板互操作冲突，也破坏 `GetClipboardOwner()` 自写回判定。
- **建议**：注入 `WindowsMessageWindow` 并使用有效 `_messageWindow.Handle` 调用 `OpenClipboard(hwnd)`。

### [High-L4] `SqliteCacheMode.Shared` 与每连接重复执行 WAL PRAGMA 引发 `SQLITE_LOCKED` 并发异常
- **位置**：`src/NetClip.Infrastructure/Data/SqliteConnectionFactory.cs:19-26, 35-50`
- **根因**：
  1. SQLite 官方已废弃 Shared Cache，且在 WAL 模式下表锁直接返回 `SQLITE_LOCKED`，**绕过 `PRAGMA busy_timeout = 5000`**。
  2. 每次从连接池取出连接都重复执行 4 条 PRAGMA（包含获取数据库级锁的 `PRAGMA journal_mode = WAL`）。导出 5,000 条记录时因 N+1 查询 `GetFormatsAsync` 会额外执行 **20,000 条 PRAGMA**。
- **建议**：改用 `SqliteCacheMode.Default`；仅在数据库初始化/迁移时执行一次 `PRAGMA journal_mode = WAL`；通过连接串属性 `ForeignKeys = true; DefaultTimeout = 5` 配置连接参数。

### [High-L5] 首次启动引导阻塞核心服务，最小化到托盘后 `AvaloniaClipboardGateway` 可能彻底失效
- **位置**：`src/NetClip.App/App.axaml.cs:162, 366-433`、`AvaloniaClipboardGateway.cs:37-42`
- **根因**：
  1. `BootstrapAsync()` 在 `await ShowOnboardingWindowAsync` 结束**之后**才绑定 `_clipboardMonitor`、注册热键和启动监听——引导窗口打开期间剪贴板捕获和热键全部失效。
  2. `BootstrapAsync()` 捕获异常后仅写日志，程序以 `OnExplicitShutdown` 滞留为无响应的僵尸托盘图标。
  3. `gateway.AttachTopLevelProvider(() => _mainWindow)` 强依赖 `_mainWindow`；若用户选择“跳过引导并最小化到托盘”，`_mainWindow` 从未 `Show()`，其平台句柄/TopLevel 可能未就绪导致 `topLevel?.Clipboard` 为 `null`。
- **建议**：先初始化监听与热键再显示引导页；引导/核心启动失败需弹窗告知后安全退出；改用原生 Win32 剪贴板网关（彻底脱离 Avalonia `TopLevel` 窗口就绪依赖）。

### [High-L6] 事件订阅泄漏、关机同步阻塞与 `_hotkeySyncGate` 释放竞态
- **位置**：`src/NetClip.App/App.axaml.cs:164-177, 671-697`、`MainWindowViewModel.Fluent.cs:193-203`、`ClipboardHistoryService.cs:1353`
- **根因**：
  1. `App.axaml.cs` 与 `MainWindowViewModel.AttachFluentServices` 订阅了多个匿名 Lambda（`SettingsChanged`、`HistoryChanged`、`LanSyncService.*`），在 `Dispose` / `OnShutdownRequested` 中从未取消订阅。
  2. `OnShutdownRequested` 在 UI 线程同步阻塞 `_lanSyncService?.StopAsync().GetAwaiter().GetResult()`，并立即 `Dispose()` `_hotkeySyncGate`，而后台 fire-and-forget 的 `SyncAllGlobalHotkeysAsync` / `SyncPerClipHotkeysAsync` 仍可能持有或等待该信号量。
  3. `ClipboardHistoryService.Dispose()` 未等待进行中的 `CaptureCurrentClipboardAsync` 即释放 `_captureGate`。
- **建议**：保存具名委托并在退出时取消订阅；通过 `_shutdownCts` 协调后台任务结束后再释放信号量；对 `LanSyncService.StopAsync` 设短超时避免 UI 关机卡死。

### [Medium-L7] `SingleInstanceGuard` 缺少崩溃恢复处理，且非 Windows 平台会直接抛异常
- **位置**：`src/NetClip.App/Services/SingleInstanceGuard.cs:16-31, 44-59`
- **根因**：未捕获前次崩溃遗留的 `AbandonedMutexException`；`ListenLoop` 未捕获 `ObjectDisposedException`；命名 `EventWaitHandle` 在 macOS/Linux 上会直接抛 `PlatformNotSupportedException`（与 `CrossPlatformFallbacks.cs` 声明矛盾）。
- **建议**：显式处理 `AbandonedMutexException` 与 `ObjectDisposedException`，非 Windows 改用文件锁/Unix Domain Socket。

---

## 四、核心功能缺陷与数据完整性问题（Functional & Data Integrity）

### [Critical-F1] `BringWindowToFront` 将主工作台窗口永久锁定为“总在最前” (`HWND_TOPMOST`)
- **位置**：`src/NetClip.Platform.Windows/WindowsForegroundWindowService.cs:177-196`（被 `MainWindow.axaml.cs:69` 调用）
- **根因**：调用 `SetWindowPos(hwnd, HWND_TOPMOST, ...)` 强行置前，但从未在之后切回 `HWND_NOTOPMOST`。
- **影响**：一旦打开工作台，工作台窗口将永久压在所有其他应用甚至非置顶子对话框之上，极大干扰日常工作。
- **建议**：增加 `bool keepTopMost` 参数，对普通工作台窗口在置前后立即调用 `SetWindowPos(hwnd, HWND_NOTOPMOST, ..., SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE)`。

### [Critical-F2] 拖拽功能完全断线（核心交互未实现）
- **位置**：`src/NetClip.App/Views/WorkbenchView.axaml.cs:174-187, 208-220`、`ClipboardDragDropHelper.cs:14-92`（全项目 0 调用）
- **根因**：`OnClipListTunnelPointerPressed` 末尾仅为占位 `await Task.CompletedTask;`，从未调用 `ClipboardDragDropHelper.StartEntryDragAsync`；而 `OnGroupButtonDrop` 忽略了 `e.DataTransfer` 载荷，直接批量移动勾选条目。
- **影响**：无法将剪辑拖入侧边栏自定义分组，也无法拖出到外部应用（编辑器/浏览器/微信等）。
- **建议**：实现按下+位移阈值检测启动 `StartEntryDragAsync`，并在 `OnGroupButtonDrop` 读取 `TryReadDraggedEntryId`。

### [Critical-F3] 历史分页 `LoadNextPageAsync` 未接入任何 UI，列表硬上限仅 100 条
- **位置**：`MainWindowViewModel.cs:32, 658-661, 807-859`、`QuickPasteWindow.axaml:183-294`、`WorkbenchView.axaml:418-485`
- **根因**：`RefreshAsync` 仅加载 `DefaultPageSize = 100` 条，`LoadNextPageCommand` 在全部 XAML 和 code-behind 中 **0 引用**。
- **影响**：虽然默认上限为 5,000 条（最高可设 100,000 条），用户不搜索时永远看不到第 101 条之后的记录。
- **建议**：监听两个 `ListBox` 内部 `ScrollViewer.ScrollChanged` 触底自动触发 `LoadNextPageCommand`，同时提供底部“加载更多”按钮与总数提示。

### [Critical-F4] `HideAndPasteRequested` 绕过 `PasteExecutionCoordinator`，管理员窗口 UIPI 提示失效；且存在盲粘贴与修饰键卡死
- **位置**：`App.axaml.cs:207-226`、`WindowsForegroundWindowService.cs:117-175, 290-400`
- **根因**：
  1. `HideAndPasteRequested` 直接调用 `_foregroundWindowService.RestoreAndPasteAsync` 并丢弃返回结果，导致 `App.axaml.cs:143` 订阅的 `BlockedByElevation` 提示对 QuickPaste 粘贴完全无效。
  2. `RestoreAndPasteAsync` 在目标窗口已关闭（`!IsWindow`）或 `SetForegroundWindow` 失败时仍盲目发送 `Ctrl+V`，导致误粘贴到错误窗口；且在 ThreadPool 线程上执行 `AttachThreadInput`，以及先隐藏 QuickPaste 再还原焦点（丧失前台切换权限）。
  3. `SendPasteShortcut` 未区分左右修饰键（`VK_LCONTROL`/`VK_RCONTROL`/`VK_RMENU`），未设 `KEYEVENTF_EXTENDEDKEY`，`wScan = 0`（破坏 RDP/VM/Electron/DirectInput 应用），且直接释放 `VK_LWIN`/`VK_MENU` 易误触 Windows 开始菜单或应用菜单栏。
- **建议**：统一走 `_pasteCoordinator.RestoreAndPasteToTargetAsync`；在隐藏 QuickPaste **之前**于 UI 线程完成 `AllowSetForegroundWindow` + 最小化还原 + `SetForegroundWindow`；发送 `SendInput` 前校验 `GetForegroundWindow()` 命中目标窗口；补全左右键、`KEYEVENTF_EXTENDEDKEY`、硬件扫描码 `MapVirtualKeyW` 及 Win/Alt 掩码键。

### [Critical-F5] 无原生 Windows 图片（`PNG`/`CF_DIBV5`）与 `CF_HDROP` 网关：透明通道丢失、Excel 文本误判为图片
- **位置**：`WindowsRichClipboardFormatService.cs`、`src/NetClip.App/Services/AvaloniaClipboardGateway.cs:45-106, 169-218`
- **根因**：
  1. 依赖 Avalonia 通用剪贴板封装，未读写原生 `"PNG"` 与 `CF_DIBV5`，Win11 截图工具 / Figma / Chromium 复制的带透明通道图片丢失 Alpha。
  2. `AvaloniaClipboardGateway.ReadAsync` 先探测 `Bitmap` 再探测 `Text`，导致从 Excel 复制单元格、从 PowerPoint 复制文本时被误存为纯图片。
  3. 未读取 `Preferred DropEffect`（无法区分资源管理器“剪切”与“复制”），未在解码前检查 `BITMAPINFOHEADER` 尺寸导致超大 DIB 直接 OOM。
  4. 隐私检查、主数据读取、HTML/RTF 读取跨越 4+ 次独立 `OpenClipboard`，无序列号一致性保障。
- **建议**：在 `NetClip.Platform.Windows` 实现统一的原子 `WindowsClipboardGateway : IClipboardGateway`，单次 `OpenClipboard` 内完成序列号校验、隐私判定、智能格式优先级（Office 文本+HTML+RTF 优先于附带装饰位图）、`"PNG"`/`CF_DIBV5`/`CF_DIB` 与 `CF_HDROP` 读写。

### [High-F6] “迁移路径”仅修改指针文件而不迁移数据，重启后用户历史看似全部丢失
- **位置**：`src/NetClip.App/ViewModels/SettingsViewModel.cs:668-680`、`StoragePathResolver.cs:51-67, 108-130`
- **根因**：`MigrateDatabasePathAsync` 只写入 `storage.json`，**从未执行 WAL checkpoint 或拷贝 `netclip.db` 与 `images/` 目录**；便携模式下静默返回无提示；`storage.json` 非原子写入且 `Path.GetFullPath` 无异常保护，配置写坏直接导致无法启动。
- **建议**：实现真实迁移流程（`PRAGMA wal_checkpoint(TRUNCATE)` -> `SqliteConnection.BackupDatabase` -> 拷贝 `images/` -> 完整性校验 -> 原子替换 `storage.json`）；便携模式给出明确提示；对 OneDrive/Dropbox 等云同步目录发出 WAL 损坏风险警告。

### [High-F7] 撤销删除 (`RestoreAsync`) 与导出/导入 (`DataTransferService`) 静默丢失 v6 字段；修改文件路径会触发 UNIQUE 崩溃
- **位置**：`SqliteClipboardRepository.cs:549-598, 667-697, 749-791`、`DataTransferService.cs:66-87, 397-418, 489-509`
- **根因**：
  1. `RestoreAsync`（Undo）与 `ExportEntryDto` 均遗漏 Schema v6 新增的 4 列：`alias`、`is_from_lan`、`origin_device_name`、`origin_device_ip`。
  2. `UpdateTextEntryAsync` 发生哈希合并时丢失 `alias`、`hotkey_gesture`、`paste_count`。
  3. `UpdateFilePathsAsync` 直接 `UPDATE content_hash` 未处理 `UNIQUE` 冲突，重新定位文件若与已有记录路径一致直接抛 `SqliteException (19)` 崩溃。
- **建议**：补齐全部 v6 字段读写与合并逻辑，为 `UpdateFilePathsAsync` 加上事务冲突合并。

### [High-F8] 检索与文本转换存在多项逻辑错误
- **位置**：`SqliteClipboardRepository.cs:120-144, 267, 314-339`、`SchemaMigrator.cs:7, 344`、`SpecialPasteTransformer.cs:139-193`、`QueryPrefixParser.cs:33-89`
- **具体缺陷**：
  1. **`CaseSensitive + Wildcard` 搜索彻底失效**：`MatchesCaseSensitive` 用 `string.Contains` 把 `*`/`?` 当字面字符匹配，导致带通配符的区分大小写搜索恒返回 0 条。
  2. **`MatchesRegex` 遗漏 `Alias` 与 `OriginDeviceName`**，与其他搜索模式行为不一致。
  3. **FTS5 64K 字符静默截断**：超过 65,536 字符的大文本，64K 之后的内容用 `Contains` 搜索完全搜不到且无提示。
  4. **`SpecialPasteTransformer.FormatSql` 关键字二次破坏**：先替换 `LEFT JOIN` -> `\nLEFT JOIN`，后又被 `JOIN` 拆坏为 `\nLEFT \nJOIN`；`UNION ALL` 同样被 `UNION` 破坏。
  5. **`SpecialPasteTransformer.ToggleBase64` 误判英文单词**：`"test"`、`"code"`、`"data"`、`"user"`、`"name"` 等 4 字节倍数普通英文词会被错误 Base64“解码”成乱码。
  6. **`QueryPrefixParser` 误判 Unix 路径**：任何以 `/` 开头且 `/` 结尾的词（如 `/usr/local/bin/`）会被强行当作正则表达式解析；连续空格会被折叠。

### [High-F9] 全局与窗口内热键存在 ID 耗尽、按键不兼容、重绑丢失及冲突谎报
- **位置**：`WindowsGlobalHotkeyService.cs:15, 69-99, 128-147, 215-251`、`HotkeyParser.cs:45-141`、`SettingsViewModel.cs:94-95, 487-521`、`App.axaml.cs:169`
- **具体缺陷**：
  1. **Win32 热键 ID 耗尽**：每次 `HistoryChanged` 都触发 `UnregisterByPrefix("clip:")` 并递增 `_nextHotkeyId` 且从不回收。Win32 合法应用热键 ID 上限为 `0xBFFF`（剩余仅 29,115 个），长驻用户约 2,900 次复制后即耗尽失效。
  2. **`Enter` 键录制后必然注册失败**：`HotkeyRecorderBox` 和 `HotkeyParser` 均支持 `Enter`，但 `WindowsGlobalHotkeyService.TryMapVirtualKey` 未映射 `VK_RETURN (0x0D)`；同时缺失 `F13–F24`、OEM 标点、方向键、小键盘、`+` 键。
  3. **重绑失败破坏旧热键**：先 `UnregisterHotKey` 再尝试注册新热键，若新热键冲突（如 `Win+V` 错误 1409），原可用热键被永久丢失且不回滚。
  4. **录制热键时未暂停已注册全局热键**：在录制框按下已绑定组合键会直接触发 `WM_HOTKEY` 唤起窗口而非录进框内。
  5. **假冲突状态提示**：`SettingsViewModel.UpdateHotkeySummary()` 硬编码 `"无系统冲突"`；`MainWindowViewModel.ReportHotkeyRegistrationStatus` 漏掉 `PauseCapture`；5 个窗口内快捷键虽支持录制，但 `in_quick` 缺分支，且 `QuickPasteWindow` / `MainWindow` 均硬编码按键从未读取配置。

### [High-F10] 10+ 个设置项与交互为“假开关 / 静默失效 / 数值截断冲突”
| 设置项 / 功能 | 现状问题 | 代码位置 |
| :--- | :--- | :--- |
| `AutoDeduplicateAndPromote` | 永不读取，DB `UNIQUE` 永远强制去重提升 | `SettingsWindow.axaml:143`、`SqliteClipboardRepository.cs:63` |
| `AutoCompressLargeImages` | 仅改一行状态文案，实际始终保存未压缩 PNG | `SettingsWindow.axaml:998`、`AvaloniaClipboardGateway.cs:73` |
| `HoverBubblePreviewEnabled` | 从未读取，列表硬编码 `ToolTip.Tip="{Binding FullText}"` | `SettingsWindow.axaml:897`、`QuickPasteWindow.axaml:198` |
| `TrayBadgeAndSoundEnabled` | 从未读取，既无托盘角标也无提示音 | `SettingsWindow.axaml:902` |
| `WindowPositionMode.RememberLast` | `QuickPasteWindow.PositionWindow` 忽略该枚举，退回居中；`SaveWindowBoundsAsync` 0 调用 | `QuickPasteWindow.axaml.cs:72-119`、`MainWindowViewModel.cs:2067` |
| `AutoExpireDays` | 仅启动和保存设置时清理，常驻后台永不定时过期 | `ClipboardHistoryService.cs:84-91, 1075-1078` |
| 配额与延迟静默截断 | UI 允许 `MaxHistoryItems` 到 100,000、`PasteDelayMs` `0..1000`，后端静默截断为 `10,000` 和 `20..500` | `SettingsWindow.axaml:586,971`、`ClipboardHistoryService.cs:1036-1039` |
| 窗口透明度静默篡改 | 设置页允许 `60%`，在工作台/托盘切换监听状态会触发 `PersistPreferencesAsync` 将其静默改写为 `65%` | `MainWindowViewModel.cs:2472` |
| 局域网/手动/导入越界 | `IngestLanClipAsync`、`CreateManualTextClipAsync`、导入均不触发 `PruneOverflowAsync`，可无限突破历史条数上限 | `ClipboardHistoryService.cs:440-521, 614-685` |
| 自定义分组 CRUD 残缺 | 无法重命名分组（Repository 无接口），`DeleteGroupCommand` 在工作台 UI 未绑定 | `WorkbenchView.axaml`、`MainWindowViewModel.cs:1935` |
| 特殊粘贴菜单仅露出 6/16 | `SentenceCase`、`CamelCase`、`Slugify`、`PosixifyPaths`、`NewGuid` 等 10 种能力无入口 | `ClipboardContextMenuFactory.cs:105-122` |

### [High-F11] 局域网同步与多窗口协同交互的 8 个具体 Bug
1. **LAN 错误重试成功后错误横幅瞬间复活**：`RetryActiveLanErrorAsync` 置空 `ActiveLanSyncError` 后调用 `AddOrUpdatePeerAsync`，但 `LanSyncService.LastError` 从未清除，`PeersChanged` 立刻把旧错误重新刷回 UI（`MainWindowViewModel.Fluent.cs:221, 788-812`）。
2. **LAN `Files` 类型静默丢弃却返回成功**：`WireEnvelope` 无 `FilePaths` 字段，对端收包丢弃却回复 `CLIP_ACK`（`LanSyncService.cs:362-375, 555`）。
3. **UDP 发现与多网卡/注入缺陷**：向 `255.255.255.255` 广播在装有 WSL/Hyper-V/Docker/VPN 的 Windows 主机上常失败；`LocalDeviceName` 含 `|` 会破坏协议切分；系统版本硬编码 `"Windows 11"`、版本号硬编码 `"NetClip v2.4"`；TCP 绑定失败时仍启动 UDP 广播死端口。
4. **QuickPaste 与 Workbench 共享单例 ViewModel 导致状态污染**：两个窗口共用同一 `MainWindowViewModel`，工作台切到“置顶”会污染 `Ctrl+~` 弹出的 QuickPaste 列表；QuickPaste 选分组后回工作台点“全部剪辑”无法清除 `SelectedQuickGroupId`。
5. **工作台「立即粘贴 (Enter)」只复制不粘贴**：`HideAndPasteRequested` 仅在 `_quickPasteWindow.IsVisible` 时才读取目标窗口句柄，在工作台点击“立即粘贴”不会粘贴，却误报“已粘贴到当前应用”（`App.axaml.cs:209-211`）。
6. **Lightbox 交互缺陷**：点击「立即粘贴图片」按钮不关闭 `Topmost` 大图窗（仅按 `Enter` 会关窗）；点击「另存为 PNG」挂载在可能隐藏的 `MainWindow.StorageProvider` 上且同步 `File.Copy` 无反馈。
7. **`ClipEditorViewModel` 置顶耦合与非文本编辑丢失**：勾选/取消「永久置顶（永不自动清理）」强制同步 `IsPinned`；对图片/文件条目打开编辑器允许编辑文本区，保存时却静默丢弃。
8. **托盘子菜单发送陈旧条目 & “关于/检查更新”为假入口**：点击托盘局域网设备发送的是 `SelectedEntry`（可能为空或旧选中）而非最新剪辑；点击“关于 NetClip & 检查更新”实际打开 `OnboardingWindow`（且版本文案分别显示 `v1.0`、`v2.4.0` 与程序集 `1.0.0.0`）。

### [High-F12] Win32 底层逻辑反置与系统识别错误
1. **`WindowsAccentColorHelper` 通道反色**：`ColorizationColor` 回退项是 `0xAARRGGBB`（ARGB），代码按 `AccentColor` 的 `0xAABBGGRR`（ABGR）解包，导致红蓝通道互换（Windows 蓝 `#0078D4` 变成橙色 `#D47800`）（`WindowsAccentColorHelper.cs:20-30`）。
2. **`TryEnableRoundedGlassWindow` 反向禁用圆角**：方法名声称开启圆角，实际传入 `DWMWCP_DONOTROUND (1)`（`WindowsForegroundWindowService.cs:198-213`）。
3. **UWP / Win11 商店应用全识别为 `ApplicationFrameHost`**：未通过 `EnumChildWindows` 追踪子 `CoreWindow` 真实进程，且使用较重的 `Process.GetProcessById` 而非 `QueryFullProcessImageNameW`（`WindowsForegroundWindowService.cs:32-54`）。
4. **`WindowsRichClipboardFormatService` 截断二进制 RTF & 失败清空剪贴板**：`NormalizeClipboardFormatBytes` 用 `IndexOf(0)` 会截断含 `\binN` 嵌入式数据的 RTF；`TryWriteTextWithRichFormats` 在未校验前就 `EmptyClipboard()`，富文本失败后外部再次 `SetTextAsync` 触发双次更新。
5. **`WindowsStartupService` 忽略 Win11 `StartupApproved\Run`**：用户在任务管理器禁用自启后，NetClip 内重新开启会返回成功但系统仍拦截启动；且 `OpenSubKey` 在缺失 `Run` 键时失败、未防 `dotnet.exe` 路径写入。

---

## 五、架构债务、遗留死代码与隐藏副作用（Architecture & Tech Debt）

1. **巨型“僵尸”ViewModel（~1,800 行旧单窗体逻辑未清理）**：
   - `MainWindowViewModel.cs`（2,700+ 行）保留了大量已被 Fluent v2 取代的旧状态与命令：`AppScreenMode`（5 屏切换）、`CopyBuffers`、`AutoRules`、`AdvancedFilters`、`SourceAppFilterOptions`、`RichSourcePreviewMode`、`RecentTop4Entries`。
   - 这不仅导致阅读和维护成本飙升，还让每次 `RefreshAsync()` 额外白跑 5 次 SQLite 查询。
2. **危险的隐形副作用——后台仍在运行的种子 `AutoRules`**：
   - `SchemaMigrator` 默认种子插入了两条启用的自动规则（“JSON 结构自动入组”、“终端高频命令识别”），且每次捕获都会执行匹配并自动给条目分配 `GroupId`。
   - 根据 `ClipboardEntry.IsCleanupProtected` 定义，**只要条目有 `GroupId` 就永不自动清理**！但新版 UI 完全移除了自动规则管理页面，用户既看不到规则也无法关闭，会导致数据库体积随 JSON/命令行复制无限膨胀。
3. **其余未接线 / 死代码清单**：
   - `CopyBufferSlot` 全栈实现（表、仓储、服务、热键解析）在 UI 和热键注册中 0 引用。
   - `PluggablePlaceholderOcrService` 为唯一注册实现，UI 却标注“Windows OCR 文本提取”/“唤起内置 OCR”。
   - `Controls/SearchHighlight.cs`、`GlassAppearanceHelper.cs`、`WindowPlacementHelper.cs`、`PauseFor15MinutesCommand`、`CustomPasteRules` UI、`OnboardingViewModel.TriggerDittoImportCommand`、`ThemeCard` 样式（`SettingsWindow.axaml:724` 仍用 `ChipFilter`）、`Avalonia.Fonts.Inter` 包引用均未实际使用。

---

## 六、性能与内存瓶颈（Performance & Memory）

### [High-P1] UI 线程同步磁盘 I/O、图片解码与网络路径卡死
- **缩略图与全图解码阻塞 UI**：`ClipboardEntryViewModel.Thumbnail` / `FullImage` 在 XAML Getter 中同步打开 `FileStream` 并解码（`ClipboardEntryViewModel.cs:169-243`）。
- **图片选中时无条件全分辨率二次解码**：`SyncFluentInspectorForEntry`（`MainWindowViewModel.Fluent.cs:303`）每次选中图片都在 UI 线程同步再解码一份完整 `WriteableBitmap`，即便用户从未开启取色器。
- **HDROP 网络路径冻结 UI 15–30 秒**：`InspectFiles`（`ImageInspectionHelper.cs:204-235`）与 `AvaloniaClipboardGateway.cs:188-200` 在 UI 线程对每个文件路径同步调用最多 4 次 `File.Exists`/`Directory.Exists`；一旦历史中存在离线 SMB/UNC 路径（`\\server\share`），选中即假死。
- **剪贴板读取同步 `Thread.Sleep` 与 64 MB LOH 峰值**：`TryOpenClipboard` 在 UI 线程同步睡最高 200ms；`AvaloniaClipboardGateway` 在 UI 线程同步 PNG 编码 4K 截图；`TryReadFormatLocked` 读 HTML+RTF 可产生高达 64 MB 的 LOH 瞬时拷贝。

### [High-P2] Bitmap 释放竞态、全列表重建与大文本 LOH / ReDoS 爆炸
- **释放-绑定竞态**：`RefreshAsync` 每次清空并重建全部 100 个条目，且在 `Entries.Clear()` 之前调用 `old.Dispose()`；若后台捕获触发刷新时正打开 Lightbox，可能释放正在渲染的 `Bitmap`；`LightboxViewModel.Dispose()` 访问 `Entry.FullImage` 甚至会反向触发一次懒加载磁盘读图。
- **50 MB 文本触发数百 MB 分配**：
  - `ContentHashHelper.ComputeTextHash` 拼接 `"text:" + text` 再 `Encoding.UTF8.GetBytes`（50 MB 文本 -> ~200 MB LOH）；
  - `ContentHashHelper.BuildPreviewText` 与 `ClipboardEntryViewModel` 构造对全文执行 `.Replace().Split('\n')` 仅为了取前 2–4 行；
  - `ImageInspectionHelper.BuildHexDump` 对 50 MB 全文 `UTF8.GetBytes` 仅为了切片前 1024 字节；
  - `QuickPasteWindow.axaml:198` `ToolTip.Tip="{Binding FullText}"` 未截断，鼠标悬停大文本会触发 Avalonia 百万字符排版卡顿。
- **ReDoS 回溯风险**：
  - `SemanticClassifier.CodeKeywordRegex`（`SELECT\s+.+\s+FROM` 等）无 `matchTimeout`、无 `NonBacktracking`，在超长行上触发 O(N²) 卡死；
  - `SearchHighlightMatcher.WildcardToRegexPattern` 未合并连续 `***`，易触发指数级回溯；
  - `SqliteClipboardRepository` 正则搜索逐字段 250ms 超时 × 3 字段 × 全库行数且无总超时和 `RegexOptions.NonBacktracking`。

### [Medium-P3] SQLite 索引缺失、溢出删除变量上限与 `VacuumAsync` 连接池冲突
- **缺失索引**：`clipboard_entries(image_path)`（每次删图全表扫 `IsImageReferencedAsync`）、`hotkey_gesture`、未保护条目清理局部索引、`created_at_utc`、`(is_pinned, paste_count, last_used_at_utc)`、`auto_rules(target_group_id, is_enabled, priority)`。
- **`PruneOverflowAsync` 超限崩溃风险**：使用动态 `IN (@id0, @id1, ...)`，当调低历史上限或大批量导入超过 32,766 条时会触发 SQLite `too many SQL variables`；应改为单条 `DELETE ... WHERE id IN (SELECT ... LIMIT -1 OFFSET @keep) RETURNING image_path`。
- **`VacuumAsync` 无效/繁忙**：连接池启用时未清理空闲连接，导致 `wal_checkpoint(TRUNCATE)` 无法截断 WAL。
- **事务回滚 Bug**：全库 7 处 `catch` 块调用 `await tx.RollbackAsync(ct)`，若 `ct` 已取消会导致回滚失败；应固定传 `CancellationToken.None`。
- **图片临时文件竞态**：`LocalImageStorageService` 使用固定 `fullPath + ".tmp"`，并发保存同哈希图片会碰撞且异常遗留的 `.tmp` 永不清理。
- **LAN 广播串行与 Base64 膨胀**：`BroadcastClipAsync` 串行发送，1 台离线设备阻塞后续全部节点 6 秒；图片 Base64+JSON 膨胀 33% 且 47 MB 以上 PNG 即触发 64 MB 封包上限（与设置项 500 MB 冲突）。

---

## 七、UX、Windows 11 适配与无障碍不足（UX & Accessibility）

1. **窗口透明度误用 `Window.Opacity`**：`ThemeAppearanceService.cs:102` 直接设置整个 `Window.Opacity`，导致 60%–80% 透明度下文字、图标全部发灰发虚，而非仅让背景表面/Acrylic/Mica 半透明。
2. **4 个可调大小无边框窗体无法缩放**：`QuickPasteWindow`、`SettingsWindow`、`ClipEditorDialog`、`QuickPasteLightboxWindow` 均设为 `CanResize="True"` + `WindowDecorations="None"`，但仅 `MainWindow` 实现了边缘缩放命中检测。
3. **PNG 检视器缩放与取色偏差**：`WorkbenchView.axaml:845` 在 `ScrollViewer` 内使用 `RenderTransform` (`ScaleTransform`) 缩放不会撑大布局，放大 >100% 时直接裁切且无法滚动；`SampleImagePixel` 未扣除 `Stretch="Uniform"` 的黑边留白与缩放变换，导致非等比图片取色坐标偏移。
4. **光标跟随几乎在所有现代应用失效**：`GetGUIThreadInfo` 仅支持传统 Win32 `Edit`/`RichEdit`，在 Edge/Chrome/VS Code/Electron/Win11 新记事本/Windows Terminal/Office/JetBrains 中均返回 `null`；同时 `app.manifest` 缺少 `<dpiAwareness>PerMonitorV2</dpiAwareness>` 与 `<longPathAware>true</longPathAware>`。
5. **托盘弹窗多屏与透明区遮挡**：`TrayPopoverWindow` 固定 `Width="590"` 透明窗体在局域网子菜单收起时右侧留有 270px 不可见区域，且始终定位在主屏（忽略副屏任务栏）。
6. **无障碍（Accessibility）为零**：9 个视图全部缺失 `AutomationProperties.Name` / `HelpText`，纯图标按钮对屏幕阅读器完全不可见；`Controls.axaml` 缺少 `:focus-visible` 键盘焦点框样式。
7. **实时系统主题/强调色监听缺失**：`WindowsMessageWindow` 使用 `HWND_MESSAGE`，无法接收 `WM_DWMCOLORIZATIONCOLORCHANGED` / `WM_SETTINGCHANGE` 广播。
8. **小细节**：`SettingsViewModel.ApplyCustomAccentColor` 未校验非法十六进制输入仍报成功；`RollingFileLogger` 清理旧日志按字符串字典序排序（导致 `.10.log` 比 `.2.log` 更早被删）且同日按大小滚动时不触发清理。

---

## 八、测试覆盖、工程化与发布短板（Testing, CI/CD & Docs）

### 8.1 自动化测试盲区（“虚假安全感”风险）
当前 81 个 xUnit 测试中，**近半数集中在已下线的旧单窗体逻辑**（`AppScreenMode.DetailEdit/GroupsRules/Preferences`、`CopyBuffers`、`GlassAppearanceHelper`、`WindowPlacementHelper`），而真正交付给用户的模块几乎零测试：

- **0 测试的新 Fluent v2 ViewModels**：`SettingsViewModel`（786 行）、`MainWindowViewModel.Fluent.cs`（913 行）、`ClipEditorViewModel`、`LanPeerPairingViewModel`、`LightboxViewModel`、`OnboardingViewModel`。
- **0 UI / Headless 测试**：未引入 `Avalonia.Headless.XUnit`，XAML 加载、绑定、快捷键、右键菜单、拖拽、主题切换均无回归保护。
- **Win32 平台层极弱**：仅测了 4 个纯静态辅助函数，消息泵并发释放、热键 ID 回收与回滚、前景窗口粘贴守卫、强调色 ARGB/ABGR 解码全未覆盖。
- **LAN 与数据库边界缺失**：UDP 发现、大包/截断包/损坏 Base64、`SendOnly` 权限、`LastError` 清除、SQLite v3→v4→v5→v6 升级、损坏 `app_settings` JSON 恢复均无测试。

### 8.2 构建、发布与文档短板
- **版本元数据缺失**：`NetClip.App.csproj` 未配置 `<Version>` / `<AssemblyVersion>` / `<FileVersion>`，导致发布出来的 `NetClip.exe` 文件属性为 `1.0.0.0`，与 UI 内的 `v1.0` / `v2.4.0` 互相打架。
- **分发体验不成熟**：`.github/workflows/release.yml` 仅发布未签名 `.zip` 压缩包，易触发 Windows SmartScreen 拦截，无安装程序（MSIX / InnoSetup / Velopack），且托盘承诺的“检查更新”完全未实现。
- **CI 质量门禁偏松**：`Directory.Build.props` 设置 `<TreatWarningsAsErrors>false</TreatWarningsAsErrors>`；CI 未接入代码覆盖率（`coverlet`）、`dotnet format --verify-no-changes`、`dotnet list package --vulnerable` 安全扫描。
- **文档严重过时**：`README.md` 仍停留在旧版单悬浮窗介绍（写着默认热键 `Alt+V`、`Shift+Enter` 为不粘贴、未提及 Fluent v2 工作台/局域网同步/OCR/取色/Lightbox/多选合并粘贴/新快捷键体系）。

---

## 九、高价值增强方向与分阶段演进路线图

### 第一阶段（P0 — 安全止血、防崩防死锁与核心断线修复）✅ **已完成（2026-12-05）**
1. **安全加固**：
   - [x] `LanCryptoHelper` 升级 PBKDF2-HMAC-SHA256（100,000 次迭代 + 域分离盐）、拒绝空/弱密钥（`< 8` 位）、支持 AAD 认证、`ZeroMemory` 擦除派生密钥；
   - [x] `LanSyncService` 前置 `NCLP` Magic 校验防 64 MB 预分配 OOM DoS、加单连接头/体超时（5s/30s）与 16 并发连接上限、加 `±60s` 时间戳 + Nonce 去重防重放、强制校验对端 `SendOnly` 方向与白名单过滤 `NCER` 错误消息、拒绝 `Files` 类型并修复幂等 `DisposeAsync`；
   - [x] 新增 `ISecretProtector` + `WindowsDpapiSecretProtector`（`crypt32.dll` CurrentUser DPAPI，`dpapi:v1:` 前缀兼容旧明文）保护本地 SQLite 中的 PSK，导出配置 JSON 默认脱敏置空 `LanSyncSharedKey`；
   - [x] `LocalImageStorageService` + `DataTransferService` 封堵路径穿越（严格校验哈希 + 目录逃逸检查 + 重算图片哈希 + PNG 魔数校验）、Zip Bomb（64 MB 流式解压上限 + UTF-8 BOM 兼容）与随机 GUID 临时文件原子写入。
2. **稳定性与数据安全**：
   - [x] 修复 `WindowsMessageWindow.Invoke` 死锁、`WndProc` `try/catch` 隔离、`WindowsClipboardMonitor` 计时器释放竞态与 `AddClipboardFormatListener` 返回值校验；
   - [x] 修复 `WindowsRichClipboardFormatService` 使用有效 HWND 调用 `OpenClipboard` 与预校验格式；
   - [x] 全部 UI `async void`（`App`、`MainWindow`、`SettingsWindow`、`LanPeerPairingDialog`、`OnboardingWindow`、`QuickPasteLightboxWindow`）加统一异常捕获与用户状态提示，`OnUiThreadUnhandledException` 记录并恢复；
   - [x] 修复 `BringWindowToFront` 永久置顶 Bug（非置顶窗口立刻还原 `HWND_NOTOPMOST`）；
   - [x] 修复 `SqliteConnectionFactory` 改用 `SqliteCacheMode.Default` + 初始化单次 WAL，全库 `RollbackAsync` 改传 `CancellationToken.None`；
   - [x] 实现真实的“迁移路径” `StoragePathResolver.MigrateStorageDataAsync`（SQLite 在线 `BackupDatabase` + 拷贝 `images/*.png` + 校验非空 + 原子更新 `storage.json` + 非法路径字符拦截）；
   - [x] 补齐 `RestoreAsync`、`UpdateTextEntryAsync` 与导出/导入的 v6 缺失字段（`alias`、`is_from_lan`、`origin_device_name`、`origin_device_ip`），修复 `UpdateFilePathsAsync` UNIQUE 冲突与 `PruneOverflowAsync` 单语句防变量上限；
   - [x] 启动顺序调整：在展示引导页前即启动剪贴板监听与全局热键，增强 `AvaloniaClipboardGateway` TopLevel 回退获取。
3. **补通核心断线能力**：
   - [x] `QuickPasteWindow` 与 `WorkbenchView` 均接入 `ScrollViewer.ScrollChangedEvent` 触底触发 `LoadNextPageCommand`，解除 100 条硬限制；
   - [x] 修复 `WorkbenchView` 拖拽阈值触发 `ClipboardDragDropHelper.StartEntryDragAsync` 与侧边栏分组拖放接收；
   - [x] 将 `HideAndPasteRequested` 接入 `PasteExecutionCoordinator` 恢复 UIPI 管理员窗口提示，补通工作台回贴，`WindowsForegroundWindowService` 拒绝无效句柄、还原最小化窗口、轮询确认焦点命中后再 `SendInput` 并补齐左右修饰键/扫描码/Win&Alt 掩码键；
   - [x] 修复 `LanSyncService.LastError` 恢复在线自动清除、`WindowsAccentColorHelper` ARGB/ABGR 区分、`Enter`/`F13–F24`/OEM 热键映射、`0x0001..0xBFFF` 热键 ID 回收与重绑冲突回滚、`TryEnableRoundedGlassWindow` 修正为 `DWMWCP_ROUND`、`Win32Api` 补齐 `DllImportSearchPath.System32`。

### 第二阶段（P1 — 功能闭环与架构减负）✅ **已完成（2026-12-05）**
1. **拆分解耦 ViewModel 与查询减负**：
   - [x] `App.axaml.cs` 为 `QuickPasteWindow` 与 `MainWindow`（Workbench）分别实例化独立 `MainWindowViewModel`，彻底消除筛选/搜索/选中状态串扰；
   - [x] 新增 `IsFluentWindowMode` 快速通道，Fluent 多窗体模式下 `RefreshAsync` 跳过 5 条废弃旧单窗体 SQLite 查询（8 次降至 3 次）。
2. **统一原子原生 `WindowsClipboardGateway`**：
   - [x] 新增 `WindowsClipboardGateway`（有效 HWND `OpenClipboard`、单锁内原子隐私检查 + `CanUploadToCloudClipboard=0` 拦截局域网广播、`GetClipboardSequenceNumber()` 零开销自写回抑制与去重）；
   - [x] 原生支持 `"PNG"` 保留完整 32-bit RGBA 透明通道 + `CF_DIBV5`/`CF_DIB` 尺寸防爆转换、Office 文本+富文本优先于装饰位图、`CF_HDROP` + `Preferred DropEffect` 原生读写；彻底脱离 Avalonia `TopLevel` 窗口就绪依赖。
3. **补全开关与核心交互闭环**：
   - [x] 真生效：`AutoDeduplicateAndPromote`（控制 `UpsertAsync` 重复是否置顶）、`AutoExpireDays`（6 小时后台定时清理）、`HoverBubblePreviewEnabled`（+ 500 字符截断防卡顿）、`WindowPositionMode.RememberLast`（QuickPaste 坐标持久化与回显）、自定义窗口内快捷键（`InWindowShortcutMatcher` 接入 `QuickPasteWindow` 与 `MainWindow`，补齐 `in_quick` 录制）、`SettingsViewModel` 真实热键冲突计数与 HEX 校验；
   - [x] 补全分组重命名（`RenameGroupAsync` + 侧边栏右键菜单与内联编辑）与删除、全部 16 种特殊粘贴菜单入口、`CaseSensitive+Wildcard` 与 `MatchesRegex`（含 `Alias`/`OriginDeviceName` + `NonBacktracking`）、`FormatSql` 防 `LEFT JOIN`/`UNION ALL` 拆坏、`ToggleBase64` 防英文词误解码、`QueryPrefixParser` 防 Unix 路径误判正则、`WildcardToRegexPattern` 合并 `***`；
   - [x] 统一前后端配额与透明度范围（`MaxHistoryItems` `20..100000`、`PasteDelayMs` `0..1000`、`WindowOpacityPercent` `60..100`）、LAN/手动创建同步触发溢出修剪、解耦 `ClipEditorViewModel` 置顶与防清理并锁定非文本只读、修复 `LightboxViewModel` 点击粘贴自动关窗、修复托盘发送到局域网取最新条目、应用 `ThemeCard` 样式与 `NetClip.App.csproj` `1.0.0` 版本元数据。

### 第三阶段（P2 — 性能跃升、Win11 深度集成与体验精修，✅ 已完成 2026-12-05）
1. **异步化与零卡顿渲染**：
   - [x] 新增 `AsyncBitmapCache`（96 项有界 LRU 异步位图缓存 + 并发解码去重），解除 `ClipboardEntryViewModel` UI 线程同步图片解码阻塞；修复 `LightboxViewModel` 共享位图误释放竞态；取色器改为按需懒加载解码，并修复 PNG 检视器 `Stretch="Uniform"` 信箱坐标（`ImageInspectionHelper.ComputeUniformRenderedImageRect`）与真实可滚动缩放；
   - [x] HDROP 文件状态检测全面异步化（`InspectSelectedFilesAsync` + 5 秒超时与切换取消 + 单次 `File.Exists`/`Directory.Exists` 探测），杜绝离线 UNC 路径卡死 UI 线程；
   - [x] 重写 `ContentHashHelper.ComputeTextHash`（`IncrementalHash` + `ArrayPool<byte>` 流式分块零 LOH 分配）、`BuildCompactTextPreview` / `BuildNumberedCode` / `BuildHexDump`（`ReadOnlySpan<char>` 零 `Split` 截断扫描）、`SemanticClassifier`（`RegexOptions.NonBacktracking` + 100ms 超时 + 16 KB 启发式/512 KB JSON 上限）；
   - [x] SQLite Schema 升级至 **v7**，补全 6 项高频索引（`idx_entries_image_path`、`idx_entries_hotkey_gesture`、`idx_entries_unprotected`、`idx_entries_created_at`、`idx_entries_most_pasted`、`idx_auto_rules_group`）；`VacuumAsync` 前后清理连接池并执行 `wal_checkpoint(TRUNCATE)`；`RollingFileLogger` 改为按 `(DateOnly, Sequence)` 数值排序与日内分片裁剪并从最高序号续写；`LocalImageStorageService.CleanupOrphanImagesAsync` 移至后台线程池并清理超时 `*.tmp` 残留。
2. **Windows 11 原生体验升级**：
   - [x] 新增 `WindowsMediaOcrService` 并接入 `App.axaml.cs` DI，基于 Windows 10/11 内置 WinRT `Windows.Media.Ocr.OcrEngine` 实现零外部依赖、开箱即用的离线中英文 OCR；
   - [x] 在 `WindowsForegroundWindowService` 补齐 MSAA `OBJID_CARET` (`AccessibleObjectFromWindow` / `IAccessibleCaret.accLocation`) 光标跟随回退，支持 Chrome / Edge / VS Code / Electron / Office / Firefox 精准输入点定位；
   - [x] 使用 `OpenProcess` + `QueryFullProcessImageNameW` + `EnumChildWindows` 追踪 `ApplicationFrameHost` UWP 真实子进程名，替代高开销 `Process.GetProcessById`；
   - [x] 补全 `app.manifest` 的 `PerMonitorV2` DPI 感知与 `longPathAware`；新增 `BorderlessWindowResizeHelper`（静态缓存光标零分配）统一挂载至 5 个无边框窗体；`WindowsStartupService` 拒绝裸 `dotnet.exe` 并联动重置 Win11 `StartupApproved\Run`；`ThemeAppearanceService` 改为仅对半透明表面画刷应用透明度（保持文字与图标 100% 清晰）；`TrayPopoverWindow` 改为折叠 320px / 展开 590px 动态宽度 + 多屏光标所在屏定位；补齐 `Controls.axaml` 的 `:focus-visible` 键盘焦点框与主要图标按钮的 `AutomationProperties.Name`。

### 第四阶段（P3 — 产品竞争力增强与工程化闭环，✅ 已完成 2026-12-05）
1. **局域网同步 2.0**：
   - [x] 在 `LanSyncService` 升级二进制零膨胀帧协议（`NCLB` v2），截图 PNG 直接加密传输（消除 33% Base64 膨胀）并保持向后兼容 `NCLP` v1；
   - [x] `DiscoverPeersAsync` 升级为多网卡活动 IPv4 定向子网广播 + 全局广播；`BroadcastClipAsync` 补全有界并发限流（`SemaphoreSlim(4)`）；
   - [x] 新增 `LanPairingCodeHelper`（`NC2-...` 紧凑短配对码 + FNV-1a 校验）并接入 `LanPeerPairingViewModel` / `LanPeerPairingDialog.axaml` 一键解析填充。
2. **生产力进阶特性**：
   - [x] 新增零依赖词法高亮引擎 `SyntaxTokenizer` + 自适应浅/深主题 `SyntaxHighlightedTextBlock`，替换工作台单色 `SelectableTextBlock`（支持 JSON / SQL / C#/JS/TS/Python / CLI / URL / Unified Diff 彩色渲染 + 48 KB 性能保护）；
   - [x] 新增动态模板展开器 `TemplateExpander`（支持 `{{date}}`、`{{date:FORMAT}}`、`{{time}}`、`{{datetime}}`、`{{iso8601}}`、`{{unix}}`、`{{uuid}}`、`{{random:N}}`、`{{clipboard}}`、`{{machine}}`、`{{user}}`）并接入 `SpecialPasteTransform.ExpandTemplate`、右键菜单与工作台工具条；
   - [x] 新增 `SequentialPasteQueue` 顺序粘贴队列（勾选批量入队、工具栏实时剩余计数、FIFO 逐条推进粘贴）与 `TextDiffService` 行级 LCS 差异对比引擎（工作台一键对比两条文本并彩色展示 `+新增 / -删除`）。
3. **测试与交付工程化闭环**：
   - [x] 新增 `IUpdateCheckService` / `GitHubUpdateCheckService`（SemVer 比较 + GitHub Releases 最新版本检测 + 离线优雅降级），接入 `App.axaml.cs` DI 与引导/关于窗口“检查更新”，并统一界面版本标签为 `v1.0.0`；
   - [x] 加固 `.github/workflows/ci.yml`（`-p:TreatWarningsAsErrors=true`、`XPlat Code Coverage` 覆盖率采集、NuGet 漏洞包审计）与 `.github/workflows/release.yml`（Git Tag 自动 SemVer 注入 `-p:Version`）；全面重写 `README.md`；
   - [x] 新增 `tests/NetClip.Tests/P3CompetitivenessAndEngineeringTests.cs`（8 项端到端回归测试，覆盖 LAN 2.0 二进制帧、配对码、语法高亮、模板展开、顺序队列、Diff、更新检查及 Fluent v2 ViewModels）。

---

## 十、整改执行进度记录（Changelog）

| 阶段 | 状态 | 完成日期 | 验证指标 | 核心产物与回归测试 |
| :--- | :---: | :---: | :--- | :--- |
| **P0 安全止血与核心修复** | ✅ **已完成** | 2026-12-05 | Debug/Release `0 Error / 0 Warning`；`88 / 88` 单元测试通过；单文件 `publish/win-x64/NetClip.exe` (35.18 MB) 编译通过 | 新增 `ISecretProtector.cs`、`WindowsDpapiSecretProtector.cs`、`tests/NetClip.Tests/P0SecurityAndStabilityTests.cs`（7 项端到端回归测试）；加固并修复 21 个核心源文件 |
| **P1 功能闭环与架构减负** | ✅ **已完成** | 2026-12-05 | Debug/Release `0 Error / 0 Warning`；`93 / 93` 单元测试通过 | 新增 `WindowsClipboardGateway.cs`、`InWindowShortcutMatcher.cs`、`tests/NetClip.Tests/P1FunctionalAndArchitectureTests.cs`（5 项端到端回归测试）；完成 VM 解耦、原生剪贴板网关、搜索/转换/定时过期/分组重命名与全部 P1 UI 开关修复 |
| **P2 性能与 Win11 深度集成** | ✅ **已完成** | 2026-12-05 | Debug/Release `0 Error / 0 Warning`；`104 / 104` 单元测试通过 | 新增 `WindowsMediaOcrService.cs`、`AsyncBitmapCache.cs`、`BorderlessWindowResizeHelper.cs`、`tests/NetClip.Tests/P2PerformanceAndWin11Tests.cs`（11 项回归测试）；完成流式哈希/NonBacktracking 分类、SQLite v7 6 项索引、日志数值裁剪、WinRT 离线 OCR、MSAA 光标跟随、UWP 进程识别、PerMonitorV2、全窗体无边框缩放、表面级透明度、动态托盘宽度与键盘无障碍 |
| **P3 产品竞争力与工程化** | ✅ **已完成** | 2026-12-05 | Debug/Release (`TreatWarningsAsErrors=true`) `0 Error / 0 Warning`；`112 / 112` 单元测试通过 | 新增 `LanPairingCodeHelper.cs`、`SyntaxTokenizer.cs`、`SyntaxHighlightedTextBlock.cs`、`TemplateExpander.cs`、`SequentialPasteQueue.cs`、`TextDiffService.cs`、`IUpdateCheckService.cs`、`GitHubUpdateCheckService.cs`、`tests/NetClip.Tests/P3CompetitivenessAndEngineeringTests.cs`（8 项端到端回归测试）；完成 LAN 2.0 二进制无膨胀图像传输、多网卡子网发现、短配对码、语法高亮、模板变量、顺序粘贴队列、Diff 对比、真实更新检查、CI/Release 加固与 `README.md` 重写 |
