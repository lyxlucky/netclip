using System.Net;
using AwesomeAssertions;
using NetClip.Infrastructure.Updates;
using NetClip.TestKit.Fakes;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Coverage;

[Trait(TestCategories.Key, TestCategories.Unit)]
public sealed class GitHubUpdateCheckServiceTests
{
    [Fact]
    public async Task CheckForUpdatesAsync_DetectsNewerVersion_LogsEvent8001_AndSetsHeaders()
    {
        string? capturedAccept = null;
        string? capturedUserAgent = null;

        using var handler = new FakeHttpMessageHandler((req, _) =>
        {
            capturedAccept = req.Headers.Accept.ToString();
            capturedUserAgent = req.Headers.UserAgent.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {
                      "tag_name": "v2.1.0",
                      "html_url": "https://github.com/lyxlucky/netclip/releases/tag/v2.1.0",
                      "body": "Performance & testing improvements"
                    }
                    """)
            });
        });
        using var client = new HttpClient(handler);
        using var loggerProvider = new TestInMemoryLoggerProvider();
        var svc = new GitHubUpdateCheckService(
            currentVersion: "1.5.0",
            endpointUrl: "https://api.github.test/releases/latest",
            httpClient: client,
            logger: loggerProvider.CreateLogger<GitHubUpdateCheckService>());

        var result = await svc.CheckForUpdatesAsync();

        result.Succeeded.Should().BeTrue();
        result.HasUpdate.Should().BeTrue();
        result.CurrentVersion.Should().Be("1.5.0");
        result.LatestVersion.Should().Be("2.1.0");
        result.ReleaseUrl.Should().Be("https://github.com/lyxlucky/netclip/releases/tag/v2.1.0");
        result.ReleaseNotes.Should().Be("Performance & testing improvements");
        capturedAccept.Should().Contain("application/vnd.github+json");
        capturedUserAgent.Should().Contain("NetClip/1.5.0");
        loggerProvider.Entries.Should().Contain(e => e.EventId.Id == 8001);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_HandlesUpToDate_HttpErrors_InvalidJson_MissingTag_Timeout_AndNetworkException()
    {
        using var loggerProvider = new TestInMemoryLoggerProvider();
        var logger = loggerProvider.CreateLogger<GitHubUpdateCheckService>();

        // 1. Up to date (same version)
        using (var c1 = new HttpClient(FakeHttpMessageHandler.FromJson("""{"tag_name":"v1.5.0"}""")))
        {
            var svc = new GitHubUpdateCheckService("1.5.0", "https://api.github.test/latest", c1, logger);
            var res = await svc.CheckForUpdatesAsync();
            res.Succeeded.Should().BeTrue();
            res.HasUpdate.Should().BeFalse();
            res.Message.Should().Contain("最新");
        }

        // 2. HTTP 403 rate limit -> EventId 8002 logged, plain-language UI message without raw HTTP status
        using (var c2 = new HttpClient(FakeHttpMessageHandler.FromJson("{}", HttpStatusCode.Forbidden)))
        {
            var svc = new GitHubUpdateCheckService("1.5.0", "https://api.github.test/latest", c2, logger);
            var res = await svc.CheckForUpdatesAsync();
            res.Succeeded.Should().BeFalse();
            res.Message.Should().Contain("1.5.0").And.NotContain("HTTP 403");
            loggerProvider.Entries.Should().Contain(e => e.EventId.Id == 8002);
        }

        // 3. Missing tag_name -> EventId 8005 logged, plain-language UI message without tag_name
        using (var c3 = new HttpClient(FakeHttpMessageHandler.FromJson("""{"html_url":"https://example.com"}""")))
        {
            var svc = new GitHubUpdateCheckService("1.5.0", "https://api.github.test/latest", c3, logger);
            var res = await svc.CheckForUpdatesAsync();
            res.Succeeded.Should().BeFalse();
            res.Message.Should().NotBeNullOrWhiteSpace().And.NotContain("tag_name");
            loggerProvider.Entries.Should().Contain(e => e.EventId.Id == 8005);
        }

        // 4. Malformed JSON -> EventId 8005 logged, plain-language UI message without JSON jargon
        using (var c4 = new HttpClient(FakeHttpMessageHandler.FromJson("{not-valid-json")))
        {
            var svc = new GitHubUpdateCheckService("1.5.0", "https://api.github.test/latest", c4, logger);
            var res = await svc.CheckForUpdatesAsync();
            res.Succeeded.Should().BeFalse();
            res.Message.Should().NotBeNullOrWhiteSpace().And.NotContain("JSON");
        }

        // 5. Internal timeout (OperationCanceledException while caller token not cancelled) -> EventId 8003
        using (var c5 = new HttpClient(new FakeHttpMessageHandler((_, _) => throw new TaskCanceledException("simulated timeout"))))
        {
            var svc = new GitHubUpdateCheckService("1.5.0", "https://api.github.test/latest", c5, logger);
            var res = await svc.CheckForUpdatesAsync();
            res.Succeeded.Should().BeFalse();
            res.Message.Should().Contain("超时").And.NotContain("simulated timeout");
            loggerProvider.Entries.Should().Contain(e => e.EventId.Id == 8003);
        }

        // 6. Network exception -> EventId 8004 logged with exception, UI hides raw exception text
        using (var c6 = new HttpClient(new FakeHttpMessageHandler((_, _) => throw new HttpRequestException("dns failed"))))
        {
            var svc = new GitHubUpdateCheckService("1.5.0", "https://api.github.test/latest", c6, logger);
            var res = await svc.CheckForUpdatesAsync();
            res.Succeeded.Should().BeFalse();
            res.Message.Should().NotBeNullOrWhiteSpace().And.NotContain("dns failed");
            loggerProvider.Entries.Should().Contain(e => e.EventId.Id == 8004 && e.Exception is HttpRequestException);
        }
    }

    [Theory]
    [InlineData("2.0.0", "1.9.9", 1)]
    [InlineData("1.2.0", "1.1.9", 1)]
    [InlineData("1.2.4", "1.2.3", 1)]
    [InlineData("1.2.3", "1.2.3-rc.1", 1)]
    [InlineData("1.2.3-beta.1", "1.2.3", -1)]
    [InlineData("1.2.3-beta.2", "1.2.3-beta.1", 1)]
    [InlineData("v1.2.3+abc123", "1.2.3", 0)]
    public void CompareSemVer_And_NormalizeVersion_HandlePreReleasesAndBuildMetadata(
        string left,
        string right,
        int expectedSign)
    {
        var cmp = GitHubUpdateCheckService.CompareSemVer(left, right);
        Math.Sign(cmp).Should().Be(expectedSign);
    }

    [Theory]
    [InlineData(null, "1.0.0")]
    [InlineData("   ", "1.0.0")]
    [InlineData("v", "1.0.0")]
    [InlineData("V2.3.4+commit99", "2.3.4")]
    [InlineData(" 1.0.0-alpha.1+meta ", "1.0.0-alpha.1")]
    public void NormalizeVersion_CleansPrefixBuildMetadataAndFallbacks(string? raw, string expected)
    {
        GitHubUpdateCheckService.NormalizeVersion(raw).Should().Be(expected);
    }
}
