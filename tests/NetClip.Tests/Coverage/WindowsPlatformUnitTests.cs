using AwesomeAssertions;
using Microsoft.Extensions.Time.Testing;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Platform.Windows;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Coverage;

[Trait(TestCategories.Key, TestCategories.Unit)]
[Trait(TestCategories.Key, TestCategories.PlatformWindows)]
public sealed class WindowsPlatformUnitTests
{
    [Fact]
    public void WindowsClipboardMonitor_CoalescesDebounce_SkipsSelfWritesAndDuplicateSeq_AndDisposesSafely()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        uint currentSeq = 100;
        var selfWrittenSeqs = new HashSet<uint> { 101 };

        using var monitor = new WindowsClipboardMonitor(
            messageWindow: null,
            isSelfWrittenSequence: seq => selfWrittenSeqs.Contains(seq),
            getClipboardSequenceNumber: () => currentSeq,
            timeProvider: fakeTime);

        var firedCount = 0;
        monitor.ClipboardChanged += (_, _) => firedCount++;

        // Before Start(), updates must be ignored
        monitor.TriggerRawClipboardUpdateForTest();
        fakeTime.Advance(TimeSpan.FromMilliseconds(200));
        firedCount.Should().Be(0);

        monitor.Start();

        // 1. Self-written sequence must be skipped
        currentSeq = 101;
        monitor.TriggerRawClipboardUpdateForTest();
        fakeTime.Advance(TimeSpan.FromMilliseconds(200));
        firedCount.Should().Be(0);

        // 2. Rapid sequence changes within 90ms debounce coalesce into a single event
        currentSeq = 102;
        monitor.TriggerRawClipboardUpdateForTest();
        fakeTime.Advance(TimeSpan.FromMilliseconds(50));
        currentSeq = 103;
        monitor.TriggerRawClipboardUpdateForTest();
        fakeTime.Advance(TimeSpan.FromMilliseconds(50));
        firedCount.Should().Be(0);

        fakeTime.Advance(TimeSpan.FromMilliseconds(50));
        firedCount.Should().Be(1);

        // 3. Duplicate sequence number must be ignored
        monitor.TriggerRawClipboardUpdateForTest();
        fakeTime.Advance(TimeSpan.FromMilliseconds(200));
        firedCount.Should().Be(1);

        // 4. Stop cancels pending debounced notification
        currentSeq = 104;
        monitor.TriggerRawClipboardUpdateForTest();
        monitor.Stop();
        fakeTime.Advance(TimeSpan.FromMilliseconds(200));
        firedCount.Should().Be(1);

        // 5. Multiple Dispose() calls and post-dispose trigger never throw
        monitor.Dispose();
        var act = () =>
        {
            monitor.Dispose();
            monitor.TriggerRawClipboardUpdateForTest();
            fakeTime.Advance(TimeSpan.FromMilliseconds(200));
        };
        act.Should().NotThrow();
    }

    [Fact]
    public async Task CrossPlatformFallbacks_ExposeSafeNoOpDefaults()
    {
        using var hotkey = new NoOpGlobalHotkeyService();
        var reg = hotkey.Register(HotkeyModifiers.Control | HotkeyModifiers.Alt, "V");
        reg.Success.Should().BeFalse();
        hotkey.Unregister();

        var fg = new NoOpForegroundWindowService();
        fg.CaptureForegroundWindow().Should().Be(nint.Zero);
        fg.GetForegroundProcessName().Should().BeNull();
        await fg.RestoreAndPasteAsync(nint.Zero);
        fg.BringWindowToFront(nint.Zero);
        fg.TryEnableRoundedGlassWindow(nint.Zero);

        var startup = new NoOpStartupRegistrationService();
        startup.SetLaunchAtStartup(true).Should().BeFalse();
        startup.GetStartupState().Should().Be(StartupRegistrationState.Unsupported);

        using var polling = new PollingClipboardMonitor(TimeSpan.FromHours(1));
        polling.Start();
        polling.Start(); // idempotent
        polling.Stop();
        polling.Dispose();
        polling.Dispose(); // idempotent
    }
}
