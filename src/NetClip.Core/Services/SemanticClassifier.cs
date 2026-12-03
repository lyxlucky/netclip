using System.Text.Json;
using System.Text.RegularExpressions;
using NetClip.Core.Models;

namespace NetClip.Core.Services;

public static partial class SemanticClassifier
{
    public static SemanticClipKind Classify(ClipboardContentType contentType, string? textContent)
    {
        if (contentType == ClipboardContentType.Image) return SemanticClipKind.Image;
        if (contentType == ClipboardContentType.Files) return SemanticClipKind.Files;

        if (string.IsNullOrWhiteSpace(textContent))
        {
            return SemanticClipKind.Text;
        }

        var text = textContent.Trim();

        if (IsValidJson(text))
        {
            return SemanticClipKind.Json;
        }

        if (UrlRegex().IsMatch(text))
        {
            return SemanticClipKind.Link;
        }

        if (CliRegex().IsMatch(text))
        {
            return SemanticClipKind.Cli;
        }

        if (LooksLikeCode(text))
        {
            return SemanticClipKind.Code;
        }

        return SemanticClipKind.Text;
    }

    public static bool IsValidJson(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.Trim();
        if (!(trimmed.StartsWith('{') && trimmed.EndsWith('}')) &&
            !(trimmed.StartsWith('[') && trimmed.EndsWith(']')))
        {
            return false;
        }

        try
        {
            using var _ = JsonDocument.Parse(trimmed);
            return true;
        }
        catch (JsonException)
        {
            return false;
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
                    .Split(new[] { ',', ';', '/' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim());
                if (!allowed.Any(a => sourceApp.Contains(a, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
            }

            var matched = rule.ConditionType switch
            {
                AutoRuleConditionType.Json => semanticKind == SemanticClipKind.Json || IsValidJson(text),
                AutoRuleConditionType.UrlContains => !string.IsNullOrWhiteSpace(rule.Pattern) &&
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

        try
        {
            return Regex.IsMatch(input, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(80));
        }
        catch
        {
            return false;
        }
    }

    private static bool LooksLikeCode(string text)
    {
        if (CodeKeywordRegex().IsMatch(text))
        {
            return true;
        }

        return text.Contains('\n') &&
               (text.Contains("=>", StringComparison.Ordinal) ||
                text.Contains("();", StringComparison.Ordinal) ||
                text.Contains("</", StringComparison.Ordinal));
    }

    [GeneratedRegex(@"^https?://\S+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"^(docker|git|kubectl|npm|pnpm|yarn|dotnet|curl|python|pip|cargo|go|ssh|winget|choco|cd|ls|dir|az|aws|gh)\s+\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CliRegex();

    [GeneratedRegex(@"\b((public|private|internal|protected|export)\s+((sealed|abstract|partial|static|async|default)\s+)*(class|record|interface|struct|function|const|void|Task)|function\s+\w+|const\s+\w+\s*=|SELECT\s+.+\s+FROM|import\s+.+\s+from|def\s+\w+\(|namespace\s+[\w\.]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CodeKeywordRegex();
}
