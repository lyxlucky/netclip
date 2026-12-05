using System.Text;
using System.Text.RegularExpressions;
using NetClip.Core.Models;

namespace NetClip.Core.Services;

public readonly record struct HighlightSpan(int Start, int Length);

public static class SearchHighlightMatcher
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(150);

    public static bool TryValidateRegex(string? pattern, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return true;
        }

        try
        {
            _ = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
            return true;
        }
        catch (ArgumentException ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Converts a Ditto-style wildcard pattern (* and ?) into a SQLite LIKE pattern
    /// escaped with '\', wrapping in '%' unless the user already anchored with '*'.
    /// </summary>
    public static string WildcardToLikePattern(string wildcard)
    {
        var sb = new StringBuilder(wildcard.Length + 4);
        var hasLeadingStar = wildcard.StartsWith('*');
        var hasTrailingStar = wildcard.EndsWith('*');

        if (!hasLeadingStar)
        {
            sb.Append('%');
        }

        foreach (var ch in wildcard)
        {
            switch (ch)
            {
                case '\\':
                    sb.Append(@"\\");
                    break;
                case '%':
                    sb.Append(@"\%");
                    break;
                case '_':
                    sb.Append(@"\_");
                    break;
                case '*':
                    sb.Append('%');
                    break;
                case '?':
                    sb.Append('_');
                    break;
                default:
                    sb.Append(ch);
                    break;
            }
        }

        if (!hasTrailingStar)
        {
            sb.Append('%');
        }

        return sb.ToString();
    }

    public static IReadOnlyList<HighlightSpan> FindMatches(
        string? text,
        string? query,
        SearchMatchMode mode,
        int maxMatches = 64)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrWhiteSpace(query) || maxMatches <= 0)
        {
            return Array.Empty<HighlightSpan>();
        }

        var trimmed = query.Trim();
        if (mode == SearchMatchMode.Contains)
        {
            return FindSubstringMatches(text, trimmed, maxMatches);
        }

        var regexPattern = mode == SearchMatchMode.Wildcard
            ? WildcardToRegexPattern(trimmed)
            : trimmed;

        try
        {
            var regex = new Regex(regexPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
            var matches = regex.Matches(text);
            if (matches.Count == 0)
            {
                return Array.Empty<HighlightSpan>();
            }

            var spans = new List<HighlightSpan>(Math.Min(matches.Count, maxMatches));
            foreach (Match m in matches)
            {
                if (m.Length <= 0)
                {
                    continue;
                }

                spans.Add(new HighlightSpan(m.Index, m.Length));
                if (spans.Count >= maxMatches)
                {
                    break;
                }
            }

            return spans;
        }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
        {
            return Array.Empty<HighlightSpan>();
        }
    }

    private static IReadOnlyList<HighlightSpan> FindSubstringMatches(string text, string needle, int maxMatches)
    {
        var spans = new List<HighlightSpan>();
        var idx = 0;
        while (idx < text.Length && spans.Count < maxMatches)
        {
            var found = text.IndexOf(needle, idx, StringComparison.OrdinalIgnoreCase);
            if (found < 0)
            {
                break;
            }

            spans.Add(new HighlightSpan(found, needle.Length));
            idx = found + needle.Length;
        }

        return spans;
    }

    public static string WildcardToRegexPattern(string wildcard)
    {
        var sb = new StringBuilder(wildcard.Length * 2);
        var prevWasStar = false;
        foreach (var ch in wildcard)
        {
            switch (ch)
            {
                case '*':
                    if (!prevWasStar)
                    {
                        sb.Append(".*?");
                        prevWasStar = true;
                    }
                    break;
                case '?':
                    sb.Append('.');
                    prevWasStar = false;
                    break;
                default:
                    sb.Append(Regex.Escape(ch.ToString()));
                    prevWasStar = false;
                    break;
            }
        }

        return sb.ToString();
    }
}
