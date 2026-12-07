using SkiaSharp;

namespace NetClip.Infrastructure.Ocr;

public sealed record PreparedOcrImage(
    byte[] Bytes,
    int Width,
    int Height,
    bool WasModified,
    string Format);

/// <summary>
/// Prepares clipboard screenshots for cloud OCR upload (downscaling oversized dimensions,
/// padding tiny strips to satisfy cloud minimum edge requirements, and compressing oversize payloads)
/// and generates deterministic synthetic PNG test images for end-to-end connection verification.
/// </summary>
public static class OcrImagePreprocessor
{
    public const int MinCloudImageEdge = 16;
    public const int AbsoluteMaxCloudImageEdge = 4096;

    public static PreparedOcrImage PrepareForCloudUpload(
        byte[] sourceBytes,
        int maxLongEdge,
        int maxRawPayloadBytes)
    {
        if (sourceBytes is null || sourceBytes.Length == 0)
        {
            return new PreparedOcrImage(Array.Empty<byte>(), 0, 0, false, "raw");
        }

        SKBitmap? decoded = null;
        try
        {
            using var decodeStream = new MemoryStream(sourceBytes, writable: false);
            using var codec = SKCodec.Create(decodeStream);
            if (codec is null)
            {
                return new PreparedOcrImage(sourceBytes, 0, 0, false, "raw");
            }

            decoded = SKBitmap.Decode(codec);
            if (decoded is null || decoded.Width <= 0 || decoded.Height <= 0)
            {
                return new PreparedOcrImage(sourceBytes, 0, 0, false, "raw");
            }

            var effectiveMaxEdge = maxLongEdge > 0
                ? Math.Min(maxLongEdge, AbsoluteMaxCloudImageEdge)
                : AbsoluteMaxCloudImageEdge;

            var srcW = decoded.Width;
            var srcH = decoded.Height;
            var longest = Math.Max(srcW, srcH);
            var shortest = Math.Min(srcW, srcH);

            var needsScaleDown = longest > effectiveMaxEdge;
            var needsPadUp = shortest < MinCloudImageEdge;
            var needsCompress = maxRawPayloadBytes > 0 && sourceBytes.Length > maxRawPayloadBytes;

            if (!needsScaleDown && !needsPadUp && !needsCompress)
            {
                return new PreparedOcrImage(sourceBytes, srcW, srcH, false, "original");
            }

            var targetW = srcW;
            var targetH = srcH;
            if (needsScaleDown)
            {
                var scale = (double)effectiveMaxEdge / longest;
                targetW = Math.Max(1, (int)Math.Round(srcW * scale));
                targetH = Math.Max(1, (int)Math.Round(srcH * scale));
            }

            var canvasW = Math.Max(targetW, MinCloudImageEdge);
            var canvasH = Math.Max(targetH, MinCloudImageEdge);

            using var surface = SKSurface.Create(new SKImageInfo(canvasW, canvasH, SKColorType.Rgba8888, SKAlphaType.Opaque));
            if (surface is null)
            {
                return new PreparedOcrImage(sourceBytes, srcW, srcH, false, "raw");
            }

            var canvas = surface.Canvas;
            canvas.Clear(SKColors.White);
            var destX = (canvasW - targetW) / 2f;
            var destY = (canvasH - targetH) / 2f;
            using (var srcImage = SKImage.FromBitmap(decoded))
            {
                var destRect = new SKRect(destX, destY, destX + targetW, destY + targetH);
                canvas.DrawImage(srcImage, destRect, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            }

            using var snapshot = surface.Snapshot();
            using var pngData = snapshot.Encode(SKEncodedImageFormat.Png, 100);
            if (pngData is not null)
            {
                var pngBytes = pngData.ToArray();
                if (maxRawPayloadBytes <= 0 || pngBytes.Length <= maxRawPayloadBytes)
                {
                    return new PreparedOcrImage(pngBytes, canvasW, canvasH, true, "png");
                }
            }

            int[] jpegQualities = [88, 76, 64];
            byte[]? lastJpeg = null;
            foreach (var q in jpegQualities)
            {
                using var jpgData = snapshot.Encode(SKEncodedImageFormat.Jpeg, q);
                if (jpgData is null) continue;
                lastJpeg = jpgData.ToArray();
                if (maxRawPayloadBytes <= 0 || lastJpeg.Length <= maxRawPayloadBytes)
                {
                    return new PreparedOcrImage(lastJpeg, canvasW, canvasH, true, $"jpeg-q{q}");
                }
            }

            return lastJpeg is not null
                ? new PreparedOcrImage(lastJpeg, canvasW, canvasH, true, "jpeg")
                : new PreparedOcrImage(sourceBytes, srcW, srcH, false, "raw");
        }
        finally
        {
            decoded?.Dispose();
        }
    }

    /// <summary>
    /// Generates a crisp, compact PNG (~2 KB) containing "NetClip OCR 2026" for end-to-end cloud OCR testing.
    /// </summary>
    public static byte[] CreateConnectionTestImagePng()
    {
        const int width = 320;
        const int height = 84;

        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.White);

        using var borderPaint = new SKPaint
        {
            Color = new SKColor(0xD0, 0xD7, 0xDE),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2,
            IsAntialias = true
        };
        canvas.DrawRect(4, 4, width - 8, height - 8, borderPaint);

        using var typeface = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold)
                             ?? SKTypeface.FromFamilyName("Arial", SKFontStyle.Bold)
                             ?? SKTypeface.Default;
        using var font = new SKFont(typeface, 30f) { Subpixel = true };
        using var textPaint = new SKPaint
        {
            Color = SKColors.Black,
            IsAntialias = true
        };

        const string sampleText = "NetClip OCR 2026";
        var textWidth = font.MeasureText(sampleText, textPaint);
        var x = Math.Max(16f, (width - textWidth) / 2f);
        var y = (height + 22f) / 2f;
        canvas.DrawText(sampleText, x, y, font, textPaint);

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
