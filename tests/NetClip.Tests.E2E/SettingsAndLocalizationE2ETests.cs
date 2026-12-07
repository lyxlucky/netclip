using AwesomeAssertions;
using NetClip.App.Services;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.TestKit.Traits;
using NetClip.Tests.E2E.Harness;
using NetClip.Tests.E2E.PageObjects;
using Xunit;

namespace NetClip.Tests.E2E;

[Trait(TestCategories.Key, TestCategories.E2E)]
public sealed class SettingsAndLocalizationE2ETests
{
    [Fact]
    public async Task Settings_UpdateAppearanceAndOcrProvider_PersistsAcrossRelaunch()
    {
        using var session = NetClipAppSession.Create();
        await session.SeedDatabaseAsync(
            settings: NetClipAppSession.CreateIsolatedWorkbenchSettings(AppLanguage.EnUs));

        session.Launch();
        var workbench = WorkbenchPage.WaitFor(session);

        workbench.ClickOpenSettings();
        var settings = SettingsPage.WaitFor(session);

        // Navigate across tabs to exercise lazy tab instantiation
        settings.SelectHotkeysTab();
        settings.SelectPrivacyTab();
        settings.SelectStorageTab();

        // Appearance tab -> switch to Dark theme
        settings.SelectAppearanceTab();
        settings.SelectDarkTheme();

        // OCR tab -> select Baidu Cloud OCR; saving without credentials must be blocked by validation
        settings.SelectOcrTab();
        settings.SelectOcrBaidu();

        FlaUiExtensions.WaitUntil(() => settings.HasUnsavedChangesBadge(), TimeSpan.FromSeconds(5))
            .Should().BeTrue("modifying settings should show the Unsaved Changes badge");

        settings.ClickSaveAndClose();
        FlaUiExtensions.WaitUntil(() => settings.HasErrorStatusBanner(), TimeSpan.FromSeconds(5))
            .Should().BeTrue("saving Baidu Cloud OCR without credentials must show an inline validation error");

        // Supply credentials and save cleanly
        settings.SetBaiduCredentials("demo-baidu-api-key-1234", "demo-baidu-secret-key-5678");
        settings.ClickSaveAndClose();
        session.WaitForWindowClosed(SettingsPage.WindowAutomationId).Should().BeTrue(
            "Save & Close should dismiss SettingsWindow once credentials are valid");

        var saved = await session.ReadSettingsAsync();
        saved.ThemeMode.Should().Be(AppThemeMode.Dark);
        saved.OcrProvider.Should().Be(OcrProviderKind.BaiduCloud);

        // Relaunch NetClip against the exact same isolated data directory and verify persistence
        session.StopProcess();
        session.Launch();

        var relaunchedWorkbench = WorkbenchPage.WaitFor(session);
        relaunchedWorkbench.TitleText.Should().NotBeNullOrWhiteSpace();

        var reloaded = await session.ReadSettingsAsync();
        reloaded.ThemeMode.Should().Be(AppThemeMode.Dark);
        reloaded.OcrProvider.Should().Be(OcrProviderKind.BaiduCloud);
    }

    [Fact]
    public async Task Settings_LiveLanguageHotSwitch_UpdatesRenderedWorkbenchImmediately()
    {
        using var session = NetClipAppSession.Create();
        await session.SeedDatabaseAsync(
            settings: NetClipAppSession.CreateIsolatedWorkbenchSettings(AppLanguage.EnUs));

        session.Launch();
        var workbench = WorkbenchPage.WaitFor(session);
        var englishTitle = workbench.TitleText;
        englishTitle.Should().Contain("NetClip");

        workbench.ClickOpenSettings();
        var settings = SettingsPage.WaitFor(session);

        // LanguageOptions order: 0 = Auto, 1 = zh-CN, 2 = en-US
        settings.SelectLanguageByIndex(1);
        settings.ClickSaveAndClose();
        session.WaitForWindowClosed(SettingsPage.WindowAutomationId).Should().BeTrue();

        var switched = FlaUiExtensions.WaitUntil(
            () => !string.Equals(workbench.TitleText, englishTitle, StringComparison.Ordinal) &&
                  workbench.TitleText.Contains("工作台", StringComparison.Ordinal),
            TimeSpan.FromSeconds(6));
        switched.Should().BeTrue(
            $"switching language to zh-CN should hot-update the live Workbench title to Chinese (actual='{workbench.TitleText}')");

        var saved = await session.ReadSettingsAsync();
        saved.Language.Should().Be(AppLanguage.ZhCn);
    }

    [Fact]
    public async Task Settings_OpenAboutDialogAndDiscardUnsavedChangesGuard_WorksEndToEnd()
    {
        using var session = NetClipAppSession.Create();
        await session.SeedDatabaseAsync(
            settings: NetClipAppSession.CreateIsolatedWorkbenchSettings(AppLanguage.EnUs));

        session.Launch();
        var workbench = WorkbenchPage.WaitFor(session);

        workbench.ClickOpenSettings();
        var settings = SettingsPage.WaitFor(session);

        // Open AboutDialog from General tab, inspect version badge dynamically, then close
        settings.ClickOpenAbout();
        var about = AboutPage.WaitFor(session);
        about.VersionText.Should().Contain($"v{AppVersionHelper.GetAppVersion()}");
        about.ClickClose();
        session.WaitForWindowClosed(AboutPage.WindowAutomationId).Should().BeTrue(
            "closing AboutDialog should dismiss it cleanly");

        // Make an unsaved change (switch theme to Dark), click Cancel -> verify Discard confirmation guard
        settings.SelectAppearanceTab();
        settings.SelectDarkTheme();
        FlaUiExtensions.WaitUntil(() => settings.HasUnsavedChangesBadge(), TimeSpan.FromSeconds(5))
            .Should().BeTrue();

        settings.ClickCancel();
        settings.ClickDiscardAndClose();

        session.WaitForWindowClosed(SettingsPage.WindowAutomationId).Should().BeTrue(
            "confirming Discard & Close should close SettingsWindow");

        var persisted = await session.ReadSettingsAsync();
        persisted.ThemeMode.Should().Be(AppThemeMode.Light,
            "discarded changes must NOT be persisted to SQLite");
    }

    [Fact]
    public async Task Settings_CrossTabSearch_FindsAndJumpsToOcrTab()
    {
        using var session = NetClipAppSession.Create();
        await session.SeedDatabaseAsync(
            settings: NetClipAppSession.CreateIsolatedWorkbenchSettings(AppLanguage.EnUs));

        session.Launch();
        var workbench = WorkbenchPage.WaitFor(session);

        workbench.ClickOpenSettings();
        var settings = SettingsPage.WaitFor(session);

        // Search for "baidu" from General tab -> search results appear -> invoke first result via UIA -> jumps to OCR tab
        settings.SetSettingsSearchQuery("baidu");
        var firstResultButton = settings.Window.WaitById("Settings.SearchResultButton", TimeSpan.FromSeconds(6));
        firstResultButton.InvokeElement();

        // Jumping to OCR tab materializes the OCR provider cards
        var baiduCard = settings.Window.WaitById("Settings.Ocr.BaiduButton", TimeSpan.FromSeconds(6));
        baiduCard.Should().NotBeNull("invoking an OCR search result should jump to the OCR tab and materialize provider cards");
    }

    [Fact]
    public async Task Settings_ApplyWithoutClosing_LanAndCloudOcrTabs_AndStartMinimizedPersistence_WorksEndToEnd()
    {
        using var session = NetClipAppSession.Create();
        await session.SeedDatabaseAsync(
            settings: NetClipAppSession.CreateIsolatedWorkbenchSettings(AppLanguage.EnUs));

        session.Launch();
        var workbench = WorkbenchPage.WaitFor(session);

        workbench.ClickOpenSettings();
        var settings = SettingsPage.WaitFor(session);

        // Exercise LAN Sync tab and all Cloud OCR provider sub-views (Tencent / Aliyun / Windows)
        settings.SelectLanTab();
        settings.SelectOcrTab();
        settings.SelectOcrTencent();
        settings.SelectOcrAliyun();
        settings.SelectOcrWindows();

        // Switch back to General tab, toggle StartMinimizedToTray, and click Apply (must persist while keeping dialog open)
        settings.SelectGeneralTab();
        settings.ToggleStartMinimized(true);

        FlaUiExtensions.WaitUntil(() => settings.HasUnsavedChangesBadge(), TimeSpan.FromSeconds(5))
            .Should().BeTrue("toggling StartMinimized should mark settings dirty");

        settings.ClickApply();

        FlaUiExtensions.WaitUntil(() => !settings.HasUnsavedChangesBadge(), TimeSpan.FromSeconds(6))
            .Should().BeTrue("clicking Apply should clear the Unsaved Changes badge while keeping SettingsWindow open");

        var applied = await session.ReadSettingsAsync();
        applied.StartMinimizedToTray.Should().BeTrue("Apply should persist StartMinimizedToTray to SQLite immediately");

        // Closing after Apply should not trigger discard prompt since changes are clean
        settings.ClickCancel();
        session.WaitForWindowClosed(SettingsPage.WindowAutomationId).Should().BeTrue(
            "closing SettingsWindow after Apply should dismiss immediately without discard prompt");
    }
}
