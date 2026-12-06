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

[Trait(TestCategories.Key, TestCategories.Integration)]
public sealed class SettingsPrivacyAndLanTabTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteClipboardRepository _repo;
    private readonly SqliteSettingsRepository _settingsRepo;
    private readonly SqliteLanPeerRepository _peerRepo;
    private readonly LocalImageStorageService _imageStorage;
    private readonly ClipboardHistoryService _historyService;
    private readonly DataTransferService _dataTransfer;
    private readonly ResolvedStoragePaths _storagePaths;

    public SettingsPrivacyAndLanTabTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipPrivacyLanTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "privacy_lan.db");
        _factory = new SqliteConnectionFactory(dbPath, pooling: false);
        _repo = new SqliteClipboardRepository(_factory);
        _settingsRepo = new SqliteSettingsRepository(_factory);
        _peerRepo = new SqliteLanPeerRepository(_factory);
        _imageStorage = new LocalImageStorageService(Path.Combine(_tempDir, "images"));
        _historyService = new ClipboardHistoryService(
            _repo, _settingsRepo, _imageStorage, new StubGateway(), new StubForegroundService());
        _dataTransfer = new DataTransferService(_repo, _imageStorage);
        _storagePaths = new ResolvedStoragePaths(
            false, _tempDir, dbPath, Path.Combine(_tempDir, "images"), Path.Combine(_tempDir, "logs"), null);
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
    public async Task Tab3P2_1_EmptyStates_RestoreDefaults_AndRecentSourceAppsQuickAdd()
    {
        // Seed recent clipboard history entries from distinct source apps
        await _repo.UpsertAsync(new ClipboardEntry
        {
            ContentType = ClipboardContentType.Text,
            TextContent = "alpha-clip",
            ContentHash = "hash-alpha-1",
            SourceApp = "Code",
            CreatedAtUtc = DateTimeOffset.UtcNow,
            LastUsedAtUtc = DateTimeOffset.UtcNow
        });
        await _repo.UpsertAsync(new ClipboardEntry
        {
            ContentType = ClipboardContentType.Text,
            TextContent = "beta-clip",
            ContentHash = "hash-beta-2",
            SourceApp = "alacritty",
            CreatedAtUtc = DateTimeOffset.UtcNow,
            LastUsedAtUtc = DateTimeOffset.UtcNow
        });

        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        using var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);
        await vm.RefreshDynamicMetricsAsync();

        // RecentSourceApps populated from GetTopSourceAppsAsync
        Assert.True(vm.HasRecentSourceApps);
        Assert.Contains("Code", vm.RecentSourceApps);
        Assert.Contains("alacritty", vm.RecentSourceApps);

        // Clear all ignored apps -> empty state active, RestoreDefaultIgnoredApps repopulates
        foreach (var app in vm.IgnoredApps.ToArray())
        {
            vm.RemoveIgnoredAppCommand.Execute(app);
        }

        Assert.False(vm.HasIgnoredApps);
        vm.RestoreDefaultIgnoredAppsCommand.Execute(null);
        Assert.True(vm.HasIgnoredApps);
        Assert.Equal(AppSettings.DefaultIgnoredApps.Count, vm.IgnoredApps.Count);
        Assert.Equal(SettingsStatusSeverity.Success, vm.StatusSeverity);

        // Quick-add from RecentSourceApps deduplicates case/extension
        vm.QuickAddIgnoredAppCommand.Execute("Code");
        Assert.Contains("Code", vm.IgnoredApps);
        var countAfterFirst = vm.IgnoredApps.Count;
        vm.QuickAddIgnoredAppCommand.Execute("code.exe");
        Assert.Equal(countAfterFirst, vm.IgnoredApps.Count);
        Assert.Equal(SettingsStatusSeverity.Info, vm.StatusSeverity);

        // Clear custom paste rules -> empty state active, RestoreDefaultCustomPasteRules repopulates
        foreach (var rule in vm.CustomPasteRules.ToArray())
        {
            vm.RemoveCustomPasteRuleCommand.Execute(rule);
        }

        Assert.False(vm.HasCustomPasteRules);
        vm.RestoreDefaultCustomPasteRulesCommand.Execute(null);
        Assert.True(vm.HasCustomPasteRules);
        Assert.Equal(AppSettings.DefaultCustomPasteRules.Count, vm.CustomPasteRules.Count);

        // Quick-add paste rule from recent source app
        vm.SelectedPasteRuleShortcutIndex = (int)PasteShortcutStyle.CtrlShiftV;
        vm.QuickAddCustomPasteRuleCommand.Execute("alacritty.exe");
        Assert.Contains(vm.CustomPasteRules, r => r.ProcessName == "alacritty" && r.Shortcut == PasteShortcutStyle.CtrlShiftV);
    }

    [Fact]
    public async Task Tab4P2_1_LanProbeConcurrencyLock_EmptyPeerState_AndTransferLogCopyClear()
    {
        var probeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseProbe = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockingLan = new BlockingLanSyncService(probeStarted, releaseProbe);

        using var vm = new SettingsViewModel(_historyService, blockingLan, _dataTransfer, new StubStartupService(), _storagePaths);
        await vm.RefreshDynamicMetricsAsync();

        // Empty peer state & transfer logs initially populated from stub
        Assert.False(vm.HasLanPeers);
        Assert.True(vm.HasRecentLanTransferLogs);
        Assert.Equal("检测在线态", vm.ProbeLanPeersButtonLabel);
        Assert.True(vm.IsNotLanProbingBusy);

        // Copy & clear transfer logs
        await vm.CopyLanTransferLogsCommand.ExecuteAsync(null);
        Assert.Equal(SettingsStatusSeverity.Success, vm.StatusSeverity);
        vm.ClearLanTransferLogsViewCommand.Execute(null);
        Assert.False(vm.HasRecentLanTransferLogs);
        Assert.Empty(vm.RecentLanTransferLogs);

        // Start first probe -> busy flag locks out concurrent re-entry
        var firstProbeTask = vm.ProbeAllLanPeersCommand.ExecuteAsync(null);
        await probeStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(vm.IsLanProbingBusy);
        Assert.False(vm.IsNotLanProbingBusy);
        Assert.Equal("探测中...", vm.ProbeLanPeersButtonLabel);

        // Attempt overlapping probe & peer handshake while busy -> ignored cleanly
        await vm.ProbeAllLanPeersCommand.ExecuteAsync(null);
        await vm.TestLanPeerCommand.ExecuteAsync(new LanPeer
        {
            Id = 1,
            DeviceName = "PeerA",
            Host = "192.168.1.50",
            Port = 45890,
            SharedKey = "secretkey12345"
        });
        Assert.Equal(1, blockingLan.ProbeCallCount);
        Assert.Equal(0, blockingLan.TestHandshakeCallCount);

        // Release first probe -> busy state restores cleanly
        releaseProbe.SetResult(1);
        await firstProbeTask;
        Assert.False(vm.IsLanProbingBusy);
        Assert.True(vm.IsNotLanProbingBusy);
        Assert.Equal("检测在线态", vm.ProbeLanPeersButtonLabel);
    }

    private sealed class StubGateway : IClipboardGateway
    {
        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default) => Task.FromResult<ClipboardPayload?>(null);
        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class StubForegroundService : IForegroundWindowService
    {
        public nint CaptureForegroundWindow() => 0;
        public string? GetForegroundProcessName() => "TestApp";
        public Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default) => Task.CompletedTask;
        public void BringWindowToFront(nint windowHandle) { }
        public void TryEnableRoundedGlassWindow(nint windowHandle) { }
    }

    private sealed class StubStartupService : IStartupRegistrationService
    {
        public bool SetLaunchAtStartup(bool enabled, string? executablePath = null) => true;
        public StartupRegistrationState GetStartupState(string? executablePath = null) => StartupRegistrationState.Disabled;
    }

    private sealed class BlockingLanSyncService(
        TaskCompletionSource probeStarted,
        TaskCompletionSource<int> releaseProbe) : ILanSyncService
    {
        public int ProbeCallCount { get; private set; }
        public int TestHandshakeCallCount { get; private set; }

        public event EventHandler? PeersChanged { add { } remove { } }
        public event EventHandler<LanSyncErrorState>? SyncErrorOccurred { add { } remove { } }
        public event EventHandler<ClipboardEntry>? ClipReceivedFromPeer { add { } remove { } }

        public bool IsRunning => false;
        public int ListenPort => AppSettings.DefaultLanSyncPort;
        public string LocalDeviceName => "LocalHost";
        public string LocalKeyFingerprint => "ABCD-1234";
        public LanSyncErrorState? LastError => null;

        public Task StartAsync(int port, string sharedKey, string deviceName, CancellationToken ct = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<LanPeer>> GetPeersAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LanPeer>>(Array.Empty<LanPeer>());
        public Task<LanPeer> AddOrUpdatePeerAsync(LanPeer peer, CancellationToken ct = default) => Task.FromResult(peer);
        public Task RemovePeerAsync(long peerId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<DiscoveredLanPeer>> DiscoverPeersAsync(int port, TimeSpan timeout, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<DiscoveredLanPeer>>(Array.Empty<DiscoveredLanPeer>());

        public Task<LanHandshakeResult> TestHandshakeAsync(string host, int port, string sharedKey, CancellationToken ct = default)
        {
            TestHandshakeCallCount++;
            return Task.FromResult(new LanHandshakeResult(true, "PeerA", "dev-a", 12, null, null));
        }

        public async Task<int> ProbePeersHealthAsync(CancellationToken ct = default)
        {
            ProbeCallCount++;
            probeStarted.TrySetResult();
            return await releaseProbe.Task;
        }

        public IReadOnlyList<LanSyncTransferLogEntry> GetRecentTransferLogs() =>
        [
            new LanSyncTransferLogEntry(DateTimeOffset.UtcNow, "发送", "Workstation-B", "192.168.1.50:23443", 512, 12, true)
        ];

        public Task<(bool Succeeded, string? ErrorCode, string? ErrorMessage)> SendClipToPeerAsync(LanPeer peer, ClipboardEntry entry, CancellationToken ct = default)
            => Task.FromResult<(bool, string?, string?)>((true, null, null));

        public Task<(int SentCount, int FailedCount)> BroadcastClipAsync(ClipboardEntry entry, CancellationToken ct = default)
            => Task.FromResult((0, 0));

        public string ComputeKeyFingerprint(string sharedKey) => "ABCD-1234";
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
