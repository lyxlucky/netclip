using Avalonia.Controls;
using Avalonia.Input;
using Microsoft.Data.Sqlite;
using NetClip.App.Controls;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Storage;
using Xunit;

namespace NetClip.Tests;

public sealed class UiP2FixesTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteClipboardRepository _repo;
    private readonly SqliteSettingsRepository _settingsRepo;
    private readonly LocalImageStorageService _imageStorage;
    private readonly ClipboardHistoryService _historyService;

    public UiP2FixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipUiP2Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _factory = new SqliteConnectionFactory(Path.Combine(_tempDir, "uip2.db"), pooling: false);
        _repo = new SqliteClipboardRepository(_factory);
        _settingsRepo = new SqliteSettingsRepository(_factory);
        _imageStorage = new LocalImageStorageService(Path.Combine(_tempDir, "images"));
        _historyService = new ClipboardHistoryService(
            _repo,
            _settingsRepo,
            _imageStorage,
            new StubGateway(),
            new StubForeground());
    }

    public async Task InitializeAsync() => await _historyService.InitializeAsync();

    public Task DisposeAsync()
    {
        _historyService.Dispose();
        SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
        return Task.CompletedTask;
    }

    [Theory]
    [InlineData("#fff", "#FFFFFF")]
    [InlineData("#900708", "#900708")]
    [InlineData(" #33628b ", "#33628B")]
    [InlineData("rgb(51, 98, 139)", "#33628B")]
    [InlineData("rgba(20, 108, 46, 0.85)", "#146C2E")]
    public void ClipboardEntryViewModel_TryDetectColorHex_ParsesHexAndRgb(string input, string expected)
    {
        Assert.Equal(expected, ClipboardEntryViewModel.TryDetectColorHex(input));
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello world")]
    [InlineData("#12345")]
    [InlineData("rgb(300, 0, 0)")]
    [InlineData("SELECT * FROM colors")]
    public void ClipboardEntryViewModel_TryDetectColorHex_RejectsInvalidValues(string input)
    {
        Assert.Null(ClipboardEntryViewModel.TryDetectColorHex(input));
    }

    [Fact]
    public void ClipboardEntryViewModel_TryDetectOpenableUrl_AcceptsOnlySingleHttpOrHttpsUrls()
    {
        Assert.Equal("https://github.com/lyxlucky/netclip", ClipboardEntryViewModel.TryDetectOpenableUrl("  https://github.com/lyxlucky/netclip  "));
        Assert.Equal("http://localhost:8080/api", ClipboardEntryViewModel.TryDetectOpenableUrl("http://localhost:8080/api"));
        Assert.Null(ClipboardEntryViewModel.TryDetectOpenableUrl("file:///C:/Windows/win.ini"));
        Assert.Null(ClipboardEntryViewModel.TryDetectOpenableUrl("javascript:alert(1)"));
        Assert.Null(ClipboardEntryViewModel.TryDetectOpenableUrl("https://example.com extra text"));
        Assert.Null(ClipboardEntryViewModel.TryDetectOpenableUrl("https://a.com\nhttps://b.com"));
    }

    [Fact]
    public void MainWindowViewModel_RegexValidationAndHighlightParsing_WorkForModesAndPrefixes()
    {
        using var vm = new MainWindowViewModel(
            _historyService,
            _imageStorage,
            new NoOpGlobalHotkeyService(),
            new StubStartup(),
            _tempDir,
            uiPost: action => action());

        // Prefix parsing strips type:json for clean highlight query
        vm.SearchText = "type:json user_id";
        Assert.Equal("user_id", vm.EffectiveHighlightQuery);
        Assert.Equal(SearchMatchMode.Contains, vm.EffectiveHighlightMatchMode);
        Assert.False(vm.HasInvalidRegex);
        Assert.Equal(string.Empty, vm.RegexErrorMessage);

        // Inline /regex/ syntax error surfaces actionable error message
        vm.SearchText = "/(unclosed/";
        Assert.True(vm.HasInvalidRegex);
        Assert.Contains("正则表达式语法错误", vm.RegexErrorMessage);
        Assert.Equal(SearchMatchMode.Regex, vm.EffectiveHighlightMatchMode);

        // Fixing regex clears error state
        vm.SearchText = "/^foo[0-9]+$/";
        Assert.False(vm.HasInvalidRegex);
        Assert.Equal(string.Empty, vm.RegexErrorMessage);
        Assert.Equal("^foo[0-9]+$", vm.EffectiveHighlightQuery);
    }

    [Theory]
    [InlineData(Key.F13, "F13")]
    [InlineData(Key.F24, "F24")]
    [InlineData(Key.OemMinus, "-")]
    [InlineData(Key.OemPlus, "=")]
    [InlineData(Key.OemOpenBrackets, "[")]
    [InlineData(Key.PageDown, "PageDown")]
    public void HotkeyRecorderBox_TryMapKey_SupportsExtendedFunctionAndOemKeys(Key key, string expected)
    {
        Assert.True(HotkeyRecorderBox.TryMapKey(key, out var mapped));
        Assert.Equal(expected, mapped);
    }

    [Fact]
    public void ClipboardContextMenuFactory_CategorizesSpecialPasteIntoFourSubmenus_AndDisablesTextOnlyForImages()
    {
        using var vm = new MainWindowViewModel(
            _historyService,
            _imageStorage,
            new NoOpGlobalHotkeyService(),
            new StubStartup(),
            _tempDir,
            uiPost: action => action());

        var textEntry = new ClipboardEntryViewModel(
            new ClipboardEntry { Id = 1, ContentType = ClipboardContentType.Text, TextContent = "hello", PreviewText = "hello" },
            fullImagePath: null,
            quickIndex: 1,
            nowUtc: DateTimeOffset.UtcNow);

        var imageEntry = new ClipboardEntryViewModel(
            new ClipboardEntry { Id = 2, ContentType = ClipboardContentType.Image, PreviewText = "[图片]" },
            fullImagePath: null,
            quickIndex: 2,
            nowUtc: DateTimeOffset.UtcNow);

        var textItems = ClipboardContextMenuFactory.BuildSpecialPasteItems(vm, textEntry, hasEntry: true)
            .OfType<MenuItem>()
            .ToList();
        Assert.Equal(5, textItems.Count);
        Assert.True(textItems[0].IsEnabled); // 大小写转换
        Assert.True(textItems[1].IsEnabled); // 空白与代码整理
        Assert.True(textItems[2].IsEnabled); // 公式与链接整理

        var imageItems = ClipboardContextMenuFactory.BuildSpecialPasteItems(vm, imageEntry, hasEntry: true)
            .OfType<MenuItem>()
            .ToList();
        Assert.Equal(5, imageItems.Count);
        Assert.False(imageItems[0].IsEnabled); // 大小写转换 disabled for image
        Assert.False(imageItems[1].IsEnabled); // 空白与代码整理 disabled for image
        Assert.False(imageItems[2].IsEnabled); // 公式与链接整理 disabled for image
        Assert.True(imageItems[3].IsEnabled);  // 粘贴增强 (PasteAndMoveToTop) stays enabled
        Assert.True(imageItems[4].IsEnabled);  // 动态生成 (GUID / DateTime) stays enabled
    }

    private sealed class StubGateway : IClipboardGateway
    {
        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default) => Task.FromResult<ClipboardPayload?>(null);
        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class StubForeground : IForegroundWindowService
    {
        public nint CaptureForegroundWindow() => 0;
        public string? GetForegroundProcessName() => "test";
        public Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default) => Task.CompletedTask;
        public void BringWindowToFront(nint windowHandle) { }
        public void TryEnableRoundedGlassWindow(nint windowHandle) { }
    }

    private sealed class StubStartup : IStartupRegistrationService
    {
        public bool SetLaunchAtStartup(bool enabled, string? executablePath = null) => true;
    }
}
