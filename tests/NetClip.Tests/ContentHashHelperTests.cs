using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Platform.Windows;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Unit)]
public sealed class ContentHashHelperTests
{
    [Fact]
    public void ComputeHash_IsDeterministicForText()
    {
        var p1 = new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "Hello Avalonia" };
        var p2 = new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "Hello Avalonia" };

        Assert.Equal(ContentHashHelper.ComputeHash(p1), ContentHashHelper.ComputeHash(p2));
    }

    [Fact]
    public void ComputeHash_DistinguishesTextAndFilesWithSamePathString()
    {
        var text = new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = @"C:\demo.txt" };
        var files = new ClipboardPayload { ContentType = ClipboardContentType.Files, FilePaths = new[] { @"C:\demo.txt" } };

        Assert.NotEqual(ContentHashHelper.ComputeHash(text), ContentHashHelper.ComputeHash(files));
    }

    [Fact]
    public void ComputeFilesHash_IsOrderAndCaseInsensitive()
    {
        var h1 = ContentHashHelper.ComputeFilesHash(new[] { @"C:\b.txt", @"C:\a.txt" });
        var h2 = ContentHashHelper.ComputeFilesHash(new[] { @"c:\A.TXT", @"c:\B.TXT" });

        Assert.Equal(h1, h2);
    }

    [Fact]
    public void BuildPreviewText_FormatsMultipleFilesAndLongText()
    {
        var filesPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Files,
            FilePaths = new[] { @"D:\docs\report.pdf", @"D:\docs\data.csv" }
        };
        Assert.Equal("report.pdf 等 2 个项目", ContentHashHelper.BuildPreviewText(filesPayload));

        var longText = new string('A', 400);
        var textPayload = new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = longText };
        var preview = ContentHashHelper.BuildPreviewText(textPayload, maxLength: 100);
        Assert.Equal(101, preview.Length);
        Assert.EndsWith("…", preview);
    }

    [Theory]
    [InlineData("V", 0x56u)]
    [InlineData("v", 0x56u)]
    [InlineData("F8", 0x77u)]
    [InlineData("Space", 0x20u)]
    public void VirtualKeyMapper_MapsValidKeys(string key, uint expectedVk)
    {
        Assert.True(WindowsGlobalHotkeyService.TryMapVirtualKey(key, out var vk));
        Assert.Equal(expectedVk, vk);
    }
}
