using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using AwesomeAssertions;
using NetClip.App.Controls;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Ui.Controls;

[Trait(TestCategories.Key, TestCategories.Ui)]
public sealed class HighlightControlsTests
{
    [AvaloniaFact]
    public void SyntaxHighlightedTextBlock_GeneratesStyledInlinesForCodeAndDiffModes()
    {
        var codeBlock = new SyntaxHighlightedTextBlock
        {
            CodeText = "public static int Sum(int a, int b) => a + b; // ok",
            LanguageKind = SemanticClipKind.Code,
            IsSyntaxHighlightingEnabled = true
        };

        var diffBlock = new SyntaxHighlightedTextBlock
        {
            CodeText = "--- A\n+++ B\n@@ -1 +1 @@\n- old\n+ new",
            LanguageKind = SemanticClipKind.Text,
            IsDiffMode = true,
            IsSyntaxHighlightingEnabled = true
        };

        var panel = new StackPanel { Children = { codeBlock, diffBlock } };
        var window = new Window { Width = 500, Height = 260, Content = panel };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            codeBlock.Text.Should().Be("public static int Sum(int a, int b) => a + b; // ok");
            var codeSpans = codeBlock.GetActiveTokenSpans();
            codeSpans.Should().Contain(s =>
                s.Kind == SyntaxTokenKind.Keyword &&
                codeBlock.Text!.Substring(s.Start, s.Length) == "public");
            SyntaxHighlightedTextBlock.ResolveBrush(SyntaxTokenKind.Keyword, isDark: false).Should().NotBeNull();

            diffBlock.Text.Should().Be("--- A\n+++ B\n@@ -1 +1 @@\n- old\n+ new");
            var diffSpans = diffBlock.GetActiveTokenSpans();
            diffSpans.Should().Contain(s =>
                s.Kind == SyntaxTokenKind.DiffAdded &&
                diffBlock.Text!.Substring(s.Start, s.Length).Contains("+ new"));

            window.CaptureRenderedFrame().Should().NotBeNull();
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void SearchHighlight_PopulatesHighlightedRuns_AndClearsWhenQueryEmpty()
    {
        var tb = new TextBlock();
        SearchHighlight.SetSourceText(tb, "Avalonia 12 headless UI testing for NetClip");
        SearchHighlight.SetMatchMode(tb, SearchMatchMode.Contains);
        SearchHighlight.SetQuery(tb, "headless");

        var window = new Window { Width = 420, Height = 120, Content = tb };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            tb.Inlines.Should().NotBeNull();
            var runs = tb.Inlines!.OfType<Run>().ToList();
            runs.Count.Should().BeGreaterThanOrEqualTo(3);
            runs.Should().Contain(r => r.Text == "headless" && r.Background != null);
            window.CaptureRenderedFrame().Should().NotBeNull();

            // Clearing query restores plain Text with zero inline overhead
            SearchHighlight.SetQuery(tb, string.Empty);
            Dispatcher.UIThread.RunJobs();
            tb.Text.Should().Be("Avalonia 12 headless UI testing for NetClip");
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
