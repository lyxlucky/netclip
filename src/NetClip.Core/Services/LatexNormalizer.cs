using System.Text.RegularExpressions;

namespace NetClip.Core.Services;

/// <summary>
/// Idempotent LaTeX delimiter stripping, wrapping, and safe macro normalization
/// for CSharpMath rendering and Special Paste transformations.
/// </summary>
public static partial class LatexNormalizer
{
    private static readonly (Regex Pattern, string Replacement)[] SafeMacroReplacements =
    [
        (BmMacroRegex(), @"\boldsymbol"),
        (LeqSlantRegex(), @"\leq"),
        (GeqSlantRegex(), @"\geq"),
        (IffRegex(), @"\Longleftrightarrow"),
        (ImpliesRegex(), @"\Longrightarrow"),
        (ImpliedByRegex(), @"\Longleftarrow"),
        (DotsRegex(), @"\ldots"),
        (DcasesBeginRegex(), @"\begin{cases}"),
        (DcasesEndRegex(), @"\end{cases}"),
        (LabelTagRegex(), string.Empty),
        (NoNumberRegex(), string.Empty)
    ];

    /// <summary>
    /// Idempotently removes outer math delimiters ($$...$$, \[...\], \(...\), $...$)
    /// without altering inner TeX environments.
    /// </summary>
    public static string StripDelimiters(string? raw)
        => StripOuterDelimiters(raw, out _);

    public static string StripOuterDelimiters(string? raw, out bool isDisplayMode)
    {
        isDisplayMode = false;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var current = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        var strippedAny = true;
        var guard = 0;

        while (strippedAny && guard++ < 8 && current.Length >= 2)
        {
            strippedAny = false;

            if (current.Length >= 4 &&
                current.StartsWith("$$", StringComparison.Ordinal) &&
                current.EndsWith("$$", StringComparison.Ordinal) &&
                !IsEscapedAt(current, current.Length - 2))
            {
                current = current[2..^2].Trim();
                isDisplayMode = true;
                strippedAny = true;
                continue;
            }

            if (current.Length >= 4 &&
                current.StartsWith(@"\[", StringComparison.Ordinal) &&
                current.EndsWith(@"\]", StringComparison.Ordinal) &&
                !IsEscapedAt(current, current.Length - 2))
            {
                current = current[2..^2].Trim();
                isDisplayMode = true;
                strippedAny = true;
                continue;
            }

            if (current.Length >= 4 &&
                current.StartsWith(@"\(", StringComparison.Ordinal) &&
                current.EndsWith(@"\)", StringComparison.Ordinal) &&
                !IsEscapedAt(current, current.Length - 2))
            {
                current = current[2..^2].Trim();
                strippedAny = true;
                continue;
            }

            if (current.Length >= 2 &&
                current[0] == '$' &&
                current[^1] == '$' &&
                !current.StartsWith("$$", StringComparison.Ordinal) &&
                !IsEscapedAt(current, current.Length - 1))
            {
                // Make sure there isn't an unescaped interior closing $ splitting two separate inline formulas
                if (!HasUnescapedInteriorDollar(current))
                {
                    current = current[1..^1].Trim();
                    strippedAny = true;
                }
            }
        }

        return current;
    }

    /// <summary>
    /// Normalizes a formula for CSharpMath MathPainter rendering:
    /// strips outer delimiters, unwraps document-level environments (\begin{equation}),
    /// adapts align/split environments, and maps common macro aliases.
    /// </summary>
    public static string NormalizeForRender(string? raw, out bool isDisplayMode)
    {
        var body = StripOuterDelimiters(raw, out isDisplayMode);
        if (string.IsNullOrWhiteSpace(body))
        {
            return string.Empty;
        }

        // Unwrap document-level equation/gather/multline wrappers that CSharpMath MathPainter doesn't accept directly
        var envMatch = OuterEnvironmentRegex().Match(body);
        if (envMatch.Success)
        {
            var envName = envMatch.Groups["env"].Value;
            var inner = envMatch.Groups["body"].Value.Trim();
            isDisplayMode = true;

            body = envName switch
            {
                "equation" or "equation*" => inner,
                "align" or "align*" or "aligned" or "split" => $@"\begin{{matrix}}{ConvertAlignToMatrixBody(inner)}\end{{matrix}}",
                "gather" or "gather*" or "multline" or "multline*" => $@"\begin{{matrix}}{inner}\end{{matrix}}",
                _ => body
            };
        }

        foreach (var (pattern, replacement) in SafeMacroReplacements)
        {
            body = pattern.Replace(body, replacement);
        }

        return body.Trim();
    }

    /// <summary>
    /// Idempotently wraps a formula as single-line inline LaTeX ($...$).
    /// </summary>
    public static string WrapInline(string? raw)
    {
        var inner = StripOuterDelimiters(raw, out _);
        if (string.IsNullOrWhiteSpace(inner))
        {
            return string.Empty;
        }

        var singleLine = MultiWhitespaceLineBreakRegex().Replace(inner, " ").Trim();
        return $"${singleLine}$";
    }

    /// <summary>
    /// Idempotently wraps a formula as block display LaTeX ($$\n...\n$$).
    /// </summary>
    public static string WrapDisplay(string? raw)
    {
        var inner = StripOuterDelimiters(raw, out _);
        if (string.IsNullOrWhiteSpace(inner))
        {
            return string.Empty;
        }

        return $"$$\n{inner}\n$$";
    }

    private static string ConvertAlignToMatrixBody(string inner)
    {
        // Keep alignment separator '&' clean for CSharpMath matrix layout
        return inner;
    }

    private static bool IsEscapedAt(string text, int index)
    {
        var backslashes = 0;
        for (var i = index - 1; i >= 0 && text[i] == '\\'; i--)
        {
            backslashes++;
        }

        return (backslashes & 1) == 1;
    }

    private static bool HasUnescapedInteriorDollar(string text)
    {
        for (var i = 1; i < text.Length - 1; i++)
        {
            if (text[i] == '$' && !IsEscapedAt(text, i))
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"^\\begin\{(?<env>equation\*?|align\*?|aligned|gather\*?|multline\*?|split)\}(?<body>[\s\S]*?)\\end\{\k<env>\}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]
    private static partial Regex OuterEnvironmentRegex();

    [GeneratedRegex(@"\\bm(?![A-Za-z])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]
    private static partial Regex BmMacroRegex();

    [GeneratedRegex(@"\\leqslant(?![A-Za-z])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]
    private static partial Regex LeqSlantRegex();

    [GeneratedRegex(@"\\geqslant(?![A-Za-z])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]
    private static partial Regex GeqSlantRegex();

    [GeneratedRegex(@"\\iff(?![A-Za-z])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]
    private static partial Regex IffRegex();

    [GeneratedRegex(@"\\implies(?![A-Za-z])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]
    private static partial Regex ImpliesRegex();

    [GeneratedRegex(@"\\impliedby(?![A-Za-z])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]
    private static partial Regex ImpliedByRegex();

    [GeneratedRegex(@"\\dots(?![A-Za-z])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]
    private static partial Regex DotsRegex();

    [GeneratedRegex(@"\\begin\{dcases\}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]
    private static partial Regex DcasesBeginRegex();

    [GeneratedRegex(@"\\end\{dcases\}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]
    private static partial Regex DcasesEndRegex();

    [GeneratedRegex(@"\\(?:label|tag\*?)\{[^{}\r\n]{0,128}\}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]
    private static partial Regex LabelTagRegex();

    [GeneratedRegex(@"\\(?:nonumber|notag)(?![A-Za-z])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]
    private static partial Regex NoNumberRegex();

    [GeneratedRegex(@"[\r\n]+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]
    private static partial Regex MultiWhitespaceLineBreakRegex();
}
