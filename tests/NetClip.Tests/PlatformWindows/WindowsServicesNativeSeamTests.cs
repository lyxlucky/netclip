using System.Text;
using AwesomeAssertions;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Platform.Windows;
using NetClip.Platform.Windows.Native;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.PlatformWindows;

[Trait(TestCategories.Key, TestCategories.Unit)]
[Trait(TestCategories.Key, TestCategories.PlatformWindows)]
public sealed class WindowsServicesNativeSeamTests
{
    // =========================================================================
    // 1. WindowsRichClipboardFormatService
    // =========================================================================

    [Fact]
    public void RichClipboardFormatService_ReadRichFormats_HandlesAvailabilityRetriesNormalizationAndNonWindows()
    {
        // Non-Windows short-circuits without touching Win32
        var nonWin = new FakeRichClipboardNative { IsWindows = false };
        var nonWinSvc = new WindowsRichClipboardFormatService(nonWin);
        nonWinSvc.ReadRichFormats().Should().BeEmpty();
        nonWin.OpenAttempts.Should().Be(0);

        // Windows with neither HTML nor RTF available -> no OpenClipboard call
        var native = new FakeRichClipboardNative();
        var svc = new WindowsRichClipboardFormatService(native, () => new nint(0x4242));
        svc.ReadRichFormats().Should().BeEmpty();
        native.OpenAttempts.Should().Be(0);

        // Retry OpenClipboard twice, succeed on 3rd attempt, read HTML + RTF with trailing NUL padding trimmed
        var htmlId = native.FormatIds[ClipboardFormatNames.Html];
        var rtfId = native.FormatIds[ClipboardFormatNames.Rtf];
        native.AvailableFormats.Add(htmlId);
        native.AvailableFormats.Add(rtfId);
        native.Payloads[htmlId] = Encoding.UTF8.GetBytes("<b>Hello</b>\0\0garbage");
        native.Payloads[rtfId] = Encoding.ASCII.GetBytes("{\\rtf1 hi}\0\0");
        native.OpenFailuresRemaining = 2;

        var formats = svc.ReadRichFormats();
        formats.Should().HaveCount(2);
        Encoding.UTF8.GetString(formats.Single(f => f.FormatName == ClipboardFormatNames.Html).Data).Should().Be("<b>Hello</b>");
        Encoding.ASCII.GetString(formats.Single(f => f.FormatName == ClipboardFormatNames.Rtf).Data).Should().Be(@"{\rtf1 hi}");
        native.SleepDelays.Should().Equal(20, 40);
        native.LastOwnerHwnd.Should().Be(new nint(0x4242));
        native.OpenDepth.Should().Be(0);

        // Leading NUL payload or unreadable format skipped cleanly
        native.Payloads[htmlId] = [0x00, 0x41, 0x42];
        native.Payloads.Remove(rtfId);
        svc.ReadRichFormats().Should().BeEmpty();

        // Exhausting all 4 OpenClipboard attempts returns empty safely
        native.SleepDelays.Clear();
        native.OpenFailuresRemaining = 10;
        native.Payloads[htmlId] = Encoding.UTF8.GetBytes("<p>ok</p>");
        svc.ReadRichFormats().Should().BeEmpty();
        native.SleepDelays.Should().Equal(20, 40, 60, 80);
    }

    [Fact]
    public void RichClipboardFormatService_TryWriteTextWithRichFormats_ValidatesPreResolveWritesAndFailurePaths()
    {
        var nonWin = new FakeRichClipboardNative { IsWindows = false };
        var nonWinSvc = new WindowsRichClipboardFormatService(nonWin);
        nonWinSvc.TryWriteTextWithRichFormats("hi", [new ClipboardFormatData(ClipboardFormatNames.Html, [1])]).Should().BeFalse();

        var native = new FakeRichClipboardNative();
        var svc = new WindowsRichClipboardFormatService(native);

        // Empty list or invalid entries must return false WITHOUT calling OpenClipboard/EmptyClipboard
        svc.TryWriteTextWithRichFormats("hi", []).Should().BeFalse();
        svc.TryWriteTextWithRichFormats("hi",
        [
            new ClipboardFormatData("", [1, 2]),
            new ClipboardFormatData(ClipboardFormatNames.Html, [])
        ]).Should().BeFalse();
        native.EmptyCalls.Should().Be(0);

        // Custom format whose RegisterClipboardFormat returns 0 is skipped -> nothing prepared -> no EmptyClipboard
        native.ZeroRegisterNames.Add("BadFormat");
        svc.TryWriteTextWithRichFormats("hi", [new ClipboardFormatData("BadFormat", [1, 2])]).Should().BeFalse();
        native.EmptyCalls.Should().Be(0);

        // OpenClipboard failure returns false cleanly
        native.OpenFailuresRemaining = 10;
        svc.TryWriteTextWithRichFormats("hi", [new ClipboardFormatData(ClipboardFormatNames.Html, Encoding.UTF8.GetBytes("<i>x</i>"))]).Should().BeFalse();
        native.OpenFailuresRemaining = 0;

        // EmptyClipboard failure returns false and still closes clipboard
        native.FailEmptyClipboard = true;
        svc.TryWriteTextWithRichFormats("hi", [new ClipboardFormatData(ClipboardFormatNames.Html, Encoding.UTF8.GetBytes("<i>x</i>"))]).Should().BeFalse();
        native.OpenDepth.Should().Be(0);
        native.FailEmptyClipboard = false;

        // CF_UNICODETEXT write failure aborts cleanly
        native.FailSetFormatIds.Add(Win32Api.CF_UNICODETEXT);
        svc.TryWriteTextWithRichFormats("hi", [new ClipboardFormatData(ClipboardFormatNames.Html, Encoding.UTF8.GetBytes("<i>x</i>"))]).Should().BeFalse();
        native.OpenDepth.Should().Be(0);
        native.FailSetFormatIds.Clear();

        // Happy path: writes CF_UNICODETEXT + HTML + RTF + custom format, all NUL-terminated
        var htmlBytes = Encoding.UTF8.GetBytes("<p>Rich</p>");
        var rtfAlreadyTerminated = Encoding.ASCII.GetBytes("{\\rtf1}\0");
        var customBytes = Encoding.UTF8.GetBytes("custom-data");
        var written = svc.TryWriteTextWithRichFormats("Rich",
        [
            new ClipboardFormatData(ClipboardFormatNames.Html, htmlBytes),
            new ClipboardFormatData(ClipboardFormatNames.Rtf, rtfAlreadyTerminated),
            new ClipboardFormatData("NetClip.CustomFormat", customBytes)
        ]);

        written.Should().BeTrue();
        native.OpenDepth.Should().Be(0);
        native.WrittenPayloads.Should().ContainKey(Win32Api.CF_UNICODETEXT);
        Encoding.Unicode.GetString(native.WrittenPayloads[Win32Api.CF_UNICODETEXT]).Should().Be("Rich\0");
        native.WrittenPayloads[native.FormatIds[ClipboardFormatNames.Html]][^1].Should().Be(0);
        native.WrittenPayloads[native.FormatIds[ClipboardFormatNames.Rtf]].Should().Equal(rtfAlreadyTerminated);
        native.WrittenPayloads.Should().ContainKey(native.FormatIds["NetClip.CustomFormat"]);

        // Static helpers edge coverage
        WindowsRichClipboardFormatService.NormalizeClipboardFormatBytes([]).Should().BeEmpty();
        WindowsRichClipboardFormatService.NormalizeClipboardFormatBytes([0x41, 0x42]).Should().Equal(0x41, 0x42);
        WindowsRichClipboardFormatService.EnsureNullTerminated([]).Should().Equal(0x00);
    }

    // =========================================================================
    // 2. WindowsStartupService
    // =========================================================================

    [Fact]
    public void WindowsStartupService_GetStartupState_CoversAllRegistryStatesAndExceptions()
    {
        using var logProvider = new TestInMemoryLoggerProvider();

        // Non-Windows -> Unsupported
        var nonWin = new FakeStartupRegistryNative { IsWindows = false };
        new WindowsStartupService(nonWin).GetStartupState().Should().Be(StartupRegistrationState.Unsupported);

        var native = new FakeStartupRegistryNative { CurrentProcessPath = @"C:\Program Files\NetClip\NetClip.exe" };
        var svc = new WindowsStartupService(native, logProvider.CreateLogger<WindowsStartupService>());

        // No Run value -> Disabled
        svc.GetStartupState().Should().Be(StartupRegistrationState.Disabled);

        // Matching path -> Enabled
        native.RunCommand = "\"C:\\Program Files\\NetClip\\NetClip.exe\" --minimized";
        svc.GetStartupState().Should().Be(StartupRegistrationState.Enabled);

        // StartupApproved byte[0] odd -> DisabledByTaskManager
        native.StartupApprovedBytes = [0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        svc.GetStartupState().Should().Be(StartupRegistrationState.DisabledByTaskManager);

        // StartupApproved read throws -> swallowed, falls back to path comparison -> Enabled
        native.ThrowOnReadStartupApproved = true;
        svc.GetStartupState().Should().Be(StartupRegistrationState.Enabled);
        native.ThrowOnReadStartupApproved = false;
        native.StartupApprovedBytes = WindowsStartupService.StartupApprovedEnabledBytes;

        // Different executable path -> PathMismatch
        svc.GetStartupState(@"D:\Portable\NetClip.exe").Should().Be(StartupRegistrationState.PathMismatch);

        // Invalid path characters trigger catch fallback string comparison -> PathMismatch vs Enabled
        native.RunCommand = "\"C:\\bad\0path\\NetClip.exe\"";
        svc.GetStartupState(@"C:\Other\NetClip.exe").Should().Be(StartupRegistrationState.PathMismatch);
        svc.GetStartupState("C:\\bad\0path\\NetClip.exe").Should().Be(StartupRegistrationState.Enabled);

        // Running under dotnet.exe skips path mismatch comparison -> Enabled
        native.RunCommand = @"C:\Installed\NetClip.exe --minimized";
        svc.GetStartupState(@"C:\Program Files\dotnet\dotnet.exe").Should().Be(StartupRegistrationState.Enabled);

        // Registry read throws -> logs and returns Disabled
        native.ThrowOnReadRun = true;
        svc.GetStartupState().Should().Be(StartupRegistrationState.Disabled);
        logProvider.Entries.Should().Contain(e => e.Message.Contains("registry_query_exception", StringComparison.Ordinal));
    }

    [Fact]
    public void WindowsStartupService_SetLaunchAtStartup_CoversEnableDisableGuardsAndFailurePaths()
    {
        using var logProvider = new TestInMemoryLoggerProvider();

        // Non-Windows -> false
        new WindowsStartupService(new FakeStartupRegistryNative { IsWindows = false })
            .SetLaunchAtStartup(true, @"C:\NetClip.exe").Should().BeFalse();

        var native = new FakeStartupRegistryNative { CurrentProcessPath = null };
        var svc = new WindowsStartupService(native, logProvider.CreateLogger<WindowsStartupService>());

        // Empty executable path -> refused & logged
        svc.SetLaunchAtStartup(true, null).Should().BeFalse();
        logProvider.Entries.Should().Contain(e => e.Message.Contains("empty_executable_path", StringComparison.Ordinal));

        // dotnet.exe host -> refused & logged
        svc.SetLaunchAtStartup(true, @"C:\Program Files\dotnet\dotnet.exe").Should().BeFalse();
        logProvider.Entries.Should().Contain(e => e.Message.Contains("refused_dotnet_host_path", StringComparison.Ordinal));

        // Run key unavailable on enable / disable -> returns false & logged
        native.FailRunKeyAccess = true;
        svc.SetLaunchAtStartup(true, true, @"C:\Apps\NetClip.exe").Should().BeFalse();
        svc.SetLaunchAtStartup(false).Should().BeFalse();
        native.FailRunKeyAccess = false;

        // Enable with startMinimized=true writes Run command and resets StartupApproved
        native.StartupApprovedBytes = [0x03, 0x00, 0x00, 0x00];
        svc.SetLaunchAtStartup(true, startMinimized: true, @"C:\Apps\NetClip.exe").Should().BeTrue();
        native.RunCommand.Should().Be("\"C:\\Apps\\NetClip.exe\" --minimized");
        native.StartupApprovedBytes.Should().Equal(WindowsStartupService.StartupApprovedEnabledBytes);

        // Enable when StartupApproved reset throws still succeeds and logs warning
        native.ThrowOnResetStartupApproved = true;
        svc.SetLaunchAtStartup(true, startMinimized: false, @"C:\Apps\NetClip.exe").Should().BeTrue();
        native.RunCommand.Should().Be("\"C:\\Apps\\NetClip.exe\"");
        logProvider.Entries.Should().Contain(e => e.Message.Contains("startup_approved_key_write_failed", StringComparison.Ordinal));
        native.ThrowOnResetStartupApproved = false;

        // Disable deletes Run value cleanly
        svc.SetLaunchAtStartup(false).Should().BeTrue();
        native.RunCommand.Should().BeNull();

        // Unexpected registry write exception returns false and logs
        native.ThrowOnWriteOrDelete = true;
        svc.SetLaunchAtStartup(true, @"C:\Apps\NetClip.exe").Should().BeFalse();
        svc.SetLaunchAtStartup(false).Should().BeFalse();
        logProvider.Entries.Should().Contain(e => e.Message.Contains("registry_exception", StringComparison.Ordinal));
    }

    // =========================================================================
    // 3. WindowsGlobalHotkeyService
    // =========================================================================

    [Fact]
    public void WindowsGlobalHotkeyService_RegisterRollbackRecycleDispatchAndDispose_FullMatrix()
    {
        using var logProvider = new TestInMemoryLoggerProvider();
        var window = new FakeHotkeyWindow();
        var native = new FakeHotkeyNative();
        using var svc = new WindowsGlobalHotkeyService(window, native, logProvider.CreateLogger<WindowsGlobalHotkeyService>());

        // 1. Input validation guards
        svc.RegisterNamed("", HotkeyModifiers.Control, "V").Success.Should().BeFalse();
        svc.RegisterNamed(HotkeyActionIds.Workbench, HotkeyModifiers.None, "V").Success.Should().BeFalse();
        svc.RegisterNamed(HotkeyActionIds.Workbench, HotkeyModifiers.Control, "INVALID_KEY").Success.Should().BeFalse();

        // 2. Primary QuickPaste gets PrimaryHotkeyId (0x4E43) and fires BOTH HotkeyPressed & NamedHotkeyPressed
        var primaryFired = 0;
        var namedEvents = new List<string>();
        svc.HotkeyPressed += (_, _) => primaryFired++;
        svc.NamedHotkeyPressed += (_, e) => namedEvents.Add(e.ActionId);

        svc.Register(HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift | HotkeyModifiers.Win, "V")
            .Success.Should().BeTrue();
        native.ActiveHotkeys.Should().ContainKey(0x4E43);
        var primaryBinding = native.ActiveHotkeys[0x4E43];
        primaryBinding.Modifiers.Should().Be(
            Win32Api.MOD_NOREPEAT | Win32Api.MOD_CONTROL | Win32Api.MOD_ALT | Win32Api.MOD_SHIFT | Win32Api.MOD_WIN);
        primaryBinding.Vk.Should().Be((uint)'V');

        // Re-registering exact identical binding is an idempotent no-op (no UnregisterHotKey call)
        var unregBefore = native.UnregisterCalls;
        svc.Register(HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift | HotkeyModifiers.Win, "V")
            .Success.Should().BeTrue();
        native.UnregisterCalls.Should().Be(unregBefore);

        // Trigger primary + unknown ID (unknown ID ignored)
        window.FireHotkey(0x4E43);
        window.FireHotkey(0x9999);
        primaryFired.Should().Be(1);
        namedEvents.Should().Equal(HotkeyActionIds.QuickPaste);

        // 3. Rebinding primary to a conflicting key (Win32 error 1409) rolls back to previous binding!
        native.FailNextRegisterWithError = 1409;
        var conflictRes = svc.Register(HotkeyModifiers.Control, "Q");
        conflictRes.Success.Should().BeFalse();
        conflictRes.ErrorMessage.Should().NotBeNullOrWhiteSpace();
        native.ActiveHotkeys.Should().ContainKey(0x4E43);
        native.ActiveHotkeys[0x4E43].Vk.Should().Be((uint)'V', "failed rebind must roll back to the previous working hotkey");

        // 4. Failed registration when rollback also fails (generic Win32 error 87) recycles dynamic ID cleanly
        svc.RegisterNamed(HotkeyActionIds.Workbench, HotkeyModifiers.Alt, "W").Success.Should().BeTrue();
        var wbId = native.ActiveHotkeys.Single(kv => kv.Key != 0x4E43).Key;
        native.FailRegisterCount = 2; // fail new register AND fail rollback
        native.FailNextRegisterWithError = 87;
        var doubleFail = svc.RegisterNamed(HotkeyActionIds.Workbench, HotkeyModifiers.Alt, "E");
        doubleFail.Success.Should().BeFalse();
        doubleFail.ErrorMessage.Should().Contain("87");
        native.ActiveHotkeys.Should().NotContainKey(wbId);

        // Next dynamic registration reuses the recycled ID
        svc.RegisterNamed("clip:10", HotkeyModifiers.Control, "F1").Success.Should().BeTrue();
        native.ActiveHotkeys.Should().ContainKey(wbId);

        // Trigger non-primary hotkey -> fires NamedHotkeyPressed only (NOT HotkeyPressed)
        window.FireHotkey(wbId);
        primaryFired.Should().Be(1);
        namedEvents.Should().Equal(HotkeyActionIds.QuickPaste, "clip:10");

        // 5. Prefix unregister + named unregister + no-op unregister on missing action
        svc.RegisterNamed("clip:11", HotkeyModifiers.Control, "F2").Success.Should().BeTrue();
        svc.UnregisterByPrefix("clip:");
        svc.UnregisterByPrefix("clip:"); // empty prefix match -> safe no-op
        svc.UnregisterNamed("does-not-exist"); // missing -> safe no-op
        native.ActiveHotkeys.Keys.Should().Equal(0x4E43);

        // 6. Unregister() removes primary; UnregisterAll() on empty is safe no-op
        svc.Unregister();
        native.ActiveHotkeys.Should().BeEmpty();
        svc.UnregisterAll();

        // 7. ObjectDisposedException from underlying message window is handled safely across all methods
        window.ThrowDisposed = true;
        svc.Register(HotkeyModifiers.Control, "K").Success.Should().BeFalse();
        svc.UnregisterNamed(HotkeyActionIds.QuickPaste);
        svc.UnregisterByPrefix("clip:");
        svc.UnregisterAll();
        window.ThrowDisposed = false;

        // 8. Dispose unregisters remaining hotkeys, detaches event, is idempotent, and rejects subsequent Register
        svc.RegisterNamed(HotkeyActionIds.PauseCapture, HotkeyModifiers.Control, "P").Success.Should().BeTrue();
        svc.Dispose();
        svc.Dispose();
        native.ActiveHotkeys.Should().BeEmpty();
        svc.Register(HotkeyModifiers.Control, "V").Success.Should().BeFalse();
    }

    [Fact]
    public void WindowsGlobalHotkeyService_ConcurrentDisposeDuringRegisterNamed_NeverLeaksOsHotkey()
    {
        var window = new FakeHotkeyWindow();
        var native = new FakeHotkeyNative();
        var svc = new WindowsGlobalHotkeyService(window, native);

        // Simulate Dispose() firing concurrently right while Win32 RegisterHotKey is executing
        native.OnBeforeRegister = () => svc.Dispose();

        var res = svc.Register(HotkeyModifiers.Control | HotkeyModifiers.Alt, "Z");
        res.Success.Should().BeFalse("concurrent Dispose during RegisterHotKey must abort registration");
        native.ActiveHotkeys.Should().BeEmpty("hotkey registered concurrently with Dispose must be unregistered immediately without leaking");
    }

    // =========================================================================
    // 4. WindowsMediaOcrService — Timeout, Cancellation, Exit Codes & OS Guards
    // =========================================================================

    [Fact]
    public async Task WindowsMediaOcrService_HandlesInternalTimeoutWithoutThrowing_CallerCancellation_AndAllExitCodes()
    {
        using var logs = new TestInMemoryLoggerProvider();
        var logger = logs.CreateLogger<WindowsMediaOcrService>();
        byte[] samplePng = [0x89, 0x50, 0x4E, 0x47];

        // 1. OS unsupported
        var unsupported = new WindowsMediaOcrService(
            TimeSpan.FromSeconds(5),
            (_, _) => Task.FromResult((true, 0, "ok", "")),
            isConfiguredOverride: false,
            logger);
        (await unsupported.RecognizeAsync(samplePng)).IsConfigured.Should().BeFalse();

        // 2. Empty image
        var emptyCheck = new WindowsMediaOcrService(
            TimeSpan.FromSeconds(5),
            (_, _) => Task.FromResult((true, 0, "ok", "")),
            isConfiguredOverride: true,
            logger);
        var emptyRes = await emptyCheck.RecognizeAsync([]);
        emptyRes.IsConfigured.Should().BeTrue();
        emptyRes.Succeeded.Should().BeFalse();

        // 3. Internal timeout (OperationCanceledException while external ct is NOT canceled) -> friendly timeout result, NOT thrown!
        var timedOutSvc = new WindowsMediaOcrService(
            TimeSpan.FromMilliseconds(20),
            async (_, token) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5), token);
                return (true, 0, "late", "");
            },
            isConfiguredOverride: true,
            logger);
        var timeoutRes = await timedOutSvc.RecognizeAsync(samplePng, CancellationToken.None);
        timeoutRes.Succeeded.Should().BeFalse();
        timeoutRes.NoticeMessage.Should().NotBeNullOrWhiteSpace();
        logs.Entries.Should().Contain(e => e.EventId.Name == "WindowsOcrTimedOut");

        // 4. Caller cancellation MUST rethrow OperationCanceledException
        using var callerCts = new CancellationTokenSource();
        callerCts.Cancel();
        var cancelAct = async () => await timedOutSvc.RecognizeAsync(samplePng, callerCts.Token);
        await cancelAct.Should().ThrowAsync<OperationCanceledException>();

        // 5. Process fails to start, ExitCode 3 (no language pack), non-zero exit code, empty stdout, multi-line stdout, exception
        var startFail = new WindowsMediaOcrService(TimeSpan.FromSeconds(5), (_, _) => Task.FromResult((false, -1, "", "")), true, logger);
        (await startFail.RecognizeAsync(samplePng)).Succeeded.Should().BeFalse();

        var noLangPack = new WindowsMediaOcrService(TimeSpan.FromSeconds(5), (_, _) => Task.FromResult((true, 3, "", "")), true, logger);
        var noLangRes = await noLangPack.RecognizeAsync(samplePng);
        noLangRes.IsConfigured.Should().BeFalse();
        noLangRes.Succeeded.Should().BeFalse();

        var errExit = new WindowsMediaOcrService(TimeSpan.FromSeconds(5), (_, _) => Task.FromResult((true, 1, "", new string('E', 300))), true, logger);
        (await errExit.RecognizeAsync(samplePng)).Succeeded.Should().BeFalse();

        var emptyOut = new WindowsMediaOcrService(TimeSpan.FromSeconds(5), (_, _) => Task.FromResult((true, 0, "   \r\n ", "")), true, logger);
        var emptyOutRes = await emptyOut.RecognizeAsync(samplePng);
        emptyOutRes.Succeeded.Should().BeTrue();
        emptyOutRes.LineCount.Should().Be(0);

        var okOut = new WindowsMediaOcrService(TimeSpan.FromSeconds(5), (_, _) => Task.FromResult((true, 0, "Line 1\r\nLine 2\r\n", "")), true, logger);
        var okRes = await okOut.RecognizeAsync(samplePng);
        okRes.Succeeded.Should().BeTrue();
        okRes.LineCount.Should().Be(2);
        okRes.ExtractedText.Should().Be($"Line 1{Environment.NewLine}Line 2");

        var throwingSvc = new WindowsMediaOcrService(TimeSpan.FromSeconds(5), (_, _) => throw new InvalidOperationException("proc boom"), true, logger);
        (await throwingSvc.RecognizeAsync(samplePng)).Succeeded.Should().BeFalse();
    }

    // =========================================================================
    // Fakes
    // =========================================================================

    private sealed class FakeRichClipboardNative : IWindowsRichClipboardNative
    {
        private uint _nextFormatId = 0xC100;

        public bool IsWindows { get; set; } = true;
        public Dictionary<string, uint> FormatIds { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> ZeroRegisterNames { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<uint> AvailableFormats { get; } = [];
        public Dictionary<uint, byte[]> Payloads { get; } = [];
        public Dictionary<uint, byte[]> WrittenPayloads { get; } = [];
        public HashSet<uint> FailSetFormatIds { get; } = [];
        public List<int> SleepDelays { get; } = [];
        public int OpenAttempts { get; private set; }
        public int OpenFailuresRemaining { get; set; }
        public int OpenDepth { get; private set; }
        public nint LastOwnerHwnd { get; private set; }
        public int EmptyCalls { get; private set; }
        public bool FailEmptyClipboard { get; set; }

        public uint RegisterClipboardFormat(string formatName)
        {
            if (ZeroRegisterNames.Contains(formatName))
            {
                return 0;
            }

            if (!FormatIds.TryGetValue(formatName, out var id))
            {
                id = _nextFormatId++;
                FormatIds[formatName] = id;
            }

            return id;
        }

        public bool IsClipboardFormatAvailable(uint formatId) => AvailableFormats.Contains(formatId);

        public bool OpenClipboard(nint ownerHwnd)
        {
            OpenAttempts++;
            LastOwnerHwnd = ownerHwnd;
            if (OpenFailuresRemaining > 0)
            {
                OpenFailuresRemaining--;
                return false;
            }

            OpenDepth++;
            return true;
        }

        public bool CloseClipboard()
        {
            if (OpenDepth > 0) OpenDepth--;
            return true;
        }

        public bool EmptyClipboard()
        {
            EmptyCalls++;
            if (FailEmptyClipboard) return false;
            WrittenPayloads.Clear();
            return true;
        }

        public bool TryReadRawFormat(uint formatId, int maxBytes, out byte[] rawBytes)
        {
            if (Payloads.TryGetValue(formatId, out var data) && data.Length > 0 && data.Length <= maxBytes)
            {
                rawBytes = data;
                return true;
            }

            rawBytes = Array.Empty<byte>();
            return false;
        }

        public bool TrySetFormat(uint formatId, byte[] bytes)
        {
            if (FailSetFormatIds.Contains(formatId))
            {
                return false;
            }

            WrittenPayloads[formatId] = bytes;
            return true;
        }

        public void Sleep(int milliseconds) => SleepDelays.Add(milliseconds);
    }

    private sealed class FakeStartupRegistryNative : IWindowsStartupRegistryNative
    {
        public bool IsWindows { get; set; } = true;
        public string? CurrentProcessPath { get; set; }
        public string? RunCommand { get; set; }
        public byte[]? StartupApprovedBytes { get; set; }
        public bool FailRunKeyAccess { get; set; }
        public bool ThrowOnReadRun { get; set; }
        public bool ThrowOnReadStartupApproved { get; set; }
        public bool ThrowOnResetStartupApproved { get; set; }
        public bool ThrowOnWriteOrDelete { get; set; }

        public string? ReadRunCommand(string runKeyPath, string valueName)
        {
            if (ThrowOnReadRun) throw new UnauthorizedAccessException("Simulated HKCU read failure");
            return RunCommand;
        }

        public byte[]? ReadStartupApprovedBytes(string approvedKeyPath, string valueName)
        {
            if (ThrowOnReadStartupApproved) throw new InvalidOperationException("Simulated StartupApproved read error");
            return StartupApprovedBytes;
        }

        public bool TryWriteRunCommand(string runKeyPath, string valueName, string command)
        {
            if (ThrowOnWriteOrDelete) throw new UnauthorizedAccessException("Simulated write failure");
            if (FailRunKeyAccess) return false;
            RunCommand = command;
            return true;
        }

        public void ResetStartupApprovedIfPresent(string approvedKeyPath, string valueName, byte[] enabledBytes)
        {
            if (ThrowOnResetStartupApproved) throw new UnauthorizedAccessException("Simulated approved write failure");
            if (StartupApprovedBytes is not null)
            {
                StartupApprovedBytes = (byte[])enabledBytes.Clone();
            }
        }

        public bool TryDeleteRunCommand(string runKeyPath, string valueName)
        {
            if (ThrowOnWriteOrDelete) throw new UnauthorizedAccessException("Simulated delete failure");
            if (FailRunKeyAccess) return false;
            RunCommand = null;
            return true;
        }
    }

    private sealed class FakeHotkeyWindow : IWindowsHotkeyWindow
    {
        public bool ThrowDisposed { get; set; }
        public event EventHandler<int>? HotkeyTriggered;

        public T Invoke<T>(Func<nint, T> action)
        {
            if (ThrowDisposed) throw new ObjectDisposedException(nameof(FakeHotkeyWindow));
            return action(new nint(0x7777));
        }

        public void Invoke(Action<nint> action)
        {
            if (ThrowDisposed) throw new ObjectDisposedException(nameof(FakeHotkeyWindow));
            action(new nint(0x7777));
        }

        public void FireHotkey(int id) => HotkeyTriggered?.Invoke(this, id);
    }

    private sealed class FakeHotkeyNative : IWindowsHotkeyNative
    {
        public Dictionary<int, (uint Modifiers, uint Vk)> ActiveHotkeys { get; } = [];
        public int UnregisterCalls { get; private set; }
        public int FailNextRegisterWithError { get; set; }
        public int FailRegisterCount { get; set; }
        public Action? OnBeforeRegister { get; set; }

        public bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint vk, out int lastWin32Error)
        {
            var hook = OnBeforeRegister;
            OnBeforeRegister = null;
            hook?.Invoke();

            if (FailNextRegisterWithError != 0)
            {
                lastWin32Error = FailNextRegisterWithError;
                if (FailRegisterCount > 1)
                {
                    FailRegisterCount--;
                }
                else
                {
                    FailRegisterCount = 0;
                    FailNextRegisterWithError = 0;
                }

                return false;
            }

            ActiveHotkeys[id] = (modifiers, vk);
            lastWin32Error = 0;
            return true;
        }

        public bool UnregisterHotKey(nint hwnd, int id)
        {
            UnregisterCalls++;
            return ActiveHotkeys.Remove(id);
        }
    }
}
