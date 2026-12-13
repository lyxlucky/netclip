using System.Globalization;
using AwesomeAssertions;
using NetClip.App.Converters;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Localization;

[CollectionDefinition("LocalizationGlobal", DisableParallelization = true)]
public sealed class LocalizationGlobalCollectionDefinition;

[Trait(TestCategories.Key, TestCategories.Unit)]
public sealed class LocalizationServiceTests
{
    [Theory]
    [InlineData(AppLanguage.Auto, "zh-CN", AppLanguage.ZhCn)]
    [InlineData(AppLanguage.Auto, "zh-SG", AppLanguage.ZhCn)]
    [InlineData(AppLanguage.Auto, "zh-TW", AppLanguage.ZhCn)]
    [InlineData(AppLanguage.Auto, "zh-Hans", AppLanguage.ZhCn)]
    [InlineData(AppLanguage.Auto, "en-US", AppLanguage.EnUs)]
    [InlineData(AppLanguage.Auto, "en-GB", AppLanguage.EnUs)]
    [InlineData(AppLanguage.Auto, "ja-JP", AppLanguage.EnUs)]
    [InlineData(AppLanguage.Auto, "de-DE", AppLanguage.EnUs)]
    [InlineData(AppLanguage.ZhCn, "en-US", AppLanguage.ZhCn)]
    [InlineData(AppLanguage.EnUs, "zh-CN", AppLanguage.EnUs)]
    public void ResolveEffectiveLanguage_MapsCulturesDeterministically(
        AppLanguage preference,
        string cultureName,
        AppLanguage expected)
    {
        var culture = CultureInfo.GetCultureInfo(cultureName);
        var resolved = LocalizationService.ResolveEffectiveLanguage(preference, culture);
        resolved.Should().Be(expected);
    }

    [Fact]
    public void LocalizationService_IsolatedInstance_SwitchesAndFormatsSafely()
    {
        var svc = new LocalizationService(AppLanguage.ZhCn);
        svc.EffectiveLanguage.Should().Be(AppLanguage.ZhCn);
        svc.ConfiguredLanguage.Should().Be(AppLanguage.ZhCn);
        svc.GetString(LKeys.Common_Save).Should().Be("保存");

        var events = new List<AppLanguage>();
        svc.LanguageChanged += (_, lang) => events.Add(lang);

        // No-op apply with same configured & effective language must not fire LanguageChanged
        svc.ApplyLanguage(AppLanguage.ZhCn);
        events.Should().BeEmpty();

        svc.ApplyLanguage(AppLanguage.EnUs);
        svc.EffectiveLanguage.Should().Be(AppLanguage.EnUs);
        svc.ConfiguredLanguage.Should().Be(AppLanguage.EnUs);
        svc.GetString(LKeys.Common_Save).Should().Be("Save");
        events.Should().Equal(AppLanguage.EnUs);

        // Unknown key falls back to [key] marker without throwing
        svc.GetString("NonExistent.Sample.Key").Should().Be("[NonExistent.Sample.Key]");

        // Malformed format template or mismatched placeholder count must never throw
        var formatted = svc.Format(LKeys.Common_Save, "extra1", "extra2");
        formatted.Should().Be("Save");

        // Fallback chain test: missing key in primary falls back to secondary catalog
        var customSvc = new LocalizationService(
            zhCnCatalog: new Dictionary<string, string> { ["OnlyZh"] = "仅中文", ["Both"] = "双语中" },
            enUsCatalog: new Dictionary<string, string> { ["OnlyEn"] = "Only English", ["Both"] = "Both EN" },
            initialLanguage: AppLanguage.EnUs);
        customSvc.GetString("OnlyZh").Should().Be("仅中文");
        customSvc.GetString("Both").Should().Be("Both EN");
        customSvc.ApplyLanguage(AppLanguage.ZhCn);
        customSvc.GetString("OnlyEn").Should().Be("Only English");
    }

    [Fact]
    public async Task Loc_BeginScopedLanguage_IsolatesAsyncFlowWithoutMutatingGlobalLanguage()
    {
        var originalGlobal = Loc.EffectiveLanguage;
        originalGlobal.Should().Be(AppLanguage.ZhCn);

        using (Loc.BeginScopedLanguage(AppLanguage.EnUs))
        {
            Loc.EffectiveLanguage.Should().Be(AppLanguage.EnUs);
            Loc.T(LKeys.Common_Cancel).Should().Be("Cancel");

            await Task.Delay(5);

            Loc.EffectiveLanguage.Should().Be(AppLanguage.EnUs);
            Loc.T(LKeys.Common_Save).Should().Be("Save");
        }

        Loc.EffectiveLanguage.Should().Be(originalGlobal);
        Loc.T(LKeys.Common_Cancel).Should().Be("取消");
    }

    [Fact]
    public void AppSettingsSanitizer_ClampsInvalidLanguageEnumToAuto()
    {
        var invalid = new AppSettings { Language = (AppLanguage)999 };
        var sanitized = AppSettingsSanitizer.Sanitize(invalid);
        sanitized.Language.Should().Be(AppLanguage.Auto);

        AppSettingsSanitizer.Sanitize(new AppSettings { Language = AppLanguage.ZhCn }).Language.Should().Be(AppLanguage.ZhCn);
        AppSettingsSanitizer.Sanitize(new AppSettings { Language = AppLanguage.EnUs }).Language.Should().Be(AppLanguage.EnUs);
    }

    [Fact]
    public void ScopedEnglish_TranslatesCoreConvertersTrayOcrAndUrlHelpers()
    {
        var now = new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

        using (Loc.BeginScopedLanguage(AppLanguage.EnUs))
        {
            SpecialPasteTransformer.GetDisplayName(SpecialPasteTransform.UpperCase).Should().Be("UPPER CASE");
            ClipboardConverters.FormatRelativeTime(now.AddSeconds(-10), now).Should().Be("Just now");
            ClipboardConverters.FormatRelativeTime(now.AddMinutes(-5), now).Should().Be("5m ago");
            ClipboardConverters.FormatSemanticBadgeLabel(SemanticClipKind.Image).Should().Be("Image");

            var trayTip = TrayStatusFormatter.BuildTrayToolTip(
                new AppSettings { CaptureEnabled = true },
                isActivelyListening: true,
                isTemporarilyPaused: false,
                pausedUntilUtc: null,
                nowUtc: now,
                todayCount: 3,
                totalCount: 12,
                isLanSyncActive: true,
                onlineLanPeerCount: 2,
                activeHotkeyConflictCount: 0,
                hasLanSyncError: false);
            trayTip.Should().Contain("Recording");
            trayTip.Should().Contain("Today 3");
            trayTip.Should().Contain("LAN 2 online");

            OcrProviderMetadata.GetDisplayName(new AppSettings())
                .Should().Contain("Windows");

            var (headline, _, canOverride) = UrlPreviewCardViewModel.DescribePolicyBlock("sensitive_query_param", null);
            headline.Should().Contain("Privacy");
            canOverride.Should().BeTrue();

            var peer = new LanPeer { DeviceName = "Node-1", Host = "10.0.0.2", Port = 23443, IsEnabled = true, IsOnline = true, LatencyMs = 4 };
            peer.StatusSummaryLabel.Should().Contain("Online");
        }

        // Ensure zh-CN remains untouched outside the scope
        SpecialPasteTransformer.GetDisplayName(SpecialPasteTransform.UpperCase).Should().Be("UPPER CASE (全部大写)");
        ClipboardConverters.FormatRelativeTime(now.AddSeconds(-10), now).Should().Be("刚刚");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("自动")]
    [InlineData("自动 (微软雅黑 UI)")]
    [InlineData("Auto")]
    [InlineData("Auto (Microsoft YaHei UI)")]
    public void AutoCjkFallbackSentinels_ResolveIdenticallyAcrossLanguages(string? sentinel)
    {
        AppSettingsSanitizer.IsAutoCjkFallbackSelection(sentinel).Should().BeTrue();
        var sanitized = AppSettingsSanitizer.Sanitize(new AppSettings { CjkFallbackFontFamily = sentinel ?? string.Empty });
        sanitized.CjkFallbackFontFamily.Should().BeEmpty();

        var resolved = ThemeAppearanceService.ResolveCjkPreviewFontFamily(sentinel);
        resolved.Name.Should().Contain("Microsoft YaHei UI");
        resolved.Name.Should().NotContain("Auto");
        resolved.Name.Should().NotContain("自动");

        var catalog = new FontCatalogService();
        var snapshot = new FontCatalogSnapshot(
            [new FontFamilyDescriptor("Microsoft YaHei UI", IsMonospace: false, SupportsCjk: true)],
            isScanned: true);
        catalog.IsFontInstalled(sentinel, snapshot, FontCategory.CjkFallback).Should().BeTrue();
        var choices = catalog.BuildChoices(FontCategory.CjkFallback, snapshot, sentinel);
        choices.Should().NotContain(c => c.SourceKind == FontSourceKind.Missing);
        choices.Should().Contain(c => c.SourceKind == FontSourceKind.Auto && c.Value == string.Empty);
    }

    [Theory]
    [InlineData(null, BlurIntensityTier.High)]
    [InlineData("", BlurIntensityTier.High)]
    [InlineData("Mica", BlurIntensityTier.High)]
    [InlineData("高 (24px)", BlurIntensityTier.High)]
    [InlineData("High (24px)", BlurIntensityTier.High)]
    [InlineData("High", BlurIntensityTier.High)]
    [InlineData("中 (16px)", BlurIntensityTier.Medium)]
    [InlineData("Medium (16px)", BlurIntensityTier.Medium)]
    [InlineData("Medium", BlurIntensityTier.Medium)]
    [InlineData("低 (8px)", BlurIntensityTier.Low)]
    [InlineData("Low (8px)", BlurIntensityTier.Low)]
    [InlineData("Low", BlurIntensityTier.Low)]
    public void GlassAppearanceHelper_ResolveTier_HandlesBilingualAndLegacyValues(string? value, BlurIntensityTier expected)
    {
        GlassAppearanceHelper.ResolveTier(value).Should().Be(expected);
        var levels = GlassAppearanceHelper.ResolveTransparencyLevels(value);
        var expectedTopLevel = expected switch
        {
            BlurIntensityTier.Low => Avalonia.Controls.WindowTransparencyLevel.Transparent,
            BlurIntensityTier.Medium => Avalonia.Controls.WindowTransparencyLevel.Blur,
            _ => Avalonia.Controls.WindowTransparencyLevel.AcrylicBlur
        };
        levels[0].Should().Be(expectedTopLevel);
    }

    [Fact]
    public void ApplyLanguage_Auto_RespectsDefaultSystemCultureOverride_EvenOnEnglishThread()
    {
        var previousUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            // Simulate a GitHub Actions windows-latest runner thread whose UI culture is en-US
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");

            var unpinned = new LocalizationService(AppLanguage.ZhCn);
            unpinned.ApplyLanguage(AppLanguage.Auto);
            unpinned.EffectiveLanguage.Should().Be(AppLanguage.EnUs);

            var pinned = new LocalizationService(AppLanguage.ZhCn)
            {
                DefaultSystemCultureOverride = CultureInfo.GetCultureInfo("zh-CN")
            };
            pinned.ApplyLanguage(AppLanguage.Auto);
            pinned.EffectiveLanguage.Should().Be(AppLanguage.ZhCn);
            pinned.GetString(LKeys.Common_Save).Should().Be("保存");

            using (pinned.BeginScopedLanguage(AppLanguage.Auto))
            {
                pinned.EffectiveLanguage.Should().Be(AppLanguage.ZhCn);
            }

            pinned.GetCatalog(AppLanguage.Auto)[LKeys.Common_Save].Should().Be("保存");
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }
}

[Collection("LocalizationGlobal")]
public sealed class LocalizationGlobalSwitchTests
{
    [Fact]
    [Trait(TestCategories.Key, TestCategories.Unit)]
    public void Loc_ApplyLanguage_FiresGlobalEventAndRestoresCleanly()
    {
        var previous = Loc.ConfiguredLanguage;
        var observed = new List<AppLanguage>();
        void Handler(object? sender, AppLanguage lang) => observed.Add(lang);

        Loc.LanguageChanged += Handler;
        try
        {
            Loc.ApplyLanguage(AppLanguage.EnUs);
            Loc.EffectiveLanguage.Should().Be(AppLanguage.EnUs);
            Loc.T(LKeys.Workbench_WindowTitle).Should().Be("NetClip Main Window");

            Loc.ApplyLanguage(AppLanguage.ZhCn);
            Loc.EffectiveLanguage.Should().Be(AppLanguage.ZhCn);
            Loc.T(LKeys.Workbench_WindowTitle).Should().Be("NetClip 主窗口");

            observed.Should().Equal(AppLanguage.EnUs, AppLanguage.ZhCn);
        }
        finally
        {
            Loc.LanguageChanged -= Handler;
            Loc.ApplyLanguage(previous);
        }
    }

    [Fact]
    [Trait(TestCategories.Key, TestCategories.Integration)]
    public async Task MainWindowViewModel_BlurIntensity_PreservesTierAcrossLanguageHotSwitchWithoutPersisting()
    {
        var previous = Loc.ConfiguredLanguage;
        await using var fixture = await NetClipWorkspaceFixture.CreateAsync("BlurTierI18n");
        await fixture.HistoryService.UpdateSettingsAsync(
            fixture.HistoryService.CurrentSettings with { BlurIntensity = "中 (16px)" });

        var settingsChangedCount = 0;
        void OnSettingsChanged(object? sender, AppSettings _) => Interlocked.Increment(ref settingsChangedCount);
        fixture.HistoryService.SettingsChanged += OnSettingsChanged;

        try
        {
            Loc.ApplyLanguage(AppLanguage.EnUs);
            using var vm = fixture.CreateMainWindowViewModel();

            vm.SelectedBlurIntensity.Should().Be("Medium (16px)");
            settingsChangedCount.Should().Be(0);

            Loc.ApplyLanguage(AppLanguage.ZhCn);
            vm.SelectedBlurIntensity.Should().Be("中 (16px)");
            settingsChangedCount.Should().Be(0);

            Loc.ApplyLanguage(AppLanguage.EnUs);
            vm.SelectedBlurIntensity.Should().Be("Medium (16px)");
            settingsChangedCount.Should().Be(0);
        }
        finally
        {
            fixture.HistoryService.SettingsChanged -= OnSettingsChanged;
            Loc.ApplyLanguage(previous);
        }
    }
}
