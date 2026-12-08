using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.Utilities;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.App.Controls;

/// <summary>
/// High-performance, zero-InlineCollection syntax-highlighted SelectableTextBlock powered by
/// <see cref="SyntaxTokenizer.TokenizeSpans"/> and Avalonia's native <see cref="TextLayout"/>
/// <see cref="ValueSpan{TextRunProperties}"/> style overrides.
/// Eliminates O(N^2) <c>InlineCollection</c> allocation spikes on large code/JSON clips and
/// adapts automatically to Light Fluent and Dark Mica themes.
/// </summary>
public sealed class SyntaxHighlightedTextBlock : SelectableTextBlock
{
    private const int MaxHighlightedStyleSpans = 900;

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

    private string? _cachedSourceText;
    private SemanticClipKind _cachedKind;
    private bool _cachedDiffMode;
    private bool _cachedHighlightEnabled;
    private IReadOnlyList<SyntaxTokenSpan>? _cachedSpans;
    private bool _isTruncatedDisplay;

    private Size _lastMeasureConstraint = new(double.PositiveInfinity, double.PositiveInfinity);

    // Per-instance cached TextRunProperties table indexed by (int)SyntaxTokenKind
    private GenericTextRunProperties?[]? _propsCache;
    private FontFamily? _propsFontFamily;
    private double _propsFontSize;
    private FontStyle _propsFontStyle;
    private FontWeight _propsFontWeight;
    private FontStretch _propsFontStretch;
    private bool _propsIsDark;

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
        CodeTextProperty.Changed.AddClassHandler<SyntaxHighlightedTextBlock>((c, _) => c.OnCodeTextChanged());
        LanguageKindProperty.Changed.AddClassHandler<SyntaxHighlightedTextBlock>((c, _) => c.OnStyleInputsChanged());
        IsDiffModeProperty.Changed.AddClassHandler<SyntaxHighlightedTextBlock>((c, _) => c.OnStyleInputsChanged());
        IsSyntaxHighlightingEnabledProperty.Changed.AddClassHandler<SyntaxHighlightedTextBlock>((c, _) => c.OnStyleInputsChanged());
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnThemeVariantChanged;
        if (!string.IsNullOrEmpty(Text) && (IsSyntaxHighlightingEnabled || IsDiffMode))
        {
            InvalidateTextLayout();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeVariantChanged;
        base.OnDetachedFromVisualTree(e);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _lastMeasureConstraint = availableSize;
        return base.MeasureOverride(availableSize);
    }

    private void OnCodeTextChanged()
    {
        _cachedSpans = null;
        var raw = CodeText;
        if (string.IsNullOrEmpty(raw))
        {
            _isTruncatedDisplay = false;
            Text = string.Empty;
            return;
        }

        if ((IsSyntaxHighlightingEnabled || IsDiffMode) && raw.Length > SyntaxTokenizer.MaxHighlightChars)
        {
            _isTruncatedDisplay = true;
            Text = string.Concat(raw.AsSpan(0, SyntaxTokenizer.MaxHighlightChars), Loc.T(LKeys.Core_Syntax_TruncatedNotice));
            return;
        }

        _isTruncatedDisplay = false;
        Text = raw;
    }

    private void OnStyleInputsChanged()
    {
        _cachedSpans = null;
        var raw = CodeText;
        if (!string.IsNullOrEmpty(raw))
        {
            var shouldTruncate = (IsSyntaxHighlightingEnabled || IsDiffMode) && raw.Length > SyntaxTokenizer.MaxHighlightChars;
            if (shouldTruncate != _isTruncatedDisplay)
            {
                OnCodeTextChanged();
                return;
            }
        }

        InvalidateTextLayout();
    }

    private void OnThemeVariantChanged(object? sender, EventArgs e)
    {
        // Only invalidate layout when actually highlighting non-empty text;
        // tokens themselves stay cached so theme switching never re-tokenizes.
        if (!string.IsNullOrEmpty(Text) && (IsSyntaxHighlightingEnabled || IsDiffMode))
        {
            InvalidateTextLayout();
        }
    }

    internal IReadOnlyList<SyntaxTokenSpan> GetActiveTokenSpans()
    {
        var text = Text;
        if (string.IsNullOrEmpty(text) || (!IsSyntaxHighlightingEnabled && !IsDiffMode))
        {
            return Array.Empty<SyntaxTokenSpan>();
        }

        return EnsureTokenSpans(text);
    }

    protected override TextLayout CreateTextLayout(string? text)
    {
        if (string.IsNullOrEmpty(text) || (!IsSyntaxHighlightingEnabled && !IsDiffMode))
        {
            return base.CreateTextLayout(text);
        }

        var spans = EnsureTokenSpans(text);
        if (spans.Count == 0)
        {
            return base.CreateTextLayout(text);
        }

        var isDark = ActualThemeVariant == ThemeVariant.Dark;
        var propsTable = EnsureRunPropertiesTable(isDark);
        List<ValueSpan<TextRunProperties>>? overrides = null;

        for (var i = 0; i < spans.Count; i++)
        {
            var tok = spans[i];
            if (tok.Kind == SyntaxTokenKind.Plain || tok.Length <= 0)
            {
                continue;
            }

            var kindIdx = (int)tok.Kind;
            if ((uint)kindIdx >= (uint)propsTable.Length)
            {
                continue;
            }

            var props = propsTable[kindIdx];
            if (props is null)
            {
                continue;
            }

            overrides ??= new List<ValueSpan<TextRunProperties>>(Math.Min(spans.Count, MaxHighlightedStyleSpans));
            overrides.Add(new ValueSpan<TextRunProperties>(tok.Start, tok.Length, props));
            if (overrides.Count >= MaxHighlightedStyleSpans)
            {
                break;
            }
        }

        if (overrides is null || overrides.Count == 0)
        {
            return base.CreateTextLayout(text);
        }

        var padding = Padding;
        var maxWidth = TextWrapping == TextWrapping.NoWrap ||
                       double.IsInfinity(_lastMeasureConstraint.Width) ||
                       double.IsNaN(_lastMeasureConstraint.Width)
            ? double.PositiveInfinity
            : Math.Max(0.0, _lastMeasureConstraint.Width - padding.Left - padding.Right);
        var maxHeight = double.IsInfinity(_lastMeasureConstraint.Height) ||
                        double.IsNaN(_lastMeasureConstraint.Height)
            ? double.PositiveInfinity
            : Math.Max(0.0, _lastMeasureConstraint.Height - padding.Top - padding.Bottom);

        var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        return new TextLayout(
            text,
            typeface,
            FontSize,
            Foreground,
            TextAlignment,
            TextWrapping,
            textTrimming: TextTrimming,
            textDecorations: TextDecorations,
            flowDirection: FlowDirection,
            maxWidth: maxWidth,
            maxHeight: maxHeight,
            lineHeight: LineHeight,
            letterSpacing: LetterSpacing,
            maxLines: MaxLines,
            textStyleOverrides: overrides);
    }

    private IReadOnlyList<SyntaxTokenSpan> EnsureTokenSpans(string text)
    {
        var kind = LanguageKind;
        var isDiff = IsDiffMode;
        var enabled = IsSyntaxHighlightingEnabled;

        if (_cachedSpans is not null &&
            ReferenceEquals(_cachedSourceText, text) &&
            _cachedKind == kind &&
            _cachedDiffMode == isDiff &&
            _cachedHighlightEnabled == enabled)
        {
            return _cachedSpans;
        }

        IReadOnlyList<SyntaxTokenSpan> computed;
        if (_isTruncatedDisplay && text.Length > SyntaxTokenizer.MaxHighlightChars)
        {
            computed =
            [
                new SyntaxTokenSpan(SyntaxTokenKind.Plain, 0, SyntaxTokenizer.MaxHighlightChars),
                new SyntaxTokenSpan(SyntaxTokenKind.Comment, SyntaxTokenizer.MaxHighlightChars, text.Length - SyntaxTokenizer.MaxHighlightChars)
            ];
        }
        else
        {
            // Cap tokenization at MaxHighlightedStyleSpans * 2 (since ~half of tokens are Plain separators)
            computed = SyntaxTokenizer.TokenizeSpans(text, kind, isDiff, maxTokens: MaxHighlightedStyleSpans * 2);
        }

        _cachedSourceText = text;
        _cachedKind = kind;
        _cachedDiffMode = isDiff;
        _cachedHighlightEnabled = enabled;
        _cachedSpans = computed;
        return computed;
    }

    private GenericTextRunProperties?[] EnsureRunPropertiesTable(bool isDark)
    {
        var fontFamily = FontFamily;
        var fontSize = FontSize;
        var fontStyle = FontStyle;
        var fontWeight = FontWeight;
        var fontStretch = FontStretch;

        if (_propsCache is not null &&
            _propsIsDark == isDark &&
            Equals(_propsFontFamily, fontFamily) &&
            _propsFontSize.Equals(fontSize) &&
            _propsFontStyle == fontStyle &&
            _propsFontWeight == fontWeight &&
            _propsFontStretch == fontStretch)
        {
            return _propsCache;
        }

        var normalTypeface = new Typeface(fontFamily, fontStyle, fontWeight, fontStretch);
        var boldTypeface = new Typeface(fontFamily, fontStyle, FontWeight.SemiBold, fontStretch);
        var table = new GenericTextRunProperties?[12];

        for (var k = 1; k < table.Length; k++)
        {
            var tokenKind = (SyntaxTokenKind)k;
            var brush = ResolveBrush(tokenKind, isDark);
            if (brush is null)
            {
                continue;
            }

            var tf = tokenKind is SyntaxTokenKind.Keyword or SyntaxTokenKind.DiffHeader
                ? boldTypeface
                : normalTypeface;
            table[k] = new GenericTextRunProperties(tf, fontSize, TextDecorations, brush);
        }

        _propsCache = table;
        _propsFontFamily = fontFamily;
        _propsFontSize = fontSize;
        _propsFontStyle = fontStyle;
        _propsFontWeight = fontWeight;
        _propsFontStretch = fontStretch;
        _propsIsDark = isDark;
        return table;
    }

    internal static IBrush? ResolveBrush(SyntaxTokenKind kind, bool isDark) => kind switch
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
