using System.Text;
using NetClip.Core.Localization;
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
                new SyntaxToken(SyntaxTokenKind.Comment, Loc.T(LKeys.Core_Syntax_TruncatedNotice))
            ];
        }

        var buffer = new TokenBuffer(Math.Min(text.Length / 6 + 16, MaxTokens));
        var span = text.AsSpan();
        var pos = 0;

        while (pos < span.Length && buffer.Count < MaxTokens - 1)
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
                TokenizeDiffLine(lineSpan, ref buffer);
            }
            else
            {
                TokenizeLine(lineSpan, kind, ref buffer);
            }

            if (hasCr || hasNewline)
            {
                var nl = hasCr && hasNewline ? "\r\n" : (hasNewline ? "\n" : "\r");
                buffer.Append(SyntaxTokenKind.Plain, nl);
            }

            pos = hasNewline ? lineEnd + 1 : span.Length;
        }

        if (pos < span.Length)
        {
            buffer.Append(SyntaxTokenKind.Plain, span[pos..]);
        }

        return buffer.Build();
    }

    private static void TokenizeDiffLine(ReadOnlySpan<char> line, ref TokenBuffer tokens)
    {
        if (line.StartsWith("@@") || line.StartsWith("---") || line.StartsWith("+++"))
        {
            tokens.Append(SyntaxTokenKind.DiffHeader, line);
        }
        else if (line.StartsWith("+"))
        {
            tokens.Append(SyntaxTokenKind.DiffAdded, line);
        }
        else if (line.StartsWith("-"))
        {
            tokens.Append(SyntaxTokenKind.DiffRemoved, line);
        }
        else
        {
            tokens.Append(SyntaxTokenKind.Plain, line);
        }
    }

    private static void TokenizeLine(ReadOnlySpan<char> line, SemanticClipKind kind, ref TokenBuffer tokens)
    {
        var i = 0;

        // Detect optional numbered-code gutter prefix e.g. " 1  " or " 12  "
        if (TryConsumeLineNumberPrefix(line, out var prefixLen))
        {
            tokens.Append(SyntaxTokenKind.LineNumber, line[..prefixLen]);
            i = prefixLen;
        }

        var content = line[i..];
        if (content.IsEmpty)
        {
            return;
        }

        if (kind == SemanticClipKind.Link)
        {
            tokens.Append(SyntaxTokenKind.Url, content);
            return;
        }

        if (kind == SemanticClipKind.Json)
        {
            TokenizeJsonLine(content, ref tokens);
            return;
        }

        if (kind == SemanticClipKind.Cli)
        {
            TokenizeCliLine(content, ref tokens);
            return;
        }

        if (kind == SemanticClipKind.Code)
        {
            TokenizeCodeLine(content, ref tokens);
            return;
        }

        if (kind == SemanticClipKind.Latex)
        {
            TokenizeLatexLine(content, ref tokens);
            return;
        }

        // Plain text: highlight embedded http(s):// URLs cleanly
        TokenizePlainWithUrls(content, ref tokens);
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

    private static void TokenizeJsonLine(ReadOnlySpan<char> line, ref TokenBuffer tokens)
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
                tokens.Append(isKey ? SyntaxTokenKind.JsonKey : SyntaxTokenKind.String, line[i..end]);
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
                    tokens.Append(SyntaxTokenKind.Number, line[start..i]);
                    continue;
                }

                i = start;
            }

            if (char.IsAsciiLetter(ch))
            {
                var start = i;
                while (i < line.Length && char.IsAsciiLetter(line[i])) i++;
                var wordSpan = line[start..i];
                var tokenKind = wordSpan.SequenceEqual("true") || wordSpan.SequenceEqual("false") || wordSpan.SequenceEqual("null")
                    ? SyntaxTokenKind.Keyword
                    : SyntaxTokenKind.Plain;
                tokens.Append(tokenKind, wordSpan);
                continue;
            }

            tokens.Append(SyntaxTokenKind.Plain, ch);
            i++;
        }
    }

    private static void TokenizeCliLine(ReadOnlySpan<char> line, ref TokenBuffer tokens)
    {
        var i = 0;
        var seenCommand = false;
        while (i < line.Length && tokens.Count < MaxTokens - 1)
        {
            var ch = line[i];
            if (ch == '#')
            {
                tokens.Append(SyntaxTokenKind.Comment, line[i..]);
                return;
            }

            if (ch is '"' or '\'')
            {
                var end = ScanQuoted(line, i, ch);
                tokens.Append(SyntaxTokenKind.String, line[i..end]);
                i = end;
                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                var start = i;
                while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
                tokens.Append(SyntaxTokenKind.Plain, line[start..i]);
                continue;
            }

            var tokStart = i;
            while (i < line.Length && !char.IsWhiteSpace(line[i]) && line[i] is not ('"' or '\'')) i++;
            var wordSpan = line[tokStart..i];

            if (!seenCommand)
            {
                seenCommand = true;
                tokens.Append(SyntaxTokenKind.Keyword, wordSpan);
            }
            else if (wordSpan.StartsWith('-'))
            {
                tokens.Append(SyntaxTokenKind.Flag, wordSpan);
            }
            else if (wordSpan.SequenceEqual("|") || wordSpan.SequenceEqual("&&") || wordSpan.SequenceEqual("||") ||
                     wordSpan.SequenceEqual(">") || wordSpan.SequenceEqual(">>") || wordSpan.SequenceEqual(";"))
            {
                seenCommand = false;
                tokens.Append(SyntaxTokenKind.Keyword, wordSpan);
            }
            else if (wordSpan.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                     wordSpan.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                tokens.Append(SyntaxTokenKind.Url, wordSpan);
            }
            else
            {
                tokens.Append(SyntaxTokenKind.Plain, wordSpan);
            }
        }
    }

    private static void TokenizeCodeLine(ReadOnlySpan<char> line, ref TokenBuffer tokens)
    {
        var i = 0;
        var keywordLookup = Keywords.GetAlternateLookup<ReadOnlySpan<char>>();
        while (i < line.Length && tokens.Count < MaxTokens - 1)
        {
            var ch = line[i];
            if ((ch == '/' && i + 1 < line.Length && line[i + 1] == '/') ||
                (ch == '-' && i + 1 < line.Length && line[i + 1] == '-') ||
                (ch == '#' && (i == 0 || char.IsWhiteSpace(line[i - 1]))))
            {
                tokens.Append(SyntaxTokenKind.Comment, line[i..]);
                return;
            }

            if (ch is '"' or '\'' or '`')
            {
                var end = ScanQuoted(line, i, ch);
                tokens.Append(SyntaxTokenKind.String, line[i..end]);
                i = end;
                continue;
            }

            if (char.IsAsciiDigit(ch))
            {
                var start = i;
                while (i < line.Length && (char.IsAsciiLetterOrDigit(line[i]) || line[i] is '.' or '_')) i++;
                tokens.Append(SyntaxTokenKind.Number, line[start..i]);
                continue;
            }

            if (char.IsLetter(ch) || ch == '_')
            {
                var start = i;
                while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '_')) i++;
                var wordSpan = line[start..i];
                var tk = keywordLookup.Contains(wordSpan) ? SyntaxTokenKind.Keyword : SyntaxTokenKind.Plain;
                tokens.Append(tk, wordSpan);
                continue;
            }

            tokens.Append(SyntaxTokenKind.Plain, ch);
            i++;
        }
    }

    private static void TokenizeLatexLine(ReadOnlySpan<char> line, ref TokenBuffer tokens)
    {
        var i = 0;
        while (i < line.Length && tokens.Count < MaxTokens - 1)
        {
            var ch = line[i];

            // Unescaped % starts a TeX comment until end of line
            if (ch == '%')
            {
                tokens.Append(SyntaxTokenKind.Comment, line[i..]);
                return;
            }

            // Block/inline dollar delimiters ($ or $$)
            if (ch == '$')
            {
                if (i + 1 < line.Length && line[i + 1] == '$')
                {
                    tokens.Append(SyntaxTokenKind.Flag, "$$");
                    i += 2;
                }
                else
                {
                    tokens.Append(SyntaxTokenKind.Flag, "$");
                    i++;
                }

                continue;
            }

            // Alignment tab '&'
            if (ch == '&')
            {
                tokens.Append(SyntaxTokenKind.Flag, "&");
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
                        tokens.Append(SyntaxTokenKind.Flag, line.Slice(i, 2));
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

                        tokens.Append(SyntaxTokenKind.Keyword, line[start..i]);
                        continue;
                    }

                    // Escaped single-character symbol (\%, \$, \{, \}, \_, \,, \;, \!, etc.)
                    tokens.Append(SyntaxTokenKind.Keyword, line.Slice(i, 2));
                    i += 2;
                    continue;
                }

                tokens.Append(SyntaxTokenKind.Keyword, "\\");
                i++;
                continue;
            }

            // Braces, brackets, subscript/superscript operators
            if (ch is '{' or '}' or '[' or ']' or '_' or '^')
            {
                tokens.Append(SyntaxTokenKind.JsonKey, ch);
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

                tokens.Append(SyntaxTokenKind.Number, line[start..i]);
                continue;
            }

            tokens.Append(SyntaxTokenKind.Plain, ch);
            i++;
        }
    }

    private static void TokenizePlainWithUrls(ReadOnlySpan<char> line, ref TokenBuffer tokens)
    {
        var idx = line.IndexOf("http://", StringComparison.OrdinalIgnoreCase);
        var idxS = line.IndexOf("https://", StringComparison.OrdinalIgnoreCase);
        var urlStart = idx >= 0 && idxS >= 0 ? Math.Min(idx, idxS) : Math.Max(idx, idxS);
        if (urlStart < 0)
        {
            tokens.Append(SyntaxTokenKind.Plain, line);
            return;
        }

        if (urlStart > 0)
        {
            tokens.Append(SyntaxTokenKind.Plain, line[..urlStart]);
        }

        var urlEnd = urlStart;
        while (urlEnd < line.Length && !char.IsWhiteSpace(line[urlEnd]) && line[urlEnd] is not ('"' or '\'' or '<' or '>' or ')'))
        {
            urlEnd++;
        }

        tokens.Append(SyntaxTokenKind.Url, line[urlStart..urlEnd]);
        if (urlEnd < line.Length)
        {
            tokens.Append(SyntaxTokenKind.Plain, line[urlEnd..]);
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

    /// <summary>
    /// O(N) token accumulator that coalesces contiguous runs of the same <see cref="SyntaxTokenKind"/>
    /// inside a single reusable <see cref="StringBuilder"/> (eliminating O(N^2) string reallocations).
    /// </summary>
    private struct TokenBuffer
    {
        private readonly List<SyntaxToken> _tokens;
        private readonly StringBuilder _pending;
        private SyntaxTokenKind _pendingKind;
        private bool _hasPending;

        public TokenBuffer(int initialCapacity)
        {
            _tokens = new List<SyntaxToken>(initialCapacity);
            _pending = new StringBuilder(128);
            _pendingKind = SyntaxTokenKind.Plain;
            _hasPending = false;
        }

        public readonly int Count => _tokens.Count + (_hasPending ? 1 : 0);

        public void Append(SyntaxTokenKind kind, char ch)
        {
            if (_hasPending && _pendingKind == kind)
            {
                _pending.Append(ch);
                return;
            }

            FlushPending();
            _pendingKind = kind;
            _pending.Append(ch);
            _hasPending = true;
        }

        public void Append(SyntaxTokenKind kind, ReadOnlySpan<char> text)
        {
            if (text.IsEmpty)
            {
                return;
            }

            if (_hasPending && _pendingKind == kind)
            {
                _pending.Append(text);
                return;
            }

            FlushPending();
            _pendingKind = kind;
            _pending.Append(text);
            _hasPending = true;
        }

        public List<SyntaxToken> Build()
        {
            FlushPending();
            return _tokens;
        }

        private void FlushPending()
        {
            if (!_hasPending)
            {
                return;
            }

            if (_pending.Length > 0)
            {
                _tokens.Add(new SyntaxToken(_pendingKind, _pending.ToString()));
                _pending.Clear();
            }

            _hasPending = false;
        }
    }
}
