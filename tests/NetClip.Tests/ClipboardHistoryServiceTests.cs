using Microsoft.Data.Sqlite;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Storage;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Integration)]
public sealed class ClipboardHistoryServiceTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly FakeClipboardGateway _gateway = new();
    private readonly FakeForegroundWindowService _foreground = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));
    private readonly LocalImageStorageService _imageStorage;
    private readonly ClipboardHistoryService _service;

    public ClipboardHistoryServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipSvcTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var factory = new SqliteConnectionFactory(Path.Combine(_tempDir, "svc.db"), pooling: false);
        _imageStorage = new LocalImageStorageService(Path.Combine(_tempDir, "images"));

        _service = new ClipboardHistoryService(
            new SqliteClipboardRepository(factory),
            new SqliteSettingsRepository(factory),
            _imageStorage,
            _gateway,
            _foreground,
            _clock);
    }

    public async ValueTask InitializeAsync() => await _service.InitializeAsync();

    public ValueTask DisposeAsync()
    {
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
    public async Task Capture_IgnoresConfiguredPasswordManagers()
    {
        _foreground.ActiveProcessName = "KeePassXC";
        _gateway.NextReadPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = "super-secret-password"
        };

        var captured = await _service.CaptureCurrentClipboardAsync();
        Assert.Null(captured);

        var items = await _service.QueryAsync(new ClipboardQuery());
        Assert.Empty(items);
    }

    [Fact]
    public async Task CopyToClipboard_SuppressesImmediateSelfCaptureLoop()
    {
        _foreground.ActiveProcessName = "Code";
        _gateway.NextReadPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = "dotnet test"
        };

        var saved = await _service.CaptureCurrentClipboardAsync();
        Assert.NotNull(saved);

        _clock.Advance(TimeSpan.FromSeconds(10));
        var copied = await _service.CopyToClipboardAsync(saved!);
        Assert.True(copied);
        Assert.Equal("dotnet test", _gateway.LastWrittenEntry?.TextContent);

        // Simulated OS WM_CLIPBOARDUPDATE echo 200ms later must be ignored
        _clock.Advance(TimeSpan.FromMilliseconds(200));
        var echo = await _service.CaptureCurrentClipboardAsync();
        Assert.Null(echo);

        // After suppression window expires, capturing again works normally
        _clock.Advance(TimeSpan.FromSeconds(3));
        var afterWindow = await _service.CaptureCurrentClipboardAsync();
        Assert.NotNull(afterWindow);
        Assert.Equal(saved!.Id, afterWindow!.Id);
    }

    [Fact]
    public async Task CaptureImage_SavesPngToDiskAndCleansUpOnDelete()
    {
        _foreground.ActiveProcessName = "SnippingTool";
        var fakePng = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4 };
        _gateway.NextReadPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Image,
            ImagePngBytes = fakePng,
            ImageWidth = 100,
            ImageHeight = 80
        };

        var saved = await _service.CaptureCurrentClipboardAsync();
        Assert.NotNull(saved);
        Assert.NotNull(saved!.ImagePath);

        var diskPath = _imageStorage.GetFullPath(saved.ImagePath!);
        Assert.True(File.Exists(diskPath));

        await _service.DeleteAsync(saved.Id);
        Assert.False(File.Exists(diskPath));
    }

    [Fact]
    public async Task Capture_RespectsPausedSetting()
    {
        await _service.UpdateSettingsAsync(_service.CurrentSettings with { CaptureEnabled = false });
        _foreground.ActiveProcessName = "Code";
        _gateway.NextReadPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = "should not capture"
        };

        var captured = await _service.CaptureCurrentClipboardAsync();
        Assert.Null(captured);
    }

    private sealed class FakeClipboardGateway : IClipboardGateway
    {
        public ClipboardPayload? NextReadPayload { get; set; }
        public ClipboardEntry? LastWrittenEntry { get; private set; }

        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default)
            => Task.FromResult(NextReadPayload);

        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default)
        {
            LastWrittenEntry = entry;
            return Task.FromResult(true);
        }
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

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _now;
        public FakeTimeProvider(DateTimeOffset start) => _now = start;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
        public override DateTimeOffset GetUtcNow() => _now;
    }
}
