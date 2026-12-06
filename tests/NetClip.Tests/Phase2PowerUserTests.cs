using System.Text;
using Microsoft.Data.Sqlite;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Storage;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Integration)]
public sealed class Phase2PowerUserTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteClipboardRepository _repo;
    private readonly SqliteSettingsRepository _settingsRepo;
    private readonly LocalImageStorageService _imageStorage;
    private readonly DataTransferService _transferService;
    private readonly FakeGateway _gateway = new();
    private readonly StubForeground _foreground = new();
    private readonly AdvanceableClock _clock = new(new DateTimeOffset(2026, 12, 5, 11, 30, 0, TimeSpan.Zero));
    private readonly ClipboardHistoryService _service;

    public Phase2PowerUserTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipPhase2Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _factory = new SqliteConnectionFactory(Path.Combine(_tempDir, "phase2.db"), pooling: false);
        _repo = new SqliteClipboardRepository(_factory);
        _settingsRepo = new SqliteSettingsRepository(_factory);
        _imageStorage = new LocalImageStorageService(Path.Combine(_tempDir, "images"));
        _transferService = new DataTransferService(_repo, _imageStorage);
        _service = new ClipboardHistoryService(_repo, _settingsRepo, _imageStorage, _gateway, _foreground, _clock);
    }

    public async ValueTask InitializeAsync() => await _service.InitializeAsync();

    public ValueTask DisposeAsync()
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

        return ValueTask.CompletedTask;
    }

    // --- 1. Multi-Select Merge Paste, Batch Group/Delete & Drag-Drop Group Assignment ---

    [Fact]
    public async Task MultiSelect_MergePasteBatchGroupDragDropAndBatchDeleteWorkEndToEnd()
    {
        await SeedTextAsync("Alpha");
        await SeedTextAsync("Beta");
        await SeedTextAsync("Gamma");

        using var vm = new MainWindowViewModel(
            _service, _imageStorage, uiPost: a => a(), searchDebounceMs: 0, dataTransferService: _transferService);
        await vm.RefreshAsync();

        // Select top 2 entries (Gamma, Beta)
        vm.UpdateSelectedEntries([vm.Entries[0], vm.Entries[1]]);
        Assert.True(vm.HasMultipleSelected);
        Assert.Equal(2, vm.SelectedCount);

        await vm.MergePasteAsync(", ");
        Assert.Equal("Gamma, Beta", _gateway.LastWrittenEntry?.TextContent);

        await vm.MergePasteAsync("\n");
        Assert.Equal("Gamma\nBeta", _gateway.LastWrittenEntry?.TextContent);

        // Drag-drop assigns entire multi-selection when dragging one of the selected entries
        var targetGroup = vm.Groups[0];
        await vm.AssignEntryOrSelectionToGroupAsync(vm.Entries[0].Id, targetGroup.Id, targetGroup.Name);
        await vm.RefreshAsync();
        Assert.Equal(2, vm.Entries.Count(e => e.GroupId == targetGroup.Id));

        // Batch delete selected entries
        vm.UpdateSelectedEntries([vm.Entries[0], vm.Entries[1]]);
        await vm.BatchDeleteSelectedCommand.ExecuteAsync(null);
        await vm.RefreshAsync();
        Assert.Single(vm.Entries);
    }

    // --- 2. Multi-Hotkey Parser & Per-Clip Dedicated Hotkeys ---

    [Fact]
    public void HotkeyParser_ParsesNormalizesAndRejectsInvalidGestures()
    {
        Assert.True(HotkeyParser.TryParseGesture("ctrl + alt + m", out var mods, out var key));
        Assert.Equal(HotkeyModifiers.Control | HotkeyModifiers.Alt, mods);
        Assert.Equal("M", key);
        Assert.Equal("Ctrl+Alt+M", HotkeyParser.FormatGesture(mods, key));

        Assert.True(HotkeyParser.TryParseGesture("Alt+Shift+F9", out mods, out key));
        Assert.Equal(HotkeyModifiers.Alt | HotkeyModifiers.Shift, mods);
        Assert.Equal("F9", key);

        // Missing modifier must fail
        Assert.False(HotkeyParser.TryParseGesture("V", out _, out _));
        Assert.False(HotkeyParser.TryParseGesture("Ctrl+UnknownKey", out _, out _));

        // Action ID round-trips
        Assert.True(HotkeyActionIds.TryParseClipId(HotkeyActionIds.ForClip(42), out var clipId) && clipId == 42);
        Assert.True(HotkeyActionIds.TryParseCopyBufferStoreSlot(HotkeyActionIds.ForCopyBufferStore(2), out var storeSlot) && storeSlot == 2);
        Assert.True(HotkeyActionIds.TryParseCopyBufferPasteSlot(HotkeyActionIds.ForCopyBufferPaste(3), out var pasteSlot) && pasteSlot == 3);
    }

    [Fact]
    public async Task PerClipHotkey_EnforcesUniquenessAndProtectsFromCleanup()
    {
        var a = await SeedTextAsync("Company Email Signature");
        var b = await SeedTextAsync("Staging Deploy Command");
        await SeedTextAsync("Unprotected Scratchpad");

        await _service.SetEntryHotkeyAsync(a.Id, "ctrl+alt+m");
        var bound = await _service.GetEntriesWithHotkeysAsync();
        Assert.Single(bound);
        Assert.Equal("Ctrl+Alt+M", bound[0].HotkeyGesture);
        Assert.True(bound[0].IsCleanupProtected);

        // Re-binding the same gesture to B clears it from A
        await _service.SetEntryHotkeyAsync(b.Id, "Ctrl+Alt+M");
        var reloadedA = await _service.GetByIdAsync(a.Id);
        var reloadedB = await _service.GetByIdAsync(b.Id);
        Assert.Null(reloadedA!.HotkeyGesture);
        Assert.Equal("Ctrl+Alt+M", reloadedB!.HotkeyGesture);

        // ClearUnpinned preserves hotkey-bound entry B while deleting unprotected A & scratchpad
        var deleted = await _service.ClearUnpinnedAsync();
        Assert.Equal(2, deleted);
        var remaining = await _service.QueryAsync(new ClipboardQuery());
        Assert.Single(remaining);
        Assert.Equal(b.Id, remaining[0].Id);
    }

    // --- 3. Copy Buffers (1..3) & Auto-Expiration by Days ---

    [Fact]
    public async Task CopyBuffers_StorePasteClearIndependentlyAcrossAll3Slots()
    {
        var entry1 = await SeedTextAsync("Buffer One Payload");
        var entry2 = await SeedTextAsync("Buffer Two Payload");

        var initial = await _service.GetCopyBuffersAsync();
        Assert.Equal(3, initial.Count);
        Assert.All(initial, b => Assert.True(b.IsEmpty));

        await _service.StoreEntryToBufferAsync(1, entry1);
        await _service.StoreEntryToBufferAsync(2, entry2);

        var loaded = await _service.GetCopyBuffersAsync();
        Assert.Equal("Buffer One Payload", loaded[0].TextContent);
        Assert.Equal("Buffer Two Payload", loaded[1].TextContent);
        Assert.True(loaded[2].IsEmpty);

        Assert.True(await _service.PasteFromCopyBufferAsync(2));
        Assert.Equal("Buffer Two Payload", _gateway.LastWrittenEntry?.TextContent);
        Assert.False(await _service.PasteFromCopyBufferAsync(3));

        await _service.ClearCopyBufferAsync(1);
        loaded = await _service.GetCopyBuffersAsync();
        Assert.True(loaded[0].IsEmpty);
    }

    [Fact]
    public async Task AutoExpireDays_DeletesOnlyExpiredUnprotectedEntries()
    {
        var oldNormal = await SeedTextAsync("Old Normal Entry");
        var oldPinned = await SeedTextAsync("Old Pinned Entry");
        await _service.TogglePinAsync(oldPinned.Id, true);

        var oldNeverDel = await SeedTextAsync("Old NeverDelete Entry");
        await _service.ToggleNeverAutoDeleteAsync(oldNeverDel.Id, true);

        var oldHotkey = await SeedTextAsync("Old Hotkey Entry");
        await _service.SetEntryHotkeyAsync(oldHotkey.Id, "Ctrl+Alt+K");

        var groups = await _service.GetGroupsAsync();
        var oldGrouped = await SeedTextAsync("Old Grouped Entry");
        await _service.AssignGroupAsync(oldGrouped.Id, groups[0].Id);

        // Advance 45 days and add a fresh entry
        _clock.Advance(TimeSpan.FromDays(45));
        var freshNormal = await SeedTextAsync("Fresh Entry");

        // Enable 30-day auto-expiration
        await _service.UpdateSettingsAsync(_service.CurrentSettings with { AutoExpireDays = 30 });

        var remaining = await _service.QueryAsync(new ClipboardQuery());
        Assert.DoesNotContain(remaining, e => e.Id == oldNormal.Id);
        Assert.Contains(remaining, e => e.Id == oldPinned.Id);
        Assert.Contains(remaining, e => e.Id == oldNeverDel.Id);
        Assert.Contains(remaining, e => e.Id == oldHotkey.Id);
        Assert.Contains(remaining, e => e.Id == oldGrouped.Id);
        Assert.Contains(remaining, e => e.Id == freshNormal.Id);
    }

    // --- 4. Portable Mode, Custom DB Path, VACUUM, JSON/ZIP & Ditto Migration ---

    [Fact]
    public void StoragePathResolver_SupportsPortableFlagAndCustomEnvVarPath()
    {
        var fakeAppDir = Path.Combine(_tempDir, "app_portable");
        var fakeStdDir = Path.Combine(_tempDir, "std_localappdata");
        Directory.CreateDirectory(fakeAppDir);
        Directory.CreateDirectory(fakeStdDir);

        // Standard mode by default
        var std = StoragePathResolver.Resolve(fakeAppDir, fakeStdDir);
        Assert.False(std.IsPortableMode);
        Assert.Equal(Path.Combine(fakeStdDir, "netclip.db"), std.DatabasePath);

        // Custom DB path with environment variable expansion
        var customTemplate = Path.Combine("%TEMP%", "NetClipCustomTest_" + Guid.NewGuid().ToString("N"), "custom.db");
        StoragePathResolver.SaveCustomDatabasePath(customTemplate, fakeStdDir);
        var custom = StoragePathResolver.Resolve(fakeAppDir, fakeStdDir);
        Assert.False(custom.IsPortableMode);
        Assert.EndsWith("custom.db", custom.DatabasePath, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("%TEMP%", custom.DatabasePath, StringComparison.OrdinalIgnoreCase);

        // Portable flag overrides custom DB path
        File.WriteAllText(Path.Combine(fakeAppDir, StoragePathResolver.PortableFlagFileName), "portable");
        var portable = StoragePathResolver.Resolve(fakeAppDir, fakeStdDir);
        Assert.True(portable.IsPortableMode);
        Assert.Equal(Path.Combine(fakeAppDir, "data", "netclip.db"), portable.DatabasePath);
    }

    [Fact]
    public async Task VacuumAndJsonZipRoundTrip_PreserveEntriesRichFormatsAndImages()
    {
        var htmlBytes = Encoding.UTF8.GetBytes("<b>Exported Rich Text</b>");
        _gateway.NextReadPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = "Exported Rich Text",
            AdditionalFormats = [new ClipboardFormatData(ClipboardFormatNames.Html, htmlBytes)]
        };
        var textEntry = await _service.CaptureCurrentClipboardAsync();
        await _service.ToggleNeverAutoDeleteAsync(textEntry!.Id, true);
        await _service.SetEntryHotkeyAsync(textEntry.Id, "Ctrl+Alt+X");

        var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 10, 20, 30, 40 };
        _clock.Advance(TimeSpan.FromSeconds(1));
        _gateway.NextReadPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Image,
            ImagePngBytes = pngBytes,
            ImageWidth = 120,
            ImageHeight = 80
        };
        await _service.CaptureCurrentClipboardAsync();

        // VACUUM maintenance check
        var vacuum = await _service.CompactDatabaseAsync();
        Assert.True(vacuum.SizeAfterBytes > 0);

        // Export JSON & ZIP
        var jsonPath = Path.Combine(_tempDir, "export.json");
        var zipPath = Path.Combine(_tempDir, "export.zip");
        Assert.Equal(2, await _transferService.ExportJsonAsync(jsonPath));
        Assert.Equal(2, await _transferService.ExportZipAsync(zipPath));

        // Import ZIP into a brand-new database + image directory
        var targetDir = Path.Combine(_tempDir, "restored");
        var targetFactory = new SqliteConnectionFactory(Path.Combine(targetDir, "restored.db"), pooling: false);
        var targetRepo = new SqliteClipboardRepository(targetFactory);
        await targetRepo.InitializeAsync();
        var targetImages = new LocalImageStorageService(Path.Combine(targetDir, "images"));
        var targetTransfer = new DataTransferService(targetRepo, targetImages);

        var importRes = await targetTransfer.ImportAsync(zipPath);
        Assert.Equal(2, importRes.ImportedEntries);
        Assert.Equal(1, importRes.ImportedImages);
        Assert.Equal(0, importRes.SkippedDuplicates);

        // Re-importing JSON skips duplicates
        var dupRes = await targetTransfer.ImportAsync(jsonPath);
        Assert.Equal(0, dupRes.ImportedEntries);
        Assert.Equal(2, dupRes.SkippedDuplicates);

        // Verify restored entry preserved NeverAutoDelete, HotkeyGesture, Rich HTML, and PNG image on disk
        var restoredEntries = await targetRepo.QueryAsync(new ClipboardQuery());
        var restoredText = restoredEntries.Single(e => e.ContentType == ClipboardContentType.Text);
        Assert.True(restoredText.NeverAutoDelete);
        Assert.Equal("Ctrl+Alt+X", restoredText.HotkeyGesture);
        Assert.Single(await targetRepo.GetFormatsAsync(restoredText.Id));

        var restoredImg = restoredEntries.Single(e => e.ContentType == ClipboardContentType.Image);
        Assert.True(File.Exists(targetImages.GetFullPath(restoredImg.ImagePath!)));
    }

    [Fact]
    public async Task DittoDatabaseImporter_MigratesGroupsEntriesFlagsAndRichHtml()
    {
        var dittoPath = Path.Combine(_tempDir, "Ditto.db");
        var connStr = new SqliteConnectionStringBuilder { DataSource = dittoPath, Pooling = false }.ToString();
        await using (var conn = new SqliteConnection(connStr))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE Main (
                    lID INTEGER PRIMARY KEY,
                    lDate INTEGER,
                    lastPasteDate INTEGER,
                    mText TEXT,
                    bIsGroup INTEGER,
                    lParentID INTEGER,
                    stickyPosition INTEGER,
                    lDontAutoDelete INTEGER
                );
                CREATE TABLE Data (
                    lID INTEGER PRIMARY KEY,
                    lParentID INTEGER,
                    strClipBoardFormat TEXT,
                    ooData BLOB
                );
                INSERT INTO Main VALUES (10, 1700000000, 1700000000, 'Ditto SQL 收藏', 1, -1, 0, 0);
                INSERT INTO Main VALUES (11, 1700000100, 1700000200, 'SELECT * FROM users;', 0, 10, 1, 1);
                INSERT INTO Main VALUES (12, 1700000300, 1700000300, 'Rich Web Snippet', 0, -1, 0, 0);
                """;
            await cmd.ExecuteNonQueryAsync();

            await using var dataCmd = conn.CreateCommand();
            dataCmd.CommandText = "INSERT INTO Data (lID, lParentID, strClipBoardFormat, ooData) VALUES (1, 12, 'CF_UNICODETEXT', @uni), (2, 12, 'HTML Format', @html);";
            dataCmd.Parameters.AddWithValue("@uni", Encoding.Unicode.GetBytes("Rich Web Snippet Full\0"));
            dataCmd.Parameters.AddWithValue("@html", Encoding.UTF8.GetBytes("<b>Rich Web Snippet Full</b>\0"));
            await dataCmd.ExecuteNonQueryAsync();
        }

        var result = await _transferService.ImportDittoDatabaseAsync(dittoPath);
        Assert.Equal(2, result.ImportedEntries);
        Assert.Equal(1, result.ImportedGroups);

        var entries = await _repo.QueryAsync(new ClipboardQuery());
        var sqlEntry = entries.Single(e => e.TextContent == "SELECT * FROM users;");
        Assert.True(sqlEntry.IsPinned);
        Assert.True(sqlEntry.NeverAutoDelete);
        Assert.Equal("Ditto SQL 收藏", sqlEntry.GroupName);

        var richEntry = entries.Single(e => e.TextContent == "Rich Web Snippet Full");
        Assert.True(richEntry.HasRichFormats);
        Assert.Single(await _repo.GetFormatsAsync(richEntry.Id));
    }

    private async Task<ClipboardEntry> SeedTextAsync(string text)
    {
        _clock.Advance(TimeSpan.FromSeconds(1));
        _gateway.NextReadPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = text
        };
        return (await _service.CaptureCurrentClipboardAsync())!;
    }

    private sealed class FakeGateway : IClipboardGateway
    {
        public ClipboardPayload? NextReadPayload { get; set; }
        public ClipboardEntry? LastWrittenEntry { get; private set; }

        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default)
            => Task.FromResult(NextReadPayload);

        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default)
            => WriteAsync(entry, imageBytes, null, false, ct);

        public Task<bool> WriteAsync(
            ClipboardEntry entry,
            byte[]? imageBytes,
            IReadOnlyList<ClipboardFormatData>? richFormats,
            bool asPlainText,
            CancellationToken ct = default)
        {
            LastWrittenEntry = entry;
            return Task.FromResult(true);
        }
    }

    private sealed class StubForeground : IForegroundWindowService
    {
        public nint CaptureForegroundWindow() => 0;
        public string? GetForegroundProcessName() => "Code";
        public Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default) => Task.CompletedTask;
        public void BringWindowToFront(nint windowHandle) { }
        public void TryEnableRoundedGlassWindow(nint windowHandle) { }
    }

    private sealed class AdvanceableClock : TimeProvider
    {
        private DateTimeOffset _now;
        public AdvanceableClock(DateTimeOffset start) => _now = start;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
        public override DateTimeOffset GetUtcNow() => _now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
