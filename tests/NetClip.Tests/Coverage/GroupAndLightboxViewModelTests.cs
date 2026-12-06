using AwesomeAssertions;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Traits;
using NSubstitute;
using Xunit;

namespace NetClip.Tests.Coverage;

[Trait(TestCategories.Key, TestCategories.Unit)]
public sealed class GroupAndLightboxViewModelTests
{
    [Fact]
    public void GroupAndRuleViewModels_FormatMetadataBadgesAndDescriptions()
    {
        var groupVm = new ClipGroupViewModel(new ClipGroup
        {
            Id = 5,
            Name = "API 响应",
            Description = "",
            IconKey = "data_object",
            EntryCount = 12,
            HasEnabledAutoRule = true,
            RuleSummaryLabel = "JSON 自动归类"
        }, isSelected: true);

        groupVm.Description.Should().Be("自定义剪贴板分组");
        groupVm.EntryCountLabel.Should().Be("12 条记录");
        groupVm.IsSelected.Should().BeTrue();

        var jsonRule = new AutoRuleViewModel(new AutoRule
        {
            Id = 1,
            Name = "归类 JSON",
            ConditionType = AutoRuleConditionType.Json,
            SourceAppFilter = "Postman.exe",
            TargetGroupName = "API 响应",
            IsEnabled = true
        });
        jsonRule.StatusBadgeText.Should().Be("已启用");
        jsonRule.ConditionTypeBadge.Should().Be("JSON");
        jsonRule.ConditionDescription.Should().Contain("有效 JSON").And.Contain("Postman.exe").And.Contain("API 响应");

        var disabledRegexRule = new AutoRuleViewModel(new AutoRule
        {
            Id = 2,
            Name = "工单号",
            ConditionType = AutoRuleConditionType.Regex,
            Pattern = "JIRA-\\d+",
            TargetGroupName = "工作",
            IsEnabled = false
        }, canMoveUp: false, canMoveDown: true);
        disabledRegexRule.StatusBadgeText.Should().Be("已暂停");
        disabledRegexRule.ConditionTypeBadge.Should().Be("正则");
        disabledRegexRule.ConditionDescription.Should().Contain("JIRA-\\d+");
        disabledRegexRule.CanMoveUp.Should().BeFalse();

        var pasteRule = new AppPasteRuleViewModel(new AppPasteRule("WindowsTerminal.exe", PasteShortcutStyle.CtrlShiftV));
        pasteRule.ShortcutDisplay.Should().Be("Ctrl+Shift+V");
        pasteRule.Summary.Should().Be("WindowsTerminal.exe → Ctrl+Shift+V");

        var emptySlot = new CopyBufferViewModel(new CopyBufferItem { Slot = 1, TextContent = null, PreviewText = "" });
        emptySlot.IsEmpty.Should().BeTrue();
        emptySlot.SlotBadge.Should().Be("B1");
        emptySlot.DisplayText.Should().Be("（空缓冲区）");
        emptySlot.CompactTrayText.Should().Be("空");

        var filledSlot = new CopyBufferViewModel(new CopyBufferItem { Slot = 2, TextContent = "git status", PreviewText = "git status" });
        filledSlot.HasContent.Should().BeTrue();
        filledSlot.TrayTooltip.Should().Contain("git status").And.Contain("Ctrl+Alt+2");
    }

    [Fact]
    public async Task LightboxViewModel_HandlesZoomClamping_OcrLifecycle_AndActionEvents()
    {
        var tempPng = Path.Combine(Path.GetTempPath(), $"netclip_ocr_test_{Guid.NewGuid():N}.png");
        await File.WriteAllBytesAsync(tempPng, TestPngFactory.CreateSolidPng(32, 32));
        try
        {
            var entry = ClipboardEntryBuilder.Image(Path.GetFileName(tempPng), 640, 480, 2048)
                .WithSourceApp("SnippingTool.exe")
                .Build();
            // Do not pass fullImagePath to constructor so Avalonia Bitmap is not instantiated outside headless runtime
            using var entryVm = new ClipboardEntryViewModel(entry, null, 1, DateTimeOffset.UtcNow);

            var ocrService = Substitute.For<IOcrService>();
            var historyService = Substitute.For<IClipboardHistoryService>();
            using var vm = new LightboxViewModel(entryVm, ocrService, historyService);

            vm.HeaderBadge.Should().Be("PNG · 640 × 480");
            vm.PixelDimensionsText.Should().Be("640 × 480 px");
            vm.ZoomPercentLabel.Should().Be("100%");

            // Zoom clamping bounds [25%, 400%]
            for (var i = 0; i < 20; i++) vm.ZoomInCommand.Execute(null);
            vm.ZoomScale.Should().Be(4.0);
            vm.ZoomPercentLabel.Should().Be("400%");
            vm.IsFitToWindow.Should().BeFalse();

            for (var i = 0; i < 30; i++) vm.ZoomOutCommand.Execute(null);
            vm.ZoomScale.Should().Be(0.25);
            vm.ZoomPercentLabel.Should().Be("25%");

            vm.FitToWindowCommand.Execute(null);
            vm.IsFitToWindow.Should().BeTrue();
            vm.ZoomScale.Should().Be(1.0);

            // Missing bitmap path gracefully updates OCR badge without throwing
            await vm.RunOcrAsync();
            vm.OcrStatusBadge.Should().Be("无位图文件");

            // Copy OCR text when empty sets hint without calling clipboard
            await vm.CopyOcrTextCommand.ExecuteAsync(null);
            vm.StatusMessage.Should().Contain("暂无");
            await historyService.DidNotReceive().CopyTransientTextAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());

            // Copy original image & events
            var pasteFired = false;
            var closeFired = false;
            var saveFired = false;
            vm.RequestPasteImage += (_, _) => pasteFired = true;
            vm.RequestClose += (_, _) => closeFired = true;
            vm.RequestSaveAsPng += (_, _) => saveFired = true;

            await vm.CopyOriginalImageCommand.ExecuteAsync(null);
            await historyService.Received(1).CopyToClipboardAsync(
                entry,
                countAsPaste: false,
                forcePlainText: false,
                textOverride: null,
                Arg.Any<CancellationToken>());

            vm.SaveAsPngCommand.Execute(null);
            vm.PasteImageNowCommand.Execute(null);

            saveFired.Should().BeTrue();
            pasteFired.Should().BeTrue();
            closeFired.Should().BeTrue();
        }
        finally
        {
            if (File.Exists(tempPng)) File.Delete(tempPng);
        }
    }

    [Fact]
    public void UrlPreviewCardViewModel_TransitionsAcrossAllSixUiStates_AndMasksSensitiveQueryParams()
    {
        bool? fetchForceFlag = null;
        var refreshCount = 0;
        var cancelCount = 0;
        var openCount = 0;
        var copyCleanCount = 0;
        var copyMdCount = 0;

        var vm = new UrlPreviewCardViewModel(
            requestFetch: force => fetchForceFlag = force,
            requestRefresh: () => refreshCount++,
            requestCancel: () => cancelCount++,
            requestOpen: () => openCount++,
            requestCopyClean: () => copyCleanCount++,
            requestCopyMarkdown: () => copyMdCount++);

        UrlCanonicalizer.TryParse(
            "https://github.com/AvaloniaUI/Avalonia?utm_source=twitter&access_token=secret123#readme",
            out var parsed).Should().BeTrue();

        // State 1: IdleManualWait (L1 offline)
        vm.ApplyL1Details(parsed!, UrlPreviewFetchMode.Manual);
        vm.IsManualWait.Should().BeTrue();
        vm.HasTrackingParams.Should().BeTrue();
        vm.HasSensitiveParams.Should().BeTrue();
        vm.HasFragment.Should().BeTrue();
        vm.SecurityBadgeText.Should().Be("HTTPS 安全连接");

        var sensitiveParam = vm.QueryParams.Single(q => q.Key == "access_token");
        sensitiveParam.DisplayValue.Should().Be("••••••••");
        sensitiveParam.ToggleRevealCommand.Execute(null);
        sensitiveParam.DisplayValue.Should().Be("secret123");
        sensitiveParam.RevealToggleLabel.Should().Be("隐藏");

        // State 2: Loading
        vm.SetLoading();
        vm.IsLoading.Should().BeTrue();
        vm.CanRefresh.Should().BeFalse();

        // State 3: Succeeded
        var now = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        vm.ApplyRecord(new UrlPreviewRecord
        {
            UrlHash = parsed!.UrlHash,
            CanonicalUrl = parsed.NormalizedUrl,
            Status = UrlPreviewStatus.Succeeded,
            HttpStatusCode = 200,
            Title = "Avalonia UI Framework",
            Description = "Cross-platform .NET UI framework",
            SiteName = "GitHub",
            FetchedAtUtc = now.AddMinutes(-2),
            ExpiresAtUtc = now.AddDays(7),
            LastAccessedAtUtc = now
        }, _ => null, now, loadImages: false);
        vm.IsSucceeded.Should().BeTrue();
        vm.DisplayTitle.Should().Be("Avalonia UI Framework");
        vm.HttpStatusBadge.Should().Be("200");

        // State 4: NonHtmlResource
        vm.ApplyRecord(new UrlPreviewRecord
        {
            UrlHash = parsed.UrlHash,
            Status = UrlPreviewStatus.NonHtmlResource,
            ContentType = "application/pdf",
            ContentLength = 2048,
            FetchedAtUtc = now
        }, _ => null, now, loadImages: false);
        vm.IsNonHtmlResource.Should().BeTrue();
        vm.NonHtmlSummary.Should().Contain("PDF 文档").And.Contain("2.0 KB");

        // State 5: BlockedByPolicy (sensitive override allowed vs SSRF denied)
        vm.ApplyRecord(new UrlPreviewRecord
        {
            UrlHash = parsed.UrlHash,
            Status = UrlPreviewStatus.BlockedByPolicy,
            ErrorCode = "sensitive_query_param",
            FetchedAtUtc = now
        }, _ => null, now, loadImages: false);
        vm.IsBlockedByPolicy.Should().BeTrue();
        vm.CanManualOverrideSensitive.Should().BeTrue();

        vm.ApplyRecord(new UrlPreviewRecord
        {
            UrlHash = parsed.UrlHash,
            Status = UrlPreviewStatus.BlockedByPolicy,
            ErrorCode = "loopback",
            FetchedAtUtc = now
        }, _ => null, now, loadImages: false);
        vm.CanManualOverrideSensitive.Should().BeFalse();
        vm.BlockedHeadline.Should().Contain("SSRF");

        // State 6: Failed
        vm.ApplyRecord(new UrlPreviewRecord
        {
            UrlHash = parsed.UrlHash,
            Status = UrlPreviewStatus.Failed,
            ErrorCode = "timeout",
            FetchedAtUtc = now
        }, _ => null, now, loadImages: false);
        vm.IsFailed.Should().BeTrue();
        vm.FailedDetail.Should().Contain("超时");

        // Commands dispatch cleanly
        vm.LoadPreviewCommand.Execute(null);
        fetchForceFlag.Should().BeFalse();
        vm.ForceLoadSensitiveCommand.Execute(null);
        fetchForceFlag.Should().BeTrue();
        vm.RefreshPreviewCommand.Execute(null);
        vm.CancelLoadingCommand.Execute(null);
        vm.OpenUrlCommand.Execute(null);
        vm.CopyCleanUrlCommand.Execute(null);
        vm.CopyMarkdownLinkCommand.Execute(null);

        refreshCount.Should().Be(1);
        cancelCount.Should().Be(1);
        openCount.Should().Be(1);
        copyCleanCount.Should().Be(1);
        copyMdCount.Should().Be(1);

        vm.Reset();
        vm.IsManualWait.Should().BeTrue();
        vm.QueryParams.Should().BeEmpty();
    }
}
