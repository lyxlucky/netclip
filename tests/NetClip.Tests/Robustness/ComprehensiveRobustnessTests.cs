using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Data.Sqlite;
using NetClip.App.Services;
using NetClip.App.Services.Latex;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Logging;
using NetClip.Infrastructure.Storage;
using NetClip.Infrastructure.Sync;
using NetClip.Infrastructure.Updates;
using NetClip.Infrastructure.UrlPreview;
using NetClip.Platform.Windows;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Fakes;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using NSubstitute;
using Xunit;

namespace NetClip.Tests.Robustness;

[Trait(TestCategories.Key, TestCategories.Robustness)]
[Trait(TestCategories.Key, TestCategories.Security)]
public sealed class ComprehensiveRobustnessTests
{
    // =========================================================================
    // 1. IMAGE & LATEX PARSING / DECOMPRESSION BOMB / INTEGER OVERFLOW HARDENING
    // =========================================================================

    [Fact]
    public void PreviewImageSanitizer_RejectsMaliciousIcoIntegerOverflow_WithoutThrowing()
    {
        // Craft a 22-byte ICO header where imageOffset + bytesInRes overflows signed 32-bit int:
        // 0x70000000 + 0x70000000 = -536,870,912 (< icoBytes.Length = 22)
        var evilIco = new byte[22];
        evilIco[0] = 0x00;
        evilIco[1] = 0x00;
        evilIco[2] = 0x01;
        evilIco[3] = 0x00;
        BinaryPrimitives.WriteUInt16LittleEndian(evilIco.AsSpan(4, 2), 1); // 1 icon entry
        BinaryPrimitives.WriteInt32LittleEndian(evilIco.AsSpan(6 + 8, 4), 0x7000_0000); // bytesInRes
        BinaryPrimitives.WriteInt32LittleEndian(evilIco.AsSpan(6 + 12, 4), 0x7000_0000); // imageOffset

        var act = () => PreviewImageSanitizer.SanitizeAndReencode(evilIco, "image/x-icon", isFavicon: true);
        var result = act.Should().NotThrow().Subject;
        result.Succeeded.Should().BeFalse();
    }

    [Fact]
    public void PreviewImageSanitizer_RejectsIcoEmbeddingPngPixelBomb_SvgMasks_AndTruncatedStreams()
    {
        // 1. ICO containing an embedded PNG declaring 12000x12000 IHDR (> 16M pixel bomb)
        var pngBomb = CreateFakePngIhdr(12000, 12000);
        var icoBomb = new byte[22 + pngBomb.Length];
        icoBomb[2] = 0x01;
        BinaryPrimitives.WriteUInt16LittleEndian(icoBomb.AsSpan(4, 2), 1);
        BinaryPrimitives.WriteInt32LittleEndian(icoBomb.AsSpan(6 + 8, 4), pngBomb.Length);
        BinaryPrimitives.WriteInt32LittleEndian(icoBomb.AsSpan(6 + 12, 4), 22);
        Buffer.BlockCopy(pngBomb, 0, icoBomb, 22, pngBomb.Length);

        var icoBombRes = PreviewImageSanitizer.SanitizeAndReencode(icoBomb, "image/x-icon", isFavicon: true);
        icoBombRes.Succeeded.Should().BeFalse();
        icoBombRes.RejectionReason.Should().Be("pixel_bomb");

        // 2. Direct PNG pixel bomb (5000x5000)
        var directBomb = PreviewImageSanitizer.SanitizeAndReencode(CreateFakePngIhdr(5000, 5000), "image/png", isFavicon: false);
        directBomb.Succeeded.Should().BeFalse();
        directBomb.RejectionReason.Should().Be("pixel_bomb");

        // 3. SVG disguised as image/png with UTF-8 BOM and XML prolog
        var disguisedSvg = Encoding.UTF8.GetBytes("\uFEFF<?xml version=\"1.0\"?><svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>");
        var svgRes = PreviewImageSanitizer.SanitizeAndReencode(disguisedSvg, "image/png", isFavicon: false);
        svgRes.Succeeded.Should().BeFalse();
        svgRes.RejectionReason.Should().Be("svg_blocked");

        // 4. Truncated headers for every allowed magic format
        byte[][] truncatedPayloads =
        [
            [],
            [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A],
            [0xFF, 0xD8, 0xFF, 0xE0],
            Encoding.ASCII.GetBytes("GIF89a"),
            Encoding.ASCII.GetBytes("RIFF\x00\x00\x00\x00WEBP"),
            [0x00, 0x00, 0x01, 0x00, 0x01, 0x00]
        ];
        foreach (var payload in truncatedPayloads)
        {
            var res = PreviewImageSanitizer.SanitizeAndReencode(payload, "application/octet-stream", isFavicon: false);
            res.Succeeded.Should().BeFalse();
        }
    }

    [Fact]
    public void SkiaLatexRenderer_ConvertPngToDib_RejectsCraftedPixelBombHeaderBeforePixelAllocation()
    {
        var bombPng = CreateFakePngIhdr(16000, 16000);
        var beforeAlloc = GC.GetAllocatedBytesForCurrentThread();
        var dib = SkiaLatexRenderer.ConvertPngToDib(bombPng);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - beforeAlloc;

        dib.Should().BeNull();
        allocated.Should().BeLessThan(8 * 1024 * 1024, "PNG pixel bomb must be rejected by header inspection before allocating pixel buffers");
        SkiaLatexRenderer.ConvertPngToDib([]).Should().BeNull();
        SkiaLatexRenderer.ConvertPngToDib(TestPngFactory.CreateCorruptedBytes()).Should().BeNull();
    }

    [Fact]
    public async Task SkiaLatexRenderer_RejectsDeeplyNestedBracesOversizedAndCancelledRequests()
    {
        var renderer = new SkiaLatexRenderer();
        var opts = new LatexRenderOptions();

        var deepNest = new string('{', LatexFormulaDetector.MaxBraceNestingDepth + 5)
                     + "x"
                     + new string('}', LatexFormulaDetector.MaxBraceNestingDepth + 5);
        var deepRes = await renderer.RenderToPngAsync(deepNest, opts);
        deepRes.Succeeded.Should().BeFalse();

        var oversized = new string('x', LatexFormulaDetector.MaxSingleFormulaChars + 10);
        var oversizeRes = await renderer.RenderToPngAsync(oversized, opts);
        oversizeRes.Succeeded.Should().BeFalse();

        var emptyRes = await renderer.RenderToPngAsync("   \t\r\n  ", opts);
        emptyRes.Succeeded.Should().BeFalse();

        var brokenSyntax = await renderer.RenderToPngAsync(@"\frac{1}{", opts);
        brokenSyntax.Succeeded.Should().BeFalse();

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var act = async () => await renderer.RenderToPngAsync(@"E = mc^2", opts, cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // =========================================================================
    // 2. ALGORITHMIC COMPLEXITY (O(N) vs O(N^2)) & ADVERSARIAL INPUT ROBUSTNESS
    // =========================================================================

    [Fact]
    public void SyntaxTokenizer_Adversarial48KbRuns_StayLinearTimeAndBoundedMemoryAcrossAllModes()
    {
        var modes = new[]
        {
            (SemanticClipKind.Code, new string(' ', SyntaxTokenizer.MaxHighlightChars)),
            (SemanticClipKind.Code, new string('+', SyntaxTokenizer.MaxHighlightChars)),
            (SemanticClipKind.Json, new string(',', SyntaxTokenizer.MaxHighlightChars)),
            (SemanticClipKind.Latex, string.Concat(Enumerable.Repeat("x + y - z ", SyntaxTokenizer.MaxHighlightChars / 10))),
            (SemanticClipKind.Cli, string.Concat(Enumerable.Repeat("arg ", SyntaxTokenizer.MaxHighlightChars / 4)))
        };

        foreach (var (kind, payload) in modes)
        {
            var beforeBytes = GC.GetAllocatedBytesForCurrentThread();
            var sw = Stopwatch.StartNew();
            var tokens = SyntaxTokenizer.Tokenize(payload, kind);
            sw.Stop();
            var allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - beforeBytes;

            tokens.Should().NotBeEmpty();
            PerformanceSlaHelper.EnforceMaxMilliseconds(sw.Elapsed.TotalMilliseconds, 150, $"SyntaxTokenizer({kind}) 48KB adversarial");
            allocatedBytes.Should().BeLessThan(12L * 1024 * 1024,
                $"SyntaxTokenizer({kind}) must not exhibit O(N^2) string concatenation bloat (allocated {allocatedBytes:N0} bytes)");
        }

        // Oversized (> 48 KB) must cleanly truncate with guard comment
        var huge = new string('a', SyntaxTokenizer.MaxHighlightChars + 5000);
        var truncatedTokens = SyntaxTokenizer.Tokenize(huge, SemanticClipKind.Code);
        truncatedTokens.Should().HaveCount(2);
        truncatedTokens[0].Text.Length.Should().Be(SyntaxTokenizer.MaxHighlightChars);
        truncatedTokens[1].Kind.Should().Be(SyntaxTokenKind.Comment);
    }

    [Fact]
    public void LatexFormulaDetector_Adversarial16KbUnclosedDelimiters_StayLinearAndFast()
    {
        var cases = new[]
        {
            string.Concat(Enumerable.Repeat(@"\(", 8192)),
            string.Concat(Enumerable.Repeat(@"\[", 8192)),
            string.Concat(Enumerable.Repeat(@"\begin{align}", 1200)),
            string.Concat(Enumerable.Repeat("$$ ", 5400)),
            string.Concat(Enumerable.Repeat("$x ", 5400)),
            "public " + string.Concat(Enumerable.Repeat("sealed static ", 140)) + "notaclass"
        };

        foreach (var payload in cases)
        {
            var sw = Stopwatch.StartNew();
            var result = LatexFormulaDetector.Analyze(payload, autoDetectBareLatex: true);
            sw.Stop();

            result.Should().NotBeNull();
            PerformanceSlaHelper.EnforceMaxMilliseconds(sw.Elapsed.TotalMilliseconds, 150, $"LatexFormulaDetector 16KB adversarial (len={payload.Length})");
        }
    }

    [Fact]
    public void TemplateExpander_And_SpecialPasteTransformer_SurviveExtremePayloadsAndNeverRecurse()
    {
        // Recursive placeholder inside clipboard text must NOT be expanded a second time
        var expanded = TemplateExpander.Expand(
            "Clip={{clipboard}} Date={{date:yyyy}} Invalid={{date:%%%}} Rand={{random:999}} Neg={{random:-5}} Unknown={{noop}}",
            currentClipboardText: "{{date}} $1 $$ {{uuid}}");
        expanded.Should().Contain("Clip={{date}} $1 $$ {{uuid}}");
        expanded.Should().Contain("Unknown={{noop}}");

        // Multi-MB string without placeholders or with malformed braces must never throw timeout exceptions
        var bigText = new string('A', 2 * 1024 * 1024) + "{{not closed";
        TemplateExpander.HasPlaceholders(bigText).Should().BeFalse();
        TemplateExpander.Expand(bigText).Length.Should().Be(bigText.Length);

        // SpecialPasteTransformer on adversarial SQL/Base64/Unpaired Surrogates/NUL bytes
        var weirdInputs = new[]
        {
            "\0\u0001\u0007\uD800broken\uDC00surrogate",
            new string(' ', 50_000) + "SELECT a FROM b WHERE x = 1 AND y = 2",
            new string('A', 40_000) + "==",
            "{\"unclosed\": " + new string('[', 128)
        };

        foreach (var weird in weirdInputs)
        {
            foreach (var transform in Enum.GetValues<SpecialPasteTransform>())
            {
                var output = SpecialPasteTransformer.Transform(weird, transform);
                output.Should().NotBeNull();
            }
        }
    }

    [Fact]
    public void TextDiffService_HandlesHugeLineCounts_EmptyNull_AndMixedLineEndingsGracefully()
    {
        var left = string.Join("\r\n", Enumerable.Range(0, 1200).Select(i => $"left-line-{i}"));
        var right = string.Join("\r", Enumerable.Range(0, 1200).Select(i => i % 5 == 0 ? $"changed-{i}" : $"left-line-{i}"));

        var sw = Stopwatch.StartNew();
        var diff = TextDiffService.ComputeUnifiedDiff(left, right);
        sw.Stop();

        diff.WasTruncated.Should().BeTrue();
        diff.AddedLines.Should().BeGreaterThan(0);
        diff.RemovedLines.Should().BeGreaterThan(0);
        diff.UnchangedLines.Should().BeGreaterThan(0);
        PerformanceSlaHelper.EnforceMaxMilliseconds(sw.Elapsed.TotalMilliseconds, 200, "TextDiffService 1200x1200 truncated");

        TextDiffService.ComputeUnifiedDiff(null, null).AreIdentical.Should().BeTrue();
        TextDiffService.ComputeUnifiedDiff("same\r\nline", "same\nline").AreIdentical.Should().BeTrue();
    }

    // =========================================================================
    // 3. IPv4 / IPv6 SSRF & TUNNELING DEFENSE MATRIX
    // =========================================================================

    [Theory]
    [InlineData("0.0.0.0", false)]
    [InlineData("10.0.0.1", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("192.0.0.1", false)]
    [InlineData("192.0.2.1", false)]
    [InlineData("192.88.99.1", false)]       // 6to4 Relay Anycast (RFC 7526)
    [InlineData("192.168.1.1", false)]
    [InlineData("198.18.0.1", false)]
    [InlineData("198.51.100.1", false)]
    [InlineData("203.0.113.1", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("255.255.255.255", false)]
    [InlineData("::1", false)]
    [InlineData("::", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("::ffff:169.254.169.254", false)]
    [InlineData("::ffff:0:127.0.0.1", false)]   // IPv4-translated (RFC 2765)
    [InlineData("::ffff:0:10.0.0.1", false)]    // IPv4-translated private
    [InlineData("64:ff9b::127.0.0.1", false)]   // NAT64 loopback
    [InlineData("64:ff9b:1::1", false)]         // NAT64 local-use
    [InlineData("::127.0.0.1", false)]          // Deprecated IPv4-compatible
    [InlineData("2002:7f00:0001::1", false)]    // 6to4 embedding 127.0.0.1
    [InlineData("2002:a9fe:a9fe::1", false)]    // 6to4 embedding 169.254.169.254
    [InlineData("2002:0a00:0001::1", false)]    // 6to4 embedding 10.0.0.1
    [InlineData("2002:c0a8:0101::1", false)]    // 6to4 embedding 192.168.1.1
    [InlineData("2001:0000:4136:e378:8000:63bf:3fff:fdd2", false)] // Teredo (RFC 4380)
    [InlineData("100::1", false)]
    [InlineData("2001:db8::1", false)]
    [InlineData("fc00::1", false)]
    [InlineData("fd12:3456::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fec0::1", false)]
    [InlineData("ff02::1", false)]
    [InlineData("1.1.1.1", true)]
    [InlineData("8.8.8.8", true)]
    [InlineData("2606:4700:4700::1111", true)]
    [InlineData("2002:0101:0101::1", true)]     // 6to4 embedding public 1.1.1.1
    public void IpAddressSafetyValidator_EnforcesComprehensiveSsrfMatrix(string ipLiteral, bool expectedPublic)
    {
        var ip = IPAddress.Parse(ipLiteral);
        var actual = IpAddressSafetyValidator.ValidatePublicRoutable(ip, out var reason);
        actual.Should().Be(expectedPublic, $"IP {ipLiteral} expected public={expectedPublic} (reason={reason})");
    }

    // =========================================================================
    // 4. SQLITE PERSISTENCE FAULT INJECTION, CORRUPTION RECOVERY & FTS5 UNICODE
    // =========================================================================

    [Fact]
    public async Task SqliteClipboardRepository_SurvivesCorruptedRowMetadata_AndFindsSurrogateEmojiAndFtsOperators()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("SqliteCorrupt");

        var good = await ws.HistoryService.CreateManualTextClipAsync("Normal healthy clip 🎉🎊 with emojis and \"quotes\"");
        good.Should().NotBeNull();
        var victim = await ws.HistoryService.CreateManualTextClipAsync("Entry whose metadata will be corrupted");
        victim.Should().NotBeNull();

        // Inject single-row corruption directly into SQLite (invalid file_paths_json + invalid ISO timestamp)
        await using (var conn = await ws.ConnectionFactory.CreateOpenConnectionAsync())
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                UPDATE clipboard_entries
                SET file_paths_json = '{not-a-json-array',
                    created_at_utc = 'not-a-timestamp',
                    last_used_at_utc = 'also-broken'
                WHERE id = @id;
                """;
            cmd.Parameters.AddWithValue("@id", victim!.Id);
            await cmd.ExecuteNonQueryAsync();
        }

        // Reading history must NOT crash on the corrupted row
        var all = await ws.ClipboardRepository.QueryAsync(new ClipboardQuery { Limit = 50 });
        all.Should().HaveCount(2);
        var recoveredVictim = all.Single(e => e.Id == victim!.Id);
        recoveredVictim.FilePaths.Should().BeEmpty();

        // 2-emoji surrogate query ("🎉🎊" has UTF-16 Length == 4, but only 2 Unicode code points!)
        // Must NOT miss due to FTS5 trigram requiring >= 3 Unicode runes
        var emojiHits = await ws.ClipboardRepository.QueryAsync(new ClipboardQuery { SearchText = "🎉🎊", Limit = 20 });
        emojiHits.Should().Contain(e => e.Id == good!.Id, "2-emoji surrogate pair search must match stored entry");

        // FTS5 special operators, SQL injection payloads, NUL bytes, extreme limits/offsets must never throw
        var hostileQueries = new[]
        {
            "\"unclosed phrase",
            "NEAR(a b)",
            "NOT OR AND * ^",
            "'; DROP TABLE clipboard_entries; --",
            "test\0nulbyte",
            "{text_content}:foo",
            "(a+)+$" // ReDoS pattern tested in Regex mode below
        };

        foreach (var q in hostileQueries)
        {
            var containsRes = await ws.ClipboardRepository.QueryAsync(new ClipboardQuery
            {
                SearchText = q,
                MatchMode = SearchMatchMode.Contains,
                Limit = -10,
                Offset = -5
            });
            containsRes.Should().NotBeNull();

            var regexRes = await ws.ClipboardRepository.QueryAsync(new ClipboardQuery
            {
                SearchText = q,
                MatchMode = SearchMatchMode.Regex,
                Limit = 99999,
                Offset = 0
            });
            regexRes.Should().NotBeNull();
        }

        // Verify table survived SQL injection attempt intact
        var stats = await ws.ClipboardRepository.GetStatsAsync();
        stats.TotalCount.Should().Be(2);
    }

    [Fact]
    public async Task SqliteSettingsRepository_And_StoragePathResolver_RecoverFromCorruptedJsonAndInvalidDbFiles()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("CorruptSettings");

        // 1. Corrupt settings JSON directly in SQLite -> falls back safely to defaults
        await using (var conn = await ws.ConnectionFactory.CreateOpenConnectionAsync())
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "INSERT OR REPLACE INTO app_settings (key, value) VALUES ('app_settings_v1', '{broken json!!!');";
            await cmd.ExecuteNonQueryAsync();
        }

        var loaded = await ws.SettingsRepository.LoadAsync();
        loaded.Should().NotBeNull();
        loaded.MaxHistoryItems.Should().Be(new AppSettings().MaxHistoryItems);

        // 2. Corrupt storage.json pointer -> falls back cleanly to standard local path
        var stdDir = Path.Combine(ws.TempDirectory, "std_cfg");
        Directory.CreateDirectory(stdDir);
        await File.WriteAllTextAsync(Path.Combine(stdDir, StoragePathResolver.StoragePointerFileName), "<<<CORRUPT>>>");
        var resolved = StoragePathResolver.Resolve(appBaseDirectory: ws.TempDirectory, defaultDataDirectory: stdDir);
        resolved.ConfiguredCustomDatabasePath.Should().BeNull();
        resolved.DatabasePath.Should().Be(Path.Combine(stdDir, "netclip.db"));

        // 3. ValidateExistingSqliteFile rejects truncated & non-SQLite files
        var fakeDb = Path.Combine(ws.TempDirectory, "fake.db");
        await File.WriteAllBytesAsync(fakeDb, Encoding.ASCII.GetBytes("NOT_SQLITE_AT_ALL_1234567890"));
        StoragePathResolver.ValidateExistingSqliteFile(fakeDb, out var err).Should().BeFalse();
        err.Should().NotBeNullOrWhiteSpace();

        var shortDb = Path.Combine(ws.TempDirectory, "short.db");
        await File.WriteAllBytesAsync(shortDb, [1, 2, 3]);
        StoragePathResolver.ValidateExistingSqliteFile(shortDb, out _).Should().BeFalse();
    }

    [Fact]
    public async Task DataTransferService_SurvivesNullJsonCollections_CorruptedZip_MissingImages_AndOutOfRangeDittoDates()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("TransferRobust");

        // 1. Crafted JSON backup with explicit null Groups / Entries and null list elements must not throw NRE
        var nullManifestPath = Path.Combine(ws.TempDirectory, "null_fields.json");
        await File.WriteAllTextAsync(
            nullManifestPath,
            """{"FormatVersion":2,"Groups":null,"Entries":[null,{"ContentHash":"","TextContent":"skip"},{"ContentHash":"abc1234567890","TextContent":"valid entry","PreviewText":"valid entry","Formats":[null,{"FormatName":"HTML","Base64Data":"!!!not-base64!!!"}]}]}""");
        var nullImportRes = await ws.DataTransferService.ImportAsync(nullManifestPath);
        nullImportRes.ImportedEntries.Should().Be(1);

        // 2. Corrupted ZIP archive must throw InvalidDataException cleanly (not crash with obscure IO error)
        var badZipPath = Path.Combine(ws.TempDirectory, "corrupt.ncbak");
        await File.WriteAllBytesAsync(badZipPath, [0x50, 0x4B, 0x03, 0x04, 0xFF, 0x00, 0xAA]);
        var zipAct = async () => await ws.DataTransferService.ImportAsync(badZipPath);
        await zipAct.Should().ThrowAsync<InvalidDataException>();

        // 3. Missing image on disk referenced by an entry must not break CopyToClipboard or ExportZip
        ws.Gateway.NextPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Image,
            ImagePngBytes = TestPngFactory.CreateSolidPng(16, 16),
            ImageWidth = 16,
            ImageHeight = 16
        };
        var imgEntry = await ws.HistoryService.CaptureCurrentClipboardAsync();
        imgEntry.Should().NotBeNull();
        File.Delete(ws.ImageStorage.GetFullPath(imgEntry!.ImagePath!));

        var copyResult = await ws.HistoryService.CopyToClipboardAsync(imgEntry);
        copyResult.Should().BeFalse("missing image file on disk must return false gracefully");

        var exportZipPath = Path.Combine(ws.TempDirectory, "export_missing_img.ncbak");
        var exportedCount = await ws.DataTransferService.ExportZipAsync(exportZipPath);
        exportedCount.Should().BeGreaterThanOrEqualTo(2);
        File.Exists(exportZipPath).Should().BeTrue();

        // 4. Ditto SQLite migration with millisecond/out-of-range Unix timestamps must not crash
        var dittoPath = Path.Combine(ws.TempDirectory, "ditto_bad_dates.db");
        var cs = new SqliteConnectionStringBuilder { DataSource = dittoPath, Pooling = false }.ToString();
        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE Main (
                    lID INTEGER PRIMARY KEY,
                    mText TEXT,
                    lDate INTEGER,
                    lastPasteDate INTEGER,
                    bIsGroup INTEGER
                );
                INSERT INTO Main VALUES (1, 'Ditto millisecond timestamp clip', 1718445600000, 999999999999999999, 0);
                INSERT INTO Main VALUES (2, 'Ditto negative timestamp clip', -999999999999999, 0, 0);
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        var dittoResult = await ws.DataTransferService.ImportDittoDatabaseAsync(dittoPath);
        dittoResult.ImportedEntries.Should().Be(2);
    }

    // =========================================================================
    // 5. AUTO-UPDATER ADVERSARIAL SECURITY & INTEGRITY VERIFICATION
    // =========================================================================

    [Fact]
    public async Task GitHubUpdateCheckService_EnforcesHostAllowlist_PeHeader_Sha256_AndStagingBoundary()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"NetClip_UpdRobust_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var goodBytes = new byte[128];
            goodBytes[0] = (byte)'M';
            goodBytes[1] = (byte)'Z';
            RandomNumberGenerator.Fill(goodBytes.AsSpan(2));
            var goodSha = Convert.ToHexStringLower(SHA256.HashData(goodBytes));

            var nonPeBytes = Encoding.UTF8.GetBytes("<html>Not an executable</html>");
            var nonPeSha = Convert.ToHexStringLower(SHA256.HashData(nonPeBytes));

            using var handler = new FakeHttpMessageHandler((req, _) =>
            {
                var url = req.RequestUri!.ToString();
                if (url.Contains("bad-json", StringComparison.Ordinal))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{not valid json")
                    });
                }

                if (url.Contains("rate-limit", StringComparison.Ordinal))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
                }

                if (url.Contains("tampered.exe", StringComparison.Ordinal))
                {
                    var tampered = (byte[])goodBytes.Clone();
                    tampered[^1] ^= 0xFF;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(tampered)
                    });
                }

                if (url.Contains("notpe.exe", StringComparison.Ordinal))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(nonPeBytes)
                    });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            using var http = new HttpClient(handler);
            var installCap = new UpdateInstallCapability(UpdateInstallMode.InnoUser, true, false, tempDir, "OK");

            // 1. Malformed JSON & HTTP 429 fail cleanly
            var badJsonSvc = new GitHubUpdateCheckService("1.0.0", "https://api.github.com/bad-json", http, updatesStagingDirectory: tempDir, installCapabilityDetector: () => installCap);
            (await badJsonSvc.CheckForUpdatesAsync()).Succeeded.Should().BeFalse();

            var rateSvc = new GitHubUpdateCheckService("1.0.0", "https://api.github.com/rate-limit", http, updatesStagingDirectory: tempDir, installCapabilityDetector: () => installCap);
            (await rateSvc.CheckForUpdatesAsync()).Succeeded.Should().BeFalse();

            // 2. Untrusted host rejected before download
            var untrustedUpdate = new UpdateCheckResult(
                true, true, "1.0.0", "2.0.0", null, null, "ok",
                new UpdateAssetInfo("NetClip-Setup-2.0.0.exe", "https://evil.attacker.example/NetClip-Setup-2.0.0.exe", 128, goodSha));
            var untrustedRes = await badJsonSvc.DownloadAndVerifyUpdateAsync(untrustedUpdate);
            untrustedRes.Succeeded.Should().BeFalse();

            // 3. Path traversal in asset filename rejected
            var traversalUpdate = new UpdateCheckResult(
                true, true, "1.0.0", "2.0.0", null, null, "ok",
                new UpdateAssetInfo("..\\evil.exe", "https://github.com/lyxlucky/netclip/releases/download/v2.0.0/evil.exe", 128, goodSha));
            (await badJsonSvc.DownloadAndVerifyUpdateAsync(traversalUpdate)).Succeeded.Should().BeFalse();

            // 4. SHA-256 mismatch rejected and deletes .part file
            var tamperedUpdate = new UpdateCheckResult(
                true, true, "1.0.0", "2.0.0", null, null, "ok",
                new UpdateAssetInfo("NetClip-Setup-2.0.0.exe", "https://github.com/lyxlucky/netclip/releases/download/v2.0.0/tampered.exe", 128, goodSha));
            var tamperedRes = await badJsonSvc.DownloadAndVerifyUpdateAsync(tamperedUpdate);
            tamperedRes.Succeeded.Should().BeFalse();
            Directory.GetFiles(tempDir, "*.part", SearchOption.AllDirectories).Should().BeEmpty();

            // 5. Non-PE payload (even with matching SHA-256) rejected and deleted
            var nonPeUpdate = new UpdateCheckResult(
                true, true, "1.0.0", "2.0.1", null, null, "ok",
                new UpdateAssetInfo("NetClip-Setup-2.0.1.exe", "https://github.com/lyxlucky/netclip/releases/download/v2.0.1/notpe.exe", nonPeBytes.Length, nonPeSha));
            (await badJsonSvc.DownloadAndVerifyUpdateAsync(nonPeUpdate)).Succeeded.Should().BeFalse();

            // 6. Launch plan rejects executable outside staging directory
            var outsideExe = Path.Combine(Path.GetTempPath(), $"outside_{Guid.NewGuid():N}.exe");
            await File.WriteAllBytesAsync(outsideExe, goodBytes);
            try
            {
                badJsonSvc.TryCreateInstallerLaunchPlan(outsideExe, Environment.ProcessId, false, out var plan, out var err)
                    .Should().BeFalse();
                plan.Should().BeNull();
                err.Should().NotBeNullOrWhiteSpace();
            }
            finally
            {
                try { File.Delete(outsideExe); } catch { }
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    // =========================================================================
    // 6. CRYPTO, DPAPI, PRIVACY & DIAGNOSTICS BUNDLE ROBUSTNESS
    // =========================================================================

    [Fact]
    public void LanPairingCodeHelper_RejectsEverySingleCharacterTamper_IncludingTrailingBase64PaddingBits()
    {
        // Deterministic payload whose encoded length is 89 bytes (89 % 3 == 2 => 2 trailing Base64 padding bits)
        var code = LanPairingCodeHelper.Encode(
            "192.168.1.88",
            23443,
            "研发工作站-Win11",
            "NC-DeterministicStrongSharedKey_0123456789ABC");
        LanPairingCodeHelper.TryDecode(code, out var parsed).Should().BeTrue();
        parsed!.Port.Should().Be(23443);

        // Mutate the final Base64Url character by +1 in the Base64Url alphabet (specifically exercises padding-bit malleability!)
        const string b64Url = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
        for (var pos = LanPairingCodeHelper.Prefix.Length; pos < code.Length; pos++)
        {
            var curIdx = b64Url.IndexOf(code[pos]);
            curIdx.Should().BeGreaterThanOrEqualTo(0);
            var mutated = code[..pos] + b64Url[(curIdx + 1) % b64Url.Length] + code[(pos + 1)..];
            LanPairingCodeHelper.TryDecode(mutated, out _).Should().BeFalse(
                $"tampering character at index {pos} ('{code[pos]}' -> '{mutated[pos]}') must be rejected");
        }
    }

    [Fact]
    public void WindowsDpapiSecretProtector_RoundTripsUnicodeAndHandlesCorruptedCiphertextSafely()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var protector = new WindowsDpapiSecretProtector();
        var secret = "NC-测试密钥-🔐-0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";

        var protectedVal = protector.Protect(secret);
        protectedVal.Should().StartWith("dpapi:v1:");
        protectedVal.Should().NotContain(secret);

        // Idempotent when already protected
        protector.Protect(protectedVal).Should().Be(protectedVal);
        protector.Unprotect(protectedVal).Should().Be(secret);

        // Corrupted Base64 & bit-flipped DPAPI ciphertext must fail safely without crashing
        protector.Unprotect("dpapi:v1:!!!not-valid-base64!!!").Should().BeEmpty();
        var raw = Convert.FromBase64String(protectedVal["dpapi:v1:".Length..]);
        raw[raw.Length / 2] ^= 0xFF;
        protector.Unprotect("dpapi:v1:" + Convert.ToBase64String(raw)).Should().BeEmpty();
        protector.Unprotect("dpapi:v1:").Should().BeEmpty();
        protector.Unprotect("legacy-plaintext-key").Should().Be("legacy-plaintext-key");
    }

    [Fact]
    public async Task DiagnosticsBundleService_RedactsAllSecretsAndNeverIncludesDatabaseOrClipContent()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("DiagRedaction");
        const string secretKey = "NC-SUPER-SECRET-PSK-998877665544332211";
        const string secretClip = "CONFIDENTIAL_CLIP_TOKEN_XYZ_987654";

        await ws.HistoryService.CreateManualTextClipAsync(secretClip);
        var settings = ws.HistoryService.CurrentSettings with
        {
            LanSyncSharedKey = secretKey,
            LanDeviceId = "DEVICE-SECRET-UUID-1234",
            IgnoredApps = ["SecretVault.exe"],
            UrlPreviewIgnoredDomains = ["intranet.secretcorp.local"]
        };

        var bundlePath = Path.Combine(ws.TempDirectory, "diag_bundle.zip");
        var svc = new DiagnosticsBundleService();
        var result = await svc.ExportBundleAsync(
            bundlePath,
            ws.StoragePaths,
            settings,
            await ws.HistoryService.GetStatsAsync(),
            dbSizeBytes: 4096,
            lanListenerRunning: false,
            lanPeerCount: 0,
            hotkeyConflictCount: 0);

        result.BundleBytes.Should().BeGreaterThan(0);

        using var zip = ZipFile.OpenRead(bundlePath);
        zip.Entries.Select(e => e.FullName).Should().NotContain(n => n.EndsWith(".db", StringComparison.OrdinalIgnoreCase));

        foreach (var entry in zip.Entries)
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            var content = await reader.ReadToEndAsync();
            content.Should().NotContain(secretKey);
            content.Should().NotContain(secretClip);
            content.Should().NotContain("DEVICE-SECRET-UUID-1234");
            content.Should().NotContain("SecretVault.exe");
            content.Should().NotContain("intranet.secretcorp.local");
        }
    }

    // =========================================================================
    // 7. LIFECYCLE, DOUBLE-DISPOSE, CONCURRENCY & LAN REPLAY / RESTART CYCLING
    // =========================================================================

    [Fact]
    public async Task CoreAndInfraServices_SurviveDoubleDispose_GatewayFaults_AndRetentionOverflowStorm()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("LifecycleRobust");

        // 1. Configure tight MaxHistoryItems = AppSettings.MinMaxHistoryItems (20), pin 3 entries, burst 40 clips -> pinned preserved, overflow pruned
        await ws.HistoryService.UpdateSettingsAsync(ws.HistoryService.CurrentSettings with { MaxHistoryItems = AppSettings.MinMaxHistoryItems });
        var pinnedIds = new List<long>();
        for (var i = 0; i < 3; i++)
        {
            var e = await ws.HistoryService.CreateManualTextClipAsync($"pinned-anchor-{i}");
            await ws.HistoryService.TogglePinAsync(e!.Id, true);
            pinnedIds.Add(e.Id);
            ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        }

        for (var i = 0; i < 40; i++)
        {
            ws.Gateway.NextPayload = new ClipboardPayload
            {
                ContentType = ClipboardContentType.Text,
                TextContent = $"burst-entry-{i}-{Guid.NewGuid():N}"
            };
            await ws.HistoryService.CaptureCurrentClipboardAsync();
            ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        }

        var remaining = await ws.HistoryService.QueryAsync(new ClipboardQuery { Limit = 100 });
        remaining.Count.Should().BeLessThanOrEqualTo(AppSettings.MinMaxHistoryItems + 3); // 20 unprotected + 3 pinned
        foreach (var pid in pinnedIds)
        {
            remaining.Should().Contain(e => e.Id == pid, "pinned entries must survive retention overflow pruning");
        }

        // 2. Gateway throwing on ReadAsync must NOT deadlock/poison CaptureCurrentClipboardAsync
        var faultyGateway = Substitute.For<IClipboardGateway>();
        faultyGateway.ReadAsync(Arg.Any<CancellationToken>())
            .Returns<Task<ClipboardPayload?>>(
                _ => Task.FromException<ClipboardPayload?>(new InvalidOperationException("Simulated Win32 clipboard lock")),
                _ => Task.FromResult<ClipboardPayload?>(new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "recovered-after-fault" }));

        using var resilientHistory = new ClipboardHistoryService(
            ws.ClipboardRepository,
            ws.SettingsRepository,
            ws.ImageStorage,
            faultyGateway,
            ws.ForegroundWindowService,
            ws.TimeProvider);
        await resilientHistory.InitializeAsync();

        var faultAct = async () => await resilientHistory.CaptureCurrentClipboardAsync();
        await faultAct.Should().ThrowAsync<InvalidOperationException>();

        var recovered = await resilientHistory.CaptureCurrentClipboardAsync();
        recovered.Should().NotBeNull();
        recovered!.TextContent.Should().Be("recovered-after-fault");

        // 3. Double dispose & post-dispose pause/resume safety
        resilientHistory.PauseCaptureFor(TimeSpan.FromMinutes(5));
        resilientHistory.Dispose();
        resilientHistory.Dispose();
        var postDisposePause = () => resilientHistory.PauseCaptureFor(TimeSpan.FromMinutes(1));
        postDisposePause.Should().NotThrow();

        // 4. SingleInstanceGuard double-dispose & cross-instance signaling
        var suffix = Guid.NewGuid().ToString("N");
        using var primary = new SingleInstanceGuard($@"Local\NetClip_TestMtx_{suffix}", $@"Local\NetClip_TestEvt_{suffix}");
        primary.IsPrimaryInstance.Should().BeTrue();
        using var secondary = new SingleInstanceGuard($@"Local\NetClip_TestMtx_{suffix}", $@"Local\NetClip_TestEvt_{suffix}");
        secondary.IsPrimaryInstance.Should().BeFalse();

        var signaled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        primary.ActivationRequested += (_, _) => signaled.TrySetResult();
        secondary.SignalPrimaryInstance();
        await signaled.Task.WaitAsync(TimeSpan.FromSeconds(3));

        secondary.Dispose();
        secondary.Dispose();
        primary.Dispose();
        primary.Dispose();
    }

    [Fact]
    public async Task SequentialPasteQueue_And_PasteExecutionCoordinator_HandleConcurrencyAndElevationBlock()
    {
        var queue = new SequentialPasteQueue();
        var dequeued = new ConcurrentBag<long>();

        // 8 producers enqueue 25 items each (200 total) + invalid <=0 IDs filtered
        var producers = Enumerable.Range(0, 8).Select(p => Task.Run(() =>
        {
            var batch = Enumerable.Range(0, 25)
                .Select(i => new QueuedPasteItem(p * 100 + i + 1, $"item-{p}-{i}"))
                .Append(new QueuedPasteItem(0, "invalid"))
                .Append(new QueuedPasteItem(-5, "invalid-neg"));
            queue.EnqueueRange(batch);
        })).ToArray();
        await Task.WhenAll(producers);
        queue.RemainingCount.Should().Be(200);

        // 8 consumers drain concurrently without losing or duplicating items
        var consumers = Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            while (queue.DequeueNext() is { } item)
            {
                dequeued.Add(item.EntryId);
            }
        })).ToArray();
        await Task.WhenAll(consumers);

        dequeued.Count.Should().Be(200);
        dequeued.Distinct().Count().Should().Be(200);
        queue.IsActive.Should().BeFalse();

        // PasteExecutionCoordinator surfaces UIPI elevation block event cleanly
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("PasteCoord");
        var entry = await ws.HistoryService.CreateManualTextClipAsync("elevated paste target");
        var fg = Substitute.For<IForegroundWindowService>();
        fg.GetProcessNameForWindow(Arg.Any<nint>()).Returns("Taskmgr.exe");
        fg.RestoreAndPasteAsync(Arg.Any<nint>(), Arg.Any<PasteShortcutStyle>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new PasteExecutionResult(false, BlockedByElevation: true, TargetProcessName: "Taskmgr.exe"));

        var coord = new PasteExecutionCoordinator(ws.HistoryService, fg);
        PasteBlockedByElevationEventArgs? capturedEvent = null;
        coord.BlockedByElevation += (_, e) => capturedEvent = e;

        var res = await coord.PasteEntryToTargetAsync(entry!, targetHwnd: 0x1234, allowAutoPaste: true);
        res.BlockedByElevation.Should().BeTrue();
        capturedEvent.Should().NotBeNull();
        capturedEvent!.TargetProcessLabel.Should().Be("Taskmgr.exe");
    }

    [Fact]
    public async Task LanSyncService_SurvivesRapidStartStopCycles_CapturedHandshakeReplay_AndDoubleDispose()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("LanCycleReplay");
        var port = GetFreeLoopbackPort();
        var sharedKey = LanCryptoHelper.GenerateRandomSharedKey();

        await using var server = ws.CreateLanSyncService();

        // 1. Rapid 5x Start -> Stop cycling on identical port (verifies clean socket teardown with zero leak)
        for (var cycle = 0; cycle < 5; cycle++)
        {
            await server.StartAsync(port, sharedKey, $"CYCLE-SRV-{cycle}");
            server.IsRunning.Should().BeTrue($"cycle {cycle} must bind port {port} cleanly");
            await server.StopAsync();
            server.IsRunning.Should().BeFalse();
        }

        await server.StartAsync(port, sharedKey, "REPLAY-SRV");
        server.IsRunning.Should().BeTrue();

        // 2. Craft a valid NC3H handshake packet and send it TWICE -> first succeeds, exact replay is rejected with REPLAY_DETECTED!
        var masterKey = LanCryptoHelper.DeriveKey(sharedKey);
        var keyId = LanCryptoHelper.ComputeKeyId(masterKey);
        var challenge = RandomNumberGenerator.GetBytes(LanCryptoHelper.ChallengeSize);
        var (ecdh, pub64) = LanCryptoHelper.CreateEphemeralKeyPair();
        using var _ = ecdh;

        var helloJson = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Type = "SESSION_HELLO",
            Purpose = "PING",
            DeviceName = "REPLAY-ATTACKER",
            DeviceId = "attacker-unique-id",
            AppVersion = "1.0.0",
            TimestampUtc = DateTimeOffset.UtcNow,
            ChallengeBase64 = Convert.ToBase64String(challenge),
            EphemeralPubKeyBase64 = Convert.ToBase64String(pub64)
        });

        var aad = new byte["NC3H|v3|REQ|".Length + keyId.Length];
        Encoding.ASCII.GetBytes("NC3H|v3|REQ|").CopyTo(aad, 0);
        keyId.CopyTo(aad, "NC3H|v3|REQ|".Length);
        var encrypted = LanCryptoHelper.EncryptWithKey(helloJson, masterKey, aad);

        var frame = new byte[8 + keyId.Length + encrypted.Length];
        Encoding.ASCII.GetBytes("NC3H").CopyTo(frame, 0);
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(4, 4), encrypted.Length);
        keyId.CopyTo(frame, 8);
        encrypted.CopyTo(frame, 8 + keyId.Length);

        var firstReplyMagic = await SendRawFrameAndReadReplyMagicAsync(port, frame);
        firstReplyMagic.Should().Be("NC3H", "first authentic handshake must return NC3H ACK");

        var replayReplyMagic = await SendRawFrameAndReadReplyMagicAsync(port, frame);
        replayReplyMagic.Should().Be("NCER", "exact replay of captured NC3H packet must be rejected with NCER");

        // 3. Double DisposeAsync is safe
        await server.DisposeAsync();
        await server.DisposeAsync();
    }

    private static async Task<string> SendRawFrameAndReadReplyMagicAsync(int port, byte[] frame)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        using var stream = tcp.GetStream();
        await stream.WriteAsync(frame);
        await stream.FlushAsync();

        var hdr = new byte[8];
        await stream.ReadExactlyAsync(hdr);
        return Encoding.ASCII.GetString(hdr, 0, 4);
    }

    private static byte[] CreateFakePngIhdr(int width, int height)
    {
        var bytes = new byte[33];
        // PNG signature
        byte[] sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        sig.CopyTo(bytes, 0);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8, 4), 13); // IHDR length
        Encoding.ASCII.GetBytes("IHDR").CopyTo(bytes, 12);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20, 4), height);
        bytes[24] = 8; // bit depth
        bytes[25] = 6; // RGBA
        return bytes;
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
