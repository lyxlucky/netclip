using System.Buffers.Binary;
using System.Text;
using SkiaSharp;

namespace NetClip.Infrastructure.UrlPreview;

public sealed record SanitizedPreviewImageResult(
    bool Succeeded,
    byte[]? PngBytes,
    int Width,
    int Height,
    string? RejectionReason)
{
    public static SanitizedPreviewImageResult Reject(string reason)
        => new(false, null, 0, 0, reason);
}

/// <summary>
/// L8 image security sanitizer for fetched remote favicons and OpenGraph thumbnails:
/// - Strictly rejects SVG (by Content-Type and payload sniffing).
/// - Validates binary magic bytes (PNG / JPEG / GIF / WebP / ICO).
/// - Inspects SKCodec.Info BEFORE decoding pixels to block decompression pixel bombs (>4096px or >16M pixels).
/// - Downsamples and re-encodes to clean PNG, stripping all third-party EXIF/ICC/metadata payloads.
/// </summary>
public static class PreviewImageSanitizer
{
    public const int MaxFaviconBytes = 256 * 1024;
    public const int MaxThumbnailBytes = 2 * 1024 * 1024;
    public const int MaxSourceDimension = 4096;
    public const long MaxSourcePixels = 16_000_000L;
    public const int TargetFaviconSize = 32;
    public const int TargetThumbnailMaxWidth = 480;
    public const int TargetThumbnailMaxHeight = 320;

    public static SanitizedPreviewImageResult SanitizeAndReencode(
        byte[] rawBytes,
        string? contentType,
        bool isFavicon)
    {
        if (rawBytes is null || rawBytes.Length == 0)
        {
            return SanitizedPreviewImageResult.Reject("empty_payload");
        }

        var maxBytes = isFavicon ? MaxFaviconBytes : MaxThumbnailBytes;
        if (rawBytes.Length > maxBytes)
        {
            return SanitizedPreviewImageResult.Reject("oversized");
        }

        // 1. Strictly reject SVG by Content-Type or XML/SVG payload sniff
        if (!string.IsNullOrWhiteSpace(contentType) &&
            contentType.Contains("svg", StringComparison.OrdinalIgnoreCase))
        {
            return SanitizedPreviewImageResult.Reject("svg_blocked");
        }

        if (LooksLikeSvgPayload(rawBytes))
        {
            return SanitizedPreviewImageResult.Reject("svg_blocked");
        }

        // 2. Validate Magic Bytes (only allow PNG, JPEG, GIF, WebP, or ICO)
        var detectedFormat = DetectMagicFormat(rawBytes);
        if (detectedFormat == ImageMagicFormat.Unknown)
        {
            return SanitizedPreviewImageResult.Reject("invalid_magic");
        }

        var decodePayload = rawBytes;
        if (detectedFormat == ImageMagicFormat.Ico)
        {
            // Prefer embedded PNG frame inside ICO if present (many modern favicons are PNG-in-ICO)
            if (TryExtractPngFromIco(rawBytes, out var embeddedPng))
            {
                decodePayload = embeddedPng;
            }
        }

        // 3. Header-only dimension check BEFORE allocating full pixel buffer (blocks 100MP PNG bombs, including PNG-in-ICO!)
        if (decodePayload.Length >= 24 &&
            decodePayload[0] == 0x89 && decodePayload[1] == 0x50 &&
            decodePayload[2] == 0x4E && decodePayload[3] == 0x47 &&
            decodePayload[12] == (byte)'I' && decodePayload[13] == (byte)'H' &&
            decodePayload[14] == (byte)'D' && decodePayload[15] == (byte)'R')
        {
            var pngW = BinaryPrimitives.ReadInt32BigEndian(decodePayload.AsSpan(16, 4));
            var pngH = BinaryPrimitives.ReadInt32BigEndian(decodePayload.AsSpan(20, 4));
            if (pngW <= 0 || pngH <= 0)
            {
                return SanitizedPreviewImageResult.Reject("invalid_dimensions");
            }

            if (pngW > MaxSourceDimension || pngH > MaxSourceDimension || (long)pngW * pngH > MaxSourcePixels)
            {
                return SanitizedPreviewImageResult.Reject("pixel_bomb");
            }
        }

        try
        {
            using var headerStream = new MemoryStream(decodePayload, writable: false);
            using var codec = SKCodec.Create(headerStream);
            if (codec is null)
            {
                return SanitizedPreviewImageResult.Reject("decode_failed");
            }

            var info = codec.Info;
            if (info.Width <= 0 || info.Height <= 0)
            {
                return SanitizedPreviewImageResult.Reject("invalid_dimensions");
            }

            if (info.Width > MaxSourceDimension ||
                info.Height > MaxSourceDimension ||
                (long)info.Width * info.Height > MaxSourcePixels)
            {
                return SanitizedPreviewImageResult.Reject("pixel_bomb");
            }

            var decodeInfo = new SKImageInfo(info.Width, info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var srcBitmap = new SKBitmap(decodeInfo);
            var codecResult = codec.GetPixels(decodeInfo, srcBitmap.GetPixels());
            if (codecResult is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            {
                return SanitizedPreviewImageResult.Reject("decode_failed");
            }

            var (targetW, targetH) = ComputeTargetDimensions(info.Width, info.Height, isFavicon);
            var targetInfo = new SKImageInfo(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(targetInfo);
            if (surface is null)
            {
                return SanitizedPreviewImageResult.Reject("surface_alloc_failed");
            }

            surface.Canvas.Clear(SKColors.Transparent);
            using var srcImage = SKImage.FromBitmap(srcBitmap);
            var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
            surface.Canvas.DrawImage(srcImage, new SKRect(0, 0, targetW, targetH), sampling);

            using var snapshot = surface.Snapshot();
            using var encoded = snapshot.Encode(SKEncodedImageFormat.Png, 95);
            if (encoded is null || encoded.Size == 0)
            {
                return SanitizedPreviewImageResult.Reject("reencode_failed");
            }

            return new SanitizedPreviewImageResult(
                Succeeded: true,
                PngBytes: encoded.ToArray(),
                Width: targetW,
                Height: targetH,
                RejectionReason: null);
        }
        catch
        {
            return SanitizedPreviewImageResult.Reject("decode_exception");
        }
    }

    private static (int Width, int Height) ComputeTargetDimensions(int srcW, int srcH, bool isFavicon)
    {
        if (isFavicon)
        {
            return (TargetFaviconSize, TargetFaviconSize);
        }

        if (srcW <= TargetThumbnailMaxWidth && srcH <= TargetThumbnailMaxHeight)
        {
            return (srcW, srcH);
        }

        var scale = Math.Min((double)TargetThumbnailMaxWidth / srcW, (double)TargetThumbnailMaxHeight / srcH);
        var w = Math.Max(1, (int)Math.Round(srcW * scale));
        var h = Math.Max(1, (int)Math.Round(srcH * scale));
        return (w, h);
    }

    private static bool LooksLikeSvgPayload(byte[] bytes)
    {
        var probeLen = Math.Min(bytes.Length, 512);
        var text = Encoding.UTF8.GetString(bytes, 0, probeLen).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return text.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) ||
               (text.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) &&
                text.Contains("<svg", StringComparison.OrdinalIgnoreCase));
    }

    private enum ImageMagicFormat
    {
        Unknown,
        Png,
        Jpeg,
        Gif,
        WebP,
        Ico
    }

    private static ImageMagicFormat DetectMagicFormat(byte[] b)
    {
        // PNG: 89 50 4E 47 0D 0A 1A 0A
        if (b.Length >= 8 &&
            b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 &&
            b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A)
        {
            return ImageMagicFormat.Png;
        }

        // JPEG: FF D8 FF
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF)
        {
            return ImageMagicFormat.Jpeg;
        }

        // GIF: GIF87a / GIF89a
        if (b.Length >= 6 &&
            b[0] == (byte)'G' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'8' &&
            (b[4] == (byte)'7' || b[4] == (byte)'9') && b[5] == (byte)'a')
        {
            return ImageMagicFormat.Gif;
        }

        // WebP: RIFF....WEBP
        if (b.Length >= 12 &&
            b[0] == (byte)'R' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'F' &&
            b[8] == (byte)'W' && b[9] == (byte)'E' && b[10] == (byte)'B' && b[11] == (byte)'P')
        {
            return ImageMagicFormat.WebP;
        }

        // ICO: 00 00 01 00
        if (b.Length >= 6 && b[0] == 0x00 && b[1] == 0x00 && b[2] == 0x01 && b[3] == 0x00)
        {
            return ImageMagicFormat.Ico;
        }

        return ImageMagicFormat.Unknown;
    }

    private static bool TryExtractPngFromIco(byte[] icoBytes, out byte[] pngBytes)
    {
        pngBytes = Array.Empty<byte>();
        if (icoBytes.Length < 22)
        {
            return false;
        }

        var count = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(4, 2));
        var limit = Math.Min((int)count, 16);
        for (var i = 0; i < limit; i++)
        {
            var entryOffset = 6 + i * 16;
            if (entryOffset + 16 > icoBytes.Length)
            {
                break;
            }

            var bytesInRes = BinaryPrimitives.ReadInt32LittleEndian(icoBytes.AsSpan(entryOffset + 8, 4));
            var imageOffset = BinaryPrimitives.ReadInt32LittleEndian(icoBytes.AsSpan(entryOffset + 12, 4));
            if (bytesInRes < 8 ||
                imageOffset < 6 ||
                imageOffset >= icoBytes.Length ||
                bytesInRes > icoBytes.Length ||
                (long)imageOffset + bytesInRes > icoBytes.Length)
            {
                continue;
            }

            if (icoBytes[imageOffset] == 0x89 && icoBytes[imageOffset + 1] == 0x50 &&
                icoBytes[imageOffset + 2] == 0x4E && icoBytes[imageOffset + 3] == 0x47)
            {
                pngBytes = icoBytes.AsSpan(imageOffset, bytesInRes).ToArray();
                return true;
            }
        }

        return false;
    }
}
