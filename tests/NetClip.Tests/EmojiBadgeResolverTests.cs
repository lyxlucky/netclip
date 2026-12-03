using NetClip.Core.Models;
using NetClip.Core.Services;
using Xunit;

namespace NetClip.Tests;

public sealed class EmojiBadgeResolverTests
{
    [Theory]
    [InlineData("https://github.com/lyxlucky/netclip", "🔗", "链接")]
    [InlineData("dev@example.com", "📧", "邮箱")]
    [InlineData("#0D9488", "🎨", "色值")]
    [InlineData("rgb(13, 148, 136)", "🎨", "色值")]
    [InlineData(@"D:\VSCODEWORKSPACE\netclip\NetClip.sln", "📂", "路径")]
    [InlineData("839201", "🔢", "数字")]
    [InlineData("git push -u origin main", "⌨️", "命令")]
    [InlineData("public sealed class Demo {}", "💻", "代码")]
    [InlineData("{\"name\": \"NetClip\"}", "💻", "代码")]
    [InlineData("一段普通的中文笔记", "📝", "文本")]
    public void ResolveContentBadge_ClassifiesTextSemantics(string text, string expectedEmoji, string expectedLabel)
    {
        var entry = new ClipboardEntry
        {
            ContentType = ClipboardContentType.Text,
            TextContent = text,
            PreviewText = text
        };

        var badge = EmojiBadgeResolver.ResolveContentBadge(entry);
        Assert.Equal(expectedEmoji, badge.Emoji);
        Assert.Equal(expectedLabel, badge.CategoryLabel);
    }

    [Theory]
    [InlineData(@"D:\docs\spec.pdf", "📕", "PDF")]
    [InlineData(@"D:\releases\NetClip.zip", "📦", "压缩包")]
    [InlineData(@"D:\media\demo.mp4", "🎬", "视频")]
    [InlineData(@"D:\code\Program.cs", "💻", "代码文件")]
    public void ResolveContentBadge_ClassifiesSingleFileByExtension(string filePath, string expectedEmoji, string expectedLabel)
    {
        var entry = new ClipboardEntry
        {
            ContentType = ClipboardContentType.Files,
            FilePaths = new[] { filePath }
        };

        var badge = EmojiBadgeResolver.ResolveContentBadge(entry);
        Assert.Equal(expectedEmoji, badge.Emoji);
        Assert.Equal(expectedLabel, badge.CategoryLabel);
    }

    [Theory]
    [InlineData("Code", "💻")]
    [InlineData("chrome.exe", "🌐")]
    [InlineData("WindowsTerminal", "⚡")]
    [InlineData("WeChat", "💬")]
    [InlineData("SnippingTool", "✂️")]
    [InlineData(null, "📋")]
    public void ResolveSourceAppEmoji_MapsKnownApps(string? appName, string expectedEmoji)
    {
        Assert.Equal(expectedEmoji, EmojiBadgeResolver.ResolveSourceAppEmoji(appName));
    }
}
