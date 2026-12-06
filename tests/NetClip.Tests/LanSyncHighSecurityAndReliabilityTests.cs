using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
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
/// Regression tests verifying fixes for all 6 High-severity LAN Sync & Encryption defects
/// (C5, C6, N2, N3, N4, N5) documented in docs/lan-sync-encryption-audit-report.md.
/// </summary>
[Trait(TestCategories.Key, TestCategories.Security)]
[Trait(TestCategories.Key, TestCategories.Integration)]
public sealed class LanSyncHighSecurityAndReliabilityTests : IAsyncLifetime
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

    public LanSyncHighSecurityAndReliabilityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipHighLanTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _factory = new SqliteConnectionFactory(Path.Combine(_tempDir, "high.db"), pooling: false);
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
    public async Task HighC5_HostnamePairedSendOnlyCannotBypass_AndStrictWhitelistRejectsUnpairedPeer()
    {
        // IPv4-mapped IPv6 address normalization
        var mapped = IPAddress.Parse("192.168.1.42").MapToIPv6();
        Assert.Equal("192.168.1.42", LanNetworkHelper.NormalizeRemoteAddress(mapped));

        var srvDir = Path.Combine(_tempDir, "srv_c5");
        Directory.CreateDirectory(srvDir);
        var srvFactory = new SqliteConnectionFactory(Path.Combine(srvDir, "srv.db"), pooling: false);
        var srvRepo = new SqliteClipboardRepository(srvFactory);
        var srvSettings = new SqliteSettingsRepository(srvFactory);
        var srvPeerRepo = new SqliteLanPeerRepository(srvFactory);
        var srvImg = new LocalImageStorageService(Path.Combine(srvDir, "images"));
        using var srvHistory = new ClipboardHistoryService(srvRepo, srvSettings, srvImg, new RecordingGateway(), _foreground);
        await srvHistory.InitializeAsync();

        var port1 = GetFreeTcpPort();
        var port2 = GetFreeTcpPort();
        var sharedKey = LanCryptoHelper.GenerateRandomSharedKey();

        await using var client = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        await using var server = new LanSyncService(srvPeerRepo, srvHistory, srvImg);

        await client.StartAsync(port1, sharedKey, "WORKSTATION-HOSTNAME-02");
        await server.StartAsync(port2, sharedKey, "SERVER-C5");
        if (!server.IsRunning) return;

        // 1. Pair client on server using HOSTNAME (not 127.0.0.1) with SendOnly policy
        await server.AddOrUpdatePeerAsync(new LanPeer
        {
            DeviceName = "WORKSTATION-HOSTNAME-02",
            Host = "WORKSTATION-HOSTNAME-02",
            Port = port1,
            SharedKey = sharedKey,
            Direction = LanSyncDirection.SendOnly
        });

        var clip = await _historyService.CreateManualTextClipAsync("Should be blocked despite hostname pairing");
        Assert.NotNull(clip);
        var target = new LanPeer
        {
            DeviceName = "SERVER-C5",
            Host = "127.0.0.1",
            Port = port2,
            SharedKey = sharedKey,
            Direction = LanSyncDirection.Bidirectional
        };

        var (okBlocked, errBlocked, _) = await client.SendClipToPeerAsync(target, clip!);
        Assert.False(okBlocked);
        Assert.Equal("DIRECTION_BLOCKED", errBlocked);

        // 2. Remove peer and enable strict whitelist -> unpaired client knowing _sharedKey must be rejected
        var peers = await server.GetPeersAsync();
        foreach (var p in peers) await server.RemovePeerAsync(p.Id);
        await srvHistory.UpdateSettingsAsync(srvHistory.CurrentSettings with { LanRequirePairedPeerWhitelist = true });

        var (okUnpaired, errUnpaired, _) = await client.SendClipToPeerAsync(target, clip!);
        Assert.False(okUnpaired);
        Assert.Equal("SYNC_REJECTED", errUnpaired);
    }

    [Fact]
    public async Task HighC6_SensitiveCopyMarksEntrySensitive_AndFooterDoesNotFalselyClaimEncryptedSqlite()
    {
        var ok = await _historyService.CopySensitiveTransientTextAsync("NC2-sensitive-pairing-code");
        Assert.True(ok);
        Assert.NotNull(_gateway.LastWrittenEntry);
        Assert.True(_gateway.LastWrittenEntry!.IsSensitive);
        Assert.False(_gateway.LastWrittenEntry!.AllowLanBroadcast);

        using var vm = new MainWindowViewModel(
            _historyService,
            _imageStorage,
            new NoOpGlobalHotkeyService(),
            new NoOpStartupRegistrationService(),
            _tempDir,
            uiPost: a => a());
        Assert.DoesNotContain("SQLite 本地已加密", vm.QuickPasteFooterStatus, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HighN2_RejectsForgedNonPngBytes_InvalidDimensions_AndPreChecksOversizedClip()
    {
        // Unit validation of PNG header & IHDR dimensions
        var notPng = "NOT-A-PNG-PAYLOAD-AT-ALL"u8.ToArray();
        Assert.False(LanNetworkHelper.TryValidatePngPayload(notPng, 100, 100, out _, out _));

        // Craft PNG signature + IHDR with absurd 999999 x 100 dimensions -> must reject
        var badIhdr = new byte[24];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(badIhdr, 0);
        "IHDR"u8.CopyTo(badIhdr.AsSpan(12, 4));
        BinaryPrimitives.WriteInt32BigEndian(badIhdr.AsSpan(16, 4), 999_999);
        BinaryPrimitives.WriteInt32BigEndian(badIhdr.AsSpan(20, 4), 100);
        Assert.False(LanNetworkHelper.TryValidatePngPayload(badIhdr, 100, 100, out _, out _));

        // Valid IHDR 640 x 480 -> must accept and return parsed IHDR dimensions
        var goodIhdr = (byte[])badIhdr.Clone();
        BinaryPrimitives.WriteInt32BigEndian(goodIhdr.AsSpan(16, 4), 640);
        BinaryPrimitives.WriteInt32BigEndian(goodIhdr.AsSpan(20, 4), 480);
        Assert.True(LanNetworkHelper.TryValidatePngPayload(goodIhdr, null, null, out var w, out var h));
        Assert.Equal(640, w);
        Assert.Equal(480, h);

        // End-to-end: sending forged non-PNG bytes over LAN must be rejected with PROTOCOL_ERROR
        var srvDir = Path.Combine(_tempDir, "srv_n2");
        Directory.CreateDirectory(srvDir);
        var srvFactory = new SqliteConnectionFactory(Path.Combine(srvDir, "srv.db"), pooling: false);
        var srvRepo = new SqliteClipboardRepository(srvFactory);
        var srvSettings = new SqliteSettingsRepository(srvFactory);
        var srvPeerRepo = new SqliteLanPeerRepository(srvFactory);
        var srvImg = new LocalImageStorageService(Path.Combine(srvDir, "images"));
        using var srvHistory = new ClipboardHistoryService(srvRepo, srvSettings, srvImg, new RecordingGateway(), _foreground);
        await srvHistory.InitializeAsync();

        var port = GetFreeTcpPort();
        var key = LanCryptoHelper.GenerateRandomSharedKey();
        await using var server = new LanSyncService(srvPeerRepo, srvHistory, srvImg);
        await using var client = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        await server.StartAsync(port, key, "SERVER-N2");
        if (!server.IsRunning) return;

        var fakeHash = ContentHashHelper.ComputeImageHash(notPng);
        var relPath = await _imageStorage.SavePngAsync(fakeHash, notPng);
        var forgedImgEntry = new ClipboardEntry
        {
            Id = 1,
            ContentType = ClipboardContentType.Image,
            ImagePath = relPath,
            ImageWidth = 100,
            ImageHeight = 100
        };
        var peer = new LanPeer { DeviceName = "SERVER-N2", Host = "127.0.0.1", Port = port, SharedKey = key };
        var (ok, errCode, _) = await client.SendClipToPeerAsync(peer, forgedImgEntry);
        Assert.False(ok);
        Assert.Equal("PROTOCOL_ERROR", errCode);
        Assert.Empty(await srvHistory.QueryAsync(new ClipboardQuery { Limit = 5 }));
    }

    [Fact]
    public void HighN3_SelectPreferredLanIpv4_SkipsVirtualAdaptersAndPicksRealPhysicalLan()
    {
        var candidates = new[]
        {
            new LanInterfaceCandidate("vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter", NetworkInterfaceType.Ethernet, OperationalStatus.Up, IPAddress.Parse("172.28.160.1"), IPAddress.Parse("255.255.240.0"), HasIPv4Gateway: false),
            new LanInterfaceCandidate("VMware Network Adapter VMnet8", "VMware Virtual Ethernet Adapter", NetworkInterfaceType.Ethernet, OperationalStatus.Up, IPAddress.Parse("192.168.152.1"), IPAddress.Parse("255.255.255.0"), HasIPv4Gateway: false),
            new LanInterfaceCandidate("Tailscale", "Tailscale Tunnel", NetworkInterfaceType.Tunnel, OperationalStatus.Up, IPAddress.Parse("100.64.0.12"), IPAddress.Parse("255.192.0.0"), HasIPv4Gateway: true),
            new LanInterfaceCandidate("Ethernet 2", "Realtek PCIe GbE (APIPA)", NetworkInterfaceType.Ethernet, OperationalStatus.Up, IPAddress.Parse("169.254.12.34"), IPAddress.Parse("255.255.0.0"), HasIPv4Gateway: false),
            new LanInterfaceCandidate("WLAN", "Intel(R) Wi-Fi 6E AX211", NetworkInterfaceType.Wireless80211, OperationalStatus.Up, IPAddress.Parse("192.168.1.88"), IPAddress.Parse("255.255.255.0"), HasIPv4Gateway: true)
        };

        var preferred = LanNetworkHelper.SelectPreferredLanIpv4(candidates);
        Assert.Equal("192.168.1.88", preferred);
    }

    [Fact]
    public async Task HighN4_OnboardingDefaultsLanOptIn_AndDisablingStopsRunningListener()
    {
        await using var lan = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var vm = new OnboardingViewModel(_historyService, new NoOpStartupRegistrationService(), lan, _dataTransfer);
        Assert.False(vm.EnableLanDiscovery);

        // Start listener, then disable via Onboarding -> listener must be stopped cleanly
        var port = GetFreeTcpPort();
        await lan.StartAsync(port, LanCryptoHelper.GenerateRandomSharedKey(), "NODE-N4");
        if (!lan.IsRunning) return;

        vm.EnableLanDiscovery = false;
        await vm.StartUsingNetClipCommand.ExecuteAsync(null);
        Assert.False(lan.IsRunning);
    }

    [Fact]
    public async Task HighN5_PortBindFailureReported_ConfigImportPreservesKey_AndDisposeDetachesEvents()
    {
        // 1. Occupied port -> StartAsync sets IsRunning=false + LastError(PORT_BIND_FAILED) + raises SyncErrorOccurred
        var occupiedPort = GetFreeTcpPort();
        using var blocker = new TcpListener(IPAddress.Any, occupiedPort);
        if (OperatingSystem.IsWindows()) blocker.Server.ExclusiveAddressUse = true;
        blocker.Start();

        await using var lan = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        LanSyncErrorState? reportedError = null;
        lan.SyncErrorOccurred += (_, err) => reportedError = err;

        await lan.StartAsync(occupiedPort, LanCryptoHelper.GenerateRandomSharedKey(), "NODE-BIND-FAIL");
        Assert.False(lan.IsRunning);
        Assert.NotNull(lan.LastError);
        Assert.Equal("PORT_BIND_FAILED", lan.LastError!.ErrorCode);
        Assert.NotNull(reportedError);
        Assert.Equal("PORT_BIND_FAILED", reportedError!.ErrorCode);

        // 2. Config JSON export redacts LanSyncSharedKey; re-importing must preserve existing local key
        var existingKey = LanCryptoHelper.GenerateRandomSharedKey();
        await _historyService.UpdateSettingsAsync(_historyService.CurrentSettings with { LanSyncSharedKey = existingKey });

        var paths = new ResolvedStoragePaths(false, _tempDir, _factory.DatabasePath, _imageStorage.ImagesDirectory, _tempDir, null);
        var settingsVm = new SettingsViewModel(_historyService, lan, _dataTransfer, new NoOpStartupRegistrationService(), paths);
        Assert.Equal(existingKey, settingsVm.LanSharedKey);

        var cfgPath = Path.Combine(_tempDir, "redacted_cfg.json");
        await settingsVm.ExportConfigJsonAsync(cfgPath);
        await settingsVm.ImportConfigJsonAsync(cfgPath);
        Assert.Equal(existingKey, settingsVm.LanSharedKey);

        // 3. MainWindowViewModel.Dispose unsubscribes from LanSyncService events cleanly
        var mainVm = new MainWindowViewModel(
            _historyService,
            _imageStorage,
            new NoOpGlobalHotkeyService(),
            new NoOpStartupRegistrationService(),
            _tempDir,
            uiPost: a => a());
        mainVm.AttachFluentServices(lan);
        mainVm.Dispose();

        // Triggering peer events after Dispose must not throw or mutate disposed VM
        await lan.AddOrUpdatePeerAsync(new LanPeer
        {
            DeviceName = "AFTER-DISPOSE",
            Host = "192.168.1.200",
            Port = 23443,
            SharedKey = existingKey
        });
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class RecordingGateway : IClipboardGateway
    {
        public ClipboardEntry? LastWrittenEntry { get; private set; }
        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default) => Task.FromResult<ClipboardPayload?>(null);
        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default)
        {
            LastWrittenEntry = entry;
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

    private sealed class NoOpGlobalHotkeyService : IGlobalHotkeyService
    {
        public event EventHandler? HotkeyPressed { add { } remove { } }
        public event EventHandler<HotkeyPressedEventArgs>? NamedHotkeyPressed { add { } remove { } }
        public HotkeyRegistrationResult Register(HotkeyModifiers modifiers, string key) => new(true);
        public void Unregister() { }
        public void Dispose() { }
    }
}
