using Microsoft.Data.Sqlite;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Storage;
using Xunit;

namespace NetClip.Tests;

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

    public async Task InitializeAsync()
    {
        await _historyService.InitializeAsync();
        _vm = new MainWindowViewModel(_historyService, _imageStorage, uiPost: a => a(), searchDebounceMs: 0);
    }

    public Task DisposeAsync()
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

        return Task.CompletedTask;
    }

    [Fact]
    public async Task FilterSearchSelectionAndQuickPaste_WorkEndToEnd()
    {
        await SeedTextAsync("Hello NetClip");
        await SeedTextAsync("SQLite 数据库引擎");
        await SeedFilesAsync(new[] { @"D:\project\README.md" });

        await _vm.RefreshAsync();
        Assert.Equal(3, _vm.Entries.Count);
        Assert.Equal(3, _vm.AllCount);
        Assert.Equal(2, _vm.TextCount);
        Assert.Equal(1, _vm.FilesCount);
        Assert.Equal("1", _vm.Entries[0].QuickIndexLabel);

        // Move selection down
        _vm.MoveSelection(+1);
        Assert.Equal(_vm.Entries[1], _vm.SelectedEntry);

        // Pin selected entry and filter by Pinned
        await _vm.TogglePinCommand.ExecuteAsync(_vm.SelectedEntry);
        _vm.SetFilterCommand.Execute("Pinned");
        await _vm.RefreshAsync();
        Assert.Single(_vm.Entries);
        Assert.True(_vm.Entries[0].IsPinned);

        // Reset filter to All & test QuickPasteByIndex
        _vm.SetFilterCommand.Execute("All");
        await _vm.RefreshAsync();

        bool? autoPasteTriggered = null;
        _vm.HideAndPasteRequested += (_, e) => autoPasteTriggered = e.AutoPaste;
        await _vm.QuickPasteByIndexAsync(1, allowAutoPaste: true);

        Assert.True(autoPasteTriggered);
        Assert.NotNull(_gateway.LastWritten);
    }

    [Fact]
    public async Task CompositeMenuCommands_ToggleAutoPasteAndCycleTheme()
    {
        Assert.Contains("已开启", _vm.AutoPasteMenuHeader);
        await _vm.ToggleAutoPasteCommand.ExecuteAsync(null);
        Assert.False(_vm.AutoPasteOnSelect);
        Assert.Contains("已关闭", _vm.AutoPasteMenuHeader);

        Assert.Equal(AppThemeMode.System, _vm.ThemeMode);
        await _vm.CycleThemeCommand.ExecuteAsync(null);
        Assert.Equal(AppThemeMode.Dark, _vm.ThemeMode);
        Assert.Contains("深色模式", _vm.ThemeMenuHeader);

        await _vm.CycleThemeCommand.ExecuteAsync(null);
        Assert.Equal(AppThemeMode.Light, _vm.ThemeMode);
        Assert.Contains("浅色模式", _vm.ThemeMenuHeader);
    }

    [Fact]
    public async Task EditEntry_SaveAndSaveAndPasteWorkEndToEnd()
    {
        await SeedTextAsync("SELECT * FROM users");
        await _vm.RefreshAsync();

        var item = Assert.Single(_vm.Entries);
        _vm.BeginEditCommand.Execute(item);
        Assert.True(_vm.IsPreviewOpen);
        Assert.True(_vm.IsEditing);
        Assert.Equal("SELECT * FROM users", _vm.EditBufferText);

        _vm.EditBufferText = "SELECT id, name FROM users LIMIT 10";
        await _vm.SaveEditCommand.ExecuteAsync(null);

        Assert.False(_vm.IsEditing);
        Assert.Equal("SELECT id, name FROM users LIMIT 10", _vm.SelectedEntry?.FullText);

        // Now test SaveAndPaste
        _vm.BeginEditCommand.Execute(_vm.SelectedEntry);
        _vm.EditBufferText = "SELECT id FROM users";

        bool? pasted = null;
        _vm.HideAndPasteRequested += (_, e) => pasted = e.AutoPaste;
        await _vm.SaveAndPasteEditCommand.ExecuteAsync(null);

        Assert.False(_vm.IsEditing);
        Assert.True(pasted);
        Assert.Equal("SELECT id FROM users", _gateway.LastWritten?.TextContent);
    }

    [Fact]
    public async Task EditTransforms_FormatMinifyJsonAndTrimText()
    {
        await SeedTextAsync("  {\"workspace\":\"netclip\",\"sync\":true}  ");
        await _vm.RefreshAsync();

        _vm.BeginEditCommand.Execute(_vm.Entries[0]);
        Assert.True(_vm.IsEditValidJson);

        _vm.FormatJsonCommand.Execute(null);
        Assert.Contains("\n", _vm.EditBufferText);
        Assert.Contains("\"workspace\": \"netclip\"", _vm.EditBufferText);

        _vm.MinifyJsonCommand.Execute(null);
        Assert.Equal("{\"workspace\":\"netclip\",\"sync\":true}", _vm.EditBufferText);

        _vm.EditBufferText = "   hello world   ";
        _vm.TrimEditTextCommand.Execute(null);
        Assert.Equal("hello world", _vm.EditBufferText);
    }

    private async Task SeedTextAsync(string text)
    {
        _gateway.NextRead = new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = text };
        await _historyService.CaptureCurrentClipboardAsync();
    }

    private async Task SeedFilesAsync(string[] files)
    {
        _gateway.NextRead = new ClipboardPayload { ContentType = ClipboardContentType.Files, FilePaths = files };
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
    }
}
