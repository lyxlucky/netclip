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

    private readonly IWindowsRichClipboardNative _native;
    private readonly Func<nint> _ownerHwndProvider;
    private readonly uint _htmlFormatId;
    private readonly uint _rtfFormatId;

    public WindowsRichClipboardFormatService(WindowsMessageWindow? messageWindow = null)
        : this(Win32RichClipboardNative.Instance, () => messageWindow?.Handle ?? 0)
    {
    }

    internal WindowsRichClipboardFormatService(
        IWindowsRichClipboardNative native,
        Func<nint>? ownerHwndProvider = null)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
        _ownerHwndProvider = ownerHwndProvider ?? (() => 0);
        if (_native.IsWindows)
        {
            _htmlFormatId = _native.RegisterClipboardFormat(ClipboardFormatNames.Html);
            _rtfFormatId = _native.RegisterClipboardFormat(ClipboardFormatNames.Rtf);
        }
    }

    public IReadOnlyList<ClipboardFormatData> ReadRichFormats()
    {
        if (!_native.IsWindows)
        {
            return Array.Empty<ClipboardFormatData>();
        }

        var hasHtml = _htmlFormatId != 0 && _native.IsClipboardFormatAvailable(_htmlFormatId);
        var hasRtf = _rtfFormatId != 0 && _native.IsClipboardFormatAvailable(_rtfFormatId);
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
            _native.CloseClipboard();
        }
    }

    public bool TryWriteTextWithRichFormats(string plainText, IReadOnlyList<ClipboardFormatData> formats)
    {
        if (!_native.IsWindows || formats.Count == 0)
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
            if (!_native.EmptyClipboard())
            {
                return false;
            }

            // Always write CF_UNICODETEXT so plain-text receivers and rich-text editors both succeed
            var unicodeBytes = Encoding.Unicode.GetBytes(plainText + "\0");
            if (!_native.TrySetFormat(Win32Api.CF_UNICODETEXT, unicodeBytes))
            {
                return false;
            }

            var anyRichWritten = false;
            foreach (var (formatId, payload) in prepared)
            {
                if (_native.TrySetFormat(formatId, payload))
                {
                    anyRichWritten = true;
                }
            }

            return anyRichWritten;
        }
        finally
        {
            _native.CloseClipboard();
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

        return _native.RegisterClipboardFormat(formatName);
    }

    private bool TryOpenClipboard()
    {
        var ownerHwnd = _ownerHwndProvider();
        for (var attempt = 0; attempt < 4; attempt++)
        {
            if (_native.OpenClipboard(ownerHwnd))
            {
                return true;
            }

            _native.Sleep(20 * (attempt + 1));
        }

        return false;
    }

    private bool TryReadFormatLocked(uint formatId, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (!_native.TryReadRawFormat(formatId, MaxSingleFormatBytes, out var raw))
        {
            return false;
        }

        bytes = NormalizeClipboardFormatBytes(raw);
        return bytes.Length > 0;
    }
}
