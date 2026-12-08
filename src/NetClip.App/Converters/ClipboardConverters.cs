using System.Collections.Concurrent;
using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using NetClip.Core.Localization;
using NetClip.Core.Models;

namespace NetClip.App.Converters;

public static class ClipboardConverters
{
    private static readonly SolidColorBrush DefaultHexFallbackBrush = new(Color.Parse("#146C2E"));
    private static readonly ConcurrentDictionary<Color, SolidColorBrush> CachedHexBrushes = new();

    public static readonly IValueConverter BoolToWrap =
        new FuncValueConverter<bool, TextWrapping>(wrap => wrap ? TextWrapping.Wrap : TextWrapping.NoWrap);

    public static readonly IValueConverter HexToBrush =
        new FuncValueConverter<string?, IBrush>(hex =>
        {
            if (!string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex.Trim(), out var c))
            {
                if (CachedHexBrushes.Count > 256)
                {
                    CachedHexBrushes.Clear();
                }

                return CachedHexBrushes.GetOrAdd(c, static color => new SolidColorBrush(color));
            }

            return DefaultHexFallbackBrush;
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
        SemanticClipKind.Json => Loc.T(LKeys.Converters_Semantic_Json),
        SemanticClipKind.Code => Loc.T(LKeys.Converters_Semantic_Code),
        SemanticClipKind.Cli => Loc.T(LKeys.Converters_Semantic_Cli),
        SemanticClipKind.Link => Loc.T(LKeys.Converters_Semantic_Link),
        SemanticClipKind.Image => Loc.T(LKeys.Converters_Semantic_Image),
        SemanticClipKind.Files => Loc.T(LKeys.Converters_Semantic_Files),
        SemanticClipKind.Latex => Loc.T(LKeys.Converters_Semantic_Latex),
        _ => Loc.T(LKeys.Converters_Semantic_Text)
    };

    public static string FormatRelativeTime(DateTimeOffset utcTime, DateTimeOffset nowUtc)
    {
        var diff = nowUtc - utcTime;
        if (diff.TotalSeconds < 45) return Loc.T(LKeys.Converters_Time_JustNow);
        if (diff.TotalMinutes < 60) return Loc.F(LKeys.Converters_Time_MinutesAgo, (int)diff.TotalMinutes);
        if (diff.TotalHours < 24) return Loc.F(LKeys.Converters_Time_HoursAgo, (int)diff.TotalHours);
        if (diff.TotalDays < 2) return Loc.T(LKeys.Converters_Time_Yesterday);
        if (diff.TotalDays < 7) return Loc.F(LKeys.Converters_Time_DaysAgo, (int)diff.TotalDays);
        return utcTime.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    public static string FormatByteSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F2} MB";
    }
}
