using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NetClip.Core.Models;

namespace NetClip.Core.Services;

public static partial class SemanticClassifier
{
    private const int MaxJsonParseChars = 512 * 1024;
    private const int MaxHeuristicScanChars = 16 * 1024;
    private const int MaxStandaloneLatexCandidateChars = LatexFormulaDetector.MaxSingleFormulaChars + 64;
    private static readonly char[] SourceAppFilterSeparators = [',', ';', '/'];

    private static readonly Regex SafeCodeKeywordRegex = new(
        @"\b((public|private|internal|protected|export)\s+((sealed|abstract|partial|static|async|default)\s+)*(class|record|interface|struct|function|const|void|Task)|function\s+\w+|const\s+\w+\s*=|SELECT\s+[^\r\n]{1,200}\s+FROM|import\s+[^\r\n]{1,200}\s+from|def\s+\w+\(|namespace\s+[\w\.]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking | RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(100));

    public static SemanticClipKind Classify(
        ClipboardContentType contentType,
        string? textContent,
        bool autoDetectBareLatex = true)
    {
        if (contentType == ClipboardContentType.Image) return SemanticClipKind.Image;
        if (contentType == ClipboardContentType.Files) return SemanticClipKind.Files;

        if (string.IsNullOrWhiteSpace(textContent))
        {
            return SemanticClipKind.Text;
        }

        var trimmed = textContent.AsSpan().Trim();
        if (trimmed.IsEmpty)
        {
            return SemanticClipKind.Text;
        }

        if (IsValidJsonSpan(trimmed))
        {
            return SemanticClipKind.Json;
        }

        // Bound heuristic regex scanning on very large clips (e.g. multi-MB logs) without allocating substring copies
        var sample = trimmed.Length <= MaxHeuristicScanChars ? trimmed : trimmed[..MaxHeuristicScanChars];

        if (trimmed.Length <= 2048 && UrlRegex().IsMatch(sample))
        {
            return SemanticClipKind.Link;
        }

        if (CliRegex().IsMatch(sample))
        {
            return SemanticClipKind.Cli;
        }

        if (trimmed.Length <= MaxStandaloneLatexCandidateChars &&
            LatexFormulaDetector.IsStandaloneFormula(
                trimmed.Length == textContent.Length ? textContent : trimmed.ToString(),
                autoDetectBareLatex))
        {
            return SemanticClipKind.Latex;
        }

        if (LooksLikeCode(sample))
        {
            return SemanticClipKind.Code;
        }

        return SemanticClipKind.Text;
    }

    public static bool IsValidJson(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return IsValidJsonSpan(text.AsSpan().Trim());
    }

    private static bool IsValidJsonSpan(ReadOnlySpan<char> trimmed)
    {
        if (trimmed.IsEmpty || trimmed.Length > MaxJsonParseChars)
        {
            return false;
        }

        var first = trimmed[0];
        var last = trimmed[^1];
        if (!((first == '{' && last == '}') || (first == '[' && last == ']')))
        {
            return false;
        }

        // Validate complete JSON syntax with a streaming Utf8JsonReader over a pooled buffer
        // (avoids allocating a full JsonDocument DOM tree for every JSON clipboard entry).
        var maxBytes = Encoding.UTF8.GetMaxByteCount(trimmed.Length);
        var rented = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            var byteCount = Encoding.UTF8.GetBytes(trimmed, rented);
            var reader = new Utf8JsonReader(
                rented.AsSpan(0, byteCount),
                isFinalBlock: true,
                state: new JsonReaderState(new JsonReaderOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = 64
                }));

            if (!reader.Read())
            {
                return false;
            }

            if (!reader.TrySkip())
            {
                return false;
            }

            // Ensure no trailing non-whitespace tokens remain after the single root object/array
            if (reader.Read())
            {
                return false;
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public static long? MatchAutoRule(
        IReadOnlyList<AutoRule> rules,
        ClipboardPayload payload,
        SemanticClipKind semanticKind)
    {
        var text = payload.TextContent?.Trim() ?? string.Empty;
        var sourceApp = payload.SourceApp?.Trim() ?? string.Empty;

        foreach (var rule in rules.Where(r => r.IsEnabled).OrderBy(r => r.Priority).ThenBy(r => r.Id))
        {
            if (!string.IsNullOrWhiteSpace(rule.SourceAppFilter))
            {
                var allowed = rule.SourceAppFilter
                    .Split(SourceAppFilterSeparators, StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim());
                if (!allowed.Any(a => sourceApp.Contains(a, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
            }

            var matched = rule.ConditionType switch
            {
                // Avoid re-parsing large invalid JSON strings when Classify already determined SemanticClipKind
                AutoRuleConditionType.Json => semanticKind == SemanticClipKind.Json,
                AutoRuleConditionType.UrlContains => !string.IsNullOrWhiteSpace(rule.Pattern) &&
                    (semanticKind == SemanticClipKind.Link || ContainsHttpUrl(text)) &&
                    text.Contains(rule.Pattern, StringComparison.OrdinalIgnoreCase),
                AutoRuleConditionType.SourceApp => !string.IsNullOrWhiteSpace(rule.Pattern) &&
                    sourceApp.Contains(rule.Pattern, StringComparison.OrdinalIgnoreCase),
                AutoRuleConditionType.Regex => TryRegexMatch(text, rule.Pattern),
                _ => false
            };

            if (matched)
            {
                return rule.TargetGroupId;
            }
        }

        return null;
    }

    private static bool TryRegexMatch(string input, string pattern)
    {
        if (string.IsNullOrWhiteSpace(input) || string.IsNullOrWhiteSpace(pattern))
        {
            return false;
        }

        var sample = input.Length <= MaxHeuristicScanChars ? input : input[..MaxHeuristicScanChars];
        try
        {
            return Regex.IsMatch(sample, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(80));
        }
        catch (NotSupportedException)
        {
            try
            {
                return Regex.IsMatch(sample, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(80));
            }
            catch
            {
                return false;
            }
        }
        catch
        {
            return false;
        }
    }

    private static bool LooksLikeCode(ReadOnlySpan<char> text)
    {
        try
        {
            if (SafeCodeKeywordRegex.IsMatch(text))
            {
                return true;
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }

        return text.Contains('\n') &&
               (text.Contains("=>", StringComparison.Ordinal) ||
                text.Contains("();", StringComparison.Ordinal) ||
                text.Contains("</", StringComparison.Ordinal));
    }

    private static bool ContainsHttpUrl(string text)
        => !string.IsNullOrWhiteSpace(text) &&
           (text.Contains("http://", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("https://", StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"^https?://\S+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"^(docker|git|kubectl|npm|pnpm|yarn|dotnet|curl|python|pip|cargo|go|ssh|winget|choco|cd|ls|dir|az|aws|gh)\s+\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex CliRegex();
}
