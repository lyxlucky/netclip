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
public sealed class MainWindowViewModelTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly LocalImageStorageService _imageStorage;
    private readonly ClipboardHistoryService _historyService;
    private readonly StubClipboardGateway _gateway = new();
    private MainWindowViewModel _vm = null!;

    public MainWindowViewModelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipVmTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var factory = new SqliteConnectionFactory(Path.Combine(_tempDir, "vm.db"), pooling: false);
        _imageStorage = new LocalImageStorageService(Path.Combine(_tempDir, "images"));
        _historyService = new ClipboardHistoryService(
            new SqliteClipboardRepository(factory),
            new SqliteSettingsRepository(factory),
            _imageStorage,
            _gateway,
            new StubForegroundService());
    }

    public async ValueTask InitializeAsync()
    {
        await _historyService.InitializeAsync();
        _vm = new MainWindowViewModel(
            _historyService,
            _imageStorage,
            uiPost: a => a(),
            searchDebounceMs: 0);
    }

    public ValueTask DisposeAsync()
    {
        _vm.Dispose();
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
        }
        catch
        {
        }

        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task WorkbenchNavigationGroupsAndQuickPaste_WorkEndToEnd()
    {
        await SeedTextAsync("{\"workspace\":\"glassclip\",\"sync\":true}", "Code");
        await SeedTextAsync("docker compose up -d --build", "WindowsTerminal");
        await SeedTextAsync("普通中文会议纪要", "Notepad");

        await _vm.RefreshAsync();
        Assert.Equal(3, _vm.Entries.Count);
        Assert.Equal(3, _vm.AllCount);
        Assert.Equal(3, _vm.RecentTop4Entries.Count);
        Assert.Equal(3, _vm.Groups.Count);
        Assert.Equal(3, (await _historyService.GetAutoRulesAsync()).Count);

        // Auto-rules should have classified JSON from Code into "API 调试集" and docker into "常用部署命令"
        Assert.Contains(_vm.Entries, e => e.GroupName == "API 调试集");
        Assert.Contains(_vm.Entries, e => e.GroupName == "常用部署命令");

        // Switch to Workbench & filter by Pinned
        _vm.OpenWorkbenchCommand.Execute(null);
        Assert.True(_vm.IsWorkbenchMode);

        _vm.MoveSelection(+1);
        await _vm.TogglePinCommand.ExecuteAsync(_vm.SelectedEntry);

        _vm.SelectNavCommand.Execute("pinned");
        await _vm.RefreshAsync();
        Assert.Single(_vm.Entries);
        Assert.True(_vm.Entries[0].IsPinned);

        // Quick paste by index
        _vm.SelectNavCommand.Execute("all");
        await _vm.RefreshAsync();

        bool? autoPasteTriggered = null;
        _vm.HideAndPasteRequested += (_, e) => autoPasteTriggered = e.AutoPaste;
        await _vm.QuickPasteByIndexAsync(1, allowAutoPaste: true);

        Assert.True(autoPasteTriggered);
        Assert.NotNull(_gateway.LastWritten);
    }

    [Fact]
    public async Task DetailEditScreen_JsonFormatMinifyEscapeAndSaveWork()
    {
        await SeedTextAsync("{\"a\":1,\"b\":\"hi\"}", "Code");
        await _vm.RefreshAsync();

        _vm.OpenDetailEditCommand.Execute(_vm.Entries[0]);
        Assert.True(_vm.IsDetailEditMode);
        Assert.True(_vm.IsEditValidJson);

        _vm.FormatJsonCommand.Execute(null);
        Assert.Contains("\n", _vm.EditBufferText);

        _vm.MinifyJsonCommand.Execute(null);
        Assert.Equal("{\"a\":1,\"b\":\"hi\"}", _vm.EditBufferText);

        _vm.EscapeJsonStringCommand.Execute(null);
        Assert.StartsWith("\"{", _vm.EditBufferText);

        _vm.EditBufferText = "{\"updated\":true}";
        await _vm.SaveDetailEditCommand.ExecuteAsync(null);
        Assert.Equal("{\"updated\":true}", _vm.SelectedEntry?.FullText);
    }

    [Fact]
    public async Task PreferencesAndTrayActions_ManageIgnoredChipsAnd15MinPause()
    {
        _vm.OpenPreferencesCommand.Execute(null);
        Assert.True(_vm.IsPreferencesMode);

        _vm.NewIgnoredAppInput = "MyVaultApp";
        await _vm.AddIgnoredAppCommand.ExecuteAsync(null);
        Assert.Contains("MyVaultApp", _vm.IgnoredApps);

        await _vm.RemoveIgnoredAppCommand.ExecuteAsync("MyVaultApp");
        Assert.DoesNotContain("MyVaultApp", _vm.IgnoredApps);

        // 15-minute temporary pause from Tray Popover
        _vm.PauseFor15MinutesCommand.Execute(null);
        Assert.True(_vm.IsTemporarilyPaused);
        Assert.False(_vm.IsActivelyListening);
    }

    [Fact]
    public async Task ClearSearchOnHide_ClearsSearchTextAndInvalidRegexAndRefreshesImmediately()
    {
        await SeedTextAsync("Alpha deployment token", "Code");
        await SeedTextAsync("Beta release notes", "Notepad");

        using var debouncedVm = new MainWindowViewModel(
            _historyService,
            _imageStorage,
            uiPost: a => a(),
            searchDebounceMs: 5000);

        debouncedVm.SelectNavCommand.Execute("all");
        debouncedVm.SearchMatchMode = SearchMatchMode.Regex;
        debouncedVm.SearchText = "[unclosed";
        Assert.True(debouncedVm.HasInvalidRegex);

        // Switching to valid search narrows entries once refreshed
        debouncedVm.SearchMatchMode = SearchMatchMode.Contains;
        debouncedVm.SearchText = "Alpha";
        await debouncedVm.RefreshAsync();
        Assert.Single(debouncedVm.Entries);

        // Set invalid regex again right before hide; ClearSearchOnHide must clear it and bypass the 5s debounce
        debouncedVm.SearchMatchMode = SearchMatchMode.Regex;
        debouncedVm.SearchText = "[broken";
        Assert.True(debouncedVm.HasInvalidRegex);

        debouncedVm.ClearSearchOnHide();

        Assert.Equal(string.Empty, debouncedVm.SearchText);
        Assert.False(debouncedVm.HasSearchText);
        Assert.False(debouncedVm.HasInvalidRegex);
        Assert.Equal(string.Empty, debouncedVm.RegexErrorMessage);
        Assert.Equal("all", debouncedVm.ActiveNavKey);

        // Immediate refresh restores both entries well before the 5000ms debounce window
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (debouncedVm.Entries.Count != 2 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(15);
        }

        Assert.Equal(2, debouncedVm.Entries.Count);

        // Calling ClearSearchOnHide when already empty or after Dispose is a safe no-op
        debouncedVm.ClearSearchOnHide();
        debouncedVm.Dispose();
        debouncedVm.ClearSearchOnHide();
    }

    private async Task SeedTextAsync(string text, string sourceApp)
    {
        _gateway.NextRead = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = text,
            SourceApp = sourceApp
        };
        await _historyService.CaptureCurrentClipboardAsync();
    }

    private sealed class StubClipboardGateway : IClipboardGateway
    {
        public ClipboardPayload? NextRead { get; set; }
        public ClipboardEntry? LastWritten { get; private set; }
        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default) => Task.FromResult(NextRead);
        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default)
        {
            LastWritten = entry;
            return Task.FromResult(true);
        }
    }

    private sealed class StubForegroundService : IForegroundWindowService
    {
        public nint CaptureForegroundWindow() => 0;
        public string? GetForegroundProcessName() => "Code";
        public Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default) => Task.CompletedTask;
        public void BringWindowToFront(nint windowHandle) { }
        public void TryEnableRoundedGlassWindow(nint windowHandle) { }
    }
}
