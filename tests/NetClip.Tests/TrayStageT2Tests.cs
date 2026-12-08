using Microsoft.Data.Sqlite;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Storage;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Integration)]
public sealed class TrayStageT2Tests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteClipboardRepository _repo;
    private readonly SqliteSettingsRepository _settingsRepo;
    private readonly LocalImageStorageService _imageStorage;
    private readonly ClipboardHistoryService _historyService;

    public TrayStageT2Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipTrayT2Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _factory = new SqliteConnectionFactory(Path.Combine(_tempDir, "tray_t2.db"), pooling: false);
        _repo = new SqliteClipboardRepository(_factory);
        _settingsRepo = new SqliteSettingsRepository(_factory);
        _imageStorage = new LocalImageStorageService(Path.Combine(_tempDir, "images"));
        _historyService = new ClipboardHistoryService(
            _repo,
            _settingsRepo,
            _imageStorage,
            new StubClipboardGateway(),
            new StubForegroundService());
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
    public void TrayWindowAnchorHelper_DeactivateDebounce_SuppressesRapidReopenWithin220ms()
    {
        Assert.False(TrayWindowAnchorHelper.ShouldSuppressToggleAfterDeactivate(0, 1000));
        Assert.True(TrayWindowAnchorHelper.ShouldSuppressToggleAfterDeactivate(1000, 1050));
        Assert.True(TrayWindowAnchorHelper.ShouldSuppressToggleAfterDeactivate(1000, 1219));
        Assert.False(TrayWindowAnchorHelper.ShouldSuppressToggleAfterDeactivate(1000, 1220));
        Assert.False(TrayWindowAnchorHelper.ShouldSuppressToggleAfterDeactivate(1000, 1500));
    }

    [Fact]
    public void TrayWindowAnchorHelper_DetectsAllFourTaskbarEdges_AndClampsAcrossMultiMonitorDpi()
    {
        var screen = new PixelRectBox(0, 0, 1920, 1080);
        Assert.Equal(TaskbarEdge.Bottom, TrayWindowAnchorHelper.DetectTaskbarEdge(screen, new PixelRectBox(0, 0, 1920, 1032)));
        Assert.Equal(TaskbarEdge.Top, TrayWindowAnchorHelper.DetectTaskbarEdge(screen, new PixelRectBox(0, 48, 1920, 1032)));
        Assert.Equal(TaskbarEdge.Left, TrayWindowAnchorHelper.DetectTaskbarEdge(screen, new PixelRectBox(64, 0, 1856, 1080)));
        Assert.Equal(TaskbarEdge.Right, TrayWindowAnchorHelper.DetectTaskbarEdge(screen, new PixelRectBox(0, 0, 1856, 1080)));

        // Secondary monitor with negative X coordinates and 150% DPI scaling
        var leftMonitorBounds = new PixelRectBox(-2560, 0, 2560, 1440);
        var leftMonitorWork = new PixelRectBox(-2560, 0, 2560, 1368);
        var placement = TrayWindowAnchorHelper.ComputeAnchoredPosition(
            leftMonitorBounds,
            leftMonitorWork,
            scaling: 1.5,
            cursorPosition: new ScreenPoint(-120, 1400),
            windowWidthPx: 522,
            windowHeightPx: 645);

        Assert.Equal(TaskbarEdge.Bottom, placement.Edge);
        Assert.True(placement.X >= leftMonitorWork.X + 12);
        Assert.True(placement.X + 522 <= leftMonitorWork.Right - 12);
        Assert.True(placement.Y + 645 <= leftMonitorWork.Bottom - 12);

        // Height growth (e.g., clear confirmation bar expanding) keeps bottom pinned upward on Bottom taskbar
        var (reX, reY) = TrayWindowAnchorHelper.ReanchorForHeightChange(
            placement.X,
            placement.Y,
            windowWidthPx: 522,
            previousHeightPx: 645,
            newHeightPx: 710,
            edge: TaskbarEdge.Bottom,
            workingArea: leftMonitorWork,
            scaling: 1.5);

        Assert.Equal(placement.X, reX);
        Assert.Equal(placement.Y - 65, reY);
        Assert.True(reY + 710 <= leftMonitorWork.Bottom - 12);
    }

    [Fact]
    public void TrayWindowAnchorHelper_BottomOverflowAlwaysGroundsAboveTaskbar_AndAdjustsAutoHideTaskbar()
    {
        var screen = new PixelRectBox(0, 0, 2560, 1440);
        var dockedBottomWork = new PixelRectBox(0, 0, 2560, 1380);

        // Tall Windows 11 tray overflow flyout / right-click menu click well above taskbar
        // must still anchor neatly above the taskbar near cursor X (never float mid-screen).
        var overflowPlacement = TrayWindowAnchorHelper.ComputeAnchoredPosition(
            screen,
            dockedBottomWork,
            scaling: 1.25,
            cursorPosition: new ScreenPoint(2235, 950),
            windowWidthPx: 430,
            windowHeightPx: 647,
            marginDip: 0);

        Assert.Equal(TaskbarEdge.Bottom, overflowPlacement.Edge);
        Assert.Equal(2235 - 430 / 2, overflowPlacement.X);
        Assert.Equal(dockedBottomWork.Bottom - 647, overflowPlacement.Y);

        // Flush outer HWND placement (marginDip: 0) near right screen edge aligns flush to WorkingArea.Right
        var rightEdgePlacement = TrayWindowAnchorHelper.ComputeAnchoredPosition(
            screen,
            dockedBottomWork,
            scaling: 1.25,
            cursorPosition: new ScreenPoint(2480, 1410),
            windowWidthPx: 430,
            windowHeightPx: 647,
            marginDip: 0);

        Assert.Equal(dockedBottomWork.Right - 430, rightEdgePlacement.X);
        Assert.Equal(dockedBottomWork.Bottom - 647, rightEdgePlacement.Y);

        // Auto-hide taskbar (workingArea == screenBounds): adjusts effective working area for all 4 edges
        var autoHideBottom = TrayWindowAnchorHelper.AdjustWorkingAreaForAutoHideTaskbar(
            screen, screen, new PixelRectBox(0, 1380, 2560, 60));
        Assert.Equal(new PixelRectBox(0, 0, 2560, 1380), autoHideBottom);
        Assert.Equal(TaskbarEdge.Bottom, TrayWindowAnchorHelper.DetectTaskbarEdge(screen, autoHideBottom));

        // Even when auto-hide taskbar is slid partially off-screen, thickness and edge are preserved
        var autoHideBottomSlid = TrayWindowAnchorHelper.AdjustWorkingAreaForAutoHideTaskbar(
            screen, screen, new PixelRectBox(0, 1438, 2560, 60));
        Assert.Equal(new PixelRectBox(0, 0, 2560, 1380), autoHideBottomSlid);

        var autoHideTop = TrayWindowAnchorHelper.AdjustWorkingAreaForAutoHideTaskbar(
            screen, screen, new PixelRectBox(0, 0, 2560, 60));
        Assert.Equal(new PixelRectBox(0, 60, 2560, 1380), autoHideTop);
        Assert.Equal(TaskbarEdge.Top, TrayWindowAnchorHelper.DetectTaskbarEdge(screen, autoHideTop));

        var autoHideLeft = TrayWindowAnchorHelper.AdjustWorkingAreaForAutoHideTaskbar(
            screen, screen, new PixelRectBox(0, 0, 80, 1440));
        Assert.Equal(new PixelRectBox(80, 0, 2480, 1440), autoHideLeft);
        Assert.Equal(TaskbarEdge.Left, TrayWindowAnchorHelper.DetectTaskbarEdge(screen, autoHideLeft));

        var autoHideRight = TrayWindowAnchorHelper.AdjustWorkingAreaForAutoHideTaskbar(
            screen, screen, new PixelRectBox(2480, 0, 80, 1440));
        Assert.Equal(new PixelRectBox(0, 0, 2480, 1440), autoHideRight);
        Assert.Equal(TaskbarEdge.Right, TrayWindowAnchorHelper.DetectTaskbarEdge(screen, autoHideRight));

        // Taskbar on a different monitor does not shrink this monitor's working area
        var secondMonitor = new PixelRectBox(2560, 0, 1920, 1080);
        var untouchedSecond = TrayWindowAnchorHelper.AdjustWorkingAreaForAutoHideTaskbar(
            secondMonitor, secondMonitor, new PixelRectBox(0, 1380, 2560, 60));
        Assert.Equal(secondMonitor, untouchedSecond);

        // Already-docked working area is never double-subtracted
        var untouchedDocked = TrayWindowAnchorHelper.AdjustWorkingAreaForAutoHideTaskbar(
            screen, dockedBottomWork, new PixelRectBox(0, 1380, 2560, 60));
        Assert.Equal(dockedBottomWork, untouchedDocked);

        // ClampToWorkingArea drops outer margin when window dimensions exceed available area so top stays >= workingArea.Y
        var tightWork = new PixelRectBox(0, 40, 400, 300);
        var (clampedX, clampedY) = TrayWindowAnchorHelper.ClampToWorkingArea(10, 50, 395, 310, tightWork, marginPx: 12);
        Assert.Equal(5, clampedX);
        Assert.Equal(40, clampedY);
    }

    [Fact]
    public void TrayWindowAnchorHelper_SubmenuSideAutoFlips_AndKeepsPrimaryCardStationary()
    {
        var work = new PixelRectBox(0, 0, 1920, 1032);
        const int collapsedPx = 348;
        const int expansionPx = 270;
        const int expandedPx = collapsedPx + expansionPx;

        // Near right edge -> expands Left and shifts X left by expansionPx
        var rightAnchorSide = TrayWindowAnchorHelper.ResolvePreferredSubmenuSide(1560, collapsedPx, expansionPx, work, 1.0);
        Assert.Equal(TraySubmenuSide.Left, rightAnchorSide);

        var (expLeftX, _) = TrayWindowAnchorHelper.ComputeSubmenuTogglePosition(
            1560, 580, collapsedPx, expandedPx, 430, expanding: true, TraySubmenuSide.Left, work, 1.0);
        Assert.Equal(1560 - expansionPx, expLeftX);

        var (colLeftX, _) = TrayWindowAnchorHelper.ComputeSubmenuTogglePosition(
            expLeftX, 580, collapsedPx, expandedPx, 430, expanding: false, TraySubmenuSide.Left, work, 1.0);
        Assert.Equal(1560, colLeftX);

        // Near left edge (e.g., Left taskbar) -> flips to Right and keeps X stationary
        var leftAnchorSide = TrayWindowAnchorHelper.ResolvePreferredSubmenuSide(12, collapsedPx, expansionPx, work, 1.0);
        Assert.Equal(TraySubmenuSide.Right, leftAnchorSide);

        var (expRightX, _) = TrayWindowAnchorHelper.ComputeSubmenuTogglePosition(
            12, 580, collapsedPx, expandedPx, 430, expanding: true, TraySubmenuSide.Right, work, 1.0);
        Assert.Equal(12, expRightX);
    }

    [Fact]
    public async Task LanPeerAndSubmenu_DisableNonSendablePeers_ShowDisabledPortBadge_AndGuardActions()
    {
        var onlineBi = new LanPeer
        {
            Id = 1,
            DeviceName = "WORKSTATION-VERY-LONG-HOSTNAME-01",
            Host = "192.168.1.10",
            Port = 23443,
            Direction = LanSyncDirection.Bidirectional,
            IsEnabled = true,
            IsOnline = true,
            LatencyMs = 8
        };
        var receiveOnly = onlineBi with { Id = 2, Direction = LanSyncDirection.ReceiveOnly };
        var offlineErr = onlineBi with { Id = 3, IsOnline = false, LastErrorCode = "CONN_REFUSED", LastErrorMessage = "目标拒绝连接" };
        var disabled = onlineBi with { Id = 4, IsEnabled = false };

        Assert.True(onlineBi.CanSendFromTray);
        Assert.Contains("8ms", onlineBi.TrayTooltipText);
        Assert.False(receiveOnly.CanSendFromTray);
        Assert.Contains("仅接收模式", receiveOnly.TrayTooltipText);
        Assert.False(offlineErr.CanSendFromTray);
        Assert.Contains("当前离线", offlineErr.TrayTooltipText);
        Assert.Contains("目标拒绝连接", offlineErr.TrayTooltipText);
        Assert.False(disabled.CanSendFromTray);
        Assert.Contains("已停用", disabled.TrayTooltipText);

        var lanStub = new ToggleableLanSyncService { IsRunning = false };
        using var vm = new MainWindowViewModel(
            _historyService,
            _imageStorage,
            new NoOpGlobalHotkeyService(),
            new StubStartupService(),
            _tempDir,
            uiPost: action => action());
        vm.AttachFluentServices(lanStub, PluggablePlaceholderOcrService.Instance);

        // When LAN sync is inactive, badge must say "未启用" (never misleading green port)
        Assert.False(vm.IsLanSyncActive);
        Assert.Equal("未启用", vm.LanListenPortBadge);

        var (bOk, bMsg) = await vm.BroadcastLatestClipWithResultAsync();
        Assert.False(bOk);
        Assert.Contains("未启用", bMsg);

        var (sOk, sMsg) = await vm.SendLatestClipToLanPeerWithResultAsync(receiveOnly);
        Assert.False(sOk);
        Assert.Contains("仅接收", sMsg);

        // When LAN sync activates, badge shows real port
        lanStub.IsRunning = true;
        await vm.RefreshLanPeersAsync();
        Assert.True(vm.IsLanSyncActive);
        Assert.Equal($"端口 {_historyService.CurrentSettings.LanSyncPort}", vm.LanListenPortBadge);
    }

    [Fact]
    public async Task TrayVersion_Notifications_ClearTimeout_CompactHotkeys_AndConflictAlerts_WorkEndToEnd()
    {
        Assert.True(MainWindowViewModel.ClearConfirmTimeoutSeconds >= 8);

        var hotkeySvc = new MockConflictHotkeyService();
        using var vm = new MainWindowViewModel(
            _historyService,
            _imageStorage,
            hotkeySvc,
            new StubStartupService(),
            _tempDir,
            uiPost: action => action());
        vm.AttachFluentServices(
            new ToggleableLanSyncService { IsRunning = false },
            PluggablePlaceholderOcrService.Instance,
            new StubUpdateCheckService("2.4.1"));

        // Dynamic version binding
        Assert.Equal("v2.4.1", vm.CurrentAppVersionLabel);

        // Compact unified tray hotkey format (no spaces around +)
        Assert.Equal("Ctrl+~", vm.TrayQuickPasteHotkeyDisplay);
        Assert.Equal("Ctrl+Alt+V", vm.WorkbenchHotkeyDisplay);
        Assert.Equal("Ctrl+Shift+V", vm.PlainTextHotkeyDisplay);

        // Conflict reporting updates HasAnyHotkeyConflict & badge
        Assert.False(vm.HasAnyHotkeyConflict);
        vm.ReportHotkeyRegistrationStatus(HotkeyActionIds.QuickPaste, new HotkeyRegistrationResult(false, "occupied"));
        Assert.True(vm.PrimaryHotkeyHasConflict);
        Assert.True(vm.HasAnyHotkeyConflict);
        Assert.Equal(1, vm.ActiveHotkeyConflictCount);
        Assert.Equal("1 项热键冲突", vm.TrayHotkeyConflictBadge);

        // SyncFromSettings notifies tray header & hotkey properties
        var changed = new HashSet<string>(StringComparer.Ordinal);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not null) changed.Add(e.PropertyName);
        };

        await _historyService.UpdateSettingsAsync(_historyService.CurrentSettings with
        {
            CaptureEnabled = false,
            HotkeyModifiers = HotkeyModifiers.Alt,
            HotkeyKey = "V"
        });

        Assert.Contains(nameof(MainWindowViewModel.TrayStatusHeaderTitle), changed);
        Assert.Contains(nameof(MainWindowViewModel.TrayPauseButtonLabel), changed);
        Assert.Contains(nameof(MainWindowViewModel.QuickPasteTitleHotkey), changed);
        Assert.Contains(nameof(MainWindowViewModel.TrayQuickPasteHotkeyDisplay), changed);
        Assert.Equal("Alt+V", vm.TrayQuickPasteHotkeyDisplay);

        // Inline feedback banner state
        vm.ShowTrayFeedback("✓ 已发送", isError: false);
        Assert.True(vm.HasTrayFeedback);
        Assert.False(vm.IsTrayFeedbackError);
        Assert.Equal("✓ 已发送", vm.TrayFeedbackMessage);

        vm.ClearTrayFeedback();
        Assert.False(vm.HasTrayFeedback);
        Assert.Equal(string.Empty, vm.TrayFeedbackMessage);
    }

    private sealed class StubClipboardGateway : IClipboardGateway
    {
        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default) => Task.FromResult<ClipboardPayload?>(null);
        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default) => Task.FromResult(true);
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

    private sealed class MockConflictHotkeyService : IGlobalHotkeyService
    {
        public event EventHandler? HotkeyPressed { add { } remove { } }
        public HotkeyRegistrationResult Register(HotkeyModifiers modifiers, string key) => new(true);
        public void Unregister() { }
        public void Dispose() { }
    }

    private sealed class ToggleableLanSyncService : ILanSyncService
    {
        public event EventHandler? PeersChanged { add { } remove { } }
        public event EventHandler<LanSyncErrorState>? SyncErrorOccurred { add { } remove { } }
        public event EventHandler<ClipboardEntry>? ClipReceivedFromPeer { add { } remove { } }

        public bool IsRunning { get; set; }
        public int ListenPort => 23443;
        public string LocalDeviceName => "TEST-HOST";
        public string LocalKeyFingerprint => "TEST";
        public LanSyncErrorState? LastError => null;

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
}
