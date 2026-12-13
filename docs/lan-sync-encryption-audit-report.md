# NetClip 局域网同步与加密功能深度技术审计报告

> **审计日期**：2026-12-06  
> **最后更新**：2026-12-06（**全部 5 项 Critical、全部 6 项 High 安全/可靠性缺陷、4 项 High 核心功能以及多项 Medium/Low 体验与测试项已完成修复与补齐**；SQLite Schema 升级至 v8，Release `TreatWarningsAsErrors=true` 编译 `0 Error / 0 Warning`，全量单元测试 **`156 / 156` 通过**）  
> **审计基线**：.NET 10 + Avalonia 12.1 + SQLite WAL/FTS5 (Schema v7)，基于最新主线代码（含 P0–P3 及 UI Stage U1–U3 提交 `a530b51`）  
> **审计范围**：全链路覆盖局域网发现、配对码编解码、加密协议与密钥派生、静态密钥保护（DPAPI）、TCP/UDP 传输与重放防护、剪贴板入库/广播闭环、设置与 UI 交互，以及相关单元测试套件  
> **核心代码清单**：
> - `src/NetClip.Infrastructure/Sync/LanCryptoHelper.cs`、`LanSyncService.cs`
> - `src/NetClip.Core/Services/LanPairingCodeHelper.cs`、`ClipboardHistoryService.cs`
> - `src/NetClip.Core/Models/LanSyncModels.cs`、`AppSettings.cs`
> - `src/NetClip.Core/Abstractions/ILanSyncService.cs`、`ISecretProtector.cs`
> - `src/NetClip.Infrastructure/Data/SqliteLanPeerRepository.cs`、`SqliteSettingsRepository.cs`、`SqliteClipboardRepository.cs`、`DataTransferService.cs`、`SchemaMigrator.cs`
> - `src/NetClip.Platform.Windows/WindowsDpapiSecretProtector.cs`、`WindowsClipboardGateway.cs`、`WindowsClipboardPrivacyInspector.cs`
> - `src/NetClip.App/App.axaml.cs`、`ViewModels/LanPeerPairingViewModel.cs`、`SettingsViewModel.cs`、`MainWindowViewModel.Fluent.cs`、`OnboardingViewModel.cs`、`Services/ClipboardContextMenuFactory.cs`、`Views/LanPeerPairingDialog.axaml`、`SettingsWindow.axaml`、`WorkbenchView.axaml`、`TrayPopoverWindow.axaml`、`OnboardingWindow.axaml`
> - `tests/NetClip.Tests/FluentRedesignAndLanSyncTests.cs`、`P0SecurityAndStabilityTests.cs`、`P3CompetitivenessAndEngineeringTests.cs`、`UiP1FixesTests.cs`

---

## 一、执行摘要与健康度总览

### 1.1 总体评价

NetClip 已在早期原型基础上完成了 LAN Sync 2.0 的第一轮加固：引入了 AES-256-GCM + AAD 认证加密、`NCLB` 二进制图片帧、Windows DPAPI 静态密钥保护、短配对码（`NC2-...`）、多网卡定向 UDP 广播发现、并发连接上限以及 `CanUploadToCloudClipboard=0` 拦截，基本跑通了“发现 → 配对 → 握手 → 文本/图片单向或双向推送”的最小闭环。

但经过逐行代码审计与威胁建模后发现，当前实现在**密码学设计、协议安全性、DoS 防护、同步逻辑正确性、状态可靠性与日常多设备可用性**上仍存在**多处高危缺陷与明显功能短板**。其中若干问题属于**安全机制被绕过或未真正闭环**（如全局固定盐、未认证前 CPU/内存双重 DoS、同密钥自反射、主机名/未配对节点绕过 `SendOnly` 策略、客户端 `CLIP_ACK` 不验新鲜度、`IsFromLan` 永久阻断二次广播），且存在 **README / UI 文案与代码实现严重不符**（如宣称“每次加密使用随机盐”“SQLite 本地已加密”）以及**测试名宣称覆盖重放保护却未编写任何重放断言**的工程隐患。

### 1.2 分维度健康度评分卡

| 评估维度 | 当前健康度 | 已有基础 | 核心短板与风险 |
| :--- | :---: | :--- | :--- |
| **密码学与密钥管理** | ★★☆☆☆ (2.0/5) | AES-256-GCM 认证加密、DPAPI 落盘保护、导出配置脱敏 | 全局固定盐（与 README 宣称不符）、PBKDF2 10 万次偏低、无前向保密（PFS）、DPAPI 失败静默明文落盘、`NC2-` 明文主密钥拷贝缺剪贴板隐私标记 |
| **协议安全与抗攻击** | ★☆☆☆☆ (1.5/5) | 静态 AAD 分离请求/响应、入站时间窗 + Nonce 去重、错误码白名单 | 伪造 `NCLP` 魔数仍可触发 64 MB 预分配 OOM；无 `keyId` 逐密钥跑 PBKDF2 致 CPU DoS；自反射攻击；`SendOnly` / 已删节点可绕过；客户端不验 `CLIP_ACK` 时间戳 |
| **网络发现与传输质量** | ★★☆☆☆ (2.5/5) | 支持 `NCLB` 二进制图片帧、定向广播地址计算、并行广播限流 | 6 秒全局固定超时大包必败；500 MB 配置上限与 64 MB 帧上限错配；`ResolvePreferredLanHost` 易选 WSL/VPN 虚拟网卡；UDP 发现明文泄露信息且缺端口校验 |
| **状态与生命周期可靠性** | ★★☆☆☆ (2.5/5) | `SemaphoreSlim` 生命周期锁、幂等 `DisposeAsync` | `IsFromLan` 粘滞导致二次本地复制永不广播；端口绑定失败静默吞错；关闭时 `_daemonCts`/`_connectionGate` 销毁竞态；ViewModel 事件泄漏；配置导入误重置密钥 |
| **功能完整度与 UX** | ★★☆☆☆ (2.5/5) | 独立配对弹窗、设置页独立 Tab、托盘级联菜单、工作台错误横幅 | 无节点编辑、无心跳保活（在线态假绿点）、无自动写入系统剪贴板开关、无 `DeviceId`（DHCP 变 IP 失效）、无离线重试队列、单向配对码操作繁琐 |
| **测试覆盖与文档一致性** | ★★☆☆☆ (2.0/5) | 8 个测试方法覆盖加解密往返、`NCLB`、DPAPI、`SendOnly` | 测试名写明 `Replay` 却无任何重放测试；UDP 发现/并发广播/富文本传输/自反射/OOM 均为 0 测试；多处文案与真实实现矛盾 |

### 1.3 问题严重级别分布

| 级别 | 安全与代码缺陷 | 功能不完善与体验缺口 | 合计 |
| :--- | :---: | :---: | :---: |
| **Critical（严重 / 必须优先修复）** | 5 项 (`C1`–`C4`, `N1`) | 0 项 | **5 项** |
| **High（高优先级）** | 6 项 (`C5`–`C6`, `N2`–`N5`) | 4 项 (`F1`–`F4`) | **10 项** |
| **Medium（中优先级）** | 1 项 (`T1` 测试盲区) | 4 项 (`F5`–`F8`) | **5 项** |
| **Low（低优先级 / 工程打磨）** | 1 项 (`T2` 文档与文案一致性) | 1 项 (`F9`) | **2 项** |
| **总计** | **13 项** | **9 项** | **22 项** |

---

## 二、现有架构与端到端数据流全景

### 2.1 核心模块职责清单

| 分层 | 文件 | 职责与当前实现概要 |
| :--- | :--- | :--- |
| **加密原语** | `src/NetClip.Infrastructure/Sync/LanCryptoHelper.cs` | PBKDF2-HMAC-SHA256（静态盐 + 100,000 次迭代）派生 32 字节密钥；AES-256-GCM 加解密（`[12B Nonce][16B Tag][Ciphertext]`）；64-bit 指纹计算；随机密钥生成 |
| **配对码** | `src/NetClip.Core/Services/LanPairingCodeHelper.cs` | `NC2-` 前缀 Base64Url 编码 `[ver=2][port][host][name][sharedKey][FNV1a-32]` |
| **传输与协议引擎** | `src/NetClip.Infrastructure/Sync/LanSyncService.cs` | TCP `0.0.0.0:<port>` 监听（`NCLP` JSON 帧 / `NCLB` 二进制图片帧 / `NCER` 明文错误帧）、UDP `0.0.0.0:<port+1>` 明文广播发现、握手测试、单点发送与并发广播 |
| **静态密钥保护** | `src/NetClip.Platform.Windows/WindowsDpapiSecretProtector.cs` | 调用 `crypt32.dll` `CryptProtectData`/`CryptUnprotectData`（`CurrentUser` 作用域，前缀 `dpapi:v1:`）；非 Windows 回退为 `NullSecretProtector` |
| **持久化层** | `SqliteLanPeerRepository.cs` / `SqliteSettingsRepository.cs` / `SqliteClipboardRepository.cs` | `sync_peers` 表（`UNIQUE(host, port)`）、`app_settings` JSON、`clipboard_entries` 的 `is_from_lan`/`origin_device_*` 字段 |
| **剪贴板闭环** | `App.axaml.cs` / `ClipboardHistoryService.cs` / `WindowsClipboardGateway.cs` | 监听剪贴板变化 → 过滤隐私标记与 `CanUploadToCloudClipboard=0` → 异步 `BroadcastClipAsync`；接收端调用 `IngestLanClipAsync` 落库 |
| **交互层** | `LanPeerPairingViewModel.cs` / `SettingsViewModel.cs` / `MainWindowViewModel.Fluent.cs` / `OnboardingViewModel.cs` | 局域网扫描、短配对码复制/解析、握手测试、节点列表展示、错误横幅重试、托盘与右键菜单发送 |

### 2.2 当前端到端链路与薄弱点示意图

```mermaid
sequenceDiagram
    autonumber
    participant UserA as 设备 A (发送端)
    participant Net as 局域网 / 公共 Wi-Fi (不可信信道)
    participant UserB as 设备 B (接收端)

    Note over UserA,UserB: 阶段 1: UDP 发现 (明文无认证)
    UserA->>Net: UDP Broadcast :23444 "NETCLIP_DISCOVER_V1" (单Socket未按网卡绑定)
    UserB-->>UserA: 明文回复设备名/端口/OS版本 [泄露信息, 缺端口校验]

    Note over UserA,UserB: 阶段 2: 配对与静态密钥存储
    UserA->>UserA: NC2-配对码含明文主密钥 -> CopyTransientTextAsync [缺Win隐私标记, 进Win+V云剪贴板]
    UserA->>UserA: DPAPI 存库 [失败静默明文, 跨机静默置空]

    Note over UserA,UserB: 阶段 3: TCP 加密同步 (无会话协商 / 无前向保密)
    UserA->>UserA: 每次加密实时跑 PBKDF2(静态盐, 100k)
    UserA->>Net: [NCLP/NCLB][Len<=64MB][12B Nonce][16B Tag][Ciphertext] (全局静态AAD)
    Note over Net: 攻击点: 1) 伪造NCLP+64MB直接分配64MB LOH<br/>2) 无keyId触发N×100k PBKDF2 CPU DoS<br/>3) 截获后60s内反射回A自己
    UserB->>UserB: 查SQLite全量Peer + 逐个PBKDF2试解 + 仅按IP匹配SendOnly [主机名可绕过]
    UserB->>UserB: IngestLanClipAsync [不验PNG魔数/宽高, 不跑AutoRules, 不写系统剪贴板]
    UserB-->>UserA: 加密 CLIP_ACK [发送端未校验Timestamp与Nonce, 可被永久重放]
```

---

## 三、安全与密码学核心缺陷（Security & Cryptography Defects）

### [Critical-C1] ✅ 已修复 — 静态全局固定盐 + 偏低 KDF 迭代次数 + 弱口令门槛（且与 README 严重不符）

- **代码位置**：
  - `src/NetClip.Infrastructure/Sync/LanCryptoHelper.cs:17-20, 34-39`
  - `README.md:29`
- **缺陷详情**：
  1. **全局固定盐**：`LanCryptoHelper.DomainSalt` 硬编码为全局常量 `"NetClip-AES256GCM-PBKDF2-Salt-v2"`，所有 NetClip 用户、每次加密均复用同一个盐值。而 `README.md:29` 明确宣称*“每次加密使用随机盐与 96-bit Nonce”*，**文档与实际实现完全矛盾**。
  2. **迭代次数低于现代基线**：`Pbkdf2Iterations = 100_000`，低于 OWASP（2023+）对 PBKDF2-HMAC-SHA256 建议的 `600,000` 次，且未采用内存困难型 KDF（Argon2id）。
  3. **弱口令与熵强度不足**：`MinSharedKeyLength = 8` 允许用户输入如 `12345678` 等低熵弱口令；自动生成的 `GenerateRandomSharedKey()` 仅采样 `16` 字节（128-bit 熵，见 `LanCryptoHelper.cs:69`），未对齐 AES-256 所需的 256-bit 熵。
  4. **无域分离的密钥指纹**：`ComputeFingerprint`（lines 54-60）直接计算 `SHA256(derivedKey)`，而非使用独立域分离标签（如 `HMAC-SHA256(key, "NetClip-Fingerprint-v2")`）派生。
- **安全影响**：攻击者在局域网嗅探任意一个密文帧（即使仅几十字节的 `HANDSHAKE_REQ`）即可针对全球固定盐构建预计算表或 GPU 离线高速字典爆破，还原共享密钥后解密全部历史与未来剪贴板流量。
- **修复建议**：
  - 若继续支持用户口令，应在配对阶段生成随机 16 字节 Per-Pair Salt（或升级为 256-bit 高熵随机主密钥 + HKDF-SHA256 每会话随机盐派生子密钥）；
  - 若使用 PBKDF2 派生静态主密钥，至少提高至 600,000 次迭代并仅在密钥变更时缓存派生结果（切勿按帧重算），同时提高最小口令复杂度要求，将 `GenerateRandomSharedKey()` 扩充为 32 字节（256-bit）熵。

---

### [Critical-C2] ✅ 已修复 — 未认证前逐密钥实时 PBKDF2 暴力试解 + 每包查库导致严重 CPU DoS 与 UI 卡顿

- **代码位置**：
  - `src/NetClip.Infrastructure/Sync/LanSyncService.cs:626-651, 886-941`
  - `src/NetClip.Infrastructure/Sync/LanCryptoHelper.cs:75-125`
  - `src/NetClip.Infrastructure/Data/SqliteLanPeerRepository.cs:21-43`
  - `src/NetClip.App/ViewModels/SettingsViewModel.cs:398-401`、`LanPeerPairingViewModel.cs:79-97`
- **缺陷详情**：
  1. **服务端 CPU 放大 DoS**：协议帧头未携带任何非敏感密钥标识（`keyId`）。`HandleIncomingClientAsync` 每收到一个未认证 TCP 帧，都会：
     - 打开一次 SQLite 连接，执行 `SchemaMigrator.MigrateAsync` 并读取整张 `sync_peers` 表，对每一行执行 Windows DPAPI `CryptUnprotectData`；
     - 用本机 `_sharedKey` 调用 `LanCryptoHelper.Decrypt` → 实时执行 **100,000 次 PBKDF2-HMAC-SHA256**；
     - 失败后遍历全部 `peers`，对每个 Peer 的 `SharedKey` 再次执行 **100,000 次 PBKDF2**！
     - 假设配对了 9 台设备，攻击者每发送一个 **36 字节伪造 `NCLP` 垃圾包**，就会强制服务端执行 **1,000,000 次 SHA-256 迭代**；配合 16 个并发连接持续发包，瞬间占满全核 CPU 并耗尽 `MaxConcurrentConnections = 16`，导致合法同步彻底瘫痪。
  2. **UI 线程同步阻塞**：`SettingsViewModel.OnLanSharedKeyChanged` 和 `LanPeerPairingViewModel.OnSharedKeyChanged` 在用户每敲击一个字符时，直接在 UI 线程同步调用 `ComputeKeyFingerprint()` → `DeriveKey()` 执行 100,000 次 PBKDF2，造成明显打字卡顿。
- **修复建议**：
  - 在协议头中引入 8 字节非敏感 `keyId`（例如 `HMAC-SHA256(masterKey, "key-id")[..8]`）并纳入 AAD；服务端按 `keyId` O(1) 查表，不匹配直接断开，绝不线性试解；
  - 将 Peer 列表与派生后的密钥缓存于内存（`sync_peers` 变更时刷新缓存，销毁时 `ZeroMemory`），避免每包查库和重复 PBKDF2；
  - UI 指纹计算移至防抖 + 后台线程执行。

---

### [Critical-C3] ✅ 已修复 — 伪握手、缺失前向保密（No PFS）与客户端响应防重放缺口

- **代码位置**：
  - `src/NetClip.Infrastructure/Sync/LanSyncService.cs:39-41, 332-370, 472-491, 668-679, 762-768`
- **缺陷详情**：
  1. **无前向保密（No PFS）**：整个协议直接使用静态 PSK 派生的单一长期 AES-256-GCM 密钥加密所有载荷，未进行临时密钥协商（如 X25519 / ECDHE + PSK，或 TLS 1.3 PSK-DHE / Noise_PSK2）。一旦共享密钥在未来任意时刻泄露，攻击者之前录制的全部历史密文（包含密码片段、API Token、截图）均可被事后完整解密。
  2. **握手无 Challenge-Response 绑定**：`HANDSHAKE_REQ` 与 `HANDSHAKE_ACK` 不携带随机 Challenge，也没有绑定请求与响应的关联 ID。`TestHandshakeAsync`（lines 341-357）未校验响应 Nonce 是否唯一，也未验证 ACK 是针对本次 REQ 的应答；中间人可将 60 秒内任意一台使用同 PSK 设备的 `HANDSHAKE_ACK` 重放给客户端，伪造目标设备在线与身份。
  3. **`CLIP_ACK` 彻底无防重放与新鲜度校验**：`SendClipToPeerAsync`（lines 481-490）收到 `CLIP_ACK` 后，**既不校验 `IsTimestampFresh(ack.TimestampUtc)`，也不校验 Nonce 或关联的剪辑哈希**！中间人只需历史上录制过任意一次合法的 `CLIP_ACK`，即可在数月后拦截并丢弃所有 `CLIP_PUSH`，再将旧 `CLIP_ACK` 原样回放，欺骗发送端以为“同步成功、对端在线”。
- **修复建议**：
  - 升级协议至 **Noise_PSK2**（临时 X25519 密钥交换 + PSK 认证 + 双向单向传输密钥 `k_c2s` / `k_s2c` + 单调递增计数器 Nonce），或基于 **TLS 1.3** 双向证书指纹固定（mTLS Pinning）；
  - 过渡期至少在请求帧加入 16 字节随机 `RequestId / Challenge` 并要求 ACK 在加密载荷和 AAD 中回显绑定，且客户端对所有 ACK 强制校验 `RequestId`、时间戳与 Nonce。

---

### [Critical-C4] ✅ 已修复 — 伪造合法 Magic（`NCLP`/`NCLB`）仍可触发未认证 64 MB 预分配 OOM DoS

- **代码位置**：
  - `src/NetClip.Infrastructure/Sync/LanSyncService.cs:30, 32, 1006-1028`
- **缺陷详情**：
  - P0 阶段虽然将 Magic 校验提到了 `new byte[length]` 之前，但仅拦截了非 `NCLP`/`NCLB` 的头部（如测试中的 `"EVIL"`）。
  - 攻击者只需发送 **8 字节合法头部** `4E 43 4C 50 04 00 00 00`（`"NCLP"` + `67,108,864`），`ReadRawFrameWithTimeoutsAsync`（line 1020）便会在**零认证、零正文到达的情况下直接执行 `new byte[67_108_864]`** 分配 64 MB 大对象堆（LOH）数组并阻塞等待 30 秒（`IncomingBodyTimeout`）。
  - 并发打开 16 个连接（`MaxConcurrentConnections = 16`），攻击者仅用 **128 字节网络流量** 即可瞬间锁死 **`16 × 64 MB = 1 GB` 托管堆内存**，并循环重连持续制造内存峰值与 GC 冻结，甚至导致 OOM 崩溃。
  - 同时，帧长上限未区分握手小帧与数据大帧，也未受用户配置的 `MaxClipSizeMB` 约束。
- **修复建议**：
  - 实行**两阶段认证分帧**：所有连接必须先完成 **≤ 4 KB 的认证握手帧**（验证身份与会话密钥）后，才允许进入大数据帧接收；
  - 对未认证连接施加按源 IP 的速率限制（如每 IP 最多 2 并发）；
  - 大载荷采用流式分块（Chunked AEAD，例如每块 64 KB–256 KB 独立加密认证）或 `ArrayPool<byte>` 按实际读取增量扩容，彻底杜绝按未认证头部声明一次性 `new byte[64MB]`。

---

### [High-C5] ✅ 已修复 — 全局静态 AAD 导致自反射攻击与 `SendOnly` / 已删除节点权限绕过

- **代码位置**：
  - `src/NetClip.Infrastructure/Sync/LanSyncService.cs:39-41, 632-651, 681-689`
- **缺陷详情**：
  1. **同密钥自反射攻击（Self-Reflection）**：
     - `RequestAad` 为全局静态常量 `"NCLP|v2|REQ"`，不含发送方身份、接收方身份或会话角色；
     - 发送端在 `SendClipToPeerAsync` 发出帧时，**从未把自身发出的 Nonce 写入 `_seenNonces`**；
     - 多设备通常共用本机默认 `LanSyncSharedKey`（`LanPeerPairingViewModel` 构造时默认填入本机密钥）。攻击者截获主机 A 发往主机 B 的 `CLIP_PUSH` 后，60 秒内直接转发回主机 A 自己的端口 → 主机 A 用自己的 `_sharedKey` 解密通过 → Nonce 未见过 → **A 把自己刚发出的剪辑当成外部局域网推送重新入库并标记 `IsFromLan = true`**！
  2. **已移除设备 / 未配对设备仍可任意推送（未强制校验设备白名单）**：
     - 服务端首先用本机 `_sharedKey` 试解（line 633），解密成功后通过 `peers.FirstOrDefault(p => p.Host == remoteIp)` 查找 `matchedPeer`；
     - 若某设备从未配对，或已被用户从信任列表删除，只要其仍持有旧 `_sharedKey`（删除节点并不会自动轮换 `_sharedKey`），`matchedPeer` 为 `null`，第 684 行 `if (matchedPeer is not null && matchedPeer.Direction == LanSyncDirection.SendOnly)` 直接放行！
  3. **主机名/域名配对直接绕过 `SendOnly` 限制**：
     - 配对界面明确支持填写计算机名（如 `WORKSTATION-02`）。但入站时 `remoteIp` 为纯 IP 字符串（如 `192.168.1.65`），`string.Equals(p.Host, remoteIp)` 必然为 `false` → `matchedPeer` 为 `null` → **`SendOnly` 阻断完全失效**！
  4. **非 `_sharedKey` 分支未校验源 IP 且同密钥多节点错配**：
     - lines 641–650 逐个尝试 `p.SharedKey` 时不校验来源身份；若两台设备使用相同密钥但策略不同（一台 `SendOnly`、一台 `Bidirectional`），按数据库顺序匹配到第一条即中止，导致权限判定错乱。
- **修复建议**：
  - 为每台设备生成持久化唯一 `DeviceId`（UUID），纳入协议帧与 AAD（`senderDeviceId || receiverDeviceId || direction`），拒绝 `senderDeviceId == localDeviceId` 的任何入站帧；
  - 对 `CLIP_PUSH` 强制执行严格白名单策略：仅接受已在 `sync_peers` 中注册且 `Direction != SendOnly` 的设备（按 `DeviceId` 匹配而非纯字符串 `Host == remoteIp`）；
  - 为每对设备分配独立共享密钥（Per-Peer PSK）或在移除共用密钥设备时提示一键轮换本机密钥。

---

### [High-C6] ✅ 已修复 — 静态密钥保护降级、非托管内存残留、`NC2-` 配对码云剪贴板泄露与误导性加密文案

- **代码位置**：
  - `src/NetClip.Platform.Windows/WindowsDpapiSecretProtector.cs:49-64, 70-76, 97-158`
  - `src/NetClip.App/ViewModels/SettingsViewModel.cs:610-624`
  - `src/NetClip.App/ViewModels/MainWindowViewModel.Fluent.cs:84`
  - `src/NetClip.Core/Services/LanPairingCodeHelper.cs:46-76`
  - `src/NetClip.App/App.axaml.cs:125`
- **缺陷详情**：
  1. **DPAPI `Protect` 失败静默明文落盘**：`WindowsDpapiSecretProtector.Protect`（lines 49-64）当 `CryptProtectData` 返回 `false` 时，不抛异常也不记录任何日志，直接 `return plaintext;` 将明文密钥写入 SQLite！
  2. **跨机迁移 / 便携模式（`portable.flag`）下静默丢失全部密钥**：DPAPI 绑定当前 Windows 用户凭据。若用户使用便携模式将目录拷贝至另一台电脑，或重装系统迁移 `netclip.db`，`Unprotect` 解密失败后静默返回 `string.Empty`（line 134），无任何错误提示；用户一旦保存设置就会用空值/新密钥覆盖原有 DPAPI 密文。
  3. **非托管密钥内存未擦除**：`WindowsDpapiSecretProtector` 在 `finally` 块中只擦除了托管数组 `inputBytes` / `plainBytes`，却直接调用 `Marshal.FreeHGlobal(inPtr)` 与 `LocalFree(outBlob.pbData)`，**未在释放前清零非托管堆中的明文密钥字节**。
  4. **`NC2-` 明文短配对码复制未附带 Windows 隐私标记，直接泄露至 Win+V 云剪贴板**：
     - `LanPairingCodeHelper` 将明文主密钥直接 Base64Url 编码（无加密、无过期时间、非一次性）；
     - `SettingsViewModel.CopyLocalPairingCodeAsync` 调用 `_historyService.CopyTransientTextAsync(code)` 仅抑制了 NetClip 自身捕获，**未写入 `ExcludeClipboardContentFromMonitorProcessing` / `CanIncludeInClipboardHistory=0` / `CanUploadToCloudClipboard=0` 剪贴板格式**，导致 Windows 11 系统剪贴板历史（Win+V）与微软云同步、第三方剪贴板工具、RDP 远控剪贴板直接捕获并上传包含 AES 主密钥的配对码！
     - 此外，在设置页点击“显示”后手动 `Ctrl+C` 复制密钥输入框内容时，甚至会被 NetClip 自身捕获入库并自动广播给局域网其他节点！
  5. **UI 虚假宣称“SQLite 本地已加密”**：`MainWindowViewModel.Fluent.cs:84` 的 `QuickPasteFooterStatus` 显示 `"剪贴板监听中 · SQLite 本地已加密"`，但实际数据库使用普通未加密 SQLite（非 SQLCipher），所有剪贴板历史文本、富文本、截图文件均明文存盘，严重误导用户对本地隐私保护的预期。
  6. **非 Windows 平台明文落盘**：`App.axaml.cs:125` 在非 Windows 环境直接回退为 `NullSecretProtector.Instance`。
- **修复建议**：
  - `WindowsDpapiSecretProtector.Protect` 失败时应记录错误并抛出异常（Fail-Closed），禁止静默明文落盘；`Unprotect` 失败时返回明确的状态/结果以便 UI 提示用户重新配对或输入密钥；释放 `inPtr`/`outBlob.pbData` 前用 `Marshal.Copy` 全零覆写；
  - `CopyTransientTextAsync` 增加 `isSensitiveSecret` 参数，写入 `CF_UNICODETEXT` 时同时写入 Windows 隐私与禁止云同步格式标记；
  - 配对码改造为**一次性限时配对令牌**（带 TTL 如 5 分钟 + 临时握手交换长期密钥），而非永久明文导出主密钥；
  - 修正 `QuickPasteFooterStatus` 文案为准确描述（如“SQLite 本地存储 · 局域网传输 AES-256 加密”），或真正引入 SQLCipher / 应用层字段加密。

---

## 四、局域网同步协议、网络与并发可靠性缺陷

### [Critical-N1] ✅ 已修复 — `IsFromLan` 永久粘滞 Bug：曾经从局域网接收过的内容，本机再次复制将永远无法自动广播

- **代码位置**：
  - `src/NetClip.Infrastructure/Data/SqliteClipboardRepository.cs:66-72`
  - `src/NetClip.Core/Services/ClipboardHistoryService.cs:249-290`
  - `src/NetClip.App/App.axaml.cs:493-499`
- **根因链路**：
  1. 设备 B 通过局域网向设备 A 推送文本 `"git pull --rebase"`，入库后设备 A 中该 `content_hash` 记录的 `is_from_lan = 1`。
  2. 后续用户在设备 A **本地**再次复制 `"git pull --rebase"`，触发 `CaptureCurrentClipboardAsync()` → `_repository.UpsertAsync(entry)`（此时 `entry.IsFromLan == false`）。
  3. `SqliteClipboardRepository.UpsertAsync`（line 70）执行：
     ```sql
     is_from_lan = CASE WHEN excluded.is_from_lan = 1 THEN 1 ELSE clipboard_entries.is_from_lan END
     ```
     导致冲突更新后继续保留旧记录的 `is_from_lan = 1`，随后 `GetByIdInternalAsync` 返回的 `saved.IsFromLan` 仍为 **`true`**！
  4. `App.axaml.cs:494` 判定广播条件：
     ```csharp
     if (captured is not null && !captured.IsFromLan && captured.AllowLanBroadcast && ...)
     ```
     由于 `captured.IsFromLan` 为 `true`，条件恒为 `false`，**该内容从今往后在本机无论重新复制多少次，都永远不会自动广播给任何局域网设备**！
- **修复建议**：
  - 区分“历史记录的原始来源属性（持久化 `IsFromLan`）”与“本次事件是否由本地剪贴板捕获触发（瞬态事件语义）”；`CaptureCurrentClipboardAsync` 本身只由本地系统剪贴板触发，应始终标记本次捕获允许广播（只需依赖 `AllowLanBroadcast` 与接收端防回环抑制，不应复用数据库旧记录的 `saved.IsFromLan`）。

---

### [High-N2] ✅ 已修复 — 接收端载荷校验缺口与发送端超时/体积上限错配

- **代码位置**：
  - `src/NetClip.Infrastructure/Sync/LanSyncService.cs:30, 452, 704-755`
  - `src/NetClip.Core/Services/ClipboardHistoryService.cs:653-715`
  - `src/NetClip.Infrastructure/Storage/LocalImageStorageService.cs:16-47`
  - `src/NetClip.Core/Models/AppSettings.cs:38`
- **缺陷详情**：
  1. **接收图片未验证 PNG 魔数与宽高边界**：`LanSyncService` 接收 `NCLB` 或 `ImageBase64` 图片后直接交给 `IngestLanClipAsync` → `SavePngAsync` 写入 `.png` 文件，完全未校验 `89 50 4E 47 0D 0A 1A 0A` 魔数，也未校验 `ImageWidth`/`ImageHeight` 合法性（如负数、0 或 `1000000`），恶意或异常对端可注入伪造图片破坏本地存储或导致渲染异常。
  2. **富文本 `AdditionalFormats` 无前置配额保护且仍走 Base64**：lines 718–737 在检查 `MaxClipSizeBytes` 之前就无上限地将所有 `WireFormatDto` 全部 Base64 解码到内存；且富文本载荷未纳入 `NCLB` 二进制帧，存在 33% 体积膨胀。
  3. **发送端 6 秒固定总超时对大剪辑极易失败**：`SendClipToPeerAsync`（line 452）将连接、加密、传输、对端解密入库与 ACK 全流程锁死在 6 秒内，Wi-Fi 环境下传输 15–50 MB 截图或对端 CPU 繁忙时频繁误报超时。
  4. **500 MB 配置上限与 64 MB 协议硬上限错配**：设置允许 `MaxClipSizeMB` 调至 `500`，但 `LanSyncService.MaxPacketBytes` 硬编码为 `64 MB`，且发送端不做预检；发送超限剪辑时，接收端在 `ReadRawFrameWithTimeoutsAsync`（line 1015）静默断开连接，发送端只看到含糊的 `CONNECTION_CLOSED`。
  5. **未知帧 `Type` 静默断开**：`HandleIncomingClientAsync` 仅处理 `HANDSHAKE_REQ` 和 `CLIP_PUSH`，遇到未知 `Type` 时既不返回 `PROTOCOL_ERROR` 也不记录警告日志。
- **修复建议**：
  - 接收端对图片强制校验 PNG 魔数与最大宽高（如 `<= 16384`），对 `Formats` 限制最大条数（如 8 条）和总解码字节上限；
  - 将超时拆分为**连接超时（3–4s）+ 按帧大小动态计算的传输超时（如基础 8s + 每 MB 加 1s，上限 60s）**；
  - 发送前预检帧大小是否超过协议上限，超限时直接返回清晰的 `CLIP_TOO_LARGE` 错误码而非盲发后被断连。

---

### [High-N3] ✅ 已修复 — UDP 发现机制与本机 IP 选取存在多网卡/虚拟网卡陷阱及安全隐患

- **代码位置**：
  - `src/NetClip.Infrastructure/Sync/LanSyncService.cs:213-300, 807-884`
  - `src/NetClip.App/ViewModels/SettingsViewModel.cs:626-653`
- **缺陷详情**：
  1. **`ResolvePreferredLanHost()` 极易选中虚拟网卡 IP 导致 `NC2-` 配对码失效**：
     - 开发者常用的 Windows 11 环境普遍存在 WSL2 (`vEthernet (WSL)`)、Hyper-V (`Default Switch`)、VMware (`VMnet1`/`VMnet8`)、VirtualBox Host-Only、Docker 或 VPN 适配器；
     - `SettingsViewModel.ResolvePreferredLanHost()` 仅排除了 `Loopback`、`Tunnel` 和 `169.254.*`，直接返回第一个 IPv4 地址（**未优先选择存在默认网关的物理以太网/Wi-Fi 网卡，也未过滤虚拟网卡**），导致一键生成的短配对码包含不可达的内网虚拟 IP（如 `172.x.x.1`），跨机配对直接超时失败。
  2. **多网卡 UDP 发现单 Socket 路由不可靠**：`DiscoverPeersAsync` 仅创建一个绑定在 `0.0.0.0:0` 的 `UdpClient`，对每个子网定向广播地址发送探测包时受 Windows 默认路由表影响，在多网卡/VPN 环境下可能走错出口网卡或收不到回包；同时 `GetDirectedBroadcastAddresses()` 未排除 `Tunnel` 与无网关虚拟适配器。
  3. **UDP 响应缺乏边界校验与容量上限**：
     - 任何局域网主机可明文探测到设备名、OS 版本与 TCP 端口；
     - 解析响应时（line 260）未校验 `remoteTcpPort` 是否在 `1..65535` 范围内，且 `found` 字典无最大条目上限，恶意主机泛洪伪造响应可撑爆列表与内存。
  4. **同名同端口自我过滤误伤**：lines 269–273 仅通过 `remoteName == LocalDeviceName && remoteTcpPort == ListenPort` 排除本机，若两台主机同名且同端口则互相不可见；若本机刚改名未重启监听则会把自己扫描出来。
  5. **跨端口无法发现**：发现端口硬编码为 `TargetPort + 1`，若两台设备监听不同 TCP 端口，互相完全无法发现。
- **修复建议**：
  - 网卡筛选按优先级打分：**存在有效 IPv4 默认网关 + 物理网卡（Ethernet/Wireless80211）+ 排除常见虚拟网卡描述词（WSL/Hyper-V/VMware/VirtualBox/vEthernet/TAP/TUN）**，并在 UI 提供“本机对外 IP 选择下拉框”；
  - UDP 发现改为**按每个合格网卡分别绑定源 IP 的 `UdpClient` 发送定向广播**，校验返回端口 `1..65535` 并限制最大发现数（如 64）；
  - 为每台设备引入唯一 `DeviceId` 精确排除本机，并支持固定标准发现端口或 mDNS (`_netclip._tcp.local`) 实现跨端口发现。

---

### [High-N4] ✅ 已修复 — 默认开放全网卡 `0.0.0.0` 监听 + `ReuseAddress` 端口劫持风险 + 首次引导默认开启

- **代码位置**：
  - `src/NetClip.Infrastructure/Sync/LanSyncService.cs:122-123, 140-141`
  - `src/NetClip.App/ViewModels/OnboardingViewModel.cs:27`
- **缺陷详情**：
  1. **不安全默认配置**：`OnboardingViewModel` 默认 `EnableLanDiscovery = true`（line 27），新用户直接点“开始使用”即在后台开启 `0.0.0.0:23443` TCP 与 `0.0.0.0:23444` UDP 监听。
  2. **无网络配置文件（公共/专用网络）感知**：在咖啡馆、机场、酒店等公共 Wi-Fi 下，NetClip 依然全网卡监听并明文回复 UDP 发现探测，暴露设备名与系统信息，并承接公网/公共子网扫描攻击。
  3. **Windows `SO_REUSEADDR` 安全隐患**：在 Windows 上设置 `SocketOptionName.ReuseAddress = true`（lines 123, 140）允许其他普通权限本地进程抢占/劫持同一端口。
- **修复建议**：
  - 首次引导默认将 `EnableLanDiscovery` 改为 `false`（显式 Opt-in），或启用时提示用户确认当前为受信任局域网；
  - Windows 上检测网络类别（`NetworkListManager` / `NLM_NETWORK_CATEGORY`），当仅处于 Public 网络时提供自动暂停监听或拒绝发现响应的保护选项，并允许指定绑定网卡/仅限 RFC1918 私有网段连接；
  - Windows 下 TCP 监听移除 `ReuseAddress = true`，改用 `ExclusiveAddressUse = true`。

---

### [High-N5] ✅ 已修复 — 生命周期、并发竞态与配置状态同步缺陷（共 8 处）

- **代码位置与清单**：
  1. **`StartAsync` 端口绑定失败静默吞错**（`LanSyncService.cs:129-134, 145-148`，`SettingsViewModel.cs:860-863`）：TCP/UDP 端口被占用时仅写 Warning 日志，不向上报告错误也不更新 `LastError`，UI 仍显示“已启用局域网同步（TCP :23443）”。
  2. **`StartAsync` 自动生成的随机密钥未回写数据库**（`LanSyncService.cs:112-114`，`App.axaml.cs:483-486`）：当 `AppSettings.LanSyncSharedKey` 为空时，服务端在内存中临时生成新密钥运行，但从未写回 `AppSettings`，导致设置页显示另一套随机密钥，与后台实际运行密钥永久错位。
  3. **`ImportSettingsJsonAsync` 覆盖并破坏本机已有配对密钥**（`DataTransferService.cs:90, 95-113`，`SettingsViewModel.cs:758-767`）：导出配置时脱敏置空 `LanSyncSharedKey`，导入该配置文件时 `LoadFromSettings` 见空即重新生成随机密钥，保存后直接导致所有已配对设备全部断联。
  4. **`StopCoreAsync` / `DisposeAsync` 存在 `ObjectDisposedException` 并发竞态**（`LanSyncService.cs:572-582, 1132-1165`）：等待 Accept 循环仅 300ms 后直接销毁 `_daemonCts` 和 `_connectionGate`，仍在执行的 `HandleIncomingClientAsync` 任务随后调用 `CreateLinkedTokenSource(ct)` 或 `_connectionGate.Release()` 会抛出未处理异常。
  5. **`MainWindowViewModel.AttachFluentServices` 事件订阅泄漏**（`MainWindowViewModel.Fluent.cs:227-237` vs `MainWindowViewModel.cs:2754-2780`）：注册到单例 `ILanSyncService` 的三个匿名 lambda 事件处理器未在 `Dispose()` 中退订；且 `_mainViewModel` 与 `_quickPasteViewModel` 同时订阅导致重复刷新。
  6. **`OnboardingViewModel` 关闭局域网同步未调用 `StopAsync()`**（`OnboardingViewModel.cs:143-146`）：手动重开引导向导取消勾选局域网同步并完成后，后台监听仍在运行。
  7. **重放缓存 `_seenNonces` 超阈值无界增长**（`LanSyncService.cs:790-805`）：当 2 分钟内累计条目超过 `MaxReplayCacheEntries (4096)` 时，清理后数量仍未下降，但代码继续 `TryAdd` 导致内存无界增长。
  8. **细粒度状态与回退不一致**：
     - `MainWindowViewModel.Fluent.cs:1173`（`RetryActiveLanErrorAsync`）重试握手时未像 `SettingsViewModel.cs:684` 那样在 `peer.SharedKey` 为空时回退本机密钥；
     - `MainWindowViewModel.SyncFromSettings`（`MainWindowViewModel.cs:2543`）未通知 `LanListenPortBadge` 更新，改端口后托盘与工作台错误卡显示旧端口；
     - `SettingsViewModel.CopyLocalPairingCodeAsync` 直接使用界面未保存草稿中的端口/密钥生成配对码，用户未点保存时对端立刻连接必失败；
     - `App.axaml.cs:494` 自动广播未校验 `_lanSyncService.IsRunning`。

---

## 五、功能不完善与用户体验短板（Incomplete Features & UX Gaps）

### [High-F1] ✅ 已补齐 — 无法编辑已配对节点（修改 IP/密钥/方向只能删除重建）

- **现状**：`SettingsWindow.axaml:730-760` 中，已配对设备列表每项仅提供一个“删除”图标按钮，无“编辑”、无“单独测试连接”、无“临时启用/禁用开关”。
- **痛点**：
  - 局域网 DHCP 变 IP、对端更换端口、轮换密钥或调整同步方向（双向 ↔ 仅发 ↔ 仅收）时，必须先删除节点再重新完整填写配对；
  - 点击错误卡片上的“核对同步密钥”按钮（`SettingsWindow.axaml:716`），打开的是空白的“新增节点弹窗”而非预填了该出错节点的编辑界面。

### [High-F2] ✅ 已补齐 — 缺乏心跳保活与在线态同步，`IsOnline` 与在线计数长期失真

- **现状**：整个 `LanSyncService` 无任何后台定期心跳/在线探测机制；入站收到合法 `HANDSHAKE_REQ` 或 `CLIP_PUSH` 时也不会将对应 Peer 的 `is_online` 更新为 `true`。
- **痛点**：
  - 软件重启后，数据库里上次残留的 `is_online = 1` 继续显示绿点“在线”，即便对端早已关机；
  - 设为 `ReceiveOnly`（仅接收对端）的节点，本机永远不主动推剪辑给它，因此其在线状态和延迟永远不会更新；
  - 对端恢复上线后，UI 不会自动转绿，必须手动点重试或等下一次复制触发。

### [High-F3] ✅ 已补齐 — 缺乏“接收后自动写入系统剪贴板”与精细化同步控制策略

- **现状**：
  - 收到局域网剪辑后，仅写入本地 SQLite 数据库并在工作台状态栏闪现提示（窗口隐藏到托盘时用户完全无感知）；
  - 只要开启 `LanSyncEnabled`，所有本地复制的文本和图片（除 `CanUploadToCloudClipboard=0` 外）就会无条件自动广播给所有非 `ReceiveOnly` 节点。
- **缺失能力**：
  1. **“收到局域网剪辑自动写入系统剪贴板”开关**（配防回环标记）：实现真正的跨设备“A 机 `Ctrl+C` → B 机直接 `Ctrl+V`”无缝流转；
  2. **“自动广播开关”与“手动发送模式”分离**：允许用户开启监听接收，但仅在右键/托盘手动发送敏感内容，避免误把本机复制的临时密码/隐私信息自动群发到局域网；
  3. **按类型与体积过滤同步**：例如“不同步超过 5 MB 的大图片”“仅自动同步纯文本”“按来源应用黑名单禁止广播”；
  4. **到达通知反馈**：将 `TrayBadgeAndSoundEnabled` 或可选系统 Toast 通知接入 `ClipReceivedFromPeer`，让后台常驻用户感知已收到跨机剪辑。

### [High-F4] ✅ 已补齐 — 缺乏设备唯一身份（`DeviceId`），DHCP IP 变化即导致配对失效

- **现状**：`sync_peers` 表以 `UNIQUE(host, port)` 为唯一标识（`SchemaMigrator.cs:327`），协议中仅传递可变 `DeviceName` 字符串。
- **痛点**：笔记本电脑休眠唤醒、切换 Wi-Fi/有线或路由器租约过期后 IP 变化，原配对节点永久失联；重新发现配对会产生同名重复记录；同时尚不支持 IPv6 链路本地/ULA 局域网地址同步。
- **建议**：为每台安装实例生成持久化 `DeviceId`（UUID），以 `DeviceId` 作为逻辑主键；UDP 发现/入站握手时若认证通过且 `DeviceId` 匹配，自动刷新该节点的最新 `Host` 与 `Port`（Auto-Roam）。

### [Medium-F5] ✅ 已补齐 — 无离线重试队列，且单台设备关机引发高频“连接异常”误报风暴

- **现状**：`BroadcastClipAsync` 失败即永久丢弃，不入重试队列；且任何一次超时或拒绝连接都会立即写入 `LastError` 并弹出醒目的红色“无法与对端节点建立加密通道”异常卡片。
- **痛点**：在 2–3 台设备日常协作中，只要有一台电脑处于关机/休眠状态，用户每次按下 `Ctrl+C` 都会触发 6 秒超时并在工作台与设置页持续弹出红色故障告警卡片！
- **建议**：
  - 严格区分**预期离线（`CONNECTION_REFUSED` / `CONNECTION_TIMEOUT`）**与**安全/配置异常（`AUTH_TAG_MISMATCH` / `REPLAY_DETECTED` / `DIRECTION_BLOCKED`）**，普通离线仅置灰节点圆点，不弹出全局红色安全告警卡；
  - 增加有界离线待发队列（如每离线节点保留最近 N 条或可选重连同步最近 1 条）与指数退避机制（退避期内不再每次复制都盲目重连 6 秒）。

### [Medium-F6] 单向配对体验繁琐与半成品死代码

- **现状**：
  - 使用 `NC2-...` 配对码目前只是**单向导入**：设备 B 粘贴设备 A 的配对码后，只有 B 认识 A；若要双向自动同步，用户必须再反向从 B 复制配对码到 A 粘贴一遍；
  - `LanPeerPairingViewModel.BuildLocalPairingCode`（`LanPeerPairingViewModel.cs:239-246`）从未被任何 UI 按钮或命令调用，属于半成品死代码；配对弹窗本身无法直接展示/复制本机配对码或二维码。
- **建议**：在握手协议中增加双向配对协商（`PAIR_REQ` / `PAIR_CONFIRM`，由对端弹窗确认“是否信任设备 B 并互加为双向节点”），实现真正“一次粘贴/扫码，双向自动成对”。

### [Medium-F7] ✅ 已补齐（核心项） — 同步内容范围、自动规则与多处 UI 入口不完善

1. **接收端遗漏自动分类规则**：`ClipboardHistoryService.IngestLanClipAsync`（lines 666–684）未调用 `SemanticClassifier.MatchAutoRule`，导致来自局域网的 JSON/CLI 剪辑不会像本地剪辑一样自动归入对应分组。
2. **文件与元数据同步缺位**：不支持可选小文件实体传输（当前对 `Files` 直接报错）；剪辑别名（`Alias`）、置顶状态等元数据不同步。
3. **右键菜单与状态卡片交互细节瑕疵**：
   - `ClipboardContextMenuFactory.cs:74-77`：“发送到局域网设备”子菜单未过滤 `ReceiveOnly` 节点，也未对 `Files` 剪辑禁用，点击后必定报错；
   - `WorkbenchView.axaml:373-413`：左侧栏底部局域网状态卡片在已有 1 台设备后就隐藏了 `+ 配对局域网设备` 按钮（无法从工作台直接再加第 2 台设备），且卡片右上角无视 `LanSyncEnabled` 开关状态恒定以绿色显示 `AES-256`；
   - `TrayPopoverWindow.axaml:55-56`：托盘子菜单中的节点列表缺失错误态红点（仅绿/灰两态），且缺少“打开局域网设置/配对新设备”快捷项。

### [Medium-F8] ✅ 已补齐 — 缺少网络环境诊断与 Windows 防火墙引导

- Windows Defender 防火墙默认阻止入站 TCP `23443` / UDP `23444`，普通用户首次开启局域网同步极易遇到“能发不能收”或“扫描不到设备”。
- 当前设置页缺乏：
  - 实时监听引擎状态指示（“正在监听 `192.168.1.x:23443`” vs “端口被占用/未运行”）；
  - 本机所有可用局域网 IPv4 网卡列表展示与手动选择；
  - Windows 防火墙入站规则状态检测与一键指引/命令复制；
  - 最近同步传输日志（发送/接收时间、对端、字节数、耗时、结果码）。

### [Low-F9] ✅ 已修复 — 协议版本硬编码与能力协商缺失

- `LanSyncService.cs:336, 461, 674, 824` 硬编码 `"v1.0.0"` / `"NetClip v1.0"`，未读取程序集真实版本；
- 客户端发送图片时无条件使用 `NCLB` v2 帧，未通过握手协商对端协议版本与特性位（Capability Flags），未来协议演进（如升级 v3 会话密钥或分块压缩）缺乏平滑降级通道。

---

## 六、测试覆盖盲区与文档/文案不一致审计

### 6.1 测试覆盖现状与高危盲区 (`[Medium-T1]`)

全库共 116 个测试方法（140 个用例），其中仅 **8 个方法**直接涉及局域网同步与加密，存在以下严重盲区：

1. **名不副实的“假重放测试”**：`tests/NetClip.Tests/P0SecurityAndStabilityTests.cs:293` 定义了方法 `LanSyncService_EnforcesSendOnly_RejectsBadMagicAndReplay_AndClearsLastErrorOnRecovery()`，**方法名宣称验证了重放攻击拦截，但方法体内（lines 293–367）实际一行重放测试代码都未编写**！
2. **完全缺失的 10 类关键自动化测试**：
   - 同一密文帧重放触发 `REPLAY_DETECTED` 的真实 TCP 测试；
   - 过期时间戳（`|now - ts| > 60s`）被拒绝测试；
   - 同密钥自反射攻击与客户端 `CLIP_ACK` 防重放测试；
   - 伪造合法 Magic（`NCLP`）+ 64 MB 长度头部的 OOM 防护测试；
   - `MaxConcurrentConnections = 16` 满载拒连测试；
   - UDP 多网卡广播发现端到端测试与恶意畸形 UDP 回复鲁棒性测试；
   - `BroadcastClipAsync` 并发限流与部分节点失败场景测试；
   - 携带 `AdditionalFormats`（HTML/RTF）及非法 PNG 字节流的入站安全测试；
   - **先由局域网接收、再于本地重新复制同一内容**是否能触发再次广播的回归测试（对应 `Critical-N1`）；
   - DPAPI 失败/跨机密文无法解密时的降级与告警测试。

### 6.2 文档 / UI 文案与代码实现不一致清单 (`[Low-T2]`)

| 位置 | 现有文档 / UI 宣称 | 实际代码实现 | 风险级别 |
| :--- | :--- | :--- | :---: |
| `README.md:29` | “每次加密使用随机盐与 96-bit Nonce” | `LanCryptoHelper.cs:20` 使用全局静态固定盐 `DomainSalt`，并无每次随机盐 | **Critical** |
| `MainWindowViewModel.Fluent.cs:84` | “剪贴板监听中 · SQLite 本地已加密” | 使用普通未加密 SQLite3，全部历史文本与截图明文存盘，仅同步密钥使用 DPAPI | **High** |
| `P0SecurityAndStabilityTests.cs:293` | 测试名包含 `RejectsBadMagicAndReplay` | 测试体内仅测了非法魔数 `"EVIL"`，完全没有重放测试 | **Medium** |
| `WorkbenchView.axaml:383` | 节点卡片右上角常驻绿色 `AES-256` 徽章 | 即使 `LanSyncEnabled == false` 或监听启动失败仍常绿显示 | **Low** |
| `LanSyncService.cs:336, 824` | 协议上报 `"v1.0.0"` / `"NetClip v1.0"` | 硬编码字符串，与实际发布版本脱节 | **Low** |

---

## 七、分阶段修复与演进路线图

建议按 **P0（安全阻断级修复）→ P1（核心可靠性与逻辑修复）→ P2（协议升级与核心功能补齐）→ P3（体验打磨与可观测性）** 四个阶段推进：

### Phase P0：立即修复高危安全与数据正确性漏洞（预计 2–3 天）

1. **止血 CPU DoS 与 64 MB OOM DoS（`C2`、`C4`）**：
   - 在帧头引入 8 字节 `keyId` + 内存缓存派生密钥，禁止每包查库和逐密钥跑 PBKDF2；
   - 实行两阶段分帧：未认证前最大允许帧长压至 `4 KB`（仅允许握手帧），认证通过后再接收大帧或采用 256 KB 分块 AEAD。
2. **补齐防反射、防绕过与响应校验（`C3`、`C5`）**：
   - 引入持久化 `LocalDeviceId`（UUID），将 `senderDeviceId` / `receiverDeviceId` / `keyId` / `frameMagic` 纳入 AAD；拒绝 `senderDeviceId == LocalDeviceId`；
   - 请求帧携带随机 16 字节 `RequestId`，客户端对 `HANDSHAKE_ACK` 与 `CLIP_ACK` 强制校验 `RequestId`、时间戳与 Nonce；
   - 入站 `CLIP_PUSH` 强制白名单校验（按 `DeviceId` 匹配 `sync_peers` 且 `Direction != SendOnly`）。
3. **修复密码学基线、DPAPI 降级与文案诚实度（`C1`、`C6`、`T2`）**：
   - 提升随机密钥至 256-bit，PBKDF2 升级为每配对随机盐 + 600,000 次迭代（或直接对高熵随机密钥采用 HKDF-SHA256 派生）；
   - DPAPI `Protect` 失败改为 Fail-Closed 报错；释放非托管指针前全零覆写；`CopyTransientTextAsync` 为敏感配对码写入 Windows 隐私与禁止云同步格式标记；
   - 修正 `README.md` 与 `QuickPasteFooterStatus` 不实文案。
4. **修复 `IsFromLan` 粘滞阻断二次广播（`N1`）**，并在 `P0SecurityAndStabilityTests` 补齐真实重放、过期时间戳、自反射、合法魔数 64 MB OOM 回归测试（`T1`）。

### Phase P1：网络发现、生命周期与配置可靠性加固（预计 2–3 天）

1. **修复网卡选取与多网卡 UDP 发现（`N3`、`N4`）**：
   - 重写 `ResolvePreferredLanHost` 优先有网关物理网卡并排除 WSL/Hyper-V/VMware/VPN 虚拟网卡，UI 增加本机绑定 IP 选择；
   - 按网卡分别绑定源 IP 发送 UDP 发现包，校验返回端口 `1..65535` 并限制最大响应条数；
   - 首次引导默认不开启监听（`EnableLanDiscovery = false`），Windows 下移除 TCP `ReuseAddress`，增加公共网络检测保护。
2. **修复 8 处生命周期与配置同步缺陷（`N2`、`N5`）**：
   - `StartAsync` 绑定失败向 UI 抛出明确状态与诊断信息；自动生成的密钥持久化回写 `AppSettings`；
   - 导入脱敏 `config.json` 时保留当前已有 `LanSyncSharedKey` 不覆盖；
   - 修复 `StopCoreAsync`/`DisposeAsync` 销毁竞态、`MainWindowViewModel` 事件泄漏、`OnboardingViewModel` 关闭未 `StopAsync`、`_seenNonces` 容量上限与 `RetryActiveLanErrorAsync` 密钥回退；
   - 接收端校验 PNG 魔数/尺寸与 `AdditionalFormats` 配额；发送端改为按体积动态超时并在发送前预检最大帧长。

### Phase P2：协议 v3 演进与核心缺失功能补齐（预计 4–5 天）

1. **升级至前向安全协议 v3（`C3`、`F9`）**：
   - 采用 **Noise_PSK2**（临时 X25519 + PSK）或 **mTLS 1.3** 握手，为每次连接/长连接会话派生独立双向密钥（`k_c2s`/`k_s2c`），提供真正前向保密与协议能力协商；
   - 将 `NC2-` 短配对码升级为限时一次性配对令牌，支持“双向确认自动互加”与二维码扫描/粘贴。
2. **完善设备模型与日常同步能力（`F1`–`F5`）**：
   - `sync_peers` 引入 `device_id` 主键支持 DHCP 自动追随（Auto-Roam）与 IPv6；
   - 设置页支持**编辑已配对节点**、单独测试连接与启用/禁用开关；
   - 引入轻量级心跳探测与入站活跃态刷新，彻底解决假绿点问题；
   - 增加**“收到剪辑自动写入系统剪贴板”**、**“仅手动发送 / 自动广播切换”**、**类型与大小过滤**以及**到达通知**开关；
   - 实现区分“设备离线”与“密钥错误”的分级状态反馈及离线退避重试队列。

### Phase P3：交互打磨与运维可观测性（预计 2 天）

1. 接收端接入本地 `AutoRules` 自动分组；可选支持小文件安全传输（带二次确认与独立大小限制）（`F7`）。
2. 修复右键菜单过滤 `ReceiveOnly`/`Files`、工作台卡片新增入口与实时运行态指示、托盘节点错误态红点（`F7`）。
3. 增加局域网诊断面板：真实监听地址/端口状态、Windows 防火墙规则检测与一键放行指引、最近同步传输日志（`F8`）。
