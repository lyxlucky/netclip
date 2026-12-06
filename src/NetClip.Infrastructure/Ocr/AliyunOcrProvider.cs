using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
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
/// Alibaba Cloud OCR provider supporting RecognizeGeneral and RecognizeAllText (API v2021-07-07)
/// using pure .NET ACS3-HMAC-SHA256 V3 signing and direct binary octet-stream upload.
/// </summary>
public sealed class AliyunOcrProvider : IOcrProvider
{
    private const string ApiVersion = "2021-07-07";

    // Aliyun OCR binary image body limit is 10MB; keeping 6MB ensures snappy upload and ample safety margin
    private const int SafeMaxRawImageBytes = 6_000_000;

    private readonly HttpClient _httpClient;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AliyunOcrProvider> _logger;

    public AliyunOcrProvider(
        HttpClient httpClient,
        TimeProvider? timeProvider = null,
        ILogger<AliyunOcrProvider>? logger = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<AliyunOcrProvider>.Instance;
    }

    public OcrProviderKind Kind => OcrProviderKind.AliyunCloud;
    public string DisplayName => Loc.T(LKeys.Infra_Ocr_Aliyun_DisplayName);

    public bool IsConfigured(AppSettings settings) =>
        OcrProviderMetadata.HasCompleteCredentials(settings, OcrProviderKind.AliyunCloud);

    public async Task<OcrExtractionResult> RecognizeAsync(
        byte[] imageBytes,
        AppSettings settings,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var isAllText = settings.AliyunOcrEndpointMode == AliyunOcrEndpointMode.RecognizeAllText;
        var action = isAllText ? "RecognizeAllText" : "RecognizeGeneral";
        var providerLabel = isAllText ? Loc.T(LKeys.Core_Ocr_FullAliyunAccurate) : Loc.T(LKeys.Core_Ocr_FullAliyunGeneral);

        if (!IsConfigured(settings))
        {
            return new OcrExtractionResult(
                IsConfigured: false,
                Succeeded: false,
                ExtractedText: string.Empty,
                LineCount: 0,
                ProviderName: providerLabel,
                NoticeMessage: Loc.T(LKeys.Infra_Ocr_Aliyun_MissingCredentials),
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

            var host = string.IsNullOrWhiteSpace(settings.AliyunOcrEndpoint)
                ? OcrProviderMetadata.DefaultAliyunEndpoint
                : settings.AliyunOcrEndpoint.Trim().ToLowerInvariant();
            var canonicalQuery = isAllText ? "Type=General" : string.Empty;
            var requestUrl = string.IsNullOrEmpty(canonicalQuery)
                ? $"https://{host}/"
                : $"https://{host}/?{canonicalQuery}";

            var utcNow = _timeProvider.GetUtcNow();
            var acsDate = utcNow.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            var nonce = Guid.NewGuid().ToString("N");
            var contentSha256 = Sha256LowerHex(prepared.Bytes);
            var authorization = BuildAcs3Authorization(
                settings.AliyunOcrAccessKeyId.Trim(),
                settings.AliyunOcrAccessKeySecret.Trim(),
                host,
                action,
                canonicalQuery,
                acsDate,
                nonce,
                contentSha256);

            var binaryContent = new ByteArrayContent(prepared.Bytes);
            binaryContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

            using var req = new HttpRequestMessage(HttpMethod.Post, requestUrl)
            {
                Content = binaryContent
            };
            req.Headers.Host = host;
            req.Headers.TryAddWithoutValidation("x-acs-action", action);
            req.Headers.TryAddWithoutValidation("x-acs-version", ApiVersion);
            req.Headers.TryAddWithoutValidation("x-acs-date", acsDate);
            req.Headers.TryAddWithoutValidation("x-acs-signature-nonce", nonce);
            req.Headers.TryAddWithoutValidation("x-acs-content-sha256", contentSha256);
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
                    Loc.F(LKeys.Infra_Ocr_Aliyun_NonJsonResponse, (int)resp.StatusCode),
                    ErrorCode: $"HTTP_{(int)resp.StatusCode}",
                    ElapsedMs: elapsed);
            }

            var root = doc.RootElement;
            if (root.TryGetProperty("Code", out var codeProp) &&
                codeProp.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(codeProp.GetString()) &&
                !string.Equals(codeProp.GetString(), "200", StringComparison.Ordinal))
            {
                var errCode = codeProp.GetString()!;
                var errMsg = root.TryGetProperty("Message", out var msgProp) ? msgProp.GetString() ?? string.Empty : string.Empty;
                _logger.OcrRequestFailed(DisplayName, action, errCode, (int)resp.StatusCode, elapsed);
                return new OcrExtractionResult(
                    true, false, string.Empty, 0, providerLabel,
                    MapAliyunErrorMessage(errCode, errMsg),
                    ErrorCode: errCode,
                    ElapsedMs: elapsed);
            }

            if (!resp.IsSuccessStatusCode)
            {
                _logger.OcrRequestFailed(DisplayName, action, $"HTTP_{(int)resp.StatusCode}", (int)resp.StatusCode, elapsed);
                return new OcrExtractionResult(
                    true, false, string.Empty, 0, providerLabel,
                    Loc.F(LKeys.Infra_Ocr_Aliyun_HttpFailed, (int)resp.StatusCode),
                    ErrorCode: $"HTTP_{(int)resp.StatusCode}",
                    ElapsedMs: elapsed);
            }

            var lines = ExtractAliyunLines(root);
            if (lines.Count == 0)
            {
                _logger.OcrRequestCompleted(DisplayName, action, prepared.Bytes.Length, 0, 0, elapsed);
                return new OcrExtractionResult(true, true, string.Empty, 0, providerLabel, Loc.T(LKeys.Infra_Ocr_NoTextDetected), ElapsedMs: elapsed);
            }

            var joined = string.Join(Environment.NewLine, lines);
            _logger.OcrRequestCompleted(DisplayName, action, prepared.Bytes.Length, lines.Count, joined.Length, elapsed);
            return new OcrExtractionResult(true, true, joined, lines.Count, providerLabel, ElapsedMs: elapsed);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            var elapsed = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;
            _logger.OcrRequestTimedOut(timeoutSec, DisplayName, action, imageBytes.Length);
            return new OcrExtractionResult(
                true, false, string.Empty, 0, providerLabel,
                Loc.F(LKeys.Infra_Ocr_Aliyun_Timeout, timeoutSec),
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
                Loc.F(LKeys.Infra_Ocr_Aliyun_ConnectFailed, ex.Message),
                ErrorCode: "NETWORK_ERROR",
                ElapsedMs: elapsed);
        }
        catch (Exception ex)
        {
            var elapsed = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;
            _logger.OcrRequestException(ex, DisplayName, action, elapsed);
            return new OcrExtractionResult(
                true, false, string.Empty, 0, providerLabel,
                Loc.F(LKeys.Infra_Ocr_Aliyun_Exception, ex.Message),
                ErrorCode: "UNEXPECTED_ERROR",
                ElapsedMs: elapsed);
        }
    }

    internal static string BuildAcs3Authorization(
        string accessKeyId,
        string accessKeySecret,
        string host,
        string action,
        string canonicalQueryString,
        string acsDate,
        string nonce,
        string contentSha256)
    {
        var canonicalHeaders =
            $"host:{host}\n" +
            $"x-acs-action:{action}\n" +
            $"x-acs-content-sha256:{contentSha256}\n" +
            $"x-acs-date:{acsDate}\n" +
            $"x-acs-signature-nonce:{nonce}\n" +
            $"x-acs-version:{ApiVersion}\n";

        const string signedHeaders =
            "host;x-acs-action;x-acs-content-sha256;x-acs-date;x-acs-signature-nonce;x-acs-version";

        var canonicalRequest =
            $"POST\n/\n{canonicalQueryString}\n{canonicalHeaders}\n{signedHeaders}\n{contentSha256}";

        var stringToSign = $"ACS3-HMAC-SHA256\n{Sha256LowerHex(Encoding.UTF8.GetBytes(canonicalRequest))}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(accessKeySecret));
        var signature = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(stringToSign))).ToLowerInvariant();

        return $"ACS3-HMAC-SHA256 Credential={accessKeyId},SignedHeaders={signedHeaders},Signature={signature}";
    }

    internal static List<string> ExtractAliyunLines(JsonElement root)
    {
        var lines = new List<string>();
        if (!TryGetPropertyIgnoreCase(root, "Data", out var dataProp))
        {
            return lines;
        }

        if (dataProp.ValueKind == JsonValueKind.String)
        {
            var innerJson = dataProp.GetString();
            if (string.IsNullOrWhiteSpace(innerJson)) return lines;
            using var innerDoc = TryParseJson(innerJson);
            if (innerDoc is not null)
            {
                ExtractFromDataObject(innerDoc.RootElement, lines);
            }

            return lines;
        }

        if (dataProp.ValueKind == JsonValueKind.Object)
        {
            ExtractFromDataObject(dataProp, lines);
        }

        return lines;
    }

    private static void ExtractFromDataObject(JsonElement dataObj, List<string> lines)
    {
        // 1. RecognizeGeneral: prism_wordsInfo[*].word
        if (TryGetPropertyIgnoreCase(dataObj, "prism_wordsInfo", out var prismWords) &&
            prismWords.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in prismWords.EnumerateArray())
            {
                if (TryGetPropertyIgnoreCase(item, "word", out var wProp) && wProp.ValueKind == JsonValueKind.String)
                {
                    var text = wProp.GetString();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        lines.Add(text);
                    }
                }
            }

            if (lines.Count > 0) return;
        }

        // 2. RecognizeAllText: SubImages[*].BlockInfo.BlockDetails[*].BlockContent
        if (TryGetPropertyIgnoreCase(dataObj, "SubImages", out var subImages) &&
            subImages.ValueKind == JsonValueKind.Array)
        {
            foreach (var sub in subImages.EnumerateArray())
            {
                if (TryGetPropertyIgnoreCase(sub, "BlockInfo", out var blockInfo) &&
                    blockInfo.ValueKind == JsonValueKind.Object &&
                    TryGetPropertyIgnoreCase(blockInfo, "BlockDetails", out var details) &&
                    details.ValueKind == JsonValueKind.Array)
                {
                    foreach (var detail in details.EnumerateArray())
                    {
                        if (TryGetPropertyIgnoreCase(detail, "BlockContent", out var bcProp) &&
                            bcProp.ValueKind == JsonValueKind.String)
                        {
                            var text = bcProp.GetString();
                            if (!string.IsNullOrWhiteSpace(text))
                            {
                                lines.Add(text);
                            }
                        }
                    }
                }
            }

            if (lines.Count > 0) return;
        }

        // 3. Fallback: top-level content / Content
        if (TryGetPropertyIgnoreCase(dataObj, "content", out var contentProp) &&
            contentProp.ValueKind == JsonValueKind.String)
        {
            var raw = contentProp.GetString();
            if (!string.IsNullOrWhiteSpace(raw))
            {
                foreach (var line in raw.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var trimmed = line.Trim();
                    if (!string.IsNullOrEmpty(trimmed))
                    {
                        lines.Add(trimmed);
                    }
                }
            }
        }
    }

    private static string MapAliyunErrorMessage(string code, string rawMsg) => code switch
    {
        "InvalidAccessKeyId.NotFound" => Loc.T(LKeys.Infra_Ocr_Aliyun_ErrAccessKeyNotFound),
        "SignatureDoesNotMatch" => Loc.T(LKeys.Infra_Ocr_Aliyun_ErrSignatureMismatch),
        "Forbidden.RAM" or "Forbidden.SubUser" or "NoPermission" => Loc.F(LKeys.Infra_Ocr_Aliyun_ErrRamPermission, code),
        "Throttling" or "Throttling.User" => Loc.F(LKeys.Infra_Ocr_Aliyun_ErrThrottling, code),
        "Arrearage" or "AccountNotEnough" or "ServiceNotOpened" => Loc.F(LKeys.Infra_Ocr_Aliyun_ErrQuota, code),
        _ => Loc.F(LKeys.Infra_Ocr_Aliyun_ErrGeneric, code, string.IsNullOrWhiteSpace(rawMsg) ? Loc.T(LKeys.Infra_Ocr_UnknownError) : rawMsg)
    };

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static string Sha256LowerHex(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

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
