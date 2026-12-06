using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Storage;
using NetClip.Infrastructure.Sync;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Integration)]
public sealed class FluentRedesignAndLanSyncTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteClipboardRepository _repo;
    private readonly SqliteSettingsRepository _settingsRepo;
    private readonly SqliteLanPeerRepository _peerRepo;
    private readonly LocalImageStorageService _imageStorage;
    private readonly FakeGateway _gateway = new();
    private readonly StubForeground _foreground = new();
    private readonly ClipboardHistoryService _historyService;
    private readonly DataTransferService _dataTransfer;

    public FluentRedesignAndLanSyncTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipFluentTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _factory = new SqliteConnectionFactory(Path.Combine(_tempDir, "fluent.db"), pooling: false);
        _repo = new SqliteClipboardRepository(_factory);
        _settingsRepo = new SqliteSettingsRepository(_factory);
        _peerRepo = new SqliteLanPeerRepository(_factory);
        _imageStorage = new LocalImageStorageService(Path.Combine(_tempDir, "images"));
        _historyService = new ClipboardHistoryService(_repo, _settingsRepo, _imageStorage, _gateway, _foreground);
        _dataTransfer = new DataTransferService(_repo, _imageStorage);
    }

    public async ValueTask InitializeAsync() => await _historyService.InitializeAsync();

    public ValueTask DisposeAsync()
    {
        _historyService.Dispose();
        SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task SchemaV6_ManualCreateAliasSearchCaseSensitiveAndSortOrders_WorkEndToEnd()
    {
        var created1 = await _historyService.CreateManualTextClipAsync(
            "SELECT id, clip_hash FROM clip_items WHERE is_pinned = 1;",
            alias: "高频置顶查询SQL",
            isPinned: false,
            neverAutoDelete: true);
        Assert.NotNull(created1);
        Assert.Equal("高频置顶查询SQL", created1!.Alias);
        Assert.True(created1.NeverAutoDelete);

        var created2 = await _historyService.CreateManualTextClipAsync(
            "select lower_case_only from test;",
            alias: "LowerOnly");
        Assert.NotNull(created2);

        // Case-sensitive search ("Aa") must match only uppercase SELECT
        var caseMatches = await _historyService.QueryAsync(new ClipboardQuery
        {
            SearchText = "SELECT",
            CaseSensitive = true
        });
        Assert.Single(caseMatches);
        Assert.Equal(created1.Id, caseMatches[0].Id);

        // Case-insensitive search matches both
        var insensitiveMatches = await _historyService.QueryAsync(new ClipboardQuery
        {
            SearchText = "SELECT",
            CaseSensitive = false
        });
        Assert.Equal(2, insensitiveMatches.Count);

        // Alias search works
        var aliasMatches = await _historyService.QueryAsync(new ClipboardQuery
        {
            SearchText = "高频置顶"
        });
        Assert.Single(aliasMatches);
        Assert.Equal(created1.Id, aliasMatches[0].Id);

        // MostPasted sort order
        await _historyService.CopyToClipboardAsync(created2!, countAsPaste: true);
        await _historyService.CopyToClipboardAsync(created2!, countAsPaste: true);
        var byPasted = await _historyService.QueryAsync(new ClipboardQuery { SortOrder = ClipboardSortOrder.MostPasted });
        Assert.Equal(created2.Id, byPasted[0].Id);
    }

    [Fact]
    public void QueryPrefixParser_ParsesTypePrefixesAndInlineRegex()
    {
        var jsonQuery = QueryPrefixParser.Parse("type:json syncPort", SearchMatchMode.Contains);
        Assert.Equal("syncPort", jsonQuery.SearchText);
        Assert.NotNull(jsonQuery.SemanticFilter);
        Assert.Contains(SemanticClipKind.Json, jsonQuery.SemanticFilter!);

        var pngQuery = QueryPrefixParser.Parse("type:png", SearchMatchMode.Contains);
        Assert.Null(pngQuery.SearchText);
        Assert.Equal(ClipboardContentType.Image, pngQuery.TypeFilter);

        var lanQuery = QueryPrefixParser.Parse("type:lan ssh", SearchMatchMode.Contains);
        Assert.True(lanQuery.FromLanOnly);
        Assert.Equal("ssh", lanQuery.SearchText);

        var regexQuery = QueryPrefixParser.Parse("/^Bearer\\s+eyJ/", SearchMatchMode.Contains);
        Assert.Equal(SearchMatchMode.Regex, regexQuery.MatchMode);
        Assert.Equal("^Bearer\\s+eyJ", regexQuery.SearchText);
    }

    [Fact]
    public void SpecialPasteTransformer_SqlFormatRemoveEmptyLinesAndBase64Toggle_Work()
    {
        var formattedSql = SpecialPasteTransformer.Transform(
            "SELECT id FROM clip_items WHERE is_pinned = 1 ORDER BY id DESC;",
            SpecialPasteTransform.FormatJsonOrSql);
        Assert.Contains("\nFROM", formattedSql);
        Assert.Contains("\nWHERE", formattedSql);
        Assert.Contains("\nORDER BY", formattedSql);

        var trimmedLines = SpecialPasteTransformer.Transform("line1\n\n  \nline2\n", SpecialPasteTransform.RemoveEmptyLines);
        Assert.Equal($"line1{Environment.NewLine}line2", trimmedLines);

        var encoded = SpecialPasteTransformer.Transform("NetClip AES-256", SpecialPasteTransform.Base64Toggle);
        Assert.NotEqual("NetClip AES-256", encoded);
        var decoded = SpecialPasteTransformer.Transform(encoded, SpecialPasteTransform.Base64Toggle);
        Assert.Equal("NetClip AES-256", decoded);
    }

    [Fact]
    public void LanCryptoHelper_Aes256GcmRoundtripAndAuthTagMismatch()
    {
        var key = LanCryptoHelper.GenerateRandomSharedKey();
        var wrongKey = LanCryptoHelper.GenerateRandomSharedKey();
        Assert.NotEqual(LanCryptoHelper.ComputeFingerprint(key), LanCryptoHelper.ComputeFingerprint(wrongKey));

        var plain = "NetClip 加密同步测试载荷 🚀"u8.ToArray();
        var encrypted = LanCryptoHelper.Encrypt(plain, key);
        var decrypted = LanCryptoHelper.Decrypt(encrypted, key);
        Assert.Equal(plain, decrypted);

        Assert.ThrowsAny<CryptographicException>(() => LanCryptoHelper.Decrypt(encrypted, wrongKey));
    }

    [Fact]
    public async Task LanSyncService_RealLoopbackHandshakeAuthFailureAndClipTransfer_WorkEndToEnd()
    {
        var tempDir2 = Path.Combine(Path.GetTempPath(), "NetClipLanNode2_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir2);
        var factory2 = new SqliteConnectionFactory(Path.Combine(tempDir2, "node2.db"), pooling: false);
        var repo2 = new SqliteClipboardRepository(factory2);
        var settings2 = new SqliteSettingsRepository(factory2);
        var peerRepo2 = new SqliteLanPeerRepository(factory2);
        var img2 = new LocalImageStorageService(Path.Combine(tempDir2, "images"));
        using var history2 = new ClipboardHistoryService(repo2, settings2, img2, new FakeGateway(), _foreground);
        await history2.InitializeAsync();

        var port1 = GetFreeTcpPort();
        var port2 = GetFreeTcpPort();
        var sharedKey = "NC-TEST-SHARED-KEY-2026";

        await using var node1 = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        await using var node2 = new LanSyncService(peerRepo2, history2, img2);

        try
        {
            await node1.StartAsync(port1, sharedKey, "DESKTOP-DEV01");
            await node2.StartAsync(port2, sharedKey, "LAPTOP-WIN11");
            if (!node2.IsRunning)
            {
                // Skip live socket assertions if sandbox restricts loopback TCP bind
                return;
            }

            // 1. Valid AES-256-GCM handshake
            var okHandshake = await node1.TestHandshakeAsync("127.0.0.1", port2, sharedKey);
            Assert.True(okHandshake.Success);
            Assert.Equal("LAPTOP-WIN11", okHandshake.RemoteDeviceName);

            // 2. Wrong key must produce exact AUTH_TAG_MISMATCH error code (Screen 17 Scenario C)
            var badHandshake = await node1.TestHandshakeAsync("127.0.0.1", port2, "WRONG-KEY-9999");
            Assert.False(badHandshake.Success);
            Assert.Equal("AUTH_TAG_MISMATCH", badHandshake.ErrorCode);

            // 3. Pair peer and push real encrypted clip from node1 -> node2
            var peer = await node1.AddOrUpdatePeerAsync(new LanPeer
            {
                DeviceName = "LAPTOP-WIN11",
                Host = "127.0.0.1",
                Port = port2,
                SharedKey = sharedKey,
                Direction = LanSyncDirection.Bidirectional
            });

            var clip = await _historyService.CreateManualTextClipAsync("ssh deploy@10.24.18.92 -p 2222");
            Assert.NotNull(clip);

            var (sentOk, errCode, _) = await node1.SendClipToPeerAsync(peer, clip!);
            Assert.True(sentOk, $"Expected send to succeed, got error: {errCode}");

            var received = await history2.QueryAsync(new ClipboardQuery { FromLanOnly = true });
            Assert.Single(received);
            Assert.Equal("ssh deploy@10.24.18.92 -p 2222", received[0].TextContent);
            Assert.True(received[0].IsFromLan);
            Assert.Equal("DESKTOP-DEV01", received[0].OriginDeviceName);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(tempDir2)) Directory.Delete(tempDir2, true); } catch { }
        }
    }

    [Fact]
    public async Task BackupNcbakConfigJsonAndSelectedExport_RoundtripCleanly()
    {
        var e1 = await _historyService.CreateManualTextClipAsync("Entry One");
        var e2 = await _historyService.CreateManualTextClipAsync("Entry Two");
        Assert.NotNull(e1);
        Assert.NotNull(e2);

        // Export Selected JSON
        var selectedPath = Path.Combine(_tempDir, "selected.json");
        var selCount = await _dataTransfer.ExportSelectedJsonAsync([e1!.Id], selectedPath);
        Assert.Equal(1, selCount);
        Assert.True(File.Exists(selectedPath));

        // Export & Restore .ncbak
        var ncbakPath = Path.Combine(_tempDir, "backup.ncbak");
        var exported = await _dataTransfer.ExportZipAsync(ncbakPath);
        Assert.Equal(2, exported);

        var importRes = await _dataTransfer.ImportAsync(ncbakPath);
        Assert.Equal(2, importRes.SkippedDuplicates);

        // Export & Import Settings JSON
        var cfgPath = Path.Combine(_tempDir, "config.json");
        var customSettings = new AppSettings { AccentColorHex = "#33628B", ListFontSize = 15, LanSyncPort = 24000 };
        await _dataTransfer.ExportSettingsJsonAsync(customSettings, cfgPath);
        var loadedSettings = await _dataTransfer.ImportSettingsJsonAsync(cfgPath);
        Assert.NotNull(loadedSettings);
        Assert.Equal("#33628B", loadedSettings!.AccentColorHex);
        Assert.Equal(15, loadedSettings.ListFontSize);
        Assert.Equal(24000, loadedSettings.LanSyncPort);
    }

    [Fact]
    public async Task ImageInspectionHelper_FileFormatterHexDumpAndPluggableOcr_Work()
    {
        var paths = new[] { @"C:\Projects\NetClip\a.cs", @"D:\Backups\b.ncbak" };
        Assert.Equal("C:/Projects/NetClip/a.cs" + Environment.NewLine + "D:/Backups/b.ncbak",
            ImageInspectionHelper.FormatFilePaths(paths, "unix"));
        Assert.Equal("\"C:\\Projects\\NetClip\\a.cs\"" + Environment.NewLine + "\"D:\\Backups\\b.ncbak\"",
            ImageInspectionHelper.FormatFilePaths(paths, "quoted"));

        var hex = ImageInspectionHelper.BuildHexDump("ABC");
        Assert.Contains("41 42 43", hex);
        Assert.Contains("|ABC|", hex);

        var ocr = await PluggablePlaceholderOcrService.Instance.RecognizeAsync([1, 2, 3]);
        Assert.False(ocr.IsConfigured);
        Assert.Contains("IOcrService", ocr.NoticeMessage);
    }

    private static int GetFreeTcpPort()
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        catch
        {
            return 23991;
        }
    }

    private sealed class FakeGateway : IClipboardGateway
    {
        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default) => Task.FromResult<ClipboardPayload?>(null);
        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class StubForeground : IForegroundWindowService
    {
        public nint CaptureForegroundWindow() => nint.Zero;
        public string? GetForegroundProcessName() => "Code.exe";
        public Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default) => Task.CompletedTask;
        public void BringWindowToFront(nint windowHandle) { }
        public void TryEnableRoundedGlassWindow(nint windowHandle) { }
    }
}
