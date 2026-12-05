using System.Runtime.InteropServices;
using System.Text;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Platform.Windows.Native;

namespace NetClip.Platform.Windows;

/// <summary>
/// Reads and writes Windows rich clipboard formats (CF_HTML / "HTML Format" and
/// CF_RTF / "Rich Text Format") alongside CF_UNICODETEXT so normal paste restores
/// rich formatting while plain-text paste strips formatting cleanly.
/// </summary>
public sealed class WindowsRichClipboardFormatService : IRichClipboardFormatService
{
    private const int MaxSingleFormatBytes = 16 * 1024 * 1024;

    private readonly uint _htmlFormatId;
    private readonly uint _rtfFormatId;
    private readonly WindowsMessageWindow? _messageWindow;

    public WindowsRichClipboardFormatService(WindowsMessageWindow? messageWindow = null)
    {
        _messageWindow = messageWindow;
        if (OperatingSystem.IsWindows())
        {
            _htmlFormatId = Win32Api.RegisterClipboardFormatW(ClipboardFormatNames.Html);
            _rtfFormatId = Win32Api.RegisterClipboardFormatW(ClipboardFormatNames.Rtf);
        }
    }

    public IReadOnlyList<ClipboardFormatData> ReadRichFormats()
    {
        if (!OperatingSystem.IsWindows())
        {
            return Array.Empty<ClipboardFormatData>();
        }

        var hasHtml = _htmlFormatId != 0 && Win32Api.IsClipboardFormatAvailable(_htmlFormatId);
        var hasRtf = _rtfFormatId != 0 && Win32Api.IsClipboardFormatAvailable(_rtfFormatId);
        if (!hasHtml && !hasRtf)
        {
            return Array.Empty<ClipboardFormatData>();
        }

        if (!TryOpenClipboard())
        {
            return Array.Empty<ClipboardFormatData>();
        }

        try
        {
            var results = new List<ClipboardFormatData>(2);
            if (hasHtml && TryReadFormatLocked(_htmlFormatId, out var htmlBytes))
            {
                results.Add(new ClipboardFormatData(ClipboardFormatNames.Html, htmlBytes));
            }

            if (hasRtf && TryReadFormatLocked(_rtfFormatId, out var rtfBytes))
            {
                results.Add(new ClipboardFormatData(ClipboardFormatNames.Rtf, rtfBytes));
            }

            return results;
        }
        finally
        {
            Win32Api.CloseClipboard();
        }
    }

    public bool TryWriteTextWithRichFormats(string plainText, IReadOnlyList<ClipboardFormatData> formats)
    {
        if (!OperatingSystem.IsWindows() || formats.Count == 0)
        {
            return false;
        }

        // Pre-resolve valid formats BEFORE calling EmptyClipboard() so we never blank the clipboard needlessly
        var prepared = new List<(uint FormatId, byte[] Payload)>(formats.Count);
        foreach (var format in formats)
        {
            if (format.Data.Length == 0 || string.IsNullOrWhiteSpace(format.FormatName))
            {
                continue;
            }

            var formatId = ResolveFormatId(format.FormatName);
            if (formatId == 0)
            {
                continue;
            }

            prepared.Add((formatId, EnsureNullTerminated(format.Data)));
        }

        if (prepared.Count == 0)
        {
            return false;
        }

        if (!TryOpenClipboard())
        {
            return false;
        }

        try
        {
            if (!Win32Api.EmptyClipboard())
            {
                return false;
            }

            // Always write CF_UNICODETEXT so plain-text receivers and rich-text editors both succeed
            var unicodeBytes = Encoding.Unicode.GetBytes(plainText + "\0");
            if (!TrySetClipboardFormatLocked(Win32Api.CF_UNICODETEXT, unicodeBytes))
            {
                return false;
            }

            var anyRichWritten = false;
            foreach (var (formatId, payload) in prepared)
            {
                if (TrySetClipboardFormatLocked(formatId, payload))
                {
                    anyRichWritten = true;
                }
            }

            return anyRichWritten;
        }
        finally
        {
            Win32Api.CloseClipboard();
        }
    }

    /// <summary>
    /// Trims Win32 HGLOBAL over-allocated trailing padding beyond the first NUL byte
    /// while preserving a single trailing NUL terminator for CF_HTML / CF_RTF.
    /// </summary>
    public static byte[] NormalizeClipboardFormatBytes(ReadOnlySpan<byte> raw)
    {
        if (raw.IsEmpty)
        {
            return Array.Empty<byte>();
        }

        var nulIndex = raw.IndexOf((byte)0);
        if (nulIndex == 0)
        {
            return Array.Empty<byte>();
        }

        if (nulIndex > 0)
        {
            return raw[..nulIndex].ToArray();
        }

        return raw.ToArray();
    }

    public static byte[] EnsureNullTerminated(byte[] data)
    {
        if (data.Length > 0 && data[^1] == 0)
        {
            return data;
        }

        var copy = new byte[data.Length + 1];
        Buffer.BlockCopy(data, 0, copy, 0, data.Length);
        return copy;
    }

    private uint ResolveFormatId(string formatName)
    {
        if (string.Equals(formatName, ClipboardFormatNames.Html, StringComparison.OrdinalIgnoreCase))
        {
            return _htmlFormatId;
        }

        if (string.Equals(formatName, ClipboardFormatNames.Rtf, StringComparison.OrdinalIgnoreCase))
        {
            return _rtfFormatId;
        }

        return Win32Api.RegisterClipboardFormatW(formatName);
    }

    private bool TryOpenClipboard()
    {
        var ownerHwnd = _messageWindow?.Handle ?? 0;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            if (Win32Api.OpenClipboard(ownerHwnd))
            {
                return true;
            }

            Thread.Sleep(20 * (attempt + 1));
        }

        return false;
    }

    private static bool TryReadFormatLocked(uint formatId, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        var handle = Win32Api.GetClipboardData(formatId);
        if (handle == 0)
        {
            return false;
        }

        var rawSize = (ulong)Win32Api.GlobalSize(handle);
        if (rawSize == 0 || rawSize > MaxSingleFormatBytes)
        {
            return false;
        }

        var ptr = Win32Api.GlobalLock(handle);
        if (ptr == 0)
        {
            return false;
        }

        try
        {
            var raw = new byte[(int)rawSize];
            Marshal.Copy(ptr, raw, 0, raw.Length);
            bytes = NormalizeClipboardFormatBytes(raw);
            return bytes.Length > 0;
        }
        finally
        {
            Win32Api.GlobalUnlock(handle);
        }
    }

    private static bool TrySetClipboardFormatLocked(uint formatId, byte[] bytes)
    {
        var hMem = Win32Api.GlobalAlloc(Win32Api.GMEM_MOVEABLE, (nuint)bytes.Length);
        if (hMem == 0)
        {
            return false;
        }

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

        // Ownership transferred to Windows clipboard on success — do not free hMem
        return true;
    }
}
