using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using NetClip.Core.Models;

namespace NetClip.App.Converters;

public static class ClipboardConverters
{
    public static readonly IValueConverter BoolToWrap =
        new FuncValueConverter<bool, TextWrapping>(wrap => wrap ? TextWrapping.Wrap : TextWrapping.NoWrap);

    public static readonly IValueConverter HexToBrush =
        new FuncValueConverter<string?, IBrush>(hex =>
        {
            if (!string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex.Trim(), out var c))
            {
                return new SolidColorBrush(c);
            }

            return new SolidColorBrush(Color.Parse("#146C2E"));
        });

    public static readonly IValueConverter IconKeyToGeometry =
        new FuncValueConverter<string?, StreamGeometry?>(key =>
            string.IsNullOrWhiteSpace(key) ? null : ResolveGeometry(key));

    public static readonly IValueConverter SemanticKindToIcon =
        new FuncValueConverter<SemanticClipKind, StreamGeometry?>(kind =>
        {
            var key = kind switch
            {
                SemanticClipKind.Json => "IconDataObject",
                SemanticClipKind.Code => "IconCode",
                SemanticClipKind.Cli => "IconTerminal",
                SemanticClipKind.Link => "IconLink",
                SemanticClipKind.Image => "IconImage",
                SemanticClipKind.Files => "IconFolder",
                SemanticClipKind.Latex => "IconFunctions",
                _ => "IconDescription"
            };
            return ResolveGeometry(key);
        });

    public static readonly IValueConverter GroupIconKeyToGeometry =
        new FuncValueConverter<string?, StreamGeometry?>(iconKey =>
        {
            var key = iconKey?.ToLowerInvariant() switch
            {
                "data_object" => "IconDataObject",
                "terminal" => "IconTerminal",
                "description" => "IconDescription",
                "link" => "IconLink",
                "code" => "IconCode",
                "functions" or "latex" => "IconFunctions",
                _ => "IconFolder"
            };
            return ResolveGeometry(key);
        });

    public static readonly IValueConverter RuleTypeToIcon =
        new FuncValueConverter<AutoRuleConditionType, StreamGeometry?>(cond =>
        {
            var key = cond switch
            {
                AutoRuleConditionType.Regex => "IconTerminal",
                AutoRuleConditionType.UrlContains => "IconLink",
                _ => "IconRule"
            };
            return ResolveGeometry(key);
        });

    private static StreamGeometry? ResolveGeometry(string resourceKey)
    {
        if (Application.Current is not null &&
            Application.Current.TryGetResource(resourceKey, Application.Current.ActualThemeVariant, out var res) &&
            res is StreamGeometry geom)
        {
            return geom;
        }

        return null;
    }

    public static string FormatSemanticBadgeLabel(SemanticClipKind kind) => kind switch
    {
        SemanticClipKind.Json => "JSON 片段",
        SemanticClipKind.Code => "代码片段",
        SemanticClipKind.Cli => "Shell 命令",
        SemanticClipKind.Link => "网页链接",
        SemanticClipKind.Image => "图片资源",
        SemanticClipKind.Files => "文件列表",
        SemanticClipKind.Latex => "LaTeX 公式",
        _ => "纯文本"
    };

    public static string FormatRelativeTime(DateTimeOffset utcTime, DateTimeOffset nowUtc)
    {
        var diff = nowUtc - utcTime;
        if (diff.TotalSeconds < 45) return "刚刚";
        if (diff.TotalMinutes < 60) return $"{(int)diff.TotalMinutes} 分钟前";
        if (diff.TotalHours < 24) return $"{(int)diff.TotalHours} 小时前";
        if (diff.TotalDays < 2) return "昨天";
        if (diff.TotalDays < 7) return $"{(int)diff.TotalDays} 天前";
        return utcTime.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    public static string FormatByteSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F2} MB";
    }
}
