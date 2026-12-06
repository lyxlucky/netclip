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
public sealed class Sprint1ReliabilityTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteClipboardRepository _repo;
    private readonly SqliteSettingsRepository _settingsRepo;
    private readonly LocalImageStorageService _imageStorage;
    private readonly FakeGateway _gateway = new();
    private readonly RecordingForeground _foreground = new();
    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 12, 5, 16, 0, 0, TimeSpan.Zero));
    private readonly ClipboardHistoryService _service;

    public Sprint1ReliabilityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipSprint1Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _factory = new SqliteConnectionFactory(Path.Combine(_tempDir, "sprint1.db"), pooling: false);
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

    // --- 1. Unified PasteExecutionCoordinator (Terminal rules, Delay, PasteCount, UIPI, CopyBuffers) ---

    [Fact]
    public async Task PasteExecutionCoordinator_AppliesTerminalRulesDelayPasteCountAndUipiAlert()
    {
        await _service.UpdateSettingsAsync(_service.CurrentSettings with { PasteDelayMs = 145 });
        var entry = await SeedTextAsync("kubectl get pods -A");
        Assert.Equal(0, entry.PasteCount);

        var coordinator = new PasteExecutionCoordinator(_service, _foreground);
        PasteBlockedByElevationEventArgs? uipiEvent = null;
        coordinator.BlockedByElevation += (_, e) => uipiEvent = e;

        // 1) Paste to WindowsTerminal -> resolves Ctrl+Shift+V, PasteDelayMs=145, increments paste_count
        _foreground.WindowProcessMap[1001] = "WindowsTerminal";
        var resWt = await coordinator.PasteEntryToTargetAsync(entry, targetHwnd: 1001, allowAutoPaste: true);
        Assert.True(resWt.Succeeded);
        Assert.False(resWt.BlockedByElevation);
        Assert.Equal(PasteShortcutStyle.CtrlShiftV, _foreground.LastShortcut);
        Assert.Equal(145, _foreground.LastDelayMs);

        var reloaded = await _service.GetByIdAsync(entry.Id);
        Assert.Equal(1, reloaded!.PasteCount);

        // 2) Paste to putty -> resolves Shift+Insert, increments paste_count again
        _foreground.WindowProcessMap[1002] = "putty";
        await coordinator.PasteEntryToTargetAsync(reloaded, targetHwnd: 1002, allowAutoPaste: true);
        Assert.Equal(PasteShortcutStyle.ShiftInsert, _foreground.LastShortcut);
        reloaded = await _service.GetByIdAsync(entry.Id);
        Assert.Equal(2, reloaded!.PasteCount);

        // 3) Paste to elevated process -> raises UIPI BlockedByElevation event
        _foreground.WindowProcessMap[1003] = "powershell";
        _foreground.SimulateElevationBlock = true;
        var resElevated = await coordinator.PasteEntryToTargetAsync(reloaded, targetHwnd: 1003, allowAutoPaste: true);
        Assert.True(resElevated.BlockedByElevation);
        Assert.NotNull(uipiEvent);
        Assert.Contains("powershell", uipiEvent!.UserMessage, StringComparison.OrdinalIgnoreCase);

        // 4) Copy Buffer direct paste also flows through coordinator (rules + UIPI)
        _foreground.SimulateElevationBlock = false;
        await _service.StoreEntryToBufferAsync(1, reloaded);
        var bufRes = await coordinator.PasteCopyBufferToTargetAsync(1, targetHwnd: 1001, allowAutoPaste: true);
        Assert.True(bufRes.Succeeded);
        Assert.Equal(PasteShortcutStyle.CtrlShiftV, _foreground.LastShortcut);
        Assert.Equal("kubectl get pods -A", _gateway.LastWrittenEntry?.TextContent);
    }

    // --- 2. Undo Deletion (Rich formats, Group, Hotkey, Pin, Image 6s grace period) ---

    [Fact]
    public async Task UndoDeletion_RestoresTextRichFormatsGroupHotkeyPinAndImageWithinGraceWindow()
    {
        var htmlBytes = Encoding.UTF8.GetBytes("<p><b>Liquid Glass</b></p>");
        _gateway.NextReadPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = "Liquid Glass",
            SourceApp = "msedge",
            AdditionalFormats = [new ClipboardFormatData(ClipboardFormatNames.Html, htmlBytes)]
        };
        var textEntry = (await _service.CaptureCurrentClipboardAsync())!;
        var groups = await _service.GetGroupsAsync();
        await _service.AssignGroupAsync(textEntry.Id, groups[0].Id);
        await _service.TogglePinAsync(textEntry.Id, true);
        await _service.ToggleNeverAutoDeleteAsync(textEntry.Id, true);
        await _service.SetEntryHotkeyAsync(textEntry.Id, "Ctrl+Alt+M");

        var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4, 5, 6 };
        var imgEntry = await SeedImageAsync(pngBytes);
        var imgDiskPath = _imageStorage.GetFullPath(imgEntry.ImagePath!);
        Assert.True(File.Exists(imgDiskPath));

        // Batch delete with Undo (default 6s image grace period)
        var snapshots = await _service.BatchDeleteWithUndoAsync([textEntry.Id, imgEntry.Id]);
        Assert.Equal(2, snapshots.Count);
        Assert.Empty(await _service.QueryAsync(new ClipboardQuery()));

        // Image file must still exist on disk during 6s Undo grace window
        Assert.True(File.Exists(imgDiskPath));

        // Restore within grace window
        var restored = await _service.RestoreDeletedEntriesAsync(snapshots);
        Assert.Equal(2, restored.Count);

        var restoredText = restored.Single(e => e.ContentType == ClipboardContentType.Text);
        Assert.Equal("Liquid Glass", restoredText.TextContent);
        Assert.True(restoredText.IsPinned);
        Assert.True(restoredText.NeverAutoDelete);
        Assert.Equal("Ctrl+Alt+M", restoredText.HotkeyGesture);
        Assert.Equal(groups[0].Id, restoredText.GroupId);
        Assert.True(restoredText.HasRichFormats);

        var restoredFormats = await _repo.GetFormatsAsync(restoredText.Id);
        Assert.Single(restoredFormats);
        Assert.Equal(ClipboardFormatNames.Html, restoredFormats[0].FormatName);
        Assert.Equal(htmlBytes, restoredFormats[0].Data);

        // Advance well past 6s grace window: restored image must NOT be deleted
        _clock.Advance(TimeSpan.FromSeconds(10));
        await Task.Delay(50);
        Assert.True(File.Exists(imgDiskPath));
    }

    [Fact]
    public async Task UndoDeletion_PhysicallyDeletesImageAfter6SecondGracePeriodIfNotUndone()
    {
        var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 9, 8, 7, 6, 5 };
        var imgEntry = await SeedImageAsync(pngBytes);
        var imgDiskPath = _imageStorage.GetFullPath(imgEntry.ImagePath!);
        Assert.True(File.Exists(imgDiskPath));

        var snapshot = await _service.DeleteWithUndoAsync(imgEntry.Id);
        Assert.NotNull(snapshot);

        // At 5 seconds: still retained on disk for Undo
        _clock.Advance(TimeSpan.FromSeconds(5));
        await Task.Delay(30);
        Assert.True(File.Exists(imgDiskPath));

        // At 6 seconds: timer fires and cleans up unreferenced PNG
        _clock.Advance(TimeSpan.FromSeconds(2));
        for (var i = 0; i < 20 && File.Exists(imgDiskPath); i++)
        {
            await Task.Delay(25);
        }

        Assert.False(File.Exists(imgDiskPath));
    }

    // --- 3. ViewModel 5s Undo Banner, 3s Inline Clear Confirmation & BatchRemoveGroup ---

    [Fact]
    public async Task ViewModel_UndoBannerInlineClearConfirmAndBatchRemoveGroupWork()
    {
        var normal1 = await SeedTextAsync("Normal Clip 1");
        var normal2 = await SeedTextAsync("Normal Clip 2");
        var pinned = await SeedTextAsync("Pinned Clip");
        await _service.TogglePinAsync(pinned.Id, true);

        using var vm = new MainWindowViewModel(
            _service,
            _imageStorage,
            uiPost: a => a(),
            timeProvider: _clock,
            searchDebounceMs: 0);
        await vm.RefreshAsync();
        Assert.Equal(3, vm.Entries.Count);

        // Batch assign then batch remove group
        var grp = vm.Groups[0];
        var normalVm1 = vm.Entries.Single(e => e.Id == normal1.Id);
        var normalVm2 = vm.Entries.Single(e => e.Id == normal2.Id);
        vm.UpdateSelectedEntries([normalVm1, normalVm2]);
        await vm.BatchAssignGroupCommand.ExecuteAsync(grp);
        await vm.RefreshAsync();
        Assert.Equal(2, vm.Entries.Count(e => e.GroupId == grp.Id));

        vm.UpdateSelectedEntries(vm.Entries.Where(e => e.GroupId == grp.Id).ToArray());
        await vm.BatchRemoveGroupCommand.ExecuteAsync(null);
        await vm.RefreshAsync();
        Assert.Equal(0, vm.Entries.Count(e => e.GroupId == grp.Id));

        // Delete single entry -> Undo bar appears, hides normal toast, Undo restores it
        var targetVm = vm.Entries.Single(e => e.Id == normal1.Id);
        await vm.DeleteEntryCommand.ExecuteAsync(targetVm);
        Assert.True(vm.HasUndoableDeletion);
        Assert.False(vm.ShowStatusToast);

        await vm.UndoLastDeletionCommand.ExecuteAsync(null);
        Assert.False(vm.HasUndoableDeletion);
        Assert.Equal(3, vm.Entries.Count);

        // Delete again and let 5-second Undo timer expire
        await vm.DeleteEntryCommand.ExecuteAsync(vm.Entries.Single(e => e.FullText == "Normal Clip 1"));
        Assert.True(vm.HasUndoableDeletion);
        _clock.Advance(TimeSpan.FromSeconds(5));
        Assert.False(vm.HasUndoableDeletion);

        // Inline Clear History confirmation: 1 unprotected entry remains (Normal Clip 2)
        await vm.RequestClearUnpinnedCommand.ExecuteAsync(null);
        Assert.True(vm.IsConfirmingClearHistory);
        Assert.Equal(1, vm.PendingClearCount);
        Assert.Equal("确认清空 1 条？", vm.ClearHistoryConfirmText);

        // Still confirming after 3s (prevents accidental collapse), auto-resets after full timeout without deleting
        _clock.Advance(TimeSpan.FromSeconds(3));
        Assert.True(vm.IsConfirmingClearHistory);
        _clock.Advance(TimeSpan.FromSeconds(MainWindowViewModel.ClearConfirmTimeoutSeconds - 3));
        Assert.False(vm.IsConfirmingClearHistory);
        Assert.Equal(2, (await _service.QueryAsync(new ClipboardQuery())).Count);

        // Request again and confirm -> clears only unprotected entry, preserves pinned
        await vm.RequestClearUnpinnedCommand.ExecuteAsync(null);
        Assert.True(vm.IsConfirmingClearHistory);
        await vm.ClearUnpinnedCommand.ExecuteAsync(null);
        Assert.False(vm.IsConfirmingClearHistory);
        var remaining = await _service.QueryAsync(new ClipboardQuery());
        Assert.Single(remaining);
        Assert.Equal(pinned.Id, remaining[0].Id);
    }

    // --- 4. Orphan Image Garbage Collection & VACUUM Integration ---

    [Fact]
    public async Task OrphanImageCleanup_DeletesOnlyUnreferencedPngsProtectsPendingUndoAndRunsOnVacuum()
    {
        var activeImg = await SeedImageAsync([0x89, 0x50, 0x4E, 0x47, 1, 1, 1, 1]);
        var pendingUndoImg = await SeedImageAsync([0x89, 0x50, 0x4E, 0x47, 2, 2, 2, 2]);
        await _service.DeleteWithUndoAsync(pendingUndoImg.Id); // Protected during 6s Undo window

        var activeDiskPath = _imageStorage.GetFullPath(activeImg.ImagePath!);
        var pendingUndoDiskPath = _imageStorage.GetFullPath(pendingUndoImg.ImagePath!);

        var orphan1 = Path.Combine(_imageStorage.ImagesDirectory, "orphan_dead_1.png");
        var orphan2 = Path.Combine(_imageStorage.ImagesDirectory, "orphan_dead_2.png");
        var nonPng = Path.Combine(_imageStorage.ImagesDirectory, "readme.txt");
        await File.WriteAllBytesAsync(orphan1, new byte[120]);
        await File.WriteAllBytesAsync(orphan2, new byte[280]);
        await File.WriteAllTextAsync(nonPng, "keep me");

        var cleanup = await _service.CleanupOrphanImagesAsync();
        Assert.Equal(2, cleanup.DeletedFileCount);
        Assert.Equal(400, cleanup.ReclaimedBytes);
        Assert.False(File.Exists(orphan1));
        Assert.False(File.Exists(orphan2));
        Assert.True(File.Exists(activeDiskPath));
        Assert.True(File.Exists(pendingUndoDiskPath));
        Assert.True(File.Exists(nonPng));

        // Drop another orphan PNG and trigger CompactDatabaseAsync (VACUUM)
        var orphan3 = Path.Combine(_imageStorage.ImagesDirectory, "orphan_vacuum.png");
        await File.WriteAllBytesAsync(orphan3, new byte[512]);
        var maintenance = await _service.CompactDatabaseAsync();
        Assert.Equal(1, maintenance.CleanedOrphanImages);
        Assert.Equal(512, maintenance.ReclaimedImageBytes);
        Assert.False(File.Exists(orphan3));
    }

    private async Task<ClipboardEntry> SeedTextAsync(string text)
    {
        _clock.Advance(TimeSpan.FromSeconds(1));
        _gateway.NextReadPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = text,
            SourceApp = "Code"
        };
        return (await _service.CaptureCurrentClipboardAsync())!;
    }

    private async Task<ClipboardEntry> SeedImageAsync(byte[] pngBytes)
    {
        _clock.Advance(TimeSpan.FromSeconds(1));
        _gateway.NextReadPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Image,
            ImagePngBytes = pngBytes,
            ImageWidth = 64,
            ImageHeight = 64,
            SourceApp = "SnippingTool"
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

    private sealed class RecordingForeground : IForegroundWindowService
    {
        public Dictionary<nint, string> WindowProcessMap { get; } = new();
        public PasteShortcutStyle LastShortcut { get; private set; }
        public int LastDelayMs { get; private set; }
        public bool SimulateElevationBlock { get; set; }

        public nint CaptureForegroundWindow() => 0;
        public string? GetForegroundProcessName() => "Code";
        public string? GetProcessNameForWindow(nint windowHandle)
            => WindowProcessMap.TryGetValue(windowHandle, out var proc) ? proc : "Code";

        public Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<PasteExecutionResult> RestoreAndPasteAsync(
            nint targetWindowHandle,
            PasteShortcutStyle shortcut,
            int delayMs = AppSettings.DefaultPasteDelayMs,
            CancellationToken ct = default)
        {
            LastShortcut = shortcut;
            LastDelayMs = delayMs;
            var proc = GetProcessNameForWindow(targetWindowHandle);
            return Task.FromResult(new PasteExecutionResult(
                Succeeded: !SimulateElevationBlock,
                BlockedByElevation: SimulateElevationBlock,
                TargetProcessName: proc,
                UsedShortcut: shortcut));
        }

        public void BringWindowToFront(nint windowHandle) { }
        public void TryEnableRoundedGlassWindow(nint windowHandle) { }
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
