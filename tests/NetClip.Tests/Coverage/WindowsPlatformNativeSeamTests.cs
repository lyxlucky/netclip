using System.Buffers.Binary;
using System.Text;
using AwesomeAssertions;
using NetClip.App.Services;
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
[Trait(TestCategories.Key, TestCategories.Security)]
[Trait(TestCategories.Key, TestCategories.PlatformWindows)]
public sealed class WindowsPlatformNativeSeamTests
{
    // =========================================================================
    // 1. WindowsClipboardPrivacyInspector — Full Fail-Closed & Retry Coverage
    // =========================================================================

    [Fact]
    public void PrivacyInspector_BlocksExcludeMonitor_ViewerIgnore_AndCanIncludeZero_AndAllowsCanIncludeOne()
    {
        using var logProvider = new TestInMemoryLoggerProvider();
        var native = new FakePrivacyNative();
        var inspector = new WindowsClipboardPrivacyInspector(
            native, logProvider.CreateLogger<WindowsClipboardPrivacyInspector>());

        // Clean clipboard -> allowed
        inspector.ShouldIgnoreCurrentClipboard(out var reason).Should().BeFalse();
        reason.Should().BeNull();

        // 1. ExcludeClipboardContentFromMonitorProcessing -> immediate block
        native.AvailableFormats.Add(native.FormatIds[WindowsClipboardPrivacyInspector.ExcludeFromMonitorFormatName]);
        inspector.ShouldIgnoreCurrentClipboard(out reason).Should().BeTrue();
        reason.Should().Be(WindowsClipboardPrivacyInspector.ExcludeFromMonitorFormatName);

        // 2. Clipboard Viewer Ignore -> immediate block
        native.AvailableFormats.Clear();
        native.AvailableFormats.Add(native.FormatIds[WindowsClipboardPrivacyInspector.ClipboardViewerIgnoreFormatName]);
        inspector.ShouldIgnoreCurrentClipboard(out reason).Should().BeTrue();
        reason.Should().Be(WindowsClipboardPrivacyInspector.ClipboardViewerIgnoreFormatName);

        // 3. CanIncludeInClipboardHistory = 0 -> blocked
        native.AvailableFormats.Clear();
        var canIncludeId = native.FormatIds[WindowsClipboardPrivacyInspector.CanIncludeInHistoryFormatName];
        native.AvailableFormats.Add(canIncludeId);
        native.Payloads[canIncludeId] = [0x00, 0x00, 0x00, 0x00];
        inspector.ShouldIgnoreCurrentClipboard(out reason).Should().BeTrue();
        reason.Should().Be($"{WindowsClipboardPrivacyInspector.CanIncludeInHistoryFormatName}=0");

        // 4. CanIncludeInClipboardHistory = 1 -> allowed
        native.Payloads[canIncludeId] = [0x01, 0x00, 0x00, 0x00];
        inspector.ShouldIgnoreCurrentClipboard(out reason).Should().BeFalse();
        reason.Should().BeNull();

        // 5. Payload unreadable (null handle / lock failure) -> fail closed
        native.Payloads.Remove(canIncludeId);
        inspector.ShouldIgnoreCurrentClipboard(out reason).Should().BeTrue();
        reason.Should().Be($"{WindowsClipboardPrivacyInspector.CanIncludeInHistoryFormatName}=0");

        // 6. Non-Windows platform -> always returns false without inspecting
        var nonWin = new FakePrivacyNative { IsWindows = false };
        var nonWinInspector = new WindowsClipboardPrivacyInspector(nonWin);
        nonWinInspector.ShouldIgnoreCurrentClipboard(out reason).Should().BeFalse();
        nonWin.FormatIds.Should().BeEmpty();
    }

    [Fact]
    public void PrivacyInspector_RetriesTransientOpenClipboardLock_AndFailsClosedWhenExhausted()
    {
        using var logProvider = new TestInMemoryLoggerProvider();
        var native = new FakePrivacyNative();
        var inspector = new WindowsClipboardPrivacyInspector(
            native, logProvider.CreateLogger<WindowsClipboardPrivacyInspector>());

        var canIncludeId = native.FormatIds[WindowsClipboardPrivacyInspector.CanIncludeInHistoryFormatName];
        native.AvailableFormats.Add(canIncludeId);
        native.Payloads[canIncludeId] = [0x01, 0x00, 0x00, 0x00];

        // Fail first 2 OpenClipboard attempts, succeed on 3rd -> reads DWORD=1 -> allowed
        native.OpenFailuresRemaining = 2;
        inspector.ShouldIgnoreCurrentClipboard(out _).Should().BeFalse();
        native.SleepDelays.Should().Equal(15, 30);
        native.CloseClipboardCalls.Should().Be(1);

        // Fail all 4 attempts -> must fail closed and log warning
        native.SleepDelays.Clear();
        native.OpenFailuresRemaining = 10;
        inspector.ShouldIgnoreCurrentClipboard(out var reason).Should().BeTrue();
        reason.Should().Be($"{WindowsClipboardPrivacyInspector.CanIncludeInHistoryFormatName}=0");
        native.SleepDelays.Should().Equal(15, 30, 45, 60);
        logProvider.Entries.Should().Contain(e => e.EventId.Id == 2021);
    }

    // =========================================================================
    // 2. WindowsClipboardGateway — Atomic Read/Write, Privacy & Sequence Tests
    // =========================================================================

    [Fact]
    public async Task ClipboardGateway_ReadAsync_EnforcesPrivacy_CloudUploadFlag_AndFormatPriority()
    {
        var native = new FakeClipboardNative();
        var gateway = new WindowsClipboardGateway(
            native,
            () => new nint(0x1111),
            bmpToPngConverter: AppCompositionRoot.ConvertBmpBytesToPng);

        // 1. Privacy blocked -> returns null and always closes clipboard
        native.SetFormat(native.FormatIds["ExcludeClipboardContentFromMonitorProcessing"], new byte[4]);
        native.UnicodeText = "SUPER_SECRET_PASSWORD";
        (await gateway.ReadAsync()).Should().BeNull();
        native.OpenClipboardDepth.Should().Be(0);

        // 2. ViewerIgnore -> returns null
        native.ClearAll();
        native.SetFormat(native.FormatIds["Clipboard Viewer Ignore"], new byte[4]);
        native.UnicodeText = "IGNORED_SECRET";
        (await gateway.ReadAsync()).Should().BeNull();

        // 3. CanIncludeInClipboardHistory = 0 -> returns null; unreadable -> fail closed
        native.ClearAll();
        native.SetFormat(native.FormatIds["CanIncludeInClipboardHistory"], new byte[4]);
        native.UnicodeText = "NO_HISTORY";
        (await gateway.ReadAsync()).Should().BeNull();

        native.ClearAll();
        native.SetFormat(native.FormatIds["CanIncludeInClipboardHistory"], [0x01]); // <4 bytes -> unreadable -> fail closed
        native.UnicodeText = "MALFORMED_HISTORY_FLAG";
        (await gateway.ReadAsync()).Should().BeNull();

        // 4. CF_HDROP takes top priority and forces AllowLanBroadcast = false
        native.ClearAll();
        native.DropFiles = [@"C:\docs\a.pdf", @"C:\docs\b.pdf"];
        native.UnicodeText = "fallback text";
        var filesPayload = await gateway.ReadAsync();
        filesPayload.Should().NotBeNull();
        filesPayload!.ContentType.Should().Be(ClipboardContentType.Files);
        filesPayload.FilePaths.Should().Equal(@"C:\docs\a.pdf", @"C:\docs\b.pdf");
        filesPayload.AllowLanBroadcast.Should().BeFalse();

        // 5. Text + HTML/RTF wins over decorative CF_DIB, respects CanUploadToCloudClipboard=0
        native.ClearAll();
        native.UnicodeText = "Hello Office";
        native.SetFormat(native.FormatIds[ClipboardFormatNames.Html], Encoding.UTF8.GetBytes("<b>Hello</b>\0\0"));
        native.SetFormat(native.FormatIds[ClipboardFormatNames.Rtf], [0x7B, 0x5C, 0x72, 0x74, 0x66, 0x00, 0x41, 0x7D, 0x00, 0x00]);
        native.SetFormat(Win32Api.CF_DIB, Build32BitDib(4, 4));
        native.SetFormat(native.FormatIds["CanUploadToCloudClipboard"], new byte[4]); // 0 -> disallow LAN broadcast

        var textPayload = await gateway.ReadAsync();
        textPayload.Should().NotBeNull();
        textPayload!.ContentType.Should().Be(ClipboardContentType.Text);
        textPayload.TextContent.Should().Be("Hello Office");
        textPayload.AllowLanBroadcast.Should().BeFalse();
        textPayload.AdditionalFormats.Should().HaveCount(2);
        textPayload.AdditionalFormats.Single(f => f.FormatName == ClipboardFormatNames.Html).Data
            .Should().Equal(Encoding.UTF8.GetBytes("<b>Hello</b>"));
        // RTF preserves internal NUL and strips only trailing NUL padding
        textPayload.AdditionalFormats.Single(f => f.FormatName == ClipboardFormatNames.Rtf).Data
            .Should().Equal([0x7B, 0x5C, 0x72, 0x74, 0x66, 0x00, 0x41, 0x7D]);

        // 6. Native PNG format preserves dimensions & AllowLanBroadcast=true when cloud flag = 1
        native.ClearAll();
        var png = TestPngFactory.CreateSolidPng(20, 10);
        native.SetFormat(native.FormatIds["PNG"], png);
        native.SetFormat(native.FormatIds["CanUploadToCloudClipboard"], [0x01, 0x00, 0x00, 0x00]);
        var pngPayload = await gateway.ReadAsync();
        pngPayload.Should().NotBeNull();
        pngPayload!.ContentType.Should().Be(ClipboardContentType.Image);
        pngPayload.ImageWidth.Should().Be(20);
        pngPayload.ImageHeight.Should().Be(10);
        pngPayload.ImagePngBytes.Should().Equal(png);
        pngPayload.AllowLanBroadcast.Should().BeTrue();

        // 7. CF_DIB fallback -> BMP -> PNG conversion
        native.ClearAll();
        native.SetFormat(Win32Api.CF_DIB, Build32BitDib(8, 6));
        var dibPayload = await gateway.ReadAsync();
        dibPayload.Should().NotBeNull();
        dibPayload!.ContentType.Should().Be(ClipboardContentType.Image);
        dibPayload.ImageWidth.Should().Be(8);
        dibPayload.ImageHeight.Should().Be(6);

        // 8. Transient OpenClipboard retry succeeds on attempt 3; permanent failure returns null
        native.OpenFailuresRemaining = 2;
        (await gateway.ReadAsync()).Should().NotBeNull();
        native.SleepDelays.Should().Equal(25, 50);

        native.SleepDelays.Clear();
        native.OpenFailuresRemaining = 10;
        (await gateway.ReadAsync()).Should().BeNull();
        native.SleepDelays.Should().Equal(25, 50, 75, 100, 125);
    }

    [Fact]
    public async Task ClipboardGateway_WriteAsync_HandlesTextRichImageFilesSensitivePrivacyAndSequenceTracking()
    {
        var native = new FakeClipboardNative { SequenceNumber = 500 };
        var gateway = new WindowsClipboardGateway(
            native,
            () => new nint(0x2222),
            pngToDibConverter: _ => Build32BitDib(4, 4));

        gateway.IsSelfWrittenSequence(500).Should().BeFalse();

        // 1. Text with rich formats (asPlainText=false)
        var textEntry = ClipboardEntryBuilder.Text("Formatted").WithId(1).Build();
        var rich = new[]
        {
            new ClipboardFormatData(ClipboardFormatNames.Html, Encoding.UTF8.GetBytes("<p>Formatted</p>")),
            new ClipboardFormatData("CustomFormat", [0x41, 0x42])
        };
        (await gateway.WriteAsync(textEntry, null, rich, asPlainText: false)).Should().BeTrue();
        native.WrittenFormats.Should().ContainKey(Win32Api.CF_UNICODETEXT);
        native.WrittenFormats.Should().ContainKey(native.FormatIds[ClipboardFormatNames.Html]);
        native.WrittenFormats.Should().ContainKey(native.FormatIds["CustomFormat"]);
        gateway.IsSelfWrittenSequence(native.SequenceNumber).Should().BeTrue();
        gateway.IsSelfWrittenSequence(native.SequenceNumber + 1).Should().BeFalse();

        // 2. Text asPlainText=true skips rich formats; IsSensitive=true attaches all 4 Windows privacy markers
        native.WrittenFormats.Clear();
        var sensitiveEntry = new ClipboardEntry
        {
            Id = 2,
            ContentType = ClipboardContentType.Text,
            ContentHash = "sensitive-hash",
            TextContent = "NC2-PAIRING-SECRET",
            PreviewText = "NC2-PAIRING-SECRET",
            IsSensitive = true
        };
        (await gateway.WriteAsync(sensitiveEntry, null, rich, asPlainText: true)).Should().BeTrue();
        native.WrittenFormats.Should().ContainKey(Win32Api.CF_UNICODETEXT);
        native.WrittenFormats.Should().NotContainKey(native.FormatIds[ClipboardFormatNames.Html]);
        native.WrittenFormats.Should().ContainKey(native.FormatIds["ExcludeClipboardContentFromMonitorProcessing"]);
        native.WrittenFormats.Should().ContainKey(native.FormatIds["CanIncludeInClipboardHistory"]);
        native.WrittenFormats.Should().ContainKey(native.FormatIds["CanUploadToCloudClipboard"]);
        native.WrittenFormats.Should().ContainKey(native.FormatIds["Clipboard Viewer Ignore"]);

        // 3. Image writes both PNG and CF_DIB
        native.WrittenFormats.Clear();
        var pngBytes = TestPngFactory.CreateSolidPng(4, 4);
        var imgEntry = ClipboardEntryBuilder.Image().WithId(3).Build();
        (await gateway.WriteAsync(imgEntry, pngBytes)).Should().BeTrue();
        native.WrittenFormats[native.FormatIds["PNG"]].Should().Equal(pngBytes);
        native.WrittenFormats.Should().ContainKey(Win32Api.CF_DIB);

        // 4. Files writes CF_HDROP + Preferred DropEffect = DROPEFFECT_COPY
        native.WrittenFormats.Clear();
        var fileEntry = ClipboardEntryBuilder.Files(@"C:\file1.txt", @"D:\file2.txt").WithId(4).Build();
        (await gateway.WriteAsync(fileEntry)).Should().BeTrue();
        native.WrittenFormats.Should().ContainKey(Win32Api.CF_HDROP);
        var dropEffect = native.WrittenFormats[native.FormatIds["Preferred DropEffect"]];
        BinaryPrimitives.ReadUInt32LittleEndian(dropEffect).Should().Be(Win32Api.DROPEFFECT_COPY);

        // 5. EmptyClipboard failure returns false without throwing
        native.EmptyClipboardResult = false;
        (await gateway.WriteAsync(textEntry)).Should().BeFalse();
        native.OpenClipboardDepth.Should().Be(0);
    }

    // =========================================================================
    // 3. WindowsForegroundWindowService — Tracking, UWP, Caret, UIPI, SendInput & DWM
    // =========================================================================

    [Fact]
    public void ForegroundService_TracksValidExternalTargets_ResolvesUwpChild_Caret_Center_AndDwm()
    {
        var native = new FakeForegroundNative
        {
            CurrentProcessId = 1000,
            ForegroundHwnd = new nint(0x100),
            CursorPoint = new Win32Api.POINT { X = 640, Y = 480 }
        };
        native.AddWindow(new nint(0x100), pid: 2000, threadId: 2001, className: "Notepad", processName: "notepad",
            rect: new Win32Api.RECT { Left = 100, Top = 200, Right = 500, Bottom = 600 });
        native.AddWindow(new nint(0x200), pid: 1000, threadId: 1001, className: "AvaloniaWindow", processName: "NetClip");
        native.AddWindow(new nint(0x300), pid: 3000, threadId: 3001, className: "Shell_TrayWnd", processName: "explorer");
        native.AddWindow(new nint(0x400), pid: 4000, threadId: 4001, className: "ApplicationFrameWindow", processName: "ApplicationFrameHost");
        native.UwpChildPids[(new nint(0x400), 4000)] = 4005;
        native.ProcessNamesByPid[4005] = "WindowsTerminal";

        using var svc = new WindowsForegroundWindowService(native);

        // Initial external window was tracked on construction
        svc.CaptureForegroundWindow().Should().Be(new nint(0x100));
        svc.GetForegroundProcessName().Should().Be("notepad");

        // Switch foreground to own process -> Capture returns 0, GetLastExternal falls back to 0x100
        native.ForegroundHwnd = new nint(0x200);
        svc.CaptureForegroundWindow().Should().Be(nint.Zero);
        svc.GetForegroundProcessName().Should().BeNull();
        svc.GetLastExternalForegroundWindow().Should().Be(new nint(0x100));

        // Switch foreground to Shell_TrayWnd -> ignored, still returns 0x100
        native.ForegroundHwnd = new nint(0x300);
        svc.CaptureForegroundWindow().Should().Be(nint.Zero);
        svc.GetLastExternalForegroundWindow().Should().Be(new nint(0x100));

        // Destroy previous cached window 0x100 -> GetLastExternal clears cache and returns 0
        native.Windows.Remove(new nint(0x100));
        svc.GetLastExternalForegroundWindow().Should().Be(nint.Zero);

        // UWP ApplicationFrameHost resolves to child process name
        svc.GetProcessNameForWindow(new nint(0x400)).Should().Be("WindowsTerminal");

        // Caret lookup: 1) Win32 GetGUIThreadInfo + ClientToScreen
        native.AddWindow(new nint(0x500), pid: 5000, threadId: 5001, className: "Edit", processName: "Code",
            rect: new Win32Api.RECT { Left = 10, Top = 20, Right = 410, Bottom = 320 });
        native.GuiThreadInfos[5001] = new Win32Api.GUITHREADINFO
        {
            hwndCaret = new nint(0x501),
            hwndFocus = new nint(0x502),
            rcCaret = new Win32Api.RECT { Left = 12, Top = 4, Right = 14, Bottom = 22 }
        };
        native.ClientToScreenOffset = (100, 200);
        svc.TryGetCaretScreenPosition(new nint(0x500)).Should().Be(new ScreenPoint(112, 222));

        // Caret lookup: 2) empty Win32 caret falls back to MSAA on focusHwnd
        native.GuiThreadInfos[5001] = new Win32Api.GUITHREADINFO { hwndFocus = new nint(0x502) };
        native.MsaaCarets[new nint(0x502)] = (300, 400, 2, 18);
        svc.TryGetCaretScreenPosition(new nint(0x500)).Should().Be(new ScreenPoint(300, 418));

        // Window center, cursor position & taskbar bounds
        svc.TryGetWindowCenterScreenPosition(new nint(0x500)).Should().Be(new ScreenPoint(210, 170));
        svc.TryGetWindowCenterScreenPosition(nint.Zero).Should().BeNull();
        svc.TryGetCursorScreenPosition().Should().Be(new ScreenPoint(640, 480));

        svc.TryGetTaskbarScreenBounds().Should().BeNull();
        native.TaskbarRect = new Win32Api.RECT { Left = 0, Top = 1380, Right = 2560, Bottom = 1440 };
        svc.TryGetTaskbarScreenBounds().Should().Be(new ScreenRect(0, 1380, 2560, 60));
        native.TaskbarRect = new Win32Api.RECT { Left = 0, Top = 0, Right = 0, Bottom = 0 };
        svc.TryGetTaskbarScreenBounds().Should().BeNull();
        native.IsWindows = false;
        svc.TryGetTaskbarScreenBounds().Should().BeNull();
        native.IsWindows = true;

        // BringWindowToFront: non-topmost window gets HWND_TOPMOST then immediately HWND_NOTOPMOST
        native.Windows[new nint(0x500)].IsIconic = true;
        svc.BringWindowToFront(new nint(0x500));
        native.ShowWindowCalls.Should().Contain((new nint(0x500), Win32Api.SW_RESTORE));
        native.SetWindowPosInsertAfterHistory.Should().Equal(Win32Api.HWND_TOPMOST, Win32Api.HWND_NOTOPMOST);

        // Already-topmost window does NOT get downgraded to HWND_NOTOPMOST
        native.SetWindowPosInsertAfterHistory.Clear();
        native.Windows[new nint(0x500)].ExStyle = Win32Api.WS_EX_TOPMOST;
        svc.BringWindowToFront(new nint(0x500));
        native.SetWindowPosInsertAfterHistory.Should().Equal(Win32Api.HWND_TOPMOST);

        // DWM & animations helpers
        svc.TryEnableRoundedGlassWindow(new nint(0x500));
        svc.SetWindowCloaked(new nint(0x500), true);
        svc.SetWindowCloaked(new nint(0x500), false);
        svc.FlushDesktopComposition();
        native.DwmAttributesSet.Should().Contain((new nint(0x500), Win32Api.DWMWA_WINDOW_CORNER_PREFERENCE, Win32Api.DWMWCP_ROUND));
        native.DwmAttributesSet.Should().Contain((new nint(0x500), Win32Api.DWMWA_CLOAK, 1));
        native.DwmAttributesSet.Should().Contain((new nint(0x500), Win32Api.DWMWA_CLOAK, 0));
        native.DwmFlushCalls.Should().Be(1);

        native.AnimationsEnabled = false;
        svc.IsAnimationsEnabled().Should().BeFalse();
        native.AnimationsEnabled = true;
        svc.IsAnimationsEnabled().Should().BeTrue();
    }

    [Fact]
    public async Task ForegroundService_RestoreAndPaste_HandlesUipi_AttachThreadInput_AllShortcuts_AndTimeout()
    {
        using var logProvider = new TestInMemoryLoggerProvider();
        var native = new FakeForegroundNative
        {
            CurrentProcessId = 1000,
            CurrentThreadId = 1001,
            CurrentProcessElevated = false,
            ForegroundHwnd = new nint(0x200)
        };
        native.AddWindow(new nint(0x200), pid: 1000, threadId: 1002, className: "NetClipWin", processName: "NetClip");
        native.AddWindow(new nint(0x600), pid: 6000, threadId: 6001, className: "ElevatedWin", processName: "Taskmgr");
        native.AddWindow(new nint(0x700), pid: 7000, threadId: 7001, className: "NormalWin", processName: "Code");
        native.ProcessElevationByPid[6000] = (TrySucceeded: false, IsElevated: false, LastError: Win32Api.ERROR_ACCESS_DENIED);
        native.ProcessElevationByPid[7000] = (TrySucceeded: true, IsElevated: false, LastError: 0);

        using var svc = new WindowsForegroundWindowService(
            native, logger: logProvider.CreateLogger<WindowsForegroundWindowService>());

        // 1. Invalid handle fails fast
        var invalidRes = await svc.RestoreAndPasteAsync(nint.Zero, PasteShortcutStyle.CtrlV);
        invalidRes.Succeeded.Should().BeFalse();
        invalidRes.BlockedByElevation.Should().BeFalse();

        // 2. Elevated target blocked by UIPI -> restores foreground, sends ZERO inputs, sets BlockedByElevation=true
        var uipiRes = await svc.RestoreAndPasteAsync(new nint(0x600), PasteShortcutStyle.CtrlV);
        uipiRes.Succeeded.Should().BeFalse();
        uipiRes.BlockedByElevation.Should().BeTrue();
        uipiRes.TargetProcessName.Should().Be("Taskmgr");
        native.SentInputBatches.Should().BeEmpty();

        // 3. First SetForegroundWindow fails -> triggers AttachThreadInput fallback & succeeds on 2nd SetForegroundWindow
        //    Plus Win key is currently held down -> must inject VK_MASK_DUMMY before releasing VK_LWIN, then send Shift+Insert
        native.SetForegroundFailuresBeforeSuccess = 1;
        native.PressedKeys.Add(Win32Api.VK_LWIN);
        native.PressedKeys.Add(Win32Api.VK_RMENU);

        var shiftInsRes = await svc.RestoreAndPasteAsync(new nint(0x700), PasteShortcutStyle.ShiftInsert, delayMs: 40);
        shiftInsRes.Succeeded.Should().BeTrue();
        shiftInsRes.BlockedByElevation.Should().BeFalse();
        shiftInsRes.TargetProcessName.Should().Be("Code");
        native.AttachThreadInputCalls.Should().Contain(c => c.Attach == true);
        native.AttachThreadInputCalls.Should().Contain(c => c.Attach == false);

        var batch = native.SentInputBatches.Single();
        batch[0].U.ki.wVk.Should().Be(Win32Api.VK_MASK_DUMMY);
        batch[1].U.ki.wVk.Should().Be(Win32Api.VK_MASK_DUMMY);
        batch.Should().Contain(i => i.U.ki.wVk == Win32Api.VK_LWIN && (i.U.ki.dwFlags & Win32Api.KEYEVENTF_KEYUP) != 0);
        batch.Should().Contain(i => i.U.ki.wVk == Win32Api.VK_INSERT && (i.U.ki.dwFlags & Win32Api.KEYEVENTF_EXTENDEDKEY) != 0);

        // 4. Ctrl+Shift+V & Ctrl+V & SendCopyShortcutAsync
        native.PressedKeys.Clear();
        native.SentInputBatches.Clear();
        var csvRes = await svc.RestoreAndPasteAsync(new nint(0x700), PasteShortcutStyle.CtrlShiftV, delayMs: 30);
        csvRes.Succeeded.Should().BeTrue();
        native.SentInputBatches.Last().Select(i => i.U.ki.wVk)
            .Should().Equal(Win32Api.VK_LCONTROL, Win32Api.VK_LSHIFT, Win32Api.VK_V, Win32Api.VK_V, Win32Api.VK_LSHIFT, Win32Api.VK_LCONTROL);

        await svc.SendCopyShortcutAsync();
        native.SentInputBatches.Last().Select(i => i.U.ki.wVk)
            .Should().Equal(Win32Api.VK_CONTROL, Win32Api.VK_C, Win32Api.VK_C, Win32Api.VK_CONTROL);

        // 5. Partial SendInput -> returns Succeeded=false and logs incomplete error
        native.ForceIncompleteSendInput = true;
        var partialRes = await svc.RestoreAndPasteAsync(new nint(0x700), PasteShortcutStyle.CtrlV, delayMs: 25);
        partialRes.Succeeded.Should().BeFalse();
        logProvider.Entries.Should().Contain(e => e.EventId.Id == 6022);

        // 6. Focus restore never succeeds -> aborts without blind-pasting & logs timeout
        native.ForceIncompleteSendInput = false;
        native.SentInputBatches.Clear();
        native.ForegroundHwnd = new nint(0x200);
        native.NeverTransferForeground = true;
        var timeoutRes = await svc.RestoreAndPasteAsync(new nint(0x700), PasteShortcutStyle.CtrlV, delayMs: 40);
        timeoutRes.Succeeded.Should().BeFalse();
        native.SentInputBatches.Should().BeEmpty("must never blind-paste when focus could not be restored");
        logProvider.Entries.Should().Contain(e => e.EventId.Id == 6021);
    }

    // =========================================================================
    // Helpers & Deterministic Fakes
    // =========================================================================

    private static byte[] Build32BitDib(int width, int height)
    {
        var dib = new byte[40 + width * height * 4];
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(0, 4), 40);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4, 4), width);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8, 4), height);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14, 2), 32);
        return dib;
    }

    private sealed class FakePrivacyNative : IWindowsPrivacyNative
    {
        private uint _nextFormatId = 0xC100;
        public bool IsWindows { get; set; } = true;
        public Dictionary<string, uint> FormatIds { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<uint> AvailableFormats { get; } = [];
        public Dictionary<uint, byte[]> Payloads { get; } = [];
        public int OpenFailuresRemaining { get; set; }
        public int CloseClipboardCalls { get; private set; }
        public List<int> SleepDelays { get; } = [];

        public uint RegisterClipboardFormat(string formatName)
        {
            if (!FormatIds.TryGetValue(formatName, out var id))
            {
                id = _nextFormatId++;
                FormatIds[formatName] = id;
            }

            return id;
        }

        public bool IsClipboardFormatAvailable(uint format) => AvailableFormats.Contains(format);

        public bool OpenClipboard(nint hWndNewOwner)
        {
            if (OpenFailuresRemaining > 0)
            {
                OpenFailuresRemaining--;
                return false;
            }

            return true;
        }

        public bool CloseClipboard()
        {
            CloseClipboardCalls++;
            return true;
        }

        public bool TryReadClipboardBytes(uint format, int maxBytes, out byte[] bytes)
        {
            if (Payloads.TryGetValue(format, out var data) && data.Length > 0)
            {
                var len = Math.Min(data.Length, maxBytes);
                bytes = data[..len];
                return true;
            }

            bytes = [];
            return false;
        }

        public void Sleep(int milliseconds) => SleepDelays.Add(milliseconds);
    }

    private sealed class FakeClipboardNative : IWindowsClipboardNative
    {
        private uint _nextFormatId = 0xC200;
        public bool IsWindows { get; set; } = true;
        public Dictionary<string, uint> FormatIds { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<uint, byte[]> RawFormats { get; } = [];
        public Dictionary<uint, byte[]> WrittenFormats { get; } = [];
        public string? UnicodeText { get; set; }
        public string[]? DropFiles { get; set; }
        public uint SequenceNumber { get; set; } = 1;
        public int OpenFailuresRemaining { get; set; }
        public int OpenClipboardDepth { get; private set; }
        public bool EmptyClipboardResult { get; set; } = true;
        public List<int> SleepDelays { get; } = [];

        public void SetFormat(uint formatId, byte[] bytes) => RawFormats[formatId] = bytes;

        public void ClearAll()
        {
            RawFormats.Clear();
            UnicodeText = null;
            DropFiles = null;
        }

        public uint RegisterClipboardFormat(string formatName)
        {
            if (!FormatIds.TryGetValue(formatName, out var id))
            {
                id = _nextFormatId++;
                FormatIds[formatName] = id;
            }

            return id;
        }

        public bool OpenClipboard(nint hWndNewOwner)
        {
            if (OpenFailuresRemaining > 0)
            {
                OpenFailuresRemaining--;
                return false;
            }

            OpenClipboardDepth++;
            return true;
        }

        public bool CloseClipboard()
        {
            if (OpenClipboardDepth > 0) OpenClipboardDepth--;
            return true;
        }

        public bool EmptyClipboard()
        {
            if (!EmptyClipboardResult) return false;
            SequenceNumber++;
            return true;
        }

        public bool IsClipboardFormatAvailable(uint format)
        {
            if (format == Win32Api.CF_HDROP) return DropFiles is { Length: > 0 };
            if (format == Win32Api.CF_UNICODETEXT) return UnicodeText is not null;
            return RawFormats.ContainsKey(format);
        }

        public uint GetClipboardSequenceNumber() => SequenceNumber;

        public bool TryReadInt32Format(uint format, out int value)
        {
            if (RawFormats.TryGetValue(format, out var data) && data.Length >= 4)
            {
                value = BinaryPrimitives.ReadInt32LittleEndian(data);
                return true;
            }

            value = 0;
            return false;
        }

        public bool TryReadRawFormat(uint format, int maxBytes, out byte[] bytes)
        {
            if (RawFormats.TryGetValue(format, out var data) && data.Length > 0 && data.Length <= maxBytes)
            {
                bytes = data;
                return true;
            }

            bytes = [];
            return false;
        }

        public string? TryReadUnicodeText(int maxBytes) => UnicodeText;
        public string[]? TryReadFileDropList(int maxFiles) => DropFiles;

        public bool TrySetFormat(uint format, byte[] bytes)
        {
            WrittenFormats[format] = bytes;
            SequenceNumber++;
            return true;
        }

        public void Sleep(int milliseconds) => SleepDelays.Add(milliseconds);
    }

    private sealed class FakeWindowRecord
    {
        public uint Pid { get; set; }
        public uint ThreadId { get; set; }
        public string? ClassName { get; set; }
        public bool IsVisible { get; set; } = true;
        public bool IsIconic { get; set; }
        public nint ExStyle { get; set; }
        public Win32Api.RECT Rect { get; set; }
    }

    private sealed class FakeForegroundNative : IForegroundWindowNative
    {
        public bool IsWindows { get; set; } = true;
        public bool IsWindows11OrGreater { get; set; } = true;
        public int CurrentProcessId { get; set; } = 1000;
        public uint CurrentThreadId { get; set; } = 1001;
        public bool CurrentProcessElevated { get; set; }
        public long TickCount64 { get; set; } = 1000;
        public nint ForegroundHwnd { get; set; }
        public Win32Api.POINT CursorPoint { get; set; }
        public Win32Api.RECT? TaskbarRect { get; set; }
        public (int Dx, int Dy) ClientToScreenOffset { get; set; }
        public bool AnimationsEnabled { get; set; } = true;
        public int SetForegroundFailuresBeforeSuccess { get; set; }
        public bool NeverTransferForeground { get; set; }
        public bool ForceIncompleteSendInput { get; set; }
        public int DwmFlushCalls { get; private set; }

        public Dictionary<nint, FakeWindowRecord> Windows { get; } = [];
        public Dictionary<uint, string> ProcessNamesByPid { get; } = [];
        public Dictionary<(nint HostHwnd, uint HostPid), uint> UwpChildPids { get; } = [];
        public Dictionary<uint, (bool TrySucceeded, bool IsElevated, int LastError)> ProcessElevationByPid { get; } = [];
        public Dictionary<uint, Win32Api.GUITHREADINFO> GuiThreadInfos { get; } = [];
        public Dictionary<nint, (int Left, int Top, int Width, int Height)> MsaaCarets { get; } = [];
        public HashSet<ushort> PressedKeys { get; } = [];
        public List<(nint Hwnd, int Cmd)> ShowWindowCalls { get; } = [];
        public List<nint> SetWindowPosInsertAfterHistory { get; } = [];
        public List<(uint From, uint To, bool Attach)> AttachThreadInputCalls { get; } = [];
        public List<Win32Api.INPUT[]> SentInputBatches { get; } = [];
        public List<(nint Hwnd, int Attr, int Value)> DwmAttributesSet { get; } = [];

        public void AddWindow(
            nint hwnd,
            uint pid,
            uint threadId,
            string? className,
            string processName,
            Win32Api.RECT rect = default)
        {
            Windows[hwnd] = new FakeWindowRecord
            {
                Pid = pid,
                ThreadId = threadId,
                ClassName = className,
                Rect = rect
            };
            ProcessNamesByPid[pid] = processName;
        }

        public bool IsCurrentProcessElevated() => CurrentProcessElevated;
        public nint GetForegroundWindow() => ForegroundHwnd;
        public bool IsWindow(nint hwnd) => Windows.ContainsKey(hwnd);
        public bool IsWindowVisible(nint hwnd) => Windows.TryGetValue(hwnd, out var w) && w.IsVisible;
        public bool IsIconic(nint hwnd) => Windows.TryGetValue(hwnd, out var w) && w.IsIconic;

        public uint GetWindowThreadProcessId(nint hwnd, out uint processId)
        {
            if (Windows.TryGetValue(hwnd, out var w))
            {
                processId = w.Pid;
                return w.ThreadId;
            }

            processId = 0;
            return 0;
        }

        public string? GetWindowClassName(nint hwnd) => Windows.TryGetValue(hwnd, out var w) ? w.ClassName : null;
        public string? TryGetProcessNameByPid(uint pid) => ProcessNamesByPid.TryGetValue(pid, out var name) ? name : null;

        public uint FindUwpChildProcessId(nint hostHwnd, uint hostPid)
            => UwpChildPids.TryGetValue((hostHwnd, hostPid), out var child) ? child : 0;

        public bool TryIsProcessElevated(uint pid, out bool isElevated, out int lastError)
        {
            if (ProcessElevationByPid.TryGetValue(pid, out var entry))
            {
                isElevated = entry.IsElevated;
                lastError = entry.LastError;
                return entry.TrySucceeded;
            }

            isElevated = false;
            lastError = 0;
            return true;
        }

        public bool GetGuiThreadInfo(uint threadId, out Win32Api.GUITHREADINFO info)
            => GuiThreadInfos.TryGetValue(threadId, out info);

        public bool ClientToScreen(nint hwnd, ref Win32Api.POINT point)
        {
            point.X += ClientToScreenOffset.Dx;
            point.Y += ClientToScreenOffset.Dy;
            return true;
        }

        public bool GetWindowRect(nint hwnd, out Win32Api.RECT rect)
        {
            if (Windows.TryGetValue(hwnd, out var w))
            {
                rect = w.Rect;
                return true;
            }

            rect = default;
            return false;
        }

        public bool GetCursorPos(out Win32Api.POINT point)
        {
            point = CursorPoint;
            return true;
        }

        public bool TryGetTaskbarRect(out Win32Api.RECT rect)
        {
            if (TaskbarRect.HasValue)
            {
                rect = TaskbarRect.Value;
                return true;
            }

            rect = default;
            return false;
        }

        public (int Left, int Top, int Width, int Height)? TryGetMsaaCaretLocation(nint hwnd)
            => MsaaCarets.TryGetValue(hwnd, out var loc) ? loc : null;

        public bool ShowWindow(nint hwnd, int cmdShow)
        {
            ShowWindowCalls.Add((hwnd, cmdShow));
            if (Windows.TryGetValue(hwnd, out var w) && cmdShow == Win32Api.SW_RESTORE)
            {
                w.IsIconic = false;
            }

            return true;
        }

        public nint GetWindowLongPtr(nint hwnd, int index)
            => Windows.TryGetValue(hwnd, out var w) ? w.ExStyle : nint.Zero;

        public bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags)
        {
            SetWindowPosInsertAfterHistory.Add(insertAfter);
            return true;
        }

        public bool BringWindowToTop(nint hwnd) => true;
        public bool AllowSetForegroundWindow(uint processId) => true;

        public bool SetForegroundWindow(nint hwnd)
        {
            if (NeverTransferForeground)
            {
                return false;
            }

            if (SetForegroundFailuresBeforeSuccess > 0)
            {
                SetForegroundFailuresBeforeSuccess--;
                return false;
            }

            ForegroundHwnd = hwnd;
            return true;
        }

        public bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach)
        {
            AttachThreadInputCalls.Add((idAttach, idAttachTo, attach));
            return true;
        }

        public short GetAsyncKeyState(int vKey) => PressedKeys.Contains((ushort)vKey) ? unchecked((short)0x8000) : (short)0;
        public uint MapVirtualKey(uint code, uint mapType) => code;

        public uint SendInput(Win32Api.INPUT[] inputs, out int lastError)
        {
            SentInputBatches.Add(inputs);
            if (ForceIncompleteSendInput)
            {
                lastError = Win32Api.ERROR_ACCESS_DENIED;
                return (uint)Math.Max(0, inputs.Length - 1);
            }

            lastError = 0;
            return (uint)inputs.Length;
        }

        public int DwmSetWindowAttribute(nint hwnd, int attribute, int value)
        {
            DwmAttributesSet.Add((hwnd, attribute, value));
            return 0;
        }

        public int DwmFlush()
        {
            DwmFlushCalls++;
            return 0;
        }

        public bool TryGetClientAreaAnimationsEnabled(out bool enabled)
        {
            enabled = AnimationsEnabled;
            return true;
        }

        public Task DelayAsync(int milliseconds, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            TickCount64 += milliseconds;
            return Task.CompletedTask;
        }
    }
}
