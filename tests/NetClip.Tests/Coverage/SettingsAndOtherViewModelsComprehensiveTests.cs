using AwesomeAssertions;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Fakes;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace NetClip.Tests.Coverage;

[Trait(TestCategories.Key, TestCategories.Unit)]
public sealed class SettingsAndOtherViewModelsComprehensiveTests
{
    [Fact]
    public async Task SettingsViewModel_AllSevenTabs_CoverUncoveredCommandsAndValidation()
    {
        await using var fx = await NetClipWorkspaceFixture.CreateAsync("SettingsAll");
        var lan = Substitute.For<ILanSyncService>();
        lan.GetPeersAsync(Arg.Any<CancellationToken>()).Returns([]);
        lan.GetRecentTransferLogs().Returns([]);
        var urlPrev = Substitute.For<IUrlPreviewService>();
        urlPrev.GetCacheStatsAsync(Arg.Any<CancellationToken>()).Returns(new UrlPreviewCacheStats(3, 4096));
        var ocr = Substitute.For<IOcrManagerService>();
        var logCtrl = Substitute.For<ILoggingControlService>();
        logCtrl.LogsDirectory.Returns(fx.LogsDirectory);
        logCtrl.EffectiveLevel.Returns(AppLogLevelOption.Information);
        logCtrl.GetLogStorageSummary().Returns(new LogStorageSummary(fx.LogsDirectory, 2, 1024));
        logCtrl.CleanupHistoricalLogs().Returns(2);

        using var vm = fx.CreateSettingsViewModel(
            lanSyncService: lan,
            urlPreviewService: urlPrev,
            loggingControl: logCtrl,
            ocrManagerService: ocr);
        await vm.RefreshDynamicMetricsAsync();

        // 1. Storage tab: ExportDiagnosticsBundleAsync, Compact, ClearUnpinned, CleanupHistoricalLogs, URL preview error, Custom DB path & Migrate
        var diagZip = Path.Combine(fx.TempDirectory, "settings_diag.zip");
        await vm.ExportDiagnosticsBundleAsync(diagZip);
        File.Exists(diagZip).Should().BeTrue();

        await vm.CompactDatabaseCommand.ExecuteAsync(null);
        await fx.HistoryService.CreateManualTextClipAsync("clear-me-from-settings");
        await vm.ConfirmClearUnpinnedCommand.ExecuteAsync(null);
        vm.CleanupHistoricalLogsCommand.Execute(null);
        logCtrl.Received(1).CleanupHistoricalLogs();

        // Trigger LoggingStateChanged to refresh EffectiveLogStatusBadge
        logCtrl.LoggingStateChanged += Raise.Event();
        vm.EffectiveLogStatusBadge.Should().NotBeNullOrWhiteSpace();

        // ClearUrlPreviewCache exception path
        urlPrev.ClearCacheAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new IOException("cache busy"));
        await vm.ClearUrlPreviewCacheCommand.ExecuteAsync(null);

        // Custom DB path & migrate overwrite confirmation flow
        var newDbTarget = Path.Combine(fx.TempDirectory, "custom_sub", "custom.db");
        vm.DatabaseFilePath = newDbTarget;
        await vm.ApplyCustomDatabasePathCommand.ExecuteAsync(null);
        await File.WriteAllBytesAsync(newDbTarget, []);
        await vm.RequestMigrateCustomDatabasePathAsync(newDbTarget);
        if (vm.IsConfirmingOverwriteMigrateDb)
        {
            vm.CancelOverwriteMigrateDbCommand.Execute(null);
            await vm.RequestMigrateCustomDatabasePathAsync(newDbTarget);
            await vm.ConfirmOverwriteMigrateDbCommand.ExecuteAsync(null);
        }

        // 2. LAN Sync tab: TestLanPeer (ok & fail), RetryLanPeerConnection, EditActiveErrorLanPeer, CancelRegenerate, RefreshLanHosts
        var peer = new LanPeer { Id = 11, DeviceName = "DeskB", Host = "10.0.0.12", Port = 23443, SharedKey = "SecretKey_12345678", IsEnabled = true };
        lan.GetPeersAsync(Arg.Any<CancellationToken>()).Returns([peer]);
        lan.TestHandshakeAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new LanHandshakeResult(true, "DeskB", "fp123", 4, RemoteDeviceId: "dev-b"));
        await vm.TestLanPeerCommand.ExecuteAsync(peer);

        lan.TestHandshakeAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new LanHandshakeResult(false, ErrorCode: "TIMEOUT", ErrorMessage: "timed out"));
        await vm.TestLanPeerCommand.ExecuteAsync(peer);

        lan.LastError.Returns(new LanSyncErrorState(11, "DeskB", "10.0.0.12:23443", "TIMEOUT", "timed out", DateTimeOffset.UtcNow));
        await vm.RetryLanPeerConnectionCommand.ExecuteAsync(null);
        LanPeer? editPeerRequested = null;
        vm.RequestEditLanPeer += (_, p) => editPeerRequested = p;
        vm.EditLanPeerCommand.Execute(peer);
        editPeerRequested.Should().Be(peer);
        vm.EditActiveErrorLanPeerCommand.Execute(null);
        vm.CancelRegenerateSharedKeyCommand.Execute(null);
        vm.RefreshLanHostsCommand.Execute(null);

        // 3. General tab: AutoRule create/edit validation & inline group creation
        var grp = await fx.HistoryService.CreateGroupAsync("RuleGrp", "", "folder", "secondary");
        await vm.RefreshDynamicMetricsAsync();
        vm.BeginCreateAutoRuleCommand.Execute(null);
        vm.NewAutoRuleName = "";
        await vm.SaveAutoRuleCommand.ExecuteAsync(null); // empty name warning
        vm.NewAutoRuleName = "MyRegexRule";
        vm.SelectedAutoRuleTargetGroup = vm.AvailableGroups.First(g => g.Id == grp.Id);
        vm.NewAutoRulePattern = "";
        await vm.SaveAutoRuleCommand.ExecuteAsync(null); // empty pattern warning
        vm.SelectedAutoRuleConditionIndex = 1; // Regex
        vm.NewAutoRulePattern = "[bad";
        await vm.SaveAutoRuleCommand.ExecuteAsync(null); // invalid regex warning
        vm.NewAutoRulePattern = "^hello";
        await vm.SaveAutoRuleCommand.ExecuteAsync(null);
        vm.AutoRules.Should().Contain(r => r.Name == "MyRegexRule");
        var ruleVm = vm.AutoRules.First(r => r.Name == "MyRegexRule");
        vm.BeginEditAutoRuleCommand.Execute(ruleVm);
        await vm.SaveAutoRuleCommand.ExecuteAsync(null);

        // 4. OCR tab: TestOcrConnection across success, failure, canceled, exception + timeout setter
        vm.OcrRequestTimeoutSecondsInput = 25;
        ocr.TestConnectionAsync(Arg.Any<AppSettings>(), Arg.Any<CancellationToken>())
            .Returns(new OcrConnectionTestResult(true, "WinOCR", 12, "OK", "hello"));
        await vm.TestOcrConnectionCommand.ExecuteAsync(null);

        ocr.TestConnectionAsync(Arg.Any<AppSettings>(), Arg.Any<CancellationToken>())
            .Returns(new OcrConnectionTestResult(false, "WinOCR", 12, "Auth failed", ErrorCode: "AUTH"));
        await vm.TestOcrConnectionCommand.ExecuteAsync(null);

        ocr.TestConnectionAsync(Arg.Any<AppSettings>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new OperationCanceledException());
        await vm.TestOcrConnectionCommand.ExecuteAsync(null);

        ocr.TestConnectionAsync(Arg.Any<AppSettings>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("net fail"));
        await vm.TestOcrConnectionCommand.ExecuteAsync(null);

        // 5. Appearance tab: custom fonts, font sizes, density, weight, theme, accent, latex DPI, refresh fonts
        vm.FontSearchQuery = "Consolas";
        vm.ApplySearchAsCustomUiFontCommand.Execute(null);
        vm.ApplySearchAsCustomCjkFontCommand.Execute(null);
        vm.ApplySearchAsCustomMonoFontCommand.Execute(null);
        vm.IncreaseListFontSizeCommand.Execute(null);
        vm.DecreaseListFontSizeCommand.Execute(null);
        vm.IncreaseMonoFontSizeCommand.Execute(null);
        vm.DecreaseMonoFontSizeCommand.Execute(null);
        vm.IncreaseLatexFontSizeCommand.Execute(null);
        vm.DecreaseLatexFontSizeCommand.Execute(null);
        vm.SetThemeModeCommand.Execute("dark");
        vm.SelectAccentPresetCommand.Execute("#0D9488");
        vm.SetListFontWeightCommand.Execute("medium");
        vm.SetRowDensityCommand.Execute("compact");
        vm.SetQuickPasteSummaryMaxLinesCommand.Execute("2");
        vm.SetLatexExportDpiCommand.Execute("3");
        await vm.RefreshSystemFontsCommand.ExecuteAsync(null);
        vm.ResetTypographyToDefaultsCommand.Execute(null);

        // 6. Hotkeys tab: CommitRecordedHotkey & ClearHotkey
        vm.CommitRecordedHotkey("");
        vm.StartRecordingHotkeyCommand.Execute("primary");
        vm.CommitRecordedHotkey("INVALID");
        vm.CommitRecordedHotkey("Ctrl+Alt+V");
        vm.StartRecordingHotkeyCommand.Execute("in_quick");
        vm.CommitRecordedHotkey("Alt+1");
        vm.StartRecordingHotkeyCommand.Execute("in_pin");
        vm.CommitRecordedHotkey("Ctrl+1"); // reserved conflict
        vm.ClearHotkeyCommand.Execute("pause_capture");

        // 7. Privacy & Base overlays
        vm.NewIgnoredPreviewDomainText = "*.corp.local";
        vm.AddIgnoredPreviewDomainCommand.Execute(null);
        vm.RemoveIgnoredPreviewDomainCommand.Execute("*.corp.local");
        vm.BeginResetAllDefaultsCommand.Execute(null);
        vm.TryDismissTopTransientOverlay().Should().BeTrue();
        vm.CancelResetAllDefaultsCommand.Execute(null);
        vm.ContinueEditingCommand.Execute(null);
        vm.DismissStatusBannerCommand.Execute(null);
    }

    [Fact]
    public async Task TrayPopover_UrlPreviewCard_Entry_LanPairing_About_Lightbox_AndOnboarding_CoverUncoveredBranches()
    {
        await using var fx = await NetClipWorkspaceFixture.CreateAsync("OtherVms");
        var lan = Substitute.For<ILanSyncService>();
        lan.GetPeersAsync(Arg.Any<CancellationToken>()).Returns([]);

        // 1. TrayPopoverViewModel & TrayRecentClipItem
        using var trayVm = new TrayPopoverViewModel(fx.HistoryService, fx.ImageStorage, lan, null, a => a(), fx.TimeProvider);
        await fx.HistoryService.CreateManualTextClipAsync(@"$$x^2 + y^2 = 1$$");
        await trayVm.RefreshAsync();

        var latexRecent = new TrayRecentClipItem(ClipboardEntryBuilder.Latex().Build(), null, a => a());
        latexRecent.TypeLabel.Should().Be("LaTeX");
        latexRecent.TooltipText.Should().NotBeNullOrWhiteSpace();
        latexRecent.AutomationLabel.Should().NotBeNullOrWhiteSpace();
        latexRecent.RefreshLocalization();

        var longTextRecent = new TrayRecentClipItem(ClipboardEntryBuilder.Text(new string('A', 120)).Build(), null, a => a());
        longTextRecent.SingleLineSummary.Should().EndWith("…");
        var emptyRecent = new TrayRecentClipItem(new ClipboardEntry { ContentType = ClipboardContentType.Text, TextContent = "   ", PreviewText = "   " }, null, a => a());
        emptyRecent.SingleLineSummary.Should().NotBeNullOrWhiteSpace();

        trayVm.BuildTrayToolTip().Should().NotBeNullOrWhiteSpace();
        var plainRes = await trayVm.ExecuteLatestPlainTextAsync(allowAutoPaste: false);
        plainRes.Should().BeTrue();
        await trayVm.ToggleMonitoringCaptureCommand.ExecuteAsync(null);
        await trayVm.ToggleMonitoringCaptureCommand.ExecuteAsync(null);
        await trayVm.PauseIndefinitelyCommand.ExecuteAsync(null);
        trayVm.PauseForMinutesCommand.Execute(5);
        fx.TimeProvider.Advance(TimeSpan.FromMinutes(6));
        trayVm.RefreshCountdownTick();

        await trayVm.RequestClearUnpinnedCommand.ExecuteAsync(null);
        trayVm.CancelClearUnpinnedCommand.Execute(null);

        await fx.HistoryService.UpdateSettingsAsync(fx.HistoryService.CurrentSettings with { LanSyncEnabled = true, LanSyncSharedKey = "SecretKey_12345678" });
        lan.IsRunning.Returns(true);
        var peer = new LanPeer { Id = 1, DeviceName = "Peer1", Host = "10.0.0.2", Port = 23443, SharedKey = "SecretKey_12345678", IsEnabled = true, IsOnline = true };
        lan.GetPeersAsync(Arg.Any<CancellationToken>()).Returns([peer]);
        await trayVm.RefreshAsync();
        lan.SendClipToPeerAsync(peer, Arg.Any<ClipboardEntry>(), Arg.Any<CancellationToken>()).Returns((true, (string?)null, (string?)null));
        lan.BroadcastClipAsync(Arg.Any<ClipboardEntry>(), Arg.Any<CancellationToken>()).Returns((1, 0));
        (await trayVm.SendLatestClipToLanPeerWithResultAsync(peer)).Succeeded.Should().BeTrue();
        (await trayVm.BroadcastLatestClipWithResultAsync()).Succeeded.Should().BeTrue();

        // 2. UrlPreviewCardViewModel across all states, block reasons, content types, failure codes & commands
        var callbacks = 0;
        var cardVm = new UrlPreviewCardViewModel(
            requestFetch: _ => callbacks++,
            requestRefresh: () => callbacks++,
            requestCancel: () => callbacks++,
            requestOpen: () => callbacks++,
            requestCopyClean: () => callbacks++,
            requestCopyMarkdown: () => callbacks++);
        UrlCanonicalizer.TryParse("https://example.com/a?token=secret123&utm_source=x", out var parsedUrl).Should().BeTrue();
        cardVm.ApplyL1Details(parsedUrl!, UrlPreviewFetchMode.Manual);
        cardVm.QueryParams.First(p => p.IsSensitive).DisplayValue.Should().Be("••••••••");
        cardVm.QueryParams.First(p => p.IsSensitive).ToggleRevealCommand.Execute(null);
        cardVm.QueryParams.First(p => p.IsSensitive).DisplayValue.Should().Be("secret123");

        foreach (var reason in new[] { "ignored_domain", "loopback", "private_network", "private_ipv4", "private_ipv6", "link_local", "cgnat", "redirect_downgrade", "preview_disabled", "sensitive_query_param", "other" })
        {
            cardVm.ApplyRecord(new UrlPreviewRecord { Status = UrlPreviewStatus.BlockedByPolicy, ErrorCode = reason, CanonicalUrl = parsedUrl!.CleanUrl }, _ => null, fx.TimeProvider.GetUtcNow());
            cardVm.RefreshLocalization();
        }

        foreach (var mime in new[] { "application/zip", "application/json", "text/plain", "image/png", "video/mp4", "audio/mpeg", null })
        {
            cardVm.ApplyRecord(new UrlPreviewRecord { Status = UrlPreviewStatus.NonHtmlResource, ContentType = mime, ContentLength = 2048 }, _ => null, fx.TimeProvider.GetUtcNow());
            cardVm.RefreshLocalization();
        }

        foreach (var errCode in new[] { "too_many_redirects", "redirect_loop", "network_error", "unknown_err" })
        {
            cardVm.ApplyRecord(new UrlPreviewRecord { Status = UrlPreviewStatus.Failed, ErrorCode = errCode, HttpStatusCode = 502 }, _ => null, fx.TimeProvider.GetUtcNow());
            cardVm.RefreshLocalization();
        }

        cardVm.LoadPreviewCommand.Execute(null);
        cardVm.ForceLoadSensitiveCommand.Execute(null);
        cardVm.RefreshPreviewCommand.Execute(null);
        cardVm.CancelLoadingCommand.Execute(null);
        cardVm.OpenUrlCommand.Execute(null);
        cardVm.CopyCleanUrlCommand.Execute(null);
        cardVm.CopyMarkdownLinkCommand.Execute(null);
        callbacks.Should().Be(7);

        // 3. ClipboardEntryViewModel computed properties
        var richEntryVm = new ClipboardEntryViewModel(
            ClipboardEntryBuilder.Text("hello").WithAvailableFormats(ClipboardFormatNames.Html, ClipboardFormatNames.Rtf).WithHotkey("Ctrl+Alt+1").Build() with
            {
                NeverAutoDelete = true,
                IsPinned = true,
                IsFromLan = true,
                OriginDeviceName = "MacBook",
                OriginDeviceIp = "10.0.0.8",
                PasteCount = 5,
                GroupId = 1,
                GroupName = "Dev"
            },
            fullImagePath: null,
            quickIndex: 1,
            nowUtc: fx.TimeProvider.GetUtcNow());
        richEntryVm.RichFormatBadgeLabel.Should().Be("HTML+RTF");
        richEntryVm.CleanupProtectionLabel.Should().NotBeNullOrWhiteSpace();
        richEntryVm.ShortcutWithPinStatus.Should().NotBeNullOrWhiteSpace();
        richEntryVm.SourceAndKindLine.Should().NotBeNullOrWhiteSpace();
        richEntryVm.LeadingIconKey.Should().NotBeNullOrWhiteSpace();
        richEntryVm.QuickPasteMetaLine.Should().Contain("MacBook");

        // 4. LanPeerPairingViewModel
        lan.TestHandshakeAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new LanHandshakeResult(true, "RemotePC", "fp-abc", 9, RemoteDeviceId: "id-99"));
        using var pairingVm = new LanPeerPairingViewModel(lan, "SharedKey_12345678", 23443);
        var discovered = new DiscoveredPeerItemViewModel(new DiscoveredLanPeer("RemotePC", "192.168.1.9", 23443, "Windows", "1.0.0", 5));
        discovered.RefreshLocalization();
        pairingVm.SelectDiscoveredPeerCommand.Execute(discovered);
        await pairingVm.TestHandshakeCommand.ExecuteAsync(null);
        pairingVm.IsHandshakeVerified.Should().BeTrue();
        pairingVm.SetDirectionCommand.Execute("send");
        pairingVm.BuildLocalPairingCode("192.168.1.5").Should().StartWith("NC2-");
        pairingVm.TargetHost = "";
        await pairingVm.AddAndTrustPeerCommand.ExecuteAsync(null); // empty host validation

        // 5. AboutViewModel download & install capability badges
        var updater = Substitute.For<IAppUpdateService>();
        updater.CurrentVersion.Returns("1.0.0");
        updater.GetInstallCapability().Returns(new UpdateInstallCapability(UpdateInstallMode.InnoUser, true, false, fx.TempDirectory, "ok"));
        var checkWithUpdate = new UpdateCheckResult(
            true, true, "1.0.0", "2.0.0", "https://github.com/lyxlucky/netclip/releases/tag/v2.0.0", "notes", "new",
            new UpdateAssetInfo("setup.exe", "https://github.com/a/b/setup.exe", 1024, new string('a', 64)));
        updater.CheckForUpdatesAsync(Arg.Any<CancellationToken>()).Returns(checkWithUpdate);
        updater.DownloadAndVerifyUpdateAsync(Arg.Any<UpdateCheckResult>(), Arg.Any<IProgress<UpdateDownloadProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var p = ci.ArgAt<IProgress<UpdateDownloadProgress>?>(1);
                p?.Report(new UpdateDownloadProgress(512, null, null));
                p?.Report(new UpdateDownloadProgress(1024, 1024, 100));
                return Task.FromResult(new UpdateDownloadResult(false, null, null, "checksum failed"));
            });
        using var aboutVm = new AboutViewModel(updater, fx.StoragePaths);
        await aboutVm.CheckForUpdatesCommand.ExecuteAsync(null);
        await aboutVm.DownloadAndInstallUpdateCommand.ExecuteAsync(null);
        aboutVm.CancelDownloadCommand.Execute(null);
        aboutVm.InstallModeBadgeText.Should().NotBeNullOrWhiteSpace();

        // 6. LightboxViewModel OCR & zoom commands (pass null imagePath so Bitmap decode is skipped outside Avalonia headless app)
        var lbOcr = Substitute.For<IOcrManagerService>();
        lbOcr.ProviderName.Returns("MockOCR");
        lbOcr.IsConfigured.Returns(true);
        lbOcr.RecognizeAsync(Arg.Any<byte[]>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new OcrExtractionResult(true, true, "Lightbox OCR", 1, "MockOCR", FromCache: true));
        var lbEntry = new ClipboardEntryViewModel(ClipboardEntryBuilder.Image("lb_cov.png", 32, 24).Build(), null, 0, fx.TimeProvider.GetUtcNow());
        using var lbVm = new LightboxViewModel(lbEntry, lbOcr, fx.HistoryService);
        await lbVm.RunOcrAsync();
        lbVm.SetZoom100Command.Execute(null);
        lbVm.ZoomInCommand.Execute(null);
        lbVm.ZoomOutCommand.Execute(null);
        lbVm.FitToWindowCommand.Execute(null);
        await lbVm.CopyOcrTextCommand.ExecuteAsync(null);
        await lbVm.CopyOriginalImageCommand.ExecuteAsync(null);
        lbOcr.RecognizeAsync(Arg.Any<byte[]>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("lb ocr err"));
        await lbVm.ReRunOcrCommand.ExecuteAsync(null);

        // 7. OnboardingViewModel Ditto import (error) + skip
        using var onboardingVm = new OnboardingViewModel(fx.HistoryService, fx.StartupService, lan, fx.DataTransferService, updater);
        await onboardingVm.ImportDittoDatabaseAsync(Path.Combine(fx.TempDirectory, "nonexistent_ditto.db"));
        await onboardingVm.CheckForUpdatesCommand.ExecuteAsync(null);
        await onboardingVm.SkipAndMinimizeToTrayCommand.ExecuteAsync(null);
    }
}
