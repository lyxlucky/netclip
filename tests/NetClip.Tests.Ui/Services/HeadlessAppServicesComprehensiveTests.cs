using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using AwesomeAssertions;
using NetClip.App.Localization;
using NetClip.App.Services;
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
using Xunit;

namespace NetClip.Tests.Ui.Services;

[Trait(TestCategories.Key, TestCategories.Ui)]
public sealed class HeadlessAppServicesComprehensiveTests
{
    [AvaloniaFact]
    public async Task AvaloniaClipboardGateway_CoversNullTopLevel_TextRichFallback_Image_Files_AndReadCoreRetries()
    {
        var richService = Substitute.For<IRichClipboardFormatService>();
        var gateway = new AvaloniaClipboardGateway(richService);

        // 1. Null TopLevel provider
        (await gateway.ReadAsync()).Should().BeNull();
        (await gateway.WriteAsync(ClipboardEntryBuilder.Text("hello").Build())).Should().BeFalse();

        // 2. Attach headless Window
        var host = new Window { Width = 300, Height = 200 };
        host.Show();
        Dispatcher.UIThread.RunJobs();
        gateway.AttachTopLevelProvider(() => host);

        var tempDir = Path.Combine(Path.GetTempPath(), $"NetClipGwUi_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var tempFile = Path.Combine(tempDir, "sample.txt");
        await File.WriteAllTextAsync(tempFile, "gateway file content");

        try
        {
            // Text: null TextContent -> false
            var nullTextEntry = new ClipboardEntry { Id = 1, ContentType = ClipboardContentType.Text, TextContent = null };
            (await gateway.WriteAsync(nullTextEntry)).Should().BeFalse();

            // Text: plain write + ReadAsync round-trip
            richService.ReadRichFormats().Returns(Array.Empty<ClipboardFormatData>());
            var textEntry = ClipboardEntryBuilder.Text("Gateway RoundTrip Text").Build();
            (await gateway.WriteAsync(textEntry)).Should().BeTrue();
            var readBack = await gateway.ReadAsync();
            readBack.Should().NotBeNull();
            readBack!.ContentType.Should().Be(ClipboardContentType.Text);
            readBack.TextContent.Should().Be("Gateway RoundTrip Text");

            // Text with rich formats: succeeds directly
            var richFormats = new[] { new ClipboardFormatData("HTML Format", [1, 2, 3]) };
            richService.TryWriteTextWithRichFormats("Rich Ok", richFormats).Returns(true);
            (await gateway.WriteAsync(
                ClipboardEntryBuilder.Text("Rich Ok").Build(),
                imageBytes: null,
                richFormats: richFormats,
                asPlainText: false)).Should().BeTrue();

            // Text with rich formats: asPlainText skips rich service
            richService.ClearReceivedCalls();
            (await gateway.WriteAsync(
                ClipboardEntryBuilder.Text("Plain Only").Build(),
                imageBytes: null,
                richFormats: richFormats,
                asPlainText: true)).Should().BeTrue();
            richService.DidNotReceive().TryWriteTextWithRichFormats(Arg.Any<string>(), Arg.Any<IReadOnlyList<ClipboardFormatData>>());

            // REGRESSION: TryWriteTextWithRichFormats throws -> caught and falls back to plain text
            richService.TryWriteTextWithRichFormats("Throw Fallback", richFormats)
                .Returns(_ => throw new InvalidOperationException("Simulated Win32 rich format failure"));
            (await gateway.WriteAsync(
                ClipboardEntryBuilder.Text("Throw Fallback").Build(),
                imageBytes: null,
                richFormats: richFormats,
                asPlainText: false)).Should().BeTrue();
            var afterFallback = await gateway.ReadAsync();
            afterFallback!.TextContent.Should().Be("Throw Fallback");

            // Text with rich formats returning false -> falls back to plain text
            richService.TryWriteTextWithRichFormats("False Fallback", richFormats).Returns(false);
            (await gateway.WriteAsync(
                ClipboardEntryBuilder.Text("False Fallback").Build(),
                imageBytes: null,
                richFormats: richFormats,
                asPlainText: false)).Should().BeTrue();

            // Image: null/empty bytes -> false; valid PNG -> true; invalid PNG -> false (caught)
            var imgEntry = ClipboardEntryBuilder.Image("x.png", 16, 16, 64).Build();
            (await gateway.WriteAsync(imgEntry, imageBytes: null)).Should().BeFalse();
            (await gateway.WriteAsync(imgEntry, imageBytes: [])).Should().BeFalse();
            var validPng = TestPngFactory.CreateSolidPng(16, 16);
            (await gateway.WriteAsync(imgEntry, imageBytes: validPng)).Should().BeTrue();
            (await gateway.WriteAsync(imgEntry, imageBytes: TestPngFactory.CreateCorruptedBytes())).Should().BeFalse();

            // Files: real file + folder, missing file fallback to text, missing file with empty text -> false
            var filesEntry = ClipboardEntryBuilder.Files([tempFile, tempDir]).Build();
            (await gateway.WriteAsync(filesEntry)).Should().BeTrue();

            var missingWithFallback = new ClipboardEntry
            {
                Id = 20,
                ContentType = ClipboardContentType.Files,
                FilePaths = [Path.Combine(tempDir, "nonexistent.bin")],
                TextContent = "fallback path text"
            };
            (await gateway.WriteAsync(missingWithFallback)).Should().BeTrue();

            var missingNoFallback = new ClipboardEntry
            {
                Id = 21,
                ContentType = ClipboardContentType.Files,
                FilePaths = [Path.Combine(tempDir, "nonexistent.bin")],
                TextContent = string.Empty
            };
            (await gateway.WriteAsync(missingNoFallback)).Should().BeFalse();

            // Unknown content type -> false
            var unknownEntry = new ClipboardEntry { Id = 99, ContentType = (ClipboardContentType)999 };
            (await gateway.WriteAsync(unknownEntry)).Should().BeFalse();

            // ReadFromClipboardCoreAsync: files, bitmap, rich-format exception, retries & exhaustion
            var mockFile = Substitute.For<IStorageItem>();
            mockFile.Path.Returns(new Uri(tempFile));
            var filePayload = await gateway.ReadFromClipboardCoreAsync(
                () => Task.FromResult<IStorageItem[]?>([mockFile]),
                () => Task.FromResult<Bitmap?>(null),
                () => Task.FromResult<string?>(null),
                delayAsync: (_, _) => Task.CompletedTask);
            filePayload.Should().NotBeNull();
            filePayload!.ContentType.Should().Be(ClipboardContentType.Files);
            filePayload.AllowLanBroadcast.Should().BeFalse();

            using var pngMs = new MemoryStream(validPng);
            var imgPayload = await gateway.ReadFromClipboardCoreAsync(
                () => Task.FromResult<IStorageItem[]?>(null),
                () => Task.FromResult<Bitmap?>(new Bitmap(new MemoryStream(validPng))),
                () => Task.FromResult<string?>(null),
                delayAsync: (_, _) => Task.CompletedTask);
            imgPayload.Should().NotBeNull();
            imgPayload!.ContentType.Should().Be(ClipboardContentType.Image);
            imgPayload.ImageWidth.Should().Be(16);
            imgPayload.ImageHeight.Should().Be(16);

            // Optional rich format capture exception is swallowed on ReadFromClipboardCoreAsync
            richService.ReadRichFormats().Returns(_ => throw new InvalidOperationException("Rich read err"));
            var textPayload = await gateway.ReadFromClipboardCoreAsync(
                () => Task.FromResult<IStorageItem[]?>(null),
                () => Task.FromResult<Bitmap?>(null),
                () => Task.FromResult<string?>("Resilient text"),
                delayAsync: (_, _) => Task.CompletedTask);
            textPayload!.TextContent.Should().Be("Resilient text");
            textPayload.AdditionalFormats.Should().BeEmpty();

            // Retry transient failures then succeed on attempt 3
            var attempts = 0;
            var retried = await gateway.ReadFromClipboardCoreAsync(
                () =>
                {
                    attempts++;
                    if (attempts < 3) throw new InvalidOperationException("Busy lock");
                    return Task.FromResult<IStorageItem[]?>(null);
                },
                () => Task.FromResult<Bitmap?>(null),
                () => Task.FromResult<string?>("After Retry"),
                delayAsync: (_, _) => Task.CompletedTask);
            attempts.Should().Be(3);
            retried!.TextContent.Should().Be("After Retry");

            // Exhaust all 4 retries -> returns null
            var exhausted = await gateway.ReadFromClipboardCoreAsync(
                () => throw new InvalidOperationException("Always locked"),
                () => Task.FromResult<Bitmap?>(null),
                () => Task.FromResult<string?>(null),
                delayAsync: (_, _) => Task.CompletedTask);
            exhausted.Should().BeNull();
        }
        finally
        {
            host.Close();
            Dispatcher.UIThread.RunJobs();
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [AvaloniaFact]
    public void ThemeAppearanceService_Registration_Material_Opacity_Fonts_AndAccent_WorkAcrossThemes()
    {
        var previousHook = ThemeAppearanceService.NativeRoundedShadowHook;
        var previousVariant = Application.Current?.RequestedThemeVariant ?? ThemeVariant.Light;
        var win1 = new Window { Width = 320, Height = 240 };
        var win2 = new Window { Width = 320, Height = 240 };

        try
        {
            var hookCalled = false;
            ThemeAppearanceService.NativeRoundedShadowHook = _ => hookCalled = true;

            var initialCount = ThemeAppearanceService.TrackedWindowCount;
            var darkSettings = new AppSettings
            {
                ThemeMode = AppThemeMode.Dark,
                AccentColorHex = "#0D9488",
                WindowMaterial = WindowBackdropMaterial.Acrylic,
                WindowOpacityPercent = 85,
                UiFontFamily = "Segoe UI Variable",
                MonoFontFamily = "JetBrains Mono",
                CjkFallbackFontFamily = "Noto Sans SC 思源黑体",
                ListFontWeight = ListFontWeightPreset.SemiBold,
                RowDensity = ListRowDensity.Comfortable,
                QuickPasteSummaryMaxLines = 3
            };

            ThemeAppearanceService.RegisterWindow(win1, darkSettings, enableNativeRoundedShadow: true, allowBackdropMaterial: true);
            ThemeAppearanceService.RegisterWindow(win2, darkSettings, enableNativeRoundedShadow: false, allowBackdropMaterial: false);
            ThemeAppearanceService.TrackedWindowCount.Should().BeGreaterThanOrEqualTo(initialCount + 2);

            // Re-registering updates allowBackdropMaterial without duplicating entry
            var countBeforeReregister = ThemeAppearanceService.TrackedWindowCount;
            ThemeAppearanceService.RegisterWindow(win2, darkSettings, enableNativeRoundedShadow: false, allowBackdropMaterial: true);
            ThemeAppearanceService.TrackedWindowCount.Should().Be(countBeforeReregister);

            win1.Show();
            win2.Show();
            Dispatcher.UIThread.RunJobs();

            ThemeAppearanceService.ApplyAll(darkSettings);
            Application.Current!.RequestedThemeVariant.Should().Be(ThemeVariant.Dark);
            win1.TransparencyLevelHint.Should().Contain(WindowTransparencyLevel.AcrylicBlur);
            win1.Opacity.Should().Be(1.0);

            // Test Solid + Light + invalid accent hex fallback + custom font tokens
            var lightSettings = new AppSettings
            {
                ThemeMode = AppThemeMode.Light,
                AccentColorHex = "not-a-hex-color",
                SyncWindowsAccentColor = true,
                WindowMaterial = WindowBackdropMaterial.Solid,
                WindowOpacityPercent = 70,
                UiFontFamily = "Custom Font A, ;;;\u0001",
                MonoFontFamily = "Cascadia Code",
                CjkFallbackFontFamily = "Microsoft YaHei",
                ListFontWeight = ListFontWeightPreset.Medium,
                RowDensity = ListRowDensity.Compact
            };
            ThemeAppearanceService.ApplyAll(lightSettings);
            Application.Current.RequestedThemeVariant.Should().Be(ThemeVariant.Light);
            win1.TransparencyLevelHint.Should().Contain(WindowTransparencyLevel.None);

            // System theme + Inter + Noto Sans SC + custom mono font branches
            var systemSettings = new AppSettings
            {
                ThemeMode = AppThemeMode.System,
                AccentColorHex = "#FFFF00", // high luminance -> dark OnPrimary
                WindowMaterial = WindowBackdropMaterial.Mica,
                UiFontFamily = FontCatalogService.BundledInterFontValue,
                MonoFontFamily = "CustomMono",
                CjkFallbackFontFamily = "Auto"
            };
            ThemeAppearanceService.ApplyAll(systemSettings);
            ThemeAppearanceService.ResolveUiFontFamily("Noto Sans SC 思源黑体").Should().NotBeNull();
            ThemeAppearanceService.ResolveUiFontFamily(";;;").Should().NotBeNull();
            ThemeAppearanceService.ResolveMonoFontFamily(";;;").Should().NotBeNull();
            ThemeAppearanceService.ResolveHeadlineFontFamily(null).Should().NotBeNull();
            ThemeAppearanceService.ResolveCjkPreviewFontFamily("Noto Sans SC 思源黑体").Should().NotBeNull();

            // Closing win1 auto-unregisters it; UnregisterWindow removes win2
            win1.Close();
            Dispatcher.UIThread.RunJobs();
            ThemeAppearanceService.UnregisterWindow(win2);
            win2.Close();
            Dispatcher.UIThread.RunJobs();
            _ = hookCalled; // headless platform handle may be 0, ensuring no crash
        }
        finally
        {
            ThemeAppearanceService.UnregisterWindow(win1);
            ThemeAppearanceService.UnregisterWindow(win2);
            ThemeAppearanceService.NativeRoundedShadowHook = previousHook;
            if (Application.Current is not null)
            {
                Application.Current.RequestedThemeVariant = previousVariant;
                ThemeAppearanceService.ApplyAll(new AppSettings());
            }
        }
    }

    [AvaloniaFact]
    public async Task ImageInspectionHelper_AndMainVmEyedropper_PickExactHex_InBgraAndRgba()
    {
        // 1. BGRA8888 2x2 bitmap: (0,0)=#FF1122, (1,0)=#33CC44, (0,1)=#5566FF, (1,1)=#AABBCC
        using var bgra = new WriteableBitmap(new PixelSize(2, 2), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = bgra.Lock())
        {
            var row0 = new byte[]
            {
                0x22, 0x11, 0xFF, 0xFF,
                0x44, 0xCC, 0x33, 0xFF
            };
            var row1 = new byte[]
            {
                0xFF, 0x66, 0x55, 0xFF,
                0xCC, 0xBB, 0xAA, 0xFF
            };
            Marshal.Copy(row0, 0, fb.Address, row0.Length);
            Marshal.Copy(row1, 0, fb.Address + fb.RowBytes, row1.Length);
        }

        ImageInspectionHelper.TryPickPixelHex(bgra, 0.1, 0.1, out var c00).Should().BeTrue();
        c00.Should().Be("#FF1122");
        ImageInspectionHelper.TryPickPixelHex(bgra, 0.9, 0.1, out var c10).Should().BeTrue();
        c10.Should().Be("#33CC44");
        ImageInspectionHelper.TryPickPixelHex(bgra, 0.1, 0.9, out var c01).Should().BeTrue();
        c01.Should().Be("#5566FF");
        ImageInspectionHelper.TryPickPixelHex(bgra, 1.5, 1.5, out var c11).Should().BeTrue(); // clamped OOB
        c11.Should().Be("#AABBCC");
        ImageInspectionHelper.TryPickPixelHex(bgra, -0.5, -0.5, out var cClampLow).Should().BeTrue();
        cClampLow.Should().Be("#FF1122");

        // 2. RGBA8888 2x2 bitmap
        using var rgba = new WriteableBitmap(new PixelSize(2, 2), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Premul);
        using (var fb = rgba.Lock())
        {
            var row0 = new byte[]
            {
                0x12, 0x34, 0x56, 0xFF,
                0x78, 0x9A, 0xBC, 0xFF
            };
            var row1 = new byte[]
            {
                0xDE, 0xF0, 0x11, 0xFF,
                0x22, 0x33, 0x44, 0xFF
            };
            Marshal.Copy(row0, 0, fb.Address, row0.Length);
            Marshal.Copy(row1, 0, fb.Address + fb.RowBytes, row1.Length);
        }

        ImageInspectionHelper.TryPickPixelHex(rgba, 0.0, 0.0, out var r00).Should().BeTrue();
        r00.Should().Be("#123456");
        ImageInspectionHelper.TryPickPixelHex(rgba, 0.75, 0.75, out var r11).Should().BeTrue();
        r11.Should().Be("#223344");

        // 3. LoadWriteableBitmap: missing, corrupt, valid PNG + MainWindowViewModel.TryPickInspectorPixel
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("ImageInspectUi");
        ImageInspectionHelper.LoadWriteableBitmap(null).Should().BeNull();
        ImageInspectionHelper.LoadWriteableBitmap(Path.Combine(ws.ImagesDirectory, "missing.png")).Should().BeNull();

        var corruptPath = Path.Combine(ws.ImagesDirectory, "corrupt.png");
        await File.WriteAllBytesAsync(corruptPath, TestPngFactory.CreateCorruptedBytes());
        ImageInspectionHelper.LoadWriteableBitmap(corruptPath).Should().BeNull();

        var pngBytes = TestPngFactory.CreateSolidPng(16, 16, new SkiaSharp.SKColor(0xAB, 0xCD, 0xEF, 0xFF));
        var imgPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Image,
            ImagePngBytes = pngBytes,
            ImageWidth = 16,
            ImageHeight = 16
        };
        ws.Gateway.EnqueueRead(imgPayload);
        var saved = await ws.HistoryService.CaptureCurrentClipboardAsync();
        saved.Should().NotBeNull();
        var fullPath = ws.ImageStorage.GetFullPath(saved!.ImagePath!);
        using var loaded = ImageInspectionHelper.LoadWriteableBitmap(fullPath);
        loaded.Should().NotBeNull();

        using var vm = ws.CreateMainWindowViewModel(uiPost: action => action(), searchDebounceMs: 0);
        await vm.RefreshAsync();
        vm.SelectedEntry = vm.Entries.Single();
        vm.TryPickInspectorPixel(0.5, 0.5).Should().BeTrue();
        vm.PickedColorHex.Should().Be("#ABCDEF");
    }

    [AvaloniaFact]
    public async Task FlickerFreeWindowPresenter_Show_MinimizedRestore_AndShowDialogAsync_WorkWithAndWithoutService()
    {
        var fg = SubstituteFactory.CreateForegroundWindowService();

        var wNullFg = new Window { Width = 220, Height = 160 };
        var wWithFg = new Window { Width = 220, Height = 160 };
        var owner = new Window { Width = 300, Height = 200 };
        var dialogNoFg = new Window { Width = 180, Height = 120 };
        var dialogWithFg = new Window { Width = 180, Height = 120 };
        var dialogTyped = new Window { Width = 180, Height = 120 };

        try
        {
            FlickerFreeWindowPresenter.IsCloakRevealPending(null).Should().BeFalse();

            // 1. Show with null foreground service
            FlickerFreeWindowPresenter.Show(wNullFg, foregroundService: null);
            Dispatcher.UIThread.RunJobs();
            wNullFg.IsVisible.Should().BeTrue();

            // Already visible & minimized -> restores WindowState to Normal
            wNullFg.WindowState = WindowState.Minimized;
            FlickerFreeWindowPresenter.Show(wNullFg, foregroundService: null);
            wNullFg.WindowState.Should().Be(WindowState.Normal);

            // 2. Show with foreground service
            FlickerFreeWindowPresenter.Show(wWithFg, fg);
            Dispatcher.UIThread.RunJobs();
            wWithFg.IsVisible.Should().BeTrue();
            await AsyncWaitHelper.EnsureUntilAsync(
                () => !FlickerFreeWindowPresenter.IsCloakRevealPending(wWithFg),
                "Cloak reveal did not complete in headless host.",
                timeout: TimeSpan.FromMilliseconds(2500),
                pump: () => Dispatcher.UIThread.RunJobs());

            // Calling Show again while already visible activates cleanly
            FlickerFreeWindowPresenter.Show(wWithFg, fg);
            Dispatcher.UIThread.RunJobs();

            // 3. ShowDialogAsync variants (closing automatically on Opened)
            owner.Show();
            Dispatcher.UIThread.RunJobs();

            dialogNoFg.Opened += (_, _) => Dispatcher.UIThread.Post(() => dialogNoFg.Close());
            await FlickerFreeWindowPresenter.ShowDialogAsync(dialogNoFg, owner, foregroundService: null);

            dialogWithFg.Opened += (_, _) => Dispatcher.UIThread.Post(() => dialogWithFg.Close());
            await FlickerFreeWindowPresenter.ShowDialogAsync(dialogWithFg, owner, fg);

            dialogTyped.Opened += (_, _) => Dispatcher.UIThread.Post(() => dialogTyped.Close("RESULT_OK"));
            var typedResult = await FlickerFreeWindowPresenter.ShowDialogAsync<string>(dialogTyped, owner, fg);
            typedResult.Should().Be("RESULT_OK");

            // 4. Core reveal sequence timeout & exception resilience
            var uncloaked = false;
            var activated = false;
            await FlickerFreeWindowPresenter.RunCloakedRevealCoreAsync(
                waitForUiRenderPassAsync: ct => Task.Delay(500, ct), // hits bounded timeout
                waitForCompositionRenderedAsync: _ => throw new InvalidOperationException("sim err"),
                flushDwmAsync: _ => Task.CompletedTask,
                uncloak: () => uncloaked = true,
                isStillVisible: () => true,
                activateAndBringToFront: () => activated = true,
                uiFrameTimeoutMs: 15,
                compositionTimeoutMs: 15,
                dwmFlushTimeoutMs: 15);
            uncloaked.Should().BeTrue();
            activated.Should().BeTrue();
        }
        finally
        {
            wNullFg.Close();
            wWithFg.Close();
            owner.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task ClipboardDragDropHelper_BuildEntryDataTransferAsync_CoversText_Image_Files_AndFallback()
    {
        var host = new Window { Width = 240, Height = 160 };
        host.Show();
        Dispatcher.UIThread.RunJobs();

        var tempDir = Path.Combine(Path.GetTempPath(), $"NetClipDragUi_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var tempFile = Path.Combine(tempDir, "doc.txt");
        await File.WriteAllTextAsync(tempFile, "drag content");
        var tempPng = TestPngFactory.WritePngToFile(tempDir, "pic.png", 16, 16);
        var now = DateTimeOffset.UtcNow;

        try
        {
            // 1. Text entry
            using var textVm = new ClipboardEntryViewModel(ClipboardEntryBuilder.Text("Drag Me").WithId(101).Build(), null, 1, now);
            using var textTransfer = await ClipboardDragDropHelper.BuildEntryDataTransferAsync(host, textVm);
            textTransfer.TryGetValue(ClipboardDragDropHelper.EntryIdFormat).Should().Be("101");
            textTransfer.TryGetValue(DataFormat.Text).Should().Be("Drag Me");

            // 2. Image entry with existing PNG
            using var imgVm = new ClipboardEntryViewModel(ClipboardEntryBuilder.Image("pic.png", 16, 16, 128).WithId(102).Build(), tempPng, 2, now);
            using var imgTransfer = await ClipboardDragDropHelper.BuildEntryDataTransferAsync(host, imgVm);
            imgTransfer.TryGetValue(ClipboardDragDropHelper.EntryIdFormat).Should().Be("102");
            imgTransfer.Items.Count.Should().BeGreaterThanOrEqualTo(2);

            // 3. Files entry with real file + folder
            using var filesVm = new ClipboardEntryViewModel(ClipboardEntryBuilder.Files([tempFile, tempDir]).WithId(103).Build(), null, 3, now);
            using var filesTransfer = await ClipboardDragDropHelper.BuildEntryDataTransferAsync(host, filesVm);
            filesTransfer.TryGetValue(ClipboardDragDropHelper.EntryIdFormat).Should().Be("103");
            filesTransfer.Items.Count.Should().BeGreaterThanOrEqualTo(3);

            // 4. Files entry with missing paths -> falls back to FullText
            var missingFilesEntry = new ClipboardEntry
            {
                Id = 104,
                ContentType = ClipboardContentType.Files,
                FilePaths = [Path.Combine(tempDir, "gone.txt")],
                TextContent = "gone.txt"
            };
            using var missingVm = new ClipboardEntryViewModel(missingFilesEntry, null, 4, now);
            using var missingTransfer = await ClipboardDragDropHelper.BuildEntryDataTransferAsync(host, missingVm);
            missingTransfer.TryGetValue(DataFormat.Text).Should().Be("gone.txt");
        }
        finally
        {
            host.Close();
            Dispatcher.UIThread.RunJobs();
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task TrExtension_UiLoc_AppIconFactory_AndAsyncBitmapLoaders_WorkCleanly()
    {
        var originalLanguage = Loc.ConfiguredLanguage;
        var host = new Window { Width = 260, Height = 180 };
        var tempDir = Path.Combine(Path.GetTempPath(), $"NetClipAssetsUi_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var pngPath = TestPngFactory.WritePngToFile(tempDir, "thumb.png", 32, 32);

        try
        {
            // 1. TrExtension & UiLoc reactivity (UI thread + background thread + dispose on detach)
            var ext = new TrExtension(LKeys.Common_Save);
            var extDefault = new TrExtension { Key = LKeys.Common_Cancel };
            var tb1 = new TextBlock();
            var tb2 = new TextBlock();
            tb1.Bind(TextBlock.TextProperty, ext.ProvideValue(Substitute.For<IServiceProvider>()));
            tb2.Bind(TextBlock.TextProperty, extDefault.ProvideValue(Substitute.For<IServiceProvider>()));
            host.Content = new StackPanel { Children = { tb1, tb2 } };
            host.Show();
            Dispatcher.UIThread.RunJobs();

            Loc.ApplyLanguage(AppLanguage.EnUs);
            Dispatcher.UIThread.RunJobs();
            tb1.Text.Should().Be(Loc.T(LKeys.Common_Save));

            // Language switch from background thread hits Dispatcher.UIThread.Post branch
            await Task.Run(() => Loc.ApplyLanguage(AppLanguage.ZhCn));
            Dispatcher.UIThread.RunJobs();
            tb1.Text.Should().Be(Loc.T(LKeys.Common_Save));

            // UiLoc.DispatchToUi from UI thread and background thread
            var dispatchedOnUi = false;
            UiLoc.DispatchToUi(() => dispatchedOnUi = true);
            dispatchedOnUi.Should().BeTrue();
            var dispatchedFromBg = false;
            await Task.Run(() => UiLoc.DispatchToUi(() => dispatchedFromBg = true));
            await AsyncWaitHelper.EnsureUntilAsync(() => dispatchedFromBg, "Background DispatchToUi did not run.", pump: () => Dispatcher.UIThread.RunJobs());

            // 2. AppIconFactory across Listening / Paused / Warning & Light / Dark
            AppIconFactory.CreateWindowIcon(isDark: false).Should().NotBeNull();
            AppIconFactory.CreateWindowIcon(isDark: true).Should().NotBeNull();
            AppIconFactory.CreateTrayIcon(TrayIconVisualState.Listening, isDark: false).Should().NotBeNull();
            AppIconFactory.CreateTrayIcon(TrayIconVisualState.Paused, isDark: false).Should().NotBeNull();
            AppIconFactory.CreateTrayIcon(TrayIconVisualState.Warning, isDark: true).Should().NotBeNull();
            AppIconFactory.GetCachedLogoBitmap(isDark: false).Should().NotBeNull();
            AppIconFactory.GetCachedLogoBitmap(isDark: true).Should().NotBeNull();

            var emptyPixels = AppIconFactory.RenderStateIconBgraPixels([], 0, 0, TrayIconVisualState.Paused);
            emptyPixels.Should().HaveCount(32 * 32 * 4);
            var solidSource = Enumerable.Repeat((byte)0x80, 16 * 16 * 4).ToArray();
            var pausedPixels = AppIconFactory.RenderStateIconBgraPixels(solidSource, 16, 16, TrayIconVisualState.Paused, 32);
            var warningPixels = AppIconFactory.RenderStateIconBgraPixels(solidSource, 16, 16, TrayIconVisualState.Warning, 32);
            var listeningPixels = AppIconFactory.RenderStateIconBgraPixels(solidSource, 16, 16, TrayIconVisualState.Listening, 32);
            pausedPixels.Should().NotEqual(listeningPixels);
            warningPixels.Should().NotEqual(pausedPixels);

            // 3. Async bitmap loaders in ClipboardEntryViewModel, TrayRecentClipItem, UrlPreviewCardViewModel
            var now = DateTimeOffset.UtcNow;
            var imgEntry = ClipboardEntryBuilder.Image("thumb.png", 32, 32, 512).WithId(201).Build();
            using var entryVm = new ClipboardEntryViewModel(imgEntry, pngPath, 1, now);
            _ = entryVm.Thumbnail;
            _ = entryVm.FullImage;
            await AsyncWaitHelper.EnsureUntilAsync(
                () => entryVm.Thumbnail is not null && entryVm.FullImage is not null,
                "ClipboardEntryViewModel async bitmaps did not finish loading.",
                pump: () => Dispatcher.UIThread.RunJobs());

            var trayItem = new TrayRecentClipItem(imgEntry, pngPath, action => Dispatcher.UIThread.Post(action));
            await AsyncWaitHelper.EnsureUntilAsync(
                () => trayItem.HasThumbnail && trayItem.Thumbnail is not null,
                "TrayRecentClipItem thumbnail did not load.",
                pump: () => Dispatcher.UIThread.RunJobs());

            var urlCard = new UrlPreviewCardViewModel();
            UrlCanonicalizer.TryParse("https://example.com/article?utm_source=x&token=secret", out var parsed).Should().BeTrue();
            parsed.Should().NotBeNull();
            urlCard.ApplyL1Details(parsed!, UrlPreviewFetchMode.OnSelect);
            var urlRecord = new UrlPreviewRecord
            {
                UrlHash = "hash-1",
                CanonicalUrl = "https://example.com/article",
                Host = "example.com",
                Status = UrlPreviewStatus.Succeeded,
                Title = "Example Article",
                Description = "Preview desc",
                SiteName = "Example",
                HttpStatusCode = 200,
                FaviconPath = pngPath,
                ThumbnailPath = pngPath,
                FetchedAtUtc = now
            };
            urlCard.ApplyRecord(urlRecord, p => p, now, loadImages: true);
            await AsyncWaitHelper.EnsureUntilAsync(
                () => urlCard.HasThumbnail && urlCard.HasFavicon,
                "UrlPreviewCardViewModel did not load favicon and thumbnail bitmaps.",
                pump: () => Dispatcher.UIThread.RunJobs());
            urlCard.Reset();
        }
        finally
        {
            host.Close();
            Dispatcher.UIThread.RunJobs();
            Loc.ApplyLanguage(originalLanguage);
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
