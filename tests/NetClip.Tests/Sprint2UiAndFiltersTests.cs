using System.Text;
using Avalonia.Input;
using Microsoft.Data.Sqlite;
using NetClip.App.Controls;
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
public sealed class Sprint2UiAndFiltersTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteClipboardRepository _repo;
    private readonly SqliteSettingsRepository _settingsRepo;
    private readonly LocalImageStorageService _imageStorage;
    private readonly FakeGateway _gateway = new();
    private readonly StubForeground _foreground = new();
    private readonly ControllableHotkeyService _hotkeyService = new();
    private readonly AdvanceableClock _clock = new(new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero));
    private readonly ClipboardHistoryService _service;

    public Sprint2UiAndFiltersTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipSprint2Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _factory = new SqliteConnectionFactory(Path.Combine(_tempDir, "sprint2.db"), pooling: false);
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

    // --- 1. HotkeyRecorderBox Key Mapping & Formatting ---

    [Fact]
    public void HotkeyRecorderBox_MapsAvaloniaKeysNormalizesAndRejectsInvalidInputs()
    {
        Assert.True(HotkeyRecorderBox.TryBuildGestureFromKey(
            Key.M, KeyModifiers.Control | KeyModifiers.Alt, out var mods, out var key, out var formatted));
        Assert.Equal(HotkeyModifiers.Control | HotkeyModifiers.Alt, mods);
        Assert.Equal("M", key);
        Assert.Equal("Ctrl+Alt+M", formatted);
        Assert.Equal("Ctrl + Alt + M", HotkeyRecorderBox.FormatDisplayGesture(formatted));

        Assert.True(HotkeyRecorderBox.TryBuildGestureFromKey(
            Key.F9, KeyModifiers.Alt | KeyModifiers.Shift, out mods, out key, out formatted));
        Assert.Equal("Alt+Shift+F9", formatted);

        Assert.True(HotkeyRecorderBox.TryBuildGestureFromKey(
            Key.NumPad3, KeyModifiers.Control | KeyModifiers.Shift, out _, out key, out formatted));
        Assert.Equal("3", key);
        Assert.Equal("Ctrl+Shift+3", formatted);

        Assert.True(HotkeyRecorderBox.TryBuildGestureFromKey(
            Key.Space, KeyModifiers.Meta | KeyModifiers.Alt, out _, out key, out formatted));
        Assert.Equal("Alt+Win+Space", formatted);

        // Modifier-only keys and unmodified keys must be rejected
        Assert.False(HotkeyRecorderBox.TryBuildGestureFromKey(Key.LeftCtrl, KeyModifiers.Control, out _, out _, out _));
        Assert.False(HotkeyRecorderBox.TryBuildGestureFromKey(Key.V, KeyModifiers.None, out _, out _, out _));
    }

    // --- 2. Live Hotkey Recording, Disabling & Conflict Reporting ---

    [Fact]
    public async Task HotkeyRecording_UpdatesAllGlobalAndPerClipHotkeysAndSurfacesConflicts()
    {
        var entry = await SeedTextAsync("Deployment snippet", "Code");
        using var vm = CreateViewModel();
        await vm.RefreshAsync();

        // 1) Update Workbench hotkey & Plain-Text hotkey cleanly
        await vm.CommitWorkbenchHotkeyCommand.ExecuteAsync("Ctrl+Shift+B");
        Assert.Equal("Ctrl+Shift+B", vm.WorkbenchHotkeyGesture);
        Assert.True(vm.WorkbenchHotkeyIsActive);
        Assert.False(vm.WorkbenchHotkeyHasConflict);
        Assert.Equal(HotkeyModifiers.Control | HotkeyModifiers.Shift, _service.CurrentSettings.WorkbenchHotkeyModifiers);
        Assert.Equal("B", _service.CurrentSettings.WorkbenchHotkeyKey);

        await vm.CommitPlainTextHotkeyCommand.ExecuteAsync("Alt+Shift+P");
        Assert.Equal("Alt+Shift+P", vm.PlainTextHotkeyGesture);
        Assert.True(vm.PlainTextHotkeyIsActive);
        Assert.Equal("P", _service.CurrentSettings.PlainTextPasteHotkeyKey);

        // 2) Simulate Win32 conflict (1409) when changing Primary hotkey
        _hotkeyService.OccupiedGestures.Add("Ctrl+Alt+X");
        await vm.CommitPrimaryHotkeyCommand.ExecuteAsync("Ctrl+Alt+X");
        Assert.True(vm.PrimaryHotkeyHasConflict);
        Assert.False(vm.PrimaryHotkeyIsActive);
        Assert.Equal("已被其他应用占用", vm.PrimaryHotkeyStatusText);
        // Previous working binding (Ctrl+~) must remain persisted
        Assert.Equal("~", _service.CurrentSettings.HotkeyKey);

        // 3) Disable Primary hotkey by committing empty string
        await vm.CommitPrimaryHotkeyCommand.ExecuteAsync(string.Empty);
        Assert.Equal(string.Empty, vm.PrimaryHotkeyGesture);
        Assert.False(vm.PrimaryHotkeyHasConflict);
        Assert.False(vm.PrimaryHotkeyIsActive);
        Assert.Equal("已禁用", vm.PrimaryHotkeyStatusText);
        Assert.Equal(HotkeyModifiers.None, _service.CurrentSettings.HotkeyModifiers);
        Assert.Equal(string.Empty, _service.CurrentSettings.HotkeyKey);

        // 4) Per-clip dedicated hotkey in DetailEdit: conflict then valid binding
        vm.OpenDetailEditCommand.Execute(vm.Entries.Single(e => e.Id == entry.Id));
        await vm.CommitEntryHotkeyCommand.ExecuteAsync("Ctrl+Alt+X");
        Assert.True(vm.EditHotkeyHasConflict);
        Assert.Equal("已被其他应用占用", vm.EditHotkeyStatusText);

        await vm.CommitEntryHotkeyCommand.ExecuteAsync("Ctrl+Alt+K");
        Assert.False(vm.EditHotkeyHasConflict);
        Assert.True(vm.EditHotkeyIsActive);
        Assert.Equal("Ctrl+Alt+K", vm.EditHotkeyGestureInput);
        Assert.Equal("Ctrl+Alt+K", (await _service.GetByIdAsync(entry.Id))!.HotkeyGesture);
    }

    // --- 3. Preferences 5-Section Sidebar & Window Bounds Reset ---

    [Fact]
    public async Task PreferencesSidebar_SwitchesAll5SectionsExpandsPathPreviewAndResetsBounds()
    {
        using var vm = CreateViewModel();

        Assert.True(vm.IsPrefsGeneral);
        vm.SelectPreferencesTabCommand.Execute("hotkeys");
        Assert.True(vm.IsPrefsHotkeys);
        Assert.False(vm.IsPrefsGeneral);

        vm.SelectPreferencesTabCommand.Execute("terminal_privacy");
        Assert.True(vm.IsPrefsTerminalPrivacy);

        vm.SelectPreferencesTabCommand.Execute("appearance");
        Assert.True(vm.IsPrefsAppearance);

        vm.SelectPreferencesTabCommand.Execute("data_sync");
        Assert.True(vm.IsPrefsDataSync);

        // Env var expansion preview
        vm.CustomDatabasePathInput = @"%TEMP%\NetClipSyncPreview\netclip.db";
        Assert.DoesNotContain("%TEMP%", vm.CustomDatabasePathPreview, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("netclip.db", vm.CustomDatabasePathPreview, StringComparison.OrdinalIgnoreCase);

        // Save bounds then reset
        await vm.SaveWindowBoundsAsync(AppScreenMode.QuickPaste, 120, 140, 720, 560);
        await vm.SaveWindowBoundsAsync(AppScreenMode.Workbench, 200, 100, 1120, 700);
        Assert.Equal(720, _service.CurrentSettings.SavedQuickPasteWidth);
        Assert.Equal(1120, _service.CurrentSettings.SavedWorkbenchWidth);

        await vm.ResetWindowBoundsCommand.ExecuteAsync(null);
        Assert.Null(_service.CurrentSettings.SavedQuickPasteX);
        Assert.Null(_service.CurrentSettings.SavedQuickPasteWidth);
        Assert.Null(_service.CurrentSettings.SavedWorkbenchX);
        Assert.Null(_service.CurrentSettings.SavedWorkbenchWidth);
    }

    // --- 4. Workbench Multi-Dimensional Filters (SourceApp, TimeRange, RichFormatOnly, HasHotkeyOnly) ---

    [Fact]
    public async Task WorkbenchFilters_SourceAppTimeRangeRichFormatAndHotkeyFilterAccurately()
    {
        // Day 0 (45 days ago): Code plain text
        var oldEntry = await SeedTextAsync("Legacy snippet", "Code");

        // Day 25 (20 days ago): msedge rich HTML
        _clock.Advance(TimeSpan.FromDays(25));
        var richEntry = await SeedTextAsync(
            "Formatted Article",
            "msedge",
            [new ClipboardFormatData(ClipboardFormatNames.Html, Encoding.UTF8.GetBytes("<b>Formatted Article</b>"))]);

        // Day 40 (5 days ago): WindowsTerminal with dedicated hotkey
        _clock.Advance(TimeSpan.FromDays(15));
        var termEntry = await SeedTextAsync("docker ps -a", "WindowsTerminal");
        await _service.SetEntryHotkeyAsync(termEntry.Id, "Ctrl+Alt+D");

        // Day 45 (today): Code today entry
        _clock.Advance(TimeSpan.FromDays(5));
        var todayEntry = await SeedTextAsync("Today work note", "Code");

        // Top source apps: Code has 2, msedge 1, WindowsTerminal 1 -> Code first
        var topApps = await _service.GetTopSourceAppsAsync();
        Assert.Equal("Code", topApps[0]);
        Assert.Contains("msedge", topApps);
        Assert.Contains("WindowsTerminal", topApps);

        using var vm = CreateViewModel();
        vm.OpenWorkbenchCommand.Execute(null);
        await vm.RefreshAsync();
        Assert.Equal(4, vm.Entries.Count);
        Assert.Contains("Code", vm.SourceAppFilterOptions);
        Assert.Contains("msedge", vm.SourceAppFilterOptions);

        // Filter by SourceApp = Code -> 2 entries
        vm.SelectedSourceAppFilter = "Code";
        await vm.RefreshAsync();
        Assert.Equal(2, vm.Entries.Count);
        Assert.All(vm.Entries, e => Assert.Equal("Code", e.SourceApp));

        // Combine SourceApp = Code + TimeRange = 今天 (index 1) -> only todayEntry
        vm.SelectedTimeRangeIndex = 1;
        await vm.RefreshAsync();
        Assert.Single(vm.Entries);
        Assert.Equal(todayEntry.Id, vm.Entries[0].Id);

        // Reset -> all 4 back
        vm.ResetAdvancedFiltersCommand.Execute(null);
        await vm.RefreshAsync();
        Assert.Equal(4, vm.Entries.Count);
        Assert.False(vm.HasActiveAdvancedFilters);

        // TimeRange = 近 7 天 (index 2) -> termEntry + todayEntry
        vm.SelectedTimeRangeIndex = 2;
        await vm.RefreshAsync();
        Assert.Equal(2, vm.Entries.Count);
        Assert.Contains(vm.Entries, e => e.Id == termEntry.Id);
        Assert.Contains(vm.Entries, e => e.Id == todayEntry.Id);

        // TimeRange = 近 30 天 (index 3) -> richEntry + termEntry + todayEntry (excludes 45d oldEntry)
        vm.SelectedTimeRangeIndex = 3;
        await vm.RefreshAsync();
        Assert.Equal(3, vm.Entries.Count);
        Assert.DoesNotContain(vm.Entries, e => e.Id == oldEntry.Id);

        // RichFormatOnly -> only richEntry
        vm.ResetAdvancedFiltersCommand.Execute(null);
        vm.ToggleRichFormatFilterCommand.Execute(null);
        await vm.RefreshAsync();
        Assert.Single(vm.Entries);
        Assert.Equal(richEntry.Id, vm.Entries[0].Id);

        // HasHotkeyOnly -> only termEntry
        vm.ResetAdvancedFiltersCommand.Execute(null);
        vm.ToggleHasHotkeyFilterCommand.Execute(null);
        await vm.RefreshAsync();
        Assert.Single(vm.Entries);
        Assert.Equal(termEntry.Id, vm.Entries[0].Id);
    }

    // --- 5. Rich HTML / RTF Source Decoding & Workbench Preview Toggle ---

    [Fact]
    public async Task RichFormatPreview_DecodesCfHtmlFragmentsAndSwitchesBetweenPlainAndHtmlSource()
    {
        const string cfHtml = """
            Version:0.9
            StartHTML:00000097
            EndHTML:00000210
            StartFragment:00000133
            EndFragment:00000174
            <html><body><!--StartFragment--><a href="https://netclip.dev">NetClip</a><!--EndFragment--></body></html>
            """;
        var htmlBytes = Encoding.UTF8.GetBytes(cfHtml + "\0");
        Assert.Equal("<a href=\"https://netclip.dev\">NetClip</a>", RichFormatDecoder.DecodeHtmlFragment(htmlBytes));

        var rtfBytes = Encoding.UTF8.GetBytes(@"{\rtf1\ansi Hello RTF}");
        var (rtfLabel, rtfText) = RichFormatDecoder.DecodeBestRichSource([new ClipboardFormatData(ClipboardFormatNames.Rtf, rtfBytes)]);
        Assert.Equal("RTF 源码", rtfLabel);
        Assert.Contains("Hello RTF", rtfText);

        var richEntry = await SeedTextAsync("NetClip", "msedge", [new ClipboardFormatData(ClipboardFormatNames.Html, htmlBytes)]);
        var plainEntry = await SeedTextAsync("Plain note", "Notepad");

        using var vm = CreateViewModel();
        await vm.RefreshAsync();

        vm.SelectedEntry = vm.Entries.Single(e => e.Id == richEntry.Id);
        Assert.True(vm.IsPlainPreviewTabActive);
        Assert.False(vm.IsPreviewRichSourceVisible);

        await vm.SelectRichSourcePreviewModeCommand.ExecuteAsync(null);
        Assert.True(vm.IsRichSourcePreviewMode);
        Assert.True(vm.IsPreviewRichSourceVisible);
        Assert.Equal("HTML 源码", vm.RichSourceTabLabel);
        Assert.Equal("<a href=\"https://netclip.dev\">NetClip</a>", vm.SelectedEntryRichSourceText);

        // Switching to a plain entry automatically resets back to plain preview
        vm.SelectedEntry = vm.Entries.Single(e => e.Id == plainEntry.Id);
        Assert.False(vm.IsRichSourcePreviewMode);
        Assert.False(vm.IsPreviewRichSourceVisible);
    }

    // --- 6. Image Save As PNG ---

    [Fact]
    public async Task SaveImageAsPng_WritesOriginalImageBytesToChosenDestination()
    {
        var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 42, 99, 128 };
        _clock.Advance(TimeSpan.FromSeconds(1));
        _gateway.NextReadPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Image,
            ImagePngBytes = pngBytes,
            ImageWidth = 320,
            ImageHeight = 200,
            SourceApp = "SnippingTool"
        };
        var saved = (await _service.CaptureCurrentClipboardAsync())!;

        using var vm = CreateViewModel();
        await vm.RefreshAsync();
        var imgVm = vm.Entries.Single(e => e.Id == saved.Id);

        var exportPath = Path.Combine(_tempDir, "exported", "screenshot.png");
        var ok = await vm.SaveImageAsAsync(imgVm, exportPath);
        Assert.True(ok);
        Assert.True(File.Exists(exportPath));
        Assert.Equal(pngBytes, await File.ReadAllBytesAsync(exportPath));
    }

    private MainWindowViewModel CreateViewModel()
        => new(
            _service,
            _imageStorage,
            hotkeyService: _hotkeyService,
            uiPost: a => a(),
            timeProvider: _clock,
            searchDebounceMs: 0);

    private async Task<ClipboardEntry> SeedTextAsync(
        string text,
        string sourceApp,
        IReadOnlyList<ClipboardFormatData>? formats = null)
    {
        _clock.Advance(TimeSpan.FromSeconds(1));
        _gateway.NextReadPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = text,
            SourceApp = sourceApp,
            AdditionalFormats = formats ?? Array.Empty<ClipboardFormatData>()
        };
        return (await _service.CaptureCurrentClipboardAsync())!;
    }

    private sealed class FakeGateway : IClipboardGateway
    {
        public ClipboardPayload? NextReadPayload { get; set; }
        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default) => Task.FromResult(NextReadPayload);
        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class StubForeground : IForegroundWindowService
    {
        public nint CaptureForegroundWindow() => 0;
        public string? GetForegroundProcessName() => "Code";
        public Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default) => Task.CompletedTask;
        public void BringWindowToFront(nint windowHandle) { }
        public void TryEnableRoundedGlassWindow(nint windowHandle) { }
    }

    private sealed class ControllableHotkeyService : IGlobalHotkeyService
    {
        public HashSet<string> OccupiedGestures { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Registered { get; } = new(StringComparer.Ordinal);

        public event EventHandler? HotkeyPressed { add { } remove { } }
        public event EventHandler<HotkeyPressedEventArgs>? NamedHotkeyPressed { add { } remove { } }

        public HotkeyRegistrationResult Register(HotkeyModifiers modifiers, string key)
            => RegisterNamed(HotkeyActionIds.QuickPaste, modifiers, key);

        public HotkeyRegistrationResult RegisterNamed(string actionId, HotkeyModifiers modifiers, string key)
        {
            var gesture = HotkeyParser.FormatGesture(modifiers, key);
            if (OccupiedGestures.Contains(gesture))
            {
                return new HotkeyRegistrationResult(false, "该快捷键已被其他程序占用，请更换组合键。");
            }

            Registered[actionId] = gesture;
            return new HotkeyRegistrationResult(true);
        }

        public void Unregister() => Registered.Remove(HotkeyActionIds.QuickPaste);
        public void UnregisterNamed(string actionId) => Registered.Remove(actionId);
        public void UnregisterByPrefix(string prefix)
        {
            foreach (var k in Registered.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
            {
                Registered.Remove(k);
            }
        }

        public void UnregisterAll() => Registered.Clear();
        public void Dispose() { }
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
