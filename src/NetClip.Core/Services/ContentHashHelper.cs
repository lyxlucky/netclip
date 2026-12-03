using System.Security.Cryptography;
using System.Text;
using NetClip.Core.Models;

namespace NetClip.Core.Services;

public static class ContentHashHelper
{
    public static string ComputeHash(ClipboardPayload payload)
    {
        return payload.ContentType switch
        {
            ClipboardContentType.Text => ComputeTextHash(payload.TextContent ?? string.Empty),
            ClipboardContentType.Image => ComputeImageHash(payload.ImagePngBytes ?? Array.Empty<byte>()),
            ClipboardContentType.Files => ComputeFilesHash(payload.FilePaths),
            _ => throw new ArgumentOutOfRangeException(nameof(payload), payload.ContentType, "Unsupported content type.")
        };
    }

    public static string ComputeTextHash(string text)
    {
        var bytes = Encoding.UTF8.GetBytes("text:" + text);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    public static string ComputeImageHash(byte[] pngBytes)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData("img:"u8);
        sha.AppendData(pngBytes);
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    public static string ComputeFilesHash(IReadOnlyList<string> filePaths)
    {
        var normalized = filePaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => OperatingSystem.IsWindows() ? p.Trim().ToUpperInvariant() : p.Trim())
            .OrderBy(p => p, StringComparer.Ordinal);

        var joined = "files:" + string.Join('\n', normalized);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(joined)));
    }

    public static string BuildPreviewText(ClipboardPayload payload, int maxLength = 300)
    {
        switch (payload.ContentType)
        {
            case ClipboardContentType.Text:
            {
                var raw = (payload.TextContent ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Trim();
                var lines = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Take(4)
                    .Select(l => l.Trim());
                var compact = string.Join(" ↵ ", lines);
                return compact.Length <= maxLength ? compact : compact[..maxLength] + "…";
            }
            case ClipboardContentType.Image:
            {
                var dims = payload.ImageWidth is > 0 && payload.ImageHeight is > 0
                    ? $"{payload.ImageWidth} × {payload.ImageHeight}"
                    : "未知尺寸";
                var kb = (payload.ImagePngBytes?.Length ?? 0) / 1024.0;
                return $"图片 ({dims}, {kb:F1} KB)";
            }
            case ClipboardContentType.Files:
            {
                if (payload.FilePaths.Count == 0)
                {
                    return "空文件列表";
                }

                var firstName = Path.GetFileName(payload.FilePaths[0].TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrWhiteSpace(firstName))
                {
                    firstName = payload.FilePaths[0];
                }

                return payload.FilePaths.Count == 1
                    ? firstName
                    : $"{firstName} 等 {payload.FilePaths.Count} 个项目";
            }
            default:
                return string.Empty;
        }
    }
}
