using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Time.Testing;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Logging;
using NetClip.Infrastructure.Ocr;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Fakes;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using NSubstitute;
using SkiaSharp;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Unit)]
public sealed class CloudOcrProvidersAndRouterTests
{
    [Fact]
    public async Task BaiduOcrProvider_UsesFormBodyForOAuth2_CachesToken_AndParsesWordsResult()
    {
        var tokenCalls = 0;
        var ocrCalls = 0;
        string? capturedTokenBody = null;
        string? capturedOcrBody = null;
        Uri? capturedTokenUri = null;
        Uri? capturedOcrUri = null;

        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath.Contains("/oauth/2.0/token", StringComparison.Ordinal))
            {
                tokenCalls++;
                capturedTokenUri = req.RequestUri;
                capturedTokenBody = await req.Content!.ReadAsStringAsync(ct);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"access_token":"tok_abc_123","expires_in":2592000}""", Encoding.UTF8, "application/json")
                };
            }

            ocrCalls++;
            capturedOcrUri = req.RequestUri;
            capturedOcrBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"words_result":[{"words":"第一行文本"},{"words":"Second Line"}],"words_result_num":2}""",
                    Encoding.UTF8,
                    "application/json")
            };
        });

        using var http = new HttpClient(handler);
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var provider = new BaiduOcrProvider(http, clock);

        var settings = new AppSettings
        {
            OcrProvider = OcrProviderKind.BaiduCloud,
            BaiduOcrApiKey = "my_baidu_ak",
            BaiduOcrSecretKey = "my_baidu_sk",
            BaiduOcrEndpointMode = BaiduOcrEndpointMode.AccurateBasic,
            BaiduOcrLanguageType = "auto_detect",
            BaiduOcrDetectDirection = true
        };
        var png = TestPngFactory.CreateSolidPng(32, 32);

        var r1 = await provider.RecognizeAsync(png, settings);
        var r2 = await provider.RecognizeAsync(png, settings);

        r1.Succeeded.Should().BeTrue();
        r1.IsConfigured.Should().BeTrue();
        r1.LineCount.Should().Be(2);
        r1.ExtractedText.Should().Be($"第一行文本{Environment.NewLine}Second Line");
        r1.ProviderName.Should().Contain("百度");

        r2.Succeeded.Should().BeTrue();
        tokenCalls.Should().Be(1, "valid access_token must be cached across calls");
        ocrCalls.Should().Be(2);

        // Secrets must be sent in POST form body, NEVER in URL query parameters
        capturedTokenUri!.Query.Should().BeEmpty();
        capturedTokenBody.Should().Contain("client_id=my_baidu_ak");
        capturedTokenBody.Should().Contain("client_secret=my_baidu_sk");

        capturedOcrUri!.AbsolutePath.Should().EndWith("/accurate_basic");
        capturedOcrBody.Should().Contain("language_type=auto_detect");
        capturedOcrBody.Should().Contain("detect_direction=true");
    }

    [Fact]
    public async Task BaiduOcrProvider_AutoRefreshesTokenOnce_OnError110_AndMapsQuotaErrors()
    {
        var tokenCalls = 0;
        var ocrCalls = 0;

        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.Contains("/oauth/2.0/token", StringComparison.Ordinal))
            {
                tokenCalls++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""{"access_token":"tok_{{tokenCalls}}","expires_in":3600}""", Encoding.UTF8, "application/json")
                });
            }

            ocrCalls++;
            if (ocrCalls == 1)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"error_code":110,"error_msg":"Access token invalid or no longer valid"}""", Encoding.UTF8, "application/json")
                });
            }

            if (ocrCalls == 2)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"words_result":[{"words":"Recovered"}]}""", Encoding.UTF8, "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"error_code":17,"error_msg":"Open api daily request limit reached"}""", Encoding.UTF8, "application/json")
            });
        });

        using var http = new HttpClient(handler);
        var provider = new BaiduOcrProvider(http);
        var settings = new AppSettings
        {
            OcrProvider = OcrProviderKind.BaiduCloud,
            BaiduOcrApiKey = "ak",
            BaiduOcrSecretKey = "sk",
            BaiduOcrEndpointMode = BaiduOcrEndpointMode.GeneralBasic,
            BaiduOcrLanguageType = "auto_detect"
        };
        var png = TestPngFactory.CreateSolidPng(24, 24);

        var recovered = await provider.RecognizeAsync(png, settings);
        recovered.Succeeded.Should().BeTrue();
        recovered.ExtractedText.Should().Be("Recovered");
        tokenCalls.Should().Be(2);

        var quotaExceeded = await provider.RecognizeAsync(png, settings);
        quotaExceeded.Succeeded.Should().BeFalse();
        quotaExceeded.ErrorCode.Should().Be("17");
        quotaExceeded.NoticeMessage.Should().Contain("额度");
    }

    [Fact]
    public async Task TencentOcrProvider_SignsWithTc3HmacSha256_AndParsesTextDetectionsAndErrors()
    {
        string? capturedAction = null;
        string? capturedRegion = null;
        string? capturedAuth = null;
        string? capturedPayload = null;
        var callCount = 0;

        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            callCount++;
            capturedAction = req.Headers.GetValues("X-TC-Action").Single();
            capturedRegion = req.Headers.GetValues("X-TC-Region").Single();
            capturedAuth = req.Headers.GetValues("Authorization").Single();
            capturedPayload = await req.Content!.ReadAsStringAsync(ct);

            if (callCount == 1)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"Response":{"TextDetections":[{"DetectedText":"腾讯云识别行1"},{"DetectedText":"Tencent Line 2"}]}}""",
                        Encoding.UTF8,
                        "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"Response":{"Error":{"Code":"AuthFailure.SecretIdNotFound","Message":"SecretId not found"}}}""",
                    Encoding.UTF8,
                    "application/json")
            };
        });

        using var http = new HttpClient(handler);
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 6, 10, 30, 0, TimeSpan.Zero));
        var provider = new TencentOcrProvider(http, clock);

        var settings = new AppSettings
        {
            OcrProvider = OcrProviderKind.TencentCloud,
            TencentOcrSecretId = "AKID_TEST_123",
            TencentOcrSecretKey = "SECRET_TEST_456",
            TencentOcrEndpointMode = TencentOcrEndpointMode.GeneralBasic,
            TencentOcrRegion = "ap-shanghai",
            TencentOcrLanguageType = "zh"
        };
        var png = TestPngFactory.CreateSolidPng(32, 32);

        var ok = await provider.RecognizeAsync(png, settings);
        ok.Succeeded.Should().BeTrue();
        ok.LineCount.Should().Be(2);
        ok.ExtractedText.Should().Be($"腾讯云识别行1{Environment.NewLine}Tencent Line 2");
        capturedAction.Should().Be("GeneralBasicOCR");
        capturedRegion.Should().Be("ap-shanghai");
        capturedAuth.Should().StartWith("TC3-HMAC-SHA256 Credential=AKID_TEST_123/2026-12-06/ocr/tc3_request, SignedHeaders=content-type;host;x-tc-action, Signature=");
        capturedPayload.Should().Contain("\"LanguageType\":\"zh\"");

        var err = await provider.RecognizeAsync(png, settings with { TencentOcrEndpointMode = TencentOcrEndpointMode.GeneralAccurate });
        err.Succeeded.Should().BeFalse();
        err.ErrorCode.Should().Be("AuthFailure.SecretIdNotFound");
        err.NoticeMessage.Should().Contain("鉴权失败");
        capturedAction.Should().Be("GeneralAccurateOCR");
        capturedPayload.Should().NotContain("LanguageType");
    }

    [Fact]
    public async Task AliyunOcrProvider_SignsWithAcs3HmacSha256_SendsBinaryStream_AndParsesBothEndpoints()
    {
        string? capturedAction = null;
        string? capturedAuth = null;
        string? capturedContentSha = null;
        string? capturedContentType = null;
        Uri? capturedUri = null;
        byte[]? capturedBody = null;

        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            capturedUri = req.RequestUri;
            capturedAction = req.Headers.GetValues("x-acs-action").Single();
            capturedAuth = req.Headers.GetValues("Authorization").Single();
            capturedContentSha = req.Headers.GetValues("x-acs-content-sha256").Single();
            capturedContentType = req.Content!.Headers.ContentType!.MediaType;
            capturedBody = await req.Content.ReadAsByteArrayAsync(ct);

            if (capturedAction == "RecognizeGeneral")
            {
                var innerData = JsonSerializer.Serialize(new
                {
                    content = "ignored fallback",
                    prism_wordsInfo = new[] { new { word = "阿里通用第1行" }, new { word = "Aliyun Line 2" } }
                });
                var envelope = JsonSerializer.Serialize(new { RequestId = "req-1", Data = innerData });
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(envelope, Encoding.UTF8, "application/json")
                };
            }

            if (capturedAction == "RecognizeAllText")
            {
                var envelope = """
                {
                  "RequestId": "req-2",
                  "Data": {
                    "Content": "Full text",
                    "SubImages": [
                      {
                        "BlockInfo": {
                          "BlockDetails": [
                            { "BlockContent": "全文高精第一行" },
                            { "BlockContent": "AllText Line 2" }
                          ]
                        }
                      }
                    ]
                  }
                }
                """;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(envelope, Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        });

        using var http = new HttpClient(handler);
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 6, 10, 30, 0, TimeSpan.Zero));
        var provider = new AliyunOcrProvider(http, clock);
        var png = TestPngFactory.CreateSolidPng(32, 32);

        var settingsGeneral = new AppSettings
        {
            OcrProvider = OcrProviderKind.AliyunCloud,
            AliyunOcrAccessKeyId = "LTAI_TEST_ID",
            AliyunOcrAccessKeySecret = "ALIYUN_TEST_SECRET",
            AliyunOcrEndpointMode = AliyunOcrEndpointMode.RecognizeGeneral,
            AliyunOcrEndpoint = "ocr-api.cn-hangzhou.aliyuncs.com"
        };

        var r1 = await provider.RecognizeAsync(png, settingsGeneral);
        r1.Succeeded.Should().BeTrue();
        r1.LineCount.Should().Be(2);
        r1.ExtractedText.Should().Be($"阿里通用第1行{Environment.NewLine}Aliyun Line 2");
        capturedContentType.Should().Be("application/octet-stream");
        capturedContentSha.Should().Be(Convert.ToHexString(SHA256.HashData(capturedBody!)).ToLowerInvariant());
        capturedAuth.Should().StartWith("ACS3-HMAC-SHA256 Credential=LTAI_TEST_ID,SignedHeaders=host;x-acs-action;x-acs-content-sha256;x-acs-date;x-acs-signature-nonce;x-acs-version,Signature=");

        var r2 = await provider.RecognizeAsync(png, settingsGeneral with { AliyunOcrEndpointMode = AliyunOcrEndpointMode.RecognizeAllText });
        r2.Succeeded.Should().BeTrue();
        r2.LineCount.Should().Be(2);
        r2.ExtractedText.Should().Be($"全文高精第一行{Environment.NewLine}AllText Line 2");
        capturedUri!.Query.Should().Be("?Type=General");
    }

    [Fact]
    public void OcrImagePreprocessor_DownscalesOversizedImages_PadsTinyImages_AndGeneratesTestPng()
    {
        var oversized = TestPngFactory.CreateSolidPng(3000, 1500);
        var scaled = OcrImagePreprocessor.PrepareForCloudUpload(oversized, maxLongEdge: 1280, maxRawPayloadBytes: 4_000_000);
        scaled.WasModified.Should().BeTrue();
        scaled.Width.Should().Be(1280);
        scaled.Height.Should().Be(640);

        var tiny = TestPngFactory.CreateSolidPng(40, 8);
        var padded = OcrImagePreprocessor.PrepareForCloudUpload(tiny, maxLongEdge: 2048, maxRawPayloadBytes: 4_000_000);
        padded.WasModified.Should().BeTrue();
        padded.Height.Should().BeGreaterThanOrEqualTo(OcrImagePreprocessor.MinCloudImageEdge);

        var testPng = OcrImagePreprocessor.CreateConnectionTestImagePng();
        testPng.Length.Should().BeGreaterThan(200);
        using var bmp = SKBitmap.Decode(testPng);
        bmp.Should().NotBeNull();
        bmp!.Width.Should().Be(320);
        bmp.Height.Should().Be(84);
    }

    [Fact]
    public async Task OcrRouterService_CachesResults_SupportsBypassCache_AndNeverFallsBackToLocalOnCloudError()
    {
        var localOcr = Substitute.For<IOcrService>();
        localOcr.IsConfigured.Returns(true);
        localOcr.ProviderName.Returns("Windows Offline");
        localOcr.RecognizeAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns(new OcrExtractionResult(true, true, "LOCAL_RESULT", 1, "Windows Offline"));

        var cloudProvider = Substitute.For<IOcrProvider>();
        cloudProvider.Kind.Returns(OcrProviderKind.BaiduCloud);
        cloudProvider.DisplayName.Returns("百度智能云 OCR");
        cloudProvider.IsConfigured(Arg.Any<AppSettings>()).Returns(true);

        var callNum = 0;
        cloudProvider.RecognizeAsync(Arg.Any<byte[]>(), Arg.Any<AppSettings>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                callNum++;
                if (callNum <= 2)
                {
                    return Task.FromResult(new OcrExtractionResult(true, true, $"CLOUD_CALL_{callNum}", 1, "百度智能云 OCR（高精度版）"));
                }

                return Task.FromResult(new OcrExtractionResult(
                    true, false, string.Empty, 0, "百度智能云 OCR（高精度版）",
                    NoticeMessage: "百度智能云 OCR 每日额度已用尽",
                    ErrorCode: "17"));
            });

        var currentSettings = new AppSettings
        {
            OcrProvider = OcrProviderKind.BaiduCloud,
            BaiduOcrApiKey = "ak",
            BaiduOcrSecretKey = "sk"
        };

        var router = new OcrRouterService(() => currentSettings, localOcr, [cloudProvider]);
        var img = TestPngFactory.CreateSolidPng(32, 32);

        // 1. First call hits cloud and populates cache
        var first = await router.RecognizeAsync(img, imageCacheKey: "hash-img-1", bypassCache: false);
        first.Succeeded.Should().BeTrue();
        first.FromCache.Should().BeFalse();
        first.ExtractedText.Should().Be("CLOUD_CALL_1");
        router.CachedResultCount.Should().Be(1);

        // 2. Second call hits cache without invoking cloud again
        var cached = await router.RecognizeAsync(img, imageCacheKey: "hash-img-1", bypassCache: false);
        cached.Succeeded.Should().BeTrue();
        cached.FromCache.Should().BeTrue();
        cached.ExtractedText.Should().Be("CLOUD_CALL_1");
        callNum.Should().Be(1);

        // 3. BypassCache forces fresh cloud request
        var refreshed = await router.RecognizeAsync(img, imageCacheKey: "hash-img-1", bypassCache: true);
        refreshed.Succeeded.Should().BeTrue();
        refreshed.FromCache.Should().BeFalse();
        refreshed.ExtractedText.Should().Be("CLOUD_CALL_2");
        callNum.Should().Be(2);

        // 4. Cloud failure MUST return error directly and NEVER fall back to local offline OCR
        var failed = await router.RecognizeAsync(img, imageCacheKey: "hash-img-2", bypassCache: false);
        failed.Succeeded.Should().BeFalse();
        failed.ErrorCode.Should().Be("17");
        failed.NoticeMessage.Should().Contain("额度");
        await localOcr.DidNotReceive().RecognizeAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>());

        // 5. ClearCache empties session cache
        router.ClearCache();
        router.CachedResultCount.Should().Be(0);

        // 6. TestConnectionAsync invokes provider directly using draft settings
        var testRes = await router.TestConnectionAsync(currentSettings);
        testRes.Succeeded.Should().BeFalse();
        testRes.ErrorCode.Should().Be("17");
    }
}

[Trait(TestCategories.Key, TestCategories.Integration)]
[Trait(TestCategories.Key, TestCategories.Security)]
public sealed class CloudOcrStorageIntegrationTests
{
    [Fact]
    public async Task SqliteSettingsRepository_ProtectsAllSixCloudOcrSecretsAtRest_AndSanitizerStripsForExport()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("OcrSecretProtect");
        var protector = new PrefixTestSecretProtector();
        var repo = new SqliteSettingsRepository(ws.ConnectionFactory, protector);

        var original = new AppSettings
        {
            OcrProvider = OcrProviderKind.AliyunCloud,
            BaiduOcrApiKey = "PLAIN_BAIDU_AK",
            BaiduOcrSecretKey = "PLAIN_BAIDU_SK",
            TencentOcrSecretId = "PLAIN_TENCENT_ID",
            TencentOcrSecretKey = "PLAIN_TENCENT_SK",
            AliyunOcrAccessKeyId = "PLAIN_ALIYUN_AK",
            AliyunOcrAccessKeySecret = "PLAIN_ALIYUN_SK"
        };

        await repo.SaveAsync(original);

        // Verify raw SQLite JSON does NOT contain any plaintext OCR secret
        await using (var conn = await ws.ConnectionFactory.CreateOpenConnectionAsync())
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT value FROM app_settings WHERE key = 'app_settings_v1';";
            var rawJson = (string?)await cmd.ExecuteScalarAsync();
            rawJson.Should().NotBeNullOrWhiteSpace();
            rawJson.Should().NotContain("PLAIN_BAIDU_AK");
            rawJson.Should().NotContain("PLAIN_BAIDU_SK");
            rawJson.Should().NotContain("PLAIN_TENCENT_ID");
            rawJson.Should().NotContain("PLAIN_TENCENT_SK");
            rawJson.Should().NotContain("PLAIN_ALIYUN_AK");
            rawJson.Should().NotContain("PLAIN_ALIYUN_SK");
            rawJson.Should().Contain("enc:");
        }

        // Verify roundtrip unprotects all 6 secrets accurately
        var reloaded = await repo.LoadAsync();
        reloaded.OcrProvider.Should().Be(OcrProviderKind.AliyunCloud);
        reloaded.BaiduOcrApiKey.Should().Be("PLAIN_BAIDU_AK");
        reloaded.BaiduOcrSecretKey.Should().Be("PLAIN_BAIDU_SK");
        reloaded.TencentOcrSecretId.Should().Be("PLAIN_TENCENT_ID");
        reloaded.TencentOcrSecretKey.Should().Be("PLAIN_TENCENT_SK");
        reloaded.AliyunOcrAccessKeyId.Should().Be("PLAIN_ALIYUN_AK");
        reloaded.AliyunOcrAccessKeySecret.Should().Be("PLAIN_ALIYUN_SK");

        // Verify export stripping removes all 6 secrets
        var stripped = AppSettingsSanitizer.StripMachineSpecificFieldsForExport(reloaded);
        stripped.BaiduOcrApiKey.Should().BeEmpty();
        stripped.BaiduOcrSecretKey.Should().BeEmpty();
        stripped.TencentOcrSecretId.Should().BeEmpty();
        stripped.TencentOcrSecretKey.Should().BeEmpty();
        stripped.AliyunOcrAccessKeyId.Should().BeEmpty();
        stripped.AliyunOcrAccessKeySecret.Should().BeEmpty();

        // Verify Enricher catches new key names
        SensitivePropertyRedactionEnricher.IsSensitivePropertyName("TencentOcrSecretId").Should().BeTrue();
        SensitivePropertyRedactionEnricher.IsSensitivePropertyName("AliyunOcrAccessKeyId").Should().BeTrue();
        SensitivePropertyRedactionEnricher.IsSensitivePropertyName("AliyunOcrAccessKeySecret").Should().BeTrue();
    }

    private sealed class PrefixTestSecretProtector : ISecretProtector
    {
        public string Protect(string plaintext) => "enc:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plaintext));

        public string Unprotect(string storedValue) =>
            storedValue.StartsWith("enc:", StringComparison.Ordinal)
                ? Encoding.UTF8.GetString(Convert.FromBase64String(storedValue["enc:".Length..]))
                : storedValue;
    }
}
