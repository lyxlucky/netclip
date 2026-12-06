using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Core.Logging;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Logging;

namespace NetClip.Infrastructure.UrlPreview;

/// <summary>
/// Privacy-first, SSRF-hardened URL preview fetcher & cache service (L1/L2 cache + 8-layer security defense).
/// - Never invoked during clipboard capture; runs on-demand when selected/requested.
/// - Custom SocketsHttpHandler.ConnectCallback validates every DNS-resolved IP against
///   IpAddressSafetyValidator and connects directly to the validated IPAddress (anti-DNS-Rebinding).
/// - Manual redirect loop (max 3 hops) re-validates every hop and blocks HTTPS->HTTP downgrade.
/// - Stateless HTTP client (UseCookies=false, UseDefaultCredentials=false, no Referer).
/// - Streams at most 256 KB stopping at &lt;/head&gt;; skips body for non-HTML resources.
/// - Sanitizes & re-encodes favicons/thumbnails via PreviewImageSanitizer (blocks SVG & pixel bombs).
/// </summary>
public sealed class UrlPreviewService : IUrlPreviewService, IDisposable
{
    public const int MaxMemoryCacheEntries = 128;
    public const int MaxRedirects = 3;
    public const int MaxConcurrentFetches = 3;
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(2500);
    public static readonly TimeSpan TotalFetchTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan NegativeCacheDuration = TimeSpan.FromMinutes(10);

    private readonly IUrlPreviewRepository _repository;
    private readonly Func<AppSettings> _settingsProvider;
    private readonly string _cacheDirectory;
    private readonly ILogger<UrlPreviewService> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _dnsResolver;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly bool _enforceConnectIpCheck;

    private readonly SemaphoreSlim _concurrencyGate = new(MaxConcurrentFetches, MaxConcurrentFetches);
    private readonly ConcurrentDictionary<string, Task<UrlPreviewRecord>> _inflight = new(StringComparer.Ordinal);
    private readonly object _lruGate = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, UrlPreviewRecord Record)>> _memMap = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Key, UrlPreviewRecord Record)> _memLru = new();
    private bool _disposed;

    public UrlPreviewService(
        IUrlPreviewRepository repository,
        Func<AppSettings> settingsProvider,
        string cacheDirectory,
        ILogger<UrlPreviewService>? logger = null,
        TimeProvider? timeProvider = null,
        HttpMessageHandler? customMessageHandler = null,
        Func<string, CancellationToken, Task<IPAddress[]>>? dnsResolver = null,
        bool enforceConnectIpCheck = true)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _settingsProvider = settingsProvider ?? throw new ArgumentNullException(nameof(settingsProvider));
        _cacheDirectory = string.IsNullOrWhiteSpace(cacheDirectory)
            ? Path.Combine(Path.GetTempPath(), "NetClip", "cache", "url_previews")
            : cacheDirectory;
        _logger = logger ?? NullLogger<UrlPreviewService>.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _dnsResolver = dnsResolver ?? ((host, ct) => Dns.GetHostAddressesAsync(host, ct));
        _enforceConnectIpCheck = enforceConnectIpCheck;

        if (customMessageHandler is not null)
        {
            _httpClient = new HttpClient(customMessageHandler, disposeHandler: false)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            _ownsHttpClient = true;
        }
        else
        {
            var handler = CreateHardenedHandler();
            _httpClient = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            _ownsHttpClient = true;
        }
    }

    public UrlPreviewRecord? TryGetMemoryCached(string rawUrl)
    {
        if (!UrlCanonicalizer.TryParse(rawUrl, out var details) || details is null)
        {
            return null;
        }

        var settings = _settingsProvider();
        if (settings.UrlPreviewFetchMode == UrlPreviewFetchMode.Disabled)
        {
            return null;
        }

        if (!UrlPrivacyGuard.Evaluate(details, settings, allowSensitiveOverride: false).Allowed)
        {
            return null;
        }

        var now = _timeProvider.GetUtcNow();
        var mem = TryGetMemoryByHash(details.UrlHash);
        if (mem is not null && mem.ExpiresAtUtc > now)
        {
            return mem;
        }

        return null;
    }

    public void InvalidateMemoryCache()
    {
        lock (_lruGate)
        {
            _memMap.Clear();
            _memLru.Clear();
        }
    }

    public string? ResolveAssetFullPath(string? relativeFileName)
    {
        if (string.IsNullOrWhiteSpace(relativeFileName))
        {
            return null;
        }

        var safeName = Path.GetFileName(relativeFileName.Trim());
        if (!string.Equals(safeName, relativeFileName.Trim(), StringComparison.Ordinal) ||
            safeName.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }

        var full = Path.GetFullPath(Path.Combine(_cacheDirectory, safeName));
        var root = Path.GetFullPath(_cacheDirectory);
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return File.Exists(full) ? full : null;
    }

    public Task<UrlPreviewRecord> GetPreviewAsync(
        string rawUrl,
        bool allowSensitiveOverride = false,
        CancellationToken ct = default)
        => GetOrFetchAsync(rawUrl, allowSensitiveOverride, forceRefresh: false, ct);

    public Task<UrlPreviewRecord> RefreshPreviewAsync(
        string rawUrl,
        bool allowSensitiveOverride = false,
        CancellationToken ct = default)
        => GetOrFetchAsync(rawUrl, allowSensitiveOverride, forceRefresh: true, ct);

    private async Task<UrlPreviewRecord> GetOrFetchAsync(
        string rawUrl,
        bool allowSensitiveOverride,
        bool forceRefresh,
        CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow();

        // L1: Strict scheme, length, and UserInfo validation
        if (!UrlCanonicalizer.TryParse(rawUrl, out var details) || details is null)
        {
            _logger.UrlPreviewBlockedByPrivacyGuard("invalid", "00000000", "invalid_or_disallowed_url");
            return CreateBlockedRecord(string.Empty, rawUrl ?? string.Empty, "invalid", "invalid_or_disallowed_url", now);
        }

        var settings = _settingsProvider();
        var hash8 = LogCorrelation.Hash8(details.UrlHash);

        if (settings.UrlPreviewFetchMode == UrlPreviewFetchMode.Disabled)
        {
            _logger.UrlPreviewBlockedByPrivacyGuard(details.Host, hash8, "preview_disabled");
            return CreateBlockedRecord(details.UrlHash, details.CleanUrl, details.Host, "preview_disabled", now);
        }

        // L2 & L3: Static privacy & domain policy checks (before any DNS / socket activity)
        var policy = UrlPrivacyGuard.Evaluate(details, settings, allowSensitiveOverride, _logger);
        if (!policy.Allowed)
        {
            if (policy.BlockedReason == "private_network")
            {
                _logger.UrlPreviewBlockedBySsrfGuard(details.Host, hash8, policy.BlockedReason);
            }
            else
            {
                _logger.UrlPreviewBlockedByPrivacyGuard(details.Host, hash8, policy.BlockedReason);
            }

            return CreateBlockedRecord(details.UrlHash, details.CleanUrl, details.Host, policy.BlockedReason, now);
        }

        // L4 pre-check for literal IP addresses (zero socket creation if blocked!)
        if (_enforceConnectIpCheck && settings.UrlPreviewBlockPrivateNetworks &&
            TryValidateLiteralIp(details.Host, out var literalBlockedReason))
        {
            _logger.UrlPreviewBlockedBySsrfGuard(details.Host, hash8, literalBlockedReason);
            return CreateBlockedRecord(details.UrlHash, details.CleanUrl, details.Host, literalBlockedReason, now);
        }

        if (!forceRefresh)
        {
            // L1 Memory LRU lookup
            var memHit = TryGetMemoryByHash(details.UrlHash);
            if (memHit is not null && memHit.ExpiresAtUtc > now)
            {
                _logger.UrlPreviewCacheHit(details.Host, hash8, "Memory", memHit.Status.ToString());
                return memHit;
            }

            // L2 SQLite lookup
            var dbHit = await _repository.GetByHashAsync(details.UrlHash, ct).ConfigureAwait(false);
            if (dbHit is not null && dbHit.ExpiresAtUtc > now)
            {
                var verified = VerifyCachedAssetFilesExist(dbHit);
                PutMemory(details.UrlHash, verified);
                try
                {
                    await _repository.TouchLastAccessedAsync(details.UrlHash, now, ct).ConfigureAwait(false);
                }
                catch
                {
                }

                _logger.UrlPreviewCacheHit(details.Host, hash8, "Sqlite", verified.Status.ToString());
                return verified;
            }
        }

        // In-flight deduplication per canonical url_hash
        if (forceRefresh)
        {
            return await FetchAndPersistAsync(details, settings, allowSensitiveOverride, ct).ConfigureAwait(false);
        }

        var task = _inflight.GetOrAdd(
            details.UrlHash,
            _ => ExecuteInflightFetchAsync(details, settings, allowSensitiveOverride));

        return ct.CanBeCanceled ? await task.WaitAsync(ct).ConfigureAwait(false) : await task.ConfigureAwait(false);
    }

    private async Task<UrlPreviewRecord> ExecuteInflightFetchAsync(
        ParsedUrlDetails details,
        AppSettings settings,
        bool allowSensitiveOverride)
    {
        try
        {
            return await FetchAndPersistAsync(details, settings, allowSensitiveOverride, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _inflight.TryRemove(details.UrlHash, out _);
        }
    }

    private async Task<UrlPreviewRecord> FetchAndPersistAsync(
        ParsedUrlDetails details,
        AppSettings settings,
        bool allowSensitiveOverride,
        CancellationToken ct)
    {
        var sw = Stopwatch.GetTimestamp();
        var hash8 = LogCorrelation.Hash8(details.UrlHash);

        await _concurrencyGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TotalFetchTimeout);
            var fetchCt = timeoutCts.Token;

            var hopResult = await SendWithSafeRedirectsAsync(
                details,
                settings,
                allowSensitiveOverride,
                acceptHeader: "text/html, application/xhtml+xml;q=0.9, */*;q=0.1",
                fetchCt).ConfigureAwait(false);

            var now = _timeProvider.GetUtcNow();

            if (hopResult.BlockedReason is not null)
            {
                _logger.UrlPreviewBlockedBySsrfGuard(details.Host, hash8, hopResult.BlockedReason);
                return CreateBlockedRecord(details.UrlHash, details.CleanUrl, details.Host, hopResult.BlockedReason, now);
            }

            if (hopResult.ErrorCode is not null || hopResult.Response is null || hopResult.FinalUri is null)
            {
                var err = hopResult.ErrorCode ?? "network_error";
                var elapsed = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;
                _logger.UrlPreviewFetchFailed(details.Host, hash8, err, hopResult.HttpStatusCode, elapsed);
                var failed = CreateFailedRecord(details, err, hopResult.HttpStatusCode, now);
                await PersistRecordSafeAsync(failed).ConfigureAwait(false);
                return failed;
            }

            using var response = hopResult.Response;
            var finalUri = hopResult.FinalUri;
            var statusCode = (int)response.StatusCode;
            var contentType = response.Content.Headers.ContentType?.MediaType?.Trim().ToLowerInvariant();
            var contentLength = response.Content.Headers.ContentLength;

            if (!response.IsSuccessStatusCode)
            {
                var errCode = $"http_{statusCode}";
                var elapsed = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;
                _logger.UrlPreviewFetchFailed(details.Host, hash8, errCode, statusCode, elapsed);
                var failed = CreateFailedRecord(details, errCode, statusCode, now, finalUri.AbsoluteUri, contentType, contentLength);
                await PersistRecordSafeAsync(failed).ConfigureAwait(false);
                return failed;
            }

            var ttlDays = Math.Clamp(settings.UrlPreviewCacheTtlDays, 1, 90);
            var expiresAt = now.AddDays(ttlDays);

            // L7: Non-HTML resources (PDF, ZIP, images, binaries) -> return headers immediately without downloading body
            var isHtml = string.IsNullOrEmpty(contentType) ||
                         contentType == "text/html" ||
                         contentType == "application/xhtml+xml";
            if (!isHtml)
            {
                var nonHtmlRecord = new UrlPreviewRecord
                {
                    UrlHash = details.UrlHash,
                    CanonicalUrl = details.CleanUrl,
                    FinalUrl = finalUri.AbsoluteUri,
                    Host = finalUri.IdnHost.ToLowerInvariant(),
                    Status = UrlPreviewStatus.NonHtmlResource,
                    HttpStatusCode = statusCode,
                    ContentType = contentType,
                    ContentLength = contentLength,
                    SiteName = finalUri.IdnHost.ToLowerInvariant(),
                    FetchedAtUtc = now,
                    ExpiresAtUtc = expiresAt,
                    LastAccessedAtUtc = now
                };

                await PersistRecordSafeAsync(nonHtmlRecord).ConfigureAwait(false);
                _logger.UrlPreviewFetchCompleted(
                    details.Host,
                    hash8,
                    statusCode,
                    contentType ?? "unknown",
                    hasTitle: false,
                    hasThumbnail: false,
                    hopResult.RedirectCount,
                    Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
                return nonHtmlRecord;
            }

            // Stream at most 256 KB stopping immediately at </head>
            await using var bodyStream = await response.Content.ReadAsStreamAsync(fetchCt).ConfigureAwait(false);
            var headerCharset = response.Content.Headers.ContentType?.CharSet;
            var meta = await HtmlMetadataExtractor.ReadAndExtractAsync(bodyStream, headerCharset, finalUri, fetchCt).ConfigureAwait(false);

            if (meta.HeadClosedEarly || meta.TruncatedByLimit)
            {
                _logger.UrlPreviewBodyTruncated(details.Host, hash8, HtmlMetadataExtractor.MaxHtmlBytes, meta.HeadClosedEarly);
            }

            string? savedFavicon = null;
            string? savedThumb = null;
            int? thumbW = null;
            int? thumbH = null;

            if (settings.UrlPreviewLoadImages)
            {
                if (!string.IsNullOrWhiteSpace(meta.FaviconUrl))
                {
                    var fav = await TryFetchAndSaveAssetAsync(
                        meta.FaviconUrl,
                        details.UrlHash,
                        isFavicon: true,
                        settings,
                        fetchCt).ConfigureAwait(false);
                    if (fav is not null)
                    {
                        savedFavicon = fav.Value.RelativeFileName;
                    }
                }

                if (!string.IsNullOrWhiteSpace(meta.ThumbnailUrl))
                {
                    var thumb = await TryFetchAndSaveAssetAsync(
                        meta.ThumbnailUrl,
                        details.UrlHash,
                        isFavicon: false,
                        settings,
                        fetchCt).ConfigureAwait(false);
                    if (thumb is not null)
                    {
                        savedThumb = thumb.Value.RelativeFileName;
                        thumbW = thumb.Value.Width;
                        thumbH = thumb.Value.Height;
                    }
                }
            }

            var record = new UrlPreviewRecord
            {
                UrlHash = details.UrlHash,
                CanonicalUrl = details.CleanUrl,
                FinalUrl = finalUri.AbsoluteUri,
                Host = finalUri.IdnHost.ToLowerInvariant(),
                Status = UrlPreviewStatus.Succeeded,
                HttpStatusCode = statusCode,
                ContentType = contentType ?? "text/html",
                ContentLength = contentLength,
                Title = meta.Title,
                Description = meta.Description,
                SiteName = meta.SiteName,
                FaviconPath = savedFavicon,
                ThumbnailPath = savedThumb,
                ThumbnailWidth = thumbW,
                ThumbnailHeight = thumbH,
                FetchedAtUtc = now,
                ExpiresAtUtc = expiresAt,
                LastAccessedAtUtc = now
            };

            await PersistRecordSafeAsync(record).ConfigureAwait(false);
            _logger.UrlPreviewFetchCompleted(
                details.Host,
                hash8,
                statusCode,
                contentType ?? "text/html",
                hasTitle: !string.IsNullOrWhiteSpace(record.Title),
                hasThumbnail: !string.IsNullOrWhiteSpace(record.ThumbnailPath),
                hopResult.RedirectCount,
                Stopwatch.GetElapsedTime(sw).TotalMilliseconds);

            return record;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            var elapsed = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;
            _logger.UrlPreviewFetchTimedOut(details.Host, hash8, elapsed);
            var timedOut = CreateFailedRecord(details, "timeout", null, _timeProvider.GetUtcNow());
            await PersistRecordSafeAsync(timedOut).ConfigureAwait(false);
            return timedOut;
        }
        catch (SsrfBlockedException ssrf)
        {
            _logger.UrlPreviewBlockedBySsrfGuard(details.Host, hash8, ssrf.BlockedReason);
            return CreateBlockedRecord(details.UrlHash, details.CleanUrl, details.Host, ssrf.BlockedReason, _timeProvider.GetUtcNow());
        }
        catch (HttpRequestException ex) when (FindSsrfException(ex) is { } ssrf)
        {
            _logger.UrlPreviewBlockedBySsrfGuard(details.Host, hash8, ssrf.BlockedReason);
            return CreateBlockedRecord(details.UrlHash, details.CleanUrl, details.Host, ssrf.BlockedReason, _timeProvider.GetUtcNow());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var elapsed = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;
            var errCode = ex is HttpRequestException ? "network_error" : "fetch_exception";
            _logger.UrlPreviewFetchFailed(details.Host, hash8, errCode, null, elapsed);
            var failed = CreateFailedRecord(details, errCode, null, _timeProvider.GetUtcNow());
            await PersistRecordSafeAsync(failed).ConfigureAwait(false);
            return failed;
        }
        finally
        {
            _concurrencyGate.Release();
        }
    }

    private sealed record SafeRedirectOutcome(
        HttpResponseMessage? Response,
        Uri? FinalUri,
        int RedirectCount,
        string? BlockedReason,
        string? ErrorCode,
        int? HttpStatusCode);

    private async Task<SafeRedirectOutcome> SendWithSafeRedirectsAsync(
        ParsedUrlDetails initialDetails,
        AppSettings settings,
        bool allowSensitiveOverride,
        string acceptHeader,
        CancellationToken ct)
    {
        var currentUri = new Uri(initialDetails.NormalizedUrl, UriKind.Absolute);
        var currentDetails = initialDetails;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { initialDetails.NormalizedUrl };
        var redirects = 0;

        while (true)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, currentUri);
            req.Headers.TryAddWithoutValidation("User-Agent", "NetClip-LinkPreview/1.0");
            req.Headers.TryAddWithoutValidation("Accept", acceptHeader);
            req.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
            // Never attach Referer, Cookie, or Authorization

            HttpResponseMessage resp;
            try
            {
                resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            }
            catch (SsrfBlockedException ssrf)
            {
                return new SafeRedirectOutcome(null, null, redirects, ssrf.BlockedReason, null, null);
            }
            catch (HttpRequestException ex) when (FindSsrfException(ex) is { } ssrf)
            {
                return new SafeRedirectOutcome(null, null, redirects, ssrf.BlockedReason, null, null);
            }

            if (!IsRedirectStatus(resp.StatusCode))
            {
                return new SafeRedirectOutcome(resp, currentUri, redirects, null, null, (int)resp.StatusCode);
            }

            var statusCode = (int)resp.StatusCode;
            var location = resp.Headers.Location;
            resp.Dispose();

            if (redirects >= MaxRedirects)
            {
                return new SafeRedirectOutcome(null, null, redirects, null, "too_many_redirects", statusCode);
            }

            if (location is null)
            {
                return new SafeRedirectOutcome(null, null, redirects, null, "invalid_redirect", statusCode);
            }

            if (!Uri.TryCreate(currentUri, location, out var nextUri))
            {
                return new SafeRedirectOutcome(null, null, redirects, null, "invalid_redirect", statusCode);
            }

            if (!UrlCanonicalizer.TryParse(nextUri.AbsoluteUri, out var nextDetails) || nextDetails is null)
            {
                return new SafeRedirectOutcome(null, null, redirects, "redirect_invalid_url", null, statusCode);
            }

            // Re-run L4 literal IP check on every redirect hop FIRST (blocks 302 -> http://127.0.0.1:23443/)
            if (_enforceConnectIpCheck && settings.UrlPreviewBlockPrivateNetworks &&
                TryValidateLiteralIp(nextDetails.Host, out var hopIpReason))
            {
                return new SafeRedirectOutcome(null, null, redirects, hopIpReason, null, statusCode);
            }

            // Re-run L2/L3 privacy & domain checks on every redirect hop
            var hopPolicy = UrlPrivacyGuard.Evaluate(nextDetails, settings, allowSensitiveOverride, _logger);
            if (!hopPolicy.Allowed)
            {
                return new SafeRedirectOutcome(null, null, redirects, hopPolicy.BlockedReason, null, statusCode);
            }

            // L5: Reject HTTPS -> HTTP protocol downgrade on redirects
            if (currentDetails.IsHttps && !nextDetails.IsHttps)
            {
                return new SafeRedirectOutcome(null, null, redirects, "redirect_downgrade", null, statusCode);
            }

            // Detect redirect loops
            if (!visited.Add(nextDetails.NormalizedUrl))
            {
                return new SafeRedirectOutcome(null, null, redirects, null, "redirect_loop", statusCode);
            }

            currentUri = new Uri(nextDetails.NormalizedUrl, UriKind.Absolute);
            currentDetails = nextDetails;
            redirects++;
        }
    }

    private async Task<(string RelativeFileName, int Width, int Height)?> TryFetchAndSaveAssetAsync(
        string assetUrl,
        string parentUrlHash,
        bool isFavicon,
        AppSettings settings,
        CancellationToken ct)
    {
        var assetKind = isFavicon ? "favicon" : "thumbnail";
        if (!UrlCanonicalizer.TryParse(assetUrl, out var assetDetails) || assetDetails is null)
        {
            _logger.UrlPreviewImageRejected("invalid", assetKind, "invalid_url");
            return null;
        }

        // Apply L2/L3/L4 guards to asset URLs as well
        var policy = UrlPrivacyGuard.Evaluate(assetDetails, settings, allowSensitiveOverride: true, _logger);
        if (!policy.Allowed)
        {
            _logger.UrlPreviewImageRejected(assetDetails.Host, assetKind, policy.BlockedReason);
            return null;
        }

        if (_enforceConnectIpCheck && settings.UrlPreviewBlockPrivateNetworks &&
            TryValidateLiteralIp(assetDetails.Host, out var ipReason))
        {
            _logger.UrlPreviewImageRejected(assetDetails.Host, assetKind, ipReason);
            return null;
        }

        try
        {
            var maxBytes = isFavicon ? PreviewImageSanitizer.MaxFaviconBytes : PreviewImageSanitizer.MaxThumbnailBytes;
            var hopResult = await SendWithSafeRedirectsAsync(
                assetDetails,
                settings,
                allowSensitiveOverride: true,
                acceptHeader: "image/png, image/jpeg, image/webp, image/gif, image/x-icon;q=0.8",
                ct).ConfigureAwait(false);

            if (hopResult.Response is null)
            {
                _logger.UrlPreviewImageRejected(assetDetails.Host, assetKind, hopResult.BlockedReason ?? hopResult.ErrorCode ?? "fetch_failed");
                return null;
            }

            using var resp = hopResult.Response;
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            var contentType = resp.Content.Headers.ContentType?.MediaType;
            if (!string.IsNullOrWhiteSpace(contentType) &&
                contentType.Contains("svg", StringComparison.OrdinalIgnoreCase))
            {
                _logger.UrlPreviewImageRejected(assetDetails.Host, assetKind, "svg_blocked");
                return null;
            }

            if (resp.Content.Headers.ContentLength is long declaredLen && declaredLen > maxBytes)
            {
                _logger.UrlPreviewImageRejected(assetDetails.Host, assetKind, "oversized");
                return null;
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var rawBytes = await ReadBoundedBytesAsync(stream, maxBytes, ct).ConfigureAwait(false);
            if (rawBytes is null)
            {
                _logger.UrlPreviewImageRejected(assetDetails.Host, assetKind, "oversized");
                return null;
            }

            var sanitized = PreviewImageSanitizer.SanitizeAndReencode(rawBytes, contentType, isFavicon);
            if (!sanitized.Succeeded || sanitized.PngBytes is null)
            {
                _logger.UrlPreviewImageRejected(assetDetails.Host, assetKind, sanitized.RejectionReason ?? "sanitize_failed");
                return null;
            }

            Directory.CreateDirectory(_cacheDirectory);
            var fileName = $"{parentUrlHash}_{(isFavicon ? "fav" : "thumb")}.png";
            var finalPath = Path.Combine(_cacheDirectory, fileName);
            var tempPath = $"{finalPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                await File.WriteAllBytesAsync(tempPath, sanitized.PngBytes, ct).ConfigureAwait(false);
                File.Move(tempPath, finalPath, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                return null;
            }

            return (fileName, sanitized.Width, sanitized.Height);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }

    public async Task<UrlPreviewCacheStats> GetCacheStatsAsync(CancellationToken ct = default)
    {
        var count = await _repository.GetCountAsync(ct).ConfigureAwait(false);
        var bytes = ComputeCacheDirectoryBytes();
        return new UrlPreviewCacheStats(count, bytes);
    }

    public async Task ClearCacheAsync(CancellationToken ct = default)
    {
        var sw = Stopwatch.GetTimestamp();
        var countBefore = await _repository.GetCountAsync(ct).ConfigureAwait(false);

        lock (_lruGate)
        {
            _memMap.Clear();
            _memLru.Clear();
        }

        await _repository.ClearAllAsync(ct).ConfigureAwait(false);

        var deletedFiles = 0;
        long reclaimedBytes = 0;
        if (Directory.Exists(_cacheDirectory))
        {
            foreach (var file in Directory.EnumerateFiles(_cacheDirectory, "*", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var len = new FileInfo(file).Length;
                    File.Delete(file);
                    deletedFiles++;
                    reclaimedBytes += len;
                }
                catch
                {
                }
            }
        }

        _logger.UrlPreviewCacheMaintenanceCompleted(
            "clear_all",
            countBefore,
            deletedFiles,
            reclaimedBytes,
            Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
    }

    public async Task PruneCacheAsync(CancellationToken ct = default)
    {
        var sw = Stopwatch.GetTimestamp();
        var now = _timeProvider.GetUtcNow();
        var deletedRows = 0;
        var deletedFiles = 0;
        long reclaimedBytes = 0;

        // 1. Delete expired SQLite rows and their files
        var expiredAssets = await _repository.DeleteExpiredAsync(now, ct).ConfigureAwait(false);
        if (expiredAssets.Count > 0)
        {
            deletedRows += expiredAssets.Count;
            (deletedFiles, reclaimedBytes) = DeleteAssetFiles(expiredAssets);
        }

        // 2. Enforce disk space quota (AppSettings.UrlPreviewMaxCacheMB)
        var maxBytes = (long)Math.Clamp(_settingsProvider().UrlPreviewMaxCacheMB, 10, 500) * 1024L * 1024L;
        var currentBytes = ComputeCacheDirectoryBytes();
        var safetyIterations = 0;
        while (currentBytes > maxBytes && safetyIterations++ < 25)
        {
            ct.ThrowIfCancellationRequested();
            var evictedAssets = await _repository.EvictOldestAsync(20, ct).ConfigureAwait(false);
            if (evictedAssets.Count == 0)
            {
                break;
            }

            deletedRows += evictedAssets.Count;
            var (fCount, fBytes) = DeleteAssetFiles(evictedAssets);
            deletedFiles += fCount;
            reclaimedBytes += fBytes;
            currentBytes = ComputeCacheDirectoryBytes();
        }

        // 3. Sweep unreferenced orphan files & stale .tmp files (> 10 minutes old)
        if (Directory.Exists(_cacheDirectory))
        {
            var referenced = await _repository.GetReferencedAssetFileNamesAsync(ct).ConfigureAwait(false);
            var tmpCutoffUtc = now.UtcDateTime.AddMinutes(-10);

            foreach (var path in Directory.EnumerateFiles(_cacheDirectory, "*", SearchOption.TopDirectoryOnly))
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileName(path);
                var isStaleTmp = name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) &&
                                 File.GetLastWriteTimeUtc(path) < tmpCutoffUtc;
                var isOrphanPng = name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) &&
                                  !referenced.Contains(name);

                if (isStaleTmp || isOrphanPng)
                {
                    try
                    {
                        var len = new FileInfo(path).Length;
                        File.Delete(path);
                        deletedFiles++;
                        reclaimedBytes += len;
                    }
                    catch
                    {
                    }
                }
            }
        }

        // Evict expired items from L1 memory cache too
        lock (_lruGate)
        {
            var expiredKeys = _memMap
                .Where(kv => kv.Value.Value.Record.ExpiresAtUtc <= now)
                .Select(kv => kv.Key)
                .ToList();
            foreach (var k in expiredKeys)
            {
                if (_memMap.Remove(k, out var node))
                {
                    _memLru.Remove(node);
                }
            }
        }

        _logger.UrlPreviewCacheMaintenanceCompleted(
            "prune",
            deletedRows,
            deletedFiles,
            reclaimedBytes,
            Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
    }

    private SocketsHttpHandler CreateHardenedHandler()
    {
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            Credentials = null,
            PreAuthenticate = false,
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            ConnectTimeout = ConnectTimeout,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            MaxConnectionsPerServer = 4,
            ConnectCallback = ConnectValidatedSocketAsync
        };
    }

    internal async ValueTask<Stream> ConnectValidatedSocketAsync(
        SocketsHttpConnectionContext context,
        CancellationToken ct)
    {
        var host = context.DnsEndPoint.Host;
        var port = context.DnsEndPoint.Port;
        var blockPrivate = _enforceConnectIpCheck && _settingsProvider().UrlPreviewBlockPrivateNetworks;

        IPAddress[] addresses;
        if (IPAddress.TryParse(host, out var literal))
        {
            addresses = [literal];
        }
        else
        {
            addresses = await _dnsResolver(host, ct).ConfigureAwait(false);
        }

        if (addresses.Length == 0)
        {
            throw new HttpRequestException($"DNS resolution returned no addresses for host '{host}'.");
        }

        // Validate EVERY resolved IP address before opening any socket to prevent dual-record / DNS Rebinding attacks
        if (blockPrivate)
        {
            foreach (var ip in addresses)
            {
                if (!IpAddressSafetyValidator.ValidatePublicRoutable(ip, out var blockedReason))
                {
                    throw new SsrfBlockedException(blockedReason);
                }
            }
        }

        Exception? lastException = null;
        foreach (var ip in addresses)
        {
            var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true
            };
            try
            {
                // Connect directly to the already-validated IPAddress (zero TOCTOU DNS Rebinding!)
                await socket.ConnectAsync(ip, port, ct).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex)
            {
                socket.Dispose();
                lastException = ex;
            }
        }

        throw new HttpRequestException(
            $"Failed to connect to validated endpoints for '{host}'.",
            lastException);
    }

    private async Task PersistRecordSafeAsync(UrlPreviewRecord record)
    {
        PutMemory(record.UrlHash, record);
        try
        {
            await _repository.UpsertAsync(record, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private UrlPreviewRecord VerifyCachedAssetFilesExist(UrlPreviewRecord record)
    {
        var favOk = string.IsNullOrWhiteSpace(record.FaviconPath) || ResolveAssetFullPath(record.FaviconPath) is not null;
        var thumbOk = string.IsNullOrWhiteSpace(record.ThumbnailPath) || ResolveAssetFullPath(record.ThumbnailPath) is not null;
        if (favOk && thumbOk)
        {
            return record;
        }

        return record with
        {
            FaviconPath = favOk ? record.FaviconPath : null,
            ThumbnailPath = thumbOk ? record.ThumbnailPath : null
        };
    }

    private UrlPreviewRecord? TryGetMemoryByHash(string urlHash)
    {
        lock (_lruGate)
        {
            if (_memMap.TryGetValue(urlHash, out var node))
            {
                _memLru.Remove(node);
                _memLru.AddFirst(node);
                return node.Value.Record;
            }
        }

        return null;
    }

    private void PutMemory(string urlHash, UrlPreviewRecord record)
    {
        lock (_lruGate)
        {
            if (_memMap.TryGetValue(urlHash, out var existing))
            {
                _memLru.Remove(existing);
                var updated = new LinkedListNode<(string, UrlPreviewRecord)>((urlHash, record));
                _memLru.AddFirst(updated);
                _memMap[urlHash] = updated;
                return;
            }

            var node = new LinkedListNode<(string, UrlPreviewRecord)>((urlHash, record));
            _memLru.AddFirst(node);
            _memMap[urlHash] = node;

            while (_memMap.Count > MaxMemoryCacheEntries && _memLru.Last is not null)
            {
                var tail = _memLru.Last;
                _memLru.RemoveLast();
                _memMap.Remove(tail.Value.Key);
            }
        }
    }

    private long ComputeCacheDirectoryBytes()
    {
        if (!Directory.Exists(_cacheDirectory))
        {
            return 0;
        }

        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(_cacheDirectory, "*", SearchOption.TopDirectoryOnly))
            {
                try { total += new FileInfo(file).Length; } catch { }
            }
        }
        catch
        {
        }

        return total;
    }

    private (int DeletedFiles, long ReclaimedBytes) DeleteAssetFiles(IEnumerable<string> relativeFileNames)
    {
        var deleted = 0;
        long bytes = 0;
        foreach (var rel in relativeFileNames)
        {
            var full = ResolveAssetFullPath(rel);
            if (full is null) continue;
            try
            {
                var len = new FileInfo(full).Length;
                File.Delete(full);
                deleted++;
                bytes += len;
            }
            catch
            {
            }
        }

        return (deleted, bytes);
    }

    private static bool TryValidateLiteralIp(string host, out string blockedReason)
    {
        blockedReason = string.Empty;
        var bare = host.StartsWith('[') && host.EndsWith(']') ? host[1..^1] : host;
        if (IPAddress.TryParse(bare, out var ip))
        {
            if (!IpAddressSafetyValidator.ValidatePublicRoutable(ip, out blockedReason))
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<byte[]?> ReadBoundedBytesAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read <= 0)
            {
                break;
            }

            if (ms.Length + read > maxBytes)
            {
                return null;
            }

            ms.Write(buffer, 0, read);
        }

        return ms.ToArray();
    }

    private static bool IsRedirectStatus(HttpStatusCode code)
        => code is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static SsrfBlockedException? FindSsrfException(Exception ex)
    {
        for (var cur = ex; cur is not null; cur = cur.InnerException)
        {
            if (cur is SsrfBlockedException ssrf)
            {
                return ssrf;
            }
        }

        return null;
    }

    private static UrlPreviewRecord CreateBlockedRecord(
        string urlHash,
        string canonicalUrl,
        string host,
        string blockedReason,
        DateTimeOffset now)
        => new()
        {
            UrlHash = urlHash,
            CanonicalUrl = canonicalUrl,
            Host = host,
            Status = UrlPreviewStatus.BlockedByPolicy,
            ErrorCode = blockedReason,
            FetchedAtUtc = now,
            ExpiresAtUtc = now,
            LastAccessedAtUtc = now
        };

    private static UrlPreviewRecord CreateFailedRecord(
        ParsedUrlDetails details,
        string errorCode,
        int? httpStatusCode,
        DateTimeOffset now,
        string? finalUrl = null,
        string? contentType = null,
        long? contentLength = null)
        => new()
        {
            UrlHash = details.UrlHash,
            CanonicalUrl = details.CleanUrl,
            FinalUrl = finalUrl,
            Host = details.Host,
            Status = UrlPreviewStatus.Failed,
            HttpStatusCode = httpStatusCode,
            ContentType = contentType,
            ContentLength = contentLength,
            ErrorCode = errorCode,
            FetchedAtUtc = now,
            ExpiresAtUtc = now.Add(NegativeCacheDuration),
            LastAccessedAtUtc = now
        };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }

        _concurrencyGate.Dispose();
    }

    private sealed class SsrfBlockedException : Exception
    {
        public string BlockedReason { get; }

        public SsrfBlockedException(string blockedReason)
            : base($"SSRF guard blocked endpoint ({blockedReason}).")
        {
            BlockedReason = blockedReason;
        }
    }
}
