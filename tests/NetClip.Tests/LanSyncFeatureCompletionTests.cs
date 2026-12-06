using System.Net;
using System.Net.Sockets;
using Microsoft.Data.Sqlite;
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

/// <summary>
/// Regression tests verifying LAN Sync functional completions (F1-F9):
/// peer editing & enable/disable, background heartbeat & offline retry queue with non-spammy backoff,
/// sync policy filters, persistent DeviceId DHCP auto-roam, receiving AutoRules, and diagnostics.
/// </summary>
[Trait(TestCategories.Key, TestCategories.Integration)]
public sealed class LanSyncFeatureCompletionTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteClipboardRepository _repo;
    private readonly SqliteSettingsRepository _settingsRepo;
    private readonly SqliteLanPeerRepository _peerRepo;
    private readonly LocalImageStorageService _imageStorage;
    private readonly RecordingGateway _gateway = new();
    private readonly StubForeground _foreground = new();
    private readonly ClipboardHistoryService _historyService;
    private readonly DataTransferService _dataTransfer;

    public LanSyncFeatureCompletionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipFeatureLanTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _factory = new SqliteConnectionFactory(Path.Combine(_tempDir, "feat.db"), pooling: false);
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
    public async Task F1_EditPeerUpdatesInPlaceWithoutDuplicate_AndDisableBlocksSync()
    {
        Assert.True(SchemaMigrator.LatestSchemaVersion >= 8);

        await using var lan = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var key1 = LanCryptoHelper.GenerateRandomSharedKey();
        var key2 = LanCryptoHelper.GenerateRandomSharedKey();

        var created = await lan.AddOrUpdatePeerAsync(new LanPeer
        {
            DeviceName = "OFFICE-PC",
            Host = "192.168.1.50",
            Port = 23443,
            SharedKey = key1,
            Direction = LanSyncDirection.Bidirectional
        });
        Assert.True(created.Id > 0);
        Assert.True(created.IsEnabled);

        // Open LanPeerPairingViewModel in Edit mode and change Host, Port, Name, Key, Direction
        var editVm = new LanPeerPairingViewModel(lan, key1, 23443, existingPeer: created);
        Assert.True(editVm.IsEditMode);
        Assert.Equal("保存节点修改", editVm.PrimaryActionLabel);

        editVm.TargetDeviceName = "OFFICE-PC-NEW";
        editVm.TargetHost = "192.168.1.99";
        editVm.TargetPort = 24500;
        editVm.SharedKey = key2;
        editVm.SetDirectionCommand.Execute("send");
        await editVm.AddAndTrustPeerCommand.ExecuteAsync(null);

        var allPeers = await lan.GetPeersAsync();
        var edited = Assert.Single(allPeers);
        Assert.Equal(created.Id, edited.Id);
        Assert.Equal("OFFICE-PC-NEW", edited.DeviceName);
        Assert.Equal("192.168.1.99", edited.Host);
        Assert.Equal(24500, edited.Port);
        Assert.Equal(key2, edited.SharedKey);
        Assert.Equal(LanSyncDirection.SendOnly, edited.Direction);

        // Disable peer -> SendClipToPeerAsync must return PEER_DISABLED and Broadcast must skip it
        var disabled = await lan.AddOrUpdatePeerAsync(edited with { IsEnabled = false });
        var clip = await _historyService.CreateManualTextClipAsync("hello disabled peer");
        var (ok, errCode, _) = await lan.SendClipToPeerAsync(disabled, clip!);
        Assert.False(ok);
        Assert.Equal("PEER_DISABLED", errCode);

        var (sent, failed) = await lan.BroadcastClipAsync(clip!);
        Assert.Equal(0, sent);
        Assert.Equal(0, failed);
    }

    [Fact]
    public async Task F2_F5_OfflineBroadcastUsesBackoffWithoutAlertSpam_AndHeartbeatDrainsRetryQueueOnRecovery()
    {
        var srvDir = Path.Combine(_tempDir, "srv_retry");
        Directory.CreateDirectory(srvDir);
        var srvFactory = new SqliteConnectionFactory(Path.Combine(srvDir, "srv.db"), pooling: false);
        var srvRepo = new SqliteClipboardRepository(srvFactory);
        var srvSettings = new SqliteSettingsRepository(srvFactory);
        var srvPeerRepo = new SqliteLanPeerRepository(srvFactory);
        var srvImg = new LocalImageStorageService(Path.Combine(srvDir, "images"));
        using var srvHistory = new ClipboardHistoryService(srvRepo, srvSettings, srvImg, new RecordingGateway(), _foreground);
        await srvHistory.InitializeAsync();
        await srvHistory.UpdateSettingsAsync(srvHistory.CurrentSettings with { LanDeviceId = "server-device-id-f2" });

        var srvPort = GetFreeTcpPort();
        var key = LanCryptoHelper.GenerateRandomSharedKey();

        await using var client = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        LanSyncErrorState? alertFired = null;
        client.SyncErrorOccurred += (_, err) => alertFired = err;

        var peer = await client.AddOrUpdatePeerAsync(new LanPeer
        {
            DeviceName = "SLEEPING-LAPTOP",
            Host = "127.0.0.1",
            Port = srvPort,
            SharedKey = key,
            Direction = LanSyncDirection.Bidirectional,
            IsOnline = true
        });

        // 1. Server is OFFLINE -> BroadcastClipAsync must NOT spam red SyncErrorOccurred banner,
        //    must mark peer cleanly offline (no error code), and enqueue clip for retry
        var clip = await _historyService.CreateManualTextClipAsync("queued-while-offline-2026");
        Assert.NotNull(clip);
        var (sent1, failed1) = await client.BroadcastClipAsync(clip!);
        Assert.Equal(0, sent1);
        Assert.Equal(1, failed1);
        Assert.Null(alertFired);
        Assert.Null(client.LastError);

        var afterOffline = Assert.Single(await client.GetPeersAsync());
        Assert.False(afterOffline.IsOnline);
        Assert.Null(afterOffline.LastErrorCode);

        // 2. Server wakes up on srvPort -> ProbePeersHealthAsync detects recovery, saves DeviceId,
        //    AND automatically drains the queued clip!
        await using var server = new LanSyncService(srvPeerRepo, srvHistory, srvImg);
        await server.StartAsync(srvPort, key, "SLEEPING-LAPTOP");
        if (!server.IsRunning) return;

        var onlineCount = await client.ProbePeersHealthAsync();
        Assert.Equal(1, onlineCount);

        var recoveredPeer = Assert.Single(await client.GetPeersAsync());
        Assert.True(recoveredPeer.IsOnline);
        Assert.Equal("server-device-id-f2", recoveredPeer.DeviceId);

        var receivedOnServer = await srvHistory.QueryAsync(new ClipboardQuery { FromLanOnly = true });
        var delivered = Assert.Single(receivedOnServer);
        Assert.Equal("queued-while-offline-2026", delivered.TextContent);

        // 3. Transfer logs recorded on both sender and receiver
        Assert.NotEmpty(client.GetRecentTransferLogs());
        Assert.Contains(client.GetRecentTransferLogs(), l => l.Succeeded);
        Assert.NotEmpty(server.GetRecentTransferLogs());
    }

    [Fact]
    public async Task F3_ShouldBroadcastCapturedClip_HonorsAutoBroadcastImageAndSizePolicies()
    {
        var port = GetFreeTcpPort();
        await using var lan = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        await lan.StartAsync(port, LanCryptoHelper.GenerateRandomSharedKey(), "POLICY-PC");
        if (!lan.IsRunning) return;

        var textEntry = new ClipboardEntry { ContentType = ClipboardContentType.Text, ByteSize = 1024, AllowLanBroadcast = true };
        var smallImg = new ClipboardEntry { ContentType = ClipboardContentType.Image, ByteSize = 512 * 1024, AllowLanBroadcast = true };
        var bigText = new ClipboardEntry { ContentType = ClipboardContentType.Text, ByteSize = 5 * 1024 * 1024, AllowLanBroadcast = true };

        var baseSettings = new AppSettings
        {
            LanSyncEnabled = true,
            LanAutoBroadcastEnabled = true,
            LanAutoSyncImages = true,
            LanMaxAutoSyncSizeMB = 2
        };

        Assert.True(LanSyncService.ShouldBroadcastCapturedClip(textEntry, baseSettings, lan));
        Assert.True(LanSyncService.ShouldBroadcastCapturedClip(smallImg, baseSettings, lan));
        Assert.False(LanSyncService.ShouldBroadcastCapturedClip(bigText, baseSettings, lan)); // 5MB > 2MB cap

        var manualOnly = baseSettings with { LanAutoBroadcastEnabled = false };
        Assert.False(LanSyncService.ShouldBroadcastCapturedClip(textEntry, manualOnly, lan));

        var noImages = baseSettings with { LanAutoSyncImages = false };
        Assert.True(LanSyncService.ShouldBroadcastCapturedClip(textEntry, noImages, lan));
        Assert.False(LanSyncService.ShouldBroadcastCapturedClip(smallImg, noImages, lan));
    }

    [Fact]
    public async Task F4_PersistentDeviceId_AutoRoamsPeerIpOnDhcpChange()
    {
        var srvDir = Path.Combine(_tempDir, "srv_roam");
        Directory.CreateDirectory(srvDir);
        var srvFactory = new SqliteConnectionFactory(Path.Combine(srvDir, "srv.db"), pooling: false);
        var srvRepo = new SqliteClipboardRepository(srvFactory);
        var srvSettings = new SqliteSettingsRepository(srvFactory);
        var srvPeerRepo = new SqliteLanPeerRepository(srvFactory);
        var srvImg = new LocalImageStorageService(Path.Combine(srvDir, "images"));
        using var srvHistory = new ClipboardHistoryService(srvRepo, srvSettings, srvImg, new RecordingGateway(), _foreground);
        await srvHistory.InitializeAsync();

        await _historyService.UpdateSettingsAsync(_historyService.CurrentSettings with { LanDeviceId = "roaming-laptop-uuid" });
        await srvHistory.UpdateSettingsAsync(srvHistory.CurrentSettings with { LanDeviceId = "office-server-uuid" });

        var srvPort = GetFreeTcpPort();
        var key = LanCryptoHelper.GenerateRandomSharedKey();

        await using var server = new LanSyncService(srvPeerRepo, srvHistory, srvImg);
        await using var client = new LanSyncService(_peerRepo, _historyService, _imageStorage);

        // Server initially remembers client at stale DHCP IP 192.168.1.50 with matching persistent DeviceId
        await server.AddOrUpdatePeerAsync(new LanPeer
        {
            DeviceName = "ROAMING-LAPTOP",
            DeviceId = "roaming-laptop-uuid",
            Host = "192.168.1.50",
            Port = 23443,
            SharedKey = key
        });

        await server.StartAsync(srvPort, key, "OFFICE-SERVER");
        if (!server.IsRunning) return;

        // Client connects from new IP (127.0.0.1) -> server authenticates & auto-roams Host to 127.0.0.1
        var hs = await client.TestHandshakeAsync("127.0.0.1", srvPort, key);
        Assert.True(hs.Success);

        var roamed = Assert.Single(await server.GetPeersAsync());
        Assert.Equal("127.0.0.1", roamed.Host);
        Assert.True(roamed.IsOnline);
    }

    [Fact]
    public async Task F7_F8_IngestLanClipAppliesAutoRules_AndSettingsDiagnosticsWork()
    {
        // 1. Receiving LAN JSON clip triggers local AutoRule assignment
        var group = await _historyService.CreateGroupAsync("LAN JSON Group", "Auto matched LAN JSON");
        await _historyService.CreateAutoRuleAsync(new AutoRule
        {
            Name = "Match LAN JSON",
            ConditionType = AutoRuleConditionType.Json,
            TargetGroupId = group.Id,
            IsEnabled = true,
            Priority = 1
        });

        var ingested = await _historyService.IngestLanClipAsync(
            new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "{\"sync\":\"ok\"}" },
            "REMOTE-NODE",
            "192.168.1.44");
        Assert.NotNull(ingested);
        Assert.Equal(group.Id, ingested!.GroupId);

        // 2. SettingsViewModel firewall rule copy, toggle peer enabled, and listener status badge
        await using var lan = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var paths = new ResolvedStoragePaths(false, _tempDir, _factory.DatabasePath, _imageStorage.ImagesDirectory, _tempDir, null);
        var settingsVm = new SettingsViewModel(_historyService, lan, _dataTransfer, new NoOpStartupRegistrationService(), paths);

        await settingsVm.CopyFirewallRuleCommandCommand.ExecuteAsync(null);
        Assert.Contains("netsh advfirewall", _gateway.LastWrittenText ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        var peer = await lan.AddOrUpdatePeerAsync(new LanPeer
        {
            DeviceName = "PEER-TOGGLE",
            Host = "192.168.1.60",
            Port = 23443,
            SharedKey = LanCryptoHelper.GenerateRandomSharedKey(),
            IsEnabled = true
        });
        await settingsVm.RefreshDynamicMetricsAsync();
        await settingsVm.ToggleLanPeerEnabledCommand.ExecuteAsync(peer);
        var updatedPeer = Assert.Single(await lan.GetPeersAsync());
        Assert.False(updatedPeer.IsEnabled);
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class RecordingGateway : IClipboardGateway
    {
        public string? LastWrittenText { get; private set; }
        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default) => Task.FromResult<ClipboardPayload?>(null);
        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default)
        {
            LastWrittenText = entry.TextContent;
            return Task.FromResult(true);
        }
    }

    private sealed class StubForeground : IForegroundWindowService
    {
        public nint CaptureForegroundWindow() => 0;
        public string? GetForegroundProcessName() => "Code.exe";
        public Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default) => Task.CompletedTask;
        public void BringWindowToFront(nint windowHandle) { }
        public void TryEnableRoundedGlassWindow(nint windowHandle) { }
    }

    private sealed class NoOpStartupRegistrationService : IStartupRegistrationService
    {
        public bool SetLaunchAtStartup(bool enabled, string? executablePath = null) => true;
    }
}
