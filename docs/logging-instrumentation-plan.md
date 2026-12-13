# NetClip 全项目日志框架引入与日志埋点开发计划

> **文档状态**：开发计划定稿（待分阶段实施）  
> **基准时间**：2026-12-06  
> **适用代码基线**：.NET 10.0 + Avalonia 12.1.2 + SQLite WAL/FTS5（Schema v8）  
> **覆盖范围**：`NetClip.Core`、`NetClip.Infrastructure`、`NetClip.Platform.Windows`、`NetClip.App`、`NetClip.Tests`  
> **核心技术选型**：
> - **统一日志抽象层**：`Microsoft.Extensions.Logging.Abstractions`（10.0.x）+ 编译期 `[LoggerMessage]` 源生成（零热路径堆分配）
> - **日志管道与落盘后端**：`Serilog` + `Serilog.Extensions.Logging` + `Serilog.Sinks.Async` + `Serilog.Sinks.File`（文本滚动 + 可选 CLEF JSONL）+ `Serilog.Sinks.Debug`
> - **隐私与诊断能力**：剪贴板级零泄漏脱敏护栏（Never-Log Policy）、运行时动态日志级别切换（`LoggingLevelSwitch`）、Avalonia 内部日志桥接、一键导出脱敏诊断包

---

## 目录

1. [现状盘点与核心痛点](#一现状盘点与核心痛点)
2. [日志框架选型与依赖治理](#二日志框架选型与依赖治理)
3. [日志基础设施与管道架构设计](#三日志基础设施与管道架构设计)
4. [日志分级、EventId 编码与隐私脱敏红线](#四日志分级eventid-编码与隐私脱敏红线)
5. [全项目分层日志埋点矩阵](#五全项目分层日志埋点矩阵)
6. [配置扩展与诊断运维 UI 设计](#六配置扩展与诊断运维-ui-设计)
7. [性能 SLA 与防刷屏治理](#七性能-sla-与防刷屏治理)
8. [分阶段实施路线图与文件变更清单](#八分阶段实施路线图与文件变更清单)
9. [测试策略、验收标准与风险防控](#九测试策略验收标准与风险防控)

---

## 一、现状盘点与核心痛点

### 1.1 现有日志实现与覆盖率摸底

当前项目已存在一套轻量手写日志组件：`src/NetClip.Core/Abstractions/IAppLogger.cs`（含 `AppLogLevel`、`NullAppLogger`）与 `src/NetClip.Infrastructure/Logging/RollingFileLogger.cs`。

经全量代码扫描（共 4 个源码工程约 98 个 `.cs` 文件，180+ 处 `catch` 块），当前日志覆盖情况如下：

| 工程 | 已接入 `IAppLogger` 文件 | 完全零日志的核心模块（盲区） |
| :--- | :--- | :--- |
| `NetClip.Core` | `ClipboardHistoryService`、`PasteExecutionCoordinator`（2 个） | `SemanticClassifier`、`SpecialPasteTransformer`、`TemplateExpander`、`SequentialPasteQueue`、`QueryPrefixParser`、`RichFormatDecoder` |
| `NetClip.Infrastructure` | `DataTransferService`、`LanSyncService`（2 个） | **整个 SQLite 数据层**（`SqliteConnectionFactory`、`SchemaMigrator`、`SqliteClipboardRepository`、`SqliteSettingsRepository`、`SqliteLanPeerRepository`）、`StoragePathResolver`（含数据库在线迁移）、`LocalImageStorageService`、`GitHubUpdateCheckService`、`LanCryptoHelper`、`LanNetworkHelper` |
| `NetClip.Platform.Windows` | `WindowsClipboardGateway`、`WindowsDpapiSecretProtector`、`WindowsMediaOcrService`（3 个） | `WindowsMessageWindow`（Win32 消息泵与 `WndProc`）、`WindowsClipboardMonitor`、`WindowsClipboardPrivacyInspector`、`WindowsGlobalHotkeyService`（热键冲突与错误码）、`WindowsForegroundWindowService`（焦点恢复/UIPI/MSAA 光标/SendInput）、`WindowsRichClipboardFormatService`、`WindowsStartupService`、`WindowsAccentColorHelper` |
| `NetClip.App` | `Program`、`App.axaml.cs`、`AvaloniaClipboardGateway`（3 个） | **全部 10 个 ViewModel**、**全部 Views**、`SingleInstanceGuard`、`AsyncBitmapCache`、`ShellFileHelper`、`ImageInspectionHelper`、`ThemeAppearanceService`、`WindowPlacementHelper`、`ClipboardDragDropHelper` |

> **关键发现**：全项目仅 **10 个文件**存在日志调用；而高频异常集中区如 `LanSyncService.cs`（45 处 `catch`）、`SqliteClipboardRepository.cs`（12 处 `catch`）、`LocalImageStorageService.cs`（7 处 `catch`）、`StoragePathResolver.cs`（6 处 `catch`）、`MainWindowViewModel.cs`（6 处 `catch`）、`SettingsWindow.axaml.cs`（6 处 `catch`）存在大量静默吞异常或仅回传简略文案、无任何落盘记录的情况。

### 1.2 现有手写方案的 7 大短板

1. **热路径同步磁盘刷盘阻塞**：`RollingFileLogger.Log()` 在全局 `lock (_lock)` 内同步执行文件写入与 `AutoFlush = true`。在 Avalonia UI 线程、Win32 `WndProc` 或剪贴板高频写入时，磁盘抖动会直接拖慢 UI 响应或导致粘贴延迟。
2. **无条件字符串插值与非结构化文本**：现有调用全部采用 `$"..."` 拼接，即便当前级别为 `Info`，调用 `LogDebug(..., $"...")` 仍会预先完成字符串插值分配；输出为纯平铺文本，缺乏结构化字段（如 `EntryId`、`ElapsedMs`、`PeerId`、`Win32Error`），难以按维度检索和统计。
3. **日志级别编译/启动写死**：`Program.cs` 中 `new RollingFileLogger(storagePaths.LogsDirectory)` 硬编码默认 `AppLogLevel.Info`，用户遇到疑难问题时无法通过设置界面或命令行临时开启 `Debug` 日志。
4. **缺少跨层链路关联（Correlation）**：一次“复制 → 隐私检查 → 读写网关 → 分类规则 → 落库 → 局域网广播”或“热键触发 → 隐藏窗口 → 焦点恢复 → SendInput 粘贴”横跨 4 个工程和多个线程，目前日志彼此割裂，无法串联定位。
5. **缺少系统级隐私脱敏护栏**：NetClip 是处理密码、Token、私密文本的剪贴板工具，目前仅靠开发者自觉不打印内容，缺少框架级的属性拦截/脱敏机制与自动化防泄漏测试。
6. **Avalonia 内部诊断脱节**：`Program.cs` 使用 `.LogToTrace()`，在 Release 单文件发布后 Avalonia 的绑定错误、布局循环、资源加载失败与渲染警告全部丢失，未进入应用日志文件。
7. **排障运维体验缺失**：`AboutDialog` 仅提供「打开日志目录」按钮，设置中心无日志配置项，也无法一键生成脱敏诊断包供 Issue 排障。

---

## 二、日志框架选型与依赖治理

### 2.1 方案对比评估

| 评估维度 | 方案 A：`MEL Abstractions` + `Serilog`（**推荐**） | 方案 B：`MEL Abstractions` + `NLog` | 方案 C：继续扩展手写 `RollingFileLogger` |
| :--- | :--- | :--- | :--- |
| **生态与 .NET 10 契合度** | 极佳；与已有 `Microsoft.Extensions.DependencyInjection` 10.x 无缝集成，支持 `[LoggerMessage]` 源生成 | 良好；配置传统偏 XML，代码化配置略繁琐 | 需自行维护所有能力 |
| **结构化日志与脱敏** | 原生强项（MessageTemplate + `IDestructuringPolicy` + `ILogEventEnricher` + CLEF JSONL） | 支持结构化，但脱敏/解构扩展 API 不如 Serilog 简洁 | 需从零手写 JSON/模板/脱敏引擎 |
| **异步非阻塞落盘** | `Serilog.Sinks.Async` 成熟稳定，支持有界队列与丢弃保护 | 内置 `AsyncTargetWrapper` | 需自研 `Channel<T>` 队列、背压、崩溃刷盘与边界测试 |
| **动态日志级别** | 原生 `LoggingLevelSwitch`，线程安全零开销实时切换 | 支持 `LogManager.ReconfigExistingLoggers()` | 需自行设计并同步至全部实例 |
| **单文件发布与包体积** | 纯托管、零原生 DLL、零外部配置文件；单文件增量约 **0.8–1.2 MB** | 纯托管；单文件增量约 1.0–1.5 MB | 增量最小，但长期工程维护成本高 |
| **单元测试友好度** | `ILogger<T>` 直接支持 `NullLogger<T>` 与轻量 `InMemoryLoggerProvider` | 同左 | 仅依赖自定义 `IAppLogger` |

### 2.2 最终选型与 NuGet 依赖矩阵

采用 **「官方标准抽象（`Microsoft.Extensions.Logging`）+ Serilog 执行管道」** 的经典分层组合：

| 目标工程 | 新增 NuGet 包 | 建议版本 | 职责说明 |
| :--- | :--- | :--- | :--- |
| `src/NetClip.Core` | `Microsoft.Extensions.Logging.Abstractions` | `10.0.x` | 仅引入极轻量官方接口与 `[LoggerMessage]` 源生成器，**零具体日志框架耦合** |
| `src/NetClip.Platform.Windows` | （通过 `NetClip.Core` 传递获得 `MEL.Abstractions`） | — | 零新增外部依赖，保持平台层纯净 |
| `src/NetClip.Infrastructure` | `Serilog` | `4.2.x` | 核心结构化日志引擎、Enricher、DestructuringPolicy、`LoggingLevelSwitch` |
| `src/NetClip.Infrastructure` | `Serilog.Extensions.Logging` | `9.0.x` | 将 `Serilog` 桥接为 `ILoggerFactory` / `ILoggerProvider` |
| `src/NetClip.Infrastructure` | `Serilog.Sinks.Async` | `2.1.x` | 独立后台线程异步写盘，隔离 UI / Win32 线程 I/O 抖动 |
| `src/NetClip.Infrastructure` | `Serilog.Sinks.File` | `6.0.x` | 按天 + 按体积滚动、保留天数与文件数上限管理 |
| `src/NetClip.Infrastructure` | `Serilog.Formatting.Compact` | `3.0.x` | 可选输出 CLEF（`.clef`）结构化 JSONL 日志 |
| `src/NetClip.Infrastructure` | `Serilog.Sinks.Debug` | `3.0.x` | Debug 构建时同步输出至 IDE 调试窗口 |
| `src/NetClip.App` | `Microsoft.Extensions.Logging` | `10.0.x` | 在 DI 容器注册 `AddLogging(...)` 与 `ILogger<T>` 解析 |
| `tests/NetClip.Tests` | （通过项目引用自动获得，无需新增第三方 Mock 库） | — | 自建极简 `InMemoryLoggerProvider` 断言结构化事件与脱敏规则 |

> **版本对齐约束**：`Microsoft.Extensions.Logging` 与 `Microsoft.Extensions.Logging.Abstractions` 版本须与 `NetClip.App.csproj` 中现有的 `Microsoft.Extensions.DependencyInjection`（`10.0.11`）对齐，避免包降级或版本冲突警告（`NU1605`），确保 CI 中 `dotnet build -c Release -p:TreatWarningsAsErrors=true` 零警告通过。

### 2.3 存量 `IAppLogger` 与 `RollingFileLogger` 的迁移策略

为保证重构过程平稳、每个 Phase 均可独立编译并通过全部现有单元测试，采用**两步平滑演进**策略：

1. **过渡期（Phase 0 ~ Phase 3）**：
   - 在 `NetClip.Infrastructure/Logging/` 新增 `SerilogAppLoggerAdapter : IAppLogger`，将尚未迁移模块的 `IAppLogger` 调用透传至新的 Serilog / `ILoggerFactory` 管道，避免双写两个文件句柄造成文件锁冲突。
   - 保留 `RollingFileLogger` 及其既有单元测试直到全部业务模块迁完（或标记 `[Obsolete]`）。
2. **收口期（Phase 4 ~ Phase 5）**：
   - 全部 4 个工程的 10 个存量接入点统一替换为 `ILogger<T>`（构造注入，缺省回退 `NullLogger<T>.Instance` 以保持测试构造器兼容）。
   - 移除 `IAppLogger`、`NullAppLogger` 与 `RollingFileLogger`，并将 `Phase0RobustnessTests` / `P2PerformanceAndWin11Tests` 中的滚动清理测试迁移为验证新 `NetClipLoggingBootstrap` 管道的滚动、留存与并发刷盘测试。

---

## 三、日志基础设施与管道架构设计

### 3.1 总体架构流向

```mermaid
flowchart LR
    subgraph Producers["全项目埋点源"]
        Core["NetClip.Core\n[LoggerMessage] + ILogger<T>"]
        Infra["NetClip.Infrastructure\nSQLite / LAN / Storage / Update"]
        Win["NetClip.Platform.Windows\nWin32 / Monitor / Hotkey / OCR"]
        AppUI["NetClip.App\nProgram / App / VMs / Views"]
        Avalonia["Avalonia 内部日志\nILogSink Bridge (Warning+)"]
    end

    subgraph Pipeline["Serilog + MEL 统一管道 (NetClip.Infrastructure.Logging)"]
        MEL["ILoggerFactory\n(SerilogLoggerProvider)"]
        Switch["LoggingLevelSwitch\n运行时动态级别控制"]
        Scope["Enrichers\nFromLogContext + ThreadId\nProcessId + Activity(TraceId)"]
        Redact["SensitiveDataRedactionPolicy\n剪贴板/密钥零泄漏脱敏拦截"]
        Async["Serilog.Sinks.Async\nRingBuffer=4096, BlockWhenFull=false"]
    end

    subgraph Sinks["多路输出目标"]
        TextFile["Rolling Text File\nlogs/netclip-YYYYMMDD.log\n10MB/file · 30 files · 14 days"]
        ClefFile["Optional CLEF JSONL\nlogs/netclip-YYYYMMDD.clef\n(诊断模式按需开启)"]
        DebugOut["Debug Sink\n(仅 #if DEBUG 输出)"]
    end

    Core & Infra & Win & AppUI --> MEL
    Avalonia --> MEL
    MEL --> Switch --> Scope --> Redact --> Async
    Async --> TextFile
    Async -.-> ClefFile
    Async -.-> DebugOut
```

### 3.2 两阶段引导初始化与生命周期保障

遵循桌面应用冷启动顺序，避免“设置未加载前丢失启动崩溃日志”：

1. **阶段一：预启动引导（`Program.Main` 最早时机）**
   - `StoragePathResolver.Resolve()` 解析得到 `LogsDirectory`（自动兼容便携模式 `data/logs` 与标准模式 `%LocalAppData%\NetClip\logs`）。
   - 解析启动覆写参数：
     - CLI 参数：`--log-level=Debug|Information|Warning`、`--diagnostic-log`（开启 CLEF JSONL）。
     - 环境变量：`NETCLIP_LOG_LEVEL`、`NETCLIP_DIAGNOSTIC_LOG`。
   - 调用 `NetClipLoggingHost.Initialize(storagePaths, bootstrapOptions)` 构建 `NetClipLoggingRuntime`（持有 `ILoggerFactory`、`LoggingLevelSwitch`、诊断模式自动回退计时器与 `Dispose/Flush` 句柄），并挂载至 `App.LoggingRuntime`。
   - 立即注册全局兜底异常钩子：
     - `AppDomain.CurrentDomain.UnhandledException` → `LogCritical` + **同步强制 `Log.CloseAndFlush()`**（防止异步队列尚未落盘进程即终止）。
     - `TaskScheduler.UnobservedTaskException` → `LogError` + `e.SetObserved()`。
2. **阶段二：配置生效（`App.BootstrapAsync` 完成 `LoadAsync` 后）**
   - 将 `AppSettings.LogLevel`、`AppSettings.EnableStructuredJsonLog`、`AppSettings.LogRetentionDays` 应用到 `NetClipLoggingRuntime`（若存在 CLI/ENV 覆写则以 CLI/ENV 优先，并在日志中明确打印生效来源）。
   - 当 `AppSettings` 发生变更（`SettingsChanged` 事件）时，即时更新 `LoggingLevelSwitch.MinimumLevel`，无需重启。
3. **优雅退出（`App.OnShutdownRequested` & `Program.Main` `finally`）**
   - 按顺序记录停机各阶段完成情况，在 `Program.Main` 的 `finally` 块中调用 `loggingRuntime.Dispose()`（底层触发 `Serilog.Log.CloseAndFlush()`，确保异步 Sink 队列中最后一条退出日志完整落盘）。

### 3.3 文件输出格式与滚动策略

#### 文本日志模板（默认开启，人工排障首选）
```text
{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [T:{ThreadId:D2}] [{SourceContext}] {CorrelationPrefix}{Message:lj}{NewLine}{Exception}
```
示例输出：
```text
2026-12-06 01:42:18.304 +08:00 [INF] [T:09] [NetClip.Core.Services.ClipboardHistoryService] [cap:7f3a9c] Captured clipboard entry #1042 (Type=Text, Semantic=Json, Bytes=1842, Hash8=9a4e21b0, SourceApp=Code, ElapsedMs=11.4)
2026-12-06 01:42:18.319 +08:00 [INF] [T:14] [NetClip.Infrastructure.Sync.LanSyncService] [cap:7f3a9c] Broadcasted clip #1042 to 2 peer(s) (Succeeded=2, Failed=0, ElapsedMs=14.8)
2026-12-06 01:42:25.102 +08:00 [WRN] [T:01] [NetClip.Core.Services.PasteExecutionCoordinator] [paste:b20d11] UIPI blocked SendInput to elevated window (Process=Taskmgr, Shortcut=CtrlV)
```

#### 滚动与磁盘配额参数
| 参数 | 默认值 | 说明 |
| :--- | :--- | :--- |
| 文件路径 | `{LogsDirectory}/netclip-.log` | Serilog 自动按天生成 `netclip-20261206.log`、`netclip-20261206_001.log` |
| 滚动间隔 | `RollingInterval.Day` | 每日零点自动切分 |
| 单文件上限 | `10 MB`（`rollOnFileSizeLimit: true`） | 防止异常循环撑爆单文件导致编辑器无法打开 |
| 留存文件数上限 | `30` 个 | 磁盘日志绝对硬顶 ≤ 300 MB |
| 留存天数 | `14` 天（可配置 `7 / 14 / 30`） | 过期日志自动清理 |
| 字符编码 | `UTF-8 (no BOM)` | 与既有 `RollingFileLogger` 一致 |
| 异步队列配置 | `bufferSize: 4096, blockWhenFull: false` | 队列满时宁可丢弃非关键日志（记录丢失计数），绝不卡死 UI 或 Win32 消息泵 |
| 崩溃/错误即时刷盘 | `flushToDiskInterval: TimeSpan.FromSeconds(2)` | 正常每 2s 批量落盘；`Critical` / 退出时强制同步 Flush |

### 3.4 跨层关联上下文（Correlation Scope）

通过标准 `ILogger.BeginScope(...)` 注入短链路 ID（6 位十六进制，避免 32 位 GUID 污染阅读体验），借助 `Enrich.FromLogContext()` 自动跨越 `async/await` 传播：

| 链路场景 | Scope 属性键 | 生成入口 | 贯穿层次 |
| :--- | :--- | :--- | :--- |
| 剪贴板捕获 | `CaptureId`（如 `cap:7f3a9c`） | `App.axaml.cs` `ClipboardChanged` 回调 | `WindowsClipboardGateway` → `PrivacyInspector` → `ClipboardHistoryService` → `LocalImageStorage` → `SqliteClipboardRepository` → `LanSyncService.Broadcast` |
| 粘贴执行 | `PasteId`（如 `paste:b20d11`） | `App.axaml.cs` / `MainWindowViewModel` 触发粘贴 | `ClipboardHistoryService.CopyToClipboard` → `PasteExecutionCoordinator` → `WindowsForegroundWindowService` |
| 局域网同步会话 | `SyncSessionId`（如 `lan:4c8e02`） | `LanSyncService` 出站发送 / 入站 TCP Accept | `LanCryptoHelper` → `SqliteLanPeerRepository` → `ClipboardHistoryService` → 自动写回剪贴板 |
| 数据迁移/导入导出 | `TransferId`（如 `xfer:91ab30`） | `DataTransferService` / `StoragePathResolver` | 文件读取 → 安全校验 → 图片存储 → SQLite 事务 |

### 3.5 Avalonia 内部日志桥接

新建 `src/NetClip.App/Services/AvaloniaLoggingBridge.cs` 实现 `Avalonia.Logging.ILogSink`：
- 在 `Program.BuildAvaloniaApp()` 中替换 `.LogToTrace()`，挂载 `Avalonia.Logging.Logger.Sink = new AvaloniaLoggingBridge(loggerFactory)`。
- 映射规则：
  - `Avalonia.Logging.LogEventLevel.Warning / Error / Fatal` → 默认写入统一日志（Category = `Avalonia.{Area}`，如 `Avalonia.Binding`、`Avalonia.Layout`、`Avalonia.Visual`、`Avalonia.Platform`）。
  - `Information / Debug / Verbose` → 仅当应用日志级别切换至 `Trace` 时透传，防止 Avalonia 布局日志刷屏。
- 保留 `Debug` 构建下的 IDE 调试输出，解决 Release 环境下 XAML 编译绑定异常与 Skia 渲染错误“黑盒不可见”的问题。

---

## 四、日志分级、EventId 编码与隐私脱敏红线

### 4.1 日志级别使用规范

| 级别 | 语义定义 | NetClip 典型使用场景 | 默认是否落盘 |
| :--- | :--- | :--- | :---: |
| **`Trace`** | 超细粒度高频内部状态 | 窗口几何微调、LRU 缓存命中、单个 `WM_CLIPBOARDUPDATE` 重复 seq 丢弃、Avalonia 内部 Info | 否（仅深度排障） |
| **`Debug`** | 开发与排障级上下文 | 查询参数摘要（不含原文）、SQL 执行耗时、防抖触发、自写回过滤命中、LAN 心跳正常往返、热键未变更跳过、OCR 进程命令行摘要 | 否（动态开启） |
| **`Information`** | 业务里程碑与关键状态迁移 | 进程启停、冷启动各阶段耗时、DB Schema 迁移、捕获成功（元信息）、粘贴成功、暂停/恢复监听、热键注册成功、配置变更、LAN 服务启停/配对变更/同步收发汇总、导入导出结果、孤立图片清理汇总 | **是** |
| **`Warning`** | 可恢复异常、降级、安全拦截、性能越界 | 剪贴板读取重试后失败、热键被占用（1409）、UIPI 拦截管理员粘贴、隐私格式拦截、LAN 鉴权/重放/白名单拒绝、慢查询（>100ms）、OCR 超时/失败、检查更新离线/HTTP 非 200、损坏配置回退默认 | **是** |
| **`Error`** | 操作失败但进程可继续运行 | SQLite 写入/事务失败、DPAPI 加密失败、UI 异步命令未预期异常、Dispatcher 未捕获异常、图片原子写入失败、数据迁移回滚失败、UnobservedTaskException | **是** |
| **`Critical`** | 进程级不可恢复致命故障 | `BootstrapAsync` 致命失败、`WindowsMessageWindow` 消息泵初始化失败、`AppDomain.UnhandledException`、`Main` 顶层崩溃 | **是（强制刷盘）** |

### 4.2 全项目 EventId 编码段规范

所有核心埋点使用 `Microsoft.Extensions.Logging` 的 `[LoggerMessage(EventId = ..., Level = ..., Message = "...")]` 源生成，按业务域统一编号（方便日志聚合、文档索引与测试断言）：

| EventId 段 | 所属域 | 典型事件范围 |
| :--- | :--- | :--- |
| **`1000 – 1999`** | 进程生命周期、单实例与全局异常 | `1001` 启动、`1002` 单实例退让、`1010` 引导完成、`1020` 停机、`1090–1099` 全局未捕获异常 |
| **`2000 – 2999`** | 剪贴板监听与读写网关 | `2001` 监听启停、`2010` 自写过滤、`2020` 隐私拦截、`2030` 读写重试/降级、`2040` 富文本/BMP 转 PNG |
| **`3000 – 3999`** | 剪贴板历史核心与粘贴编排 | `3001` 初始化与过期清理、`3010` 捕获入库/去重/超限、`3020` 自动规则命中、`3030` 写回与粘贴执行、`3040` Undo 恢复与淘汰、`3050` 模板/变换/队列 |
| **`4000 – 4999`** | SQLite 数据层、存储与数据迁移 | `4001` 连接/WAL 初始化、`4010` Schema 迁移、`4020` 慢查询/SQL 异常、`4030` 图片存储与孤立清理、`4040` 路径解析与在线迁移、`4050` JSON/ZIP 导入导出与安全拦截 |
| **`5000 – 5999`** | 局域网同步与加密安全 | `5001` TCP/UDP 启停、`5010` 局域网发现与心跳、`5020` 出站广播/单播、`5030` 入站握手与接收、`5040–5059` 安全拒绝（重放/反射/白名单/SendOnly/恶意帧/坏 PNG） |
| **`6000 – 6999`** | Win32 平台底层服务 | `6001` MessageWindow 生命周期与 WndProc 异常、`6010` 全局热键注册/冲突/回滚、`6020` 前台窗口/光标/SendInput/UIPI、`6030` WinRT OCR、`6040` DPAPI、`6050` 开机自启注册表 |
| **`7000 – 7999`** | UI 交互、ViewModel、缓存与 Avalonia | `7001` 窗口显隐与置顶、`7010` ViewModel 命令与筛选异常、`7020` AsyncBitmapCache 解码/淘汰、`7030` 拖拽/Shell 打开、`7040` 设置保存与主题切换、`7090` Avalonia 内部日志桥接 |
| **`8000 – 8999`** | 更新检查与诊断运维 | `8001` GitHub 更新检查、`8010` 日志级别动态调整、`8020` 脱敏诊断包导出、`8030` 异步队列丢弃告警 |

### 4.3 隐私与安全脱敏红线（Never-Log Policy）

> **铁律**：NetClip 处理用户最敏感的日常数据（密码、验证码、私钥、内网凭据、私人对话、公司源码），**任何日志级别（包括 `Trace` / `Debug`）都绝对禁止落盘用户隐私明文**。

| 绝对禁止记录（Blacklisted） | 允许记录的安全替代字段（Whitelisted） |
| :--- | :--- |
| `ClipboardEntry.TextContent`、`PreviewText`、`Alias`（可能含敏感词） | `EntryId`、`ContentType`、`SemanticKind`、`Hash8`（SHA-256 前 8 位）、`ByteSize`、`CharLength`、`LineCount` |
| `ClipboardPayload.TextContent`、`HtmlContent`、`RtfContent` | `FormatNames`（如 `CF_UNICODETEXT,HTML Format`）、`FormatCount`、`ByteSize` |
| `ClipboardEntry.FilePaths` 完整路径（可能含用户名/机密文件名） | `FileCount`、`TotalBytes`、扩展名分布（如 `.png,.pdf`） |
| `LanSyncSharedKey`、`peer.SharedKey`、配对口令明文、DPAPI 明文/密文 | `KeyFingerprint`（如 `A1B2-C3D4`）、`KeyLength`（仅校验不足时） |
| `WindowsMediaOcrService` 识别出的文本内容 | `OcrCharCount`、`OcrLineCount`、`ElapsedMs`、`ExitCode` |
| 搜索关键词原文（`ClipboardQuery.SearchText`） | `SearchMode`（`Contains`/`Regex`/`Prefix`）、`QueryLength`、`HasPrefixFilters`、`ResultCount`、`ElapsedMs` |
| `LanSync` 传输帧明文载荷 | `FrameType`、`ProtocolVersion`、`PayloadBytes`、`PeerId`、`DeviceName`、`RemoteEndpoint` |

#### 框架级技术防御措施
1. **`SensitivePropertyRedactionEnricher`**：在 Serilog 管道中拦截任何属性名匹配 `(?i)(password|secret|sharedkey|token|textcontent|previewtext|ocrtext|rawpayload|htmlcontent|rtfcontent)` 的结构化属性，强制替换为 `"[REDACTED]"`。
2. **`SensitiveObjectDestructuringPolicy`**：若代码误将 `ClipboardEntry`、`ClipboardPayload`、`AppSettings`、`LanPeer` 整对象以 `{@obj}` 传入日志，自动仅解构安全元数据字段（如 `Id`、`ContentType`、`ByteSize`、`KeyFingerprint`），永不序列化敏感字段。
3. **CI 静态/单元审计测试**：在 `NetClip.Tests` 中构造包含哨兵敏感词（如 `SENTINEL_CLIP_SECRET_991`、`SENTINEL_LAN_PSK_882`）的端到端捕获、搜索、LAN 同步与导出流程，断言全部输出日志文本与 CLEF 文件中**零命中**该哨兵字符串。

---

## 五、全项目分层日志埋点矩阵

本节按 8 大业务域，逐文件规划具体埋点、结构化属性与现有静默 `catch` 块的治理方案。

### 5.1 域 1：进程生命周期、单实例与全局异常（`1000–1999`）

| 文件 | 埋点位置与场景 | 级别 | EventId | 关键结构化字段 |
| :--- | :--- | :---: | :---: | :--- |
| `src/NetClip.App/Program.cs` | 进程启动（OS、.NET、架构、便携模式、有效日志级别、参数来源） | `Info` | `1001` | `OsVersion`, `DotNetVersion`, `IsPortable`, `LogLevel`, `LevelSource`, `DbPath` |
| `src/NetClip.App/Program.cs` | 次实例检测并唤醒主实例后退出 | `Info` | `1002` | `Pid` |
| `src/NetClip.App/Program.cs` | `AppDomain.UnhandledException` / `Main` 顶层异常 | `Critical` | `1090` | `IsTerminating`, `ExceptionType`, `Exception` |
| `src/NetClip.App/Program.cs` | `TaskScheduler.UnobservedTaskException` | `Error` | `1091` | `Exception` |
| `src/NetClip.App/Program.cs` | 进程正常退出（总运行时长 `UptimeSec`） | `Info` | `1009` | `UptimeSec` |
| `src/NetClip.App/Services/SingleInstanceGuard.cs` | `SignalPrimaryInstance()` 失败（**消除当前空 catch**）、`ListenLoop` 收到唤醒信号、`ReleaseMutex` 异常 | `Info`/`Warn` | `1003–1005` | `IsPrimaryInstance`, `Exception` |
| `src/NetClip.App/App.axaml.cs` | `BootstrapAsync` 分阶段计时（DB 初始化、LAN 启动、热键同步、监听启动、首窗体展示与总冷启动 `TotalMs`） | `Info` | `1010–1014` | `DbInitMs`, `LanStartMs`, `HotkeySyncMs`, `TotalMs`, `OnboardingRequired` |
| `src/NetClip.App/App.axaml.cs` | `RunStartupOrphanImageCleanupAsync` 异常（**消除当前空 catch**）、`OnShutdownRequested` 中 `LanSync.StopAsync` 异常（**消除当前空 catch**） | `Debug`/`Warn` | `1021–1022` | `Exception` |
| `src/NetClip.App/App.axaml.cs` | `OnUiThreadUnhandledException`、`RunUiTaskSafelyAsync` 异常、`ConvertBmpBytesToPng` 失败（**消除当前空 catch**） | `Error`/`Warn` | `1092–1094` | `Context`, `BmpBytes`, `Exception` |
| `src/NetClip.App/App.axaml.cs` | `OnNamedHotkeyPressed` 分发路由、`OnPasteBlockedByElevation` | `Debug`/`Info` | `1030–1031` | `ActionId`, `TargetProcess` |

### 5.2 域 2：剪贴板监听与读写网关（`2000–2999`）

| 文件 | 埋点位置与场景 | 级别 | EventId | 关键结构化字段 |
| :--- | :--- | :---: | :---: | :--- |
| `src/NetClip.Platform.Windows/WindowsClipboardMonitor.cs` | `Start()` / `Stop()`；**`AddClipboardFormatListener` 返回 `false`（记录 `GetLastWin32Error()`，消除静默失败！）** | `Info`/`Error` | `2001–2003` | `Hwnd`, `Win32Error` |
| `src/NetClip.Platform.Windows/WindowsClipboardMonitor.cs` | `OnRawClipboardUpdated`：自写 seq 命中跳过、重复 seq 跳过、触发 90ms 防抖 | `Trace`/`Debug` | `2010–2012` | `SequenceNumber`, `IsSelfWrite` |
| `src/NetClip.Platform.Windows/WindowsClipboardPrivacyInspector.cs` | 命中 `ExcludeFromMonitor` / `ClipboardViewerIgnore` / `CanIncludeInHistory=0`；`OpenClipboard` 重试 4 次失败后 fail-closed 放行阻断 | `Info`/`Warn` | `2020–2022` | `PrivacyFormat`, `Attempts`, `FailClosed` |
| `src/NetClip.Platform.Windows/WindowsClipboardGateway.cs` | 原子读/写耗时（>150ms 升级为 `Warn`）、`OpenClipboard` 竞争重试次数、BMP→PNG 转换尺寸与耗时、写回自写 seq 登记 | `Debug`/`Warn` | `2030–2035` | `ContentType`, `FormatCount`, `ByteSize`, `Retries`, `SequenceNumber`, `ElapsedMs` |
| `src/NetClip.Platform.Windows/WindowsRichClipboardFormatService.cs` | 读取/写入 `CF_HTML`、`CF_RTF`、`PNG`/`DIB` 异常或降级 | `Debug`/`Warn` | `2040–2042` | `FormatName`, `ByteSize`, `Win32Error` |
| `src/NetClip.App/Services/AvaloniaClipboardGateway.cs` | 迁移现有 5 处 `IAppLogger` 为 `[LoggerMessage]`，补充 TopLevel 缺失告警与耗时 | `Debug`/`Warn` | `2050–2054` | `EntryId`, `Attempt`, `ElapsedMs` |
| `src/NetClip.App/Services/CrossPlatformFallbacks.cs` | 非 Windows 回退服务启用提示（`PollingClipboardMonitor` / `NoOp*`） | `Info`/`Debug` | `2060` | `Platform`, `FallbackService` |

### 5.3 域 3：核心领域服务与粘贴编排（`3000–3999`）

| 文件 | 埋点位置与场景 | 级别 | EventId | 关键结构化字段 |
| :--- | :--- | :---: | :---: | :--- |
| `src/NetClip.Core/Services/ClipboardHistoryService.cs` | `InitializeAsync`、`PauseCaptureFor`、`ResumeTemporaryPause`、`OnTemporaryPauseExpired`、`PeriodicAutoExpire`（迁移既有日志并结构化） | `Info`/`Warn` | `3001–3008` | `MaxHistoryItems`, `AutoExpireDays`, `ExpiredCount`, `PauseMinutes` |
| `src/NetClip.Core/Services/ClipboardHistoryService.cs` | `CaptureCurrentClipboardAsync`：入口创建 `CaptureId` Scope；记录跳过原因（已暂停/忽略进程/隐私格式/自写抑制/空载荷/超体积上限）、自动规则命中、语义分类结果、落库成功（含去重升级标识）与淘汰条数 | `Debug`/`Info`/`Warn` | `3010–3019` | `CaptureId`, `EntryId`, `ContentType`, `SemanticKind`, `Hash8`, `ByteSize`, `SourceApp`, `MatchedRuleId`, `PrunedCount`, `ElapsedMs` |
| `src/NetClip.Core/Services/ClipboardHistoryService.cs` | `CopyToClipboardAsync` / `CopyTransientTextAsync` / `DeleteAsync` / `UndoDeleteAsync` / `ClearHistoryAsync` / `UpdateSettingsAsync`（仅记录变更配置摘要，绝不记录密钥） | `Info`/`Warn` | `3020–3029` | `EntryId`, `DeletedCount`, `RestoredCount`, `IncludePinned` |
| `src/NetClip.Core/Services/PasteExecutionCoordinator.cs` | `PasteEntryToTargetAsync` / `RestoreAndPasteToTargetAsync`：创建 `PasteId` Scope，记录目标进程、解析出的快捷键规则（`CtrlV`/`CtrlShiftV`/`ShiftInsert`）、耗时、成功/UIPI 拦截/焦点恢复失败 | `Info`/`Warn` | `3030–3034` | `PasteId`, `EntryId`, `TargetProcess`, `Shortcut`, `DelayMs`, `Succeeded`, `BlockedByElevation`, `ElapsedMs` |
| `src/NetClip.Core/Services/SemanticClassifier.cs` | 正则匹配超时（`RegexMatchTimeoutException`，**消除当前 5 处静默 catch**） | `Warn` | `3040` | `RuleName`, `TextLength` |
| `src/NetClip.Core/Services/SpecialPasteTransformer.cs` / `TemplateExpander.cs` / `SequentialPasteQueue.cs` / `QueryPrefixParser.cs` | 变换失败（如非法 JSON/Base64/正则，**消除静默 catch**）、模板展开异常、顺序粘贴队列推进与重置、非法正则查询 | `Debug`/`Warn` | `3041–3046` | `TransformKind`, `QueueRemaining`, `ErrorReason` |

### 5.4 域 4：SQLite 数据层、存储与导入导出（`4000–4999`）

| 文件 | 埋点位置与场景 | 级别 | EventId | 关键结构化字段 |
| :--- | :--- | :---: | :---: | :--- |
| `src/NetClip.Infrastructure/Data/SqliteConnectionFactory.cs` | 首次 WAL 模式与 `PRAGMA` 初始化成功/耗时、连接打开失败（含 `SqliteErrorCode`） | `Info`/`Error` | `4001–4003` | `DatabasePath`, `Pooling`, `ElapsedMs`, `SqliteErrorCode` |
| `src/NetClip.Infrastructure/Data/SchemaMigrator.cs` | 检测到版本升级（`FromVersion -> ToVersion`）、每个版本脚本执行耗时、迁移提交成功、迁移异常回滚 | `Info`/`Error` | `4010–4014` | `FromVersion`, `ToVersion`, `StepVersion`, `ElapsedMs` |
| `src/NetClip.Infrastructure/Data/SqliteClipboardRepository.cs` | `QueryAsync`（FTS5 / LIKE / Regex 检索路径、命中行数；`ElapsedMs > 100ms` 打 `Warn` 慢查询，否则 `Debug`）、`UpsertAsync`、`PruneExcessAsync`、`PruneExpiredAsync`、`VacuumAsync`、全部 12 处 `catch`（如 FTS 语法回退、JSON 反序列化异常、Busy/Lock 错误） | `Debug`/`Info`/`Warn`/`Error` | `4020–4029` | `SearchMode`, `Limit`, `Offset`, `RowCount`, `ElapsedMs`, `AffectedRows`, `SqliteErrorCode` |
| `src/NetClip.Infrastructure/Data/SqliteSettingsRepository.cs` | `LoadAsync`（首次创建默认、JSON 损坏回退默认——**消除静默 catch**）、`SaveAsync` 完成与失败 | `Debug`/`Warn`/`Error` | `4030–4032` | `FallbackToDefault`, `ElapsedMs` |
| `src/NetClip.Infrastructure/Data/SqliteLanPeerRepository.cs` | 节点增删改查、状态批量更新、SQLite 异常 | `Debug`/`Info`/`Error` | `4035–4038` | `PeerId`, `PeerCount`, `Operation` |
| `src/NetClip.Infrastructure/Data/StoragePathResolver.cs` | 路径解析结果（便携/自定义/默认）、`storage.json` 损坏或非法路径回退默认（**消除 2 处静默 catch**）、`MigrateStorageDataAsync` 在线备份开始/SQLite Backup 完成/图片拷贝数/原子更新指针/失败回滚 | `Info`/`Warn`/`Error` | `4040–4046` | `Mode`, `TargetDbPath`, `CopiedImages`, `BackupBytes`, `ElapsedMs` |
| `src/NetClip.Infrastructure/Storage/LocalImageStorageService.cs` | `SavePngAsync` 路径穿越拦截（安全 `Warn`）与原子写入失败、`ReadPngAsync` 文件缺失、`DeleteIfExists` 文件锁冲突（**消除静默 catch**）、`CleanupOrphanImagesAsync` 清理 PNG 与过期 `.tmp` 数量及释放字节数 | `Debug`/`Info`/`Warn`/`Error` | `4050–4055` | `ImageFileName`, `ByteSize`, `DeletedCount`, `ReclaimedBytes`, `ElapsedMs` |
| `src/NetClip.Infrastructure/Data/DataTransferService.cs` | 迁移既有 4 处日志，补充 `TransferId` Scope、导入导出开始/完成耗时、Zip Bomb 配额拦截、路径穿越拦截、损坏条目跳过数与详细统计 | `Info`/`Warn`/`Error` | `4060–4068` | `TransferId`, `Format`, `ExportedCount`, `ImportedCount`, `SkippedCount`, `ImageCount`, `ElapsedMs` |

### 5.5 域 5：局域网加密同步（`5000–5999`）

`LanSyncService.cs` 是全项目复杂度与异常密度最高的文件（45 处 `catch`），需对其全部异常路径完成分级治理：

| 文件 | 埋点位置与场景 | 级别 | EventId | 关键结构化字段 |
| :--- | :--- | :---: | :---: | :--- |
| `src/NetClip.Infrastructure/Sync/LanSyncService.cs` | `StartAsync` / `StopAsync`（TCP 监听端口、UDP 发现端口、本机 DeviceName/DeviceId、绑定网卡选择结果） | `Info`/`Warn` | `5001–5005` | `Port`, `UdpPort`, `BindHost`, `DeviceId` |
| `src/NetClip.Infrastructure/Sync/LanSyncService.cs` | UDP 发现广播收发与新设备发现、心跳探测周期结果（状态发生 Online↔Offline 变更打 `Info`，常规稳定心跳打 `Debug`/`Trace`） | `Trace`/`Debug`/`Info`/`Warn` | `5010–5016` | `PeerId`, `RemoteIp`, `Port`, `IsOnline`, `LatencyMs`, `ErrorCode` |
| `src/NetClip.Infrastructure/Sync/LanSyncService.cs` | 出站 `BroadcastClipAsync` / `SendClipToPeerAsync`：分帧加密耗时、发送字节数、对端 ACK 结果、网络超时/密钥不匹配/被拒错误码 | `Info`/`Warn`/`Error` | `5020–5026` | `SyncSessionId`, `EntryId`, `PeerId`, `RemoteIp`, `PayloadBytes`, `ElapsedMs`, `ErrorCode` |
| `src/NetClip.Infrastructure/Sync/LanSyncService.cs` | 入站连接生命周期：接入、握手完成、收到 `CLIP_PUSH` 落库成功（含图片尺寸与字节数）、连接关闭 | `Debug`/`Info` | `5030–5035` | `SyncSessionId`, `RemoteIp`, `PeerName`, `EntryId`, `ContentType`, `PayloadBytes`, `ElapsedMs` |
| `src/NetClip.Infrastructure/Sync/LanSyncService.cs` | **安全审计事件（必须 `Warning`）**：并发连接超限、非法 Magic/超长帧头、自反射握手、时间戳过期/Nonce 重放、严格白名单拦截、禁用节点拦截、`SendOnly` 拦截、未知帧类型、无效 PNG 魔数或越界尺寸、AES-GCM 认证标签校验失败 | `Warn` | `5040–5055` | `SyncSessionId`, `RemoteIp`, `DeviceName`, `Reason`, `FrameLength` |
| `src/NetClip.Infrastructure/Sync/LanCryptoHelper.cs` | 密钥派生参数非法、AEAD 解密认证失败（`CryptographicException`，仅记错误类型，**绝不打印密钥与密文**） | `Debug`/`Warn` | `5060–5062` | `Operation`, `KeyFingerprint`, `ExceptionType` |
| `src/NetClip.Infrastructure/Sync/LanNetworkHelper.cs` | 网卡枚举、物理网卡择优结果、网卡探测异常（**消除 3 处静默 catch**） | `Debug`/`Warn` | `5065–5067` | `SelectedIp`, `InterfaceCount`, `InterfaceName` |

### 5.6 域 6：Win32 平台底层服务（`6000–6999`）

| 文件 | 埋点位置与场景 | 级别 | EventId | 关键结构化字段 |
| :--- | :--- | :---: | :---: | :--- |
| `src/NetClip.Platform.Windows/WindowsMessageWindow.cs` | STA 消息泵线程启动与 `HWND_MESSAGE` 创建成功/失败、**`WndProc` 捕获托管异常（消除当前静默 catch 255 行！）**、`PostMessageW` 失败、消息泵退出时排空未完成任务数、`Dispose` 线程等待超时 | `Info`/`Warn`/`Error`/`Critical` | `6001–6007` | `Hwnd`, `MsgId`, `PendingDrained`, `Win32Error`, `Exception` |
| `src/NetClip.Platform.Windows/WindowsGlobalHotkeyService.cs` | `RegisterNamed` 成功（记录分配 ID 与组合键）、冲突失败（Win32 `1409` 或其他错误码）、自动回滚旧热键成功/失败、热键 ID 池耗尽、`UnregisterByPrefix` / `UnregisterAll` 数量、`OnHotkeyTriggered` | `Debug`/`Info`/`Warn`/`Error` | `6010–6017` | `ActionId`, `HotkeyId`, `Gesture`, `Win32Error`, `RolledBack`, `Count` |
| `src/NetClip.Platform.Windows/WindowsForegroundWindowService.cs` | 进程提权状态初始化、光标探测降级（`GetGUIThreadInfo` → MSAA COM 异常，**消除静默 catch**）、`RestoreAndPasteAsync` 焦点恢复轮询超时、`AttachThreadInput` 回退、`SendInput` 返回注入数不足、DWM 圆角调用失败（**消除静默 catch**） | `Debug`/`Warn` | `6020–6028` | `TargetHwnd`, `TargetProcess`, `Shortcut`, `FocusConfirmed`, `SentInputs`, `ExpectedInputs`, `Win32Error` |
| `src/NetClip.Platform.Windows/WindowsMediaOcrService.cs` | 迁移现有 2 处日志，补充 OCR 启动、超时强杀、耗时与识别字符数（**不记识别原文**） | `Debug`/`Info`/`Warn` | `6030–6034` | `ImageBytes`, `ExitCode`, `CharCount`, `ElapsedMs` |
| `src/NetClip.Platform.Windows/WindowsDpapiSecretProtector.cs` | 迁移现有 4 处日志为 `[LoggerMessage]`，统一错误码字段 | `Warn`/`Error` | `6040–6044` | `Win32Error`, `Operation` |
| `src/NetClip.Platform.Windows/WindowsStartupService.cs` | 开机自启注册表写入/删除成功、跳过 `dotnet.exe` 宿主、`StartupApproved` 写入失败与注册表权限异常（**消除 2 处静默 catch**） | `Info`/`Warn` | `6050–6053` | `Enabled`, `ExecutablePath`, `Exception` |
| `src/NetClip.Platform.Windows/WindowsAccentColorHelper.cs` | 读取系统主题色失败回退默认色（**消除静默 catch**） | `Debug` | `6055` | `Exception` |

### 5.7 域 7：UI 交互、ViewModel、缓存与窗口服务（`7000–7999`）

| 文件 | 埋点位置与场景 | 级别 | EventId | 关键结构化字段 |
| :--- | :--- | :---: | :---: | :--- |
| `src/NetClip.App/ViewModels/MainWindowViewModel.cs` & `.Fluent.cs` | 列表刷新/翻页耗时与异常、搜索防抖取消/错误、删除/批量操作/置顶/分组/规则变更失败、OCR 触发与结果、LAN 手动推送结果、全部 11 处 `catch` 补齐日志 | `Debug`/`Info`/`Warn`/`Error` | `7001–7015` | `NavKey`, `PageCount`, `EntryId`, `SelectedCount`, `ElapsedMs` |
| `src/NetClip.App/ViewModels/SettingsViewModel.cs` | 设置加载/保存、热键冲突汇总、LAN 配置变更启停、数据库迁移触发、清空历史、日志级别切换 | `Info`/`Warn`/`Error` | `7020–7026` | `ActiveTab`, `HotkeyConflicts`, `LanEnabled` |
| `src/NetClip.App/ViewModels/LanPeerPairingViewModel.cs` / `ClipEditorViewModel.cs` / `LightboxViewModel.cs` / `OnboardingViewModel.cs` / `AboutViewModel.cs` | 配对测试/保存、剪辑新建/编辑保存、灯箱 OCR/另存 PNG、首次引导完成、关于页检查更新与打开目录失败 | `Info`/`Warn`/`Error` | `7030–7039` | `DialogName`, `Operation`, `Succeeded` |
| `src/NetClip.App/Views/*.axaml.cs`（`MainWindow`、`QuickPasteWindow`、`SettingsWindow`、`TrayPopoverWindow`、`WorkbenchView`、`OnboardingWindow`、`LanPeerPairingDialog`、`QuickPasteLightboxWindow`） | 窗口首次显示/隐藏/关闭拦截（最小化到托盘）、所有文件选择/导出导入/另存为的 `catch` 块统一补齐结构化 `Error` 日志 | `Debug`/`Warn`/`Error` | `7040–7049` | `WindowName`, `Action`, `Exception` |
| `src/NetClip.App/Services/AsyncBitmapCache.cs` | 图片文件缺失、解码失败（**消除静默 catch**）、慢解码（>100ms）、LRU 淘汰计数（仅 `Trace`） | `Trace`/`Warn` | `7050–7053` | `DecodeWidth`, `CachedCount`, `ElapsedMs` |
| `src/NetClip.App/Services/ShellFileHelper.cs` & `ImageInspectionHelper.cs` & `AppIconFactory.cs` | `explorer.exe` / 外部 URL 打开失败、图片元信息解析异常、图标创建失败（**消除静默 catch**） | `Warn`/`Debug` | `7055–7060` | `Operation`, `Exception` |
| `src/NetClip.App/Services/AvaloniaLoggingBridge.cs` | 桥接 Avalonia `Binding` / `Layout` / `Visual` / `Platform` 内部 `Warning+` 日志 | `Warn`/`Error` | `7090–7092` | `AvaloniaArea`, `SourceType` |

### 5.8 域 8：更新检查与诊断运维（`8000–8999`）

| 文件 | 埋点位置与场景 | 级别 | EventId | 关键结构化字段 |
| :--- | :--- | :---: | :---: | :--- |
| `src/NetClip.Infrastructure/Updates/GitHubUpdateCheckService.cs` | 发起检查、HTTP 非 200 状态码、8 秒超时、网络异常、JSON 解析失败、发现新版本/已是最新 | `Info`/`Warn` | `8001–8006` | `CurrentVersion`, `LatestVersion`, `HasUpdate`, `StatusCode`, `ElapsedMs` |
| `src/NetClip.Infrastructure/Logging/DiagnosticsBundleService.cs`（新增） | 生成脱敏诊断 ZIP（纳入的日志文件数、环境快照、导出路径与大小、失败原因） | `Info`/`Error` | `8020–8022` | `IncludedLogFiles`, `BundleBytes`, `ElapsedMs` |
| `src/NetClip.Infrastructure/Logging/NetClipLoggingRuntime.cs`（新增） | 运行时切换日志级别（`OldLevel -> NewLevel`）、诊断模式自动回退倒计时到期恢复、异步队列丢弃事件汇总 | `Info`/`Warn` | `8010–8013` | `OldLevel`, `NewLevel`, `AutoRevertMinutes`, `DroppedCount` |

### 5.9 端到端链路追踪示例（剪贴板捕获 → LAN 广播）

```mermaid
sequenceDiagram
    participant Win as WindowsClipboardMonitor
    participant App as App.axaml.cs
    participant Core as ClipboardHistoryService
    participant Repo as SqliteClipboardRepository
    participant Lan as LanSyncService

    Win->>App: ClipboardChanged (seq=4182)
    Note over App: BeginScope(CaptureId="cap:7f3a9c")
    App->>Core: CaptureCurrentClipboardAsync()
    Core->>Core: [2020/3011] PrivacyInspector + IgnoredApps 检查
    Core->>Repo: UpsertAsync(entry)
    Repo-->>Core: [4021] Saved EntryId=1042 (ElapsedMs=3.2)
    Core-->>App: [3015] Captured #1042 (Type=Text, Hash8=9a4e21b0, ElapsedMs=11.4)
    App->>Lan: BroadcastClipAsync(#1042)
    Note over Lan: 自动继承 Scope CaptureId="cap:7f3a9c"
    Lan->>Lan: [5021] Broadcasted #1042 to 2 peers (ElapsedMs=14.8)
```

---

## 六、配置扩展与诊断运维 UI 设计

### 6.1 `AppSettings` 配置模型扩展（零 DB Migration 成本）

`SqliteSettingsRepository` 以单条 JSON 字符串持久化 `AppSettings`（key = `app_settings_v1`），因此新增日志配置字段**无需升级 SQLite Schema v8**，旧数据库天然向后兼容（反序列化缺省取默认值）：

```csharp
public enum AppLogLevelOption
{
    Warning = 0,
    Information = 1,
    Debug = 2,
    Trace = 3
}

// 在 AppSettings 中新增 Diagnostics & Logging 分组：
public AppLogLevelOption LogLevel { get; init; } = AppLogLevelOption.Information;
public int LogRetentionDays { get; init; } = 14;              // 可选 7 / 14 / 30
public bool EnableStructuredJsonLog { get; init; } = false;   // 是否同时输出 .clef JSONL
public bool AutoRevertDebugLogAfter30Min { get; init; } = true; // 开启 Debug/Trace 后 30 分钟自动降回 Information
```

### 6.2 设置中心（Tab 06「存储与维护」）与关于页诊断能力

在 `SettingsWindow.axaml`（存储与维护 Tab）底部新增 **「诊断与日志（Diagnostics & Logging）」** 卡片，复用现有 `SectionCard` 样式，保持浅/深双主题一致：

1. **运行日志级别选择器**：`仅警告 (Warning)` / `标准 (Information，推荐)` / `调试 (Debug)` / `追踪 (Trace)`。
   - 切换后**实时生效**（通过 `ILoggingControlService.SetMinimumLevel(...)` 驱动 `LoggingLevelSwitch`）。
   - 选择 `Debug` 或 `Trace` 时显示温和提示条：“调试模式已开启，不会记录剪贴板明文与密钥；30 分钟后将自动恢复为标准级别。”
2. **日志留存与结构化开关**：留存天数（7 / 14 / 30 天）与「输出结构化 `.clef` 日志（用于高级排障）」开关。
3. **日志空间占用与快捷操作栏**：
   - 显示当前日志目录大小与文件数（例如：`logs/ · 4 个文件 · 共 2.8 MB`）。
   - 按钮 1：**「打开日志目录」**（调用 `ShellFileHelper.OpenDirectory`）。
   - 按钮 2：**「导出诊断包 (.zip)」**（调用 `DiagnosticsBundleService` 打包）。
   - 按钮 3：**「清理历史日志」**（保留当前活跃日志文件，删除旧滚动文件）。

### 6.3 一键脱敏诊断包内容清单（`DiagnosticsBundleService`）

导出文件命名：`NetClip-Diagnostics-YYYYMMDD-HHmmss.zip`，内容严格遵守脱敏红线：
- `environment.json`：应用版本、.NET 版本、OS 版本、是否便携模式、是否管理员提权、屏幕数量与 DPI、SQLite Schema 版本、各表行数统计（`clipboard_entries` / `clip_groups` / `auto_rules` / `sync_peers`）、DB 文件与图片目录体积、已注册热键状态与冲突数、LAN 监听状态与网卡数量。
- `settings-redacted.json`：导出当前 `AppSettings` 快照，强制置空 `LanSyncSharedKey`、`IgnoredApps` 自定义路径敏感项。
- `logs/`：打包最近 7 天（总上限 ≤ 20 MB）的 `netclip-*.log`（及如有 `.clef`），采用 `FileShare.ReadWrite` 安全只读拷贝，不阻塞正在写入的日志句柄。
- **明确排除**：绝不包含 `netclip.db`、`images/`、任何剪贴板历史条目或任何加密密钥。

---

## 七、性能 SLA 与防刷屏治理

### 7.1 性能指标红线

| 指标项 | 目标 SLA | 保障机制 |
| :--- | :--- | :--- |
| 未启用级别日志（如 Info 模式下调用 `LogDebug`） | **0 B 堆分配，耗时 < 20 ns** | 全部采用 `[LoggerMessage]` 源生成，禁止 `$"..."` 字符串插值 |
| 热路径记录 `Info` 日志对调用线程耗时 | **< 0.05 ms（P99）** | `Serilog.Sinks.Async` 无锁/轻量入队，文件 I/O 全部下沉后台线程 |
| 极端磁盘卡顿/无权限时 UI 线程阻塞 | **0 ms（永不阻塞）** | `blockWhenFull: false` 队列满自动丢弃并统计，且 `SelfLog` 仅写 Debug |
| 冷启动日志初始化增量耗时 | **≤ 15 ms** | 代码化配置（零反射扫描程序集、零 XML/JSON 配置文件读取） |
| 磁盘日志最大占用空间 | **≤ 300 MB 硬顶** | `10 MB × 30` 文件 + 14 天清理 + 30 分钟调试模式自动回退 |
| Release 单文件发布包体积增量 | **≤ 1.2 MB** | 仅引入必要的 6 个轻量纯托管 Serilog/MEL 包，不引入重型 Enricher/ASP.NET 依赖 |

### 7.2 高频路径防刷屏规范

1. **禁止在以下高频事件中打印 `Information` 及以上日志**：
   - `AsyncBitmapCache` 缓存命中、列表滚动虚拟化、窗口拖动/尺寸变化、鼠标悬停预览气泡。
   - `WindowsClipboardMonitor` 重复 SequenceNumber 过滤、常规 30s LAN 心跳健康往返（仅在 Online ↔ Offline 状态变化或连续失败时打 `Info`/`Warn`）。
   - `HotkeyRecorderBox` 逐键按下事件。
2. **慢操作阈值告警（Slow Operation Telemetry）**：仅当耗时超过预设阈值时自动提升为 `Warning`，平时保持 `Debug`：
   - SQLite `QueryAsync` / FTS5 搜索：`> 100 ms`
   - Win32 剪贴板读取/写入：`> 150 ms`
   - 异步图片解码（`AsyncBitmapCache`）：`> 100 ms`
   - 局域网单次剪贴板推送：`> 1000 ms`
   - WinRT OCR 识别：`> 2000 ms`
3. **重复错误节流**：对可能循环触发的错误（如网络断开期间周期性心跳失败、文件监听持续异常），按“首次打 `Warn` + 后续同错误码降级 `Debug` + 恢复时打 `Info`”的状态机原则输出，防止 1 分钟写满 10 MB。

---

## 八、分阶段实施路线图与文件变更清单

### 8.1 分阶段实施计划（6 个阶段，每阶段可独立编译、测试与提交）

#### Phase 0：日志框架引入与核心基础设施搭建（约 0.5–1 天）
- **目标**：引入 `MEL.Abstractions` + `Serilog` 依赖，搭建双阶段引导、异步滚动落盘、动态调级、隐私脱敏拦截器与 `IAppLogger` 过渡适配器。
- **核心任务**：
  1. 更新 `NetClip.Core.csproj`、`NetClip.Infrastructure.csproj`、`NetClip.App.csproj` 包引用。
  2. 在 `NetClip.Core/Abstractions/` 新增 `ILoggingControlService.cs`（暴露动态调级、日志目录、当前统计、清理历史日志、诊断模式自动回退）与 `AppLogLevelOption` 枚举。
  3. 在 `NetClip.Infrastructure/Logging/` 新增：
     - `NetClipLoggingHost.cs` & `NetClipLoggingRuntime.cs`（Serilog 管道配置、`LoggingLevelSwitch`、CLI/ENV 解析、安全 Flush）。
     - `SensitiveDataRedactionPolicy.cs` & `SensitivePropertyRedactionEnricher.cs`（隐私脱敏双保险）。
     - `CorrelationEnricher.cs`（格式化 `[cap:xxx]` / `[paste:xxx]` / `[lan:xxx]`）。
     - `SerilogAppLoggerAdapter.cs`（过渡期将既有 `IAppLogger` 路由至 Serilog，确保全应用单文件句柄无冲突）。
  4. 改造 `Program.cs` 与 `App.axaml.cs` 完成两阶段初始化、DI 注册 `AddLogging()`、全局未捕获异常强制刷盘。
- **验收标准**：`dotnet build -c Release -p:TreatWarningsAsErrors=true` 零警告；既有全部单元测试通过；应用启停产生新格式 `logs/netclip-YYYYMMDD.log` 且关闭时完整刷盘。

#### Phase 1：SQLite 数据层、存储与数据迁移埋点（约 0.5–1 天）
- **目标**：彻底消除持久化与文件存储盲区，补齐慢查询、Schema 迁移、路径迁移与导入导出安全审计日志。
- **核心任务**：
  1. 在 `NetClip.Infrastructure/Logging/InfrastructureLogEvents.cs` 定义 `4000–4999` `[LoggerMessage]` 源生成日志方法。
  2. 注入 `ILogger<T>` 至：`SqliteConnectionFactory`、`SchemaMigrator`（传参 `ILogger?`）、`SqliteClipboardRepository`、`SqliteSettingsRepository`、`SqliteLanPeerRepository`、`LocalImageStorageService`、`DataTransferService`、`StoragePathResolver`（静态方法支持可选 `ILogger?`）。
  3. 清理上述文件全部静默 `catch` 块（共 30+ 处），接入慢查询耗时阈值告警（`> 100 ms`）与导入安全拦截日志。
- **验收标准**：迁移、查询、损坏 JSON 回退、路径穿越拦截、孤立图片清理均输出对应 EventId 的结构化日志。

#### Phase 2：Win32 底层、剪贴板监听网关与核心服务埋点（约 1 天）
- **目标**：打通「剪贴板捕获」与「热键粘贴」两条核心黄金链路的全流程 Scope 关联日志，彻底消除 Win32 盲区。
- **核心任务**：
  1. 在 `NetClip.Core/Logging/CoreLogEvents.cs` 与 `NetClip.Platform.Windows/Logging/WindowsLogEvents.cs` 定义 `2000–3999`、`6000–6999` `[LoggerMessage]` 方法。
  2. 改造 `NetClip.Platform.Windows` 全部 10 个服务注入 `ILogger<T>`（重点：`WindowsMessageWindow.WndProc` 异常不再静默吞掉、`AddClipboardFormatListener` 失败告警、`WindowsGlobalHotkeyService` 冲突与回滚、`WindowsForegroundWindowService` 焦点/SendInput/UIPI/MSAA 降级、`WindowsStartupService` 注册表异常）。
  3. 改造 `ClipboardHistoryService`、`PasteExecutionCoordinator`、`SemanticClassifier`、`SpecialPasteTransformer`、`TemplateExpander`、`AvaloniaClipboardGateway`，从 `IAppLogger` 切换至 `ILogger<T>` 并挂载 `CaptureId` / `PasteId` Scope。
- **验收标准**：完整复现一次复制和一次粘贴操作，可通过 `CaptureId` / `PasteId` 串联 4 层日志；剪贴板明文零落盘。

#### Phase 3：局域网同步（LAN Sync）全量埋点与安全审计（约 0.5–1 天）
- **目标**：梳理 `LanSyncService`（45 处 `catch`）、`LanCryptoHelper`、`LanNetworkHelper`，实现传输可观测性与安全拒绝审计。
- **核心任务**：
  1. 在 `NetClip.Infrastructure/Logging/LanSyncLogEvents.cs` 定义 `5000–5999` `[LoggerMessage]` 方法。
  2. 将 `LanSyncService` 从 `IAppLogger` 迁移至 `ILogger<T>`，为出站/入站会话挂载 `SyncSessionId` Scope，补充连接耗时、帧大小、心跳状态机去重日志及 10+ 类安全拒绝审计日志。
  3. 清理 `LanCryptoHelper`、`LanNetworkHelper` 静默异常处理，确保任何错误路径绝不泄漏 `SharedKey` 与明文载荷。
- **验收标准**：`LanSyncCriticalSecurityTests`、`LanSyncHighSecurityAndReliabilityTests` 全部通过，且可断言安全拒绝事件均触发 `Warning` 日志且零密钥泄漏。

#### Phase 4：UI/ViewModel、缓存、Avalonia 桥接与旧日志退场（约 1 天）
- **目标**：补齐全部前端 ViewModel/Views、更新服务与缓存埋点，接入 Avalonia 内部日志桥接，完成 `IAppLogger`/`RollingFileLogger` 退场。
- **核心任务**：
  1. 在 `NetClip.App/Services/AvaloniaLoggingBridge.cs` 实现 `ILogSink` 并接入 `Program.BuildAvaloniaApp()`。
  2. 在 `NetClip.App/Services/AppLogEvents.cs` 定义 `1000–1999`、`7000–7999`、`8000–8999` `[LoggerMessage]` 方法。
  3. 为 `MainWindowViewModel`、`.Fluent.cs`、`SettingsViewModel`、`LanPeerPairingViewModel`、`ClipEditorViewModel`、`LightboxViewModel`、`OnboardingViewModel`、`AboutViewModel`、各 `Views/*.axaml.cs`、`SingleInstanceGuard`、`AsyncBitmapCache`、`ShellFileHelper`、`ImageInspectionHelper`、`GitHubUpdateCheckService` 注入日志并清理剩余静默 `catch`。
  4. 确认全仓零 `IAppLogger` 残留后，删除 `IAppLogger.cs`、`RollingFileLogger.cs`、`SerilogAppLoggerAdapter.cs`。
- **验收标准**：全项目零 `IAppLogger` 引用；Avalonia 故意制造的绑定错误可稳定写入日志文件；所有 `async void` 异常均有日志与 UI 提示。

#### Phase 5：诊断设置 UI、脱敏诊断包导出与最终回归（约 0.5–1 天）
- **目标**：向用户交付可视化诊断控制与一键诊断包导出能力，完成全套测试与单文件发布验证。
- **核心任务**：
  1. 扩展 `AppSettings` 新增日志级别、留存天数、CLEF 开关与自动回退配置。
  2. 实现 `DiagnosticsBundleService`（生成脱敏 `.zip` 诊断包）。
  3. 更新 `SettingsViewModel`、`SettingsWindow.axaml`（存储与维护 Tab 新增「诊断与日志」卡片）及 `AboutViewModel` / `AboutDialog`（增加快捷导出诊断包入口）。
  4. 编写专项日志单元测试套件 `LoggingAndDiagnosticsTests.cs`，更新既有日志测试，执行 Release 编译、全量测试与 `PublishSingleFile=true` 体积/运行验证。
- **验收标准**：UI 动态切换 `Debug` 后立即生效且不重启；30 分钟自动回退正常；导出的诊断包经解压校验不含任何 DB/图片/密钥/剪贴板内容。

---

### 8.2 完整文件变更清单

#### 新增文件
- `src/NetClip.Core/Abstractions/ILoggingControlService.cs`
- `src/NetClip.Core/Logging/CoreLogEvents.cs`
- `src/NetClip.Infrastructure/Logging/NetClipLoggingHost.cs`
- `src/NetClip.Infrastructure/Logging/NetClipLoggingRuntime.cs`
- `src/NetClip.Infrastructure/Logging/SensitiveDataRedactionPolicy.cs`
- `src/NetClip.Infrastructure/Logging/SensitivePropertyRedactionEnricher.cs`
- `src/NetClip.Infrastructure/Logging/CorrelationEnricher.cs`
- `src/NetClip.Infrastructure/Logging/InfrastructureLogEvents.cs`
- `src/NetClip.Infrastructure/Logging/LanSyncLogEvents.cs`
- `src/NetClip.Infrastructure/Logging/DiagnosticsBundleService.cs`
- `src/NetClip.Infrastructure/Logging/SerilogAppLoggerAdapter.cs`（Phase 0 新增，Phase 4 退场删除）
- `src/NetClip.Platform.Windows/Logging/WindowsLogEvents.cs`
- `src/NetClip.App/Services/AvaloniaLoggingBridge.cs`
- `src/NetClip.App/Services/AppLogEvents.cs`
- `tests/NetClip.Tests/LoggingAndDiagnosticsTests.cs`
- `tests/NetClip.Tests/TestHelpers/InMemoryLoggerProvider.cs`

#### 修改文件
- **项目配置**：`src/NetClip.Core/NetClip.Core.csproj`、`src/NetClip.Infrastructure/NetClip.Infrastructure.csproj`、`src/NetClip.App/NetClip.App.csproj`
- **Core**：`AppSettings.cs`、`ClipboardHistoryService.cs`、`PasteExecutionCoordinator.cs`、`SemanticClassifier.cs`、`SpecialPasteTransformer.cs`、`TemplateExpander.cs`、`SequentialPasteQueue.cs`、`QueryPrefixParser.cs`
- **Infrastructure**：`SqliteConnectionFactory.cs`、`SchemaMigrator.cs`、`SqliteClipboardRepository.cs`、`SqliteSettingsRepository.cs`、`SqliteLanPeerRepository.cs`、`StoragePathResolver.cs`、`LocalImageStorageService.cs`、`DataTransferService.cs`、`LanSyncService.cs`、`LanCryptoHelper.cs`、`LanNetworkHelper.cs`、`GitHubUpdateCheckService.cs`
- **Platform.Windows**：`WindowsMessageWindow.cs`、`WindowsClipboardMonitor.cs`、`WindowsClipboardGateway.cs`、`WindowsClipboardPrivacyInspector.cs`、`WindowsRichClipboardFormatService.cs`、`WindowsGlobalHotkeyService.cs`、`WindowsForegroundWindowService.cs`、`WindowsMediaOcrService.cs`、`WindowsDpapiSecretProtector.cs`、`WindowsStartupService.cs`、`WindowsAccentColorHelper.cs`
- **App**：`Program.cs`、`App.axaml.cs`、`SingleInstanceGuard.cs`、`AvaloniaClipboardGateway.cs`、`AsyncBitmapCache.cs`、`ShellFileHelper.cs`、`ImageInspectionHelper.cs`、`AppIconFactory.cs`、`CrossPlatformFallbacks.cs`、`MainWindowViewModel.cs`、`MainWindowViewModel.Fluent.cs`、`SettingsViewModel.cs`、`AboutViewModel.cs`、`LanPeerPairingViewModel.cs`、`ClipEditorViewModel.cs`、`LightboxViewModel.cs`、`OnboardingViewModel.cs`、`SettingsWindow.axaml`、`SettingsWindow.axaml.cs`、`AboutDialog.axaml`、`MainWindow.axaml.cs`、`QuickPasteWindow.axaml.cs`、`WorkbenchView.axaml.cs`、`OnboardingWindow.axaml.cs`、`LanPeerPairingDialog.axaml.cs`、`QuickPasteLightboxWindow.axaml.cs`
- **Tests**：`Phase0RobustnessTests.cs`、`P2PerformanceAndWin11Tests.cs`（迁移原 `RollingFileLogger` 断言至新日志管道）

#### 废弃移除文件（Phase 4 收口）
- `src/NetClip.Core/Abstractions/IAppLogger.cs`
- `src/NetClip.Infrastructure/Logging/RollingFileLogger.cs`
- `src/NetClip.Infrastructure/Logging/SerilogAppLoggerAdapter.cs`

---

## 九、测试策略、验收标准与风险防控

### 9.1 自动化测试覆盖矩阵（`LoggingAndDiagnosticsTests.cs`）

| 测试类别 | 核心验证点 |
| :--- | :--- |
| **1. 滚动、留存与并发刷盘** | 写入超单文件上限触发滚动；跨天切分与保留文件数上限清理；并发 8 线程写入 2000 条日志后 `Dispose()` 校验文件完整无异常锁冲突 |
| **2. 动态日志级别切换** | 默认 `Information` 下 `LogDebug` 不落盘；通过 `ILoggingControlService.SetMinimumLevel(Debug)` 后即时落盘；验证 30 分钟自动回退（使用 `FakeTimeProvider` / 模拟时钟） |
| **3. 启动参数优先级** | 验证 `CLI --log-level` > `ENV NETCLIP_LOG_LEVEL` > `AppSettings.LogLevel` > 默认 `Information` |
| **4. 隐私零泄漏专项（核心安全测试）** | 注入含哨兵明文的剪贴板文本、LAN `SharedKey`、搜索词，开启 `Trace` 最高级别执行完整捕获/搜索/LAN 加密/导入导出流程，断言文本日志与 CLEF 文件中**完全不包含**任何哨兵原文；验证 `{@entry}` / `{@settings}` 误传时自动脱敏 |
| **5. 关键 EventId 与 Scope 关联断言** | 使用 `InMemoryLoggerProvider` 验证捕获链路、隐私拦截、UIPI 粘贴拦截、SQLite 慢查询、LAN 安全拒绝均触发预期 EventId、LogLevel 与 `CaptureId`/`PasteId`/`SyncSessionId` Scope |
| **6. 脱敏诊断包校验** | 调用 `DiagnosticsBundleService.ExportAsync()`，解压校验包含 `environment.json`、`settings-redacted.json` 与 `logs/*.log`，且不含 `.db`、`.png` 与 `LanSyncSharedKey` |
| **7. Avalonia Sink 桥接测试** | 向 `AvaloniaLoggingBridge` 发送 `Warning`/`Error`/`Verbose` 模拟事件，验证分级映射与防刷屏过滤正确 |

### 9.2 发布与验收门禁（Definition of Done）

1. **编译门禁**：`dotnet build NetClip.sln --configuration Release -p:TreatWarningsAsErrors=true` → `0 Error / 0 Warning`。
2. **测试门禁**：`dotnet test NetClip.sln --configuration Release` → 全部存量测试 + 新增日志与脱敏专项测试 100% 通过。
3. **单文件发布门禁**：执行与 `.github/workflows/release.yml` 一致的 `PublishSingleFile=true` 发布，验证单文件可独立运行、日志在标准模式与便携模式（`portable.flag`）下路径均正确，且发布包体积增量 ≤ 1.2 MB。
4. **手动烟雾验收**：
   - 正常复制文本/图片/文件 → 查看 `logs/netclip-YYYYMMDD.log`，确认有完整 `CaptureId` 链路且无任何剪贴板原文。
   - 在设置中心切换为 `Debug` → 不重启即可在日志中看到 Debug 明细；点击「导出诊断包」确认生成的 ZIP 干净无隐私泄漏。
   - 触发一次热键冲突（或管理员窗口自动粘贴）→ 日志清晰记录 `Win32Error=1409` 或 `UIPI blocked`。

### 9.3 潜在风险与缓解措施

| 风险项 | 影响 | 缓解策略 |
| :--- | :--- | :--- |
| 构造器新增 `ILogger<T>` 参数导致既有单元测试大面积编译报错 | 中 | 所有服务构造器均使用可选参数 `ILogger<T>? logger = null` 并回退 `NullLogger<T>.Instance`，DI 自动注入真实 `ILogger<T>`，既有测试零破坏 |
| 进程闪退时 `Serilog.Sinks.Async` 缓冲队列中最后几条关键错误未落盘 | 高 | `AppDomain.UnhandledException`、`Main` 顶层 `catch` 及 `finally` 中显式调用同步 `Flush/CloseAndFlush()`；同时 `flushToDiskInterval` 设为 2 秒 |
| 单文件发布模式下第三方 Sink 动态反射加载失败 | 中 | 坚持 100% C# 代码配置（不使用 `Serilog.Settings.Configuration` 反射读 JSON），所有 Sink 强类型显式引用 |
| 开发者后续迭代误将剪贴板内容写入日志 | 高 | `SensitivePropertyRedactionEnricher` + `SensitiveObjectDestructuringPolicy` 运行时兜底 + Code Review 检查点 + CI 哨兵隐私测试 |
