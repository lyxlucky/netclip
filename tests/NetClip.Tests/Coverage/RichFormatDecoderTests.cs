using System.Text;
using AwesomeAssertions;
using CsCheck;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Coverage;

[Trait(TestCategories.Key, TestCategories.Unit)]
public sealed class RichFormatDecoderTests
{
    [Fact]
    public void DecodeBestRichSource_HandlesEmpty_HtmlPriority_RtfFallback_AndCustomFormat()
    {
        // Empty list
        var empty = RichFormatDecoder.DecodeBestRichSource([]);
        empty.FormatLabel.Should().Be("HTML 源码");
        empty.SourceText.Should().BeEmpty();

        // HTML wins over RTF when both are present
        var htmlBytes = Encoding.UTF8.GetBytes("<html><body><!--StartFragment--><b>Hello</b><!--EndFragment--></body></html>\0\0");
        var rtfBytes = Encoding.UTF8.GetBytes(@"{\rtf1\ansi Hello}\0");
        var both = RichFormatDecoder.DecodeBestRichSource([
            new ClipboardFormatData(ClipboardFormatNames.Rtf, rtfBytes),
            new ClipboardFormatData(ClipboardFormatNames.Html, htmlBytes)
        ]);
        both.FormatLabel.Should().Be("HTML 源码");
        both.SourceText.Should().Be("<b>Hello</b>");

        // Falls back to RTF when HTML is absent or empty
        var rtfOnly = RichFormatDecoder.DecodeBestRichSource([
            new ClipboardFormatData(ClipboardFormatNames.Html, []),
            new ClipboardFormatData(ClipboardFormatNames.Rtf, Encoding.UTF8.GetBytes("{\\rtf1\\ansi World}\0"))
        ]);
        rtfOnly.FormatLabel.Should().Be("RTF 源码");
        rtfOnly.SourceText.Should().Be(@"{\rtf1\ansi World}");

        // Falls back to first unknown custom format
        var custom = RichFormatDecoder.DecodeBestRichSource([
            new ClipboardFormatData("CustomXML", Encoding.UTF8.GetBytes("<node>42</node>\0\0"))
        ]);
        custom.FormatLabel.Should().Be("CustomXML");
        custom.SourceText.Should().Be("<node>42</node>");

        // All-null custom payload decodes cleanly to empty string
        var allNull = RichFormatDecoder.DecodeBestRichSource([
            new ClipboardFormatData("EmptyCustom", [0, 0, 0])
        ]);
        allNull.SourceText.Should().BeEmpty();
    }

    [Fact]
    public void DecodeHtmlFragment_SupportsByteOffsets_StartHtmlFallback_AndMalformedHeaders()
    {
        // Empty and null-only byte arrays
        RichFormatDecoder.DecodeHtmlFragment([]).Should().BeEmpty();
        RichFormatDecoder.DecodeHtmlFragment([0, 0, 0]).Should().BeEmpty();

        // 1. CF_HTML StartFragment / EndFragment byte offsets (without comment markers)
        const string fragBody = "<p>Offset Fragment</p>";
        var headerPrefix = "Version:0.9\r\nStartHTML:000000000\r\nEndHTML:000000000\r\nStartFragment:000000000\r\nEndFragment:000000000\r\n";
        var startFrag = Encoding.UTF8.GetByteCount(headerPrefix);
        var endFrag = startFrag + Encoding.UTF8.GetByteCount(fragBody);
        var cfHtmlWithFragOffsets =
            $"Version:0.9\r\nStartHTML:000000000\r\nEndHTML:000000000\r\nStartFragment:{startFrag:D9}\r\nEndFragment:{endFrag:D9}\r\n{fragBody}";
        RichFormatDecoder.DecodeHtmlFragment(Encoding.UTF8.GetBytes(cfHtmlWithFragOffsets))
            .Should().Be(fragBody);

        // 2. CF_HTML StartHTML / EndHTML fallback when StartFragment/EndFragment are missing or invalid
        const string htmlBody = "<html><body>Full HTML Body</body></html>";
        var htmlHeaderPrefix = "Version:0.9\r\nStartHTML:000000000\r\nEndHTML:000000000\r\nStartFragment:999999999\r\nEndFragment:000000001\r\n";
        var startHtml = Encoding.UTF8.GetByteCount(htmlHeaderPrefix);
        var endHtml = startHtml + Encoding.UTF8.GetByteCount(htmlBody);
        var cfHtmlWithHtmlOffsets =
            $"Version:0.9\r\nStartHTML:{startHtml:D9}\r\nEndHTML:{endHtml:D9}\r\nStartFragment:999999999\r\nEndFragment:000000001\r\n{htmlBody}";
        RichFormatDecoder.DecodeHtmlFragment(Encoding.UTF8.GetBytes(cfHtmlWithHtmlOffsets))
            .Should().Be(htmlBody);

        // 3. Plain HTML without CF_HTML headers or markers falls back to trimmed full text
        RichFormatDecoder.DecodeHtmlFragment(Encoding.UTF8.GetBytes("  <div>Raw</div>  "))
            .Should().Be("<div>Raw</div>");

        // 4. Broken StartFragment marker without EndFragment falls back gracefully
        RichFormatDecoder.DecodeHtmlFragment(Encoding.UTF8.GetBytes("<!--StartFragment--><span>Unclosed</span>"))
            .Should().Contain("<span>Unclosed</span>");

        // 5. Negative / non-numeric offset headers are ignored safely
        RichFormatDecoder.DecodeHtmlFragment(Encoding.UTF8.GetBytes("StartFragment:-5\r\nEndFragment:abc\r\nHello"))
            .Should().Contain("Hello");
    }

    [Fact]
    [Trait(TestCategories.Key, TestCategories.Property)]
    public void DecodeHtmlFragment_NeverThrowsOnArbitraryBytes()
    {
        Gen.Byte.Array[0, 1024].Sample(bytes =>
        {
            var decoded = RichFormatDecoder.DecodeHtmlFragment(bytes);
            decoded.Should().NotBeNull();
        }, iter: 200);
    }
}
