using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.App.Controls;

/// <summary>
/// Attached behavior for any TextBlock / SelectableTextBlock that highlights matched
/// search keywords across Contains, Wildcard (* / ?), and Regex modes with zero overhead
/// when the search query is empty.
/// </summary>
public static class SearchHighlight
{
    public static readonly AttachedProperty<string?> SourceTextProperty =
        AvaloniaProperty.RegisterAttached<TextBlock, string?>("SourceText", typeof(SearchHighlight));

    public static readonly AttachedProperty<string?> QueryProperty =
        AvaloniaProperty.RegisterAttached<TextBlock, string?>("Query", typeof(SearchHighlight));

    public static readonly AttachedProperty<SearchMatchMode> MatchModeProperty =
        AvaloniaProperty.RegisterAttached<TextBlock, SearchMatchMode>("MatchMode", typeof(SearchHighlight), SearchMatchMode.Contains);

    static SearchHighlight()
    {
        SourceTextProperty.Changed.AddClassHandler<TextBlock>((tb, _) => UpdateInlines(tb));
        QueryProperty.Changed.AddClassHandler<TextBlock>((tb, _) => UpdateInlines(tb));
        MatchModeProperty.Changed.AddClassHandler<TextBlock>((tb, _) => UpdateInlines(tb));
    }

    public static string? GetSourceText(TextBlock element) => element.GetValue(SourceTextProperty);
    public static void SetSourceText(TextBlock element, string? value) => element.SetValue(SourceTextProperty, value);

    public static string? GetQuery(TextBlock element) => element.GetValue(QueryProperty);
    public static void SetQuery(TextBlock element, string? value) => element.SetValue(QueryProperty, value);

    public static SearchMatchMode GetMatchMode(TextBlock element) => element.GetValue(MatchModeProperty);
    public static void SetMatchMode(TextBlock element, SearchMatchMode value) => element.SetValue(MatchModeProperty, value);

    private static void UpdateInlines(TextBlock textBlock)
    {
        var text = GetSourceText(textBlock) ?? string.Empty;
        var query = GetQuery(textBlock);
        var mode = GetMatchMode(textBlock);

        var inlines = textBlock.Inlines;
        if (inlines is null)
        {
            textBlock.Text = text;
            return;
        }

        if (string.IsNullOrWhiteSpace(query) || string.IsNullOrEmpty(text))
        {
            inlines.Clear();
            textBlock.Text = text;
            return;
        }

        var spans = SearchHighlightMatcher.FindMatches(text, query, mode);
        if (spans.Count == 0)
        {
            inlines.Clear();
            textBlock.Text = text;
            return;
        }

        var highlightBg = ResolveBrush("PrimaryContainerBrush") ?? ResolveBrush("AccentSoftBrush") ?? new SolidColorBrush(Color.FromArgb(64, 0, 88, 188));
        var highlightFg = ResolveBrush("OnPrimaryContainerBrush") ?? ResolveBrush("AccentBrush") ?? new SolidColorBrush(Color.FromRgb(0, 88, 188));

        textBlock.Text = null;
        inlines.Clear();

        var cursor = 0;
        foreach (var span in spans)
        {
            if (span.Start > cursor)
            {
                inlines.Add(new Run(text[cursor..span.Start]));
            }

            var end = Math.Min(text.Length, span.Start + span.Length);
            if (end > span.Start)
            {
                inlines.Add(new Run(text[span.Start..end])
                {
                    Background = highlightBg,
                    Foreground = highlightFg,
                    FontWeight = FontWeight.SemiBold
                });
            }

            cursor = end;
        }

        if (cursor < text.Length)
        {
            inlines.Add(new Run(text[cursor..]));
        }
    }

    private static IBrush? ResolveBrush(string key)
    {
        if (Application.Current is not null &&
            Application.Current.TryGetResource(key, Application.Current.ActualThemeVariant, out var res) &&
            res is IBrush brush)
        {
            return brush;
        }

        return null;
    }
}
