using System.Text.RegularExpressions;
using NetClip.Core.Models;

namespace NetClip.Core.Services;

/// <summary>
/// Safely extracts up to N deduplicated HTTP(S) URLs from arbitrary text
/// within a bounded 16 KB scan window without backtracking risk.
/// </summary>
public static partial class UrlExtractionHelper
{
    public const int MaxScanChars = 16 * 1024;
    public const int DefaultMaxUrls = 3;

    public static IReadOnlyList<ParsedUrlDetails> ExtractUrls(string? text, int maxUrls = DefaultMaxUrls)
    {
        if (string.IsNullOrWhiteSpace(text) || maxUrls <= 0)
        {
            return Array.Empty<ParsedUrlDetails>();
        }

        var scanLen = Math.Min(text.Length, MaxScanChars);
        if (text.AsSpan(0, scanLen).IndexOf("http", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return Array.Empty<ParsedUrlDetails>();
        }

        var sample = text.Length <= MaxScanChars ? text : text[..MaxScanChars];
        var results = new List<ParsedUrlDetails>(Math.Min(maxUrls, 8));
        var seenHashes = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            foreach (Match match in UrlCandidateRegex().Matches(sample))
            {
                if (results.Count >= maxUrls)
                {
                    break;
                }

                var candidate = TrimTrailingPunctuation(match.Value);
                if (UrlCanonicalizer.TryParse(candidate, out var details) &&
                    details is not null &&
                    seenHashes.Add(details.UrlHash))
                {
                    results.Add(details);
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }

        return results;
    }

    private static string TrimTrailingPunctuation(string candidate)
    {
        var end = candidate.Length;
        while (end > 0)
        {
            var ch = candidate[end - 1];
            if (ch is '.' or ',' or ';' or ':' or '!' or '?' or '\'' or '"' or '>' or ']' or '。' or '，' or '；' or '！' or '？' or '）' or '】' or '》')
            {
                end--;
                continue;
            }

            if (ch == ')')
            {
                // Preserve balanced parentheses inside Wikipedia-style URLs like https://en.wikipedia.org/wiki/Foo_(bar)
                var slice = candidate.AsSpan(0, end);
                var openCount = 0;
                var closeCount = 0;
                for (var i = 0; i < slice.Length; i++)
                {
                    if (slice[i] == '(') openCount++;
                    else if (slice[i] == ')') closeCount++;
                }

                if (closeCount > openCount)
                {
                    end--;
                    continue;
                }
            }

            break;
        }

        return candidate[..end];
    }

    [GeneratedRegex(@"https?://[^\s<>""'{}|\\^`]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]
    private static partial Regex UrlCandidateRegex();
}
