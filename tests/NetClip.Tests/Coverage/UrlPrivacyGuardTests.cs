using AwesomeAssertions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Coverage;

[Trait(TestCategories.Key, TestCategories.Unit)]
[Trait(TestCategories.Key, TestCategories.Security)]
public sealed class UrlPrivacyGuardTests
{
    [Theory]
    [InlineData("token", "abc", true)]
    [InlineData("access_token", "xyz", true)]
    [InlineData("X-Amz-Signature", "deadbeef", true)]
    [InlineData("custom_secret", "123", true)]
    [InlineData("partner_apikey", "k", true)]
    [InlineData("webhook_signature", "s", true)]
    [InlineData("q", "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.sig", true)]
    [InlineData("page", "2", false)]
    [InlineData("lang", "zh-CN", false)]
    public void IsSensitiveParam_ClassifiesSensitiveKeysAndJwtValues(string key, string value, bool expected)
    {
        UrlPrivacyGuard.IsSensitiveParam(key, value).Should().Be(expected);
    }

    [Theory]
    [InlineData("localhost", true)]
    [InlineData("LOCALHOST.", true)]
    [InlineData("ip6-loopback", true)]
    [InlineData("intranet", true)]
    [InlineData("nas.local", true)]
    [InlineData("api.corp.internal", true)]
    [InlineData("printer.lan", true)]
    [InlineData("router.home.arpa", true)]
    [InlineData("service.localdomain", true)]
    [InlineData("wiki.intranet", true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("github.com", false)]
    [InlineData("docs.avaloniaui.net", false)]
    [InlineData("127.0.0.1", false)] // IP literals are delegated to IpAddressSafetyValidator
    [InlineData("[::1]", false)]
    public void IsPrivateOrLocalHostname_DetectsLocalAndPrivateDomainPatterns(string host, bool expected)
    {
        UrlPrivacyGuard.IsPrivateOrLocalHostname(host).Should().Be(expected);
    }

    [Theory]
    [InlineData("mail.google.com", new[] { "mail.google.com" }, true)]
    [InlineData("MAIL.GOOGLE.COM.", new[] { "mail.google.com" }, true)]
    [InlineData("sub.corp.local", new[] { "*.corp.local" }, true)]
    [InlineData("corp.local", new[] { "*.corp.local" }, true)]
    [InlineData("evilcorp.local", new[] { "*.corp.local" }, false)]
    [InlineData("github.com", new[] { "mail.google.com", "*.corp.local" }, false)]
    public void MatchesIgnoredDomain_SupportsExactAndWildcardRules(string host, string[] rules, bool expected)
    {
        UrlPrivacyGuard.MatchesIgnoredDomain(host, rules).Should().Be(expected);
    }

    [Fact]
    public void Evaluate_EnforcesPrecedence_IgnoredDomain_ThenPrivateNetwork_ThenSensitiveParam_WithOverride()
    {
        using var loggerProvider = new TestInMemoryLoggerProvider();
        var logger = loggerProvider.CreateLogger("UrlPrivacyGuardTests");

        var settings = AppSettingsBuilder.Default()
            .WithUrlPreview(UrlPreviewFetchMode.OnSelect, "blocked.example.com", "*.corp.example")
            .With(s => s with { UrlPreviewBlockPrivateNetworks = true, UrlPreviewSkipSensitiveUrls = true })
            .Build();

        // 1. Ignored domain cannot be manually overridden
        UrlCanonicalizer.TryParse("https://blocked.example.com/docs", out var ignoredUrl).Should().BeTrue();
        var d1 = UrlPrivacyGuard.Evaluate(ignoredUrl!, settings, allowSensitiveOverride: true, logger);
        d1.Allowed.Should().BeFalse();
        d1.BlockedReason.Should().Be("ignored_domain");
        d1.CanManualOverride.Should().BeFalse();

        // 2. Private domain cannot be manually overridden
        UrlCanonicalizer.TryParse("https://portal.corp.internal/dashboard", out var privateUrl).Should().BeTrue();
        var d2 = UrlPrivacyGuard.Evaluate(privateUrl!, settings, allowSensitiveOverride: true, logger);
        d2.Allowed.Should().BeFalse();
        d2.BlockedReason.Should().Be("private_network");
        d2.CanManualOverride.Should().BeFalse();

        // 3. Sensitive path / query param blocks by default but allows explicit manual override
        UrlCanonicalizer.TryParse("https://example.com/reset-password?user=alice", out var sensitivePathUrl).Should().BeTrue();
        var d3 = UrlPrivacyGuard.Evaluate(sensitivePathUrl!, settings, allowSensitiveOverride: false, logger);
        d3.Allowed.Should().BeFalse();
        d3.BlockedReason.Should().Be("sensitive_query_param");
        d3.CanManualOverride.Should().BeTrue();

        var d3Override = UrlPrivacyGuard.Evaluate(sensitivePathUrl!, settings, allowSensitiveOverride: true, logger);
        d3Override.Allowed.Should().BeTrue();

        // 4. Clean public URL is allowed
        UrlCanonicalizer.TryParse("https://github.com/AvaloniaUI/Avalonia", out var safeUrl).Should().BeTrue();
        var d4 = UrlPrivacyGuard.Evaluate(safeUrl!, settings, allowSensitiveOverride: false, logger);
        d4.Allowed.Should().BeTrue();
        d4.BlockedReason.Should().BeEmpty();

        // Never-Log check: query values / sensitive path never leaked into policy log
        loggerProvider.ContainsText("reset-password").Should().BeFalse();
        loggerProvider.ContainsText("alice").Should().BeFalse();
    }

    [Fact]
    public void HasSensitivePathOrJwt_DetectsJwtInFragmentAndMagicLinkSegments()
    {
        const string jwt = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiI5OTkifQ.signature123";
        UrlCanonicalizer.TryParse($"https://example.com/app#{jwt}", out var fragJwt).Should().BeTrue();
        UrlPrivacyGuard.HasSensitivePathOrJwt(fragJwt!).Should().BeTrue();

        UrlCanonicalizer.TryParse("https://example.com/auth/magic-link/abc", out var magic).Should().BeTrue();
        UrlPrivacyGuard.HasSensitivePathOrJwt(magic!).Should().BeTrue();

        UrlCanonicalizer.TryParse("https://example.com/newsletter/unsubscribe", out var unsub).Should().BeTrue();
        UrlPrivacyGuard.HasSensitivePathOrJwt(unsub!).Should().BeTrue();

        UrlCanonicalizer.TryParse("https://example.com/docs/getting-started", out var normal).Should().BeTrue();
        UrlPrivacyGuard.HasSensitivePathOrJwt(normal!).Should().BeFalse();
    }
}
