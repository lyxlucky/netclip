using System.Text.Json;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Microsoft.Data.Sqlite;
using NetClip.App.Controls;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.App.Views;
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
public sealed class TypographyEnhancementTests : IAsyncLifetime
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

    public TypographyEnhancementTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipTypographyTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "typography.db");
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

    // -------------------------------------------------------------------------
    // 1. Core Backward Compatibility, Sanitization, SQLite & JSON Round-Trip
    // -------------------------------------------------------------------------

    [Fact]
    public async Task Core_LegacyJsonDeserialization_SanitizerClamping_AndSqliteConfigRoundTrip()
    {
        // Legacy JSON missing all 4 new typography fields must deserialize cleanly to compatible defaults
        const string legacyJson = """
            {
              "ThemeMode": 1,
              "UiFontFamily": "Segoe UI Variable",
              "MonoFontFamily": "Cascadia Code",
              "ListFontSize": 15,
              "RowDensity": 2
            }
            """;

        var deserialized = JsonSerializer.Deserialize<AppSettings>(legacyJson);
        Assert.NotNull(deserialized);
        Assert.Equal("Segoe UI Variable", deserialized!.UiFontFamily);
        Assert.Equal("Cascadia Code", deserialized.MonoFontFamily);
        Assert.Equal(string.Empty, deserialized.CjkFallbackFontFamily);
        Assert.Equal(15, deserialized.ListFontSize);
        Assert.Equal(AppSettings.DefaultMonoFontSize, deserialized.MonoFontSize);
        Assert.Equal(ListFontWeightPreset.Regular, deserialized.ListFontWeight);
        Assert.Equal(AppSettings.DefaultQuickPasteSummaryMaxLines, deserialized.QuickPasteSummaryMaxLines);

        // Sanitizer clamping & CJK auto normalization
        var extremeLow = AppSettingsSanitizer.Sanitize(new AppSettings
        {
            CjkFallbackFontFamily = AppSettings.DefaultCjkFallbackDisplay,
            ListFontSize = 4,
            MonoFontSize = 2,
            ListFontWeight = (ListFontWeightPreset)99,
            QuickPasteSummaryMaxLines = 0
        });
        Assert.Equal(string.Empty, extremeLow.CjkFallbackFontFamily);
        Assert.Equal(AppSettings.MinListFontSize, extremeLow.ListFontSize);
        Assert.Equal(AppSettings.MinMonoFontSize, extremeLow.MonoFontSize);
        Assert.Equal(ListFontWeightPreset.Regular, extremeLow.ListFontWeight);
        Assert.Equal(AppSettings.MinQuickPasteSummaryMaxLines, extremeLow.QuickPasteSummaryMaxLines);

        var extremeHigh = AppSettingsSanitizer.Sanitize(new AppSettings
        {
            CjkFallbackFontFamily = "  MiSans  ",
            ListFontSize = 40,
            MonoFontSize = 36,
            ListFontWeight = ListFontWeightPreset.SemiBold,
            QuickPasteSummaryMaxLines = 9
        });
        Assert.Equal("MiSans", extremeHigh.CjkFallbackFontFamily);
        Assert.Equal(AppSettings.MaxListFontSize, extremeHigh.ListFontSize);
        Assert.Equal(AppSettings.MaxMonoFontSize, extremeHigh.MonoFontSize);
        Assert.Equal(ListFontWeightPreset.SemiBold, extremeHigh.ListFontWeight);
        Assert.Equal(AppSettings.MaxQuickPasteSummaryMaxLines, extremeHigh.QuickPasteSummaryMaxLines);

        // AreEquivalent treats Auto display label and empty string as equivalent, and detects weight/lines diffs
        Assert.True(AppSettingsSanitizer.AreEquivalent(
            new AppSettings { CjkFallbackFontFamily = AppSettings.DefaultCjkFallbackDisplay },
            new AppSettings { CjkFallbackFontFamily = string.Empty }));
        Assert.False(AppSettingsSanitizer.AreEquivalent(
            new AppSettings { ListFontWeight = ListFontWeightPreset.Regular },
            new AppSettings { ListFontWeight = ListFontWeightPreset.Medium }));
        Assert.False(AppSettingsSanitizer.AreEquivalent(
            new AppSettings { QuickPasteSummaryMaxLines = 1 },
            new AppSettings { QuickPasteSummaryMaxLines = 3 }));

        // SQLite & Config JSON export/import round-trip
        var richTypography = new AppSettings
        {
            UiFontFamily = "Inter",
            CjkFallbackFontFamily = "MiSans",
            MonoFontFamily = "Fira Code",
            ListFontSize = 22,
            MonoFontSize = 19,
            ListFontWeight = ListFontWeightPreset.Medium,
            RowDensity = ListRowDensity.Comfortable,
            QuickPasteSummaryMaxLines = 3,
            LanSyncSharedKey = "super-secret-key-should-be-stripped-on-export"
        };

        await _settingsRepo.SaveAsync(richTypography);
        var fromSqlite = await _settingsRepo.LoadAsync();
        Assert.Equal("Inter", fromSqlite.UiFontFamily);
        Assert.Equal("MiSans", fromSqlite.CjkFallbackFontFamily);
        Assert.Equal("Fira Code", fromSqlite.MonoFontFamily);
        Assert.Equal(22, fromSqlite.ListFontSize);
        Assert.Equal(19, fromSqlite.MonoFontSize);
        Assert.Equal(ListFontWeightPreset.Medium, fromSqlite.ListFontWeight);
        Assert.Equal(ListRowDensity.Comfortable, fromSqlite.RowDensity);
        Assert.Equal(3, fromSqlite.QuickPasteSummaryMaxLines);

        var exportPath = Path.Combine(_tempDir, "typography_config_v2.json");
        await _dataTransfer.ExportSettingsJsonAsync(richTypography, exportPath);
        var imported = await _dataTransfer.ImportSettingsJsonAsync(exportPath);
        Assert.NotNull(imported);
        Assert.Equal(string.Empty, imported!.LanSyncSharedKey);
        Assert.Equal("Inter", imported.UiFontFamily);
        Assert.Equal("MiSans", imported.CjkFallbackFontFamily);
        Assert.Equal("Fira Code", imported.MonoFontFamily);
        Assert.Equal(22, imported.ListFontSize);
        Assert.Equal(19, imported.MonoFontSize);
        Assert.Equal(ListFontWeightPreset.Medium, imported.ListFontWeight);
        Assert.Equal(ListRowDensity.Comfortable, imported.RowDensity);
        Assert.Equal(3, imported.QuickPasteSummaryMaxLines);
    }

    // -------------------------------------------------------------------------
    // 2. FontCatalogService Mock Categorization, Aliases, Caching & Skia Smoke
    // -------------------------------------------------------------------------

    [Fact]
    public async Task FontCatalogService_Categorization_AliasDetection_MissingMarker_AndSkiaSmokeTest()
    {
        var mockProvider = new MockFontCatalogProvider(
        [
            new FontFamilyDescriptor("@Microsoft YaHei", IsMonospace: false, SupportsCjk: true), // vertical pseudo-font must be excluded
            new FontFamilyDescriptor("Noto Sans SC", IsMonospace: false, SupportsCjk: true),
            new FontFamilyDescriptor("Cascadia Mono", IsMonospace: true, SupportsCjk: false),
            new FontFamilyDescriptor("Consolas", IsMonospace: true, SupportsCjk: false),
            new FontFamilyDescriptor("Microsoft YaHei UI", IsMonospace: false, SupportsCjk: true),
            new FontFamilyDescriptor("HarmonyOS Sans", IsMonospace: false, SupportsCjk: true),
            new FontFamilyDescriptor("Arial", IsMonospace: false, SupportsCjk: false),
            new FontFamilyDescriptor("arial", IsMonospace: false, SupportsCjk: false), // duplicate case-variant
            new FontFamilyDescriptor("CustomCodeMono", IsMonospace: true, SupportsCjk: false)
        ]);

        var service = new FontCatalogService(mockProvider);
        var snap1 = await service.GetSnapshotAsync(forceRefresh: false);
        var snap2 = await service.GetSnapshotAsync(forceRefresh: false);
        Assert.Same(snap1, snap2);
        Assert.Equal(1, mockProvider.CallCount);

        // Refresh forces re-enumeration
        var snap3 = await service.GetSnapshotAsync(forceRefresh: true);
        Assert.Equal(2, mockProvider.CallCount);
        Assert.DoesNotContain(snap3.Families, f => f.FamilyName.StartsWith('@'));
        Assert.Equal(7, snap3.InstalledCount);

        // Bundled fonts are always installed
        Assert.True(service.IsFontInstalled(AppSettings.DefaultUiFontFamily, snap3, FontCategory.Ui));
        Assert.True(service.IsFontInstalled("Inter", snap3, FontCategory.Ui));
        Assert.True(service.IsFontInstalled(AppSettings.DefaultMonoFontFamily, snap3, FontCategory.Monospace));
        Assert.True(service.IsFontInstalled(string.Empty, snap3, FontCategory.CjkFallback));

        // Alias installation detection
        Assert.True(service.IsFontInstalled("Noto Sans SC 思源黑体", snap3, FontCategory.Ui));
        Assert.True(service.IsFontInstalled("Noto Sans SC 思源黑体", snap3, FontCategory.CjkFallback));
        Assert.True(service.IsFontInstalled("HarmonyOS Sans SC", snap3, FontCategory.CjkFallback));
        Assert.True(service.IsFontInstalled("Cascadia Code", snap3, FontCategory.Monospace));
        Assert.False(service.IsFontInstalled("JetBrains Mono", snap3, FontCategory.Monospace));
        Assert.False(service.IsFontInstalled("GhostMissingFont", snap3, FontCategory.Ui));

        // UI choices order: Bundled -> Recommended -> System -> Missing current selection
        var uiChoices = service.BuildChoices(FontCategory.Ui, snap3, currentSelection: "GhostMissingFont");
        Assert.Equal(FontSourceKind.Bundled, uiChoices[0].SourceKind);
        Assert.Equal(AppSettings.DefaultUiFontFamily, uiChoices[0].Value);
        Assert.Equal(FontSourceKind.Bundled, uiChoices[1].SourceKind);
        Assert.Equal("Inter", uiChoices[1].Value);
        Assert.Contains(uiChoices, c => c.Value == "Arial" && c.SourceKind == FontSourceKind.System && c.IsInstalled);
        var missingUi = uiChoices.Last();
        Assert.Equal("GhostMissingFont", missingUi.Value);
        Assert.Equal(FontSourceKind.Missing, missingUi.SourceKind);
        Assert.False(missingUi.IsInstalled);

        // CJK choices start with Auto and only include CJK system fonts (never Arial)
        var cjkChoices = service.BuildChoices(FontCategory.CjkFallback, snap3, currentSelection: string.Empty);
        Assert.Equal(FontSourceKind.Auto, cjkChoices[0].SourceKind);
        Assert.Equal(string.Empty, cjkChoices[0].Value);
        Assert.DoesNotContain(cjkChoices, c => c.Value == "Arial");

        // Monospace choices include bundled Reddit Mono + installed mono system fonts (never Arial)
        var monoChoices = service.BuildChoices(FontCategory.Monospace, snap3, currentSelection: "JetBrains Mono");
        Assert.Equal(AppSettings.DefaultMonoFontFamily, monoChoices[0].Value);
        Assert.Contains(monoChoices, c => c.Value == "CustomCodeMono" && c.SourceKind == FontSourceKind.System);
        Assert.DoesNotContain(monoChoices, c => c.Value == "Arial");
        var jb = Assert.Single(monoChoices, c => c.Value == "JetBrains Mono");
        Assert.False(jb.IsInstalled);

        // Real SkiaFontCatalogProvider smoke test on current OS
        var realFamilies = await SkiaFontCatalogProvider.Instance.GetInstalledFamiliesAsync();
        Assert.NotEmpty(realFamilies);
        Assert.DoesNotContain(realFamilies, f => f.FamilyName.StartsWith('@'));
        Assert.Equal(
            realFamilies.Count,
            realFamilies.Select(f => f.FamilyName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    // -------------------------------------------------------------------------
    // 3. ThemeAppearanceService Pairing, Headline Sync, Metrics & Resource Push
    // -------------------------------------------------------------------------

    [Fact]
    public void ThemeAppearanceService_FontPairing_HeadlineLinkage_MonoFallback_AndAntiClippingMetrics()
    {
        // Default preset preserves Red Hat Display headline + injects user CJK fallback
        var defaultHeadline = ThemeAppearanceService.ResolveHeadlineFontFamily(AppSettings.DefaultUiFontFamily, "MiSans");
        Assert.Equal("Red Hat Display", defaultHeadline.Name);
        Assert.Contains("Red Hat Display", defaultHeadline.ToString());
        Assert.Contains("MiSans", defaultHeadline.FamilyNames);
        Assert.Contains("MiSans", defaultHeadline.ToString());

        // Switching UI font to bundled Inter updates both AppFontFamily & HeadlineFontFamily
        var interUi = ThemeAppearanceService.ResolveUiFontFamily("Inter", "Noto Sans SC 思源黑体");
        var interHeadline = ThemeAppearanceService.ResolveHeadlineFontFamily("Inter", "Noto Sans SC 思源黑体");
        Assert.Equal("Inter", interUi.Name);
        Assert.Contains("fonts:Inter#Inter", interUi.ToString());
        Assert.Contains("Noto Sans SC", interUi.FamilyNames);
        Assert.Equal(interUi.ToString(), interHeadline.ToString());
        Assert.DoesNotContain("Red Hat Display", interHeadline.ToString());

        // Mono font stack keeps Latin mono first and injects user CJK fallback before monospace
        var monoWithCjk = ThemeAppearanceService.ResolveMonoFontFamily("JetBrains Mono", "Sarasa UI SC");
        var monoNames = monoWithCjk.FamilyNames.ToList();
        Assert.Equal("JetBrains Mono", monoWithCjk.Name);
        Assert.Equal("JetBrains Mono", monoNames[0]);
        Assert.Contains("Sarasa UI SC", monoNames);
        Assert.Equal("monospace", monoNames[^1]);
        Assert.True(monoNames.IndexOf("Consolas") < monoNames.IndexOf("Sarasa UI SC"));

        // Deduplication & control-character sanitization never throws
        var weirdFont = ThemeAppearanceService.ResolveUiFontFamily("Microsoft YaHei UI;\r\n, Microsoft YaHei UI", "Microsoft YaHei UI");
        Assert.NotNull(weirdFont);
        Assert.DoesNotContain(";", weirdFont.ToString());
        Assert.Equal(1, weirdFont.FamilyNames.Count(t => t.Equals("Microsoft YaHei UI", StringComparison.OrdinalIgnoreCase)));

        // Anti-clipping line height metrics across entire 10..24 px range
        double prevPreviewHeight = 0;
        for (var size = AppSettings.MinListFontSize; size <= AppSettings.MaxListFontSize; size++)
        {
            var metrics = ThemeAppearanceService.ComputeTypographyMetrics(new AppSettings
            {
                ListFontSize = size,
                MonoFontSize = size,
                ListFontWeight = ListFontWeightPreset.SemiBold,
                QuickPasteSummaryMaxLines = size >= 18 ? 3 : 1
            });

            Assert.Equal(size, metrics.ListFontSize);
            Assert.True(metrics.ListLineHeight >= metrics.ListFontSize + 4, $"ListLineHeight too tight at {size}px");
            Assert.True(metrics.ListSubLineHeight >= metrics.ListSubFontSize + 4, $"ListSubLineHeight too tight at {size}px");
            Assert.True(metrics.PreviewLineHeight >= metrics.PreviewFontSize + 4, $"PreviewLineHeight too tight at {size}px");
            Assert.True(metrics.MonoLineHeight >= metrics.MonoFontSize + 5, $"MonoLineHeight too tight at {size}px");
            Assert.InRange(metrics.QuickPreviewBoxHeight, 76.0, 148.0);
            Assert.True(metrics.QuickPreviewBoxHeight >= prevPreviewHeight);
            prevPreviewHeight = metrics.QuickPreviewBoxHeight;
        }

        // Default settings keep exact 76px QuickPreviewBoxHeight; 24px scales up to prevent clipping
        var defaultMetrics = ThemeAppearanceService.ComputeTypographyMetrics(new AppSettings());
        Assert.Equal(76.0, defaultMetrics.QuickPreviewBoxHeight);
        Assert.Equal(TextWrapping.NoWrap, defaultMetrics.QuickPasteSummaryWrapping);

        var maxMetrics = ThemeAppearanceService.ComputeTypographyMetrics(new AppSettings
        {
            ListFontSize = 24,
            MonoFontSize = 24,
            QuickPasteSummaryMaxLines = 3
        });
        Assert.True(maxMetrics.QuickPreviewBoxHeight >= 140.0);
        Assert.Equal(TextWrapping.Wrap, maxMetrics.QuickPasteSummaryWrapping);

        // ApplyTypographyResources pushes all 17 resource keys cleanly (coexisting with accent/surface tokens)
        var rootDict = new ResourceDictionary();
        var lightDict = new ResourceDictionary();
        var darkDict = new ResourceDictionary();
        rootDict.ThemeDictionaries[ThemeVariant.Light] = lightDict;
        rootDict.ThemeDictionaries[ThemeVariant.Dark] = darkDict;

        var customSettings = new AppSettings
        {
            UiFontFamily = "Inter",
            CjkFallbackFontFamily = "MiSans",
            MonoFontFamily = "Consolas",
            ListFontSize = 18,
            MonoFontSize = 16,
            ListFontWeight = ListFontWeightPreset.Medium,
            RowDensity = ListRowDensity.Compact,
            QuickPasteSummaryMaxLines = 2,
            AccentColorHex = "#33628B",
            WindowMaterial = WindowBackdropMaterial.Acrylic,
            WindowOpacityPercent = 85
        };

        ThemeAppearanceService.ApplyAccentColor(rootDict, customSettings.AccentColorHex);
        ThemeAppearanceService.ApplySurfaceOpacity(rootDict, customSettings);
        ThemeAppearanceService.ApplyTypographyResources(rootDict, customSettings);

        Assert.Contains("Inter", ((FontFamily)rootDict["AppFontFamily"]!).ToString());
        Assert.Contains("Inter", ((FontFamily)rootDict["HeadlineFontFamily"]!).ToString());
        Assert.Contains("MiSans", ((FontFamily)rootDict["HeadlineFontFamily"]!).FamilyNames);
        Assert.Contains("Consolas", ((FontFamily)rootDict["MonoFontFamily"]!).FamilyNames);
        Assert.Equal(18.0, rootDict["DynamicListFontSize"]);
        Assert.Equal(Math.Round(18.0 * 1.42), rootDict["DynamicListLineHeight"]);
        Assert.Equal(17.0, rootDict["DynamicListSubFontSize"]);
        Assert.Equal(Math.Round(17.0 * 1.42), rootDict["DynamicListSubLineHeight"]);
        Assert.Equal(17.0, rootDict["DynamicPreviewFontSize"]);
        Assert.Equal(Math.Round(17.0 * 1.45), rootDict["DynamicPreviewLineHeight"]);
        Assert.Equal(16.0, rootDict["DynamicMonoFontSize"]);
        Assert.Equal(Math.Round(16.0 * 1.50), rootDict["DynamicMonoLineHeight"]);
        Assert.Equal(FontWeight.Medium, rootDict["DynamicListFontWeight"]);
        Assert.Equal(2, rootDict["DynamicQuickPasteSummaryMaxLines"]);
        Assert.Equal(TextWrapping.Wrap, rootDict["DynamicQuickPasteSummaryWrapping"]);
        Assert.InRange((double)rootDict["DynamicQuickPreviewBoxHeight"]!, 76.0, 148.0);
        // Accent & surface tokens remain intact alongside typography resources
        Assert.NotNull(lightDict["PrimaryBrush"]);
        Assert.NotNull(darkDict["SurfaceBrush"]);
    }

    // -------------------------------------------------------------------------
    // 4. SettingsViewModel Appearance: Filter Protection, Missing Alert, Reset
    // -------------------------------------------------------------------------

    [Fact]
    public async Task SettingsViewModel_Appearance_FilterPreservesSelection_InstalledOnly_SingleCardReset_AndDirtyTracking()
    {
        var mockProvider = new MockFontCatalogProvider(
        [
            new FontFamilyDescriptor("Microsoft YaHei UI", IsMonospace: false, SupportsCjk: true),
            new FontFamilyDescriptor("MiSans", IsMonospace: false, SupportsCjk: true),
            new FontFamilyDescriptor("Consolas", IsMonospace: true, SupportsCjk: false)
        ]);

        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        using var vm = new SettingsViewModel(
            _historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths,
            fontCatalogProvider: mockProvider);

        await vm.RefreshDynamicMetricsAsync();
        Assert.Equal(3, vm.InstalledSystemFontCount);
        Assert.False(vm.HasUnsavedChanges);
        Assert.False(vm.HasMissingUiFont);
        Assert.False(vm.HasMissingMonoFont);

        // Select installed fonts + new typography properties -> marks dirty & updates live preview
        vm.UiFontFamily = "Inter";
        vm.CjkFallbackFontFamily = "MiSans";
        vm.MonoFontFamily = "JetBrains Mono"; // Not installed in mockProvider -> triggers warning!
        vm.ListFontSize = 18;
        vm.MonoFontSize = 16;
        vm.SetListFontWeightCommand.Execute("semibold");
        vm.SetQuickPasteSummaryMaxLinesCommand.Execute("3");
        vm.SetRowDensityCommand.Execute("comfortable");

        Assert.True(vm.HasUnsavedChanges);
        Assert.False(vm.HasMissingUiFont);
        Assert.False(vm.HasMissingCjkFont);
        Assert.True(vm.HasMissingMonoFont);
        Assert.Contains("JetBrains Mono", vm.MonoFontWarningText);
        Assert.Contains("Inter", vm.PreviewHeadlineFontFamily.ToString());
        Assert.Contains("MiSans", vm.PreviewUiFontFamily.FamilyNames);
        Assert.Equal(FontWeight.SemiBold, vm.PreviewListFontWeight);
        Assert.Equal(3, vm.PreviewSummaryMaxLines);
        Assert.Equal(TextWrapping.Wrap, vm.PreviewSummaryTextWrapping);

        // Filter search with ZERO matches must NEVER clobber selected font values (anti-loss guard)
        vm.FontSearchQuery = "CompletelyUnknownFontXYZ";
        Assert.Empty(vm.FilteredUiFontItems);
        Assert.Empty(vm.FilteredCjkFontItems);
        Assert.Empty(vm.FilteredMonoFontItems);
        Assert.True(vm.CanApplyCustomFontFromSearch);
        Assert.Equal("Inter", vm.UiFontFamily);
        Assert.Equal("MiSans", vm.CjkFallbackFontFamily);
        Assert.Equal("JetBrains Mono", vm.MonoFontFamily);

        // Clearing search restores Selected*FontItem cleanly
        vm.ClearFontSearchCommand.Execute(null);
        Assert.Equal("Inter", vm.SelectedUiFontItem?.Value);
        Assert.Equal("MiSans", vm.SelectedCjkFontItem?.Value);
        Assert.Equal("JetBrains Mono", vm.SelectedMonoFontItem?.Value);

        // ShowInstalledFontsOnly strictly excludes uninstalled entries while preserving MonoFontFamily value
        vm.ShowInstalledFontsOnly = true;
        Assert.All(vm.FilteredUiFontItems, item => Assert.True(item.IsInstalled));
        Assert.All(vm.FilteredCjkFontItems, item => Assert.True(item.IsInstalled));
        Assert.All(vm.FilteredMonoFontItems, item => Assert.True(item.IsInstalled));
        Assert.DoesNotContain(vm.FilteredMonoFontItems, item => item.Value == "JetBrains Mono");
        Assert.Equal("JetBrains Mono", vm.MonoFontFamily);

        // Apply unmatched custom search text directly as custom UI font
        vm.ShowInstalledFontsOnly = false;
        vm.FontSearchQuery = "CustomImportedFont";
        vm.ApplySearchAsCustomUiFontCommand.Execute(null);
        Assert.Equal("CustomImportedFont", vm.UiFontFamily);
        Assert.True(vm.HasMissingUiFont);
        Assert.Equal(string.Empty, vm.FontSearchQuery);

        // Modify non-typography settings on the same Appearance tab before single-card reset
        vm.SetThemeModeCommand.Execute("dark");
        vm.SelectAccentPresetCommand.Execute("#146C2E");
        vm.WindowMaterialIndex = 1; // Acrylic
        vm.WindowOpacityPercent = 80;
        vm.LatexDefaultFontSize = 24;

        // Single-card ResetTypographyToDefaults resets ONLY typography, preserving Theme/Accent/Material/LaTeX!
        vm.ResetTypographyToDefaultsCommand.Execute(null);
        Assert.Equal(AppSettings.DefaultUiFontFamily, vm.UiFontFamily);
        Assert.Equal(string.Empty, vm.CjkFallbackFontFamily);
        Assert.Equal(AppSettings.DefaultMonoFontFamily, vm.MonoFontFamily);
        Assert.Equal(AppSettings.DefaultListFontSize, vm.ListFontSize);
        Assert.Equal(AppSettings.DefaultMonoFontSize, vm.MonoFontSize);
        Assert.Equal(ListFontWeightPreset.Regular, vm.ListFontWeight);
        Assert.Equal(ListRowDensity.Standard, vm.RowDensity);
        Assert.Equal(AppSettings.DefaultQuickPasteSummaryMaxLines, vm.QuickPasteSummaryMaxLines);
        Assert.False(vm.HasAnyMissingFont);

        // Non-typography settings remained completely untouched!
        Assert.Equal(AppThemeMode.Dark, vm.ThemeMode);
        Assert.Equal("#146C2E", vm.AccentColorHex);
        Assert.Equal(1, vm.WindowMaterialIndex);
        Assert.Equal(80, vm.WindowOpacityPercent);
        Assert.Equal(24, vm.LatexDefaultFontSize);
    }

    // -------------------------------------------------------------------------
    // 5. ClipboardEntryViewModel MultiLineSummary + SearchHighlight Linkage
    // -------------------------------------------------------------------------

    [Fact]
    public void ClipboardEntryViewModel_MultiLineSummary_AndSearchHighlightLinkage()
    {
        var entry = new ClipboardEntry
        {
            Id = 101,
            ContentType = ClipboardContentType.Text,
            SemanticKind = SemanticClipKind.Code,
            ContentHash = "hash-101",
            TextContent = "\r\n   line1: select * from clips   \r\n\r\n  line2: where token = 'ALPHA'  \n  line3: order by id desc \n  line4: limit 20 \n  line5: should be omitted",
            PreviewText = "line1: select * from clips",
            ByteSize = 140,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            LastUsedAtUtc = DateTimeOffset.UtcNow
        };

        var vm = new ClipboardEntryViewModel(entry, null, quickIndex: 1, DateTimeOffset.UtcNow, quickPasteSummaryMaxLines: 1);

        Assert.Equal("line1: select * from clips line2: where token = 'ALPHA'", vm.SingleLineSummary);
        Assert.Equal(vm.SingleLineSummary, vm.QuickPasteDisplaySummary);

        var multiLines = vm.MultiLineSummary.Split('\n');
        Assert.Equal(4, multiLines.Length);
        Assert.Equal("line1: select * from clips", multiLines[0]);
        Assert.Equal("line2: where token = 'ALPHA'", multiLines[1]);
        Assert.Equal("line3: order by id desc", multiLines[2]);
        Assert.Equal("line4: limit 20", multiLines[3]);
        Assert.DoesNotContain("line5", vm.MultiLineSummary);

        var notified = new List<string>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName is not null) notified.Add(e.PropertyName); };

        vm.UpdateQuickPasteSummaryLines(3);
        Assert.Contains(nameof(ClipboardEntryViewModel.QuickPasteDisplaySummary), notified);
        Assert.Equal(vm.MultiLineSummary, vm.QuickPasteDisplaySummary);

        // SearchHighlightMatcher finds matches across lines in multi-line summary (Contains, Wildcard, Regex)
        var containsMatches = SearchHighlightMatcher.FindMatches(vm.QuickPasteDisplaySummary, "order by", SearchMatchMode.Contains);
        Assert.Single(containsMatches);
        var regexMatches = SearchHighlightMatcher.FindMatches(vm.QuickPasteDisplaySummary, @"line[23]", SearchMatchMode.Regex);
        Assert.Equal(2, regexMatches.Count);

        vm.UpdateQuickPasteSummaryLines(1);
        Assert.Equal(vm.SingleLineSummary, vm.QuickPasteDisplaySummary);

        // Files entry also builds MultiLineSummary up to 4 paths
        var filesEntry = new ClipboardEntry
        {
            Id = 102,
            ContentType = ClipboardContentType.Files,
            SemanticKind = SemanticClipKind.Files,
            ContentHash = "hash-102",
            PreviewText = "5 个文件",
            FilePaths = [@"C:\a.txt", @"C:\b.txt", @"C:\c.txt", @"C:\d.txt", @"C:\e.txt"],
            ByteSize = 50,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            LastUsedAtUtc = DateTimeOffset.UtcNow
        };
        var filesVm = new ClipboardEntryViewModel(filesEntry, null, 2, DateTimeOffset.UtcNow, quickPasteSummaryMaxLines: 2);
        Assert.Equal(4, filesVm.QuickPasteDisplaySummary.Split('\n').Length);
        Assert.DoesNotContain(@"C:\e.txt", filesVm.QuickPasteDisplaySummary);
    }

    // -------------------------------------------------------------------------
    // 6. Reserved Zoom Shortcuts & Hotkey Settings Recording Linkage
    // -------------------------------------------------------------------------

    [Fact]
    public async Task InWindowShortcutMatcher_ReservedZoomShortcuts_BlockSettingsRecording_WithoutBreakingQuickDigits()
    {
        string[] reservedZoomGestures =
        [
            "Ctrl+=",
            "Ctrl + =",
            "Ctrl++",
            "Ctrl + +",
            "Ctrl+Add",
            "Ctrl+-",
            "Ctrl+Subtract",
            "Ctrl+0",
            "Ctrl+NumPad0"
        ];

        foreach (var gesture in reservedZoomGestures)
        {
            Assert.True(
                InWindowShortcutMatcher.TryGetReservedShortcutConflict(gesture, HotkeyParser.QuickPasteRangeCtrl, out var actionName),
                $"Expected reserved zoom conflict for '{gesture}'");
            Assert.False(string.IsNullOrWhiteSpace(actionName));
        }

        // HotkeyRecorderBox maps numpad +/- cleanly so recording them hits the reserved guard
        Assert.True(HotkeyRecorderBox.TryMapKey(Key.Add, out var mappedAdd));
        Assert.Equal("=", mappedAdd);
        Assert.True(HotkeyRecorderBox.TryMapKey(Key.Subtract, out var mappedSub));
        Assert.Equal("-", mappedSub);

        // Recording a reserved zoom shortcut in SettingsViewModel is blocked & preserves previous shortcut
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        using var vm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);

        var originalMerge = vm.InWindowMergePaste;
        vm.StartRecordingHotkeyCommand.Execute("in_merge");
        vm.CommitRecordedHotkey("Ctrl+=");
        Assert.Equal(originalMerge, vm.InWindowMergePaste);
        Assert.Equal(SettingsStatusSeverity.Warning, vm.StatusSeverity);
        Assert.Contains("放大字体", vm.StatusBannerText);

        vm.StartRecordingHotkeyCommand.Execute("in_pin");
        vm.CommitRecordedHotkey("Ctrl+0");
        Assert.Equal(SettingsStatusSeverity.Warning, vm.StatusSeverity);
        Assert.Contains("重置默认字号", vm.StatusBannerText);

        // Non-reserved custom shortcut still succeeds cleanly
        vm.StartRecordingHotkeyCommand.Execute("in_merge");
        vm.CommitRecordedHotkey("Ctrl+Shift+M");
        Assert.Equal("Ctrl + Shift + M", vm.InWindowMergePaste);

        // Quick-paste Ctrl+1..9 digit matching remains unaffected
        Assert.True(InWindowShortcutMatcher.MatchesQuickPasteDigit(
            Key.D1, KeyModifiers.Control, HotkeyParser.QuickPasteRangeCtrl, singleDigitEnabled: true, isSearchFocused: true, out var digit));
        Assert.Equal(1, digit);
        Assert.False(InWindowShortcutMatcher.MatchesQuickPasteDigit(
            Key.D0, KeyModifiers.Control, HotkeyParser.QuickPasteRangeCtrl, singleDigitEnabled: true, isSearchFocused: false, out _));
    }

    // -------------------------------------------------------------------------
    // 7. Cross-Window Integration: QuickPaste Zoom/Flyout <-> Workbench <-> SettingsWindow
    // -------------------------------------------------------------------------

    [Fact]
    public async Task CrossWindowLinkage_QuickPasteZoomAndFlyout_DebouncedPersist_SyncsWorkbench_AndRespectsCleanVsDirtySettingsWindow()
    {
        // Seed 15 multi-line clips so we also verify pagination (LoadNextPageAsync) inherits QuickPasteSummaryMaxLines!
        for (var i = 1; i <= 15; i++)
        {
            await _historyService.CreateManualTextClipAsync($"Clip #{i} Line 1\nClip #{i} Line 2\nClip #{i} Line 3");
        }

        var manualTime = new ManualTimeProvider(DateTimeOffset.UtcNow);
        using var quickPasteVm = new MainWindowViewModel(
            _historyService, _imageStorage, timeProvider: manualTime, searchDebounceMs: 0, pageSize: 10);
        using var workbenchVm = new MainWindowViewModel(
            _historyService, _imageStorage, timeProvider: manualTime, searchDebounceMs: 0, pageSize: 10);

        await quickPasteVm.RefreshAsync();
        await workbenchVm.RefreshAsync();
        Assert.Equal(10, quickPasteVm.Entries.Count);
        Assert.True(quickPasteVm.HasMoreEntries);

        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        using var cleanSettingsVm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);
        using var dirtySettingsVm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);
        dirtySettingsVm.MaxHistoryItems = 8888;
        Assert.True(dirtySettingsVm.HasUnsavedChanges);

        // Wire external SettingsChanged sync exactly as App.ApplySettings does
        _historyService.SettingsChanged += (_, updated) =>
        {
            cleanSettingsVm.SyncFromExternalSettingsIfClean(updated);
            dirtySettingsVm.SyncFromExternalSettingsIfClean(updated);
        };

        // 1. Rapid zoom burst + Aa flyout density & summary lines within 250ms debounce window
        Assert.True(quickPasteVm.AdjustTypographyZoom(+1)); // 14 / 13
        Assert.True(quickPasteVm.AdjustTypographyZoom(+1)); // 15 / 14
        Assert.True(quickPasteVm.AdjustTypographyZoom(+1)); // 16 / 15
        quickPasteVm.SetQuickRowDensityCommand.Execute("comfortable");
        quickPasteVm.SetQuickSummaryMaxLinesCommand.Execute("3");

        // Immediate UI feedback before debounce elapses
        Assert.Equal(16, quickPasteVm.QuickListFontSize);
        Assert.Equal(15, quickPasteVm.QuickMonoFontSize);
        Assert.True(quickPasteVm.IsQuickDensityComfortable);
        Assert.True(quickPasteVm.IsQuickSummaryLines3);
        Assert.True(quickPasteVm.HasStatusMessage);
        Assert.Contains('\n', quickPasteVm.Entries[0].QuickPasteDisplaySummary);

        // Before 250ms, SQLite has NOT written typography yet
        Assert.Equal(AppSettings.DefaultListFontSize, (await _settingsRepo.LoadAsync()).ListFontSize);

        // Simulate concurrent unrelated setting change (e.g. toggling CaptureEnabled from tray) BEFORE debounce fires!
        await _historyService.UpdateSettingsAsync(_historyService.CurrentSettings with { CaptureEnabled = false });

        // Advance time to 250ms -> single coalesced persist merges onto latest settings (preserving CaptureEnabled=false!)
        manualTime.Advance(TimeSpan.FromMilliseconds(260));
        await quickPasteVm.WaitForPendingTypographyPersistAsync();

        var persisted = await _settingsRepo.LoadAsync();
        Assert.Equal(16, persisted.ListFontSize);
        Assert.Equal(15, persisted.MonoFontSize);
        Assert.Equal(ListRowDensity.Comfortable, persisted.RowDensity);
        Assert.Equal(3, persisted.QuickPasteSummaryMaxLines);
        Assert.False(persisted.CaptureEnabled); // Concurrent change MUST NOT be clobbered!

        // 2. Workbench ViewModel synced automatically via SettingsChanged
        Assert.Equal(16, workbenchVm.QuickListFontSize);
        Assert.Equal(15, workbenchVm.QuickMonoFontSize);
        Assert.Equal(ListRowDensity.Comfortable, workbenchVm.QuickRowDensity);
        Assert.Equal(3, workbenchVm.QuickSummaryMaxLines);
        Assert.Contains('\n', workbenchVm.Entries[0].QuickPasteDisplaySummary);

        // Newly paginated items loaded via LoadNextPageAsync inherit the active 3-line summary mode!
        await quickPasteVm.LoadNextPageAsync();
        Assert.Equal(15, quickPasteVm.Entries.Count);
        Assert.Contains('\n', quickPasteVm.Entries[12].QuickPasteDisplaySummary);

        // 3. Open clean SettingsViewModel synced automatically without becoming dirty; dirty SettingsViewModel kept its draft!
        Assert.Equal(16, cleanSettingsVm.ListFontSize);
        Assert.Equal(15, cleanSettingsVm.MonoFontSize);
        Assert.Equal(ListRowDensity.Comfortable, cleanSettingsVm.RowDensity);
        Assert.Equal(3, cleanSettingsVm.QuickPasteSummaryMaxLines);
        Assert.False(cleanSettingsVm.HasUnsavedChanges);

        Assert.Equal(8888, dirtySettingsVm.MaxHistoryItems);
        Assert.Equal(AppSettings.DefaultListFontSize, dirtySettingsVm.ListFontSize);
        Assert.True(dirtySettingsVm.HasUnsavedChanges);

        // 4. Boundary clamping at 24px and ResetQuickTypographyZoom back to 13 / 12 px
        for (var step = 0; step < 15; step++)
        {
            quickPasteVm.AdjustTypographyZoom(+1);
        }

        Assert.Equal(AppSettings.MaxListFontSize, quickPasteVm.QuickListFontSize);
        Assert.Equal(AppSettings.MaxMonoFontSize, quickPasteVm.QuickMonoFontSize);
        Assert.False(quickPasteVm.AdjustTypographyZoom(+1)); // Already at max
        Assert.Contains("最大字号", quickPasteVm.StatusMessage);

        quickPasteVm.ResetQuickTypographyZoomCommand.Execute(null);
        Assert.Equal(AppSettings.DefaultListFontSize, quickPasteVm.QuickListFontSize);
        Assert.Equal(AppSettings.DefaultMonoFontSize, quickPasteVm.QuickMonoFontSize);

        manualTime.Advance(TimeSpan.FromMilliseconds(260));
        await quickPasteVm.WaitForPendingTypographyPersistAsync();

        var afterReset = await _settingsRepo.LoadAsync();
        Assert.Equal(AppSettings.DefaultListFontSize, afterReset.ListFontSize);
        Assert.Equal(AppSettings.DefaultMonoFontSize, afterReset.MonoFontSize);
        Assert.Equal(AppSettings.DefaultListFontSize, workbenchVm.QuickListFontSize);
        Assert.Equal(AppSettings.DefaultListFontSize, cleanSettingsVm.ListFontSize);
    }

    // -------------------------------------------------------------------------
    // 8. Navigation Anchor, Cross-Tab Search, Config Import/Export & Reset Linkage
    // -------------------------------------------------------------------------

    [Fact]
    public async Task CrossFeatureLinkage_AaFlyoutAnchorNavigation_CrossTabSearch_AndConfigImportExportWithAutoRules()
    {
        using var mainVm = new MainWindowViewModel(_historyService, _imageStorage, searchDebounceMs: 0);
        string? requestedTarget = null;
        mainVm.OpenSettingsWindowRequested += (_, target) => requestedTarget = target;

        mainVm.OpenAppearanceTypographySettingsCommand.Execute(null);
        Assert.Equal("appearance:card_appearance_typography", requestedTarget);

        var (tab, anchor) = SettingsWindow.ParseNavigationTarget(requestedTarget);
        Assert.Equal("appearance", tab);
        Assert.Equal("card_appearance_typography", anchor);

        var (fallbackTab, fallbackAnchor) = SettingsWindow.ParseNavigationTarget("hotkeys");
        Assert.Equal("hotkeys", fallbackTab);
        Assert.Null(fallbackAnchor);

        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        using var settingsVm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);
        await settingsVm.RefreshDynamicMetricsAsync();

        // RequestNavigateToTabAndAnchor switches tab & raises ScrollToAnchorRequested
        string? scrolledAnchor = null;
        settingsVm.ScrollToAnchorRequested += (_, a) => scrolledAnchor = a;
        settingsVm.RequestNavigateToTabAndAnchor(tab, anchor);
        Assert.Equal("appearance", settingsVm.ActiveTab);
        Assert.Equal("card_appearance_typography", scrolledAnchor);

        // Cross-tab search finds typography card with new keywords
        foreach (var keyword in new[] { "等宽", "字重", "中文", "摘要行数", "系统字体" })
        {
            settingsVm.SettingsSearchQuery = keyword;
            Assert.True(settingsVm.HasSettingsSearchResults, $"Expected cross-tab search match for '{keyword}'");
            Assert.Contains(settingsVm.SettingsSearchResults, r => r.AnchorKey == "card_appearance_typography");
        }

        settingsVm.ClearSettingsSearchCommand.Execute(null);

        // Full config JSON export -> global reset -> import round-trips typography + AutoRules while preserving persisted LAN PSK
        var originalLanKey = LanCryptoHelper.GenerateRandomSharedKey();
        await _historyService.UpdateSettingsAsync(_historyService.CurrentSettings with { LanSyncSharedKey = originalLanKey });
        settingsVm.LoadFromSettings(_historyService.CurrentSettings, updateSavedSnapshot: true);

        settingsVm.UiFontFamily = "Inter";
        settingsVm.CjkFallbackFontFamily = "MiSans";
        settingsVm.MonoFontFamily = "Consolas";
        settingsVm.ListFontSize = 20;
        settingsVm.MonoFontSize = 18;
        settingsVm.SetListFontWeightCommand.Execute("medium");
        settingsVm.SetQuickPasteSummaryMaxLinesCommand.Execute("2");

        var cfgPath = Path.Combine(_tempDir, "full_typography_export.json");
        await settingsVm.ExportConfigJsonAsync(cfgPath);

        settingsVm.ConfirmResetAllDefaultsCommand.Execute(null);
        Assert.Equal(AppSettings.DefaultUiFontFamily, settingsVm.UiFontFamily);
        Assert.Equal(AppSettings.DefaultListFontSize, settingsVm.ListFontSize);
        Assert.Equal(AppSettings.DefaultMonoFontSize, settingsVm.MonoFontSize);

        await settingsVm.ImportConfigJsonAsync(cfgPath);
        Assert.Equal("Inter", settingsVm.UiFontFamily);
        Assert.Equal("MiSans", settingsVm.CjkFallbackFontFamily);
        Assert.Equal("Consolas", settingsVm.MonoFontFamily);
        Assert.Equal(20, settingsVm.ListFontSize);
        Assert.Equal(18, settingsVm.MonoFontSize);
        Assert.Equal(ListFontWeightPreset.Medium, settingsVm.ListFontWeight);
        Assert.Equal(2, settingsVm.QuickPasteSummaryMaxLines);
        Assert.Equal(originalLanKey, settingsVm.LanSharedKey);
    }

    // -------------------------------------------------------------------------
    // 9. XAML Structural Audit: No Hardcoded Sizes, Gutter Alignment, Zoom Guard & WCAG
    // -------------------------------------------------------------------------

    [Fact]
    public void CrossViewAudit_HardcodedSizesEliminated_LineGutterAligned_ZoomSurfaceGuard_AndWcagAccessibility()
    {
        var repoRoot = LocateRepoRoot();
        var appDir = Path.Combine(repoRoot, "src", "NetClip.App");

        // 1. DesignTokens.axaml declares all 12 dynamic typography resource keys
        var tokensText = File.ReadAllText(Path.Combine(appDir, "Styles", "DesignTokens.axaml"));
        string[] requiredTokens =
        [
            "HeadlineFontFamily",
            "AppFontFamily",
            "MonoFontFamily",
            "DynamicListFontSize",
            "DynamicListLineHeight",
            "DynamicListSubFontSize",
            "DynamicListSubLineHeight",
            "DynamicPreviewFontSize",
            "DynamicPreviewLineHeight",
            "DynamicMonoFontSize",
            "DynamicMonoLineHeight",
            "DynamicListFontWeight",
            "DynamicQuickPasteSummaryMaxLines",
            "DynamicQuickPasteSummaryWrapping",
            "DynamicQuickPreviewBoxHeight"
        ];
        foreach (var token in requiredTokens)
        {
            Assert.Contains($"x:Key=\"{token}\"", tokensText);
        }

        // 2. Controls.axaml upgrades ClipSummary and adds ClipMeta, QuickPreviewBody, and FontBadge styles
        var controlsText = File.ReadAllText(Path.Combine(appDir, "Styles", "Controls.axaml"));
        Assert.Contains("DynamicListFontWeight", controlsText);
        Assert.Contains("DynamicListLineHeight", controlsText);
        Assert.Contains("TextBlock.ClipMeta", controlsText);
        Assert.Contains("TextBlock.QuickPreviewBody", controlsText);
        Assert.Contains("Border.FontBadge", controlsText);

        // 3. QuickPasteWindow.axaml: Aa flyout, multiline summary, ClipMeta, adaptive preview height, no hardcoded 12/17/76 on text/file preview
        var qpPath = Path.Combine(appDir, "Views", "QuickPasteWindow.axaml");
        var qpDoc = XDocument.Load(qpPath);
        var qpText = File.ReadAllText(qpPath);
        Assert.Contains("QuickTypographyButton", qpText);
        Assert.Contains("QuickPasteDisplaySummary", qpText);
        Assert.Contains("DynamicQuickPasteSummaryMaxLines", qpText);
        Assert.Contains("DynamicQuickPasteSummaryWrapping", qpText);
        Assert.Contains("Classes=\"ClipMeta RowMetaText\"", qpText);
        Assert.Contains("Height=\"{DynamicResource DynamicQuickPreviewBoxHeight}\"", qpText);
        Assert.Contains("Classes=\"QuickPreviewBody\"", qpText);
        Assert.Contains("Classes=\"QuickPreviewBody mono\"", qpText);
        Assert.DoesNotContain("LineHeight=\"17\"", qpText);

        // Every Button inside QuickTypographyButton's Flyout must have AutomationProperties.Name
        var aaButton = qpDoc.Descendants().FirstOrDefault(e =>
            e.Name.LocalName == "Button" &&
            e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "QuickTypographyButton"));
        Assert.NotNull(aaButton);
        Assert.False(string.IsNullOrWhiteSpace(aaButton!.Attributes().FirstOrDefault(a => a.Name.LocalName == "AutomationProperties.Name")?.Value));
        foreach (var flyoutBtn in aaButton.Descendants().Where(e => e.Name.LocalName == "Button"))
        {
            var autoName = flyoutBtn.Attributes().FirstOrDefault(a => a.Name.LocalName == "AutomationProperties.Name")?.Value;
            Assert.False(string.IsNullOrWhiteSpace(autoName), "Every button in QuickTypographyFlyout must set AutomationProperties.Name.");
        }

        // 4. WorkbenchView.axaml: line gutter & SyntaxHighlightedTextBlock aligned on DynamicMonoFontSize + DynamicMonoLineHeight
        var wbPath = Path.Combine(appDir, "Views", "WorkbenchView.axaml");
        var wbDoc = XDocument.Load(wbPath);
        var gutterTb = wbDoc.Descendants().First(e =>
            e.Name.LocalName == "TextBlock" &&
            e.Attribute("Text")?.Value == "{Binding InspectorLineNumbersText}");
        var codeTb = wbDoc.Descendants().First(e =>
            e.Name.LocalName == "SyntaxHighlightedTextBlock" &&
            e.Attribute("CodeText")?.Value == "{Binding InspectorMainCodeText}");

        Assert.Equal("{DynamicResource DynamicMonoFontSize}", gutterTb.Attribute("FontSize")?.Value);
        Assert.Equal("{DynamicResource DynamicMonoLineHeight}", gutterTb.Attribute("LineHeight")?.Value);
        Assert.Equal(gutterTb.Attribute("FontSize")?.Value, codeTb.Attribute("FontSize")?.Value);
        Assert.Equal(gutterTb.Attribute("LineHeight")?.Value, codeTb.Attribute("LineHeight")?.Value);

        var latexSourceTb = wbDoc.Descendants().First(e =>
            e.Name.LocalName == "SyntaxHighlightedTextBlock" &&
            e.Attribute("LanguageKind")?.Value == "Latex");
        Assert.Equal("{DynamicResource DynamicMonoFontSize}", latexSourceTb.Attribute("FontSize")?.Value);
        Assert.Equal("{DynamicResource DynamicMonoLineHeight}", latexSourceTb.Attribute("LineHeight")?.Value);

        var wbText = File.ReadAllText(wbPath);
        Assert.Contains("Tag=\"InspectorImageZoomSurface\"", wbText);
        Assert.Contains("Classes=\"ClipMeta RowMetaText\"", wbText);

        // 5. ClipEditorDialog.axaml & LatexFormulaView.axaml eliminate hardcoded FontSize="12" on code/source areas
        var clipEditorDoc = XDocument.Load(Path.Combine(appDir, "Views", "ClipEditorDialog.axaml"));
        var editorTextBox = clipEditorDoc.Descendants().First(e =>
            e.Name.LocalName == "TextBox" &&
            e.Attribute("Text")?.Value == "{Binding ContentText}");
        Assert.Equal("{DynamicResource DynamicMonoFontSize}", editorTextBox.Attribute("FontSize")?.Value);

        var latexControlDoc = XDocument.Load(Path.Combine(appDir, "Controls", "LatexFormulaView.axaml"));
        var fallbackSource = latexControlDoc.Descendants().First(e =>
            e.Name.LocalName == "SyntaxHighlightedTextBlock");
        Assert.Equal("{DynamicResource DynamicMonoFontSize}", fallbackSource.Attribute("FontSize")?.Value);
        Assert.Equal("{DynamicResource DynamicMonoLineHeight}", fallbackSource.Attribute("LineHeight")?.Value);

        // 6. MainWindow.IsInsideDedicatedZoomSurface isolates Image canvas & non-compact LatexFormulaView
        Assert.True(MainWindow.IsInsideDedicatedZoomSurface(new Image()));
        Assert.True(MainWindow.IsInsideDedicatedZoomSurface(new Border { Tag = "InspectorImageZoomSurface" }));
        Assert.True(MainWindow.IsInsideDedicatedZoomSurface(new ScrollViewer { Name = "InspectorZoomScrollViewer" }));
        Assert.False(MainWindow.IsInsideDedicatedZoomSurface(new TextBlock()));

        // 7. SettingsAppearanceTabView WCAG & FluentCombo audit
        var appearanceDoc = XDocument.Load(Path.Combine(appDir, "Views", "Settings", "SettingsAppearanceTabView.axaml"));
        string[] formControls = ["TextBox", "ComboBox", "ToggleSwitch", "NumericUpDown", "Slider", "CheckBox"];
        foreach (var ctrl in appearanceDoc.Descendants().Where(e => formControls.Contains(e.Name.LocalName)))
        {
            var autoName = ctrl.Attributes().FirstOrDefault(a => a.Name.LocalName == "AutomationProperties.Name")?.Value;
            Assert.False(string.IsNullOrWhiteSpace(autoName), $"SettingsAppearanceTabView <{ctrl.Name.LocalName}> missing AutomationProperties.Name");
        }

        foreach (var combo in appearanceDoc.Descendants().Where(e => e.Name.LocalName == "ComboBox"))
        {
            var classes = combo.Attribute("Classes")?.Value ?? string.Empty;
            Assert.Contains("FluentCombo", classes.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }
    }

    // -------------------------------------------------------------------------
    // 10. Zoom Key Handler Linkage (US Shift+=, Numpad +/-/0, Non-Interference)
    // -------------------------------------------------------------------------

    [Fact]
    public void CrossFeatureLinkage_ZoomKeyHandler_SupportsCtrlShiftPlus_Numpad_AndNeverHijacksQuickDigits()
    {
        var manualTime = new ManualTimeProvider(DateTimeOffset.UtcNow);
        using var vm = new MainWindowViewModel(_historyService, _imageStorage, timeProvider: manualTime, searchDebounceMs: 0);

        static KeyEventArgs MakeKey(Key key, KeyModifiers mods) => new() { Key = key, KeyModifiers = mods };

        // Ctrl+= and Ctrl+Shift+= (US '+' key) and Ctrl+Add (numpad '+') all zoom in
        var plusArgs = MakeKey(Key.OemPlus, KeyModifiers.Control);
        Assert.True(QuickPasteWindow.TryHandleTypographyZoomKey(plusArgs, vm));
        Assert.True(plusArgs.Handled);
        Assert.Equal(14, vm.QuickListFontSize);

        var shiftPlusArgs = MakeKey(Key.OemPlus, KeyModifiers.Control | KeyModifiers.Shift);
        Assert.True(QuickPasteWindow.TryHandleTypographyZoomKey(shiftPlusArgs, vm));
        Assert.True(shiftPlusArgs.Handled);
        Assert.Equal(15, vm.QuickListFontSize);

        var numAddArgs = MakeKey(Key.Add, KeyModifiers.Control);
        Assert.True(QuickPasteWindow.TryHandleTypographyZoomKey(numAddArgs, vm));
        Assert.Equal(16, vm.QuickListFontSize);

        // Ctrl+- and Ctrl+Subtract zoom out
        var minusArgs = MakeKey(Key.OemMinus, KeyModifiers.Control);
        Assert.True(QuickPasteWindow.TryHandleTypographyZoomKey(minusArgs, vm));
        Assert.Equal(15, vm.QuickListFontSize);

        var numSubArgs = MakeKey(Key.Subtract, KeyModifiers.Control);
        Assert.True(QuickPasteWindow.TryHandleTypographyZoomKey(numSubArgs, vm));
        Assert.Equal(14, vm.QuickListFontSize);

        // Ctrl+0 and Ctrl+NumPad0 reset zoom
        var zeroArgs = MakeKey(Key.D0, KeyModifiers.Control);
        Assert.True(QuickPasteWindow.TryHandleTypographyZoomKey(zeroArgs, vm));
        Assert.Equal(AppSettings.DefaultListFontSize, vm.QuickListFontSize);
        Assert.Equal(AppSettings.DefaultMonoFontSize, vm.QuickMonoFontSize);

        vm.AdjustTypographyZoom(+2);
        var numZeroArgs = MakeKey(Key.NumPad0, KeyModifiers.Control);
        Assert.True(QuickPasteWindow.TryHandleTypographyZoomKey(numZeroArgs, vm));
        Assert.Equal(AppSettings.DefaultListFontSize, vm.QuickListFontSize);

        // Negative cases: Alt+Plus, Ctrl+Shift+0, and Ctrl+1 (quick-paste digit) must NOT be intercepted
        Assert.False(QuickPasteWindow.TryHandleTypographyZoomKey(MakeKey(Key.OemPlus, KeyModifiers.Alt), vm));
        Assert.False(QuickPasteWindow.TryHandleTypographyZoomKey(MakeKey(Key.D0, KeyModifiers.Control | KeyModifiers.Shift), vm));
        Assert.False(QuickPasteWindow.TryHandleTypographyZoomKey(MakeKey(Key.D1, KeyModifiers.Control), vm));
    }

    // -------------------------------------------------------------------------
    // 11. Settings ApplyOnly / Validation Guard / Preview Sample <-> Open Windows Linkage
    // -------------------------------------------------------------------------

    [Fact]
    public async Task CrossFeatureLinkage_SettingsApplyAndValidationGuard_SyncsOpenWindows_AndPreviewSampleNeverDirties()
    {
        await _historyService.CreateManualTextClipAsync("First line alpha\nSecond line beta\nThird line gamma");

        var manualTime = new ManualTimeProvider(DateTimeOffset.UtcNow);
        using var quickPasteVm = new MainWindowViewModel(_historyService, _imageStorage, timeProvider: manualTime, searchDebounceMs: 0);
        using var workbenchVm = new MainWindowViewModel(_historyService, _imageStorage, timeProvider: manualTime, searchDebounceMs: 0);
        await quickPasteVm.RefreshAsync();
        await workbenchVm.RefreshAsync();

        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        using var settingsVm = new SettingsViewModel(_historyService, lanSync, _dataTransfer, new StubStartupService(), _storagePaths);

        _historyService.SettingsChanged += (_, updated) => settingsVm.SyncFromExternalSettingsIfClean(updated);

        // Editing CustomPreviewSampleText must NOT mark HasUnsavedChanges = true
        settingsVm.CustomPreviewSampleText = "样本行1\n样本行2\n样本行3";
        Assert.False(settingsVm.HasUnsavedChanges);
        Assert.DoesNotContain('\n', settingsVm.PreviewSummarySampleText); // 1-line mode collapses newlines

        settingsVm.SetQuickPasteSummaryMaxLinesCommand.Execute("3");
        Assert.Contains('\n', settingsVm.PreviewSummarySampleText); // 3-line mode preserves newlines
        Assert.True(settingsVm.HasUnsavedChanges);

        // Invalid Accent HEX blocks ApplyOnly even when typography was also modified
        settingsVm.UiFontFamily = "Inter";
        settingsVm.ListFontSize = 19;
        settingsVm.MonoFontSize = 17;
        settingsVm.AccentColorHex = "#BAD";
        await settingsVm.ApplyOnlyCommand.ExecuteAsync(null);
        Assert.Equal(SettingsStatusSeverity.Error, settingsVm.StatusSeverity);
        Assert.Equal(AppSettings.DefaultListFontSize, _historyService.CurrentSettings.ListFontSize);

        // Fix accent HEX and ApplyOnly -> persists, clears dirty flag, and pushes to QuickPaste & Workbench
        settingsVm.SelectAccentPresetCommand.Execute("#33628B");
        var appliedCount = 0;
        settingsVm.SettingsApplied += (_, _) => appliedCount++;
        await settingsVm.ApplyOnlyCommand.ExecuteAsync(null);

        Assert.Equal(1, appliedCount);
        Assert.False(settingsVm.HasUnsavedChanges);
        Assert.Equal(19, quickPasteVm.QuickListFontSize);
        Assert.Equal(17, quickPasteVm.QuickMonoFontSize);
        Assert.Equal(3, quickPasteVm.QuickSummaryMaxLines);
        Assert.Contains('\n', quickPasteVm.Entries[0].QuickPasteDisplaySummary);
        Assert.Equal(19, workbenchVm.QuickListFontSize);
        Assert.Equal(17, workbenchVm.QuickMonoFontSize);

        // Now that SettingsViewModel is clean after ApplyOnly, zooming in QuickPaste flows right back into SettingsViewModel!
        Assert.True(quickPasteVm.AdjustTypographyZoom(+1));
        manualTime.Advance(TimeSpan.FromMilliseconds(260));
        await quickPasteVm.WaitForPendingTypographyPersistAsync();

        Assert.Equal(20, settingsVm.ListFontSize);
        Assert.Equal(18, settingsVm.MonoFontSize);
        Assert.False(settingsVm.HasUnsavedChanges);
    }

    // -------------------------------------------------------------------------
    // 12. Multiline Summary & Zoom Resilience Across Capture, Filter, Search, Pin & Undo
    // -------------------------------------------------------------------------

    [Fact]
    public async Task CrossFeatureLinkage_MultilineSummaryAndZoom_SurviveCaptureSearchFilterPinDeleteUndo()
    {
        var manualTime = new ManualTimeProvider(DateTimeOffset.UtcNow);
        using var vm = new MainWindowViewModel(_historyService, _imageStorage, timeProvider: manualTime, searchDebounceMs: 0);

        await _historyService.CreateManualTextClipAsync("const x = 1;\nconst y = 2;\nreturn x + y;");
        await _historyService.CreateManualTextClipAsync("普通备忘第一行\n普通备忘第二行\n普通备忘第三行");
        await vm.RefreshAsync();

        // Enable 3-line mode + zoom to 17 / 16 px
        vm.SetQuickSummaryMaxLinesCommand.Execute("3");
        vm.AdjustTypographyZoom(+4); // 17 / 16
        manualTime.Advance(TimeSpan.FromMilliseconds(260));
        await vm.WaitForPendingTypographyPersistAsync();

        // 1. New clip added -> HistoryChanged refresh inherits 3-line summary mode
        await _historyService.CreateManualTextClipAsync("新增多行A\n新增多行B\n新增多行C");
        await vm.RefreshAsync();
        Assert.Equal(3, vm.Entries.Count);
        Assert.All(vm.Entries, e => Assert.Contains('\n', e.QuickPasteDisplaySummary));

        // 2. Filter chip ("code") & Search ("备忘") preserve multiline mode and zoom sizes
        vm.SelectQuickChipCommand.Execute("code");
        await vm.RefreshAsync();
        Assert.All(vm.Entries, e => Assert.Contains('\n', e.QuickPasteDisplaySummary));
        Assert.Equal(17, vm.QuickListFontSize);
        Assert.Equal(16, vm.QuickMonoFontSize);

        vm.SelectQuickChipCommand.Execute("all");
        vm.SearchText = "备忘";
        await vm.RefreshAsync();
        var memo = Assert.Single(vm.Entries);
        Assert.Contains('\n', memo.QuickPasteDisplaySummary);
        Assert.Equal("备忘", vm.EffectiveHighlightQuery);

        vm.ClearSearchInputCommand.Execute(null);
        await vm.RefreshAsync();

        // 3. Pin, Delete & Undo Deletion preserve 3-line summary and zoom state
        var target = vm.Entries[0];
        await vm.TogglePinCommand.ExecuteAsync(target);
        await vm.RefreshAsync();
        Assert.All(vm.Entries, e => Assert.Contains('\n', e.QuickPasteDisplaySummary));

        var toDelete = vm.Entries.First(e => !e.IsPinned);
        await vm.DeleteEntryCommand.ExecuteAsync(toDelete);
        Assert.True(vm.HasUndoableDeletion);
        await vm.UndoLastDeletionCommand.ExecuteAsync(null);
        await vm.RefreshAsync();

        Assert.Equal(3, vm.Entries.Count);
        Assert.All(vm.Entries, e => Assert.Contains('\n', e.QuickPasteDisplaySummary));
        Assert.Equal(17, vm.QuickListFontSize);
        Assert.Equal(16, vm.QuickMonoFontSize);
        Assert.Equal(3, vm.QuickSummaryMaxLines);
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

    private sealed class MockFontCatalogProvider(IReadOnlyList<FontFamilyDescriptor> families) : IFontCatalogProvider
    {
        public int CallCount { get; private set; }

        public Task<IReadOnlyList<FontFamilyDescriptor>> GetInstalledFamiliesAsync(CancellationToken ct = default)
        {
            CallCount++;
            return Task.FromResult(families);
        }
    }

    private sealed class ManualTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        private DateTimeOffset _nowUtc = startUtc;
        private readonly object _lock = new();
        private readonly List<ManualTimer> _timers = new();

        public override DateTimeOffset GetUtcNow()
        {
            lock (_lock) return _nowUtc;
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state, dueTime, period);
            lock (_lock) _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan delta)
        {
            List<ManualTimer> toFire;
            lock (_lock)
            {
                _nowUtc += delta;
                toFire = _timers.Where(t => t.IsDue(_nowUtc)).ToList();
            }

            foreach (var timer in toFire)
            {
                timer.Fire();
            }
        }

        private void RemoveTimer(ManualTimer timer)
        {
            lock (_lock) _timers.Remove(timer);
        }

        private sealed class ManualTimer : ITimer
        {
            private readonly ManualTimeProvider _owner;
            private readonly TimerCallback _callback;
            private readonly object? _state;
            private DateTimeOffset? _dueAtUtc;
            private bool _disposed;

            public ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            {
                _owner = owner;
                _callback = callback;
                _state = state;
                _dueAtUtc = dueTime == Timeout.InfiniteTimeSpan ? null : owner.GetUtcNow() + dueTime;
            }

            public bool IsDue(DateTimeOffset nowUtc) => !_disposed && _dueAtUtc.HasValue && nowUtc >= _dueAtUtc.Value;

            public void Fire()
            {
                if (_disposed) return;
                _dueAtUtc = null;
                _callback(_state);
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (_disposed) return false;
                _dueAtUtc = dueTime == Timeout.InfiniteTimeSpan ? null : _owner.GetUtcNow() + dueTime;
                return true;
            }

            public void Dispose()
            {
                _disposed = true;
                _owner.RemoveTimer(this);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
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
