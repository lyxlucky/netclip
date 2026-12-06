using Microsoft.Data.Sqlite;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Storage;
using NetClip.Infrastructure.Sync;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Integration)]
public sealed class UiP1FixesTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteClipboardRepository _repo;
    private readonly SqliteSettingsRepository _settingsRepo;
    private readonly SqliteLanPeerRepository _peerRepo;
    private readonly LocalImageStorageService _imageStorage;
    private readonly FakeGateway _gateway = new();
    private readonly ClipboardHistoryService _historyService;
    private readonly DataTransferService _dataTransfer;

    public UiP1FixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipUiP1Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _factory = new SqliteConnectionFactory(Path.Combine(_tempDir, "uip1.db"), pooling: false);
        _repo = new SqliteClipboardRepository(_factory);
        _settingsRepo = new SqliteSettingsRepository(_factory);
        _peerRepo = new SqliteLanPeerRepository(_factory);
        _imageStorage = new LocalImageStorageService(Path.Combine(_tempDir, "images"));
        _historyService = new ClipboardHistoryService(
            _repo,
            _settingsRepo,
            _imageStorage,
            _gateway,
            new StubForegroundService());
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
    public void ImageInspectionHelper_BuildSeparatedCodeAndLineNumbers_KeepsBodyCleanAndAligned()
    {
        var source = "SELECT id\nFROM clips\nWHERE is_pinned = 1;";
        var (body, gutter) = ImageInspectionHelper.BuildSeparatedCodeAndLineNumbers(source, maxLines: 50);

        Assert.Equal("SELECT id\nFROM clips\nWHERE is_pinned = 1;", body);
        Assert.Equal("1\n2\n3", gutter);
        Assert.DoesNotContain("1  SELECT", body);

        // Verify folding preserves matching ellipsis row in gutter
        var longText = string.Join("\n", Enumerable.Range(1, 30).Select(i => $"row-{i}"));
        var (foldedBody, foldedGutter) = ImageInspectionHelper.BuildSeparatedCodeAndLineNumbers(longText, maxLines: 5);
        Assert.Contains("已折叠剩余 25 行", foldedBody);
        Assert.EndsWith("…", foldedGutter);
    }

    [Fact]
    public async Task WorkbenchCodeInspector_SeparatesGutterFromSelectableCode_AndHidesGutterOnWrap()
    {
        var created = await _historyService.CreateManualTextClipAsync("const a = 1;\nconst b = 2;");
        Assert.NotNull(created);

        using var vm = new MainWindowViewModel(
            _historyService,
            _imageStorage,
            new NoOpGlobalHotkeyService(),
            new StubStartupService(),
            _tempDir,
            uiPost: action => action())
        {
            IsFluentWindowMode = true
        };

        await vm.RefreshAsync();
        Assert.NotNull(vm.SelectedEntry);

        // Preview body has NO embedded line numbers so Ctrl+C copies clean code
        Assert.Equal("const a = 1;\nconst b = 2;", vm.InspectorMainCodeText);
        Assert.Equal("1\n2", vm.InspectorLineNumbersText);
        Assert.False(vm.IsInspectorWordWrap);
        Assert.True(vm.ShowInspectorLineGutter);

        // Enabling word wrap hides static gutter so wrapped lines never drift
        vm.ToggleInspectorWordWrapCommand.Execute(null);
        Assert.True(vm.IsInspectorWordWrap);
        Assert.False(vm.ShowInspectorLineGutter);
    }

    [Fact]
    public async Task SettingsViewModel_ExposesConflicts_InWindowRecording_OpacityGuard_AndLocalPairingCode()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var paths = new ResolvedStoragePaths(false, _tempDir, Path.Combine(_tempDir, "uip1.db"), Path.Combine(_tempDir, "images"), Path.Combine(_tempDir, "logs"), null);

        var vm = new SettingsViewModel(
            _historyService,
            lanSync,
            _dataTransfer,
            new StubStartupService(),
            paths,
            hotkeyService: null,
            activeHotkeyConflictCount: 2);

        // Hotkey conflict flag reflects real count
        Assert.True(vm.HasHotkeyConflict);
        Assert.Contains("2", vm.HotkeyRegistrationSummary);

        // In-window shortcut recording states toggle cleanly
        vm.StartRecordingHotkeyCommand.Execute("in_merge");
        Assert.True(vm.IsRecordingInMerge);
        Assert.True(vm.IsRecordingInWindow);
        vm.CancelRecordingHotkeyCommand.Execute(null);
        Assert.False(vm.IsRecordingInMerge);

        // Solid material disables opacity slider
        vm.WindowMaterialIndex = 0; // Mica
        Assert.True(vm.IsOpacitySliderEnabled);
        vm.WindowMaterialIndex = 2; // Solid
        Assert.False(vm.IsOpacitySliderEnabled);

        // Shared key visibility toggle
        Assert.False(vm.IsLanSharedKeyVisible);
        Assert.Equal("显示", vm.LanSharedKeyToggleLabel);
        vm.ToggleLanSharedKeyVisibilityCommand.Execute(null);
        Assert.True(vm.IsLanSharedKeyVisible);
        Assert.Equal("隐藏", vm.LanSharedKeyToggleLabel);

        // Local NC2-... pairing code copy produces valid decodable payload
        vm.LanDeviceName = "DevBox-P1";
        vm.LanSyncPort = 24567;
        await vm.CopyLocalPairingCodeCommand.ExecuteAsync(null);
        Assert.NotNull(_gateway.LastWrittenText);
        Assert.StartsWith("NC2-", _gateway.LastWrittenText!, StringComparison.Ordinal);
        Assert.True(LanPairingCodeHelper.TryDecode(_gateway.LastWrittenText!, out var decoded));
        Assert.NotNull(decoded);
        Assert.Equal("DevBox-P1", decoded!.DeviceName);
        Assert.Equal(24567, decoded.Port);
        Assert.Equal(vm.LanSharedKey, decoded.SharedKey);
    }

    [Fact]
    public async Task LanPeerPairingViewModel_TracksHandshakeErrorState_AndTogglesSharedKeyVisibility()
    {
        await using var lanSync = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var vm = new LanPeerPairingViewModel(lanSync, LanCryptoHelper.GenerateRandomSharedKey(), 23443);

        Assert.False(vm.IsSharedKeyVisible);
        vm.ToggleSharedKeyVisibilityCommand.Execute(null);
        Assert.True(vm.IsSharedKeyVisible);

        vm.PairingCodeInput = "BAD-CODE";
        vm.ApplyPairingCodeCommand.Execute(null);
        Assert.True(vm.IsHandshakeError);

        var validCode = LanPairingCodeHelper.Encode("192.168.1.99", 23443, "Peer-A", LanCryptoHelper.GenerateRandomSharedKey());
        vm.PairingCodeInput = validCode;
        vm.ApplyPairingCodeCommand.Execute(null);
        Assert.False(vm.IsHandshakeError);
        Assert.Equal("192.168.1.99", vm.TargetHost);
    }

    private sealed class FakeGateway : IClipboardGateway
    {
        public string? LastWrittenText { get; private set; }
        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default) => Task.FromResult<ClipboardPayload?>(null);
        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default)
        {
            LastWrittenText = entry.TextContent;
            return Task.FromResult(true);
        }
    }

    private sealed class StubForegroundService : IForegroundWindowService
    {
        public nint CaptureForegroundWindow() => 0;
        public string? GetForegroundProcessName() => "test";
        public Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default) => Task.CompletedTask;
        public void BringWindowToFront(nint windowHandle) { }
        public void TryEnableRoundedGlassWindow(nint windowHandle) { }
    }

    private sealed class StubStartupService : IStartupRegistrationService
    {
        public bool SetLaunchAtStartup(bool enabled, string? executablePath = null) => true;
    }
}
