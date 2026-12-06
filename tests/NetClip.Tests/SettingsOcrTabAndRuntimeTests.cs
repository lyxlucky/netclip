using AwesomeAssertions;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Fakes;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using NSubstitute;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Integration)]
public sealed class SettingsOcrTabAndRuntimeTests
{
    [Fact]
    public async Task SettingsViewModel_OcrTab_ValidatesCredentials_TestsDraft_Persists_AndPreservesSecretsOnImportAndReset()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("SettingsOcrTab");
        var ocrManager = Substitute.For<IOcrManagerService>();
        ocrManager.CachedResultCount.Returns(3);
        ocrManager.TestConnectionAsync(Arg.Any<AppSettings>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var draft = ci.Arg<AppSettings>();
                return Task.FromResult(new OcrConnectionTestResult(
                    Succeeded: true,
                    ProviderName: OcrProviderMetadata.GetDisplayName(draft),
                    ElapsedMs: 128,
                    Message: "连接成功 · 耗时 128 ms · 识别样本：「NetClip OCR 2026」",
                    SampleText: "NetClip OCR 2026"));
            });

        using var vm = ws.CreateSettingsViewModel(ocrManagerService: ocrManager);

        // 1. Tab 7 navigation & cross-tab search
        SettingsViewModel.OrderedTabKeys.Should().HaveCount(7);
        SettingsViewModel.OrderedTabKeys[6].Should().Be("ocr");

        vm.SettingsSearchQuery = "百度";
        vm.SettingsSearchResults.Should().Contain(e => e.TabKey == "ocr" && e.AnchorKey == "card_ocr_provider");
        vm.JumpToSelectedSearchResultCommand.Execute(null);
        vm.IsTabOcr.Should().BeTrue();
        vm.WindowHeaderTitle.Should().Contain("OCR");

        // 2. Selecting Baidu without credentials flags warning and blocks saving
        vm.SelectOcrProviderCommand.Execute("baidu");
        vm.IsOcrProviderBaidu.Should().BeTrue();
        vm.IsCloudOcrProviderSelected.Should().BeTrue();
        vm.HasOcrConfigWarning.Should().BeTrue();
        vm.HasUnsavedChanges.Should().BeTrue();

        await vm.ApplyOnlyCommand.ExecuteAsync(null);
        vm.IsStatusError.Should().BeTrue();
        ws.HistoryService.CurrentSettings.OcrProvider.Should().Be(OcrProviderKind.WindowsOffline);

        // 3. Fill Baidu credentials -> test connection against draft -> apply & save
        vm.BaiduOcrApiKey = "BAIDU_AK_DEMO";
        vm.BaiduOcrSecretKey = "BAIDU_SK_DEMO";
        vm.HasOcrConfigWarning.Should().BeFalse();
        vm.IsCloudOcrReadyBadgeVisible.Should().BeTrue();
        vm.BaiduConfigStatusBadge.Should().Be("已配置");

        await vm.TestOcrConnectionCommand.ExecuteAsync(null);
        vm.IsOcrTestSucceeded.Should().BeTrue();
        vm.OcrTestResultMessage.Should().Contain("NetClip OCR 2026");

        await vm.ApplyOnlyCommand.ExecuteAsync(null);
        vm.HasUnsavedChanges.Should().BeFalse();
        ws.HistoryService.CurrentSettings.OcrProvider.Should().Be(OcrProviderKind.BaiduCloud);
        ws.HistoryService.CurrentSettings.BaiduOcrApiKey.Should().Be("BAIDU_AK_DEMO");
        ws.HistoryService.CurrentSettings.BaiduOcrSecretKey.Should().Be("BAIDU_SK_DEMO");

        // 4. Clear OCR cache delegates to IOcrManagerService
        vm.ClearOcrCacheCommand.Execute(null);
        ocrManager.Received(1).ClearCache();

        // 5. Export JSON strips secrets, re-import preserves local secrets
        var exportPath = Path.Combine(ws.TempDirectory, "ocr_config.json");
        await vm.ExportConfigJsonAsync(exportPath);
        var exportedJson = await File.ReadAllTextAsync(exportPath);
        exportedJson.Should().NotContain("BAIDU_AK_DEMO");
        exportedJson.Should().NotContain("BAIDU_SK_DEMO");

        await vm.ImportConfigJsonAsync(exportPath);
        vm.BaiduOcrApiKey.Should().Be("BAIDU_AK_DEMO");
        vm.BaiduOcrSecretKey.Should().Be("BAIDU_SK_DEMO");

        // 6. Reset all defaults resets provider back to WindowsOffline while preserving saved credentials
        vm.BeginResetAllDefaultsCommand.Execute(null);
        vm.ConfirmResetAllDefaultsCommand.Execute(null);
        vm.OcrProvider.Should().Be(OcrProviderKind.WindowsOffline);
        vm.BaiduOcrApiKey.Should().Be("BAIDU_AK_DEMO");
        vm.BaiduOcrSecretKey.Should().Be("BAIDU_SK_DEMO");
    }

    [Fact]
    public async Task MainWindowViewModel_Ocr_AutoRuns_SupportsReRunBypassCache_SurfacesCloudErrors_AndCancelsStaleSwitch()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("MainVmOcr");
        await ws.HistoryService.UpdateSettingsAsync(new AppSettings
        {
            OcrProvider = OcrProviderKind.BaiduCloud,
            BaiduOcrApiKey = "ak",
            BaiduOcrSecretKey = "sk"
        });

        var png1 = TestPngFactory.CreateSolidPng(40, 40, new SkiaSharp.SKColor(0x11, 0x22, 0x33));
        var png2 = TestPngFactory.CreateSolidPng(40, 40, new SkiaSharp.SKColor(0x44, 0x55, 0x66));
        var hash1 = ContentHashHelper.ComputeImageHash(png1);
        var hash2 = ContentHashHelper.ComputeImageHash(png2);
        var img1File = await ws.ImageStorage.SavePngAsync(hash1, png1);
        var img2File = await ws.ImageStorage.SavePngAsync(hash2, png2);

        var entry1 = await ws.ClipboardRepository.UpsertAsync(
            ClipboardEntryBuilder.Image(img1File, 40, 40).WithHash(hash1).Build());
        var entry2 = await ws.ClipboardRepository.UpsertAsync(
            ClipboardEntryBuilder.Image(img2File, 40, 40).WithHash(hash2).Build());

        var ocrManager = Substitute.For<IOcrManagerService>();
        ocrManager.ActiveProviderKind.Returns(OcrProviderKind.BaiduCloud);
        ocrManager.ActiveProviderShortName.Returns("百度高精度");
        ocrManager.ProviderName.Returns("百度智能云 OCR（高精度版）");

        var img1Gate = new TaskCompletionSource<OcrExtractionResult>();
        var reRunBypassObserved = false;

        ocrManager.RecognizeAsync(Arg.Any<byte[]>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(async ci =>
            {
                var cacheKey = ci.ArgAt<string?>(1);
                var bypass = ci.ArgAt<bool>(2);
                var ct = ci.ArgAt<CancellationToken>(3);

                if (cacheKey == hash1)
                {
                    using var reg = ct.Register(() => img1Gate.TrySetCanceled(ct));
                    return await img1Gate.Task;
                }

                if (bypass)
                {
                    reRunBypassObserved = true;
                    return new OcrExtractionResult(
                        true, false, string.Empty, 0, "百度智能云 OCR（高精度版）",
                        NoticeMessage: "百度智能云 OCR 请求频率超限",
                        ErrorCode: "18");
                }

                return new OcrExtractionResult(true, true, "第二张图识别结果", 1, "百度智能云 OCR（高精度版）", FromCache: true);
            });

        using var vm = ws.CreateMainWindowViewModel(searchDebounceMs: 0);
        vm.InspectorOcrDebounceMs = 0;
        vm.AttachFluentServices(SubstituteFactory.CreateLanSyncService(), ocrService: ocrManager);
        await vm.RefreshAsync();

        var vm1 = vm.Entries.First(e => e.Model.Id == entry1.Id);
        var vm2 = vm.Entries.First(e => e.Model.Id == entry2.Id);

        // Select slow image 1, then immediately switch to image 2 -> image 1 must be cancelled & never overwrite image 2
        vm.SelectedEntry = vm1;
        vm.SelectedEntry = vm2;

        await AsyncWaitHelper.WaitUntilAsync(() => !vm.IsInspectorOcrBusy && vm.HasInspectorOcrText, TimeSpan.FromSeconds(3));
        vm.InspectorOcrText.Should().Be("第二张图识别结果");
        vm.InspectorOcrProviderBadge.Should().Be("百度高精度");
        vm.InspectorOcrStatusBadge.Should().Contain("缓存");
        vm.IsInspectorOcrError.Should().BeFalse();

        // Click Re-Run -> bypasses cache and surfaces cloud error directly
        vm.ReRunInspectorOcrCommand.Execute(null);
        await AsyncWaitHelper.WaitUntilAsync(() => !vm.IsInspectorOcrBusy && vm.IsInspectorOcrError, TimeSpan.FromSeconds(3));
        reRunBypassObserved.Should().BeTrue();
        vm.IsInspectorOcrError.Should().BeTrue();
        vm.HasInspectorOcrText.Should().BeFalse();
        vm.InspectorOcrStatusBadge.Should().Contain("18");
        vm.InspectorOcrText.Should().Contain("超限");
    }

    [Fact]
    public async Task LightboxViewModel_DisplaysProviderBadge_SupportsReRunAndOpenSettings_AndSurfacesCloudError()
    {
        var tempPng = Path.Combine(Path.GetTempPath(), $"netclip_lb_ocr_{Guid.NewGuid():N}.png");
        await File.WriteAllBytesAsync(tempPng, TestPngFactory.CreateSolidPng(32, 32));
        try
        {
            var entry = ClipboardEntryBuilder.Image(Path.GetFileName(tempPng), 32, 32).WithHash("lb_hash_1").Build();
            var entryVm = new ClipboardEntryViewModel(entry, tempPng, quickIndex: 1, nowUtc: DateTimeOffset.UtcNow);

            var ocrManager = Substitute.For<IOcrManagerService>();
            ocrManager.ActiveProviderShortName.Returns("腾讯云高精度");
            ocrManager.RecognizeAsync(Arg.Any<byte[]>(), "lb_hash_1", false, Arg.Any<CancellationToken>())
                .Returns(new OcrExtractionResult(true, true, "初始识别文本", 1, "腾讯云 OCR（高精度版）"));
            ocrManager.RecognizeAsync(Arg.Any<byte[]>(), "lb_hash_1", true, Arg.Any<CancellationToken>())
                .Returns(new OcrExtractionResult(true, false, string.Empty, 0, "腾讯云 OCR（高精度版）", "腾讯云鉴权失败", ErrorCode: "AuthFailure.SignatureFailure"));

            var history = Substitute.For<IClipboardHistoryService>();
            using var vm = new LightboxViewModel(entryVm, ocrManager, history);

            vm.OcrProviderBadge.Should().Be("腾讯云高精度");

            await vm.RunOcrAsync();
            vm.HasOcrText.Should().BeTrue();
            vm.IsOcrError.Should().BeFalse();
            vm.OcrExtractedText.Should().Be("初始识别文本");

            await vm.ReRunOcrCommand.ExecuteAsync(null);
            vm.HasOcrText.Should().BeFalse();
            vm.IsOcrError.Should().BeTrue();
            vm.OcrStatusBadge.Should().Contain("AuthFailure");
            vm.OcrExtractedText.Should().Contain("鉴权失败");

            var openedSettings = false;
            vm.RequestOpenOcrSettings += (_, _) => openedSettings = true;
            vm.OpenOcrSettingsCommand.Execute(null);
            openedSettings.Should().BeTrue();
        }
        finally
        {
            if (File.Exists(tempPng)) File.Delete(tempPng);
        }
    }
}
