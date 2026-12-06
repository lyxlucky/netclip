using System.IO.Compression;
using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using NetClip.App.Converters;
using NetClip.App.Services;
using NetClip.App.Services.Latex;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Logging;
using NetClip.Infrastructure.Storage;
using NetClip.Infrastructure.Sync;
using NetClip.Infrastructure.UrlPreview;
using NetClip.Tests.TestHelpers;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Integration)]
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
            Assert.Equal((long)SchemaMigrator.LatestSchemaVersion, (long)(await verCmd.ExecuteScalarAsync())!);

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

    [Fact]
    public void Phase4_UrlPreviewCardViewModel_CoversAll6StatesAndSensitiveMaskToggle()
    {
        var vm = new UrlPreviewCardViewModel();
        Assert.True(UrlCanonicalizer.TryParse("https://github.com/AvaloniaUI/Avalonia/pull/99?token=secret123&utm_source=x&tab=files", out var parsed));

        // 1. ManualWait + L1 offline breakdown + sensitive value masking
        vm.ApplyL1Details(parsed!, UrlPreviewFetchMode.Manual);
        Assert.True(vm.IsManualWait);
        Assert.True(vm.IsHttps);
        Assert.Equal("GitHub PR #99", vm.KnownSiteBadge);
        Assert.Equal(1, vm.TrackingParamCount);
        Assert.True(vm.HasSensitiveParams);

        var tokenRow = Assert.Single(vm.QueryParams, q => q.Key == "token");
        Assert.Equal("••••••••", tokenRow.DisplayValue);
        tokenRow.ToggleRevealCommand.Execute(null);
        Assert.Equal("secret123", tokenRow.DisplayValue);
        tokenRow.ToggleRevealCommand.Execute(null);
        Assert.Equal("••••••••", tokenRow.DisplayValue);

        // 2. Loading
        vm.SetLoading();
        Assert.True(vm.IsLoading);

        // 3. Succeeded
        var now = DateTimeOffset.UtcNow;
        vm.ApplyRecord(new UrlPreviewRecord
        {
            UrlHash = parsed!.UrlHash,
            CanonicalUrl = parsed.CleanUrl,
            Host = parsed.Host,
            Status = UrlPreviewStatus.Succeeded,
            HttpStatusCode = 200,
            Title = "Avalonia PR #99",
            Description = "Great cross-platform UI PR",
            SiteName = "GitHub",
            FetchedAtUtc = now,
            ExpiresAtUtc = now.AddDays(7),
            LastAccessedAtUtc = now
        }, _ => null, now, loadImages: false);
        Assert.True(vm.IsSucceeded);
        Assert.Equal("Avalonia PR #99", vm.DisplayTitle);

        // 4. NonHtmlResource
        vm.ApplyRecord(new UrlPreviewRecord
        {
            UrlHash = parsed.UrlHash,
            CanonicalUrl = parsed.CleanUrl,
            Host = parsed.Host,
            Status = UrlPreviewStatus.NonHtmlResource,
            HttpStatusCode = 200,
            ContentType = "application/pdf",
            ContentLength = 4 * 1024 * 1024,
            FetchedAtUtc = now,
            ExpiresAtUtc = now.AddDays(7),
            LastAccessedAtUtc = now
        }, _ => null, now, loadImages: false);
        Assert.True(vm.IsNonHtmlResource);
        Assert.Contains("PDF", vm.NonHtmlSummary);

        // 5. BlockedByPolicy (sensitive allows manual override; loopback does NOT)
        vm.ApplyRecord(new UrlPreviewRecord
        {
            UrlHash = parsed.UrlHash,
            CanonicalUrl = parsed.CleanUrl,
            Host = parsed.Host,
            Status = UrlPreviewStatus.BlockedByPolicy,
            ErrorCode = "sensitive_query_param",
            FetchedAtUtc = now,
            ExpiresAtUtc = now,
            LastAccessedAtUtc = now
        }, _ => null, now, loadImages: false);
        Assert.True(vm.IsBlockedByPolicy);
        Assert.True(vm.CanManualOverrideSensitive);

        vm.ApplyRecord(new UrlPreviewRecord
        {
            UrlHash = parsed.UrlHash,
            CanonicalUrl = parsed.CleanUrl,
            Host = "127.0.0.1",
            Status = UrlPreviewStatus.BlockedByPolicy,
            ErrorCode = "loopback",
            FetchedAtUtc = now,
            ExpiresAtUtc = now,
            LastAccessedAtUtc = now
        }, _ => null, now, loadImages: false);
        Assert.True(vm.IsBlockedByPolicy);
        Assert.False(vm.CanManualOverrideSensitive);

        // 6. Failed
        vm.ApplyRecord(new UrlPreviewRecord
        {
            UrlHash = parsed.UrlHash,
            CanonicalUrl = parsed.CleanUrl,
            Host = parsed.Host,
            Status = UrlPreviewStatus.Failed,
            ErrorCode = "timeout",
            FetchedAtUtc = now,
            ExpiresAtUtc = now.AddMinutes(10),
            LastAccessedAtUtc = now
        }, _ => null, now, loadImages: false);
        Assert.True(vm.IsFailed);
        Assert.Contains("超时", vm.FailedDetail);
    }

    [Fact]
    public async Task Phase4_MainWindowViewModel_DebouncesRapidSelectionCancelsStaleFetchesAndCopiesCleanAndMarkdownLinks()
    {
        var dbPath = Path.Combine(_tempDir, "mwvm_url.db");
        var factory = new SqliteConnectionFactory(dbPath, pooling: false);
        var repo = new SqliteClipboardRepository(factory);
        var settingsRepo = new SqliteSettingsRepository(factory);
        var peerRepo = new SqliteLanPeerRepository(factory);
        var urlRepo = new SqliteUrlPreviewRepository(factory);
        var imgStorage = new LocalImageStorageService(Path.Combine(_tempDir, "imgs"));
        var gateway = new RecordingGateway();
        using var history = new ClipboardHistoryService(repo, settingsRepo, imgStorage, gateway, new StubForeground());
        await history.InitializeAsync();
        await using var lanSync = new LanSyncService(peerRepo, history, imgStorage);

        var fetchedUrls = new List<string>();
        var httpHandler = new StubHttpHandler(req =>
        {
            lock (fetchedUrls) fetchedUrls.Add(req.RequestUri!.AbsoluteUri);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"<html><head><title>Title for {req.RequestUri!.AbsolutePath}</title></head></html>", Encoding.UTF8, "text/html")
            };
        });
        using var urlPreviewSvc = new UrlPreviewService(
            urlRepo,
            () => history.CurrentSettings with { UrlPreviewLoadImages = false },
            Path.Combine(_tempDir, "url_cache"),
            customMessageHandler: httpHandler);

        var e1 = await history.CreateManualTextClipAsync("https://first.example.com/one?utm_source=x");
        var e2 = await history.CreateManualTextClipAsync("https://second.example.com/two?utm_medium=y&id=7");
        var e3 = await history.CreateManualTextClipAsync("Read https://embedded.example.com/doc for details.");
        Assert.NotNull(e1);
        Assert.NotNull(e2);
        Assert.NotNull(e3);

        using var vm = new MainWindowViewModel(
            history,
            imgStorage,
            uiPost: action => action());
        vm.UrlPreviewDebounceMs = 120;
        vm.AttachFluentServices(lanSync, urlPreviewService: urlPreviewSvc);
        await vm.RefreshAsync();

        var vm1 = vm.Entries.First(e => e.Id == e1!.Id);
        var vm2 = vm.Entries.First(e => e.Id == e2!.Id);
        var vm3 = vm.Entries.First(e => e.Id == e3!.Id);

        // Rapidly switch e1 -> e2 before 120ms debounce expires: e1 MUST be cancelled and never fetched!
        vm.SelectedEntry = vm1;
        await Task.Delay(30);
        vm.SelectedEntry = vm2;
        await AsyncWaitHelper.EnsureUntilAsync(
            () => vm.InspectorUrlPreview.IsSucceeded,
            "URL preview for second.example.com did not reach Succeeded state within timeout.",
            TimeSpan.FromSeconds(5));

        Assert.DoesNotContain(fetchedUrls, u => u.Contains("first.example.com", StringComparison.Ordinal));
        Assert.Contains(fetchedUrls, u => u.Contains("second.example.com", StringComparison.Ordinal));
        Assert.True(vm.IsInspectorUrlPreviewVisible);
        Assert.True(vm.InspectorUrlPreview.IsSucceeded);
        Assert.Equal("Title for /two", vm.InspectorUrlPreview.DisplayTitle);

        // Copy Clean URL & Copy Markdown Link
        await vm.CopyCleanSelectedUrlCommand.ExecuteAsync(vm2);
        Assert.Equal("https://second.example.com/two?id=7", gateway.LastWrittenText);

        await vm.CopySelectedUrlAsMarkdownCommand.ExecuteAsync(vm2);
        Assert.Equal("[Title for /two](https://second.example.com/two?id=7)", gateway.LastWrittenText);

        // Ordinary prose entry with embedded URL populates collapsible embedded URL list without auto-fetching
        vm.SelectedEntry = vm3;
        Assert.False(vm.IsInspectorUrlPreviewVisible);
        Assert.True(vm.HasInspectorEmbeddedUrls);
        var embedded = Assert.Single(vm.InspectorEmbeddedUrls);
        Assert.Equal("embedded.example.com", embedded.DisplayHost);
        Assert.DoesNotContain(fetchedUrls, u => u.Contains("embedded.example.com", StringComparison.Ordinal));

        await vm.LoadEmbeddedUrlPreviewCommand.ExecuteAsync(embedded);
        Assert.Equal("Title for /doc", embedded.PreviewTitle);
    }

    [Fact]
    public async Task Phase4_SettingsViewModel_PersistsLatexAndUrlSettingsTracksDirtyAndClearsUrlCache()
    {
        var dataDir = Path.Combine(_tempDir, "settings_p4");
        var cacheDir = Path.Combine(dataDir, "cache", "url_previews");
        Directory.CreateDirectory(cacheDir);
        var paths = new ResolvedStoragePaths(
            false, dataDir, Path.Combine(dataDir, "netclip.db"),
            Path.Combine(dataDir, "images"), Path.Combine(dataDir, "logs"),
            null, cacheDir);

        var factory = new SqliteConnectionFactory(paths.DatabasePath, pooling: false);
        var repo = new SqliteClipboardRepository(factory);
        var settingsRepo = new SqliteSettingsRepository(factory);
        var peerRepo = new SqliteLanPeerRepository(factory);
        var urlRepo = new SqliteUrlPreviewRepository(factory);
        var imgStorage = new LocalImageStorageService(paths.ImagesDirectory);
        using var history = new ClipboardHistoryService(repo, settingsRepo, imgStorage, new RecordingGateway(), new StubForeground());
        await history.InitializeAsync();
        await using var lanSync = new LanSyncService(peerRepo, history, imgStorage);
        var transfer = new DataTransferService(repo, imgStorage);
        using var urlSvc = new UrlPreviewService(urlRepo, () => history.CurrentSettings, cacheDir);

        // Seed 1 cached preview entry
        var now = DateTimeOffset.UtcNow;
        await urlRepo.UpsertAsync(new UrlPreviewRecord
        {
            UrlHash = "seed_hash",
            CanonicalUrl = "https://example.com",
            Host = "example.com",
            Status = UrlPreviewStatus.Succeeded,
            FetchedAtUtc = now,
            ExpiresAtUtc = now.AddDays(7),
            LastAccessedAtUtc = now
        });

        var svm = new SettingsViewModel(
            history, lanSync, transfer, new NoOpStartupRegistrationService(), paths,
            urlPreviewService: urlSvc);
        await svm.RefreshDynamicMetricsAsync();

        Assert.False(svm.HasUnsavedChanges);
        Assert.Contains("1 条", svm.UrlPreviewCacheSummaryDisplay);

        // Cross-tab search discovers new LaTeX & URL preview sections
        svm.SettingsSearchQuery = "LaTeX";
        Assert.Contains(svm.SettingsSearchResults, r => r.TabKey == "appearance" && r.Title.Contains("LaTeX"));
        svm.SettingsSearchQuery = "SSRF";
        Assert.Contains(svm.SettingsSearchResults, r => r.TabKey == "privacy" && r.Title.Contains("URL"));
        svm.SettingsSearchQuery = string.Empty;

        // Modify Tab 3, Tab 5, Tab 6 settings -> dirty tracking triggers
        svm.SelectedUrlPreviewFetchModeIndex = (int)UrlPreviewFetchMode.Manual;
        svm.UrlPreviewLoadImages = false;
        svm.NewIgnoredPreviewDomainText = "*.corp.local";
        svm.AddIgnoredPreviewDomainCommand.Execute(null);
        svm.LatexDefaultFontSize = 22;
        svm.SetLatexExportDpiCommand.Execute("3");
        svm.LatexExportTransparentBackground = true;
        svm.UrlPreviewCacheTtlDays = 14;
        svm.UrlPreviewMaxCacheMB = 120;

        Assert.True(svm.HasUnsavedChanges);
        await svm.SaveAndApplyCommand.ExecuteAsync(null);
        Assert.False(svm.HasUnsavedChanges);

        var saved = history.CurrentSettings;
        Assert.Equal(UrlPreviewFetchMode.Manual, saved.UrlPreviewFetchMode);
        Assert.False(saved.UrlPreviewLoadImages);
        Assert.Contains("*.corp.local", saved.UrlPreviewIgnoredDomains);
        Assert.Equal(22, saved.LatexDefaultFontSize);
        Assert.Equal(3, saved.LatexExportDpiScale);
        Assert.True(saved.LatexExportTransparentBackground);
        Assert.Equal(14, saved.UrlPreviewCacheTtlDays);
        Assert.Equal(120, saved.UrlPreviewMaxCacheMB);

        // Clear URL preview cache button clears repo & refreshes KPI display
        await svm.ClearUrlPreviewCacheCommand.ExecuteAsync(null);
        Assert.Contains("0 条", svm.UrlPreviewCacheSummaryDisplay);
        Assert.Equal(0, await urlRepo.GetCountAsync());
    }

    [Fact]
    public async Task Phase5_ClipEditorViewModel_AutoEnablesLatexPreviewAndWrapsIdempotently()
    {
        var dataDir = Path.Combine(_tempDir, "editor_p5");
        Directory.CreateDirectory(dataDir);
        var factory = new SqliteConnectionFactory(Path.Combine(dataDir, "netclip.db"), pooling: false);
        var repo = new SqliteClipboardRepository(factory);
        var settingsRepo = new SqliteSettingsRepository(factory);
        var imgStorage = new LocalImageStorageService(Path.Combine(dataDir, "images"));
        using var history = new ClipboardHistoryService(repo, settingsRepo, imgStorage, new RecordingGateway(), new StubForeground());
        await history.InitializeAsync();

        var latexEntry = new ClipboardEntry
        {
            Id = 42,
            ContentType = ClipboardContentType.Text,
            SemanticKind = SemanticClipKind.Latex,
            TextContent = @"\frac{a+b}{c}",
            PreviewText = @"\frac{a+b}{c}"
        };

        var editor = new ClipEditorViewModel(history, Array.Empty<ClipGroup>(), latexEntry);
        Assert.True(editor.IsLatexPreviewVisible);
        Assert.True(editor.HasDetectedLatex);
        Assert.Equal(@"\frac{a+b}{c}", editor.EditorLatexExpression);

        // Wrapping twice must be idempotent (never produces $$$$...$$$$)
        editor.WrapWithDisplayLatexCommand.Execute(null);
        Assert.Equal("$$\n\\frac{a+b}{c}\n$$", editor.ContentText);
        editor.WrapWithDisplayLatexCommand.Execute(null);
        Assert.Equal("$$\n\\frac{a+b}{c}\n$$", editor.ContentText);
        Assert.DoesNotContain("$$$$", editor.ContentText, StringComparison.Ordinal);

        // Toggle off/on works cleanly
        editor.ToggleLatexPreviewCommand.Execute(null);
        Assert.False(editor.IsLatexPreviewVisible);
        editor.ToggleLatexPreviewCommand.Execute(null);
        Assert.True(editor.IsLatexPreviewVisible);

        // Plain text entry starts with preview hidden
        var plainEntry = new ClipboardEntry
        {
            Id = 43,
            ContentType = ClipboardContentType.Text,
            SemanticKind = SemanticClipKind.Text,
            TextContent = "plain prose without formulas",
            PreviewText = "plain prose without formulas"
        };
        var plainEditor = new ClipEditorViewModel(history, Array.Empty<ClipGroup>(), plainEntry);
        Assert.False(plainEditor.IsLatexPreviewVisible);
        Assert.False(plainEditor.HasDetectedLatex);
    }

    [Fact]
    public async Task Phase5_URL_PRIV_01_EndToEnd_DebugLogging_EmitsZeroLatexFormulaOrUrlSecrets()
    {
        var loggerProvider = new InMemoryLoggerProvider();
        const string secretFormulaToken = "SecretAlphaFormula998877";
        const string secretUrlPath = "top-secret-repo-path-445566";
        const string secretQueryToken = "ghp_NeverLogThisSecretToken999";
        const string secretPageTitle = "ConfidentialInternalPageTitle776655";
        const string secretPageDesc = "ConfidentialInternalPageDescription332211";

        // 1. Run LaTeX detection + Skia rendering with Debug-level logging
        var rawLatex = $@"$$\frac{{{secretFormulaToken}}}{{x^2 + 1}}$$";
        var detection = LatexFormulaDetector.Analyze(rawLatex, autoDetectBareLatex: true, loggerProvider.CreateLogger("LatexDetector"));
        Assert.True(detection.HasLatex);

        var renderer = new SkiaLatexRenderer(loggerProvider.CreateLogger<SkiaLatexRenderer>());
        var renderResult = await renderer.RenderToPngAsync(
            detection.Segments[0].NormalizedFormula,
            new LatexRenderOptions(FontSize: 20f, DpiScale: 2f, ForegroundColorHex: "#1E293B", BackgroundColorHex: null, IsDisplayMode: true));
        Assert.True(renderResult.Succeeded);

        // 2. Run URL preview fetch with Debug-level logging (both safe fetch & sensitive-param block)
        var dbPath = Path.Combine(_tempDir, "priv_e2e.db");
        var factory = new SqliteConnectionFactory(dbPath, pooling: false);
        await using (var conn = await factory.CreateOpenConnectionAsync())
        {
            await SchemaMigrator.MigrateAsync(conn);
        }

        var urlRepo = new SqliteUrlPreviewRepository(factory);
        var cacheDir = Path.Combine(_tempDir, "priv_e2e_cache");
        var html = $"<html><head><title>{secretPageTitle}</title><meta name=\"description\" content=\"{secretPageDesc}\" /></head><body>ok</body></html>";
        var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(html, Encoding.UTF8, "text/html")
        });

        using var urlSvc = new UrlPreviewService(
            urlRepo,
            () => new AppSettings { UrlPreviewFetchMode = UrlPreviewFetchMode.OnSelect, UrlPreviewLoadImages = false },
            cacheDir,
            logger: loggerProvider.CreateLogger<UrlPreviewService>(),
            customMessageHandler: handler);

        var okPreview = await urlSvc.GetPreviewAsync($"https://docs.example.com/{secretUrlPath}?page=1");
        Assert.Equal(UrlPreviewStatus.Succeeded, okPreview.Status);
        Assert.Equal(secretPageTitle, okPreview.Title);

        var blockedPreview = await urlSvc.GetPreviewAsync($"https://docs.example.com/{secretUrlPath}?token={secretQueryToken}");
        Assert.Equal(UrlPreviewStatus.BlockedByPolicy, blockedPreview.Status);

        // 3. Verify at least some telemetry events were emitted, and ZERO secrets appear in any rendered message or property
        Assert.NotEmpty(loggerProvider.Records);
        foreach (var entry in loggerProvider.Records)
        {
            var payload = entry.Message + " " + string.Join(" ", entry.Properties.Select(kv => $"{kv.Key}={kv.Value}"));
            Assert.DoesNotContain(secretFormulaToken, payload, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(secretUrlPath, payload, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(secretQueryToken, payload, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(secretPageTitle, payload, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(secretPageDesc, payload, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _factory;
        public StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> factory) => _factory = factory;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_factory(request));
    }

    private sealed class RecordingGateway : IClipboardGateway
    {
        public string? LastWrittenText { get; private set; }
        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default) => Task.FromResult<ClipboardPayload?>(null);
        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default)
        {
            LastWrittenText = entry.TextContent;
            return Task.FromResult(true);
        }
    }

    private sealed class StubForeground : IForegroundWindowService
    {
        public nint CaptureForegroundWindow() => nint.Zero;
        public string? GetForegroundProcessName() => "TestHost";
        public string? GetProcessNameForWindow(nint windowHandle) => "TestHost";
        public Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default) => Task.CompletedTask;
        public void BringWindowToFront(nint windowHandle) { }
        public void TryEnableRoundedGlassWindow(nint windowHandle) { }
    }
}
