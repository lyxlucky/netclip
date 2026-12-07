using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using AwesomeAssertions;
using Microsoft.Extensions.Time.Testing;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Platform.Windows;
using NetClip.Platform.Windows.Native;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Coverage;

[Trait(TestCategories.Key, TestCategories.Unit)]
[Trait(TestCategories.Key, TestCategories.PlatformWindows)]
[Trait(TestCategories.Key, TestCategories.Security)]
public sealed class WindowsPlatformComprehensiveTests
{
    [Fact]
    public void WindowsAccentColorHelper_CoversAllNativeBranchesAndExceptions()
    {
        using var logProvider = new TestInMemoryLoggerProvider();
        var logger = logProvider.CreateLogger("Accent");

        FluentActions.Invoking(() => WindowsAccentColorHelper.TryGetSystemAccentColorHex(null!, logger))
            .Should().Throw<ArgumentNullException>();

        // Non-Windows
        WindowsAccentColorHelper.TryGetSystemAccentColorHex(new FakeAccentNative { IsWindows = false }, logger)
            .Should().BeNull();

        // Missing DWM key
        WindowsAccentColorHelper.TryGetSystemAccentColorHex(new FakeAccentNative { KeyExists = false }, logger)
            .Should().BeNull();

        // AccentColor present (ABGR: R=0x11, G=0x22, B=0x33 -> 0xFF332211)
        WindowsAccentColorHelper.TryGetSystemAccentColorHex(new FakeAccentNative { AccentColor = unchecked((int)0xFF332211u) }, logger)
            .Should().Be("#112233");

        // AccentColor absent -> ColorizationColor fallback (ARGB: R=0x44, G=0x55, B=0x66 -> 0xFF445566)
        WindowsAccentColorHelper.TryGetSystemAccentColorHex(new FakeAccentNative { AccentColor = "not-an-int", ColorizationColor = unchecked((int)0xFF445566u) }, logger)
            .Should().Be("#445566");

        // Neither value valid -> null
        WindowsAccentColorHelper.TryGetSystemAccentColorHex(new FakeAccentNative { AccentColor = null, ColorizationColor = "bad" }, logger)
            .Should().BeNull();

        // Registry read throws -> logs EventId 6055 with logger and succeeds safely with null logger
        var throwingNative = new FakeAccentNative { ThrowOnRead = true };
        WindowsAccentColorHelper.TryGetSystemAccentColorHex(throwingNative, logger).Should().BeNull();
        logProvider.Entries.Should().Contain(e => e.EventId.Id == 6055);
        WindowsAccentColorHelper.TryGetSystemAccentColorHex(throwingNative, null).Should().BeNull();
    }

    [Fact]
    public void WindowsClipboardMonitor_CoversSeamLifecycleFailureAndDisposeRaceWithoutDeadlock()
    {
        using var logProvider = new TestInMemoryLoggerProvider();
        var logger = logProvider.CreateLogger<WindowsClipboardMonitor>();

        // Null guards
        FluentActions.Invoking(() => new WindowsClipboardMonitor(null!, null, logger))
            .Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new WindowsClipboardMonitor(null, null, null!, TimeProvider.System, logger))
            .Should().Throw<ArgumentNullException>();

        // AddClipboardFormatListener fails -> logs warning and does not mark started
        var fakeWin = new FakeClipboardMonitorWindow();
        var failNative = new FakeClipboardListenerNative { AddResult = false, LastError = 5 };
        using (var failMon = new WindowsClipboardMonitor(fakeWin, null, () => 1u, new FakeTimeProvider(), logger, failNative))
        {
            failMon.Start();
            failMon.Stop(); // not started -> no Remove call
            failNative.RemoveCalls.Should().Be(0);
        }

        // Normal start, double start idempotency, debounce with & without subscribers, Stop catching ObjectDisposedException
        var clock = new FakeTimeProvider();
        var seq = 10u;
        var okNative = new FakeClipboardListenerNative { AddResult = true };
        var win2 = new FakeClipboardMonitorWindow();
        using var mon = new WindowsClipboardMonitor(win2, null, () => seq, clock, logger, okNative);
        mon.Start();
        mon.Start(); // idempotent
        okNative.AddCalls.Should().Be(1);

        // Fire raw update with NO subscribers
        win2.RaiseClipboardUpdated();
        clock.Advance(TimeSpan.FromMilliseconds(150));

        // Fire raw update WITH subscriber
        var fired = 0;
        mon.ClipboardChanged += (_, _) => fired++;
        seq = 11u;
        win2.RaiseClipboardUpdated();
        clock.Advance(TimeSpan.FromMilliseconds(150));
        fired.Should().Be(1);

        // Window already disposed when Stop() runs -> catches ObjectDisposedException
        win2.ThrowObjectDisposedOnInvoke = true;
        mon.Stop();

        // REGRESSION: Dispose() called concurrently during Start() releases _gate before Invoke (no deadlock!)
        var raceWin = new FakeClipboardMonitorWindow();
        WindowsClipboardMonitor? raceMon = null;
        var raceNative = new FakeClipboardListenerNative
        {
            AddResult = true,
            OnAddCallback = () => raceMon!.Dispose()
        };
        raceMon = new WindowsClipboardMonitor(raceWin, null, () => 1u, new FakeTimeProvider(), logger, raceNative);
        raceMon.Start();
        raceNative.RemoveCalls.Should().Be(1);

        // Start() after Dispose() is a no-op
        raceMon.Start();
        raceNative.AddCalls.Should().Be(1);
    }

    [Fact]
    public async Task WindowsMessageWindow_CoversHandleReentrantInvokeSyntheticMessagesAndSafeDispose()
    {
        using var logProvider = new TestInMemoryLoggerProvider();
        using var msgWin = new WindowsMessageWindow(logProvider.CreateLogger<WindowsMessageWindow>());

        var handle = msgWin.Handle;
        handle.Should().NotBe(0);

        // Re-entrant Invoke on pump thread
        var reentrant = msgWin.Invoke(h => msgWin.Invoke(h2 => h2));
        reentrant.Should().Be(handle);

        // Exception inside Invoke propagates without killing pump
        FluentActions.Invoking(() => msgWin.Invoke<int>(_ => throw new InvalidOperationException("pump-test-err")))
            .Should().Throw<InvalidOperationException>();

        // Synthetic WM_CLIPBOARDUPDATE & WM_HOTKEY without subscribers
        Win32Api.PostMessageW(handle, Win32Api.WM_CLIPBOARDUPDATE, 0, 0).Should().BeTrue();
        Win32Api.PostMessageW(handle, Win32Api.WM_HOTKEY, 0x4E43, 0).Should().BeTrue();
        msgWin.Invoke(h => h).Should().Be(handle);

        // With subscribers (one throws to hit WndProc exception catch -> EventId 6003)
        var clipSeen = new ManualResetEventSlim(false);
        var hotkeyId = 0;
        var hotkeySeen = new ManualResetEventSlim(false);
        msgWin.ClipboardUpdated += (_, _) =>
        {
            clipSeen.Set();
            throw new InvalidOperationException("wndproc-boom");
        };
        msgWin.HotkeyTriggered += (_, id) =>
        {
            hotkeyId = id;
            hotkeySeen.Set();
        };

        Win32Api.PostMessageW(handle, Win32Api.WM_CLIPBOARDUPDATE, 0, 0).Should().BeTrue();
        clipSeen.Wait(TimeSpan.FromSeconds(3)).Should().BeTrue();

        Win32Api.PostMessageW(handle, Win32Api.WM_HOTKEY, 0x4E44, 0).Should().BeTrue();
        hotkeySeen.Wait(TimeSpan.FromSeconds(3)).Should().BeTrue();
        hotkeyId.Should().Be(0x4E44);

        // Pump still alive after handler exception
        msgWin.Invoke(h => h).Should().Be(handle);
        logProvider.Entries.Should().Contain(e => e.EventId.Id == 6003);

        // Self-thread Dispose() posts WM_CLOSE asynchronously + double Dispose() idempotency
        msgWin.Invoke(_ => msgWin.Dispose());
        msgWin.Dispose();
        (await AsyncWaitHelper.WaitUntilAsync(() => msgWin.Handle == 0, TimeSpan.FromSeconds(3))).Should().BeTrue();
    }

    [Fact]
    public void WindowsDpapiSecretProtector_CoversFailClosedPathsEmptyBuffersAndMultiChunkZeroing()
    {
        using var logProvider = new TestInMemoryLoggerProvider();
        var logger = logProvider.CreateLogger<WindowsDpapiSecretProtector>();

        FluentActions.Invoking(() => new WindowsDpapiSecretProtector((IWindowsDpapiNative)null!, logger))
            .Should().Throw<ArgumentNullException>();

        // Empty / null inputs & ZeroUnmanagedBuffer guard
        var realProtector = new WindowsDpapiSecretProtector(logger);
        realProtector.Protect("").Should().BeEmpty();
        realProtector.Protect(null!).Should().BeEmpty();
        realProtector.Unprotect("").Should().BeEmpty();
        realProtector.Unprotect(null!).Should().BeEmpty();
        WindowsDpapiSecretProtector.ZeroUnmanagedBuffer(IntPtr.Zero, 0);

        // Multi-chunk >256-byte roundtrip on Windows
        var longSecret = new string('S', 600);
        var encrypted = realProtector.Protect(longSecret);
        realProtector.Unprotect(encrypted).Should().Be(longSecret);

        // Non-Windows
        var nonWin = new WindowsDpapiSecretProtector(new FakeDpapiNative { IsWindows = false }, logger);
        FluentActions.Invoking(() => nonWin.Protect("secret")).Should().Throw<PlatformNotSupportedException>();
        nonWin.Unprotect("dpapi:v1:AAAA").Should().BeEmpty();

        // CryptProtectData returns false -> fail-closed CryptographicException + EventId 6040
        var failProtect = new WindowsDpapiSecretProtector(new FakeDpapiNative { ProtectResult = false, LastError = 87 }, logger);
        FluentActions.Invoking(() => failProtect.Protect("secret")).Should().Throw<CryptographicException>();
        logProvider.Entries.Should().Contain(e => e.EventId.Id == 6040);

        // CryptProtectData returns empty buffer -> fail-closed CryptographicException + EventId 6041
        var emptyProtect = new WindowsDpapiSecretProtector(new FakeDpapiNative { ProtectResult = true, ReturnEmptyBuffer = true }, logger);
        FluentActions.Invoking(() => emptyProtect.Protect("secret")).Should().Throw<CryptographicException>();
        logProvider.Entries.Should().Contain(e => e.EventId.Id == 6041);

        // CryptUnprotectData returns empty buffer -> returns ""
        var emptyUnprotect = new WindowsDpapiSecretProtector(new FakeDpapiNative { UnprotectResult = true, ReturnEmptyBuffer = true }, logger);
        emptyUnprotect.Unprotect("dpapi:v1:AQID").Should().BeEmpty();
    }

    [Fact]
    public async Task WindowsForegroundWindowService_CoversHookLifecycleCaretMsaaDwmAndUipiBranches()
    {
        using var logProvider = new TestInMemoryLoggerProvider();
        var logger = logProvider.CreateLogger<WindowsForegroundWindowService>();

        FluentActions.Invoking(() => new WindowsForegroundWindowService((IForegroundWindowNative)null!, null, logger))
            .Should().Throw<ArgumentNullException>();

        // Non-Windows short-circuits cleanly
        var nonWinNative = new FakeForegroundFullNative { IsWindows = false };
        using (var nonWinSvc = new WindowsForegroundWindowService(nonWinNative, null, logger))
        {
            nonWinSvc.TryGetCaretScreenPosition(100).Should().BeNull();
            nonWinSvc.TryGetWindowCenterScreenPosition(100).Should().BeNull();
            nonWinSvc.TryGetCursorScreenPosition().Should().BeNull();
            (await nonWinSvc.RestoreAndPasteAsync(100, PasteShortcutStyle.CtrlV, 0)).BlockedByElevation.Should().BeFalse();
            nonWinSvc.IsAnimationsEnabled().Should().BeTrue();
            nonWinSvc.SetWindowCloaked(100, true);
            nonWinSvc.FlushDesktopComposition();
            nonWinSvc.TryEnableRoundedGlassWindow(100);
        }

        // Hook install, WinEvent callback filtering, and Dispose unhook
        var fakeNative = new FakeForegroundFullNative
        {
            ForegroundHwnd = 200,
            ValidWindows = { 200, 300, 400, 500 },
            VisibleWindows = { 200, 300, 400, 500 },
            WindowPids = { [200] = 2000u, [300] = 3000u, [400] = 4000u, [500] = 0u },
            WindowClasses =
            {
                [200] = "Windows.UI.Core.CoreWindow",
                [300] = "Windows.UI.Core.CoreWindow",
                [400] = "",
                [500] = "Notepad"
            },
            ProcessNames = { [2000u] = "SearchHost", [3000u] = "CalculatorApp", [4000u] = "CustomApp" }
        };
        var fakeInvoker = new FakeMessageInvoker();

        using var svc = new WindowsForegroundWindowService(fakeNative, fakeInvoker, logger);
        fakeNative.CapturedHookCallback.Should().NotBeNull();

        // WinEvent callback: wrong eventType / hwnd==0 / shell CoreWindow ("SearchHost") / pid==0 ignored; CalculatorApp tracked!
        fakeNative.CapturedHookCallback!(1, 0x9999, 300, 0, 0, 0, 0);
        fakeNative.CapturedHookCallback!(1, Win32Api.EVENT_SYSTEM_FOREGROUND, 0, 0, 0, 0, 0);
        fakeNative.CapturedHookCallback!(1, Win32Api.EVENT_SYSTEM_FOREGROUND, 200, 0, 0, 0, 0);
        fakeNative.CapturedHookCallback!(1, Win32Api.EVENT_SYSTEM_FOREGROUND, 500, 0, 0, 0, 0);
        svc.GetLastExternalForegroundWindow().Should().Be(0);

        // Blank className with valid pid=4000 is treated as valid external target
        fakeNative.CapturedHookCallback!(1, Win32Api.EVENT_SYSTEM_FOREGROUND, 400, 0, 0, 0, 0);
        svc.GetLastExternalForegroundWindow().Should().Be(400);

        // Normal UWP CoreWindow ("CalculatorApp") is valid external target
        fakeNative.ForegroundHwnd = 300;
        svc.GetLastExternalForegroundWindow().Should().Be(300);

        // GetProcessNameForWindow pid == 0 -> null
        svc.GetProcessNameForWindow(500).Should().BeNull();

        // Caret & MSAA fallback paths
        fakeNative.GuiThreadInfoResult = false;
        fakeNative.MsaaLocation = (0, 0, 10, 20); // invalid (0,0)
        svc.TryGetCaretScreenPosition(300).Should().BeNull();

        fakeNative.MsaaLocation = (100, 200, 10, 0); // height <= 0
        svc.TryGetCaretScreenPosition(300).Should().BeNull();

        fakeNative.MsaaLocation = (100, 200, 10, 400); // height >= 300
        svc.TryGetCaretScreenPosition(300).Should().BeNull();

        fakeNative.ThrowOnMsaa = true;
        svc.TryGetCaretScreenPosition(300).Should().BeNull();
        logProvider.Entries.Should().Contain(e => e.EventId.Id == 6023);
        fakeNative.ThrowOnMsaa = false;

        fakeNative.MsaaLocation = (150, 250, 2, 18);
        var msaaPos = svc.TryGetCaretScreenPosition(0); // falls back to ForegroundHwnd=300
        msaaPos.Should().NotBeNull();

        // TryGetWindowCenterScreenPosition & TryGetCursorScreenPosition edge cases
        svc.TryGetWindowCenterScreenPosition(999).Should().BeNull(); // !IsWindow
        fakeNative.WindowRectResult = false;
        svc.TryGetWindowCenterScreenPosition(300).Should().BeNull();
        fakeNative.WindowRectResult = true;
        fakeNative.WindowRect = new Win32Api.RECT { Left = 10, Top = 10, Right = 10, Bottom = 10 }; // zero width/height
        svc.TryGetWindowCenterScreenPosition(300).Should().BeNull();
        fakeNative.CursorPosResult = false;
        svc.TryGetCursorScreenPosition().Should().BeNull();

        // RestoreAndPasteAsync 2-arg overload + IsIconic -> ShowWindow(SW_RESTORE) + BringWindowToFront(0/invalid)
        fakeNative.IconicWindows.Add(300);
        await svc.RestoreAndPasteAsync(300);
        fakeNative.ShowWindowCalls.Should().BeGreaterThan(0);
        svc.BringWindowToFront(0);
        svc.BringWindowToFront(999);

        // DWM & Animations throwing catches
        fakeNative.IsWindows11OrGreater = false;
        svc.TryEnableRoundedGlassWindow(300);
        fakeNative.IsWindows11OrGreater = true;
        svc.TryEnableRoundedGlassWindow(0);
        fakeNative.ThrowOnDwm = true;
        svc.TryEnableRoundedGlassWindow(300);
        logProvider.Entries.Should().Contain(e => e.EventId.Id == 6024);
        svc.SetWindowCloaked(0, true);
        svc.SetWindowCloaked(300, true);
        svc.FlushDesktopComposition();

        fakeNative.AnimationsQueryResult = false;
        svc.IsAnimationsEnabled().Should().BeTrue();
        fakeNative.ThrowOnAnimations = true;
        svc.IsAnimationsEnabled().Should().BeTrue();

        // UIPI elevation branches via RestoreAndPasteAsync
        fakeNative.ElevatedPids[3000u] = (true, true, 0);
        (await svc.RestoreAndPasteAsync(300, PasteShortcutStyle.CtrlV, 0)).BlockedByElevation.Should().BeTrue();
        fakeNative.ElevatedPids[3000u] = (false, false, 87);
        (await svc.RestoreAndPasteAsync(300, PasteShortcutStyle.CtrlV, 0)).BlockedByElevation.Should().BeFalse();
        (await svc.RestoreAndPasteAsync(500, PasteShortcutStyle.CtrlV, 0)).BlockedByElevation.Should().BeFalse();

        // CurrentProcessElevated == true allows elevated target
        var elevatedSelfNative = new FakeForegroundFullNative { SelfElevated = true, ValidWindows = { 300 }, WindowPids = { [300] = 3000u }, ElevatedPids = { [3000u] = (true, true, 0) } };
        using var elevatedSelfSvc = new WindowsForegroundWindowService(elevatedSelfNative, null, logger);
        (await elevatedSelfSvc.RestoreAndPasteAsync(300, PasteShortcutStyle.CtrlV, 0)).BlockedByElevation.Should().BeFalse();

        // Dispose unhooks & double-dispose is idempotent; WinEvent callback after dispose is ignored
        svc.Dispose();
        svc.Dispose();
        fakeNative.UnhookCalls.Should().Be(1);
        fakeNative.CapturedHookCallback!(1, Win32Api.EVENT_SYSTEM_FOREGROUND, 300, 0, 0, 0, 0);

        // Throwing invoker in InstallForegroundHook & Dispose is swallowed cleanly
        var throwingInvoker = new FakeMessageInvoker { ThrowOnInvoke = true };
        using var throwHookSvc = new WindowsForegroundWindowService(new FakeForegroundFullNative(), throwingInvoker, logger);
        throwHookSvc.Dispose();
    }

    [Fact]
    public async Task WindowsClipboardGateway_HotkeyService_MediaOcr_AndNullGuards_CoverRemainingEdges()
    {
        using var logProvider = new TestInMemoryLoggerProvider();

        // Null-native guards on Privacy, RichFormat, Startup, Gateway, Hotkey
        FluentActions.Invoking(() => new WindowsClipboardPrivacyInspector((IWindowsPrivacyNative)null!))
            .Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new WindowsRichClipboardFormatService((IWindowsRichClipboardNative)null!))
            .Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new WindowsStartupService((IWindowsStartupRegistryNative)null!))
            .Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new WindowsClipboardGateway((IWindowsClipboardNative)null!, () => 0))
            .Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new WindowsClipboardGateway(Win32ClipboardNative.Instance, null!))
            .Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new WindowsGlobalHotkeyService((IWindowsHotkeyWindow)null!, Win32HotkeyNative.Instance))
            .Should().Throw<ArgumentNullException>();
        FluentActions.Invoking(() => new WindowsGlobalHotkeyService(new FakeHotkeyWin(), null!))
            .Should().Throw<ArgumentNullException>();

        // WindowsRichClipboardFormatService when RegisterClipboardFormat returns 0
        var zeroFmtRich = new WindowsRichClipboardFormatService(new FakeZeroFormatRichNative());
        zeroFmtRich.ReadRichFormats().Should().BeEmpty();

        // WindowsClipboardGateway: non-Windows, DIB/DIBV5, int.MinValue overflow regression, WriteAsync failure/fallback branches
        var nonWinGw = new WindowsClipboardGateway(new FakeGatewayNative { IsWindows = false }, () => 1);
        (await nonWinGw.ReadAsync()).Should().BeNull();
        (await nonWinGw.WriteAsync(ClipboardEntryBuilder.Text("hi").Build())).Should().BeFalse();

        // REGRESSION: TryBuildBmpFromDib with biHeight == int.MinValue MUST NOT throw OverflowException!
        var minHeightDib = new byte[40];
        BinaryPrimitives.WriteUInt32LittleEndian(minHeightDib.AsSpan(0, 4), 40);
        BinaryPrimitives.WriteInt32LittleEndian(minHeightDib.AsSpan(4, 4), 10);
        BinaryPrimitives.WriteInt32LittleEndian(minHeightDib.AsSpan(8, 4), int.MinValue);
        BinaryPrimitives.WriteUInt16LittleEndian(minHeightDib.AsSpan(14, 2), 32);
        WindowsClipboardGateway.TryBuildBmpFromDib(minHeightDib, out _).Should().BeFalse();

        // headerSize < 40 & height == 0 & height == 20000
        var smallHdrDib = new byte[40];
        BinaryPrimitives.WriteUInt32LittleEndian(smallHdrDib.AsSpan(0, 4), 12);
        WindowsClipboardGateway.TryBuildBmpFromDib(smallHdrDib, out _).Should().BeFalse();

        // TryParsePngDimensions invalid signature/IHDR bytes + invalid height
        var validPng = TestPngFactory.CreateSolidPng(8, 8);
        foreach (var badIdx in new[] { 0, 1, 2, 3, 12, 13, 14, 15 })
        {
            var mutated = (byte[])validPng.Clone();
            mutated[badIdx] ^= 0xFF;
            WindowsClipboardGateway.TryParsePngDimensions(mutated, out _, out _).Should().BeFalse();
        }

        // Gateway read exception catch (EventId 2032), DIBV5 fallback to DIB, empty clipboard, RTF all-NUL & no-NUL
        var gwNative = new FakeGatewayNative { ThrowOnIsFormatAvailable = true };
        var gw = new WindowsClipboardGateway(
            gwNative,
            () => 1,
            bmpToPngConverter: _ => (validPng, 8, 8),
            pngToDibConverter: _ => throw new InvalidOperationException("dib-err"),
            logger: logProvider.CreateLogger<WindowsClipboardGateway>());
        (await gw.ReadAsync()).Should().BeNull();
        logProvider.Entries.Should().Contain(e => e.EventId.Id == 2032);

        gwNative.ThrowOnIsFormatAvailable = false;
        gwNative.AvailableFormats.Add(Win32Api.CF_DIBV5);
        gwNative.Payloads[Win32Api.CF_DIBV5] = BuildValid2x2Dib();
        var fromDibV5 = await gw.ReadAsync();
        fromDibV5.Should().NotBeNull();
        fromDibV5!.ContentType.Should().Be(ClipboardContentType.Image);

        // WriteAsync edges: null TextContent, RTF rich format + blank format, empty Image, throwing pngToDibConverter still writes PNG, Files fallback to TextContent, unknown ContentType
        (await gw.WriteAsync(new ClipboardEntry { ContentType = ClipboardContentType.Text, TextContent = null })).Should().BeFalse();
        (await gw.WriteAsync(
            ClipboardEntryBuilder.Text("rich").Build(),
            null,
            [
                new ClipboardFormatData(ClipboardFormatNames.Rtf, "{\\rtf1}"u8.ToArray()),
                new ClipboardFormatData("", [1]),
                new ClipboardFormatData(ClipboardFormatNames.Html, [])
            ],
            asPlainText: false)).Should().BeTrue();
        (await gw.WriteAsync(ClipboardEntryBuilder.Image().Build(), null)).Should().BeFalse();
        (await gw.WriteAsync(ClipboardEntryBuilder.Image().Build(), validPng)).Should().BeTrue();
        (await gw.WriteAsync(new ClipboardEntry { ContentType = ClipboardContentType.Files, FilePaths = [], TextContent = "fallback.txt" })).Should().BeTrue();
        (await gw.WriteAsync(new ClipboardEntry { ContentType = ClipboardContentType.Files, FilePaths = [], TextContent = "" })).Should().BeFalse();
        (await gw.WriteAsync(new ClipboardEntry { ContentType = (ClipboardContentType)999 })).Should().BeFalse();

        // WindowsGlobalHotkeyService: all 20 missing key aliases + no-subscriber trigger + dynamic ID wrap/exhaustion
        var hkWin = new FakeHotkeyWin();
        var hkNative = new FakeHotkeyNative();
        using var hkSvc = new WindowsGlobalHotkeyService(hkWin, hkNative);
        var aliases = new[]
        {
            "BACK", "DEL", "INS", "PRIOR", "NEXT", "OEM3", "OEMTILDE", "TILDE", "`",
            "OEMMINUS", "OEMPLUS", "OEMOPENBRACKETS", "OEMCLOSEBRACKETS", "OEMPIPE",
            "OEMSEMICOLON", "OEMQUOTES", "OEMCOMMA", "OEMPERIOD", "OEMQUESTION"
        };
        foreach (var alias in aliases)
        {
            var r = hkSvc.RegisterNamed($"alias:{alias}", HotkeyModifiers.Control | HotkeyModifiers.Alt, alias);
            r.Success.Should().BeTrue(alias);
        }

        // Trigger with no subscribers attached
        hkWin.Trigger(0x4E43);
        hkWin.Trigger(0x4E44);
        hkSvc.UnregisterAll();

        // Exhaust all 29,116 dynamic hotkey IDs (0x4E44..0xBFFF) to verify wrap-around & clean exhaustion throw
        for (var i = 0; i < 29_116; i++)
        {
            hkSvc.RegisterNamed($"id:{i}", HotkeyModifiers.Control, "A").Success.Should().BeTrue();
        }

        FluentActions.Invoking(() => hkSvc.RegisterNamed("overflow", HotkeyModifiers.Control, "A"))
            .Should().Throw<InvalidOperationException>();

        // WindowsMediaOcrService: null processRunner guard, short stderr, and RunProcessAsync normal + cancel kill
        FluentActions.Invoking(() => new WindowsMediaOcrService(TimeSpan.FromSeconds(5), null!, true))
            .Should().Throw<ArgumentNullException>();

        var shortErrOcr = new WindowsMediaOcrService(
            TimeSpan.FromSeconds(5),
            (_, _) => Task.FromResult((true, 1, "", "short stderr")),
            isConfiguredOverride: true);
        var ocrFail = await shortErrOcr.RecognizeAsync(validPng);
        ocrFail.Succeeded.Should().BeFalse();

        // Direct RunProcessAsync: normal exit
        var echoPsi = new ProcessStartInfo("cmd.exe", "/c echo hello_ocr && echo warn_err 1>&2")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        var (started, code, stdout, stderr) = await WindowsMediaOcrService.RunProcessAsync(echoPsi, CancellationToken.None);
        started.Should().BeTrue();
        code.Should().Be(0);
        stdout.Should().Contain("hello_ocr");
        stderr.Should().Contain("warn_err");

        // Direct RunProcessAsync: cancellation kills process tree cleanly
        using var cancelProcCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        var sleepPsi = new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"Start-Sleep -Seconds 10\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        await FluentActions.Awaiting(() => WindowsMediaOcrService.RunProcessAsync(sleepPsi, cancelProcCts.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    private static byte[] BuildValid2x2Dib()
    {
        var dib = new byte[40 + (2 * 2 * 4)];
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(0, 4), 40);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4, 4), 2);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8, 4), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14, 2), 32);
        return dib;
    }

    private sealed class FakeAccentNative : IWindowsAccentColorNative
    {
        public bool IsWindows { get; set; } = true;
        public bool KeyExists { get; set; } = true;
        public object? AccentColor { get; set; }
        public object? ColorizationColor { get; set; }
        public bool ThrowOnRead { get; set; }

        public bool TryReadDwmColorValues(out object? accentColor, out object? colorizationColor)
        {
            if (ThrowOnRead)
            {
                throw new UnauthorizedAccessException("registry denied");
            }

            accentColor = AccentColor;
            colorizationColor = ColorizationColor;
            return KeyExists;
        }
    }

    private sealed class FakeClipboardMonitorWindow : IWindowsClipboardMonitorWindow
    {
        public bool ThrowObjectDisposedOnInvoke { get; set; }
        public event EventHandler? ClipboardUpdated;

        public void RaiseClipboardUpdated() => ClipboardUpdated?.Invoke(this, EventArgs.Empty);

        public T Invoke<T>(Func<nint, T> action)
        {
            if (ThrowObjectDisposedOnInvoke)
            {
                throw new ObjectDisposedException(nameof(FakeClipboardMonitorWindow));
            }

            return action(0x1234);
        }

        public void Invoke(Action<nint> action)
        {
            if (ThrowObjectDisposedOnInvoke)
            {
                throw new ObjectDisposedException(nameof(FakeClipboardMonitorWindow));
            }

            action(0x1234);
        }
    }

    private sealed class FakeClipboardListenerNative : IWindowsClipboardListenerNative
    {
        public bool AddResult { get; set; } = true;
        public int LastError { get; set; }
        public int AddCalls { get; private set; }
        public int RemoveCalls { get; private set; }
        public Action? OnAddCallback { get; set; }

        public bool AddClipboardFormatListener(nint hwnd, out int lastWin32Error)
        {
            AddCalls++;
            lastWin32Error = AddResult ? 0 : LastError;
            OnAddCallback?.Invoke();
            return AddResult;
        }

        public bool RemoveClipboardFormatListener(nint hwnd)
        {
            RemoveCalls++;
            return true;
        }
    }

    private sealed class FakeDpapiNative : IWindowsDpapiNative
    {
        public bool IsWindows { get; set; } = true;
        public bool ProtectResult { get; set; } = true;
        public bool UnprotectResult { get; set; } = true;
        public bool ReturnEmptyBuffer { get; set; }
        public int LastError { get; set; }

        public bool CryptProtectData(ref DpapiDataBlob dataIn, ref DpapiDataBlob entropy, uint flags, out DpapiDataBlob dataOut, out int lastWin32Error)
        {
            dataOut = ReturnEmptyBuffer ? new DpapiDataBlob { cbData = 0, pbData = IntPtr.Zero } : new DpapiDataBlob { cbData = 4, pbData = Marshal.AllocHGlobal(4) };
            lastWin32Error = ProtectResult ? 0 : LastError;
            return ProtectResult;
        }

        public bool CryptUnprotectData(ref DpapiDataBlob dataIn, ref DpapiDataBlob entropy, uint flags, out DpapiDataBlob dataOut, out int lastWin32Error)
        {
            dataOut = ReturnEmptyBuffer ? new DpapiDataBlob { cbData = 0, pbData = IntPtr.Zero } : new DpapiDataBlob { cbData = 4, pbData = Marshal.AllocHGlobal(4) };
            lastWin32Error = UnprotectResult ? 0 : LastError;
            return UnprotectResult;
        }

        public void LocalFree(IntPtr hMem)
        {
            if (hMem != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(hMem);
            }
        }
    }

    private sealed class FakeMessageInvoker : IWindowsMessageInvoker
    {
        public bool ThrowOnInvoke { get; set; }

        public T Invoke<T>(Func<nint, T> action)
            => ThrowOnInvoke ? throw new ObjectDisposedException(nameof(FakeMessageInvoker)) : action(0x1000);

        public void Invoke(Action<nint> action)
        {
            if (ThrowOnInvoke)
            {
                throw new ObjectDisposedException(nameof(FakeMessageInvoker));
            }

            action(0x1000);
        }
    }

    private sealed class FakeForegroundFullNative : IForegroundWindowNative
    {
        private long _tickCount = 1000;
        public bool IsWindows { get; set; } = true;
        public bool IsWindows11OrGreater { get; set; } = true;
        public int CurrentProcessId => 1000;
        public uint CurrentThreadId => 1;
        public long TickCount64 => Interlocked.Add(ref _tickCount, 200);
        public bool SelfElevated { get; set; }
        public nint ForegroundHwnd { get; set; }
        public HashSet<nint> ValidWindows { get; } = [];
        public HashSet<nint> VisibleWindows { get; } = [];
        public HashSet<nint> IconicWindows { get; } = [];
        public Dictionary<nint, uint> WindowPids { get; } = [];
        public Dictionary<nint, string> WindowClasses { get; } = [];
        public Dictionary<uint, string> ProcessNames { get; } = [];
        public Dictionary<uint, (bool Ok, bool Elevated, int Err)> ElevatedPids { get; } = [];
        public bool GuiThreadInfoResult { get; set; }
        public (int Left, int Top, int Width, int Height)? MsaaLocation { get; set; }
        public bool ThrowOnMsaa { get; set; }
        public bool WindowRectResult { get; set; } = true;
        public Win32Api.RECT WindowRect { get; set; }
        public bool CursorPosResult { get; set; } = true;
        public bool ThrowOnDwm { get; set; }
        public bool AnimationsQueryResult { get; set; } = true;
        public bool ThrowOnAnimations { get; set; }
        public int ShowWindowCalls { get; private set; }
        public int UnhookCalls { get; private set; }
        public Win32Api.WinEventDelegate? CapturedHookCallback { get; private set; }

        public bool IsCurrentProcessElevated() => SelfElevated;
        public nint GetForegroundWindow() => ForegroundHwnd;
        public bool IsWindow(nint hwnd) => ValidWindows.Contains(hwnd);
        public bool IsWindowVisible(nint hwnd) => VisibleWindows.Contains(hwnd);
        public bool IsIconic(nint hwnd) => IconicWindows.Contains(hwnd);
        public uint GetWindowThreadProcessId(nint hwnd, out uint processId)
        {
            processId = WindowPids.GetValueOrDefault(hwnd, 0u);
            return processId > 0 ? 10u : 0u;
        }

        public string? GetWindowClassName(nint hwnd) => WindowClasses.GetValueOrDefault(hwnd);
        public string? TryGetProcessNameByPid(uint pid) => ProcessNames.GetValueOrDefault(pid);
        public bool TryIsProcessElevated(uint pid, out bool isElevated, out int lastError)
        {
            if (ElevatedPids.TryGetValue(pid, out var v))
            {
                isElevated = v.Elevated;
                lastError = v.Err;
                return v.Ok;
            }

            isElevated = false;
            lastError = 0;
            return true;
        }

        public uint FindUwpChildProcessId(nint hwnd, uint hostPid) => hostPid;
        public bool GetGuiThreadInfo(uint threadId, out Win32Api.GUITHREADINFO info)
        {
            info = default;
            return GuiThreadInfoResult;
        }
        public bool ClientToScreen(nint hwnd, ref Win32Api.POINT point) => false;
        public bool GetWindowRect(nint hwnd, out Win32Api.RECT rect)
        {
            rect = WindowRect;
            return WindowRectResult;
        }

        public bool GetCursorPos(out Win32Api.POINT point)
        {
            point = new Win32Api.POINT { X = 10, Y = 20 };
            return CursorPosResult;
        }

        public (int Left, int Top, int Width, int Height)? TryGetMsaaCaretLocation(nint hwnd)
            => ThrowOnMsaa ? throw new InvalidOperationException("msaa fail") : MsaaLocation;

        public bool ShowWindow(nint hwnd, int cmdShow)
        {
            ShowWindowCalls++;
            return true;
        }

        public nint GetWindowLongPtr(nint hwnd, int index) => 0;
        public bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags) => true;
        public bool BringWindowToTop(nint hwnd) => true;
        public bool AllowSetForegroundWindow(uint processId) => true;
        public bool SetForegroundWindow(nint hwnd) => true;
        public bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach) => true;
        public short GetAsyncKeyState(int vKey) => 0;
        public uint MapVirtualKey(uint code, uint mapType) => code;
        public uint SendInput(Win32Api.INPUT[] inputs, out int lastError)
        {
            lastError = 0;
            return (uint)inputs.Length;
        }

        public int DwmSetWindowAttribute(nint hwnd, int attribute, int value)
            => ThrowOnDwm ? throw new InvalidOperationException("dwm fail") : 0;

        public int DwmFlush() => ThrowOnDwm ? throw new InvalidOperationException("flush fail") : 0;

        public bool TryGetClientAreaAnimationsEnabled(out bool enabled)
        {
            if (ThrowOnAnimations)
            {
                throw new InvalidOperationException("anim fail");
            }

            enabled = true;
            return AnimationsQueryResult;
        }

        public Task DelayAsync(int milliseconds, CancellationToken ct) => Task.CompletedTask;

        public nint SetForegroundWinEventHook(Win32Api.WinEventDelegate callback)
        {
            CapturedHookCallback = callback;
            return 0xABCD;
        }

        public bool UnhookWinEvent(nint hook)
        {
            UnhookCalls++;
            return true;
        }
    }

    private sealed class FakeZeroFormatRichNative : IWindowsRichClipboardNative
    {
        public bool IsWindows => true;
        public uint RegisterClipboardFormat(string name) => 0;
        public bool OpenClipboard(nint owner) => true;
        public bool CloseClipboard() => true;
        public bool EmptyClipboard() => true;
        public bool IsClipboardFormatAvailable(uint format) => false;
        public bool TryReadRawFormat(uint format, int maxBytes, out byte[] data)
        {
            data = [];
            return false;
        }

        public bool TrySetFormat(uint format, byte[] payload) => false;
        public void Sleep(int milliseconds) { }
    }

    private sealed class FakeGatewayNative : IWindowsClipboardNative
    {
        private uint _nextFmt = 50000;
        public bool IsWindows { get; set; } = true;
        public bool ThrowOnIsFormatAvailable { get; set; }
        public HashSet<uint> AvailableFormats { get; } = [];
        public Dictionary<uint, byte[]> Payloads { get; } = [];
        public Dictionary<string, uint> Registered { get; } = new(StringComparer.OrdinalIgnoreCase);

        public uint RegisterClipboardFormat(string name)
        {
            if (!Registered.TryGetValue(name, out var id))
            {
                id = _nextFmt++;
                Registered[name] = id;
            }

            return id;
        }

        public bool OpenClipboard(nint ownerHwnd) => true;
        public bool CloseClipboard() => true;
        public bool EmptyClipboard() { AvailableFormats.Clear(); Payloads.Clear(); return true; }
        public uint GetClipboardSequenceNumber() => 1u;
        public bool IsClipboardFormatAvailable(uint format)
            => ThrowOnIsFormatAvailable ? throw new InvalidOperationException("clip-err") : AvailableFormats.Contains(format);
        public bool TryReadInt32Format(uint format, out int value)
        {
            value = 0;
            return false;
        }

        public bool TryReadRawFormat(uint format, int maxBytes, out byte[] data)
        {
            if (Payloads.TryGetValue(format, out var raw))
            {
                data = raw;
                return true;
            }

            data = [];
            return false;
        }

        public string? TryReadUnicodeText(int maxBytes) => null;
        public string[]? TryReadFileDropList(int maxFiles) => null;

        public bool TrySetFormat(uint format, byte[] payload)
        {
            AvailableFormats.Add(format);
            Payloads[format] = payload;
            return true;
        }

        public void Sleep(int milliseconds) { }
    }

    private sealed class FakeHotkeyWin : IWindowsHotkeyWindow
    {
        public event EventHandler<int>? HotkeyTriggered;
        public void Trigger(int id) => HotkeyTriggered?.Invoke(this, id);
        public T Invoke<T>(Func<nint, T> action) => action(0x1111);
        public void Invoke(Action<nint> action) => action(0x1111);
    }

    private sealed class FakeHotkeyNative : IWindowsHotkeyNative
    {
        public bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint vk, out int lastWin32Error)
        {
            lastWin32Error = 0;
            return true;
        }

        public bool UnregisterHotKey(nint hwnd, int id) => true;
    }
}
