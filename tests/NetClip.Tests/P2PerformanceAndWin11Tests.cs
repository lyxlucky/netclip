using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Logging;
using NetClip.Infrastructure.Storage;
using NetClip.Platform.Windows;
using NetClip.TestKit.Traits;
using NSubstitute;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Integration)]
[Trait(TestCategories.Key, TestCategories.Performance)]
public sealed class P2PerformanceAndWin11Tests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteClipboardRepository _repo;
    private readonly LocalImageStorageService _imageStorage;

    public P2PerformanceAndWin11Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipP2Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _factory = new SqliteConnectionFactory(Path.Combine(_tempDir, "p2.db"), pooling: false);
        _repo = new SqliteClipboardRepository(_factory);
        _imageStorage = new LocalImageStorageService(Path.Combine(_tempDir, "images"));
    }

    public async ValueTask InitializeAsync()
    {
        await _repo.InitializeAsync();
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore transient test cleanup errors
        }

        return ValueTask.CompletedTask;
    }

    [Fact]
    public void ContentHashHelper_StreamingTextHash_MatchesLegacySha256Exactly()
    {
        // Multi-chunk Unicode (CJK + emoji surrogate pairs + ASCII) spanning several 16 KB chunks
        var sb = new StringBuilder(120_000);
        for (var i = 0; i < 2_500; i++)
        {
            sb.Append("NetClip 剪贴板 🚀 #").Append(i).Append(" — SELECT * FROM entries;\n");
        }

        var largeText = sb.ToString();
        var streamingHash = ContentHashHelper.ComputeTextHash(largeText);

        var expectedBytes = SHA256.HashData(Encoding.UTF8.GetBytes("text:" + largeText));
        var expectedHash = Convert.ToHexString(expectedBytes).ToLowerInvariant();

        Assert.Equal(expectedHash, streamingHash);
    }

    [Fact]
    public void ContentHashHelper_BuildCompactTextPreview_RespectsMaxLinesAndLengthWithoutSplit()
    {
        var text = "  Line 1  \r\n\r\n   \t\nLine 2\nLine 3\nLine 4\nLine 5\nLine 6";
        var preview = ContentHashHelper.BuildCompactTextPreview(text, maxLength: 100);

        Assert.Equal("Line 1 ↵ Line 2 ↵ Line 3 ↵ Line 4", preview);

        var truncated = ContentHashHelper.BuildCompactTextPreview(new string('A', 500), maxLength: 100);
        Assert.Equal(101, truncated.Length); // 100 chars + ellipsis
        Assert.EndsWith("…", truncated);
    }

    [Fact]
    public void SemanticClassifier_NonBacktrackingAndSizeGuards_StayFastOnAdversarialInput()
    {
        var adversarial = string.Concat(Enumerable.Repeat("SELECT a FROM b; import x from 'y'; const z = 1; ", 15_000));
        var sw = Stopwatch.StartNew();
        var kind = SemanticClassifier.Classify(ClipboardContentType.Text, adversarial);
        sw.Stop();

        Assert.Equal(SemanticClipKind.Code, kind);
        Assert.True(sw.ElapsedMilliseconds < 1500, $"Expected fast bounded scan, took {sw.ElapsedMilliseconds}ms");

        // Oversized > 512 KB JSON should not trigger full JsonDocument.Parse
        var hugeJson = "{\"payload\":\"" + new string('x', 600 * 1024) + "\"}";
        var jsonKind = SemanticClassifier.Classify(ClipboardContentType.Text, hugeJson);
        Assert.NotEqual(SemanticClipKind.Json, jsonKind);
    }

    [Fact]
    public async Task SchemaMigrator_V7_CreatesAllExpectedIndexes_AndVacuumSucceeds()
    {
        Assert.True(SchemaMigrator.LatestSchemaVersion >= 7);

        await using var conn = await _factory.CreateOpenConnectionAsync();

        var indexes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'index';";
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                indexes.Add(reader.GetString(0));
            }
        }

        Assert.Contains("idx_entries_image_path", indexes);
        Assert.Contains("idx_entries_hotkey_gesture", indexes);
        Assert.Contains("idx_entries_unprotected", indexes);
        Assert.Contains("idx_entries_created_at", indexes);
        Assert.Contains("idx_entries_most_pasted", indexes);
        Assert.Contains("idx_auto_rules_group", indexes);
        Assert.Contains("idx_entries_stats_cover", indexes);

        await _repo.VacuumAsync();
    }

    [Fact]
    public async Task SchemaMigrator_V11_StatsQueryUsesCoveringIndex_AndUpgradesFromV10()
    {
        Assert.True(SchemaMigrator.LatestSchemaVersion >= 11);

        var dbPath = Path.Combine(_tempDir, "v11_stats_cover.db");
        var factory = new SqliteConnectionFactory(dbPath, pooling: false);
        var repo = new SqliteClipboardRepository(factory);
        await repo.InitializeAsync();

        var now = DateTimeOffset.UtcNow;
        await repo.UpsertAsync(new ClipboardEntry
        {
            ContentType = ClipboardContentType.Text,
            SemanticKind = SemanticClipKind.Code,
            ContentHash = ContentHashHelper.ComputeTextHash("var x = 1;"),
            TextContent = "var x = 1;",
            PreviewText = "var x = 1;",
            ByteSize = 10,
            IsPinned = true,
            CreatedAtUtc = now,
            LastUsedAtUtc = now
        });

        // Verify SQLite chooses the covering index for the GetStatsAsync aggregation query
        await using (var conn = await factory.CreateOpenConnectionAsync())
        {
            var planLines = new List<string>();
            await using (var planCmd = conn.CreateCommand())
            {
                planCmd.CommandText = """
                    EXPLAIN QUERY PLAN
                    SELECT
                        COUNT(*),
                        COALESCE(SUM(CASE WHEN content_type = 0 THEN 1 ELSE 0 END), 0),
                        COALESCE(SUM(CASE WHEN content_type = 1 THEN 1 ELSE 0 END), 0),
                        COALESCE(SUM(CASE WHEN content_type = 2 THEN 1 ELSE 0 END), 0),
                        COALESCE(SUM(CASE WHEN is_pinned = 1 THEN 1 ELSE 0 END), 0),
                        COALESCE(SUM(CASE WHEN semantic_kind IN (1, 2) THEN 1 ELSE 0 END), 0),
                        COALESCE(SUM(CASE WHEN semantic_kind = 3 THEN 1 ELSE 0 END), 0),
                        COALESCE(SUM(CASE WHEN semantic_kind IN (0, 4, 6, 7) THEN 1 ELSE 0 END), 0),
                        COALESCE(SUM(CASE WHEN created_at_utc >= @today_start THEN 1 ELSE 0 END), 0),
                        COALESCE(SUM(CASE WHEN is_from_lan = 1 THEN 1 ELSE 0 END), 0),
                        COALESCE(SUM(CASE WHEN content_type = 1 THEN byte_size ELSE 0 END), 0),
                        COALESCE(SUM(CASE WHEN semantic_kind = 4 THEN 1 ELSE 0 END), 0),
                        COALESCE(SUM(CASE WHEN semantic_kind = 7 THEN 1 ELSE 0 END), 0)
                    FROM clipboard_entries;
                    """;
                planCmd.Parameters.AddWithValue("@today_start", now.AddHours(-1).ToString("O"));

                await using var reader = await planCmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    planLines.Add(reader.GetString(3));
                }
            }

            Assert.Contains(planLines, line =>
                line.Contains("COVERING INDEX", StringComparison.OrdinalIgnoreCase) &&
                line.Contains("idx_entries_stats_cover", StringComparison.OrdinalIgnoreCase));

            // Simulate legacy v10 DB upgrade -> v11
            await using (var downgradeCmd = conn.CreateCommand())
            {
                downgradeCmd.CommandText = """
                    DROP INDEX IF EXISTS idx_entries_stats_cover;
                    PRAGMA user_version = 10;
                    """;
                await downgradeCmd.ExecuteNonQueryAsync();
            }

            await SchemaMigrator.MigrateAsync(conn);

            await using var verCmd = conn.CreateCommand();
            verCmd.CommandText = "PRAGMA user_version;";
            Assert.Equal((long)SchemaMigrator.LatestSchemaVersion, (long)(await verCmd.ExecuteScalarAsync())!);

            await using var idxCmd = conn.CreateCommand();
            idxCmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='index' AND name='idx_entries_stats_cover';";
            Assert.Equal(1L, Convert.ToInt64(await idxCmd.ExecuteScalarAsync()));
        }

        var stats = await repo.GetStatsAsync();
        Assert.Equal(1, stats.TotalCount);
        Assert.Equal(1, stats.PinnedCount);
        Assert.Equal(1, stats.CodeJsonCount);
    }

    [Fact]
    public async Task ClipboardHistoryService_GetStatsAsync_CoalescesConcurrentCallsWithoutPoisoningOnCancel()
    {
        var gate = new TaskCompletionSource<ClipboardStats>(TaskCreationOptions.RunContinuationsAsynchronously);
        var callCount = 0;
        var expected = new ClipboardStats(TotalCount: 42, TextCount: 40, ImageCount: 2, FilesCount: 0, PinnedCount: 3);

        var mockRepo = NSubstitute.Substitute.For<IClipboardRepository>();
        mockRepo.GetStatsAsync(NSubstitute.Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                var n = Interlocked.Increment(ref callCount);
                return n == 1 ? gate.Task : Task.FromResult(expected with { TotalCount = 43 });
            });
        var mockSettings = NSubstitute.Substitute.For<ISettingsRepository>();
        var mockImg = NSubstitute.Substitute.For<IImageStorageService>();
        var mockGw = NSubstitute.Substitute.For<IClipboardGateway>();
        var mockFg = NSubstitute.Substitute.For<IForegroundWindowService>();

        using var svc = new ClipboardHistoryService(mockRepo, mockSettings, mockImg, mockGw, mockFg);

        using var cancelCts = new CancellationTokenSource();
        var t1 = svc.GetStatsAsync();
        var t2 = svc.GetStatsAsync();
        var tCanceled = svc.GetStatsAsync(cancelCts.Token);
        var t3 = svc.GetStatsAsync();

        // Cancel one waiter while shared DB query is still in flight
        cancelCts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tCanceled);

        // Complete the single underlying query
        gate.SetResult(expected);
        var results = await Task.WhenAll(t1, t2, t3);

        Assert.Equal(1, Volatile.Read(ref callCount));
        Assert.All(results, r => Assert.Equal(42, r.TotalCount));

        // Subsequent call after completion executes fresh (zero stale caching)
        var fresh = await svc.GetStatsAsync();
        Assert.Equal(2, Volatile.Read(ref callCount));
        Assert.Equal(43, fresh.TotalCount);
    }

    [Fact]
    public void LoggingRuntime_EnforcesMaxRetainedFilesOnIntraDayRotation()
    {
        var logsDir = Path.Combine(_tempDir, "logs");
        Directory.CreateDirectory(logsDir);

        var options = new NetClipLoggingBootstrapOptions(
            StartupLevelOverride: AppLogLevelOption.Information,
            StartupLevelSource: LogLevelSource.CommandLine,
            MaxFileSizeBytes: 4096,
            RetentionDays: 7,
            MaxRetainedFiles: 4,
            UseAsyncSink: false);

        using (var runtime = NetClipLoggingHost.InitializeDirectory(logsDir, options))
        {
            var logger = runtime.CreateLogger("BurstTest");
            for (var i = 0; i < 12; i++)
            {
                logger.LogInformation("Chunk #{Index} {Data}", i, new string('L', 2500));
            }
        }

        var remaining = Directory.GetFiles(logsDir, "netclip-*.log")
            .Select(Path.GetFileName)
            .ToArray();

        Assert.True(remaining.Length >= 2, $"Expected rotated log files, got {remaining.Length}");
        Assert.True(remaining.Length <= 4, $"Expected <= 4 retained files, got {remaining.Length}: {string.Join(", ", remaining)}");
    }

    [Fact]
    public async Task LocalImageStorage_CleanupOrphanImages_RemovesStaleTmpFilesOnly()
    {
        var imagesDir = Path.Combine(_tempDir, "images");
        Directory.CreateDirectory(imagesDir);

        var staleTmp = Path.Combine(imagesDir, "stale_aborted.tmp");
        var freshTmp = Path.Combine(imagesDir, "fresh_writing.tmp");
        await File.WriteAllBytesAsync(staleTmp, [1, 2, 3]);
        await File.WriteAllBytesAsync(freshTmp, [4, 5, 6]);
        File.SetLastWriteTimeUtc(staleTmp, DateTime.UtcNow.AddMinutes(-30));
        File.SetLastWriteTimeUtc(freshTmp, DateTime.UtcNow);

        var result = await _imageStorage.CleanupOrphanImagesAsync(new HashSet<string>());

        Assert.Equal(1, result.DeletedFileCount);
        Assert.False(File.Exists(staleTmp));
        Assert.True(File.Exists(freshTmp));
    }

    [Fact]
    public void ImageInspectionHelper_ComputeUniformRenderedImageRect_HandlesLetterboxing()
    {
        // Wide 200x100 image inside 200x200 box => rendered height = 100, centered at Y = 50
        var wideRect = ImageInspectionHelper.ComputeUniformRenderedImageRect(new Size(200, 200), new Size(200, 100));
        Assert.Equal(0, wideRect.X, 3);
        Assert.Equal(50, wideRect.Y, 3);
        Assert.Equal(200, wideRect.Width, 3);
        Assert.Equal(100, wideRect.Height, 3);

        // Tall 100x200 image inside 200x200 box => rendered width = 100, centered at X = 50
        var tallRect = ImageInspectionHelper.ComputeUniformRenderedImageRect(new Size(200, 200), new Size(100, 200));
        Assert.Equal(50, tallRect.X, 3);
        Assert.Equal(0, tallRect.Y, 3);
        Assert.Equal(100, tallRect.Width, 3);
        Assert.Equal(200, tallRect.Height, 3);
    }

    [Fact]
    public void ImageInspectionHelper_HexDumpAndNumberedCode_BoundedOnLargeText()
    {
        var huge = string.Join("\n", Enumerable.Range(1, 5_000).Select(i => $"line-{i:D4}: payload"));
        var numbered = ImageInspectionHelper.BuildNumberedCode(huge, maxLines: 50);
        Assert.Contains(" 1  line-0001: payload", numbered);
        Assert.Contains("50  line-0050: payload", numbered);
        Assert.Contains("已折叠剩余", numbered);

        var hex = ImageInspectionHelper.BuildHexDump(huge, maxBytes: 64);
        Assert.Contains("00000000", hex);
        Assert.Contains("64", hex);
    }

    [Fact]
    public void BorderlessWindowResizeHelper_HitTestEdge_DetectsCornersEdgesAndCenter()
    {
        var bounds = new Rect(0, 0, 800, 600);

        Assert.Equal(WindowEdge.NorthWest, BorderlessWindowResizeHelper.HitTestEdge(bounds, new Point(2, 2)));
        Assert.Equal(WindowEdge.NorthEast, BorderlessWindowResizeHelper.HitTestEdge(bounds, new Point(798, 2)));
        Assert.Equal(WindowEdge.SouthWest, BorderlessWindowResizeHelper.HitTestEdge(bounds, new Point(2, 598)));
        Assert.Equal(WindowEdge.SouthEast, BorderlessWindowResizeHelper.HitTestEdge(bounds, new Point(798, 598)));
        Assert.Equal(WindowEdge.West, BorderlessWindowResizeHelper.HitTestEdge(bounds, new Point(2, 300)));
        Assert.Equal(WindowEdge.East, BorderlessWindowResizeHelper.HitTestEdge(bounds, new Point(798, 300)));
        Assert.Equal(WindowEdge.North, BorderlessWindowResizeHelper.HitTestEdge(bounds, new Point(400, 2)));
        Assert.Equal(WindowEdge.South, BorderlessWindowResizeHelper.HitTestEdge(bounds, new Point(400, 598)));
        Assert.Null(BorderlessWindowResizeHelper.HitTestEdge(bounds, new Point(400, 300)));
    }

    [Fact]
    public async Task WindowsMediaOcrService_IsConfiguredOnWin10Plus_AndHandlesEmptyInput()
    {
        var svc = new WindowsMediaOcrService();
        Assert.Equal(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763), svc.IsConfigured);

        var res = await svc.RecognizeAsync(Array.Empty<byte>());
        Assert.False(res.Succeeded);
        Assert.Equal(string.Empty, res.ExtractedText);
    }

    [Fact]
    public void WindowsStartupService_RejectsBareDotnetHostExecutable()
    {
        var svc = new WindowsStartupService();
        var result = svc.SetLaunchAtStartup(true, @"C:\Program Files\dotnet\dotnet.exe");
        Assert.False(result);
    }

    [Fact]
    public async Task SchemaMigrator_V12_TopSourceAppsQueryUsesCoveringIndex_AndUpgradesFromV11()
    {
        Assert.True(SchemaMigrator.LatestSchemaVersion >= 12);

        var dbPath = Path.Combine(_tempDir, "v12_source_app_cover.db");
        var factory = new SqliteConnectionFactory(dbPath, pooling: false);
        var repo = new SqliteClipboardRepository(factory);
        await repo.InitializeAsync();

        var now = DateTimeOffset.UtcNow;
        await repo.UpsertAsync(new ClipboardEntry
        {
            ContentType = ClipboardContentType.Text,
            SemanticKind = SemanticClipKind.Code,
            ContentHash = ContentHashHelper.ComputeTextHash("var y = 2;"),
            TextContent = "var y = 2;",
            PreviewText = "var y = 2;",
            ByteSize = 10,
            SourceApp = "Code.exe",
            CreatedAtUtc = now,
            LastUsedAtUtc = now
        });

        await using (var conn = await factory.CreateOpenConnectionAsync())
        {
            var planLines = new List<string>();
            await using (var planCmd = conn.CreateCommand())
            {
                planCmd.CommandText = """
                    EXPLAIN QUERY PLAN
                    SELECT source_app
                    FROM clipboard_entries
                    WHERE source_app IS NOT NULL AND source_app != ''
                    GROUP BY source_app COLLATE NOCASE
                    ORDER BY COUNT(*) DESC, MAX(last_used_at_utc) DESC
                    LIMIT 12;
                    """;
                await using var reader = await planCmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    planLines.Add(reader.GetString(3));
                }
            }

            Assert.Contains(planLines, line =>
                line.Contains("COVERING INDEX", StringComparison.OrdinalIgnoreCase) &&
                line.Contains("idx_entries_source_app_cover", StringComparison.OrdinalIgnoreCase));

            // Verify clean V11 -> V12 upgrade
            await using (var downgradeCmd = conn.CreateCommand())
            {
                downgradeCmd.CommandText = """
                    DROP INDEX IF EXISTS idx_entries_source_app_cover;
                    PRAGMA user_version = 11;
                    """;
                await downgradeCmd.ExecuteNonQueryAsync();
            }

            await SchemaMigrator.MigrateAsync(conn);

            await using var verCmd = conn.CreateCommand();
            verCmd.CommandText = "PRAGMA user_version;";
            Assert.Equal((long)SchemaMigrator.LatestSchemaVersion, (long)(await verCmd.ExecuteScalarAsync())!);

            await using var idxCmd = conn.CreateCommand();
            idxCmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='index' AND name='idx_entries_source_app_cover';";
            Assert.Equal(1L, Convert.ToInt64(await idxCmd.ExecuteScalarAsync()));
        }

        var topApps = await repo.GetTopSourceAppsAsync();
        Assert.Contains("Code.exe", topApps);
    }

    [Fact]
    public void SemanticClassifier_Classify40KbCodeAndJson_StaysWithinLowAllocationBudget()
    {
        var sbCode = new StringBuilder(42 * 1024);
        for (var i = 0; i < 360; i++)
        {
            sbCode.Append("public sealed class Worker").Append(i).Append(" { public int Run() => ").Append(i).Append("; }\n");
        }

        var sbJson = new StringBuilder(42 * 1024);
        sbJson.Append("{\"items\":[");
        for (var i = 0; i < 550; i++)
        {
            if (i > 0) sbJson.Append(',');
            sbJson.Append("{\"id\":").Append(i).Append(",\"name\":\"item-").Append(i).Append("\",\"enabled\":true}");
        }

        sbJson.Append("]}");

        string[] samples =
        [
            "Plain English clipboard text with no special tokens",
            sbCode.ToString(),
            sbJson.ToString(),
            "https://github.com/AvaloniaUI/Avalonia/issues/12345?utm_source=perf",
            @"$$\int_{-\infty}^{\infty} e^{-x^2}\,dx = \sqrt{\pi}$$"
        ];

        // Warmup
        foreach (var s in samples)
        {
            _ = SemanticClassifier.Classify(ClipboardContentType.Text, s);
        }

        var allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (var iter = 0; iter < 50; iter++)
        {
            Assert.Equal(SemanticClipKind.Text, SemanticClassifier.Classify(ClipboardContentType.Text, samples[0]));
            Assert.Equal(SemanticClipKind.Code, SemanticClassifier.Classify(ClipboardContentType.Text, samples[1]));
            Assert.Equal(SemanticClipKind.Json, SemanticClassifier.Classify(ClipboardContentType.Text, samples[2]));
            Assert.Equal(SemanticClipKind.Link, SemanticClassifier.Classify(ClipboardContentType.Text, samples[3]));
            Assert.Equal(SemanticClipKind.Latex, SemanticClassifier.Classify(ClipboardContentType.Text, samples[4]));
        }

        var avgAllocBytes = (GC.GetAllocatedBytesForCurrentThread() - allocBefore) / 50.0;
        Assert.True(avgAllocBytes < 16 * 1024, $"Expected streaming zero-DOM classification < 16 KB/batch, allocated {avgAllocBytes:N0} B/batch");
    }
}
