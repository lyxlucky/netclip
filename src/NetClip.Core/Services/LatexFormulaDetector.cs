using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using NetClip.Core.Logging;
using NetClip.Core.Models;

namespace NetClip.Core.Services;

/// <summary>
/// Pure, zero-allocation-friendly O(N) LaTeX formula detector and segmenter with
/// strict anti-false-positive rules (currency, shell variables, Windows paths, regexes, code)
/// and safety guardrails (16 KB scan cap, 4 KB single formula cap, 32 brace depth cap, 24 formula cap).
/// </summary>
public static partial class LatexFormulaDetector
{
    public const int MaxLatexScanChars = 16 * 1024;
    public const int MaxSingleFormulaChars = 4096;
    public const int MaxBraceNestingDepth = 32;
    public const int MaxEmbeddedFormulas = 24;
    public const int MaxBareLatexChars = 2048;

    private static readonly HashSet<string> AllowedMathEnvironments = new(StringComparer.Ordinal)
    {
        "equation", "equation*",
        "align", "align*", "aligned",
        "gather", "gather*",
        "multline", "multline*",
        "cases", "dcases",
        "matrix", "pmatrix", "bmatrix", "Bmatrix", "vmatrix", "Vmatrix", "smallmatrix",
        "split", "array"
    };

    private static readonly HashSet<string> HighWeightCommands = new(StringComparer.Ordinal)
    {
        "frac", "dfrac", "tfrac", "cfrac", "sqrt",
        "sum", "prod", "coprod", "int", "iint", "iiint", "oint",
        "lim", "limsup", "liminf", "binom", "tbinom", "dbinom",
        "overline", "underline", "overbrace", "underbrace",
        "hat", "widehat", "tilde", "widetilde", "vec", "bar", "dot", "ddot",
        "mathbb", "mathcal", "mathbf", "mathrm", "mathsf", "mathfrak", "mathit", "boldsymbol", "bm",
        "text", "textbf", "textit", "textrm", "operatorname",
        "left", "right", "big", "Big", "bigg", "Bigg",
        "overset", "underset", "stackrel", "substack"
    };

    private static readonly HashSet<string> MediumWeightCommands = new(StringComparer.Ordinal)
    {
        // Greek lowercase & uppercase
        "alpha", "beta", "gamma", "delta", "epsilon", "varepsilon", "zeta", "eta", "theta", "vartheta",
        "iota", "kappa", "lambda", "mu", "nu", "xi", "pi", "varpi", "rho", "varrho",
        "sigma", "varsigma", "tau", "upsilon", "phi", "varphi", "chi", "psi", "omega",
        "Alpha", "Beta", "Gamma", "Delta", "Theta", "Lambda", "Xi", "Pi", "Sigma", "Upsilon", "Phi", "Psi", "Omega",
        // Standard operators & relations
        "partial", "nabla", "infty", "approx", "neq", "ne", "leq", "le", "leqslant", "geq", "ge", "geqslant",
        "equiv", "sim", "simeq", "cong", "propto", "ll", "gg", "prec", "succ",
        "cdot", "cdots", "ldots", "vdots", "ddots", "dots", "times", "div", "pm", "mp", "circ", "bullet", "oplus", "otimes",
        "to", "rightarrow", "leftarrow", "leftrightarrow", "Rightarrow", "Leftarrow", "Leftrightarrow",
        "longrightarrow", "longleftarrow", "Longrightarrow", "Longleftarrow", "Longleftrightarrow", "iff", "implies", "impliedby", "mapsto",
        "in", "notin", "ni", "subset", "subseteq", "supset", "supseteq", "cup", "cap", "bigcup", "bigcap", "setminus", "emptyset", "varnothing",
        "forall", "exists", "nexists", "neg", "lnot", "land", "lor", "wedge", "vee", "top", "bot", "vdash", "models",
        "sin", "cos", "tan", "cot", "sec", "csc", "arcsin", "arccos", "arctan", "sinh", "cosh", "tanh",
        "log", "ln", "lg", "exp", "det", "dim", "ker", "deg", "gcd", "max", "min", "sup", "inf", "arg", "Pr", "bmod", "pmod",
        "prime", "angle", "perp", "parallel", "triangle", "square", "ell", "hbar", "Re", "Im", "aleph"
    };

    public static bool IsStandaloneFormula(
        string? text,
        bool autoDetectBareLatex = true,
        ILogger? logger = null)
    {
        var result = Analyze(text, autoDetectBareLatex, logger);
        return result.IsStandalone;
    }

    public static bool ExceedsBraceNestingLimit(ReadOnlySpan<char> span, int maxDepth = MaxBraceNestingDepth)
    {
        var depth = 0;
        for (var i = 0; i < span.Length; i++)
        {
            var ch = span[i];
            if (ch == '\\' && i + 1 < span.Length)
            {
                i++; // skip escaped \{ or \}
                continue;
            }

            if (ch == '{')
            {
                depth++;
                if (depth > maxDepth)
                {
                    return true;
                }
            }
            else if (ch == '}' && depth > 0)
            {
                depth--;
            }
        }

        return false;
    }

    public static LatexDetectionResult Analyze(
        string? text,
        bool autoDetectBareLatex = true,
        ILogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return LatexDetectionResult.Empty;
        }

        var truncated = false;
        string? guardReason = null;
        string scanText;
        if (text.Length > MaxLatexScanChars)
        {
            scanText = text[..MaxLatexScanChars];
            truncated = true;
            guardReason = "length_limit";
            logger?.LatexDetectionGuardTriggered(guardReason, text.Length);
        }
        else
        {
            scanText = text;
        }

        var span = scanText.AsSpan();

        // Check global brace depth early on delimited or bare candidates to prevent catastrophic nesting
        if (ExceedsBraceNestingLimit(span, MaxBraceNestingDepth))
        {
            logger?.LatexDetectionGuardTriggered("brace_depth_exceeded", text.Length);
            return new LatexDetectionResult(
                LatexMatchKind.None,
                0,
                Array.Empty<LatexSegment>(),
                TruncatedByLimit: true,
                GuardReason: "brace_depth_exceeded");
        }

        // Phase A: Explicit delimiter linear scan
        var segments = new List<LatexSegment>();
        var formulaCount = 0;
        var plainStart = 0;
        var pos = 0;
        var scanState = new DelimiterScanState();

        while (pos < span.Length)
        {
            // Skip Markdown fenced code blocks (```...```) so code examples inside markdown are never treated as LaTeX
            if (pos + 2 < span.Length && span[pos] == '`' && span[pos + 1] == '`' && span[pos + 2] == '`')
            {
                var fenceEnd = FindClosingFence(span, pos + 3);
                pos = fenceEnd;
                continue;
            }

            // Skip Markdown inline code spans (`...`)
            if (span[pos] == '`' && !IsEscaped(span, pos))
            {
                var tickEnd = FindClosingInlineCode(span, pos + 1);
                if (tickEnd > pos)
                {
                    pos = tickEnd;
                    continue;
                }
            }

            if (TryMatchExplicitFormula(span, pos, ref scanState, out var endPos, out var isDisplay, out var rawFormula, out var innerFormula))
            {
                if (formulaCount >= MaxEmbeddedFormulas)
                {
                    truncated = true;
                    guardReason ??= "formula_count_limit";
                    logger?.LatexDetectionGuardTriggered("formula_count_limit", text.Length);
                    break;
                }

                if (innerFormula.Length > MaxSingleFormulaChars)
                {
                    truncated = true;
                    guardReason ??= "formula_too_long";
                    logger?.LatexDetectionGuardTriggered("formula_too_long", innerFormula.Length);
                    pos = endPos;
                    continue;
                }

                if (pos > plainStart)
                {
                    var plainRaw = scanText[plainStart..pos];
                    segments.Add(new LatexSegment(false, false, plainRaw, plainRaw, plainStart, pos - plainStart));
                }

                var normalized = LatexNormalizer.NormalizeForRender(rawFormula, out var normDisplay);
                segments.Add(new LatexSegment(
                    IsFormula: true,
                    IsDisplayMode: isDisplay || normDisplay,
                    RawText: rawFormula,
                    NormalizedFormula: normalized,
                    StartIndex: pos,
                    Length: endPos - pos));
                formulaCount++;
                pos = endPos;
                plainStart = pos;
                continue;
            }

            pos++;
        }

        if (formulaCount > 0)
        {
            if (plainStart < scanText.Length)
            {
                var tailRaw = scanText[plainStart..];
                segments.Add(new LatexSegment(false, false, tailRaw, tailRaw, plainStart, scanText.Length - plainStart));
            }

            // Determine whether the entire original input is standalone formula(s) with only whitespace around them
            var hasNonWhitespacePlain = truncated || segments.Any(s => !s.IsFormula && !string.IsNullOrWhiteSpace(s.RawText));
            var matchKind = hasNonWhitespacePlain
                ? LatexMatchKind.EmbeddedInText
                : LatexMatchKind.StandaloneDelimited;

            var confidence = matchKind == LatexMatchKind.StandaloneDelimited
                ? (segments.Any(s => s.IsFormula && s.IsDisplayMode) ? 100 : 95)
                : 85;

            var result = new LatexDetectionResult(matchKind, confidence, segments, truncated, guardReason);
            logger?.LatexFormulaDetected(matchKind.ToString(), formulaCount, confidence, text.Length, truncated);
            return result;
        }

        // If a single formula exceeded 4096 chars or length guard tripped without other formulas, do not classify as bare
        if (guardReason is not null)
        {
            return new LatexDetectionResult(LatexMatchKind.None, 0, Array.Empty<LatexSegment>(), truncated, guardReason);
        }

        // Phase B: Bare (undelimited) formula heuristic scoring
        if (autoDetectBareLatex)
        {
            var trimmed = scanText.Trim();
            if (trimmed.Length > 0 && trimmed.Length <= MaxBareLatexChars)
            {
                var bareScore = ScoreBareFormula(trimmed);
                if (bareScore >= 60)
                {
                    var trimmedStart = scanText.IndexOf(trimmed, StringComparison.Ordinal);
                    var normalized = LatexNormalizer.NormalizeForRender(trimmed, out var normDisplay);
                    var bareSegments = new[]
                    {
                        new LatexSegment(
                            IsFormula: true,
                            IsDisplayMode: normDisplay || trimmed.Contains('\n') || trimmed.Contains(@"\frac", StringComparison.Ordinal) || trimmed.Contains(@"\int", StringComparison.Ordinal) || trimmed.Contains(@"\sum", StringComparison.Ordinal),
                            RawText: trimmed,
                            NormalizedFormula: normalized,
                            StartIndex: Math.Max(0, trimmedStart),
                            Length: trimmed.Length)
                    };

                    var result = new LatexDetectionResult(
                        LatexMatchKind.StandaloneBare,
                        Math.Min(100, bareScore),
                        bareSegments,
                        TruncatedByLimit: false,
                        GuardReason: null);
                    logger?.LatexFormulaDetected(result.MatchKind.ToString(), 1, result.ConfidenceScore, text.Length, false);
                    return result;
                }
            }
        }

        return LatexDetectionResult.Empty;
    }

    private struct DelimiterScanState
    {
        public bool NoMoreDoubleDollar;
        public bool NoMoreCloseBracket;
        public bool NoMoreCloseParen;
        public HashSet<string>? UnclosedEnvironments;
    }

    private static bool TryMatchExplicitFormula(
        ReadOnlySpan<char> span,
        int pos,
        ref DelimiterScanState scanState,
        out int endPos,
        out bool isDisplayMode,
        out string rawFormula,
        out string innerFormula)
    {
        endPos = pos;
        isDisplayMode = false;
        rawFormula = string.Empty;
        innerFormula = string.Empty;

        var ch = span[pos];

        // 1. Block display $$ ... $$
        if (ch == '$' && pos + 1 < span.Length && span[pos + 1] == '$' && !IsEscaped(span, pos))
        {
            if (scanState.NoMoreDoubleDollar)
            {
                return false;
            }

            var search = pos + 2;
            while (search + 1 < span.Length)
            {
                if (span[search] == '$' && span[search + 1] == '$' && !IsEscaped(span, search))
                {
                    var innerSpan = span.Slice(pos + 2, search - (pos + 2)).Trim();
                    if (!innerSpan.IsEmpty)
                    {
                        endPos = search + 2;
                        isDisplayMode = true;
                        rawFormula = span.Slice(pos, endPos - pos).ToString();
                        innerFormula = innerSpan.ToString();
                        return true;
                    }

                    return false;
                }

                search++;
            }

            scanState.NoMoreDoubleDollar = true;
            return false;
        }

        // 2. Backslash-based delimiters: \[...\], \(...\), \begin{env}...\end{env}
        if (ch == '\\' && pos + 1 < span.Length && !IsEscaped(span, pos))
        {
            var next = span[pos + 1];

            // \[ ... \]
            if (next == '[')
            {
                if (scanState.NoMoreCloseBracket)
                {
                    return false;
                }

                var close = FindEscapedPair(span, pos + 2, '\\', ']');
                if (close < 0)
                {
                    scanState.NoMoreCloseBracket = true;
                    return false;
                }

                var innerSpan = span.Slice(pos + 2, close - (pos + 2)).Trim();
                if (!innerSpan.IsEmpty)
                {
                    endPos = close + 2;
                    isDisplayMode = true;
                    rawFormula = span.Slice(pos, endPos - pos).ToString();
                    innerFormula = innerSpan.ToString();
                    return true;
                }

                return false;
            }

            // \( ... \)
            if (next == '(')
            {
                if (scanState.NoMoreCloseParen)
                {
                    return false;
                }

                var close = FindEscapedPair(span, pos + 2, '\\', ')');
                if (close < 0)
                {
                    scanState.NoMoreCloseParen = true;
                    return false;
                }

                var innerSpan = span.Slice(pos + 2, close - (pos + 2)).Trim();
                if (!innerSpan.IsEmpty)
                {
                    endPos = close + 2;
                    isDisplayMode = false;
                    rawFormula = span.Slice(pos, endPos - pos).ToString();
                    innerFormula = innerSpan.ToString();
                    return true;
                }

                return false;
            }

            // \begin{env} ... \end{env}
            if (span[pos..].StartsWith(@"\begin{", StringComparison.Ordinal))
            {
                var nameStart = pos + 7;
                var nameEnd = span[nameStart..].IndexOf('}');
                if (nameEnd > 0 && nameEnd <= 24)
                {
                    var envName = span.Slice(nameStart, nameEnd).ToString();
                    if (AllowedMathEnvironments.Contains(envName) &&
                        (scanState.UnclosedEnvironments is null || !scanState.UnclosedEnvironments.Contains(envName)))
                    {
                        var beginToken = $@"\begin{{{envName}}}";
                        var endToken = $@"\end{{{envName}}}";
                        var closeIdx = FindMatchingEnvironmentEnd(span, nameStart + nameEnd + 1, beginToken, endToken);
                        if (closeIdx >= 0)
                        {
                            endPos = closeIdx + endToken.Length;
                            isDisplayMode = true;
                            rawFormula = span.Slice(pos, endPos - pos).ToString();
                            innerFormula = rawFormula;
                            return true;
                        }

                        scanState.UnclosedEnvironments ??= new HashSet<string>(StringComparer.Ordinal);
                        scanState.UnclosedEnvironments.Add(envName);
                    }
                }

                return false;
            }

            return false;
        }

        // 3. Inline $ ... $ (strict Pandoc / MathJax rules + shell/currency guards)
        if (ch == '$' && !IsEscaped(span, pos))
        {
            if (pos + 1 >= span.Length || span[pos + 1] == '$')
            {
                return false;
            }

            // Opening $ must NOT be immediately followed by whitespace
            if (char.IsWhiteSpace(span[pos + 1]))
            {
                return false;
            }

            // Opening $ preceded by ASCII letter/digit/underscore is likely identifier/code (e.g. foo$bar)
            if (pos > 0 && (char.IsAsciiLetterOrDigit(span[pos - 1]) || span[pos - 1] == '_'))
            {
                return false;
            }

            var search = pos + 1;
            while (search < span.Length)
            {
                // Inline $...$ cannot cross a blank line (\n\s*\n)
                if (span[search] == '\n')
                {
                    var look = search + 1;
                    while (look < span.Length && (span[look] == ' ' || span[look] == '\t' || span[look] == '\r'))
                    {
                        look++;
                    }

                    if (look < span.Length && span[look] == '\n')
                    {
                        return false;
                    }
                }

                if (span[search] == '$' && !IsEscaped(span, search))
                {
                    // Reject $$ as closing delimiter for single $
                    if (search + 1 < span.Length && span[search + 1] == '$')
                    {
                        return false;
                    }

                    // Character before closing $ must NOT be whitespace
                    if (search <= pos + 1 || char.IsWhiteSpace(span[search - 1]))
                    {
                        return false;
                    }

                    // Character right after closing $ must NOT be ASCII digit, ASCII letter, or '_'
                    // (blocks "$5 to $10", "$100 to $250.50", and "$env:PATH = \"$HOME\"")
                    if (search + 1 < span.Length)
                    {
                        var after = span[search + 1];
                        if (char.IsAsciiDigit(after) || char.IsAsciiLetter(after) || after == '_')
                        {
                            return false;
                        }
                    }

                    var innerSpan = span.Slice(pos + 1, search - (pos + 1));
                    if (!IsValidInlineDollarInner(innerSpan))
                    {
                        return false;
                    }

                    endPos = search + 1;
                    isDisplayMode = false;
                    rawFormula = span.Slice(pos, endPos - pos).ToString();
                    innerFormula = innerSpan.Trim().ToString();
                    return true;
                }

                search++;
            }
        }

        return false;
    }

    private static bool IsValidInlineDollarInner(ReadOnlySpan<char> inner)
    {
        if (inner.IsEmpty)
        {
            return false;
        }

        // Reject pure numbers / currency / commas / decimal points like "$1,200$" or "$50.00$"
        var hasNonNumericCurrency = false;
        var doubleQuoteCount = 0;
        for (var i = 0; i < inner.Length; i++)
        {
            var c = inner[i];
            if (c == '"')
            {
                doubleQuoteCount++;
            }

            if (!(char.IsAsciiDigit(c) || c is ',' or '.' or ' ' or '+' or '-' or '%' or '¥' or '€' or '£'))
            {
                hasNonNumericCurrency = true;
            }
        }

        if (!hasNonNumericCurrency)
        {
            return false;
        }

        // Reject unbalanced quotes (e.g. shell snippet `$env:PATH = "$`)
        if ((doubleQuoteCount & 1) == 1)
        {
            return false;
        }

        // Reject PowerShell/Bash variable prefixes like `$env:FOO` or `$PSScriptRoot`
        if (inner.StartsWith("env:", StringComparison.OrdinalIgnoreCase) ||
            inner.StartsWith("global:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    private static int ScoreBareFormula(string trimmed)
    {
        // --- Negative vetoes (any match => 0) ---
        if (SafeRegexIsMatch(WindowsPathRegex(), trimmed))
        {
            return 0;
        }

        if (trimmed.Contains("```", StringComparison.Ordinal))
        {
            return 0;
        }

        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        // JSON object/array check
        if (((trimmed.StartsWith('{') && trimmed.EndsWith('}')) ||
             (trimmed.StartsWith('[') && trimmed.EndsWith(']'))) &&
            trimmed.Contains("\":", StringComparison.Ordinal))
        {
            return 0;
        }

        // Strong code / SQL / XML / Shell signals
        if (SafeRegexIsMatch(CodeVetoRegex(), trimmed) ||
            trimmed.Contains("#!/", StringComparison.Ordinal) ||
            trimmed.Contains("</", StringComparison.Ordinal))
        {
            return 0;
        }

        // --- Positive command & structure scan ---
        var highMatched = new HashSet<string>(StringComparer.Ordinal);
        var medMatched = new HashSet<string>(StringComparer.Ordinal);
        var unknownOrEscapeCommands = 0;
        var hasBracedMacroArg = false;

        var span = trimmed.AsSpan();
        for (var i = 0; i < span.Length; i++)
        {
            if (span[i] == '\\' && i + 1 < span.Length)
            {
                // Skip escaped backslash \\ unless it's TeX line break followed by whitespace/newline
                if (span[i + 1] == '\\')
                {
                    i++;
                    continue;
                }

                if (char.IsAsciiLetter(span[i + 1]))
                {
                    var cmdStart = i + 1;
                    var cmdEnd = cmdStart;
                    while (cmdEnd < span.Length && char.IsAsciiLetter(span[cmdEnd]))
                    {
                        cmdEnd++;
                    }

                    var cmd = span.Slice(cmdStart, cmdEnd - cmdStart).ToString();
                    var afterCmd = cmdEnd;
                    while (afterCmd < span.Length && span[afterCmd] == ' ')
                    {
                        afterCmd++;
                    }

                    var followedByBrace = afterCmd < span.Length && span[afterCmd] == '{';

                    if (HighWeightCommands.Contains(cmd))
                    {
                        highMatched.Add(cmd);
                        if (followedByBrace)
                        {
                            hasBracedMacroArg = true;
                        }
                    }
                    else if (MediumWeightCommands.Contains(cmd))
                    {
                        medMatched.Add(cmd);
                        if (followedByBrace)
                        {
                            hasBracedMacroArg = true;
                        }
                    }
                    else
                    {
                        unknownOrEscapeCommands++;
                    }

                    i = cmdEnd - 1;
                }
            }
        }

        var totalMathCommands = highMatched.Count + medMatched.Count;
        if (totalMathCommands == 0)
        {
            // Zero math commands (e.g., regex ^\d{3}-\w+\s+\btest\b$ or plain prose)
            return 0;
        }

        // If dominated by non-math escapes (\d, \w, \s, \n, \t) and no high-weight math command, reject
        if (highMatched.Count == 0 && unknownOrEscapeCommands > totalMathCommands)
        {
            return 0;
        }

        var score = 0;
        score += Math.Min(80, highMatched.Count * 40);
        score += Math.Min(40, medMatched.Count * 20);

        var hasSubOrSup = HasMathSubOrSuperscript(span);
        var hasMathOp = HasMathOperator(span);

        if (hasSubOrSup)
        {
            score += 15;
        }

        if (hasBracedMacroArg && highMatched.Count > 0)
        {
            score += 20;
        }
        else if (hasMathOp && (totalMathCommands >= 2 || hasSubOrSup))
        {
            score += 20;
        }

        return score;
    }

    private static bool HasMathSubOrSuperscript(ReadOnlySpan<char> span)
    {
        for (var i = 1; i < span.Length - 1; i++)
        {
            var c = span[i];
            if ((c == '_' || c == '^') && !IsEscaped(span, i))
            {
                var next = span[i + 1];
                if (next == '{' || char.IsAsciiLetterOrDigit(next) || next == '\\')
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasMathOperator(ReadOnlySpan<char> span)
    {
        for (var i = 0; i < span.Length; i++)
        {
            if (span[i] is '=' or '+' or '-' or '<' or '>')
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsEscaped(ReadOnlySpan<char> span, int index)
    {
        var count = 0;
        for (var i = index - 1; i >= 0 && span[i] == '\\'; i--)
        {
            count++;
        }

        return (count & 1) == 1;
    }

    private static int FindEscapedPair(ReadOnlySpan<char> span, int start, char first, char second)
    {
        for (var i = start; i + 1 < span.Length; i++)
        {
            if (span[i] == first && span[i + 1] == second && !IsEscaped(span, i))
            {
                return i;
            }
        }

        return -1;
    }

    private static int FindMatchingEnvironmentEnd(ReadOnlySpan<char> span, int start, string beginToken, string endToken)
    {
        var depth = 1;
        var pos = start;
        var beginSpan = beginToken.AsSpan();
        var endSpan = endToken.AsSpan();

        while (pos < span.Length)
        {
            var nextEnd = span[pos..].IndexOf(endSpan, StringComparison.Ordinal);
            if (nextEnd < 0)
            {
                return -1;
            }

            var nextBegin = span[pos..].IndexOf(beginSpan, StringComparison.Ordinal);
            if (nextBegin >= 0 && nextBegin < nextEnd)
            {
                depth++;
                pos += nextBegin + beginSpan.Length;
            }
            else
            {
                depth--;
                if (depth == 0)
                {
                    return pos + nextEnd;
                }

                pos += nextEnd + endSpan.Length;
            }
        }

        return -1;
    }

    private static int FindClosingFence(ReadOnlySpan<char> span, int start)
    {
        var pos = start;
        while (pos + 2 < span.Length)
        {
            if (span[pos] == '`' && span[pos + 1] == '`' && span[pos + 2] == '`')
            {
                return pos + 3;
            }

            pos++;
        }

        return span.Length;
    }

    private static int FindClosingInlineCode(ReadOnlySpan<char> span, int start)
    {
        for (var i = start; i < span.Length; i++)
        {
            if (span[i] == '\n')
            {
                return -1;
            }

            if (span[i] == '`')
            {
                return i + 1;
            }
        }

        return -1;
    }

    private static bool SafeRegexIsMatch(Regex regex, string input)
    {
        try
        {
            return regex.IsMatch(input);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"(?:^|[\s""'(=])(?:[A-Za-z]:\\|\\\\[A-Za-z0-9._-]+\\)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]
    private static partial Regex WindowsPathRegex();

    [GeneratedRegex(@"\b(?:public\s+(?:sealed\s+|static\s+|abstract\s+|partial\s+)*(?:class|struct|record|interface|enum)|using\s+System|SELECT\s+[^\r\n]{1,120}\s+FROM|import\s+[^\r\n]{1,120}\s+from|function\s*\w*\s*\(|const\s+\w+\s*=)|<(?:div|span|Grid|Border|Window|StackPanel|TextBlock|UserControl)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]
    private static partial Regex CodeVetoRegex();
}
