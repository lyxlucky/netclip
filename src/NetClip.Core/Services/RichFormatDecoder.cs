using System.Text;
using NetClip.Core.Localization;
using NetClip.Core.Models;

namespace NetClip.Core.Services;

/// <summary>
/// Decodes stored Windows rich clipboard payloads (CF_HTML / CF_RTF) into readable source
/// for Workbench preview inspection.
/// </summary>
public static class RichFormatDecoder
{
    private const string StartFragmentMarker = "<!--StartFragment-->";
    private const string EndFragmentMarker = "<!--EndFragment-->";

    public static (string FormatLabel, string SourceText) DecodeBestRichSource(IReadOnlyList<ClipboardFormatData> formats)
    {
        if (formats.Count == 0)
        {
            return (Loc.T(LKeys.Core_RichFormat_HtmlSource), string.Empty);
        }

        var html = formats.FirstOrDefault(f =>
            string.Equals(f.FormatName, ClipboardFormatNames.Html, StringComparison.OrdinalIgnoreCase));
        if (html is not null && html.Data.Length > 0)
        {
            return (Loc.T(LKeys.Core_RichFormat_HtmlSource), DecodeHtmlFragment(html.Data));
        }

        var rtf = formats.FirstOrDefault(f =>
            string.Equals(f.FormatName, ClipboardFormatNames.Rtf, StringComparison.OrdinalIgnoreCase));
        if (rtf is not null && rtf.Data.Length > 0)
        {
            return (Loc.T(LKeys.Core_RichFormat_RtfSource), DecodeTextBytes(rtf.Data));
        }

        var first = formats[0];
        return (first.FormatName, DecodeTextBytes(first.Data));
    }

    public static string DecodeHtmlFragment(byte[] rawBytes)
    {
        if (rawBytes.Length == 0)
        {
            return string.Empty;
        }

        var trimmedLength = rawBytes.Length;
        while (trimmedLength > 0 && rawBytes[trimmedLength - 1] == 0)
        {
            trimmedLength--;
        }

        if (trimmedLength == 0)
        {
            return string.Empty;
        }

        var fullText = Encoding.UTF8.GetString(rawBytes, 0, trimmedLength);

        // 1) Prefer explicit CF_HTML <!--StartFragment--> ... <!--EndFragment--> delimiters
        var startMarkerIdx = fullText.IndexOf(StartFragmentMarker, StringComparison.OrdinalIgnoreCase);
        if (startMarkerIdx >= 0)
        {
            var contentStart = startMarkerIdx + StartFragmentMarker.Length;
            var endMarkerIdx = fullText.IndexOf(EndFragmentMarker, contentStart, StringComparison.OrdinalIgnoreCase);
            if (endMarkerIdx > contentStart)
            {
                return fullText[contentStart..endMarkerIdx].Trim();
            }
        }

        // 2) Try CF_HTML byte-offset headers (StartFragment / EndFragment, or StartHTML / EndHTML)
        if (TryExtractByOffsets(rawBytes, trimmedLength, fullText, "StartFragment:", "EndFragment:", out var fragment) &&
            !string.IsNullOrWhiteSpace(fragment))
        {
            return fragment.Trim();
        }

        if (TryExtractByOffsets(rawBytes, trimmedLength, fullText, "StartHTML:", "EndHTML:", out var htmlBody) &&
            !string.IsNullOrWhiteSpace(htmlBody))
        {
            return htmlBody.Trim();
        }

        return fullText.Trim();
    }

    private static bool TryExtractByOffsets(
        byte[] rawBytes,
        int length,
        string headerText,
        string startKey,
        string endKey,
        out string extracted)
    {
        extracted = string.Empty;
        if (!TryParseHeaderInt(headerText, startKey, out var startOffset) ||
            !TryParseHeaderInt(headerText, endKey, out var endOffset))
        {
            return false;
        }

        if (startOffset < 0 || endOffset <= startOffset || endOffset > length)
        {
            return false;
        }

        extracted = Encoding.UTF8.GetString(rawBytes, startOffset, endOffset - startOffset);
        return true;
    }

    private static bool TryParseHeaderInt(string text, string key, out int value)
    {
        value = -1;
        var idx = text.IndexOf(key, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            return false;
        }

        var pos = idx + key.Length;
        var lineEnd = text.IndexOfAny(['\r', '\n'], pos);
        var slice = lineEnd >= 0 ? text[pos..lineEnd] : text[pos..];
        return int.TryParse(slice.Trim(), out value);
    }

    private static string DecodeTextBytes(byte[] rawBytes)
    {
        var len = rawBytes.Length;
        while (len > 0 && rawBytes[len - 1] == 0)
        {
            len--;
        }

        return len == 0 ? string.Empty : Encoding.UTF8.GetString(rawBytes, 0, len).Trim();
    }
}
