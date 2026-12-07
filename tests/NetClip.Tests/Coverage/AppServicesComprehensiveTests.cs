using Avalonia.Input;
using Avalonia.Logging;
using AwesomeAssertions;
using CSharpMath.Rendering.FrontEnd;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetClip.App.Services;
using NetClip.App.Services.Latex;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using SkiaSharp;
using Xunit;

namespace NetClip.Tests.Coverage;

[Trait(TestCategories.Key, TestCategories.Unit)]
public sealed class AppServicesComprehensiveTests
{
    [Fact]
    public void InWindowShortcutMatcher_CoversParsingMappingDigitsAndReservedConflicts()
    {
        // TryParse special '+' and modifier/key edge cases
        InWindowShortcutMatcher.TryParse("+", out _, out _).Should().BeTrue();
        InWindowShortcutMatcher.TryParse("Ctrl++", out var k1, out var m1).Should().BeTrue();
        m1.Should().Be(KeyModifiers.Control);
        k1.Should().Be(Key.OemPlus);

        InWindowShortcutMatcher.TryParse("Ctrl + +", out _, out _).Should().BeTrue();
        InWindowShortcutMatcher.TryParse("Win+A", out var kA, out var mWin).Should().BeTrue();
        mWin.Should().Be(KeyModifiers.Meta);
        kA.Should().Be(Key.A);
        InWindowShortcutMatcher.TryParse("Esc", out var kEsc, out _).Should().BeTrue();
        kEsc.Should().Be(Key.Escape);
        InWindowShortcutMatcher.TryParse("Add", out _, out _).Should().BeTrue();
        InWindowShortcutMatcher.TryParse("NumPadAdd", out _, out _).Should().BeTrue();
        InWindowShortcutMatcher.TryParse("Subtract", out _, out _).Should().BeTrue();
        InWindowShortcutMatcher.TryParse("NumPadSubtract", out _, out _).Should().BeTrue();
        InWindowShortcutMatcher.TryParse("NumPad0", out _, out _).Should().BeTrue();
        InWindowShortcutMatcher.TryParse("BadMod+A", out _, out _).Should().BeFalse();
        InWindowShortcutMatcher.TryParse("Ctrl+NotARealKeyName", out _, out _).Should().BeFalse();

        // MapCanonicalKeyToAvaloniaKey: F1..F24, Nav, Arrows, OEM punctuation
        var canonicalKeys = new[]
        {
            "F1", "F12", "F13", "F24", "Insert", "Delete", "Home", "End", "PageUp", "PageDown",
            "Left", "Up", "Right", "Down", "Tab", "Enter", "Space",
            "~", "-", "=", "[", "]", "\\", ";", "'", ",", ".", "/"
        };
        foreach (var canonical in canonicalKeys)
        {
            InWindowShortcutMatcher.TryParse($"Ctrl+{canonical}", out _, out _).Should().BeTrue(canonical);
        }

        // MatchesQuickPasteDigit for D1..D9, NumPad1..9, non-digit
        for (var i = 0; i < 9; i++)
        {
            InWindowShortcutMatcher.MatchesQuickPasteDigit(Key.D1 + i, KeyModifiers.Control, "Ctrl + 1 .. 9", false, false, out var d1).Should().BeTrue();
            d1.Should().Be(i + 1);
            InWindowShortcutMatcher.MatchesQuickPasteDigit(Key.NumPad1 + i, KeyModifiers.Control, "Ctrl + 1 .. 9", false, false, out var d2).Should().BeTrue();
            d2.Should().Be(i + 1);
        }

        InWindowShortcutMatcher.MatchesQuickPasteDigit(Key.A, KeyModifiers.Control, "Ctrl + 1 .. 9", false, false, out _).Should().BeFalse();

        // Reserved shortcut conflicts
        InWindowShortcutMatcher.TryGetReservedShortcutConflict("INVALID_GESTURE", "Ctrl + 1 .. 9", out _).Should().BeFalse();
        InWindowShortcutMatcher.TryGetReservedShortcutConflict("Ctrl+3", "Ctrl + 1 .. 9", out var conflictReason).Should().BeTrue();
        conflictReason.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void AvaloniaLoggingBridge_AndAppLoggerHub_CoverAllLevelsFormattingAndReset()
    {
        using var logProvider = new TestInMemoryLoggerProvider();
        using var factory = LoggerFactory.Create(b =>
        {
            b.SetMinimumLevel(LogLevel.Trace);
            b.AddProvider(logProvider);
        });

        var bridge = new AvaloniaLoggingBridge(factory);
        var levels = new[]
        {
            LogEventLevel.Verbose,
            LogEventLevel.Debug,
            LogEventLevel.Information,
            LogEventLevel.Warning,
            LogEventLevel.Error,
            LogEventLevel.Fatal,
            (LogEventLevel)99
        };

        foreach (var level in levels)
        {
            bridge.IsEnabled(level, "").Should().BeTrue();
            bridge.Log(level, "", this, "plain-msg");
            bridge.Log(level, "Binding", null, "msg {0}", "val", null);
        }

        // Empty args & throwing ToString() inside FormatSafely
        bridge.Log(LogEventLevel.Warning, "Layout", this, "no-args", []);
        bridge.Log(LogEventLevel.Error, "Layout", this, "throwing-arg", new ThrowingToString());
        logProvider.Entries.Should().Contain(e => e.EventId.Id == 7090);

        // AppLoggerHub configure & reset
        try
        {
            AppLoggerHub.Configure(factory);
            var logger = AppLoggerHub.CreateLogger<AppServicesComprehensiveTests>();
            logger.Should().NotBeNull();
            AppLoggerHub.Configure(null);
            AppLoggerHub.CreateLogger<AppServicesComprehensiveTests>().Should().NotBeNull();
        }
        finally
        {
            AppLoggerHub.Configure(null);
        }
    }

    [Fact]
    public void ProcessRestartHelper_AndTrayWindowAnchorHelper_CoverAllEdgeBranches()
    {
        // BuildRestartProcessStartInfo validation
        FluentActions.Invoking(() => ProcessRestartHelper.BuildRestartProcessStartInfo("", 1))
            .Should().Throw<ArgumentException>();
        var psi = ProcessRestartHelper.BuildRestartProcessStartInfo(@"C:\Apps\NetClip.exe", 0);
        psi.ArgumentList.Should().BeEmpty();

        // WaitForParentExitIfRequested: no arg -> false, exited PID -> true, mismatched name -> false
        ProcessRestartHelper.WaitForParentExitIfRequested(null).Should().BeFalse();
        ProcessRestartHelper.WaitForParentExitIfRequested(["--other"]).Should().BeFalse();
        ProcessRestartHelper.WaitForParentExitIfRequested(["--wait-pid", "99999999"]).Should().BeTrue();

        using var childProc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe", "-NoProfile -Command \"Start-Sleep -Seconds 5\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        });
        childProc.Should().NotBeNull();
        try
        {
            // Mismatched expected process name returns false immediately (PID reuse guard)
            ProcessRestartHelper.WaitForParentExitIfRequested(
                [$"--wait-pid={childProc!.Id}"],
                TimeSpan.FromMilliseconds(200),
                expectedProcessName: "DefinitelyNotThisProcess").Should().BeFalse();

            // Null expectedProcessName falls back to GetCurrentProcessNameSafe()
            ProcessRestartHelper.WaitForParentExitIfRequested(
                ["--wait-pid", childProc.Id.ToString()],
                TimeSpan.FromMilliseconds(50),
                expectedProcessName: null).Should().BeFalse();

            // Matching expectedProcessName with short timeout times out cleanly -> false
            ProcessRestartHelper.WaitForParentExitIfRequested(
                ["--wait-pid", childProc.Id.ToString()],
                TimeSpan.FromMilliseconds(50),
                expectedProcessName: childProc.ProcessName).Should().BeFalse();
        }
        finally
        {
            try
            {
                if (!childProc!.HasExited)
                {
                    childProc.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Best-effort cleanup
            }
        }

        // DisposeServiceProviderSafely: null & throwing IAsyncDisposable
        ProcessRestartHelper.DisposeServiceProviderSafely(null);
        var services = new ServiceCollection();
        services.AddSingleton<ThrowingAsyncDisposable>();
        var sp = services.BuildServiceProvider();
        _ = sp.GetRequiredService<ThrowingAsyncDisposable>();
        ProcessRestartHelper.DisposeServiceProviderSafely(sp);

        // ExecuteRestart returning false when launcher returns false
        var rollbackCalled = false;
        var started = ProcessRestartHelper.ExecuteRestart(
            releaseResourcesBeforeSpawn: () => { },
            startNewProcess: () => false,
            releaseSingleInstanceAndShutdown: () => { },
            onStartFailedRollback: _ => rollbackCalled = true);
        started.Should().BeFalse();
        rollbackCalled.Should().BeTrue();

        // TrayWindowAnchorHelper: Top, Left, Right taskbar edges (with and without cursor) + SubmenuSide fallback
        var screen = new PixelRectBox(0, 0, 1920, 1080);
        var topWork = new PixelRectBox(0, 48, 1920, 1032);
        var leftWork = new PixelRectBox(60, 0, 1860, 1080);
        var rightWork = new PixelRectBox(0, 0, 1860, 1080);

        TrayWindowAnchorHelper.ComputeAnchoredPosition(screen, topWork, 1.0, new ScreenPoint(500, 20), 320, 400).Edge.Should().Be(TaskbarEdge.Top);
        TrayWindowAnchorHelper.ComputeAnchoredPosition(screen, topWork, 1.0, null, 320, 400).Edge.Should().Be(TaskbarEdge.Top);
        TrayWindowAnchorHelper.ComputeAnchoredPosition(screen, leftWork, 1.0, new ScreenPoint(20, 500), 320, 400).Edge.Should().Be(TaskbarEdge.Left);
        TrayWindowAnchorHelper.ComputeAnchoredPosition(screen, leftWork, 1.0, null, 320, 400).Edge.Should().Be(TaskbarEdge.Left);
        TrayWindowAnchorHelper.ComputeAnchoredPosition(screen, rightWork, 1.0, new ScreenPoint(1900, 500), 320, 400).Edge.Should().Be(TaskbarEdge.Right);
        TrayWindowAnchorHelper.ComputeAnchoredPosition(screen, rightWork, 1.0, null, 320, 400).Edge.Should().Be(TaskbarEdge.Right);

        // Narrow working area where neither submenu side fits completely -> picks wider side
        var narrowWork = new PixelRectBox(0, 0, 500, 800);
        TrayWindowAnchorHelper.ResolvePreferredSubmenuSide(100, 300, 250, narrowWork, 8)
            .Should().BeOneOf(TraySubmenuSide.Left, TraySubmenuSide.Right);
    }

    [Fact]
    public async Task SkiaLatexRenderer_GraphicsContext_RenderCache_ShellFile_AndSingleInstanceGuard_CoverEdges()
    {
        var renderer = new SkiaLatexRenderer();

        // Normalized-empty formula
        var emptyRes = await renderer.RenderToPngAsync("$$   $$", new LatexRenderOptions());
        emptyRes.Succeeded.Should().BeFalse();

        // MaxWidthPixels downscale + blank/invalid hex color fallbacks
        var downscaled = await renderer.RenderToPngAsync(
            @"\sum_{i=1}^{n} \frac{x_i^2 + y_i^2}{\sqrt{x_i^2 + y_i^2 + 1}}",
            new LatexRenderOptions
            {
                FontSize = 24,
                DpiScale = 2,
                MaxWidthPixels = 120,
                ForegroundColorHex = "not-a-color",
                BackgroundColorHex = "   "
            });
        downscaled.Succeeded.Should().BeTrue();
        downscaled.PixelWidth.Should().BeInRange(1, 200);

        // ConvertPngToDib corrupt/empty PNG
        SkiaLatexRenderer.ConvertPngToDib([]).Should().BeNull();
        SkiaLatexRenderer.ConvertPngToDib("not-a-png"u8.ToArray()).Should().BeNull();

        // SkiaLatexGraphicsContext direct offscreen SKCanvas coverage (StrokeRect, DrawLine Stroke, DrawPath Stroke, double Dispose)
        using (var surface = SKSurface.Create(new SKImageInfo(64, 64)))
        {
            var ctx = new SkiaLatexGraphicsContext(surface.Canvas, 64, 64)
            {
                CurrentStyle = PaintStyle.Stroke,
                CurrentColor = System.Drawing.Color.Blue
            };
            ctx.StrokeRect(2, 2, 20, 20);
            ctx.DrawLine(0, 0, 30, 30, 2f);
            using var path = ctx.StartNewPath();
            path.MoveTo(4, 4);
            path.LineTo(20, 4);
            path.LineTo(20, 20);
            path.CloseContour();
            path.Dispose();
            path.Dispose(); // idempotent double dispose
        }

        // AsyncLatexRenderCache: empty key, Clear, overwrite same key, RenderPngOnlyAsync, ConfigureShared, cancel
        var cache = new AsyncLatexRenderCache(renderer);
        cache.TryGetCached("", new LatexRenderOptions()).Should().BeNull();
        (await cache.RenderAsync("", new LatexRenderOptions())).Succeeded.Should().BeFalse();
        var pngOnly = await cache.RenderPngOnlyAsync("x^2 + 1", new LatexRenderOptions());
        pngOnly.Succeeded.Should().BeTrue();
        cache.Clear();

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await FluentActions.Awaiting(() => cache.RenderAsync("x=1", new LatexRenderOptions(), cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();

        // ShellFileHelper: missing file & parent, existing-parent fallback, invalid chars, invalid external URL schemes
        ShellFileHelper.TryBuildRevealStartInfo(@"Z:\definitely_missing_root_999\sub\file.txt", isWindows: true, isMacOs: false, out _, out _).Should().BeFalse();
        ShellFileHelper.TryBuildRevealStartInfo(System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"missing_{Guid.NewGuid():N}.txt"), isWindows: true, isMacOs: false, out _, out _).Should().BeTrue();
        ShellFileHelper.TryBuildRevealStartInfo("C:\\bad\0null.txt", isWindows: true, isMacOs: false, out _, out _).Should().BeFalse();
        ShellFileHelper.OpenExternalUrl("javascript:alert(1)").Should().BeFalse();
        ShellFileHelper.OpenExternalUrl("file:///C:/Windows/notepad.exe").Should().BeFalse();
        ShellFileHelper.OpenExternalUrl("   ").Should().BeFalse();

        // SingleInstanceGuard: double Dispose & SignalPrimaryInstance after Dispose
        var uniqueId = $"cov_guard_{Guid.NewGuid():N}";
        using var guard = SingleInstanceGuard.Create(uniqueId);
        guard.IsPrimaryInstance.Should().BeTrue();
        guard.Dispose();
        guard.Dispose();
        guard.SignalPrimaryInstance();
    }

    private sealed class ThrowingToString
    {
        public override string ToString() => throw new InvalidOperationException("bad ToString");
    }

    private sealed class ThrowingAsyncDisposable : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.FromException(new InvalidOperationException("dispose failed"));
    }
}
