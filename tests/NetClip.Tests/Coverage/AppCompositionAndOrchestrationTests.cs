using System.Diagnostics;
using AwesomeAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NetClip.App.Services;
using NetClip.App.Services.Latex;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Logging;
using NetClip.Infrastructure.Ocr;
using NetClip.Infrastructure.Storage;
using NetClip.Infrastructure.Sync;
using NetClip.Infrastructure.Updates;
using NetClip.Platform.Windows;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Fakes;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace NetClip.Tests.Coverage;

[Trait(TestCategories.Key, TestCategories.Integration)]
public sealed class AppCompositionAndOrchestrationTests : IDisposable
{
    private readonly string _tempDir;

    public AppCompositionAndOrchestrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"NetClip_AppOrchTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    private ResolvedStoragePaths CreateIsolatedStoragePaths(string name)
    {
        var dataDir = Path.Combine(_tempDir, name);
        Directory.CreateDirectory(dataDir);
        return new ResolvedStoragePaths(
            IsPortableMode: false,
            DataDirectory: dataDir,
            DatabasePath: Path.Combine(dataDir, "netclip.db"),
            ImagesDirectory: Path.Combine(dataDir, "images"),
            LogsDirectory: Path.Combine(dataDir, "logs"),
            ConfiguredCustomDatabasePath: Path.Combine(dataDir, "netclip.db"),
            UrlPreviewCacheDirectory: Path.Combine(dataDir, "url-previews"),
            StoragePointerDirectory: dataDir);
    }

    // =========================================================================
    // 1. AppCompositionRoot — DI Container Completeness & BMP->PNG Conversion
    // =========================================================================

    [Fact]
    public async Task AppCompositionRoot_NonWindowsGraph_ResolvesEveryRequiredServiceAndSingletonsCleanly()
    {
        var paths = CreateIsolatedStoragePaths("di_nonwin");
        using var loggingRuntime = NetClipLoggingHost.Initialize(paths);
        await using var sp = AppCompositionRoot.BuildServiceProvider(
            paths,
            loggingRuntime,
            useWindowsPlatform: false);

        // Core & Infrastructure repositories/services
        sp.GetRequiredService<ResolvedStoragePaths>().Should().BeSameAs(paths);
        sp.GetRequiredService<ILoggingControlService>().Should().BeSameAs(loggingRuntime);
        sp.GetRequiredService<IClipboardRepository>().Should().BeOfType<SqliteClipboardRepository>();
        sp.GetRequiredService<ISettingsRepository>().Should().BeOfType<SqliteSettingsRepository>();
        sp.GetRequiredService<ILanPeerRepository>().Should().BeOfType<SqliteLanPeerRepository>();
        sp.GetRequiredService<IUrlPreviewRepository>().Should().NotBeNull();
        sp.GetRequiredService<IImageStorageService>().Should().BeOfType<LocalImageStorageService>();
        sp.GetRequiredService<IDataTransferService>().Should().BeOfType<DataTransferService>();
        sp.GetRequiredService<IUserErrorMessageMapper>().Should().BeOfType<UserErrorMessageMapper>();
        sp.GetRequiredService<IClipDisplayFormatter>().Should().BeOfType<ClipDisplayFormatter>();
        sp.GetRequiredService<ILatexRenderService>().Should().BeOfType<SkiaLatexRenderer>();
        sp.GetRequiredService<AsyncLatexRenderCache>().Should().NotBeNull();

        // Update service shares singleton between both interfaces
        var appUpdate = sp.GetRequiredService<IAppUpdateService>();
        var checkUpdate = sp.GetRequiredService<IUpdateCheckService>();
        appUpdate.Should().BeSameAs(checkUpdate).And.BeOfType<GitHubUpdateCheckService>();

        // Cross-platform fallbacks
        sp.GetRequiredService<ISecretProtector>().Should().BeSameAs(NullSecretProtector.Instance);
        sp.GetRequiredService<IClipboardGateway>().Should().BeOfType<AvaloniaClipboardGateway>();
        sp.GetRequiredService<IClipboardMonitor>().Should().BeOfType<PollingClipboardMonitor>();
        sp.GetRequiredService<IClipboardPrivacyInspector>().Should().BeSameAs(NullClipboardPrivacyInspector.Instance);
        sp.GetRequiredService<IRichClipboardFormatService>().Should().BeSameAs(NullRichClipboardFormatService.Instance);
        sp.GetRequiredService<IGlobalHotkeyService>().Should().BeOfType<NoOpGlobalHotkeyService>();
        sp.GetRequiredService<IForegroundWindowService>().Should().BeOfType<NoOpForegroundWindowService>();
        sp.GetRequiredService<IStartupRegistrationService>().Should().BeOfType<NoOpStartupRegistrationService>();

        // OCR providers + router + history + LAN + orchestrators
        var providers = sp.GetServices<IOcrProvider>().ToList();
        providers.Should().HaveCount(3);
        providers.Select(p => p.Kind).Should().BeEquivalentTo(
            [OcrProviderKind.BaiduCloud, OcrProviderKind.TencentCloud, OcrProviderKind.AliyunCloud]);

        var ocrManager = sp.GetRequiredService<IOcrManagerService>();
        sp.GetRequiredService<IOcrService>().Should().BeSameAs(ocrManager);
        sp.GetRequiredService<IUrlPreviewService>().Should().NotBeNull();
        sp.GetRequiredService<ILanSyncService>().Should().BeOfType<LanSyncService>();
        sp.GetRequiredService<PasteExecutionCoordinator>().Should().NotBeNull();
        sp.GetRequiredService<GlobalHotkeyOrchestrator>().Should().NotBeNull();

        var history = sp.GetRequiredService<IClipboardHistoryService>();
        await history.InitializeAsync();
        var created = await history.CreateManualTextClipAsync("DI container smoke clip");
        created.Should().NotBeNull();
    }

    [Fact]
    public async Task AppCompositionRoot_WindowsGraph_RegistersWindowsPlatformTypesAndResolvesWithSafeOverrides()
    {
        var paths = CreateIsolatedStoragePaths("di_win");
        using var loggingRuntime = NetClipLoggingHost.Initialize(paths);

        // Verify the ServiceCollection descriptor table registers all Windows concrete implementations
        var rawServices = new ServiceCollection();
        AppCompositionRoot.ConfigureServices(rawServices, paths, loggingRuntime, useWindowsPlatform: true);

        rawServices.Should().Contain(d => d.ServiceType == typeof(ISecretProtector) && d.ImplementationType == typeof(WindowsDpapiSecretProtector));
        rawServices.Should().Contain(d => d.ServiceType == typeof(IClipboardPrivacyInspector) && d.ImplementationType == typeof(WindowsClipboardPrivacyInspector));
        rawServices.Should().Contain(d => d.ServiceType == typeof(IRichClipboardFormatService) && d.ImplementationType == typeof(WindowsRichClipboardFormatService));
        rawServices.Should().Contain(d => d.ServiceType == typeof(IGlobalHotkeyService) && d.ImplementationType == typeof(WindowsGlobalHotkeyService));
        rawServices.Should().Contain(d => d.ServiceType == typeof(IStartupRegistrationService) && d.ImplementationType == typeof(WindowsStartupService));
        rawServices.Should().Contain(d => d.ServiceType == typeof(WindowsMessageWindow));
        rawServices.Should().Contain(d => d.ServiceType == typeof(WindowsClipboardGateway));
        rawServices.Should().Contain(d => d.ServiceType == typeof(WindowsMediaOcrService));

        // Build full Windows graph (overriding only live native window/hook singletons so no OS hooks mutate host)
        await using var sp = AppCompositionRoot.BuildServiceProvider(
            paths,
            loggingRuntime,
            useWindowsPlatform: true,
            configureOverrides: services =>
            {
                services.AddSingleton<IClipboardGateway>(new FakeClipboardGateway());
                services.AddSingleton<IClipboardMonitor>(_ => Substitute.For<IClipboardMonitor>());
                services.AddSingleton<IGlobalHotkeyService>(_ => SubstituteFactory.CreateGlobalHotkeyService());
                services.AddSingleton<IForegroundWindowService>(_ => SubstituteFactory.CreateForegroundWindowService());
            });

        sp.GetRequiredService<ISecretProtector>().Should().BeOfType<WindowsDpapiSecretProtector>();
        sp.GetRequiredService<IClipboardPrivacyInspector>().Should().BeOfType<WindowsClipboardPrivacyInspector>();
        sp.GetRequiredService<IRichClipboardFormatService>().Should().BeOfType<WindowsRichClipboardFormatService>();
        sp.GetRequiredService<IStartupRegistrationService>().Should().BeOfType<WindowsStartupService>();
        sp.GetRequiredService<WindowsMediaOcrService>().Should().NotBeNull();
        sp.GetRequiredService<IOcrManagerService>().Should().BeOfType<OcrRouterService>();
        sp.GetRequiredService<IClipboardHistoryService>().Should().BeOfType<ClipboardHistoryService>();
        sp.GetRequiredService<GlobalHotkeyOrchestrator>().Should().NotBeNull();
        sp.GetRequiredService<ILanSyncService>().Should().BeOfType<LanSyncService>();
    }

    [Fact]
    public void AppCompositionRoot_ConvertBmpBytesToPng_ConvertsValidBmpAndRejectsEmptyOrCorruptBytes()
    {
        // Build a valid 6x4 32-bit DIB -> BMP
        var dib = new byte[40 + 6 * 4 * 4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(0, 4), 40);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4, 4), 6);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8, 4), 4);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12, 2), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14, 2), 32);
        WindowsClipboardGateway.TryBuildBmpFromDib(dib, out var bmp).Should().BeTrue();

        var converted = AppCompositionRoot.ConvertBmpBytesToPng(bmp);
        converted.Should().NotBeNull();
        converted!.Value.Width.Should().Be(6);
        converted.Value.Height.Should().Be(4);
        WindowsClipboardGateway.TryParsePngDimensions(converted.Value.PngBytes, out var pw, out var ph).Should().BeTrue();
        pw.Should().Be(6);
        ph.Should().Be(4);

        AppCompositionRoot.ConvertBmpBytesToPng([]).Should().BeNull();
        AppCompositionRoot.ConvertBmpBytesToPng([0x01, 0x02, 0x03, 0x04]).Should().BeNull();
    }

    // =========================================================================
    // 2. GlobalHotkeyOrchestrator — Sync, Conflicts, Replay, Per-Clip & Dispatch
    // =========================================================================

    [Fact]
    public async Task GlobalHotkeyOrchestrator_SyncAll_TracksConflicts_DisabledActions_AndReplaysToLateViewModel()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("HotkeySync");
        await ws.HistoryService.UpdateSettingsAsync(ws.HistoryService.CurrentSettings with
        {
            HotkeyModifiers = HotkeyModifiers.Control | HotkeyModifiers.Alt,
            HotkeyKey = "V",
            WorkbenchHotkeyModifiers = HotkeyModifiers.Control | HotkeyModifiers.Shift,
            WorkbenchHotkeyKey = "W",
            PlainTextPasteHotkeyModifiers = HotkeyModifiers.None,
            PlainTextPasteHotkeyKey = "",
            PauseCaptureHotkeyModifiers = HotkeyModifiers.Control | HotkeyModifiers.Alt,
            PauseCaptureHotkeyKey = "P"
        });

        var hotkeySvc = Substitute.For<IGlobalHotkeyService>();
        hotkeySvc.RegisterNamed(HotkeyActionIds.QuickPaste, Arg.Any<HotkeyModifiers>(), Arg.Any<string>())
            .Returns(new HotkeyRegistrationResult(true, null));
        hotkeySvc.RegisterNamed(HotkeyActionIds.Workbench, Arg.Any<HotkeyModifiers>(), Arg.Any<string>())
            .Returns(new HotkeyRegistrationResult(false, "Conflict with another app"));
        hotkeySvc.RegisterNamed(HotkeyActionIds.PauseCapture, Arg.Any<HotkeyModifiers>(), Arg.Any<string>())
            .Returns(new HotkeyRegistrationResult(false, "Conflict pause"));

        var coordinator = new PasteExecutionCoordinator(ws.HistoryService, ws.ForegroundWindowService);
        using var orchestrator = new GlobalHotkeyOrchestrator(
            hotkeySvc, ws.HistoryService, ws.ForegroundWindowService, ws.Gateway, coordinator);

        var registered = new Dictionary<string, HotkeyRegistrationResult>();
        var disabled = new List<string>();
        GlobalHotkeySyncSnapshot? callbackSnapshot = null;

        var snapshot = await orchestrator.SyncAllGlobalHotkeysAsync(
            onActionRegistered: (id, r) => registered[id] = r,
            onActionDisabled: id => disabled.Add(id),
            onSnapshotUpdated: s => callbackSnapshot = s);

        snapshot.Should().Be(new GlobalHotkeySyncSnapshot(
            PrimaryConflict: false,
            WorkbenchConflict: true,
            PlainTextConflict: false,
            PauseCaptureConflict: true));
        callbackSnapshot.Should().Be(snapshot);
        orchestrator.GetSnapshot().Should().Be(snapshot);
        orchestrator.GetActiveConflictCount().Should().Be(2);

        registered.Keys.Should().BeEquivalentTo([HotkeyActionIds.QuickPaste, HotkeyActionIds.Workbench, HotkeyActionIds.PauseCapture]);
        disabled.Should().ContainSingle().Which.Should().Be(HotkeyActionIds.PlainTextPaste);
        hotkeySvc.Received(1).UnregisterNamed(HotkeyActionIds.PlainTextPaste);

        // Late-materialized ViewModel replay receives exact cached status and disabled actions
        var replayedReg = new Dictionary<string, HotkeyRegistrationResult>();
        var replayedDisabled = new List<string>();
        orchestrator.ReplayCachedStatus(
            (id, res) => replayedReg[id] = res,
            id => replayedDisabled.Add(id));

        replayedReg.Should().BeEquivalentTo(registered);
        replayedDisabled.Should().Equal(disabled);

        // Exercise actual MainWindowViewModel.ReportHotkeyRegistrationStatus & ReportHotkeyDisabled via replay
        using var mainVm = ws.CreateMainWindowViewModel();
        orchestrator.ReplayCachedStatus(mainVm.ReportHotkeyRegistrationStatus, mainVm.ReportHotkeyDisabled);
        mainVm.HasAnyHotkeyConflict.Should().BeTrue();
        mainVm.ActiveHotkeyConflictCount.Should().Be(2);
    }

    [Fact]
    public async Task GlobalHotkeyOrchestrator_NoOpHotkeyService_DoesNotReportConflicts_AndHandlesCancellationAndDispose()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("HotkeyNoOp");
        using var noOpHotkey = new NoOpGlobalHotkeyService();
        var coordinator = new PasteExecutionCoordinator(ws.HistoryService, ws.ForegroundWindowService);
        using var orchestrator = new GlobalHotkeyOrchestrator(
            noOpHotkey, ws.HistoryService, ws.ForegroundWindowService, ws.Gateway, coordinator);

        var snapshot = await orchestrator.SyncAllGlobalHotkeysAsync();
        snapshot.Should().Be(new GlobalHotkeySyncSnapshot(false, false, false, false));
        orchestrator.GetActiveConflictCount().Should().Be(0);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelledSnapshot = await orchestrator.SyncAllGlobalHotkeysAsync(ct: cts.Token);
        cancelledSnapshot.Should().Be(new GlobalHotkeySyncSnapshot(false, false, false, false));
        await orchestrator.SyncPerClipHotkeysAsync(cts.Token);

        orchestrator.Dispose();
        orchestrator.Dispose(); // idempotent
        var disposedSnapshot = await orchestrator.SyncAllGlobalHotkeysAsync();
        disposedSnapshot.Should().Be(new GlobalHotkeySyncSnapshot(false, false, false, false));
        await orchestrator.SyncPerClipHotkeysAsync();
    }

    [Fact]
    public async Task GlobalHotkeyOrchestrator_SyncPerClipHotkeys_DispatchAndDirectPastes_WorkEndToEnd()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("HotkeyPerClip");
        var entry1 = await ws.HistoryService.CreateManualTextClipAsync("Direct clip one");
        var entry2 = await ws.HistoryService.CreateManualTextClipAsync("Direct clip invalid gesture");
        await ws.HistoryService.SetEntryHotkeyAsync(entry1!.Id, "Ctrl+Alt+1");
        // Write a malformed gesture directly to repository (simulating legacy/corrupted DB row)
        await ws.ClipboardRepository.SetHotkeyGestureAsync(entry2!.Id, "NOT_A_VALID_HOTKEY");

        var hotkeySvc = SubstituteFactory.CreateGlobalHotkeyService();
        var fg = Substitute.For<IForegroundWindowService>();
        fg.CaptureForegroundWindow().Returns(nint.Zero);
        fg.GetLastExternalForegroundWindow().Returns(new nint(0x7777));
        fg.GetProcessNameForWindow(new nint(0x7777)).Returns("notepad");
        fg.RestoreAndPasteAsync(new nint(0x7777), Arg.Any<PasteShortcutStyle>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new PasteExecutionResult(true, false, "notepad", PasteShortcutStyle.CtrlV)));

        var coordinator = new PasteExecutionCoordinator(ws.HistoryService, fg);
        using var logProvider = new TestInMemoryLoggerProvider();
        using var orchestrator = new GlobalHotkeyOrchestrator(
            hotkeySvc, ws.HistoryService, fg, ws.Gateway, coordinator,
            logProvider.CreateLogger<GlobalHotkeyOrchestrator>());

        // 1. Sync per-clip hotkeys: clears old prefix, registers only valid gestures
        await orchestrator.SyncPerClipHotkeysAsync();
        hotkeySvc.Received(1).UnregisterByPrefix(HotkeyActionIds.ClipPrefix);
        hotkeySvc.Received(1).RegisterNamed(HotkeyActionIds.ForClip(entry1.Id), HotkeyModifiers.Control | HotkeyModifiers.Alt, "1");
        hotkeySvc.DidNotReceive().RegisterNamed(HotkeyActionIds.ForClip(entry2.Id), Arg.Any<HotkeyModifiers>(), Arg.Any<string>());

        // 2. Dispatch routing for all 5 named actions + unknown
        var dQuick = orchestrator.ResolveNamedHotkeyDispatch(new HotkeyPressedEventArgs(HotkeyActionIds.QuickPaste));
        dQuick.Should().Be(new HotkeyDispatchDecision(HotkeyDispatchKind.QuickPaste, new nint(0x7777), "notepad"));

        orchestrator.ResolveNamedHotkeyDispatch(new HotkeyPressedEventArgs(HotkeyActionIds.Workbench)).Kind
            .Should().Be(HotkeyDispatchKind.Workbench);
        orchestrator.ResolveNamedHotkeyDispatch(new HotkeyPressedEventArgs(HotkeyActionIds.PlainTextPaste)).Kind
            .Should().Be(HotkeyDispatchKind.PlainTextPaste);
        orchestrator.ResolveNamedHotkeyDispatch(new HotkeyPressedEventArgs(HotkeyActionIds.PauseCapture)).Kind
            .Should().Be(HotkeyDispatchKind.PauseCapture);

        var dClip = orchestrator.ResolveNamedHotkeyDispatch(new HotkeyPressedEventArgs(HotkeyActionIds.ForClip(entry1.Id)));
        dClip.Kind.Should().Be(HotkeyDispatchKind.DirectClip);
        dClip.ClipId.Should().Be(entry1.Id);

        orchestrator.ResolveNamedHotkeyDispatch(new HotkeyPressedEventArgs("unknown.action")).Kind
            .Should().Be(HotkeyDispatchKind.Unknown);

        // 3. Direct clip paste (found & missing)
        (await orchestrator.ExecuteDirectClipHotkeyPasteAsync(entry1.Id, new nint(0x7777))).Should().BeTrue();
        ws.Gateway.LastWrittenEntry!.Id.Should().Be(entry1.Id);
        (await orchestrator.ExecuteDirectClipHotkeyPasteAsync(999_999, new nint(0x7777))).Should().BeFalse();

        // 4. Plain-text global paste: text, files, empty, and gateway exception
        ws.Gateway.NextPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = "Rich text content"
        };
        (await orchestrator.ExecutePlainTextGlobalPasteAsync(new nint(0x7777))).Should().BeTrue();
        ws.Gateway.LastWrittenEntry!.TextContent.Should().Be("Rich text content");
        ws.Gateway.LastWrittenAsPlainText.Should().BeTrue();

        ws.Gateway.NextPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Files,
            FilePaths = [@"C:\a.txt", @"D:\b.txt"]
        };
        (await orchestrator.ExecutePlainTextGlobalPasteAsync(new nint(0x7777))).Should().BeTrue();
        ws.Gateway.LastWrittenEntry!.TextContent.Should().Be("C:\\a.txt\nD:\\b.txt");

        ws.Gateway.NextPayload = null;
        (await orchestrator.ExecutePlainTextGlobalPasteAsync(new nint(0x7777))).Should().BeFalse();

        var throwingGateway = Substitute.For<IClipboardGateway>();
        throwingGateway.ReadAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("Clipboard locked"));
        using var errOrchestrator = new GlobalHotkeyOrchestrator(
            hotkeySvc, ws.HistoryService, fg, throwingGateway, coordinator,
            logProvider.CreateLogger<GlobalHotkeyOrchestrator>());
        (await errOrchestrator.ExecutePlainTextGlobalPasteAsync(new nint(0x7777))).Should().BeFalse();
        logProvider.Entries.Should().Contain(e => e.EventId.Id == 1032);
    }

    // =========================================================================
    // 3. AppSessionOrchestrator — Paste Target, Bootstrap, Maintenance, Tray, Restart & Updater
    // =========================================================================

    [Fact]
    public async Task AppSessionOrchestrator_ExecuteHideAndPaste_ResolvesTargetPriority_HidesWindows_AndNotifiesFailures()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("HidePaste");
        var fg = Substitute.For<IForegroundWindowService>();
        fg.GetLastExternalForegroundWindow().Returns(new nint(0x1001));
        fg.RestoreAndPasteAsync(new nint(0x2002), Arg.Any<PasteShortcutStyle>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new PasteExecutionResult(true, false, "Code", PasteShortcutStyle.CtrlV)));
        fg.RestoreAndPasteAsync(new nint(0x3003), Arg.Any<PasteShortcutStyle>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new PasteExecutionResult(false, false, "Code", PasteShortcutStyle.CtrlV)));
        fg.RestoreAndPasteAsync(new nint(0x4004), Arg.Any<PasteShortcutStyle>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new PasteExecutionResult(false, true, "Taskmgr", PasteShortcutStyle.CtrlV)));

        var coordinator = new PasteExecutionCoordinator(ws.HistoryService, fg);

        // Priority checks
        var ctx = new PasteTargetContext(
            IsQuickPasteVisible: true,
            QuickPasteCapturedHwnd: new nint(0x2002),
            IsQuickPasteAlwaysOpenLocked: false,
            IsMainWindowVisible: true,
            MainWindowCapturedHwnd: new nint(0x3003));

        AppSessionOrchestrator.ResolvePasteTargetHandle(new PasteActionRequestedEventArgs(true, targetWindowHandle: new nint(0x9999)), ctx, fg)
            .Should().Be(new nint(0x9999));
        AppSessionOrchestrator.ResolvePasteTargetHandle(new PasteActionRequestedEventArgs(true, useLastExternalForeground: true), ctx, fg)
            .Should().Be(new nint(0x1001));
        AppSessionOrchestrator.ResolvePasteTargetHandle(new PasteActionRequestedEventArgs(true), ctx, fg)
            .Should().Be(new nint(0x2002));
        AppSessionOrchestrator.ResolvePasteTargetHandle(new PasteActionRequestedEventArgs(true), ctx with { IsQuickPasteVisible = false }, fg)
            .Should().Be(new nint(0x3003));
        AppSessionOrchestrator.ResolvePasteTargetHandle(new PasteActionRequestedEventArgs(true), ctx with { IsQuickPasteVisible = false, IsMainWindowVisible = false }, fg)
            .Should().Be(new nint(0x1001));

        // 1. QuickPaste visible & unlocked -> hides QuickPaste, does NOT hide MainWindow, pastes cleanly
        var qpHidden = false;
        var mainHidden = false;
        var statuses = new List<string>();
        await AppSessionOrchestrator.ExecuteHideAndPasteAsync(
            new PasteActionRequestedEventArgs(true), ctx, ws.HistoryService, fg, coordinator,
            () => qpHidden = true, () => mainHidden = true, statuses.Add);
        qpHidden.Should().BeTrue();
        mainHidden.Should().BeFalse();
        statuses.Should().BeEmpty();

        // 2. QuickPaste always-open locked -> does NOT hide QuickPaste
        qpHidden = false;
        await AppSessionOrchestrator.ExecuteHideAndPasteAsync(
            new PasteActionRequestedEventArgs(true), ctx with { IsQuickPasteAlwaysOpenLocked = true }, ws.HistoryService, fg, coordinator,
            () => qpHidden = true, () => mainHidden = true, statuses.Add);
        qpHidden.Should().BeFalse();

        // 3. MainWindow visible, paste fails (non-elevation) -> hides MainWindow and notifies Ctrl+V fallback
        mainHidden = false;
        statuses.Clear();
        await AppSessionOrchestrator.ExecuteHideAndPasteAsync(
            new PasteActionRequestedEventArgs(true), ctx with { IsQuickPasteVisible = false }, ws.HistoryService, fg, coordinator,
            () => { }, () => mainHidden = true, statuses.Add);
        mainHidden.Should().BeTrue();
        statuses.Should().ContainSingle().Which.Should().Be(Loc.T(LKeys.App_Status_CopiedPressCtrlV));

        // 4. Elevation blocked -> does NOT overwrite status with generic Ctrl+V message (coordinator fires BlockedByElevation)
        statuses.Clear();
        await AppSessionOrchestrator.ExecuteHideAndPasteAsync(
            new PasteActionRequestedEventArgs(true, targetWindowHandle: new nint(0x4004)),
            ctx with { IsQuickPasteVisible = false, IsMainWindowVisible = false },
            ws.HistoryService, fg, coordinator, () => { }, () => { }, statuses.Add);
        statuses.Should().BeEmpty();

        // 5. No external target window -> notifies user
        statuses.Clear();
        await AppSessionOrchestrator.ExecuteHideAndPasteAsync(
            new PasteActionRequestedEventArgs(true, targetWindowHandle: nint.Zero),
            ctx with { IsQuickPasteVisible = false, IsMainWindowVisible = false },
            ws.HistoryService, fg, coordinator, () => { }, () => { }, statuses.Add);
        statuses.Should().ContainSingle().Which.Should().Be(Loc.T(LKeys.App_Status_CopiedNoExternalTarget));
    }

    [Fact]
    public async Task AppSessionOrchestrator_InitializeCoreRuntime_PersistsDeviceIdAndLanKey_AndComputesStartupVisibility()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("BootstrapCore");
        await ws.HistoryService.UpdateSettingsAsync(ws.HistoryService.CurrentSettings with
        {
            HasCompletedOnboarding = true,
            StartMinimizedToTray = false,
            LanDeviceId = "",
            LanSyncEnabled = true,
            LanSyncSharedKey = "weak",
            LanSyncPort = 24567,
            LanDeviceName = "TEST-HOST",
            LogLevel = AppLogLevelOption.Warning,
            LogRetentionDays = 10
        });

        var loggingCtrl = Substitute.For<ILoggingControlService>();
        var lanSync = SubstituteFactory.CreateLanSyncService();

        var result = await AppSessionOrchestrator.InitializeCoreRuntimeAsync(
            ws.HistoryService,
            loggingCtrl,
            lanSync,
            startMinimizedRequested: false);

        result.ShouldShowWorkbenchOnStartup.Should().BeTrue();
        result.Settings.LanDeviceId.Should().NotBeNullOrWhiteSpace();
        result.Settings.LanSyncSharedKey.Length.Should().BeGreaterThanOrEqualTo(LanCryptoHelper.MinSharedKeyLength);
        loggingCtrl.Received(1).ApplySettings(AppLogLevelOption.Warning, result.Settings.AutoRevertDebugLogAfter30Min, result.Settings.EnableStructuredJsonLog);
        loggingCtrl.Received(1).PruneExpiredLogs(10);
        await lanSync.Received(1).StartAsync(24567, result.Settings.LanSyncSharedKey, "TEST-HOST", Arg.Any<CancellationToken>());

        // StartMinimizedRequested suppresses workbench display
        var minResult = await AppSessionOrchestrator.InitializeCoreRuntimeAsync(
            ws.HistoryService,
            loggingCtrl,
            lanSyncService: null,
            startMinimizedRequested: true);
        minResult.ShouldShowWorkbenchOnStartup.Should().BeFalse();
    }

    [Fact]
    public async Task AppSessionOrchestrator_ClipboardCapture_LanAutoWrite_AndStartupMaintenance_HandleSuccessAndErrors()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("CaptureAndMaint");
        using var logProvider = new TestInMemoryLoggerProvider();
        var logger = logProvider.CreateLogger("AppSessionTest");

        // 1. Clipboard capture + LAN auto-broadcast
        await ws.HistoryService.UpdateSettingsAsync(ws.HistoryService.CurrentSettings with
        {
            LanSyncEnabled = true,
            LanAutoBroadcastEnabled = true,
            LanAutoWriteReceivedToClipboard = true
        });
        var lanSync = SubstituteFactory.CreateLanSyncService(isRunning: true);
        ws.Gateway.NextPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = "Captured & broadcast clip"
        };

        var captured = await AppSessionOrchestrator.HandleClipboardChangedAsync(ws.HistoryService, lanSync, logger);
        captured.Should().NotBeNull();
        await lanSync.Received(1).BroadcastClipAsync(Arg.Is<ClipboardEntry>(e => e.Id == captured!.Id), Arg.Any<CancellationToken>());

        // 2. LAN clip received -> auto-write to clipboard when enabled, skip when disabled
        var incoming = ClipboardEntryBuilder.Text("From remote LAN peer").WithId(88).Build();
        (await AppSessionOrchestrator.HandleLanClipReceivedAsync(incoming, ws.HistoryService, logger)).Should().BeTrue();
        ws.Gateway.LastWrittenEntry!.TextContent.Should().Be("From remote LAN peer");

        await ws.HistoryService.UpdateSettingsAsync(ws.HistoryService.CurrentSettings with { LanAutoWriteReceivedToClipboard = false });
        (await AppSessionOrchestrator.HandleLanClipReceivedAsync(incoming, ws.HistoryService, logger)).Should().BeFalse();

        // 3. Startup maintenance tasks with FakeTimeProvider (zero real wait!)
        var fakeTime = new FakeTimeProvider();
        var mockHistory = Substitute.For<IClipboardHistoryService>();
        mockHistory.CleanupOrphanImagesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new OrphanImageCleanupResult(0, 0)));
        var mockUrl = Substitute.For<IUrlPreviewService>();
        var mockUpdater = Substitute.For<IAppUpdateService>();
        mockUpdater.CheckForUpdatesAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new UpdateCheckResult(true, false, "1.0.0", "1.0.0", null, null, "Up to date")));

        var orphanTask = AppSessionOrchestrator.RunStartupOrphanImageCleanupAsync(mockHistory, logger, TimeSpan.FromSeconds(4), fakeTime);
        var urlTask = AppSessionOrchestrator.RunStartupUrlPreviewCacheMaintenanceAsync(mockUrl, logger, TimeSpan.FromSeconds(15), fakeTime);
        var updTask = AppSessionOrchestrator.RunStartupUpdateMaintenanceAndCheckAsync(
            mockUpdater,
            new AppSettings { HasCompletedOnboarding = true, AutoCheckUpdatesOnStartup = true },
            logger,
            TimeSpan.FromSeconds(6),
            TimeSpan.FromSeconds(6),
            fakeTime);

        // Advance fake clock in steps so sequential delays (cleanupDelay -> checkDelay) are each registered and fired deterministically
        for (var step = 0; step < 5 && !(orphanTask.IsCompleted && urlTask.IsCompleted && updTask.IsCompleted); step++)
        {
            fakeTime.Advance(TimeSpan.FromSeconds(6));
            await Task.Delay(15);
        }

        await Task.WhenAll(orphanTask, urlTask, updTask);

        await mockHistory.Received(1).CleanupOrphanImagesAsync(Arg.Any<CancellationToken>());
        await mockUrl.Received(1).PruneCacheAsync(Arg.Any<CancellationToken>());
        mockUpdater.Received(1).CleanupStaleUpdateDownloads();
        await mockUpdater.Received(1).CheckForUpdatesAsync(Arg.Any<CancellationToken>());

        // Update check skipped when onboarding not completed, but stale download cleanup still runs
        mockUpdater.ClearReceivedCalls();
        await AppSessionOrchestrator.RunStartupUpdateMaintenanceAndCheckAsync(
            mockUpdater,
            new AppSettings { HasCompletedOnboarding = false, AutoCheckUpdatesOnStartup = true },
            logger,
            TimeSpan.Zero,
            TimeSpan.Zero);
        mockUpdater.Received(1).CleanupStaleUpdateDownloads();
        await mockUpdater.DidNotReceive().CheckForUpdatesAsync(Arg.Any<CancellationToken>());

        // RunUiTaskSafelyAsync swallows OperationCanceledException and logs+notifies normal errors
        var uiStatuses = new List<string>();
        await AppSessionOrchestrator.RunUiTaskSafelyAsync(
            () => throw new OperationCanceledException(), "CancelledOp", logger, uiStatuses.Add);
        uiStatuses.Should().BeEmpty();

        await AppSessionOrchestrator.RunUiTaskSafelyAsync(
            () => throw new InvalidOperationException("boom"), "OpenDialog", logger, uiStatuses.Add);
        uiStatuses.Should().ContainSingle().Which.Should().Contain("OpenDialog").And.NotContain("boom");
        logProvider.Entries.Should().Contain(e => e.EventId.Id == 1093 && e.Exception is InvalidOperationException && e.Exception.Message == "boom");
    }

    [Fact]
    public void AppSessionOrchestrator_TrayMenuHeaders_And_LeftClickResolution_CoverAllStatesAndLocales()
    {
        var now = new DateTimeOffset(2026, 12, 7, 1, 0, 0, TimeSpan.Zero);

        var enabledSettings = new AppSettings
        {
            CaptureEnabled = true,
            HotkeyModifiers = HotkeyModifiers.Control | HotkeyModifiers.Alt,
            HotkeyKey = "V",
            WorkbenchHotkeyModifiers = HotkeyModifiers.Control | HotkeyModifiers.Shift,
            WorkbenchHotkeyKey = "B",
            PlainTextPasteHotkeyModifiers = HotkeyModifiers.Control | HotkeyModifiers.Shift,
            PlainTextPasteHotkeyKey = "V",
            LanSyncEnabled = true
        };

        var updateAvailable = new UpdateCheckResult(true, true, "1.0.0", "2.1.0", "https://example.com", "notes", "Update available");

        // Active state with online peers and update available
        var headersActive = AppSessionOrchestrator.BuildTrayMenuHeaders(
            enabledSettings,
            capturePausedUntilUtc: null,
            onlineLanPeers: 3,
            lastUpdateCheckResult: updateAvailable,
            nowUtc: now);

        headersActive.OpenQuickPasteHeader.Should().Contain("Ctrl+Alt+V");
        headersActive.OpenWorkbenchHeader.Should().Contain("Ctrl+Shift+B");
        headersActive.PlainTextLatestHeader.Should().Contain("Ctrl+Shift+V");
        headersActive.BroadcastLanHeader.Should().Contain("3");
        headersActive.TogglePauseHeader.Should().Be(Loc.T(LKeys.Tray_Menu_PauseCapture));
        headersActive.Pause15MinHeader.Should().Be(Loc.T(LKeys.Tray_Menu_Pause15Min));
        headersActive.AboutHeader.Should().Contain("2.1.0");

        // Temporarily paused, no hotkeys, LAN disabled, no update, in en-US scope
        using (Loc.BeginScopedLanguage(AppLanguage.EnUs))
        {
            var disabledSettings = new AppSettings
            {
                CaptureEnabled = true,
                HotkeyModifiers = HotkeyModifiers.None,
                HotkeyKey = "",
                WorkbenchHotkeyModifiers = HotkeyModifiers.None,
                WorkbenchHotkeyKey = "",
                PlainTextPasteHotkeyModifiers = HotkeyModifiers.None,
                PlainTextPasteHotkeyKey = "",
                LanSyncEnabled = false
            };

            var headersPausedEn = AppSessionOrchestrator.BuildTrayMenuHeaders(
                disabledSettings,
                capturePausedUntilUtc: now.AddMinutes(9).AddSeconds(10),
                onlineLanPeers: 0,
                lastUpdateCheckResult: null,
                nowUtc: now);

            headersPausedEn.OpenQuickPasteHeader.Should().Be(Loc.T(LKeys.Tray_Menu_OpenQuickPaste));
            headersPausedEn.OpenWorkbenchHeader.Should().Be(Loc.T(LKeys.Tray_Menu_OpenWorkbench));
            headersPausedEn.PlainTextLatestHeader.Should().Be(Loc.T(LKeys.Tray_Menu_PlainTextLatest));
            headersPausedEn.BroadcastLanHeader.Should().Be(Loc.T(LKeys.Tray_Menu_BroadcastLanDisabled));
            headersPausedEn.TogglePauseHeader.Should().Be(Loc.T(LKeys.Tray_Menu_ResumeCapture));
            headersPausedEn.Pause15MinHeader.Should().Contain("10");
            headersPausedEn.AboutHeader.Should().Be(Loc.T(LKeys.Tray_Menu_About));
        }

        // Tray left click routing
        var fg = Substitute.For<IForegroundWindowService>();
        fg.GetLastExternalForegroundWindow().Returns(new nint(0x4242));
        fg.GetProcessNameForWindow(new nint(0x4242)).Returns("Code");

        var popoverClick = AppSessionOrchestrator.ResolveTrayLeftClick(
            new AppSettings { TrayLeftClickAction = TrayLeftClickAction.OpenTrayPopover }, fg);
        popoverClick.Should().Be(new TrayLeftClickDecision(TrayLeftClickAction.OpenTrayPopover, nint.Zero, null));

        var quickClick = AppSessionOrchestrator.ResolveTrayLeftClick(
            new AppSettings { TrayLeftClickAction = TrayLeftClickAction.OpenQuickPaste }, fg);
        quickClick.Should().Be(new TrayLeftClickDecision(TrayLeftClickAction.OpenQuickPaste, new nint(0x4242), "Code"));

        var wbClick = AppSessionOrchestrator.ResolveTrayLeftClick(
            new AppSettings { TrayLeftClickAction = TrayLeftClickAction.OpenWorkbench }, fg);
        wbClick.Should().Be(new TrayLeftClickDecision(TrayLeftClickAction.OpenWorkbench, new nint(0x4242), null));
    }

    [Fact]
    public void AppSessionOrchestrator_RestartFlow_And_UpdateInstallerLaunch_EnforceGuardsSingleFlightAndRollback()
    {
        using var logProvider = new TestInMemoryLoggerProvider();
        var logger = logProvider.CreateLogger("RestartUpdateTest");

        // 1. Restart under dotnet.exe -> dev mode warning
        var flag = 0;
        var devOutcome = AppSessionOrchestrator.ExecuteRestartFlow(
            executablePath: @"C:\Program Files\dotnet\dotnet.exe",
            currentProcessId: 1234,
            isDesktopLifetimeAvailable: true,
            restartInitiatedFlag: ref flag,
            releaseResourcesBeforeSpawn: () => { },
            startReplacementProcess: _ => true,
            releaseSingleInstanceAndShutdown: () => { },
            rollbackServices: _ => { },
            fileExists: _ => true);
        devOutcome.Started.Should().BeFalse();
        devOutcome.DevModeManualRestartRequired.Should().BeTrue();
        devOutcome.ErrorMessage.Should().Be(Loc.T(LKeys.App_Status_DevModeManualRestart));
        flag.Should().Be(0);

        // 2. Restart failure rolls back flag & services
        var rolledBack = false;
        var failOutcome = AppSessionOrchestrator.ExecuteRestartFlow(
            executablePath: @"C:\Apps\NetClip.exe",
            currentProcessId: 1234,
            isDesktopLifetimeAvailable: true,
            restartInitiatedFlag: ref flag,
            releaseResourcesBeforeSpawn: () => { },
            startReplacementProcess: _ => throw new InvalidOperationException("spawn failed"),
            releaseSingleInstanceAndShutdown: () => { },
            rollbackServices: _ => rolledBack = true,
            fileExists: _ => true);
        failOutcome.Started.Should().BeFalse();
        rolledBack.Should().BeTrue();
        failOutcome.ErrorMessage.Should().NotBeNullOrWhiteSpace().And.NotContain("spawn failed");
        flag.Should().Be(0);

        // 3. Restart success & single-flight re-entrancy block
        var shutdownCalled = false;
        ProcessStartInfo? capturedStartInfo = null;
        var okOutcome = AppSessionOrchestrator.ExecuteRestartFlow(
            executablePath: @"C:\Apps\NetClip.exe",
            currentProcessId: 4321,
            isDesktopLifetimeAvailable: true,
            restartInitiatedFlag: ref flag,
            releaseResourcesBeforeSpawn: () => { },
            startReplacementProcess: psi => { capturedStartInfo = psi; return true; },
            releaseSingleInstanceAndShutdown: () => shutdownCalled = true,
            rollbackServices: _ => { },
            fileExists: _ => true);
        okOutcome.Started.Should().BeTrue();
        shutdownCalled.Should().BeTrue();
        capturedStartInfo!.FileName.Should().Be(@"C:\Apps\NetClip.exe");
        flag.Should().Be(1);

        var dupOutcome = AppSessionOrchestrator.ExecuteRestartFlow(
            executablePath: @"C:\Apps\NetClip.exe",
            currentProcessId: 4321,
            isDesktopLifetimeAvailable: true,
            restartInitiatedFlag: ref flag,
            releaseResourcesBeforeSpawn: () => { },
            startReplacementProcess: _ => true,
            releaseSingleInstanceAndShutdown: () => { },
            rollbackServices: _ => { },
            fileExists: _ => true);
        dupOutcome.AlreadyInProgress.Should().BeTrue();

        // 4. Update installer launch: unsupported env, invalid plan, in-progress guard, spawn failure rollback, and success
        flag = 0;
        var updater = Substitute.For<IAppUpdateService>();
        AppSessionOrchestrator.TryExecuteUpdateInstallerLaunch(
            null, true, "setup.exe", 100, ref flag,
            () => { }, _ => true, () => { }, () => { }, logger, out var envErr).Should().BeFalse();
        envErr.Should().Be(Loc.T(LKeys.App_Update_EnvUnsupported));

        updater.TryCreateInstallerLaunchPlan(
            "bad.exe", 100, false, out Arg.Any<InstallerLaunchPlan?>(), out Arg.Any<string?>())
            .Returns(x =>
            {
                x[3] = null;
                x[4] = "Invalid installer path";
                return false;
            });
        AppSessionOrchestrator.TryExecuteUpdateInstallerLaunch(
            updater, true, "bad.exe", 100, ref flag,
            () => { }, _ => true, () => { }, () => { }, logger, out var planErr).Should().BeFalse();
        planErr.Should().Be("Invalid installer path");

        var validPlan = new InstallerLaunchPlan(@"C:\updates\NetClip-Setup.exe", ["/SILENT"], "/SILENT", true, @"C:\updates");
        updater.TryCreateInstallerLaunchPlan(
            validPlan.ExecutablePath, 100, false, out Arg.Any<InstallerLaunchPlan?>(), out Arg.Any<string?>())
            .Returns(x =>
            {
                x[3] = validPlan;
                x[4] = null;
                return true;
            });

        // Spawn throws -> rollback & reset flag
        var updateRolledBack = false;
        AppSessionOrchestrator.TryExecuteUpdateInstallerLaunch(
            updater, true, validPlan.ExecutablePath, 100, ref flag,
            () => { }, _ => throw new InvalidOperationException("uac cancelled"), () => { }, () => updateRolledBack = true,
            logger, out var launchErr).Should().BeFalse();
        updateRolledBack.Should().BeTrue();
        launchErr.Should().NotBeNullOrWhiteSpace().And.NotContain("uac cancelled");
        logProvider.Entries.Should().Contain(e => e.EventId.Id == 1026 && e.Exception is InvalidOperationException && e.Exception.Message == "uac cancelled");
        flag.Should().Be(0);

        // Spawn succeeds -> shutdown called & re-entrant call blocked
        var updateShutdown = false;
        AppSessionOrchestrator.TryExecuteUpdateInstallerLaunch(
            updater, true, validPlan.ExecutablePath, 100, ref flag,
            () => { }, p => p.ExecutablePath == validPlan.ExecutablePath, () => updateShutdown = true, () => { },
            logger, out var okErr).Should().BeTrue();
        okErr.Should().BeNull();
        updateShutdown.Should().BeTrue();
        flag.Should().Be(1);

        AppSessionOrchestrator.TryExecuteUpdateInstallerLaunch(
            updater, true, validPlan.ExecutablePath, 100, ref flag,
            () => { }, _ => true, () => { }, () => { }, logger, out var dupErr).Should().BeFalse();
        dupErr.Should().Be(Loc.T(LKeys.App_Update_RestartInProgress));
    }
}
