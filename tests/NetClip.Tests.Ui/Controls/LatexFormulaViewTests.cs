using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using NetClip.App.Controls;
using NetClip.App.Services.Latex;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using NSubstitute;
using Xunit;

namespace NetClip.Tests.Ui.Controls;

[Trait(TestCategories.Key, TestCategories.Ui)]
public sealed class LatexFormulaViewTests
{
    [AvaloniaFact]
    public async Task RendersValidLatexOffscreenWithSkia_AndDegradesGracefullyOnInvalidSyntax()
    {
        var cache = new AsyncLatexRenderCache(new SkiaLatexRenderer(), maxEntries: 16);
        var control = new LatexFormulaView
        {
            RenderCache = cache,
            DebounceMs = 0,
            FontSizePx = 20,
            IsDisplayMode = true,
            LatexText = @"\frac{-b \pm \sqrt{b^2 - 4ac}}{2a}"
        };

        var window = new Window
        {
            Width = 520,
            Height = 240,
            Content = control
        };

        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            var renderedImage = await AsyncWaitHelper.WaitUntilAsync(
                () => control.GetVisualDescendants().OfType<Image>().Any(img => img.IsVisible && img.Source is not null),
                timeout: TimeSpan.FromSeconds(5),
                pump: () => Dispatcher.UIThread.RunJobs());

            renderedImage.Should().BeTrue("SkiaLatexRenderer should produce a visible bitmap inside LatexFormulaView");
            window.CaptureRenderedFrame().Should().NotBeNull();

            // Switch to Dark theme and verify re-render remains clean
            Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame().Should().NotBeNull();

            // Invalid LaTeX degrades gracefully without throwing
            control.LatexText = @"\frac{1}{";
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(120);
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame().Should().NotBeNull();
        }
        finally
        {
            Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task InvalidLatex_DisplaysLocalizedPlainFallbackWithoutParserOrSkiaJargon_AndUpdatesOnLanguageSwitch()
    {
        var previousLanguage = Loc.ConfiguredLanguage;
        Loc.ApplyLanguage(AppLanguage.ZhCn);
        var cache = new AsyncLatexRenderCache(new SkiaLatexRenderer(), maxEntries: 8);
        var control = new LatexFormulaView
        {
            RenderCache = cache,
            DebounceMs = 0,
            FontSizePx = 18,
            IsDisplayMode = true,
            LatexText = @"\nonexistentmacrosecret{x}"
        };

        var window = new Window
        {
            Width = 520,
            Height = 240,
            Content = control
        };

        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            var bannerShown = await AsyncWaitHelper.WaitUntilAsync(
                () => control.FindControl<Border>("ErrorBanner")?.IsVisible == true,
                timeout: TimeSpan.FromSeconds(5),
                pump: () => Dispatcher.UIThread.RunJobs());

            bannerShown.Should().BeTrue("invalid LaTeX should display the localized fallback warning banner");
            control.FindControl<Border>("FallbackSourceHost")?.IsVisible.Should().BeTrue();
            var errorText = control.FindControl<TextBlock>("ErrorMessageText")?.Text ?? string.Empty;
            errorText.Should().NotBeNullOrWhiteSpace();
            errorText.Should().NotContainEquivalentOf("Invalid command");
            errorText.Should().NotContainEquivalentOf("Skia");
            errorText.Should().NotContain("nonexistentmacrosecret");

            // Switching language updates the error banner cleanly in English without English parser leaks
            Loc.ApplyLanguage(AppLanguage.EnUs);
            Dispatcher.UIThread.RunJobs();
            var enErrorText = control.FindControl<TextBlock>("ErrorMessageText")?.Text ?? string.Empty;
            enErrorText.Should().NotBe(errorText);
            enErrorText.Should().NotContainEquivalentOf("Invalid command");
            enErrorText.Should().NotContainEquivalentOf("Skia");
            enErrorText.Should().NotContain("nonexistentmacrosecret");

            // Even if a renderer returns raw Skia/parser error text, LatexFormulaView maps it cleanly
            var rawFailRenderer = Substitute.For<ILatexRenderService>();
            rawFailRenderer.RenderToPngAsync(Arg.Any<string>(), Arg.Any<LatexRenderOptions>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(LatexRenderResult.Failure("Unable to create Skia offscreen canvas (0x8007000E)")));
            control.RenderCache = new AsyncLatexRenderCache(rawFailRenderer, maxEntries: 8);
            control.LatexText = @"\frac{1}{";
            Dispatcher.UIThread.RunJobs();

            var remapped = await AsyncWaitHelper.WaitUntilAsync(
                () =>
                {
                    var text = control.FindControl<TextBlock>("ErrorMessageText")?.Text ?? string.Empty;
                    return !string.IsNullOrWhiteSpace(text) && !text.Contains("Skia", StringComparison.OrdinalIgnoreCase);
                },
                timeout: TimeSpan.FromSeconds(5),
                pump: () => Dispatcher.UIThread.RunJobs());

            remapped.Should().BeTrue();
            var finalError = control.FindControl<TextBlock>("ErrorMessageText")?.Text ?? string.Empty;
            finalError.Should().NotContainEquivalentOf("Skia");
            finalError.Should().NotContain("0x8007000E");
            finalError.Should().NotContainEquivalentOf("offscreen");
        }
        finally
        {
            Loc.ApplyLanguage(previousLanguage);
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
