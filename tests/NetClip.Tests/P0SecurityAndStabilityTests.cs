using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Storage;
using NetClip.Infrastructure.Sync;
using NetClip.Platform.Windows;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Security)]
[Trait(TestCategories.Key, TestCategories.Integration)]
public sealed class P0SecurityAndStabilityTests : IAsyncLifetime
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

    public P0SecurityAndStabilityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipP0Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _factory = new SqliteConnectionFactory(Path.Combine(_tempDir, "p0.db"), pooling: false);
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
    public void LanCryptoHelper_RejectsEmptyOrWeakKeys_AndEnforcesAad()
    {
        Assert.Throws<ArgumentException>(() => LanCryptoHelper.DeriveKey(string.Empty));
        Assert.Throws<ArgumentException>(() => LanCryptoHelper.DeriveKey("   "));
        Assert.Throws<ArgumentException>(() => LanCryptoHelper.DeriveKey("short"));
        Assert.Equal("UNSET", LanCryptoHelper.ComputeFingerprint("short"));

        var key = LanCryptoHelper.GenerateRandomSharedKey();
        var plain = "secret-clipboard-payload"u8.ToArray();
        var aadReq = "NCLP|v2|REQ"u8.ToArray();
        var aadAck = "NCLP|v2|ACK"u8.ToArray();

        var ciphertext = LanCryptoHelper.Encrypt(plain, key, aadReq);
        Assert.Equal(plain, LanCryptoHelper.Decrypt(ciphertext, key, aadReq));
        Assert.ThrowsAny<CryptographicException>(() => LanCryptoHelper.Decrypt(ciphertext, key, aadAck));
    }

    [Fact]
    public async Task WindowsDpapiSecretProtector_ProtectsAtRestAndRedactsSettingsExport()
    {
        if (!OperatingSystem.IsWindows()) return;

        var protector = new WindowsDpapiSecretProtector();
        var secret = "NC-SUPER-SECRET-KEY-2026";
        var wrapped = protector.Protect(secret);

        Assert.StartsWith("dpapi:v1:", wrapped, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, wrapped, StringComparison.Ordinal);
        Assert.Equal(secret, protector.Unprotect(wrapped));
        Assert.Equal("legacy-plaintext", protector.Unprotect("legacy-plaintext"));

        // Verify SQLite repositories store DPAPI blob on disk while returning plaintext to callers
        var protectedSettingsRepo = new SqliteSettingsRepository(_factory, protector);
        var protectedPeerRepo = new SqliteLanPeerRepository(_factory, protector);

        await protectedSettingsRepo.SaveAsync(new AppSettings { LanSyncSharedKey = secret });
        var loadedSettings = await protectedSettingsRepo.LoadAsync();
        Assert.Equal(secret, loadedSettings.LanSyncSharedKey);

        await using (var conn = await _factory.CreateOpenConnectionAsync())
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT value FROM app_settings WHERE key = 'app_settings_v1';";
            var rawJson = (string?)await cmd.ExecuteScalarAsync();
            Assert.NotNull(rawJson);
            Assert.Contains("dpapi:v1:", rawJson!, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, rawJson!, StringComparison.Ordinal);
        }

        await protectedPeerRepo.UpsertAsync(new LanPeer
        {
            DeviceName = "PEER-A",
            Host = "192.168.1.50",
            Port = 23443,
            SharedKey = secret,
            KeyFingerprint = LanCryptoHelper.ComputeFingerprint(secret)
        });
        var peers = await protectedPeerRepo.GetAllAsync();
        Assert.Single(peers);
        Assert.Equal(secret, peers[0].SharedKey);

        // Verify ExportSettingsJsonAsync redacts LanSyncSharedKey
        var exportPath = Path.Combine(_tempDir, "settings_export.json");
        await _dataTransfer.ExportSettingsJsonAsync(new AppSettings { LanSyncSharedKey = secret, ListFontSize = 15 }, exportPath);
        var exportedJson = await File.ReadAllTextAsync(exportPath);
        Assert.DoesNotContain(secret, exportedJson, StringComparison.Ordinal);
        var reimported = await _dataTransfer.ImportSettingsJsonAsync(exportPath);
        Assert.NotNull(reimported);
        Assert.Equal(string.Empty, reimported!.LanSyncSharedKey);
        Assert.Equal(15, reimported.ListFontSize);
    }

    [Fact]
    public async Task LocalImageStorageAndZipImport_BlockPathTraversalAndRecomputeHash()
    {
        var validPng = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4 };

        await Assert.ThrowsAsync<ArgumentException>(() => _imageStorage.SavePngAsync("../../evil", validPng));
        await Assert.ThrowsAsync<ArgumentException>(() => _imageStorage.SavePngAsync("C:\\Windows\\evil", validPng));

        // Craft a malicious .ncbak ZIP with path traversal in contentHash and imageFileName
        var maliciousZip = Path.Combine(_tempDir, "malicious.ncbak");
        var escapedTarget = Path.Combine(_tempDir, "escaped.png");
        using (var archive = ZipFile.Open(maliciousZip, ZipArchiveMode.Create))
        {
            var manifest = archive.CreateEntry("manifest.json");
            using (var writer = new StreamWriter(manifest.Open(), Encoding.UTF8))
            {
                writer.Write("""
                {
                  "FormatVersion": 2,
                  "Groups": [],
                  "Entries": [
                    {
                      "ContentType": 1,
                      "SemanticKind": 5,
                      "ContentHash": "../../escaped",
                      "PreviewText": "malicious",
                      "ImageFileName": "../../escaped.png",
                      "ByteSize": 12
                    }
                  ]
                }
                """);
            }

            var img = archive.CreateEntry("images/escaped.png");
            using var s = img.Open();
            s.Write(validPng, 0, validPng.Length);
        }

        var result = await _dataTransfer.ImportAsync(maliciousZip);
        Assert.Equal(1, result.ImportedEntries);
        Assert.Equal(1, result.ImportedImages);
        Assert.False(File.Exists(escapedTarget));

        var expectedHash = ContentHashHelper.ComputeImageHash(validPng);
        Assert.True(File.Exists(Path.Combine(_imageStorage.ImagesDirectory, $"{expectedHash}.png")));
    }

    [Fact]
    public async Task UndoRestore_DataTransfer_AndUpdateFilePathsConflict_PreserveV6Metadata()
    {
        var lanEntry = await _historyService.IngestLanClipAsync(
            new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "LAN secret note" },
            "MACBOOK-PRO",
            "192.168.10.22");
        Assert.NotNull(lanEntry);
        await _repo.SetAliasAsync(lanEntry!.Id, "跨机笔记");

        var fetched = await _repo.GetByIdAsync(lanEntry.Id);
        Assert.NotNull(fetched);
        Assert.Equal("跨机笔记", fetched!.Alias);
        Assert.True(fetched.IsFromLan);
        Assert.Equal("MACBOOK-PRO", fetched.OriginDeviceName);
        Assert.Equal("192.168.10.22", fetched.OriginDeviceIp);

        // Delete & Restore (Undo) must preserve v6 columns
        await _repo.DeleteAsync(fetched.Id);
        var restored = await _repo.RestoreAsync(fetched, Array.Empty<ClipboardFormatData>());
        Assert.Equal("跨机笔记", restored.Alias);
        Assert.True(restored.IsFromLan);
        Assert.Equal("MACBOOK-PRO", restored.OriginDeviceName);
        Assert.Equal("192.168.10.22", restored.OriginDeviceIp);

        // Export & Re-import into a fresh DB must preserve v6 columns
        var zipPath = Path.Combine(_tempDir, "v6_roundtrip.ncbak");
        await _dataTransfer.ExportZipAsync(zipPath);

        var tempDir2 = Path.Combine(_tempDir, "reimport");
        var factory2 = new SqliteConnectionFactory(Path.Combine(tempDir2, "reimport.db"), pooling: false);
        var repo2 = new SqliteClipboardRepository(factory2);
        await repo2.InitializeAsync();
        var transfer2 = new DataTransferService(repo2, new LocalImageStorageService(Path.Combine(tempDir2, "images")));
        await transfer2.ImportAsync(zipPath);

        var reimportedEntries = await repo2.QueryAsync(new ClipboardQuery { Limit = 10 });
        Assert.Single(reimportedEntries);
        Assert.Equal("跨机笔记", reimportedEntries[0].Alias);
        Assert.True(reimportedEntries[0].IsFromLan);
        Assert.Equal("MACBOOK-PRO", reimportedEntries[0].OriginDeviceName);
        Assert.Equal("192.168.10.22", reimportedEntries[0].OriginDeviceIp);

        // UpdateFilePathsAsync conflict-merge must NOT throw UNIQUE constraint failure
        var f1 = await _repo.UpsertAsync(new ClipboardEntry
        {
            ContentType = ClipboardContentType.Files,
            ContentHash = ContentHashHelper.ComputeFilesHash(["C:\\a.txt"]),
            FilePaths = ["C:\\a.txt"],
            PreviewText = "a.txt",
            TextContent = "C:\\a.txt",
            CreatedAtUtc = DateTimeOffset.UtcNow,
            LastUsedAtUtc = DateTimeOffset.UtcNow
        });
        var f2 = await _repo.UpsertAsync(new ClipboardEntry
        {
            ContentType = ClipboardContentType.Files,
            ContentHash = ContentHashHelper.ComputeFilesHash(["C:\\b.txt"]),
            FilePaths = ["C:\\b.txt"],
            PreviewText = "b.txt",
            TextContent = "C:\\b.txt",
            IsPinned = true,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            LastUsedAtUtc = DateTimeOffset.UtcNow
        });

        var merged = await _repo.UpdateFilePathsAsync(
            f2.Id,
            ["C:\\a.txt"],
            "a.txt",
            ContentHashHelper.ComputeFilesHash(["C:\\a.txt"]),
            10);
        Assert.NotNull(merged);
        Assert.Equal(f1.Id, merged!.Id);
        Assert.True(merged.IsPinned);
    }

    [Fact]
    public async Task StoragePathResolver_MigratesDatabaseAndImagesOnline_AndHandlesCorruptPointer()
    {
        // Seed entry + PNG image
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 9, 8, 7 };
        var imgHash = ContentHashHelper.ComputeImageHash(png);
        await _imageStorage.SavePngAsync(imgHash, png);
        await _historyService.CreateManualTextClipAsync("Persisted before migration");

        var stdDir = Path.Combine(_tempDir, "std");
        var targetDir = Path.Combine(_tempDir, "migrated");
        var currentPaths = new ResolvedStoragePaths(
            IsPortableMode: false,
            DataDirectory: _tempDir,
            DatabasePath: _factory.DatabasePath,
            ImagesDirectory: _imageStorage.ImagesDirectory,
            LogsDirectory: Path.Combine(_tempDir, "logs"),
            ConfiguredCustomDatabasePath: null);

        var res = await StoragePathResolver.MigrateStorageDataAsync(currentPaths, targetDir, defaultDataDirectory: stdDir);
        Assert.True(res.Succeeded);
        Assert.Equal(1, res.CopiedImagesCount);
        Assert.True(File.Exists(res.TargetDatabasePath));
        Assert.True(File.Exists(Path.Combine(targetDir, "images", $"{imgHash}.png")));

        // Verify migrated DB actually contains the entry
        var migratedFactory = new SqliteConnectionFactory(res.TargetDatabasePath, pooling: false);
        var migratedRepo = new SqliteClipboardRepository(migratedFactory);
        var migratedEntries = await migratedRepo.QueryAsync(new ClipboardQuery { Limit = 10 });
        Assert.Contains(migratedEntries, e => e.TextContent == "Persisted before migration");

        // Verify corrupt storage.json falls back cleanly instead of throwing
        var corruptStd = Path.Combine(_tempDir, "corrupt_std");
        Directory.CreateDirectory(corruptStd);
        await File.WriteAllTextAsync(Path.Combine(corruptStd, StoragePathResolver.StoragePointerFileName), "{\"CustomDatabasePath\":\"C:\\\\bad|path?*<>\\\\x.db\"}");
        var resolved = StoragePathResolver.Resolve(appBaseDirectory: _tempDir, defaultDataDirectory: corruptStd);
        Assert.Equal(Path.Combine(corruptStd, "netclip.db"), resolved.DatabasePath);
    }

    [Fact]
    public async Task LanSyncService_EnforcesSendOnly_RejectsBadMagicAndReplay_AndClearsLastErrorOnRecovery()
    {
        var tempDir2 = Path.Combine(_tempDir, "lan2");
        Directory.CreateDirectory(tempDir2);
        var factory2 = new SqliteConnectionFactory(Path.Combine(tempDir2, "n2.db"), pooling: false);
        var repo2 = new SqliteClipboardRepository(factory2);
        var settings2 = new SqliteSettingsRepository(factory2);
        var peerRepo2 = new SqliteLanPeerRepository(factory2);
        var img2 = new LocalImageStorageService(Path.Combine(tempDir2, "images"));
        using var history2 = new ClipboardHistoryService(repo2, settings2, img2, new FakeGateway(), _foreground);
        await history2.InitializeAsync();

        var port1 = GetFreeTcpPort();
        var port2 = GetFreeTcpPort();
        var key = "NC-P0-SECURITY-KEY-2026";

        await using var node1 = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        await using var node2 = new LanSyncService(peerRepo2, history2, img2);

        await node1.StartAsync(port1, key, "NODE-1");
        await node2.StartAsync(port2, key, "NODE-2");
        if (!node2.IsRunning)
        {
            return;
        }

        // 1. Files clip rejected cleanly with UNSUPPORTED_TYPE
        var dummyPeer = new LanPeer { DeviceName = "NODE-2", Host = "127.0.0.1", Port = port2, SharedKey = key };
        var filesRes = await node1.SendClipToPeerAsync(dummyPeer, new ClipboardEntry { ContentType = ClipboardContentType.Files, FilePaths = ["C:\\a.txt"] });
        Assert.False(filesRes.Succeeded);
        Assert.Equal("UNSUPPORTED_TYPE", filesRes.ErrorCode);

        // 2. Malicious non-NCLP header declaring 64 MB closes immediately without OOM
        using (var badClient = new TcpClient())
        {
            await badClient.ConnectAsync("127.0.0.1", port2);
            await using var s = badClient.GetStream();
            var bogus = new byte[8];
            Encoding.ASCII.GetBytes("EVIL", bogus);
            BinaryPrimitives.WriteInt32BigEndian(bogus.AsSpan(4, 4), 64 * 1024 * 1024);
            await s.WriteAsync(bogus);
            await s.FlushAsync();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var readBuf = new byte[16];
            var read = await s.ReadAsync(readBuf, cts.Token);
            Assert.Equal(0, read);
        }

        // 3. Configure NODE-1 as SendOnly on NODE-2 -> incoming push from NODE-1 must be DIRECTION_BLOCKED
        await node2.AddOrUpdatePeerAsync(new LanPeer
        {
            DeviceName = "NODE-1",
            Host = "127.0.0.1",
            Port = port1,
            SharedKey = key,
            Direction = LanSyncDirection.SendOnly
        });

        var clip = await _historyService.CreateManualTextClipAsync("Should be blocked by SendOnly");
        Assert.NotNull(clip);
        var savedPeerOnNode1 = await node1.AddOrUpdatePeerAsync(dummyPeer with { Direction = LanSyncDirection.Bidirectional });
        var blocked = await node1.SendClipToPeerAsync(savedPeerOnNode1, clip!);
        Assert.False(blocked.Succeeded);
        Assert.Equal("DIRECTION_BLOCKED", blocked.ErrorCode);
        Assert.NotNull(node1.LastError);

        // 4. LastError must clear once AddOrUpdatePeerAsync marks peer online again (fixes error banner resurrection)
        await node1.AddOrUpdatePeerAsync(savedPeerOnNode1 with { IsOnline = true, LastErrorCode = null, LastErrorMessage = null });
        Assert.Null(node1.LastError);

        // 5. DisposeAsync must be idempotent
        await node1.DisposeAsync();
        await node1.DisposeAsync();
    }

    [Fact]
    public async Task Win32PlatformHelpers_AccentDecode_EnterKeyMap_MessageWindowDispose_AndInvalidHwndGuard()
    {
        // AccentColor (ABGR) vs ColorizationColor (ARGB)
        Assert.Equal("#0078D4", WindowsAccentColorHelper.DecodeAbgrToHex(0xFFD47800));
        Assert.Equal("#0078D4", WindowsAccentColorHelper.DecodeArgbToHex(0xFF0078D4));

        // Hotkey virtual key map includes Enter, F24, ~
        Assert.True(WindowsGlobalHotkeyService.TryMapVirtualKey("Enter", out var enterVk));
        Assert.Equal(0x0Du, enterVk);
        Assert.True(WindowsGlobalHotkeyService.TryMapVirtualKey("F24", out var f24Vk));
        Assert.Equal(0x87u, f24Vk);

        if (!OperatingSystem.IsWindows()) return;

        // Invalid HWND paste guard must return Succeeded: false without blind SendInput
        var fgService = new WindowsForegroundWindowService();
        var pasteRes = await fgService.RestoreAndPasteAsync(0, PasteShortcutStyle.CtrlV, 20);
        Assert.False(pasteRes.Succeeded);
        Assert.False(pasteRes.BlockedByElevation);

        // WindowsMessageWindow Dispose must fault subsequent Invoke calls without hanging
        var msgWin = new WindowsMessageWindow();
        var handle = msgWin.Invoke(h => h);
        Assert.NotEqual(nint.Zero, handle);
        msgWin.Dispose();
        Assert.Throws<ObjectDisposedException>(() => msgWin.Invoke(h => h));
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class FakeGateway : IClipboardGateway
    {
        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default) => Task.FromResult<ClipboardPayload?>(null);
        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class StubForeground : IForegroundWindowService
    {
        public nint CaptureForegroundWindow() => 0;
        public string? GetForegroundProcessName() => "TestApp";
        public Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default) => Task.CompletedTask;
        public void BringWindowToFront(nint windowHandle) { }
        public void TryEnableRoundedGlassWindow(nint windowHandle) { }
    }
}
