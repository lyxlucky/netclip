using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using NetClip.Core.Localization;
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
        // Stream UTF-8 encoding via ArrayPool to avoid multi-hundred-MB LOH allocations on large text clips
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData("text:"u8);

        if (!string.IsNullOrEmpty(text))
        {
            var encoder = Encoding.UTF8.GetEncoder();
            var rented = ArrayPool<byte>.Shared.Rent(16 * 1024);
            try
            {
                var span = text.AsSpan();
                var offset = 0;
                while (offset < span.Length)
                {
                    var slice = span.Slice(offset, Math.Min(4096, span.Length - offset));
                    var isFinal = offset + slice.Length >= span.Length;
                    encoder.Convert(slice, rented, isFinal, out var charsUsed, out var bytesUsed, out _);
                    if (bytesUsed > 0)
                    {
                        sha.AppendData(rented, 0, bytesUsed);
                    }

                    offset += charsUsed;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }

        return Convert.ToHexStringLower(sha.GetHashAndReset());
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
                return BuildCompactTextPreview(payload.TextContent, maxLength);
            case ClipboardContentType.Image:
                {
                    var dims = payload.ImageWidth is > 0 && payload.ImageHeight is > 0
                        ? $"{payload.ImageWidth} × {payload.ImageHeight}"
                        : Loc.T(LKeys.Core_Payload_UnknownDimensions);
                    var kb = (payload.ImagePngBytes?.Length ?? 0) / 1024.0;
                    return Loc.F(LKeys.Core_Payload_ImagePreview, dims, kb);
                }
            case ClipboardContentType.Files:
                {
                    if (payload.FilePaths.Count == 0)
                    {
                        return Loc.T(LKeys.Core_Payload_EmptyFileList);
                    }

                    var firstName = Path.GetFileName(payload.FilePaths[0].TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (string.IsNullOrWhiteSpace(firstName))
                    {
                        firstName = payload.FilePaths[0];
                    }

                    return payload.FilePaths.Count == 1
                        ? firstName
                        : Loc.F(LKeys.Core_Payload_MultiFilesPreview, firstName, payload.FilePaths.Count);
                }
            default:
                return string.Empty;
        }
    }

    /// <summary>
    /// Scans at most 4 non-empty lines or maxLength characters without allocating or splitting the entire source string.
    /// </summary>
    public static string BuildCompactTextPreview(string? text, int maxLength = 300)
    {
        if (string.IsNullOrWhiteSpace(text) || maxLength <= 0)
        {
            return string.Empty;
        }

        var span = text.AsSpan().Trim();
        var sb = new StringBuilder(Math.Min(span.Length, maxLength + 4));
        var nonEmptyLines = 0;
        var pos = 0;
        var truncated = false;

        while (pos < span.Length && nonEmptyLines < 4)
        {
            var lineEnd = pos;
            while (lineEnd < span.Length && span[lineEnd] != '\n' && span[lineEnd] != '\r')
            {
                lineEnd++;
            }

            var line = span.Slice(pos, lineEnd - pos).Trim();
            if (!line.IsEmpty)
            {
                if (nonEmptyLines > 0)
                {
                    if (sb.Length + 3 > maxLength)
                    {
                        truncated = true;
                        break;
                    }

                    sb.Append(" ↵ ");
                }

                var remaining = maxLength - sb.Length;
                if (line.Length > remaining)
                {
                    sb.Append(line.Slice(0, remaining));
                    truncated = true;
                    break;
                }

                sb.Append(line);
                nonEmptyLines++;
            }

            pos = lineEnd;
            if (pos < span.Length && span[pos] == '\r') pos++;
            if (pos < span.Length && span[pos] == '\n') pos++;
        }

        if (truncated)
        {
            sb.Append('…');
        }

        return sb.ToString();
    }
}
