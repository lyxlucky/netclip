using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.App.Services;

public sealed record FileInspectItem(
    string FileName,
    string FullPath,
    bool Exists,
    long SizeBytes,
    string FormattedSize,
    string IconKey);

public sealed record FormatListRow(string FormatName, string Description, string ByteSizeText);

public static class ImageInspectionHelper
{
    public static WriteableBitmap? LoadWriteableBitmap(string? fullImagePath)
    {
        if (string.IsNullOrWhiteSpace(fullImagePath) || !File.Exists(fullImagePath))
        {
            return null;
        }

        try
        {
            using var fs = File.OpenRead(fullImagePath);
            return WriteableBitmap.Decode(fs);
        }
        catch
        {
            return null;
        }
    }

    public static bool TryPickPixelHex(WriteableBitmap bitmap, double normalizedX, double normalizedY, out string hexColor)
    {
        hexColor = "#146C2E";
        var width = bitmap.PixelSize.Width;
        var height = bitmap.PixelSize.Height;
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        var px = Math.Clamp((int)Math.Floor(normalizedX * width), 0, width - 1);
        var py = Math.Clamp((int)Math.Floor(normalizedY * height), 0, height - 1);

        try
        {
            using var fb = bitmap.Lock();
            var stride = fb.RowBytes;
            const int bpp = 4;
            var rowBytes = new byte[stride];
            Marshal.Copy(fb.Address + (py * stride), rowBytes, 0, stride);
            var offset = px * bpp;
            if (offset + 3 >= rowBytes.Length)
            {
                return false;
            }

            byte r, g, b;
            if (bitmap.Format == PixelFormat.Rgba8888)
            {
                r = rowBytes[offset];
                g = rowBytes[offset + 1];
                b = rowBytes[offset + 2];
            }
            else
            {
                // BGRA8888 default on Windows / Skia
                b = rowBytes[offset];
                g = rowBytes[offset + 1];
                r = rowBytes[offset + 2];
            }

            hexColor = $"#{r:X2}{g:X2}{b:X2}";
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Computes the actual rendered image rectangle inside a Stretch="Uniform" Image control
    /// so eyedropper coordinates remain pixel-accurate regardless of letterboxing.
    /// </summary>
    public static Rect ComputeUniformRenderedImageRect(Size controlSize, Size pixelSize)
    {
        if (controlSize.Width <= 0 || controlSize.Height <= 0 || pixelSize.Width <= 0 || pixelSize.Height <= 0)
        {
            return new Rect(0, 0, Math.Max(0, controlSize.Width), Math.Max(0, controlSize.Height));
        }

        var scale = Math.Min(controlSize.Width / pixelSize.Width, controlSize.Height / pixelSize.Height);
        var renderedW = pixelSize.Width * scale;
        var renderedH = pixelSize.Height * scale;
        var offsetX = (controlSize.Width - renderedW) * 0.5;
        var offsetY = (controlSize.Height - renderedH) * 0.5;
        return new Rect(offsetX, offsetY, renderedW, renderedH);
    }

    public static string BuildBoundedQuickPreviewText(string? fullText, int maxChars = 2048, int maxLines = 32)
    {
        if (string.IsNullOrEmpty(fullText))
        {
            return string.Empty;
        }

        var span = fullText.AsSpan();
        var limit = Math.Min(span.Length, maxChars);
        var lineCount = 1;
        var cut = limit;

        for (var i = 0; i < limit; i++)
        {
            if (span[i] == '\n')
            {
                lineCount++;
                if (lineCount > maxLines)
                {
                    cut = i;
                    break;
                }
            }
        }

        return cut >= span.Length ? fullText : string.Concat(span.Slice(0, cut), "…");
    }

    public static string BuildNumberedCode(string? text, int maxLines = 400)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        // Count total lines without allocating a Split() array over multi-MB text
        var span = text.AsSpan();
        var totalLines = 1;
        for (var i = 0; i < span.Length; i++)
        {
            if (span[i] == '\n') totalLines++;
        }

        var displayCount = Math.Min(totalLines, maxLines);
        var padWidth = Math.Max(2, displayCount.ToString().Length);
        var sb = new StringBuilder(Math.Min(text.Length + displayCount * 6, 128_000));

        var pos = 0;
        var lineIdx = 0;
        while (pos <= span.Length && lineIdx < displayCount)
        {
            var lineEnd = pos;
            while (lineEnd < span.Length && span[lineEnd] != '\n' && span[lineEnd] != '\r')
            {
                lineEnd++;
            }

            if (lineIdx > 0) sb.AppendLine();
            sb.Append((lineIdx + 1).ToString().PadLeft(padWidth));
            sb.Append("  ");
            sb.Append(span.Slice(pos, lineEnd - pos));
            lineIdx++;

            pos = lineEnd;
            if (pos < span.Length && span[pos] == '\r') pos++;
            if (pos < span.Length && span[pos] == '\n') pos++;
            else if (pos == span.Length) break;
        }

        if (totalLines > maxLines)
        {
            sb.AppendLine();
            sb.Append(Loc.F(LKeys.Inspector_CodeFoldedNotice, totalLines, totalLines - maxLines));
        }

        return sb.ToString();
    }

    /// <summary>
    /// Splits code text into clean copyable body lines and a matching non-selectable line-number gutter
    /// so selecting and copying code in the inspector never includes line numbers.
    /// </summary>
    public static (string CodeBody, string LineNumbers) BuildSeparatedCodeAndLineNumbers(string? text, int maxLines = 200)
    {
        if (string.IsNullOrEmpty(text))
        {
            return (string.Empty, string.Empty);
        }

        var span = text.AsSpan();
        var totalLines = 1;
        for (var i = 0; i < span.Length; i++)
        {
            if (span[i] == '\n') totalLines++;
        }

        var bodySb = new StringBuilder(Math.Min(text.Length + 64, 32 * 1024));
        var gutterSb = new StringBuilder(Math.Min(totalLines, maxLines) * 5);
        var lineIdx = 0;
        var pos = 0;

        while (pos <= span.Length && lineIdx < maxLines)
        {
            var lineEnd = pos;
            while (lineEnd < span.Length && span[lineEnd] != '\n' && span[lineEnd] != '\r')
            {
                lineEnd++;
            }

            if (lineIdx > 0)
            {
                bodySb.Append('\n');
                gutterSb.Append('\n');
            }

            bodySb.Append(span.Slice(pos, lineEnd - pos));
            gutterSb.Append(lineIdx + 1);
            lineIdx++;

            pos = lineEnd;
            if (pos < span.Length && span[pos] == '\r') pos++;
            if (pos < span.Length && span[pos] == '\n') pos++;
            else if (pos == span.Length) break;
        }

        if (totalLines > maxLines)
        {
            bodySb.Append('\n');
            bodySb.Append(Loc.F(LKeys.Inspector_CodeFoldedNotice, totalLines, totalLines - maxLines));
            gutterSb.Append('\n');
            gutterSb.Append('…');
        }

        return (bodySb.ToString(), gutterSb.ToString());
    }

    public static string BuildHexDump(string? text, byte[]? binaryBytes = null, int maxBytes = 1024)
    {
        byte[] bytes;
        long totalByteLength;
        if (binaryBytes is not null)
        {
            bytes = binaryBytes;
            totalByteLength = binaryBytes.Length;
        }
        else if (string.IsNullOrEmpty(text))
        {
            bytes = Array.Empty<byte>();
            totalByteLength = 0;
        }
        else
        {
            // Only UTF-8 encode at most maxBytes characters without allocating a char[] copy!
            var sliceLen = Math.Min(text.Length, maxBytes);
            var slice = text.AsSpan(0, sliceLen);
            var utf8Len = Encoding.UTF8.GetByteCount(slice);
            bytes = new byte[utf8Len];
            Encoding.UTF8.GetBytes(slice, bytes);
            totalByteLength = text.Length <= maxBytes ? bytes.Length : Encoding.UTF8.GetByteCount(text);
        }

        if (bytes.Length == 0)
        {
            return Loc.T(LKeys.Inspector_EmptyPayloadHex);
        }

        var len = Math.Min(bytes.Length, maxBytes);
        var sb = new StringBuilder();
        for (var offset = 0; offset < len; offset += 16)
        {
            sb.Append($"{offset:X8}  ");
            for (var i = 0; i < 16; i++)
            {
                if (offset + i < len)
                {
                    sb.Append($"{bytes[offset + i]:X2} ");
                }
                else
                {
                    sb.Append("   ");
                }

                if (i == 7) sb.Append(' ');
            }

            sb.Append(" |");
            for (var i = 0; i < 16 && offset + i < len; i++)
            {
                var ch = (char)bytes[offset + i];
                sb.Append(ch >= 32 && ch <= 126 ? ch : '.');
            }

            sb.AppendLine("|");
        }

        if (totalByteLength > maxBytes)
        {
            sb.Append(Loc.F(LKeys.Inspector_HexTruncatedNotice, maxBytes, totalByteLength));
        }

        return sb.ToString().TrimEnd();
    }

    public static IReadOnlyList<FormatListRow> BuildInspectorFormatRows(
        ClipboardEntry entry,
        string sizeLabel,
        string? imageDimensionsLabel,
        string fileTotalSizeLabel,
        IClipDisplayFormatter? formatter = null)
    {
        var display = formatter ?? ClipDisplayFormatter.Default;
        var rows = new List<FormatListRow>();

        if (entry.ContentType == ClipboardContentType.Text)
        {
            rows.Add(new FormatListRow(
                display.FormatClipboardFormatName(ClipboardFormatNames.UnicodeText),
                Loc.T(LKeys.MainFluent_FmtUnicodeDesc),
                sizeLabel));

            foreach (var fmt in entry.AvailableFormats)
            {
                if (string.Equals(fmt, ClipboardFormatNames.UnicodeText, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                rows.Add(new FormatListRow(
                    display.FormatClipboardFormatName(fmt),
                    Loc.T(LKeys.MainFluent_FmtRichDesc),
                    Loc.T(LKeys.MainFluent_FmtCached)));
            }
        }
        else if (entry.ContentType == ClipboardContentType.Image)
        {
            var imageDesc = imageDimensionsLabel is not null
                ? Loc.F(LKeys.MainFluent_FmtImageWithDimensions, imageDimensionsLabel)
                : Loc.T(LKeys.MainFluent_FmtImageDesc);
            rows.Add(new FormatListRow(
                display.FormatClipboardFormatName("PNG / CF_DIB"),
                imageDesc,
                sizeLabel));
        }
        else if (entry.ContentType == ClipboardContentType.Files)
        {
            rows.Add(new FormatListRow(
                display.FormatClipboardFormatName("CF_HDROP"),
                Loc.F(LKeys.MainFluent_FmtFilesDesc, entry.FilePaths.Count),
                fileTotalSizeLabel));
        }

        return rows;
    }

    public static bool LooksLikeSql(string text)
        => !string.IsNullOrWhiteSpace(text) && LooksLikeSql(text.AsSpan());

    public static bool LooksLikeXamlWindow(ReadOnlySpan<char> text)
    {
        var trimmed = text.TrimStart();
        return !trimmed.IsEmpty &&
               trimmed[0] == '<' &&
               trimmed.Slice(0, Math.Min(trimmed.Length, 512)).Contains("Window", StringComparison.OrdinalIgnoreCase);
    }

    public static bool LooksLikeSql(ReadOnlySpan<char> text)
    {
        var trimmed = text.TrimStart();
        if (trimmed.Length < 5)
        {
            return false;
        }

        return trimmed.StartsWith("SELECT ", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("INSERT ", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("UPDATE ", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("DELETE ", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("CREATE TABLE", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("WITH ", StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<FileInspectItem> InspectFiles(IReadOnlyList<string> paths, CancellationToken ct = default)
    {
        var items = new List<FileInspectItem>(paths.Count);
        foreach (var path in paths)
        {
            ct.ThrowIfCancellationRequested();
            var isFile = File.Exists(path);
            var isDir = !isFile && Directory.Exists(path);
            var exists = isFile || isDir;
            long size = 0;
            if (isFile)
            {
                try { size = new FileInfo(path).Length; } catch { }
            }

            var ext = Path.GetExtension(path).ToLowerInvariant();
            var iconKey = ext switch
            {
                ".cs" or ".axaml" or ".xaml" or ".ts" or ".js" or ".json" or ".xml" or ".sql" => "IconCode",
                ".csproj" or ".sln" or ".config" or ".yml" or ".yaml" => "IconSettings",
                ".db" or ".ncbak" or ".sqlite" or ".zip" => "IconDatabase",
                _ => isDir ? "IconFolder" : "IconDescription"
            };

            items.Add(new FileInspectItem(
                FileName: Path.GetFileName(path),
                FullPath: path,
                Exists: exists,
                SizeBytes: size,
                FormattedSize: isDir ? Loc.T(LKeys.Inspector_FolderSizeLabel) : FormatBytes(size),
                IconKey: iconKey));
        }

        return items;
    }

    public static string FormatFilePaths(IReadOnlyList<string> paths, string mode)
    {
        return mode switch
        {
            "unix" => string.Join(Environment.NewLine, paths.Select(p => p.Replace('\\', '/'))),
            "quoted" => string.Join(Environment.NewLine, paths.Select(p => $"\"{p}\"")),
            _ => string.Join(Environment.NewLine, paths)
        };
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F2} MB";
    }
}
