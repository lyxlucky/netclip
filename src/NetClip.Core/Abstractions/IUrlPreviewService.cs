using NetClip.Core.Models;

namespace NetClip.Core.Abstractions;

public interface IUrlPreviewService
{
    Task<UrlPreviewRecord> GetPreviewAsync(
        string rawUrl,
        bool allowSensitiveOverride = false,
        CancellationToken ct = default);

    Task<UrlPreviewRecord> RefreshPreviewAsync(
        string rawUrl,
        bool allowSensitiveOverride = false,
        CancellationToken ct = default);

    UrlPreviewRecord? TryGetMemoryCached(string rawUrl);

    string? ResolveAssetFullPath(string? relativeFileName);

    Task<UrlPreviewCacheStats> GetCacheStatsAsync(CancellationToken ct = default);

    Task ClearCacheAsync(CancellationToken ct = default);

    Task PruneCacheAsync(CancellationToken ct = default);

    void InvalidateMemoryCache() { }
}

public interface IUrlPreviewRepository
{
    Task<UrlPreviewRecord?> GetByHashAsync(string urlHash, CancellationToken ct = default);
    Task UpsertAsync(UrlPreviewRecord record, CancellationToken ct = default);
    Task TouchLastAccessedAsync(string urlHash, DateTimeOffset accessedAtUtc, CancellationToken ct = default);
    Task<IReadOnlyList<string>> DeleteExpiredAsync(DateTimeOffset nowUtc, CancellationToken ct = default);
    Task<IReadOnlyList<string>> EvictOldestAsync(int count, CancellationToken ct = default);
    Task<HashSet<string>> GetReferencedAssetFileNamesAsync(CancellationToken ct = default);
    Task ClearAllAsync(CancellationToken ct = default);
    Task<int> GetCountAsync(CancellationToken ct = default);
}

public sealed class NullUrlPreviewService : IUrlPreviewService
{
    public static NullUrlPreviewService Instance { get; } = new();

    private NullUrlPreviewService()
    {
    }

    public Task<UrlPreviewRecord> GetPreviewAsync(string rawUrl, bool allowSensitiveOverride = false, CancellationToken ct = default)
        => Task.FromResult(new UrlPreviewRecord
        {
            CanonicalUrl = rawUrl ?? string.Empty,
            Status = UrlPreviewStatus.BlockedByPolicy,
            ErrorCode = "preview_disabled",
            FetchedAtUtc = DateTimeOffset.UtcNow,
            ExpiresAtUtc = DateTimeOffset.UtcNow,
            LastAccessedAtUtc = DateTimeOffset.UtcNow
        });

    public Task<UrlPreviewRecord> RefreshPreviewAsync(string rawUrl, bool allowSensitiveOverride = false, CancellationToken ct = default)
        => GetPreviewAsync(rawUrl, allowSensitiveOverride, ct);

    public UrlPreviewRecord? TryGetMemoryCached(string rawUrl) => null;

    public string? ResolveAssetFullPath(string? relativeFileName) => null;

    public Task<UrlPreviewCacheStats> GetCacheStatsAsync(CancellationToken ct = default)
        => Task.FromResult(new UrlPreviewCacheStats(0, 0));

    public Task ClearCacheAsync(CancellationToken ct = default) => Task.CompletedTask;

    public Task PruneCacheAsync(CancellationToken ct = default) => Task.CompletedTask;
}
