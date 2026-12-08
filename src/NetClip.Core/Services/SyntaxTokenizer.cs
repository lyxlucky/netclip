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

public readonly record struct SyntaxTokenSpan(SyntaxTokenKind Kind, int Start, int Length);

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

    /// <summary>
    /// Zero-string-allocation span tokenizer returning contiguous <see cref="SyntaxTokenSpan"/> slices
    /// into <paramref name="text"/>. Used directly by <c>SyntaxHighlightedTextBlock</c> to style
    /// <c>TextLayout</c> without creating thousands of heap strings or Avalonia <c>Run</c> elements.
    /// </summary>
    public static IReadOnlyList<SyntaxTokenSpan> TokenizeSpans(
        string? text,
        SemanticClipKind kind,
        bool isDiffMode = false,
        int maxTokens = MaxTokens)
    {
        if (string.IsNullOrEmpty(text))
        {
            return Array.Empty<SyntaxTokenSpan>();
        }

        var tokenLimit = Math.Clamp(maxTokens, 16, MaxTokens);
        if (text.Length > MaxHighlightChars)
        {
            return [new SyntaxTokenSpan(SyntaxTokenKind.Plain, 0, MaxHighlightChars)];
        }

        var buffer = new SpanTokenBuffer(Math.Min(text.Length / 6 + 16, tokenLimit) + 4);
        var span = text.AsSpan();
        var pos = 0;

        while (pos < span.Length && buffer.Count < tokenLimit - 1)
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

            if (isDiffMode)
            {
                TokenizeDiffLineSpans(span, pos, contentLen, ref buffer);
            }
            else
            {
                TokenizeLineSpans(span, pos, contentLen, kind, tokenLimit, ref buffer);
            }

            var nlStart = pos + contentLen;
            var nlLen = (hasCr ? 1 : 0) + (hasNewline ? 1 : 0);
            if (nlLen > 0)
            {
                buffer.Append(SyntaxTokenKind.Plain, nlStart, nlLen);
            }

            pos = hasNewline ? lineEnd + 1 : span.Length;
        }

        if (pos < span.Length)
        {
            buffer.Append(SyntaxTokenKind.Plain, pos, span.Length - pos);
        }

        return buffer.Build();
    }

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

        var spans = TokenizeSpans(text, kind, isDiffMode, MaxTokens);
        var result = new SyntaxToken[spans.Count];
        for (var i = 0; i < spans.Count; i++)
        {
            var s = spans[i];
            result[i] = new SyntaxToken(s.Kind, text.Substring(s.Start, s.Length));
        }

        return result;
    }

    private static void TokenizeDiffLineSpans(ReadOnlySpan<char> full, int lineStart, int contentLen, ref SpanTokenBuffer tokens)
    {
        if (contentLen <= 0)
        {
            return;
        }

        var line = full.Slice(lineStart, contentLen);
        var kind = line.StartsWith("@@") || line.StartsWith("---") || line.StartsWith("+++")
            ? SyntaxTokenKind.DiffHeader
            : line.StartsWith("+")
                ? SyntaxTokenKind.DiffAdded
                : line.StartsWith("-")
                    ? SyntaxTokenKind.DiffRemoved
                    : SyntaxTokenKind.Plain;
        tokens.Append(kind, lineStart, contentLen);
    }

    private static void TokenizeLineSpans(ReadOnlySpan<char> full, int lineStart, int contentLen, SemanticClipKind kind, int tokenLimit, ref SpanTokenBuffer tokens)
    {
        if (contentLen <= 0)
        {
            return;
        }

        var line = full.Slice(lineStart, contentLen);
        var i = 0;

        // Detect optional numbered-code gutter prefix e.g. " 1  " or " 12  "
        if (TryConsumeLineNumberPrefix(line, out var prefixLen))
        {
            tokens.Append(SyntaxTokenKind.LineNumber, lineStart, prefixLen);
            i = prefixLen;
        }

        var contentStart = lineStart + i;
        var remainingLen = contentLen - i;
        if (remainingLen <= 0)
        {
            return;
        }

        var content = full.Slice(contentStart, remainingLen);

        if (kind == SemanticClipKind.Link)
        {
            tokens.Append(SyntaxTokenKind.Url, contentStart, remainingLen);
            return;
        }

        if (kind == SemanticClipKind.Json)
        {
            TokenizeJsonLineSpans(content, contentStart, tokenLimit, ref tokens);
            return;
        }

        if (kind == SemanticClipKind.Cli)
        {
            TokenizeCliLineSpans(content, contentStart, tokenLimit, ref tokens);
            return;
        }

        if (kind == SemanticClipKind.Code)
        {
            TokenizeCodeLineSpans(content, contentStart, tokenLimit, ref tokens);
            return;
        }

        if (kind == SemanticClipKind.Latex)
        {
            TokenizeLatexLineSpans(content, contentStart, tokenLimit, ref tokens);
            return;
        }

        TokenizePlainWithUrlsSpans(content, contentStart, ref tokens);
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

    private static void TokenizeJsonLineSpans(ReadOnlySpan<char> line, int baseOffset, int tokenLimit, ref SpanTokenBuffer tokens)
    {
        var i = 0;
        while (i < line.Length && tokens.Count < tokenLimit - 1)
        {
            var ch = line[i];
            if (ch == '"')
            {
                var end = ScanQuoted(line, i, '"');
                var nextNonSpace = end;
                while (nextNonSpace < line.Length && line[nextNonSpace] == ' ') nextNonSpace++;
                var isKey = nextNonSpace < line.Length && line[nextNonSpace] == ':';
                tokens.Append(isKey ? SyntaxTokenKind.JsonKey : SyntaxTokenKind.String, baseOffset + i, end - i);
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
                    tokens.Append(SyntaxTokenKind.Number, baseOffset + start, i - start);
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
                tokens.Append(tokenKind, baseOffset + start, i - start);
                continue;
            }

            tokens.Append(SyntaxTokenKind.Plain, baseOffset + i, 1);
            i++;
        }

        if (i < line.Length)
        {
            tokens.Append(SyntaxTokenKind.Plain, baseOffset + i, line.Length - i);
        }
    }

    private static void TokenizeCliLineSpans(ReadOnlySpan<char> line, int baseOffset, int tokenLimit, ref SpanTokenBuffer tokens)
    {
        var i = 0;
        var seenCommand = false;
        while (i < line.Length && tokens.Count < tokenLimit - 1)
        {
            var ch = line[i];
            if (ch == '#')
            {
                tokens.Append(SyntaxTokenKind.Comment, baseOffset + i, line.Length - i);
                return;
            }

            if (ch is '"' or '\'')
            {
                var end = ScanQuoted(line, i, ch);
                tokens.Append(SyntaxTokenKind.String, baseOffset + i, end - i);
                i = end;
                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                var start = i;
                while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
                tokens.Append(SyntaxTokenKind.Plain, baseOffset + start, i - start);
                continue;
            }

            var tokStart = i;
            while (i < line.Length && !char.IsWhiteSpace(line[i]) && line[i] is not ('"' or '\'')) i++;
            var wordSpan = line[tokStart..i];

            if (!seenCommand)
            {
                seenCommand = true;
                tokens.Append(SyntaxTokenKind.Keyword, baseOffset + tokStart, i - tokStart);
            }
            else if (wordSpan.StartsWith('-'))
            {
                tokens.Append(SyntaxTokenKind.Flag, baseOffset + tokStart, i - tokStart);
            }
            else if (wordSpan.SequenceEqual("|") || wordSpan.SequenceEqual("&&") || wordSpan.SequenceEqual("||") ||
                     wordSpan.SequenceEqual(">") || wordSpan.SequenceEqual(">>") || wordSpan.SequenceEqual(";"))
            {
                seenCommand = false;
                tokens.Append(SyntaxTokenKind.Keyword, baseOffset + tokStart, i - tokStart);
            }
            else if (wordSpan.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                     wordSpan.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                tokens.Append(SyntaxTokenKind.Url, baseOffset + tokStart, i - tokStart);
            }
            else
            {
                tokens.Append(SyntaxTokenKind.Plain, baseOffset + tokStart, i - tokStart);
            }
        }

        if (i < line.Length)
        {
            tokens.Append(SyntaxTokenKind.Plain, baseOffset + i, line.Length - i);
        }
    }

    private static void TokenizeCodeLineSpans(ReadOnlySpan<char> line, int baseOffset, int tokenLimit, ref SpanTokenBuffer tokens)
    {
        var i = 0;
        var keywordLookup = Keywords.GetAlternateLookup<ReadOnlySpan<char>>();
        while (i < line.Length && tokens.Count < tokenLimit - 1)
        {
            var ch = line[i];
            if ((ch == '/' && i + 1 < line.Length && line[i + 1] == '/') ||
                (ch == '-' && i + 1 < line.Length && line[i + 1] == '-') ||
                (ch == '#' && (i == 0 || char.IsWhiteSpace(line[i - 1]))))
            {
                tokens.Append(SyntaxTokenKind.Comment, baseOffset + i, line.Length - i);
                return;
            }

            if (ch is '"' or '\'' or '`')
            {
                var end = ScanQuoted(line, i, ch);
                tokens.Append(SyntaxTokenKind.String, baseOffset + i, end - i);
                i = end;
                continue;
            }

            if (char.IsAsciiDigit(ch))
            {
                var start = i;
                while (i < line.Length && (char.IsAsciiLetterOrDigit(line[i]) || line[i] is '.' or '_')) i++;
                tokens.Append(SyntaxTokenKind.Number, baseOffset + start, i - start);
                continue;
            }

            if (char.IsLetter(ch) || ch == '_')
            {
                var start = i;
                while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '_')) i++;
                var wordSpan = line[start..i];
                var tk = keywordLookup.Contains(wordSpan) ? SyntaxTokenKind.Keyword : SyntaxTokenKind.Plain;
                tokens.Append(tk, baseOffset + start, i - start);
                continue;
            }

            tokens.Append(SyntaxTokenKind.Plain, baseOffset + i, 1);
            i++;
        }

        if (i < line.Length)
        {
            tokens.Append(SyntaxTokenKind.Plain, baseOffset + i, line.Length - i);
        }
    }

    private static void TokenizeLatexLineSpans(ReadOnlySpan<char> line, int baseOffset, int tokenLimit, ref SpanTokenBuffer tokens)
    {
        var i = 0;
        while (i < line.Length && tokens.Count < tokenLimit - 1)
        {
            var ch = line[i];

            if (ch == '%')
            {
                tokens.Append(SyntaxTokenKind.Comment, baseOffset + i, line.Length - i);
                return;
            }

            if (ch == '$')
            {
                if (i + 1 < line.Length && line[i + 1] == '$')
                {
                    tokens.Append(SyntaxTokenKind.Flag, baseOffset + i, 2);
                    i += 2;
                }
                else
                {
                    tokens.Append(SyntaxTokenKind.Flag, baseOffset + i, 1);
                    i++;
                }

                continue;
            }

            if (ch == '&')
            {
                tokens.Append(SyntaxTokenKind.Flag, baseOffset + i, 1);
                i++;
                continue;
            }

            if (ch == '\\')
            {
                if (i + 1 < line.Length)
                {
                    var next = line[i + 1];
                    if (next is '[' or ']' or '(' or ')' or '\\')
                    {
                        tokens.Append(SyntaxTokenKind.Flag, baseOffset + i, 2);
                        i += 2;
                        continue;
                    }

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

                        tokens.Append(SyntaxTokenKind.Keyword, baseOffset + start, i - start);
                        continue;
                    }

                    tokens.Append(SyntaxTokenKind.Keyword, baseOffset + i, 2);
                    i += 2;
                    continue;
                }

                tokens.Append(SyntaxTokenKind.Keyword, baseOffset + i, 1);
                i++;
                continue;
            }

            if (ch is '{' or '}' or '[' or ']' or '_' or '^')
            {
                tokens.Append(SyntaxTokenKind.JsonKey, baseOffset + i, 1);
                i++;
                continue;
            }

            if (char.IsAsciiDigit(ch))
            {
                var start = i;
                while (i < line.Length && (char.IsAsciiDigit(line[i]) || line[i] == '.'))
                {
                    i++;
                }

                tokens.Append(SyntaxTokenKind.Number, baseOffset + start, i - start);
                continue;
            }

            tokens.Append(SyntaxTokenKind.Plain, baseOffset + i, 1);
            i++;
        }

        if (i < line.Length)
        {
            tokens.Append(SyntaxTokenKind.Plain, baseOffset + i, line.Length - i);
        }
    }

    private static void TokenizePlainWithUrlsSpans(ReadOnlySpan<char> line, int baseOffset, ref SpanTokenBuffer tokens)
    {
        var idx = line.IndexOf("http://", StringComparison.OrdinalIgnoreCase);
        var idxS = line.IndexOf("https://", StringComparison.OrdinalIgnoreCase);
        var urlStart = idx >= 0 && idxS >= 0 ? Math.Min(idx, idxS) : Math.Max(idx, idxS);
        if (urlStart < 0)
        {
            tokens.Append(SyntaxTokenKind.Plain, baseOffset, line.Length);
            return;
        }

        if (urlStart > 0)
        {
            tokens.Append(SyntaxTokenKind.Plain, baseOffset, urlStart);
        }

        var urlEnd = urlStart;
        while (urlEnd < line.Length && !char.IsWhiteSpace(line[urlEnd]) && line[urlEnd] is not ('"' or '\'' or '<' or '>' or ')'))
        {
            urlEnd++;
        }

        tokens.Append(SyntaxTokenKind.Url, baseOffset + urlStart, urlEnd - urlStart);
        if (urlEnd < line.Length)
        {
            tokens.Append(SyntaxTokenKind.Plain, baseOffset + urlEnd, line.Length - urlEnd);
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
    /// Zero-string-allocation O(N) span accumulator that coalesces contiguous runs of the same
    /// <see cref="SyntaxTokenKind"/> by simply extending <c>Length</c>.
    /// </summary>
    private struct SpanTokenBuffer
    {
        private readonly List<SyntaxTokenSpan> _spans;
        private SyntaxTokenKind _pendingKind;
        private int _pendingStart;
        private int _pendingLength;

        public SpanTokenBuffer(int initialCapacity)
        {
            _spans = new List<SyntaxTokenSpan>(initialCapacity);
            _pendingKind = SyntaxTokenKind.Plain;
            _pendingStart = 0;
            _pendingLength = 0;
        }

        public readonly int Count => _spans.Count + (_pendingLength > 0 ? 1 : 0);

        public void Append(SyntaxTokenKind kind, int start, int length)
        {
            if (length <= 0)
            {
                return;
            }

            if (_pendingLength > 0 && _pendingKind == kind && _pendingStart + _pendingLength == start)
            {
                _pendingLength += length;
                return;
            }

            FlushPending();
            _pendingKind = kind;
            _pendingStart = start;
            _pendingLength = length;
        }

        public List<SyntaxTokenSpan> Build()
        {
            FlushPending();
            return _spans;
        }

        private void FlushPending()
        {
            if (_pendingLength > 0)
            {
                _spans.Add(new SyntaxTokenSpan(_pendingKind, _pendingStart, _pendingLength));
                _pendingLength = 0;
            }
        }
    }
}
