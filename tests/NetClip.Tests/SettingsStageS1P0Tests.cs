using System.Net;
using System.Net.Sockets;
using Avalonia.Input;
using Microsoft.Data.Sqlite;
using NetClip.App.Controls;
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
public sealed class SettingsStageS1P0Tests : IAsyncLifetime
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

    public SettingsStageS1P0Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipStageS1Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "stage_s1.db");
        _factory = new SqliteConnectionFactory(dbPath, pooling: false);
        _repo = new SqliteClipboardRepository(_factory);
        _settingsRepo = new SqliteSettingsRepository(_factory);
        _peerRepo = new SqliteLanPeerRepository(_factory);
        _imageStorage = new LocalImageStorageService(Path.Combine(_tempDir, "images"));
        _historyService = new ClipboardHistoryService(
            _repo,
            _settingsRepo,
            _imageStorage,
            new StubGateway(),
            new StubForegroundService());
        _dataTransfer = new DataTransferService(_repo, _imageStorage);
        _storagePaths = new ResolvedStoragePaths(
            false,
            _tempDir,
            dbPath,
            Path.Combine(_tempDir, "images"),
            Path.Combine(_tempDir, "logs"),
            null);
    }

    public async ValueTask InitializeAsync() => await _historyService.InitializeAsync();

    public ValueTask DisposeAsync()
    {
        _historyService.Dispose();
        SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
        return ValueTask.CompletedTask;
    }

    // --- [TAB2-P0-1] QuickPaste 1..9 Modifier Range ---

    [Fact]
    public async Task Tab2P0_1_QuickPasteRangeSelector_PersistsAndMatchesDigitsAndFormatsEntryBadges()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new NoOpStartupRegistrationService(), _storagePaths);

        Assert.Equal(0, vm.SelectedInWindowQuickRangeIndex);
        Assert.Equal(HotkeyParser.QuickPasteRangeCtrl, vm.InWindowQuickRange);

        // Select Alt + 1 .. 9
        vm.SelectedInWindowQuickRangeIndex = 1;
        Assert.Equal(HotkeyParser.QuickPasteRangeAlt, vm.InWindowQuickRange);
        await vm.ApplyOnlyCommand.ExecuteAsync(null);
        Assert.Equal(HotkeyParser.QuickPasteRangeAlt, (await _settingsRepo.LoadAsync()).InWindowQuickPasteRange);

        // Runtime matcher honors Alt+3, rejects Ctrl+3, respects single-digit flag
        Assert.True(InWindowShortcutMatcher.MatchesQuickPasteDigit(Key.D3, KeyModifiers.Alt, HotkeyParser.QuickPasteRangeAlt, singleDigitEnabled: false, isSearchFocused: true, out var d1));
        Assert.Equal(3, d1);
        Assert.False(InWindowShortcutMatcher.MatchesQuickPasteDigit(Key.D3, KeyModifiers.Control, HotkeyParser.QuickPasteRangeAlt, singleDigitEnabled: false, isSearchFocused: false, out _));

        // Ctrl + Alt + 1 .. 9
        Assert.True(InWindowShortcutMatcher.MatchesQuickPasteDigit(Key.NumPad5, KeyModifiers.Control | KeyModifiers.Alt, HotkeyParser.QuickPasteRangeCtrlAlt, singleDigitEnabled: false, isSearchFocused: true, out var d2));
        Assert.Equal(5, d2);

        // Disabled mode rejects Ctrl+2 and Alt+2, allows bare 2 only when single-digit enabled and search unfocused
        Assert.False(InWindowShortcutMatcher.MatchesQuickPasteDigit(Key.D2, KeyModifiers.Control, HotkeyParser.QuickPasteRangeDisabled, singleDigitEnabled: true, isSearchFocused: false, out _));
        Assert.True(InWindowShortcutMatcher.MatchesQuickPasteDigit(Key.D2, KeyModifiers.None, HotkeyParser.QuickPasteRangeDisabled, singleDigitEnabled: true, isSearchFocused: false, out var d3));
        Assert.Equal(2, d3);
        Assert.False(InWindowShortcutMatcher.MatchesQuickPasteDigit(Key.D2, KeyModifiers.None, HotkeyParser.QuickPasteRangeDisabled, singleDigitEnabled: true, isSearchFocused: true, out _));

        // ClipboardEntryViewModel reflects quick index badge dynamically
        var entry = new ClipboardEntry { Id = 1, TextContent = "demo", PreviewText = "demo", ContentType = ClipboardContentType.Text };
        var entryVm = new ClipboardEntryViewModel(entry, null, quickIndex: 1, DateTimeOffset.UtcNow, HotkeyParser.QuickPasteRangeAlt, singleDigitQuickPaste: true);
        Assert.Equal("Alt+1", entryVm.QuickIndexLabel);
        Assert.True(entryVm.HasQuickIndexBadge);

        entryVm.UpdateQuickIndexFormat(HotkeyParser.QuickPasteRangeCtrlAlt, singleDigitQuickPaste: false);
        Assert.Equal("Ctrl+Alt+1", entryVm.QuickIndexLabel);
        Assert.True(entryVm.HasQuickIndexBadge);

        entryVm.UpdateQuickIndexFormat(HotkeyParser.QuickPasteRangeDisabled, singleDigitQuickPaste: true);
        Assert.Equal("1", entryVm.QuickIndexLabel);
        Assert.True(entryVm.HasQuickIndexBadge);

        entryVm.UpdateQuickIndexFormat(HotkeyParser.QuickPasteRangeDisabled, singleDigitQuickPaste: false);
        Assert.Equal(string.Empty, entryVm.QuickIndexLabel);
        Assert.False(entryVm.HasQuickIndexBadge);
    }

    // --- [TAB2-P0-2] Unified OEM Punctuation & F13-F24 & PageUp/PageDown Key Table ---

    [Theory]
    [InlineData(Key.OemComma, ",")]
    [InlineData(Key.OemPeriod, ".")]
    [InlineData(Key.OemSemicolon, ";")]
    [InlineData(Key.OemQuotes, "'")]
    [InlineData(Key.OemMinus, "-")]
    [InlineData(Key.OemPlus, "=")]
    [InlineData(Key.OemOpenBrackets, "[")]
    [InlineData(Key.OemCloseBrackets, "]")]
    [InlineData(Key.OemQuestion, "/")]
    [InlineData(Key.OemPipe, "\\")]
    [InlineData(Key.OemTilde, "~")]
    [InlineData(Key.PageUp, "PageUp")]
    [InlineData(Key.PageDown, "PageDown")]
    [InlineData(Key.F13, "F13")]
    [InlineData(Key.F24, "F24")]
    [InlineData(Key.Delete, "Delete")]
    [InlineData(Key.Tab, "Tab")]
    public void Tab2P0_2_AllOemAndExtendedKeys_RoundTripAcrossRecorderParserMatcherAndWin32(Key avaloniaKey, string expectedCanonical)
    {
        Assert.True(HotkeyRecorderBox.TryBuildGestureFromKey(avaloniaKey, KeyModifiers.Control | KeyModifiers.Alt, out var mods, out var normKey, out var formatted));
        Assert.Equal(HotkeyModifiers.Control | HotkeyModifiers.Alt, mods);
        Assert.Equal(expectedCanonical, normKey);
        Assert.Equal($"Ctrl+Alt+{expectedCanonical}", formatted);

        Assert.True(HotkeyParser.TryParseGesture(formatted, out var parsedMods, out var parsedKey));
        Assert.Equal(mods, parsedMods);
        Assert.Equal(expectedCanonical, parsedKey);

        Assert.True(InWindowShortcutMatcher.TryParse(formatted, out var matchedKey, out var matchedMods));
        Assert.Equal(avaloniaKey, matchedKey);
        Assert.Equal(KeyModifiers.Control | KeyModifiers.Alt, matchedMods);

        Assert.True(WindowsGlobalHotkeyService.TryMapVirtualKey(parsedKey, out var vk));
        Assert.NotEqual(0u, vk);
    }

    [Fact]
    public async Task Tab2P0_2_UnsupportedKeyNeverProducesBrokenCtrlPlus_AndOemHotkeySurvivesSave()
    {
        Assert.Equal(string.Empty, HotkeyParser.FormatGesture(HotkeyModifiers.Control, "NonExistentKey"));
        Assert.Equal(string.Empty, HotkeyParser.FormatGesture(HotkeyModifiers.Control, string.Empty));

        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new NoOpStartupRegistrationService(), _storagePaths);

        vm.StartRecordingHotkeyCommand.Execute("workbench");
        Assert.True(HotkeyRecorderBox.TryBuildGestureFromKey(Key.OemComma, KeyModifiers.Control | KeyModifiers.Shift, out _, out _, out var gesture));
        vm.CommitRecordedHotkey(gesture);
        Assert.Equal("Ctrl+Shift+,", vm.WorkbenchHotkey);

        await vm.ApplyOnlyCommand.ExecuteAsync(null);
        var persisted = await _settingsRepo.LoadAsync();
        Assert.Equal(HotkeyModifiers.Control | HotkeyModifiers.Shift, persisted.WorkbenchHotkeyModifiers);
        Assert.Equal(",", persisted.WorkbenchHotkeyKey);
    }

    // --- [TAB2-P0-3] Dynamic Conflict Sync & Intra-App Duplicate / Reserved Validation ---

    [Fact]
    public async Task Tab2P0_3_DynamicConflictStateUpdatesOnApply_AndNewWin32ConflictBlocksAutoClose()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var nextSyncSnapshot = new GlobalHotkeySyncSnapshot(false, false, false, false);

        var vm = new SettingsViewModel(
            _historyService,
            lanSync,
            _dataTransfer,
            new NoOpStartupRegistrationService(),
            _storagePaths,
            activeHotkeyConflictCount: 1,
            primaryHotkeyConflict: true,
            syncGlobalHotkeysAsync: () => Task.FromResult(nextSyncSnapshot));

        Assert.True(vm.HasHotkeyConflict);
        Assert.True(vm.QuickPasteHotkeyHasConflict);

        // Rebind QuickPaste and apply -> sync reports 0 conflicts -> UI clears conflict immediately
        vm.StartRecordingHotkeyCommand.Execute("quick_paste");
        vm.CommitRecordedHotkey("Ctrl+Alt+Q");
        await vm.ApplyOnlyCommand.ExecuteAsync(null);

        Assert.False(vm.HasHotkeyConflict);
        Assert.False(vm.QuickPasteHotkeyHasConflict);
        Assert.True(vm.IsQuickPasteHotkeyOk);
        Assert.Equal(SettingsStatusSeverity.Success, vm.StatusSeverity);

        // Now rebind Workbench to a hotkey that fails Win32 registration -> SaveAndApply must NOT close window
        nextSyncSnapshot = new GlobalHotkeySyncSnapshot(false, WorkbenchConflict: true, false, false);
        var closed = false;
        vm.RequestClose += (_, _) => closed = true;

        vm.StartRecordingHotkeyCommand.Execute("workbench");
        vm.CommitRecordedHotkey("Ctrl+Alt+W");
        await vm.SaveAndApplyCommand.ExecuteAsync(null);

        Assert.False(closed);
        Assert.Equal("hotkeys", vm.ActiveTab);
        Assert.True(vm.HasHotkeyConflict);
        Assert.True(vm.WorkbenchHotkeyHasConflict);
        Assert.Equal(SettingsStatusSeverity.Warning, vm.StatusSeverity);
        Assert.Contains("打开主窗口", vm.StatusBannerText);
    }

    [Fact]
    public async Task Tab2P0_3_DuplicateGlobalAndReservedInWindowHotkeysAreRejected()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new NoOpStartupRegistrationService(), _storagePaths);

        // Duplicate global hotkey (Workbench == QuickPaste) rejected
        var originalWorkbench = vm.WorkbenchHotkey;
        vm.StartRecordingHotkeyCommand.Execute("workbench");
        vm.CommitRecordedHotkey(vm.QuickPasteHotkey);
        Assert.Equal(originalWorkbench, vm.WorkbenchHotkey);
        Assert.Equal(SettingsStatusSeverity.Warning, vm.StatusSeverity);
        Assert.Contains("呼出快捷粘贴弹窗", vm.StatusBannerText);

        // Duplicate in-window shortcut (Pin == MergePaste) rejected
        var originalPin = vm.InWindowPin;
        vm.StartRecordingHotkeyCommand.Execute("in_pin");
        vm.CommitRecordedHotkey("Ctrl+M");
        Assert.Equal(originalPin, vm.InWindowPin);
        Assert.Equal(SettingsStatusSeverity.Warning, vm.StatusSeverity);
        Assert.Contains("合并粘贴", vm.StatusBannerText);

        // Built-in reserved shortcut (Ctrl+E = edit clip) rejected
        vm.StartRecordingHotkeyCommand.Execute("in_pin");
        vm.CommitRecordedHotkey("Ctrl+E");
        Assert.Equal(originalPin, vm.InWindowPin);
        Assert.Equal(SettingsStatusSeverity.Warning, vm.StatusSeverity);
        Assert.Contains("内置保留快捷键", vm.StatusBannerText);
    }

    // --- [TAB4-P0-1] LAN Shared Key >= 12 Validation & Pre-Save Blocking ---

    [Fact]
    public async Task Tab4P0_1_ShortLanSharedKeyShowsInlineValidationAndBlocksPersistence()
    {
        var recordingLan = new SpyLanSyncService();
        var vm = new SettingsViewModel(_historyService, recordingLan, _dataTransfer, new NoOpStartupRegistrationService(), _storagePaths);

        var closed = false;
        vm.RequestClose += (_, _) => closed = true;

        vm.SelectTabCommand.Execute("general");
        vm.LanSyncEnabled = true;
        vm.LanSharedKey = "netclip123"; // 10 chars < 12

        Assert.Equal(10, vm.LanSharedKeyLength);
        Assert.Equal("10 / ≥12", vm.LanSharedKeyLengthBadge);
        Assert.True(vm.IsLanSharedKeyInvalid);
        Assert.Contains("12", vm.LanSharedKeyValidationError);

        await vm.SaveAndApplyCommand.ExecuteAsync(null);

        // Must block save, navigate to LAN tab, never persist invalid key, never start daemon
        Assert.False(closed);
        Assert.Equal("lan", vm.ActiveTab);
        Assert.Equal(SettingsStatusSeverity.Error, vm.StatusSeverity);
        Assert.Equal(0, recordingLan.StartCallCount);
        Assert.False((await _settingsRepo.LoadAsync()).LanSyncEnabled);
        Assert.NotEqual("netclip123", (await _settingsRepo.LoadAsync()).LanSyncSharedKey);
    }

    // --- [TAB4-P0-2] Live LAN Status Refresh on Apply & PORT_BIND_FAILED Recovery ---

    [Fact]
    public async Task Tab4P0_2_ApplyRefreshesLanListenerStatus_AndPortBindErrorCardRecoversOnNewPort()
    {
        var occupiedPort = GetFreeTcpPort();
        using var blocker = new TcpListener(IPAddress.Any, occupiedPort);
        if (OperatingSystem.IsWindows()) blocker.Server.ExclusiveAddressUse = true;
        blocker.Start();

        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new NoOpStartupRegistrationService(), _storagePaths);

        // 1. Trigger PORT_BIND_FAILED via ApplyOnly
        vm.LanSyncEnabled = true;
        vm.LanSyncPort = occupiedPort;
        vm.LanSharedKey = LanCryptoHelper.GenerateRandomSharedKey();
        await vm.ApplyOnlyCommand.ExecuteAsync(null);

        Assert.False(vm.IsLanListenerRunning);
        Assert.True(vm.HasActiveLanError);
        Assert.True(vm.IsActiveLanErrorPortBind);
        Assert.Equal("本地监听端口绑定失败", vm.LanErrorCardHeadline);
        Assert.Equal("切换至随机可用端口", vm.LanErrorSecondaryActionLabel);
        Assert.Equal("重试启动监听", vm.LanErrorPrimaryActionLabel);
        Assert.Contains("端口绑定失败", vm.LanListenerStatusText);

        // 2. Click secondary action ("切换至随机可用端口") -> updates port to free port
        vm.EditActiveErrorLanPeerCommand.Execute(null);
        Assert.NotEqual(occupiedPort, vm.LanSyncPort);
        Assert.InRange(vm.LanSyncPort, 1024, 65534);

        // 3. Click primary action ("重试启动监听") -> starts listener, clears error, updates status & persists
        await vm.RetryLanPeerConnectionCommand.ExecuteAsync(null);
        Assert.True(lanSync.IsRunning);
        Assert.True(vm.IsLanListenerRunning);
        Assert.False(vm.HasActiveLanError);
        Assert.True(vm.IsLanHealthyBadgeVisible);
        Assert.Contains("监听运行中", vm.LanListenerStatusText);
        Assert.Equal(vm.LanSyncPort, (await _settingsRepo.LoadAsync()).LanSyncPort);
        Assert.Equal(SettingsStatusSeverity.Success, vm.StatusSeverity);

        // 4. Disable LAN sync & ApplyOnly -> immediately updates status to stopped
        vm.LanSyncEnabled = false;
        await vm.ApplyOnlyCommand.ExecuteAsync(null);
        Assert.False(lanSync.IsRunning);
        Assert.False(vm.IsLanListenerRunning);
        Assert.False(vm.IsLanHealthyBadgeVisible);
        Assert.Equal("未启动监听", vm.LanListenerStatusText);
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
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

    private sealed class SpyLanSyncService : ILanSyncService
    {
        public int StartCallCount { get; private set; }
        public event EventHandler? PeersChanged { add { } remove { } }
        public event EventHandler<LanSyncErrorState>? SyncErrorOccurred { add { } remove { } }
        public event EventHandler<ClipboardEntry>? ClipReceivedFromPeer { add { } remove { } }
        public bool IsRunning { get; private set; }
        public int ListenPort { get; private set; } = 23443;
        public string LocalDeviceName => "SPY";
        public string LocalKeyFingerprint => "FP01";
        public LanSyncErrorState? LastError => null;

        public Task StartAsync(int port, string sharedKey, string deviceName, CancellationToken ct = default)
        {
            StartCallCount++;
            ListenPort = port;
            IsRunning = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken ct = default) { IsRunning = false; return Task.CompletedTask; }
        public Task<IReadOnlyList<LanPeer>> GetPeersAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LanPeer>>([]);
        public Task<LanPeer> AddOrUpdatePeerAsync(LanPeer peer, CancellationToken ct = default) => Task.FromResult(peer);
        public Task RemovePeerAsync(long peerId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<DiscoveredLanPeer>> DiscoverPeersAsync(int port, TimeSpan timeout, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<DiscoveredLanPeer>>([]);
        public Task<LanHandshakeResult> TestHandshakeAsync(string host, int port, string sharedKey, CancellationToken ct = default) => Task.FromResult(new LanHandshakeResult(true));
        public Task<(bool Succeeded, string? ErrorCode, string? ErrorMessage)> SendClipToPeerAsync(LanPeer peer, ClipboardEntry entry, CancellationToken ct = default) => Task.FromResult<(bool, string?, string?)>((true, null, null));
        public Task<(int SentCount, int FailedCount)> BroadcastClipAsync(ClipboardEntry entry, CancellationToken ct = default) => Task.FromResult((0, 0));
        public string ComputeKeyFingerprint(string sharedKey) => "FP01";
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
