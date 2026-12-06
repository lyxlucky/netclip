using System.Buffers.Binary;
using System.Text;
using AwesomeAssertions;
using CsCheck;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Platform.Windows;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using SkiaSharp;
using Xunit;

namespace NetClip.Tests.Coverage;

[Trait(TestCategories.Key, TestCategories.Unit)]
[Trait(TestCategories.Key, TestCategories.PlatformWindows)]
public sealed class WindowsPlatformDeepTests
{
    // -------------------------------------------------------------------------
    // 1. WindowsClipboardGateway binary codecs (PNG / DIB->BMP / CF_HDROP)
    // -------------------------------------------------------------------------

    [Fact]
    public void WindowsClipboardGateway_TryParsePngDimensions_ValidatesHeaderAndDimensionCaps()
    {
        var validPng = TestPngFactory.CreateTransparentPng(128, 72);
        WindowsClipboardGateway.TryParsePngDimensions(validPng, out var w, out var h).Should().BeTrue();
        w.Should().Be(128);
        h.Should().Be(72);

        // Truncated / bad magic / non-IHDR chunk
        WindowsClipboardGateway.TryParsePngDimensions([0x89, 0x50, 0x4E, 0x47], out _, out _).Should().BeFalse();
        WindowsClipboardGateway.TryParsePngDimensions(new byte[32], out _, out _).Should().BeFalse();

        // Zero / negative / >16384 dimensions rejected
        var zeroPng = BuildPngHeader(0, 100);
        WindowsClipboardGateway.TryParsePngDimensions(zeroPng, out _, out _).Should().BeFalse();

        var negativePng = BuildPngHeader(-10, 100);
        WindowsClipboardGateway.TryParsePngDimensions(negativePng, out _, out _).Should().BeFalse();

        var hugePng = BuildPngHeader(20000, 100);
        WindowsClipboardGateway.TryParsePngDimensions(hugePng, out _, out _).Should().BeFalse();

        // Fuzz arbitrary bytes never throw
        Gen.Byte.Array[0, 128].Sample(buf =>
        {
            WindowsClipboardGateway.TryParsePngDimensions(buf, out _, out _);
        }, iter: 150);
    }

    [Fact]
    public void WindowsClipboardGateway_TryBuildBmpFromDib_Handles32Bit_TopDown_Palettized_Bitfields_AndGuards()
    {
        // 1. Valid 32-bit BI_RGB 4x2 DIB -> valid BMP decodable by SkiaSharp
        var dib32 = BuildTestDib(width: 4, height: 2, bitCount: 32, compression: 0, headerSize: 40, pixelBytes: 4 * 2 * 4);
        WindowsClipboardGateway.TryBuildBmpFromDib(dib32, out var bmp32).Should().BeTrue();
        bmp32[0].Should().Be((byte)'B');
        bmp32[1].Should().Be((byte)'M');
        using (var decoded = SKBitmap.Decode(bmp32))
        {
            decoded.Should().NotBeNull();
            decoded!.Width.Should().Be(4);
            decoded.Height.Should().Be(2);
        }

        // 2. Top-down DIB (negative height) succeeds
        var topDownDib = BuildTestDib(width: 4, height: -2, bitCount: 32, compression: 0, headerSize: 40, pixelBytes: 4 * 2 * 4);
        WindowsClipboardGateway.TryBuildBmpFromDib(topDownDib, out var bmpTopDown).Should().BeTrue();
        bmpTopDown.Length.Should().Be(14 + topDownDib.Length);

        // 3. 8-bit palettized DIB (clrUsed == 0 -> 256*4 palette; clrUsed == 16 -> 16*4 palette)
        var dib8Default = BuildTestDib(width: 4, height: 2, bitCount: 8, compression: 0, headerSize: 40, clrUsed: 0, pixelBytes: 256 * 4 + 8);
        WindowsClipboardGateway.TryBuildBmpFromDib(dib8Default, out var bmp8Default).Should().BeTrue();
        BinaryPrimitives.ReadUInt32LittleEndian(bmp8Default.AsSpan(10, 4)).Should().Be(14u + 40u + 256u * 4u);

        var dib8Explicit = BuildTestDib(width: 4, height: 2, bitCount: 8, compression: 0, headerSize: 40, clrUsed: 16, pixelBytes: 16 * 4 + 8);
        WindowsClipboardGateway.TryBuildBmpFromDib(dib8Explicit, out var bmp8Explicit).Should().BeTrue();
        BinaryPrimitives.ReadUInt32LittleEndian(bmp8Explicit.AsSpan(10, 4)).Should().Be(14u + 40u + 16u * 4u);

        // 4. BI_BITFIELDS (compression=3) on 40-byte BITMAPINFOHEADER adds 12-byte mask table
        var dibBitfields = BuildTestDib(width: 4, height: 2, bitCount: 32, compression: 3, headerSize: 40, pixelBytes: 12 + 32);
        WindowsClipboardGateway.TryBuildBmpFromDib(dibBitfields, out var bmpBf).Should().BeTrue();
        BinaryPrimitives.ReadUInt32LittleEndian(bmpBf.AsSpan(10, 4)).Should().Be(14u + 40u + 12u);

        // 5. BITMAPV5HEADER (124 bytes)
        var dibV5 = BuildTestDib(width: 4, height: 2, bitCount: 32, compression: 3, headerSize: 124, pixelBytes: 32);
        WindowsClipboardGateway.TryBuildBmpFromDib(dibV5, out var bmpV5).Should().BeTrue();
        BinaryPrimitives.ReadUInt32LittleEndian(bmpV5.AsSpan(10, 4)).Should().Be(14u + 124u);

        // 6. Malformed / bomb DIBs rejected safely
        WindowsClipboardGateway.TryBuildBmpFromDib(new byte[20], out _).Should().BeFalse(); // <40
        WindowsClipboardGateway.TryBuildBmpFromDib(BuildTestDib(4, 2, 32, 0, headerSize: 200, pixelBytes: 0), out _).Should().BeFalse(); // headerSize > length
        WindowsClipboardGateway.TryBuildBmpFromDib(BuildTestDib(0, 2, 32, 0, headerSize: 40, pixelBytes: 16), out _).Should().BeFalse();
        WindowsClipboardGateway.TryBuildBmpFromDib(BuildTestDib(20000, 2, 32, 0, headerSize: 40, pixelBytes: 16), out _).Should().BeFalse();
        // Palette overflows total size
        WindowsClipboardGateway.TryBuildBmpFromDib(BuildTestDib(4, 2, 8, 0, headerSize: 40, clrUsed: 0, pixelBytes: 4), out _).Should().BeFalse();
    }

    [Fact]
    public void WindowsClipboardGateway_BuildDropFilesPayload_EncodesUtf16DoubleNullStructure()
    {
        var paths = new[] { @"C:\Users\Dev\文档.txt", @"D:\Work\netclip.sln" };
        var payload = WindowsClipboardGateway.BuildDropFilesPayload(paths);

        BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(0, 4)).Should().Be(20); // pFiles
        BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(16, 4)).Should().Be(1); // fWide = true

        var decoded = Encoding.Unicode.GetString(payload, 20, payload.Length - 20);
        decoded.Should().Be($"{paths[0]}\0{paths[1]}\0\0");
    }

    [Fact]
    public void WindowsRichClipboardFormatService_NormalizesBytes_AndRejectsEmptyWritesWithoutTouchingClipboard()
    {
        WindowsRichClipboardFormatService.NormalizeClipboardFormatBytes([]).Should().BeEmpty();
        WindowsRichClipboardFormatService.NormalizeClipboardFormatBytes([0, 65, 66]).Should().BeEmpty();
        WindowsRichClipboardFormatService.NormalizeClipboardFormatBytes([65, 66, 0, 99, 99]).Should().Equal(65, 66);
        WindowsRichClipboardFormatService.NormalizeClipboardFormatBytes([65, 66]).Should().Equal(65, 66);

        byte[] alreadyNull = [65, 0];
        WindowsRichClipboardFormatService.EnsureNullTerminated(alreadyNull).Should().BeSameAs(alreadyNull);
        WindowsRichClipboardFormatService.EnsureNullTerminated([65, 66]).Should().Equal(65, 66, 0);

        var svc = new WindowsRichClipboardFormatService();
        // Short-circuits BEFORE OpenClipboard / EmptyClipboard -> host clipboard untouched
        svc.TryWriteTextWithRichFormats("hello", []).Should().BeFalse();
        svc.TryWriteTextWithRichFormats("hello", [new ClipboardFormatData("", [1, 2]), new ClipboardFormatData("HTML Format", [])])
            .Should().BeFalse();
    }

    // -------------------------------------------------------------------------
    // 2. WindowsStartupService & WindowsAccentColorHelper
    // -------------------------------------------------------------------------

    [Fact]
    public void WindowsStartupService_CommandBuilders_ApprovedFlag_AndSafeRefusalGuards()
    {
        WindowsStartupService.BuildRunCommand(@"C:\Apps\NetClip.exe", startMinimized: true)
            .Should().Be("\"C:\\Apps\\NetClip.exe\" --minimized");
        WindowsStartupService.BuildRunCommand(@"C:\Apps\NetClip.exe", startMinimized: false)
            .Should().Be("\"C:\\Apps\\NetClip.exe\"");

        WindowsStartupService.IsStartupApprovedDisabled(null).Should().BeFalse();
        WindowsStartupService.IsStartupApprovedDisabled([]).Should().BeFalse();
        WindowsStartupService.IsStartupApprovedDisabled([0x02, 0x00]).Should().BeFalse();
        WindowsStartupService.IsStartupApprovedDisabled([0x03, 0x00]).Should().BeTrue();
        WindowsStartupService.IsStartupApprovedDisabled([0x01]).Should().BeTrue();

        WindowsStartupService.ExtractExecutablePathFromCommand(null).Should().BeNull();
        WindowsStartupService.ExtractExecutablePathFromCommand("   ").Should().BeNull();
        WindowsStartupService.ExtractExecutablePathFromCommand("\"C:\\Program Files\\NetClip\\NetClip.exe\" --minimized")
            .Should().Be(@"C:\Program Files\NetClip\NetClip.exe");
        WindowsStartupService.ExtractExecutablePathFromCommand("\"C:\\Unclosed.exe")
            .Should().Be(@"C:\Unclosed.exe");
        WindowsStartupService.ExtractExecutablePathFromCommand(@"C:\NetClip\NetClip.exe --minimized")
            .Should().Be(@"C:\NetClip\NetClip.exe");
        WindowsStartupService.ExtractExecutablePathFromCommand(@"C:\NetClip\NetClip.exe")
            .Should().Be(@"C:\NetClip\NetClip.exe");

        using var logProvider = new TestInMemoryLoggerProvider();
        var svc = new WindowsStartupService(logProvider.CreateLogger<WindowsStartupService>());

        // Must refuse bare dotnet.exe and empty path without mutating HKCU\Run
        svc.SetLaunchAtStartup(enabled: true, startMinimized: true, executablePath: @"C:\Program Files\dotnet\dotnet.exe")
            .Should().BeFalse();
        svc.SetLaunchAtStartup(enabled: true, startMinimized: false, executablePath: "   ")
            .Should().BeFalse();

        // Read-only state query never throws
        var state = svc.GetStartupState(@"C:\Apps\NetClip.exe");
        Enum.IsDefined(state).Should().BeTrue();
    }

    [Fact]
    public void WindowsAccentColorHelper_DecodesAbgrAndArgbCorrectly_AndReadOnlyQuerySucceeds()
    {
        // DWM AccentColor stores 0xAABBGGRR (ABGR): R=0x33, G=0x62, B=0x8B
        WindowsAccentColorHelper.DecodeAbgrToHex(0xFF8B6233u).Should().Be("#33628B");
        WindowsAccentColorHelper.DecodeAbgrToHex(0xFF0000FFu).Should().Be("#FF0000");

        // DWM ColorizationColor stores 0xAARRGGBB (ARGB)
        WindowsAccentColorHelper.DecodeArgbToHex(0xFF33628Bu).Should().Be("#33628B");
        WindowsAccentColorHelper.DecodeArgbToHex(0xFF0D9488u).Should().Be("#0D9488");

        var systemHex = WindowsAccentColorHelper.TryGetSystemAccentColorHex();
        if (systemHex is not null)
        {
            systemHex.Should().MatchRegex("^#[0-9A-F]{6}$");
        }
    }

    // -------------------------------------------------------------------------
    // 3. WindowsGlobalHotkeyService, WindowsMediaOcrService, WindowsForegroundWindowService
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("A", 0x41u)]
    [InlineData("z", 0x5Au)]
    [InlineData("0", 0x30u)]
    [InlineData("9", 0x39u)]
    [InlineData("F1", 0x70u)]
    [InlineData("F12", 0x7Bu)]
    [InlineData("F24", 0x87u)]
    [InlineData("Space", 0x20u)]
    [InlineData("Enter", 0x0Du)]
    [InlineData("Return", 0x0Du)]
    [InlineData("Tab", 0x09u)]
    [InlineData("Backspace", 0x08u)]
    [InlineData("Delete", 0x2Eu)]
    [InlineData("Insert", 0x2Du)]
    [InlineData("Home", 0x24u)]
    [InlineData("End", 0x23u)]
    [InlineData("PageUp", 0x21u)]
    [InlineData("PageDown", 0x22u)]
    [InlineData("Left", 0x25u)]
    [InlineData("Up", 0x26u)]
    [InlineData("Right", 0x27u)]
    [InlineData("Down", 0x28u)]
    [InlineData("~", 0xC0u)]
    [InlineData("-", 0xBDu)]
    [InlineData("=", 0xBBu)]
    [InlineData("[", 0xDBu)]
    [InlineData("]", 0xDDu)]
    [InlineData("\\", 0xDCu)]
    [InlineData(";", 0xBAu)]
    [InlineData("'", 0xDEu)]
    [InlineData(",", 0xBCu)]
    [InlineData(".", 0xBEu)]
    [InlineData("/", 0xBFu)]
    public void WindowsGlobalHotkeyService_TryMapVirtualKey_MapsAllSupportedKeys(string key, uint expectedVk)
    {
        WindowsGlobalHotkeyService.TryMapVirtualKey(key, out var vk).Should().BeTrue();
        vk.Should().Be(expectedVk);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("F0")]
    [InlineData("F25")]
    [InlineData("UnknownKeyName")]
    public void WindowsGlobalHotkeyService_TryMapVirtualKey_RejectsInvalidKeys(string key)
    {
        WindowsGlobalHotkeyService.TryMapVirtualKey(key, out var vk).Should().BeFalse();
        vk.Should().Be(0u);
    }

    [Fact]
    public void WindowsGlobalHotkeyService_ValidationGuardsAndDisposeLifecycle_WorkWithoutRegisteringSystemHotkeys()
    {
        using var msgWindow = new WindowsMessageWindow();
        using var gateway = new DisposablePair(msgWindow);
        var svc = new WindowsGlobalHotkeyService(msgWindow);

        svc.RegisterNamed("", HotkeyModifiers.Control, "V").Success.Should().BeFalse();
        svc.RegisterNamed("act", HotkeyModifiers.None, "V").Success.Should().BeFalse();
        svc.RegisterNamed("act", HotkeyModifiers.Control, "INVALID_KEY").Success.Should().BeFalse();

        // Unregistering non-existent / empty collections is a safe no-op
        svc.Unregister();
        svc.UnregisterNamed("missing");
        svc.UnregisterByPrefix("clip:");
        svc.UnregisterAll();

        // Post-dispose registration fails cleanly and double-dispose is idempotent
        svc.Dispose();
        svc.Dispose();
        svc.RegisterNamed("act", HotkeyModifiers.Control, "V").Success.Should().BeFalse();

        // WindowsClipboardGateway sequence tracker starts false
        gateway.Gateway.IsSelfWrittenSequence(12345).Should().BeFalse();
    }

    [Fact]
    public async Task WindowsMediaOcrService_HandlesEmptyBytesAndPreCancelledTokenWithoutSpawningProcess()
    {
        var ocr = new WindowsMediaOcrService();
        ocr.ProviderName.Should().Contain("Windows Media OCR");

        var emptyRes = await ocr.RecognizeAsync([]);
        emptyRes.Succeeded.Should().BeFalse();
        emptyRes.NoticeMessage.Should().Contain("空");

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var act = () => ocr.RecognizeAsync(TestPngFactory.CreateSolidPng(16, 16), cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task WindowsForegroundWindowService_ReadOnlyQueriesAndInvalidHwndGuards_DoNotMutateHostFocus()
    {
        using var fg = new WindowsForegroundWindowService(messageWindow: null);

        WindowsForegroundWindowService.IsExcludedShellTarget(null, null).Should().BeFalse();
        WindowsForegroundWindowService.IsExcludedShellTarget("TaskListThumbnailWnd", "explorer").Should().BeTrue();
        WindowsForegroundWindowService.IsExcludedShellTarget("MultitaskingViewFrame", "explorer").Should().BeTrue();
        WindowsForegroundWindowService.IsExcludedShellTarget("ForegroundStaging", null).Should().BeTrue();
        WindowsForegroundWindowService.IsExcludedShellTarget("Windows.UI.Core.CoreWindow", "LockApp.exe").Should().BeTrue();

        // Read-only OS queries succeed without side effects
        _ = fg.IsAnimationsEnabled();
        _ = fg.TryGetCursorScreenPosition();
        fg.GetProcessNameForWindow(nint.Zero).Should().BeNull();
        fg.TryGetWindowCenterScreenPosition(nint.Zero).Should().BeNull();

        // RestoreAndPasteAsync on invalid HWND 0 returns Succeeded=false safely without sending Ctrl+V
        var pasteRes = await fg.RestoreAndPasteAsync(nint.Zero, PasteShortcutStyle.CtrlV, delayMs: 0);
        pasteRes.Succeeded.Should().BeFalse();
    }

    private static byte[] BuildPngHeader(int width, int height)
    {
        var buf = new byte[24];
        byte[] sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        sig.CopyTo(buf, 0);
        buf[12] = (byte)'I';
        buf[13] = (byte)'H';
        buf[14] = (byte)'D';
        buf[15] = (byte)'R';
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(16, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(20, 4), height);
        return buf;
    }

    private static byte[] BuildTestDib(
        int width,
        int height,
        ushort bitCount,
        uint compression,
        uint headerSize,
        int pixelBytes,
        uint clrUsed = 0)
    {
        var total = Math.Max(40, (int)Math.Min(headerSize, 128)) + pixelBytes;
        var dib = new byte[total];
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(0, 4), headerSize);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4, 4), width);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8, 4), height);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12, 2), 1); // planes
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14, 2), bitCount);
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(16, 4), compression);
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(32, 4), clrUsed);
        return dib;
    }

    private sealed class DisposablePair(WindowsMessageWindow msg) : IDisposable
    {
        public WindowsClipboardGateway Gateway { get; } = new(msg);
        public void Dispose() { }
    }
}
