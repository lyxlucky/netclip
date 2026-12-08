using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AwesomeAssertions;
using Microsoft.Data.Sqlite;
using NetClip.App.Services.Latex;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Storage;
using NetClip.Infrastructure.Sync;
using NetClip.Infrastructure.UrlPreview;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using SkiaSharp;
using Xunit;

namespace NetClip.Tests.Performance;

[CollectionDefinition("PerformanceBenchmarks", DisableParallelization = true)]
public sealed class PerformanceBenchmarksCollectionDefinition;

[Trait(TestCategories.Key, TestCategories.Performance)]
[Collection("PerformanceBenchmarks")]
public sealed class PerformanceAndScalabilityTests
{
    private readonly ITestOutputHelper _output;

    public PerformanceAndScalabilityTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task SqliteRepository_5000Entries_MeetsIngestionQueryStatsAndMaintenanceLatencySlas()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"NetClip_PerfDb_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var dbPath = Path.Combine(tempDir, "perf5k.db");
            var factory = new SqliteConnectionFactory(dbPath, pooling: true);
            var repo = new SqliteClipboardRepository(factory);
            await repo.InitializeAsync();

            const int totalEntries = 5_000;
            var now = DateTimeOffset.UtcNow;

            // 1. Bulk ingestion benchmark (5,000 diverse entries inside batched transaction / repository upserts)
            // Use direct repository UpsertAsync for first 500 to measure real single-clip commit latency,
            // and fast WAL seed for the remaining 4,500 so the 5,000-row query benchmark runs quickly and deterministically.
            var singleUpsertLatencies = new List<double>(200);
            for (var i = 0; i < 200; i++)
            {
                var text = BuildSampleEntryText(i);
                var ts = Stopwatch.GetTimestamp();
                await repo.UpsertAsync(new ClipboardEntry
                {
                    ContentType = ClipboardContentType.Text,
                    SemanticKind = i % 5 == 0 ? SemanticClipKind.Code : SemanticClipKind.Text,
                    ContentHash = ContentHashHelper.ComputeTextHash(text),
                    TextContent = text,
                    PreviewText = ContentHashHelper.BuildCompactTextPreview(text),
                    ByteSize = Encoding.UTF8.GetByteCount(text),
                    SourceApp = i % 3 == 0 ? "Code.exe" : "chrome.exe",
                    IsPinned = i < 10,
                    CreatedAtUtc = now.AddSeconds(-i),
                    LastUsedAtUtc = now.AddSeconds(-i)
                }, promoteOnDuplicate: false);
                singleUpsertLatencies.Add(Stopwatch.GetElapsedTime(ts).TotalMilliseconds);
            }

            // Seed remaining 4,800 entries inside a single SQLite transaction (exercises triggers + FTS5 trigram indexing)
            var bulkSeedSw = Stopwatch.StartNew();
            await using (var conn = await factory.CreateOpenConnectionAsync())
            await using (var tx = (SqliteTransaction)await conn.BeginTransactionAsync())
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO clipboard_entries (
                        content_type, semantic_kind, content_hash, text_content, preview_text,
                        byte_size, source_app, is_pinned, never_auto_delete, paste_count,
                        created_at_utc, last_used_at_utc
                    ) VALUES (
                        0, @sk, @hash, @txt, @prev,
                        @sz, @app, 0, 0, @pc,
                        @created, @used
                    );
                    """;
                var pSk = cmd.Parameters.Add("@sk", SqliteType.Integer);
                var pHash = cmd.Parameters.Add("@hash", SqliteType.Text);
                var pTxt = cmd.Parameters.Add("@txt", SqliteType.Text);
                var pPrev = cmd.Parameters.Add("@prev", SqliteType.Text);
                var pSz = cmd.Parameters.Add("@sz", SqliteType.Integer);
                var pApp = cmd.Parameters.Add("@app", SqliteType.Text);
                var pPc = cmd.Parameters.Add("@pc", SqliteType.Integer);
                var pCreated = cmd.Parameters.Add("@created", SqliteType.Text);
                var pUsed = cmd.Parameters.Add("@used", SqliteType.Text);

                for (var i = 200; i < totalEntries; i++)
                {
                    var text = BuildSampleEntryText(i);
                    var iso = now.AddSeconds(-i).ToString("O");
                    pSk.Value = (int)(i % 5 == 0 ? SemanticClipKind.Code : SemanticClipKind.Text);
                    pHash.Value = ContentHashHelper.ComputeTextHash(text);
                    pTxt.Value = text;
                    pPrev.Value = ContentHashHelper.BuildCompactTextPreview(text);
                    pSz.Value = Encoding.UTF8.GetByteCount(text);
                    pApp.Value = i % 3 == 0 ? "Code.exe" : (i % 3 == 1 ? "chrome.exe" : "WindowsTerminal.exe");
                    pPc.Value = i % 17;
                    pCreated.Value = iso;
                    pUsed.Value = iso;
                    await cmd.ExecuteNonQueryAsync();
                }

                await tx.CommitAsync();
            }

            bulkSeedSw.Stop();

            // 2. Measure query latencies across 20 runs each at 5,000 rows
            var browseMs = await MeasureLatenciesAsync(20, async () =>
            {
                var r = await repo.QueryAsync(new ClipboardQuery { Limit = 100, Offset = 0 });
                r.Count.Should().Be(100);
            });

            var ftsCjkMs = await MeasureLatenciesAsync(20, async () =>
            {
                var r = await repo.QueryAsync(new ClipboardQuery { SearchText = "高性能检索", Limit = 50 });
                r.Should().NotBeEmpty();
            });

            var ftsEnMs = await MeasureLatenciesAsync(20, async () =>
            {
                var r = await repo.QueryAsync(new ClipboardQuery { SearchText = "SQLite WAL", Limit = 50 });
                r.Should().NotBeEmpty();
            });

            var statsMs = await MeasureLatenciesAsync(20, async () =>
            {
                var s = await repo.GetStatsAsync();
                s.TotalCount.Should().Be(totalEntries);
            });

            var regexMs = await MeasureLatenciesAsync(5, async () =>
            {
                var r = await repo.QueryAsync(new ClipboardQuery
                {
                    SearchText = @"entry #49\d\d",
                    MatchMode = SearchMatchMode.Regex,
                    Limit = 50
                });
                r.Should().NotBeEmpty();
            });

            // 3. Measure retention pruning (5000 -> 1000) & VACUUM
            var pruneSw = Stopwatch.StartNew();
            _ = await repo.PruneOverflowAsync(1000);
            pruneSw.Stop();

            var vacuumSw = Stopwatch.StartNew();
            await repo.VacuumAsync();
            vacuumSw.Stop();

            var finalStats = await repo.GetStatsAsync();
            finalStats.TotalCount.Should().Be(1010); // 1000 unprotected + 10 pinned

            var dbSizeKb = new FileInfo(dbPath).Length / 1024.0;

            _output.WriteLine($"[SQLite 5K] SingleUpsert(n=200): p50={Percentile(singleUpsertLatencies, 50):F2}ms p95={Percentile(singleUpsertLatencies, 95):F2}ms");
            _output.WriteLine($"[SQLite 5K] BulkTxSeed(4800+FTS5): {bulkSeedSw.ElapsedMilliseconds}ms ({4800.0 / Math.Max(0.001, bulkSeedSw.Elapsed.TotalSeconds):F0} rows/s)");
            _output.WriteLine($"[SQLite 5K] Browse(100):   p50={Percentile(browseMs, 50):F2}ms p95={Percentile(browseMs, 95):F2}ms");
            _output.WriteLine($"[SQLite 5K] FTS5-CJK(50):  p50={Percentile(ftsCjkMs, 50):F2}ms p95={Percentile(ftsCjkMs, 95):F2}ms");
            _output.WriteLine($"[SQLite 5K] FTS5-EN(50):   p50={Percentile(ftsEnMs, 50):F2}ms p95={Percentile(ftsEnMs, 95):F2}ms");
            _output.WriteLine($"[SQLite 5K] StatsCover:    p50={Percentile(statsMs, 50):F2}ms p95={Percentile(statsMs, 95):F2}ms");
            _output.WriteLine($"[SQLite 5K] Regex(50):     p50={Percentile(regexMs, 50):F2}ms p95={Percentile(regexMs, 95):F2}ms");
            _output.WriteLine($"[SQLite 5K] Prune(5k->1k): {pruneSw.ElapsedMilliseconds}ms | Vacuum: {vacuumSw.ElapsedMilliseconds}ms | DB={dbSizeKb:F1} KB");

            // Generous CI-safe SLAs catching severe regressions (enforced strictly outside Coverlet instrumentation)
            PerformanceSlaHelper.EnforceMaxMilliseconds(Percentile(browseMs, 95), 150, "SQLite 5K Browse p95", _output.WriteLine);
            PerformanceSlaHelper.EnforceMaxMilliseconds(Percentile(ftsCjkMs, 95), 200, "SQLite 5K FTS5-CJK p95", _output.WriteLine);
            PerformanceSlaHelper.EnforceMaxMilliseconds(Percentile(ftsEnMs, 95), 200, "SQLite 5K FTS5-EN p95", _output.WriteLine);
            PerformanceSlaHelper.EnforceMaxMilliseconds(Percentile(statsMs, 95), 100, "SQLite 5K StatsCover p95", _output.WriteLine);
            PerformanceSlaHelper.EnforceMaxMilliseconds(pruneSw.Elapsed.TotalMilliseconds, 15_000, "SQLite 5K Prune", _output.WriteLine);
            PerformanceSlaHelper.EnforceMaxMilliseconds(vacuumSw.Elapsed.TotalMilliseconds, 8_000, "SQLite 5K Vacuum", _output.WriteLine);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task CoreHotPaths_MeetThroughputAndZeroLohAllocationBudgets()
    {
        // 1. Streaming SHA-256 on 4 MB Unicode text: verify ZERO LOH byte[] allocation!
        var sb = new StringBuilder(4 * 1024 * 1024);
        while (sb.Length < 4 * 1024 * 1024)
        {
            sb.Append("NetClip 剪贴板零LOH流式哈希性能基线 🚀 0123456789abcdef\n");
        }

        var text4Mb = sb.ToString();
        _ = ContentHashHelper.ComputeTextHash("warmup");

        var hashAllocBefore = GC.GetAllocatedBytesForCurrentThread();
        var hashSw = Stopwatch.StartNew();
        var hash = ContentHashHelper.ComputeTextHash(text4Mb);
        hashSw.Stop();
        var hashAlloc = GC.GetAllocatedBytesForCurrentThread() - hashAllocBefore;

        hash.Length.Should().Be(64);
        hashAlloc.Should().BeLessThan(256 * 1024, "streaming SHA-256 must not allocate full UTF-8 byte[] on LOH");
        PerformanceSlaHelper.EnforceMaxMilliseconds(hashSw.Elapsed.TotalMilliseconds, 500, "SHA-256(4MB)", _output.WriteLine);

        // 2. UrlCanonicalizer throughput (10,000 URLs)
        const string sampleUrl = "https://github.com/AvaloniaUI/Avalonia/issues/12345?utm_source=perf&utm_medium=ci&fbclid=xyz&page=2#top";
        var urlSw = Stopwatch.StartNew();
        for (var i = 0; i < 10_000; i++)
        {
            UrlCanonicalizer.TryParse(sampleUrl, out var parsed).Should().BeTrue();
            parsed!.TrackingParamCount.Should().Be(3);
        }

        urlSw.Stop();
        var urlsPerSec = 10_000.0 / Math.Max(0.001, urlSw.Elapsed.TotalSeconds);

        // 3. SyntaxTokenizer on 40 KB C# code (50 iterations)
        var csharp40Kb = string.Concat(Enumerable.Repeat(
            "public sealed class Worker { // comment\n  public async Task<int> RunAsync(string q) => q == \"ok\" ? 42 : 0;\n}\n",
            360));
        var tokAllocBefore = GC.GetAllocatedBytesForCurrentThread();
        var tokSw = Stopwatch.StartNew();
        for (var i = 0; i < 50; i++)
        {
            SyntaxTokenizer.Tokenize(csharp40Kb, SemanticClipKind.Code).Count.Should().BeGreaterThan(100);
        }

        tokSw.Stop();
        var tokAvgAllocKb = (GC.GetAllocatedBytesForCurrentThread() - tokAllocBefore) / (50.0 * 1024.0);
        var tokAvgMs = tokSw.Elapsed.TotalMilliseconds / 50.0;

        // 3b. Zero-string-allocation SyntaxTokenizer.TokenizeSpans on 40 KB C# code
        var spanAllocBefore = GC.GetAllocatedBytesForCurrentThread();
        var spanSw = Stopwatch.StartNew();
        IReadOnlyList<SyntaxTokenSpan> lastSpans = Array.Empty<SyntaxTokenSpan>();
        for (var i = 0; i < 50; i++)
        {
            lastSpans = SyntaxTokenizer.TokenizeSpans(csharp40Kb, SemanticClipKind.Code);
            lastSpans.Count.Should().BeGreaterThan(100);
        }

        spanSw.Stop();
        var spanAvgAllocKb = (GC.GetAllocatedBytesForCurrentThread() - spanAllocBefore) / (50.0 * 1024.0);
        var spanAvgMs = spanSw.Elapsed.TotalMilliseconds / 50.0;
        spanAvgAllocKb.Should().BeLessThan(128.0, "TokenizeSpans must avoid per-token heap string allocations");
        _output.WriteLine($"[Core] SyntaxTokenizer.TokenizeSpans(40KB C#): {spanAvgMs:F2}ms/op, Alloc={spanAvgAllocKb:F1} KB/op");

        // 4. TextDiffService on 600x600 lines (worst-case DP bound)
        var left600 = string.Join('\n', Enumerable.Range(0, 600).Select(i => $"line {i}: alpha beta gamma"));
        var right600 = string.Join('\n', Enumerable.Range(0, 600).Select(i => i % 7 == 0 ? $"line {i}: DELTA" : $"line {i}: alpha beta gamma"));
        var diffSw = Stopwatch.StartNew();
        var diff = TextDiffService.ComputeUnifiedDiff(left600, right600);
        diffSw.Stop();
        diff.WasTruncated.Should().BeFalse();

        // 5. HtmlMetadataExtractor early </head> abort on 512 KB response stream
        var headBytes = Encoding.UTF8.GetBytes("<html><head><title>Fast Head</title><meta property=\"og:description\" content=\"Early stop\"></head><body>");
        var bodyPadding = new byte[512 * 1024];
        Array.Fill(bodyPadding, (byte)'x');
        var combinedHtml = new byte[headBytes.Length + bodyPadding.Length];
        Buffer.BlockCopy(headBytes, 0, combinedHtml, 0, headBytes.Length);
        Buffer.BlockCopy(bodyPadding, 0, combinedHtml, headBytes.Length, bodyPadding.Length);

        var htmlSw = Stopwatch.StartNew();
        using var ms = new MemoryStream(combinedHtml, writable: false);
        var meta = await HtmlMetadataExtractor.ReadAndExtractAsync(ms, "utf-8", new Uri("https://example.com/perf"));
        htmlSw.Stop();
        meta.HeadClosedEarly.Should().BeTrue();
        meta.BytesRead.Should().BeLessThanOrEqualTo(16 * 1024, "streaming parser must abort immediately after </head>");

        _output.WriteLine($"[Core] SHA256(4MB): {hashSw.Elapsed.TotalMilliseconds:F2}ms, Alloc={hashAlloc:N0} B");
        _output.WriteLine($"[Core] UrlCanonicalizer: {urlsPerSec:F0} URLs/s ({urlSw.Elapsed.TotalMilliseconds:F1}ms / 10k)");
        _output.WriteLine($"[Core] SyntaxTokenizer(40KB C#): {tokAvgMs:F2}ms/op, Alloc={tokAvgAllocKb:F1} KB/op");
        _output.WriteLine($"[Core] TextDiff(600x600): {diffSw.Elapsed.TotalMilliseconds:F2}ms");
        _output.WriteLine($"[Core] HtmlMetadataExtractor(early </head>): {htmlSw.Elapsed.TotalMilliseconds:F2}ms, BytesRead={meta.BytesRead}");

        PerformanceSlaHelper.EnforceMaxMilliseconds(urlSw.Elapsed.TotalMilliseconds, 3000, "UrlCanonicalizer(10k)", _output.WriteLine);
        PerformanceSlaHelper.EnforceMaxMilliseconds(tokAvgMs, 100, "SyntaxTokenizer(40KB)", _output.WriteLine);
        PerformanceSlaHelper.EnforceMaxMilliseconds(diffSw.Elapsed.TotalMilliseconds, 250, "TextDiff(600x600)", _output.WriteLine);
    }

    [Fact]
    public async Task LanSyncService_LoopbackEncryptedThroughputAndHandshakeLatency_MeetSlas()
    {
        await using var wsServer = await NetClipWorkspaceFixture.CreateAsync("LanPerfSrv");
        await using var wsClient = await NetClipWorkspaceFixture.CreateAsync("LanPerfCli");

        var port = GetFreeLoopbackPort();
        var sharedKey = LanCryptoHelper.GenerateRandomSharedKey();

        await using var server = wsServer.CreateLanSyncService();
        await using var client = wsClient.CreateLanSyncService();

        await server.StartAsync(port, sharedKey, "PERF-SERVER");
        server.IsRunning.Should().BeTrue();

        var peer = await client.AddOrUpdatePeerAsync(new LanPeer
        {
            DeviceName = "PERF-SERVER",
            Host = "127.0.0.1",
            Port = port,
            SharedKey = sharedKey,
            IsEnabled = true,
            Direction = LanSyncDirection.Bidirectional
        });

        // Warmup PBKDF2 key cache
        var warmup = await client.TestHandshakeAsync("127.0.0.1", port, sharedKey);
        warmup.Success.Should().BeTrue();

        // 1. Measure 10 consecutive ECDHE-PSK mutual handshakes
        var hsLatencies = await MeasureLatenciesAsync(10, async () =>
        {
            var r = await client.TestHandshakeAsync("127.0.0.1", port, sharedKey);
            r.Success.Should().BeTrue();
        });

        // 2. Measure 20 encrypted text clip transfers end-to-end (ECDHE + AES-256-GCM + SQLite ingest + ACK)
        var textLatencies = new List<double>(20);
        for (var i = 0; i < 20; i++)
        {
            var entry = await wsClient.HistoryService.CreateManualTextClipAsync($"LAN perf text payload #{i} {Guid.NewGuid():N}");
            var ts = Stopwatch.GetTimestamp();
            var ok = await client.SendClipToPeerAsync(peer, entry!);
            textLatencies.Add(Stopwatch.GetElapsedTime(ts).TotalMilliseconds);
            ok.Succeeded.Should().BeTrue(ok.ErrorMessage ?? string.Empty);
        }

        // 3. Measure binary NC3B encrypted PNG transfer using a realistic noisy 512x512 PNG (~500 KB - 1 MB)
        var bigPng = CreateNoisyPng(512, 512);
        var imgHash = ContentHashHelper.ComputeImageHash(bigPng);
        var savedImgPath = await wsClient.ImageStorage.SavePngAsync(imgHash, bigPng);
        var imgEntry = await wsClient.ClipboardRepository.UpsertAsync(new ClipboardEntry
        {
            ContentType = ClipboardContentType.Image,
            SemanticKind = SemanticClipKind.Image,
            ContentHash = imgHash,
            PreviewText = "[512x512 Noisy PNG]",
            ImagePath = savedImgPath,
            ImageWidth = 512,
            ImageHeight = 512,
            ByteSize = bigPng.Length,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            LastUsedAtUtc = DateTimeOffset.UtcNow
        });

        var imgSw = Stopwatch.StartNew();
        var imgOk = await client.SendClipToPeerAsync(peer, imgEntry);
        imgSw.Stop();
        imgOk.Succeeded.Should().BeTrue(imgOk.ErrorMessage ?? string.Empty);

        var mbPerSec = (bigPng.Length / (1024.0 * 1024.0)) / Math.Max(0.001, imgSw.Elapsed.TotalSeconds);
        _output.WriteLine($"[LAN v3] Handshake(n=10): p50={Percentile(hsLatencies, 50):F2}ms p95={Percentile(hsLatencies, 95):F2}ms");
        _output.WriteLine($"[LAN v3] TextPush(n=20):  p50={Percentile(textLatencies, 50):F2}ms p95={Percentile(textLatencies, 95):F2}ms");
        _output.WriteLine($"[LAN v3] BinaryPNG({bigPng.Length:N0} B): {imgSw.Elapsed.TotalMilliseconds:F2}ms ({mbPerSec:F2} MB/s)");

        PerformanceSlaHelper.EnforceMaxMilliseconds(Percentile(hsLatencies, 95), 500, "LAN v3 Handshake p95", _output.WriteLine);
        PerformanceSlaHelper.EnforceMaxMilliseconds(Percentile(textLatencies, 50), 1_000, "LAN v3 TextPush p50", _output.WriteLine);
        PerformanceSlaHelper.EnforceMaxMilliseconds(Percentile(textLatencies, 95), 2_500, "LAN v3 TextPush p95", _output.WriteLine);
        PerformanceSlaHelper.EnforceMaxMilliseconds(imgSw.Elapsed.TotalMilliseconds, 5_000, "LAN v3 BinaryPNG", _output.WriteLine);
    }

    [Fact]
    public async Task LatexRenderCache_ProvidesFastCacheHitsAndStrictLruMemoryCap()
    {
        var renderer = new SkiaLatexRenderer();
        var cache = new AsyncLatexRenderCache(renderer, maxEntries: 16);
        var opts = new LatexRenderOptions();
        const string formula = @"\int_{-\infty}^{\infty} e^{-x^2}\,dx = \sqrt{\pi}";

        // Cold render
        var coldSw = Stopwatch.StartNew();
        var cold = await cache.RenderAsync(formula, opts);
        coldSw.Stop();
        cold.Succeeded.Should().BeTrue();
        cold.PngBytes.Should().NotBeNullOrEmpty();

        // Warm cache hits (100x)
        var hitSw = Stopwatch.StartNew();
        for (var i = 0; i < 100; i++)
        {
            var hit = await cache.RenderAsync(formula, opts);
            hit.Succeeded.Should().BeTrue();
        }

        hitSw.Stop();
        var avgHitUs = hitSw.Elapsed.TotalMicroseconds / 100.0;

        // Eviction bound: render 40 distinct formulas through a maxEntries=16 cache
        for (var i = 0; i < 40; i++)
        {
            var r = await cache.RenderAsync($@"x_{{{i}}} + \frac{{{i + 1}}}{{2}}", opts);
            r.Succeeded.Should().BeTrue();
        }

        cache.CachedCount.Should().BeLessThanOrEqualTo(16, "LRU cache must strictly enforce maxEntries cap");
        _output.WriteLine($"[LaTeX] Cold render: {coldSw.Elapsed.TotalMilliseconds:F2}ms | Warm cache hit avg: {avgHitUs:F1}us | Final CachedCount={cache.CachedCount}/16");
        PerformanceSlaHelper.EnforceMaxMicroseconds(avgHitUs, 5_000, "LaTeX warm cache hit avg", _output.WriteLine);
    }

    [Fact]
    public async Task DataTransferService_500EntryZipExportAndImport_MeetsThroughputSla()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"NetClip_ZipPerf_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            // Use pooling: true to match production App.axaml.cs SQLite configuration
            var srcFactory = new SqliteConnectionFactory(Path.Combine(tempDir, "src.db"), pooling: true);
            var dstFactory = new SqliteConnectionFactory(Path.Combine(tempDir, "dst.db"), pooling: true);
            var srcRepo = new SqliteClipboardRepository(srcFactory);
            var dstRepo = new SqliteClipboardRepository(dstFactory);
            await srcRepo.InitializeAsync();
            await dstRepo.InitializeAsync();

            var srcImg = new LocalImageStorageService(Path.Combine(tempDir, "src_img"));
            var dstImg = new LocalImageStorageService(Path.Combine(tempDir, "dst_img"));
            var srcTransfer = new DataTransferService(srcRepo, srcImg);
            var dstTransfer = new DataTransferService(dstRepo, dstImg);

            for (var i = 0; i < 500; i++)
            {
                await srcRepo.UpsertAsync(new ClipboardEntry
                {
                    ContentType = ClipboardContentType.Text,
                    SemanticKind = SemanticClipKind.Text,
                    ContentHash = ContentHashHelper.ComputeTextHash($"zip-perf-entry-{i}"),
                    TextContent = $"ZIP Backup Performance Entry #{i} — 中文与ASCII混合内容",
                    PreviewText = $"ZIP Backup Performance Entry #{i}",
                    ByteSize = 64,
                    CreatedAtUtc = DateTimeOffset.UtcNow.AddSeconds(-i),
                    LastUsedAtUtc = DateTimeOffset.UtcNow.AddSeconds(-i)
                }, promoteOnDuplicate: false);
            }

            var zipPath = Path.Combine(tempDir, "perf500.ncbak");
            var expSw = Stopwatch.StartNew();
            var exported = await srcTransfer.ExportZipAsync(zipPath);
            expSw.Stop();
            exported.Should().Be(500);

            var impSw = Stopwatch.StartNew();
            var imported = await dstTransfer.ImportAsync(zipPath);
            impSw.Stop();
            imported.ImportedEntries.Should().Be(500);

            var zipKb = new FileInfo(zipPath).Length / 1024.0;
            _output.WriteLine($"[Backup 500] ExportZip: {expSw.ElapsedMilliseconds}ms ({zipKb:F1} KB) | ImportZip: {impSw.ElapsedMilliseconds}ms");
            PerformanceSlaHelper.EnforceMaxMilliseconds(expSw.Elapsed.TotalMilliseconds, 5000, "Backup 500 ExportZip", _output.WriteLine);
            PerformanceSlaHelper.EnforceMaxMilliseconds(impSw.Elapsed.TotalMilliseconds, 8000, "Backup 500 ImportZip", _output.WriteLine);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static string BuildSampleEntryText(int index)
        => index % 10 == 0
            ? $"中文三元组高性能检索样本 #{index} Avalonia Fluent 工作台剪贴板同步测试数据"
            : $"Sample developer clipboard entry #{index} with dotnet build and SQLite WAL FTS5 indexing";

    private static async Task<List<double>> MeasureLatenciesAsync(int iterations, Func<Task> action)
    {
        var results = new List<double>(iterations);
        for (var i = 0; i < iterations; i++)
        {
            var ts = Stopwatch.GetTimestamp();
            await action();
            results.Add(Stopwatch.GetElapsedTime(ts).TotalMilliseconds);
        }

        return results;
    }

    private static double Percentile(List<double> values, double percentile)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        if (sorted.Length == 0) return 0;
        var idx = (int)Math.Ceiling(percentile / 100.0 * sorted.Length) - 1;
        return sorted[Math.Clamp(idx, 0, sorted.Length - 1)];
    }

    private static byte[] CreateNoisyPng(int width, int height)
    {
        using var bmp = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        var rng = new Random(42);
        var pixels = new byte[width * height * 4];
        rng.NextBytes(pixels);
        for (var i = 3; i < pixels.Length; i += 4)
        {
            pixels[i] = 255;
        }

        System.Runtime.InteropServices.Marshal.Copy(pixels, 0, bmp.GetPixels(), pixels.Length);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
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
