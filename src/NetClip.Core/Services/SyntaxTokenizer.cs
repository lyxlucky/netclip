using NetClip.Core.Models;

namespace NetClip.Core.Services;

public enum SyntaxTokenKind
{
    Plain = 0,
    LineNumber = 1,
    Keyword = 2,
    JsonKey = 3,
    String = 4,
    Number = 5,
    Comment = 6,
    Flag = 7,
    DiffAdded = 8,
    DiffRemoved = 9,
    DiffHeader = 10,
    Url = 11
}

public readonly record struct SyntaxToken(SyntaxTokenKind Kind, string Text);

/// <summary>
/// Fast, zero-dependency, bounded syntax tokenizer for JSON, SQL, Code, CLI, URLs, and Unified Diffs.
/// </summary>
public static class SyntaxTokenizer
{
    public const int MaxHighlightChars = 48 * 1024;
    private const int MaxTokens = 5000;

    private static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        // SQL
        "SELECT", "FROM", "WHERE", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "OUTER", "CROSS",
        "ON", "GROUP", "ORDER", "BY", "HAVING", "LIMIT", "OFFSET", "UNION", "ALL", "INSERT",
        "INTO", "VALUES", "UPDATE", "SET", "DELETE", "CREATE", "TABLE", "INDEX", "DROP", "ALTER",
        "AND", "OR", "NOT", "IN", "IS", "NULL", "AS", "DISTINCT", "CASE", "WHEN", "THEN", "ELSE", "END",
        // C# / JS / TS / Python / Rust / Go
        "public", "private", "protected", "internal", "static", "readonly", "sealed", "abstract",
        "partial", "async", "await", "class", "struct", "record", "interface", "enum", "namespace",
        "using", "return", "void", "var", "const", "let", "function", "export", "import", "default",
        "if", "elif", "for", "foreach", "while", "switch", "try", "catch", "finally", "throw", "new",
        "true", "false", "null", "undefined", "None", "True", "False", "def", "fn", "pub", "match",
        "package", "func", "type", "defer", "go", "bool", "int", "long", "string", "double", "Task"
    };

    public static IReadOnlyList<SyntaxToken> Tokenize(
        string? text,
        SemanticClipKind kind,
        bool isDiffMode = false)
    {
        if (string.IsNullOrEmpty(text))
        {
            return Array.Empty<SyntaxToken>();
        }

        if (text.Length > MaxHighlightChars)
        {
            return
            [
                new SyntaxToken(SyntaxTokenKind.Plain, text[..MaxHighlightChars]),
                new SyntaxToken(SyntaxTokenKind.Comment, "\n... [文本超过 48 KB，已暂停后续语法着色以保障流畅]")
            ];
        }

        var tokens = new List<SyntaxToken>(Math.Min(text.Length / 6 + 16, MaxTokens));
        var span = text.AsSpan();
        var pos = 0;

        while (pos < span.Length && tokens.Count < MaxTokens - 1)
        {
            var lineEnd = pos;
            while (lineEnd < span.Length && span[lineEnd] != '\n')
            {
                lineEnd++;
            }

            var hasNewline = lineEnd < span.Length && span[lineEnd] == '\n';
            var rawLineLen = lineEnd - pos;
            var hasCr = rawLineLen > 0 && span[lineEnd - 1] == '\r';
            var contentLen = hasCr ? rawLineLen - 1 : rawLineLen;
            var lineSpan = span.Slice(pos, contentLen);

            if (isDiffMode)
            {
                TokenizeDiffLine(lineSpan, tokens);
            }
            else
            {
                TokenizeLine(lineSpan, kind, tokens);
            }

            if (hasCr || hasNewline)
            {
                var nl = hasCr && hasNewline ? "\r\n" : (hasNewline ? "\n" : "\r");
                AppendToken(tokens, SyntaxTokenKind.Plain, nl);
            }

            pos = hasNewline ? lineEnd + 1 : span.Length;
        }

        if (pos < span.Length)
        {
            AppendToken(tokens, SyntaxTokenKind.Plain, span[pos..].ToString());
        }

        return tokens;
    }

    private static void TokenizeDiffLine(ReadOnlySpan<char> line, List<SyntaxToken> tokens)
    {
        if (line.StartsWith("@@") || line.StartsWith("---") || line.StartsWith("+++"))
        {
            AppendToken(tokens, SyntaxTokenKind.DiffHeader, line.ToString());
        }
        else if (line.StartsWith("+"))
        {
            AppendToken(tokens, SyntaxTokenKind.DiffAdded, line.ToString());
        }
        else if (line.StartsWith("-"))
        {
            AppendToken(tokens, SyntaxTokenKind.DiffRemoved, line.ToString());
        }
        else
        {
            AppendToken(tokens, SyntaxTokenKind.Plain, line.ToString());
        }
    }

    private static void TokenizeLine(ReadOnlySpan<char> line, SemanticClipKind kind, List<SyntaxToken> tokens)
    {
        var i = 0;

        // Detect optional numbered-code gutter prefix e.g. " 1  " or " 12  "
        if (TryConsumeLineNumberPrefix(line, out var prefixLen))
        {
            AppendToken(tokens, SyntaxTokenKind.LineNumber, line[..prefixLen].ToString());
            i = prefixLen;
        }

        var content = line[i..];
        if (content.IsEmpty)
        {
            return;
        }

        if (kind == SemanticClipKind.Link)
        {
            AppendToken(tokens, SyntaxTokenKind.Url, content.ToString());
            return;
        }

        if (kind == SemanticClipKind.Json)
        {
            TokenizeJsonLine(content, tokens);
            return;
        }

        if (kind == SemanticClipKind.Cli)
        {
            TokenizeCliLine(content, tokens);
            return;
        }

        if (kind == SemanticClipKind.Code)
        {
            TokenizeCodeLine(content, tokens);
            return;
        }

        if (kind == SemanticClipKind.Latex)
        {
            TokenizeLatexLine(content, tokens);
            return;
        }

        // Plain text: highlight embedded http(s):// URLs cleanly
        TokenizePlainWithUrls(content, tokens);
    }

    private static bool TryConsumeLineNumberPrefix(ReadOnlySpan<char> line, out int prefixLen)
    {
        prefixLen = 0;
        var idx = 0;
        while (idx < line.Length && line[idx] == ' ') idx++;
        var digitsStart = idx;
        while (idx < line.Length && char.IsAsciiDigit(line[idx])) idx++;
        if (idx > digitsStart && idx + 1 < line.Length && line[idx] == ' ' && line[idx + 1] == ' ')
        {
            prefixLen = idx + 2;
            return true;
        }

        return false;
    }

    private static void TokenizeJsonLine(ReadOnlySpan<char> line, List<SyntaxToken> tokens)
    {
        var i = 0;
        while (i < line.Length && tokens.Count < MaxTokens - 1)
        {
            var ch = line[i];
            if (ch == '"')
            {
                var end = ScanQuoted(line, i, '"');
                var nextNonSpace = end;
                while (nextNonSpace < line.Length && line[nextNonSpace] == ' ') nextNonSpace++;
                var isKey = nextNonSpace < line.Length && line[nextNonSpace] == ':';
                AppendToken(tokens, isKey ? SyntaxTokenKind.JsonKey : SyntaxTokenKind.String, line[i..end].ToString());
                i = end;
                continue;
            }

            if (ch is '-' or (>= '0' and <= '9'))
            {
                var start = i;
                if (ch == '-') i++;
                var hasDigit = false;
                while (i < line.Length && (char.IsAsciiDigit(line[i]) || line[i] is '.' or 'e' or 'E' or '+' or '-'))
                {
                    if (char.IsAsciiDigit(line[i])) hasDigit = true;
                    i++;
                }

                if (hasDigit)
                {
                    AppendToken(tokens, SyntaxTokenKind.Number, line[start..i].ToString());
                    continue;
                }

                i = start;
            }

            if (char.IsAsciiLetter(ch))
            {
                var start = i;
                while (i < line.Length && char.IsAsciiLetter(line[i])) i++;
                var word = line[start..i].ToString();
                var tokenKind = word is "true" or "false" or "null"
                    ? SyntaxTokenKind.Keyword
                    : SyntaxTokenKind.Plain;
                AppendToken(tokens, tokenKind, word);
                continue;
            }

            AppendToken(tokens, SyntaxTokenKind.Plain, ch.ToString());
            i++;
        }
    }

    private static void TokenizeCliLine(ReadOnlySpan<char> line, List<SyntaxToken> tokens)
    {
        var i = 0;
        var seenCommand = false;
        while (i < line.Length && tokens.Count < MaxTokens - 1)
        {
            var ch = line[i];
            if (ch == '#')
            {
                AppendToken(tokens, SyntaxTokenKind.Comment, line[i..].ToString());
                return;
            }

            if (ch is '"' or '\'')
            {
                var end = ScanQuoted(line, i, ch);
                AppendToken(tokens, SyntaxTokenKind.String, line[i..end].ToString());
                i = end;
                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                var start = i;
                while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
                AppendToken(tokens, SyntaxTokenKind.Plain, line[start..i].ToString());
                continue;
            }

            var tokStart = i;
            while (i < line.Length && !char.IsWhiteSpace(line[i]) && line[i] is not ('"' or '\'')) i++;
            var word = line[tokStart..i].ToString();

            if (!seenCommand)
            {
                seenCommand = true;
                AppendToken(tokens, SyntaxTokenKind.Keyword, word);
            }
            else if (word.StartsWith('-'))
            {
                AppendToken(tokens, SyntaxTokenKind.Flag, word);
            }
            else if (word is "|" or "&&" or "||" or ">" or ">>" or ";")
            {
                seenCommand = false;
                AppendToken(tokens, SyntaxTokenKind.Keyword, word);
            }
            else if (word.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                     word.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                AppendToken(tokens, SyntaxTokenKind.Url, word);
            }
            else
            {
                AppendToken(tokens, SyntaxTokenKind.Plain, word);
            }
        }
    }

    private static void TokenizeCodeLine(ReadOnlySpan<char> line, List<SyntaxToken> tokens)
    {
        var i = 0;
        while (i < line.Length && tokens.Count < MaxTokens - 1)
        {
            var ch = line[i];
            if ((ch == '/' && i + 1 < line.Length && line[i + 1] == '/') ||
                (ch == '-' && i + 1 < line.Length && line[i + 1] == '-') ||
                (ch == '#' && (i == 0 || char.IsWhiteSpace(line[i - 1]))))
            {
                AppendToken(tokens, SyntaxTokenKind.Comment, line[i..].ToString());
                return;
            }

            if (ch is '"' or '\'' or '`')
            {
                var end = ScanQuoted(line, i, ch);
                AppendToken(tokens, SyntaxTokenKind.String, line[i..end].ToString());
                i = end;
                continue;
            }

            if (char.IsAsciiDigit(ch))
            {
                var start = i;
                while (i < line.Length && (char.IsAsciiLetterOrDigit(line[i]) || line[i] is '.' or '_')) i++;
                AppendToken(tokens, SyntaxTokenKind.Number, line[start..i].ToString());
                continue;
            }

            if (char.IsLetter(ch) || ch == '_')
            {
                var start = i;
                while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '_')) i++;
                var word = line[start..i].ToString();
                var tk = Keywords.Contains(word) ? SyntaxTokenKind.Keyword : SyntaxTokenKind.Plain;
                AppendToken(tokens, tk, word);
                continue;
            }

            AppendToken(tokens, SyntaxTokenKind.Plain, ch.ToString());
            i++;
        }
    }

    private static void TokenizeLatexLine(ReadOnlySpan<char> line, List<SyntaxToken> tokens)
    {
        var i = 0;
        while (i < line.Length && tokens.Count < MaxTokens - 1)
        {
            var ch = line[i];

            // Unescaped % starts a TeX comment until end of line
            if (ch == '%')
            {
                AppendToken(tokens, SyntaxTokenKind.Comment, line[i..].ToString());
                return;
            }

            // Block/inline dollar delimiters ($ or $$)
            if (ch == '$')
            {
                if (i + 1 < line.Length && line[i + 1] == '$')
                {
                    AppendToken(tokens, SyntaxTokenKind.Flag, "$$");
                    i += 2;
                }
                else
                {
                    AppendToken(tokens, SyntaxTokenKind.Flag, "$");
                    i++;
                }

                continue;
            }

            // Alignment tab '&'
            if (ch == '&')
            {
                AppendToken(tokens, SyntaxTokenKind.Flag, "&");
                i++;
                continue;
            }

            // Backslash macros and delimiters
            if (ch == '\\')
            {
                if (i + 1 < line.Length)
                {
                    var next = line[i + 1];
                    // Delimiters \[ \] \( \) and TeX line break \\
                    if (next is '[' or ']' or '(' or ')' or '\\')
                    {
                        AppendToken(tokens, SyntaxTokenKind.Flag, line.Slice(i, 2).ToString());
                        i += 2;
                        continue;
                    }

                    // Named TeX macro command (\frac, \sum, \begin, \alpha, \begin*)
                    if (char.IsAsciiLetter(next))
                    {
                        var start = i;
                        i += 2;
                        while (i < line.Length && char.IsAsciiLetter(line[i]))
                        {
                            i++;
                        }

                        if (i < line.Length && line[i] == '*')
                        {
                            i++;
                        }

                        AppendToken(tokens, SyntaxTokenKind.Keyword, line[start..i].ToString());
                        continue;
                    }

                    // Escaped single-character symbol (\%, \$, \{, \}, \_, \,, \;, \!, etc.)
                    AppendToken(tokens, SyntaxTokenKind.Keyword, line.Slice(i, 2).ToString());
                    i += 2;
                    continue;
                }

                AppendToken(tokens, SyntaxTokenKind.Keyword, "\\");
                i++;
                continue;
            }

            // Braces, brackets, subscript/superscript operators
            if (ch is '{' or '}' or '[' or ']' or '_' or '^')
            {
                AppendToken(tokens, SyntaxTokenKind.JsonKey, ch.ToString());
                i++;
                continue;
            }

            // Numeric literals
            if (char.IsAsciiDigit(ch))
            {
                var start = i;
                while (i < line.Length && (char.IsAsciiDigit(line[i]) || line[i] == '.'))
                {
                    i++;
                }

                AppendToken(tokens, SyntaxTokenKind.Number, line[start..i].ToString());
                continue;
            }

            AppendToken(tokens, SyntaxTokenKind.Plain, ch.ToString());
            i++;
        }
    }

    private static void TokenizePlainWithUrls(ReadOnlySpan<char> line, List<SyntaxToken> tokens)
    {
        var idx = line.IndexOf("http://", StringComparison.OrdinalIgnoreCase);
        var idxS = line.IndexOf("https://", StringComparison.OrdinalIgnoreCase);
        var urlStart = idx >= 0 && idxS >= 0 ? Math.Min(idx, idxS) : Math.Max(idx, idxS);
        if (urlStart < 0)
        {
            AppendToken(tokens, SyntaxTokenKind.Plain, line.ToString());
            return;
        }

        if (urlStart > 0)
        {
            AppendToken(tokens, SyntaxTokenKind.Plain, line[..urlStart].ToString());
        }

        var urlEnd = urlStart;
        while (urlEnd < line.Length && !char.IsWhiteSpace(line[urlEnd]) && line[urlEnd] is not ('"' or '\'' or '<' or '>' or ')'))
        {
            urlEnd++;
        }

        AppendToken(tokens, SyntaxTokenKind.Url, line[urlStart..urlEnd].ToString());
        if (urlEnd < line.Length)
        {
            AppendToken(tokens, SyntaxTokenKind.Plain, line[urlEnd..].ToString());
        }
    }

    private static int ScanQuoted(ReadOnlySpan<char> line, int start, char quote)
    {
        var i = start + 1;
        while (i < line.Length)
        {
            if (line[i] == '\\' && i + 1 < line.Length)
            {
                i += 2;
                continue;
            }

            if (line[i] == quote)
            {
                return i + 1;
            }

            i++;
        }

        return line.Length;
    }

    private static void AppendToken(List<SyntaxToken> tokens, SyntaxTokenKind kind, string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        // Coalesce adjacent tokens of the same kind (especially Plain) to keep Avalonia Inline count compact
        if (tokens.Count > 0 && tokens[^1].Kind == kind)
        {
            tokens[^1] = new SyntaxToken(kind, tokens[^1].Text + text);
            return;
        }

        tokens.Add(new SyntaxToken(kind, text));
    }
}
