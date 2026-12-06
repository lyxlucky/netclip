using System.Net;
using System.Text;
using Microsoft.Extensions.Logging;
using NetClip.App.ViewModels;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.UrlPreview;
using NetClip.Tests.TestHelpers;
using SkiaSharp;
using Xunit;

namespace NetClip.Tests;

public sealed class UrlPreviewSecurityAndCacheTests : IDisposable
{
    private readonly string _tempDir;

    public UrlPreviewSecurityAndCacheTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"NetClip_UrlSec_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Theory]
    [InlineData("127.0.0.1", "loopback")]
    [InlineData("127.255.255.254", "loopback")]
    [InlineData("::1", "loopback")]
    [InlineData("::ffff:127.0.0.1", "loopback")]
    [InlineData("169.254.169.254", "link_local")]
    [InlineData("10.0.0.1", "private_ipv4")]
    [InlineData("172.16.0.5", "private_ipv4")]
    [InlineData("192.168.1.1", "private_ipv4")]
    [InlineData("100.64.0.1", "cgnat")]
    [InlineData("0.0.0.0", "reserved_ipv4")]
    [InlineData("224.0.0.1", "multicast")]
    [InlineData("255.255.255.255", "reserved_ipv4")]
    [InlineData("fc00::1", "private_ipv6")]
    [InlineData("fe80::1", "link_local")]
    [InlineData("ff02::1", "multicast")]
    [InlineData("64:ff9b::127.0.0.1", "loopback")]
    [InlineData("64:ff9b::192.168.1.10", "private_ipv4")]
    [InlineData("2001:db8::1", "reserved_ipv6")]
    public void URL_SEC_01_02_IpAddressSafetyValidator_BlocksAllNonPublicRanges(string ipStr, string expectedReason)
    {
        var ip = IPAddress.Parse(ipStr);
        var ok = IpAddressSafetyValidator.ValidatePublicRoutable(ip, out var reason);
        Assert.False(ok);
        Assert.Equal(expectedReason, reason);
    }

    [Theory]
    [InlineData("1.1.1.1")]
    [InlineData("8.8.8.8")]
    [InlineData("140.82.121.4")]
    [InlineData("2606:4700:4700::1111")]
    public void IpAddressSafetyValidator_AllowsPublicRoutableIps(string ipStr)
    {
        var ip = IPAddress.Parse(ipStr);
        Assert.True(IpAddressSafetyValidator.IsPublicRoutable(ip));
    }

    [Theory]
    [InlineData("http://127.0.0.1:23443/")]
    [InlineData("http://[::1]/")]
    [InlineData("http://[::ffff:127.0.0.1]/")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://10.0.0.1/admin")]
    [InlineData("http://192.168.1.1/")]
    [InlineData("http://intranet.local/")]
    [InlineData("http://intranet/dashboard")]
    public async Task URL_SEC_01_02_UrlPreviewService_BlocksLoopbackPrivateAndLocalUrlsWithoutNetworkCall(string url)
    {
        var provider = new InMemoryLoggerProvider();
        var handler = new RecordingHttpHandler(_ => throw new InvalidOperationException("Must NEVER hit network for blocked SSRF URL"));
        using var svc = CreateService(handler: handler, loggerProvider: provider);

        var res = await svc.GetPreviewAsync(url);

        Assert.Equal(UrlPreviewStatus.BlockedByPolicy, res.Status);
        Assert.Equal(0, handler.RequestCount);
        Assert.Contains(provider.Records, r => r.EventId.Id == 8110 && r.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task URL_SEC_03_DnsRebindingAndPrivateDnsResolution_BlockedByConnectCallback()
    {
        var provider = new InMemoryLoggerProvider();
        var repo = CreateRepo("dns_rebind.db");
        using var svc = new UrlPreviewService(
            repo,
            () => new AppSettings { UrlPreviewBlockPrivateNetworks = true },
            Path.Combine(_tempDir, "cache_dns"),
            logger: provider.CreateLogger<UrlPreviewService>(),
            dnsResolver: (_, _) => Task.FromResult(new[] { IPAddress.Parse("127.0.0.1") }));

        var res = await svc.GetPreviewAsync("https://rebind.attacker.example/steal");
        Assert.Equal(UrlPreviewStatus.BlockedByPolicy, res.Status);
        Assert.Equal("loopback", res.ErrorCode);
        Assert.Contains(provider.Records, r => r.EventId.Id == 8110);
    }

    [Fact]
    public async Task URL_SEC_03_Redirects_BlockSsrfDowngradeAndExcessHops()
    {
        var provider = new InMemoryLoggerProvider();

        // 1. 302 redirect to loopback 127.0.0.1:23443
        var toLoopback = new RecordingHttpHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.Found);
            resp.Headers.Location = new Uri("http://127.0.0.1:23443/lan-sync");
            return resp;
        });
        using (var svc = CreateService(handler: toLoopback, loggerProvider: provider))
        {
            var res = await svc.GetPreviewAsync("https://public.example.com/go");
            Assert.Equal(UrlPreviewStatus.BlockedByPolicy, res.Status);
            Assert.Equal("loopback", res.ErrorCode);
            Assert.Equal(1, toLoopback.RequestCount);
        }

        // 2. HTTPS -> HTTP downgrade redirect
        var downgrade = new RecordingHttpHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.Found);
            resp.Headers.Location = new Uri("http://public.example.com/plain");
            return resp;
        });
        using (var svc = CreateService(handler: downgrade, loggerProvider: provider))
        {
            var res = await svc.GetPreviewAsync("https://public.example.com/secure");
            Assert.Equal(UrlPreviewStatus.BlockedByPolicy, res.Status);
            Assert.Equal("redirect_downgrade", res.ErrorCode);
        }

        // 3. More than 3 redirects -> too_many_redirects
        var hop = 0;
        var tooMany = new RecordingHttpHandler(_ =>
        {
            hop++;
            var resp = new HttpResponseMessage(HttpStatusCode.Found);
            resp.Headers.Location = new Uri($"https://public.example.com/hop{hop}");
            return resp;
        });
        using (var svc = CreateService(handler: tooMany, loggerProvider: provider))
        {
            var res = await svc.GetPreviewAsync("https://public.example.com/start");
            Assert.Equal(UrlPreviewStatus.Failed, res.Status);
            Assert.Equal("too_many_redirects", res.ErrorCode);
            Assert.Equal(4, tooMany.RequestCount); // initial + 3 hops, 4th redirect rejected
        }
    }

    [Fact]
    public async Task URL_SEC_04_SensitiveQueryParamsAndIgnoredDomains_BlockedUnlessExplicitOverride()
    {
        var url = "https://example.com/auth?token=abc123secret&next=/home";
        Assert.True(UrlCanonicalizer.TryParse(url, out var parsed));
        Assert.NotNull(parsed);
        Assert.True(parsed!.HasSensitiveParams);
        var tokenParam = Assert.Single(parsed.QueryParams, q => q.Key == "token");
        Assert.True(tokenParam.IsSensitive);

        var handler = new RecordingHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html><head><title>Auth Page</title></head></html>", Encoding.UTF8, "text/html")
        });

        using var svc = CreateService(handler: handler, settings: new AppSettings { UrlPreviewLoadImages = false });
        var blocked = await svc.GetPreviewAsync(url, allowSensitiveOverride: false);
        Assert.Equal(UrlPreviewStatus.BlockedByPolicy, blocked.Status);
        Assert.Equal("sensitive_query_param", blocked.ErrorCode);
        Assert.Equal(0, handler.RequestCount);

        // Explicit user override allows fetch
        var allowed = await svc.GetPreviewAsync(url, allowSensitiveOverride: true);
        Assert.Equal(UrlPreviewStatus.Succeeded, allowed.Status);
        Assert.Equal("Auth Page", allowed.Title);
        Assert.Equal(1, handler.RequestCount);

        // Ignored domain cannot be overridden
        var settings = new AppSettings { UrlPreviewIgnoredDomains = ["*.corp.example", "mail.example.com"] };
        using var svcIgnored = CreateService(handler: handler, settings: settings);
        var ig = await svcIgnored.GetPreviewAsync("https://wiki.corp.example/page", allowSensitiveOverride: true);
        Assert.Equal(UrlPreviewStatus.BlockedByPolicy, ig.Status);
        Assert.Equal("ignored_domain", ig.ErrorCode);
    }

    [Theory]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,<script>alert(1)</script>")]
    [InlineData("ftp://example.com/file.zip")]
    [InlineData("https://user:pass@example.com/private")]
    public void URL_SEC_05_DisallowedSchemesAndUserInfo_Rejected(string rawUrl)
    {
        Assert.False(UrlCanonicalizer.TryParse(rawUrl, out _));
        Assert.Null(ClipboardEntryViewModel.TryDetectOpenableUrl(rawUrl));
    }

    [Fact]
    public async Task URL_SEC_06_Huge5MbHtmlResponse_StopsEarlyAtClosingHead()
    {
        var head = "<!doctype html><html><head><meta property=\"og:title\" content=\"Early Head Title\"><meta name=\"description\" content=\"Stream stops right after head\"></head><body>";
        var trackingStream = new OversizedHtmlTrackingStream(Encoding.UTF8.GetBytes(head), bodyTotalBytes: 5 * 1024 * 1024);

        var meta = await HtmlMetadataExtractor.ReadAndExtractAsync(
            trackingStream,
            headerCharset: "utf-8",
            new Uri("https://example.com/huge"));

        Assert.True(meta.HeadClosedEarly);
        Assert.False(meta.TruncatedByLimit);
        Assert.Equal("Early Head Title", meta.Title);
        Assert.Equal("Stream stops right after head", meta.Description);
        Assert.True(trackingStream.TotalBytesRead <= 32 * 1024, $"Expected early stop, but read {trackingStream.TotalBytesRead} bytes");
    }

    [Fact]
    public void URL_SEC_07_GbkChineseEntitiesAndBiDiOverride_DecodedAndCleaned()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gbk = Encoding.GetEncoding("gb18030");
        var html = "<html><head><meta charset=\"gbk\"><title>中文标题 &amp; 测试 &#x4E2D; \u202Espoof\u202C</title></head></html>";
        var bytes = gbk.GetBytes(html);

        var meta = HtmlMetadataExtractor.ExtractFromBytes(bytes, headerCharset: null, new Uri("https://cn.example.com/article"));
        Assert.Equal("中文标题 & 测试 中 spoof", meta.Title);
        Assert.DoesNotContain('\u202E', meta.Title!);
        Assert.DoesNotContain('\u202C', meta.Title!);
    }

    [Fact]
    public async Task URL_SEC_08_NonHtmlPdf20Mb_ReturnsHeaderCardWithoutDownloadingBody()
    {
        var bodyRead = false;
        var handler = new RecordingHttpHandler(_ =>
        {
            var content = new CallbackStreamContent(() => bodyRead = true);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
            content.Headers.ContentLength = 20L * 1024 * 1024;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });

        using var svc = CreateService(handler: handler);
        var res = await svc.GetPreviewAsync("https://example.com/paper.pdf");

        Assert.Equal(UrlPreviewStatus.NonHtmlResource, res.Status);
        Assert.Equal("application/pdf", res.ContentType);
        Assert.Equal(20L * 1024 * 1024, res.ContentLength);
        Assert.False(bodyRead, "PDF body must NOT be downloaded");
    }

    [Fact]
    public async Task URL_SEC_09_SvgAndPixelBombImages_RejectedWhilePreservingTextCard()
    {
        // 1. Direct sanitizer tests
        var svgBytes = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>");
        var svgRes = PreviewImageSanitizer.SanitizeAndReencode(svgBytes, "image/svg+xml", isFavicon: false);
        Assert.False(svgRes.Succeeded);
        Assert.Equal("svg_blocked", svgRes.RejectionReason);

        // Minimal PNG header claiming 10000 x 10000 (pixel bomb!) without allocating 400 MB
        var bombPng = CreateTinyValidPng(16, 16);
        // Patch IHDR width/height bytes (offsets 16..23) to 10000x10000 and recompute IHDR CRC
        PatchPngDimensions(bombPng, 10000, 10000);
        var bombRes = PreviewImageSanitizer.SanitizeAndReencode(bombPng, "image/png", isFavicon: false);
        Assert.False(bombRes.Succeeded);
        Assert.Equal("pixel_bomb", bombRes.RejectionReason);

        // 2. End-to-end UrlPreviewService rejects SVG og:image, logs 8113, and still returns Succeeded text card
        var provider = new InMemoryLoggerProvider();
        var validFavicon = CreateTinyValidPng(32, 32);
        var handler = new RecordingHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(svgBytes) { Headers = { ContentType = new("image/svg+xml") } }
                };
            }

            if (req.RequestUri.AbsolutePath.EndsWith("favicon.ico", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(validFavicon) { Headers = { ContentType = new("image/png") } }
                };
            }

            const string page = """
                <html><head>
                  <meta property="og:title" content="Safe Article Title" />
                  <meta property="og:description" content="Safe description text" />
                  <meta property="og:image" content="https://example.com/evil.svg" />
                </head></html>
                """;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(page, Encoding.UTF8, "text/html")
            };
        });

        using var svc = CreateService(handler: handler, loggerProvider: provider);
        var res = await svc.GetPreviewAsync("https://example.com/article");
        Assert.Equal(UrlPreviewStatus.Succeeded, res.Status);
        Assert.Equal("Safe Article Title", res.Title);
        Assert.Null(res.ThumbnailPath);
        Assert.NotNull(res.FaviconPath);
        Assert.NotNull(svc.ResolveAssetFullPath(res.FaviconPath));
        Assert.Contains(provider.Records, r => r.EventId.Id == 8113);
    }

    [Fact]
    public async Task URL_CACHE_01_TrackingParamVariations_HitSameCacheEntryWithoutRefetch()
    {
        var handler = new RecordingHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("favicon.ico", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html><head><title>Canonical Post</title></head></html>", Encoding.UTF8, "text/html")
            };
        });

        using var svc = CreateService(handler: handler);
        var r1 = await svc.GetPreviewAsync("https://blog.example.com/post/42?utm_source=twitter&id=9#sec1");
        Assert.Equal(UrlPreviewStatus.Succeeded, r1.Status);
        Assert.Equal("Canonical Post", r1.Title);
        var requestsAfterFirst = handler.RequestCount;

        // Same article with different utm_source and different fragment -> MUST hit cache!
        var r2 = await svc.GetPreviewAsync("https://blog.example.com/post/42?id=9&utm_source=wechat&fbclid=xyz#sec2");
        Assert.Equal(UrlPreviewStatus.Succeeded, r2.Status);
        Assert.Equal(r1.UrlHash, r2.UrlHash);
        Assert.Equal(requestsAfterFirst, handler.RequestCount);

        // Tracking cleanup SpecialPaste transform works cleanly
        var cleaned = SpecialPasteTransformer.Transform(
            "https://blog.example.com/post/42?utm_source=twitter&id=9&fbclid=abc#sec1",
            SpecialPasteTransform.CleanUrlTrackingParams);
        Assert.Equal("https://blog.example.com/post/42?id=9#sec1", cleaned);
    }

    [Fact]
    public async Task URL_PRIV_01_DebugLogsNeverContainFullUrlPathQueryOrPageTitle()
    {
        const string secretPath = "SUPER_SECRET_PATH_9921";
        const string secretQuery = "SECRET_QUERY_VAL_8812";
        const string secretTitle = "CONFIDENTIAL_DOC_TITLE_7733";
        var provider = new InMemoryLoggerProvider();
        var handler = new RecordingHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("favicon.ico", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"<html><head><title>{secretTitle}</title></head></html>", Encoding.UTF8, "text/html")
            };
        });

        using var svc = CreateService(handler: handler, loggerProvider: provider);
        var res = await svc.GetPreviewAsync($"https://docs.example.com/{secretPath}?ref={secretQuery}");
        Assert.Equal(UrlPreviewStatus.Succeeded, res.Status);
        Assert.Equal(secretTitle, res.Title);

        Assert.NotEmpty(provider.Records);
        Assert.All(provider.Records, r =>
        {
            Assert.DoesNotContain(secretPath, r.Message);
            Assert.DoesNotContain(secretQuery, r.Message);
            Assert.DoesNotContain(secretTitle, r.Message);
            foreach (var v in r.Properties.Values)
            {
                var s = v?.ToString() ?? string.Empty;
                Assert.DoesNotContain(secretPath, s);
                Assert.DoesNotContain(secretQuery, s);
                Assert.DoesNotContain(secretTitle, s);
            }
        });
    }

    [Fact]
    public async Task CacheMaintenance_PrunesExpiredRowsOrphanFilesAndClearsAll()
    {
        var cacheDir = Path.Combine(_tempDir, "maint_cache");
        Directory.CreateDirectory(cacheDir);
        var repo = CreateRepo("maint.db");
        var now = DateTimeOffset.UtcNow;

        // Seed one expired row + one live row + one orphan PNG
        File.WriteAllBytes(Path.Combine(cacheDir, "expired_thumb.png"), CreateTinyValidPng(16, 16));
        File.WriteAllBytes(Path.Combine(cacheDir, "live_thumb.png"), CreateTinyValidPng(16, 16));
        File.WriteAllBytes(Path.Combine(cacheDir, "orphan_junk.png"), CreateTinyValidPng(16, 16));

        await repo.UpsertAsync(new UrlPreviewRecord
        {
            UrlHash = "hash_expired",
            CanonicalUrl = "https://old.example.com",
            Host = "old.example.com",
            Status = UrlPreviewStatus.Succeeded,
            ThumbnailPath = "expired_thumb.png",
            FetchedAtUtc = now.AddDays(-10),
            ExpiresAtUtc = now.AddDays(-1),
            LastAccessedAtUtc = now.AddDays(-10)
        });
        await repo.UpsertAsync(new UrlPreviewRecord
        {
            UrlHash = "hash_live",
            CanonicalUrl = "https://live.example.com",
            Host = "live.example.com",
            Status = UrlPreviewStatus.Succeeded,
            ThumbnailPath = "live_thumb.png",
            FetchedAtUtc = now,
            ExpiresAtUtc = now.AddDays(7),
            LastAccessedAtUtc = now
        });

        using var svc = new UrlPreviewService(repo, () => new AppSettings(), cacheDir);
        await svc.PruneCacheAsync();

        Assert.Null(await repo.GetByHashAsync("hash_expired"));
        Assert.NotNull(await repo.GetByHashAsync("hash_live"));
        Assert.False(File.Exists(Path.Combine(cacheDir, "expired_thumb.png")));
        Assert.False(File.Exists(Path.Combine(cacheDir, "orphan_junk.png")));
        Assert.True(File.Exists(Path.Combine(cacheDir, "live_thumb.png")));

        var stats = await svc.GetCacheStatsAsync();
        Assert.Equal(1, stats.EntryCount);
        Assert.True(stats.TotalBytes > 0);

        await svc.ClearCacheAsync();
        var afterClear = await svc.GetCacheStatsAsync();
        Assert.Equal(0, afterClear.EntryCount);
        Assert.Equal(0, afterClear.TotalBytes);
    }

    [Fact]
    public void UrlCanonicalizer_DetectsKnownSitesIdnSpoofingAndExtractsUrlsFromProse()
    {
        Assert.True(UrlCanonicalizer.TryParse("https://github.com/AvaloniaUI/Avalonia/pull/12345", out var gh));
        Assert.Equal("GitHub PR #12345", gh!.KnownSiteBadge);

        Assert.True(UrlCanonicalizer.TryParse("https://arxiv.org/abs/2401.12345", out var arx));
        Assert.Equal("arXiv 论文 2401.12345", arx!.KnownSiteBadge);

        // Mixed Latin + Cyrillic homograph Punycode domain (xn--pple-43d.com = аpple.com)
        Assert.True(UrlCanonicalizer.TryParse("https://xn--pple-43d.com/login", out var spoof));
        Assert.True(spoof!.HasIdnSpoofingRisk);
        Assert.Equal("xn--pple-43d.com", spoof.DisplayHost);

        // Extract up to 3 deduplicated URLs from prose, stripping trailing punctuation
        var prose = "See https://github.com/a/b, also https://arxiv.org/abs/1234.5678. And (https://nuget.org/packages/Foo) and https://example.org/4th";
        var extracted = UrlExtractionHelper.ExtractUrls(prose, maxUrls: 3);
        Assert.Equal(3, extracted.Count);
        Assert.Equal("https://github.com/a/b", extracted[0].OriginalUrl);
        Assert.Equal("https://arxiv.org/abs/1234.5678", extracted[1].OriginalUrl);
        Assert.Equal("https://nuget.org/packages/Foo", extracted[2].OriginalUrl);
    }

    private SqliteUrlPreviewRepository CreateRepo(string dbName)
    {
        var factory = new SqliteConnectionFactory(Path.Combine(_tempDir, dbName), pooling: false);
        return new SqliteUrlPreviewRepository(factory);
    }

    private UrlPreviewService CreateService(
        HttpMessageHandler handler,
        AppSettings? settings = null,
        InMemoryLoggerProvider? loggerProvider = null)
    {
        var repo = CreateRepo($"url_{Guid.NewGuid():N}.db");
        var cacheDir = Path.Combine(_tempDir, $"cache_{Guid.NewGuid():N}");
        return new UrlPreviewService(
            repo,
            () => settings ?? new AppSettings(),
            cacheDir,
            logger: loggerProvider?.CreateLogger<UrlPreviewService>(),
            customMessageHandler: handler);
    }

    private static byte[] CreateTinyValidPng(int w, int h)
    {
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.SteelBlue);
        using var snap = surface.Snapshot();
        using var data = snap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static void PatchPngDimensions(byte[] png, int width, int height)
    {
        // IHDR chunk starts at offset 8: [4 len][4 "IHDR"][4 width][4 height]...
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16, 4), width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20, 4), height);
    }

    private sealed class RecordingHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _factory;
        public int RequestCount { get; private set; }

        public RecordingHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> factory)
            => _factory = factory;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromResult(_factory(request));
        }
    }

    private sealed class OversizedHtmlTrackingStream : Stream
    {
        private readonly byte[] _prefix;
        private readonly long _totalLength;
        private long _pos;

        public long TotalBytesRead => _pos;

        public OversizedHtmlTrackingStream(byte[] prefix, long bodyTotalBytes)
        {
            _prefix = prefix;
            _totalLength = prefix.Length + bodyTotalBytes;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _totalLength;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pos >= _totalLength) return 0;
            var toRead = (int)Math.Min(count, _totalLength - _pos);
            for (var i = 0; i < toRead; i++)
            {
                var idx = _pos + i;
                buffer[offset + i] = idx < _prefix.Length ? _prefix[idx] : (byte)'A';
            }

            _pos += toRead;
            return toRead;
        }
    }

    private sealed class CallbackStreamContent : HttpContent
    {
        private readonly Action _onRead;
        public CallbackStreamContent(Action onRead) => _onRead = onRead;

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            _onRead();
            return Task.CompletedTask;
        }

        protected override Task<Stream> CreateContentReadStreamAsync()
        {
            _onRead();
            return Task.FromResult<Stream>(new MemoryStream());
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 20L * 1024 * 1024;
            return true;
        }
    }
}
