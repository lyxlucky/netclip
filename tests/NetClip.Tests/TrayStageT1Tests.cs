using Avalonia.Controls;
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
public sealed class TrayStageT1Tests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteClipboardRepository _repo;
    private readonly SqliteSettingsRepository _settingsRepo;
    private readonly SqliteLanPeerRepository _peerRepo;
    private readonly LocalImageStorageService _imageStorage;
    private readonly RecordingClipboardGateway _gateway = new();
    private readonly ClipboardHistoryService _historyService;
    private readonly DataTransferService _dataTransfer;

    public TrayStageT1Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipTrayT1Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _factory = new SqliteConnectionFactory(Path.Combine(_tempDir, "tray_t1.db"), pooling: false);
        _repo = new SqliteClipboardRepository(_factory);
        _settingsRepo = new SqliteSettingsRepository(_factory);
        _peerRepo = new SqliteLanPeerRepository(_factory);
        _imageStorage = new LocalImageStorageService(Path.Combine(_tempDir, "images"));
        _historyService = new ClipboardHistoryService(
            _repo,
            _settingsRepo,
            _imageStorage,
            _gateway,
            new StubForegroundService());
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

    [Theory]
    [InlineData(WindowBackdropMaterial.Mica)]
    [InlineData(WindowBackdropMaterial.Acrylic)]
    [InlineData(WindowBackdropMaterial.Solid)]
    public void ThemeAppearanceService_ResolveTransparencyLevels_IsolatesTransparentOnlyPopover(WindowBackdropMaterial material)
    {
        var settings = new AppSettings { WindowMaterial = material };

        var isolated = ThemeAppearanceService.ResolveTransparencyLevels(settings, allowBackdropMaterial: false);
        Assert.Equal([WindowTransparencyLevel.Transparent], isolated);
        Assert.DoesNotContain(WindowTransparencyLevel.Mica, isolated);
        Assert.DoesNotContain(WindowTransparencyLevel.AcrylicBlur, isolated);

        var standard = ThemeAppearanceService.ResolveTransparencyLevels(settings, allowBackdropMaterial: true);
        if (material == WindowBackdropMaterial.Mica)
        {
            Assert.Contains(WindowTransparencyLevel.Mica, standard);
        }
        else if (material == WindowBackdropMaterial.Acrylic)
        {
            Assert.Contains(WindowTransparencyLevel.AcrylicBlur, standard);
        }
    }

    [Fact]
    public async Task TrayLatestPlainText_UsesTrueLatestFromDatabase_IgnoringPinnedFilterAndSelection()
    {
        var pinnedOld = await _historyService.CreateManualTextClipAsync("pinned-old-clip");
        Assert.NotNull(pinnedOld);
        await _historyService.TogglePinAsync(pinnedOld!.Id, true);

        await Task.Delay(15);
        var selectedOld = await _historyService.CreateManualTextClipAsync("old-selected-clip");
        Assert.NotNull(selectedOld);

        await Task.Delay(15);
        var trueLatest = await _historyService.CreateManualTextClipAsync("true-latest-clip");
        Assert.NotNull(trueLatest);

        using var vm = new MainWindowViewModel(
            _historyService,
            _imageStorage,
            new NoOpGlobalHotkeyService(),
            new StubStartupService(),
            _tempDir,
            uiPost: action => action());

        // Contaminate Workbench state with a search filter & explicit old selection
        vm.SearchText = "old-selected";
        await vm.RefreshAsync();
        Assert.Single(vm.Entries);
        Assert.Equal(selectedOld!.Id, vm.Entries[0].Id);
        vm.SelectedEntry = vm.Entries[0];

        PasteActionRequestedEventArgs? capturedPasteArgs = null;
        vm.HideAndPasteRequested += (_, args) => capturedPasteArgs = args;

        var ok = await vm.ExecuteLatestPlainTextAsync(allowAutoPaste: true, explicitTargetHwnd: new nint(0x1234));
        Assert.True(ok);
        Assert.Equal(trueLatest!.Id, _gateway.LastWrittenEntry?.Id);
        Assert.Equal("true-latest-clip", _gateway.LastWrittenEntry?.TextContent);
        Assert.True(_gateway.LastWrittenAsPlainText);
        // Must NOT overwrite Workbench selection
        Assert.Equal(selectedOld.Id, vm.SelectedEntry?.Id);
        Assert.NotNull(capturedPasteArgs);
        Assert.True(capturedPasteArgs!.AutoPaste);
        Assert.Equal(new nint(0x1234), capturedPasteArgs.TargetWindowHandle);
        Assert.False(capturedPasteArgs.UseLastExternalForeground);

        // When no valid external target window exists (allowAutoPaste: false), copy as plain text without firing auto-paste
        capturedPasteArgs = null;
        var okCopyOnly = await vm.ExecuteLatestPlainTextAsync(allowAutoPaste: false);
        Assert.True(okCopyOnly);
        Assert.Null(capturedPasteArgs);
        Assert.Equal("true-latest-clip", _gateway.LastWrittenEntry?.TextContent);
    }

    [Fact]
    public async Task TrayBroadcastAndSinglePeerSend_UseTrueLatestFromDatabase_IgnoringPinnedAndSelection()
    {
        var pinnedOld = await _historyService.CreateManualTextClipAsync("pinned-old-lan");
        Assert.NotNull(pinnedOld);
        await _historyService.TogglePinAsync(pinnedOld!.Id, true);

        await Task.Delay(15);
        var selectedOld = await _historyService.CreateManualTextClipAsync("old-selected-lan");
        Assert.NotNull(selectedOld);

        await Task.Delay(15);
        var trueLatest = await _historyService.CreateManualTextClipAsync("true-latest-for-lan");
        Assert.NotNull(trueLatest);

        var lanSync = new RecordingLanSyncService();
        using var vm = new MainWindowViewModel(
            _historyService,
            _imageStorage,
            new NoOpGlobalHotkeyService(),
            new StubStartupService(),
            _tempDir,
            uiPost: action => action());
        vm.AttachFluentServices(lanSync, PluggablePlaceholderOcrService.Instance);

        vm.SearchText = "old-selected-lan";
        await vm.RefreshAsync();
        vm.SelectedEntry = vm.Entries[0];

        await vm.BroadcastLatestClipToAllPeersCommand.ExecuteAsync(null);
        Assert.Equal(trueLatest!.Id, lanSync.LastBroadcastEntry?.Id);
        Assert.Equal("true-latest-for-lan", lanSync.LastBroadcastEntry?.TextContent);

        var peer = new LanPeer
        {
            Id = 1,
            DeviceName = "DEV-LAPTOP",
            Host = "192.168.1.50",
            Port = 23443,
            IsEnabled = true,
            IsOnline = true
        };
        await vm.SendLatestClipToLanPeerCommand.ExecuteAsync(peer);
        Assert.Equal(trueLatest.Id, lanSync.LastSentEntry?.Id);
        Assert.Equal("true-latest-for-lan", lanSync.LastSentEntry?.TextContent);
    }

    [Theory]
    [InlineData("Shell_TrayWnd", "explorer", true)]
    [InlineData("Shell_SecondaryTrayWnd", "explorer", true)]
    [InlineData("NotifyIconOverflowWindow", "explorer", true)]
    [InlineData("TopLevelWindowForOverflowXamlIsland", "explorer", true)]
    [InlineData("Progman", "explorer", true)]
    [InlineData("WorkerW", "explorer", true)]
    [InlineData("#32768", null, true)]
    [InlineData("XamlExplorerHostIslandWindow", "explorer", true)]
    [InlineData("Windows.UI.Core.CoreWindow", "ShellExperienceHost", true)]
    [InlineData("Windows.UI.Core.CoreWindow", "StartMenuExperienceHost.exe", true)]
    [InlineData("Windows.UI.Core.CoreWindow", "SearchHost", true)]
    [InlineData("Windows.UI.Core.CoreWindow", "Notepad", false)]
    [InlineData("Chrome_WidgetWin_1", "Code", false)]
    [InlineData("CabinetWClass", "explorer", false)]
    [InlineData("Notepad", "notepad", false)]
    public void WindowsForegroundWindowService_IsExcludedShellTarget_FiltersShellChromeAndAllowsRealApps(
        string windowClass,
        string? processName,
        bool expectedExcluded)
    {
        Assert.Equal(expectedExcluded, WindowsForegroundWindowService.IsExcludedShellTarget(windowClass, processName));
    }

    [Fact]
    public async Task SettingsViewModel_PersistsTrayLeftClickAction_AndPause15MinNotifiesTrayProperties()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var paths = new ResolvedStoragePaths(
            false,
            _tempDir,
            Path.Combine(_tempDir, "tray_t1.db"),
            Path.Combine(_tempDir, "images"),
            Path.Combine(_tempDir, "logs"),
            null);

        var settingsVm = new SettingsViewModel(
            _historyService,
            lanSync,
            _dataTransfer,
            new StubStartupService(),
            paths);

        Assert.Equal(0, settingsVm.SelectedTrayLeftClickActionIndex);

        settingsVm.SelectedTrayLeftClickActionIndex = (int)TrayLeftClickAction.OpenQuickPaste;
        await settingsVm.SaveAndApplyCommand.ExecuteAsync(null);
        Assert.Equal(TrayLeftClickAction.OpenQuickPaste, _historyService.CurrentSettings.TrayLeftClickAction);

        var reloadedVm = new SettingsViewModel(
            _historyService,
            lanSync,
            _dataTransfer,
            new StubStartupService(),
            paths);
        Assert.Equal((int)TrayLeftClickAction.OpenQuickPaste, reloadedVm.SelectedTrayLeftClickActionIndex);

        using var mainVm = new MainWindowViewModel(
            _historyService,
            _imageStorage,
            new NoOpGlobalHotkeyService(),
            new StubStartupService(),
            _tempDir,
            uiPost: action => action());

        var changedProps = new HashSet<string>(StringComparer.Ordinal);
        mainVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not null) changedProps.Add(e.PropertyName);
        };

        mainVm.PauseFor15MinutesCommand.Execute(null);
        Assert.False(mainVm.IsActivelyListening);
        Assert.Contains(nameof(MainWindowViewModel.TrayStatusHeaderTitle), changedProps);
        Assert.Contains(nameof(MainWindowViewModel.TrayPauseButtonLabel), changedProps);
    }

    private sealed class RecordingClipboardGateway : IClipboardGateway
    {
        public ClipboardEntry? LastWrittenEntry { get; private set; }
        public bool LastWrittenAsPlainText { get; private set; }

        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default) => Task.FromResult<ClipboardPayload?>(null);

        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default)
        {
            LastWrittenEntry = entry;
            LastWrittenAsPlainText = false;
            return Task.FromResult(true);
        }

        public Task<bool> WriteAsync(
            ClipboardEntry entry,
            byte[]? imageBytes,
            IReadOnlyList<ClipboardFormatData>? richFormats,
            bool asPlainText,
            CancellationToken ct = default)
        {
            LastWrittenEntry = entry;
            LastWrittenAsPlainText = asPlainText;
            return Task.FromResult(true);
        }
    }

    private sealed class RecordingLanSyncService : ILanSyncService
    {
        public ClipboardEntry? LastSentEntry { get; private set; }
        public ClipboardEntry? LastBroadcastEntry { get; private set; }

        public event EventHandler? PeersChanged { add { } remove { } }
        public event EventHandler<LanSyncErrorState>? SyncErrorOccurred { add { } remove { } }
        public event EventHandler<ClipboardEntry>? ClipReceivedFromPeer { add { } remove { } }

        public bool IsRunning => true;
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

        public Task<(bool Succeeded, string? ErrorCode, string? ErrorMessage)> SendClipToPeerAsync(LanPeer peer, ClipboardEntry entry, CancellationToken ct = default)
        {
            LastSentEntry = entry;
            return Task.FromResult<(bool, string?, string?)>((true, null, null));
        }

        public Task<(int SentCount, int FailedCount)> BroadcastClipAsync(ClipboardEntry entry, CancellationToken ct = default)
        {
            LastBroadcastEntry = entry;
            return Task.FromResult((1, 0));
        }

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
}
