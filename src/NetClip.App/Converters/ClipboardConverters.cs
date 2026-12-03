using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using NetClip.Core.Models;

namespace NetClip.App.Converters;

public static class ClipboardConverters
{
    public static readonly IValueConverter ContentTypeToIcon =
        new FuncValueConverter<ClipboardContentType, StreamGeometry?>(type =>
        {
            var key = type switch
            {
                ClipboardContentType.Image => "IconImage",
                ClipboardContentType.Files => "IconFiles",
                _ => "IconText"
            };

            if (Application.Current is not null &&
                Application.Current.TryGetResource(key, Application.Current.ActualThemeVariant, out var res) &&
                res is StreamGeometry geom)
            {
                return geom;
            }

            return null;
        });

    public static readonly IValueConverter ContentTypeToLabel =
        new FuncValueConverter<ClipboardContentType, string>(type => type switch
        {
            ClipboardContentType.Image => "图片",
            ClipboardContentType.Files => "文件",
            _ => "文本"
        });

    public static string FormatRelativeTime(DateTimeOffset utcTime, DateTimeOffset nowUtc)
    {
        var diff = nowUtc - utcTime;
        if (diff.TotalSeconds < 45) return "刚刚";
        if (diff.TotalMinutes < 60) return $"{(int)diff.TotalMinutes} 分钟前";
        if (diff.TotalHours < 24) return $"{(int)diff.TotalHours} 小时前";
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
