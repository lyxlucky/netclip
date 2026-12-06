using System.Xml.Linq;
using Avalonia;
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
public sealed class SettingsAppearanceAndStorageTabTests : IAsyncLifetime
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

    public SettingsAppearanceAndStorageTabTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipAppearStorageTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "appear_storage.db");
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
    public async Task Tab5P2_1_LiveMicroPreviews_StepperBoundaryDisables_AndDeadPropertiesRemoved()
    {
        // Dead properties must not exist on SettingsViewModel anymore
        Assert.Null(typeof(SettingsViewModel).GetProperty("TrayBadgeAndSoundEnabled"));
        Assert.Null(typeof(SettingsViewModel).GetProperty("AutoCompressLargeImages"));

        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        using var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);

        // List font size stepper boundary checks (10..24)
        vm.ListFontSize = 10;
        Assert.False(vm.CanDecreaseListFontSize);
        Assert.True(vm.CanIncreaseListFontSize);
        Assert.Equal(10, vm.PreviewListFontSize);
        Assert.Equal(10, vm.PreviewSubFontSize);

        vm.ListFontSize = 24;
        Assert.True(vm.CanDecreaseListFontSize);
        Assert.False(vm.CanIncreaseListFontSize);
        Assert.Equal(24, vm.PreviewListFontSize);
        Assert.Equal(23, vm.PreviewSubFontSize);

        // Density micro-preview reacts live
        vm.SetRowDensityCommand.Execute("compact");
        Assert.Equal("紧凑", vm.PreviewDensityLabel);
        Assert.Equal(new Thickness(10, 4), vm.PreviewRowPadding);

        vm.SetRowDensityCommand.Execute("comfortable");
        Assert.Equal("宽松", vm.PreviewDensityLabel);
        Assert.Equal(new Thickness(10, 11), vm.PreviewRowPadding);

        // LaTeX stepper boundary checks (12..36) & live formula preview bindings
        vm.LatexDefaultFontSize = 12;
        Assert.False(vm.CanDecreaseLatexFontSize);
        Assert.True(vm.CanIncreaseLatexFontSize);
        Assert.Equal(12, vm.PreviewLatexFontSize);

        vm.LatexDefaultFontSize = 36;
        Assert.True(vm.CanDecreaseLatexFontSize);
        Assert.False(vm.CanIncreaseLatexFontSize);

        Assert.Equal(LatexBackgroundMode.ThemeSurface, vm.PreviewLatexBackgroundMode);
        vm.LatexExportTransparentBackground = true;
        Assert.Equal(LatexBackgroundMode.Transparent, vm.PreviewLatexBackgroundMode);
        Assert.False(string.IsNullOrWhiteSpace(vm.SampleLatexFormula));
        Assert.NotNull(vm.PreviewLatexRenderCache);
    }

    [Fact]
    public async Task Tab6P2_1_MaintenanceConcurrencyLock_AndBalancedFourKpiMetrics()
    {
        var exportStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseExport = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockingTransfer = new BlockingDataTransferService(exportStarted, releaseExport);
        var stubUrlPreview = new StubUrlPreviewService(new UrlPreviewCacheStats(EntryCount: 14, TotalBytes: 2048 * 1024));

        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        using var vm = new SettingsViewModel(
            _historyService, lanSync, blockingTransfer, new StubStartupService(), _storagePaths,
            urlPreviewService: stubUrlPreview);

        // Balanced 4-column KPI metrics include independent URL preview cache card values
        await vm.RefreshStorageKpiMetricsAsync();
        Assert.Equal("2.00 MB", vm.UrlPreviewCacheSizeDisplay);
        Assert.Equal("14 条网页预览缓存", vm.UrlPreviewCacheCountSubtitle);

        // Start blocking backup export -> IsMaintenanceBusy locks out concurrent heavy ops
        var exportTask = vm.ExportBackupNcbakAsync(Path.Combine(_tempDir, "out.ncbak"));
        await exportStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(vm.IsMaintenanceBusy);
        Assert.False(vm.IsNotMaintenanceBusy);
        Assert.False(vm.CanMigrateDatabasePath);
        Assert.False(string.IsNullOrWhiteSpace(vm.MaintenanceBusyMessage));

        // Overlapping export/restore must be ignored while busy
        await vm.ExportBackupNcbakAsync(Path.Combine(_tempDir, "out2.ncbak"));
        Assert.Equal(1, blockingTransfer.ExportZipCallCount);

        // Release export -> busy state cleanly resets
        releaseExport.SetResult(42);
        await exportTask;
        Assert.False(vm.IsMaintenanceBusy);
        Assert.True(vm.IsNotMaintenanceBusy);
        Assert.True(vm.CanMigrateDatabasePath);
        Assert.Equal(string.Empty, vm.MaintenanceBusyMessage);
    }

    [Fact]
    public async Task Tab6_CustomDatabasePath_ResolverValidation_SwitchWithoutOverwrite_AndCustomFilenameMigration()
    {
        var stdDir = Path.Combine(_tempDir, "isolated_std");
        Directory.CreateDirectory(stdDir);

        // 1. Parsing: directory, custom .db/.sqlite, quoted Explorer copy, and env var preservation
        Assert.True(StoragePathResolver.TryResolveCustomDatabaseTarget(Path.Combine(_tempDir, "dir_only"), out var dirTarget, out _));
        Assert.Equal(Path.Combine(_tempDir, "dir_only", "netclip.db"), dirTarget!.DatabasePath);
        Assert.False(dirTarget.IsExplicitFilePath);

        var quotedPath = $"\"{Path.Combine(_tempDir, "quoted_dir", "my_clips.sqlite")}\"";
        Assert.True(StoragePathResolver.TryResolveCustomDatabaseTarget(quotedPath, out var fileTarget, out _));
        Assert.Equal(Path.Combine(_tempDir, "quoted_dir", "my_clips.sqlite"), fileTarget!.DatabasePath);
        Assert.True(fileTarget.IsExplicitFilePath);

        var envTemplate = Path.Combine("%TEMP%", "NetClipCustomEnv_" + Guid.NewGuid().ToString("N"), "env_custom.db");
        Assert.True(StoragePathResolver.TryResolveCustomDatabaseTarget(envTemplate, out var envTarget, out _));
        Assert.True(envTarget!.UsesEnvironmentVariables);
        Assert.Equal(envTemplate, envTarget.ConfiguredPointerValue);
        Assert.DoesNotContain("%TEMP%", envTarget.DatabasePath, StringComparison.OrdinalIgnoreCase);

        // 2. Reject invalid inputs: relative path, invalid chars, empty stem, non-db existing file
        Assert.False(StoragePathResolver.TryResolveCustomDatabaseTarget("relative\\my.db", out _, out _));
        Assert.False(StoragePathResolver.TryResolveCustomDatabaseTarget("C:\\bad|path\\x.db", out _, out _));
        Assert.False(StoragePathResolver.TryResolveCustomDatabaseTarget(Path.Combine(_tempDir, ".db"), out _, out _));

        var txtFile = Path.Combine(_tempDir, "not_a_db.txt");
        await File.WriteAllTextAsync(txtFile, "plain text");
        Assert.False(StoragePathResolver.TryResolveCustomDatabaseTarget(txtFile, out _, out _));

        // 3. Reject corrupt/non-SQLite .db file on switch-only
        var corruptDb = Path.Combine(_tempDir, "corrupt.db");
        await File.WriteAllTextAsync(corruptDb, "NOT A VALID SQLITE DATABASE FILE HEADER");
        var currentPaths = new ResolvedStoragePaths(
            false, _tempDir, _factory.DatabasePath, _imageStorage.ImagesDirectory,
            Path.Combine(_tempDir, "logs"), null, StoragePointerDirectory: stdDir);

        var corruptSwitch = await StoragePathResolver.ConfigureCustomDatabasePathAsync(currentPaths, corruptDb, stdDir);
        Assert.False(corruptSwitch.Succeeded);
        Assert.Contains("SQLite", corruptSwitch.Message);

        // 4. Switch to an existing valid SQLite DB preserves existing content untouched
        var existingDir = Path.Combine(_tempDir, "existing_custom");
        var existingDbPath = Path.Combine(existingDir, "team_shared.db");
        var existingFactory = new SqliteConnectionFactory(existingDbPath, pooling: false);
        var existingRepo = new SqliteClipboardRepository(existingFactory);
        await existingRepo.InitializeAsync();
        await existingRepo.UpsertAsync(new ClipboardEntry
        {
            ContentType = ClipboardContentType.Text,
            ContentHash = ContentHashHelper.ComputeTextHash("Existing Custom Entry"),
            TextContent = "Existing Custom Entry",
            PreviewText = "Existing Custom Entry",
            ByteSize = 21,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            LastUsedAtUtc = DateTimeOffset.UtcNow
        });

        var switchRes = await StoragePathResolver.ConfigureCustomDatabasePathAsync(currentPaths, existingDbPath, stdDir);
        Assert.True(switchRes.Succeeded, switchRes.Message);
        Assert.True(switchRes.ExistingDatabaseDetected);
        Assert.True(switchRes.RequiresRestart);
        Assert.Equal(existingDbPath, switchRes.TargetDatabasePath);

        // Existing DB entries must still be intact (never overwritten by switch-only)
        var existingEntries = await existingRepo.QueryAsync(new ClipboardQuery { Limit = 10 });
        Assert.Contains(existingEntries, e => e.TextContent == "Existing Custom Entry");

        // Resolve() now resolves to the custom .db file
        var resolvedCustom = StoragePathResolver.Resolve(appBaseDirectory: _tempDir, defaultDataDirectory: stdDir);
        Assert.Equal(existingDbPath, resolvedCustom.DatabasePath);
        Assert.Equal(Path.Combine(existingDir, "images"), resolvedCustom.ImagesDirectory);

        // 5. Migrate current DB to a custom .sqlite filename (and verify stale WAL sidecar cleanup)
        await _historyService.CreateManualTextClipAsync("Migrated Custom Entry");
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4 };
        var imgHash = ContentHashHelper.ComputeImageHash(png);
        await _imageStorage.SavePngAsync(imgHash, png);

        var migratedCustomFile = Path.Combine(_tempDir, "migrated_custom", "work_clips.sqlite");
        Directory.CreateDirectory(Path.GetDirectoryName(migratedCustomFile)!);
        var staleWal = migratedCustomFile + "-wal";
        await File.WriteAllBytesAsync(staleWal, [1, 2, 3, 4]);

        var migRes = await StoragePathResolver.MigrateStorageDataAsync(currentPaths, migratedCustomFile, stdDir);
        Assert.True(migRes.Succeeded, migRes.Message);
        Assert.Equal(migratedCustomFile, migRes.TargetDatabasePath);
        Assert.Equal(1, migRes.CopiedImagesCount);
        Assert.True(File.Exists(migratedCustomFile));
        Assert.False(File.Exists(staleWal));
        Assert.True(File.Exists(Path.Combine(_tempDir, "migrated_custom", "images", $"{imgHash}.png")));

        var migratedRepo = new SqliteClipboardRepository(new SqliteConnectionFactory(migratedCustomFile, pooling: false));
        var migratedItems = await migratedRepo.QueryAsync(new ClipboardQuery { Limit = 10 });
        Assert.Contains(migratedItems, e => e.TextContent == "Migrated Custom Entry");

        // 6. Migrate to a renamed .db inside the SAME directory succeeds without image self-copy failure
        var renamedSameDir = Path.Combine(_tempDir, "renamed_local.db");
        var sameDirMig = await StoragePathResolver.MigrateStorageDataAsync(currentPaths, renamedSameDir, stdDir);
        Assert.True(sameDirMig.Succeeded, sameDirMig.Message);
        Assert.Equal(0, sameDirMig.CopiedImagesCount);
        Assert.True(File.Exists(renamedSameDir));
    }

    [Fact]
    public async Task Tab6_SettingsViewModel_CustomDbPathFlow_OverwriteConfirm_SaveValidation_AndPendingRestore()
    {
        var stdDir = Path.Combine(_tempDir, "vm_std");
        Directory.CreateDirectory(stdDir);
        var defaultDbPath = Path.Combine(stdDir, "netclip.db");

        // Create a real DB at the isolated default location so _storagePaths represents default mode
        var defaultFactory = new SqliteConnectionFactory(defaultDbPath, pooling: false);
        var defaultRepo = new SqliteClipboardRepository(defaultFactory);
        var defaultSettingsRepo = new SqliteSettingsRepository(defaultFactory);
        var defaultPeerRepo = new SqliteLanPeerRepository(defaultFactory);
        var defaultImg = new LocalImageStorageService(Path.Combine(stdDir, "images"));
        using var defaultHistory = new ClipboardHistoryService(
            defaultRepo, defaultSettingsRepo, defaultImg, new StubGateway(), new StubForegroundService());
        await defaultHistory.InitializeAsync();
        await defaultHistory.CreateManualTextClipAsync("Default Mode Entry");
        var defaultTransfer = new DataTransferService(defaultRepo, defaultImg);

        var activeDefaultPaths = StoragePathResolver.Resolve(appBaseDirectory: _tempDir, defaultDataDirectory: stdDir);
        Assert.Equal(defaultDbPath, activeDefaultPaths.DatabasePath);

        await using var lanSync = new LanSyncService(defaultPeerRepo, defaultHistory, defaultImg);
        using var vm = new SettingsViewModel(
            defaultHistory, lanSync, defaultTransfer, new StubStartupService(), activeDefaultPaths);

        Assert.True(vm.CanEditDatabasePath);
        Assert.True(vm.IsUsingDefaultDatabasePath);
        Assert.False(vm.IsUsingCustomDatabasePath);
        Assert.False(vm.CanResetDatabasePathToDefault);
        Assert.False(vm.HasDatabasePathInputChanges);
        Assert.False(vm.CanApplyCustomDatabasePath);
        Assert.Equal("迁移路径...", vm.MigrateDatabaseButtonLabel);

        // 1. Invalid custom path sets inline error and blocks SaveAndApply (navigates to storage tab)
        var closed = false;
        vm.RequestClose += (_, _) => closed = true;
        vm.SelectTabCommand.Execute("general");
        vm.DatabaseFilePath = "relative\\bad.db";
        Assert.True(vm.HasDatabasePathInputChanges);
        Assert.True(vm.IsDatabasePathInvalid);
        Assert.False(vm.CanApplyCustomDatabasePath);
        Assert.True(vm.HasUnsavedChanges);

        await vm.SaveAndApplyCommand.ExecuteAsync(null);
        Assert.False(closed);
        Assert.Equal("storage", vm.ActiveTab);
        Assert.Equal(SettingsStatusSeverity.Error, vm.StatusSeverity);

        // 2. Revert input clears dirty state & error
        vm.RevertDatabasePathInputCommand.Execute(null);
        Assert.Equal(defaultDbPath, vm.DatabaseFilePath);
        Assert.False(vm.HasDatabasePathInputChanges);
        Assert.False(vm.IsDatabasePathInvalid);
        Assert.False(vm.HasUnsavedChanges);

        // 3. Valid custom DB path applied via Save/Apply persists to storage.json & enables pending banner
        var customDbViaApply = Path.Combine(_tempDir, "custom_via_apply", "my_custom.db");
        vm.SetCustomDatabasePathDraft(customDbViaApply);
        Assert.True(vm.HasDatabasePathInputChanges);
        Assert.True(vm.CanApplyCustomDatabasePath);
        Assert.Equal("迁移数据并切换", vm.MigrateDatabaseButtonLabel);

        await vm.ApplyOnlyCommand.ExecuteAsync(null);
        Assert.False(vm.HasDatabasePathInputChanges);
        Assert.False(vm.HasUnsavedChanges);
        Assert.True(vm.HasPendingDatabasePathChange);
        Assert.Equal(customDbViaApply, vm.PendingDatabaseFilePath);
        Assert.True(vm.CanResetDatabasePathToDefault);
        Assert.True(vm.IsUsingCustomDatabasePath);

        // 4. Reopening a fresh SettingsViewModel restores pending DB path change from storage.json
        using var reopenedVm = new SettingsViewModel(
            defaultHistory, lanSync, defaultTransfer, new StubStartupService(), activeDefaultPaths);
        Assert.True(reopenedVm.HasPendingDatabasePathChange);
        Assert.Equal(customDbViaApply, reopenedVm.PendingDatabaseFilePath);
        Assert.Equal(customDbViaApply, reopenedVm.DatabaseFilePath);
        Assert.True(reopenedVm.CanResetDatabasePathToDefault);

        // 5. Resetting back to default when running on default cancels pending restart cleanly
        reopenedVm.ResetDatabasePathToDefaultCommand.Execute(null);
        Assert.False(reopenedVm.HasPendingDatabasePathChange);
        Assert.Equal(defaultDbPath, reopenedVm.DatabaseFilePath);
        Assert.False(reopenedVm.CanResetDatabasePathToDefault);
        Assert.Null(StoragePathResolver.ReadConfiguredCustomDatabasePath(stdDir));

        // 6. RequestMigrateCustomDatabasePathAsync onto an EXISTING DB requires inline overwrite confirm & supports Esc cancel
        var existingTargetDb = Path.Combine(_tempDir, "existing_target", "other.db");
        var otherFactory = new SqliteConnectionFactory(existingTargetDb, pooling: false);
        var otherRepo = new SqliteClipboardRepository(otherFactory);
        await otherRepo.InitializeAsync();
        await otherRepo.UpsertAsync(new ClipboardEntry
        {
            ContentType = ClipboardContentType.Text,
            ContentHash = ContentHashHelper.ComputeTextHash("Old Data Before Overwrite"),
            TextContent = "Old Data Before Overwrite",
            PreviewText = "Old Data Before Overwrite",
            ByteSize = 25,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            LastUsedAtUtc = DateTimeOffset.UtcNow
        });

        reopenedVm.DatabaseFilePath = existingTargetDb;
        await reopenedVm.RequestMigrateCustomDatabasePathAsync();
        Assert.True(reopenedVm.IsConfirmingOverwriteMigrateDb);
        Assert.False(reopenedVm.HasPendingDatabasePathChange); // Not overwritten yet!

        // Esc unwinds overwrite confirmation without migrating
        Assert.True(reopenedVm.TryDismissTopTransientOverlay());
        Assert.False(reopenedVm.IsConfirmingOverwriteMigrateDb);

        // Trigger again & confirm -> migrates and overwrites target DB with defaultHistory content
        await reopenedVm.RequestMigrateCustomDatabasePathAsync();
        Assert.True(reopenedVm.IsConfirmingOverwriteMigrateDb);
        await reopenedVm.ConfirmOverwriteMigrateDbCommand.ExecuteAsync(null);
        Assert.False(reopenedVm.IsConfirmingOverwriteMigrateDb);
        Assert.True(reopenedVm.HasPendingDatabasePathChange);
        Assert.Equal(existingTargetDb, reopenedVm.PendingDatabaseFilePath);

        var afterOverwrite = await otherRepo.QueryAsync(new ClipboardQuery { Limit = 10 });
        Assert.Contains(afterOverwrite, e => e.TextContent == "Default Mode Entry");
        Assert.DoesNotContain(afterOverwrite, e => e.TextContent == "Old Data Before Overwrite");

        // 7. Portable mode locks all custom DB path controls
        var portablePaths = new ResolvedStoragePaths(
            true, _tempDir, defaultDbPath, Path.Combine(_tempDir, "images"),
            Path.Combine(_tempDir, "logs"), null, StoragePointerDirectory: stdDir);
        using var portableVm = new SettingsViewModel(
            defaultHistory, lanSync, defaultTransfer, new StubStartupService(), portablePaths);
        Assert.False(portableVm.CanEditDatabasePath);
        Assert.False(portableVm.CanApplyCustomDatabasePath);
        Assert.False(portableVm.CanMigrateDatabasePath);
        Assert.False(portableVm.CanResetDatabasePathToDefault);
    }

    [Fact]
    public void StageS3_AllSixModularTabViews_PassWcagAccessibility_Wrapping_ComboBoxStyle_AndLazyHostAudit()
    {
        var repoRoot = LocateRepoRoot();
        var viewsDir = Path.Combine(repoRoot, "src", "NetClip.App", "Views");
        var settingsTabsDir = Path.Combine(viewsDir, "Settings");
        var stylesPath = Path.Combine(repoRoot, "src", "NetClip.App", "Styles", "Controls.axaml");

        // 1. Verify Controls.axaml defines global BodySm wrapping and full-row SettingToggleRow styles
        var stylesText = File.ReadAllText(stylesPath);
        Assert.Contains("Border.SectionCard TextBlock.BodySm", stylesText);
        Assert.Contains("Border.SettingToggleRow", stylesText);

        // 2. Verify SettingsWindow.axaml is now a slim modular shell using lazy ActiveTabHost
        var shellDoc = XDocument.Load(Path.Combine(viewsDir, "SettingsWindow.axaml"));
        var contentControls = shellDoc.Descendants().Where(e => e.Name.LocalName == "ContentControl").ToList();
        Assert.Contains(contentControls, c => c.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "ActiveTabHost"));

        // 3. Audit all 6 modular Tab AXAML files
        string[] tabFiles =
        [
            "SettingsGeneralTabView.axaml",
            "SettingsHotkeysTabView.axaml",
            "SettingsPrivacyTabView.axaml",
            "SettingsLanSyncTabView.axaml",
            "SettingsAppearanceTabView.axaml",
            "SettingsStorageTabView.axaml"
        ];

        string[] interactiveFormControlNames = ["TextBox", "ComboBox", "ToggleSwitch", "NumericUpDown", "Slider", "CheckBox"];
        var missingA11y = new List<string>();
        var missingFluentCombo = new List<string>();

        foreach (var fileName in tabFiles)
        {
            var fullPath = Path.Combine(settingsTabsDir, fileName);
            Assert.True(File.Exists(fullPath), $"Missing modular tab view: {fileName}");
            var doc = XDocument.Load(fullPath);

            // 100% WCAG AutomationProperties.Name coverage on all form controls
            foreach (var elem in doc.Descendants().Where(e => interactiveFormControlNames.Contains(e.Name.LocalName)))
            {
                var autoName = elem.Attributes().FirstOrDefault(a => a.Name.LocalName == "AutomationProperties.Name")?.Value;
                if (string.IsNullOrWhiteSpace(autoName))
                {
                    missingA11y.Add($"{fileName}: <{elem.Name.LocalName}>");
                }
            }

            // 100% FluentCombo class coverage on all ComboBoxes
            foreach (var combo in doc.Descendants().Where(e => e.Name.LocalName == "ComboBox"))
            {
                var classes = combo.Attribute("Classes")?.Value ?? string.Empty;
                if (!classes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("FluentCombo"))
                {
                    missingFluentCombo.Add($"{fileName}: ComboBox missing FluentCombo");
                }
            }
        }

        Assert.Empty(missingA11y);
        Assert.Empty(missingFluentCombo);

        // 4. Spot-check Tab-specific P2 UX upgrades in XAML
        var tab1Text = File.ReadAllText(Path.Combine(settingsTabsDir, "SettingsGeneralTabView.axaml"));
        Assert.Contains("IconArrowUpward", tab1Text);
        Assert.Contains("IconArrowDownward", tab1Text);
        Assert.Contains("ResetGlobalHotkeysOnlyCommand", tab1Text);

        var tab2Text = File.ReadAllText(Path.Combine(settingsTabsDir, "SettingsHotkeysTabView.axaml"));
        Assert.Contains("ResetSingleHotkeyCommand", tab2Text);

        var tab3Text = File.ReadAllText(Path.Combine(settingsTabsDir, "SettingsPrivacyTabView.axaml"));
        Assert.Contains("OnIgnoredAppInputKeyDown", tab3Text);
        Assert.Contains("OnPasteRuleProcessInputKeyDown", tab3Text);
        Assert.Contains("OnIgnoredDomainInputKeyDown", tab3Text);
        Assert.Contains("RecentSourceApps", tab3Text);
        Assert.Contains("RestoreDefaultIgnoredAppsCommand", tab3Text);
        Assert.Contains("RestoreDefaultCustomPasteRulesCommand", tab3Text);
        Assert.DoesNotContain("Width=\"20\" Height=\"20\"", tab3Text);

        var tab4Text = File.ReadAllText(Path.Combine(settingsTabsDir, "SettingsLanSyncTabView.axaml"));
        Assert.Contains("ProbeLanPeersButtonLabel", tab4Text);
        Assert.Contains("CopyLanTransferLogsCommand", tab4Text);
        Assert.Contains("ClearLanTransferLogsViewCommand", tab4Text);

        var tab5Text = File.ReadAllText(Path.Combine(settingsTabsDir, "SettingsAppearanceTabView.axaml"));
        Assert.Contains("LatexFormulaView", tab5Text);
        Assert.Contains("PreviewUiFontFamily", tab5Text);
        Assert.Contains("CanDecreaseLatexFontSize", tab5Text);
        Assert.Contains("CanIncreaseLatexFontSize", tab5Text);
        Assert.Contains("AutomationProperties.Name=\"{loc:Tr Settings.Appearance.DecreaseListFontAria}\"", tab5Text);
        Assert.Contains("AutomationProperties.Name=\"{loc:Tr Settings.Appearance.IncreaseListFontAria}\"", tab5Text);
        Assert.Contains("AutomationProperties.Name=\"{loc:Tr Settings.Appearance.DecreaseLatexFontAria}\"", tab5Text);
        Assert.Contains("AutomationProperties.Name=\"{loc:Tr Settings.Appearance.IncreaseLatexFontAria}\"", tab5Text);

        var tab6Text = File.ReadAllText(Path.Combine(settingsTabsDir, "SettingsStorageTabView.axaml"));
        Assert.Contains("ColumnDefinitions=\"*,*,*,*\"", tab6Text);
        Assert.Contains("IsMaintenanceBusy", tab6Text);
        Assert.Contains("ProgressBar", tab6Text);
        Assert.Contains("card_storage_overview", tab6Text);
        Assert.Contains("IsReadOnly=\"{Binding IsPortableMode}\"", tab6Text);
        Assert.Contains("OnBrowseDbFileClicked", tab6Text);
        Assert.Contains("OnBrowseDbFolderClicked", tab6Text);
        Assert.Contains("ApplyCustomDatabasePathCommand", tab6Text);
        Assert.Contains("IsConfirmingOverwriteMigrateDb", tab6Text);
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NetClip.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate NetClip.sln from test base directory.");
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

    private sealed class StubUrlPreviewService(UrlPreviewCacheStats stats) : IUrlPreviewService
    {
        public Task<UrlPreviewRecord> GetPreviewAsync(string rawUrl, bool allowSensitiveOverride = false, CancellationToken ct = default)
            => NullUrlPreviewService.Instance.GetPreviewAsync(rawUrl, allowSensitiveOverride, ct);
        public Task<UrlPreviewRecord> RefreshPreviewAsync(string rawUrl, bool allowSensitiveOverride = false, CancellationToken ct = default)
            => NullUrlPreviewService.Instance.RefreshPreviewAsync(rawUrl, allowSensitiveOverride, ct);
        public UrlPreviewRecord? TryGetMemoryCached(string rawUrl) => null;
        public string? ResolveAssetFullPath(string? relativeFileName) => null;
        public Task<UrlPreviewCacheStats> GetCacheStatsAsync(CancellationToken ct = default) => Task.FromResult(stats);
        public Task ClearCacheAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task PruneCacheAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class BlockingDataTransferService(
        TaskCompletionSource exportStarted,
        TaskCompletionSource<int> releaseExport) : IDataTransferService
    {
        public int ExportZipCallCount { get; private set; }
        public Task<int> ExportJsonAsync(string filePath, CancellationToken ct = default) => Task.FromResult(0);
        public Task<int> ExportSelectedJsonAsync(IReadOnlyList<long> entryIds, string filePath, CancellationToken ct = default) => Task.FromResult(0);

        public async Task<int> ExportZipAsync(string zipFilePath, CancellationToken ct = default)
        {
            ExportZipCallCount++;
            exportStarted.TrySetResult();
            return await releaseExport.Task;
        }

        public Task<DataImportResult> ImportAsync(string filePath, CancellationToken ct = default) => Task.FromResult(new DataImportResult(0, 0, 0, 0));
        public Task<DataImportResult> ImportDittoDatabaseAsync(string dittoDbPath, CancellationToken ct = default) => Task.FromResult(new DataImportResult(0, 0, 0, 0));
        public Task ExportSettingsJsonAsync(AppSettings settings, string filePath, CancellationToken ct = default) => Task.CompletedTask;
        public Task<AppSettings?> ImportSettingsJsonAsync(string filePath, CancellationToken ct = default) => Task.FromResult<AppSettings?>(null);
    }
}
