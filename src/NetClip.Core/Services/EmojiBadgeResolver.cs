using System.Text.RegularExpressions;
using NetClip.Core.Models;

namespace NetClip.Core.Services;

public sealed record ContentVisualBadge(string Emoji, string CategoryLabel);

public static partial class EmojiBadgeResolver
{
    public static ContentVisualBadge ResolveContentBadge(ClipboardEntry entry)
    {
        return entry.ContentType switch
        {
            ClipboardContentType.Image => new ContentVisualBadge("🖼️", "图片"),
            ClipboardContentType.Files => ResolveFilesBadge(entry.FilePaths),
            ClipboardContentType.Text => ResolveTextBadge(entry.TextContent ?? entry.PreviewText),
            _ => new ContentVisualBadge("📋", "剪贴板")
        };
    }

    public static string ResolveSourceAppEmoji(string? sourceApp)
    {
        if (string.IsNullOrWhiteSpace(sourceApp))
        {
            return "📋";
        }

        var name = sourceApp.Trim();
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        return name.ToLowerInvariant() switch
        {
            "code" or "code - insiders" or "devenv" or "rider64" or "idea64" or "pycharm64" or "cursor" or "windsurf" => "💻",
            "chrome" or "msedge" or "firefox" or "brave" or "opera" or "vivaldi" or "arc" => "🌐",
            "windowsterminal" or "pwsh" or "powershell" or "cmd" or "wt" or "mintty" or "wezterm-gui" => "⚡",
            "wechat" or "weixin" or "qq" or "telegram" or "slack" or "discord" or "ms-teams" or "teams" or "feishu" or "dingtalk" => "💬",
            "explorer" => "📂",
            "snippingtool" or "snipaste" or "sharex" or "pixpin" or "photoshop" or "figma" => "✂️",
            "winword" or "excel" or "powerpnt" or "wps" or "et" or "wpp" => "📊",
            "notepad" or "notepad++" or "obsidian" or "notion" or "typora" or "onenote" => "📒",
            _ => "🧩"
        };
    }

    private static ContentVisualBadge ResolveFilesBadge(IReadOnlyList<string> filePaths)
    {
        if (filePaths.Count == 1)
        {
            var ext = Path.GetExtension(filePaths[0]).ToLowerInvariant();
            return ext switch
            {
                ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".svg" or ".ico" => new("🖼️", "图片文件"),
                ".zip" or ".7z" or ".rar" or ".tar" or ".gz" => new("📦", "压缩包"),
                ".pdf" => new("📕", "PDF"),
                ".mp4" or ".mkv" or ".mov" or ".avi" or ".webm" => new("🎬", "视频"),
                ".mp3" or ".wav" or ".flac" or ".ogg" or ".m4a" => new("🎵", "音频"),
                ".xlsx" or ".xls" or ".csv" => new("📊", "表格"),
                ".doc" or ".docx" or ".md" or ".txt" => new("📄", "文档"),
                ".cs" or ".ts" or ".tsx" or ".js" or ".jsx" or ".py" or ".go" or ".rs" or ".java" or ".cpp" or ".json" or ".xml" or ".yml" or ".yaml" => new("💻", "代码文件"),
                ".exe" or ".msi" => new("⚙️", "程序"),
                "" => new("📁", "文件夹"),
                _ => new("📎", "文件")
            };
        }

        return new ContentVisualBadge("📁", "多文件");
    }

    private static ContentVisualBadge ResolveTextBadge(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return new ContentVisualBadge("📝", "文本");
        }

        var text = rawText.Trim();

        if (UrlRegex().IsMatch(text))
        {
            return new ContentVisualBadge("🔗", "链接");
        }

        if (EmailRegex().IsMatch(text))
        {
            return new ContentVisualBadge("📧", "邮箱");
        }

        if (HexColorRegex().IsMatch(text) || RgbColorRegex().IsMatch(text))
        {
            return new ContentVisualBadge("🎨", "色值");
        }

        if (WindowsPathRegex().IsMatch(text))
        {
            return new ContentVisualBadge("📂", "路径");
        }

        if (VerificationCodeRegex().IsMatch(text))
        {
            return new ContentVisualBadge("🔢", "数字");
        }

        if (CommandRegex().IsMatch(text))
        {
            return new ContentVisualBadge("⌨️", "命令");
        }

        if (LooksLikeCodeOrJson(text))
        {
            return new ContentVisualBadge("💻", "代码");
        }

        return new ContentVisualBadge("📝", "文本");
    }

    private static bool LooksLikeCodeOrJson(string text)
    {
        if ((text.StartsWith('{') && text.EndsWith('}')) || (text.StartsWith('[') && text.EndsWith(']')))
        {
            if (text.Contains(':', StringComparison.Ordinal) || text.Contains('"', StringComparison.Ordinal))
            {
                return true;
            }
        }

        if (CodeKeywordRegex().IsMatch(text))
        {
            return true;
        }

        return text.Contains('\n') && (text.Contains("=>", StringComparison.Ordinal) || text.Contains("();", StringComparison.Ordinal));
    }

    [GeneratedRegex(@"^https?://\S+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.CultureInvariant)]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"^#([0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$", RegexOptions.CultureInvariant)]
    private static partial Regex HexColorRegex();

    [GeneratedRegex(@"^rgba?\(\s*\d{1,3}\s*,\s*\d{1,3}\s*,\s*\d{1,3}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RgbColorRegex();

    [GeneratedRegex(@"^[a-zA-Z]:\\[^\r\n]+$", RegexOptions.CultureInvariant)]
    private static partial Regex WindowsPathRegex();

    [GeneratedRegex(@"^\d{4,8}$", RegexOptions.CultureInvariant)]
    private static partial Regex VerificationCodeRegex();

    [GeneratedRegex(@"^(git|dotnet|npm|pnpm|yarn|docker|kubectl|curl|python|pip|cargo|go|winget|choco|ssh)\s+\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CommandRegex();

    [GeneratedRegex(@"\b((public|private|internal|protected)\s+((sealed|abstract|partial|static|async)\s+)*(class|record|interface|struct|void|Task)|function\s+\w+|const\s+\w+\s*=|SELECT\s+.+\s+FROM|import\s+.+\s+from|def\s+\w+\(|namespace\s+[\w\.]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CodeKeywordRegex();
}
