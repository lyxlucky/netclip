using System.Buffers.Binary;
using Avalonia.Controls;
using Microsoft.Data.Sqlite;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Logging;
using NetClip.Infrastructure.Storage;
using NetClip.Platform.Windows;
using Xunit;

namespace NetClip.Tests;

public sealed class Phase0RobustnessTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteClipboardRepository _repo;
    private readonly SqliteSettingsRepository _settingsRepo;
    private readonly LocalImageStorageService _imageStorage;
    private readonly FakeClipboardGateway _gateway = new();
    private readonly FakeForegroundWindowService _foreground = new();
    private readonly FakePrivacyInspector _privacy = new();
    private readonly MemoryLogger _logger = new();
    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 12, 4, 14, 0, 0, TimeSpan.Zero));
    private readonly ClipboardHistoryService _service;

    public Phase0RobustnessTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipPhase0Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _factory = new SqliteConnectionFactory(Path.Combine(_tempDir, "phase0.db"), pooling: false);
        _repo = new SqliteClipboardRepository(_factory);
        _settingsRepo = new SqliteSettingsRepository(_factory);
        _imageStorage = new LocalImageStorageService(Path.Combine(_tempDir, "images"));
        _service = new ClipboardHistoryService(
            _repo,
            _settingsRepo,
            _imageStorage,
            _gateway,
            _foreground,
            _clock,
            _privacy,
            _logger);
    }

    public async Task InitializeAsync() => await _service.InitializeAsync();

    public Task DisposeAsync()
    {
        _service.Dispose();
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }

        return Task.CompletedTask;
    }

    // --- 1. Privacy Clipboard Format Interception ---

    [Fact]
    public void PrivacyInspector_EvaluatesCanIncludeInClipboardHistoryBytesCorrectly()
    {
        Span<byte> zeroDword = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(zeroDword, 0);
        Assert.True(WindowsClipboardPrivacyInspector.IsCanIncludeInHistoryBlocked(zeroDword));

        Span<byte> oneDword = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(oneDword, 1);
        Assert.False(WindowsClipboardPrivacyInspector.IsCanIncludeInHistoryBlocked(oneDword));

        Assert.True(WindowsClipboardPrivacyInspector.IsCanIncludeInHistoryBlocked(ReadOnlySpan<byte>.Empty));
        Assert.True(WindowsClipboardPrivacyInspector.IsCanIncludeInHistoryBlocked(new byte[] { 0 }));
        Assert.False(WindowsClipboardPrivacyInspector.IsCanIncludeInHistoryBlocked(new byte[] { 1 }));
    }

    [Theory]
    [InlineData(WindowsClipboardPrivacyInspector.ExcludeFromMonitorFormatName)]
    [InlineData(WindowsClipboardPrivacyInspector.ClipboardViewerIgnoreFormatName)]
    [InlineData("CanIncludeInClipboardHistory=0")]
    public async Task Capture_SkipsBeforeReadingGateway_WhenPrivacyFormatPresent(string reason)
    {
        _privacy.ShouldIgnore = true;
        _privacy.Reason = reason;
        _gateway.NextReadPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = "top-secret-browser-password-999"
        };

        var captured = await _service.CaptureCurrentClipboardAsync();
        Assert.Null(captured);
        Assert.Equal(0, _gateway.ReadCount);
        Assert.Empty(await _service.QueryAsync(new ClipboardQuery()));

        // Verify diagnostic log records the format reason and NEVER leaks the secret text
        Assert.Contains(_logger.Entries, e => e.Message.Contains(reason, StringComparison.Ordinal));
        Assert.DoesNotContain(_logger.Entries, e => e.Message.Contains("top-secret-browser-password-999", StringComparison.Ordinal));
    }

    // --- 2. Cleanup Protection (Grouped + NeverAutoDelete + Pinned) ---

    [Fact]
    public async Task PruneOverflow_PreservesPinnedGroupedAndNeverAutoDeleteEntries()
    {
        var t0 = _clock.GetUtcNow();
        var groups = await _repo.GetGroupsAsync();
        var groupId = groups[0].Id;

        var pinned = await _repo.UpsertAsync(MakeTextEntry("Pinned Item", t0));
        await _repo.SetPinnedAsync(pinned.Id, true);

        var grouped = await _repo.UpsertAsync(MakeTextEntry("Grouped Command", t0.AddSeconds(1), groupId: groupId));

        var protectedEntry = await _repo.UpsertAsync(MakeTextEntry("Never Delete Item", t0.AddSeconds(2)));
        await _repo.SetNeverAutoDeleteAsync(protectedEntry.Id, true);

        // 3 unprotected entries (oldest is an image)
        await _repo.UpsertAsync(new ClipboardEntry
        {
            ContentType = ClipboardContentType.Image,
            ContentHash = "unprotected_old_img",
            PreviewText = "old img",
            ImagePath = "old_unprotected.png",
            ByteSize = 100,
            CreatedAtUtc = t0.AddSeconds(3),
            LastUsedAtUtc = t0.AddSeconds(3)
        });
        await _repo.UpsertAsync(MakeTextEntry("Normal Old", t0.AddSeconds(4)));
        await _repo.UpsertAsync(MakeTextEntry("Normal New", t0.AddSeconds(5)));

        // Keep only 1 unprotected entry
        var removedImages = await _repo.PruneOverflowAsync(maxUnpinnedItems: 1);
        Assert.Contains("old_unprotected.png", removedImages);

        var remaining = await _repo.QueryAsync(new ClipboardQuery());
        Assert.Equal(4, remaining.Count);
        Assert.Contains(remaining, e => e.Id == pinned.Id && e.IsPinned);
        Assert.Contains(remaining, e => e.Id == grouped.Id && e.GroupId == groupId);
        Assert.Contains(remaining, e => e.Id == protectedEntry.Id && e.NeverAutoDelete);
        Assert.Contains(remaining, e => e.TextContent == "Normal New");
        Assert.DoesNotContain(remaining, e => e.TextContent == "Normal Old");
    }

    [Fact]
    public async Task ClearUnpinned_PreservesPinnedGroupedAndNeverAutoDeleteEntries()
    {
        var t0 = _clock.GetUtcNow();
        var groups = await _repo.GetGroupsAsync();
        var groupId = groups[0].Id;

        var pinned = await _repo.UpsertAsync(MakeTextEntry("Keep Pinned", t0));
        await _repo.SetPinnedAsync(pinned.Id, true);

        var grouped = await _repo.UpsertAsync(MakeTextEntry("Keep Grouped", t0.AddSeconds(1), groupId: groupId));

        var neverDel = await _repo.UpsertAsync(MakeTextEntry("Keep NeverDelete", t0.AddSeconds(2)));
        await _repo.SetNeverAutoDeleteAsync(neverDel.Id, true);

        await _repo.UpsertAsync(new ClipboardEntry
        {
            ContentType = ClipboardContentType.Image,
            ContentHash = "grouped_protected_img",
            PreviewText = "grouped img",
            ImagePath = "grouped_keep.png",
            GroupId = groupId,
            ByteSize = 50,
            CreatedAtUtc = t0.AddSeconds(3),
            LastUsedAtUtc = t0.AddSeconds(3)
        });

        await _repo.UpsertAsync(new ClipboardEntry
        {
            ContentType = ClipboardContentType.Image,
            ContentHash = "normal_delete_img",
            PreviewText = "normal img",
            ImagePath = "normal_remove.png",
            ByteSize = 50,
            CreatedAtUtc = t0.AddSeconds(4),
            LastUsedAtUtc = t0.AddSeconds(4)
        });

        await _repo.UpsertAsync(MakeTextEntry("Delete Me", t0.AddSeconds(5)));

        var (deletedCount, removedImages) = await _repo.ClearUnpinnedAsync();
        Assert.Equal(2, deletedCount);
        Assert.Single(removedImages);
        Assert.Equal("normal_remove.png", removedImages[0]);

        var remaining = await _repo.QueryAsync(new ClipboardQuery());
        Assert.Equal(4, remaining.Count);
        Assert.Contains(remaining, e => e.Id == pinned.Id);
        Assert.Contains(remaining, e => e.Id == grouped.Id);
        Assert.Contains(remaining, e => e.Id == neverDel.Id);
        Assert.Contains(remaining, e => e.ImagePath == "grouped_keep.png");
    }

    [Fact]
    public async Task UpdateTextEntry_MergeConflictPreservesNeverAutoDeleteAndGroup()
    {
        var t0 = _clock.GetUtcNow();
        var groups = await _repo.GetGroupsAsync();
        var groupId = groups[0].Id;

        var existing = await _repo.UpsertAsync(MakeTextEntry("Shared Target", t0));
        var edited = await _repo.UpsertAsync(MakeTextEntry("Draft Before Merge", t0.AddSeconds(1), groupId: groupId));
        await _repo.SetNeverAutoDeleteAsync(edited.Id, true);

        var merged = await _repo.UpdateTextEntryAsync(
            edited.Id,
            "Shared Target",
            "Shared Target",
            ContentHashHelper.ComputeTextHash("Shared Target"),
            SemanticClipKind.Text,
            13,
            t0.AddMinutes(1));

        Assert.NotNull(merged);
        Assert.Equal(existing.Id, merged!.Id);
        Assert.True(merged.NeverAutoDelete);
        Assert.Equal(groupId, merged.GroupId);
    }

    // --- 3. MaxClipSizeMB & FTS5 64KB Truncation ---

    [Fact]
    public async Task Capture_SkipsOversizedTextAndImageWithoutWritingToDisk()
    {
        await _service.UpdateSettingsAsync(_service.CurrentSettings with { MaxClipSizeMB = 1 });
        Assert.Equal(1, _service.CurrentSettings.MaxClipSizeMB);
        Assert.Equal(1024L * 1024L, _service.CurrentSettings.MaxClipSizeBytes);

        // 1.1 MB text should be rejected
        _gateway.NextReadPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = new string('X', (1024 * 1024) + 10_000)
        };
        Assert.Null(await _service.CaptureCurrentClipboardAsync());

        // 1.1 MB image should be rejected BEFORE saving PNG file to disk
        _gateway.NextReadPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Image,
            ImagePngBytes = new byte[(1024 * 1024) + 10_000],
            ImageWidth = 2000,
            ImageHeight = 1500
        };
        Assert.Null(await _service.CaptureCurrentClipboardAsync());
        Assert.Empty(Directory.GetFiles(_imageStorage.ImagesDirectory));

        // Under-limit text succeeds
        _gateway.NextReadPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = "Small valid clip"
        };
        var ok = await _service.CaptureCurrentClipboardAsync();
        Assert.NotNull(ok);
        Assert.Contains(_logger.Entries, e => e.Level == AppLogLevel.Warning && e.Message.Contains("MaxClipSizeMB", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Fts5Index_TruncatesAt64KCharsWhilePreservingFullTextContent()
    {
        var prefix = "ALPHA_PREFIX_TOKEN " + new string('a', SchemaMigrator.FtsMaxIndexedChars - 100);
        var suffix = new string('b', 500) + " OMEGA_SUFFIX_TOKEN";
        var largeText = prefix + suffix;
        Assert.True(largeText.Length > SchemaMigrator.FtsMaxIndexedChars);

        var saved = await _repo.UpsertAsync(MakeTextEntry(largeText, _clock.GetUtcNow()));
        var reloaded = await _repo.GetByIdAsync(saved.Id);

        // Full original text must be completely intact
        Assert.NotNull(reloaded);
        Assert.Equal(largeText.Length, reloaded!.TextContent!.Length);
        Assert.EndsWith("OMEGA_SUFFIX_TOKEN", reloaded.TextContent, StringComparison.Ordinal);

        // Prefix within 64K chars is searchable via FTS5
        var prefixHits = await _repo.QueryAsync(new ClipboardQuery { SearchText = "ALPHA_PREFIX_TOKEN" });
        Assert.Single(prefixHits);
        Assert.Equal(saved.Id, prefixHits[0].Id);

        // Suffix past 64K chars is excluded from FTS5 trigram index
        var suffixHits = await _repo.QueryAsync(new ClipboardQuery { SearchText = "OMEGA_SUFFIX_TOKEN" });
        Assert.Empty(suffixHits);

        // FTS5 integrity check must succeed cleanly
        await using var conn = await _factory.CreateOpenConnectionAsync();
        await using var checkCmd = conn.CreateCommand();
        checkCmd.CommandText = "INSERT INTO clipboard_entries_fts(clipboard_entries_fts) VALUES('integrity-check');";
        await checkCmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task SchemaMigration_UpgradesExistingV2DatabaseToV3Cleanly()
    {
        var legacyDbPath = Path.Combine(_tempDir, "legacy_v2.db");
        var legacyFactory = new SqliteConnectionFactory(legacyDbPath, pooling: false);

        // Build a realistic v2 schema manually without never_auto_delete and with old external-content FTS
        await using (var conn = await legacyFactory.CreateOpenConnectionAsync())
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
                    last_used_at_utc TEXT NOT NULL,
                    semantic_kind INTEGER NOT NULL DEFAULT 0,
                    paste_count INTEGER NOT NULL DEFAULT 0,
                    group_id INTEGER NULL
                );
                CREATE TABLE clip_groups (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    name TEXT NOT NULL UNIQUE,
                    description TEXT NOT NULL DEFAULT '',
                    icon_key TEXT NOT NULL DEFAULT 'folder',
                    accent_kind TEXT NOT NULL DEFAULT 'secondary',
                    created_at_utc TEXT NOT NULL
                );
                CREATE TABLE auto_rules (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    name TEXT NOT NULL,
                    condition_type INTEGER NOT NULL,
                    pattern TEXT NOT NULL DEFAULT '',
                    source_app_filter TEXT NULL,
                    target_group_id INTEGER NOT NULL,
                    is_enabled INTEGER NOT NULL DEFAULT 1,
                    priority INTEGER NOT NULL DEFAULT 100
                );
                CREATE TABLE app_settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                CREATE VIRTUAL TABLE clipboard_entries_fts USING fts5(
                    text_content, preview_text, source_app,
                    content='clipboard_entries', content_rowid='id', tokenize='trigram'
                );
                INSERT INTO clipboard_entries (content_type, content_hash, text_content, preview_text, byte_size, source_app, is_pinned, created_at_utc, last_used_at_utc)
                VALUES (0, 'legacy_hash_1', 'LegacyV2HelloWorld', 'LegacyV2HelloWorld', 18, 'Code', 0, '2026-12-01T00:00:00Z', '2026-12-01T00:00:00Z');
                PRAGMA user_version = 2;
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        // Run v3 migration
        var legacyRepo = new SqliteClipboardRepository(legacyFactory);
        await legacyRepo.InitializeAsync();

        var hits = await legacyRepo.QueryAsync(new ClipboardQuery { SearchText = "LegacyV2Hello" });
        Assert.Single(hits);
        Assert.False(hits[0].NeverAutoDelete);

        await legacyRepo.SetNeverAutoDeleteAsync(hits[0].Id, true);
        var updated = await legacyRepo.GetByIdAsync(hits[0].Id);
        Assert.True(updated!.NeverAutoDelete);

        await using (var conn = await legacyFactory.CreateOpenConnectionAsync())
        {
            await using var verCmd = conn.CreateCommand();
            verCmd.CommandText = "PRAGMA user_version;";
            Assert.True((long)(await verCmd.ExecuteScalarAsync())! >= 3L);

            await using var checkCmd = conn.CreateCommand();
            checkCmd.CommandText = "INSERT INTO clipboard_entries_fts(clipboard_entries_fts) VALUES('integrity-check');";
            await checkCmd.ExecuteNonQueryAsync();
        }
    }

    // --- 4. UI / Wiring Fixes ---

    [Fact]
    public void GlassAppearanceHelper_MapsBlurIntensityToTransparencyLevelHint()
    {
        var high = GlassAppearanceHelper.ResolveTransparencyLevels("高 (24px)");
        Assert.Equal(WindowTransparencyLevel.AcrylicBlur, high[0]);

        var medium = GlassAppearanceHelper.ResolveTransparencyLevels("中 (16px)");
        Assert.Equal(WindowTransparencyLevel.Blur, medium[0]);

        var low = GlassAppearanceHelper.ResolveTransparencyLevels("低 (8px)");
        Assert.Single(low);
        Assert.Equal(WindowTransparencyLevel.Transparent, low[0]);

        var fallback = GlassAppearanceHelper.ResolveTransparencyLevels(null);
        Assert.Equal(WindowTransparencyLevel.AcrylicBlur, fallback[0]);
    }

    [Fact]
    public async Task TemporaryPause_AutoResumesViaTimerAndRefreshesViewModelState()
    {
        using var vm = new MainWindowViewModel(_service, _imageStorage, uiPost: a => a(), searchDebounceMs: 0);

        var settingsFired = 0;
        _service.SettingsChanged += (_, _) => settingsFired++;

        _service.PauseCaptureFor(TimeSpan.FromMinutes(15));
        Assert.True(_service.CapturePausedUntilUtc.HasValue);
        Assert.True(vm.IsTemporarilyPaused);
        Assert.False(vm.IsActivelyListening);
        Assert.Equal("NetClip 临时暂停中", vm.TrayStatusHeaderTitle);
        Assert.Equal("恢复", vm.TrayPauseButtonLabel);

        // Changing unrelated preference (theme) must NOT cancel the temporary pause
        await _service.UpdateSettingsAsync(_service.CurrentSettings with { ThemeMode = AppThemeMode.Dark });
        Assert.True(_service.CapturePausedUntilUtc.HasValue);
        Assert.True(vm.IsTemporarilyPaused);

        // Advance fake clock past 15 minutes so the TimeProvider timer fires automatically
        _clock.Advance(TimeSpan.FromMinutes(15));

        Assert.Null(_service.CapturePausedUntilUtc);
        Assert.False(vm.IsTemporarilyPaused);
        Assert.True(vm.IsActivelyListening);
        Assert.Equal("NetClip 正在监听", vm.TrayStatusHeaderTitle);
        Assert.Equal("暂停", vm.TrayPauseButtonLabel);
        Assert.True(settingsFired >= 2);
    }

    [Fact]
    public async Task ViewModel_DetailEditModeDistinguishesTextImageFilesAndTogglesNeverAutoDelete()
    {
        using var vm = new MainWindowViewModel(_service, _imageStorage, uiPost: a => a(), searchDebounceMs: 0);

        _gateway.NextReadPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Image,
            ImagePngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 },
            ImageWidth = 640,
            ImageHeight = 480
        };
        var img = await _service.CaptureCurrentClipboardAsync();
        Assert.NotNull(img);

        _clock.Advance(TimeSpan.FromSeconds(1));
        _gateway.NextReadPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Files,
            FilePaths = new[] { @"C:\temp\a.txt", @"C:\temp\b.txt" }
        };
        var files = await _service.CaptureCurrentClipboardAsync();
        Assert.NotNull(files);

        await vm.RefreshAsync();

        var imgVm = vm.Entries.First(e => e.Id == img!.Id);
        vm.OpenDetailEditCommand.Execute(imgVm);
        Assert.False(vm.IsSelectedEntryText);
        Assert.True(vm.IsSelectedEntryImage);
        Assert.False(vm.IsSelectedEntryFiles);
        Assert.True(vm.IsSelectedEntryMedia);

        // Toggle never-auto-delete via ViewModel command
        await vm.ToggleNeverAutoDeleteCommand.ExecuteAsync(vm.SelectedEntry);
        await vm.RefreshAsync(preferredSelectedId: img!.Id);
        Assert.True(vm.SelectedEntry!.NeverAutoDelete);
        Assert.Equal("已保护", vm.SelectedEntry.NeverAutoDeleteToggleLabel);

        var filesVm = vm.Entries.First(e => e.Id == files!.Id);
        vm.OpenDetailEditCommand.Execute(filesVm);
        Assert.False(vm.IsSelectedEntryText);
        Assert.False(vm.IsSelectedEntryImage);
        Assert.True(vm.IsSelectedEntryFiles);
        Assert.True(vm.IsSelectedEntryMedia);
        Assert.Equal("2 个项目", filesVm.FileCountLabel);
    }

    // --- 5. Rolling File Logger ---

    [Fact]
    public void RollingFileLogger_WritesStructuredLogsRotatesBySizeAndDateAndPrunesOldFiles()
    {
        var logsDir = Path.Combine(_tempDir, "rolling_logs");
        var logClock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero));

        // Seed an expired log file from 20 days ago
        Directory.CreateDirectory(logsDir);
        var expiredPath = Path.Combine(logsDir, "netclip-20261101.log");
        File.WriteAllText(expiredPath, "old log");

        using (var logger = new RollingFileLogger(
                   logsDir,
                   minimumLevel: AppLogLevel.Info,
                   maxFileSizeBytes: 4096,
                   retentionDays: 14,
                   maxRetainedFiles: 10,
                   timeProvider: logClock))
        {
            Assert.False(File.Exists(expiredPath));

            logger.LogInfo("TestCat", "Startup complete");
            logger.LogError("TestCat", "Simulated failure", new InvalidOperationException("Boom"));

            // Trigger size rollover within the same day (> 4096 bytes)
            for (var i = 0; i < 60; i++)
            {
                logger.LogWarning("Burst", $"Payload line #{i} " + new string('Z', 90));
            }

            // Advance to next day to trigger date rollover
            logClock.Advance(TimeSpan.FromDays(1));
            logger.LogInfo("NextDay", "Rolled to day 2");
        }

        var day1Base = Path.Combine(logsDir, "netclip-20261204.log");
        var day1Seq1 = Path.Combine(logsDir, "netclip-20261204.1.log");
        var day2Base = Path.Combine(logsDir, "netclip-20261205.log");

        Assert.True(File.Exists(day1Base));
        Assert.True(File.Exists(day1Seq1));
        Assert.True(File.Exists(day2Base));

        var day1Content = File.ReadAllText(day1Base);
        Assert.Contains("[INFO] [TestCat] Startup complete", day1Content);
        Assert.Contains("[ERROR] [TestCat] Simulated failure", day1Content);
        Assert.Contains("InvalidOperationException: Boom", day1Content);

        var day2Content = File.ReadAllText(day2Base);
        Assert.Contains("[INFO] [NextDay] Rolled to day 2", day2Content);
    }

    private static ClipboardEntry MakeTextEntry(string text, DateTimeOffset ts, long? groupId = null)
    {
        return new ClipboardEntry
        {
            ContentType = ClipboardContentType.Text,
            ContentHash = ContentHashHelper.ComputeTextHash(text),
            TextContent = text,
            PreviewText = text.Length > 100 ? text[..100] : text,
            ByteSize = System.Text.Encoding.UTF8.GetByteCount(text),
            SourceApp = "Code",
            GroupId = groupId,
            CreatedAtUtc = ts,
            LastUsedAtUtc = ts
        };
    }

    private sealed class FakeClipboardGateway : IClipboardGateway
    {
        public int ReadCount { get; private set; }
        public ClipboardPayload? NextReadPayload { get; set; }

        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default)
        {
            ReadCount++;
            return Task.FromResult(NextReadPayload);
        }

        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default)
            => Task.FromResult(true);
    }

    private sealed class FakeForegroundWindowService : IForegroundWindowService
    {
        public string? ActiveProcessName { get; set; } = "Code";
        public nint CaptureForegroundWindow() => 0;
        public string? GetForegroundProcessName() => ActiveProcessName;
        public Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default) => Task.CompletedTask;
        public void BringWindowToFront(nint windowHandle) { }
        public void TryEnableRoundedGlassWindow(nint windowHandle) { }
    }

    private sealed class FakePrivacyInspector : IClipboardPrivacyInspector
    {
        public bool ShouldIgnore { get; set; }
        public string? Reason { get; set; }

        public bool ShouldIgnoreCurrentClipboard(out string? reason)
        {
            reason = ShouldIgnore ? Reason : null;
            return ShouldIgnore;
        }
    }

    private sealed class MemoryLogger : IAppLogger
    {
        public List<(AppLogLevel Level, string Category, string Message, Exception? Exception)> Entries { get; } = new();
        public string? LogsDirectory => null;

        public void Log(AppLogLevel level, string category, string message, Exception? exception = null)
            => Entries.Add((level, category, message, exception));

        public void Dispose()
        {
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private readonly object _lock = new();
        private readonly List<ManualTimer> _timers = new();
        private DateTimeOffset _now;

        public ManualTimeProvider(DateTimeOffset start) => _now = start;

        public override DateTimeOffset GetUtcNow()
        {
            lock (_lock) return _now;
        }

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state);
            timer.Change(dueTime, period);
            lock (_lock) _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan delta)
        {
            List<ManualTimer> due;
            lock (_lock)
            {
                _now = _now.Add(delta);
                due = _timers.Where(t => !t.Disposed && t.NextFireUtc.HasValue && t.NextFireUtc.Value <= _now).ToList();
                foreach (var t in due)
                {
                    t.NextFireUtc = null;
                }
            }

            foreach (var t in due)
            {
                t.Fire();
            }
        }

        private sealed class ManualTimer : ITimer
        {
            private readonly ManualTimeProvider _provider;
            private readonly TimerCallback _callback;
            private readonly object? _state;

            public bool Disposed { get; private set; }
            public DateTimeOffset? NextFireUtc { get; set; }

            public ManualTimer(ManualTimeProvider provider, TimerCallback callback, object? state)
            {
                _provider = provider;
                _callback = callback;
                _state = state;
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (Disposed) return false;
                NextFireUtc = dueTime == Timeout.InfiniteTimeSpan ? null : _provider.GetUtcNow().Add(dueTime);
                return true;
            }

            public void Fire()
            {
                if (!Disposed)
                {
                    _callback(_state);
                }
            }

            public void Dispose() => Disposed = true;
            public ValueTask DisposeAsync()
            {
                Disposed = true;
                return ValueTask.CompletedTask;
            }
        }
    }
}
