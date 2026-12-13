using System.Buffers.Binary;
using System.Diagnostics;
using CSharpMath.Atom;
using CSharpMath.Rendering.FrontEnd;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Core.Logging;
using NetClip.Core.Models;
using NetClip.Core.Services;
using SkiaSharp;

namespace NetClip.App.Services.Latex;

/// <summary>
/// Offscreen SkiaSharp 3 LaTeX formula rasterizer backed by CSharpMath.Rendering (Latin Modern Math).
/// Runs strictly on background threads, enforces safety bounds against TeX-bombs/OOM,
/// and never logs raw formula content.
/// </summary>
public sealed class SkiaLatexRenderer : ILatexRenderService
{
    public const int MaxBitmapWidth = 3840;
    public const int MaxBitmapHeight = 2160;

    // CSharpMath.Rendering 0.5.1 shares a mutable global Typography.OpenFont Typeface across painters;
    // serialize painter measure/draw calls to prevent concurrent dictionary/glyph-stream corruption.
    private static readonly object CSharpMathRenderLock = new();

    private readonly ILogger<SkiaLatexRenderer> _logger;
    private readonly IUserErrorMessageMapper _errorMapper;

    public SkiaLatexRenderer(ILogger<SkiaLatexRenderer>? logger = null, IUserErrorMessageMapper? errorMapper = null)
    {
        _logger = logger ?? NullLogger<SkiaLatexRenderer>.Instance;
        _errorMapper = errorMapper ?? UserErrorMessageMapper.Default;
    }

    public Task<LatexRenderResult> RenderToPngAsync(
        string latexExpression,
        LatexRenderOptions options,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(latexExpression))
        {
            return Task.FromResult(LatexRenderResult.Failure(
                _errorMapper.MapLatexError(LatexErrorKind.Empty),
                errorKind: LatexErrorKind.Empty));
        }

        if (latexExpression.Length > LatexFormulaDetector.MaxSingleFormulaChars)
        {
            return Task.FromResult(LatexRenderResult.Failure(
                _errorMapper.MapLatexError(LatexErrorKind.TooLong, LatexFormulaDetector.MaxSingleFormulaChars),
                errorKind: LatexErrorKind.TooLong,
                errorLimit: LatexFormulaDetector.MaxSingleFormulaChars));
        }

        if (LatexFormulaDetector.ExceedsBraceNestingLimit(latexExpression.AsSpan()))
        {
            return Task.FromResult(LatexRenderResult.Failure(
                _errorMapper.MapLatexError(LatexErrorKind.NestingLimitExceeded, LatexFormulaDetector.MaxBraceNestingDepth),
                errorKind: LatexErrorKind.NestingLimitExceeded,
                errorLimit: LatexFormulaDetector.MaxBraceNestingDepth));
        }

        return Task.Run(() => RenderCore(latexExpression, options, ct), ct);
    }

    private LatexRenderResult RenderCore(string rawExpression, LatexRenderOptions options, CancellationToken ct)
    {
        var sw = Stopwatch.GetTimestamp();
        var formulaHash8 = LogCorrelation.Hash8(ContentHashHelper.ComputeTextHash(rawExpression));

        try
        {
            ct.ThrowIfCancellationRequested();

            var normalized = LatexNormalizer.NormalizeForRender(rawExpression, out var normalizedDisplay);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return LatexRenderResult.Failure(
                    _errorMapper.MapLatexError(LatexErrorKind.Empty),
                    Stopwatch.GetElapsedTime(sw).TotalMilliseconds,
                    LatexErrorKind.Empty);
            }

            var isDisplay = options.IsDisplayMode || normalizedDisplay;
            var fontSize = Math.Clamp(options.FontSize, 8f, 96f);
            var dpiScale = Math.Clamp(options.DpiScale, 1f, 4f);
            var padding = Math.Clamp(options.PaddingPixels, 0, 128);
            var fgColor = ParseSkColor(options.ForegroundColorHex, new SKColor(0x19, 0x1C, 0x1D));
            var hasBg = !string.IsNullOrWhiteSpace(options.BackgroundColorHex);
            var bgColor = hasBg ? ParseSkColor(options.BackgroundColorHex!, SKColors.Transparent) : SKColors.Transparent;

            int pixelW;
            int pixelH;
            SKImage snapshot;
            lock (CSharpMathRenderLock)
            {
                ct.ThrowIfCancellationRequested();

                var painter = new SkiaMathPainter
                {
                    LaTeX = normalized,
                    FontSize = fontSize,
                    LineStyle = isDisplay ? LineStyle.Display : LineStyle.Text,
                    TextColor = fgColor,
                    DisplayErrorInline = false
                };

                if (!string.IsNullOrWhiteSpace(painter.ErrorMessage))
                {
                    var elapsed = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;
                    _logger.LatexRenderSyntaxFailed(formulaHash8, rawExpression.Length, SummarizeErrorForLog(painter.ErrorMessage));
                    var kind = UserErrorMessageMapper.ClassifyLatexError(painter.ErrorMessage);
                    return LatexRenderResult.Failure(_errorMapper.MapLatexError(kind), elapsed, kind);
                }

                ct.ThrowIfCancellationRequested();
                var measure = painter.Measure();
                if (!float.IsFinite(measure.Width) || !float.IsFinite(measure.Height) ||
                    measure.Width <= 0f || measure.Height <= 0f)
                {
                    var elapsed = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;
                    var rawMsg = painter.ErrorMessage;
                    var kind = string.IsNullOrWhiteSpace(rawMsg)
                        ? LatexErrorKind.EmptyLayout
                        : UserErrorMessageMapper.ClassifyLatexError(rawMsg);
                    _logger.LatexRenderSyntaxFailed(formulaHash8, rawExpression.Length, SummarizeErrorForLog(rawMsg));
                    return LatexRenderResult.Failure(_errorMapper.MapLatexError(kind), elapsed, kind);
                }

                // Add small safety margin for italic overhang / tall integral limits
                var logicalW = MathF.Ceiling(measure.Width + padding * 2f + 4f);
                var logicalH = MathF.Ceiling(measure.Height + padding * 2f + 4f);

                var effectiveScale = dpiScale;
                if (options.MaxWidthPixels > 0 && logicalW * effectiveScale > options.MaxWidthPixels)
                {
                    effectiveScale = MathF.Max(0.5f, options.MaxWidthPixels / logicalW);
                }

                if (logicalW * effectiveScale > MaxBitmapWidth)
                {
                    effectiveScale = MathF.Min(effectiveScale, MaxBitmapWidth / logicalW);
                }

                if (logicalH * effectiveScale > MaxBitmapHeight)
                {
                    effectiveScale = MathF.Min(effectiveScale, MaxBitmapHeight / logicalH);
                }

                pixelW = Math.Clamp((int)MathF.Ceiling(logicalW * effectiveScale), 4, MaxBitmapWidth);
                pixelH = Math.Clamp((int)MathF.Ceiling(logicalH * effectiveScale), 4, MaxBitmapHeight);

                painter.LogicalCanvasWidth = pixelW / effectiveScale;
                painter.LogicalCanvasHeight = pixelH / effectiveScale;

                var imageInfo = new SKImageInfo(pixelW, pixelH, SKColorType.Bgra8888, SKAlphaType.Premul);
                using var surface = SKSurface.Create(imageInfo);
                if (surface is null)
                {
                    return LatexRenderResult.Failure(
                        _errorMapper.MapLatexError(LatexErrorKind.RenderFailed),
                        Stopwatch.GetElapsedTime(sw).TotalMilliseconds,
                        LatexErrorKind.RenderFailed);
                }

                var canvas = surface.Canvas;
                canvas.Clear(bgColor);
                canvas.Save();
                canvas.Scale(effectiveScale, effectiveScale);
                painter.Draw(canvas, TextAlignment.Center);
                canvas.Restore();

                snapshot = surface.Snapshot();
            }

            ct.ThrowIfCancellationRequested();

            using (snapshot)
            using (var encoded = snapshot.Encode(SKEncodedImageFormat.Png, 100))
            {
                if (encoded is null || encoded.Size == 0)
                {
                    return LatexRenderResult.Failure(
                        _errorMapper.MapLatexError(LatexErrorKind.RenderFailed),
                        Stopwatch.GetElapsedTime(sw).TotalMilliseconds,
                        LatexErrorKind.RenderFailed);
                }

                var pngBytes = encoded.ToArray();
                var elapsedMs = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;

                if (elapsedMs > AppLogEvents.SlowLatexRenderThresholdMs)
                {
                    _logger.LatexRenderSlow(formulaHash8, rawExpression.Length, elapsedMs);
                }
                else
                {
                    _logger.LatexRenderCompleted(formulaHash8, isDisplay, pixelW, pixelH, cacheHit: false, elapsedMs);
                }

                return new LatexRenderResult(
                    Succeeded: true,
                    PngBytes: pngBytes,
                    PixelWidth: pixelW,
                    PixelHeight: pixelH,
                    ErrorMessage: null,
                    ElapsedMs: elapsedMs);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var elapsedMs = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;
            _logger.LatexRenderUnexpectedError(ex, formulaHash8, elapsedMs);
            return LatexRenderResult.Failure(
                _errorMapper.MapLatexError(LatexErrorKind.RenderFailed),
                elapsedMs,
                LatexErrorKind.RenderFailed);
        }
    }

    /// <summary>
    /// Converts a PNG image to a 32-bit bottom-up Windows CF_DIB payload (composited over white
    /// when transparent) so pasted LaTeX PNGs work seamlessly in Word, PowerPoint, WeChat, QQ, and Feishu.
    /// </summary>
    public static byte[]? ConvertPngToDib(byte[] pngBytes)
    {
        if (pngBytes is null || pngBytes.Length == 0)
        {
            return null;
        }

        try
        {
            // Inspect PNG/image header dimensions BEFORE allocating full pixel buffers (blocks pixel bombs)
            using var headerStream = new MemoryStream(pngBytes, writable: false);
            using var codec = SKCodec.Create(headerStream);
            if (codec is null)
            {
                return null;
            }

            var codecInfo = codec.Info;
            if (codecInfo.Width <= 0 || codecInfo.Height <= 0 ||
                codecInfo.Width > MaxBitmapWidth || codecInfo.Height > MaxBitmapHeight)
            {
                return null;
            }

            var decodeInfo = new SKImageInfo(codecInfo.Width, codecInfo.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var src = new SKBitmap(decodeInfo);
            var decodeResult = codec.GetPixels(decodeInfo, src.GetPixels());
            if (decodeResult is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            {
                return null;
            }

            var width = src.Width;
            var height = src.Height;
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var surface = SKSurface.Create(info);
            if (surface is null)
            {
                return null;
            }

            // Composite onto clean white background for legacy CF_DIB consumers (PNG format still keeps transparency)
            surface.Canvas.Clear(SKColors.White);
            surface.Canvas.DrawBitmap(src, 0, 0);

            using var flatBmp = new SKBitmap(info);
            if (!surface.ReadPixels(info, flatBmp.GetPixels(), info.RowBytes, 0, 0))
            {
                return null;
            }

            const int headerSize = 40;
            var stride = width * 4;
            var pixelBytes = stride * height;
            var dib = new byte[headerSize + pixelBytes];

            BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(0, 4), headerSize);
            BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4, 4), width);
            BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8, 4), height); // positive = bottom-up DIB
            BinaryPrimitives.WriteInt16LittleEndian(dib.AsSpan(12, 2), 1);     // planes
            BinaryPrimitives.WriteInt16LittleEndian(dib.AsSpan(14, 2), 32);    // bit count (BGRA32)
            BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(16, 4), 0);     // BI_RGB
            BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(20, 4), pixelBytes);

            var srcBytes = flatBmp.Bytes;
            for (var y = 0; y < height; y++)
            {
                var srcRowOffset = (height - 1 - y) * stride;
                var dstRowOffset = headerSize + y * stride;
                Buffer.BlockCopy(srcBytes, srcRowOffset, dib, dstRowOffset, stride);
            }

            return dib;
        }
        catch
        {
            return null;
        }
    }

    internal static SKColor ParseSkColor(string? hex, SKColor fallback)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return fallback;
        }

        return SKColor.TryParse(hex.Trim(), out var parsed) ? parsed : fallback;
    }

    private static string SummarizeErrorForLog(string? error)
    {
        if (string.IsNullOrWhiteSpace(error))
        {
            return "parse_error";
        }

        // Only keep short error prefix without risking raw formula leakage
        if (error.Contains("Invalid command", StringComparison.OrdinalIgnoreCase)) return "invalid_command";
        if (error.Contains("Missing", StringComparison.OrdinalIgnoreCase)) return "missing_token";
        if (error.Contains("Unexpected", StringComparison.OrdinalIgnoreCase)) return "unexpected_token";
        if (error.Contains("delimiter", StringComparison.OrdinalIgnoreCase)) return "invalid_delimiter";
        return "syntax_error";
    }
}
