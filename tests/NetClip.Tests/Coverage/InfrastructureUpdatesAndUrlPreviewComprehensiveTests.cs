using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using AwesomeAssertions;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Updates;
using NetClip.Infrastructure.UrlPreview;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Fakes;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Coverage;

[Trait(TestCategories.Key, TestCategories.Unit)]
[Trait(TestCategories.Key, TestCategories.Security)]
public sealed class InfrastructureUpdatesAndUrlPreviewComprehensiveTests
{
    [Fact]
    public async Task GitHubUpdateCheckService_CoversDownloadErrorsCancellationCapabilityAndLaunchPlan()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"NetClip_UpdCov_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var payload = "MZ"u8.ToArray().Concat(Enumerable.Repeat((byte)0x41, 2048)).ToArray();
            var expectedHash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            var asset = new UpdateAssetInfo(
                FileName: "NetClip-Setup-2.0.0-win-x64.exe",
                DownloadUrl: "https://github.com/lyxlucky/netclip/releases/download/v2.0.0/NetClip-Setup-2.0.0-win-x64.exe",
                SizeBytes: payload.Length,
                ExpectedSha256: expectedHash);
            var validCheck = new UpdateCheckResult(
                Succeeded: true,
                HasUpdate: true,
                CurrentVersion: "1.0.0",
                LatestVersion: "2.0.0",
                ReleaseUrl: "https://github.com/lyxlucky/netclip/releases/tag/v2.0.0",
                ReleaseNotes: "notes",
                Message: "update",
                InstallerAsset: asset,
                ChecksumsUrl: "https://github.com/lyxlucky/netclip/releases/download/v2.0.0/SHA256SUMS.txt");

            // 1. Guard failures: !Succeeded, oversized asset, untrusted ChecksumsUrl
            using var simpleHandler = new FakeHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
            using var simpleClient = new HttpClient(simpleHandler);
            var svc = new GitHubUpdateCheckService(
                currentVersion: "1.0.0",
                httpClient: simpleClient,
                updatesStagingDirectory: tempDir,
                installCapabilityDetector: () => new UpdateInstallCapability(UpdateInstallMode.InnoUser, true, false, tempDir, "ok"));

            (await svc.DownloadAndVerifyUpdateAsync(validCheck with { Succeeded = false })).Succeeded.Should().BeFalse();
            (await svc.DownloadAndVerifyUpdateAsync(validCheck with { InstallerAsset = asset with { SizeBytes = GitHubUpdateCheckService.MaxInstallerBytes + 1 } })).Succeeded.Should().BeFalse();
            (await svc.DownloadAndVerifyUpdateAsync(validCheck with
            {
                InstallerAsset = asset with { ExpectedSha256 = null },
                ChecksumsUrl = "https://evil.example.com/SHA256SUMS.txt"
            })).Succeeded.Should().BeFalse();

            // 2. REGRESSION: Cancellation during ChecksumsUrl fetch returns failed UpdateDownloadResult (does NOT throw!)
            using var cancelChecksumCts = new CancellationTokenSource();
            using var cancelChecksumHandler = new FakeHttpMessageHandler((_, ct) =>
            {
                cancelChecksumCts.Cancel();
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            });
            using var cancelChecksumClient = new HttpClient(cancelChecksumHandler);
            var cancelChecksumSvc = new GitHubUpdateCheckService(
                currentVersion: "1.0.0",
                httpClient: cancelChecksumClient,
                updatesStagingDirectory: tempDir);
            var canceledChecksumResult = await cancelChecksumSvc.DownloadAndVerifyUpdateAsync(
                validCheck with { InstallerAsset = asset with { ExpectedSha256 = null } },
                ct: cancelChecksumCts.Token);
            canceledChecksumResult.Succeeded.Should().BeFalse();

            // 3. Corrupt cached installer is deleted and re-downloaded with indeterminate ContentLength (null)
            var versionDir = Path.Combine(tempDir, "2.0.0");
            Directory.CreateDirectory(versionDir);
            var cachedFile = Path.Combine(versionDir, asset.FileName);
            await File.WriteAllBytesAsync(cachedFile, "CORRUPT_OLD_CACHE"u8.ToArray());

            using var okHandler = new FakeHttpMessageHandler((_, _) =>
            {
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new NonSeekableMemoryStream(payload))
                };
                return Task.FromResult(resp);
            });
            using var okClient = new HttpClient(okHandler);
            var okSvc = new GitHubUpdateCheckService("1.0.0", httpClient: okClient, updatesStagingDirectory: tempDir);
            var progressReports = new List<UpdateDownloadProgress>();
            var redownloaded = await okSvc.DownloadAndVerifyUpdateAsync(
                validCheck,
                new SynchronousProgress<UpdateDownloadProgress>(progressReports.Add));
            redownloaded.Succeeded.Should().BeTrue();
            progressReports.Should().NotBeEmpty();

            // 4. HTTP 500 & ContentLength > MaxInstallerBytes & Redirect loop exceeded
            File.Delete(cachedFile);
            using var err500Handler = new FakeHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
            using var err500Client = new HttpClient(err500Handler);
            (await new GitHubUpdateCheckService("1.0.0", httpClient: err500Client, updatesStagingDirectory: tempDir)
                .DownloadAndVerifyUpdateAsync(validCheck)).Succeeded.Should().BeFalse();

            using var hugeHeaderHandler = new FakeHttpMessageHandler((_, _) =>
            {
                var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                resp.Content.Headers.ContentLength = GitHubUpdateCheckService.MaxInstallerBytes + 100;
                return Task.FromResult(resp);
            });
            using var hugeHeaderClient = new HttpClient(hugeHeaderHandler);
            (await new GitHubUpdateCheckService("1.0.0", httpClient: hugeHeaderClient, updatesStagingDirectory: tempDir)
                .DownloadAndVerifyUpdateAsync(validCheck)).Succeeded.Should().BeFalse();

            using var redirectLoopHandler = new FakeHttpMessageHandler((_, _) =>
            {
                var resp = new HttpResponseMessage(HttpStatusCode.Found);
                resp.Headers.Location = new Uri("/next-hop", UriKind.Relative);
                return Task.FromResult(resp);
            });
            using var redirectLoopClient = new HttpClient(redirectLoopHandler);
            (await new GitHubUpdateCheckService("1.0.0", httpClient: redirectLoopClient, updatesStagingDirectory: tempDir)
                .DownloadAndVerifyUpdateAsync(validCheck)).Succeeded.Should().BeFalse();

            // 5. TryCreateInstallerLaunchPlan validation paths
            var nonAutoSvc = new GitHubUpdateCheckService(
                "1.0.0",
                httpClient: simpleClient,
                updatesStagingDirectory: tempDir,
                installCapabilityDetector: () => new UpdateInstallCapability(UpdateInstallMode.Portable, false, false, tempDir, "portable"));
            nonAutoSvc.TryCreateInstallerLaunchPlan(cachedFile, 123, false, out _, out _).Should().BeFalse();
            svc.TryCreateInstallerLaunchPlan("", 123, false, out _, out _).Should().BeFalse();
            svc.TryCreateInstallerLaunchPlan(Path.Combine(tempDir, "missing.txt"), 123, false, out _, out _).Should().BeFalse();

            var badPe = Path.Combine(tempDir, "not_pe.exe");
            await File.WriteAllBytesAsync(badPe, "NOPE"u8.ToArray());
            svc.TryCreateInstallerLaunchPlan(badPe, 123, false, out _, out _).Should().BeFalse();

            var validPe = Path.Combine(tempDir, "valid_pe.exe");
            await File.WriteAllBytesAsync(validPe, payload);
            svc.TryCreateInstallerLaunchPlan(validPe, 0, launchMinimizedAfterUpdate: true, out var plan, out _).Should().BeTrue();
            plan.Should().NotBeNull();

            // 6. CleanupStaleUpdateDownloads on missing dir + DetectCurrentInstallCapability + DetectInstallCapability
            var missingStageSvc = new GitHubUpdateCheckService("1.0.0", httpClient: simpleClient, updatesStagingDirectory: Path.Combine(tempDir, "does_not_exist"));
            missingStageSvc.CleanupStaleUpdateDownloads();
            missingStageSvc.GetInstallCapability().Should().NotBeNull();

            GitHubUpdateCheckService.DetectInstallCapability(true, false, @"C:\Apps\NetClip.exe", Path.Combine(tempDir, "missing_base")).CanAutoInstall.Should().BeFalse();
            var fakeX86Dir = Path.Combine(tempDir, "pf86", "NetClip");
            Directory.CreateDirectory(fakeX86Dir);
            await File.WriteAllTextAsync(Path.Combine(fakeX86Dir, "unins000.exe"), "stub");
            GitHubUpdateCheckService.DetectInstallCapability(
                isWindows: true,
                isPortableMode: false,
                processPath: Path.Combine(fakeX86Dir, "NetClip.exe"),
                appBaseDirectory: fakeX86Dir,
                programFilesDirectory: Path.Combine(tempDir, "pf64"),
                programFilesX86Directory: Path.Combine(tempDir, "pf86")).Mode.Should().Be(UpdateInstallMode.InnoMachine);

            // Static helpers
            GitHubUpdateCheckService.IsAllowedDownloadUrl("https://custom.local/app.exe", enforceAllowedHosts: false).Should().BeTrue();
            GitHubUpdateCheckService.IsAllowedDownloadUrl("https://", enforceAllowedHosts: true).Should().BeFalse();
            GitHubUpdateCheckService.IsAllowedDownloadUrl("https://cdn.githubusercontent.com/file.exe", enforceAllowedHosts: true).Should().BeTrue();
            GitHubUpdateCheckService.TryParseSha256FromChecksumsFile("", "a.exe", out _).Should().BeFalse();
            GitHubUpdateCheckService.TryParseSha256FromChecksumsFile("zzzz  a.exe", "a.exe", out _).Should().BeFalse();
            GitHubUpdateCheckService.TryParseSha256FromChecksumsFile(new string('g', 64) + "  a.exe", "a.exe", out _).Should().BeFalse();
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup
            }
        }
    }

    [Fact]
    public async Task UrlPreviewRepository_Service_AndHtmlExtractor_CoverL2HitQuotaEvictionRedirectsAndMetadata()
    {
        await using var fx = await NetClipWorkspaceFixture.CreateAsync("InfraUrlPrev");

        // 1. SqliteUrlPreviewRepository: blank hash, TouchLastAccessedAsync, EvictOldestAsync
        (await fx.UrlPreviewRepository.GetByHashAsync("  ")).Should().BeNull();
        (await fx.UrlPreviewRepository.EvictOldestAsync(0)).Should().BeEmpty();

        var t0 = fx.TimeProvider.GetUtcNow();
        for (var i = 1; i <= 3; i++)
        {
            await fx.UrlPreviewRepository.UpsertAsync(new UrlPreviewRecord
            {
                UrlHash = $"hash_{i}",
                CanonicalUrl = $"https://example.com/{i}",
                Host = "example.com",
                Status = UrlPreviewStatus.Succeeded,
                Title = $"Title {i}",
                FaviconPath = $"fav_{i}.png",
                ThumbnailPath = $"thumb_{i}.png",
                FetchedAtUtc = t0,
                ExpiresAtUtc = t0.AddDays(7),
                LastAccessedAtUtc = t0.AddMinutes(i)
            });
        }

        // Touch hash_1 so it becomes the NEWEST accessed -> EvictOldestAsync(2) evicts hash_2 and hash_3!
        await fx.UrlPreviewRepository.TouchLastAccessedAsync("hash_1", t0.AddMinutes(99));
        var evictedAssets = await fx.UrlPreviewRepository.EvictOldestAsync(2);
        evictedAssets.Should().Contain(["fav_2.png", "thumb_2.png", "fav_3.png", "thumb_3.png"]);
        (await fx.UrlPreviewRepository.GetByHashAsync("hash_1")).Should().NotBeNull();
        (await fx.UrlPreviewRepository.GetByHashAsync("hash_2")).Should().BeNull();

        // 2. UrlPreviewService: Disabled / invalid / privacy blocked / L2 cache hit + asset verification
        var settings = new AppSettings
        {
            UrlPreviewFetchMode = UrlPreviewFetchMode.OnSelect,
            UrlPreviewLoadImages = true,
            UrlPreviewIgnoredDomains = ["blocked.internal"]
        };

        var validPng = TestPngFactory.CreateSolidPng(16, 16);
        using var handler = new FakeHttpMessageHandler((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.Contains("missing-location", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found));
            }

            if (url.Contains("bad-redirect-scheme", StringComparison.Ordinal))
            {
                var r = new HttpResponseMessage(HttpStatusCode.Found);
                r.Headers.Location = new Uri("ftp://example.com/file");
                return Task.FromResult(r);
            }

            if (url.Contains("ignored-redirect", StringComparison.Ordinal))
            {
                var r = new HttpResponseMessage(HttpStatusCode.Found);
                r.Headers.Location = new Uri("https://blocked.internal/page");
                return Task.FromResult(r);
            }

            if (url.Contains("throw-network", StringComparison.Ordinal))
            {
                throw new HttpRequestException("simulated network failure");
            }

            if (url.Contains("throw-generic", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("unexpected boom");
            }

            if (url.EndsWith(".png", StringComparison.Ordinal))
            {
                var imgResp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(validPng)
                };
                imgResp.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                return Task.FromResult(imgResp);
            }

            const string html = """
                <html><head>
                  <meta property="og:site_name" content="ExampleSite" />
                  <meta name="twitter:title" content="Twitter Title" />
                  <meta name="twitter:description" content="Twitter Desc" />
                  <meta property="og:image:secure_url" content="https://example.com/og.png" />
                  <link rel="apple-touch-icon" href="https://example.com/icon.png" />
                  <link rel="canonical" href="https://example.com/canonical" />
                </head><body>ok</body></html>
                """;
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html, Encoding.UTF8, "text/html")
            };
            return Task.FromResult(resp);
        });

        using var svc = new UrlPreviewService(
            fx.UrlPreviewRepository,
            () => settings,
            fx.UrlPreviewCacheDirectory,
            timeProvider: fx.TimeProvider,
            customMessageHandler: handler,
            enforceConnectIpCheck: false);

        svc.TryGetMemoryCached("not a url").Should().BeNull();
        svc.TryGetMemoryCached("https://blocked.internal/a").Should().BeNull();
        svc.ResolveAssetFullPath("../escape.png").Should().BeNull();
        (await svc.GetPreviewAsync("not a url")).Status.Should().Be(UrlPreviewStatus.BlockedByPolicy);

        // Fetch once -> populates L1 + L2 + saves assets on disk
        var fetched = await svc.GetPreviewAsync("https://example.com/article");
        fetched.Status.Should().Be(UrlPreviewStatus.Succeeded);
        fetched.Title.Should().Be("Twitter Title");
        fetched.ThumbnailPath.Should().NotBeNullOrWhiteSpace();
        fetched.FaviconPath.Should().NotBeNullOrWhiteSpace();

        // Invalidate L1 memory cache -> second GetPreviewAsync hits L2 SQLite cache with asset verification!
        svc.InvalidateMemoryCache();
        var l2Hit = await svc.GetPreviewAsync("https://example.com/article");
        l2Hit.Status.Should().Be(UrlPreviewStatus.Succeeded);
        l2Hit.Title.Should().Be("Twitter Title");

        // Redirect & exception error paths
        (await svc.GetPreviewAsync("https://example.com/missing-location")).ErrorCode.Should().Be("invalid_redirect");
        (await svc.GetPreviewAsync("https://example.com/bad-redirect-scheme")).ErrorCode.Should().Be("redirect_invalid_url");
        (await svc.GetPreviewAsync("https://example.com/ignored-redirect")).Status.Should().Be(UrlPreviewStatus.BlockedByPolicy);
        (await svc.GetPreviewAsync("https://example.com/throw-network")).ErrorCode.Should().Be("network_error");
        (await svc.GetPreviewAsync("https://example.com/throw-generic")).ErrorCode.Should().Be("fetch_exception");

        // Disabled mode checks
        settings = settings with { UrlPreviewFetchMode = UrlPreviewFetchMode.Disabled };
        svc.TryGetMemoryCached("https://example.com/article").Should().BeNull();
        (await svc.GetPreviewAsync("https://example.com/other")).ErrorCode.Should().Be("preview_disabled");

        // PruneCacheAsync: expired L1 memory eviction
        settings = settings with { UrlPreviewFetchMode = UrlPreviewFetchMode.OnSelect };
        fx.TimeProvider.Advance(TimeSpan.FromDays(10));
        await svc.PruneCacheAsync();
        svc.TryGetMemoryCached("https://example.com/article").Should().BeNull();

        // 3. HtmlMetadataExtractor: UTF-8 BOM, http-equiv charset, unknown charset fallback, single/unquoted attrs, >256KB truncation, dangerous URLs
        var bomHtml = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(
            """<html><head><meta http-equiv="Content-Type" content="text/html; charset=unknown-charset-xyz"><meta name='application-name' content='MyApp'><meta name=twitter:image:src content=javascript:alert(1)><link rel="icon" href="data:image/png;base64,AAA"><title>BOM Title</title></head></html>""")).ToArray();
        var extractedBom = HtmlMetadataExtractor.ExtractFromBytes(bomHtml, null, new Uri("https://example.com/page"));
        extractedBom.Title.Should().Be("BOM Title");
        extractedBom.SiteName.Should().Be("MyApp");
        extractedBom.ThumbnailUrl.Should().BeNull();
        extractedBom.FaviconUrl.Should().Be("https://example.com/favicon.ico");

        // Stream > 256 KB without </head> sets TruncatedByLimit = true
        var hugeHtml = new byte[HtmlMetadataExtractor.MaxHtmlBytes + 1024];
        Array.Fill(hugeHtml, (byte)' ');
        using var hugeStream = new MemoryStream(hugeHtml);
        var truncatedMeta = await HtmlMetadataExtractor.ReadAndExtractAsync(hugeStream, "utf-8", new Uri("https://example.com/huge"));
        truncatedMeta.TruncatedByLimit.Should().BeTrue();
    }

    private sealed class NonSeekableMemoryStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
    }

    private sealed class SynchronousProgress<T>(Action<T> callback) : IProgress<T>
    {
        public void Report(T value) => callback(value);
    }
}
