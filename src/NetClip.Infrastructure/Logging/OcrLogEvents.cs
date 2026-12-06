using Microsoft.Extensions.Logging;

namespace NetClip.Infrastructure.Logging;

/// <summary>
/// Source-generated structured log definitions for routed local & cloud OCR recognition,
/// image preprocessing, cache hits, and connection tests (EventIds 8200–8229).
/// Strictly follows NetClip's Never-Log privacy policy: OCR plaintext, API keys, and tokens are never logged.
/// </summary>
internal static partial class OcrLogEvents
{
    [LoggerMessage(EventId = 8201, Level = LogLevel.Debug,
        Message = "OCR cache hit (Provider={Provider}, ImageBytes={ImageBytes}, LineCount={LineCount}).")]
    public static partial void OcrCacheHit(this ILogger logger, string provider, int imageBytes, int lineCount);

    [LoggerMessage(EventId = 8202, Level = LogLevel.Information,
        Message = "OCR recognition completed (Provider={Provider}, EndpointMode={EndpointMode}, ImageBytes={ImageBytes}, LineCount={LineCount}, CharCount={CharCount}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void OcrRequestCompleted(this ILogger logger, string provider, string endpointMode, int imageBytes, int lineCount, int charCount, double elapsedMs);

    [LoggerMessage(EventId = 8203, Level = LogLevel.Warning,
        Message = "OCR recognition failed (Provider={Provider}, EndpointMode={EndpointMode}, ErrorCode={ErrorCode}, HttpStatusCode={HttpStatusCode}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void OcrRequestFailed(this ILogger logger, string provider, string endpointMode, string errorCode, int? httpStatusCode, double elapsedMs);

    [LoggerMessage(EventId = 8204, Level = LogLevel.Warning,
        Message = "OCR recognition timed out after {TimeoutSec}s (Provider={Provider}, EndpointMode={EndpointMode}, ImageBytes={ImageBytes}).")]
    public static partial void OcrRequestTimedOut(this ILogger logger, double timeoutSec, string provider, string endpointMode, int imageBytes);

    [LoggerMessage(EventId = 8205, Level = LogLevel.Error,
        Message = "OCR recognition threw unexpected exception (Provider={Provider}, EndpointMode={EndpointMode}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void OcrRequestException(this ILogger logger, Exception exception, string provider, string endpointMode, double elapsedMs);

    [LoggerMessage(EventId = 8210, Level = LogLevel.Information,
        Message = "OCR connection test completed (Provider={Provider}, Succeeded={Succeeded}, ErrorCode={ErrorCode}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void OcrConnectionTestCompleted(this ILogger logger, string provider, bool succeeded, string errorCode, double elapsedMs);

    [LoggerMessage(EventId = 8211, Level = LogLevel.Debug,
        Message = "OCR image preprocessed for cloud upload (OriginalBytes={OriginalBytes}, ProcessedBytes={ProcessedBytes}, Width={Width}, Height={Height}, Format={Format}).")]
    public static partial void OcrImagePreprocessed(this ILogger logger, int originalBytes, int processedBytes, int width, int height, string format);
}
