using System.IO.Compression;
using System.Net;
using System.Text;
using Avalonia.Logging;
using Microsoft.Extensions.Logging;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Logging;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Logging;
using NetClip.Infrastructure.Storage;
using NetClip.Infrastructure.Sync;
using NetClip.Infrastructure.Updates;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Integration)]
public sealed class LoggingAndDiagnosticsTests : IDisposable
{
    private readonly string _tempDir;

    public LoggingAndDiagnosticsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"NetClip_LogTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public void BootstrapOptions_RespectsCliOverEnvPrecedence()
    {
        var env = new Dictionary<string, string?>
        {
            [NetClipLoggingBootstrapOptions.LogLevelEnvVar] = "Warning",
            [NetClipLoggingBootstrapOptions.DiagnosticLogEnvVar] = "true"
        };

        var fromEnvOnly = NetClipLoggingHost.ParseBootstrapOptions([], key => env.GetValueOrDefault(key));
        Assert.Equal(AppLogLevelOption.Warning, fromEnvOnly.StartupLevelOverride);
        Assert.Equal(LogLevelSource.Environment, fromEnvOnly.StartupLevelSource);
        Assert.True(fromEnvOnly.EnableStructuredJsonLogOverride);

        var cliWins = NetClipLoggingHost.ParseBootstrapOptions(["--log-level=Debug"], key => env.GetValueOrDefault(key));
        Assert.Equal(AppLogLevelOption.Debug, cliWins.StartupLevelOverride);
        Assert.Equal(LogLevelSource.CommandLine, cliWins.StartupLevelSource);
        Assert.True(cliWins.EnableStructuredJsonLogOverride);
    }

    [Fact]
    public void LoggingRuntime_DynamicLevelSwitch_AndAutoRevertAfter30Min()
    {
        var logsDir = Path.Combine(_tempDir, "dynamic_level");
        var clock = new TestManualTimeProvider(new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero));
        var options = new NetClipLoggingBootstrapOptions(UseAsyncSink: false);

        using (var runtime = NetClipLoggingHost.InitializeDirectory(logsDir, options, clock))
        {
            var logger = runtime.CreateLogger<LoggingAndDiagnosticsTests>();
            logger.LogDebug("HIDDEN_DEBUG_BEFORE_SWITCH");
            logger.LogInformation("VISIBLE_INFO_BASELINE");

            runtime.SetMinimumLevel(AppLogLevelOption.Debug, autoRevertAfter30Min: true);
            Assert.Equal(AppLogLevelOption.Debug, runtime.EffectiveLevel);
            Assert.NotNull(runtime.DebugAutoRevertAtUtc);

            logger.LogDebug("VISIBLE_DEBUG_AFTER_SWITCH");

            clock.Advance(TimeSpan.FromMinutes(31));
            Assert.Equal(AppLogLevelOption.Information, runtime.EffectiveLevel);
            Assert.Equal(LogLevelSource.AutoReverted, runtime.EffectiveLevelSource);
            Assert.Null(runtime.DebugAutoRevertAtUtc);

            logger.LogDebug("HIDDEN_DEBUG_AFTER_REVERT");
        }

        var logFiles = Directory.GetFiles(logsDir, "netclip-*.log");
        Assert.NotEmpty(logFiles);
        var content = string.Join("\n", logFiles.Select(File.ReadAllText));

        Assert.DoesNotContain("HIDDEN_DEBUG_BEFORE_SWITCH", content);
        Assert.Contains("VISIBLE_INFO_BASELINE", content);
        Assert.Contains("VISIBLE_DEBUG_AFTER_SWITCH", content);
        Assert.DoesNotContain("HIDDEN_DEBUG_AFTER_REVERT", content);
    }

    [Fact]
    public void LoggingRuntime_RedactsSensitivePropertiesAndDomainObjects()
    {
        var logsDir = Path.Combine(_tempDir, "redaction");
        const string clipSentinel = "SENTINEL_CLIP_SECRET_991";
        const string pskSentinel = "SENTINEL_LAN_PSK_882_SUPER_SECRET";

        var options = new NetClipLoggingBootstrapOptions(
            StartupLevelOverride: AppLogLevelOption.Trace,
            StartupLevelSource: LogLevelSource.CommandLine,
            EnableStructuredJsonLogOverride: true,
            UseAsyncSink: false);

        using (var runtime = NetClipLoggingHost.InitializeDirectory(logsDir, options))
        {
            var logger = runtime.CreateLogger<LoggingAndDiagnosticsTests>();

            // 1. Direct sensitive property names must be scrubbed
            logger.LogInformation(
                "Test sensitive properties: TextContent={TextContent}, SharedKey={SharedKey}, Password={Password}",
                clipSentinel,
                pskSentinel,
                "MySecretPass123!");

            // 2. Destructuring domain objects must never expose secrets or clipboard text
            var entry = new ClipboardEntry
            {
                Id = 42,
                ContentType = ClipboardContentType.Text,
                ContentHash = "abcdef1234567890abcdef1234567890",
                TextContent = clipSentinel,
                PreviewText = clipSentinel,
                ByteSize = 24,
                SourceApp = "Code"
            };
            var settings = new AppSettings
            {
                LanSyncEnabled = true,
                LanSyncSharedKey = pskSentinel
            };
            var peer = new LanPeer
            {
                Id = 7,
                DeviceName = "Workstation",
                Host = "192.168.1.20",
                Port = 23443,
                SharedKey = pskSentinel,
                KeyFingerprint = "AA11-BB22"
            };

            runtime.RootSerilogLogger.Information("Destructured objects: {@Entry} {@Settings} {@Peer}", entry, settings, peer);
        }

        var allFiles = Directory.GetFiles(logsDir, "netclip-*.*");
        Assert.Contains(allFiles, f => f.EndsWith(".log", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(allFiles, f => f.EndsWith(".clef", StringComparison.OrdinalIgnoreCase));

        foreach (var file in allFiles)
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain(clipSentinel, text);
            Assert.DoesNotContain(pskSentinel, text);
            Assert.DoesNotContain("MySecretPass123!", text);
            Assert.Contains(SensitivePropertyRedactionEnricher.RedactedPlaceholder, text);
        }
    }

    [Fact]
    public void LoggingRuntime_PropagatesCorrelationScopeAndFlushesAsyncSink()
    {
        var logsDir = Path.Combine(_tempDir, "async_scope");
        var options = new NetClipLoggingBootstrapOptions(
            StartupLevelOverride: AppLogLevelOption.Information,
            StartupLevelSource: LogLevelSource.CommandLine,
            UseAsyncSink: true);

        string capturedId;
        using (var runtime = NetClipLoggingHost.InitializeDirectory(logsDir, options))
        {
            var logger = runtime.CreateLogger<LoggingAndDiagnosticsTests>();
            using (LogCorrelation.BeginCaptureScope(logger, out capturedId))
            {
                logger.LogInformation("Scoped capture event #{EntryId}", 101);
            }
        }

        var logFiles = Directory.GetFiles(logsDir, "netclip-*.log");
        Assert.NotEmpty(logFiles);
        var content = string.Join("\n", logFiles.Select(File.ReadAllText));
        Assert.Contains($"[{capturedId}] Scoped capture event #101", content);
    }

    [Fact]
    public async Task Phase1_SqliteStorageAndDataTransfer_EmitExpectedStructuredEventsWithoutLeakingText()
    {
        const string secretClipText = "TOP_SECRET_SQLITE_CLIP_TEXT_7731";
        var dbPath = Path.Combine(_tempDir, "phase1.db");
        var imgDir = Path.Combine(_tempDir, "images");
        var exportJson = Path.Combine(_tempDir, "export.json");

        var provider = new TestInMemoryLoggerProvider();
        var connFactory = new SqliteConnectionFactory(dbPath, pooling: false, logger: provider.CreateLogger<SqliteConnectionFactory>());
        var repo = new SqliteClipboardRepository(connFactory, provider.CreateLogger<SqliteClipboardRepository>());
        var settingsRepo = new SqliteSettingsRepository(connFactory, logger: provider.CreateLogger<SqliteSettingsRepository>());
        var imageStorage = new LocalImageStorageService(imgDir, provider.CreateLogger<LocalImageStorageService>());
        var transfer = new DataTransferService(repo, imageStorage, provider.CreateLogger<DataTransferService>());

        await repo.InitializeAsync();
        await settingsRepo.SaveAsync(new AppSettings { LanSyncEnabled = true });

        var saved = await repo.UpsertAsync(new ClipboardEntry
        {
            ContentType = ClipboardContentType.Text,
            ContentHash = ContentHashHelper.ComputeTextHash(secretClipText),
            TextContent = secretClipText,
            PreviewText = secretClipText,
            ByteSize = secretClipText.Length,
            SourceApp = "Code",
            CreatedAtUtc = DateTimeOffset.UtcNow,
            LastUsedAtUtc = DateTimeOffset.UtcNow
        });

        _ = await repo.QueryAsync(new ClipboardQuery { SearchText = "TOP_SECRET", Limit = 10 });
        await transfer.ExportJsonAsync(exportJson);
        await Assert.ThrowsAsync<ArgumentException>(() => imageStorage.SavePngAsync("../escape", [1, 2, 3, 4]));

        var records = provider.Entries;
        Assert.Contains(records, r => r.EventId.Id == 4001); // SqliteWalInitialized
        Assert.Contains(records, r => r.EventId.Id == 4010); // SchemaMigrationStarted
        Assert.Contains(records, r => r.EventId.Id == 4012); // SchemaMigrationCompleted
        Assert.Contains(records, r => r.EventId.Id == 4020 || r.EventId.Id == 4021); // ClipboardQueryCompleted/Slow
        Assert.Contains(records, r => r.EventId.Id == 4022); // ClipboardEntryUpserted
        Assert.Contains(records, r => r.EventId.Id == 4031); // SettingsSaved
        Assert.Contains(records, r => r.EventId.Id == 4050); // ImageStoragePathRejected
        Assert.Contains(records, r => r.EventId.Id == 4060 && r.Properties.TryGetValue(LogCorrelation.CorrelationIdPropertyName, out var cid) && cid?.ToString()?.StartsWith("xfer:") == true);

        // Zero clipboard plaintext leakage in any log message or property
        Assert.All(records, r =>
        {
            Assert.DoesNotContain(secretClipText, r.Message);
            Assert.DoesNotContain("TOP_SECRET", r.Message);
        });
        Assert.True(saved.Id > 0);
    }

    [Fact]
    public async Task Phase2_CoreCaptureAndPasteCoordinator_EmitCorrelationScopedEventsWithoutLeakingContent()
    {
        const string secretText = "PRIVATE_API_TOKEN_994422_DO_NOT_LOG";
        var dbPath = Path.Combine(_tempDir, "phase2.db");
        var imgDir = Path.Combine(_tempDir, "phase2_images");
        var provider = new TestInMemoryLoggerProvider();

        var connFactory = new SqliteConnectionFactory(dbPath, pooling: false, logger: provider.CreateLogger<SqliteConnectionFactory>());
        var repo = new SqliteClipboardRepository(connFactory, provider.CreateLogger<SqliteClipboardRepository>());
        var settingsRepo = new SqliteSettingsRepository(connFactory, logger: provider.CreateLogger<SqliteSettingsRepository>());
        var imageStorage = new LocalImageStorageService(imgDir, provider.CreateLogger<LocalImageStorageService>());
        var gateway = new StubGateway { NextPayload = new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = secretText } };
        var fg = new StubForeground { BlockByElevation = true, ProcessName = "Taskmgr" };
        using var history = new ClipboardHistoryService(
            repo,
            settingsRepo,
            imageStorage,
            gateway,
            fg,
            logger: provider.CreateLogger<ClipboardHistoryService>());
        await history.InitializeAsync();

        ClipboardEntry? captured;
        using (LogCorrelation.BeginCaptureScope(provider.CreateLogger("CaptureTest"), out var capId))
        {
            captured = await history.CaptureCurrentClipboardAsync();
            Assert.NotNull(captured);
            Assert.Contains(provider.Entries, r =>
                r.EventId.Id == 3014 &&
                r.Properties.TryGetValue(LogCorrelation.CorrelationIdPropertyName, out var cid) &&
                string.Equals(cid?.ToString(), capId, StringComparison.Ordinal));
        }

        var coordinator = new PasteExecutionCoordinator(history, fg, provider.CreateLogger<PasteExecutionCoordinator>());
        var pasteRes = await coordinator.PasteEntryToTargetAsync(captured!, targetHwnd: 0x1234, allowAutoPaste: true);
        Assert.True(pasteRes.BlockedByElevation);
        Assert.Contains(provider.Entries, r =>
            r.EventId.Id == 3031 &&
            r.Level == LogLevel.Warning &&
            r.Properties.TryGetValue(LogCorrelation.CorrelationIdPropertyName, out var pid) &&
            pid?.ToString()?.StartsWith("paste:") == true);

        Assert.All(provider.Entries, r => Assert.DoesNotContain(secretText, r.Message));
    }

    [Fact]
    public async Task Phase3_LanSync_EmitsAuditAndTransferEventsWithoutLeakingKeyOrPayload()
    {
        const string psk = "LAN_SYNC_AUDIT_SUPER_SECRET_KEY_2026!";
        const string clipSecret = "LAN_SYNC_SECRET_CLIPBOARD_BODY_8842";

        var srvDir = Path.Combine(_tempDir, "lan_srv");
        var cliDir = Path.Combine(_tempDir, "lan_cli");
        Directory.CreateDirectory(srvDir);
        Directory.CreateDirectory(cliDir);

        var srvLogs = new TestInMemoryLoggerProvider();
        var cliLogs = new TestInMemoryLoggerProvider();

        var srvFactory = new SqliteConnectionFactory(Path.Combine(srvDir, "srv.db"), pooling: false);
        var srvRepo = new SqliteClipboardRepository(srvFactory);
        var srvSettings = new SqliteSettingsRepository(srvFactory);
        var srvPeers = new SqliteLanPeerRepository(srvFactory);
        var srvImg = new LocalImageStorageService(Path.Combine(srvDir, "images"));
        using var srvHistory = new ClipboardHistoryService(srvRepo, srvSettings, srvImg, new StubGateway(), new StubForeground());
        await srvHistory.InitializeAsync();
        await srvHistory.UpdateSettingsAsync(srvHistory.CurrentSettings with { LanDeviceId = "server-device-log-test" });

        var cliFactory = new SqliteConnectionFactory(Path.Combine(cliDir, "cli.db"), pooling: false);
        var cliRepo = new SqliteClipboardRepository(cliFactory);
        var cliSettings = new SqliteSettingsRepository(cliFactory);
        var cliPeers = new SqliteLanPeerRepository(cliFactory);
        var cliImg = new LocalImageStorageService(Path.Combine(cliDir, "images"));
        using var cliHistory = new ClipboardHistoryService(cliRepo, cliSettings, cliImg, new StubGateway(), new StubForeground());
        await cliHistory.InitializeAsync();
        await cliHistory.UpdateSettingsAsync(cliHistory.CurrentSettings with { LanDeviceId = "client-device-log-test" });

        await using var server = new LanSyncService(srvPeers, srvHistory, srvImg, srvLogs.CreateLogger<LanSyncService>());
        await using var client = new LanSyncService(cliPeers, cliHistory, cliImg, cliLogs.CreateLogger<LanSyncService>());

        var port = Random.Shared.Next(36000, 46000);
        await server.StartAsync(port, psk, "ServerNode");

        var peer = await client.AddOrUpdatePeerAsync(new LanPeer
        {
            DeviceName = "ServerNode",
            Host = "127.0.0.1",
            Port = port,
            SharedKey = psk,
            Direction = LanSyncDirection.Bidirectional,
            IsEnabled = true
        });

        var clip = new ClipboardEntry
        {
            Id = 55,
            ContentType = ClipboardContentType.Text,
            ContentHash = ContentHashHelper.ComputeTextHash(clipSecret),
            TextContent = clipSecret,
            PreviewText = clipSecret,
            ByteSize = clipSecret.Length,
            SourceApp = "Code",
            CreatedAtUtc = DateTimeOffset.UtcNow,
            LastUsedAtUtc = DateTimeOffset.UtcNow
        };

        var sendRes = await client.SendClipToPeerAsync(peer, clip);
        Assert.True(sendRes.Succeeded, sendRes.ErrorMessage);

        // Trigger a security audit event with wrong key
        var badPeer = peer with { Id = 0, SharedKey = "WRONG_SECRET_KEY_FOR_AUDIT_TEST_999" };
        var rejected = await client.SendClipToPeerAsync(badPeer, clip);
        Assert.False(rejected.Succeeded);

        await server.StopAsync();

        Assert.Contains(srvLogs.Entries, r => r.EventId.Id == 5001); // LanTcpListenerStarted
        Assert.Contains(srvLogs.Entries, r => r.EventId.Id == 5030); // LanClipReceived
        Assert.Contains(srvLogs.Entries, r => r.EventId.Id == 5042 && r.Level == LogLevel.Warning); // LanSecurityHandshakeRejected
        Assert.Contains(srvLogs.Entries, r => r.EventId.Id == 5004); // LanSyncStopped
        Assert.Contains(cliLogs.Entries, r => r.EventId.Id == 5021 && r.Properties.TryGetValue(LogCorrelation.CorrelationIdPropertyName, out var sid) && sid?.ToString()?.StartsWith("lan:") == true);
        Assert.Contains(cliLogs.Entries, r => r.EventId.Id == 5022 && r.Level == LogLevel.Warning);

        // Zero leakage of PSK or clipboard plaintext in either node's logs
        Assert.All(srvLogs.Entries.Concat(cliLogs.Entries), r =>
        {
            Assert.DoesNotContain(psk, r.Message);
            Assert.DoesNotContain("WRONG_SECRET_KEY_FOR_AUDIT_TEST_999", r.Message);
            Assert.DoesNotContain(clipSecret, r.Message);
        });
    }

    [Fact]
    public async Task Phase4_AvaloniaLoggingBridgeAndUpdateChecker_EmitExpectedEvents()
    {
        var logsDir = Path.Combine(_tempDir, "phase4_bridge");
        var options = new NetClipLoggingBootstrapOptions(
            StartupLevelOverride: AppLogLevelOption.Information,
            StartupLevelSource: LogLevelSource.CommandLine,
            UseAsyncSink: false);

        using (var runtime = NetClipLoggingHost.InitializeDirectory(logsDir, options))
        {
            var bridge = new AvaloniaLoggingBridge(runtime.LoggerFactory);
            Assert.True(bridge.IsEnabled(LogEventLevel.Warning, "Binding"));
            Assert.True(bridge.IsEnabled(LogEventLevel.Error, "Layout"));
            Assert.False(bridge.IsEnabled(LogEventLevel.Information, "Visual"));

            bridge.Log(LogEventLevel.Warning, "Binding", this, "Simulated binding fallback");
            bridge.Log(LogEventLevel.Information, "Visual", this, "NOISY_VISUAL_INFO_FILTERED");
        }

        var text = string.Join("\n", Directory.GetFiles(logsDir, "netclip-*.log").Select(File.ReadAllText));
        Assert.Contains("Avalonia.Binding", text);
        Assert.Contains("Simulated binding fallback", text);
        Assert.DoesNotContain("NOISY_VISUAL_INFO_FILTERED", text);

        // Verify GitHubUpdateCheckService emits EventId 8001 on success
        var provider = new TestInMemoryLoggerProvider();
        using var http = new HttpClient(new StubHttpHandler("""{"tag_name":"v1.2.0","html_url":"https://example.com/r","body":"notes"}"""));
        var updater = new GitHubUpdateCheckService("1.0.0", "https://example.com/latest", http, provider.CreateLogger<GitHubUpdateCheckService>());
        var updateRes = await updater.CheckForUpdatesAsync();
        Assert.True(updateRes.Succeeded);
        Assert.True(updateRes.HasUpdate);
        Assert.Contains(provider.Entries, r => r.EventId.Id == 8001);
    }

    [Fact]
    public async Task Phase5_DiagnosticsBundleAndSettingsLoggingControl_ExportRedactedZipAndApplyRuntimeLevel()
    {
        const string secretPsk = "BUNDLE_SUPER_SECRET_PSK_2026_DO_NOT_LEAK";
        const string secretDeviceId = "device-id-should-be-redacted";
        var dataDir = Path.Combine(_tempDir, "phase5_data");
        var logsDir = Path.Combine(dataDir, "logs");
        var imagesDir = Path.Combine(dataDir, "images");
        var dbPath = Path.Combine(dataDir, "netclip.db");
        Directory.CreateDirectory(logsDir);
        Directory.CreateDirectory(imagesDir);

        var paths = new ResolvedStoragePaths(
            IsPortableMode: false,
            DataDirectory: dataDir,
            DatabasePath: dbPath,
            ImagesDirectory: imagesDir,
            LogsDirectory: logsDir,
            ConfiguredCustomDatabasePath: null);

        var options = new NetClipLoggingBootstrapOptions(UseAsyncSink: false);
        using var runtime = NetClipLoggingHost.Initialize(paths, options);
        runtime.CreateLogger("Phase5Test").LogInformation("Baseline diagnostic entry");

        // Seed a historical log file and a dummy DB/PNG to ensure DB/PNG are NEVER bundled
        File.WriteAllText(Path.Combine(logsDir, "netclip-20261205.log"), "historical log line");
        File.WriteAllText(dbPath, "SQLITE_DUMMY_CONTENT_NEVER_BUNDLE");
        File.WriteAllBytes(Path.Combine(imagesDir, "deadbeef.png"), [0x89, 0x50, 0x4E, 0x47]);

        var bundlePath = Path.Combine(_tempDir, "diagnostics.zip");
        var provider = new TestInMemoryLoggerProvider();
        var bundleSvc = new DiagnosticsBundleService(provider.CreateLogger<DiagnosticsBundleService>());
        var settings = new AppSettings
        {
            LanSyncEnabled = true,
            LanSyncSharedKey = secretPsk,
            LanDeviceId = secretDeviceId,
            IgnoredApps = ["1Password.exe", "MyCustomVault.exe"],
            LogLevel = AppLogLevelOption.Debug,
            EnableStructuredJsonLog = true
        };

        var result = await bundleSvc.ExportBundleAsync(
            bundlePath,
            paths,
            settings,
            new ClipboardStats(12, 8, 2, 2, 3, 2, 1, 1, 1, 1, 4096),
            dbSizeBytes: 8192,
            lanListenerRunning: true,
            lanPeerCount: 2,
            hotkeyConflictCount: 0,
            loggingControl: runtime);

        Assert.True(File.Exists(result.BundlePath));
        Assert.True(result.IncludedLogFiles >= 1);
        Assert.Contains(provider.Entries, r => r.EventId.Id == 8020);

        using (var zip = ZipFile.OpenRead(result.BundlePath))
        {
            var entryNames = zip.Entries.Select(e => e.FullName).ToArray();
            Assert.Contains("environment.json", entryNames);
            Assert.Contains("settings-redacted.json", entryNames);
            Assert.Contains(entryNames, n => n.StartsWith("logs/netclip-", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(entryNames, n => n.EndsWith(".db", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(entryNames, n => n.EndsWith(".png", StringComparison.OrdinalIgnoreCase));

            foreach (var entry in zip.Entries)
            {
                using var reader = new StreamReader(entry.Open());
                var body = await reader.ReadToEndAsync();
                Assert.DoesNotContain(secretPsk, body);
                Assert.DoesNotContain(secretDeviceId, body);
                Assert.DoesNotContain("MyCustomVault.exe", body);
                Assert.DoesNotContain("SQLITE_DUMMY_CONTENT_NEVER_BUNDLE", body);
            }
        }

        // Verify SettingsViewModel saves logging preferences and applies them live to runtime
        var factory = new SqliteConnectionFactory(Path.Combine(_tempDir, "settings_vm.db"), pooling: false);
        var repo = new SqliteClipboardRepository(factory);
        var settingsRepo = new SqliteSettingsRepository(factory);
        var peerRepo = new SqliteLanPeerRepository(factory);
        var imgStorage = new LocalImageStorageService(Path.Combine(_tempDir, "svm_images"));
        using var history = new ClipboardHistoryService(repo, settingsRepo, imgStorage, new StubGateway(), new StubForeground());
        await history.InitializeAsync();
        await using var lanSync = new LanSyncService(peerRepo, history, imgStorage);
        var transfer = new DataTransferService(repo, imgStorage);

        var vm = new SettingsViewModel(
            history,
            lanSync,
            transfer,
            new NoOpStartupRegistrationService(),
            paths,
            hotkeyService: null,
            activeHotkeyConflictCount: 0,
            loggingControl: runtime);

        vm.SelectedLogLevelIndex = (int)AppLogLevelOption.Debug;
        vm.EnableStructuredJsonLog = true;
        vm.AutoRevertDebugLogAfter30Min = true;
        await vm.SaveAndApplyCommand.ExecuteAsync(null);

        Assert.Equal(AppLogLevelOption.Debug, history.CurrentSettings.LogLevel);
        Assert.Equal(AppLogLevelOption.Debug, runtime.EffectiveLevel);
        Assert.True(runtime.StructuredJsonLogEnabled);
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly string _json;
        public StubHttpHandler(string json) => _json = json;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_json, Encoding.UTF8, "application/json")
            };
            return Task.FromResult(resp);
        }
    }

    private sealed class StubGateway : IClipboardGateway
    {
        public ClipboardPayload? NextPayload { get; set; }
        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default) => Task.FromResult(NextPayload);
        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class StubForeground : IForegroundWindowService
    {
        public bool BlockByElevation { get; set; }
        public string ProcessName { get; set; } = "Code";
        public nint CaptureForegroundWindow() => 0x1234;
        public string? GetForegroundProcessName() => ProcessName;
        public string? GetProcessNameForWindow(nint windowHandle) => ProcessName;
        public Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default) => Task.CompletedTask;
        public Task<PasteExecutionResult> RestoreAndPasteAsync(nint targetWindowHandle, PasteShortcutStyle shortcut, int delayMs = 70, CancellationToken ct = default)
            => Task.FromResult(new PasteExecutionResult(!BlockByElevation, BlockByElevation, ProcessName, shortcut));
        public void BringWindowToFront(nint windowHandle) { }
        public void TryEnableRoundedGlassWindow(nint windowHandle) { }
    }

    private sealed class TestManualTimeProvider : TimeProvider
    {
        private readonly object _lock = new();
        private DateTimeOffset _utcNow;
        private readonly List<TestManualTimer> _timers = new();

        public TestManualTimeProvider(DateTimeOffset initialUtc) => _utcNow = initialUtc;

        public override DateTimeOffset GetUtcNow()
        {
            lock (_lock) return _utcNow;
        }

        public void Advance(TimeSpan delta)
        {
            List<TestManualTimer> due;
            lock (_lock)
            {
                _utcNow = _utcNow.Add(delta);
                due = _timers.Where(t => !t.Disposed && t.DueAtUtc <= _utcNow).ToList();
                foreach (var t in due)
                {
                    t.DueAtUtc = DateTimeOffset.MaxValue;
                }
            }

            foreach (var t in due)
            {
                t.Fire();
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new TestManualTimer(callback, state, GetUtcNow().Add(dueTime));
            lock (_lock) _timers.Add(timer);
            return timer;
        }

        private sealed class TestManualTimer : ITimer
        {
            private readonly TimerCallback _callback;
            private readonly object? _state;
            public DateTimeOffset DueAtUtc { get; set; }
            public bool Disposed { get; private set; }

            public TestManualTimer(TimerCallback callback, object? state, DateTimeOffset dueAtUtc)
            {
                _callback = callback;
                _state = state;
                DueAtUtc = dueAtUtc;
            }

            public void Fire() => _callback(_state);
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() => Disposed = true;
            public ValueTask DisposeAsync()
            {
                Disposed = true;
                return ValueTask.CompletedTask;
            }
        }
    }
}
