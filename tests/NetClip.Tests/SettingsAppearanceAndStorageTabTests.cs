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
using Xunit;

namespace NetClip.Tests;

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

    public async Task InitializeAsync() => await _historyService.InitializeAsync();

    public Task DisposeAsync()
    {
        _historyService.Dispose();
        SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Tab5P2_1_LiveMicroPreviews_StepperBoundaryDisables_AndDeadPropertiesRemoved()
    {
        // Dead properties must not exist on SettingsViewModel anymore
        Assert.Null(typeof(SettingsViewModel).GetProperty("TrayBadgeAndSoundEnabled"));
        Assert.Null(typeof(SettingsViewModel).GetProperty("AutoCompressLargeImages"));

        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        using var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);

        // List font size stepper boundary checks (11..18)
        vm.ListFontSize = 11;
        Assert.False(vm.CanDecreaseListFontSize);
        Assert.True(vm.CanIncreaseListFontSize);
        Assert.Equal(11, vm.PreviewListFontSize);
        Assert.Equal(10, vm.PreviewSubFontSize);

        vm.ListFontSize = 18;
        Assert.True(vm.CanDecreaseListFontSize);
        Assert.False(vm.CanIncreaseListFontSize);
        Assert.Equal(18, vm.PreviewListFontSize);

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
        Assert.Contains("AutomationProperties.Name=\"减小列表字号\"", tab5Text);
        Assert.Contains("AutomationProperties.Name=\"增大列表字号\"", tab5Text);
        Assert.Contains("AutomationProperties.Name=\"减小公式默认字号\"", tab5Text);
        Assert.Contains("AutomationProperties.Name=\"增大公式默认字号\"", tab5Text);

        var tab6Text = File.ReadAllText(Path.Combine(settingsTabsDir, "SettingsStorageTabView.axaml"));
        Assert.Contains("ColumnDefinitions=\"*,*,*,*\"", tab6Text);
        Assert.Contains("IsMaintenanceBusy", tab6Text);
        Assert.Contains("ProgressBar", tab6Text);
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
