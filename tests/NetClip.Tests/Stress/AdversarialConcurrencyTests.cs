using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AwesomeAssertions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Storage;
using NetClip.Infrastructure.Sync;
using NetClip.Infrastructure.UrlPreview;
using NetClip.TestKit.Fakes;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Stress;

[Trait(TestCategories.Key, TestCategories.Integration)]
[Trait(TestCategories.Key, TestCategories.Security)]
public sealed class AdversarialConcurrencyTests
{
    [Fact]
    public async Task ClipboardHistoryService_WithstandsConcurrentCaptureQueryPinDeleteRestoreStorm()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"NetClip_StressDb_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var dbPath = Path.Combine(tempDir, "stress.db");
            var factory = new SqliteConnectionFactory(dbPath, pooling: true);
            var repo = new SqliteClipboardRepository(factory);
            var settingsRepo = new SqliteSettingsRepository(factory);
            var imageStorage = new LocalImageStorageService(Path.Combine(tempDir, "images"));
            var gateway = new FakeClipboardGateway();
            var fg = SubstituteFactory.CreateForegroundWindowService();
            using var history = new ClipboardHistoryService(repo, settingsRepo, imageStorage, gateway, fg);
            await history.InitializeAsync();

            var errors = new System.Collections.Concurrent.ConcurrentBag<Exception>();

            // 12 concurrent tasks hammering writes, reads, pins, deletes, restores, and settings updates
            var tasks = Enumerable.Range(0, 12).Select(workerId => Task.Run(async () =>
            {
                try
                {
                    for (var i = 0; i < 8; i++)
                    {
                        var created = await history.CreateManualTextClipAsync($"worker-{workerId}-clip-{i}-{Guid.NewGuid():N}");
                        if (created is not null)
                        {
                            if (i % 2 == 0)
                            {
                                await history.TogglePinAsync(created.Id, true);
                            }

                            var results = await history.QueryAsync(new ClipboardQuery { SearchText = $"worker-{workerId}", Limit = 20 });
                            results.Should().NotBeNull();

                            if (i % 3 == 0)
                            {
                                var snapshot = await history.DeleteWithUndoAsync(created.Id);
                                if (snapshot is not null)
                                {
                                    await history.RestoreDeletedEntriesAsync([snapshot]);
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    errors.Add(ex);
                }
            })).ToArray();

            await Task.WhenAll(tasks);

            errors.Should().BeEmpty("Concurrent WAL operations must never throw SQLITE_BUSY/SQLITE_LOCKED or race exceptions");
            var finalStats = await history.GetStatsAsync();
            finalStats.TotalCount.Should().BeGreaterThanOrEqualTo(96);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task LanSyncService_SurvivesMalformedPacketAndOversizedPreAuthFlood_ThenAcceptsLegitHandshake()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("LanDosStress");
        var port = GetFreeLoopbackPort();
        var sharedKey = LanCryptoHelper.GenerateRandomSharedKey();

        await using var server = ws.CreateLanSyncService();
        await server.StartAsync(port, sharedKey, "STRESS-SERVER");
        server.IsRunning.Should().BeTrue();

        // Fire 8 concurrent hostile TCP clients: bad magic, oversized NC3H pre-auth claim (16 MB), truncated header, random bytes
        var attackTasks = Enumerable.Range(0, 8).Select(i => Task.Run(async () =>
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, port);
            using var stream = tcp.GetStream();

            switch (i % 4)
            {
                case 0:
                    // Bogus magic + 64MB claimed length
                    var bogus = new byte[8];
                    Encoding.ASCII.GetBytes("EVIL").CopyTo(bogus, 0);
                    BinaryPrimitives.WriteInt32BigEndian(bogus.AsSpan(4, 4), 64 * 1024 * 1024);
                    await stream.WriteAsync(bogus);
                    break;

                case 1:
                    // Valid NC3H handshake magic claiming 16MB (> 4KB pre-auth limit)
                    var oversize = new byte[8];
                    Encoding.ASCII.GetBytes("NC3H").CopyTo(oversize, 0);
                    BinaryPrimitives.WriteInt32BigEndian(oversize.AsSpan(4, 4), 16 * 1024 * 1024);
                    await stream.WriteAsync(oversize);
                    break;

                case 2:
                    // Truncated 3-byte frame then abrupt close
                    await stream.WriteAsync(new byte[] { 0x4E, 0x43, 0x33 });
                    break;

                default:
                    // Random garbage bytes
                    var junk = new byte[128];
                    Random.Shared.NextBytes(junk);
                    await stream.WriteAsync(junk);
                    break;
            }

            await stream.FlushAsync();
        })).ToArray();

        await Task.WhenAll(attackTasks);

        // Server must still be alive and immediately complete a legitimate ECDHE-PSK handshake
        server.IsRunning.Should().BeTrue();
        await using var client = ws.CreateLanSyncService();
        var handshake = await client.TestHandshakeAsync("127.0.0.1", port, sharedKey);
        handshake.Success.Should().BeTrue("Legitimate peer handshake must succeed immediately after hostile packet flood");
        handshake.RemoteDeviceName.Should().Be("STRESS-SERVER");
    }

    [Fact]
    public async Task UrlPreviewService_DeduplicatesConcurrentFetches_AndBlocksDowngradeLoopAndSsrfRedirects()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("UrlStress");
        var outboundHits = 0;

        using var handler = new FakeHttpMessageHandler(async (req, ct) =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("herd.example.com", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref outboundHits);
                await Task.Delay(60, ct);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "<html><head><title>Dedup OK</title></head><body>ok</body></html>",
                        Encoding.UTF8,
                        "text/html")
                };
            }

            if (url.Contains("downgrade.example.com", StringComparison.Ordinal))
            {
                var resp = new HttpResponseMessage(HttpStatusCode.Found);
                resp.Headers.Location = new Uri("http://downgrade.example.com/plain");
                return resp;
            }

            if (url.Contains("loop-a.example.com", StringComparison.Ordinal))
            {
                var resp = new HttpResponseMessage(HttpStatusCode.Found);
                resp.Headers.Location = new Uri("https://loop-b.example.com/");
                return resp;
            }

            if (url.Contains("loop-b.example.com", StringComparison.Ordinal))
            {
                var resp = new HttpResponseMessage(HttpStatusCode.Found);
                resp.Headers.Location = new Uri("https://loop-a.example.com/");
                return resp;
            }

            if (url.Contains("ssrf-redir.example.com", StringComparison.Ordinal))
            {
                var resp = new HttpResponseMessage(HttpStatusCode.Found);
                resp.Headers.Location = new Uri("https://127.0.0.1/secret-admin");
                return resp;
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var svc = new UrlPreviewService(
            ws.UrlPreviewRepository,
            () => ws.HistoryService.CurrentSettings with { UrlPreviewLoadImages = false },
            ws.UrlPreviewCacheDirectory,
            customMessageHandler: handler);

        // 1. Thundering herd: 10 concurrent calls for identical URL collapse into a single outbound HTTP request
        var herdTasks = Enumerable.Range(0, 10)
            .Select(_ => svc.GetPreviewAsync("https://herd.example.com/article?utm_source=stress"))
            .ToArray();
        var herdResults = await Task.WhenAll(herdTasks);
        herdResults.Should().OnlyContain(r => r.Status == UrlPreviewStatus.Succeeded && r.Title == "Dedup OK");
        outboundHits.Should().Be(1, "Concurrent fetches for the same canonical URL must be deduplicated in-flight");

        // 2. HTTPS -> HTTP protocol downgrade redirect must be blocked
        var downgrade = await svc.GetPreviewAsync("https://downgrade.example.com/start");
        downgrade.Status.Should().Be(UrlPreviewStatus.BlockedByPolicy);
        downgrade.ErrorCode.Should().Be("redirect_downgrade");

        // 3. Redirect loop must be detected and terminated cleanly
        var loop = await svc.GetPreviewAsync("https://loop-a.example.com/");
        loop.Status.Should().Be(UrlPreviewStatus.Failed);
        loop.ErrorCode.Should().BeOneOf("redirect_loop", "too_many_redirects");

        // 4. Redirect to loopback IP (127.0.0.1) must be blocked by SSRF guard
        var ssrf = await svc.GetPreviewAsync("https://ssrf-redir.example.com/");
        ssrf.Status.Should().Be(UrlPreviewStatus.BlockedByPolicy);
    }

    private static int GetFreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
