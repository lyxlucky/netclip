using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.App.Views;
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
public sealed class SettingsGeneralTabTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteClipboardRepository _repo;
    private readonly SqliteSettingsRepository _settingsRepo;
    private readonly SqliteLanPeerRepository _peerRepo;
    private readonly LocalImageStorageService _imageStorage;
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero));
    private readonly TestGateway _gateway = new();
    private readonly TestForegroundService _foreground = new();
    private readonly ClipboardHistoryService _historyService;
    private readonly DataTransferService _dataTransfer;
    private readonly ResolvedStoragePaths _storagePaths;

    public SettingsGeneralTabTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipSettingsGeneralTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "settings_general.db");
        _factory = new SqliteConnectionFactory(dbPath, pooling: false);
        _repo = new SqliteClipboardRepository(_factory);
        _settingsRepo = new SqliteSettingsRepository(_factory);
        _peerRepo = new SqliteLanPeerRepository(_factory);
        _imageStorage = new LocalImageStorageService(Path.Combine(_tempDir, "images"));
        _historyService = new ClipboardHistoryService(
            _repo,
            _settingsRepo,
            _imageStorage,
            _gateway,
            _foreground,
            timeProvider: _clock);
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

    [Fact]
    public async Task ImportConfigJson_RejectsClipboardBackupManifest_AndPreservesDraft()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);
        vm.ListFontSize = 16;
        vm.AutoDeduplicateAndPromote = false;

        // Export a clipboard history backup JSON (NOT a settings config JSON)
        await _historyService.CreateManualTextClipAsync("backup-entry-1");
        var backupPath = Path.Combine(_tempDir, "clipboard_backup.json");
        await _dataTransfer.ExportJsonAsync(backupPath);

        await vm.ImportConfigJsonAsync(backupPath);

        // Must reject with explicit error and preserve current draft untouched
        Assert.Contains("剪贴板历史备份", vm.StatusBannerText);
        Assert.Equal(16, vm.ListFontSize);
        Assert.False(vm.AutoDeduplicateAndPromote);

        // Empty JSON object must also be rejected without resetting draft to defaults
        var emptyObjPath = Path.Combine(_tempDir, "empty_obj.json");
        await File.WriteAllTextAsync(emptyObjPath, "{}");
        await vm.ImportConfigJsonAsync(emptyObjPath);
        Assert.Contains("导入配置失败", vm.StatusBannerText);
        Assert.Equal(16, vm.ListFontSize);
        Assert.False(vm.AutoDeduplicateAndPromote);
    }

    [Fact]
    public async Task ImportConfigJson_PreservesUnmappedFields_OnSubsequentSave()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);

        var importedSettings = new AppSettings
        {
            CaptureEnabled = false,
            EnableCopyBufferHotkeys = true,
            InWindowQuickPasteRange = "Alt + 1 .. 9",
            ListFontSize = 15,
            CustomPasteRules =
            [
                new AppPasteRule("alacritty", PasteShortcutStyle.CtrlShiftV),
                new AppPasteRule("wezterm-gui", PasteShortcutStyle.ShiftInsert)
            ]
        };

        var configPath = Path.Combine(_tempDir, "imported_config.json");
        await _dataTransfer.ExportSettingsJsonAsync(importedSettings, configPath);

        await vm.ImportConfigJsonAsync(configPath);
        await vm.SaveAndApplyCommand.ExecuteAsync(null);

        var persisted = await _settingsRepo.LoadAsync();
        Assert.False(persisted.CaptureEnabled);
        Assert.True(persisted.EnableCopyBufferHotkeys);
        Assert.Equal("Alt + 1 .. 9", persisted.InWindowQuickPasteRange);
        Assert.Equal(15, persisted.ListFontSize);
        Assert.Equal(PasteShortcutStyle.CtrlShiftV, persisted.ResolvePasteShortcut("alacritty"));
        Assert.Equal(PasteShortcutStyle.ShiftInsert, persisted.ResolvePasteShortcut("wezterm-gui"));
    }

    [Fact]
    public async Task ExportConfigJson_UsesV2SchemaEnvelope_AndStripsMachineSpecificFields()
    {
        var exportPath = Path.Combine(_tempDir, "v2_config.json");
        var source = new AppSettings
        {
            LanSyncSharedKey = "super-secret-lan-key-1234567890",
            LanDeviceId = "device-uuid-machine-A",
            LanPreferredBindHost = "192.168.100.55",
            SavedQuickPasteX = 1200,
            SavedQuickPasteY = 400,
            SavedWorkbenchWidth = 1440,
            ListFontSize = 14
        };

        await _dataTransfer.ExportSettingsJsonAsync(source, exportPath);
        var rawJson = await File.ReadAllTextAsync(exportPath);

        using var doc = JsonDocument.Parse(rawJson);
        Assert.Equal("netclip-config", doc.RootElement.GetProperty("$schema").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("version").GetInt32());
        Assert.True(doc.RootElement.TryGetProperty("autoRules", out var rulesProp));
        Assert.Equal(3, rulesProp.GetArrayLength());

        Assert.DoesNotContain("super-secret-lan-key-1234567890", rawJson);
        Assert.DoesNotContain("device-uuid-machine-A", rawJson);
        Assert.DoesNotContain("192.168.100.55", rawJson);

        var loaded = await _dataTransfer.ImportSettingsJsonAsync(exportPath);
        Assert.NotNull(loaded);
        Assert.Equal(string.Empty, loaded!.LanSyncSharedKey);
        Assert.Equal(string.Empty, loaded.LanDeviceId);
        Assert.Equal(string.Empty, loaded.LanPreferredBindHost);
        Assert.Null(loaded.SavedQuickPasteX);
        Assert.Null(loaded.SavedWorkbenchWidth);
        Assert.Equal(14, loaded.ListFontSize);
    }

    [Fact]
    public async Task AutoDeduplicateOff_CreatesNewEntryInsteadOfHidingDuplicate()
    {
        await _historyService.UpdateSettingsAsync(_historyService.CurrentSettings with { AutoDeduplicateAndPromote = false });

        _foreground.CurrentApp = "Notepad";
        _gateway.NextPayload = new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "Repeated Clip" };
        var first = await _historyService.CaptureCurrentClipboardAsync();
        Assert.NotNull(first);

        // Rapid duplicate OS notification within 2 seconds from the same app is debounced
        _clock.Advance(TimeSpan.FromMilliseconds(300));
        var debounced = await _historyService.CaptureCurrentClipboardAsync();
        Assert.Null(debounced);

        // Copying a different item then copying the same item again creates a visible new entry at the top
        _clock.Advance(TimeSpan.FromSeconds(1));
        _gateway.NextPayload = new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "Middle Clip" };
        var middle = await _historyService.CaptureCurrentClipboardAsync();
        Assert.NotNull(middle);

        _clock.Advance(TimeSpan.FromSeconds(1));
        _gateway.NextPayload = new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "Repeated Clip" };
        var secondCopy = await _historyService.CaptureCurrentClipboardAsync();
        Assert.NotNull(secondCopy);
        Assert.NotEqual(first!.Id, secondCopy!.Id);

        var all = await _historyService.QueryAsync(new ClipboardQuery { Limit = 10 });
        Assert.Equal(3, all.Count);
        Assert.Equal(secondCopy.Id, all[0].Id);
        Assert.Equal(middle!.Id, all[1].Id);
        Assert.Equal(first.Id, all[2].Id);
    }

    [Fact]
    public async Task AutoDeduplicateOn_ClearsLanMetadataOnLocalRecopy_AndClearsStaleRichFormats()
    {
        await _historyService.UpdateSettingsAsync(_historyService.CurrentSettings with { AutoDeduplicateAndPromote = true });

        var htmlBytes = Encoding.UTF8.GetBytes("<b>Shared Hello</b>");
        var lanEntry = await _historyService.IngestLanClipAsync(
            new ClipboardPayload
            {
                ContentType = ClipboardContentType.Text,
                TextContent = "Shared Hello",
                AdditionalFormats = [new ClipboardFormatData(ClipboardFormatNames.Html, htmlBytes)]
            },
            originDeviceName: "REMOTE-MAC",
            originDeviceIp: "10.0.0.42");
        Assert.NotNull(lanEntry);
        Assert.True(lanEntry!.IsFromLan);
        Assert.Equal("REMOTE-MAC", lanEntry.OriginDeviceName);
        Assert.Contains(ClipboardFormatNames.Html, lanEntry.AvailableFormats);

        // Local plain-text re-copy of the same text should promote in place, reset LAN origin, and clear stale HTML format
        _clock.Advance(TimeSpan.FromSeconds(10));
        _foreground.CurrentApp = "Code";
        _gateway.NextPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = "Shared Hello"
        };
        var localRecopy = await _historyService.CaptureCurrentClipboardAsync();
        Assert.NotNull(localRecopy);
        Assert.Equal(lanEntry.Id, localRecopy!.Id);
        Assert.False(localRecopy.IsFromLan);
        Assert.Null(localRecopy.OriginDeviceName);
        Assert.Null(localRecopy.OriginDeviceIp);
        Assert.Equal("Code", localRecopy.SourceApp);
        Assert.Empty(localRecopy.AvailableFormats);
        Assert.Equal(_clock.GetUtcNow(), localRecopy.CreatedAtUtc);
        Assert.Equal(_clock.GetUtcNow(), localRecopy.LastUsedAtUtc);
    }

    [Fact]
    public async Task AutoRules_CreateToggleDelete_PersistsAndRoutesNewClip()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);
        await vm.RefreshDynamicMetricsAsync();

        // 3 seeded default rules should be visible
        Assert.Equal(3, vm.AutoRules.Count);
        Assert.Equal(3, vm.AvailableGroups.Count);

        // Invalid regex pattern should block save with explicit validation error
        vm.BeginCreateAutoRuleCommand.Execute(null);
        vm.NewAutoRuleName = "Bad Regex Rule";
        vm.SelectedAutoRuleConditionIndex = (int)AutoRuleConditionType.Regex;
        vm.NewAutoRulePattern = "[unclosed-group";
        Assert.True(vm.HasAutoRulePatternError);
        await vm.SaveAutoRuleCommand.ExecuteAsync(null);
        Assert.Equal(3, vm.AutoRules.Count);

        // Valid rule should persist and immediately classify a newly captured clip
        var targetGroup = vm.AvailableGroups.First(g => g.Name == "日常文案");
        vm.NewAutoRuleName = "Deploy Tag Rule";
        vm.SelectedAutoRuleConditionIndex = (int)AutoRuleConditionType.Regex;
        vm.NewAutoRulePattern = @"^DEPLOY_TAG_\d+$";
        vm.SelectedAutoRuleTargetGroup = targetGroup;
        Assert.False(vm.HasAutoRulePatternError);

        await vm.SaveAutoRuleCommand.ExecuteAsync(null);
        Assert.Equal(4, vm.AutoRules.Count);
        var createdVm = Assert.Single(vm.AutoRules, r => r.Name == "Deploy Tag Rule");
        Assert.True(createdVm.IsEnabled);

        _gateway.NextPayload = new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "DEPLOY_TAG_42" };
        var matchedEntry = await _historyService.CaptureCurrentClipboardAsync();
        Assert.NotNull(matchedEntry);
        Assert.Equal(targetGroup.Id, matchedEntry!.GroupId);

        // Toggle rule off -> subsequent matching clip should NOT be routed to that group
        await vm.ToggleAutoRuleCommand.ExecuteAsync(createdVm);
        var toggledVm = Assert.Single(vm.AutoRules, r => r.Id == createdVm.Id);
        Assert.False(toggledVm.IsEnabled);

        _clock.Advance(TimeSpan.FromSeconds(5));
        _gateway.NextPayload = new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "DEPLOY_TAG_99" };
        var unmatchedEntry = await _historyService.CaptureCurrentClipboardAsync();
        Assert.NotNull(unmatchedEntry);
        Assert.Null(unmatchedEntry!.GroupId);

        // Delete rule -> removed from persistence
        await vm.DeleteAutoRuleCommand.ExecuteAsync(toggledVm);
        Assert.Equal(3, vm.AutoRules.Count);
        Assert.DoesNotContain(vm.AutoRules, r => r.Id == createdVm.Id);
    }

    // --- Stage 2 (P1 & UX) Tests ---

    [Fact]
    public async Task SaveAndApply_WhenStartupRegistrationFails_RevertsToggleAndShowsError()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var failingStartup = new ConfigurableStartupService(StartupRegistrationState.Disabled, setResult: false);
        var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, failingStartup, _storagePaths);

        var closed = false;
        vm.RequestClose += (_, _) => closed = true;

        vm.LaunchAtStartup = true;
        await vm.SaveAndApplyCommand.ExecuteAsync(null);

        Assert.False(closed);
        Assert.False(vm.LaunchAtStartup);
        Assert.False(_historyService.CurrentSettings.LaunchAtStartup);
        Assert.Equal(SettingsStatusSeverity.Error, vm.StatusSeverity);
        Assert.Contains("开机自启注册表写入失败", vm.StatusBannerText);
    }

    [Fact]
    public async Task StartupState_DetectsTaskManagerDisabled_PathMismatch_AndUnsupportedPlatform()
    {
        Assert.True(WindowsStartupService.IsStartupApprovedDisabled([0x03, 0x00, 0x00, 0x00]));
        Assert.False(WindowsStartupService.IsStartupApprovedDisabled([0x02, 0x00, 0x00, 0x00]));
        Assert.Equal(@"C:\Apps\NetClip.exe", WindowsStartupService.ExtractExecutablePathFromCommand("\"C:\\Apps\\NetClip.exe\" --minimized"));

        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);

        var unsupportedVm = new SettingsViewModel(
            _historyService, lanSync, _dataTransfer,
            new ConfigurableStartupService(StartupRegistrationState.Unsupported, setResult: false),
            _storagePaths);
        Assert.False(unsupportedVm.IsStartupToggleEnabled);
        Assert.False(unsupportedVm.LaunchAtStartup);

        var mismatchStartup = new ConfigurableStartupService(StartupRegistrationState.PathMismatch, setResult: true);
        var mismatchVm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, mismatchStartup, _storagePaths);
        Assert.True(mismatchVm.IsStartupPathMismatch);
        Assert.True(mismatchVm.HasStartupStateWarning);

        mismatchStartup.NextStateAfterSet = StartupRegistrationState.Enabled;
        mismatchVm.RepairStartupRegistrationCommand.Execute(null);
        Assert.Equal(StartupRegistrationState.Enabled, mismatchVm.StartupState);
        Assert.Equal(SettingsStatusSeverity.Success, mismatchVm.StatusSeverity);
    }

    [Fact]
    public async Task RevertLivePreview_AfterPartialSaveFailure_RestoresPersistedTheme()
    {
        var failingLan = new PortBindFailingLanSyncService();
        var vm = new SettingsViewModel(_historyService, failingLan, _dataTransfer, new StubStartupService(), _storagePaths);

        // Persist Light theme with LAN enabled -> LAN port bind fails so window stays open
        vm.ThemeMode = AppThemeMode.Light;
        vm.AccentColorHex = "#33628B";
        vm.LanSyncEnabled = true;
        vm.LanSharedKey = LanCryptoHelper.GenerateRandomSharedKey();

        var closed = false;
        vm.RequestClose += (_, _) => closed = true;
        await vm.SaveAndApplyCommand.ExecuteAsync(null);

        Assert.False(closed);
        Assert.Equal(SettingsStatusSeverity.Error, vm.StatusSeverity);
        Assert.Equal(AppThemeMode.Light, _historyService.CurrentSettings.ThemeMode);
        Assert.Equal("#33628B", _historyService.CurrentSettings.AccentColorHex);

        // User subsequently previews Dark theme without saving, then cancels
        vm.SetThemeModeCommand.Execute("dark");
        vm.SelectAccentPresetCommand.Execute("#146C2E");
        Assert.True(vm.HasUnsavedChanges);

        // Cancel prompts confirmation first, then ConfirmDiscardAndClose reverts against CurrentSettings
        vm.CancelCommand.Execute(null);
        Assert.True(vm.IsConfirmingDiscardChanges);
        Assert.False(closed);

        vm.ConfirmDiscardAndCloseCommand.Execute(null);
        Assert.True(closed);
        // Persisted settings remain Light + #33628B (RevertLivePreviewIfUnsaved always applies CurrentSettings)
        Assert.Equal(AppThemeMode.Light, _historyService.CurrentSettings.ThemeMode);
        Assert.Equal("#33628B", _historyService.CurrentSettings.AccentColorHex);
    }

    [Fact]
    public void SettingsWindow_EscapeWhenComboBoxOpen_DoesNotCloseWindow()
    {
        Assert.False(SettingsWindow.ShouldHandleEscapeToClose(isRecordingHotkey: false, hasOpenComboBoxDropDown: true, alreadyHandled: false));
        Assert.False(SettingsWindow.ShouldHandleEscapeToClose(isRecordingHotkey: true, hasOpenComboBoxDropDown: false, alreadyHandled: false));
        Assert.False(SettingsWindow.ShouldHandleEscapeToClose(isRecordingHotkey: false, hasOpenComboBoxDropDown: false, alreadyHandled: true));
        Assert.True(SettingsWindow.ShouldHandleEscapeToClose(isRecordingHotkey: false, hasOpenComboBoxDropDown: false, alreadyHandled: false));
    }

    [Fact]
    public async Task DirtyState_TracksUnsavedChanges_AndApplyOnlyKeepsWindowOpen()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);

        Assert.False(vm.HasUnsavedChanges);

        vm.ListFontSize = 16;
        Assert.True(vm.HasUnsavedChanges);

        var closed = false;
        vm.RequestClose += (_, _) => closed = true;

        await vm.ApplyOnlyCommand.ExecuteAsync(null);
        Assert.False(closed);
        Assert.False(vm.HasUnsavedChanges);
        Assert.Equal(16, _historyService.CurrentSettings.ListFontSize);
        Assert.Equal(SettingsStatusSeverity.Success, vm.StatusSeverity);

        // Clean Cancel with no unsaved changes closes immediately without confirmation
        vm.CancelCommand.Execute(null);
        Assert.False(vm.IsConfirmingDiscardChanges);
        Assert.True(closed);
    }

    [Fact]
    public async Task ResetAllHotkeysToDefault_ResetsInWindowAndAdvancedToggles_AndEditOverviewJumpsToRecording()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var vm = new SettingsViewModel(
            _historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths,
            primaryHotkeyConflict: true);

        Assert.True(vm.QuickPasteHotkeyHasConflict);
        Assert.False(vm.IsQuickPasteHotkeyOk);
        Assert.True(vm.IsWorkbenchHotkeyOk);

        vm.EditHotkeyFromOverviewCommand.Execute("workbench");
        Assert.Equal("hotkeys", vm.ActiveTab);
        Assert.Equal("workbench", vm.RecordingActionKey);
        Assert.True(vm.IsRecordingWorkbench);

        vm.InWindowQuickRange = "Alt + 1 .. 9";
        vm.InWindowPlainPaste = "Ctrl + Enter";
        vm.SingleDigitQuickPaste = false;
        vm.AllowWinKeyModifier = true;
        vm.ClearHotkeyCommand.Execute("pause_capture");
        Assert.True(vm.IsPauseCaptureHotkeyUnbound);

        vm.ResetAllHotkeysToDefaultCommand.Execute(null);
        Assert.Equal("Ctrl + 1 .. 9", vm.InWindowQuickRange);
        Assert.Equal("Shift + Enter", vm.InWindowPlainPaste);
        Assert.True(vm.SingleDigitQuickPaste);
        Assert.False(vm.AllowWinKeyModifier);
        Assert.Equal("Ctrl+Shift+P", vm.PauseCaptureHotkey);
        Assert.Null(vm.RecordingActionKey);
        Assert.Equal(SettingsStatusSeverity.Success, vm.StatusSeverity);

        // Keyboard tab navigation helpers (7 tabs: general .. storage -> ocr -> general)
        vm.SelectTabByIndex(4);
        Assert.Equal("appearance", vm.ActiveTab);
        vm.SelectRelativeTab(+1);
        Assert.Equal("storage", vm.ActiveTab);
        vm.SelectRelativeTab(+1);
        Assert.Equal("ocr", vm.ActiveTab);
        vm.SelectRelativeTab(+1);
        Assert.Equal("general", vm.ActiveTab);
    }

    [Fact]
    public void TrayClickDeactivateDebounce_SuppressesUpTo350ms()
    {
        Assert.True(TrayWindowAnchorHelper.ShouldSuppressToggleAfterDeactivate(1000, 1349, TrayWindowAnchorHelper.TrayClickDeactivateDebounceMs));
        Assert.False(TrayWindowAnchorHelper.ShouldSuppressToggleAfterDeactivate(1000, 1350, TrayWindowAnchorHelper.TrayClickDeactivateDebounceMs));
    }

    // --- Stage 3 (P2 & Enhancements) Tests ---

    [Fact]
    public async Task WindowHeaderTitle_MapsAllSixTabs_WithoutDittoWording_AndVersionLabelIsDynamic()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);

        var expectedTitles = new Dictionary<string, string>
        {
            ["general"] = "全局设置 · 常规与规则",
            ["hotkeys"] = "全局设置 · 快捷键与热键",
            ["privacy"] = "全局设置 · 监听过滤与隐私",
            ["lan"] = "全局设置 · 局域网同步与加密",
            ["appearance"] = "全局设置 · 外观与快捷弹窗",
            ["storage"] = "全局设置 · 存储配额与清理",
            ["ocr"] = "全局设置 · OCR 与文字识别"
        };

        foreach (var (tabKey, expectedTitle) in expectedTitles)
        {
            vm.SelectTabCommand.Execute(tabKey);
            Assert.Equal(expectedTitle, vm.WindowHeaderTitle);
            Assert.DoesNotContain("Ditto", vm.WindowHeaderTitle, StringComparison.OrdinalIgnoreCase);
        }

        Assert.StartsWith("v", vm.AppVersionLabel);
        Assert.Contains("Avalonia", vm.AppVersionLabel);
        Assert.Contains("12.", vm.AppVersionLabel);
    }

    [Fact]
    public async Task SettingsWindow_SwitchTab_RaisesActiveTabChangeForScrollReset()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);

        var activeTabChanges = 0;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.ActiveTab))
            {
                activeTabChanges++;
            }
        };

        vm.SelectTabCommand.Execute("hotkeys");
        vm.SelectTabCommand.Execute("storage");
        vm.SelectTabCommand.Execute("general");

        Assert.Equal(3, activeTabChanges);
    }

    [Fact]
    public async Task AutoRules_SandboxMatchesLive_AndPriorityReorderSwapsOrder()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);
        await vm.RefreshDynamicMetricsAsync();

        // Live Rule Test Sandbox matches seeded web-link rule
        vm.RuleSandboxSampleText = "https://docs.example.com/handbook";
        vm.RuleSandboxSourceApp = "msedge";
        Assert.True(vm.RuleSandboxHasMatch);
        Assert.Contains("常用链接", vm.RuleSandboxResultText);

        // Unmatched text reports no match
        vm.RuleSandboxSampleText = "just a plain note without triggers";
        vm.RuleSandboxSourceApp = "Notepad";
        Assert.False(vm.RuleSandboxHasMatch);

        // Priority reorder swaps first two rules cleanly
        var firstBefore = vm.AutoRules[0];
        var secondBefore = vm.AutoRules[1];
        await vm.MoveAutoRuleDownCommand.ExecuteAsync(firstBefore);

        Assert.Equal(secondBefore.Id, vm.AutoRules[0].Id);
        Assert.Equal(firstBefore.Id, vm.AutoRules[1].Id);

        // Move back up restores original order
        await vm.MoveAutoRuleUpCommand.ExecuteAsync(vm.AutoRules[1]);
        Assert.Equal(firstBefore.Id, vm.AutoRules[0].Id);
        Assert.Equal(secondBefore.Id, vm.AutoRules[1].Id);
    }

    [Fact]
    public async Task SettingsSearch_FindsCrossTabItems_AndJumpsToTargetTab()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);

        vm.SettingsSearchQuery = "透明度";
        Assert.True(vm.IsSearchingSettings);
        Assert.True(vm.HasSettingsSearchResults);
        var appearanceHit = Assert.Single(vm.SettingsSearchResults);
        Assert.Equal("appearance", appearanceHit.TabKey);

        vm.JumpToSearchResultCommand.Execute(appearanceHit);
        Assert.Equal("appearance", vm.ActiveTab);
        Assert.Equal(string.Empty, vm.SettingsSearchQuery);
        Assert.False(vm.IsSearchingSettings);
    }

    [Fact]
    public async Task ResetAllDefaults_RestoresFactorySettingsWhilePreservingLocalLanKeyAndDeviceId()
    {
        var originalKey = LanCryptoHelper.GenerateRandomSharedKey();
        await _historyService.UpdateSettingsAsync(new AppSettings
        {
            ListFontSize = 18,
            ThemeMode = AppThemeMode.Dark,
            AutoDeduplicateAndPromote = false,
            LanSyncSharedKey = originalKey,
            LanDeviceId = "keep-this-device-id",
            HasCompletedOnboarding = true
        });

        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);
        Assert.Equal(18, vm.ListFontSize);
        Assert.Equal(AppThemeMode.Dark, vm.ThemeMode);

        vm.BeginResetAllDefaultsCommand.Execute(null);
        Assert.True(vm.IsConfirmingResetAllDefaults);

        vm.ConfirmResetAllDefaultsCommand.Execute(null);
        Assert.False(vm.IsConfirmingResetAllDefaults);
        Assert.Equal(13, vm.ListFontSize);
        Assert.Equal(AppThemeMode.Light, vm.ThemeMode);
        Assert.True(vm.AutoDeduplicateAndPromote);
        Assert.Equal(originalKey, vm.LanSharedKey);
        Assert.True(vm.HasUnsavedChanges);

        await vm.ApplyOnlyCommand.ExecuteAsync(null);
        var persisted = await _settingsRepo.LoadAsync();
        Assert.Equal(13, persisted.ListFontSize);
        Assert.Equal(originalKey, persisted.LanSyncSharedKey);
        Assert.Equal("keep-this-device-id", persisted.LanDeviceId);
        Assert.True(persisted.HasCompletedOnboarding);
    }

    [Fact]
    public async Task SwitchToLanTab_AfterComboBoxClearsSelectedPreferredLanHost_PreservesSelectionAndDoesNotThrow()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);

        // Simulate Avalonia ComboBox TwoWay binding behavior: when ItemsSource fires Reset (Clear),
        // ComboBox pushes SelectedItem = null back into the ViewModel.
        vm.AvailableLanHosts.CollectionChanged += (_, args) =>
        {
            if (args.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
            {
                vm.SelectedPreferredLanHost = null!;
            }
        };

        // Force AvailableLanHosts to differ so RefreshAvailableLanHosts executes Clear() + Repopulate()
        vm.AvailableLanHosts.Add("198.51.100.99");
        await vm.RefreshDynamicMetricsAsync();

        // Selection must be preserved/restored instead of left null, and switching to LAN tab must not throw NRE
        Assert.Equal(SettingsViewModel.AutoDetectLanHostOption, vm.SelectedPreferredLanHost);
        Assert.False(vm.HasUnsavedChanges);

        var ex = Record.Exception(() => vm.SelectTabCommand.Execute("lan"));
        Assert.Null(ex);
        Assert.True(vm.IsTabLanSync);

        // Even if Avalonia pushes null directly into ComboBox/TextBox string properties, BuildSettingsDraft / Apply must stay null-safe
        vm.SelectedPreferredLanHost = null!;
        vm.LanSharedKey = null!;
        await vm.ApplyOnlyCommand.ExecuteAsync(null);
        Assert.Equal(SettingsStatusSeverity.Success, vm.StatusSeverity);
    }

    private sealed class TestClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class TestGateway : IClipboardGateway
    {
        public ClipboardPayload? NextPayload { get; set; }
        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default) => Task.FromResult(NextPayload);
        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class TestForegroundService : IForegroundWindowService
    {
        public string? CurrentApp { get; set; } = "TestApp";
        public nint CaptureForegroundWindow() => 0;
        public string? GetForegroundProcessName() => CurrentApp;
        public Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default) => Task.CompletedTask;
        public void BringWindowToFront(nint windowHandle) { }
        public void TryEnableRoundedGlassWindow(nint windowHandle) { }
    }

    private sealed class StubStartupService : IStartupRegistrationService
    {
        public bool SetLaunchAtStartup(bool enabled, string? executablePath = null) => true;
    }

    private sealed class ConfigurableStartupService(StartupRegistrationState initialState, bool setResult) : IStartupRegistrationService
    {
        private StartupRegistrationState _state = initialState;
        public StartupRegistrationState? NextStateAfterSet { get; set; }

        public bool SetLaunchAtStartup(bool enabled, string? executablePath = null)
        {
            if (setResult && NextStateAfterSet.HasValue)
            {
                _state = NextStateAfterSet.Value;
            }

            return setResult;
        }

        public StartupRegistrationState GetStartupState(string? executablePath = null) => _state;
    }

    private sealed class PortBindFailingLanSyncService : ILanSyncService
    {
        public event EventHandler? PeersChanged { add { } remove { } }
        public event EventHandler<LanSyncErrorState>? SyncErrorOccurred { add { } remove { } }
        public event EventHandler<ClipboardEntry>? ClipReceivedFromPeer { add { } remove { } }

        public bool IsRunning => false;
        public int ListenPort => 23443;
        public string LocalDeviceName => "TEST";
        public string LocalKeyFingerprint => "FP01";
        public LanSyncErrorState? LastError { get; private set; }

        public Task StartAsync(int port, string sharedKey, string deviceName, CancellationToken ct = default)
        {
            LastError = new LanSyncErrorState(0, deviceName, $"0.0.0.0:{port}", "PORT_BIND_FAILED", $"端口 {port} 被占用", DateTimeOffset.UtcNow);
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<LanPeer>> GetPeersAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LanPeer>>([]);
        public Task<LanPeer> AddOrUpdatePeerAsync(LanPeer peer, CancellationToken ct = default) => Task.FromResult(peer);
        public Task RemovePeerAsync(long peerId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<DiscoveredLanPeer>> DiscoverPeersAsync(int port, TimeSpan timeout, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<DiscoveredLanPeer>>([]);
        public Task<LanHandshakeResult> TestHandshakeAsync(string host, int port, string sharedKey, CancellationToken ct = default) => Task.FromResult(new LanHandshakeResult(false, ErrorCode: "PORT_BIND_FAILED"));
        public Task<(bool Succeeded, string? ErrorCode, string? ErrorMessage)> SendClipToPeerAsync(LanPeer peer, ClipboardEntry entry, CancellationToken ct = default) => Task.FromResult<(bool, string?, string?)>((false, "PORT_BIND_FAILED", "端口占用"));
        public Task<(int SentCount, int FailedCount)> BroadcastClipAsync(ClipboardEntry entry, CancellationToken ct = default) => Task.FromResult((0, 0));
        public string ComputeKeyFingerprint(string sharedKey) => "FP01";
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
