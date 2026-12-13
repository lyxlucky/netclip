using Microsoft.Data.Sqlite;
using NetClip.App.Services;
using NetClip.App.ViewModels;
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

[Trait(TestCategories.Key, TestCategories.Integration)]
public sealed class TrayStageT3Tests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteClipboardRepository _repo;
    private readonly SqliteSettingsRepository _settingsRepo;
    private readonly SqliteLanPeerRepository _peerRepo;
    private readonly LocalImageStorageService _imageStorage;
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero));
    private readonly RecordingGateway _gateway = new();
    private readonly ClipboardHistoryService _historyService;
    private readonly DataTransferService _dataTransfer;

    public TrayStageT3Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipTrayT3Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _factory = new SqliteConnectionFactory(Path.Combine(_tempDir, "tray_t3.db"), pooling: false);
        _repo = new SqliteClipboardRepository(_factory);
        _settingsRepo = new SqliteSettingsRepository(_factory);
        _peerRepo = new SqliteLanPeerRepository(_factory);
        _imageStorage = new LocalImageStorageService(Path.Combine(_tempDir, "images"));
        _historyService = new ClipboardHistoryService(
            _repo,
            _settingsRepo,
            _imageStorage,
            _gateway,
            new StubForegroundService(),
            timeProvider: _clock);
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
    public void TrayStatusFormatter_ResolvesStates_FormatsCountdown_AndBuildsMultiLineToolTip()
    {
        Assert.Equal(TrayIconVisualState.Listening, TrayStatusFormatter.ResolveIconState(true, 0, false));
        Assert.Equal(TrayIconVisualState.Warning, TrayStatusFormatter.ResolveIconState(true, 1, false));
        Assert.Equal(TrayIconVisualState.Warning, TrayStatusFormatter.ResolveIconState(true, 0, true));
        Assert.Equal(TrayIconVisualState.Paused, TrayStatusFormatter.ResolveIconState(false, 2, true));

        Assert.Equal("00:00", TrayStatusFormatter.FormatRemainingCountdown(TimeSpan.Zero));
        Assert.Equal("14:28", TrayStatusFormatter.FormatRemainingCountdown(TimeSpan.FromMinutes(14) + TimeSpan.FromSeconds(28)));
        Assert.Equal("01:00:00", TrayStatusFormatter.FormatRemainingCountdown(TimeSpan.FromHours(1)));

        var settings = new AppSettings();
        var now = _clock.GetUtcNow();

        var listeningTip = TrayStatusFormatter.BuildTrayToolTip(
            settings, isActivelyListening: true, isTemporarilyPaused: false, pausedUntilUtc: null, now,
            todayCount: 42, totalCount: 1248, isLanSyncActive: true, onlineLanPeerCount: 2,
            activeHotkeyConflictCount: 0, hasLanSyncError: false);
        Assert.Contains("NetClip · 自动记录中 (Ctrl+~)", listeningTip);
        Assert.Contains("今日 42 条 · 共 1,248 条 · 局域网 2 台在线", listeningTip);
        Assert.DoesNotContain("告警", listeningTip);

        var pausedTip = TrayStatusFormatter.BuildTrayToolTip(
            settings, isActivelyListening: false, isTemporarilyPaused: true, pausedUntilUtc: now.AddMinutes(12), now,
            todayCount: 42, totalCount: 1248, isLanSyncActive: false, onlineLanPeerCount: 0,
            activeHotkeyConflictCount: 1, hasLanSyncError: false);
        Assert.Contains("临时免打扰（剩余 12 分钟", pausedTip);
        Assert.Contains("告警：存在 1 项全局热键冲突", pausedTip);
    }

    [Fact]
    public void AppIconFactory_RenderStateIconBgraPixels_DesaturatesPausedAndCompositesBadges()
    {
        // Solid bright crimson 32x32 BGRA source (#900708 -> B=8, G=7, R=144, A=255)
        var src = new byte[32 * 32 * 4];
        for (var i = 0; i < src.Length; i += 4)
        {
            src[i] = 8;
            src[i + 1] = 7;
            src[i + 2] = 144;
            src[i + 3] = 255;
        }

        var paused = AppIconFactory.RenderStateIconBgraPixels(src, 32, 32, TrayIconVisualState.Paused, 32);
        // Top-left pixel (0,0) should be desaturated grayscale (R == G == B)
        Assert.Equal(paused[0], paused[1]);
        Assert.Equal(paused[1], paused[2]);
        Assert.Equal(255, paused[3]);

        // Bottom-right badge region should contain amber badge pixels (#D97706 -> B=6, G=119, R=217)
        var hasAmberBadge = false;
        for (var i = 0; i < paused.Length; i += 4)
        {
            if (paused[i] == 0x06 && paused[i + 1] == 0x77 && paused[i + 2] == 0xD9 && paused[i + 3] == 255)
            {
                hasAmberBadge = true;
                break;
            }
        }
        Assert.True(hasAmberBadge);

        var warning = AppIconFactory.RenderStateIconBgraPixels(src, 32, 32, TrayIconVisualState.Warning, 32);
        // Top-left pixel preserves original crimson color
        Assert.Equal(144, warning[2]);
        // Badge region contains crimson alert pixels (#DC2626 -> B=38, G=38, R=220)
        var hasWarningBadge = false;
        for (var i = 0; i < warning.Length; i += 4)
        {
            if (warning[i] == 0x26 && warning[i + 1] == 0x26 && warning[i + 2] == 0xDC && warning[i + 3] == 255)
            {
                hasWarningBadge = true;
                break;
            }
        }
        Assert.True(hasWarningBadge);
    }

    [Fact]
    public async Task TrayPopoverViewModel_Top3RecentClips_IgnoresPinned_AndTimedDndCountdownAutoResumes()
    {
        var pinned = await _historyService.CreateManualTextClipAsync("pinned-oldest-item");
        Assert.NotNull(pinned);
        await _historyService.TogglePinAsync(pinned!.Id, true);

        _clock.Advance(TimeSpan.FromSeconds(5));
        await _historyService.CreateManualTextClipAsync("recent-1");
        _clock.Advance(TimeSpan.FromSeconds(5));
        await _historyService.CreateManualTextClipAsync("recent-2");
        _clock.Advance(TimeSpan.FromSeconds(5));
        var newest = await _historyService.CreateManualTextClipAsync("recent-3-newest");

        using var trayVm = new TrayPopoverViewModel(
            _historyService,
            _imageStorage,
            lanSyncService: null,
            updateCheckService: new StubUpdateCheckService("1.3.0"),
            uiPost: a => a(),
            timeProvider: _clock);

        await trayVm.RefreshAsync();

        Assert.Equal("v1.3.0", trayVm.CurrentAppVersionLabel);
        Assert.True(trayVm.ShowRecentClipsSection);
        Assert.Equal(3, trayVm.RecentClips.Count);
        Assert.Equal("recent-3-newest", trayVm.RecentClips[0].SingleLineSummary);
        Assert.Equal("recent-2", trayVm.RecentClips[1].SingleLineSummary);
        Assert.Equal("recent-1", trayVm.RecentClips[2].SingleLineSummary);
        Assert.DoesNotContain(trayVm.RecentClips, c => c.Id == pinned.Id);

        // Activating a recent clip as plain text copies that exact clip
        var ok = await trayVm.ActivateRecentClipAsync(trayVm.RecentClips[1], forcePlainText: true, allowAutoPaste: false);
        Assert.True(ok);
        Assert.Equal("recent-2", _gateway.LastWritten?.TextContent);
        Assert.True(_gateway.LastWrittenAsPlainText);

        // Timed 15-minute DND pause + live countdown + auto-resume
        trayVm.PauseForMinutesCommand.Execute(15);
        Assert.False(trayVm.IsActivelyListening);
        Assert.True(trayVm.IsTemporarilyPaused);
        Assert.True(trayVm.IsShowingPauseCountdown);
        Assert.Equal(TrayIconVisualState.Paused, trayVm.CurrentIconVisualState);
        Assert.Contains("15:00", trayVm.TrayStatusHeaderSubtitle);

        _clock.Advance(TimeSpan.FromMinutes(5));
        trayVm.RefreshCountdownTick();
        Assert.Contains("10:00", trayVm.TrayStatusHeaderSubtitle);

        _clock.Advance(TimeSpan.FromMinutes(10));
        trayVm.RefreshCountdownTick();
        Assert.True(trayVm.IsActivelyListening);
        Assert.False(trayVm.IsTemporarilyPaused);
        Assert.Equal(TrayIconVisualState.Listening, trayVm.CurrentIconVisualState);
        Assert.Equal(newest!.Id, trayVm.RecentClips[0].Id);

        // Disabling ShowRecentClipsInTray hides the section immediately
        await _historyService.UpdateSettingsAsync(_historyService.CurrentSettings with { ShowRecentClipsInTray = false });
        Assert.False(trayVm.ShowRecentClipsSection);
    }

    [Fact]
    public async Task TrayPopoverViewModel_AlertsAndClearConfirmTwoStep_WorkCleanly()
    {
        var lanStub = new StubLanSyncService();
        var pinned = await _historyService.CreateManualTextClipAsync("keep-pinned");
        await _historyService.TogglePinAsync(pinned!.Id, true);
        await _historyService.CreateManualTextClipAsync("clear-me");

        using var trayVm = new TrayPopoverViewModel(
            _historyService,
            _imageStorage,
            lanSyncService: lanStub,
            uiPost: a => a(),
            timeProvider: _clock);

        Assert.Equal(TrayIconVisualState.Listening, trayVm.CurrentIconVisualState);

        // Hotkey conflict alert
        trayVm.UpdateHotkeyConflictState(primaryConflict: true, workbenchConflict: false, plainTextConflict: false, pauseConflict: false);
        Assert.True(trayVm.HasAnyHotkeyConflict);
        Assert.Equal(TrayIconVisualState.Warning, trayVm.CurrentIconVisualState);
        Assert.Contains("1", trayVm.HotkeyConflictAlertText);

        // LAN error alert
        lanStub.RaiseError(new LanSyncErrorState(1, "DEV-01", "10.0.0.5:23443", "HANDSHAKE_TIMEOUT", "超时", _clock.GetUtcNow()));
        Assert.True(trayVm.HasLanSyncError);
        Assert.Contains("HANDSHAKE_TIMEOUT", trayVm.LanErrorAlertText);

        // 9-second two-step clear confirmation
        await trayVm.RequestClearUnpinnedCommand.ExecuteAsync(null);
        Assert.True(trayVm.IsConfirmingClearHistory);
        Assert.Equal(1, trayVm.PendingClearCount);

        _clock.Advance(TimeSpan.FromSeconds(4));
        Assert.True(trayVm.IsConfirmingClearHistory);

        _clock.Advance(TimeSpan.FromSeconds(TrayPopoverViewModel.ClearConfirmTimeoutSeconds - 4));
        Assert.False(trayVm.IsConfirmingClearHistory);

        await trayVm.RequestClearUnpinnedCommand.ExecuteAsync(null);
        await trayVm.ClearUnpinnedCommand.ExecuteAsync(null);
        Assert.False(trayVm.IsConfirmingClearHistory);
        var remaining = await _historyService.QueryAsync(new ClipboardQuery { Limit = 10 });
        Assert.Single(remaining);
        Assert.Equal(pinned.Id, remaining[0].Id);
    }

    [Fact]
    public async Task SettingsViewModel_PersistsStartMinimizedAndShowRecentClips_AndStartupCommandPassesMinimizedFlag()
    {
        Assert.Equal("\"C:\\Apps\\NetClip.exe\" --minimized", WindowsStartupService.BuildRunCommand(@"C:\Apps\NetClip.exe", startMinimized: true));
        Assert.Equal("\"C:\\Apps\\NetClip.exe\"", WindowsStartupService.BuildRunCommand(@"C:\Apps\NetClip.exe", startMinimized: false));

        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var paths = new ResolvedStoragePaths(false, _tempDir, Path.Combine(_tempDir, "tray_t3.db"), Path.Combine(_tempDir, "images"), Path.Combine(_tempDir, "logs"), null);

        var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), paths);
        Assert.False(vm.StartMinimizedToTray);
        Assert.True(vm.ShowRecentClipsInTray);

        vm.StartMinimizedToTray = true;
        vm.ShowRecentClipsInTray = false;
        await vm.SaveAndApplyCommand.ExecuteAsync(null);

        Assert.True(_historyService.CurrentSettings.StartMinimizedToTray);
        Assert.False(_historyService.CurrentSettings.ShowRecentClipsInTray);

        var reloaded = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), paths);
        Assert.True(reloaded.StartMinimizedToTray);
        Assert.False(reloaded.ShowRecentClipsInTray);
    }

    private sealed class FakeTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        private readonly List<FakeTimer> _timers = new();

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta)
        {
            _now = _now.Add(delta);
            foreach (var timer in _timers.ToArray())
            {
                timer.TryFire(_now);
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new FakeTimer(callback, state, _now.Add(dueTime));
            _timers.Add(timer);
            return timer;
        }

        private sealed class FakeTimer(TimerCallback callback, object? state, DateTimeOffset dueAt) : ITimer
        {
            private bool _disposed;
            private bool _fired;

            public void TryFire(DateTimeOffset now)
            {
                if (_disposed || _fired || now < dueAt) return;
                _fired = true;
                callback(state);
            }

            public bool Change(TimeSpan dueTime, TimeSpan period) => false;
            public void Dispose() => _disposed = true;
            public ValueTask DisposeAsync() { _disposed = true; return ValueTask.CompletedTask; }
        }
    }

    private sealed class RecordingGateway : IClipboardGateway
    {
        public ClipboardEntry? LastWritten { get; private set; }
        public bool LastWrittenAsPlainText { get; private set; }

        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default) => Task.FromResult<ClipboardPayload?>(null);
        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default)
        {
            LastWritten = entry;
            LastWrittenAsPlainText = false;
            return Task.FromResult(true);
        }

        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes, IReadOnlyList<ClipboardFormatData>? richFormats, bool asPlainText, CancellationToken ct = default)
        {
            LastWritten = entry;
            LastWrittenAsPlainText = asPlainText;
            return Task.FromResult(true);
        }
    }

    private sealed class StubLanSyncService : ILanSyncService
    {
        public event EventHandler? PeersChanged { add { } remove { } }
        public event EventHandler<LanSyncErrorState>? SyncErrorOccurred;
        public event EventHandler<ClipboardEntry>? ClipReceivedFromPeer { add { } remove { } }

        public bool IsRunning => true;
        public int ListenPort => 23443;
        public string LocalDeviceName => "TEST-HOST";
        public string LocalKeyFingerprint => "TEST";
        public LanSyncErrorState? LastError { get; private set; }

        public void RaiseError(LanSyncErrorState err)
        {
            LastError = err;
            SyncErrorOccurred?.Invoke(this, err);
        }

        public Task StartAsync(int port, string sharedKey, string deviceName, CancellationToken ct = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<LanPeer>> GetPeersAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LanPeer>>([]);
        public Task<LanPeer> AddOrUpdatePeerAsync(LanPeer peer, CancellationToken ct = default) => Task.FromResult(peer);
        public Task RemovePeerAsync(long peerId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<DiscoveredLanPeer>> DiscoverPeersAsync(int port, TimeSpan timeout, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<DiscoveredLanPeer>>([]);
        public Task<LanHandshakeResult> TestHandshakeAsync(string host, int port, string sharedKey, CancellationToken ct = default) => Task.FromResult(new LanHandshakeResult(Success: true, LatencyMs: 1));
        public Task<(bool Succeeded, string? ErrorCode, string? ErrorMessage)> SendClipToPeerAsync(LanPeer peer, ClipboardEntry entry, CancellationToken ct = default) => Task.FromResult<(bool, string?, string?)>((true, null, null));
        public Task<(int SentCount, int FailedCount)> BroadcastClipAsync(ClipboardEntry entry, CancellationToken ct = default) => Task.FromResult((1, 0));
        public string ComputeKeyFingerprint(string sharedKey) => "TEST";
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubForegroundService : IForegroundWindowService
    {
        public nint CaptureForegroundWindow() => 0;
        public string? GetForegroundProcessName() => "test";
        public Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default) => Task.CompletedTask;
        public void BringWindowToFront(nint windowHandle) { }
        public void TryEnableRoundedGlassWindow(nint windowHandle) { }
    }

    private sealed class StubStartupService : IStartupRegistrationService
    {
        public bool SetLaunchAtStartup(bool enabled, string? executablePath = null) => true;
    }

    private sealed class StubUpdateCheckService(string version) : IUpdateCheckService
    {
        public string CurrentVersion => version;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
            => Task.FromResult(new UpdateCheckResult(true, false, version, version, null, null, "已是最新"));
    }
}
