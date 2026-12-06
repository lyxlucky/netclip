using System.Net;
using System.Text;
using AwesomeAssertions;
using CsCheck;
using NetClip.Core.Services;
using NetClip.Infrastructure.UrlPreview;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Property;

[Trait(TestCategories.Key, TestCategories.Property)]
[Trait(TestCategories.Key, TestCategories.Security)]
public sealed class UrlAndHtmlFuzzTests
{
    [Fact]
    public void UrlCanonicalizer_NeverThrowsOnArbitraryInput_AndValidUrlsAreIdempotent()
    {
        Gen.String[0, 512].Sample(raw =>
        {
            var ok = UrlCanonicalizer.TryParse(raw, out var details);
            if (ok)
            {
                details.Should().NotBeNull();
                details!.Scheme.Should().BeOneOf("http", "https");
                details.UrlHash.Should().MatchRegex("^[0-9a-f]{64}$");

                // Re-parsing the cleaned URL must also succeed and yield identical CleanUrl
                UrlCanonicalizer.TryParse(details.CleanUrl, out var reparsed).Should().BeTrue();
                reparsed!.CleanUrl.Should().Be(details.CleanUrl);
                reparsed.TrackingParamCount.Should().Be(0);
            }
        }, iter: 300);
    }

    [Fact]
    public void IpAddressSafetyValidator_NeverAllowsPrivateLoopbackOrMappedPrivateIPv4()
    {
        // RFC 1918 10.x.y.z
        Gen.Select(Gen.Byte, Gen.Byte, Gen.Byte).Sample((b1, b2, b3) =>
        {
            var v4 = new IPAddress([10, b1, b2, b3]);
            IpAddressSafetyValidator.IsPublicRoutable(v4).Should().BeFalse();
            IpAddressSafetyValidator.IsPublicRoutable(v4.MapToIPv6()).Should().BeFalse();
        }, iter: 120);

        // Loopback 127.x.y.z
        Gen.Select(Gen.Byte, Gen.Byte, Gen.Byte).Sample((b1, b2, b3) =>
        {
            var v4 = new IPAddress([127, b1, b2, b3]);
            IpAddressSafetyValidator.IsPublicRoutable(v4).Should().BeFalse();
            IpAddressSafetyValidator.IsPublicRoutable(v4.MapToIPv6()).Should().BeFalse();
        }, iter: 120);

        // Link-local / Cloud Metadata 169.254.x.y
        Gen.Select(Gen.Byte, Gen.Byte).Sample((b2, b3) =>
        {
            var v4 = new IPAddress([169, 254, b2, b3]);
            IpAddressSafetyValidator.IsPublicRoutable(v4).Should().BeFalse();
            IpAddressSafetyValidator.IsPublicRoutable(v4.MapToIPv6()).Should().BeFalse();
        }, iter: 100);

        // CGNAT 100.64.0.0/10
        Gen.Select(Gen.Int[64, 127], Gen.Byte, Gen.Byte).Sample((b1, b2, b3) =>
        {
            var v4 = new IPAddress([100, (byte)b1, b2, b3]);
            IpAddressSafetyValidator.IsPublicRoutable(v4).Should().BeFalse();
        }, iter: 100);
    }

    [Fact]
    public void HtmlMetadataExtractor_NeverThrowsOnMalformedHtml_AndEnforcesFieldLengthCaps()
    {
        var baseUri = new Uri("https://example.com/page");
        Gen.String[0, 2048].Sample(garbage =>
        {
            var html = $"<html><head><title>{garbage}</title><meta property=\"og:description\" content=\"{garbage}\"></head><body>{garbage}</body></html>";
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(html));
            var meta = HtmlMetadataExtractor.ReadAndExtractAsync(ms, "utf-8", baseUri).GetAwaiter().GetResult();

            meta.BytesRead.Should().BeLessThanOrEqualTo(HtmlMetadataExtractor.MaxHtmlBytes);
            if (meta.Title is not null)
            {
                meta.Title.Length.Should().BeLessThanOrEqualTo(HtmlMetadataExtractor.MaxTitleLength);
            }

            if (meta.Description is not null)
            {
                meta.Description.Length.Should().BeLessThanOrEqualTo(HtmlMetadataExtractor.MaxDescriptionLength);
            }
        }, iter: 100);
    }
}
