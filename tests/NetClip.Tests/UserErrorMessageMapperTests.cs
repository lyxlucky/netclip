using AwesomeAssertions;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Unit)]
public sealed class UserErrorMessageMapperTests
{
    private static readonly string[] ForbiddenTechnicalTerms =
    [
        "SHA-256",
        "SHA256",
        "PE ",
        "PE文件",
        "PE 文件",
        "tag_name",
        "HTTP ",
        "JSON",
        "白名单",
        "allowlist",
        "dotnet.exe",
        "portable.flag",
        "UAC",
        "0x",
        "SQLite"
    ];

    private readonly IUserErrorMessageMapper _mapper = UserErrorMessageMapper.Default;

    [Theory]
    [InlineData(AppLanguage.ZhCn)]
    [InlineData(AppLanguage.EnUs)]
    public void MapUpdateError_CoversEveryErrorKind_InBothLanguages_WithoutTechnicalLeakage(AppLanguage language)
    {
        using var _ = Loc.BeginScopedLanguage(language);

        foreach (var kind in Enum.GetValues<UpdateErrorKind>())
        {
            var message = _mapper.MapUpdateError(kind, currentVersion: "1.2.3");

            message.Should().NotBeNullOrWhiteSpace("UpdateErrorKind.{0} must map to a user-facing message", kind);
            message.Should().NotStartWith("[", "every mapped message must resolve to a real localization entry");

            foreach (var forbidden in ForbiddenTechnicalTerms)
            {
                message.Should().NotContainEquivalentOf(
                    forbidden,
                    "UpdateErrorKind.{0} in {1} must not expose technical jargon '{2}'",
                    kind,
                    language,
                    forbidden);
            }
        }
    }

    [Fact]
    public void MapUpdateError_ProducesDistinctLocalizedGuidance_ForZhCnAndEnUs()
    {
        string zhTimeout;
        string enTimeout;
        string zhVerify;
        string enVerify;

        using (Loc.BeginScopedLanguage(AppLanguage.ZhCn))
        {
            zhTimeout = _mapper.MapUpdateError(UpdateErrorKind.CheckTimeout, "1.2.3");
            zhVerify = _mapper.MapUpdateError(UpdateErrorKind.VerificationFailed);
        }

        using (Loc.BeginScopedLanguage(AppLanguage.EnUs))
        {
            enTimeout = _mapper.MapUpdateError(UpdateErrorKind.CheckTimeout, "1.2.3");
            enVerify = _mapper.MapUpdateError(UpdateErrorKind.VerificationFailed);
        }

        zhTimeout.Should().Contain("1.2.3").And.Contain("超时");
        enTimeout.Should().Contain("1.2.3").And.ContainEquivalentOf("timed out");
        zhVerify.Should().Contain("校验").And.NotContain("SHA-256");
        enVerify.Should().ContainEquivalentOf("verify").And.NotContainEquivalentOf("SHA-256");
    }

    [Theory]
    [InlineData(AppLanguage.ZhCn)]
    [InlineData(AppLanguage.EnUs)]
    public void MapUnhandledException_And_ActionFailures_NeverLeakRawExceptionText(AppLanguage language)
    {
        using var _ = Loc.BeginScopedLanguage(language);
        const string rawSecretError = "RAW_INTERNAL_SOCKET_ERR_0x80070005_STACK_TRACE";
        var ex = new InvalidOperationException(rawSecretError);

        var unhandled = _mapper.MapUnhandledException(ex);
        var actionFailure = _mapper.MapActionFailure("Open Window", ex);
        var restartFailure = _mapper.MapAutoRestartFailure(ex);
        var dittoFailure = _mapper.MapDittoImportFailure(ex);
        var openLinkFailure = _mapper.MapExternalOpenFailure(isUrl: true);
        var openFolderFailure = _mapper.MapExternalOpenFailure(isUrl: false);

        foreach (var msg in new[] { unhandled, actionFailure, restartFailure, dittoFailure, openLinkFailure, openFolderFailure })
        {
            msg.Should().NotBeNullOrWhiteSpace();
            msg.Should().NotContain(rawSecretError, "raw exception messages belong in logs, never in UI strings");
            msg.Should().NotStartWith("[");
        }

        actionFailure.Should().Contain("Open Window");
        openLinkFailure.Should().NotBe(openFolderFailure);
    }

    [Fact]
    public void MapActionFailure_FallsBackToUnhandledMessage_WhenActionLabelIsBlank()
    {
        using var _ = Loc.BeginScopedLanguage(AppLanguage.ZhCn);
        var ex = new InvalidOperationException("RAW_BOOM");

        var msg = _mapper.MapActionFailure("   ", ex);

        msg.Should().Be(_mapper.MapUnhandledException(ex));
        msg.Should().NotContain("RAW_BOOM");
    }
}
