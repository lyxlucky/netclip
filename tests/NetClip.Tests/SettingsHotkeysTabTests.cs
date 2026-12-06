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
public sealed class SettingsHotkeysTabTests : IAsyncLifetime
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

    public SettingsHotkeysTabTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipHotkeysTabTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "hotkeys_tab.db");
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
    public async Task Tab1P2_1_ResetGlobalHotkeysOnly_PreservesInWindowShortcutsAndAdvancedToggles()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        using var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);

        // Customize both global and in-window shortcuts + toggles
        vm.QuickPasteHotkey = "Alt+Q";
        vm.WorkbenchHotkey = "Ctrl+Alt+W";
        vm.PlainTextHotkey = "Ctrl+Alt+T";
        vm.PauseCaptureHotkey = "Ctrl+Alt+P";
        vm.SelectedInWindowQuickRangeIndex = 1; // Alt + 1 .. 9
        vm.InWindowPlainPaste = "Alt + Enter";
        vm.InWindowLightbox = "F3";
        vm.InWindowMergePaste = "Ctrl + Shift + M";
        vm.InWindowPin = "Ctrl + Shift + L";
        vm.SingleDigitQuickPaste = false;
        vm.AllowWinKeyModifier = true;

        // Tab 1 scoped reset should ONLY reset the 4 global hotkeys
        vm.ResetGlobalHotkeysOnlyCommand.Execute(null);

        Assert.Equal("Ctrl+~", vm.QuickPasteHotkey);
        Assert.Equal("Ctrl+Alt+V", vm.WorkbenchHotkey);
        Assert.Equal("Ctrl+Shift+V", vm.PlainTextHotkey);
        Assert.Equal("Ctrl+Shift+P", vm.PauseCaptureHotkey);

        // In-window shortcuts and advanced toggles remain untouched
        Assert.Equal(HotkeyParser.QuickPasteRangeAlt, vm.InWindowQuickRange);
        Assert.Equal("Alt + Enter", vm.InWindowPlainPaste);
        Assert.Equal("F3", vm.InWindowLightbox);
        Assert.Equal("Ctrl + Shift + M", vm.InWindowMergePaste);
        Assert.Equal("Ctrl + Shift + L", vm.InWindowPin);
        Assert.False(vm.SingleDigitQuickPaste);
        Assert.True(vm.AllowWinKeyModifier);
        Assert.Equal(SettingsStatusSeverity.Success, vm.StatusSeverity);
    }

    [Theory]
    [InlineData("quick_paste")]
    [InlineData("workbench")]
    [InlineData("plain_text")]
    [InlineData("pause_capture")]
    [InlineData("in_quick")]
    [InlineData("in_plain")]
    [InlineData("in_lightbox")]
    [InlineData("in_merge")]
    [InlineData("in_pin")]
    public async Task Tab2P2_1_ResetSingleHotkey_RestoresOnlyTargetedAction(string actionKey)
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        using var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);

        // Mutate all 9 bindings away from defaults
        vm.QuickPasteHotkey = "Alt+Q";
        vm.WorkbenchHotkey = "Ctrl+Alt+W";
        vm.PlainTextHotkey = "Ctrl+Alt+T";
        vm.PauseCaptureHotkey = "Ctrl+Alt+K";
        vm.SelectedInWindowQuickRangeIndex = 2; // Ctrl + Alt + 1 .. 9
        vm.InWindowPlainPaste = "Alt + Enter";
        vm.InWindowLightbox = "F4";
        vm.InWindowMergePaste = "Ctrl + Shift + M";
        vm.InWindowPin = "Ctrl + Shift + I";

        vm.ResetSingleHotkeyCommand.Execute(actionKey);

        Assert.Equal(SettingsStatusSeverity.Success, vm.StatusSeverity);
        Assert.Equal(actionKey == "quick_paste" ? "Ctrl+~" : "Alt+Q", vm.QuickPasteHotkey);
        Assert.Equal(actionKey == "workbench" ? "Ctrl+Alt+V" : "Ctrl+Alt+W", vm.WorkbenchHotkey);
        Assert.Equal(actionKey == "plain_text" ? "Ctrl+Shift+V" : "Ctrl+Alt+T", vm.PlainTextHotkey);
        Assert.Equal(actionKey == "pause_capture" ? "Ctrl+Shift+P" : "Ctrl+Alt+K", vm.PauseCaptureHotkey);
        Assert.Equal(actionKey == "in_quick" ? HotkeyParser.QuickPasteRangeCtrl : HotkeyParser.QuickPasteRangeCtrlAlt, vm.InWindowQuickRange);
        Assert.Equal(actionKey == "in_plain" ? "Shift + Enter" : "Alt + Enter", vm.InWindowPlainPaste);
        Assert.Equal(actionKey == "in_lightbox" ? "Space" : "F4", vm.InWindowLightbox);
        Assert.Equal(actionKey == "in_merge" ? "Ctrl + M" : "Ctrl + Shift + M", vm.InWindowMergePaste);
        Assert.Equal(actionKey == "in_pin" ? "Ctrl + P" : "Ctrl + Shift + I", vm.InWindowPin);
    }

    [Fact]
    public async Task Tab2_SearchFiltering_PresetSwitching_AndConflictStatusBadgesWorkEndToEnd()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        using var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);

        // Switch preset to Ditto and verify summary updates
        vm.SelectedHotkeyPresetIndex = 1;
        Assert.Equal("Ditto", vm.HotkeyPreset);
        Assert.Contains("全局 4/4", vm.HotkeyRegistrationSummary);

        // Clear one global hotkey -> count drops to 3/4 and badge becomes 未绑定
        vm.ClearHotkeyCommand.Execute("pause_capture");
        Assert.True(vm.IsPauseCaptureHotkeyUnbound);
        Assert.Equal("未绑定", vm.PauseCaptureHotkeyStatusBadge);
        Assert.Contains("全局 3/4", vm.HotkeyRegistrationSummary);

        // Simulate conflict -> non-color text badge updates cleanly
        vm.UpdateHotkeyConflictState(primaryConflict: true, workbenchConflict: false, plainTextConflict: false, pauseCaptureConflict: false);
        Assert.True(vm.HasHotkeyConflict);
        Assert.True(vm.QuickPasteHotkeyHasConflict);
        Assert.Equal("已被占用", vm.QuickPasteHotkeyStatusBadge);
        Assert.Equal("已注册", vm.WorkbenchHotkeyStatusBadge);

        // Search in-window shortcut -> hides global section
        vm.HotkeySearchText = "合并粘贴";
        Assert.False(vm.ShowGlobalHotkeysSection);
        Assert.True(vm.ShowInWindowHotkeysSection);
        Assert.True(vm.ShowInWindowMergePasteRow);
        Assert.False(vm.IsHotkeySearchEmpty);

        // Non-matching search -> shows empty state, ClearHotkeySearch restores all
        vm.HotkeySearchText = "不存在的快捷键动作xyz";
        Assert.True(vm.IsHotkeySearchEmpty);
        vm.ClearHotkeySearchCommand.Execute(null);
        Assert.False(vm.IsHotkeySearchEmpty);
        Assert.True(vm.ShowGlobalHotkeysSection);
        Assert.True(vm.ShowInWindowHotkeysSection);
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
}
