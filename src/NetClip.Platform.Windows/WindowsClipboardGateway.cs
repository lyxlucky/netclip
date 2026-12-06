using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Platform.Windows.Logging;
using NetClip.Platform.Windows.Native;

namespace NetClip.Platform.Windows;

/// <summary>
/// Unified atomic native Windows clipboard gateway:
/// - Performs privacy inspection, format selection, and payload reading inside a SINGLE OpenClipboard(hwnd) session.
/// - Tracks GetClipboardSequenceNumber() so self-written pastes are suppressed with zero wasted I/O.
/// - Preserves full 32-bit RGBA PNG alpha transparency ("PNG" format) and guards DIB dimensions before decode.
/// - Prefers Text + CF_HTML / CF_RTF over decorative CF_DIB (so Excel/Word/PowerPoint copy as text, not images).
/// - Reads/writes CF_HDROP + Preferred DropEffect natively without blocking UNC File.Exists checks.
/// - Enforces CanUploadToCloudClipboard=0 by marking AllowLanBroadcast=false.
/// </summary>
public sealed class WindowsClipboardGateway : IClipboardGateway
{
    private const int MaxSingleFormatBytes = 64 * 1024 * 1024;
    private const int MaxRichFormatBytes = 16 * 1024 * 1024;
    private const int MaxImageDimension = 16384;

    private readonly WindowsMessageWindow _messageWindow;
    private readonly Func<byte[], (byte[] PngBytes, int Width, int Height)?>? _bmpToPngConverter;
    private readonly Func<byte[], byte[]?>? _pngToDibConverter;
    private readonly ILogger<WindowsClipboardGateway> _logger;

    private readonly uint _pngFormatId;
    private readonly uint _htmlFormatId;
    private readonly uint _rtfFormatId;
    private readonly uint _preferredDropEffectFormatId;
    private readonly uint _excludeMonitorFormatId;
    private readonly uint _canIncludeHistoryFormatId;
    private readonly uint _canUploadCloudFormatId;
    private readonly uint _viewerIgnoreFormatId;

    private uint _lastWrittenSequenceNumber;
    private int _hasWrittenSequenceNumber;

    public WindowsClipboardGateway(
        WindowsMessageWindow messageWindow,
        Func<byte[], (byte[] PngBytes, int Width, int Height)?>? bmpToPngConverter = null,
        Func<byte[], byte[]?>? pngToDibConverter = null,
        ILogger<WindowsClipboardGateway>? logger = null)
    {
        _messageWindow = messageWindow;
        _bmpToPngConverter = bmpToPngConverter;
        _pngToDibConverter = pngToDibConverter;
        _logger = logger ?? NullLogger<WindowsClipboardGateway>.Instance;

        if (OperatingSystem.IsWindows())
        {
            _pngFormatId = Win32Api.RegisterClipboardFormatW("PNG");
            _htmlFormatId = Win32Api.RegisterClipboardFormatW(ClipboardFormatNames.Html);
            _rtfFormatId = Win32Api.RegisterClipboardFormatW(ClipboardFormatNames.Rtf);
            _preferredDropEffectFormatId = Win32Api.RegisterClipboardFormatW("Preferred DropEffect");
            _excludeMonitorFormatId = Win32Api.RegisterClipboardFormatW("ExcludeClipboardContentFromMonitorProcessing");
            _canIncludeHistoryFormatId = Win32Api.RegisterClipboardFormatW("CanIncludeInClipboardHistory");
            _canUploadCloudFormatId = Win32Api.RegisterClipboardFormatW("CanUploadToCloudClipboard");
            _viewerIgnoreFormatId = Win32Api.RegisterClipboardFormatW("Clipboard Viewer Ignore");
        }
    }

    public bool IsSelfWrittenSequence(uint sequenceNumber)
    {
        return Volatile.Read(ref _hasWrittenSequenceNumber) != 0 &&
               Volatile.Read(ref _lastWrittenSequenceNumber) == sequenceNumber;
    }

    public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult<ClipboardPayload?>(null);
        }

        return Task.Run(() => ReadAtomicInternal(ct), ct);
    }

    public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default)
        => WriteAsync(entry, imageBytes, richFormats: null, asPlainText: false, ct);

    public Task<bool> WriteAsync(
        ClipboardEntry entry,
        byte[]? imageBytes,
        IReadOnlyList<ClipboardFormatData>? richFormats,
        bool asPlainText,
        CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult(false);
        }

        return Task.Run(() => WriteAtomicInternal(entry, imageBytes, richFormats, asPlainText, ct), ct);
    }

    private ClipboardPayload? ReadAtomicInternal(CancellationToken ct)
    {
        var sw = Stopwatch.GetTimestamp();
        if (!TryOpenClipboard(ct))
        {
            return null;
        }

        ClipboardPayload? result = null;
        try
        {
            result = ReadAtomicLocked();
            return result;
        }
        catch (Exception ex)
        {
            _logger.Win32ClipboardReadFailed(ex, ex.Message);
            return null;
        }
        finally
        {
            Win32Api.CloseClipboard();
            if (result is not null)
            {
                var elapsedMs = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;
                if (elapsedMs > WindowsLogEvents.SlowClipboardIoThresholdMs)
                {
                    _logger.Win32ClipboardReadSlow(result.ContentType.ToString(), elapsedMs);
                }
                else
                {
                    _logger.Win32ClipboardReadCompleted(
                        result.ContentType.ToString(),
                        result.AdditionalFormats.Count,
                        result.AllowLanBroadcast,
                        elapsedMs);
                }
            }
        }
    }

    private ClipboardPayload? ReadAtomicLocked()
    {
            // 1. Atomic privacy inspection inside the same clipboard lock
            if (IsClipboardPrivacyBlockedLocked())
            {
                return null;
            }

            var allowLanBroadcast = !IsCloudUploadBlockedLocked();

            // 2. CF_HDROP (File drop list)
            if (Win32Api.IsClipboardFormatAvailable(Win32Api.CF_HDROP))
            {
                var paths = TryReadFileDropListLocked();
                if (paths is { Length: > 0 })
                {
                    return new ClipboardPayload
                    {
                        ContentType = ClipboardContentType.Files,
                        FilePaths = paths,
                        AllowLanBroadcast = false // Local file paths are not LAN-synced
                    };
                }
            }

            // 3. Text + optional CF_HTML / CF_RTF BEFORE decorative CF_DIB
            //    (Excel/Word/PowerPoint publish both CF_UNICODETEXT and a decorative bitmap)
            if (Win32Api.IsClipboardFormatAvailable(Win32Api.CF_UNICODETEXT))
            {
                var text = TryReadUnicodeTextLocked();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    var richFormats = ReadRichFormatsLocked();
                    return new ClipboardPayload
                    {
                        ContentType = ClipboardContentType.Text,
                        TextContent = text,
                        AdditionalFormats = richFormats,
                        AllowLanBroadcast = allowLanBroadcast
                    };
                }
            }

            // 4. Native "PNG" format (preserves full 32-bit RGBA alpha transparency)
            if (_pngFormatId != 0 && Win32Api.IsClipboardFormatAvailable(_pngFormatId))
            {
                if (TryReadRawFormatLocked(_pngFormatId, MaxSingleFormatBytes, out var pngBytes) &&
                    TryParsePngDimensions(pngBytes, out var width, out var height))
                {
                    return new ClipboardPayload
                    {
                        ContentType = ClipboardContentType.Image,
                        ImagePngBytes = pngBytes,
                        ImageWidth = width,
                        ImageHeight = height,
                        AllowLanBroadcast = allowLanBroadcast
                    };
                }
            }

            // 5. Fallback CF_DIBV5 / CF_DIB -> BMP -> PNG conversion with dimension cap
            if (_bmpToPngConverter is not null)
            {
                byte[]? dibBytes = null;
                if (Win32Api.IsClipboardFormatAvailable(Win32Api.CF_DIBV5) &&
                    TryReadRawFormatLocked(Win32Api.CF_DIBV5, MaxSingleFormatBytes, out var dibV5))
                {
                    dibBytes = dibV5;
                }
                else if (Win32Api.IsClipboardFormatAvailable(Win32Api.CF_DIB) &&
                         TryReadRawFormatLocked(Win32Api.CF_DIB, MaxSingleFormatBytes, out var dib))
                {
                    dibBytes = dib;
                }

                if (dibBytes is not null && TryBuildBmpFromDib(dibBytes, out var bmpBytes))
                {
                    var converted = _bmpToPngConverter(bmpBytes);
                    if (converted.HasValue && converted.Value.PngBytes.Length > 0)
                    {
                        return new ClipboardPayload
                        {
                            ContentType = ClipboardContentType.Image,
                            ImagePngBytes = converted.Value.PngBytes,
                            ImageWidth = converted.Value.Width,
                            ImageHeight = converted.Value.Height,
                            AllowLanBroadcast = allowLanBroadcast
                        };
                    }
                }
            }

            return null;
    }

    private bool WriteAtomicInternal(
        ClipboardEntry entry,
        byte[]? imageBytes,
        IReadOnlyList<ClipboardFormatData>? richFormats,
        bool asPlainText,
        CancellationToken ct)
    {
        var sw = Stopwatch.GetTimestamp();
        // Pre-prepare payloads before locking/emptying clipboard
        byte[]? unicodeBytes = null;
        List<(uint FormatId, byte[] Payload)>? preparedRich = null;
        byte[]? preparedDib = null;
        byte[]? dropFilesPayload = null;

        switch (entry.ContentType)
        {
            case ClipboardContentType.Text:
                if (entry.TextContent is null) return false;
                unicodeBytes = Encoding.Unicode.GetBytes(entry.TextContent + "\0");
                if (!asPlainText && richFormats is { Count: > 0 })
                {
                    preparedRich = new List<(uint, byte[])>(richFormats.Count);
                    foreach (var fmt in richFormats)
                    {
                        if (fmt.Data.Length == 0 || string.IsNullOrWhiteSpace(fmt.FormatName)) continue;
                        var fmtId = ResolveFormatId(fmt.FormatName);
                        if (fmtId != 0)
                        {
                            preparedRich.Add((fmtId, WindowsRichClipboardFormatService.EnsureNullTerminated(fmt.Data)));
                        }
                    }
                }
                break;

            case ClipboardContentType.Image:
                if (imageBytes is null || imageBytes.Length == 0) return false;
                if (_pngToDibConverter is not null)
                {
                    try { preparedDib = _pngToDibConverter(imageBytes); } catch { }
                }
                break;

            case ClipboardContentType.Files:
                var existingPaths = entry.FilePaths.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
                if (existingPaths.Length > 0)
                {
                    dropFilesPayload = BuildDropFilesPayload(existingPaths);
                }
                else if (!string.IsNullOrWhiteSpace(entry.TextContent))
                {
                    unicodeBytes = Encoding.Unicode.GetBytes(entry.TextContent + "\0");
                }
                else
                {
                    return false;
                }
                break;

            default:
                return false;
        }

        if (!TryOpenClipboard(ct))
        {
            return false;
        }

        var wroteAny = false;
        try
        {
            if (!Win32Api.EmptyClipboard())
            {
                return false;
            }

            if (entry.ContentType == ClipboardContentType.Text && unicodeBytes is not null)
            {
                wroteAny = TrySetFormatLocked(Win32Api.CF_UNICODETEXT, unicodeBytes);
                if (wroteAny && preparedRich is not null)
                {
                    foreach (var (fmtId, payload) in preparedRich)
                    {
                        _ = TrySetFormatLocked(fmtId, payload);
                    }
                }
            }
            else if (entry.ContentType == ClipboardContentType.Image && imageBytes is not null)
            {
                if (_pngFormatId != 0)
                {
                    wroteAny |= TrySetFormatLocked(_pngFormatId, imageBytes);
                }

                if (preparedDib is { Length: > 0 })
                {
                    wroteAny |= TrySetFormatLocked(Win32Api.CF_DIB, preparedDib);
                }
            }
            else if (entry.ContentType == ClipboardContentType.Files)
            {
                if (dropFilesPayload is not null)
                {
                    wroteAny = TrySetFormatLocked(Win32Api.CF_HDROP, dropFilesPayload);
                    if (wroteAny && _preferredDropEffectFormatId != 0)
                    {
                        var effectBytes = new byte[4];
                        BinaryPrimitives.WriteUInt32LittleEndian(effectBytes, Win32Api.DROPEFFECT_COPY);
                        _ = TrySetFormatLocked(_preferredDropEffectFormatId, effectBytes);
                    }
                }
                else if (unicodeBytes is not null)
                {
                    wroteAny = TrySetFormatLocked(Win32Api.CF_UNICODETEXT, unicodeBytes);
                }
            }

            if (wroteAny && entry.IsSensitive)
            {
                // Attach Windows standard privacy & anti-cloud-sync clipboard formats so sensitive secrets
                // (e.g. NC2 pairing codes) are excluded from Win+V history, cloud sync, and third-party monitors.
                var zeroDword = new byte[4];
                if (_excludeMonitorFormatId != 0) _ = TrySetFormatLocked(_excludeMonitorFormatId, zeroDword);
                if (_canIncludeHistoryFormatId != 0) _ = TrySetFormatLocked(_canIncludeHistoryFormatId, zeroDword);
                if (_canUploadCloudFormatId != 0) _ = TrySetFormatLocked(_canUploadCloudFormatId, zeroDword);
                if (_viewerIgnoreFormatId != 0) _ = TrySetFormatLocked(_viewerIgnoreFormatId, zeroDword);
            }

            return wroteAny;
        }
        finally
        {
            Win32Api.CloseClipboard();
            var seq = Win32Api.GetClipboardSequenceNumber();
            Volatile.Write(ref _lastWrittenSequenceNumber, seq);
            Volatile.Write(ref _hasWrittenSequenceNumber, 1);

            var elapsedMs = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;
            if (wroteAny)
            {
                _logger.Win32ClipboardWriteCompleted(entry.Id, entry.ContentType.ToString(), seq, elapsedMs);
            }
            else
            {
                _logger.Win32ClipboardWriteFailed(entry.Id, entry.ContentType.ToString(), elapsedMs);
            }
        }
    }

    private bool IsClipboardPrivacyBlockedLocked()
    {
        if (_excludeMonitorFormatId != 0 && Win32Api.IsClipboardFormatAvailable(_excludeMonitorFormatId))
        {
            return true;
        }

        if (_viewerIgnoreFormatId != 0 && Win32Api.IsClipboardFormatAvailable(_viewerIgnoreFormatId))
        {
            return true;
        }

        if (_canIncludeHistoryFormatId != 0 && Win32Api.IsClipboardFormatAvailable(_canIncludeHistoryFormatId))
        {
            return IsDwordFormatZeroLocked(_canIncludeHistoryFormatId, failClosed: true);
        }

        return false;
    }

    private bool IsCloudUploadBlockedLocked()
    {
        if (_canUploadCloudFormatId != 0 && Win32Api.IsClipboardFormatAvailable(_canUploadCloudFormatId))
        {
            return IsDwordFormatZeroLocked(_canUploadCloudFormatId, failClosed: true);
        }

        return false;
    }

    private static bool IsDwordFormatZeroLocked(uint formatId, bool failClosed)
    {
        var hData = Win32Api.GetClipboardData(formatId);
        if (hData == 0) return failClosed;

        var size = (ulong)Win32Api.GlobalSize(hData);
        if (size < 4) return failClosed;

        var ptr = Win32Api.GlobalLock(hData);
        if (ptr == 0) return failClosed;

        try
        {
            return Marshal.ReadInt32(ptr) == 0;
        }
        finally
        {
            Win32Api.GlobalUnlock(hData);
        }
    }

    private string[]? TryReadFileDropListLocked()
    {
        var hDrop = Win32Api.GetClipboardData(Win32Api.CF_HDROP);
        if (hDrop == 0) return null;

        var count = Win32Api.DragQueryFileW(hDrop, 0xFFFFFFFF, null, 0);
        if (count == 0 || count > 10_000) return null;

        var paths = new List<string>((int)count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (uint i = 0; i < count; i++)
        {
            var len = Win32Api.DragQueryFileW(hDrop, i, null, 0);
            if (len == 0 || len > 32767) continue;

            var buf = new char[len + 1];
            var written = Win32Api.DragQueryFileW(hDrop, i, buf, (uint)buf.Length);
            if (written > 0)
            {
                var path = new string(buf, 0, (int)written);
                if (!string.IsNullOrWhiteSpace(path) && seen.Add(path))
                {
                    paths.Add(path);
                }
            }
        }

        return paths.Count > 0 ? paths.ToArray() : null;
    }

    private static string? TryReadUnicodeTextLocked()
    {
        var hData = Win32Api.GetClipboardData(Win32Api.CF_UNICODETEXT);
        if (hData == 0) return null;

        var rawSize = (ulong)Win32Api.GlobalSize(hData);
        if (rawSize == 0 || rawSize > MaxSingleFormatBytes) return null;

        var ptr = Win32Api.GlobalLock(hData);
        if (ptr == 0) return null;

        try
        {
            return Marshal.PtrToStringUni(ptr);
        }
        finally
        {
            Win32Api.GlobalUnlock(hData);
        }
    }

    private IReadOnlyList<ClipboardFormatData> ReadRichFormatsLocked()
    {
        var results = new List<ClipboardFormatData>(2);
        if (_htmlFormatId != 0 && Win32Api.IsClipboardFormatAvailable(_htmlFormatId) &&
            TryReadRawFormatLocked(_htmlFormatId, MaxRichFormatBytes, out var htmlRaw))
        {
            var html = WindowsRichClipboardFormatService.NormalizeClipboardFormatBytes(htmlRaw);
            if (html.Length > 0)
            {
                results.Add(new ClipboardFormatData(ClipboardFormatNames.Html, html));
            }
        }

        if (_rtfFormatId != 0 && Win32Api.IsClipboardFormatAvailable(_rtfFormatId) &&
            TryReadRawFormatLocked(_rtfFormatId, MaxRichFormatBytes, out var rtfRaw))
        {
            // Trim only trailing NUL padding so binary \binN RTF payloads are preserved intact
            var rtf = TrimTrailingNulls(rtfRaw);
            if (rtf.Length > 0)
            {
                results.Add(new ClipboardFormatData(ClipboardFormatNames.Rtf, rtf));
            }
        }

        return results;
    }

    private static bool TryReadRawFormatLocked(uint formatId, int maxBytes, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        var hData = Win32Api.GetClipboardData(formatId);
        if (hData == 0) return false;

        var rawSize = (ulong)Win32Api.GlobalSize(hData);
        if (rawSize == 0 || rawSize > (ulong)maxBytes) return false;

        var ptr = Win32Api.GlobalLock(hData);
        if (ptr == 0) return false;

        try
        {
            var buf = new byte[(int)rawSize];
            Marshal.Copy(ptr, buf, 0, buf.Length);
            bytes = buf;
            return true;
        }
        finally
        {
            Win32Api.GlobalUnlock(hData);
        }
    }

    private static bool TrySetFormatLocked(uint formatId, byte[] bytes)
    {
        var hMem = Win32Api.GlobalAlloc(Win32Api.GMEM_MOVEABLE, (nuint)bytes.Length);
        if (hMem == 0) return false;

        var ptr = Win32Api.GlobalLock(hMem);
        if (ptr == 0)
        {
            Win32Api.GlobalFree(hMem);
            return false;
        }

        try
        {
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
        }
        finally
        {
            Win32Api.GlobalUnlock(hMem);
        }

        if (Win32Api.SetClipboardData(formatId, hMem) == 0)
        {
            Win32Api.GlobalFree(hMem);
            return false;
        }

        return true;
    }

    private uint ResolveFormatId(string formatName)
    {
        if (string.Equals(formatName, ClipboardFormatNames.Html, StringComparison.OrdinalIgnoreCase)) return _htmlFormatId;
        if (string.Equals(formatName, ClipboardFormatNames.Rtf, StringComparison.OrdinalIgnoreCase)) return _rtfFormatId;
        return Win32Api.RegisterClipboardFormatW(formatName);
    }

    private bool TryOpenClipboard(CancellationToken ct)
    {
        var ownerHwnd = _messageWindow.Handle;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (Win32Api.OpenClipboard(ownerHwnd))
            {
                return true;
            }

            Thread.Sleep(25 * (attempt + 1));
        }

        return false;
    }

    public static bool TryParsePngDimensions(ReadOnlySpan<byte> pngBytes, out int width, out int height)
    {
        width = 0;
        height = 0;
        // PNG signature (8 bytes) + IHDR length (4) + "IHDR" (4) + width (4) + height (4) = 24 bytes
        if (pngBytes.Length < 24 ||
            pngBytes[0] != 0x89 || pngBytes[1] != 0x50 || pngBytes[2] != 0x4E || pngBytes[3] != 0x47 ||
            pngBytes[12] != (byte)'I' || pngBytes[13] != (byte)'H' || pngBytes[14] != (byte)'D' || pngBytes[15] != (byte)'R')
        {
            return false;
        }

        width = BinaryPrimitives.ReadInt32BigEndian(pngBytes.Slice(16, 4));
        height = BinaryPrimitives.ReadInt32BigEndian(pngBytes.Slice(20, 4));
        return width > 0 && height > 0 && width <= MaxImageDimension && height <= MaxImageDimension;
    }

    public static bool TryBuildBmpFromDib(ReadOnlySpan<byte> dibBytes, out byte[] bmpBytes)
    {
        bmpBytes = Array.Empty<byte>();
        if (dibBytes.Length < 40) return false;

        var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(dibBytes.Slice(0, 4));
        if (headerSize < 40 || headerSize > (uint)dibBytes.Length) return false;

        var width = BinaryPrimitives.ReadInt32LittleEndian(dibBytes.Slice(4, 4));
        var height = Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(dibBytes.Slice(8, 4)));
        var bitCount = BinaryPrimitives.ReadUInt16LittleEndian(dibBytes.Slice(14, 2));
        var compression = BinaryPrimitives.ReadUInt32LittleEndian(dibBytes.Slice(16, 4));
        var clrUsed = BinaryPrimitives.ReadUInt32LittleEndian(dibBytes.Slice(32, 4));

        if (width <= 0 || height <= 0 || width > MaxImageDimension || height > MaxImageDimension)
        {
            return false;
        }

        uint colorTableBytes = 0;
        if (bitCount <= 8)
        {
            var entries = clrUsed > 0 ? clrUsed : (1u << bitCount);
            colorTableBytes = entries * 4;
        }
        else if (compression == 3 && headerSize == 40) // BI_BITFIELDS on BITMAPINFOHEADER
        {
            colorTableBytes = 12;
        }

        var pixelOffset = 14u + headerSize + colorTableBytes;
        var totalSize = 14 + dibBytes.Length;
        if (pixelOffset > (uint)totalSize) return false;

        var bmp = new byte[totalSize];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(2, 4), (uint)totalSize);
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(10, 4), pixelOffset);
        dibBytes.CopyTo(bmp.AsSpan(14));
        bmpBytes = bmp;
        return true;
    }

    public static byte[] BuildDropFilesPayload(IReadOnlyList<string> filePaths)
    {
        // DROPFILES struct: pFiles(4), pt.x(4), pt.y(4), fNC(4), fWide(4) = 20 bytes
        var sb = new StringBuilder();
        foreach (var path in filePaths)
        {
            sb.Append(path);
            sb.Append('\0');
        }
        sb.Append('\0'); // Double NUL terminator

        var pathBytes = Encoding.Unicode.GetBytes(sb.ToString());
        var payload = new byte[20 + pathBytes.Length];
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(0, 4), 20); // pFiles offset
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(16, 4), 1); // fWide = true (UTF-16LE)
        Buffer.BlockCopy(pathBytes, 0, payload, 20, pathBytes.Length);
        return payload;
    }

    private static byte[] TrimTrailingNulls(byte[] raw)
    {
        var end = raw.Length;
        while (end > 0 && raw[end - 1] == 0)
        {
            end--;
        }

        return end == raw.Length ? raw : raw[..end];
    }
}
