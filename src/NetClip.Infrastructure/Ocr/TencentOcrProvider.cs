using System.Diagnostics;
using System.Globalization;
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
/// Tencent Cloud OCR provider supporting GeneralBasicOCR and GeneralAccurateOCR (API v2018-11-19)
/// using pure .NET TC3-HMAC-SHA256 signing with zero external SDK dependencies.
/// </summary>
public sealed class TencentOcrProvider : IOcrProvider
{
    private const string Host = "ocr.tencentcloudapi.com";
    private const string EndpointUrl = "https://ocr.tencentcloudapi.com/";
    private const string ServiceName = "ocr";
    private const string ApiVersion = "2018-11-19";
    private const string ContentTypeHeaderValue = "application/json; charset=utf-8";

    // Tencent OCR Base64 payload limit is 7MB (~5MB raw bytes)
    private const int SafeMaxRawImageBytes = 4_800_000;

    private readonly HttpClient _httpClient;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<TencentOcrProvider> _logger;

    public TencentOcrProvider(
        HttpClient httpClient,
        TimeProvider? timeProvider = null,
        ILogger<TencentOcrProvider>? logger = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<TencentOcrProvider>.Instance;
    }

    public OcrProviderKind Kind => OcrProviderKind.TencentCloud;
    public string DisplayName => Loc.T(LKeys.Infra_Ocr_Tencent_DisplayName);

    public bool IsConfigured(AppSettings settings) =>
        OcrProviderMetadata.HasCompleteCredentials(settings, OcrProviderKind.TencentCloud);

    public async Task<OcrExtractionResult> RecognizeAsync(
        byte[] imageBytes,
        AppSettings settings,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var isAccurate = settings.TencentOcrEndpointMode == TencentOcrEndpointMode.GeneralAccurate;
        var action = isAccurate ? "GeneralAccurateOCR" : "GeneralBasicOCR";
        var providerLabel = isAccurate ? Loc.T(LKeys.Core_Ocr_FullTencentAccurate) : Loc.T(LKeys.Core_Ocr_FullTencentStandard);

        if (!IsConfigured(settings))
        {
            return new OcrExtractionResult(
                IsConfigured: false,
                Succeeded: false,
                ExtractedText: string.Empty,
                LineCount: 0,
                ProviderName: providerLabel,
                NoticeMessage: Loc.T(LKeys.Infra_Ocr_Tencent_MissingCredentials),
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
            var prepared = OcrImagePreprocessor.PrepareForCloudUpload(imageBytes, settings.OcrMaxImageDimension, SafeMaxRawImageBytes);
            if (prepared.WasModified)
            {
                _logger.OcrImagePreprocessed(imageBytes.Length, prepared.Bytes.Length, prepared.Width, prepared.Height, prepared.Format);
            }

            var payloadDict = new Dictionary<string, object>(2, StringComparer.Ordinal)
            {
                ["ImageBase64"] = Convert.ToBase64String(prepared.Bytes)
            };

            if (!isAccurate && !string.IsNullOrWhiteSpace(settings.TencentOcrLanguageType))
            {
                payloadDict["LanguageType"] = settings.TencentOcrLanguageType;
            }

            var payloadJson = JsonSerializer.Serialize(payloadDict);
            var utcNow = _timeProvider.GetUtcNow();
            var timestamp = utcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            var authorization = BuildTc3Authorization(
                settings.TencentOcrSecretId.Trim(),
                settings.TencentOcrSecretKey.Trim(),
                action,
                payloadJson,
                utcNow);

            using var req = new HttpRequestMessage(HttpMethod.Post, EndpointUrl)
            {
                Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
            };
            req.Headers.Host = Host;
            req.Headers.TryAddWithoutValidation("X-TC-Action", action);
            req.Headers.TryAddWithoutValidation("X-TC-Version", ApiVersion);
            req.Headers.TryAddWithoutValidation("X-TC-Region", string.IsNullOrWhiteSpace(settings.TencentOcrRegion)
                ? OcrProviderMetadata.DefaultTencentRegion
                : settings.TencentOcrRegion.Trim());
            req.Headers.TryAddWithoutValidation("X-TC-Timestamp", timestamp);
            req.Headers.TryAddWithoutValidation("Authorization", authorization);

            using var resp = await _httpClient.SendAsync(req, timeoutCts.Token).ConfigureAwait(false);
            var responseBody = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            var elapsed = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;

            using var doc = TryParseJson(responseBody);
            if (doc is null)
            {
                _logger.OcrRequestFailed(DisplayName, action, $"HTTP_{(int)resp.StatusCode}", (int)resp.StatusCode, elapsed);
                return new OcrExtractionResult(
                    true, false, string.Empty, 0, providerLabel,
                    Loc.F(LKeys.Infra_Ocr_Tencent_NonJsonResponse, (int)resp.StatusCode),
                    ErrorCode: $"HTTP_{(int)resp.StatusCode}",
                    ElapsedMs: elapsed);
            }

            if (doc.RootElement.TryGetProperty("Response", out var respObj) && respObj.ValueKind == JsonValueKind.Object)
            {
                if (respObj.TryGetProperty("Error", out var errObj) && errObj.ValueKind == JsonValueKind.Object)
                {
                    var code = errObj.TryGetProperty("Code", out var cProp) ? cProp.GetString() ?? "TENCENT_ERROR" : "TENCENT_ERROR";
                    var message = errObj.TryGetProperty("Message", out var mProp) ? mProp.GetString() ?? string.Empty : string.Empty;
                    _logger.OcrRequestFailed(DisplayName, action, code, (int)resp.StatusCode, elapsed);
                    return new OcrExtractionResult(
                        true, false, string.Empty, 0, providerLabel,
                        MapTencentErrorMessage(code, message),
                        ErrorCode: code,
                        ElapsedMs: elapsed);
                }

                var lines = new List<string>();
                if (respObj.TryGetProperty("TextDetections", out var detections) && detections.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in detections.EnumerateArray())
                    {
                        if (item.TryGetProperty("DetectedText", out var textProp) && textProp.ValueKind == JsonValueKind.String)
                        {
                            var line = textProp.GetString();
                            if (!string.IsNullOrEmpty(line))
                            {
                                lines.Add(line);
                            }
                        }
                    }
                }

                if (lines.Count == 0)
                {
                    _logger.OcrRequestCompleted(DisplayName, action, prepared.Bytes.Length, 0, 0, elapsed);
                    return new OcrExtractionResult(true, true, string.Empty, 0, providerLabel, Loc.T(LKeys.Infra_Ocr_NoTextDetected), ElapsedMs: elapsed);
                }

                var joined = string.Join(Environment.NewLine, lines);
                _logger.OcrRequestCompleted(DisplayName, action, prepared.Bytes.Length, lines.Count, joined.Length, elapsed);
                return new OcrExtractionResult(true, true, joined, lines.Count, providerLabel, ElapsedMs: elapsed);
            }

            _logger.OcrRequestFailed(DisplayName, action, $"HTTP_{(int)resp.StatusCode}", (int)resp.StatusCode, elapsed);
            return new OcrExtractionResult(
                true, false, string.Empty, 0, providerLabel,
                Loc.F(LKeys.Infra_Ocr_Tencent_MissingResponseNode, (int)resp.StatusCode),
                ErrorCode: $"HTTP_{(int)resp.StatusCode}",
                ElapsedMs: elapsed);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            var elapsed = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;
            _logger.OcrRequestTimedOut(timeoutSec, DisplayName, action, imageBytes.Length);
            return new OcrExtractionResult(
                true, false, string.Empty, 0, providerLabel,
                Loc.F(LKeys.Infra_Ocr_Tencent_Timeout, timeoutSec),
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
            _logger.OcrRequestFailed(DisplayName, action, "NETWORK_ERROR", (int?)ex.StatusCode, elapsed);
            return new OcrExtractionResult(
                true, false, string.Empty, 0, providerLabel,
                Loc.F(LKeys.Infra_Ocr_Tencent_ConnectFailed, ex.Message),
                ErrorCode: "NETWORK_ERROR",
                ElapsedMs: elapsed);
        }
        catch (Exception ex)
        {
            var elapsed = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;
            _logger.OcrRequestException(ex, DisplayName, action, elapsed);
            return new OcrExtractionResult(
                true, false, string.Empty, 0, providerLabel,
                Loc.F(LKeys.Infra_Ocr_Tencent_Exception, ex.Message),
                ErrorCode: "UNEXPECTED_ERROR",
                ElapsedMs: elapsed);
        }
    }

    internal static string BuildTc3Authorization(
        string secretId,
        string secretKey,
        string action,
        string payloadJson,
        DateTimeOffset utcNow)
    {
        var timestamp = utcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var date = utcNow.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var canonicalHeaders = $"content-type:{ContentTypeHeaderValue}\nhost:{Host}\nx-tc-action:{action.ToLowerInvariant()}\n";
        const string signedHeaders = "content-type;host;x-tc-action";
        var hashedPayload = Sha256LowerHex(Encoding.UTF8.GetBytes(payloadJson));

        var canonicalRequest = $"POST\n/\n\n{canonicalHeaders}\n{signedHeaders}\n{hashedPayload}";
        var credentialScope = $"{date}/{ServiceName}/tc3_request";
        var hashedCanonicalRequest = Sha256LowerHex(Encoding.UTF8.GetBytes(canonicalRequest));
        var stringToSign = $"TC3-HMAC-SHA256\n{timestamp}\n{credentialScope}\n{hashedCanonicalRequest}";

        var secretDate = HmacSha256(Encoding.UTF8.GetBytes("TC3" + secretKey), date);
        var secretService = HmacSha256(secretDate, ServiceName);
        var secretSigning = HmacSha256(secretService, "tc3_request");
        var signature = Convert.ToHexString(HmacSha256(secretSigning, stringToSign)).ToLowerInvariant();

        return $"TC3-HMAC-SHA256 Credential={secretId}/{credentialScope}, SignedHeaders={signedHeaders}, Signature={signature}";
    }

    private static string MapTencentErrorMessage(string code, string rawMsg)
    {
        if (code.StartsWith("AuthFailure.", StringComparison.OrdinalIgnoreCase))
        {
            return Loc.F(LKeys.Infra_Ocr_Tencent_ErrAuth, code);
        }

        if (code.StartsWith("ResourceInsufficient", StringComparison.OrdinalIgnoreCase) ||
            code.StartsWith("FailedOperation.ArrearsError", StringComparison.OrdinalIgnoreCase) ||
            code.StartsWith("FailedOperation.UnOpenError", StringComparison.OrdinalIgnoreCase))
        {
            return Loc.F(LKeys.Infra_Ocr_Tencent_ErrQuota, code);
        }

        if (code.StartsWith("RequestLimitExceeded", StringComparison.OrdinalIgnoreCase))
        {
            return Loc.F(LKeys.Infra_Ocr_Tencent_ErrRateLimit, code);
        }

        if (code.StartsWith("FailedOperation.ImageSizeTooLarge", StringComparison.OrdinalIgnoreCase))
        {
            return Loc.T(LKeys.Infra_Ocr_Tencent_ErrImageTooLarge);
        }

        return Loc.F(LKeys.Infra_Ocr_Tencent_ErrGeneric, code, string.IsNullOrWhiteSpace(rawMsg) ? Loc.T(LKeys.Infra_Ocr_UnknownError) : rawMsg);
    }

    private static string Sha256LowerHex(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static byte[] HmacSha256(byte[] key, string message)
    {
        using var hmac = new HMACSHA256(key);
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(message));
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
