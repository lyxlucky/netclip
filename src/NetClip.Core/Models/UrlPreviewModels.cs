namespace NetClip.Core.Models;

public enum UrlPreviewFetchMode
{
    OnSelect = 0,
    Manual = 1,
    Disabled = 2
}

public enum UrlPreviewStatus
{
    Pending = 0,
    Succeeded = 1,
    Failed = 2,
    BlockedByPolicy = 3,
    NonHtmlResource = 4
}

public sealed record UrlQueryParamItem(
    string Key,
    string Value,
    bool IsSensitive,
    bool IsTrackingParam);

public sealed record ParsedUrlDetails(
    string OriginalUrl,
    string NormalizedUrl,
    string CleanUrl,
    string CacheKeyUrl,
    string UrlHash,
    string Scheme,
    bool IsHttps,
    string Host,
    string DisplayHost,
    bool HasIdnSpoofingRisk,
    int? NonDefaultPort,
    string Path,
    IReadOnlyList<string> PathSegments,
    string? Fragment,
    IReadOnlyList<UrlQueryParamItem> QueryParams,
    int TrackingParamCount,
    bool HasSensitiveParams,
    string? KnownSiteBadge);

public sealed record UrlPreviewRecord
{
    public string UrlHash { get; init; } = string.Empty;
    public string CanonicalUrl { get; init; } = string.Empty;
    public string? FinalUrl { get; init; }
    public string Host { get; init; } = string.Empty;
    public UrlPreviewStatus Status { get; init; } = UrlPreviewStatus.Pending;
    public int? HttpStatusCode { get; init; }
    public string? ContentType { get; init; }
    public long? ContentLength { get; init; }
    public string? Title { get; init; }
    public string? Description { get; init; }
    public string? SiteName { get; init; }
    public string? FaviconPath { get; init; }
    public string? ThumbnailPath { get; init; }
    public int? ThumbnailWidth { get; init; }
    public int? ThumbnailHeight { get; init; }
    public string? ErrorCode { get; init; }
    public DateTimeOffset FetchedAtUtc { get; init; }
    public DateTimeOffset ExpiresAtUtc { get; init; }
    public DateTimeOffset LastAccessedAtUtc { get; init; }
}

public sealed record UrlPreviewCacheStats(
    int EntryCount,
    long TotalBytes);
