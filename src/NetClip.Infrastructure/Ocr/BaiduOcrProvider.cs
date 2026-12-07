using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Infrastructure.Logging;

namespace NetClip.Infrastructure.Ocr;

/// <summary>
/// Baidu AI Cloud OCR provider supporting general_basic (Standard) and accurate_basic (High Precision)
/// via OAuth2 client_credentials token caching with zero external SDK dependencies.
/// </summary>
public sealed class BaiduOcrProvider : IOcrProvider
{
    private const string TokenEndpoint = "https://aip.baidubce.com/oauth/2.0/token";
    private const string GeneralBasicEndpoint = "https://aip.baidubce.com/rest/2.0/ocr/v1/general_basic";
    private const string AccurateBasicEndpoint = "https://aip.baidubce.com/rest/2.0/ocr/v1/accurate_basic";

    // Baidu requires Base64+UrlEncode payload <= 4MB (standard) / 8MB (accurate). Keeping raw bytes <= 2.6MB ensures safe headroom.
    private const int SafeMaxRawImageBytesStandard = 2_600_000;
    private const int SafeMaxRawImageBytesAccurate = 5_200_000;

    private readonly HttpClient _httpClient;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<BaiduOcrProvider> _logger;
    private readonly ConcurrentDictionary<string, CachedToken> _tokenCache = new(StringComparer.Ordinal);

    private sealed record CachedToken(string AccessToken, DateTimeOffset ExpiresAtUtc);

    public BaiduOcrProvider(
        HttpClient httpClient,
        TimeProvider? timeProvider = null,
        ILogger<BaiduOcrProvider>? logger = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<BaiduOcrProvider>.Instance;
    }

    public OcrProviderKind Kind => OcrProviderKind.BaiduCloud;
    public string DisplayName => Loc.T(LKeys.Infra_Ocr_Baidu_DisplayName);

    public bool IsConfigured(AppSettings settings) =>
        OcrProviderMetadata.HasCompleteCredentials(settings, OcrProviderKind.BaiduCloud);

    public async Task<OcrExtractionResult> RecognizeAsync(
        byte[] imageBytes,
        AppSettings settings,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var providerLabel = settings.BaiduOcrEndpointMode == BaiduOcrEndpointMode.AccurateBasic
            ? Loc.T(LKeys.Core_Ocr_FullBaiduAccurate)
            : Loc.T(LKeys.Core_Ocr_FullBaiduStandard);
        var modeName = settings.BaiduOcrEndpointMode.ToString();

        if (!IsConfigured(settings))
        {
            return new OcrExtractionResult(
                IsConfigured: false,
                Succeeded: false,
                ExtractedText: string.Empty,
                LineCount: 0,
                ProviderName: providerLabel,
                NoticeMessage: Loc.T(LKeys.Infra_Ocr_Baidu_MissingCredentials),
                ErrorCode: "CREDENTIALS_MISSING");
        }

        if (imageBytes is null || imageBytes.Length == 0)
        {
            return new OcrExtractionResult(
                IsConfigured: true,
                Succeeded: false,
                ExtractedText: string.Empty,
                LineCount: 0,
                ProviderName: providerLabel,
                NoticeMessage: Loc.T(LKeys.Infra_Ocr_EmptyImage),
                ErrorCode: "EMPTY_IMAGE");
        }

        var sw = Stopwatch.GetTimestamp();
        var timeoutSec = Math.Clamp(settings.OcrRequestTimeoutSeconds, AppSettings.MinOcrRequestTimeoutSeconds, AppSettings.MaxOcrRequestTimeoutSeconds);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));

        try
        {
            var maxRawBytes = settings.BaiduOcrEndpointMode == BaiduOcrEndpointMode.AccurateBasic
                ? SafeMaxRawImageBytesAccurate
                : SafeMaxRawImageBytesStandard;
            var prepared = OcrImagePreprocessor.PrepareForCloudUpload(imageBytes, settings.OcrMaxImageDimension, maxRawBytes);
            if (prepared.WasModified)
            {
                _logger.OcrImagePreprocessed(imageBytes.Length, prepared.Bytes.Length, prepared.Width, prepared.Height, prepared.Format);
            }

            var credentialKey = ComputeCredentialFingerprint(settings.BaiduOcrApiKey, settings.BaiduOcrSecretKey);
            var (tokenOk, accessToken, tokenErrorCode, tokenErrorMsg) = await GetAccessTokenAsync(
                settings.BaiduOcrApiKey,
                settings.BaiduOcrSecretKey,
                credentialKey,
                forceRefresh: false,
                timeoutCts.Token).ConfigureAwait(false);

            if (!tokenOk || string.IsNullOrEmpty(accessToken))
            {
                var elapsed = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;
                _logger.OcrRequestFailed(DisplayName, modeName, tokenErrorCode ?? "TOKEN_ERROR", null, elapsed);
                return new OcrExtractionResult(
                    IsConfigured: true,
                    Succeeded: false,
                    ExtractedText: string.Empty,
                    LineCount: 0,
                    ProviderName: providerLabel,
                    NoticeMessage: tokenErrorMsg ?? Loc.T(LKeys.Infra_Ocr_Baidu_TokenFailedDefault),
                    ErrorCode: tokenErrorCode ?? "TOKEN_ERROR",
                    ElapsedMs: elapsed);
            }

            var result = await ExecuteOcrCallAsync(prepared.Bytes, settings, accessToken, providerLabel, timeoutCts.Token).ConfigureAwait(false);

            // Auto-refresh expired/invalid access_token (error codes 110 / 111) once transparently
            if (!result.Succeeded && result.ErrorCode is "110" or "111")
            {
                _tokenCache.TryRemove(credentialKey, out _);
                var refreshed = await GetAccessTokenAsync(
                    settings.BaiduOcrApiKey,
                    settings.BaiduOcrSecretKey,
                    credentialKey,
                    forceRefresh: true,
                    timeoutCts.Token).ConfigureAwait(false);
                if (refreshed.Succeeded && !string.IsNullOrEmpty(refreshed.AccessToken))
                {
                    result = await ExecuteOcrCallAsync(prepared.Bytes, settings, refreshed.AccessToken, providerLabel, timeoutCts.Token).ConfigureAwait(false);
                }
                else
                {
                    result = new OcrExtractionResult(
                        IsConfigured: true,
                        Succeeded: false,
                        ExtractedText: string.Empty,
                        LineCount: 0,
                        ProviderName: providerLabel,
                        NoticeMessage: refreshed.ErrorMessage ?? Loc.T(LKeys.Infra_Ocr_Baidu_TokenFailedDefault),
                        ErrorCode: refreshed.ErrorCode ?? "TOKEN_ERROR");
                }
            }

            var totalMs = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;
            if (result.Succeeded)
            {
                _logger.OcrRequestCompleted(DisplayName, modeName, prepared.Bytes.Length, result.LineCount, result.ExtractedText.Length, totalMs);
            }
            else
            {
                _logger.OcrRequestFailed(DisplayName, modeName, result.ErrorCode ?? "BAIDU_OCR_ERROR", null, totalMs);
            }

            return result with { ElapsedMs = totalMs };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            var elapsed = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;
            _logger.OcrRequestTimedOut(timeoutSec, DisplayName, modeName, imageBytes.Length);
            return new OcrExtractionResult(
                IsConfigured: true,
                Succeeded: false,
                ExtractedText: string.Empty,
                LineCount: 0,
                ProviderName: providerLabel,
                NoticeMessage: Loc.F(LKeys.Infra_Ocr_Baidu_Timeout, timeoutSec),
                ErrorCode: "TIMEOUT",
                ElapsedMs: elapsed);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HttpRequestException ex)
        {
            var elapsed = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;
            _logger.OcrRequestFailed(DisplayName, modeName, "NETWORK_ERROR", (int?)ex.StatusCode, elapsed);
            return new OcrExtractionResult(
                IsConfigured: true,
                Succeeded: false,
                ExtractedText: string.Empty,
                LineCount: 0,
                ProviderName: providerLabel,
                NoticeMessage: Loc.F(LKeys.Infra_Ocr_Baidu_ConnectFailed, ex.Message),
                ErrorCode: "NETWORK_ERROR",
                ElapsedMs: elapsed);
        }
        catch (Exception ex)
        {
            var elapsed = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;
            _logger.OcrRequestException(ex, DisplayName, modeName, elapsed);
            return new OcrExtractionResult(
                IsConfigured: true,
                Succeeded: false,
                ExtractedText: string.Empty,
                LineCount: 0,
                ProviderName: providerLabel,
                NoticeMessage: Loc.F(LKeys.Infra_Ocr_Baidu_Exception, ex.Message),
                ErrorCode: "UNEXPECTED_ERROR",
                ElapsedMs: elapsed);
        }
    }

    private async Task<(bool Succeeded, string? AccessToken, string? ErrorCode, string? ErrorMessage)> GetAccessTokenAsync(
        string apiKey,
        string secretKey,
        string credentialKey,
        bool forceRefresh,
        CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow();
        if (!forceRefresh &&
            _tokenCache.TryGetValue(credentialKey, out var cached) &&
            cached.ExpiresAtUtc > now.AddMinutes(5))
        {
            return (true, cached.AccessToken, null, null);
        }

        // Send client_id & client_secret in POST form body rather than URL query parameters
        var formBody = BuildFormEncodedPayload(
        [
            ("grant_type", "client_credentials"),
            ("client_id", apiKey.Trim()),
            ("client_secret", secretKey.Trim())
        ]);

        using var req = new HttpRequestMessage(HttpMethod.Post, TokenEndpoint)
        {
            Content = new StringContent(formBody, Encoding.UTF8, "application/x-www-form-urlencoded")
        };
        using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        using var doc = TryParseJson(body);
        if (doc is null)
        {
            return (false, null, $"HTTP_{(int)resp.StatusCode}", Loc.F(LKeys.Infra_Ocr_Baidu_OAuthUnparseable, (int)resp.StatusCode));
        }

        var root = doc.RootElement;
        if (root.TryGetProperty("access_token", out var tokenProp) &&
            tokenProp.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(tokenProp.GetString()))
        {
            var token = tokenProp.GetString()!;
            var expiresIn = root.TryGetProperty("expires_in", out var expProp) && expProp.TryGetInt64(out var sec) && sec > 60
                ? sec
                : 2592000L;
            _tokenCache[credentialKey] = new CachedToken(token, now.AddSeconds(expiresIn));
            return (true, token, null, null);
        }

        var errCode = root.TryGetProperty("error", out var eProp) ? eProp.GetString() : $"HTTP_{(int)resp.StatusCode}";
        var errDesc = root.TryGetProperty("error_description", out var dProp) ? dProp.GetString() : string.Empty;
        var friendly = errCode switch
        {
            "invalid_client" => Loc.T(LKeys.Infra_Ocr_Baidu_AuthInvalidClient),
            _ => Loc.F(LKeys.Infra_Ocr_Baidu_AuthGeneric, errCode, string.IsNullOrWhiteSpace(errDesc) ? Loc.T(LKeys.Infra_Ocr_Baidu_CheckCredsAndNetwork) : errDesc)
        };
        return (false, null, errCode, friendly);
    }

    private async Task<OcrExtractionResult> ExecuteOcrCallAsync(
        byte[] imageBytes,
        AppSettings settings,
        string accessToken,
        string providerLabel,
        CancellationToken ct)
    {
        var baseUrl = settings.BaiduOcrEndpointMode == BaiduOcrEndpointMode.AccurateBasic
            ? AccurateBasicEndpoint
            : GeneralBasicEndpoint;
        var requestUri = $"{baseUrl}?access_token={Uri.EscapeDataString(accessToken)}";

        var pairs = new List<(string Key, string Value)>(4)
        {
            ("image", Convert.ToBase64String(imageBytes)),
            ("detect_direction", settings.BaiduOcrDetectDirection ? "true" : "false")
        };

        var lang = settings.BaiduOcrLanguageType;
        if (string.Equals(lang, "auto_detect", StringComparison.OrdinalIgnoreCase))
        {
            if (settings.BaiduOcrEndpointMode == BaiduOcrEndpointMode.AccurateBasic)
            {
                pairs.Add(("language_type", "auto_detect"));
            }
            else
            {
                pairs.Add(("language_type", "CHN_ENG"));
                pairs.Add(("detect_language", "true"));
            }
        }
        else if (!string.IsNullOrWhiteSpace(lang))
        {
            pairs.Add(("language_type", lang));
        }

        var encodedBody = BuildFormEncodedPayload(pairs);
        using var req = new HttpRequestMessage(HttpMethod.Post, requestUri)
        {
            Content = new StringContent(encodedBody, Encoding.UTF8, "application/x-www-form-urlencoded")
        };

        using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
        var jsonText = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        using var doc = TryParseJson(jsonText);
        if (doc is null)
        {
            return new OcrExtractionResult(
                true, false, string.Empty, 0, providerLabel,
                Loc.F(LKeys.Infra_Ocr_Baidu_NonJsonResponse, (int)resp.StatusCode),
                ErrorCode: $"HTTP_{(int)resp.StatusCode}");
        }

        var root = doc.RootElement;
        if (root.TryGetProperty("error_code", out var errCodeProp))
        {
            var codeStr = errCodeProp.ValueKind == JsonValueKind.Number
                ? errCodeProp.GetInt32().ToString()
                : (errCodeProp.GetString() ?? "UNKNOWN");
            var errMsg = root.TryGetProperty("error_msg", out var msgProp) ? msgProp.GetString() ?? string.Empty : string.Empty;
            return new OcrExtractionResult(
                true, false, string.Empty, 0, providerLabel,
                MapBaiduErrorMessage(codeStr, errMsg),
                ErrorCode: codeStr);
        }

        if (!resp.IsSuccessStatusCode)
        {
            return new OcrExtractionResult(
                true, false, string.Empty, 0, providerLabel,
                Loc.F(LKeys.Infra_Ocr_Baidu_HttpFailed, (int)resp.StatusCode),
                ErrorCode: $"HTTP_{(int)resp.StatusCode}");
        }

        var lines = new List<string>();
        if (root.TryGetProperty("words_result", out var wordsArr) && wordsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in wordsArr.EnumerateArray())
            {
                if (item.TryGetProperty("words", out var wProp) && wProp.ValueKind == JsonValueKind.String)
                {
                    var line = wProp.GetString();
                    if (!string.IsNullOrEmpty(line))
                    {
                        lines.Add(line);
                    }
                }
            }
        }

        if (lines.Count == 0)
        {
            return new OcrExtractionResult(true, true, string.Empty, 0, providerLabel, Loc.T(LKeys.Infra_Ocr_NoTextDetected));
        }

        return new OcrExtractionResult(true, true, string.Join(Environment.NewLine, lines), lines.Count, providerLabel);
    }

    private static string MapBaiduErrorMessage(string code, string rawMsg) => code switch
    {
        "4" or "6" => Loc.F(LKeys.Infra_Ocr_Baidu_ErrNoPermission, code),
        "17" => Loc.T(LKeys.Infra_Ocr_Baidu_ErrDailyLimit),
        "18" => Loc.T(LKeys.Infra_Ocr_Baidu_ErrQpsLimit),
        "19" => Loc.T(LKeys.Infra_Ocr_Baidu_ErrTotalLimit),
        "110" or "111" => Loc.F(LKeys.Infra_Ocr_Baidu_ErrTokenExpired, code),
        "216201" or "216202" => Loc.F(LKeys.Infra_Ocr_Baidu_ErrImageRejected, code),
        _ => Loc.F(LKeys.Infra_Ocr_Baidu_ErrGeneric, code, string.IsNullOrWhiteSpace(rawMsg) ? Loc.T(LKeys.Infra_Ocr_UnknownError) : rawMsg)
    };

    /// <summary>
    /// Chunked URL-encoding avoids Uri.EscapeDataString single-call length limits on large Base64 payloads.
    /// </summary>
    internal static string BuildFormEncodedPayload(IReadOnlyList<(string Key, string Value)> pairs)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < pairs.Count; i++)
        {
            if (i > 0) sb.Append('&');
            AppendEscaped(sb, pairs[i].Key);
            sb.Append('=');
            AppendEscaped(sb, pairs[i].Value);
        }

        return sb.ToString();
    }

    private static void AppendEscaped(StringBuilder sb, string value)
    {
        if (string.IsNullOrEmpty(value)) return;
        const int chunkSize = 32768;
        if (value.Length <= chunkSize)
        {
            sb.Append(Uri.EscapeDataString(value));
            return;
        }

        for (var offset = 0; offset < value.Length; offset += chunkSize)
        {
            var len = Math.Min(chunkSize, value.Length - offset);
            sb.Append(Uri.EscapeDataString(value.Substring(offset, len)));
        }
    }

    private static string ComputeCredentialFingerprint(string apiKey, string secretKey)
    {
        var bytes = Encoding.UTF8.GetBytes($"{apiKey.Trim()}\0{secretKey.Trim()}");
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private static JsonDocument? TryParseJson(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
