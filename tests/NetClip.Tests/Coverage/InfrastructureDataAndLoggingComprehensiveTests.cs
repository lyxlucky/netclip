using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Logging;
using NetClip.Infrastructure.Ocr;
using NetClip.Infrastructure.Storage;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using NSubstitute;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using SkiaSharp;
using Xunit;

namespace NetClip.Tests.Coverage;

[Trait(TestCategories.Key, TestCategories.Unit)]
[Trait(TestCategories.Key, TestCategories.Integration)]
[Trait(TestCategories.Key, TestCategories.Security)]
public sealed class InfrastructureDataAndLoggingComprehensiveTests
{
    [Fact]
    public async Task DiagnosticsBundleService_RedactsAllSixCloudOcrSecretsAndHandlesExportFailure()
    {
        using var logProvider = new TestInMemoryLoggerProvider();
        await using var fx = await NetClipWorkspaceFixture.CreateAsync("InfraDiag");
        var service = new DiagnosticsBundleService(logProvider.CreateLogger<DiagnosticsBundleService>());

        var settingsWithSecrets = new AppSettings
        {
            LanSyncSharedKey = "LAN-SUPER-SECRET-KEY-9999",
            LanDeviceId = "DEV-UUID-1234",
            BaiduOcrApiKey = "BAIDU-API-KEY-SECRET-1",
            BaiduOcrSecretKey = "BAIDU-SECRET-KEY-SECRET-2",
            TencentOcrSecretId = "TENCENT-SECRET-ID-SECRET-3",
            TencentOcrSecretKey = "TENCENT-SECRET-KEY-SECRET-4",
            AliyunOcrAccessKeyId = "ALIYUN-ACCESS-ID-SECRET-5",
            AliyunOcrAccessKeySecret = "ALIYUN-ACCESS-SECRET-6",
            IgnoredApps = ["keepass.exe"],
            UrlPreviewIgnoredDomains = ["intranet.local"]
        };

        var bundlePath = Path.Combine(fx.TempDirectory, "diag_redaction.zip");
        var stats = new ClipboardStats(10, 8, 1, 1, 2);
        var result = await service.ExportBundleAsync(
            bundlePath,
            fx.StoragePaths,
            settingsWithSecrets,
            stats,
            dbSizeBytes: 4096,
            lanListenerRunning: false,
            lanPeerCount: 0,
            hotkeyConflictCount: 0);

        File.Exists(result.BundlePath).Should().BeTrue();
        using (var zip = ZipFile.OpenRead(bundlePath))
        {
            var entry = zip.GetEntry("settings-redacted.json");
            entry.Should().NotBeNull();
            using var reader = new StreamReader(entry!.Open(), Encoding.UTF8);
            var json = await reader.ReadToEndAsync();

            json.Should().NotContain("LAN-SUPER-SECRET-KEY-9999");
            json.Should().NotContain("DEV-UUID-1234");
            json.Should().NotContain("BAIDU-API-KEY-SECRET-1");
            json.Should().NotContain("BAIDU-SECRET-KEY-SECRET-2");
            json.Should().NotContain("TENCENT-SECRET-ID-SECRET-3");
            json.Should().NotContain("TENCENT-SECRET-KEY-SECRET-4");
            json.Should().NotContain("ALIYUN-ACCESS-ID-SECRET-5");
            json.Should().NotContain("ALIYUN-ACCESS-SECRET-6");
            json.Should().NotContain("keepass.exe");
            json.Should().NotContain("intranet.local");
        }

        // Export failure path logs EventId 8021 and rethrows
        var badDirAsFile = Path.Combine(fx.TempDirectory, "existing_dir_as_output");
        Directory.CreateDirectory(badDirAsFile);
        await FluentActions.Awaiting(() => service.ExportBundleAsync(
                badDirAsFile,
                fx.StoragePaths,
                settingsWithSecrets,
                stats,
                dbSizeBytes: 0,
                lanListenerRunning: false,
                lanPeerCount: 0,
                hotkeyConflictCount: 0))
            .Should().ThrowAsync<Exception>();
        logProvider.Entries.Should().Contain(e => e.EventId.Id == 8021);
    }

    [Fact]
    public void LoggingBootstrapOptions_RuntimeCleanup_AutoRevert_AndCorrelationEnricher_CoverAllBranches()
    {
        // BootstrapOptions CLI + env parsing
        NetClipLoggingBootstrapOptions.Parse(null, _ => null).StartupLevelOverride.Should().BeNull();
        var twoToken = NetClipLoggingBootstrapOptions.Parse(["   ", "--log-level", "Trace", "--diagnostic-log"], _ => null);
        twoToken.StartupLevelOverride.Should().Be(AppLogLevelOption.Trace);
        twoToken.StartupLevelSource.Should().Be(LogLevelSource.CommandLine);
        twoToken.EnableStructuredJsonLogOverride.Should().BeTrue();

        NetClipLoggingBootstrapOptions.Parse(["--verbose"], _ => null).StartupLevelOverride.Should().Be(AppLogLevelOption.Debug);
        NetClipLoggingBootstrapOptions.Parse(["--debug-log"], _ => null).StartupLevelOverride.Should().Be(AppLogLevelOption.Debug);
        NetClipLoggingBootstrapOptions.Parse(["--trace-log"], _ => null).StartupLevelOverride.Should().Be(AppLogLevelOption.Trace);
        NetClipLoggingBootstrapOptions.Parse(["--log-level=bogus"], _ => null).StartupLevelOverride.Should().BeNull();

        NetClipLoggingBootstrapOptions.TryParseLogLevel(null, out _).Should().BeFalse();
        NetClipLoggingBootstrapOptions.TryParseLogLevel("info", out var lvlInfo).Should().BeTrue();
        lvlInfo.Should().Be(AppLogLevelOption.Information);
        NetClipLoggingBootstrapOptions.TryParseLogLevel("information", out _).Should().BeTrue();
        NetClipLoggingBootstrapOptions.TryParseLogLevel("verbose", out var lvlTrace).Should().BeTrue();
        lvlTrace.Should().Be(AppLogLevelOption.Trace);
        NetClipLoggingBootstrapOptions.TryParseLogLevel("nope", out _).Should().BeFalse();

        NetClipLoggingBootstrapOptions.Parse([], k => k == NetClipLoggingBootstrapOptions.DiagnosticLogEnvVar ? "off" : null)
            .EnableStructuredJsonLogOverride.Should().BeFalse();
        NetClipLoggingBootstrapOptions.Parse([], k => k == NetClipLoggingBootstrapOptions.DiagnosticLogEnvVar ? "yes" : null)
            .EnableStructuredJsonLogOverride.Should().BeTrue();
        NetClipLoggingBootstrapOptions.Parse([], k => k == NetClipLoggingBootstrapOptions.DiagnosticLogEnvVar ? "maybe" : null)
            .EnableStructuredJsonLogOverride.Should().BeNull();

        // Runtime lifecycle, startup override, CleanupHistoricalLogs, PruneExpiredLogs, AutoRevert, Dispose idempotency
        var tempRoot = Path.Combine(Path.GetTempPath(), $"NetClip_LogCov_{Guid.NewGuid():N}");
        var logsDir = Path.Combine(tempRoot, "logs");
        try
        {
            var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero));
            var stateEvents = 0;
            using var runtime = NetClipLoggingHost.InitializeDirectory(
                logsDir,
                new NetClipLoggingBootstrapOptions(
                    StartupLevelOverride: AppLogLevelOption.Debug,
                    StartupLevelSource: LogLevelSource.CommandLine,
                    UseAsyncSink: false),
                clock);
            runtime.LoggingStateChanged += (_, _) => stateEvents++;
            runtime.IsLevelOverriddenByStartup.Should().BeTrue();

            // ApplySettings preserves startup override
            runtime.ApplySettings(AppLogLevelOption.Warning, autoRevertDebugAfter30Min: true, enableStructuredJsonLog: false);
            runtime.EffectiveLevel.Should().Be(AppLogLevelOption.Debug);

            // Runtime SetMinimumLevel switches to Warning & invalid enum default
            runtime.SetMinimumLevel(AppLogLevelOption.Warning);
            runtime.SetMinimumLevel((AppLogLevelOption)99);
            runtime.SetMinimumLevel(AppLogLevelOption.Debug, autoRevertAfter30Min: true);
            clock.Advance(TimeSpan.FromMinutes(31));
            runtime.EffectiveLevel.Should().Be(AppLogLevelOption.Information);
            stateEvents.Should().BeGreaterThan(0);

            // Seed old/historical log files + one locked file
            var oldLog = Path.Combine(logsDir, "netclip-20200101.log");
            var oldClef = Path.Combine(logsDir, "netclip-20200102.clef");
            var lockedLog = Path.Combine(logsDir, "netclip-20200103.log");
            File.WriteAllText(oldLog, "old-log");
            File.WriteAllText(oldClef, "{}");
            File.WriteAllText(lockedLog, "locked-log");
            File.SetLastWriteTimeUtc(oldLog, clock.GetUtcNow().UtcDateTime.AddDays(-30));
            File.SetLastWriteTimeUtc(oldClef, clock.GetUtcNow().UtcDateTime.AddDays(-30));
            File.SetLastWriteTimeUtc(lockedLog, clock.GetUtcNow().UtcDateTime.AddDays(-30));

            using (var lockStream = new FileStream(lockedLog, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var pruned = runtime.PruneExpiredLogs(7);
                pruned.Should().BeGreaterThanOrEqualTo(2);
                File.Exists(oldLog).Should().BeFalse();
                File.Exists(lockedLog).Should().BeTrue();
            }

            // CleanupHistoricalLogs deletes remaining unlocked files
            var extraLog = Path.Combine(logsDir, "netclip-hist.log");
            File.WriteAllText(extraLog, "hist");
            runtime.CleanupHistoricalLogs().Should().BeGreaterThanOrEqualTo(1);
            File.Exists(extraLog).Should().BeFalse();

            // Double dispose & post-dispose guards
            runtime.Dispose();
            runtime.Dispose();
            runtime.SetMinimumLevel(AppLogLevelOption.Debug);
            runtime.ApplySettings(AppLogLevelOption.Warning, false, false);

            // CorrelationEnricher Activity.Current fallback
            var sink = new CapturingSink();
            using var act = new Activity("netclip-test-activity");
            act.Start();
            var enricher = new CorrelationEnricher();
            using var serilogLogger = new LoggerConfiguration()
                .Enrich.With(enricher)
                .WriteTo.Sink(sink)
                .CreateLogger();
            serilogLogger.Information("test activity correlation");
            sink.Events.Should().ContainSingle();
            sink.Events[0].Properties.Should().ContainKey("CorrelationPrefix");
            sink.Events[0].Properties["CorrelationPrefix"].ToString().Should().Contain("act:");
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup
            }
        }
    }

    [Fact]
    public async Task StoragePathResolver_SqliteRepos_AndConnectionFactory_CoverUncoveredPaths()
    {
        await using var fx = await NetClipWorkspaceFixture.CreateAsync("InfraStorage");

        // StoragePathResolver static guards
        StoragePathResolver.IsDatabaseFileExtension("").Should().BeFalse();
        StoragePathResolver.TryResolveCustomDatabaseTarget("   ", out _, out _).Should().BeFalse();
        StoragePathResolver.IsSamePath("", "a").Should().BeFalse();
        StoragePathResolver.IsSamePath("a", "").Should().BeFalse();

        var zeroByteDb = Path.Combine(fx.TempDirectory, "empty_zero.db");
        File.WriteAllBytes(zeroByteDb, []);
        StoragePathResolver.ValidateExistingSqliteFile(zeroByteDb, out _).Should().BeTrue();

        // Portable mode rejection for Configure & Migrate
        var portablePaths = fx.StoragePaths with { IsPortableMode = true };
        (await StoragePathResolver.ConfigureCustomDatabasePathAsync(portablePaths, Path.Combine(fx.TempDirectory, "alt.db"))).Succeeded.Should().BeFalse();
        (await StoragePathResolver.MigrateStorageDataAsync(portablePaths, Path.Combine(fx.TempDirectory, "alt.db"))).Succeeded.Should().BeFalse();

        // Invalid & blank targets for Configure & Migrate
        (await StoragePathResolver.ConfigureCustomDatabasePathAsync(fx.StoragePaths, "   ")).Succeeded.Should().BeFalse();
        (await StoragePathResolver.MigrateStorageDataAsync(fx.StoragePaths, "   ")).Succeeded.Should().BeFalse();
        (await StoragePathResolver.MigrateStorageDataAsync(fx.StoragePaths, fx.StoragePaths.DatabasePath)).Succeeded.Should().BeFalse();

        // Same-as-current returns Succeeded=true, RequiresRestart=false
        var sameRes = await StoragePathResolver.ConfigureCustomDatabasePathAsync(
            fx.StoragePaths,
            fx.StoragePaths.DatabasePath,
            fx.TempDirectory);
        sameRes.Succeeded.Should().BeTrue();
        sameRes.RequiresRestart.Should().BeFalse();

        // Reset-to-default when already at default DB path
        var defaultDbPaths = fx.StoragePaths with { DatabasePath = StoragePathResolver.GetDefaultDatabasePath(fx.TempDirectory) };
        var resetSame = await StoragePathResolver.ConfigureCustomDatabasePathAsync(
            defaultDbPaths,
            defaultDbPaths.DatabasePath,
            fx.TempDirectory);
        resetSame.Succeeded.Should().BeTrue();
        resetSame.IsResetToDefault.Should().BeTrue();
        resetSame.RequiresRestart.Should().BeFalse();

        // SqliteClipboardRepository: UpdateFilePathsAsync non-conflict path, GroupId filter, CreatedNewest sort, Regex lookaround fallback, RestoreAsync missing group
        var grp = await fx.ClipboardRepository.CreateGroupAsync("InfraGrp", "", "folder", "secondary");
        await fx.ClipboardRepository.CreateAutoRuleAsync(new AutoRule
        {
            Name = "UrlRule",
            ConditionType = AutoRuleConditionType.UrlContains,
            Pattern = "example.com",
            TargetGroupId = grp.Id,
            IsEnabled = true
        });
        (await fx.ClipboardRepository.GetAutoRulesAsync()).Should().Contain(r => r.Name == "UrlRule" && r.ConditionType == AutoRuleConditionType.UrlContains);

        var fileEntry = await fx.ClipboardRepository.UpsertAsync(ClipboardEntryBuilder.Files(@"C:\orig.txt").Build());
        var updatedFiles = await fx.ClipboardRepository.UpdateFilePathsAsync(
            fileEntry.Id,
            [@"C:\renamed1.txt", @"C:\renamed2.txt"],
            "renamed1.txt +1",
            ContentHashHelper.ComputeTextHash("renamed1.txt|renamed2.txt"),
            64);
        updatedFiles.Should().NotBeNull();
        updatedFiles!.FilePaths.Should().HaveCount(2);

        var groupedEntry = await fx.ClipboardRepository.UpsertAsync(
            ClipboardEntryBuilder.Text("hello_aa_world").Build() with
            {
                IsFromLan = true,
                OriginDeviceName = "LanLaptop",
                OriginDeviceIp = "10.0.0.5"
            });
        await fx.ClipboardRepository.SetGroupAsync(groupedEntry.Id, grp.Id);

        var byGroup = await fx.ClipboardRepository.QueryAsync(new ClipboardQuery
        {
            GroupId = grp.Id,
            SortOrder = ClipboardSortOrder.CreatedNewest
        });
        byGroup.Should().ContainSingle(e => e.Id == groupedEntry.Id);

        // Regex backreference forces NonBacktracking -> standard Regex fallback + matches OriginDeviceName
        var byBackref = await fx.ClipboardRepository.QueryAsync(new ClipboardQuery
        {
            SearchText = @"(a)\1",
            MatchMode = SearchMatchMode.Regex
        });
        byBackref.Should().Contain(e => e.Id == groupedEntry.Id);

        var byOrigin = await fx.ClipboardRepository.QueryAsync(new ClipboardQuery
        {
            SearchText = "LanLaptop",
            MatchMode = SearchMatchMode.Regex
        });
        byOrigin.Should().Contain(e => e.Id == groupedEntry.Id);

        // Invalid regex returns empty cleanly
        (await fx.ClipboardRepository.QueryAsync(new ClipboardQuery { SearchText = "[invalid", MatchMode = SearchMatchMode.Regex })).Should().BeEmpty();

        // RestoreAsync with non-existent GroupId nulls out GroupId
        var restored = await fx.ClipboardRepository.RestoreAsync(
            ClipboardEntryBuilder.Text("restored-orphan-grp").WithGroup(999999, "Ghost").Build(),
            []);
        restored.Should().NotBeNull();
        restored!.GroupId.Should().BeNull();

        // ImportBatchAsync empty list
        (await fx.ClipboardRepository.ImportBatchAsync([])).Should().Be(0);

        // SqliteSettingsRepository: explicit null arrays & JSON literal "null"
        await using (var conn = await fx.ConnectionFactory.CreateOpenConnectionAsync())
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT OR REPLACE INTO app_settings (key, value)
                VALUES ('settings_json', '{"IgnoredApps":null,"CustomPasteRules":null,"UrlPreviewIgnoredDomains":null}');
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        var loadedNullLists = await fx.SettingsRepository.LoadAsync();
        loadedNullLists.IgnoredApps.Should().NotBeNull();
        loadedNullLists.CustomPasteRules.Should().NotBeNull();
        loadedNullLists.UrlPreviewIgnoredDomains.Should().NotBeNull();

        await using (var conn = await fx.ConnectionFactory.CreateOpenConnectionAsync())
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT OR REPLACE INTO app_settings (key, value) VALUES ('settings_json', 'null');";
            await cmd.ExecuteNonQueryAsync();
        }

        (await fx.SettingsRepository.LoadAsync()).Should().NotBeNull();

        // SqliteConnectionFactory: cancelled token disposes connection cleanly without leak
        using var canceledCts = new CancellationTokenSource();
        await canceledCts.CancelAsync();
        var freshFactory = new SqliteConnectionFactory(Path.Combine(fx.TempDirectory, "cancel_test.db"), pooling: false);
        await FluentActions.Awaiting(() => freshFactory.CreateOpenConnectionAsync(canceledCts.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task DataTransferService_OcrPreprocessor_AndImageStorage_CoverSecurityAndEdgePaths()
    {
        await using var fx = await NetClipWorkspaceFixture.CreateAsync("InfraTransfer");

        // ImportSettingsPackageJsonAsync edge cases
        var emptySettingsFile = Path.Combine(fx.TempDirectory, "empty.json");
        await File.WriteAllTextAsync(emptySettingsFile, "   ");
        await FluentActions.Awaiting(() => fx.DataTransferService.ImportSettingsPackageJsonAsync(emptySettingsFile))
            .Should().ThrowAsync<InvalidDataException>();

        var arrayJsonFile = Path.Combine(fx.TempDirectory, "array.json");
        await File.WriteAllTextAsync(arrayJsonFile, "[1,2,3]");
        await FluentActions.Awaiting(() => fx.DataTransferService.ImportSettingsPackageJsonAsync(arrayJsonFile))
            .Should().ThrowAsync<InvalidDataException>();

        var badSchemaFile = Path.Combine(fx.TempDirectory, "bad_schema.json");
        await File.WriteAllTextAsync(badSchemaFile, """{"$schema":"wrong/v1","settings":{}}""");
        await FluentActions.Awaiting(() => fx.DataTransferService.ImportSettingsPackageJsonAsync(badSchemaFile))
            .Should().ThrowAsync<InvalidDataException>();

        var missingSettingsFile = Path.Combine(fx.TempDirectory, "missing_settings.json");
        await File.WriteAllTextAsync(missingSettingsFile, """{"$schema":"netclip-config","settings":123}""");
        await FluentActions.Awaiting(() => fx.DataTransferService.ImportSettingsPackageJsonAsync(missingSettingsFile))
            .Should().ThrowAsync<InvalidDataException>();

        var badRulesFile = Path.Combine(fx.TempDirectory, "bad_rules.json");
        await File.WriteAllTextAsync(badRulesFile, """{"$schema":"netclip-config","settings":{"MaxHistoryItems":250},"autoRules":"not-an-array"}""");
        var pkgBadRules = await fx.DataTransferService.ImportSettingsPackageJsonAsync(badRulesFile);
        pkgBadRules.Should().NotBeNull();
        pkgBadRules!.Settings.MaxHistoryItems.Should().Be(250);
        pkgBadRules.AutoRules.Should().BeEmpty();

        var legacyV1File = Path.Combine(fx.TempDirectory, "legacy_v1.json");
        await File.WriteAllTextAsync(legacyV1File, """{"MaxHistoryItems":333,"AutoPasteOnSelect":false}""");
        var pkgLegacy = await fx.DataTransferService.ImportSettingsPackageJsonAsync(legacyV1File);
        pkgLegacy.Should().NotBeNull();
        pkgLegacy!.Settings.MaxHistoryItems.Should().Be(333);

        var nullJsonFile = Path.Combine(fx.TempDirectory, "null.json");
        await File.WriteAllTextAsync(nullJsonFile, "null");
        await FluentActions.Awaiting(() => fx.DataTransferService.ImportSettingsPackageJsonAsync(nullJsonFile))
            .Should().ThrowAsync<InvalidDataException>();

        // ImportAsync missing file throws FileNotFoundException
        await FluentActions.Awaiting(() => fx.DataTransferService.ImportAsync(Path.Combine(fx.TempDirectory, "no_such_backup.json")))
            .Should().ThrowAsync<FileNotFoundException>();

        // REGRESSION 1: JSON-only import of an image entry must NOT persist a dangling ImagePath
        var jsonOnlyImgPath = Path.Combine(fx.TempDirectory, "json_only_img.json");
        var jsonManifest = """
        {
          "SchemaVersion": 1,
          "Groups": [{ "Name": "ImportedGrp", "Description": "", "IconKey": "folder", "AccentKind": "secondary" }],
          "Entries": [
            {
              "ContentType": 1,
              "SemanticKind": 0,
              "ContentHash": "img_dangling_hash_0001",
              "PreviewText": "PNG 10x10",
              "ImageFileName": "missing_on_disk.png",
              "GroupName": "ImportedGrp",
              "CreatedAtUtc": "2026-06-15T10:00:00Z",
              "LastUsedAtUtc": "2026-06-15T10:00:00Z"
            }
          ]
        }
        """;
        await File.WriteAllTextAsync(jsonOnlyImgPath, jsonManifest);
        var jsonImportRes = await fx.DataTransferService.ImportAsync(jsonOnlyImgPath);
        jsonImportRes.ImportedEntries.Should().Be(1);
        jsonImportRes.ImportedGroups.Should().Be(1);
        var importedJsonEntries = await fx.ClipboardRepository.QueryAsync(new ClipboardQuery { Limit = 50 });
        importedJsonEntries.Single(e => e.ContentHash == "img_dangling_hash_0001").ImagePath.Should().BeNull();

        // REGRESSION 2: ZIP import with forged ContentHash whose PNG bytes match an existing image is deduplicated!
        var realPng = TestPngFactory.CreateSolidPng(10, 10, new SKColor(80, 120, 200, 255));
        var realHash = ContentHashHelper.ComputeImageHash(realPng);
        var savedRel = await fx.ImageStorage.SavePngAsync(realHash, realPng);
        await fx.ClipboardRepository.UpsertAsync(
            ClipboardEntryBuilder.Image(savedRel, 10, 10).WithHash(realHash).Build());

        var forgedZipPath = Path.Combine(fx.TempDirectory, "forged_hash.ncbak");
        using (var zip = ZipFile.Open(forgedZipPath, ZipArchiveMode.Create))
        {
            var manifestEntry = zip.CreateEntry("manifest.json");
            await using (var sw = new StreamWriter(manifestEntry.Open(), Encoding.UTF8))
            {
                await sw.WriteAsync("""
                {
                  "SchemaVersion": 1,
                  "Groups": [],
                  "Entries": [
                    {
                      "ContentType": 1,
                      "SemanticKind": 0,
                      "ContentHash": "FORGED_FAKE_HASH_9999",
                      "PreviewText": "PNG 10x10",
                      "ImageFileName": "dup.png",
                      "CreatedAtUtc": "2026-06-15T10:00:00Z",
                      "LastUsedAtUtc": "2026-06-15T10:00:00Z"
                    },
                    {
                      "ContentType": 1,
                      "SemanticKind": 0,
                      "ContentHash": "INVALID_PNG_HASH_8888",
                      "PreviewText": "Bad PNG",
                      "ImageFileName": "bad.png",
                      "CreatedAtUtc": "2026-06-15T10:00:00Z",
                      "LastUsedAtUtc": "2026-06-15T10:00:00Z"
                    }
                  ]
                }
                """);
            }

            var dupImgEntry = zip.CreateEntry("images/dup.png");
            await using (var s = dupImgEntry.Open())
            {
                await s.WriteAsync(realPng);
            }

            var badImgEntry = zip.CreateEntry("images/bad.png");
            await using (var s = badImgEntry.Open())
            {
                await s.WriteAsync("NOT_A_PNG"u8.ToArray());
            }
        }

        var zipRes = await fx.DataTransferService.ImportAsync(forgedZipPath);
        zipRes.SkippedDuplicates.Should().Be(1);
        zipRes.ImportedImages.Should().Be(0);

        // Non-SqliteClipboardRepository fallback in PersistImportedBatchAsync
        var mockRepo = Substitute.For<IClipboardRepository>();
        mockRepo.QueryAsync(Arg.Any<ClipboardQuery>(), Arg.Any<CancellationToken>()).Returns([]);
        mockRepo.GetGroupsAsync(Arg.Any<CancellationToken>()).Returns([]);
        mockRepo.CreateGroupAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new ClipGroup { Id = 1, Name = "ImportedGrp" });
        mockRepo.UpsertAsync(Arg.Any<ClipboardEntry>(), Arg.Any<CancellationToken>())
            .Returns(ci => ci.Arg<ClipboardEntry>());
        var transferWithMock = new DataTransferService(mockRepo, fx.ImageStorage);
        (await transferWithMock.ImportAsync(jsonOnlyImgPath)).ImportedEntries.Should().Be(1);

        // Ditto import error cases + CF_TEXT / HTML / RTF + ms timestamp
        await FluentActions.Awaiting(() => fx.DataTransferService.ImportDittoDatabaseAsync(Path.Combine(fx.TempDirectory, "missing_ditto.db")))
            .Should().ThrowAsync<FileNotFoundException>();

        var noMainDitto = Path.Combine(fx.TempDirectory, "no_main_ditto.db");
        await using (var conn = new SqliteConnection($"Data Source={noMainDitto};Pooling=False"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "CREATE TABLE Other (id INTEGER);";
            await cmd.ExecuteNonQueryAsync();
        }

        await FluentActions.Awaiting(() => fx.DataTransferService.ImportDittoDatabaseAsync(noMainDitto))
            .Should().ThrowAsync<InvalidDataException>();

        var dittoDb = Path.Combine(fx.TempDirectory, "sample_ditto.db");
        await using (var conn = new SqliteConnection($"Data Source={dittoDb};Pooling=False"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE Main (
                    lID INTEGER PRIMARY KEY,
                    mText TEXT,
                    lDate INTEGER,
                    lastPasteDate INTEGER,
                    bIsGroup INTEGER DEFAULT 0,
                    lParentID INTEGER DEFAULT -1,
                    QuickPasteText TEXT
                );
                CREATE TABLE Data (
                    lID INTEGER PRIMARY KEY,
                    lParentID INTEGER,
                    strClipBoardFormat TEXT,
                    ooData BLOB
                );
                INSERT INTO Main (lID, mText, lDate, lastPasteDate, bIsGroup, lParentID)
                VALUES (1, 'Ditto Rich Clip', 1750000000000, 1750000000000, 0, -1);
                INSERT INTO Data (lID, lParentID, strClipBoardFormat, ooData)
                VALUES (1, 1, 'CF_TEXT', X'68656C6C6F00'),
                       (2, 1, 'HTML Format', X'3C623E68693C2F623E'),
                       (3, 1, 'Rich Text Format', X'7B5C727466317D');
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        var dittoFirst = await fx.DataTransferService.ImportDittoDatabaseAsync(dittoDb);
        dittoFirst.ImportedEntries.Should().Be(1);
        var dittoSecond = await fx.DataTransferService.ImportDittoDatabaseAsync(dittoDb);
        dittoSecond.SkippedDuplicates.Should().Be(1);

        // OcrImagePreprocessor: null/empty, corrupt, JPEG quality-stepping fallback (q88, q76, q64, final)
        OcrImagePreprocessor.PrepareForCloudUpload([], 1280, 1024).Format.Should().Be("raw");
        OcrImagePreprocessor.PrepareForCloudUpload("not-an-image"u8.ToArray(), 1280, 1024).Format.Should().Be("raw");

        // Noisy multi-color bitmap compresses poorly as PNG, triggering JPEG quality stepping
        var noisyPng = CreateNoisyPng(256, 256);
        var qStep = OcrImagePreprocessor.PrepareForCloudUpload(noisyPng, maxLongEdge: 0, maxRawPayloadBytes: 12_000);
        qStep.Format.Should().StartWith("jpeg");

        var tinyCap = OcrImagePreprocessor.PrepareForCloudUpload(noisyPng, maxLongEdge: 256, maxRawPayloadBytes: 500);
        tinyCap.Format.Should().Be("jpeg");

        // LocalImageStorageService edge cases
        await FluentActions.Awaiting(() => fx.ImageStorage.SavePngAsync("validhash1234", []))
            .Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => fx.ImageStorage.SavePngAsync("short", [1, 2, 3]))
            .Should().ThrowAsync<ArgumentException>();
        fx.ImageStorage.DeleteIfExists(null);
        fx.ImageStorage.DeleteIfExists("   ");

        // Locked file DeleteIfExists catch
        var lockedImgRel = await fx.ImageStorage.SavePngAsync("0123456789abcdef0123456789abcdef", realPng);
        var lockedImgFull = fx.ImageStorage.GetFullPath(lockedImgRel);
        using (var fs = new FileStream(lockedImgFull, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            fx.ImageStorage.DeleteIfExists(lockedImgRel);
            File.Exists(lockedImgFull).Should().BeTrue();
        }
    }

    private static byte[] CreateNoisyPng(int width, int height)
    {
        var rng = new Random(42);
        using var bmp = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                bmp.SetPixel(x, y, new SKColor((byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256), 255));
            }
        }

        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private sealed class CapturingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
