using System.Collections.Concurrent;
using System.Diagnostics;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Logging;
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

        var previousSink = Logger.Sink;
        var warningSink = new BindingWarningSink();
        Logger.Sink = warningSink;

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
            loadSw.ElapsedMilliseconds.Should().BeLessThan(2000);

            // Rapidly switch selection across first 15 diverse entries
            var switchSw = Stopwatch.StartNew();
            for (var i = 0; i < 15; i++)
            {
                vm.SelectedEntry = vm.Entries[i];
                Dispatcher.UIThread.RunJobs();
            }

            switchSw.Stop();
            switchSw.ElapsedMilliseconds.Should().BeLessThan(4000);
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
            themeSw.ElapsedMilliseconds.Should().BeLessThan(4000);
            mainWindow.CaptureRenderedFrame().Should().NotBeNull();
            quickWindow.CaptureRenderedFrame().Should().NotBeNull();

            warningSink.Warnings.Should().BeEmpty(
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
            Logger.Sink = previousSink;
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

    private sealed class BindingWarningSink : ILogSink
    {
        public ConcurrentQueue<string> Warnings { get; } = new();

        public bool IsEnabled(LogEventLevel level, string area) =>
            level >= LogEventLevel.Warning && string.Equals(area, LogArea.Binding, StringComparison.Ordinal);

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate)
        {
            if (IsEnabled(level, area))
            {
                Warnings.Enqueue($"({source?.GetType().Name}) {messageTemplate}");
            }
        }

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
        {
            if (IsEnabled(level, area))
            {
                Warnings.Enqueue($"({source?.GetType().Name}) {messageTemplate} | Args=[{string.Join(", ", propertyValues)}]");
            }
        }
    }
}
