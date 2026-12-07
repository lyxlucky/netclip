using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using NetClip.App.ViewModels;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Storage;
using NetClip.Infrastructure.UrlPreview;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using SkiaSharp;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Security)]
[Trait(TestCategories.Key, TestCategories.Integration)]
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
        var provider = new TestInMemoryLoggerProvider();
        var handler = new RecordingHttpHandler(_ => throw new InvalidOperationException("Must NEVER hit network for blocked SSRF URL"));
        using var svc = CreateService(handler: handler, loggerProvider: provider);

        var res = await svc.GetPreviewAsync(url);

        Assert.Equal(UrlPreviewStatus.BlockedByPolicy, res.Status);
        Assert.Equal(0, handler.RequestCount);
        Assert.Contains(provider.Entries, r => r.EventId.Id == 8110 && r.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task URL_SEC_03_DnsRebindingAndPrivateDnsResolution_BlockedByConnectCallback()
    {
        var provider = new TestInMemoryLoggerProvider();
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
        Assert.Contains(provider.Entries, r => r.EventId.Id == 8110);
    }

    [Fact]
    public async Task URL_SEC_03_Redirects_BlockSsrfDowngradeAndExcessHops()
    {
        var provider = new TestInMemoryLoggerProvider();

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
        var provider = new TestInMemoryLoggerProvider();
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
        Assert.Contains(provider.Entries, r => r.EventId.Id == 8113);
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
        var provider = new TestInMemoryLoggerProvider();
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

        Assert.NotEmpty(provider.Entries);
        Assert.All(provider.Entries, r =>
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

    [Fact]
    public async Task URL_CACHE_02_LegacySchemaV9DatabaseUpgradesToV10WithoutDataLossAndPreservesFts5()
    {
        var dbPath = Path.Combine(_tempDir, "legacy_v9.db");
        var factory = new SqliteConnectionFactory(dbPath, pooling: false);

        // 1. Seed a realistic legacy database and roll back schema version to v9 (without url_previews table)
        var initialRepo = new SqliteClipboardRepository(factory);
        await initialRepo.InitializeAsync();

        var legacyText = new ClipboardEntry
        {
            ContentType = ClipboardContentType.Text,
            SemanticKind = SemanticClipKind.Text,
            ContentHash = "legacy-hash-text-01",
            TextContent = "老版本中文检索验证内容 NetClipLegacyToken",
            PreviewText = "老版本中文检索验证内容 NetClipLegacyToken",
            ByteSize = 54,
            SourceApp = "Code",
            CreatedAtUtc = DateTimeOffset.UtcNow.AddDays(-2),
            LastUsedAtUtc = DateTimeOffset.UtcNow.AddDays(-2)
        };
        var legacyLink = new ClipboardEntry
        {
            ContentType = ClipboardContentType.Text,
            SemanticKind = SemanticClipKind.Link,
            ContentHash = "legacy-hash-link-02",
            TextContent = "https://github.com/lyxlucky/netclip",
            PreviewText = "https://github.com/lyxlucky/netclip",
            ByteSize = 35,
            SourceApp = "msedge",
            CreatedAtUtc = DateTimeOffset.UtcNow.AddDays(-1),
            LastUsedAtUtc = DateTimeOffset.UtcNow.AddDays(-1)
        };
        var legacyLatex = new ClipboardEntry
        {
            ContentType = ClipboardContentType.Text,
            SemanticKind = SemanticClipKind.Latex,
            ContentHash = "legacy-hash-latex-03",
            TextContent = @"$$E = mc^2$$",
            PreviewText = @"$$E = mc^2$$",
            ByteSize = 12,
            SourceApp = "obsidian",
            CreatedAtUtc = DateTimeOffset.UtcNow,
            LastUsedAtUtc = DateTimeOffset.UtcNow
        };
        await initialRepo.UpsertAsync(legacyText);
        await initialRepo.UpsertAsync(legacyLink);
        await initialRepo.UpsertAsync(legacyLatex);

        await using (var downgradeConn = await factory.CreateOpenConnectionAsync())
        {
            await using var cmd = downgradeConn.CreateCommand();
            cmd.CommandText = """
                DROP TABLE IF EXISTS url_previews;
                PRAGMA user_version = 9;
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        // 2. Re-open fresh repository to trigger v9 -> v10 migration
        var upgradedFactory = new SqliteConnectionFactory(dbPath, pooling: false);
        await using (var conn = await upgradedFactory.CreateOpenConnectionAsync())
        {
            await SchemaMigrator.MigrateAsync(conn);

            await using var verCmd = conn.CreateCommand();
            verCmd.CommandText = "PRAGMA user_version;";
            var version = Convert.ToInt32(await verCmd.ExecuteScalarAsync());
            Assert.Equal(SchemaMigrator.LatestSchemaVersion, version);

            await using var tblCmd = conn.CreateCommand();
            tblCmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='url_previews';";
            Assert.Equal(1L, Convert.ToInt64(await tblCmd.ExecuteScalarAsync()));

            await using var idxCmd = conn.CreateCommand();
            idxCmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='index' AND name IN ('idx_url_previews_expires', 'idx_url_previews_last_accessed');";
            Assert.Equal(2L, Convert.ToInt64(await idxCmd.ExecuteScalarAsync()));

            await using var integrityCmd = conn.CreateCommand();
            integrityCmd.CommandText = "PRAGMA integrity_check;";
            Assert.Equal("ok", Convert.ToString(await integrityCmd.ExecuteScalarAsync()));
        }

        // 3. Verify zero data loss, FTS5 trigram search still works, and stats reflect Link + Latex counts
        var upgradedRepo = new SqliteClipboardRepository(upgradedFactory);
        var ftsHits = await upgradedRepo.QueryAsync(new ClipboardQuery { SearchText = "中文检索" });
        Assert.Single(ftsHits);
        Assert.Equal("legacy-hash-text-01", ftsHits[0].ContentHash);

        var stats = await upgradedRepo.GetStatsAsync();
        Assert.Equal(3, stats.TotalCount);
        Assert.Equal(1, stats.LinkCount);
        Assert.Equal(1, stats.LatexCount);
    }

    [Fact]
    public async Task DataTransferService_ExportsDoNotIncludeUrlPreviewCacheOrMetadata()
    {
        var dataDir = Path.Combine(_tempDir, "transfer_iso");
        var imagesDir = Path.Combine(dataDir, "images");
        var urlCacheDir = Path.Combine(dataDir, "cache", "url_previews");
        Directory.CreateDirectory(imagesDir);
        Directory.CreateDirectory(urlCacheDir);

        var dbPath = Path.Combine(dataDir, "netclip.db");
        var factory = new SqliteConnectionFactory(dbPath, pooling: false);
        var repo = new SqliteClipboardRepository(factory);
        await repo.InitializeAsync();
        var urlRepo = new SqliteUrlPreviewRepository(factory);

        await repo.UpsertAsync(new ClipboardEntry
        {
            ContentType = ClipboardContentType.Text,
            SemanticKind = SemanticClipKind.Link,
            ContentHash = "export-link-hash",
            TextContent = "https://example.com/public-doc",
            PreviewText = "https://example.com/public-doc",
            ByteSize = 30,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            LastUsedAtUtc = DateTimeOffset.UtcNow
        });

        var thumbName = "secret_preview_thumb.png";
        await File.WriteAllBytesAsync(Path.Combine(urlCacheDir, thumbName), CreateTinyValidPng(16, 16));
        await urlRepo.UpsertAsync(new UrlPreviewRecord
        {
            UrlHash = "preview-cache-row-1",
            CanonicalUrl = "https://example.com/public-doc",
            Host = "example.com",
            Status = UrlPreviewStatus.Succeeded,
            Title = "SHOULD_NEVER_EXPORT_PREVIEW_TITLE",
            Description = "SHOULD_NEVER_EXPORT_PREVIEW_DESC",
            ThumbnailPath = thumbName,
            FetchedAtUtc = DateTimeOffset.UtcNow,
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(7),
            LastAccessedAtUtc = DateTimeOffset.UtcNow
        });

        var imgStorage = new LocalImageStorageService(imagesDir);
        var transfer = new DataTransferService(repo, imgStorage);

        var jsonPath = Path.Combine(_tempDir, "export.json");
        var ncbakPath = Path.Combine(_tempDir, "export.ncbak");
        var jsonCount = await transfer.ExportJsonAsync(jsonPath);
        var bakCount = await transfer.ExportZipAsync(ncbakPath);

        Assert.Equal(1, jsonCount);
        Assert.Equal(1, bakCount);

        var jsonText = await File.ReadAllTextAsync(jsonPath);
        Assert.DoesNotContain("SHOULD_NEVER_EXPORT_PREVIEW_TITLE", jsonText, StringComparison.Ordinal);
        Assert.DoesNotContain("SHOULD_NEVER_EXPORT_PREVIEW_DESC", jsonText, StringComparison.Ordinal);
        Assert.DoesNotContain(thumbName, jsonText, StringComparison.Ordinal);

        using var zip = ZipFile.OpenRead(ncbakPath);
        Assert.DoesNotContain(zip.Entries, e => e.FullName.Contains("url_previews", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(zip.Entries, e => e.FullName.Contains(thumbName, StringComparison.OrdinalIgnoreCase));
        var manifestEntry = zip.GetEntry("manifest.json");
        Assert.NotNull(manifestEntry);
        using var reader = new StreamReader(manifestEntry!.Open(), Encoding.UTF8);
        var manifestJson = await reader.ReadToEndAsync();
        Assert.DoesNotContain("SHOULD_NEVER_EXPORT_PREVIEW_TITLE", manifestJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConnectCallback_AntiDnsRebinding_BlocksLoopbackResolvedHostnameWithoutTcpConnect()
    {
        var acceptedCount = 0;
        await using var server = new LoopbackHttpMockServer(_ =>
        {
            Interlocked.Increment(ref acceptedCount);
            return MockHttpResponse.Html("<html><head><title>ShouldNeverReach</title></head></html>");
        });

        var dbPath = Path.Combine(_tempDir, "rebind.db");
        var factory = new SqliteConnectionFactory(dbPath, pooling: false);
        await using (var conn = await factory.CreateOpenConnectionAsync())
        {
            await SchemaMigrator.MigrateAsync(conn);
        }

        var urlRepo = new SqliteUrlPreviewRepository(factory);
        var cacheDir = Path.Combine(_tempDir, "rebind_cache");
        var loggerProvider = new TestInMemoryLoggerProvider();

        // Public-looking domain resolves to 127.0.0.1 via DNS -> real SocketsHttpHandler.ConnectCallback must block it!
        using var service = new UrlPreviewService(
            urlRepo,
            () => new AppSettings { UrlPreviewFetchMode = UrlPreviewFetchMode.OnSelect, UrlPreviewBlockPrivateNetworks = true },
            cacheDir,
            logger: loggerProvider.CreateLogger<UrlPreviewService>(),
            dnsResolver: (_, _) => Task.FromResult(new[] { IPAddress.Loopback }),
            enforceConnectIpCheck: true);

        var result = await service.GetPreviewAsync($"http://rebind-attack.example.test:{server.Port}/secret");

        Assert.Equal(UrlPreviewStatus.BlockedByPolicy, result.Status);
        Assert.Equal("loopback", result.ErrorCode);
        Assert.Equal(0, acceptedCount);
        Assert.Contains(loggerProvider.Entries, e => e.EventId.Id == 8110);
    }

    [Fact]
    public async Task LoopbackHttpMockServer_EndToEnd_RedirectsGbkHeadEarlyCloseSanitizedImagesNegativeCacheAndStatelessHeaders()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gbk = Encoding.GetEncoding("GBK");
        var validThumbPng = CreateTinyValidPng(240, 120);
        var validFaviconPng = CreateTinyValidPng(32, 32);

        var receivedCookies = new List<string>();
        var receivedReferers = new List<string>();
        var forbiddenHits = 0;

        await using var server = new LoopbackHttpMockServer(req =>
        {
            if (req.Headers.TryGetValue("cookie", out var cookie)) receivedCookies.Add(cookie);
            if (req.Headers.TryGetValue("referer", out var referer)) receivedReferers.Add(referer);

            return req.Path switch
            {
                "/redirect-start" => MockHttpResponse.Redirect(302, "/gbk-article"),
                "/gbk-article" => MockHttpResponse.Raw(
                    200,
                    "text/html; charset=gbk",
                    gbk.GetBytes(
                        """
                        <html><head>
                        <meta property="og:title" content="实机环回中文标题 &amp; 测试" />
                        <meta property="og:description" content="流式解析与图片净化验证" />
                        <meta property="og:image" content="/assets/thumb.png" />
                        <link rel="icon" href="/assets/fav.png" />
                        </head><body>ok</body></html>
                        """)),
                "/assets/thumb.png" => MockHttpResponse.Raw(200, "image/png", validThumbPng),
                "/assets/fav.png" => MockHttpResponse.Raw(200, "image/png", validFaviconPng),
                "/svg-cover-page" => MockHttpResponse.Html(
                    """
                    <html><head>
                    <meta property="og:title" content="SVG Blocked Page" />
                    <meta property="og:image" content="/assets/evil.svg" />
                    </head><body>ok</body></html>
                    """),
                "/assets/evil.svg" => MockHttpResponse.Raw(
                    200,
                    "image/svg+xml",
                    Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script></svg>")),
                "/flaky-403" => Interlocked.Increment(ref forbiddenHits) == 1
                    ? MockHttpResponse.Raw(403, "text/plain", Encoding.UTF8.GetBytes("Forbidden"))
                    : MockHttpResponse.Html("<html><head><title>Recovered After Refresh</title></head><body>ok</body></html>"),
                _ => MockHttpResponse.Raw(404, "text/plain", Encoding.UTF8.GetBytes("Not Found"))
            };
        });

        var dbPath = Path.Combine(_tempDir, "e2e_loopback.db");
        var factory = new SqliteConnectionFactory(dbPath, pooling: false);
        await using (var conn = await factory.CreateOpenConnectionAsync())
        {
            await SchemaMigrator.MigrateAsync(conn);
        }

        var urlRepo = new SqliteUrlPreviewRepository(factory);
        var cacheDir = Path.Combine(_tempDir, "e2e_loopback_cache");
        var settings = new AppSettings
        {
            UrlPreviewFetchMode = UrlPreviewFetchMode.OnSelect,
            UrlPreviewLoadImages = true,
            UrlPreviewBlockPrivateNetworks = true
        };

        // Use real SocketsHttpHandler routed to local loopback mock server (enforceConnectIpCheck: false only for loopback test target)
        using var service = new UrlPreviewService(
            urlRepo,
            () => settings,
            cacheDir,
            dnsResolver: (_, _) => Task.FromResult(new[] { IPAddress.Loopback }),
            enforceConnectIpCheck: false);

        // 1. Real 302 redirect -> GBK HTML + real PNG thumbnail + real PNG favicon over real TCP
        var r1 = await service.GetPreviewAsync($"http://mock-preview.example.test:{server.Port}/redirect-start");
        Assert.Equal(UrlPreviewStatus.Succeeded, r1.Status);
        Assert.Equal("实机环回中文标题 & 测试", r1.Title);
        Assert.Equal("流式解析与图片净化验证", r1.Description);
        Assert.EndsWith("/gbk-article", r1.FinalUrl, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(r1.ThumbnailPath));
        Assert.False(string.IsNullOrWhiteSpace(r1.FaviconPath));
        Assert.True(File.Exists(service.ResolveAssetFullPath(r1.ThumbnailPath)!));
        Assert.True(File.Exists(service.ResolveAssetFullPath(r1.FaviconPath)!));

        // 2. Real SVG og:image is blocked while HTML metadata still succeeds
        var rSvg = await service.GetPreviewAsync($"http://mock-preview.example.test:{server.Port}/svg-cover-page");
        Assert.Equal(UrlPreviewStatus.Succeeded, rSvg.Status);
        Assert.Equal("SVG Blocked Page", rSvg.Title);
        Assert.Null(rSvg.ThumbnailPath);

        // 3. Real 403 -> cached as negative failure (no extra hit on second call), RefreshPreviewAsync bypasses negative cache -> succeeds!
        var rFail1 = await service.GetPreviewAsync($"http://mock-preview.example.test:{server.Port}/flaky-403");
        Assert.Equal(UrlPreviewStatus.Failed, rFail1.Status);
        Assert.Equal(403, rFail1.HttpStatusCode);
        Assert.Equal(1, Volatile.Read(ref forbiddenHits));

        var rFail2 = await service.GetPreviewAsync($"http://mock-preview.example.test:{server.Port}/flaky-403");
        Assert.Equal(UrlPreviewStatus.Failed, rFail2.Status);
        Assert.Equal(1, Volatile.Read(ref forbiddenHits)); // Negative cache hit!

        var rRecovered = await service.RefreshPreviewAsync($"http://mock-preview.example.test:{server.Port}/flaky-403");
        Assert.Equal(UrlPreviewStatus.Succeeded, rRecovered.Status);
        Assert.Equal("Recovered After Refresh", rRecovered.Title);
        Assert.Equal(2, Volatile.Read(ref forbiddenHits));

        // 4. Stateless client guarantee: zero Cookie / Referer headers ever sent
        Assert.Empty(receivedCookies);
        Assert.Empty(receivedReferers);
    }

    private sealed record MockHttpRequest(string Method, string Path, IReadOnlyDictionary<string, string> Headers);

    private sealed record MockHttpResponse(int StatusCode, string ContentType, byte[] Body, string? Location = null)
    {
        public static MockHttpResponse Html(string html) =>
            new(200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(html));

        public static MockHttpResponse Raw(int statusCode, string contentType, byte[] body) =>
            new(statusCode, contentType, body);

        public static MockHttpResponse Redirect(int statusCode, string location) =>
            new(statusCode, "text/plain", Array.Empty<byte>(), location);
    }

    private sealed class LoopbackHttpMockServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly Func<MockHttpRequest, MockHttpResponse> _handler;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;

        public int Port { get; }

        public LoopbackHttpMockServer(Func<MockHttpRequest, MockHttpResponse> handler)
        {
            _handler = handler;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient? client = null;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                    _ = Task.Run(() => HandleClientAsync(client, _cts.Token));
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch
                {
                    client?.Dispose();
                }
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
        {
            using (client)
            {
                try
                {
                    await using var stream = client.GetStream();
                    var headerBytes = new MemoryStream();
                    var buf = new byte[1024];
                    while (headerBytes.Length < 16384)
                    {
                        var read = await stream.ReadAsync(buf, ct).ConfigureAwait(false);
                        if (read <= 0) return;
                        headerBytes.Write(buf, 0, read);
                        var textSoFar = Encoding.ASCII.GetString(headerBytes.GetBuffer(), 0, (int)headerBytes.Length);
                        if (textSoFar.Contains("\r\n\r\n", StringComparison.Ordinal)) break;
                    }

                    var rawHeader = Encoding.ASCII.GetString(headerBytes.ToArray());
                    var lines = rawHeader.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                    if (lines.Length == 0) return;

                    var parts = lines[0].Split(' ');
                    var method = parts.Length > 0 ? parts[0] : "GET";
                    var path = parts.Length > 1 ? parts[1] : "/";
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (var i = 1; i < lines.Length; i++)
                    {
                        var colon = lines[i].IndexOf(':');
                        if (colon > 0)
                        {
                            headers[lines[i][..colon].Trim().ToLowerInvariant()] = lines[i][(colon + 1)..].Trim();
                        }
                    }

                    var resp = _handler(new MockHttpRequest(method, path, headers));
                    var sb = new StringBuilder();
                    sb.Append($"HTTP/1.1 {resp.StatusCode} OK\r\n");
                    sb.Append($"Content-Type: {resp.ContentType}\r\n");
                    sb.Append($"Content-Length: {resp.Body.Length}\r\n");
                    if (!string.IsNullOrEmpty(resp.Location))
                    {
                        sb.Append($"Location: {resp.Location}\r\n");
                    }
                    sb.Append("Connection: close\r\n\r\n");

                    var headBytes = Encoding.ASCII.GetBytes(sb.ToString());
                    await stream.WriteAsync(headBytes, ct).ConfigureAwait(false);
                    if (resp.Body.Length > 0)
                    {
                        await stream.WriteAsync(resp.Body, ct).ConfigureAwait(false);
                    }
                    await stream.FlushAsync(ct).ConfigureAwait(false);
                }
                catch
                {
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            try { await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
            _cts.Dispose();
        }
    }

    private SqliteUrlPreviewRepository CreateRepo(string dbName)
    {
        var factory = new SqliteConnectionFactory(Path.Combine(_tempDir, dbName), pooling: false);
        return new SqliteUrlPreviewRepository(factory);
    }

    private UrlPreviewService CreateService(
        HttpMessageHandler handler,
        AppSettings? settings = null,
        TestInMemoryLoggerProvider? loggerProvider = null)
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
