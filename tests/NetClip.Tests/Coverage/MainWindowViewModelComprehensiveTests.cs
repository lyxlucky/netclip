using AwesomeAssertions;
using NetClip.App.Controls;
using NetClip.App.Services;
using NetClip.App.Services.Latex;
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
public sealed class MainWindowViewModelComprehensiveTests
{
    [Fact]
    public async Task MainWindowViewModel_Latex_Ocr_AndUrlPreview_CoverAllCommandsAndFallbacks()
    {
        await using var fx = await NetClipWorkspaceFixture.CreateAsync("MwvmMedia");
        var lan = SubstituteFactory.CreateLanSyncService();
        var ocr = Substitute.For<IOcrManagerService>();
        ocr.ProviderName.Returns("MockCloudOCR");
        ocr.IsConfigured.Returns(true);
        var urlPreview = Substitute.For<IUrlPreviewService>();
        var latexRender = Substitute.For<ILatexRenderService>();
        var latexCache = new AsyncLatexRenderCache(latexRender);

        var vm = fx.CreateMainWindowViewModel();
        vm.InspectorOcrDebounceMs = 0;
        vm.AttachFluentServices(lan, ocr, null, latexRender, latexCache, urlPreview);

        // 1. LaTeX standalone & embedded flows
        var latexEntry = await fx.HistoryService.CreateManualTextClipAsync(@"$$E = mc^2$$");
        var embeddedEntry = await fx.HistoryService.CreateManualTextClipAsync(@"Formula inline $a^2+b^2=c^2$ and display $$\int_0^1 x\,dx$$");
        await vm.RefreshAsync();

        var latexItem = vm.Entries.Single(i => i.Id == latexEntry!.Id);
        vm.SelectedEntry = latexItem;

        // Zoom & background modes
        vm.ZoomInLatexCommand.Execute(null);
        vm.ZoomOutLatexCommand.Execute(null);
        vm.ResetLatexZoomCommand.Execute(null);
        vm.SetLatexBackgroundModeCommand.Execute("light");
        vm.IsLatexBgLight.Should().BeTrue();
        vm.SetLatexBackgroundModeCommand.Execute("transparent");
        vm.IsLatexBgTransparent.Should().BeTrue();
        vm.SetLatexBackgroundModeCommand.Execute("theme");
        vm.IsLatexBgTheme.Should().BeTrue();

        // SaveSelectedLatexAsPng raises SaveLatexPngRequested with SaveLatexPngRequestEventArgs
        SaveLatexPngRequestEventArgs? saveReq = null;
        vm.SaveLatexPngRequested += (_, e) => saveReq = e;
        vm.SaveSelectedLatexAsPngCommand.Execute(null);
        saveReq.Should().NotBeNull();
        saveReq!.FormulaExpression.Should().Contain("mc^2");

        // CopySelectedLatexAsPng: render fail -> render ok + clipboard fail -> render ok + clipboard ok
        var validPng = TestPngFactory.CreateSolidPng(32, 16);
        latexRender.RenderToPngAsync(Arg.Any<string>(), Arg.Any<LatexRenderOptions>(), Arg.Any<CancellationToken>())
            .Returns(new LatexRenderResult(false, null, 0, 0, "render err", 1.0));
        await vm.CopySelectedLatexAsPngCommand.ExecuteAsync(latexItem);

        latexRender.RenderToPngAsync(Arg.Any<string>(), Arg.Any<LatexRenderOptions>(), Arg.Any<CancellationToken>())
            .Returns(new LatexRenderResult(true, validPng, 32, 16, null, 1.0));
        fx.Gateway.WriteResult = false;
        await vm.CopySelectedLatexAsPngCommand.ExecuteAsync(latexItem);
        fx.Gateway.WriteResult = true;
        await vm.CopySelectedLatexAsPngCommand.ExecuteAsync(latexItem);

        // Embedded LaTeX segments + segment PNG/Source copy + localization refresh
        var embeddedItem = vm.Entries.Single(i => i.Id == embeddedEntry!.Id);
        vm.SelectedEntry = embeddedItem;
        vm.SetEmbeddedLatexModeCommand.Execute("formula");
        vm.InspectorLatexSegments.Should().Contain(s => s.IsFormula);
        var formulaSeg = vm.InspectorLatexSegments.First(s => s.IsFormula);
        await vm.CopyLatexSegmentPngCommand.ExecuteAsync(formulaSeg);
        await vm.CopyLatexSegmentSourceCommand.ExecuteAsync(formulaSeg);

        using (Loc.BeginScopedLanguage(AppLanguage.EnUs))
        {
            vm.InspectorLatexSubHeader.Should().NotBeNullOrWhiteSpace();
        }

        // 2. OCR quick copy & inspector OCR across all states
        // Non-image selected -> quick OCR returns cleanly
        await vm.QuickCopyOcrFromSelectedImageCommand.ExecuteAsync(null);

        // Seed real image entry
        fx.Gateway.EnqueueRead(new ClipboardPayload
        {
            ContentType = ClipboardContentType.Image,
            ImagePngBytes = validPng,
            ImageWidth = 32,
            ImageHeight = 16
        });
        var imgModel = await fx.HistoryService.CaptureCurrentClipboardAsync();
        await vm.RefreshAsync();
        var imgItem = vm.Entries.Single(i => i.Id == imgModel!.Id);
        vm.SelectedEntry = imgItem;

        // Success with text -> copies text
        ocr.RecognizeAsync(Arg.Any<byte[]>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new OcrExtractionResult(true, true, "Recognized Line", 1, "MockCloudOCR", FromCache: true));
        await vm.QuickCopyOcrFromSelectedImageCommand.ExecuteAsync(null);
        vm.ReRunInspectorOcrCommand.Execute(null);
        await AsyncWaitHelper.WaitUntilAsync(() => !vm.IsInspectorOcrBusy, TimeSpan.FromSeconds(3));
        vm.HasInspectorOcrText.Should().BeTrue();
        await vm.CopyInspectorOcrTextCommand.ExecuteAsync(null);

        // NoText, Unconfigured, ErrorCode, Exception paths
        ocr.RecognizeAsync(Arg.Any<byte[]>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new OcrExtractionResult(true, true, "", 0, "MockCloudOCR"));
        await vm.QuickCopyOcrFromSelectedImageCommand.ExecuteAsync(null);

        ocr.RecognizeAsync(Arg.Any<byte[]>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new OcrExtractionResult(false, false, "", 0, "MockCloudOCR", "Not configured", ErrorCode: "NOT_CONFIGURED"));
        await vm.QuickCopyOcrFromSelectedImageCommand.ExecuteAsync(null);

        ocr.RecognizeAsync(Arg.Any<byte[]>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("ocr transport error"));
        await vm.QuickCopyOcrFromSelectedImageCommand.ExecuteAsync(null);

        // Missing physical image file -> inspector OCR sets FileNotFound error state
        File.Delete(imgItem.FullImagePath!);
        vm.ReRunInspectorOcrCommand.Execute(null);
        vm.IsInspectorOcrError.Should().BeTrue();

        // 3. URL Preview: L1 hit, prose embedded URLs, Disabled mode, refresh & copy commands
        var proseUrlEntry = await fx.HistoryService.CreateManualTextClipAsync("Check https://example.com/docs?utm_source=x&id=1 for details");
        await vm.RefreshAsync();
        var proseItem = vm.Entries.Single(i => i.Id == proseUrlEntry!.Id);
        vm.SelectedEntry = proseItem;
        vm.InspectorEmbeddedUrls.Should().ContainSingle();
        var embUrl = vm.InspectorEmbeddedUrls[0];
        embUrl.RefreshLocalization();

        urlPreview.GetPreviewAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new UrlPreviewRecord { Status = UrlPreviewStatus.Succeeded, Title = "Docs", Description = "Desc", CanonicalUrl = embUrl.Details.CleanUrl });
        await vm.LoadEmbeddedUrlPreviewCommand.ExecuteAsync(embUrl);

        urlPreview.GetPreviewAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new UrlPreviewRecord { Status = UrlPreviewStatus.BlockedByPolicy, ErrorCode = "ignored_domain", CanonicalUrl = embUrl.Details.CleanUrl });
        await vm.LoadEmbeddedUrlPreviewCommand.ExecuteAsync(embUrl);

        urlPreview.GetPreviewAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new UrlPreviewRecord { Status = UrlPreviewStatus.NonHtmlResource, ContentType = "application/pdf", CanonicalUrl = embUrl.Details.CleanUrl });
        await vm.LoadEmbeddedUrlPreviewCommand.ExecuteAsync(embUrl);

        urlPreview.GetPreviewAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new UrlPreviewRecord { Status = UrlPreviewStatus.Failed, ErrorCode = "network_error", CanonicalUrl = embUrl.Details.CleanUrl });
        await vm.LoadEmbeddedUrlPreviewCommand.ExecuteAsync(embUrl);

        urlPreview.GetPreviewAsync(Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("preview boom"));
        await vm.LoadEmbeddedUrlPreviewCommand.ExecuteAsync(embUrl);

        // Standalone URL entry + L1 memory cache hit + copy clean/markdown + disabled mode
        var linkEntry = await fx.HistoryService.CreateManualTextClipAsync("https://github.com/org/repo?utm_medium=test");
        await vm.RefreshAsync();
        var linkItem = vm.Entries.Single(i => i.Id == linkEntry!.Id);
        urlPreview.TryGetMemoryCached(Arg.Any<string>()).Returns(new UrlPreviewRecord
        {
            Status = UrlPreviewStatus.Succeeded,
            Title = "Repo",
            Description = "Awesome",
            CanonicalUrl = "https://github.com/org/repo"
        });
        vm.SelectedEntry = linkItem;
        await vm.CopyCleanSelectedUrlCommand.ExecuteAsync(linkItem);
        await vm.CopySelectedUrlAsMarkdownCommand.ExecuteAsync(linkItem);
        await vm.RefreshSelectedUrlPreviewCommand.ExecuteAsync(null);

        await fx.HistoryService.UpdateSettingsAsync(fx.HistoryService.CurrentSettings with { UrlPreviewFetchMode = UrlPreviewFetchMode.Disabled });
        await vm.RefreshSelectedUrlPreviewCommand.ExecuteAsync(null);
        await vm.LoadEmbeddedUrlPreviewCommand.ExecuteAsync(embUrl);
    }

    [Fact]
    public async Task MainWindowViewModel_Queries_Hotkeys_Buffers_Inspector_Groups_AndLanRetry_CoverAllBranches()
    {
        await using var fx = await NetClipWorkspaceFixture.CreateAsync("MwvmCore");
        var lan = Substitute.For<ILanSyncService>();
        lan.GetPeersAsync(Arg.Any<CancellationToken>()).Returns([]);
        lan.GetRecentTransferLogs().Returns([]);

        var vm = fx.CreateMainWindowViewModel();
        vm.AttachFluentServices(lan, PluggablePlaceholderOcrService.Instance);

        var e1 = await fx.HistoryService.CreateManualTextClipAsync("{\"a\": 1, \"b\": 2}");
        var e2 = await fx.HistoryService.CreateManualTextClipAsync("Template {{date}} value");
        fx.Gateway.EnqueueRead(new ClipboardPayload { ContentType = ClipboardContentType.Files, FilePaths = [@"C:\work\demo.txt"] });
        var eFile = await fx.HistoryService.CaptureCurrentClipboardAsync();
        await vm.RefreshAsync();

        // 1. BuildActiveQuery across all nav keys, time ranges, filters, sort orders, search modes
        foreach (var nav in new[] { "all", "today", "lan", "cli", "files", "text", "link", "latex", "code", "images", "pinned" })
        {
            vm.SelectNavCommand.Execute(nav);
        }

        vm.SelectNavCommand.Execute("all");
        vm.ToggleRichFormatFilterCommand.Execute(null);
        vm.ToggleHasHotkeyFilterCommand.Execute(null);
        vm.SelectedTimeRangeIndex = 1;
        vm.SelectedTimeRangeIndex = 2;
        vm.SelectedTimeRangeIndex = 3;
        vm.ResetAdvancedFiltersCommand.Execute(null);

        vm.ToggleWildcardSearchCommand.Execute(null);
        vm.ToggleRegexSearchCommand.Execute(null);
        vm.ToggleCaseSensitiveSearchCommand.Execute(null);
        vm.CycleSortOrderCommand.Execute(null);
        vm.SelectSortOrderCommand.Execute("1");
        vm.SelectSortOrderCommand.Execute("2");
        vm.SelectSortOrderCommand.Execute("0");
        vm.ClearAllFiltersFromEmptyStateCommand.Execute(null);
        vm.SearchAllHistoryFromEmptyStateCommand.Execute(null);

        // 2. Sidebar group CRUD & quick group filter
        vm.ToggleSidebarNewGroupCommand.Execute(null);
        vm.SidebarNewGroupName = "WorkSnippets";
        await vm.CreateSidebarGroupCommand.ExecuteAsync(null);
        var grp = vm.Groups.Single(g => g.Name == "WorkSnippets");
        vm.BeginRenameSidebarGroupCommand.Execute(grp);
        vm.RenamingGroupName = "WorkSnippetsRenamed";
        await vm.CommitRenameSidebarGroupCommand.ExecuteAsync(null);
        vm.SelectQuickGroupCommand.Execute(grp);
        vm.SelectGroupCommand.Execute(grp);
        vm.SelectQuickChipCommand.Execute("text");
        vm.SelectNavCommand.Execute("all");
        vm.ClearAllFiltersFromEmptyStateCommand.Execute(null);
        await vm.RefreshAsync();

        // 3. Hotkey commits (primary, workbench, plain-text, entry: invalid, conflict+rollback, success, empty=clear)
        await vm.CommitPrimaryHotkeyCommand.ExecuteAsync("INVALID");
        await vm.CommitWorkbenchHotkeyCommand.ExecuteAsync("Ctrl+Alt+W");
        await vm.CommitPlainTextHotkeyCommand.ExecuteAsync("Ctrl+Shift+Y");
        vm.SelectedEntry = vm.Entries.Single(i => i.Id == e1!.Id);
        await vm.CommitEntryHotkeyCommand.ExecuteAsync("INVALID");
        await vm.CommitEntryHotkeyCommand.ExecuteAsync("Ctrl+Alt+9");
        await vm.ClearEntryHotkeyCommand.ExecuteAsync(null);

        // 4. Copy buffers & DB maintenance & monitoring toggle
        await vm.StoreEntryToBufferCommand.ExecuteAsync("1");
        await vm.PasteFromBufferCommand.ExecuteAsync(vm.CopyBuffers[0]);
        await vm.ClearBufferCommand.ExecuteAsync(vm.CopyBuffers[0]);
        await vm.CompactDatabaseCommand.ExecuteAsync(null);
        vm.ToggleMonitoringCaptureCommand.Execute(null);
        vm.ToggleMonitoringCaptureCommand.Execute(null);

        // 5. Inspector transforms, diff, paste queue, file path format modes & relocate
        vm.SelectedEntry = vm.Entries.Single(i => i.Id == e1!.Id);
        await vm.InspectorMinifyJsonCommand.ExecuteAsync(null);
        await vm.InspectorEscapeTextCommand.ExecuteAsync(null);

        vm.SelectedEntry = vm.Entries.Single(i => i.Id == e2!.Id);
        await vm.InspectorExpandTemplateCommand.ExecuteAsync(null);

        // Check 2 items -> CompareSelectedClips, EnqueueCheckedToPasteQueue, PasteNextFromQueue, MergePasteChecked, AssignCheckedToGroup
        vm.ToggleAllCheckedCommand.Execute(null);
        vm.CompareSelectedClipsCommand.Execute(null);
        vm.CloseInspectorDiffCommand.Execute(null);
        vm.EnqueueCheckedToPasteQueueCommand.Execute(null);
        await vm.PasteNextFromQueueCommand.ExecuteAsync(null);
        vm.ClearPasteQueueCommand.Execute(null);
        await vm.MergePasteCheckedCommand.ExecuteAsync(null);
        await vm.AssignCheckedToGroupCommand.ExecuteAsync(grp);

        // File path format modes & RelocateSelectedBrokenFileAsync
        vm.SelectedEntry = vm.Entries.Single(i => i.Id == eFile!.Id);
        vm.SetFilePathFormatModeCommand.Execute("win");
        await vm.CopySingleFilePathCommand.ExecuteAsync(@"C:\work\demo.txt");
        vm.SetFilePathFormatModeCommand.Execute("unix");
        await vm.CopySingleFilePathCommand.ExecuteAsync(@"C:\work\demo.txt");
        vm.SetFilePathFormatModeCommand.Execute("quoted");
        await vm.CopySingleFilePathCommand.ExecuteAsync(@"C:\work\demo.txt");
        await vm.CopyAllInspectedFilePathsCommand.ExecuteAsync(null);
        await vm.PasteFilePathsOnlyCommand.ExecuteAsync(null);
        await vm.RelocateSelectedBrokenFileAsync(@"C:\work\relocated.txt");

        // 6. LAN error retry & send helpers (create latest text clip since Files clips aren't broadcast over LAN)
        await fx.HistoryService.CreateManualTextClipAsync("latest-text-for-lan");
        await fx.HistoryService.UpdateSettingsAsync(fx.HistoryService.CurrentSettings with { LanSyncEnabled = true, LanSyncSharedKey = "SecretKey_12345678" });
        lan.IsRunning.Returns(true);
        var peer = new LanPeer { Id = 7, DeviceName = "PeerBox", Host = "10.0.0.9", Port = 23443, SharedKey = "SecretKey_12345678", IsEnabled = true, IsOnline = true };
        lan.GetPeersAsync(Arg.Any<CancellationToken>()).Returns([peer]);
        lan.SendClipToPeerAsync(peer, Arg.Any<ClipboardEntry>(), Arg.Any<CancellationToken>())
            .Returns((true, (string?)null, (string?)null));
        lan.BroadcastClipAsync(Arg.Any<ClipboardEntry>(), Arg.Any<CancellationToken>())
            .Returns((1, 0));
        lan.TestHandshakeAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new LanHandshakeResult(true, "PeerBox", "fp", 5));

        var sendRes = await vm.SendLatestClipToLanPeerWithResultAsync(peer);
        sendRes.Succeeded.Should().BeTrue();
        var bcRes = await vm.BroadcastLatestClipWithResultAsync();
        bcRes.Succeeded.Should().BeTrue();
        await vm.SendEntryToLanPeerCommand.ExecuteAsync(peer);

        // Trigger SyncErrorOccurred -> RetryActiveLanErrorCommand (peer error & port-bind error)
        lan.SyncErrorOccurred += Raise.Event<EventHandler<LanSyncErrorState>>(
            lan,
            new LanSyncErrorState(7, "PeerBox", "10.0.0.9:23443", "TIMEOUT", "timeout", DateTimeOffset.UtcNow));
        await vm.RetryActiveLanErrorCommand.ExecuteAsync(null);

        await fx.HistoryService.UpdateSettingsAsync(fx.HistoryService.CurrentSettings with { LanSyncEnabled = true, LanSyncSharedKey = "SecretKey_12345678" });
        lan.SyncErrorOccurred += Raise.Event<EventHandler<LanSyncErrorState>>(
            lan,
            new LanSyncErrorState(0, "Local", "0.0.0.0:23443", "PORT_BIND_FAILED", "port in use", DateTimeOffset.UtcNow));
        await vm.RetryActiveLanErrorCommand.ExecuteAsync(null);

        // Delete sidebar group & delete checked/selected
        await vm.DeleteSidebarGroupCommand.ExecuteAsync(grp);
        await vm.DeleteCheckedOrSelectedCommand.ExecuteAsync(null);
        vm.DismissUndoBannerCommand.Execute(null);
    }
}
