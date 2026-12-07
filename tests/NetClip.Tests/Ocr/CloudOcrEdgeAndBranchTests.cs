using System.Net;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Time.Testing;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Infrastructure.Ocr;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Fakes;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using NSubstitute;
using Xunit;

namespace NetClip.Tests.Ocr;

[Trait(TestCategories.Key, TestCategories.Unit)]
public sealed class CloudOcrEdgeAndBranchTests
{
    private static readonly byte[] SmallPng = TestPngFactory.CreateSolidPng(32, 32);

    // =========================================================================
    // 1. BaiduOcrProvider — Full OAuth, Error Mapping, Timeout & Exception Matrix
    // =========================================================================

    [Fact]
    public async Task BaiduOcrProvider_GuardsMissingCredentials_EmptyImage_GeneralBasicAutoDetect_AndTokenExpiry()
    {
        var tokenCalls = 0;
        var capturedBodies = new List<string>();
        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath.Contains("/oauth/2.0/token", StringComparison.Ordinal))
            {
                tokenCalls++;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""{"access_token":"tok_{{tokenCalls}}","expires_in":600}""", Encoding.UTF8, "application/json")
                };
            }

            capturedBodies.Add(await req.Content!.ReadAsStringAsync(ct));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"words_result":[]}""", Encoding.UTF8, "application/json")
            };
        });

        using var http = new HttpClient(handler);
        using var logs = new TestInMemoryLoggerProvider();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero));
        var provider = new BaiduOcrProvider(http, clock, logs.CreateLogger<BaiduOcrProvider>());

        provider.Kind.Should().Be(OcrProviderKind.BaiduCloud);
        provider.DisplayName.Should().NotBeNullOrWhiteSpace();

        // Missing credentials
        var unconfigured = await provider.RecognizeAsync(SmallPng, new AppSettings());
        unconfigured.IsConfigured.Should().BeFalse();
        unconfigured.Succeeded.Should().BeFalse();
        unconfigured.ErrorCode.Should().Be("CREDENTIALS_MISSING");

        // Empty image
        var validGeneral = new AppSettings
        {
            OcrProvider = OcrProviderKind.BaiduCloud,
            BaiduOcrApiKey = "ak",
            BaiduOcrSecretKey = "sk",
            BaiduOcrEndpointMode = BaiduOcrEndpointMode.GeneralBasic,
            BaiduOcrLanguageType = "auto_detect",
            BaiduOcrDetectDirection = false
        };
        var emptyRes = await provider.RecognizeAsync([], validGeneral);
        emptyRes.IsConfigured.Should().BeTrue();
        emptyRes.Succeeded.Should().BeFalse();
        emptyRes.ErrorCode.Should().Be("EMPTY_IMAGE");

        // GeneralBasic + auto_detect maps to CHN_ENG + detect_language=true; empty words_result -> Succeeded with 0 lines
        var r1 = await provider.RecognizeAsync(SmallPng, validGeneral);
        r1.Succeeded.Should().BeTrue();
        r1.LineCount.Should().Be(0);
        r1.NoticeMessage.Should().NotBeNullOrWhiteSpace();
        capturedBodies[0].Should().Contain("language_type=CHN_ENG");
        capturedBodies[0].Should().Contain("detect_language=true");
        capturedBodies[0].Should().Contain("detect_direction=false");

        // Advance clock past token cache safety window (expires_in=600s, refresh threshold=5m) -> re-fetches token
        // Also test explicit language code (JAP) and oversized image preprocessing log
        clock.Advance(TimeSpan.FromMinutes(6));
        var tinyPng = TestPngFactory.CreateSolidPng(4, 4); // padded by OcrImagePreprocessor -> WasModified == true
        var r2 = await provider.RecognizeAsync(tinyPng, validGeneral with { BaiduOcrLanguageType = "JAP" });
        r2.Succeeded.Should().BeTrue();
        tokenCalls.Should().Be(2);
        capturedBodies[1].Should().Contain("language_type=JAP");
        logs.Entries.Should().Contain(e => e.EventId.Name == "OcrImagePreprocessed");
    }

    [Theory]
    [InlineData("invalid_client", "unknown client id", "invalid_client")]
    [InlineData("access_denied", "", "access_denied")]
    [InlineData(null, null, "HTTP_401")]
    public async Task BaiduOcrProvider_HandlesOAuthTokenFailures_AndNonJsonOAuth(string? oauthError, string? oauthDesc, string expectedCode)
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
        {
            var body = oauthError is null
                ? "<html>502 Bad Gateway</html>"
                : JsonSerializer.Serialize(new { error = oauthError, error_description = oauthDesc });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        });

        using var http = new HttpClient(handler);
        var provider = new BaiduOcrProvider(http);
        var settings = new AppSettings { BaiduOcrApiKey = "ak", BaiduOcrSecretKey = "sk" };

        var res = await provider.RecognizeAsync(SmallPng, settings);
        res.Succeeded.Should().BeFalse();
        res.ErrorCode.Should().Be(expectedCode);
        res.NoticeMessage.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("4")]
    [InlineData("6")]
    [InlineData("17")]
    [InlineData("18")]
    [InlineData("19")]
    [InlineData("111")]
    [InlineData("216201")]
    [InlineData("216202")]
    [InlineData("999999")]
    public async Task BaiduOcrProvider_MapsAllErrorCodes_AndHandlesNonJsonAndHttpErrors(string errorCode)
    {
        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.Contains("/oauth/2.0/token", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"access_token":"tok_err"}""", Encoding.UTF8, "application/json")
                });
            }

            // Exercise both numeric and string error_code JSON shapes
            var json = errorCode == "999999"
                ? """{"error_code":"999999","error_msg":""}"""
                : $$"""{"error_code":{{errorCode}},"error_msg":"raw baidu msg"}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        });

        using var http = new HttpClient(handler);
        var provider = new BaiduOcrProvider(http);
        var settings = new AppSettings { BaiduOcrApiKey = "ak", BaiduOcrSecretKey = "sk" };

        var res = await provider.RecognizeAsync(SmallPng, settings);
        res.Succeeded.Should().BeFalse();
        res.ErrorCode.Should().Be(errorCode);
        res.NoticeMessage.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task BaiduOcrProvider_HandlesNonJsonOcr_HttpFailure_Timeout_Cancellation_Network_Unexpected_AndLargePayloadChunking()
    {
        var settings = new AppSettings { BaiduOcrApiKey = "ak", BaiduOcrSecretKey = "sk", OcrRequestTimeoutSeconds = 3 };

        // 1. Non-JSON OCR response
        await using (var scope = CreateBaiduHttp((_, isOcr) => isOcr
            ? new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("bad gateway") }
            : OkToken()))
        {
            var r = await scope.Provider.RecognizeAsync(SmallPng, settings);
            r.Succeeded.Should().BeFalse();
            r.ErrorCode.Should().Be("HTTP_502");
        }

        // 2. Non-2xx JSON response without error_code
        await using (var scope = CreateBaiduHttp((_, isOcr) => isOcr
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("""{"status":"down"}""") }
            : OkToken()))
        {
            var r = await scope.Provider.RecognizeAsync(SmallPng, settings);
            r.Succeeded.Should().BeFalse();
            r.ErrorCode.Should().Be("HTTP_500");
        }

        // 3. Simulated internal timeout (OperationCanceledException while caller ct is NOT canceled)
        await using (var scope = CreateBaiduHttp((_, _) => throw new TaskCanceledException("Simulated HTTP timeout")))
        {
            var r = await scope.Provider.RecognizeAsync(SmallPng, settings);
            r.Succeeded.Should().BeFalse();
            r.ErrorCode.Should().Be("TIMEOUT");
        }

        // 4. Caller cancellation rethrows OperationCanceledException
        await using (var scope = CreateBaiduHttp((_, _) => throw new OperationCanceledException()))
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var act = async () => await scope.Provider.RecognizeAsync(SmallPng, settings, cts.Token);
            await act.Should().ThrowAsync<OperationCanceledException>();
        }

        // 5. HttpRequestException -> NETWORK_ERROR
        await using (var scope = CreateBaiduHttp((_, _) => throw new HttpRequestException("DNS failed", null, HttpStatusCode.ServiceUnavailable)))
        {
            var r = await scope.Provider.RecognizeAsync(SmallPng, settings);
            r.Succeeded.Should().BeFalse();
            r.ErrorCode.Should().Be("NETWORK_ERROR");
        }

        // 6. Unexpected exception -> UNEXPECTED_ERROR
        await using (var scope = CreateBaiduHttp((_, _) => throw new InvalidOperationException("Boom")))
        {
            var r = await scope.Provider.RecognizeAsync(SmallPng, settings);
            r.Succeeded.Should().BeFalse();
            r.ErrorCode.Should().Be("UNEXPECTED_ERROR");
        }

        // 7. Chunked URL-encoding for > 32768-char Base64 values + empty values
        var hugeVal = new string('A', 40_000) + "+/=";
        var encoded = BaiduOcrProvider.BuildFormEncodedPayload([("empty", ""), ("image", hugeVal)]);
        encoded.Should().StartWith("empty=&image=");
        encoded.Should().EndWith("%2B%2F%3D");
    }

    [Fact]
    public async Task BaiduOcrProvider_SurfacesOAuthFailure_WhenTokenAutoRefreshAfter110Fails()
    {
        var tokenCalls = 0;
        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.Contains("/oauth/2.0/token", StringComparison.Ordinal))
            {
                tokenCalls++;
                if (tokenCalls == 1)
                {
                    return Task.FromResult(OkToken());
                }

                // Credentials revoked before auto-refresh -> OAuth fails with invalid_client
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Content = new StringContent("""{"error":"invalid_client","error_description":"unknown client id"}""", Encoding.UTF8, "application/json")
                });
            }

            // OCR call reports expired token (110) triggering forceRefresh
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"error_code":110,"error_msg":"Access token invalid"}""", Encoding.UTF8, "application/json")
            });
        });

        using var http = new HttpClient(handler);
        var provider = new BaiduOcrProvider(http);
        var settings = new AppSettings { BaiduOcrApiKey = "revoked_ak", BaiduOcrSecretKey = "revoked_sk" };

        var res = await provider.RecognizeAsync(SmallPng, settings);
        tokenCalls.Should().Be(2);
        res.Succeeded.Should().BeFalse();
        res.ErrorCode.Should().Be("invalid_client", "failed token auto-refresh must surface the real OAuth error instead of stale error 110");
        res.NoticeMessage.Should().NotBeNullOrWhiteSpace();
    }

    // =========================================================================
    // 2. TencentOcrProvider — Full Error Mapping, Empty Detections & Fault Matrix
    // =========================================================================

    [Fact]
    public async Task TencentOcrProvider_GuardsCredentialsEmptyImage_DefaultRegion_EmptyDetections_AndNonJson()
    {
        string? capturedRegion = null;
        string? capturedBody = null;
        var responseMode = "empty";

        var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            capturedRegion = req.Headers.GetValues("X-TC-Region").FirstOrDefault();
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return responseMode switch
            {
                "empty" => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"Response":{"TextDetections":[]}}""", Encoding.UTF8, "application/json")
                },
                "no_response_node" => new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"Unexpected":true}""", Encoding.UTF8, "application/json")
                },
                _ => new HttpResponseMessage(HttpStatusCode.BadGateway)
                {
                    Content = new StringContent("not-json")
                }
            };
        });

        using var http = new HttpClient(handler);
        var provider = new TencentOcrProvider(http);
        provider.Kind.Should().Be(OcrProviderKind.TencentCloud);
        provider.DisplayName.Should().NotBeNullOrWhiteSpace();

        // Missing credentials
        var noCreds = await provider.RecognizeAsync(SmallPng, new AppSettings());
        noCreds.IsConfigured.Should().BeFalse();
        noCreds.ErrorCode.Should().Be("CREDENTIALS_MISSING");

        var settings = new AppSettings
        {
            TencentOcrSecretId = "sid",
            TencentOcrSecretKey = "skey",
            TencentOcrEndpointMode = TencentOcrEndpointMode.GeneralAccurate,
            TencentOcrRegion = "   ", // exercises default region fallback
            TencentOcrLanguageType = "auto"
        };

        // Empty image
        (await provider.RecognizeAsync([], settings)).ErrorCode.Should().Be("EMPTY_IMAGE");

        // GeneralAccurate omits LanguageType, falls back to default region, handles 0 detections
        var tinyPng = TestPngFactory.CreateSolidPng(4, 4); // exercises WasModified preprocess log
        var emptyDet = await provider.RecognizeAsync(tinyPng, settings);
        emptyDet.Succeeded.Should().BeTrue();
        emptyDet.LineCount.Should().Be(0);
        capturedRegion.Should().Be(OcrProviderMetadata.DefaultTencentRegion);
        capturedBody.Should().NotContain("LanguageType");

        // Missing Response node
        responseMode = "no_response_node";
        var missingNode = await provider.RecognizeAsync(SmallPng, settings);
        missingNode.Succeeded.Should().BeFalse();
        missingNode.ErrorCode.Should().Be("HTTP_400");

        // Non-JSON body
        responseMode = "non_json";
        var nonJson = await provider.RecognizeAsync(SmallPng, settings);
        nonJson.Succeeded.Should().BeFalse();
        nonJson.ErrorCode.Should().Be("HTTP_502");
    }

    [Theory]
    [InlineData("AuthFailure.SecretIdNotFound", "bad secret")]
    [InlineData("ResourceInsufficient.Balance", "no balance")]
    [InlineData("FailedOperation.ArrearsError", "arrears")]
    [InlineData("FailedOperation.UnOpenError", "unopened")]
    [InlineData("RequestLimitExceeded.FreqLimit", "rate limit")]
    [InlineData("FailedOperation.ImageSizeTooLarge", "too big")]
    [InlineData("UnknownCustomCode", "")]
    public async Task TencentOcrProvider_MapsAllErrorFamilies(string code, string rawMsg)
    {
        var handler = new FakeHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { Response = new { Error = new { Code = code, Message = rawMsg } } }),
                Encoding.UTF8,
                "application/json")
        }));

        using var http = new HttpClient(handler);
        var provider = new TencentOcrProvider(http);
        var settings = new AppSettings { TencentOcrSecretId = "sid", TencentOcrSecretKey = "skey" };

        var res = await provider.RecognizeAsync(SmallPng, settings);
        res.Succeeded.Should().BeFalse();
        res.ErrorCode.Should().Be(code);
        res.NoticeMessage.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task TencentOcrProvider_HandlesTimeout_Cancellation_Network_AndUnexpectedExceptions()
    {
        var settings = new AppSettings { TencentOcrSecretId = "sid", TencentOcrSecretKey = "skey", OcrRequestTimeoutSeconds = 3 };

        using (var http = new HttpClient(new FakeHttpMessageHandler((_, _) => throw new TaskCanceledException("timeout"))))
        {
            var r = await new TencentOcrProvider(http).RecognizeAsync(SmallPng, settings);
            r.ErrorCode.Should().Be("TIMEOUT");
        }

        using (var http = new HttpClient(new FakeHttpMessageHandler((_, _) => throw new OperationCanceledException())))
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var act = async () => await new TencentOcrProvider(http).RecognizeAsync(SmallPng, settings, cts.Token);
            await act.Should().ThrowAsync<OperationCanceledException>();
        }

        using (var http = new HttpClient(new FakeHttpMessageHandler((_, _) => throw new HttpRequestException("offline"))))
        {
            var r = await new TencentOcrProvider(http).RecognizeAsync(SmallPng, settings);
            r.ErrorCode.Should().Be("NETWORK_ERROR");
        }

        using (var http = new HttpClient(new FakeHttpMessageHandler((_, _) => throw new InvalidOperationException("boom"))))
        {
            var r = await new TencentOcrProvider(http).RecognizeAsync(SmallPng, settings);
            r.ErrorCode.Should().Be("UNEXPECTED_ERROR");
        }
    }

    // =========================================================================
    // 3. AliyunOcrProvider — Full Error Mapping, Data Shapes & Fault Matrix
    // =========================================================================

    [Theory]
    [InlineData("InvalidAccessKeyId.NotFound", "missing ak")]
    [InlineData("SignatureDoesNotMatch", "bad sig")]
    [InlineData("Forbidden.RAM", "no ram")]
    [InlineData("Forbidden.SubUser", "subuser")]
    [InlineData("NoPermission", "denied")]
    [InlineData("Throttling", "slow down")]
    [InlineData("Throttling.User", "slow user")]
    [InlineData("Arrearage", "arrears")]
    [InlineData("AccountNotEnough", "low balance")]
    [InlineData("ServiceNotOpened", "not opened")]
    [InlineData("CustomAliyunError", "")]
    public async Task AliyunOcrProvider_MapsAllErrorCodes(string code, string rawMsg)
    {
        var handler = new FakeHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { Code = code, Message = rawMsg }),
                Encoding.UTF8,
                "application/json")
        }));

        using var http = new HttpClient(handler);
        var provider = new AliyunOcrProvider(http);
        var settings = new AppSettings { AliyunOcrAccessKeyId = "ak", AliyunOcrAccessKeySecret = "sk" };

        var res = await provider.RecognizeAsync(SmallPng, settings);
        res.Succeeded.Should().BeFalse();
        res.ErrorCode.Should().Be(code);
        res.NoticeMessage.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task AliyunOcrProvider_CoversGuards_FallbackContent_NonJson_HttpErrors_AndExceptions()
    {
        var settings = new AppSettings
        {
            AliyunOcrAccessKeyId = "ak",
            AliyunOcrAccessKeySecret = "sk",
            AliyunOcrEndpoint = "  ", // exercises default endpoint fallback
            OcrRequestTimeoutSeconds = 3
        };

        // Missing credentials & empty image
        using (var http = new HttpClient(new FakeHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)))))
        {
            var provider = new AliyunOcrProvider(http);
            provider.Kind.Should().Be(OcrProviderKind.AliyunCloud);
            provider.DisplayName.Should().NotBeNullOrWhiteSpace();
            (await provider.RecognizeAsync(SmallPng, new AppSettings())).ErrorCode.Should().Be("CREDENTIALS_MISSING");
            (await provider.RecognizeAsync([], settings)).ErrorCode.Should().Be("EMPTY_IMAGE");
        }

        // Data fallback content multi-line + Code=="200" treated as success + tiny image preprocess log
        using (var http = new HttpClient(new FakeHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"Code":"200","Data":{"content":"Line A\r\n  \r\nLine B"}}""", Encoding.UTF8, "application/json")
        }))))
        {
            var r = await new AliyunOcrProvider(http).RecognizeAsync(TestPngFactory.CreateSolidPng(4, 4), settings);
            r.Succeeded.Should().BeTrue();
            r.LineCount.Should().Be(2);
            r.ExtractedText.Should().Be($"Line A{Environment.NewLine}Line B");
        }

        // Empty lines -> Succeeded with NoTextDetected
        using (var http = new HttpClient(new FakeHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"Data":"{\"prism_wordsInfo\":[]}"}""", Encoding.UTF8, "application/json")
        }))))
        {
            var r = await new AliyunOcrProvider(http).RecognizeAsync(SmallPng, settings);
            r.Succeeded.Should().BeTrue();
            r.LineCount.Should().Be(0);
        }

        // Non-JSON & non-2xx JSON without Code
        using (var http = new HttpClient(new FakeHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)
        {
            Content = new StringContent("gateway error")
        }))))
        {
            (await new AliyunOcrProvider(http).RecognizeAsync(SmallPng, settings)).ErrorCode.Should().Be("HTTP_502");
        }

        using (var http = new HttpClient(new FakeHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        {
            Content = new StringContent("""{"RequestId":"req-1"}""", Encoding.UTF8, "application/json")
        }))))
        {
            (await new AliyunOcrProvider(http).RecognizeAsync(SmallPng, settings)).ErrorCode.Should().Be("HTTP_503");
        }

        // Timeout, cancellation, network, unexpected exception
        using (var http = new HttpClient(new FakeHttpMessageHandler((_, _) => throw new TaskCanceledException("timeout"))))
        {
            (await new AliyunOcrProvider(http).RecognizeAsync(SmallPng, settings)).ErrorCode.Should().Be("TIMEOUT");
        }

        using (var http = new HttpClient(new FakeHttpMessageHandler((_, _) => throw new OperationCanceledException())))
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var act = async () => await new AliyunOcrProvider(http).RecognizeAsync(SmallPng, settings, cts.Token);
            await act.Should().ThrowAsync<OperationCanceledException>();
        }

        using (var http = new HttpClient(new FakeHttpMessageHandler((_, _) => throw new HttpRequestException("dns"))))
        {
            (await new AliyunOcrProvider(http).RecognizeAsync(SmallPng, settings)).ErrorCode.Should().Be("NETWORK_ERROR");
        }

        using (var http = new HttpClient(new FakeHttpMessageHandler((_, _) => throw new InvalidOperationException("crash"))))
        {
            (await new AliyunOcrProvider(http).RecognizeAsync(SmallPng, settings)).ErrorCode.Should().Be("UNEXPECTED_ERROR");
        }

        // ExtractAliyunLines edge cases: missing Data, empty/malformed string Data, non-object Data
        using (var d1 = JsonDocument.Parse("""{"Other":1}"""))
            AliyunOcrProvider.ExtractAliyunLines(d1.RootElement).Should().BeEmpty();
        using (var d2 = JsonDocument.Parse("""{"Data":"   "}"""))
            AliyunOcrProvider.ExtractAliyunLines(d2.RootElement).Should().BeEmpty();
        using (var d3 = JsonDocument.Parse("""{"Data":"{bad json"}"""))
            AliyunOcrProvider.ExtractAliyunLines(d3.RootElement).Should().BeEmpty();
        using (var d4 = JsonDocument.Parse("""{"Data":123}"""))
            AliyunOcrProvider.ExtractAliyunLines(d4.RootElement).Should().BeEmpty();
    }

    // =========================================================================
    // 4. OcrRouterService — Routing, Properties, LRU Eviction, Clear & TestConnection
    // =========================================================================

    [Fact]
    public async Task OcrRouterService_CoversAllRoutingPropertiesLruEvictionClearAndConnectionTestPaths()
    {
        var currentSettings = new AppSettings { OcrProvider = OcrProviderKind.WindowsOffline };

        var localOcr = Substitute.For<IOcrService>();
        localOcr.IsConfigured.Returns(true);
        localOcr.RecognizeAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult(new OcrExtractionResult(true, true, "Local Text\nLine 2", 2, "Windows OCR")));

        var tencentCalls = 0;
        var tencentProvider = Substitute.For<IOcrProvider>();
        tencentProvider.Kind.Returns(OcrProviderKind.TencentCloud);
        tencentProvider.IsConfigured(Arg.Any<AppSettings>()).Returns(true);
        tencentProvider.RecognizeAsync(Arg.Any<byte[]>(), Arg.Any<AppSettings>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                var n = Interlocked.Increment(ref tencentCalls);
                return Task.FromResult(new OcrExtractionResult(true, true, $"Tencent #{n}", 1, "Tencent OCR"));
            });

        var aliyunProvider = Substitute.For<IOcrProvider>();
        aliyunProvider.Kind.Returns(OcrProviderKind.AliyunCloud);
        aliyunProvider.IsConfigured(Arg.Any<AppSettings>()).Returns(false);
        aliyunProvider.RecognizeAsync(Arg.Any<byte[]>(), Arg.Any<AppSettings>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new OcrExtractionResult(true, true, string.Empty, 0, "Aliyun OCR")));

        using var logs = new TestInMemoryLoggerProvider();
        var router = new OcrRouterService(
            () => currentSettings,
            localOcr,
            [tencentProvider, aliyunProvider],
            logs.CreateLogger<OcrRouterService>());

        // 1. Metadata & IsConfigured across providers (including unregistered BaiduCloud)
        router.ActiveProviderKind.Should().Be(OcrProviderKind.WindowsOffline);
        router.ActiveProviderShortName.Should().NotBeNullOrWhiteSpace();
        router.ProviderName.Should().NotBeNullOrWhiteSpace();
        router.IsConfigured.Should().BeTrue();

        // Empty image guard
        var empty = await router.RecognizeAsync([], CancellationToken.None);
        empty.Succeeded.Should().BeFalse();
        empty.ErrorCode.Should().Be("EMPTY_IMAGE");

        // Windows offline routing + SHA-256 implicit cache key hit
        var w1 = await router.RecognizeAsync(SmallPng, CancellationToken.None);
        w1.Succeeded.Should().BeTrue();
        w1.FromCache.Should().BeFalse();
        var w2 = await router.RecognizeAsync(SmallPng, CancellationToken.None);
        w2.FromCache.Should().BeTrue();
        router.CachedResultCount.Should().Be(1);

        // Unregistered cloud provider (BaiduCloud not passed in ctor) -> IsConfigured=false & PROVIDER_NOT_REGISTERED
        currentSettings = new AppSettings { OcrProvider = OcrProviderKind.BaiduCloud, BaiduOcrApiKey = "ak", BaiduOcrSecretKey = "sk" };
        router.IsConfigured.Should().BeFalse();
        var missingProv = await router.RecognizeAsync(SmallPng, "k1");
        missingProv.Succeeded.Should().BeFalse();
        missingProv.ErrorCode.Should().Be("PROVIDER_NOT_REGISTERED");

        // 2. LRU eviction strictly caps CachedResultCount at 128 and supports ClearCache()
        currentSettings = new AppSettings { OcrProvider = OcrProviderKind.TencentCloud, TencentOcrSecretId = "id", TencentOcrSecretKey = "k" };
        router.IsConfigured.Should().BeTrue();
        for (var i = 0; i < 135; i++)
        {
            var r = await router.RecognizeAsync(SmallPng, imageCacheKey: $"lru_{i}");
            r.Succeeded.Should().BeTrue();
        }

        router.CachedResultCount.Should().Be(128);
        // Bypass cache updates existing slot cleanly without growing beyond 128
        var refreshed = await router.RecognizeAsync(SmallPng, imageCacheKey: "lru_134", bypassCache: true);
        refreshed.FromCache.Should().BeFalse();
        router.CachedResultCount.Should().Be(128);

        router.ClearCache();
        router.CachedResultCount.Should().Be(0);

        // 3. TestConnectionAsync: success with sample text (WindowsOffline), success without text (Aliyun),
        //    not configured / failure with empty notice, unexpected exception, and cancellation rethrow
        var winTest = await router.TestConnectionAsync(new AppSettings { OcrProvider = OcrProviderKind.WindowsOffline });
        winTest.Succeeded.Should().BeTrue();
        winTest.SampleText.Should().Be("Local Text Line 2");

        var aliyunTest = await router.TestConnectionAsync(new AppSettings { OcrProvider = OcrProviderKind.AliyunCloud });
        aliyunTest.Succeeded.Should().BeTrue();
        aliyunTest.SampleText.Should().BeNull();

        var unregTest = await router.TestConnectionAsync(new AppSettings { OcrProvider = OcrProviderKind.BaiduCloud });
        unregTest.Succeeded.Should().BeFalse();
        unregTest.ErrorCode.Should().Be("PROVIDER_NOT_REGISTERED");

        // Failure with null NoticeMessage & IsConfigured=false -> falls back to NOT_CONFIGURED + default message
        localOcr.RecognizeAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new OcrExtractionResult(false, false, "", 0, "Win", NoticeMessage: null, ErrorCode: null)));
        var notCfgTest = await router.TestConnectionAsync(new AppSettings { OcrProvider = OcrProviderKind.WindowsOffline });
        notCfgTest.Succeeded.Should().BeFalse();
        notCfgTest.ErrorCode.Should().Be("NOT_CONFIGURED");
        notCfgTest.Message.Should().NotBeNullOrWhiteSpace();

        // Provider throws unexpected exception -> EXCEPTION
        localOcr.RecognizeAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns<Task<OcrExtractionResult>>(_ => throw new InvalidOperationException("Engine crashed"));
        var exTest = await router.TestConnectionAsync(new AppSettings { OcrProvider = OcrProviderKind.WindowsOffline });
        exTest.Succeeded.Should().BeFalse();
        exTest.ErrorCode.Should().Be("EXCEPTION");

        // Provider throws OperationCanceledException -> rethrown cleanly
        localOcr.RecognizeAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns<Task<OcrExtractionResult>>(_ => throw new OperationCanceledException());
        var cancelAct = async () => await router.TestConnectionAsync(new AppSettings { OcrProvider = OcrProviderKind.WindowsOffline });
        await cancelAct.Should().ThrowAsync<OperationCanceledException>();
    }

    private static HttpResponseMessage OkToken() => new(HttpStatusCode.OK)
    {
        Content = new StringContent("""{"access_token":"tok_ok","expires_in":3600}""", Encoding.UTF8, "application/json")
    };

    private static BaiduScope CreateBaiduHttp(Func<HttpRequestMessage, bool, HttpResponseMessage> responder)
    {
        var handler = new FakeHttpMessageHandler((req, _) =>
        {
            var isOcr = !req.RequestUri!.AbsolutePath.Contains("/oauth/2.0/token", StringComparison.Ordinal);
            return Task.FromResult(responder(req, isOcr));
        });
        var http = new HttpClient(handler);
        return new BaiduScope(http, new BaiduOcrProvider(http));
    }

    private sealed class BaiduScope(HttpClient http, BaiduOcrProvider provider) : IAsyncDisposable
    {
        public BaiduOcrProvider Provider { get; } = provider;

        public ValueTask DisposeAsync()
        {
            http.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
