using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Microsoft.Data.Sqlite;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Logging;
using NetClip.Infrastructure.Storage;
using NetClip.Platform.Windows;
using Xunit;

namespace NetClip.Tests;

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

    public async Task InitializeAsync()
    {
        await _repo.InitializeAsync();
    }

    public Task DisposeAsync()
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

        return Task.CompletedTask;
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

        await _repo.VacuumAsync();
    }

    [Fact]
    public void RollingFileLogger_PrunesNumericallyAndOnIntraDayRotation()
    {
        var logsDir = Path.Combine(_tempDir, "logs");
        Directory.CreateDirectory(logsDir);

        // Pre-seed sequence .1..12 for today so lexicographical sort would have deleted .10/.11/.12 before .2!
        var today = DateOnly.FromDateTime(DateTime.Now).ToString("yyyyMMdd");
        for (var seq = 1; seq <= 12; seq++)
        {
            var path = Path.Combine(logsDir, $"netclip-{today}.{seq}.log");
            File.WriteAllText(path, new string('X', 5000));
        }

        // Minimum maxFileSizeBytes (4096) triggers intra-day rotation; maxRetainedFiles=4 keeps newest 4
        using (var logger = new RollingFileLogger(logsDir, maxFileSizeBytes: 4096, retentionDays: 7, maxRetainedFiles: 4))
        {
            for (var i = 0; i < 6; i++)
            {
                logger.Log(AppLogLevel.Info, "Test", new string('L', 2500));
            }
        }

        var remaining = Directory.GetFiles(logsDir, "netclip-*.log")
            .Select(Path.GetFileName)
            .ToArray();

        Assert.True(remaining.Length <= 4, $"Expected <= 4 retained files, got {remaining.Length}: {string.Join(", ", remaining)}");
        // Verify numeric sort preserved high sequence numbers (.12 / .11) and deleted low ones (.1 / .2)
        Assert.DoesNotContain($"netclip-{today}.1.log", remaining);
        Assert.DoesNotContain($"netclip-{today}.2.log", remaining);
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
}
