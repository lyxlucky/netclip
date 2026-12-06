using System.Buffers.Binary;
using System.Text;
using AwesomeAssertions;
using CsCheck;
using NetClip.Infrastructure.UrlPreview;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Traits;
using SkiaSharp;
using Xunit;

namespace NetClip.Tests.Coverage;

[Trait(TestCategories.Key, TestCategories.Unit)]
[Trait(TestCategories.Key, TestCategories.Security)]
public sealed class PreviewImageSanitizerTests
{
    [Fact]
    public void RejectsEmpty_Oversized_SvgContentType_SvgPayload_AndUnknownMagic()
    {
        PreviewImageSanitizer.SanitizeAndReencode([], "image/png", isFavicon: false)
            .RejectionReason.Should().Be("empty_payload");

        PreviewImageSanitizer.SanitizeAndReencode(new byte[PreviewImageSanitizer.MaxFaviconBytes + 1], "image/png", isFavicon: true)
            .RejectionReason.Should().Be("oversized");

        PreviewImageSanitizer.SanitizeAndReencode(new byte[PreviewImageSanitizer.MaxThumbnailBytes + 1], "image/png", isFavicon: false)
            .RejectionReason.Should().Be("oversized");

        var validPng = TestPngFactory.CreateSolidPng(16, 16);
        PreviewImageSanitizer.SanitizeAndReencode(validPng, "image/svg+xml", isFavicon: false)
            .RejectionReason.Should().Be("svg_blocked");

        var rawSvg = Encoding.UTF8.GetBytes("  <svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>");
        PreviewImageSanitizer.SanitizeAndReencode(rawSvg, "image/png", isFavicon: false)
            .RejectionReason.Should().Be("svg_blocked");

        var xmlSvg = Encoding.UTF8.GetBytes("\uFEFF<?xml version=\"1.0\"?><svg viewBox=\"0 0 10 10\"/>");
        PreviewImageSanitizer.SanitizeAndReencode(xmlSvg, "application/octet-stream", isFavicon: true)
            .RejectionReason.Should().Be("svg_blocked");

        var randomBinary = Encoding.UTF8.GetBytes("NOT_AN_IMAGE_PAYLOAD_1234567890");
        PreviewImageSanitizer.SanitizeAndReencode(randomBinary, "image/png", isFavicon: false)
            .RejectionReason.Should().Be("invalid_magic");
    }

    [Fact]
    public void BlocksPngPixelBombsAndInvalidDimensionsBeforeDecoding()
    {
        // Craft a minimal 24-byte PNG header with IHDR claiming 5000x5000 (> MaxSourceDimension)
        var bombHeader = BuildFakePngHeader(5000, 5000);
        var bombRes = PreviewImageSanitizer.SanitizeAndReencode(bombHeader, "image/png", isFavicon: false);
        bombRes.Succeeded.Should().BeFalse();
        bombRes.RejectionReason.Should().Be("pixel_bomb");

        // 4096 x 4096 = 16,777,216 pixels > MaxSourcePixels (16,000,000)
        var areaBomb = BuildFakePngHeader(4096, 4096);
        PreviewImageSanitizer.SanitizeAndReencode(areaBomb, "image/png", isFavicon: false)
            .RejectionReason.Should().Be("pixel_bomb");

        // Zero / negative dimensions rejected immediately
        var zeroDim = BuildFakePngHeader(0, 100);
        PreviewImageSanitizer.SanitizeAndReencode(zeroDim, "image/png", isFavicon: false)
            .RejectionReason.Should().Be("invalid_dimensions");

        // Corrupted PNG with valid magic + normal IHDR dimensions fails cleanly during SKCodec decode
        var corruptPng = BuildFakePngHeader(32, 32);
        var corruptRes = PreviewImageSanitizer.SanitizeAndReencode(corruptPng, "image/png", isFavicon: false);
        corruptRes.Succeeded.Should().BeFalse();
        corruptRes.RejectionReason.Should().BeOneOf("decode_failed", "decode_exception");
    }

    [Fact]
    public void ReencodesPngJpegWebPAndPngInIco_WithDownsamplingAndFaviconSquaring()
    {
        // 1. Small PNG thumbnail preserves original dimensions
        var smallPng = TestPngFactory.CreateSolidPng(120, 80);
        var rSmall = PreviewImageSanitizer.SanitizeAndReencode(smallPng, "image/png", isFavicon: false);
        rSmall.Succeeded.Should().BeTrue();
        rSmall.Width.Should().Be(120);
        rSmall.Height.Should().Be(80);
        rSmall.PngBytes.Should().NotBeNull();
        rSmall.PngBytes![0..4].Should().Equal(0x89, 0x50, 0x4E, 0x47);

        // 2. Large JPEG thumbnail is downsampled proportionally within 480x320
        var largeJpeg = EncodeFormat(SKEncodedImageFormat.Jpeg, 960, 640);
        var rJpeg = PreviewImageSanitizer.SanitizeAndReencode(largeJpeg, "image/jpeg", isFavicon: false);
        rJpeg.Succeeded.Should().BeTrue();
        rJpeg.Width.Should().Be(480);
        rJpeg.Height.Should().Be(320);

        // 3. WebP image is decoded and re-encoded to clean PNG
        var webpBytes = EncodeFormat(SKEncodedImageFormat.Webp, 200, 100);
        var rWebp = PreviewImageSanitizer.SanitizeAndReencode(webpBytes, "image/webp", isFavicon: false);
        rWebp.Succeeded.Should().BeTrue();
        rWebp.Width.Should().Be(200);
        rWebp.Height.Should().Be(100);

        // 4. Favicon is normalized to 32x32
        var rFav = PreviewImageSanitizer.SanitizeAndReencode(smallPng, "image/png", isFavicon: true);
        rFav.Succeeded.Should().BeTrue();
        rFav.Width.Should().Be(PreviewImageSanitizer.TargetFaviconSize);
        rFav.Height.Should().Be(PreviewImageSanitizer.TargetFaviconSize);

        // 5. Modern PNG-in-ICO container extracts embedded PNG and normalizes to 32x32
        var icoContainer = WrapPngInIco(TestPngFactory.CreateTransparentPng(48, 48));
        var rIco = PreviewImageSanitizer.SanitizeAndReencode(icoContainer, "image/x-icon", isFavicon: true);
        rIco.Succeeded.Should().BeTrue();
        rIco.Width.Should().Be(32);
        rIco.Height.Should().Be(32);

        // 6. Malformed GIF magic fails safely without throwing
        var badGif = Encoding.ASCII.GetBytes("GIF89a\x01\x00\x01\x00CORRUPTED");
        var rGif = PreviewImageSanitizer.SanitizeAndReencode(badGif, "image/gif", isFavicon: false);
        rGif.Succeeded.Should().BeFalse();

        // 7. Truncated ICO (<22 bytes) fails safely without throwing
        byte[] truncatedIco = [0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x10, 0x10];
        PreviewImageSanitizer.SanitizeAndReencode(truncatedIco, "image/x-icon", isFavicon: true)
            .Succeeded.Should().BeFalse();
    }

    [Fact]
    [Trait(TestCategories.Key, TestCategories.Property)]
    public void SanitizeAndReencode_NeverThrowsOnArbitraryFuzzPayloads()
    {
        Gen.Select(Gen.Byte.Array[0, 512], Gen.Bool).Sample((payload, isFavicon) =>
        {
            var result = PreviewImageSanitizer.SanitizeAndReencode(payload, "application/octet-stream", isFavicon);
            result.Should().NotBeNull();
            if (result.Succeeded)
            {
                result.PngBytes.Should().NotBeNullOrEmpty();
                result.Width.Should().BeGreaterThan(0);
                result.Height.Should().BeGreaterThan(0);
            }
            else
            {
                result.RejectionReason.Should().NotBeNullOrWhiteSpace();
            }
        }, iter: 150);
    }

    private static byte[] BuildFakePngHeader(int width, int height)
    {
        var buf = new byte[32];
        byte[] sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        sig.CopyTo(buf, 0);
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(8, 4), 13);
        buf[12] = (byte)'I';
        buf[13] = (byte)'H';
        buf[14] = (byte)'D';
        buf[15] = (byte)'R';
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(16, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(20, 4), height);
        return buf;
    }

    private static byte[] EncodeFormat(SKEncodedImageFormat format, int width, int height)
    {
        using var bmp = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        bmp.Erase(new SKColor(0x25, 0x63, 0xEB, 0xFF));
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(format, 90);
        return data.ToArray();
    }

    private static byte[] WrapPngInIco(byte[] pngBytes)
    {
        // Standard ICONDIR (6 bytes) + 1 ICONDIRENTRY (16 bytes) + PNG payload
        var ico = new byte[22 + pngBytes.Length];
        ico[2] = 0x01; // type = ICO
        ico[4] = 0x01; // count = 1
        ico[6] = 48;   // width
        ico[7] = 48;   // height
        BinaryPrimitives.WriteInt32LittleEndian(ico.AsSpan(14, 4), pngBytes.Length);
        BinaryPrimitives.WriteInt32LittleEndian(ico.AsSpan(18, 4), 22);
        Buffer.BlockCopy(pngBytes, 0, ico, 22, pngBytes.Length);
        return ico;
    }
}
