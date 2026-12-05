using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using NetClip.Core.Models;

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
            var bpp = bitmap.Format == PixelFormat.Bgra8888 || bitmap.Format == PixelFormat.Rgba8888 ? 4 : 4;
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

    public static string BuildNumberedCode(string? text, int maxLines = 400)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var lines = text.Replace("\r\n", "\n").Split('\n');
        var count = Math.Min(lines.Length, maxLines);
        var padWidth = Math.Max(2, count.ToString().Length);
        var sb = new StringBuilder(Math.Min(text.Length + count * 6, 128_000));
        for (var i = 0; i < count; i++)
        {
            if (i > 0) sb.AppendLine();
            sb.Append((i + 1).ToString().PadLeft(padWidth));
            sb.Append("  ");
            sb.Append(lines[i]);
        }

        if (lines.Length > maxLines)
        {
            sb.AppendLine();
            sb.Append($"... 共 {lines.Length} 行（已折叠剩余 {lines.Length - maxLines} 行）");
        }

        return sb.ToString();
    }

    public static string BuildHexDump(string? text, byte[]? binaryBytes = null, int maxBytes = 1024)
    {
        var bytes = binaryBytes ?? Encoding.UTF8.GetBytes(text ?? string.Empty);
        if (bytes.Length == 0)
        {
            return "(空载荷 · 0 Bytes)";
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

        if (bytes.Length > maxBytes)
        {
            sb.Append($"... 已显示前 {maxBytes:N0} / {bytes.Length:N0} 字节");
        }

        return sb.ToString().TrimEnd();
    }

    public static string DetectMimeLabel(ClipboardEntry entry)
    {
        if (entry.ContentType == ClipboardContentType.Image) return "image/png";
        if (entry.ContentType == ClipboardContentType.Files) return "application/x-windows-hdrop";
        var text = entry.TextContent?.TrimStart() ?? string.Empty;
        if (entry.SemanticKind == SemanticClipKind.Json) return "application/json";
        if (LooksLikeSql(text)) return "application/sql";
        if (text.StartsWith('<') && text.Contains('>')) return "application/xaml+xml";
        if (entry.SemanticKind == SemanticClipKind.Cli) return "text/x-shellscript";
        if (entry.SemanticKind == SemanticClipKind.Code) return "text/x-source-code";
        if (entry.SemanticKind == SemanticClipKind.Link) return "text/uri-list";
        return "text/plain";
    }

    public static string DetectShortFormatBadge(ClipboardEntry entry)
    {
        if (entry.IsFromLan) return "同步";
        if (entry.ContentType == ClipboardContentType.Image) return "PNG";
        if (entry.ContentType == ClipboardContentType.Files) return "HDROP";
        var text = entry.TextContent?.TrimStart() ?? string.Empty;
        if (entry.SemanticKind == SemanticClipKind.Json) return "JSON";
        if (LooksLikeSql(text)) return "SQL";
        if (text.StartsWith('<') && text.Contains("Window", StringComparison.OrdinalIgnoreCase)) return "XAML";
        if (entry.SemanticKind == SemanticClipKind.Cli) return "CMD";
        if (entry.SemanticKind == SemanticClipKind.Code) return "CODE";
        if (entry.SemanticKind == SemanticClipKind.Link) return "URL";
        return "TEXT";
    }

    public static bool LooksLikeSql(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var upper = text.TrimStart().ToUpperInvariant();
        return upper.StartsWith("SELECT ", StringComparison.Ordinal) ||
               upper.StartsWith("INSERT ", StringComparison.Ordinal) ||
               upper.StartsWith("UPDATE ", StringComparison.Ordinal) ||
               upper.StartsWith("DELETE ", StringComparison.Ordinal) ||
               upper.StartsWith("CREATE TABLE", StringComparison.Ordinal) ||
               upper.StartsWith("WITH ", StringComparison.Ordinal);
    }

    public static IReadOnlyList<FileInspectItem> InspectFiles(IReadOnlyList<string> paths)
    {
        var items = new List<FileInspectItem>(paths.Count);
        foreach (var path in paths)
        {
            var exists = File.Exists(path) || Directory.Exists(path);
            long size = 0;
            if (File.Exists(path))
            {
                try { size = new FileInfo(path).Length; } catch { }
            }

            var ext = Path.GetExtension(path).ToLowerInvariant();
            var iconKey = ext switch
            {
                ".cs" or ".axaml" or ".xaml" or ".ts" or ".js" or ".json" or ".xml" or ".sql" => "IconCode",
                ".csproj" or ".sln" or ".config" or ".yml" or ".yaml" => "IconSettings",
                ".db" or ".ncbak" or ".sqlite" or ".zip" => "IconDatabase",
                _ => Directory.Exists(path) ? "IconFolder" : "IconDescription"
            };

            items.Add(new FileInspectItem(
                FileName: Path.GetFileName(path),
                FullPath: path,
                Exists: exists,
                SizeBytes: size,
                FormattedSize: Directory.Exists(path) ? "文件夹" : FormatBytes(size),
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
