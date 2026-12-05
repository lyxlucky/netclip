using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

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
    CurrentDateTime = 15
}

/// <summary>
/// Ditto-compatible dynamic Special Paste transformations.
/// Transforms text on the fly at paste time without mutating the stored clipboard entry.
/// </summary>
public static partial class SpecialPasteTransformer
{
    [GeneratedRegex(@"[\r\n]+", RegexOptions.CultureInvariant)]
    private static partial Regex LineBreakRegex();

    [GeneratedRegex(@"[^a-zA-Z0-9\p{L}]+", RegexOptions.CultureInvariant)]
    private static partial Regex WordSplitRegex();

    [GeneratedRegex(@"[^a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex SlugInvalidRegex();

    public static bool IsDynamicGenerator(SpecialPasteTransform transform)
        => transform is SpecialPasteTransform.NewGuid or SpecialPasteTransform.CurrentDateTime;

    public static string GetDisplayName(SpecialPasteTransform transform) => transform switch
    {
        SpecialPasteTransform.PlainText => "纯文本粘贴",
        SpecialPasteTransform.UpperCase => "UPPER CASE (全部大写)",
        SpecialPasteTransform.LowerCase => "lower case (全部小写)",
        SpecialPasteTransform.CapitalizeWords => "Capitalize Case (首字母大写)",
        SpecialPasteTransform.SentenceCase => "Sentence case (句首大写)",
        SpecialPasteTransform.InvertCase => "iNVERT cASE (反转大小写)",
        SpecialPasteTransform.CamelCase => "camelCase (驼峰命名)",
        SpecialPasteTransform.TrimWhitespace => "Trim (去除首尾空白)",
        SpecialPasteTransform.RemoveLineFeeds => "去除换行 (合并单行)",
        SpecialPasteTransform.AppendOneLineFeed => "粘贴并追加 1 个换行",
        SpecialPasteTransform.AppendTwoLineFeeds => "粘贴并追加 2 个换行",
        SpecialPasteTransform.PosixifyPaths => "Posixify 路径 (\\ → /)",
        SpecialPasteTransform.Slugify => "Slugify (url-slug)",
        SpecialPasteTransform.AsciiOnly => "ASCII Only (仅保留 ASCII)",
        SpecialPasteTransform.NewGuid => "粘贴新 GUID",
        SpecialPasteTransform.CurrentDateTime => "粘贴当前日期时间",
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
            _ => text
        };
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
        var normalized = input.Normalize(NormalizationForm.FormKD);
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
