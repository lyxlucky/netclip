using Microsoft.Data.Sqlite;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Integration)]
public sealed class SqliteClipboardRepositoryTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteClipboardRepository _repo;
    private readonly SqliteSettingsRepository _settingsRepo;

    public SqliteClipboardRepositoryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "test.db");
        _factory = new SqliteConnectionFactory(dbPath, pooling: false);
        _repo = new SqliteClipboardRepository(_factory);
        _settingsRepo = new SqliteSettingsRepository(_factory);
    }

    public async ValueTask InitializeAsync()
    {
        await _repo.InitializeAsync();
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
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

        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Upsert_DeduplicatesByHashAndUpdatesLastUsed()
    {
        var t1 = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var t2 = t1.AddMinutes(5);

        var first = await _repo.UpsertAsync(MakeTextEntry("SQLite WAL mode", t1, "Code"));
        var second = await _repo.UpsertAsync(MakeTextEntry("SQLite WAL mode", t2, "WindowsTerminal"));

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(t2, second.LastUsedAtUtc);
        Assert.Equal("WindowsTerminal", second.SourceApp);

        var stats = await _repo.GetStatsAsync();
        Assert.Equal(1, stats.TotalCount);
    }

    [Fact]
    public async Task Query_SupportsChineseShortAndLongSearchAndFilters()
    {
        var baseTime = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        await _repo.UpsertAsync(MakeTextEntry("Avalonia 跨平台剪贴板工具", baseTime, "Code"));
        await _repo.UpsertAsync(MakeTextEntry("https://avaloniaui.net/docs?ref=100%", baseTime.AddSeconds(1), "chrome"));
        await _repo.UpsertAsync(new ClipboardEntry
        {
            ContentType = ClipboardContentType.Image,
            ContentHash = ContentHashHelper.ComputeImageHash(new byte[] { 1, 2, 3 }),
            PreviewText = "图片 (800 × 600, 12.0 KB)",
            ImagePath = "img1.png",
            ImageWidth = 800,
            ImageHeight = 600,
            ByteSize = 3,
            SourceApp = "SnippingTool",
            CreatedAtUtc = baseTime.AddSeconds(2),
            LastUsedAtUtc = baseTime.AddSeconds(2)
        });

        // 2-character Chinese search (uses escaped LIKE path)
        var zhShort = await _repo.QueryAsync(new ClipboardQuery { SearchText = "剪贴" });
        Assert.Single(zhShort);
        Assert.Contains("剪贴板", zhShort[0].TextContent);

        // 3+ character Chinese search (uses FTS5 trigram index)
        var zhLong = await _repo.QueryAsync(new ClipboardQuery { SearchText = "剪贴板工具" });
        Assert.Single(zhLong);

        // Special characters like % should not act as wildcards
        var pctSearch = await _repo.QueryAsync(new ClipboardQuery { SearchText = "100%" });
        Assert.Single(pctSearch);
        Assert.Contains("100%", pctSearch[0].TextContent);

        // Filter by image type
        var images = await _repo.QueryAsync(new ClipboardQuery { ContentType = ClipboardContentType.Image });
        Assert.Single(images);
        Assert.Equal("img1.png", images[0].ImagePath);
    }

    [Fact]
    public async Task PruneOverflow_PreservesPinnedEntriesAndReturnsRemovedImages()
    {
        var baseTime = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var pinned = await _repo.UpsertAsync(MakeTextEntry("Pinned Secret Template", baseTime, "Code"));
        await _repo.SetPinnedAsync(pinned.Id, true);

        // Insert 4 unpinned entries, oldest is an image
        await _repo.UpsertAsync(new ClipboardEntry
        {
            ContentType = ClipboardContentType.Image,
            ContentHash = "img_oldest",
            PreviewText = "oldest image",
            ImagePath = "oldest.png",
            ByteSize = 10,
            CreatedAtUtc = baseTime.AddSeconds(1),
            LastUsedAtUtc = baseTime.AddSeconds(1)
        });
        await _repo.UpsertAsync(MakeTextEntry("Item 2", baseTime.AddSeconds(2)));
        await _repo.UpsertAsync(MakeTextEntry("Item 3", baseTime.AddSeconds(3)));
        await _repo.UpsertAsync(MakeTextEntry("Item 4", baseTime.AddSeconds(4)));

        var removedImages = await _repo.PruneOverflowAsync(maxUnpinnedItems: 2);
        Assert.Contains("oldest.png", removedImages);

        var remaining = await _repo.QueryAsync(new ClipboardQuery());
        Assert.Equal(3, remaining.Count);
        Assert.True(remaining[0].IsPinned);
        Assert.Equal("Pinned Secret Template", remaining[0].TextContent);
        Assert.Equal("Item 4", remaining[1].TextContent);
        Assert.Equal("Item 3", remaining[2].TextContent);
    }

    [Fact]
    public async Task ClearUnpinned_DeletesOnlyNonPinnedItems()
    {
        var now = DateTimeOffset.UtcNow;
        var a = await _repo.UpsertAsync(MakeTextEntry("Keep me", now));
        await _repo.SetPinnedAsync(a.Id, true);
        await _repo.UpsertAsync(MakeTextEntry("Remove 1", now.AddSeconds(1)));
        await _repo.UpsertAsync(MakeTextEntry("Remove 2", now.AddSeconds(2)));

        var (deletedCount, _) = await _repo.ClearUnpinnedAsync();
        Assert.Equal(2, deletedCount);

        var list = await _repo.QueryAsync(new ClipboardQuery());
        Assert.Single(list);
        Assert.Equal("Keep me", list[0].TextContent);
    }

    [Fact]
    public async Task SettingsRepository_PersistsAndLoadsSettings()
    {
        var custom = new AppSettings
        {
            MaxHistoryItems = 250,
            HotkeyModifiers = HotkeyModifiers.Control | HotkeyModifiers.Shift,
            HotkeyKey = "H",
            AutoPasteOnSelect = false,
            ThemeMode = AppThemeMode.Dark,
            CaptureEnabled = false,
            IgnoredApps = new[] { "KeePass", "MySecretApp" }
        };

        await _settingsRepo.SaveAsync(custom);
        var loaded = await _settingsRepo.LoadAsync();

        Assert.Equal(250, loaded.MaxHistoryItems);
        Assert.Equal(HotkeyModifiers.Control | HotkeyModifiers.Shift, loaded.HotkeyModifiers);
        Assert.Equal("H", loaded.HotkeyKey);
        Assert.False(loaded.AutoPasteOnSelect);
        Assert.Equal(AppThemeMode.Dark, loaded.ThemeMode);
        Assert.False(loaded.CaptureEnabled);
        Assert.Equal(new[] { "KeePass", "MySecretApp" }, loaded.IgnoredApps);
    }

    [Fact]
    public async Task UpdateTextEntry_UpdatesContentHashAndFtsIndex()
    {
        var t1 = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var original = await _repo.UpsertAsync(MakeTextEntry("原始待办清单", t1));

        var newText = "已修改的生产发布清单";
        var updated = await _repo.UpdateTextEntryAsync(
            original.Id,
            newText,
            newText,
            ContentHashHelper.ComputeTextHash(newText),
            SemanticClipKind.Text,
            System.Text.Encoding.UTF8.GetByteCount(newText),
            t1.AddMinutes(2));

        Assert.NotNull(updated);
        Assert.Equal(original.Id, updated!.Id);
        Assert.Equal(newText, updated.TextContent);

        var oldHits = await _repo.QueryAsync(new ClipboardQuery { SearchText = "原始待办" });
        Assert.Empty(oldHits);

        var newHits = await _repo.QueryAsync(new ClipboardQuery { SearchText = "生产发布" });
        Assert.Single(newHits);
        Assert.Equal(original.Id, newHits[0].Id);
    }

    [Fact]
    public async Task UpdateTextEntry_MergesWithoutUniqueConflictAndPreservesPin()
    {
        var t1 = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var a = await _repo.UpsertAsync(MakeTextEntry("Target Text", t1));
        var b = await _repo.UpsertAsync(MakeTextEntry("Draft Text", t1.AddSeconds(1)));
        await _repo.SetPinnedAsync(b.Id, true);

        // Edit entry B to match entry A's content
        var merged = await _repo.UpdateTextEntryAsync(
            b.Id,
            "Target Text",
            "Target Text",
            ContentHashHelper.ComputeTextHash("Target Text"),
            SemanticClipKind.Text,
            11,
            t1.AddMinutes(1));

        Assert.NotNull(merged);
        Assert.Equal(a.Id, merged!.Id);
        Assert.True(merged.IsPinned);

        var all = await _repo.QueryAsync(new ClipboardQuery());
        Assert.Single(all);
    }

    [Fact]
    public async Task UpdatePreviewText_UpdatesImageCustomLabelAndIsSearchable()
    {
        var t1 = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var img = await _repo.UpsertAsync(new ClipboardEntry
        {
            ContentType = ClipboardContentType.Image,
            ContentHash = "img_edit_label",
            PreviewText = "图片 (400 × 300, 10.0 KB)",
            ImagePath = "img_edit.png",
            ImageWidth = 400,
            ImageHeight = 300,
            ByteSize = 10240,
            CreatedAtUtc = t1,
            LastUsedAtUtc = t1
        });

        var updated = await _repo.UpdatePreviewTextAsync(img.Id, "报销电子发票截图");
        Assert.NotNull(updated);
        Assert.Equal("报销电子发票截图", updated!.PreviewText);
        Assert.Equal("img_edit.png", updated.ImagePath);

        var hits = await _repo.QueryAsync(new ClipboardQuery { SearchText = "发票截图" });
        Assert.Single(hits);
    }

    [Fact]
    public async Task SchemaV2_SeedsDefaultGroupsAndRulesAndTracksPasteCount()
    {
        var groups = await _repo.GetGroupsAsync();
        Assert.Equal(3, groups.Count);
        Assert.Contains(groups, g => g.Name == "常用链接");
        Assert.Contains(groups, g => g.Name == "日常文案");
        Assert.Contains(groups, g => g.Name == "工作资料");

        var rules = await _repo.GetAutoRulesAsync();
        Assert.Equal(3, rules.Count);
        Assert.DoesNotContain(rules, r => r.Pattern.Contains("docker", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(rules, r => string.Equals(r.SourceAppFilter, "Code,Cursor", StringComparison.OrdinalIgnoreCase));

        var entry = await _repo.UpsertAsync(MakeTextEntry("https://example.com/docs", DateTimeOffset.UtcNow));
        await _repo.SetGroupAsync(entry.Id, groups[0].Id);
        await _repo.TouchLastUsedAsync(entry.Id, DateTimeOffset.UtcNow.AddSeconds(5), incrementPasteCount: true);

        var reloaded = await _repo.GetByIdAsync(entry.Id);
        Assert.NotNull(reloaded);
        Assert.Equal(1, reloaded!.PasteCount);
        Assert.Equal(groups[0].Id, reloaded.GroupId);
        Assert.Equal(groups[0].Name, reloaded.GroupName);
    }

    [Fact]
    public async Task FreshEmptyDb_SeedsLocalizedEverydayGroups_WhileExistingNonEmptyDb_IsUntouched()
    {
        // 1. Fresh empty DB in en-US gets everyday English groups
        var enDbPath = Path.Combine(_tempDir, "fresh_en.db");
        using (Loc.BeginScopedLanguage(AppLanguage.EnUs))
        {
            var enFactory = new SqliteConnectionFactory(enDbPath, pooling: false);
            var enRepo = new SqliteClipboardRepository(enFactory);
            await enRepo.InitializeAsync();

            var enGroups = await enRepo.GetGroupsAsync();
            Assert.Equal(3, enGroups.Count);
            Assert.Contains(enGroups, g => g.Name == "Saved Links");
            Assert.Contains(enGroups, g => g.Name == "Daily Snippets");
            Assert.Contains(enGroups, g => g.Name == "Work Materials");
        }

        // 2. Existing non-empty DB (user has legacy custom group + existing clip) is never overwritten on re-init
        var legacyDbPath = Path.Combine(_tempDir, "legacy_existing.db");
        var legacyFactory = new SqliteConnectionFactory(legacyDbPath, pooling: false);
        var legacyRepo = new SqliteClipboardRepository(legacyFactory);
        await legacyRepo.InitializeAsync();

        foreach (var seeded in await legacyRepo.GetGroupsAsync())
        {
            await legacyRepo.DeleteGroupAsync(seeded.Id);
        }

        var customGroup = await legacyRepo.CreateGroupAsync("我的历史项目", "老用户自定义分组", "folder", "secondary");
        await legacyRepo.UpsertAsync(MakeTextEntry("legacy clip content", DateTimeOffset.UtcNow));

        // Re-running InitializeAsync on an existing DB must leave user groups, rules, and clips intact
        var reopenedRepo = new SqliteClipboardRepository(legacyFactory);
        await reopenedRepo.InitializeAsync();

        var afterGroups = await reopenedRepo.GetGroupsAsync();
        var onlyGroup = Assert.Single(afterGroups);
        Assert.Equal(customGroup.Id, onlyGroup.Id);
        Assert.Equal("我的历史项目", onlyGroup.Name);
        Assert.Empty(await reopenedRepo.GetAutoRulesAsync());

        // 3. Legacy v1 DB that already holds clips must NOT receive new sample groups when migrating to v2+
        var v1DbPath = Path.Combine(_tempDir, "legacy_v1_nonempty.db");
        var v1Factory = new SqliteConnectionFactory(v1DbPath, pooling: false);
        await using (var conn = await v1Factory.CreateOpenConnectionAsync())
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE clipboard_entries (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    content_type INTEGER NOT NULL,
                    content_hash TEXT NOT NULL UNIQUE,
                    text_content TEXT NULL,
                    preview_text TEXT NOT NULL,
                    image_path TEXT NULL,
                    image_width INTEGER NULL,
                    image_height INTEGER NULL,
                    file_paths_json TEXT NULL,
                    byte_size INTEGER NOT NULL DEFAULT 0,
                    source_app TEXT NULL,
                    is_pinned INTEGER NOT NULL DEFAULT 0,
                    created_at_utc TEXT NOT NULL,
                    last_used_at_utc TEXT NOT NULL
                );
                CREATE TABLE app_settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                INSERT INTO clipboard_entries (content_type, content_hash, text_content, preview_text, byte_size, source_app, is_pinned, created_at_utc, last_used_at_utc)
                VALUES (0, 'legacyhash123', 'existing note', 'existing note', 13, 'Notepad', 0, '2025-01-01T00:00:00Z', '2025-01-01T00:00:00Z');
                PRAGMA user_version = 1;
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        var v1Repo = new SqliteClipboardRepository(v1Factory);
        await v1Repo.InitializeAsync();
        Assert.Empty(await v1Repo.GetGroupsAsync());
        Assert.Empty(await v1Repo.GetAutoRulesAsync());
        var v1Entries = await v1Repo.QueryAsync(new ClipboardQuery());
        Assert.Single(v1Entries);
    }

    private static ClipboardEntry MakeTextEntry(string text, DateTimeOffset ts, string? app = "Notepad")
    {
        return new ClipboardEntry
        {
            ContentType = ClipboardContentType.Text,
            ContentHash = ContentHashHelper.ComputeTextHash(text),
            TextContent = text,
            PreviewText = text,
            ByteSize = text.Length,
            SourceApp = app,
            CreatedAtUtc = ts,
            LastUsedAtUtc = ts
        };
    }
}
