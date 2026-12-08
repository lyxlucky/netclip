using System.Diagnostics;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using NetClip.App.Controls;
using NetClip.App.Services;
using NetClip.App.Services.Latex;
using NetClip.App.ViewModels;
using NetClip.App.Views;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using NetClip.Tests.Ui.Harness;
using Xunit;

namespace NetClip.Tests.Ui.Windows;

[Trait(TestCategories.Key, TestCategories.Ui)]
[Trait(TestCategories.Key, TestCategories.Robustness)]
[Trait(TestCategories.Key, TestCategories.Performance)]
public sealed class UiRobustnessAndPerformanceTests
{
    [AvaloniaFact]
    public async Task MainWindow_And_QuickPaste_Withstand1000Entries_RapidSearch_And20xThemeSwitch_WithZeroBindingWarnings()
    {
        var app = Application.Current;
        app.Should().NotBeNull();
        var originalTheme = app!.RequestedThemeVariant;

        await using var ws = await NetClipWorkspaceFixture.CreateAsync("UiStress1k");

        // Seed 1,000 diverse clipboard entries (plain text, code, JSON, URL, LaTeX)
        var now = ws.TimeProvider.GetUtcNow();
        for (var i = 0; i < 1000; i++)
        {
            var text = (i % 5) switch
            {
                0 => $"public sealed class Service{i} {{ public int Value => {i}; }}",
                1 => $"{{\"id\":{i},\"name\":\"item-{i}\",\"enabled\":true}}",
                2 => $"https://github.com/AvaloniaUI/Avalonia/issues/{i}?utm_source=stress",
                3 => $@"$$\sum_{{k=1}}^{{{i + 1}}} k = \frac{{{i + 1}({i + 2})}}{{2}}$$",
                _ => $"普通剪贴板压力测试条目 #{i} — Avalonia UI 性能与健壮性检查"
            };
            await ws.ClipboardRepository.UpsertAsync(new ClipboardEntry
            {
                ContentType = ClipboardContentType.Text,
                SemanticKind = SemanticClassifier.Classify(ClipboardContentType.Text, text),
                ContentHash = ContentHashHelper.ComputeTextHash(text),
                TextContent = text,
                PreviewText = ContentHashHelper.BuildCompactTextPreview(text),
                ByteSize = text.Length,
                SourceApp = i % 2 == 0 ? "Code.exe" : "chrome.exe",
                CreatedAtUtc = now.AddSeconds(-i),
                LastUsedAtUtc = now.AddSeconds(-i)
            }, promoteOnDuplicate: false);
        }

        using var vm = ws.CreateMainWindowViewModel(
            uiPost: action => Dispatcher.UIThread.Post(action),
            searchDebounceMs: 0,
            pageSize: 100);
        vm.ScreenMode = AppScreenMode.Workbench;

        using var bindingWarnings = BindingWarningCaptureScope.Start();

        var loadSw = Stopwatch.StartNew();
        await vm.RefreshAsync();
        loadSw.Stop();

        var mainWindow = new MainWindow(vm, ws.ForegroundWindowService, ws.DataTransferService);
        var quickWindow = new QuickPasteWindow(vm, ws.ForegroundWindowService, ws.HistoryService);

        try
        {
            app.RequestedThemeVariant = ThemeVariant.Light;
            mainWindow.Show();
            quickWindow.Show();
            Dispatcher.UIThread.RunJobs();

            vm.Entries.Should().HaveCount(100); // paged first 100 of 1,000
            PerformanceSlaHelper.EnforceMaxMilliseconds(loadSw.Elapsed.TotalMilliseconds, 2000, "UI 1000-entry initial load");

            // Rapidly switch selection across first 15 diverse entries
            var switchSw = Stopwatch.StartNew();
            for (var i = 0; i < 15; i++)
            {
                vm.SelectedEntry = vm.Entries[i];
                Dispatcher.UIThread.RunJobs();
            }

            switchSw.Stop();
            PerformanceSlaHelper.EnforceMaxMilliseconds(switchSw.Elapsed.TotalMilliseconds, 4000, "UI 15x entry selection switch");
            mainWindow.CaptureRenderedFrame().Should().NotBeNull();
            quickWindow.CaptureRenderedFrame().Should().NotBeNull();

            // Rapid search query cycling
            string[] queries = ["Service42", "item-99", "压力测试", "github.com", ""];
            foreach (var q in queries)
            {
                vm.SearchText = q;
                await vm.RefreshAsync();
                Dispatcher.UIThread.RunJobs();
                if (!string.IsNullOrEmpty(q))
                {
                    vm.Entries.Should().NotBeEmpty($"query '{q}' should match seeded entries");
                }
            }

            // 20x rapid Light <-> Dark theme switch storm verifying BrandLogo stays synchronized
            var logos = mainWindow.GetVisualDescendants().OfType<BrandLogo>()
                .Concat(quickWindow.GetVisualDescendants().OfType<BrandLogo>())
                .ToList();
            logos.Should().NotBeEmpty("MainWindow and QuickPasteWindow must host theme-aware BrandLogo controls");

            var themeSw = Stopwatch.StartNew();
            for (var i = 0; i < 20; i++)
            {
                var dark = (i & 1) == 1;
                app.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                Dispatcher.UIThread.RunJobs();

                foreach (var logo in logos)
                {
                    logo.IsDarkVariantActive.Should().Be(dark);
                }
            }

            themeSw.Stop();
            PerformanceSlaHelper.EnforceMaxMilliseconds(themeSw.Elapsed.TotalMilliseconds, 4000, "UI 20x Light/Dark theme switch");
            mainWindow.CaptureRenderedFrame().Should().NotBeNull();
            quickWindow.CaptureRenderedFrame().Should().NotBeNull();

            bindingWarnings.AssertZeroWarnings(
                "1,000-entry loading, rapid selection/search, and 20x theme switching must emit zero Avalonia.Binding warnings");
        }
        finally
        {
            quickWindow.AllowFinalClose();
            quickWindow.Close();
            mainWindow.AllowFinalClose();
            mainWindow.Close();
            app.RequestedThemeVariant = originalTheme;
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task AsyncBitmapCache_And_AsyncLatexRenderCache_Withstand32WayConcurrentChurnWithinLruBounds()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"NetClip_UiCacheChurn_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var imagePaths = Enumerable.Range(0, 24)
                .Select(i => TestPngFactory.WritePngToFile(tempDir, $"img_{i}.png", 32, 32))
                .ToArray();

            var bitmapCache = new AsyncBitmapCache(maxEntries: 12);
            var latexCache = new AsyncLatexRenderCache(new SkiaLatexRenderer(), maxEntries: 12);
            var opts = new LatexRenderOptions();

            var tasks = Enumerable.Range(0, 32).Select(worker => Task.Run(async () =>
            {
                for (var step = 0; step < 4; step++)
                {
                    var imgPath = imagePaths[(worker + step * 3) % imagePaths.Length];
                    var bmp = await bitmapCache.LoadAsync(imgPath, decodeWidth: 24);
                    bmp.Should().NotBeNull();

                    var latexIdx = (worker + step * 5) % 20;
                    var rendered = await latexCache.RenderAsync($@"\alpha_{{{latexIdx}}} + \beta^{{{step + 1}}}", opts);
                    rendered.Succeeded.Should().BeTrue(rendered.ErrorMessage ?? "LaTeX render failed under concurrency");
                }
            })).ToArray();

            await Task.WhenAll(tasks);

            bitmapCache.CachedCount.Should().BeLessThanOrEqualTo(12);
            latexCache.CachedCount.Should().BeLessThanOrEqualTo(12);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [AvaloniaFact]
    public async Task Workbench_Selecting40KbCodeAndJson_AndThemeSwitch_AvoidsQuadraticInlineAllocationSpike()
    {
        var app = Application.Current!;
        var originalTheme = app.RequestedThemeVariant;
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("UiLargeCodePerf");

        var codeSb = new System.Text.StringBuilder(42 * 1024);
        for (var i = 0; i < 360; i++)
        {
            codeSb.Append("public sealed class Worker").Append(i).Append(" { // comment\n  public async Task<int> RunAsync(string q) => q == \"ok\" ? ").Append(i).Append(" : 0;\n}\n");
        }

        var jsonSb = new System.Text.StringBuilder(42 * 1024);
        jsonSb.Append("{\n  \"items\": [\n");
        for (var i = 0; i < 550; i++)
        {
            jsonSb.Append("    {\"id\": ").Append(i).Append(", \"name\": \"item-").Append(i).Append("\", \"enabled\": true}");
            jsonSb.Append(i + 1 < 550 ? ",\n" : "\n");
        }

        jsonSb.Append("  ]\n}");

        var now = ws.TimeProvider.GetUtcNow();
        await SeedEntryAsync(ws, "Plain text baseline entry", SemanticClipKind.Text, now);
        await SeedEntryAsync(ws, codeSb.ToString(), SemanticClipKind.Code, now.AddSeconds(-1));
        await SeedEntryAsync(ws, jsonSb.ToString(), SemanticClipKind.Json, now.AddSeconds(-2));
        await SeedEntryAsync(ws, @"$$\sum_{k=1}^{n} k = \frac{n(n+1)}{2}$$", SemanticClipKind.Latex, now.AddSeconds(-3));

        using var vm = ws.CreateMainWindowViewModel(
            uiPost: action => Dispatcher.UIThread.Post(action),
            searchDebounceMs: 0,
            pageSize: 100);
        vm.IsFluentWindowMode = true;
        vm.ScreenMode = AppScreenMode.Workbench;
        await vm.RefreshAsync();
        Dispatcher.UIThread.RunJobs();

        app.RequestedThemeVariant = ThemeVariant.Light;
        var mainWindow = new MainWindow(vm, ws.ForegroundWindowService, ws.DataTransferService);
        try
        {
            mainWindow.Show();
            Dispatcher.UIThread.RunJobs();
            mainWindow.CaptureRenderedFrame().Should().NotBeNull();

            var plainEntry = vm.Entries.First(e => e.SemanticKind == SemanticClipKind.Text);
            var codeEntry = vm.Entries.First(e => e.SemanticKind == SemanticClipKind.Code);
            var jsonEntry = vm.Entries.First(e => e.SemanticKind == SemanticClipKind.Json);
            var latexEntry = vm.Entries.First(e => e.SemanticKind == SemanticClipKind.Latex);

            var allocBeforeCode = GC.GetAllocatedBytesForCurrentThread();
            var swCode = Stopwatch.StartNew();
            vm.SelectedEntry = codeEntry;
            Dispatcher.UIThread.RunJobs();
            mainWindow.CaptureRenderedFrame().Should().NotBeNull();
            swCode.Stop();
            var allocCodeBytes = GC.GetAllocatedBytesForCurrentThread() - allocBeforeCode;

            var allocBeforeJson = GC.GetAllocatedBytesForCurrentThread();
            var swJson = Stopwatch.StartNew();
            vm.SelectedEntry = jsonEntry;
            Dispatcher.UIThread.RunJobs();
            mainWindow.CaptureRenderedFrame().Should().NotBeNull();
            swJson.Stop();
            var allocJsonBytes = GC.GetAllocatedBytesForCurrentThread() - allocBeforeJson;

            var allocBeforeLatex = GC.GetAllocatedBytesForCurrentThread();
            vm.SelectedEntry = latexEntry;
            Dispatcher.UIThread.RunJobs();
            mainWindow.CaptureRenderedFrame().Should().NotBeNull();
            var allocLatexBytes = GC.GetAllocatedBytesForCurrentThread() - allocBeforeLatex;

            // Theme switch while large code is active must not allocate hundreds of megabytes
            vm.SelectedEntry = codeEntry;
            Dispatcher.UIThread.RunJobs();
            var allocBeforeTheme = GC.GetAllocatedBytesForCurrentThread();
            var swTheme = Stopwatch.StartNew();
            app.RequestedThemeVariant = ThemeVariant.Dark;
            Dispatcher.UIThread.RunJobs();
            mainWindow.CaptureRenderedFrame().Should().NotBeNull();
            swTheme.Stop();
            var allocThemeBytes = GC.GetAllocatedBytesForCurrentThread() - allocBeforeTheme;

            // Switch back to plain and flip theme again
            vm.SelectedEntry = plainEntry;
            Dispatcher.UIThread.RunJobs();
            app.RequestedThemeVariant = ThemeVariant.Light;
            Dispatcher.UIThread.RunJobs();

            // Deterministic allocation caps (prior quadratic InlineCollection bug allocated 700 MB - 2.3 GB!)
            allocCodeBytes.Should().BeLessThan(30L * 1024 * 1024, "selecting 40KB code must not trigger quadratic InlineCollection allocations");
            allocJsonBytes.Should().BeLessThan(30L * 1024 * 1024, "selecting 40KB JSON must not trigger quadratic InlineCollection allocations");
            allocLatexBytes.Should().BeLessThan(30L * 1024 * 1024, "switching from 40KB JSON to LaTeX must not trigger quadratic Inline teardown allocations");
            allocThemeBytes.Should().BeLessThan(30L * 1024 * 1024, "theme switch with 40KB code active must not rebuild 5,000 Run elements");

            PerformanceSlaHelper.EnforceMaxMilliseconds(swCode.Elapsed.TotalMilliseconds, 300, "Workbench 40KB Code select");
            PerformanceSlaHelper.EnforceMaxMilliseconds(swJson.Elapsed.TotalMilliseconds, 300, "Workbench 40KB JSON select");
            PerformanceSlaHelper.EnforceMaxMilliseconds(swTheme.Elapsed.TotalMilliseconds, 250, "Workbench Theme switch w/40KB Code");
        }
        finally
        {
            mainWindow.AllowFinalClose();
            mainWindow.Close();
            app.RequestedThemeVariant = originalTheme;
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task QuickPaste_WarmReopenWithoutHistoryChanges_AvoidsContainerChurnAndMeetsAllocationBudget()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("UiQpWarmPerf");
        var now = ws.TimeProvider.GetUtcNow();
        for (var i = 0; i < 60; i++)
        {
            await SeedEntryAsync(ws, $"QuickPaste warm reopen benchmark clip #{i}", SemanticClipKind.Text, now.AddSeconds(-i));
        }

        using var vm = ws.CreateMainWindowViewModel(
            uiPost: action => Dispatcher.UIThread.Post(action),
            searchDebounceMs: 0,
            pageSize: 100);
        vm.IsFluentWindowMode = true;
        await vm.RefreshAsync();
        Dispatcher.UIThread.RunJobs();

        var quickWindow = new QuickPasteWindow(vm, ws.ForegroundWindowService, ws.HistoryService);
        try
        {
            quickWindow.ShowForQuickPaste(new nint(0x1111), "Code.exe");
            Dispatcher.UIThread.RunJobs();
            quickWindow.CaptureRenderedFrame().Should().NotBeNull();

            // Warmup hide/show once
            quickWindow.Hide();
            Dispatcher.UIThread.RunJobs();
            quickWindow.ShowForQuickPaste(new nint(0x1111), "Code.exe");
            Dispatcher.UIThread.RunJobs();
            quickWindow.CaptureRenderedFrame().Should().NotBeNull();

            var allocBefore = GC.GetAllocatedBytesForCurrentThread();
            var sw = Stopwatch.StartNew();
            const int opens = 5;
            for (var i = 0; i < opens; i++)
            {
                quickWindow.Hide();
                Dispatcher.UIThread.RunJobs();
                quickWindow.ShowForQuickPaste(new nint(0x1111), "Code.exe");
                Dispatcher.UIThread.RunJobs();
                quickWindow.CaptureRenderedFrame().Should().NotBeNull();
            }

            sw.Stop();
            var avgAllocKb = (GC.GetAllocatedBytesForCurrentThread() - allocBefore) / (opens * 1024.0);
            var avgMs = sw.Elapsed.TotalMilliseconds / opens;

            // Prior unconditional Clear()+100xAdd() allocated ~15,000 KB and took ~300 ms per warm open!
            avgAllocKb.Should().BeLessThan(1500.0, "warm QuickPaste reopen with unchanged history must reuse existing list containers");
            PerformanceSlaHelper.EnforceMaxMilliseconds(avgMs, 60, "QuickPaste warm reopen avg");
        }
        finally
        {
            quickWindow.AllowFinalClose();
            quickWindow.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static Task SeedEntryAsync(NetClipWorkspaceFixture ws, string text, SemanticClipKind kind, DateTimeOffset ts)
        => ws.ClipboardRepository.UpsertAsync(new ClipboardEntry
        {
            ContentType = ClipboardContentType.Text,
            SemanticKind = kind,
            ContentHash = ContentHashHelper.ComputeTextHash(text),
            TextContent = text,
            PreviewText = ContentHashHelper.BuildCompactTextPreview(text),
            ByteSize = System.Text.Encoding.UTF8.GetByteCount(text),
            SourceApp = "Code.exe",
            CreatedAtUtc = ts,
            LastUsedAtUtc = ts
        }, promoteOnDuplicate: false);
}
