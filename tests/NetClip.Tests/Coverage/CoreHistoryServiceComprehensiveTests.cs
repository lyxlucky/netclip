using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using SkiaSharp;
using Xunit;

namespace NetClip.Tests.Coverage;

[Trait(TestCategories.Key, TestCategories.Unit)]
[Trait(TestCategories.Key, TestCategories.Integration)]
public sealed class CoreHistoryServiceComprehensiveTests
{
    private sealed class ManualClockWithoutAutoFiringTimers : TimeProvider
    {
        private DateTimeOffset _utcNow;
        private readonly List<ManualTimer> _timers = [];

        public ManualClockWithoutAutoFiringTimers(DateTimeOffset startUtc)
        {
            _utcNow = startUtc;
        }

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void SetUtcNow(DateTimeOffset utcNow) => _utcNow = utcNow;

        public void FireFirstTimer()
        {
            if (_timers.Count > 0)
            {
                _timers[0].Fire();
            }
        }

        public void FireAllPendingTimers()
        {
            foreach (var t in _timers.ToArray())
            {
                t.Fire();
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(callback, state);
            _timers.Add(timer);
            return timer;
        }

        private sealed class ManualTimer(TimerCallback callback, object? state) : ITimer
        {
            public bool Disposed { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period) => !Disposed;

            public void Fire() => callback(state);

            public void Dispose() => Disposed = true;

            public ValueTask DisposeAsync()
            {
                Disposed = true;
                return ValueTask.CompletedTask;
            }
        }
    }

    [Fact]
    public async Task TemporaryPause_ResumeZeroNegativeExtendAndLazyExpiry_AllWorkCleanly()
    {
        await using var fx = await NetClipWorkspaceFixture.CreateAsync("CorePause");
        var settingsChangedCount = 0;
        fx.HistoryService.SettingsChanged += (_, _) => settingsChangedCount++;

        // Pause for 5 min, then replace timer by pausing again for 10 min
        fx.HistoryService.PauseCaptureFor(TimeSpan.FromMinutes(5));
        fx.HistoryService.CapturePausedUntilUtc.Should().NotBeNull();
        fx.HistoryService.PauseCaptureFor(TimeSpan.FromMinutes(10));
        fx.HistoryService.CapturePausedUntilUtc.Should().NotBeNull();

        // Resume explicitly clears pause and fires SettingsChanged
        fx.HistoryService.ResumeTemporaryPause();
        fx.HistoryService.CapturePausedUntilUtc.Should().BeNull();

        // Calling ResumeTemporaryPause again when not paused still succeeds safely
        var beforeCount = settingsChangedCount;
        fx.HistoryService.ResumeTemporaryPause();
        settingsChangedCount.Should().BeGreaterThan(beforeCount);

        // Zero and negative durations immediately clear temporary pause
        fx.HistoryService.PauseCaptureFor(TimeSpan.FromMinutes(2));
        fx.HistoryService.PauseCaptureFor(TimeSpan.Zero);
        fx.HistoryService.CapturePausedUntilUtc.Should().BeNull();

        fx.HistoryService.PauseCaptureFor(TimeSpan.FromMinutes(2));
        fx.HistoryService.PauseCaptureFor(TimeSpan.FromSeconds(-5));
        fx.HistoryService.CapturePausedUntilUtc.Should().BeNull();

        // Lazy expiry path: clock advances past deadline before timer fires
        var manualClock = new ManualClockWithoutAutoFiringTimers(new DateTimeOffset(2026, 7, 1, 10, 0, 0, TimeSpan.Zero));
        using var svc = new ClipboardHistoryService(
            fx.ClipboardRepository,
            fx.SettingsRepository,
            fx.ImageStorage,
            fx.Gateway,
            fx.ForegroundWindowService,
            manualClock);
        await svc.InitializeAsync();

        svc.PauseCaptureFor(TimeSpan.FromMinutes(5));
        svc.CapturePausedUntilUtc.Should().NotBeNull();
        manualClock.SetUtcNow(manualClock.GetUtcNow().AddMinutes(6));
        svc.CapturePausedUntilUtc.Should().BeNull();

        // Stale timer callback firing after pause was extended does not prematurely clear active pause
        svc.PauseCaptureFor(TimeSpan.FromMinutes(10));
        manualClock.FireFirstTimer();
        svc.CapturePausedUntilUtc.Should().NotBeNull();

        svc.Dispose();
        manualClock.FireAllPendingTimers();
    }

    [Fact]
    public async Task UpdateEntryFilePathsAsync_HandlesNullEmptyDedupMissingAndConflictMerge()
    {
        await using var fx = await NetClipWorkspaceFixture.CreateAsync("CoreUpdateFiles");
        var historyChanged = 0;
        fx.HistoryService.HistoryChanged += (_, _) => historyChanged++;

        fx.Gateway.EnqueueRead(new ClipboardPayload
        {
            ContentType = ClipboardContentType.Files,
            FilePaths = [@"C:\docs\a.txt", @"C:\docs\b.txt"]
        });
        var first = await fx.HistoryService.CaptureCurrentClipboardAsync();
        first.Should().NotBeNull();

        fx.Gateway.EnqueueRead(new ClipboardPayload
        {
            ContentType = ClipboardContentType.Files,
            FilePaths = [@"C:\docs\c.txt"]
        });
        var second = await fx.HistoryService.CaptureCurrentClipboardAsync();
        second.Should().NotBeNull();

        var beforeEvents = historyChanged;

        // Null / empty / whitespace-only file lists return null without firing event
        (await fx.HistoryService.UpdateEntryFilePathsAsync(first!.Id, null!)).Should().BeNull();
        (await fx.HistoryService.UpdateEntryFilePathsAsync(first.Id, [])).Should().BeNull();
        (await fx.HistoryService.UpdateEntryFilePathsAsync(first.Id, ["   ", ""])).Should().BeNull();
        historyChanged.Should().Be(beforeEvents);

        // Non-existent ID returns null without firing event
        (await fx.HistoryService.UpdateEntryFilePathsAsync(99999, [@"C:\docs\x.txt"])).Should().BeNull();
        historyChanged.Should().Be(beforeEvents);

        // Deduplication (case-insensitive) + blank filtering updates normally
        var updated = await fx.HistoryService.UpdateEntryFilePathsAsync(
            first.Id,
            ["", @"C:\docs\updated.txt", @"c:\DOCS\UPDATED.TXT", @"C:\docs\extra.txt"]);
        updated.Should().NotBeNull();
        updated!.FilePaths.Should().HaveCount(2);
        historyChanged.Should().Be(beforeEvents + 1);

        // Updating first to match second's file path triggers SQLite hash-conflict merge cleanly
        var merged = await fx.HistoryService.UpdateEntryFilePathsAsync(first.Id, [@"C:\docs\c.txt"]);
        merged.Should().NotBeNull();
        merged!.FilePaths.Should().ContainSingle(p => p.Equals(@"C:\docs\c.txt", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task BatchDeleteAsync_AndUndoHelpers_HandleEmptyDuplicateTextAndImages()
    {
        await using var fx = await NetClipWorkspaceFixture.CreateAsync("CoreBatchDel");
        var events = 0;
        fx.HistoryService.HistoryChanged += (_, _) => events++;

        // Empty lists are clean no-ops
        await fx.HistoryService.BatchDeleteAsync([]);
        await fx.HistoryService.BatchAssignGroupAsync([], 1);
        (await fx.HistoryService.BatchDeleteWithUndoAsync([])).Should().BeEmpty();
        (await fx.HistoryService.RestoreDeletedEntriesAsync([])).Should().BeEmpty();
        events.Should().Be(0);

        // Text-only batch delete with duplicate IDs
        var text1 = await fx.HistoryService.CreateManualTextClipAsync("batch-text-1");
        var text2 = await fx.HistoryService.CreateManualTextClipAsync("batch-text-2");
        text1.Should().NotBeNull();
        text2.Should().NotBeNull();
        await fx.HistoryService.BatchDeleteAsync([text1!.Id, text1.Id, text2!.Id]);
        (await fx.HistoryService.GetByIdAsync(text1.Id)).Should().BeNull();
        (await fx.HistoryService.GetByIdAsync(text2.Id)).Should().BeNull();

        // Image batch delete cleans up unreferenced physical PNG
        var png1 = TestPngFactory.CreateSolidPng(8, 8, new SKColor(255, 0, 0, 255));
        fx.Gateway.EnqueueRead(new ClipboardPayload
        {
            ContentType = ClipboardContentType.Image,
            ImagePngBytes = png1,
            ImageWidth = 8,
            ImageHeight = 8
        });
        var img1 = await fx.HistoryService.CaptureCurrentClipboardAsync();
        img1.Should().NotBeNull();
        var fullImg1Path = fx.ImageStorage.GetFullPath(img1!.ImagePath!);
        File.Exists(fullImg1Path).Should().BeTrue();

        await fx.HistoryService.BatchDeleteAsync([img1.Id]);
        File.Exists(fullImg1Path).Should().BeFalse();

        // BatchDeleteWithUndoAsync with zero grace period deletes image immediately
        var png2 = TestPngFactory.CreateSolidPng(6, 6, new SKColor(0, 255, 0, 255));
        fx.Gateway.EnqueueRead(new ClipboardPayload
        {
            ContentType = ClipboardContentType.Image,
            ImagePngBytes = png2,
            ImageWidth = 6,
            ImageHeight = 6
        });
        var img2 = await fx.HistoryService.CaptureCurrentClipboardAsync();
        img2.Should().NotBeNull();
        var fullImg2Path = fx.ImageStorage.GetFullPath(img2!.ImagePath!);
        File.Exists(fullImg2Path).Should().BeTrue();

        var deletedSnapshots = await fx.HistoryService.BatchDeleteWithUndoAsync([img2.Id], TimeSpan.Zero);
        deletedSnapshots.Should().ContainSingle();
        File.Exists(fullImg2Path).Should().BeFalse();
    }

    [Fact]
    public async Task CopyBuffer_StoreCurrentClipboardAndEntry_CoversAllPayloadTypesAndValidation()
    {
        await using var fx = await NetClipWorkspaceFixture.CreateAsync("CoreCopyBuf");

        var actSlot0 = () => fx.HistoryService.StoreCurrentClipboardToBufferAsync(0);
        var actSlot4 = () => fx.HistoryService.StoreCurrentClipboardToBufferAsync(4);
        await actSlot0.Should().ThrowAsync<ArgumentOutOfRangeException>();
        await actSlot4.Should().ThrowAsync<ArgumentOutOfRangeException>();

        // Empty / null gateway payload -> null
        (await fx.HistoryService.StoreCurrentClipboardToBufferAsync(1)).Should().BeNull();

        // Text payload
        fx.Gateway.EnqueueRead(new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "slot1-text" });
        var b1 = await fx.HistoryService.StoreCurrentClipboardToBufferAsync(1);
        b1.Should().NotBeNull();
        b1!.TextContent.Should().Be("slot1-text");

        // Files payload joins with newline
        fx.Gateway.EnqueueRead(new ClipboardPayload
        {
            ContentType = ClipboardContentType.Files,
            FilePaths = [@"C:\a.txt", @"C:\b.txt"]
        });
        var b2 = await fx.HistoryService.StoreCurrentClipboardToBufferAsync(2);
        b2.Should().NotBeNull();
        b2!.TextContent.Should().Be("C:\\a.txt\nC:\\b.txt");

        // Image payload falls back to BuildPreviewText
        fx.Gateway.EnqueueRead(new ClipboardPayload
        {
            ContentType = ClipboardContentType.Image,
            ImagePngBytes = TestPngFactory.CreateSolidPng(12, 10),
            ImageWidth = 12,
            ImageHeight = 10
        });
        var b3 = await fx.HistoryService.StoreCurrentClipboardToBufferAsync(3);
        b3.Should().NotBeNull();
        b3!.TextContent.Should().NotBeNullOrWhiteSpace();

        // Files payload with only empty string -> null
        fx.Gateway.EnqueueRead(new ClipboardPayload { ContentType = ClipboardContentType.Files, FilePaths = [""] });
        (await fx.HistoryService.StoreCurrentClipboardToBufferAsync(1)).Should().BeNull();

        // StoreEntryToBufferAsync across Files, Image, Text-with-null-TextContent, and completely empty entry
        var filesEntry = ClipboardEntryBuilder.Files(@"C:\x.txt", @"C:\y.txt").Build();
        (await fx.HistoryService.StoreEntryToBufferAsync(1, filesEntry))!.TextContent.Should().Contain(@"C:\x.txt");

        var imgEntry = ClipboardEntryBuilder.Image("img.png", 10, 10).Build();
        (await fx.HistoryService.StoreEntryToBufferAsync(2, imgEntry)).Should().NotBeNull();

        var nullTextEntry = new ClipboardEntry { ContentType = ClipboardContentType.Text, TextContent = null, PreviewText = "fallback-preview" };
        (await fx.HistoryService.StoreEntryToBufferAsync(3, nullTextEntry))!.TextContent.Should().Be("fallback-preview");

        var emptyEntry = new ClipboardEntry { ContentType = ClipboardContentType.Text, TextContent = null, PreviewText = "" };
        (await fx.HistoryService.StoreEntryToBufferAsync(1, emptyEntry)).Should().BeNull();
    }

    [Fact]
    public async Task ClearSuppression_AndImageReencodeEchoSuppression_BehaveDeterministically()
    {
        await using var fx = await NetClipWorkspaceFixture.CreateAsync("CoreSuppress");
        var entry = await fx.HistoryService.CreateManualTextClipAsync("suppress-test-text");
        entry.Should().NotBeNull();

        // CopyTransientImageAsync invalid input guards
        (await fx.HistoryService.CopyTransientImageAsync(null!, 10, 10)).Should().BeFalse();
        (await fx.HistoryService.CopyTransientImageAsync([], 10, 10)).Should().BeFalse();
        (await fx.HistoryService.CopyTransientImageAsync([1, 2], 0, 10)).Should().BeFalse();
        (await fx.HistoryService.CopyTransientImageAsync([1, 2], 10, 0)).Should().BeFalse();

        // Failed clipboard writes must clear suppression so subsequent capture is NOT suppressed
        fx.Gateway.WriteResult = false;
        (await fx.HistoryService.CopyToClipboardAsync(entry!)).Should().BeFalse();
        (await fx.HistoryService.CopyTransientImageAsync(TestPngFactory.CreateSolidPng(4, 4), 4, 4)).Should().BeFalse();
        (await fx.HistoryService.CopyTransientTextAsync("transient-fail")).Should().BeFalse();
        (await fx.HistoryService.CopySensitiveTransientTextAsync("sensitive-fail")).Should().BeFalse();

        fx.Gateway.EnqueueRead(new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "sensitive-fail" });
        var capturedAfterFailedWrite = await fx.HistoryService.CaptureCurrentClipboardAsync();
        capturedAfterFailedWrite.Should().NotBeNull();

        // Image re-encode echo suppression: write image A, then OS echoes re-encoded image B (different hash) within 1800ms
        fx.Gateway.WriteResult = true;
        var imgA = TestPngFactory.CreateSolidPng(4, 4, new SKColor(10, 20, 30, 255));
        var imgB = TestPngFactory.CreateSolidPng(4, 4, new SKColor(40, 50, 60, 255));
        var imgC = TestPngFactory.CreateSolidPng(4, 4, new SKColor(70, 80, 90, 255));
        (await fx.HistoryService.CopyTransientImageAsync(imgA, 4, 4)).Should().BeTrue();

        // First distinct image echo within window is suppressed ONCE and clears suppression
        fx.Gateway.EnqueueRead(new ClipboardPayload { ContentType = ClipboardContentType.Image, ImagePngBytes = imgB, ImageWidth = 4, ImageHeight = 4 });
        (await fx.HistoryService.CaptureCurrentClipboardAsync()).Should().BeNull();

        // Second distinct image immediately after IS captured
        fx.Gateway.EnqueueRead(new ClipboardPayload { ContentType = ClipboardContentType.Image, ImagePngBytes = imgC, ImageWidth = 4, ImageHeight = 4 });
        (await fx.HistoryService.CaptureCurrentClipboardAsync()).Should().NotBeNull();

        // Non-matching Text hash within window is NOT suppressed
        (await fx.HistoryService.CopyTransientTextAsync("text-alpha")).Should().BeTrue();
        fx.Gateway.EnqueueRead(new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "text-beta" });
        (await fx.HistoryService.CaptureCurrentClipboardAsync()).Should().NotBeNull();
    }

    [Fact]
    public async Task PeriodicAndStartupExpiration_PrunesExpiredEntriesAndHandlesRepoErrorSafely()
    {
        using var logProvider = new TestInMemoryLoggerProvider();
        await using var fx = await NetClipWorkspaceFixture.CreateAsync("CoreExpire");

        await fx.SettingsRepository.SaveAsync(new AppSettings { AutoExpireDays = 3 });
        var oldTime = fx.TimeProvider.GetUtcNow().AddDays(-10);
        await fx.ClipboardRepository.UpsertAsync(ClipboardEntryBuilder.Text("old-startup-clip").WithTimestamps(oldTime).Build());

        // 1. Startup prune inside InitializeAsync logs "startup"
        using var startupSvc = new ClipboardHistoryService(
            fx.ClipboardRepository,
            fx.SettingsRepository,
            fx.ImageStorage,
            fx.Gateway,
            fx.ForegroundWindowService,
            fx.TimeProvider,
            logger: logProvider.CreateLogger<ClipboardHistoryService>());
        await startupSvc.InitializeAsync();
        logProvider.Entries.Should().Contain(e => e.Message.Contains("startup", StringComparison.OrdinalIgnoreCase));

        // 2. Periodic prune after 6 hours prunes newly-expired image entry and deletes physical PNG
        var png = TestPngFactory.CreateSolidPng(6, 6, new SKColor(12, 34, 56, 255));
        var imgHash = ContentHashHelper.ComputeImageHash(png);
        var imgRelPath = await fx.ImageStorage.SavePngAsync(imgHash, png);
        var fullImgPath = fx.ImageStorage.GetFullPath(imgRelPath);
        await fx.ClipboardRepository.UpsertAsync(
            ClipboardEntryBuilder.Image(imgRelPath, 6, 6).WithTimestamps(fx.TimeProvider.GetUtcNow().AddDays(-5)).Build());

        fx.TimeProvider.Advance(TimeSpan.FromHours(6));
        await AsyncWaitHelper.WaitUntilAsync(() => !File.Exists(fullImgPath), TimeSpan.FromSeconds(3));
        File.Exists(fullImgPath).Should().BeFalse();

        // 3. Periodic timer fires with 0 expired entries (quiet no-op)
        fx.TimeProvider.Advance(TimeSpan.FromHours(6));

        // 4. PruneExpiredAsync when AutoExpireDays == 0 returns 0
        await startupSvc.UpdateSettingsAsync(startupSvc.CurrentSettings with { AutoExpireDays = 0 });
        (await startupSvc.PruneExpiredAsync()).Should().Be(0);

        // 5. Repo throwing on PruneExpiredAsync inside periodic timer is caught and logged
        var failingRepo = Substitute.For<IClipboardRepository>();
        var pruneCallCount = 0;
        failingRepo.PruneExpiredAsync(Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                if (++pruneCallCount == 1)
                {
                    return Task.FromResult<(int DeletedCount, IReadOnlyList<string> RemovedImagePaths)>((0, []));
                }

                return Task.FromException<(int DeletedCount, IReadOnlyList<string> RemovedImagePaths)>(new InvalidOperationException("simulated db lock"));
            });
        var settingsRepo = Substitute.For<ISettingsRepository>();
        settingsRepo.LoadAsync(Arg.Any<CancellationToken>()).Returns(new AppSettings { AutoExpireDays = 1 });

        using var failingSvc = new ClipboardHistoryService(
            failingRepo,
            settingsRepo,
            fx.ImageStorage,
            fx.Gateway,
            fx.ForegroundWindowService,
            fx.TimeProvider,
            logger: logProvider.CreateLogger<ClipboardHistoryService>());
        await failingSvc.InitializeAsync();
        fx.TimeProvider.Advance(TimeSpan.FromHours(6));
        await AsyncWaitHelper.WaitUntilAsync(
            () => logProvider.Entries.Any(e => e.Level == LogLevel.Warning && e.Message.Contains("expire", StringComparison.OrdinalIgnoreCase)),
            TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task EntryEditing_ManualCreation_LanIngest_AndValidationGuards_CoverEdgeBranches()
    {
        using var logProvider = new TestInMemoryLoggerProvider();
        await using var fx = await NetClipWorkspaceFixture.CreateAsync("CoreEdits");
        using var svc = new ClipboardHistoryService(
            fx.ClipboardRepository,
            fx.SettingsRepository,
            fx.ImageStorage,
            fx.Gateway,
            fx.ForegroundWindowService,
            fx.TimeProvider,
            logger: logProvider.CreateLogger<ClipboardHistoryService>());
        await svc.InitializeAsync();
        await svc.UpdateSettingsAsync(svc.CurrentSettings with { MaxClipSizeMB = 1 });
        var oversizedText = new string('x', 1_100_000);

        // UpdateEntryContentAsync edge cases
        (await svc.UpdateEntryContentAsync(99999, "missing")).Should().BeNull();
        var textEntry = await svc.CreateManualTextClipAsync("initial-text");
        textEntry.Should().NotBeNull();
        (await svc.UpdateEntryContentAsync(textEntry!.Id, "   ")).Should().BeNull();
        (await svc.UpdateEntryContentAsync(textEntry.Id, oversizedText)).Should().BeNull();

        // Image entry label update: null/whitespace returns null (no NRE!), valid text trims and updates
        fx.Gateway.EnqueueRead(new ClipboardPayload
        {
            ContentType = ClipboardContentType.Image,
            ImagePngBytes = TestPngFactory.CreateSolidPng(4, 4),
            ImageWidth = 4,
            ImageHeight = 4
        });
        var imgEntry = await svc.CaptureCurrentClipboardAsync();
        imgEntry.Should().NotBeNull();
        (await svc.UpdateEntryContentAsync(imgEntry!.Id, null!)).Should().BeNull();
        (await svc.UpdateEntryContentAsync(imgEntry.Id, "   ")).Should().BeNull();
        var relabeled = await svc.UpdateEntryContentAsync(imgEntry.Id, "  Diagram 1  ");
        relabeled.Should().NotBeNull();
        relabeled!.PreviewText.Should().Be("Diagram 1");

        // CreateManualTextClipAsync guards
        (await svc.CreateManualTextClipAsync("   ")).Should().BeNull();
        (await svc.CreateManualTextClipAsync(oversizedText)).Should().BeNull();

        // UpdateEntryPropertiesAsync: invalid hotkey MUST throw BEFORE mutating alias/text/pin in SQLite
        var actInvalidHotkey = () => svc.UpdateEntryPropertiesAsync(
            textEntry.Id,
            "mutated-should-not-commit",
            "bad-alias",
            null,
            isPinned: true,
            neverAutoDelete: true,
            hotkeyGesture: "INVALID_HOTKEY");
        await actInvalidHotkey.Should().ThrowAsync<ArgumentException>();
        var unchanged = await svc.GetByIdAsync(textEntry.Id);
        unchanged!.TextContent.Should().Be("initial-text");
        unchanged.Alias.Should().BeNull();
        unchanged.IsPinned.Should().BeFalse();

        // UpdateEntryPropertiesAsync: non-existent ID, text update, hash-conflict merge, oversized text skipped
        (await svc.UpdateEntryPropertiesAsync(99999, "x", "a", null, false, false, null)).Should().BeNull();
        var otherEntry = await svc.CreateManualTextClipAsync("merge-target-text");
        otherEntry.Should().NotBeNull();
        var mergedProps = await svc.UpdateEntryPropertiesAsync(
            textEntry.Id,
            "merge-target-text",
            "Merged Alias",
            null,
            isPinned: true,
            neverAutoDelete: true,
            hotkeyGesture: "Ctrl+Alt+K");
        mergedProps.Should().NotBeNull();
        mergedProps!.Id.Should().Be(otherEntry!.Id);
        mergedProps.Alias.Should().Be("Merged Alias");
        mergedProps.HotkeyGesture.Should().Be("Ctrl+Alt+K");

        var keptText = await svc.UpdateEntryPropertiesAsync(
            mergedProps.Id,
            oversizedText,
            "Alias Updated",
            null,
            isPinned: true,
            neverAutoDelete: false,
            hotkeyGesture: null);
        keptText!.TextContent.Should().Be("merge-target-text");
        keptText.Alias.Should().Be("Alias Updated");

        // SetEntryHotkeyAsync & RenameGroupAsync validation
        await FluentActions.Awaiting(() => svc.SetEntryHotkeyAsync(mergedProps.Id, "NO_MOD"))
            .Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => svc.RenameGroupAsync(1, "   "))
            .Should().ThrowAsync<ArgumentException>();

        // CaptureCurrentClipboardAsync: null payload + oversized rich format skipped
        (await svc.CaptureCurrentClipboardAsync()).Should().BeNull();
        fx.Gateway.EnqueueRead(new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = "small-text",
            AdditionalFormats = [new ClipboardFormatData(ClipboardFormatNames.Html, new byte[1_100_000])]
        });
        var captured = await svc.CaptureCurrentClipboardAsync();
        captured.Should().NotBeNull();
        (await fx.ClipboardRepository.GetFormatsAsync(captured!.Id)).Should().BeEmpty();

        // IngestLanClipAsync: empty, Files, Files-[""], oversized, and duplicate Text clearing previous rich formats
        (await svc.IngestLanClipAsync(new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "" }, "Peer", "10.0.0.2")).Should().BeNull();
        (await svc.IngestLanClipAsync(new ClipboardPayload { ContentType = ClipboardContentType.Files, FilePaths = [""] }, "Peer", "10.0.0.2")).Should().BeNull();
        (await svc.IngestLanClipAsync(new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = oversizedText }, "Peer", "10.0.0.2")).Should().BeNull();

        var lanFiles = await svc.IngestLanClipAsync(
            new ClipboardPayload { ContentType = ClipboardContentType.Files, FilePaths = [@"C:\shared\doc.pdf"] },
            "PeerA",
            "10.0.0.2");
        lanFiles.Should().NotBeNull();
        lanFiles!.IsFromLan.Should().BeTrue();

        var richLan = await svc.IngestLanClipAsync(
            new ClipboardPayload
            {
                ContentType = ClipboardContentType.Text,
                TextContent = "lan-rich-then-plain",
                AdditionalFormats =
                [
                    new ClipboardFormatData(ClipboardFormatNames.Html, "<b>ok</b>"u8.ToArray()),
                    new ClipboardFormatData(ClipboardFormatNames.Rtf, new byte[1_100_000])
                ]
            },
            "PeerA",
            "10.0.0.2");
        richLan.Should().NotBeNull();
        (await fx.ClipboardRepository.GetFormatsAsync(richLan!.Id)).Should().ContainSingle();

        // Re-ingest same text WITHOUT rich formats -> clears stored formats
        var plainLan = await svc.IngestLanClipAsync(
            new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "lan-rich-then-plain" },
            "PeerA",
            "10.0.0.2");
        plainLan.Should().NotBeNull();
        (await fx.ClipboardRepository.GetFormatsAsync(plainLan!.Id)).Should().BeEmpty();

        // Deferred image cleanup error catch path (IsImageReferencedAsync throws)
        var repoThrows = Substitute.For<IClipboardRepository>();
        repoThrows.GetByIdAsync(10, Arg.Any<CancellationToken>()).Returns(
            ClipboardEntryBuilder.Image("deferred.png", 8, 8).WithId(10).Build());
        repoThrows.GetFormatsAsync(10, Arg.Any<CancellationToken>()).Returns([]);
        repoThrows.IsImageReferencedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new IOException("db unavailable"));
        using var deferredSvc = new ClipboardHistoryService(
            repoThrows,
            fx.SettingsRepository,
            fx.ImageStorage,
            fx.Gateway,
            fx.ForegroundWindowService,
            fx.TimeProvider,
            logger: logProvider.CreateLogger<ClipboardHistoryService>());
        await deferredSvc.BatchDeleteWithUndoAsync([10], TimeSpan.FromSeconds(5));
        fx.TimeProvider.Advance(TimeSpan.FromSeconds(6));
        await AsyncWaitHelper.WaitUntilAsync(
            () => logProvider.Entries.Any(e => e.Level == LogLevel.Warning && e.Message.Contains("deferred", StringComparison.OrdinalIgnoreCase)),
            TimeSpan.FromSeconds(3));
    }
}
