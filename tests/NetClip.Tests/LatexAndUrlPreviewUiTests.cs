using System.IO.Compression;
using Microsoft.Data.Sqlite;
using NetClip.App.Converters;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Logging;
using Xunit;

namespace NetClip.Tests;

public sealed class LatexAndUrlPreviewUiTests : IDisposable
{
    private readonly string _tempDir;

    public LatexAndUrlPreviewUiTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"NetClip_LatexUrlUi_{Guid.NewGuid():N}");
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

    [Fact]
    public void Phase0_QueryPrefixParser_ParsesLatexAndUrlFilters()
    {
        foreach (var token in new[] { "type:latex", "type:math", "type:formula", "type:tex" })
        {
            var parsed = QueryPrefixParser.Parse($"{token} integral", SearchMatchMode.Contains);
            Assert.NotNull(parsed.SemanticFilter);
            Assert.Single(parsed.SemanticFilter!);
            Assert.Equal(SemanticClipKind.Latex, parsed.SemanticFilter![0]);
            Assert.Equal("integral", parsed.SearchText);
        }

        foreach (var token in new[] { "type:url", "type:link", "type:web" })
        {
            var parsed = QueryPrefixParser.Parse($"{token} github", SearchMatchMode.Contains);
            Assert.NotNull(parsed.SemanticFilter);
            Assert.Single(parsed.SemanticFilter!);
            Assert.Equal(SemanticClipKind.Link, parsed.SemanticFilter![0]);
            Assert.Equal("github", parsed.SearchText);
        }
    }

    [Fact]
    public void Phase0_EntryMetadata_MapsLinkAndLatexIconsAndBadges()
    {
        var now = DateTimeOffset.UtcNow;
        var linkEntry = new ClipboardEntry
        {
            Id = 1,
            ContentType = ClipboardContentType.Text,
            SemanticKind = SemanticClipKind.Link,
            ContentHash = "h1",
            TextContent = "https://github.com/AvaloniaUI/Avalonia",
            PreviewText = "https://github.com/AvaloniaUI/Avalonia",
            CreatedAtUtc = now,
            LastUsedAtUtc = now
        };
        var latexEntry = new ClipboardEntry
        {
            Id = 2,
            ContentType = ClipboardContentType.Text,
            SemanticKind = SemanticClipKind.Latex,
            ContentHash = "h2",
            TextContent = "$$E = mc^2$$",
            PreviewText = "$$E = mc^2$$",
            CreatedAtUtc = now,
            LastUsedAtUtc = now
        };

        using var linkVm = new ClipboardEntryViewModel(linkEntry, null, 1, now);
        using var latexVm = new ClipboardEntryViewModel(latexEntry, null, 2, now);

        Assert.Equal("IconLink", linkVm.LeadingIconKey);
        Assert.Equal("URL", linkVm.ShortFormatBadge);
        Assert.Equal("text/uri-list", linkVm.MimeLabel);
        Assert.Equal("网页链接", ClipboardConverters.FormatSemanticBadgeLabel(SemanticClipKind.Link));

        Assert.Equal("IconFunctions", latexVm.LeadingIconKey);
        Assert.Equal("LaTeX", latexVm.ShortFormatBadge);
        Assert.Equal("application/x-tex", latexVm.MimeLabel);
        Assert.Equal("LaTeX 公式", ClipboardConverters.FormatSemanticBadgeLabel(SemanticClipKind.Latex));
        Assert.True(latexVm.IsLatex);
    }

    [Fact]
    public void Phase0_AppSettingsSanitizer_ClampsAndComparesLatexAndUrlPreviewSettings()
    {
        var dirty = new AppSettings
        {
            LatexDefaultFontSize = 999,
            LatexExportDpiScale = 0,
            UrlPreviewFetchMode = (UrlPreviewFetchMode)99,
            UrlPreviewCacheTtlDays = 365,
            UrlPreviewMaxCacheMB = 1,
            UrlPreviewIgnoredDomains =
            [
                "  Mail.Google.Com ",
                "*.CORP.LOCAL",
                "mail.google.com",
                "invalid*mid.com",
                "bad/path.com",
                ""
            ]
        };

        var sanitized = AppSettingsSanitizer.Sanitize(dirty);
        Assert.Equal(36, sanitized.LatexDefaultFontSize);
        Assert.Equal(1, sanitized.LatexExportDpiScale);
        Assert.Equal(UrlPreviewFetchMode.OnSelect, sanitized.UrlPreviewFetchMode);
        Assert.Equal(90, sanitized.UrlPreviewCacheTtlDays);
        Assert.Equal(10, sanitized.UrlPreviewMaxCacheMB);
        Assert.Equal(["mail.google.com", "*.corp.local"], sanitized.UrlPreviewIgnoredDomains);

        var same = sanitized with { UrlPreviewIgnoredDomains = ["MAIL.GOOGLE.COM", "*.corp.local"] };
        var different = sanitized with { UrlPreviewIgnoredDomains = ["mail.google.com"] };

        Assert.True(AppSettingsSanitizer.AreEquivalent(sanitized, same));
        Assert.False(AppSettingsSanitizer.AreEquivalent(sanitized, different));
    }

    [Fact]
    public void Phase0_StoragePathResolver_PopulatesUrlPreviewCacheDirectoryInAllModes()
    {
        var stdDir = Path.Combine(_tempDir, "std");
        var appDir = Path.Combine(_tempDir, "app");
        Directory.CreateDirectory(stdDir);
        Directory.CreateDirectory(appDir);

        // Standard mode
        var std = StoragePathResolver.Resolve(appDir, stdDir);
        Assert.Equal(Path.Combine(stdDir, "cache", "url_previews"), std.UrlPreviewCacheDirectory);

        // Custom mode
        var customDir = Path.Combine(_tempDir, "custom_db_dir");
        StoragePathResolver.SaveCustomDatabasePath(customDir, stdDir);
        var custom = StoragePathResolver.Resolve(appDir, stdDir);
        Assert.Equal(Path.Combine(customDir, "cache", "url_previews"), custom.UrlPreviewCacheDirectory);

        // Portable mode
        File.WriteAllText(Path.Combine(appDir, StoragePathResolver.PortableFlagFileName), "1");
        var portable = StoragePathResolver.Resolve(appDir, stdDir);
        Assert.True(portable.IsPortableMode);
        Assert.Equal(Path.Combine(appDir, "data", "cache", "url_previews"), portable.UrlPreviewCacheDirectory);
    }

    [Fact]
    public async Task Phase0_SchemaMigrator_UpgradesToV10WithUrlPreviewsTableAndStats()
    {
        var dbPath = Path.Combine(_tempDir, "schema_v10.db");
        var factory = new SqliteConnectionFactory(dbPath, pooling: false);
        var repo = new SqliteClipboardRepository(factory);
        await repo.InitializeAsync();

        await using (var conn = await factory.CreateOpenConnectionAsync())
        {
            await using var verCmd = conn.CreateCommand();
            verCmd.CommandText = "PRAGMA user_version;";
            Assert.Equal(10L, (long)(await verCmd.ExecuteScalarAsync())!);

            await using var tblCmd = conn.CreateCommand();
            tblCmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name='url_previews';";
            Assert.Equal("url_previews", (string?)(await tblCmd.ExecuteScalarAsync()));
        }

        var now = DateTimeOffset.UtcNow;
        await repo.UpsertAsync(new ClipboardEntry
        {
            ContentType = ClipboardContentType.Text,
            SemanticKind = SemanticClipKind.Link,
            ContentHash = "link_hash",
            TextContent = "https://example.com",
            PreviewText = "https://example.com",
            ByteSize = 19,
            CreatedAtUtc = now,
            LastUsedAtUtc = now
        });
        await repo.UpsertAsync(new ClipboardEntry
        {
            ContentType = ClipboardContentType.Text,
            SemanticKind = SemanticClipKind.Latex,
            ContentHash = "latex_hash",
            TextContent = "$$a^2+b^2=c^2$$",
            PreviewText = "$$a^2+b^2=c^2$$",
            ByteSize = 15,
            CreatedAtUtc = now,
            LastUsedAtUtc = now
        });

        var stats = await repo.GetStatsAsync();
        Assert.Equal(1, stats.LinkCount);
        Assert.Equal(1, stats.LatexCount);
        Assert.Equal(2, stats.TotalCount);
    }

    [Fact]
    public async Task Phase0_PrivacyRedactionAndDiagnosticsBundle_ScrubUrlAndLatexFields()
    {
        Assert.True(SensitivePropertyRedactionEnricher.IsSensitivePropertyName("RawUrl"));
        Assert.True(SensitivePropertyRedactionEnricher.IsSensitivePropertyName("FullUrl"));
        Assert.True(SensitivePropertyRedactionEnricher.IsSensitivePropertyName("CanonicalUrl"));
        Assert.True(SensitivePropertyRedactionEnricher.IsSensitivePropertyName("FinalUrl"));
        Assert.True(SensitivePropertyRedactionEnricher.IsSensitivePropertyName("QueryString"));
        Assert.True(SensitivePropertyRedactionEnricher.IsSensitivePropertyName("LatexContent"));
        Assert.True(SensitivePropertyRedactionEnricher.IsSensitivePropertyName("FormulaSource"));
        Assert.True(SensitivePropertyRedactionEnricher.IsSensitivePropertyName("LatexExpression"));
        Assert.True(SensitivePropertyRedactionEnricher.IsSensitivePropertyName("PageTitle"));
        Assert.True(SensitivePropertyRedactionEnricher.IsSensitivePropertyName("PageDescription"));

        var dataDir = Path.Combine(_tempDir, "diag");
        var logsDir = Path.Combine(dataDir, "logs");
        var cacheDir = Path.Combine(dataDir, "cache", "url_previews");
        Directory.CreateDirectory(logsDir);
        Directory.CreateDirectory(cacheDir);
        File.WriteAllBytes(Path.Combine(cacheDir, "secret_thumb.png"), [0x89, 0x50, 0x4E, 0x47]);

        var paths = new ResolvedStoragePaths(
            IsPortableMode: false,
            DataDirectory: dataDir,
            DatabasePath: Path.Combine(dataDir, "netclip.db"),
            ImagesDirectory: Path.Combine(dataDir, "images"),
            LogsDirectory: logsDir,
            ConfiguredCustomDatabasePath: null,
            UrlPreviewCacheDirectory: cacheDir);

        var settings = new AppSettings
        {
            UrlPreviewIgnoredDomains = ["secret.corp.local", "private.internal.example"]
        };

        var bundlePath = Path.Combine(_tempDir, "phase0_diag.zip");
        var svc = new DiagnosticsBundleService();
        await svc.ExportBundleAsync(
            bundlePath,
            paths,
            settings,
            new ClipboardStats(5, 3, 1, 1, 0),
            dbSizeBytes: 1024,
            lanListenerRunning: false,
            lanPeerCount: 0,
            hotkeyConflictCount: 0,
            urlPreviewCacheEntries: 12,
            urlPreviewCacheBytes: 34567);

        using var zip = ZipFile.OpenRead(bundlePath);
        Assert.DoesNotContain(zip.Entries, e => e.FullName.Contains("secret_thumb.png", StringComparison.OrdinalIgnoreCase));

        using var envReader = new StreamReader(zip.GetEntry("environment.json")!.Open());
        var envJson = await envReader.ReadToEndAsync();
        Assert.Contains("\"LatexPreviewEnabled\": true", envJson);
        Assert.Contains("\"UrlPreviewFetchMode\": \"OnSelect\"", envJson);
        Assert.Contains("\"UrlPreviewCacheEntries\": 12", envJson);
        Assert.Contains("\"UrlPreviewCacheBytes\": 34567", envJson);

        using var setReader = new StreamReader(zip.GetEntry("settings-redacted.json")!.Open());
        var setJson = await setReader.ReadToEndAsync();
        Assert.DoesNotContain("secret.corp.local", setJson);
        Assert.DoesNotContain("private.internal.example", setJson);
        Assert.Contains("2 configured ignored preview domain rules redacted", setJson);
    }
}
