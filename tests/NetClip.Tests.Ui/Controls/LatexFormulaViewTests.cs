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
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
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
}
