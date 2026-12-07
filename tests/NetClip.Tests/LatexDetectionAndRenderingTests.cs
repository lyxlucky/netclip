using System.Diagnostics;
using NetClip.App.Controls;
using NetClip.App.Services.Latex;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Storage;
using NetClip.TestKit.Harness;
using SkiaSharp;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Unit)]
public sealed class LatexDetectionAndRenderingTests
{
    [Fact]
    public void TEX01_StandaloneDelimitedDisplayFormula_ClassifiesAsLatex()
    {
        const string input = @"$$\int_0^\infty e^{-x^2} dx = \frac{\sqrt{\pi}}{2}$$";
        Assert.Equal(SemanticClipKind.Latex, SemanticClassifier.Classify(ClipboardContentType.Text, input));

        var result = LatexFormulaDetector.Analyze(input);
        Assert.Equal(LatexMatchKind.StandaloneDelimited, result.MatchKind);
        Assert.True(result.HasLatex);
        Assert.True(result.IsStandalone);
        Assert.Equal(1, result.FormulaCount);
        var seg = Assert.Single(result.Segments);
        Assert.True(seg.IsFormula);
        Assert.True(seg.IsDisplayMode);
        Assert.Equal(@"\int_0^\infty e^{-x^2} dx = \frac{\sqrt{\pi}}{2}", seg.NormalizedFormula);
    }

    [Theory]
    [InlineData(@"\[ E = mc^2 \]", true)]
    [InlineData(@"\( a^2 + b^2 = c^2 \)", false)]
    [InlineData(@"$E = mc^2$", false)]
    [InlineData(@"\begin{equation} x = \frac{-b \pm \sqrt{b^2-4ac}}{2a} \end{equation}", true)]
    [InlineData("\\begin{align*}\na &= b + c \\\\\nd &= e + f\n\\end{align*}", true)]
    [InlineData(@"\begin{pmatrix} 1 & 0 \\ 0 & 1 \end{pmatrix}", true)]
    public void StandaloneDelimitedVariants_AllClassifyAsLatex(string input, bool expectDisplay)
    {
        Assert.Equal(SemanticClipKind.Latex, SemanticClassifier.Classify(ClipboardContentType.Text, input));
        var res = LatexFormulaDetector.Analyze(input);
        Assert.Equal(LatexMatchKind.StandaloneDelimited, res.MatchKind);
        Assert.Equal(expectDisplay, res.Segments.First(s => s.IsFormula).IsDisplayMode);
    }

    [Fact]
    public void TEX02_StandaloneBareFormula_RespectsAutoDetectBareLatexSetting()
    {
        const string input = @"\frac{-b \pm \sqrt{b^2 - 4ac}}{2a}";

        Assert.Equal(SemanticClipKind.Latex, SemanticClassifier.Classify(ClipboardContentType.Text, input, autoDetectBareLatex: true));
        Assert.Equal(SemanticClipKind.Text, SemanticClassifier.Classify(ClipboardContentType.Text, input, autoDetectBareLatex: false));

        var res = LatexFormulaDetector.Analyze(input, autoDetectBareLatex: true);
        Assert.Equal(LatexMatchKind.StandaloneBare, res.MatchKind);
        Assert.True(res.ConfidenceScore >= 60);
        Assert.Single(res.Segments);
    }

    [Fact]
    public void TEX03_EmbeddedInText_SplitsIntoTextFormulaTextSegments()
    {
        const string input = "根据质能方程 $E = mc^2$ 可得能量守恒。";
        Assert.Equal(SemanticClipKind.Text, SemanticClassifier.Classify(ClipboardContentType.Text, input));

        var res = LatexFormulaDetector.Analyze(input);
        Assert.Equal(LatexMatchKind.EmbeddedInText, res.MatchKind);
        Assert.True(res.HasLatex);
        Assert.False(res.IsStandalone);
        Assert.Equal(1, res.FormulaCount);
        Assert.Equal(3, res.Segments.Count);

        Assert.False(res.Segments[0].IsFormula);
        Assert.Equal("根据质能方程 ", res.Segments[0].RawText);

        Assert.True(res.Segments[1].IsFormula);
        Assert.False(res.Segments[1].IsDisplayMode);
        Assert.Equal("E = mc^2", res.Segments[1].NormalizedFormula);

        Assert.False(res.Segments[2].IsFormula);
        Assert.Equal(" 可得能量守恒。", res.Segments[2].RawText);
    }

    [Theory]
    [InlineData("价格从 $100 涨到了 $250.50，约节省 $50")] // TEX-04
    [InlineData("Save $5 to $10 today!")]
    [InlineData("Total cost is $1,200$ only.")]
    [InlineData(@"Escaped \$5 and \$10 should not match")]
    [InlineData("Price: $ 100 and 200 $")]
    public void TEX04_CurrencyAndPrices_NeverMisclassifiedAsLatex(string input)
    {
        Assert.Equal(SemanticClipKind.Text, SemanticClassifier.Classify(ClipboardContentType.Text, input));
        var res = LatexFormulaDetector.Analyze(input);
        Assert.Equal(LatexMatchKind.None, res.MatchKind);
        Assert.False(res.HasLatex);
    }

    [Theory]
    [InlineData(@"$env:PATH = ""$HOME\bin""; echo $(git status)")] // TEX-05
    [InlineData(@"echo $HOME and $USER")]
    [InlineData(@"export PATH=""$HOME/.local/bin:$PATH""")]
    public void TEX05_ShellAndPowerShellVariables_NeverMisclassifiedAsLatex(string input)
    {
        Assert.NotEqual(SemanticClipKind.Latex, SemanticClassifier.Classify(ClipboardContentType.Text, input));
        var res = LatexFormulaDetector.Analyze(input);
        Assert.False(res.HasLatex);
    }

    [Theory]
    [InlineData(@"C:\Users\alpha\frac\sum\test.txt")] // TEX-06
    [InlineData(@"\\fileserver\share\alpha\frac\sqrt\report.pdf")]
    public void TEX06_WindowsAndUncPaths_NeverMisclassifiedAsLatex(string input)
    {
        Assert.Equal(SemanticClipKind.Text, SemanticClassifier.Classify(ClipboardContentType.Text, input));
        var res = LatexFormulaDetector.Analyze(input);
        Assert.Equal(LatexMatchKind.None, res.MatchKind);
    }

    [Theory]
    [InlineData(@"^\d{3}-\w+\s+\btest\b$")] // TEX-07
    [InlineData(@"^[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}$")]
    [InlineData(@"Line 1\nLine 2\t\r\n")]
    public void TEX07_RegexAndEscapeStrings_NeverMisclassifiedAsLatex(string input)
    {
        Assert.NotEqual(SemanticClipKind.Latex, SemanticClassifier.Classify(ClipboardContentType.Text, input));
        var res = LatexFormulaDetector.Analyze(input);
        Assert.False(res.HasLatex);
    }

    [Fact]
    public void TEX08_JsonPriorityHigherThanLatex()
    {
        const string json = """{"formula": "\\frac{1}{2}", "ok": true}""";
        Assert.Equal(SemanticClipKind.Json, SemanticClassifier.Classify(ClipboardContentType.Text, json));
        var res = LatexFormulaDetector.Analyze(json);
        Assert.False(res.HasLatex);
    }

    [Fact]
    public void MarkdownCodeFence_SkipsInnerDollarAndLatexMacros()
    {
        const string markdown = "Example:\n```bash\n$x = 1$\n\\frac{1}{2}\n```\nDone.";
        var res = LatexFormulaDetector.Analyze(markdown);
        Assert.False(res.HasLatex);
    }

    [Fact]
    public void TEX09_DeepBraceNestingAndHugeText_TriggerSafetyGuardsFast()
    {
        var provider = new TestInMemoryLoggerProvider();
        var logger = provider.CreateLogger("LatexGuardTest");

        var deepNested = "$$" + new string('{', 40) + "x" + new string('}', 40) + "$$";
        var sw = Stopwatch.StartNew();
        var nestedRes = LatexFormulaDetector.Analyze(deepNested, autoDetectBareLatex: true, logger);
        sw.Stop();

        Assert.Equal(LatexMatchKind.None, nestedRes.MatchKind);
        Assert.True(nestedRes.TruncatedByLimit);
        Assert.Equal("brace_depth_exceeded", nestedRes.GuardReason);
        Assert.True(sw.ElapsedMilliseconds < 100, $"Guard took {sw.ElapsedMilliseconds}ms");
        Assert.Contains(provider.Entries, r => r.EventId.Id == 3041);

        var hugeText = new string('a', 55 * 1024) + " $E=mc^2$";
        var swHuge = Stopwatch.StartNew();
        var hugeRes = LatexFormulaDetector.Analyze(hugeText, autoDetectBareLatex: true, logger);
        swHuge.Stop();
        Assert.True(hugeRes.TruncatedByLimit);
        Assert.Equal("length_limit", hugeRes.GuardReason);
        Assert.False(hugeRes.HasLatex);
        Assert.True(swHuge.ElapsedMilliseconds < 100, $"Huge scan took {swHuge.ElapsedMilliseconds}ms");

        var manyFormulas = string.Join(" and ", Enumerable.Range(1, 30).Select(i => $"$x_{i}$"));
        var manyRes = LatexFormulaDetector.Analyze(manyFormulas, autoDetectBareLatex: true, logger);
        Assert.Equal(LatexFormulaDetector.MaxEmbeddedFormulas, manyRes.FormulaCount);
        Assert.True(manyRes.TruncatedByLimit);
        Assert.Equal("formula_count_limit", manyRes.GuardReason);
    }

    [Fact]
    public void TEX11_SpecialPasteLatexTransforms_AreIdempotent()
    {
        const string bare = @"\frac{1}{2} + x^2";
        const string block = "$$\n\\frac{1}{2} + x^2\n$$";
        const string inline = @"$\frac{1}{2} + x^2$";

        Assert.Equal(inline, SpecialPasteTransformer.Transform(bare, SpecialPasteTransform.WrapLatexInline));
        Assert.Equal(inline, SpecialPasteTransformer.Transform(inline, SpecialPasteTransform.WrapLatexInline));
        Assert.Equal(inline, SpecialPasteTransformer.Transform(block, SpecialPasteTransform.WrapLatexInline));

        Assert.Equal(block, SpecialPasteTransformer.Transform(bare, SpecialPasteTransform.WrapLatexDisplay));
        Assert.Equal(block, SpecialPasteTransformer.Transform(block, SpecialPasteTransform.WrapLatexDisplay));
        Assert.Equal(block, SpecialPasteTransformer.Transform(inline, SpecialPasteTransform.WrapLatexDisplay));

        Assert.Equal(bare, SpecialPasteTransformer.Transform(block, SpecialPasteTransform.StripLatexDelimiters));
        Assert.Equal(bare, SpecialPasteTransformer.Transform(inline, SpecialPasteTransform.StripLatexDelimiters));
        Assert.Equal(bare, SpecialPasteTransformer.Transform(@"\[ \frac{1}{2} + x^2 \]", SpecialPasteTransform.StripLatexDelimiters));
        Assert.Equal(bare, SpecialPasteTransformer.Transform(@"\( \frac{1}{2} + x^2 \)", SpecialPasteTransform.StripLatexDelimiters));
    }

    [Fact]
    public void LatexNormalizer_NormalizesCommonAliasesAndDocumentEnvironments()
    {
        var eq = @"\begin{equation}\bm{v} \leqslant \bm{w} \label{eq:1}\end{equation}";
        var norm = LatexNormalizer.NormalizeForRender(eq, out var isDisplay);
        Assert.True(isDisplay);
        Assert.Contains(@"\boldsymbol{v}", norm);
        Assert.Contains(@"\leq", norm);
        Assert.DoesNotContain(@"\begin{equation}", norm);
        Assert.DoesNotContain(@"\label", norm);
    }

    [Fact]
    public void SyntaxTokenizer_HighlightsLatexTokensCorrectly()
    {
        const string tex = @"$$\frac{1}{2} + \alpha_0 % comment";
        var tokens = SyntaxTokenizer.Tokenize(tex, SemanticClipKind.Latex);

        Assert.Contains(tokens, t => t.Kind == SyntaxTokenKind.Flag && t.Text == "$$");
        Assert.Contains(tokens, t => t.Kind == SyntaxTokenKind.Keyword && t.Text == @"\frac");
        Assert.Contains(tokens, t => t.Kind == SyntaxTokenKind.Keyword && t.Text == @"\alpha");
        Assert.Contains(tokens, t => t.Kind == SyntaxTokenKind.JsonKey && t.Text.Contains('{'));
        Assert.Contains(tokens, t => t.Kind == SyntaxTokenKind.Number && t.Text == "1");
        Assert.Contains(tokens, t => t.Kind == SyntaxTokenKind.Comment && t.Text == "% comment");
    }

    [Fact]
    public void LatexDetection_LogsEventId3040WithoutLeakingRawFormula()
    {
        const string secretFormula = @"$$\frac{SECRET_VAR_991}{2}$$";
        var provider = new TestInMemoryLoggerProvider();
        var logger = provider.CreateLogger("LatexLogTest");

        var res = LatexFormulaDetector.Analyze(secretFormula, autoDetectBareLatex: true, logger);
        Assert.True(res.HasLatex);
        Assert.Contains(provider.Entries, r => r.EventId.Id == 3040);
        Assert.All(provider.Entries, r => Assert.DoesNotContain("SECRET_VAR_991", r.Message));
    }

    [Fact]
    public async Task Phase2_SkiaLatexRenderer_RendersValidPngWithActualInkPixels()
    {
        var provider = new TestInMemoryLoggerProvider();
        var renderer = new SkiaLatexRenderer(provider.CreateLogger<SkiaLatexRenderer>());

        const string formula = @"$$\int_0^\infty e^{-x^2} dx = \frac{\sqrt{\pi}}{2}$$";
        var res = await renderer.RenderToPngAsync(
            formula,
            new LatexRenderOptions(FontSize: 20f, DpiScale: 2f, ForegroundColorHex: "#191C1D", BackgroundColorHex: "#FFFFFF"));

        Assert.True(res.Succeeded, res.ErrorMessage);
        Assert.NotNull(res.PngBytes);
        Assert.True(res.PngBytes!.Length > 200);
        Assert.True(res.PixelWidth >= 40 && res.PixelHeight >= 20);
        // PNG magic bytes
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, res.PngBytes.Take(4).ToArray());

        // Decode with SkiaSharp and assert rendered ink pixels are present (not a blank canvas)
        using var bmp = SKBitmap.Decode(res.PngBytes);
        Assert.NotNull(bmp);
        Assert.Equal(res.PixelWidth, bmp.Width);
        Assert.Equal(res.PixelHeight, bmp.Height);
        var darkInkPixels = 0;
        for (var y = 0; y < bmp.Height; y++)
        {
            for (var x = 0; x < bmp.Width; x++)
            {
                var px = bmp.GetPixel(x, y);
                if (px.Red < 120 && px.Green < 120 && px.Blue < 120)
                {
                    darkInkPixels++;
                }
            }
        }

        Assert.True(darkInkPixels > 50, $"Expected visible formula ink pixels, found {darkInkPixels}");
        Assert.Contains(provider.Entries, r => r.EventId.Id is 7070 or 7071);

        // Verify CF_DIB conversion succeeds for Word/PowerPoint/WeChat paste compatibility
        var dib = SkiaLatexRenderer.ConvertPngToDib(res.PngBytes);
        Assert.NotNull(dib);
        Assert.True(dib!.Length == 40 + res.PixelWidth * res.PixelHeight * 4);
    }

    [Fact]
    public async Task TEX10_SkiaLatexRenderer_InvalidSyntaxAndOversizedFormulaDegradeGracefully()
    {
        var provider = new TestInMemoryLoggerProvider();
        var renderer = new SkiaLatexRenderer(provider.CreateLogger<SkiaLatexRenderer>());

        var unclosed = await renderer.RenderToPngAsync(@"\frac{1}{2", new LatexRenderOptions());
        Assert.False(unclosed.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(unclosed.ErrorMessage));

        var unknownMacro = await renderer.RenderToPngAsync(@"\nonexistentmacrosecret{x}", new LatexRenderOptions());
        Assert.False(unknownMacro.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(unknownMacro.ErrorMessage));
        Assert.Contains(provider.Entries, r => r.EventId.Id == 7072);
        Assert.All(provider.Entries, r => Assert.DoesNotContain("nonexistentmacrosecret", r.Message));

        var hugeFormula = new string('x', LatexFormulaDetector.MaxSingleFormulaChars + 10);
        var hugeRes = await renderer.RenderToPngAsync(hugeFormula, new LatexRenderOptions());
        Assert.False(hugeRes.Succeeded);
        Assert.Contains("4,096", hugeRes.ErrorMessage!);

        var deepNested = new string('{', 40) + "x" + new string('}', 40);
        var nestedRes = await renderer.RenderToPngAsync(deepNested, new LatexRenderOptions());
        Assert.False(nestedRes.Succeeded);
    }

    [Fact]
    public async Task TEX12_ThemeColorAdaptationAndRenderCache_SeparateLightAndDarkSlots()
    {
        var renderer = new SkiaLatexRenderer();
        var cache = new AsyncLatexRenderCache(renderer, maxEntries: 12);

        var lightFg = LatexFormulaView.ResolveForegroundHex(LatexBackgroundMode.ThemeSurface, isDarkTheme: false);
        var darkFg = LatexFormulaView.ResolveForegroundHex(LatexBackgroundMode.ThemeSurface, isDarkTheme: true);
        Assert.Equal("#191C1D", lightFg);
        Assert.Equal("#E1E3E4", darkFg);

        var lightOpts = new LatexRenderOptions(FontSize: 18f, DpiScale: 2f, ForegroundColorHex: lightFg);
        var darkOpts = new LatexRenderOptions(FontSize: 18f, DpiScale: 2f, ForegroundColorHex: darkFg);

        var lightEntry = await cache.RenderAsync(@"E = mc^2", lightOpts);
        var darkEntry = await cache.RenderAsync(@"E = mc^2", darkOpts);

        Assert.True(lightEntry.Succeeded);
        Assert.True(darkEntry.Succeeded);
        Assert.Equal(2, cache.CachedCount);
        Assert.NotEqual(lightEntry.PngBytes, darkEntry.PngBytes);

        // Second render hits cache immediately
        Assert.NotNull(cache.TryGetCached(@"E = mc^2", lightOpts));
        Assert.NotNull(cache.TryGetCached(@"E = mc^2", darkOpts));

        // Verify LRU cap eviction works cleanly
        for (var i = 0; i < 16; i++)
        {
            var r = await cache.RenderAsync($@"x_{{{i}}} + {i}", lightOpts);
            Assert.True(r.Succeeded);
        }

        Assert.True(cache.CachedCount <= 12);
    }
}

[Trait(TestCategories.Key, TestCategories.Integration)]
public sealed class LatexClipboardIntegrationTests
{
    [Fact]
    public async Task Phase2_CopyTransientImageAsync_SuppressesSelfCaptureEcho()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"NetClip_TransientImg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var factory = new SqliteConnectionFactory(Path.Combine(tempDir, "test.db"), pooling: false);
            var repo = new SqliteClipboardRepository(factory);
            var settingsRepo = new SqliteSettingsRepository(factory);
            var imgStorage = new LocalImageStorageService(Path.Combine(tempDir, "images"));
            var gateway = new RecordingImageGateway();
            using var history = new ClipboardHistoryService(repo, settingsRepo, imgStorage, gateway, new StubForegroundWindow());
            await history.InitializeAsync();

            var renderer = new SkiaLatexRenderer();
            var rendered = await renderer.RenderToPngAsync(@"a^2 + b^2 = c^2", new LatexRenderOptions());
            Assert.True(rendered.Succeeded);

            var ok = await history.CopyTransientImageAsync(rendered.PngBytes!, rendered.PixelWidth, rendered.PixelHeight);
            Assert.True(ok);
            Assert.Equal(1, gateway.WriteCount);

            // Simulate clipboard monitor reading back the exact same PNG we just wrote -> MUST be suppressed!
            gateway.NextReadPayload = new ClipboardPayload
            {
                ContentType = ClipboardContentType.Image,
                ImagePngBytes = rendered.PngBytes,
                ImageWidth = rendered.PixelWidth,
                ImageHeight = rendered.PixelHeight
            };

            var echoed = await history.CaptureCurrentClipboardAsync();
            Assert.Null(echoed);

            var stats = await history.GetStatsAsync();
            Assert.Equal(0, stats.TotalCount);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private sealed class RecordingImageGateway : IClipboardGateway
    {
        public int WriteCount { get; private set; }
        public ClipboardPayload? NextReadPayload { get; set; }

        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default)
            => Task.FromResult(NextReadPayload);

        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default)
        {
            WriteCount++;
            return Task.FromResult(true);
        }
    }

    private sealed class StubForegroundWindow : IForegroundWindowService
    {
        public nint CaptureForegroundWindow() => nint.Zero;
        public string? GetForegroundProcessName() => "TestHost";
        public string? GetProcessNameForWindow(nint windowHandle) => "TestHost";
        public Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default) => Task.CompletedTask;
        public void BringWindowToFront(nint windowHandle) { }
        public void TryEnableRoundedGlassWindow(nint windowHandle) { }
    }
}
