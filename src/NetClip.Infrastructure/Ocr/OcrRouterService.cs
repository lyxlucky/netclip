using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Logging;

namespace NetClip.Infrastructure.Ocr;

/// <summary>
/// Routes OCR recognition requests to the globally configured provider (Windows Offline, Baidu, Tencent, or Aliyun),
/// maintains a bounded session result cache to prevent duplicate cloud API billing on repeated clicks,
/// and executes end-to-end draft credential connection tests.
/// Errors from cloud providers are surfaced directly without falling back to offline OCR.
/// </summary>
public sealed class OcrRouterService : IOcrManagerService
{
    private const int MaxCacheEntries = 128;

    private readonly Func<AppSettings> _settingsAccessor;
    private readonly IOcrService _localOfflineOcr;
    private readonly IReadOnlyDictionary<OcrProviderKind, IOcrProvider> _cloudProviders;
    private readonly ILogger<OcrRouterService> _logger;

    private readonly object _cacheLock = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, OcrExtractionResult Result)>> _cacheMap = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Key, OcrExtractionResult Result)> _cacheLru = new();

    public OcrRouterService(
        Func<AppSettings> settingsAccessor,
        IOcrService localOfflineOcr,
        IEnumerable<IOcrProvider> cloudProviders,
        ILogger<OcrRouterService>? logger = null)
    {
        _settingsAccessor = settingsAccessor ?? throw new ArgumentNullException(nameof(settingsAccessor));
        _localOfflineOcr = localOfflineOcr ?? PluggablePlaceholderOcrService.Instance;
        _cloudProviders = (cloudProviders ?? Array.Empty<IOcrProvider>())
            .GroupBy(p => p.Kind)
            .ToDictionary(g => g.Key, g => g.Last());
        _logger = logger ?? NullLogger<OcrRouterService>.Instance;
    }

    public OcrProviderKind ActiveProviderKind => _settingsAccessor().OcrProvider;

    public string ActiveProviderShortName => OcrProviderMetadata.GetShortName(_settingsAccessor());

    public string ProviderName => OcrProviderMetadata.GetDisplayName(_settingsAccessor());

    public bool IsConfigured
    {
        get
        {
            var settings = _settingsAccessor();
            if (settings.OcrProvider == OcrProviderKind.WindowsOffline)
            {
                return _localOfflineOcr.IsConfigured;
            }

            return _cloudProviders.TryGetValue(settings.OcrProvider, out var provider) &&
                   provider.IsConfigured(settings);
        }
    }

    public int CachedResultCount
    {
        get
        {
            lock (_cacheLock)
            {
                return _cacheMap.Count;
            }
        }
    }

    public Task<OcrExtractionResult> RecognizeAsync(byte[] imageBytes, CancellationToken ct = default) =>
        RecognizeAsync(imageBytes, imageCacheKey: null, bypassCache: false, ct);

    public async Task<OcrExtractionResult> RecognizeAsync(
        byte[] imageBytes,
        string? imageCacheKey = null,
        bool bypassCache = false,
        CancellationToken ct = default)
    {
        var settings = AppSettingsSanitizer.Sanitize(_settingsAccessor());
        if (imageBytes is null || imageBytes.Length == 0)
        {
            return new OcrExtractionResult(
                IsConfigured: IsConfigured,
                Succeeded: false,
                ExtractedText: string.Empty,
                LineCount: 0,
                ProviderName: OcrProviderMetadata.GetDisplayName(settings),
                NoticeMessage: Loc.T(LKeys.Infra_Ocr_EmptyImage),
                ErrorCode: "EMPTY_IMAGE");
        }

        var cacheKey = BuildCacheKey(imageBytes, imageCacheKey, settings);
        if (!bypassCache && TryGetFromCache(cacheKey, out var cached))
        {
            _logger.OcrCacheHit(cached.ProviderName, imageBytes.Length, cached.LineCount);
            return cached with { FromCache = true };
        }

        var result = await RecognizeWithSettingsCoreAsync(imageBytes, settings, ct).ConfigureAwait(false);
        if (result.Succeeded)
        {
            PutInCache(cacheKey, result with { FromCache = false });
        }

        return result;
    }

    public async Task<OcrConnectionTestResult> TestConnectionAsync(AppSettings draftSettings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draftSettings);
        var sanitized = AppSettingsSanitizer.Sanitize(draftSettings);
        var providerDisplay = OcrProviderMetadata.GetDisplayName(sanitized);
        var sw = Stopwatch.GetTimestamp();

        try
        {
            var samplePng = OcrImagePreprocessor.CreateConnectionTestImagePng();
            var result = await RecognizeWithSettingsCoreAsync(samplePng, sanitized, ct).ConfigureAwait(false);
            var elapsed = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;

            if (result.IsConfigured && result.Succeeded)
            {
                var sample = string.IsNullOrWhiteSpace(result.ExtractedText)
                    ? null
                    : result.ExtractedText.Replace("\r\n", " ").Replace("\n", " ").Trim();
                var msg = sample is not null
                    ? Loc.F(LKeys.Infra_Ocr_TestSuccessWithSample, elapsed, sample)
                    : Loc.F(LKeys.Infra_Ocr_TestSuccess, elapsed);
                _logger.OcrConnectionTestCompleted(providerDisplay, true, "OK", elapsed);
                return new OcrConnectionTestResult(true, providerDisplay, elapsed, msg, sample);
            }

            var errCode = result.ErrorCode ?? (result.IsConfigured ? "OCR_FAILED" : "NOT_CONFIGURED");
            var failMsg = string.IsNullOrWhiteSpace(result.NoticeMessage)
                ? Loc.T(LKeys.Infra_Ocr_TestFailedDefault)
                : result.NoticeMessage;
            _logger.OcrConnectionTestCompleted(providerDisplay, false, errCode, elapsed);
            return new OcrConnectionTestResult(false, providerDisplay, elapsed, failMsg, ErrorCode: errCode);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var elapsed = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;
            _logger.OcrConnectionTestCompleted(providerDisplay, false, "EXCEPTION", elapsed);
            return new OcrConnectionTestResult(false, providerDisplay, elapsed, Loc.F(LKeys.Infra_Ocr_TestException, ex.Message), ErrorCode: "EXCEPTION");
        }
    }

    public void ClearCache()
    {
        lock (_cacheLock)
        {
            _cacheMap.Clear();
            _cacheLru.Clear();
        }
    }

    private Task<OcrExtractionResult> RecognizeWithSettingsCoreAsync(
        byte[] imageBytes,
        AppSettings settings,
        CancellationToken ct)
    {
        if (settings.OcrProvider == OcrProviderKind.WindowsOffline)
        {
            return _localOfflineOcr.RecognizeAsync(imageBytes, ct);
        }

        if (_cloudProviders.TryGetValue(settings.OcrProvider, out var provider))
        {
            return provider.RecognizeAsync(imageBytes, settings, ct);
        }

        return Task.FromResult(new OcrExtractionResult(
            IsConfigured: false,
            Succeeded: false,
            ExtractedText: string.Empty,
            LineCount: 0,
            ProviderName: OcrProviderMetadata.GetDisplayName(settings),
            NoticeMessage: Loc.F(LKeys.Infra_Ocr_ProviderNotRegistered, settings.OcrProvider),
            ErrorCode: "PROVIDER_NOT_REGISTERED"));
    }

    private static string BuildCacheKey(byte[] imageBytes, string? explicitImageKey, AppSettings settings)
    {
        var imagePart = !string.IsNullOrWhiteSpace(explicitImageKey)
            ? explicitImageKey.Trim()
            : Convert.ToHexString(SHA256.HashData(imageBytes));

        var configPart = settings.OcrProvider switch
        {
            OcrProviderKind.BaiduCloud =>
                $"baidu|{settings.BaiduOcrEndpointMode}|{settings.BaiduOcrLanguageType}|{settings.BaiduOcrDetectDirection}|{settings.OcrMaxImageDimension}",
            OcrProviderKind.TencentCloud =>
                $"tencent|{settings.TencentOcrEndpointMode}|{settings.TencentOcrRegion}|{settings.TencentOcrLanguageType}|{settings.OcrMaxImageDimension}",
            OcrProviderKind.AliyunCloud =>
                $"aliyun|{settings.AliyunOcrEndpointMode}|{settings.AliyunOcrEndpoint}|{settings.OcrMaxImageDimension}",
            _ => "windows_offline"
        };

        return $"{configPart}::{imagePart}";
    }

    private bool TryGetFromCache(string key, out OcrExtractionResult result)
    {
        lock (_cacheLock)
        {
            if (_cacheMap.TryGetValue(key, out var node))
            {
                _cacheLru.Remove(node);
                _cacheLru.AddFirst(node);
                result = node.Value.Result;
                return true;
            }
        }

        result = null!;
        return false;
    }

    private void PutInCache(string key, OcrExtractionResult result)
    {
        lock (_cacheLock)
        {
            if (_cacheMap.TryGetValue(key, out var existing))
            {
                _cacheLru.Remove(existing);
                _cacheMap.Remove(key);
            }

            var node = _cacheLru.AddFirst((key, result));
            _cacheMap[key] = node;

            while (_cacheLru.Count > MaxCacheEntries && _cacheLru.Last is { } oldest)
            {
                _cacheLru.RemoveLast();
                _cacheMap.Remove(oldest.Value.Key);
            }
        }
    }
}
