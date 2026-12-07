using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using NSubstitute;
using Xunit;

namespace NetClip.Tests.AppOrchestration;

[Trait(TestCategories.Key, TestCategories.Unit)]
public sealed class AppLifecycleAndDispatchTests
{
    [Fact]
    public void ResolveLanPairingDefaults_And_ShouldRefreshTrayIcon_HandleAllCombinations()
    {
        var settings = new AppSettings
        {
            LanSyncSharedKey = "PERSISTED_KEY_1234567890",
            LanSyncPort = 23443
        };

        // Draft values override persisted when valid; out-of-range ports or blank keys fall back
        AppSessionOrchestrator.ResolveLanPairingDefaults(settings, "DRAFT_KEY", 25000)
            .Should().Be(("DRAFT_KEY", 25000));
        AppSessionOrchestrator.ResolveLanPairingDefaults(settings, "  ", 80)
            .Should().Be(("PERSISTED_KEY_1234567890", 23443));
        AppSessionOrchestrator.ResolveLanPairingDefaults(settings, null, 70000)
            .Should().Be(("PERSISTED_KEY_1234567890", 23443));

        // Tray icon refresh deduplication
        AppSessionOrchestrator.ShouldRefreshTrayIcon(null, null, TrayIconVisualState.Listening, false).Should().BeTrue();
        AppSessionOrchestrator.ShouldRefreshTrayIcon(TrayIconVisualState.Listening, false, TrayIconVisualState.Listening, false).Should().BeFalse();
        AppSessionOrchestrator.ShouldRefreshTrayIcon(TrayIconVisualState.Listening, false, TrayIconVisualState.Listening, true).Should().BeTrue();
        AppSessionOrchestrator.ShouldRefreshTrayIcon(TrayIconVisualState.Listening, true, TrayIconVisualState.Paused, true).Should().BeTrue();
    }

    [Fact]
    public void DispatchNamedHotkey_RoutesAllFiveActionKindsAndIgnoresNone()
    {
        var trace = new List<string>();

        void Dispatch(HotkeyDispatchDecision decision) => AppSessionOrchestrator.DispatchNamedHotkey(
            decision,
            toggleQuickPaste: (hwnd, proc) => trace.Add($"quick:{hwnd}:{proc}"),
            toggleWorkbench: hwnd => trace.Add($"wb:{hwnd}"),
            executePlainTextPaste: hwnd => trace.Add($"plain:{hwnd}"),
            togglePauseCapture: () => trace.Add("pause"),
            executeDirectClipPaste: (clipId, hwnd) => trace.Add($"clip:{clipId}:{hwnd}"));

        Dispatch(new HotkeyDispatchDecision(HotkeyDispatchKind.QuickPaste, new nint(11), "Code.exe"));
        Dispatch(new HotkeyDispatchDecision(HotkeyDispatchKind.Workbench, new nint(22), null));
        Dispatch(new HotkeyDispatchDecision(HotkeyDispatchKind.PlainTextPaste, new nint(33), null));
        Dispatch(new HotkeyDispatchDecision(HotkeyDispatchKind.PauseCapture, nint.Zero, null));
        Dispatch(new HotkeyDispatchDecision(HotkeyDispatchKind.DirectClip, new nint(44), null, ClipId: 99));
        Dispatch(new HotkeyDispatchDecision(HotkeyDispatchKind.Unknown, nint.Zero, null));

        trace.Should().Equal(
            "quick:11:Code.exe",
            "wb:22",
            "plain:33",
            "pause",
            "clip:99:44");
    }

    [Fact]
    public void DispatchTrayLeftClick_RoutesAllThreeModesCleanly()
    {
        var fg = Substitute.For<IForegroundWindowService>();
        fg.GetLastExternalForegroundWindow().Returns(new nint(0x1234));
        fg.GetProcessNameForWindow(new nint(0x1234)).Returns("WindowsTerminal.exe");

        var trace = new List<string>();
        void Run(AppSettings? s) => AppSessionOrchestrator.DispatchTrayLeftClick(
            s,
            fg,
            toggleQuickPaste: (hwnd, proc) => trace.Add($"quick:{hwnd}:{proc}"),
            toggleWorkbench: hwnd => trace.Add($"wb:{hwnd}"),
            toggleTrayPopover: () => trace.Add("popover"));

        Run(null);
        Run(new AppSettings { TrayLeftClickAction = TrayLeftClickAction.OpenTrayPopover });
        Run(new AppSettings { TrayLeftClickAction = TrayLeftClickAction.OpenQuickPaste });
        Run(new AppSettings { TrayLeftClickAction = TrayLeftClickAction.OpenWorkbench });

        trace.Should().Equal(
            "popover",
            "popover",
            $"quick:{0x1234}:WindowsTerminal.exe",
            $"wb:{0x1234}");
    }

    [Fact]
    public async Task PersistAutoRevertedLogLevelIfNeededAsync_OnlyPersistsWhenAutoRevertedFromDebugOrHigher()
    {
        var logging = Substitute.For<ILoggingControlService>();
        var history = Substitute.For<IClipboardHistoryService>();

        // 1. Not AutoReverted -> false, no settings update
        logging.EffectiveLevelSource.Returns(LogLevelSource.Settings);
        history.CurrentSettings.Returns(new AppSettings { LogLevel = AppLogLevelOption.Debug });
        (await AppSessionOrchestrator.PersistAutoRevertedLogLevelIfNeededAsync(logging, history)).Should().BeFalse();
        await history.DidNotReceive().UpdateSettingsAsync(Arg.Any<AppSettings>(), Arg.Any<CancellationToken>());

        // 2. AutoReverted but already Information -> false
        logging.EffectiveLevelSource.Returns(LogLevelSource.AutoReverted);
        history.CurrentSettings.Returns(new AppSettings { LogLevel = AppLogLevelOption.Information });
        (await AppSessionOrchestrator.PersistAutoRevertedLogLevelIfNeededAsync(logging, history)).Should().BeFalse();

        // 3. AutoReverted from Debug -> persists Information and returns true
        history.CurrentSettings.Returns(new AppSettings { LogLevel = AppLogLevelOption.Debug });
        (await AppSessionOrchestrator.PersistAutoRevertedLogLevelIfNeededAsync(logging, history)).Should().BeTrue();
        await history.Received(1).UpdateSettingsAsync(
            Arg.Is<AppSettings>(s => s.LogLevel == AppLogLevelOption.Information),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ExecuteStopAndRestoreActiveHooksAndLanSync_IsolatesFaultsAndRestoresServices()
    {
        using var logs = new TestInMemoryLoggerProvider();
        var logger = logs.CreateLogger<AppLifecycleAndDispatchTests>();

        var monitor = Substitute.For<IClipboardMonitor>();
        var hotkeys = Substitute.For<IGlobalHotkeyService>();
        var lan = Substitute.For<ILanSyncService>();
        var logging = Substitute.For<ILoggingControlService>();

        // Faults in Stop/Unregister/LAN StopAsync must NOT prevent pool cleanup & log flush
        monitor.When(m => m.Stop()).Do(_ => throw new InvalidOperationException("stop boom"));
        hotkeys.When(h => h.UnregisterAll()).Do(_ => throw new InvalidOperationException("hotkey boom"));
        lan.StopAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException(new InvalidOperationException("lan stop boom")));

        var detached = false;
        var poolsCleared = false;
        AppSessionOrchestrator.ExecuteStopActiveHooksAndLanSync(
            monitor,
            hotkeys,
            lan,
            detachLanEvents: () => detached = true,
            logging,
            logger,
            lanStopTimeout: TimeSpan.FromSeconds(1),
            clearSqlitePools: () => poolsCleared = true);

        detached.Should().BeTrue();
        poolsCleared.Should().BeTrue();
        logging.Received(1).Flush();
        logs.Entries.Should().Contain(e => e.Exception is InvalidOperationException && e.Exception.Message == "lan stop boom");

        // Restore reattaches LAN events, restarts LAN when enabled, syncs hotkeys, and starts monitor
        var attached = false;
        var globalSynced = false;
        var perClipSynced = false;
        var settings = new AppSettings
        {
            LanSyncEnabled = true,
            LanSyncPort = 24444,
            LanSyncSharedKey = "NC-TEST-SHARED-KEY-1234567890",
            LanDeviceName = "DEV-BOX"
        };

        AppSessionOrchestrator.ExecuteRestoreActiveHooksAndLanSync(
            settings,
            monitor,
            lan,
            attachLanEvents: () => attached = true,
            syncAllGlobalHotkeys: () => globalSynced = true,
            syncPerClipHotkeys: () => perClipSynced = true);

        attached.Should().BeTrue();
        globalSynced.Should().BeTrue();
        perClipSynced.Should().BeTrue();
        lan.Received(1).StartAsync(24444, "NC-TEST-SHARED-KEY-1234567890", "DEV-BOX", Arg.Any<CancellationToken>());
        monitor.Received(1).Start();

        // When LAN is disabled, restore does NOT call lan.StartAsync
        lan.ClearReceivedCalls();
        AppSessionOrchestrator.ExecuteRestoreActiveHooksAndLanSync(
            settings with { LanSyncEnabled = false },
            monitor,
            lan,
            attachLanEvents: null,
            syncAllGlobalHotkeys: null,
            syncPerClipHotkeys: null);
        lan.DidNotReceive().StartAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ExecuteShutdownSequence_IsSingleFlightIdempotent_AndFaultIsolatedAcrossAllStages()
    {
        using var logs = new TestInMemoryLoggerProvider();
        var logger = logs.CreateLogger<AppLifecycleAndDispatchTests>();
        var shutdownCts = new CancellationTokenSource();
        var flag = 0;

        var services = new ServiceCollection();
        services.AddSingleton<FaultyAsyncDisposableSingleton>();
        var sp = services.BuildServiceProvider();
        var failingAsyncSingleton = sp.GetRequiredService<FaultyAsyncDisposableSingleton>();

        var logging = Substitute.For<ILoggingControlService>();
        var ownedRuntime = Substitute.For<IDisposable>();
        var hotkeyOrch = Substitute.For<IDisposable>();
        var order = new List<string>();

        var firstRun = AppSessionOrchestrator.ExecuteShutdownSequence(
            ref flag,
            shutdownCts,
            detachEvents: () =>
            {
                order.Add("detach");
                throw new InvalidOperationException("detach error");
            },
            stopActiveHooks: () => order.Add("stopHooks"),
            disposeTrayAndCloseWindows: () => order.Add("closeWindows"),
            disposeViewModels: () => order.Add("disposeVms"),
            takeServiceProvider: () =>
            {
                order.Add("takeSp");
                var current = sp;
                sp = null;
                return current;
            },
            logging,
            ownedRuntime,
            hotkeyOrch,
            logger,
            clearSqlitePools: () => order.Add("clearPools"));

        firstRun.Should().BeTrue();
        order.Should().Equal("detach", "stopHooks", "closeWindows", "disposeVms", "takeSp", "clearPools");
        failingAsyncSingleton.DisposedCalled.Should().BeTrue();
        logging.Received(1).Flush();
        ownedRuntime.Received(1).Dispose();
        hotkeyOrch.Received(1).Dispose();
        logs.Entries.Should().Contain(e => e.Exception is InvalidOperationException && e.Exception.Message == "async dispose failure");

        // Second shutdown invocation must be a strict single-flight no-op
        var secondRun = AppSessionOrchestrator.ExecuteShutdownSequence(
            ref flag,
            shutdownCts,
            detachEvents: () => order.Add("should-not-run"),
            stopActiveHooks: null,
            disposeTrayAndCloseWindows: null,
            disposeViewModels: null,
            takeServiceProvider: () => null,
            logging,
            ownedRuntime,
            hotkeyOrch,
            logger);

        secondRun.Should().BeFalse();
        order.Should().NotContain("should-not-run");
    }

    private sealed class FaultyAsyncDisposableSingleton : IAsyncDisposable
    {
        public bool DisposedCalled { get; private set; }

        public ValueTask DisposeAsync()
        {
            DisposedCalled = true;
            return ValueTask.FromException(new InvalidOperationException("async dispose failure"));
        }
    }
}
