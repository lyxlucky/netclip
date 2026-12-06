using System.Buffers.Binary;
using System.Text;
using Avalonia.Input;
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
public sealed class P1FunctionalAndArchitectureTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteClipboardRepository _repo;
    private readonly SqliteSettingsRepository _settingsRepo;
    private readonly SqliteLanPeerRepository _peerRepo;
    private readonly LocalImageStorageService _imageStorage;
    private readonly FakeGateway _gateway = new();
    private readonly StubForeground _foreground = new();
    private readonly ClipboardHistoryService _historyService;
    private readonly DataTransferService _dataTransfer;

    public P1FunctionalAndArchitectureTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipP1Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _factory = new SqliteConnectionFactory(Path.Combine(_tempDir, "p1.db"), pooling: false);
        _repo = new SqliteClipboardRepository(_factory);
        _settingsRepo = new SqliteSettingsRepository(_factory);
        _peerRepo = new SqliteLanPeerRepository(_factory);
        _imageStorage = new LocalImageStorageService(Path.Combine(_tempDir, "images"));
        _historyService = new ClipboardHistoryService(_repo, _settingsRepo, _imageStorage, _gateway, _foreground);
        _dataTransfer = new DataTransferService(_repo, _imageStorage);
    }

    public async ValueTask InitializeAsync() => await _historyService.InitializeAsync();

    public ValueTask DisposeAsync()
    {
        _historyService.Dispose();
        SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Search_CaseSensitiveWildcard_AndRegexAliasAndOrigin_WorkProperly()
    {
        var e1 = await _historyService.IngestLanClipAsync(
            new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "AuthServiceToken=XYZ" },
            "DEV-LAPTOP-09",
            "192.168.1.9");
        Assert.NotNull(e1);
        await _repo.SetAliasAsync(e1!.Id, "生产凭据Alias");

        await _historyService.CreateManualTextClipAsync("authservicetoken=xyz");

        // Case-sensitive wildcard must match ONLY uppercase Auth*Token
        var csWildcard = await _historyService.QueryAsync(new ClipboardQuery
        {
            SearchText = "Auth*Token",
            MatchMode = SearchMatchMode.Wildcard,
            CaseSensitive = true
        });
        Assert.Single(csWildcard);
        Assert.Equal(e1.Id, csWildcard[0].Id);

        // Regex must match Alias and OriginDeviceName
        var byAliasRegex = await _historyService.QueryAsync(new ClipboardQuery
        {
            SearchText = "生产凭据[A-Za-z]+",
            MatchMode = SearchMatchMode.Regex
        });
        Assert.Single(byAliasRegex);
        Assert.Equal(e1.Id, byAliasRegex[0].Id);

        var byOriginRegex = await _historyService.QueryAsync(new ClipboardQuery
        {
            SearchText = @"DEV-LAPTOP-\d+",
            MatchMode = SearchMatchMode.Regex
        });
        Assert.Single(byOriginRegex);
        Assert.Equal(e1.Id, byOriginRegex[0].Id);
    }

    [Fact]
    public void SpecialPasteAndQueryPrefix_SqlJoinPreserved_Base64WordsSafe_UnixPathNotRegex()
    {
        // FormatSql must NOT corrupt LEFT JOIN or UNION ALL
        var sql = "select a.id from a left join b on a.id = b.id union all select c.id from c where c.x = 1 and c.y = 2";
        var formatted = SpecialPasteTransformer.FormatSql(sql);
        Assert.Contains("\nLEFT JOIN", formatted);
        Assert.DoesNotContain("LEFT \nJOIN", formatted);
        Assert.Contains("\nUNION ALL", formatted);
        Assert.DoesNotContain("\nUNION \nALL", formatted);

        // ToggleBase64 must encode ordinary 4-char English words instead of decoding them into garbage
        foreach (var word in new[] { "test", "code", "data", "user", "name", "pass" })
        {
            var encoded = SpecialPasteTransformer.ToggleBase64(word);
            Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes(word)), encoded);
            Assert.Equal(word, SpecialPasteTransformer.ToggleBase64(encoded));
        }

        // QueryPrefixParser must not treat Unix file paths as inline regex
        var unixPath = QueryPrefixParser.Parse("/usr/local/bin/", SearchMatchMode.Contains);
        Assert.Equal(SearchMatchMode.Contains, unixPath.MatchMode);
        Assert.Equal("/usr/local/bin/", unixPath.SearchText);

        var realRegex = QueryPrefixParser.Parse("/^Bearer\\s+eyJ/", SearchMatchMode.Contains);
        Assert.Equal(SearchMatchMode.Regex, realRegex.MatchMode);
    }

    [Fact]
    public async Task HistoryService_HonorsAutoDeduplicatePromote_PrunesLanOverflow_RenamesGroup_AndKeepsFullClamps()
    {
        // Full setting clamping ranges aligned with SettingsWindow
        await _historyService.UpdateSettingsAsync(new AppSettings
        {
            MaxHistoryItems = 25000,
            PasteDelayMs = 800,
            WindowOpacityPercent = 60,
            PauseCaptureHotkeyModifiers = HotkeyModifiers.Control | HotkeyModifiers.Shift,
            PauseCaptureHotkeyKey = " p "
        });
        Assert.Equal(25000, _historyService.CurrentSettings.MaxHistoryItems);
        Assert.Equal(800, _historyService.CurrentSettings.PasteDelayMs);
        Assert.Equal(60, _historyService.CurrentSettings.WindowOpacityPercent);
        Assert.Equal("P", _historyService.CurrentSettings.PauseCaptureHotkeyKey);

        // Group rename preserves entries
        var grp = await _historyService.CreateGroupAsync("旧分组名", "测试");
        var item = await _historyService.CreateManualTextClipAsync("grouped text", groupId: grp.Id);
        Assert.NotNull(item);
        await _historyService.RenameGroupAsync(grp.Id, "新分组名");
        var renamed = (await _historyService.GetGroupsAsync()).Single(g => g.Id == grp.Id);
        Assert.Equal("新分组名", renamed.Name);
        var loadedItem = await _historyService.GetByIdAsync(item!.Id);
        Assert.Equal("新分组名", loadedItem!.GroupName);

        // AutoDeduplicateAndPromote = false inserts a new visible entry on duplicate instead of hiding it
        await _historyService.UpdateSettingsAsync(_historyService.CurrentSettings with { AutoDeduplicateAndPromote = false });
        _gateway.NextPayload = new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "FirstClip", AllowLanBroadcast = false };
        var first = await _historyService.CaptureCurrentClipboardAsync();
        Assert.NotNull(first);
        Assert.False(first!.AllowLanBroadcast);
        var originalTimestamp = first.LastUsedAtUtc;

        await Task.Delay(25);
        _gateway.NextPayload = new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "SecondClip" };
        _ = await _historyService.CaptureCurrentClipboardAsync();

        await Task.Delay(25);
        _gateway.NextPayload = new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "FirstClip" };
        var duplicate = await _historyService.CaptureCurrentClipboardAsync();
        Assert.NotNull(duplicate);
        Assert.NotEqual(first.Id, duplicate!.Id);
        Assert.True(duplicate.LastUsedAtUtc > originalTimestamp);

        // IngestLanClipAsync enforces MaxHistoryItems overflow pruning (minimum clamp is 20)
        await _historyService.UpdateSettingsAsync(_historyService.CurrentSettings with { MaxHistoryItems = 20 });
        for (var i = 0; i < 25; i++)
        {
            await _historyService.IngestLanClipAsync(
                new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = $"LAN-CLIP-{i}" },
                "PEER",
                "10.0.0.5");
        }

        var unprotected = await _historyService.GetUnprotectedCountAsync();
        Assert.True(unprotected <= 20, $"Expected <= 20 unprotected entries, got {unprotected}");
    }

    [Fact]
    public void WindowsClipboardGateway_PureHelpers_ParsePngBuildBmpAndDropFiles()
    {
        // Minimal 24-byte PNG header with 1920x1080
        var pngHeader = new byte[24];
        pngHeader[0] = 0x89; pngHeader[1] = 0x50; pngHeader[2] = 0x4E; pngHeader[3] = 0x47;
        pngHeader[12] = (byte)'I'; pngHeader[13] = (byte)'H'; pngHeader[14] = (byte)'D'; pngHeader[15] = (byte)'R';
        BinaryPrimitives.WriteInt32BigEndian(pngHeader.AsSpan(16, 4), 1920);
        BinaryPrimitives.WriteInt32BigEndian(pngHeader.AsSpan(20, 4), 1080);

        Assert.True(WindowsClipboardGateway.TryParsePngDimensions(pngHeader, out var w, out var h));
        Assert.Equal(1920, w);
        Assert.Equal(1080, h);

        // Oversized dimensions must be rejected
        BinaryPrimitives.WriteInt32BigEndian(pngHeader.AsSpan(16, 4), 30000);
        Assert.False(WindowsClipboardGateway.TryParsePngDimensions(pngHeader, out _, out _));

        // Valid 40-byte BITMAPINFOHEADER + 16 pixel bytes -> 70-byte BMP
        var dib = new byte[56];
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(0, 4), 40);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4, 4), 2);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8, 4), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14, 2), 32);
        Assert.True(WindowsClipboardGateway.TryBuildBmpFromDib(dib, out var bmp));
        Assert.Equal((byte)'B', bmp[0]);
        Assert.Equal((byte)'M', bmp[1]);
        Assert.Equal(14 + dib.Length, bmp.Length);

        // BuildDropFilesPayload produces valid DROPFILES header with fWide=1 and double NUL
        var hdrop = WindowsClipboardGateway.BuildDropFilesPayload(["C:\\a.txt", "D:\\b.png"]);
        Assert.Equal(20u, BinaryPrimitives.ReadUInt32LittleEndian(hdrop.AsSpan(0, 4)));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(hdrop.AsSpan(16, 4)));
        var decodedPaths = Encoding.Unicode.GetString(hdrop, 20, hdrop.Length - 20);
        Assert.Equal("C:\\a.txt\0D:\\b.png\0\0", decodedPaths);
    }

    [Fact]
    public async Task FluentViewModels_ClipEditorDecoupled_LightboxCloses_SettingsConflicts_AndVmIsolation()
    {
        // 1. ClipEditorViewModel decouples NeverAutoDelete from IsPinned & locks non-text content
        var imgEntry = new ClipboardEntry { Id = 10, ContentType = ClipboardContentType.Image, IsPinned = true, NeverAutoDelete = false, PreviewText = "img.png" };
        var editorVm = new ClipEditorViewModel(_historyService, Array.Empty<ClipGroup>(), imgEntry);
        Assert.False(editorVm.IsTextEditable);
        editorVm.NeverAutoDelete = true;
        Assert.True(editorVm.IsPinned);
        editorVm.NeverAutoDelete = false;
        Assert.True(editorVm.IsPinned); // Must NOT silently unpin!

        // 2. LightboxViewModel.PasteImageNowCommand triggers both RequestPasteImage and RequestClose
        var entryVm = new ClipboardEntryViewModel(imgEntry, null, 1, DateTimeOffset.UtcNow);
        using var lightboxVm = new LightboxViewModel(entryVm, PluggablePlaceholderOcrService.Instance, _historyService);
        var pasteFired = false;
        var closeFired = false;
        lightboxVm.RequestPasteImage += (_, _) => pasteFired = true;
        lightboxVm.RequestClose += (_, _) => closeFired = true;
        lightboxVm.PasteImageNowCommand.Execute(null);
        Assert.True(pasteFired);
        Assert.True(closeFired);

        // 3. SettingsViewModel reports real conflict count, validates hex color, and commits in_quick
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var storagePaths = new ResolvedStoragePaths(false, _tempDir, _factory.DatabasePath, _imageStorage.ImagesDirectory, _tempDir, null);
        var settingsVm = new SettingsViewModel(
            _historyService,
            lanSync,
            _dataTransfer,
            new NoOpStartupRegistrationService(),
            storagePaths,
            hotkeyService: null,
            activeHotkeyConflictCount: 2);
        Assert.Contains("2 项系统占用冲突", settingsVm.HotkeyRegistrationSummary);

        settingsVm.AccentColorHex = "NOT_A_HEX";
        settingsVm.ApplyCustomAccentColorCommand.Execute(null);
        Assert.Contains("无效", settingsVm.StatusBannerText);

        settingsVm.SelectedInWindowQuickRangeIndex = 1; // Alt + 1 .. 9
        Assert.Equal("Alt + 1 .. 9", settingsVm.InWindowQuickRange);

        // 4. InWindowShortcutMatcher parses configured gestures accurately
        Assert.True(InWindowShortcutMatcher.TryParse("Shift + Enter", out var k1, out var m1));
        Assert.Equal(Key.Enter, k1);
        Assert.Equal(KeyModifiers.Shift, m1);
        Assert.True(InWindowShortcutMatcher.TryParse("Ctrl + M", out var k2, out var m2));
        Assert.Equal(Key.M, k2);
        Assert.Equal(KeyModifiers.Control, m2);

        // 5. Decoupled QuickPaste vs Workbench ViewModels do not contaminate each other's nav/filter state
        await _historyService.CreateManualTextClipAsync("Pinned item", isPinned: true);
        await _historyService.CreateManualTextClipAsync("Normal item", isPinned: false);

        using var workbenchVm = new MainWindowViewModel(_historyService, _imageStorage, new NoOpGlobalHotkeyService(), new NoOpStartupRegistrationService(), _tempDir, uiPost: a => a()) { IsFluentWindowMode = true };
        using var quickPasteVm = new MainWindowViewModel(_historyService, _imageStorage, new NoOpGlobalHotkeyService(), new NoOpStartupRegistrationService(), _tempDir, uiPost: a => a()) { IsFluentWindowMode = true };

        workbenchVm.SelectNavCommand.Execute("pinned");
        await workbenchVm.RefreshAsync();
        await quickPasteVm.RefreshAsync();

        Assert.Single(workbenchVm.Entries);
        Assert.Equal(2, quickPasteVm.Entries.Count);
    }

    private sealed class FakeGateway : IClipboardGateway
    {
        public ClipboardPayload? NextPayload { get; set; }
        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default) => Task.FromResult(NextPayload);
        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class StubForeground : IForegroundWindowService
    {
        public nint CaptureForegroundWindow() => 0;
        public string? GetForegroundProcessName() => "TestApp";
        public Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default) => Task.CompletedTask;
        public void BringWindowToFront(nint windowHandle) { }
        public void TryEnableRoundedGlassWindow(nint windowHandle) { }
    }

    private sealed class NoOpStartupRegistrationService : IStartupRegistrationService
    {
        public bool SetLaunchAtStartup(bool enabled, string? executablePath = null) => true;
    }

    private sealed class NoOpGlobalHotkeyService : IGlobalHotkeyService
    {
        public event EventHandler? HotkeyPressed { add { } remove { } }
        public event EventHandler<HotkeyPressedEventArgs>? NamedHotkeyPressed { add { } remove { } }
        public HotkeyRegistrationResult Register(HotkeyModifiers modifiers, string key) => new(true);
        public void Unregister() { }
        public void Dispose() { }
    }
}
