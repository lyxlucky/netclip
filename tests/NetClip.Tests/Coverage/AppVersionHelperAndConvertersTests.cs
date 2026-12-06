using System.Globalization;
using Avalonia.Media;
using AwesomeAssertions;
using NetClip.App.Converters;
using NetClip.App.Services;
using NetClip.Core.Models;
using NetClip.Infrastructure.Data;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Coverage;

[Trait(TestCategories.Key, TestCategories.Unit)]
public sealed class AppVersionHelperAndConvertersTests
{
    [Fact]
    public void AppVersionHelper_ProducesValidVersionAndRuntimeLabels()
    {
        var appVer = AppVersionHelper.GetAppVersion();
        var avaloniaVer = AppVersionHelper.GetAvaloniaVersion();

        appVer.Should().NotBeNullOrWhiteSpace();
        appVer.Should().NotStartWith("v").And.NotStartWith("V");
        avaloniaVer.Should().StartWith("12.");

        AppVersionHelper.BuildSettingsHeaderVersionLabel()
            .Should().Be($"v{appVer} · Avalonia {avaloniaVer}");

        AppVersionHelper.BuildRuntimeSummary()
            .Should().Contain($".NET {Environment.Version.Major}")
            .And.Contain($"Avalonia {avaloniaVer}")
            .And.Contain($"SQLite WAL/FTS5 (v{SchemaMigrator.LatestSchemaVersion})");
    }

    [Theory]
    [InlineData(true, TextWrapping.Wrap)]
    [InlineData(false, TextWrapping.NoWrap)]
    public void BoolToWrap_ConvertsCorrectly(bool wrap, TextWrapping expected)
    {
        var converted = ClipboardConverters.BoolToWrap.Convert(wrap, typeof(TextWrapping), null, CultureInfo.InvariantCulture);
        converted.Should().Be(expected);
    }

    [Theory]
    [InlineData("#0D9488", "#0D9488")]
    [InlineData("  #33628B ", "#33628B")]
    [InlineData("not-a-color", "#146C2E")]
    [InlineData("", "#146C2E")]
    [InlineData(null, "#146C2E")]
    public void HexToBrush_ParsesValidHexAndFallsBackSafely(string? input, string expectedHex)
    {
        var brush = ClipboardConverters.HexToBrush
            .Convert(input, typeof(IBrush), null, CultureInfo.InvariantCulture)
            .Should().BeOfType<SolidColorBrush>().Subject;

        brush.Color.Should().Be(Color.Parse(expectedHex));
    }

    [Theory]
    [InlineData(SemanticClipKind.Text, "纯文本")]
    [InlineData(SemanticClipKind.Json, "JSON 片段")]
    [InlineData(SemanticClipKind.Code, "代码片段")]
    [InlineData(SemanticClipKind.Cli, "Shell 命令")]
    [InlineData(SemanticClipKind.Link, "网页链接")]
    [InlineData(SemanticClipKind.Image, "图片资源")]
    [InlineData(SemanticClipKind.Files, "文件列表")]
    [InlineData(SemanticClipKind.Latex, "LaTeX 公式")]
    public void FormatSemanticBadgeLabel_CoversAllSemanticKinds(SemanticClipKind kind, string expected)
    {
        ClipboardConverters.FormatSemanticBadgeLabel(kind).Should().Be(expected);
    }

    [Fact]
    public void FormatRelativeTime_CoversAllTimeBuckets()
    {
        var now = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

        ClipboardConverters.FormatRelativeTime(now.AddSeconds(-10), now).Should().Be("刚刚");
        ClipboardConverters.FormatRelativeTime(now.AddMinutes(-15), now).Should().Be("15 分钟前");
        ClipboardConverters.FormatRelativeTime(now.AddHours(-5), now).Should().Be("5 小时前");
        ClipboardConverters.FormatRelativeTime(now.AddDays(-1.2), now).Should().Be("昨天");
        ClipboardConverters.FormatRelativeTime(now.AddDays(-4), now).Should().Be("4 天前");
        ClipboardConverters.FormatRelativeTime(now.AddDays(-20), now).Should().MatchRegex(@"^\d{2}-\d{2} \d{2}:\d{2}$");
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(512, "512 B")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(2 * 1024 * 1024, "2.00 MB")]
    public void FormatByteSize_FormatsHumanReadableUnits(long bytes, string expected)
    {
        ClipboardConverters.FormatByteSize(bytes).Should().Be(expected);
    }
}
