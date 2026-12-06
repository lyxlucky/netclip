using System.Reflection;
using Microsoft.Data.Sqlite;
using NetClip.App;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Storage;
using NetClip.Infrastructure.Sync;
using NetClip.Infrastructure.UrlPreview;
using NetClip.Platform.Windows;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Integration)]
public sealed class SettingsStageS2P1Tests : IAsyncLifetime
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

    public SettingsStageS2P1Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipStageS2Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "stage_s2.db");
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

    // --- [SET-P1-1] Semantic StatusBannerText & Tab Switch Cleanup ---

    [Fact]
    public async Task SetP1_1_StatusBannerHasPrivateSetter_UpdatesSeverityCleanly_AndAvoidsLegacyButtonName()
    {
        var prop = typeof(SettingsViewModel).GetProperty(nameof(SettingsViewModel.StatusBannerText));
        Assert.NotNull(prop);
        Assert.False(prop!.SetMethod?.IsPublic ?? true);

        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        using var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new RecordingStartupService(), _storagePaths);

        // Error followed by success must reset severity to Success (never "red success")
        vm.SetStatus("模拟失败", SettingsStatusSeverity.Error);
        Assert.Equal(SettingsStatusSeverity.Error, vm.StatusSeverity);

        vm.NewPasteRuleProcessName = "wezterm";
        vm.AddCustomPasteRuleCommand.Execute(null);
        Assert.Equal(SettingsStatusSeverity.Success, vm.StatusSeverity);
        Assert.DoesNotContain("保存并应用", vm.StatusBannerText);

        // Switching tab clears Info/Success banner, preserves Warning/Error
        vm.SelectTabCommand.Execute("hotkeys");
        Assert.False(vm.HasStatusBanner);

        vm.SetStatus("严重告警", SettingsStatusSeverity.Error);
        vm.SelectTabCommand.Execute("general");
        Assert.True(vm.HasStatusBanner);
        Assert.Equal(SettingsStatusSeverity.Error, vm.StatusSeverity);
    }

    // --- [SET-P1-2] Destructive Confirmations ---

    [Fact]
    public async Task SetP1_2_AutoRuleDelete_LanPeerRemove_AndRegenerateKeyWithPeers_RequireConfirmation()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        using var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new RecordingStartupService(), _storagePaths);
        await vm.RefreshDynamicMetricsAsync();

        // 1. Auto-Rule delete inline confirmation
        var rule = vm.AutoRules.First();
        vm.BeginDeleteAutoRuleCommand.Execute(rule);
        Assert.True(rule.IsConfirmingDelete);
        vm.CancelDeleteAutoRuleCommand.Execute(rule);
        Assert.False(rule.IsConfirmingDelete);

        // 2. Regenerate key with 0 peers succeeds immediately; with >=1 peer prompts confirm
        var keyBefore = vm.LanSharedKey;
        vm.BeginRegenerateSharedKeyCommand.Execute(null);
        Assert.False(vm.IsConfirmingRegenerateSharedKey);
        Assert.NotEqual(keyBefore, vm.LanSharedKey);

        var peer = await lanSync.AddOrUpdatePeerAsync(new LanPeer
        {
            DeviceName = "WORK-PC",
            Host = "192.168.1.50",
            Port = 23443,
            SharedKey = LanCryptoHelper.GenerateRandomSharedKey()
        });
        await vm.RefreshDynamicMetricsAsync();

        var keyWithPeer = vm.LanSharedKey;
        vm.BeginRegenerateSharedKeyCommand.Execute(null);
        Assert.True(vm.IsConfirmingRegenerateSharedKey);
        Assert.Equal(keyWithPeer, vm.LanSharedKey);

        vm.ConfirmRegenerateSharedKeyCommand.Execute(null);
        Assert.False(vm.IsConfirmingRegenerateSharedKey);
        Assert.NotEqual(keyWithPeer, vm.LanSharedKey);

        // 3. Remove LAN peer inline confirmation
        var loadedPeer = Assert.Single(vm.LanPeers);
        vm.BeginRemoveLanPeerCommand.Execute(loadedPeer);
        Assert.True(vm.HasConfirmingRemoveLanPeer);
        await vm.ConfirmRemoveLanPeerCommand.ExecuteAsync(null);
        Assert.False(vm.HasConfirmingRemoveLanPeer);
        Assert.Empty(vm.LanPeers);
    }

    // --- [SET-P1-3] Cross-Tab Search Keyboard Navigation, Anchor Scroll & Layered Esc ---

    [Fact]
    public async Task SetP1_3_CrossTabSearchKeyboardNav_EmitsAnchorKey_AndLayeredEscUnwindsSafely()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        using var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new RecordingStartupService(), _storagePaths);

        vm.SettingsSearchQuery = "日志";
        Assert.True(vm.IsSearchingSettings);
        Assert.True(vm.HasSettingsSearchResults);
        Assert.Equal(0, vm.SelectedSearchResultIndex);

        // Esc unwinds search first instead of closing window
        Assert.True(vm.TryDismissTopTransientOverlay());
        Assert.False(vm.IsSearchingSettings);

        // Search, move selection, jump -> raises ScrollToAnchorRequested
        vm.SettingsSearchQuery = "LaTeX";
        Assert.True(vm.HasSettingsSearchResults);
        string? jumpedAnchor = null;
        vm.ScrollToAnchorRequested += (_, anchor) => jumpedAnchor = anchor;

        vm.MoveSearchSelection(+1);
        vm.JumpToSelectedSearchResultCommand.Execute(null);
        Assert.Equal("appearance", vm.ActiveTab);
        Assert.Equal("card_appearance_latex", jumpedAnchor);
        Assert.False(vm.IsSearchingSettings);

        // Esc unwinds open rule editor before closing window
        vm.BeginCreateAutoRuleCommand.Execute(null);
        Assert.True(vm.IsAutoRuleEditorOpen);
        Assert.True(vm.TryDismissTopTransientOverlay());
        Assert.False(vm.IsAutoRuleEditorOpen);
        Assert.False(vm.TryDismissTopTransientOverlay());
    }

    // --- [SET-P1-4] v2 Config JSON AutoRules Import & Null-Safe NumericUpDown ---

    [Fact]
    public async Task SetP1_4_ImportConfigJsonLoadsV2AutoRules_AutoCreatesMissingGroups_AndNumericInputsAcceptNull()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        using var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new RecordingStartupService(), _storagePaths);
        await vm.RefreshDynamicMetricsAsync();

        // Create a custom group + rule, export v2 config JSON
        var customGroup = await _historyService.CreateGroupAsync("导入测试分组", "desc");
        await _historyService.CreateAutoRuleAsync(new AutoRule
        {
            Name = "Custom Token Rule",
            ConditionType = AutoRuleConditionType.Regex,
            Pattern = "^TOK_\\d+$",
            TargetGroupId = customGroup.Id,
            TargetGroupName = customGroup.Name,
            IsEnabled = true,
            Priority = 5
        });

        var cfgPath = Path.Combine(_tempDir, "v2_with_rules.json");
        await vm.ExportConfigJsonAsync(cfgPath);

        // Delete the custom rule & group to simulate fresh machine import
        var existingRules = await _historyService.GetAutoRulesAsync();
        foreach (var r in existingRules) await _historyService.DeleteAutoRuleAsync(r.Id);
        await _historyService.DeleteGroupAsync(customGroup.Id);
        await vm.RefreshAutoRulesAsync();
        Assert.Empty(vm.AutoRules);

        await vm.ImportConfigJsonAsync(cfgPath);
        Assert.True(vm.HasPendingImportedAutoRules);
        Assert.Equal(4, vm.PendingImportedAutoRulesCount);

        await vm.ApplyImportedAutoRulesMergeCommand.ExecuteAsync(null);
        Assert.False(vm.HasPendingImportedAutoRules);
        Assert.Equal(4, vm.AutoRules.Count);
        Assert.Contains(vm.AvailableGroups, g => g.Name == "导入测试分组");
        Assert.Contains(vm.AutoRules, r => r.Name == "Custom Token Rule");

        // Null-safe NumericUpDown bindings accept null without throwing and preserve last valid int
        vm.PasteDelayMs = 120;
        vm.PasteDelayMsInput = null;
        Assert.Equal(120, vm.PasteDelayMs);
        vm.MaxHistoryItems = 2500;
        vm.MaxHistoryItemsInput = null;
        Assert.Equal(2500, vm.MaxHistoryItems);
        vm.LanSyncPort = 24000;
        vm.LanSyncPortInput = null;
        Assert.Equal(24000, vm.LanSyncPort);
    }

    // --- [TAB1-P1-1] & [TAB1-P1-2] Startup Sync & Auto-Rules Edge Cases ---

    [Fact]
    public async Task Tab1P1_1_StartupMinimizedSync_TaskManagerRepair_AndDisabledSync()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var startup = new RecordingStartupService(StartupRegistrationState.DisabledByTaskManager);
        using var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, startup, _storagePaths);

        Assert.True(vm.CanRepairStartupRegistration);
        Assert.Equal("一键恢复自启", vm.StartupRepairButtonLabel);

        vm.StartMinimizedToTray = false;
        startup.NextStateAfterSet = StartupRegistrationState.Enabled;
        vm.RepairStartupRegistrationCommand.Execute(null);
        Assert.True(startup.LastEnabled);
        Assert.False(startup.LastStartMinimized); // Must respect StartMinimizedToTray=false!
        Assert.Equal(StartupRegistrationState.Enabled, vm.StartupState);

        // Changing StartMinimizedToTray while LaunchAtStartup=true updates startup registration
        vm.StartMinimizedToTray = true;
        await vm.ApplyOnlyCommand.ExecuteAsync(null);
        Assert.True(startup.LastStartMinimized);

        // Disabled OS registry state must reflect LaunchAtStartup = false on load
        await _historyService.UpdateSettingsAsync(_historyService.CurrentSettings with { LaunchAtStartup = true });
        using var reloaded = new SettingsViewModel(
            _historyService, lanSync, _dataTransfer,
            new RecordingStartupService(StartupRegistrationState.Disabled),
            _storagePaths);
        Assert.False(reloaded.LaunchAtStartup);
    }

    [Fact]
    public async Task Tab1P1_2_SourceAppFormSpan_InlineGroupCreation_AndStrictUrlContains()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        using var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new RecordingStartupService(), _storagePaths);
        await vm.RefreshDynamicMetricsAsync();

        // SourceApp hides left filter column and spans target group across full 2 columns
        vm.SelectedAutoRuleConditionIndex = (int)AutoRuleConditionType.Regex;
        Assert.Equal(1, vm.AutoRuleTargetGroupColumn);
        Assert.Equal(1, vm.AutoRuleTargetGroupColumnSpan);

        vm.SelectedAutoRuleConditionIndex = (int)AutoRuleConditionType.SourceApp;
        Assert.Equal(0, vm.AutoRuleTargetGroupColumn);
        Assert.Equal(2, vm.AutoRuleTargetGroupColumnSpan);

        // Inline group creation when zero groups exist
        foreach (var g in (await _historyService.GetGroupsAsync()).ToArray())
        {
            await _historyService.DeleteGroupAsync(g.Id);
        }

        await vm.RefreshAutoRulesAsync();
        Assert.False(vm.HasAvailableGroups);

        vm.NewInlineAutoRuleGroupName = "零分组快速新建";
        await vm.CreateInlineAutoRuleGroupCommand.ExecuteAsync(null);
        Assert.True(vm.HasAvailableGroups);
        Assert.Equal("零分组快速新建", vm.SelectedAutoRuleTargetGroup?.Name);

        // UrlContains must NOT match plain chat text mentioning a domain without http(s)://
        var urlRule = new AutoRule
        {
            Id = 99,
            Name = "GitHub Links",
            ConditionType = AutoRuleConditionType.UrlContains,
            Pattern = "github.com",
            TargetGroupId = 7,
            IsEnabled = true,
            Priority = 1
        };

        var plainChat = new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "请把代码推送到 github.com 上" };
        Assert.Null(SemanticClassifier.MatchAutoRule([urlRule], plainChat, SemanticClipKind.Text));

        var actualUrl = new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "https://github.com/netclip/repo" };
        Assert.Equal(7L, SemanticClassifier.MatchAutoRule([urlRule], actualUrl, SemanticClipKind.Link));
    }

    // --- [TAB2-P1-1] & [TAB2-P1-2] Hotkey Search, Summary & Preset Sync ---

    [Fact]
    public async Task Tab2P1_HotkeySearchFiltersInWindowRows_AndPresetClearSyncSummary()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        using var vm = new SettingsViewModel(
            _historyService, lanSync, _dataTransfer, new RecordingStartupService(), _storagePaths,
            activeHotkeyConflictCount: 1, primaryHotkeyConflict: true);

        Assert.Equal("已被占用", vm.QuickPasteHotkeyStatusBadge);
        Assert.Equal("已注册", vm.WorkbenchHotkeyStatusBadge);

        // Search for in-window shortcut "合并粘贴"
        vm.HotkeySearchText = "合并粘贴";
        Assert.False(vm.ShowGlobalHotkeysSection);
        Assert.True(vm.ShowInWindowHotkeysSection);
        Assert.True(vm.ShowInWindowMergePasteRow);
        Assert.False(vm.ShowInWindowPinRow);
        Assert.False(vm.IsHotkeySearchEmpty);

        // Unmatched query displays empty state
        vm.HotkeySearchText = "不存在的快捷键XYZ";
        Assert.True(vm.IsHotkeySearchEmpty);
        vm.ClearHotkeySearchCommand.Execute(null);
        Assert.False(vm.IsHotkeySearchEmpty);

        // ClearHotkey updates summary count immediately
        vm.ClearHotkeyCommand.Execute("pause_capture");
        Assert.Equal("未绑定", vm.PauseCaptureHotkeyStatusBadge);
        Assert.Contains("全局 3/4", vm.HotkeyRegistrationSummary);

        // ApplyPreset("Ditto") resets in-window shortcuts and updates summary
        vm.InWindowMergePaste = "Ctrl + Shift + M";
        vm.SelectedHotkeyPresetIndex = 1; // Ditto
        Assert.Equal("Ctrl + M", vm.InWindowMergePaste);
        Assert.Contains("全局 4/4", vm.HotkeyRegistrationSummary);
    }

    // --- [TAB3-P1-1], [TAB3-P1-2], [TAB3-P1-3] Process Normalization, URL Privacy Guard & Cascading Disable ---

    [Fact]
    public async Task Tab3P1_ProcessExeNormalization_UrlCachePrivacyGuard_AndCascadingDisable()
    {
        // 1. ProcessNameNormalizer deduplicates putty vs putty.exe
        var sanitized = AppSettingsSanitizer.Sanitize(new AppSettings
        {
            IgnoredApps = ["1Password.exe", "1Password", "KeePassXC.exe"],
            CustomPasteRules =
            [
                new AppPasteRule("putty", PasteShortcutStyle.ShiftInsert),
                new AppPasteRule("putty.exe", PasteShortcutStyle.CtrlShiftV)
            ]
        });
        Assert.Equal(2, sanitized.IgnoredApps.Count);
        var puttyRule = Assert.Single(sanitized.CustomPasteRules);
        Assert.Equal("putty", puttyRule.ProcessName);
        Assert.Equal(PasteShortcutStyle.CtrlShiftV, puttyRule.Shortcut);
        Assert.Equal(PasteShortcutStyle.CtrlShiftV, sanitized.ResolvePasteShortcut("putty.exe"));

        // 2. SettingsViewModel AddCustomPasteRule replaces putty when user types putty.exe
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var spyUrlPreview = new SpyUrlPreviewService();
        using var vm = new SettingsViewModel(
            _historyService, lanSync, _dataTransfer, new RecordingStartupService(), _storagePaths,
            urlPreviewService: spyUrlPreview);

        vm.NewPasteRuleProcessName = "putty.exe";
        vm.SelectedPasteRuleShortcutIndex = (int)PasteShortcutStyle.CtrlShiftV;
        vm.AddCustomPasteRuleCommand.Execute(null);
        Assert.Single(vm.CustomPasteRules, r => ProcessNameNormalizer.AreEquivalent(r.ProcessName, "putty"));
        Assert.Equal(PasteShortcutStyle.CtrlShiftV, vm.CustomPasteRules.First(r => r.ProcessName == "putty").Shortcut);

        // 3. Changing URL privacy rules invalidates L1 memory cache on save
        vm.NewIgnoredPreviewDomainText = "corp.example.com";
        vm.AddIgnoredPreviewDomainCommand.Execute(null);
        await vm.ApplyOnlyCommand.ExecuteAsync(null);
        Assert.Equal(1, spyUrlPreview.InvalidateMemoryCacheCount);

        // 4. Cascading disable states
        vm.SelectedUrlPreviewFetchModeIndex = (int)UrlPreviewFetchMode.Disabled;
        Assert.False(vm.IsUrlRemotePreviewEnabled);
        Assert.True(vm.IsUrlPreviewDisabled);
        Assert.Equal(0.55, vm.UrlPreviewSubOptionsOpacity);

        vm.AutoPasteOnSelect = false;
        Assert.Equal(0.55, vm.AutoPasteSubOptionsOpacity);
    }

    // --- [TAB4-P1-1] & [TAB4-P1-2] Pairing Draft Defaults & LAN Sub-Option Cascade ---

    [Fact]
    public async Task Tab4P1_PairingDefaultsUseUnsavedDraft_AndLanSubOptionsCascade()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        using var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new RecordingStartupService(), _storagePaths);

        var draftKey = LanCryptoHelper.GenerateRandomSharedKey();
        vm.LanSyncEnabled = true;
        vm.LanSyncPort = 24567;
        vm.LanSharedKey = draftKey;

        var defaults = vm.GetLanPairingDefaults();
        Assert.Equal(draftKey, defaults.SharedKey);
        Assert.Equal(24567, defaults.Port);
        Assert.True(defaults.HasUnsavedLanChanges);

        Assert.True(vm.IsLanAutoBroadcastSubOptionsEnabled);
        vm.LanAutoBroadcastEnabled = false;
        Assert.False(vm.IsLanAutoBroadcastSubOptionsEnabled);
        Assert.Equal(0.55, vm.LanAutoBroadcastSubOptionsOpacity);

        vm.LanSyncEnabled = false;
        Assert.Equal(0.55, vm.LanSubOptionsOpacity);
    }

    // --- [TAB5-P1-1], [TAB5-P1-2], [TAB5-P1-3] Accent Sync, Effective Opacity, Custom Font & LaTeX Cascade ---

    [Fact]
    public async Task Tab5P1_CustomAccentDisablesSystemSync_InvalidHexBlocksSave_SolidOpacity100_AndCustomFontPreserved()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        using var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new RecordingStartupService(), _storagePaths);

        // 1. ApplyCustomAccentColor must turn off SyncWindowsAccentColor
        vm.SyncWindowsAccentColor = true;
        vm.AccentColorHex = "#FF5500";
        vm.ApplyCustomAccentColorCommand.Execute(null);
        Assert.False(vm.SyncWindowsAccentColor);
        Assert.Equal("#FF5500", vm.AccentColorHex);
        Assert.Equal(SettingsStatusSeverity.Success, vm.StatusSeverity);

        // 2. Invalid HEX blocks SaveAndApply (never silently falls back to #900708)
        vm.SelectTabCommand.Execute("general");
        vm.AccentColorHex = "#12345";
        Assert.True(vm.IsAccentHexInvalid);
        await vm.ApplyOnlyCommand.ExecuteAsync(null);
        Assert.Equal("appearance", vm.ActiveTab);
        Assert.Equal(SettingsStatusSeverity.Error, vm.StatusSeverity);

        // 3. Solid mode displays 100% effective opacity regardless of slider value
        vm.WindowOpacityPercent = 78;
        vm.WindowMaterialIndex = 1; // Acrylic
        Assert.Equal("78%", vm.EffectiveOpacityDisplay);
        vm.WindowMaterialIndex = 2; // Solid
        Assert.Equal("100%", vm.EffectiveOpacityDisplay);

        // 4. Non-preset imported font is added to options & resolved dynamically
        vm.LoadFromSettings(new AppSettings { UiFontFamily = "MiSans", MonoFontFamily = "Fira Code" });
        Assert.Contains("MiSans", vm.UiFontOptions);
        Assert.Contains("Fira Code", vm.MonoFontOptions);
        Assert.Contains("MiSans", ThemeAppearanceService.ResolveUiFontFamily("MiSans").Name);

        // 5. LaTeX toggle dims sub-options
        vm.EnableLatexPreview = false;
        Assert.Equal(0.55, vm.LatexSubOptionsOpacity);
    }

    // --- [TAB6-P1-1], [TAB6-P1-2], [TAB6-P1-3] Storage Migration, Logging Override/Auto-Revert & Quota KPI ---

    [Fact]
    public async Task Tab6P1_PortableModeDisablesMigration_LoggingOverrideAndAutoRevertPersist_AndQuotaTightenRefreshesKpi()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);

        // 1. Portable mode disables migration upfront
        var portablePaths = new ResolvedStoragePaths(true, _tempDir, _storagePaths.DatabasePath, _storagePaths.ImagesDirectory, _storagePaths.LogsDirectory, null);
        using var portableVm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new RecordingStartupService(), portablePaths);
        Assert.True(portableVm.IsPortableMode);
        Assert.False(portableVm.CanMigrateDatabasePath);

        // 2. Logging CLI override visibility + 30-min auto-revert persistence to SQLite + LogRetentionDays pruning
        var stubLogging = new StubLoggingControlService
        {
            IsLevelOverriddenByStartup = true,
            EffectiveLevel = AppLogLevelOption.Debug,
            EffectiveLevelSource = LogLevelSource.CommandLine
        };
        using var logVm = new SettingsViewModel(
            _historyService, lanSync, _dataTransfer, new RecordingStartupService(), _storagePaths,
            loggingControl: stubLogging);
        Assert.False(logVm.IsLogLevelSelectorEnabled);
        Assert.Contains("CLI 覆盖", logVm.EffectiveLogStatusBadge);

        // Simulate 30-min auto-revert event
        await _historyService.UpdateSettingsAsync(_historyService.CurrentSettings with { LogLevel = AppLogLevelOption.Debug });
        stubLogging.IsLevelOverriddenByStartup = false;
        stubLogging.EffectiveLevel = AppLogLevelOption.Information;
        stubLogging.EffectiveLevelSource = LogLevelSource.AutoReverted;
        stubLogging.RaiseStateChanged();

        Assert.Equal((int)AppLogLevelOption.Information, logVm.SelectedLogLevelIndex);
        var persistedRevert = await NetClip.App.App.PersistAutoRevertedLogLevelIfNeededAsync(stubLogging, _historyService);
        Assert.True(persistedRevert);
        Assert.Equal(AppLogLevelOption.Information, (await _settingsRepo.LoadAsync()).LogLevel);

        // 3. Quota tightening warning & immediate KPI refresh after ApplyOnly
        for (var i = 0; i < 25; i++)
        {
            await _historyService.CreateManualTextClipAsync($"clip-item-{i}");
        }

        await logVm.RefreshDynamicMetricsAsync();
        Assert.Contains("25", logVm.DatabaseCountSubtitle);

        logVm.MaxHistoryItems = 20;
        logVm.LogRetentionDays = 7;
        Assert.True(logVm.IsQuotaTightenedWarningVisible);

        await logVm.ApplyOnlyCommand.ExecuteAsync(null);
        Assert.False(logVm.IsQuotaTightenedWarningVisible);
        Assert.Contains("20", logVm.DatabaseCountSubtitle);
        Assert.Equal(7, stubLogging.LastPrunedRetentionDays);
        Assert.Equal(7, (await _settingsRepo.LoadAsync()).LogRetentionDays);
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

    private sealed class RecordingStartupService(StartupRegistrationState initial = StartupRegistrationState.Disabled) : IStartupRegistrationService
    {
        private StartupRegistrationState _state = initial;
        public StartupRegistrationState? NextStateAfterSet { get; set; }
        public bool LastEnabled { get; private set; }
        public bool LastStartMinimized { get; private set; }

        public bool SetLaunchAtStartup(bool enabled, string? executablePath = null)
            => SetLaunchAtStartup(enabled, startMinimized: false, executablePath);

        public bool SetLaunchAtStartup(bool enabled, bool startMinimized, string? executablePath = null)
        {
            LastEnabled = enabled;
            LastStartMinimized = startMinimized;
            if (NextStateAfterSet.HasValue) _state = NextStateAfterSet.Value;
            return true;
        }

        public StartupRegistrationState GetStartupState(string? executablePath = null) => _state;
    }

    private sealed class SpyUrlPreviewService : IUrlPreviewService
    {
        public int InvalidateMemoryCacheCount { get; private set; }
        public Task<UrlPreviewRecord> GetPreviewAsync(string rawUrl, bool allowSensitiveOverride = false, CancellationToken ct = default)
            => NullUrlPreviewService.Instance.GetPreviewAsync(rawUrl, allowSensitiveOverride, ct);
        public Task<UrlPreviewRecord> RefreshPreviewAsync(string rawUrl, bool allowSensitiveOverride = false, CancellationToken ct = default)
            => NullUrlPreviewService.Instance.RefreshPreviewAsync(rawUrl, allowSensitiveOverride, ct);
        public UrlPreviewRecord? TryGetMemoryCached(string rawUrl) => null;
        public string? ResolveAssetFullPath(string? relativeFileName) => null;
        public Task<UrlPreviewCacheStats> GetCacheStatsAsync(CancellationToken ct = default) => Task.FromResult(new UrlPreviewCacheStats(0, 0));
        public Task ClearCacheAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task PruneCacheAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void InvalidateMemoryCache() => InvalidateMemoryCacheCount++;
    }

    private sealed class StubLoggingControlService : ILoggingControlService
    {
        public string LogsDirectory => string.Empty;
        public AppLogLevelOption EffectiveLevel { get; set; } = AppLogLevelOption.Information;
        public LogLevelSource EffectiveLevelSource { get; set; } = LogLevelSource.Settings;
        public bool IsLevelOverriddenByStartup { get; set; }
        public bool StructuredJsonLogEnabled { get; set; }
        public DateTimeOffset? DebugAutoRevertAtUtc { get; set; }
        public long DroppedEventCount => 0;
        public int LastPrunedRetentionDays { get; private set; }

        public event EventHandler? LoggingStateChanged;
        public void RaiseStateChanged() => LoggingStateChanged?.Invoke(this, EventArgs.Empty);
        public void SetMinimumLevel(AppLogLevelOption level, bool autoRevertAfter30Min = false) => EffectiveLevel = level;
        public void ApplySettings(AppLogLevelOption configuredLevel, bool autoRevertDebugAfter30Min, bool enableStructuredJsonLog)
        {
            if (!IsLevelOverriddenByStartup) EffectiveLevel = configuredLevel;
            StructuredJsonLogEnabled = enableStructuredJsonLog;
        }
        public LogStorageSummary GetLogStorageSummary() => new(string.Empty, 0, 0);
        public int CleanupHistoricalLogs() => 0;
        public int PruneExpiredLogs(int retentionDays) { LastPrunedRetentionDays = retentionDays; return 0; }
        public void Flush() { }
    }
}
