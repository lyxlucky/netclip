using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Styling;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.App.Controls;

/// <summary>
/// Lightweight, zero-dependency syntax-highlighted SelectableTextBlock powered by SyntaxTokenizer.
/// Automatically adapts token colors to Light Fluent and Dark Mica themes.
/// </summary>
public sealed class SyntaxHighlightedTextBlock : SelectableTextBlock
{
    public static readonly StyledProperty<string?> CodeTextProperty =
        AvaloniaProperty.Register<SyntaxHighlightedTextBlock, string?>(nameof(CodeText));

    public static readonly StyledProperty<SemanticClipKind> LanguageKindProperty =
        AvaloniaProperty.Register<SyntaxHighlightedTextBlock, SemanticClipKind>(nameof(LanguageKind), SemanticClipKind.Text);

    public static readonly StyledProperty<bool> IsDiffModeProperty =
        AvaloniaProperty.Register<SyntaxHighlightedTextBlock, bool>(nameof(IsDiffMode));

    public static readonly StyledProperty<bool> IsSyntaxHighlightingEnabledProperty =
        AvaloniaProperty.Register<SyntaxHighlightedTextBlock, bool>(nameof(IsSyntaxHighlightingEnabled), true);

    // Light Fluent palette (WCAG AA contrast >= 4.5:1 against #FFFFFF)
    private static readonly IBrush LightLineNum = new SolidColorBrush(Color.Parse("#636C76"));
    private static readonly IBrush LightKeyword = new SolidColorBrush(Color.Parse("#900708"));
    private static readonly IBrush LightJsonKey = new SolidColorBrush(Color.Parse("#23537A"));
    private static readonly IBrush LightString = new SolidColorBrush(Color.Parse("#1F6F43"));
    private static readonly IBrush LightNumber = new SolidColorBrush(Color.Parse("#9A4B00"));
    private static readonly IBrush LightComment = new SolidColorBrush(Color.Parse("#6E7781"));
    private static readonly IBrush LightFlag = new SolidColorBrush(Color.Parse("#6F42C1"));
    private static readonly IBrush LightUrl = new SolidColorBrush(Color.Parse("#0969DA"));
    private static readonly IBrush LightDiffAdd = new SolidColorBrush(Color.Parse("#1A7F37"));
    private static readonly IBrush LightDiffDel = new SolidColorBrush(Color.Parse("#CF222E"));
    private static readonly IBrush LightDiffHeader = new SolidColorBrush(Color.Parse("#23537A"));

    // Dark Mica palette (WCAG AA contrast >= 4.5:1 against #0C0F10)
    private static readonly IBrush DarkLineNum = new SolidColorBrush(Color.Parse("#7D8590"));
    private static readonly IBrush DarkKeyword = new SolidColorBrush(Color.Parse("#FF9E94"));
    private static readonly IBrush DarkJsonKey = new SolidColorBrush(Color.Parse("#8FC2F5"));
    private static readonly IBrush DarkString = new SolidColorBrush(Color.Parse("#7EE787"));
    private static readonly IBrush DarkNumber = new SolidColorBrush(Color.Parse("#F2CC60"));
    private static readonly IBrush DarkComment = new SolidColorBrush(Color.Parse("#8B949E"));
    private static readonly IBrush DarkFlag = new SolidColorBrush(Color.Parse("#D2A8FF"));
    private static readonly IBrush DarkUrl = new SolidColorBrush(Color.Parse("#58A6FF"));
    private static readonly IBrush DarkDiffAdd = new SolidColorBrush(Color.Parse("#7EE787"));
    private static readonly IBrush DarkDiffDel = new SolidColorBrush(Color.Parse("#FF7B72"));
    private static readonly IBrush DarkDiffHeader = new SolidColorBrush(Color.Parse("#79C0FF"));

    public string? CodeText
    {
        get => GetValue(CodeTextProperty);
        set => SetValue(CodeTextProperty, value);
    }

    public SemanticClipKind LanguageKind
    {
        get => GetValue(LanguageKindProperty);
        set => SetValue(LanguageKindProperty, value);
    }

    public bool IsDiffMode
    {
        get => GetValue(IsDiffModeProperty);
        set => SetValue(IsDiffModeProperty, value);
    }

    public bool IsSyntaxHighlightingEnabled
    {
        get => GetValue(IsSyntaxHighlightingEnabledProperty);
        set => SetValue(IsSyntaxHighlightingEnabledProperty, value);
    }

    static SyntaxHighlightedTextBlock()
    {
        CodeTextProperty.Changed.AddClassHandler<SyntaxHighlightedTextBlock>((c, _) => c.RebuildInlines());
        LanguageKindProperty.Changed.AddClassHandler<SyntaxHighlightedTextBlock>((c, _) => c.RebuildInlines());
        IsDiffModeProperty.Changed.AddClassHandler<SyntaxHighlightedTextBlock>((c, _) => c.RebuildInlines());
        IsSyntaxHighlightingEnabledProperty.Changed.AddClassHandler<SyntaxHighlightedTextBlock>((c, _) => c.RebuildInlines());
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnThemeVariantChanged;
        RebuildInlines();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeVariantChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnThemeVariantChanged(object? sender, EventArgs e) => RebuildInlines();

    private void RebuildInlines()
    {
        var inlines = Inlines;
        if (inlines is null)
        {
            return;
        }

        inlines.Clear();
        var text = CodeText;
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        if (!IsSyntaxHighlightingEnabled && !IsDiffMode)
        {
            inlines.Add(new Run(text));
            return;
        }

        var isDark = ActualThemeVariant == ThemeVariant.Dark;
        var tokens = SyntaxTokenizer.Tokenize(text, LanguageKind, IsDiffMode);
        foreach (var token in tokens)
        {
            var run = new Run(token.Text);
            var brush = ResolveBrush(token.Kind, isDark);
            if (brush is not null)
            {
                run.Foreground = brush;
            }

            if (token.Kind is SyntaxTokenKind.Keyword or SyntaxTokenKind.DiffHeader)
            {
                run.FontWeight = FontWeight.SemiBold;
            }

            inlines.Add(run);
        }
    }

    private static IBrush? ResolveBrush(SyntaxTokenKind kind, bool isDark) => kind switch
    {
        SyntaxTokenKind.LineNumber => isDark ? DarkLineNum : LightLineNum,
        SyntaxTokenKind.Keyword => isDark ? DarkKeyword : LightKeyword,
        SyntaxTokenKind.JsonKey => isDark ? DarkJsonKey : LightJsonKey,
        SyntaxTokenKind.String => isDark ? DarkString : LightString,
        SyntaxTokenKind.Number => isDark ? DarkNumber : LightNumber,
        SyntaxTokenKind.Comment => isDark ? DarkComment : LightComment,
        SyntaxTokenKind.Flag => isDark ? DarkFlag : LightFlag,
        SyntaxTokenKind.Url => isDark ? DarkUrl : LightUrl,
        SyntaxTokenKind.DiffAdded => isDark ? DarkDiffAdd : LightDiffAdd,
        SyntaxTokenKind.DiffRemoved => isDark ? DarkDiffDel : LightDiffDel,
        SyntaxTokenKind.DiffHeader => isDark ? DarkDiffHeader : LightDiffHeader,
        _ => null
    };
}
