using NetClip.Core.Models;

namespace NetClip.Core.Services;

public sealed record ParsedSearchQuery(
    string? SearchText,
    SearchMatchMode MatchMode,
    ClipboardContentType? TypeFilter,
    IReadOnlyList<SemanticClipKind>? SemanticFilter,
    bool FromLanOnly);

/// <summary>
/// Parses developer power-search expressions matching Screen 01/02:
/// - <c>type:json</c>, <c>type:sql</c>, <c>type:code</c>, <c>type:png</c>, <c>type:image</c>, <c>type:file</c>, <c>type:lan</c>
/// - <c>/pattern/</c> inline regex literal
/// </summary>
public static class QueryPrefixParser
{
    public static ParsedSearchQuery Parse(string? rawInput, SearchMatchMode defaultMode)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return new ParsedSearchQuery(null, defaultMode, null, null, false);
        }

        var trimmed = rawInput.Trim();
        var mode = defaultMode;
        ClipboardContentType? typeFilter = null;
        IReadOnlyList<SemanticClipKind>? semanticFilter = null;
        var fromLan = false;

        // Inline /regex/ literal — avoid misclassifying Unix paths like "/usr/local/bin/" as regex
        if (trimmed.Length >= 3 && trimmed.StartsWith('/') && trimmed.EndsWith('/'))
        {
            var inner = trimmed[1..^1];
            if (!LooksLikeUnixPath(inner))
            {
                return new ParsedSearchQuery(inner, SearchMatchMode.Regex, null, null, false);
            }
        }

        var tokens = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var remaining = new List<string>(tokens.Length);

        foreach (var token in tokens)
        {
            if (token.StartsWith("type:", StringComparison.OrdinalIgnoreCase))
            {
                var kind = token[5..].Trim().ToLowerInvariant();
                switch (kind)
                {
                    case "json":
                        semanticFilter = new[] { SemanticClipKind.Json };
                        break;
                    case "sql":
                    case "code":
                    case "xaml":
                    case "cmd":
                    case "cli":
                        semanticFilter = new[] { SemanticClipKind.Code, SemanticClipKind.Json, SemanticClipKind.Cli };
                        break;
                    case "png":
                    case "img":
                    case "image":
                        typeFilter = ClipboardContentType.Image;
                        break;
                    case "file":
                    case "files":
                    case "hdrop":
                    case "path":
                        typeFilter = ClipboardContentType.Files;
                        break;
                    case "text":
                    case "txt":
                        typeFilter = ClipboardContentType.Text;
                        break;
                    case "lan":
                    case "sync":
                        fromLan = true;
                        break;
                    case "latex":
                    case "math":
                    case "formula":
                    case "tex":
                        semanticFilter = new[] { SemanticClipKind.Latex };
                        break;
                    case "url":
                    case "link":
                    case "web":
                        semanticFilter = new[] { SemanticClipKind.Link };
                        break;
                    default:
                        remaining.Add(token);
                        break;
                }
            }
            else
            {
                remaining.Add(token);
            }
        }

        var searchText = remaining.Count > 0 ? string.Join(' ', remaining) : null;
        return new ParsedSearchQuery(searchText, mode, typeFilter, semanticFilter, fromLan);
    }

    private static bool LooksLikeUnixPath(string inner)
    {
        if (!inner.Contains('/'))
        {
            return false;
        }

        // If it has multiple slash-separated path segments and zero regex metacharacters, treat as path
        foreach (var ch in inner)
        {
            if (ch is '^' or '$' or '\\' or '[' or ']' or '(' or ')' or '{' or '}' or '*' or '+' or '?' or '|')
            {
                return false;
            }
        }

        return true;
    }
}
