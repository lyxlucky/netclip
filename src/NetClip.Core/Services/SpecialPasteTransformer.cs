using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using NetClip.Core.Localization;

namespace NetClip.Core.Services;

public enum SpecialPasteTransform
{
    PlainText = 0,
    UpperCase = 1,
    LowerCase = 2,
    CapitalizeWords = 3,
    SentenceCase = 4,
    InvertCase = 5,
    CamelCase = 6,
    TrimWhitespace = 7,
    RemoveLineFeeds = 8,
    AppendOneLineFeed = 9,
    AppendTwoLineFeeds = 10,
    PosixifyPaths = 11,
    Slugify = 12,
    AsciiOnly = 13,
    NewGuid = 14,
    CurrentDateTime = 15,
    FormatJsonOrSql = 16,
    RemoveEmptyLines = 17,
    Base64Toggle = 18,
    ExpandTemplate = 19,
    WrapLatexInline = 20,
    WrapLatexDisplay = 21,
    StripLatexDelimiters = 22,
    CleanUrlTrackingParams = 23
}

/// <summary>
/// Ditto-compatible dynamic Special Paste transformations.
/// Transforms text on the fly at paste time without mutating the stored clipboard entry.
/// </summary>
public static partial class SpecialPasteTransformer
{
    private static readonly System.Text.Json.JsonSerializerOptions IndentedRelaxedJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    [GeneratedRegex(@"[\r\n]+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LineBreakRegex();

    [GeneratedRegex(@"[^a-zA-Z0-9\p{L}]+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex WordSplitRegex();

    [GeneratedRegex(@"[^a-z0-9]+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SlugInvalidRegex();

    public static bool IsDynamicGenerator(SpecialPasteTransform transform)
        => transform is SpecialPasteTransform.NewGuid or SpecialPasteTransform.CurrentDateTime;

    public static string GetDisplayName(SpecialPasteTransform transform) => transform switch
    {
        SpecialPasteTransform.PlainText => Loc.T(LKeys.Core_SpecialPaste_PlainText),
        SpecialPasteTransform.UpperCase => Loc.T(LKeys.Core_SpecialPaste_UpperCase),
        SpecialPasteTransform.LowerCase => Loc.T(LKeys.Core_SpecialPaste_LowerCase),
        SpecialPasteTransform.CapitalizeWords => Loc.T(LKeys.Core_SpecialPaste_CapitalizeWords),
        SpecialPasteTransform.SentenceCase => Loc.T(LKeys.Core_SpecialPaste_SentenceCase),
        SpecialPasteTransform.InvertCase => Loc.T(LKeys.Core_SpecialPaste_InvertCase),
        SpecialPasteTransform.CamelCase => Loc.T(LKeys.Core_SpecialPaste_CamelCase),
        SpecialPasteTransform.TrimWhitespace => Loc.T(LKeys.Core_SpecialPaste_TrimWhitespace),
        SpecialPasteTransform.RemoveLineFeeds => Loc.T(LKeys.Core_SpecialPaste_RemoveLineFeeds),
        SpecialPasteTransform.AppendOneLineFeed => Loc.T(LKeys.Core_SpecialPaste_AppendOneLineFeed),
        SpecialPasteTransform.AppendTwoLineFeeds => Loc.T(LKeys.Core_SpecialPaste_AppendTwoLineFeeds),
        SpecialPasteTransform.PosixifyPaths => Loc.T(LKeys.Core_SpecialPaste_PosixifyPaths),
        SpecialPasteTransform.Slugify => Loc.T(LKeys.Core_SpecialPaste_Slugify),
        SpecialPasteTransform.AsciiOnly => Loc.T(LKeys.Core_SpecialPaste_AsciiOnly),
        SpecialPasteTransform.NewGuid => Loc.T(LKeys.Core_SpecialPaste_NewGuid),
        SpecialPasteTransform.CurrentDateTime => Loc.T(LKeys.Core_SpecialPaste_CurrentDateTime),
        SpecialPasteTransform.FormatJsonOrSql => Loc.T(LKeys.Core_SpecialPaste_FormatJsonOrSql),
        SpecialPasteTransform.RemoveEmptyLines => Loc.T(LKeys.Core_SpecialPaste_RemoveEmptyLines),
        SpecialPasteTransform.Base64Toggle => Loc.T(LKeys.Core_SpecialPaste_Base64Toggle),
        SpecialPasteTransform.ExpandTemplate => Loc.T(LKeys.Core_SpecialPaste_ExpandTemplate),
        SpecialPasteTransform.WrapLatexInline => Loc.T(LKeys.Core_SpecialPaste_WrapLatexInline),
        SpecialPasteTransform.WrapLatexDisplay => Loc.T(LKeys.Core_SpecialPaste_WrapLatexDisplay),
        SpecialPasteTransform.StripLatexDelimiters => Loc.T(LKeys.Core_SpecialPaste_StripLatexDelimiters),
        SpecialPasteTransform.CleanUrlTrackingParams => Loc.T(LKeys.Core_SpecialPaste_CleanUrlTrackingParams),
        _ => transform.ToString()
    };

    public static string Transform(
        string? sourceText,
        SpecialPasteTransform transform,
        TimeProvider? timeProvider = null,
        Func<Guid>? guidFactory = null)
    {
        if (transform == SpecialPasteTransform.NewGuid)
        {
            return (guidFactory?.Invoke() ?? Guid.NewGuid()).ToString("D");
        }

        if (transform == SpecialPasteTransform.CurrentDateTime)
        {
            var now = (timeProvider ?? TimeProvider.System).GetLocalNow();
            return now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        var text = sourceText ?? string.Empty;
        return transform switch
        {
            SpecialPasteTransform.PlainText => text,
            SpecialPasteTransform.UpperCase => text.ToUpperInvariant(),
            SpecialPasteTransform.LowerCase => text.ToLowerInvariant(),
            SpecialPasteTransform.CapitalizeWords => ToCapitalizeWords(text),
            SpecialPasteTransform.SentenceCase => ToSentenceCase(text),
            SpecialPasteTransform.InvertCase => ToInvertCase(text),
            SpecialPasteTransform.CamelCase => ToCamelCase(text),
            SpecialPasteTransform.TrimWhitespace => text.Trim(),
            SpecialPasteTransform.RemoveLineFeeds => LineBreakRegex().Replace(text, " ").Trim(),
            SpecialPasteTransform.AppendOneLineFeed => text + Environment.NewLine,
            SpecialPasteTransform.AppendTwoLineFeeds => text + Environment.NewLine + Environment.NewLine,
            SpecialPasteTransform.PosixifyPaths => text.Replace('\\', '/'),
            SpecialPasteTransform.Slugify => ToSlug(text),
            SpecialPasteTransform.AsciiOnly => ToAsciiOnly(text),
            SpecialPasteTransform.FormatJsonOrSql => FormatJsonOrSql(text),
            SpecialPasteTransform.RemoveEmptyLines => RemoveEmptyLines(text),
            SpecialPasteTransform.Base64Toggle => ToggleBase64(text),
            SpecialPasteTransform.ExpandTemplate => TemplateExpander.Expand(text, timeProvider: timeProvider, guidFactory: guidFactory),
            SpecialPasteTransform.WrapLatexInline => LatexNormalizer.WrapInline(text),
            SpecialPasteTransform.WrapLatexDisplay => LatexNormalizer.WrapDisplay(text),
            SpecialPasteTransform.StripLatexDelimiters => LatexNormalizer.StripDelimiters(text),
            SpecialPasteTransform.CleanUrlTrackingParams => UrlCanonicalizer.StripTrackingParameters(text),
            _ => text
        };
    }

    public static string FormatJsonOrSql(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return input;
        var trimmed = input.Trim();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(trimmed);
                return System.Text.Json.JsonSerializer.Serialize(
                    doc.RootElement,
                    IndentedRelaxedJsonOptions);
            }
            catch
            {
                // Fall through to SQL formatting
            }
        }

        return FormatSql(trimmed);
    }

    private static readonly Regex SqlWhitespaceRegex = new(@"\s+", RegexOptions.Compiled, TimeSpan.FromMilliseconds(250));
    private static readonly Regex SqlClauseBreakRegex = new(
        @"\b(LEFT\s+OUTER\s+JOIN|RIGHT\s+OUTER\s+JOIN|FULL\s+OUTER\s+JOIN|INNER\s+JOIN|LEFT\s+JOIN|RIGHT\s+JOIN|FULL\s+JOIN|CROSS\s+JOIN|GROUP\s+BY|ORDER\s+BY|UNION\s+ALL|INSERT\s+INTO|DELETE\s+FROM|SELECT|FROM|WHERE|JOIN|HAVING|LIMIT|OFFSET|UNION|VALUES|UPDATE|SET)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(250));
    private static readonly Regex SqlLogicBreakRegex = new(
        @"\b(AND|OR)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(250));
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static string FormatSql(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return input;
        try
        {
            var normalized = SqlWhitespaceRegex.Replace(input.Trim(), " ");
            normalized = SqlClauseBreakRegex.Replace(normalized, m =>
                "\n" + SqlWhitespaceRegex.Replace(m.Value.ToUpperInvariant(), " "));
            normalized = SqlLogicBreakRegex.Replace(normalized, m => "\n  " + m.Value.ToUpperInvariant());
            return normalized.Trim();
        }
        catch (RegexMatchTimeoutException)
        {
            return input.Trim();
        }
    }

    public static string RemoveEmptyLines(string input)
    {
        if (string.IsNullOrEmpty(input)) return input;
        var lines = input.Replace("\r\n", "\n").Split('\n')
            .Where(line => !string.IsNullOrWhiteSpace(line));
        return string.Join(Environment.NewLine, lines);
    }

    public static string ToggleBase64(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return input;
        var trimmed = input.Trim();

        // Guard against misclassifying ordinary 4n-char English words ("test", "code", "data", "user") as Base64
        var looksLikeBase64 =
            trimmed.Length >= 4 &&
            trimmed.Length % 4 == 0 &&
            IsValidBase64Charset(trimmed) &&
            (trimmed.EndsWith('=') ||
             (trimmed.Length >= 8 && HasBase64CharDiversity(trimmed)));

        if (looksLikeBase64)
        {
            try
            {
                var decodedBytes = Convert.FromBase64String(trimmed);
                var decoded = StrictUtf8.GetString(decodedBytes);
                if (IsPrintableDecodedText(decoded) &&
                    string.Equals(Convert.ToBase64String(decodedBytes), trimmed, StringComparison.Ordinal))
                {
                    return decoded;
                }
            }
            catch
            {
                // Encode instead
            }
        }

        return Convert.ToBase64String(Encoding.UTF8.GetBytes(input));
    }

    private static bool IsValidBase64Charset(string value)
    {
        var padStart = value.Length;
        while (padStart > 0 && value[padStart - 1] == '=')
        {
            padStart--;
        }

        if (value.Length - padStart > 2)
        {
            return false;
        }

        for (var i = 0; i < padStart; i++)
        {
            var ch = value[i];
            if (!((ch is >= 'A' and <= 'Z') ||
                  (ch is >= 'a' and <= 'z') ||
                  (ch is >= '0' and <= '9') ||
                  ch is '+' or '/'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasBase64CharDiversity(string value)
    {
        var hasUpper = false;
        var hasLower = false;
        var hasDigitOrSymbol = false;
        foreach (var ch in value)
        {
            if (ch is >= 'A' and <= 'Z') hasUpper = true;
            else if (ch is >= 'a' and <= 'z') hasLower = true;
            else if (ch is (>= '0' and <= '9') or '+' or '/') hasDigitOrSymbol = true;
        }

        return (hasUpper && hasLower) || (hasDigitOrSymbol && (hasUpper || hasLower));
    }

    private static bool IsPrintableDecodedText(string decoded)
    {
        if (string.IsNullOrEmpty(decoded)) return false;
        foreach (var ch in decoded)
        {
            if (ch == '\0') return false;
            if (char.IsControl(ch) && ch is not ('\r' or '\n' or '\t'))
            {
                return false;
            }
        }

        return true;
    }

    private static string ToCapitalizeWords(string input)
    {
        if (string.IsNullOrEmpty(input)) return input;
        var sb = new StringBuilder(input.Length);
        var startOfWord = true;
        foreach (var ch in input)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(startOfWord ? char.ToUpperInvariant(ch) : char.ToLowerInvariant(ch));
                startOfWord = false;
            }
            else
            {
                sb.Append(ch);
                startOfWord = true;
            }
        }

        return sb.ToString();
    }

    private static string ToSentenceCase(string input)
    {
        if (string.IsNullOrEmpty(input)) return input;
        var sb = new StringBuilder(input.Length);
        var capitalizeNext = true;
        foreach (var ch in input)
        {
            if (capitalizeNext && char.IsLetter(ch))
            {
                sb.Append(char.ToUpperInvariant(ch));
                capitalizeNext = false;
            }
            else
            {
                sb.Append(char.ToLowerInvariant(ch));
                if (ch is '.' or '!' or '?' or '\n' or '。' or '！' or '？')
                {
                    capitalizeNext = true;
                }
            }
        }

        return sb.ToString();
    }

    private static string ToInvertCase(string input)
    {
        if (string.IsNullOrEmpty(input)) return input;
        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            if (char.IsUpper(ch)) sb.Append(char.ToLowerInvariant(ch));
            else if (char.IsLower(ch)) sb.Append(char.ToUpperInvariant(ch));
            else sb.Append(ch);
        }

        return sb.ToString();
    }

    private static string ToCamelCase(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        var words = WordSplitRegex().Split(input.Trim())
            .Where(w => !string.IsNullOrEmpty(w))
            .ToArray();
        if (words.Length == 0) return string.Empty;

        var sb = new StringBuilder(input.Length);
        for (var i = 0; i < words.Length; i++)
        {
            var word = words[i];
            if (i == 0)
            {
                sb.Append(word.ToLowerInvariant());
            }
            else
            {
                sb.Append(char.ToUpperInvariant(word[0]));
                if (word.Length > 1)
                {
                    sb.Append(word[1..].ToLowerInvariant());
                }
            }
        }

        return sb.ToString();
    }

    private static string ToSlug(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        string normalized;
        try
        {
            normalized = input.Normalize(NormalizationForm.FormKD);
        }
        catch (ArgumentException)
        {
            // Input contains unpaired UTF-16 surrogates; strip invalid surrogates and retry safely
            var sanitized = new StringBuilder(input.Length);
            for (var i = 0; i < input.Length; i++)
            {
                var c = input[i];
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 < input.Length && char.IsLowSurrogate(input[i + 1]))
                    {
                        sanitized.Append(c);
                        sanitized.Append(input[++i]);
                    }
                }
                else if (!char.IsLowSurrogate(c))
                {
                    sanitized.Append(c);
                }
            }

            normalized = sanitized.ToString().Normalize(NormalizationForm.FormKD);
        }

        var asciiBuilder = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                asciiBuilder.Append(char.ToLowerInvariant(ch));
            }
        }

        var slug = SlugInvalidRegex().Replace(asciiBuilder.ToString(), "-").Trim('-');
        return slug;
    }

    private static string ToAsciiOnly(string input)
    {
        if (string.IsNullOrEmpty(input)) return input;
        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            if (ch <= 0x7F)
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }
}
