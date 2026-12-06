using Microsoft.Extensions.Logging;

namespace NetClip.Infrastructure.Logging;

/// <summary>
/// Source-generated structured log definitions for URL Preview fetching, SSRF/privacy guards,
/// image sanitization, and SQLite/disk cache maintenance (EventIds 8100–8129).
/// Strictly follows NetClip's Never-Log policy: only UrlHost and UrlHash8 are ever logged.
/// </summary>
internal static partial class UrlPreviewLogEvents
{
    [LoggerMessage(EventId = 8101, Level = LogLevel.Debug,
        Message = "URL preview cache hit (UrlHost={UrlHost}, UrlHash8={UrlHash8}, CacheLayer={CacheLayer}, Status={Status}).")]
    public static partial void UrlPreviewCacheHit(this ILogger logger, string urlHost, string urlHash8, string cacheLayer, string status);

    [LoggerMessage(EventId = 8102, Level = LogLevel.Information,
        Message = "URL preview fetch completed (UrlHost={UrlHost}, UrlHash8={UrlHash8}, HttpStatusCode={HttpStatusCode}, ContentType={ContentType}, HasTitle={HasTitle}, HasThumbnail={HasThumbnail}, RedirectCount={RedirectCount}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void UrlPreviewFetchCompleted(this ILogger logger, string urlHost, string urlHash8, int httpStatusCode, string contentType, bool hasTitle, bool hasThumbnail, int redirectCount, double elapsedMs);

    [LoggerMessage(EventId = 8103, Level = LogLevel.Warning,
        Message = "URL preview fetch failed (UrlHost={UrlHost}, UrlHash8={UrlHash8}, ErrorCode={ErrorCode}, HttpStatusCode={HttpStatusCode}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void UrlPreviewFetchFailed(this ILogger logger, string urlHost, string urlHash8, string errorCode, int? httpStatusCode, double elapsedMs);

    [LoggerMessage(EventId = 8104, Level = LogLevel.Warning,
        Message = "URL preview fetch timed out (UrlHost={UrlHost}, UrlHash8={UrlHash8}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void UrlPreviewFetchTimedOut(this ILogger logger, string urlHost, string urlHash8, double elapsedMs);

    [LoggerMessage(EventId = 8110, Level = LogLevel.Warning,
        Message = "URL preview blocked by SSRF guard (UrlHost={UrlHost}, UrlHash8={UrlHash8}, BlockedReason={BlockedReason}).")]
    public static partial void UrlPreviewBlockedBySsrfGuard(this ILogger logger, string urlHost, string urlHash8, string blockedReason);

    [LoggerMessage(EventId = 8111, Level = LogLevel.Information,
        Message = "URL preview blocked by privacy guard (UrlHost={UrlHost}, UrlHash8={UrlHash8}, BlockedReason={BlockedReason}).")]
    public static partial void UrlPreviewBlockedByPrivacyGuard(this ILogger logger, string urlHost, string urlHash8, string blockedReason);

    [LoggerMessage(EventId = 8112, Level = LogLevel.Debug,
        Message = "URL preview HTML stream stopped (UrlHost={UrlHost}, UrlHash8={UrlHash8}, LimitBytes={LimitBytes}, HeadClosedEarly={HeadClosedEarly}).")]
    public static partial void UrlPreviewBodyTruncated(this ILogger logger, string urlHost, string urlHash8, int limitBytes, bool headClosedEarly);

    [LoggerMessage(EventId = 8113, Level = LogLevel.Warning,
        Message = "URL preview image asset rejected (UrlHost={UrlHost}, AssetKind={AssetKind}, Reason={Reason}).")]
    public static partial void UrlPreviewImageRejected(this ILogger logger, string urlHost, string assetKind, string reason);

    [LoggerMessage(EventId = 8120, Level = LogLevel.Information,
        Message = "URL preview cache maintenance completed (Operation={Operation}, DeletedRows={DeletedRows}, DeletedFiles={DeletedFiles}, ReclaimedBytes={ReclaimedBytes}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void UrlPreviewCacheMaintenanceCompleted(this ILogger logger, string operation, int deletedRows, int deletedFiles, long reclaimedBytes, double elapsedMs);
}
