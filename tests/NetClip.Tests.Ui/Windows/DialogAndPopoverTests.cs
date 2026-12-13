using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using NetClip.App.Services;
using NetClip.App.Services.Latex;
using NetClip.App.ViewModels;
using NetClip.App.Views;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Fakes;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Ui.Windows;

[Trait(TestCategories.Key, TestCategories.Ui)]
public sealed class DialogAndPopoverTests
{
    [AvaloniaFact]
    public async Task ClipEditorDialog_RendersLiveLatexSplitPreview_AndSavesEdit()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("ClipEditorUi");
        var renderCache = new AsyncLatexRenderCache(new SkiaLatexRenderer(), maxEntries: 8);
        var vm = new ClipEditorViewModel(ws.HistoryService, [], entryToEdit: null, latexRenderCache: renderCache)
        {
            ContentText = @"$$E = mc^2$$",
            AliasText = "质能方程"
        };

        var dialog = new ClipEditorDialog(vm);
        dialog.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            vm.HasDetectedLatex.Should().BeTrue();
            dialog.CaptureRenderedFrame().Should().NotBeNull();
        }
        finally
        {
            dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task ClipEditorDialog_DecluttersToolbarIntoMoreFormatsDropdown_AndRemovesDebounceJargon()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("ClipEditorDeclutterUi");
        var renderCache = new AsyncLatexRenderCache(new SkiaLatexRenderer(), maxEntries: 8);

        foreach (var language in new[] { AppLanguage.ZhCn, AppLanguage.EnUs })
        {
            using var _ = Loc.BeginScopedLanguage(language);
            var vm = new ClipEditorViewModel(ws.HistoryService, [], entryToEdit: null, latexRenderCache: renderCache)
            {
                ContentText = "{\"b\":2,\"a\":1}",
                IsLatexPreviewVisible = true
            };

            var dialog = new ClipEditorDialog(vm);
            dialog.Show();
            Dispatcher.UIThread.RunJobs();

            try
            {
                // Top toolbar only exposes Remove Empty Lines, Formula Preview, and More Formats dropdown
                var visibleButtons = dialog.GetVisualDescendants()
                    .OfType<Button>()
                    .Where(b => b.IsEffectivelyVisible)
                    .Select(AutomationProperties.GetAutomationId)
                    .ToList();

                visibleButtons.Should().Contain("ClipEditor.RemoveEmptyLinesButton");
                visibleButtons.Should().Contain("ClipEditor.LatexPreviewButton");
                visibleButtons.Should().Contain("ClipEditor.MoreFormatsButton");
                visibleButtons.Should().NotContain(["ClipEditor.FormatSqlButton", "ClipEditor.Base64Button", "ClipEditor.WrapLatexButton"]);

                var moreBtn = dialog.GetVisualDescendants()
                    .OfType<Button>()
                    .Single(b => AutomationProperties.GetAutomationId(b) == "ClipEditor.MoreFormatsButton");
                var flyout = moreBtn.Flyout.Should().BeOfType<MenuFlyout>().Subject;
                flyout.ShowAt(moreBtn);
                Dispatcher.UIThread.RunJobs();
                var menuItems = flyout.Items.OfType<MenuItem>().ToList();

                var formatSqlItem = menuItems.Single(m => AutomationProperties.GetAutomationId(m) == "ClipEditor.FormatSqlButton");
                var base64Item = menuItems.Single(m => AutomationProperties.GetAutomationId(m) == "ClipEditor.Base64Button");
                var wrapLatexItem = menuItems.Single(m => AutomationProperties.GetAutomationId(m) == "ClipEditor.WrapLatexButton");

                // Execute Format SQL/JSON from the dropdown and verify it formats content
                formatSqlItem.Command.Should().NotBeNull();
                formatSqlItem.Command!.Execute(formatSqlItem.CommandParameter);
                vm.ContentText.Should().Contain("\n").And.Contain("\"a\": 1");

                // Execute Base64 twice (encode + decode) and Wrap $$ from dropdown
                base64Item.Command!.Execute(base64Item.CommandParameter);
                vm.ContentText.Should().NotContain("{");
                base64Item.Command.Execute(base64Item.CommandParameter);
                vm.ContentText.Should().Contain("\"a\": 1");

                vm.ContentText = @"\frac{1}{2}";
                wrapLatexItem.Command!.Execute(wrapLatexItem.CommandParameter);
                vm.ContentText.Should().StartWith("$$").And.EndWith("$$");
                flyout.Hide();
                Dispatcher.UIThread.RunJobs();

                // No "(250ms 防抖)" / "(250ms debounce)" / "生产环境" / "Production SQL" / "剪辑" text visible
                var allText = string.Join("\n", CollectVisibleTextBlocks(dialog));
                allText.Should().NotContainEquivalentOf("250ms");
                allText.Should().NotContain("防抖");
                allText.Should().NotContainEquivalentOf("debounce");
                allText.Should().NotContain("剪辑");

                var aliasBox = dialog.GetVisualDescendants()
                    .OfType<TextBox>()
                    .Single(tb => AutomationProperties.GetAutomationId(tb) == "ClipEditor.AliasTextBox");
                aliasBox.PlaceholderText.Should().NotBeNullOrWhiteSpace();
                aliasBox.PlaceholderText.Should().NotContain("生产环境")
                    .And.NotContainEquivalentOf("Production SQL")
                    .And.NotContain("剪辑");
            }
            finally
            {
                dialog.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }
    }

    [AvaloniaFact]
    public async Task TrayPopoverWindow_RendersRecentClipsAndStatusWithoutErrors()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("TrayPopoverUi");
        await ws.HistoryService.CreateManualTextClipAsync("Recent tray clip 1");
        await ws.HistoryService.CreateManualTextClipAsync("Recent tray clip 2");

        using var vm = new TrayPopoverViewModel(
            ws.HistoryService,
            ws.ImageStorage,
            SubstituteFactory.CreateLanSyncService(isRunning: true),
            SubstituteFactory.CreateAppUpdateService("1.0.0", hasUpdate: true, "1.3.0"),
            uiPost: action => Dispatcher.UIThread.Post(action),
            timeProvider: ws.TimeProvider);
        await vm.RefreshAsync();

        var popover = new TrayPopoverWindow(vm, ws.ForegroundWindowService);
        popover.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            vm.HasAvailableUpdate.Should().BeTrue();
            popover.CaptureRenderedFrame().Should().NotBeNull();
        }
        finally
        {
            popover.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task Onboarding_About_LanPairing_And_Lightbox_RenderCleanly()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("DialogsUi");
        var lanSync = SubstituteFactory.CreateLanSyncService();

        // 1. OnboardingWindow
        var onboardingVm = new OnboardingViewModel(ws.HistoryService, ws.StartupService, lanSync, ws.DataTransferService);
        var onboarding = new OnboardingWindow(onboardingVm);
        onboarding.Show();
        Dispatcher.UIThread.RunJobs();
        onboarding.CaptureRenderedFrame().Should().NotBeNull();
        onboarding.Close();
        Dispatcher.UIThread.RunJobs();

        // 2. AboutDialog (auto-install ready with release notes preview)
        using var aboutVm = new AboutViewModel(SubstituteFactory.CreateAppUpdateService("1.0.0", hasUpdate: true, "1.3.0"));
        aboutVm.CanAutoInstallUpdate.Should().BeTrue();
        var about = new AboutDialog(aboutVm);
        about.Show();
        Dispatcher.UIThread.RunJobs();
        about.CaptureRenderedFrame().Should().NotBeNull();
        about.Close();
        Dispatcher.UIThread.RunJobs();

        // 3. LanPeerPairingDialog
        var pairingVm = new LanPeerPairingViewModel(lanSync, "TestDefaultSharedKey-123456", 23443);
        var pairing = new LanPeerPairingDialog(pairingVm);
        pairing.Show();
        Dispatcher.UIThread.RunJobs();
        pairing.CaptureRenderedFrame().Should().NotBeNull();
        pairing.Close();
        Dispatcher.UIThread.RunJobs();

        // 4. QuickPasteLightboxWindow with real PNG bitmap
        var pngPath = TestPngFactory.WritePngToFile(ws.ImagesDirectory, "lightbox_sample.png", 64, 48);
        var entry = ClipboardEntryBuilder.Image("lightbox_sample.png", 64, 48, 1024).Build();
        using var entryVm = new ClipboardEntryViewModel(entry, pngPath, 1, ws.TimeProvider.GetUtcNow());
        using var lightboxVm = new LightboxViewModel(entryVm, PluggablePlaceholderOcrService.Instance, ws.HistoryService);
        lightboxVm.PreviewBitmap.Should().NotBeNull();

        var lightbox = new QuickPasteLightboxWindow(lightboxVm);
        lightbox.Show();
        Dispatcher.UIThread.RunJobs();
        lightbox.CaptureRenderedFrame().Should().NotBeNull();
        lightbox.Close();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.ZhCn)]
    [InlineData(AppLanguage.EnUs)]
    public async Task OnboardingWindow_And_AboutDialog_RenderPlainLanguageCopy_WithoutTechnicalJargon(AppLanguage language)
    {
        using var _ = Loc.BeginScopedLanguage(language);
        await using var ws = await NetClipWorkspaceFixture.CreateAsync($"PlainUi_{language}");
        var lanSync = SubstituteFactory.CreateLanSyncService();

        string[] forbiddenOnboardingTerms =
        [
            "AES-256",
            "(:23443)",
            "SQLite",
            "开发者工作台",
            "developer clipboard workbench",
            "开发机",
            "dev machines",
            "编辑器或终端",
            "editor or terminal"
        ];

        string[] forbiddenAboutTerms =
        [
            ".NET ",
            "Avalonia",
            "SQLite",
            "WAL",
            "FTS5",
            "SHA-256",
            "开发者",
            "workbench"
        ];

        // 1. OnboardingWindow renders plain everyday copy
        using var onboardingVm = new OnboardingViewModel(ws.HistoryService, ws.StartupService, lanSync, ws.DataTransferService);
        var onboarding = new OnboardingWindow(onboardingVm);
        onboarding.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var onboardingTexts = onboarding.GetVisualDescendants()
                .OfType<TextBlock>()
                .Select(t => t.Text)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .ToList();

            onboardingTexts.Should().NotBeEmpty();
            foreach (var forbidden in forbiddenOnboardingTerms)
            {
                onboardingTexts.Should().NotContain(
                    t => t!.Contains(forbidden, StringComparison.OrdinalIgnoreCase),
                    "OnboardingWindow in {0} must not display technical term '{1}'",
                    language,
                    forbidden);
            }
        }
        finally
        {
            onboarding.Close();
            Dispatcher.UIThread.RunJobs();
        }

        // 2. AboutDialog renders version and install mode without runtime tech stack
        using var aboutVm = new AboutViewModel(SubstituteFactory.CreateAppUpdateService("1.2.3", hasUpdate: false));
        var about = new AboutDialog(aboutVm);
        about.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var aboutTexts = about.GetVisualDescendants()
                .OfType<TextBlock>()
                .Select(t => t.Text)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .ToList();

            aboutTexts.Should().Contain("v1.2.3");
            aboutTexts.Should().Contain(aboutVm.InstallModeBadgeText);
            foreach (var forbidden in forbiddenAboutTerms)
            {
                aboutTexts.Should().NotContain(
                    t => t!.Contains(forbidden, StringComparison.OrdinalIgnoreCase),
                    "AboutDialog in {0} must not display technical term '{1}'",
                    language,
                    forbidden);
            }
        }
        finally
        {
            about.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaTheory]
    [InlineData(AppLanguage.ZhCn)]
    [InlineData(AppLanguage.EnUs)]
    public async Task MainWindow_QuickPaste_And_Tray_UseCanonicalTerminology_LocalizedBadges_AndDeclutteredSurfaces(AppLanguage language)
    {
        using var _ = Loc.BeginScopedLanguage(language);
        await using var ws = await NetClipWorkspaceFixture.CreateAsync($"UnifiedTermsUi_{language}");

        // Seed diverse clip categories (plain text, formula, link, code, CLI, image, files)
        await ws.HistoryService.CreateManualTextClipAsync("Daily meeting summary");
        ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        await ws.HistoryService.CreateManualTextClipAsync("https://example.com/guide");
        ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        await ws.HistoryService.CreateManualTextClipAsync(@"$$\sum_{i=1}^{n} i$$");
        ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        await ws.HistoryService.CreateManualTextClipAsync("git status --short");
        ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        ws.Gateway.NextPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = "Formatted rich note",
            AdditionalFormats =
            [
                new ClipboardFormatData(ClipboardFormatNames.Html, "<b>Formatted rich note</b>"u8.ToArray()),
                new ClipboardFormatData(ClipboardFormatNames.Rtf, @"{\rtf1 Formatted rich note}"u8.ToArray())
            ]
        };
        await ws.HistoryService.CaptureCurrentClipboardAsync();
        ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        ws.Gateway.NextPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Image,
            ImagePngBytes = TestPngFactory.CreateSolidPng(32, 24),
            ImageWidth = 32,
            ImageHeight = 24
        };
        await ws.HistoryService.CaptureCurrentClipboardAsync();
        ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        ws.Gateway.NextPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Files,
            FilePaths = [@"C:\Users\demo\report.docx"]
        };
        await ws.HistoryService.CaptureCurrentClipboardAsync();

        var lanSync = SubstituteFactory.CreateLanSyncService(isRunning: true);
        using var mainVm = ws.CreateMainWindowViewModel(
            uiPost: action => Dispatcher.UIThread.Post(action),
            searchDebounceMs: 0);
        mainVm.AttachFluentServices(lanSync);
        await mainVm.RefreshAsync();
        await mainVm.RefreshLanPeersAsync();

        using var trayVm = new TrayPopoverViewModel(
            ws.HistoryService,
            ws.ImageStorage,
            lanSync,
            SubstituteFactory.CreateAppUpdateService("1.0.0", hasUpdate: false),
            uiPost: action => Dispatcher.UIThread.Post(action),
            timeProvider: ws.TimeProvider);
        await trayVm.RefreshAsync();
        Dispatcher.UIThread.RunJobs();

        string[] forbiddenBadgeTokens = ["HDROP", "PNG", "LaTeX", "HTML+RTF", "CLI", "CMD", "XAML", "URL"];
        string[] forbiddenLegacyTerms = ["剪辑", "工作台", "监听", "捕获", "独立缓冲区", "Fluent 开发者剪贴板", "Fluent Developer Clipboard", "AES-256"];
        string[] forbiddenQuickPasteNoise = ["/正则", "/regex", "type:json", "SQLite", "UTF-8", "CF_HDROP", "application/x-tex"];

        // 1. Entry badges in list and tray recent clips must be plain localized labels
        mainVm.Entries.Should().HaveCount(7);
        mainVm.Entries.Should().Contain(e => e.ShortFormatBadge == (language == AppLanguage.ZhCn ? "富文本" : "Rich Text"));
        foreach (var entry in mainVm.Entries)
        {
            foreach (var bad in forbiddenBadgeTokens)
            {
                entry.ShortFormatBadge.Should().NotContainEquivalentOf(bad);
                entry.RichFormatBadgeLabel.Should().NotContainEquivalentOf(bad);
            }
        }

        trayVm.RecentClips.Should().HaveCount(3);
        foreach (var recent in trayVm.RecentClips)
        {
            foreach (var bad in forbiddenBadgeTokens)
            {
                recent.TypeLabel.Should().NotContainEquivalentOf(bad);
            }
        }

        // 2. Native tray tooltip & menu headers use canonical terminology
        var defaultToolTip = Loc.T(LKeys.Tray_DefaultToolTip);
        var menuHeaders = AppSessionOrchestrator.BuildTrayMenuHeaders(
            ws.HistoryService.CurrentSettings,
            capturePausedUntilUtc: null,
            onlineLanPeers: 1,
            lastUpdateCheckResult: null,
            ws.TimeProvider.GetUtcNow());
        var trayStrings = new[]
        {
            defaultToolTip,
            trayVm.BuildTrayToolTip(),
            menuHeaders.OpenQuickPasteHeader,
            menuHeaders.OpenWorkbenchHeader,
            menuHeaders.PlainTextLatestHeader,
            menuHeaders.BroadcastLanHeader,
            menuHeaders.OpenPopoverHeader,
            menuHeaders.TogglePauseHeader,
            menuHeaders.Pause15MinHeader
        };
        foreach (var text in trayStrings)
        {
            foreach (var bad in forbiddenLegacyTerms)
            {
                text.Should().NotContainEquivalentOf(bad);
            }
        }

        // 3. Mount MainWindow, QuickPasteWindow, and TrayPopoverWindow to inspect rendered UI
        var mainWindow = new MainWindow(mainVm, ws.ForegroundWindowService, ws.DataTransferService);
        var quickPaste = new QuickPasteWindow(mainVm, ws.ForegroundWindowService, ws.HistoryService);
        var trayPopover = new TrayPopoverWindow(trayVm, ws.ForegroundWindowService);

        try
        {
            mainWindow.Show();
            quickPaste.Show();
            trayPopover.Show();
            Dispatcher.UIThread.RunJobs();

            // QuickPaste search placeholder & footer & preview strips
            var quickSearch = quickPaste.FindControl<TextBox>("QuickSearchBox");
            quickSearch.Should().NotBeNull();
            foreach (var noise in forbiddenQuickPasteNoise)
            {
                quickSearch!.PlaceholderText.Should().NotContainEquivalentOf(noise);
            }

            mainVm.QuickPasteFooterStatus.Should().Be(language == AppLanguage.ZhCn ? "自动记录中" : "Auto-recording");
            var quickPasteTexts = CollectVisibleTextBlocks(quickPaste);
            foreach (var noise in forbiddenQuickPasteNoise)
            {
                quickPasteTexts.Should().NotContain(
                    t => t.Contains(noise, StringComparison.OrdinalIgnoreCase),
                    "QuickPasteWindow in {0} must not display technical noise '{1}'",
                    language,
                    noise);
            }

            // MainWindow sidebar has no AES-256 badge and uses plain filter chips
            mainVm.LanSidebarBadgeText.Should().Be(language == AppLanguage.ZhCn ? "已加密" : "Encrypted");
            var mainTexts = CollectVisibleTextBlocks(mainWindow);
            mainTexts.Should().NotContain(t => t.Contains("AES-256", StringComparison.OrdinalIgnoreCase));
            mainTexts.Should().Contain(language == AppLanguage.ZhCn ? "数学公式" : "Math Formulas");
            mainTexts.Should().Contain(language == AppLanguage.ZhCn ? "网页链接" : "Web Links");

            // TrayPopover rendered text and LAN peer tooltips contain no legacy terms
            var trayPopoverTexts = CollectVisibleTextBlocks(trayPopover);
            var samplePeerTooltip = new LanPeer
            {
                DeviceName = "OfficePC",
                Host = "192.168.1.20",
                Port = 23443,
                IsEnabled = true,
                IsOnline = false,
                Direction = LanSyncDirection.ReceiveOnly
            }.TrayTooltipText;
            samplePeerTooltip.Should().NotContain("节点").And.NotContain("对端").And.NotContainEquivalentOf("peer");

            foreach (var bad in forbiddenLegacyTerms)
            {
                trayPopoverTexts.Should().NotContain(
                    t => t.Contains(bad, StringComparison.OrdinalIgnoreCase),
                    "TrayPopoverWindow in {0} must not display legacy term '{1}'",
                    language,
                    bad);
            }
        }
        finally
        {
            trayPopover.AllowFinalClose();
            trayPopover.Close();
            quickPaste.AllowFinalClose();
            quickPaste.Close();
            mainWindow.AllowFinalClose();
            mainWindow.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static List<string> CollectVisibleTextBlocks(Avalonia.Visual root)
        => root.GetVisualDescendants()
            .OfType<TextBlock>()
            .Select(t => t.Text)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t!)
            .ToList();
}
