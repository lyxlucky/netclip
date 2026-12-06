using System.Text;
using Avalonia;
using Microsoft.Data.Sqlite;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Storage;
using NetClip.Infrastructure.Sync;
using NetClip.Platform.Windows;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Integration)]
public sealed class Phase1CoreFeaturesTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteClipboardRepository _repo;
    private readonly SqliteSettingsRepository _settingsRepo;
    private readonly LocalImageStorageService _imageStorage;
    private readonly RichFakeGateway _gateway = new();
    private readonly StubForeground _foreground = new();
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 12, 5, 11, 0, 0, TimeSpan.Zero));
    private readonly ClipboardHistoryService _service;

    public Phase1CoreFeaturesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipPhase1Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _factory = new SqliteConnectionFactory(Path.Combine(_tempDir, "phase1.db"), pooling: false);
        _repo = new SqliteClipboardRepository(_factory);
        _settingsRepo = new SqliteSettingsRepository(_factory);
        _imageStorage = new LocalImageStorageService(Path.Combine(_tempDir, "images"));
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

    // --- 1. Multi-Format Rich Text (Schema v4: CF_HTML / CF_RTF / CF_UNICODETEXT) ---

    [Fact]
    public async Task MultiFormatRichText_SavesRestoresStripsAndCascadesOnDelete()
    {
        var htmlBytes = Encoding.UTF8.GetBytes("Version:0.9\r\n<b>Hello World</b>");
        var rtfBytes = Encoding.ASCII.GetBytes(@"{\rtf1\ansi \b Hello World\b0}");

        _gateway.NextReadPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = "Hello World",
            SourceApp = "WINWORD",
            AdditionalFormats =
            [
                new ClipboardFormatData(ClipboardFormatNames.Html, htmlBytes),
                new ClipboardFormatData(ClipboardFormatNames.Rtf, rtfBytes)
            ]
        };

        var saved = await _service.CaptureCurrentClipboardAsync();
        Assert.NotNull(saved);
        Assert.True(saved!.HasRichFormats);
        Assert.Contains(ClipboardFormatNames.Html, saved.AvailableFormats);
        Assert.Contains(ClipboardFormatNames.Rtf, saved.AvailableFormats);

        // Normal copy restores rich HTML + RTF formats
        Assert.True(await _service.CopyToClipboardAsync(saved, countAsPaste: true, forcePlainText: false));
        Assert.False(_gateway.LastWriteAsPlainText);
        Assert.NotNull(_gateway.LastWrittenRichFormats);
        Assert.Equal(2, _gateway.LastWrittenRichFormats!.Count);

        // Plain-text paste (Shift+Enter) strips rich formats
        Assert.True(await _service.CopyToClipboardAsync(saved, countAsPaste: true, forcePlainText: true));
        Assert.True(_gateway.LastWriteAsPlainText);
        Assert.Null(_gateway.LastWrittenRichFormats);

        // PasteAsPlainTextByDefault setting strips rich formats even on normal paste
        await _service.UpdateSettingsAsync(_service.CurrentSettings with { PasteAsPlainTextByDefault = true });
        Assert.True(await _service.CopyToClipboardAsync(saved, countAsPaste: true, forcePlainText: false));
        Assert.True(_gateway.LastWriteAsPlainText);
        Assert.Null(_gateway.LastWrittenRichFormats);

        // Editing plain text clears stale rich HTML/RTF payloads
        var edited = await _service.UpdateEntryContentAsync(saved.Id, "Edited Plain Text");
        Assert.NotNull(edited);
        Assert.False(edited!.HasRichFormats);
        Assert.Empty(await _repo.GetFormatsAsync(saved.Id));

        // Re-save a format and verify ON DELETE CASCADE removes it on delete
        await _repo.SaveFormatsAsync(saved.Id, [new ClipboardFormatData(ClipboardFormatNames.Html, htmlBytes)]);
        Assert.Single(await _repo.GetFormatsAsync(saved.Id));
        await _service.DeleteAsync(saved.Id);
        Assert.Empty(await _repo.GetFormatsAsync(saved.Id));
    }

    [Fact]
    public void RichFormatBytesNormalization_TrimsPaddingAndEnsuresNullTerminator()
    {
        var padded = new byte[] { (byte)'<', (byte)'b', (byte)'>', 0, 0, 0, 0xFF };
        var normalized = WindowsRichClipboardFormatService.NormalizeClipboardFormatBytes(padded);
        Assert.Equal("<b>", Encoding.ASCII.GetString(normalized));

        var terminated = WindowsRichClipboardFormatService.EnsureNullTerminated(normalized);
        Assert.Equal(4, terminated.Length);
        Assert.Equal(0, terminated[^1]);
    }

    // --- 2. Special Paste (16 Transforms) ---

    [Fact]
    public void SpecialPasteTransformer_TransformsAllSupportedOperationsAccurately()
    {
        var fixedGuid = Guid.Parse("12345678-1234-1234-1234-123456789abc");

        Assert.Equal("HELLO WORLD", SpecialPasteTransformer.Transform("Hello World", SpecialPasteTransform.UpperCase));
        Assert.Equal("hello world", SpecialPasteTransformer.Transform("Hello World", SpecialPasteTransform.LowerCase));
        Assert.Equal("Hello World Foo", SpecialPasteTransformer.Transform("hello WORLD foo", SpecialPasteTransform.CapitalizeWords));
        Assert.Equal("Hello world. Second sentence!", SpecialPasteTransformer.Transform("hELLO WORLD. sECOND SENTENCE!", SpecialPasteTransform.SentenceCase));
        Assert.Equal("hELLO wORLD", SpecialPasteTransformer.Transform("Hello World", SpecialPasteTransform.InvertCase));
        Assert.Equal("helloWorldApi", SpecialPasteTransformer.Transform("hello_world-API", SpecialPasteTransform.CamelCase));
        Assert.Equal("trimmed", SpecialPasteTransformer.Transform("   trimmed  \t ", SpecialPasteTransform.TrimWhitespace));
        Assert.Equal("line1 line2 line3", SpecialPasteTransformer.Transform("line1\r\nline2\nline3", SpecialPasteTransform.RemoveLineFeeds));
        Assert.Equal("abc" + Environment.NewLine, SpecialPasteTransformer.Transform("abc", SpecialPasteTransform.AppendOneLineFeed));
        Assert.Equal("abc" + Environment.NewLine + Environment.NewLine, SpecialPasteTransformer.Transform("abc", SpecialPasteTransform.AppendTwoLineFeeds));
        Assert.Equal("D:/VSCODEWORKSPACE/netclip/src", SpecialPasteTransformer.Transform(@"D:\VSCODEWORKSPACE\netclip\src", SpecialPasteTransform.PosixifyPaths));
        Assert.Equal("hello-world-2026", SpecialPasteTransformer.Transform("Hello, World! 2026", SpecialPasteTransform.Slugify));
        Assert.Equal("Hello  123", SpecialPasteTransformer.Transform("Hello 世界 123🚀", SpecialPasteTransform.AsciiOnly));
        Assert.Equal("12345678-1234-1234-1234-123456789abc", SpecialPasteTransformer.Transform(null, SpecialPasteTransform.NewGuid, guidFactory: () => fixedGuid));
        Assert.Equal("2026-12-05 11:00:00", SpecialPasteTransformer.Transform(null, SpecialPasteTransform.CurrentDateTime, _clock));
    }

    [Fact]
    public async Task ViewModel_SpecialPasteTransformsAtPasteTimeWithoutMutatingStoredEntry()
    {
        _gateway.NextReadPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = @"C:\Users\dev\project"
        };
        var entry = await _service.CaptureCurrentClipboardAsync();
        Assert.NotNull(entry);

        using var vm = new MainWindowViewModel(_service, _imageStorage, uiPost: a => a(), timeProvider: _clock, searchDebounceMs: 0);
        await vm.RefreshAsync();

        await vm.SpecialPasteCommand.ExecuteAsync(nameof(SpecialPasteTransform.PosixifyPaths));
        Assert.Equal("C:/Users/dev/project", _gateway.LastWrittenEntry?.TextContent);
        Assert.True(_gateway.LastWriteAsPlainText);

        // Original entry in SQLite must remain untouched
        var reloaded = await _repo.GetByIdAsync(entry!.Id);
        Assert.Equal(@"C:\Users\dev\project", reloaded!.TextContent);

        // Dynamic generator works directly
        await vm.SpecialPasteCommand.ExecuteAsync(nameof(SpecialPasteTransform.CurrentDateTime));
        Assert.Equal("2026-12-05 11:00:00", _gateway.LastWrittenEntry?.TextContent);
    }

    // --- 3. Window Placement, Resize Persistence & Ctrl+Space Lock ---

    [Fact]
    public void WindowPlacementHelper_ComputesCaretCursorRememberAndClampsToScreen()
    {
        var workArea = new PixelRect(0, 0, 1920, 1040);

        // AtCaret below caret
        var caretPos = WindowPlacementHelper.ComputeWindowPosition(
            WindowPositionMode.AtCaret, workArea, 660, 540,
            caretPoint: new ScreenPoint(400, 200), cursorPoint: new ScreenPoint(100, 100), savedPosition: null);
        Assert.Equal(400, caretPos.X);
        Assert.Equal(200 + WindowPlacementHelper.CaretVerticalOffsetPx, caretPos.Y);

        // AtCaret near bottom edge flips above caret
        var flippedPos = WindowPlacementHelper.ComputeWindowPosition(
            WindowPositionMode.AtCaret, workArea, 660, 540,
            caretPoint: new ScreenPoint(400, 900), cursorPoint: null, savedPosition: null);
        Assert.True(flippedPos.Y < 900 - 540);

        // AtCaret falls back to cursor when caret unavailable
        var fallbackCursor = WindowPlacementHelper.ComputeWindowPosition(
            WindowPositionMode.AtCaret, workArea, 660, 540,
            caretPoint: null, cursorPoint: new ScreenPoint(300, 250), savedPosition: null);
        Assert.Equal(308, fallbackCursor.X);
        Assert.Equal(262, fallbackCursor.Y);

        // RememberLast clamps out-of-bounds multi-monitor coordinate cleanly inside workArea
        var clamped = WindowPlacementHelper.ComputeWindowPosition(
            WindowPositionMode.RememberLast, workArea, 660, 540,
            caretPoint: null, cursorPoint: null, savedPosition: new PixelPoint(3000, 2000));
        Assert.Equal(1920 - 660 - WindowPlacementHelper.ScreenEdgeMarginPx, clamped.X);
        Assert.Equal(1040 - 540 - WindowPlacementHelper.ScreenEdgeMarginPx, clamped.Y);
    }

    [Fact]
    public async Task ViewModel_PersistsWindowBoundsAndTogglesAlwaysOpenLock()
    {
        using var vm = new MainWindowViewModel(_service, _imageStorage, uiPost: a => a(), searchDebounceMs: 0);

        Assert.False(vm.IsAlwaysOpenLocked);
        vm.ToggleAlwaysOpenLockCommand.Execute(null);
        Assert.True(vm.IsAlwaysOpenLocked);

        await vm.SaveWindowBoundsAsync(AppScreenMode.QuickPaste, 320, 180, 740, 580);
        var loaded = await _settingsRepo.LoadAsync();
        Assert.Equal(320, loaded.SavedQuickPasteX);
        Assert.Equal(180, loaded.SavedQuickPasteY);
        Assert.Equal(740, loaded.SavedQuickPasteWidth);
        Assert.Equal(580, loaded.SavedQuickPasteHeight);
    }

    // --- 4. Terminal Custom Paste Shortcuts ---

    [Fact]
    public async Task CustomPasteRules_ResolvePerAppShortcutsAndPersist()
    {
        var defaults = new AppSettings();
        Assert.Equal(PasteShortcutStyle.CtrlShiftV, defaults.ResolvePasteShortcut("WindowsTerminal"));
        Assert.Equal(PasteShortcutStyle.CtrlShiftV, defaults.ResolvePasteShortcut("WindowsTerminal.exe"));
        Assert.Equal(PasteShortcutStyle.ShiftInsert, defaults.ResolvePasteShortcut("PUTTY.exe"));
        Assert.Equal(PasteShortcutStyle.CtrlV, defaults.ResolvePasteShortcut("notepad"));

        var peerRepo = new SqliteLanPeerRepository(_factory);
        await using var lanSync = new LanSyncService(peerRepo, _service, _imageStorage);
        var transfer = new DataTransferService(_repo, _imageStorage);
        var paths = new ResolvedStoragePaths(false, _tempDir, Path.Combine(_tempDir, "phase1.db"), Path.Combine(_tempDir, "images"), Path.Combine(_tempDir, "logs"), null);
        var vm = new SettingsViewModel(_service, lanSync, transfer, new NoOpStartupRegistrationService(), paths);

        vm.NewPasteRuleProcessName = "alacritty";
        vm.SelectedPasteRuleShortcutIndex = (int)PasteShortcutStyle.CtrlShiftV;
        vm.AddCustomPasteRuleCommand.Execute(null);
        await vm.SaveAndApplyCommand.ExecuteAsync(null);

        var loaded = await _settingsRepo.LoadAsync();
        Assert.Equal(PasteShortcutStyle.CtrlShiftV, loaded.ResolvePasteShortcut("alacritty"));

        var ruleVm = vm.CustomPasteRules.First(r => r.ProcessName == "alacritty");
        vm.RemoveCustomPasteRuleCommand.Execute(ruleVm);
        await vm.SaveAndApplyCommand.ExecuteAsync(null);
        loaded = await _settingsRepo.LoadAsync();
        Assert.Equal(PasteShortcutStyle.CtrlV, loaded.ResolvePasteShortcut("alacritty"));
    }

    // --- 5. Infinite Scroll Pagination + Wildcard / Regex Search + Highlight ---

    [Fact]
    public async Task Pagination_LoadsIncrementallyPastSinglePageLimit()
    {
        for (var i = 1; i <= 25; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            _gateway.NextReadPayload = new ClipboardPayload
            {
                ContentType = ClipboardContentType.Text,
                TextContent = $"Paged Clipboard Record #{i:D2}"
            };
            await _service.CaptureCurrentClipboardAsync();
        }

        using var vm = new MainWindowViewModel(_service, _imageStorage, uiPost: a => a(), searchDebounceMs: 0, pageSize: 10);
        await vm.RefreshAsync();

        Assert.Equal(10, vm.Entries.Count);
        Assert.True(vm.HasMoreEntries);
        Assert.Equal(25, vm.AllCount);

        await vm.LoadNextPageAsync();
        Assert.Equal(20, vm.Entries.Count);
        Assert.True(vm.HasMoreEntries);

        await vm.LoadNextPageAsync();
        Assert.Equal(25, vm.Entries.Count);
        Assert.False(vm.HasMoreEntries);
    }

    [Fact]
    public async Task AdvancedSearch_SupportsWildcardRegexInvalidRegexGuardAndHighlightSpans()
    {
        await SeedTextAsync("docker compose up -d --build");
        await SeedTextAsync("ERR-404: resource not found");
        await SeedTextAsync("ERR-503: upstream unavailable");
        await SeedTextAsync("item_02_100%");

        // Wildcard (* and ?)
        var wildcardHits = await _repo.QueryAsync(new ClipboardQuery
        {
            SearchText = "docker*--build",
            MatchMode = SearchMatchMode.Wildcard
        });
        Assert.Single(wildcardHits);
        Assert.Contains("docker compose", wildcardHits[0].TextContent);

        var questionHits = await _repo.QueryAsync(new ClipboardQuery
        {
            SearchText = "item_?2_100%",
            MatchMode = SearchMatchMode.Wildcard
        });
        Assert.Single(questionHits);

        // Regex search with pagination
        var regexAll = await _repo.QueryAsync(new ClipboardQuery
        {
            SearchText = @"^ERR-\d{3}:",
            MatchMode = SearchMatchMode.Regex
        });
        Assert.Equal(2, regexAll.Count);

        var regexPage2 = await _repo.QueryAsync(new ClipboardQuery
        {
            SearchText = @"^ERR-\d{3}:",
            MatchMode = SearchMatchMode.Regex,
            Limit = 1,
            Offset = 1
        });
        Assert.Single(regexPage2);

        // Invalid regex degrades safely without throwing
        var invalidHits = await _repo.QueryAsync(new ClipboardQuery
        {
            SearchText = "[unclosed",
            MatchMode = SearchMatchMode.Regex
        });
        Assert.Empty(invalidHits);

        using var vm = new MainWindowViewModel(_service, _imageStorage, uiPost: a => a(), searchDebounceMs: 0);
        vm.ToggleRegexSearchCommand.Execute(null);
        Assert.True(vm.IsRegexSearch);
        vm.SearchText = "[unclosed";
        Assert.True(vm.HasInvalidRegex);
        vm.SearchText = @"ERR-\d+";
        Assert.False(vm.HasInvalidRegex);

        // Keyword highlight spans across all 3 modes
        var containsSpans = SearchHighlightMatcher.FindMatches("Hello world, hello!", "hello", SearchMatchMode.Contains);
        Assert.Equal(2, containsSpans.Count);
        Assert.Equal(new HighlightSpan(0, 5), containsSpans[0]);

        var wildcardSpans = SearchHighlightMatcher.FindMatches("docker compose up", "docker*up", SearchMatchMode.Wildcard);
        Assert.Single(wildcardSpans);
        Assert.Equal(new HighlightSpan(0, 17), wildcardSpans[0]);

        var regexSpans = SearchHighlightMatcher.FindMatches("ERR-404 and ERR-503", @"ERR-\d{3}", SearchMatchMode.Regex);
        Assert.Equal(2, regexSpans.Count);
    }

    private async Task SeedTextAsync(string text)
    {
        _clock.Advance(TimeSpan.FromSeconds(1));
        _gateway.NextReadPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = text
        };
        await _service.CaptureCurrentClipboardAsync();
    }

    private sealed class RichFakeGateway : IClipboardGateway
    {
        public ClipboardPayload? NextReadPayload { get; set; }
        public ClipboardEntry? LastWrittenEntry { get; private set; }
        public IReadOnlyList<ClipboardFormatData>? LastWrittenRichFormats { get; private set; }
        public bool LastWriteAsPlainText { get; private set; }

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
            LastWrittenRichFormats = richFormats;
            LastWriteAsPlainText = asPlainText;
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

    private sealed class FixedClock : TimeProvider
    {
        private DateTimeOffset _now;
        public FixedClock(DateTimeOffset start) => _now = start;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
        public override DateTimeOffset GetUtcNow() => _now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
