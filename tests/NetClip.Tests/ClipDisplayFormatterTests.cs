using AwesomeAssertions;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Unit)]
public sealed class ClipDisplayFormatterTests
{
    private static readonly string[] ForbiddenTechnicalTokens =
    [
        "HDROP",
        "PNG",
        "LaTeX",
        "CLI",
        "CMD",
        "XAML",
        "Shell",
        "URL",
        ".NET",
        "Avalonia",
        "SQLite",
        "WAL",
        "FTS5"
    ];

    private readonly IClipDisplayFormatter _formatter = ClipDisplayFormatter.Default;

    [Theory]
    [InlineData(AppLanguage.ZhCn)]
    [InlineData(AppLanguage.EnUs)]
    public void FormatSemanticTypeLabel_CoversEveryKind_InBothLanguages_WithoutTechnicalAbbreviations(AppLanguage language)
    {
        using var _ = Loc.BeginScopedLanguage(language);

        foreach (var kind in Enum.GetValues<SemanticClipKind>())
        {
            var label = _formatter.FormatSemanticTypeLabel(kind);

            label.Should().NotBeNullOrWhiteSpace();
            label.Should().NotStartWith("[");

            foreach (var forbidden in ForbiddenTechnicalTokens)
            {
                label.Should().NotContainEquivalentOf(
                    forbidden,
                    "SemanticClipKind.{0} in {1} must not expose '{2}'",
                    kind,
                    language,
                    forbidden);
            }
        }
    }

    [Fact]
    public void FormatSemanticTypeLabel_UsesCanonicalPlainLanguageLabels()
    {
        using (Loc.BeginScopedLanguage(AppLanguage.ZhCn))
        {
            _formatter.FormatSemanticTypeLabel(SemanticClipKind.Text).Should().Be("文本");
            _formatter.FormatSemanticTypeLabel(SemanticClipKind.Code).Should().Be("代码");
            _formatter.FormatSemanticTypeLabel(SemanticClipKind.Link).Should().Be("链接");
            _formatter.FormatSemanticTypeLabel(SemanticClipKind.Image).Should().Be("图片");
            _formatter.FormatSemanticTypeLabel(SemanticClipKind.Files).Should().Be("文件");
            _formatter.FormatSemanticTypeLabel(SemanticClipKind.Latex).Should().Be("公式");
        }

        using (Loc.BeginScopedLanguage(AppLanguage.EnUs))
        {
            _formatter.FormatSemanticTypeLabel(SemanticClipKind.Text).Should().Be("Text");
            _formatter.FormatSemanticTypeLabel(SemanticClipKind.Code).Should().Be("Code");
            _formatter.FormatSemanticTypeLabel(SemanticClipKind.Link).Should().Be("Link");
            _formatter.FormatSemanticTypeLabel(SemanticClipKind.Image).Should().Be("Image");
            _formatter.FormatSemanticTypeLabel(SemanticClipKind.Files).Should().Be("Files");
            _formatter.FormatSemanticTypeLabel(SemanticClipKind.Latex).Should().Be("Formula");
        }
    }

    [Theory]
    [InlineData("1.2.3", "v1.2.3")]
    [InlineData("v2.0.1+abc123", "v2.0.1")]
    [InlineData(" V3.4.5 ", "v3.4.5")]
    [InlineData(null, "v1.0.0")]
    [InlineData("   ", "v1.0.0")]
    public void FormatVersionLabel_NormalizesPrefixesBuildMetadataAndBlankInput(string? rawVersion, string expected)
    {
        _formatter.FormatVersionLabel(rawVersion).Should().Be(expected);
    }

    [Theory]
    [InlineData(AppLanguage.ZhCn)]
    [InlineData(AppLanguage.EnUs)]
    public void FormatInstallModeLabel_And_AboutSummary_NeverExposeRuntimeStack(AppLanguage language)
    {
        using var _ = Loc.BeginScopedLanguage(language);

        foreach (var mode in new[]
                 {
                     UpdateInstallMode.InnoUser,
                     UpdateInstallMode.InnoMachine,
                     UpdateInstallMode.Portable,
                     UpdateInstallMode.Development
                 })
        {
            var badge = _formatter.FormatInstallModeLabel(mode);
            badge.Should().NotBeNullOrWhiteSpace();
            badge.Should().NotStartWith("[");

            var summary = _formatter.FormatAboutSummary("1.4.0", mode);
            summary.Should().Contain("v1.4.0").And.Contain(badge);

            foreach (var forbidden in ForbiddenTechnicalTokens)
            {
                summary.Should().NotContainEquivalentOf(forbidden);
            }
        }

        _formatter.FormatInstallModeLabel(UpdateInstallMode.Unsupported).Should().BeEmpty();
        _formatter.FormatAboutSummary("1.4.0", null).Should().Be("v1.4.0");
        _formatter.FormatAboutSummary("1.4.0", UpdateInstallMode.Unsupported).Should().Be("v1.4.0");
    }

    [Fact]
    public void FormatClipboardRecordingStatus_MatchesDomainGlossaryInBothLanguages()
    {
        using (Loc.BeginScopedLanguage(AppLanguage.ZhCn))
        {
            _formatter.FormatClipboardRecordingStatus(isRecording: true).Should().Be("记录中");
            _formatter.FormatClipboardRecordingStatus(isRecording: false).Should().Be("已暂停");
        }

        using (Loc.BeginScopedLanguage(AppLanguage.EnUs))
        {
            _formatter.FormatClipboardRecordingStatus(isRecording: true).Should().Be("Recording");
            _formatter.FormatClipboardRecordingStatus(isRecording: false).Should().Be("Paused");
        }
    }
}
