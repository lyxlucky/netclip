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
        "CF_HDROP",
        "PNG",
        "LaTeX",
        "CLI",
        "CMD",
        "XAML",
        "Shell",
        "URL",
        "HTML+RTF",
        "HTML",
        "RTF",
        "AES-256",
        "UTF-8",
        "application/x-tex",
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

    [Theory]
    [InlineData(AppLanguage.ZhCn)]
    [InlineData(AppLanguage.EnUs)]
    public void FormatClipBadgeLabel_CoversAllEntryCategoriesAndRichText_WithoutTechnicalAbbreviations(AppLanguage language)
    {
        using var _ = Loc.BeginScopedLanguage(language);

        var samples = new[]
        {
            new ClipboardEntry { ContentType = ClipboardContentType.Text, SemanticKind = SemanticClipKind.Text, TextContent = "Hello" },
            new ClipboardEntry
            {
                ContentType = ClipboardContentType.Text,
                SemanticKind = SemanticClipKind.Text,
                TextContent = "Formatted text",
                AvailableFormats = [ClipboardFormatNames.Html, ClipboardFormatNames.Rtf]
            },
            new ClipboardEntry { ContentType = ClipboardContentType.Text, SemanticKind = SemanticClipKind.Code, TextContent = "SELECT * FROM clips" },
            new ClipboardEntry { ContentType = ClipboardContentType.Text, SemanticKind = SemanticClipKind.Code, TextContent = "<Window />" },
            new ClipboardEntry { ContentType = ClipboardContentType.Text, SemanticKind = SemanticClipKind.Json, TextContent = "{\"ok\":true}" },
            new ClipboardEntry { ContentType = ClipboardContentType.Text, SemanticKind = SemanticClipKind.Cli, TextContent = "git status" },
            new ClipboardEntry { ContentType = ClipboardContentType.Text, SemanticKind = SemanticClipKind.Link, TextContent = "https://example.com" },
            new ClipboardEntry { ContentType = ClipboardContentType.Text, SemanticKind = SemanticClipKind.Latex, TextContent = @"$$E=mc^2$$" },
            new ClipboardEntry { ContentType = ClipboardContentType.Image, SemanticKind = SemanticClipKind.Image },
            new ClipboardEntry { ContentType = ClipboardContentType.Files, SemanticKind = SemanticClipKind.Files, FilePaths = [@"C:\temp\a.txt"] },
            new ClipboardEntry { ContentType = ClipboardContentType.Text, SemanticKind = SemanticClipKind.Text, IsFromLan = true, TextContent = "From peer" }
        };

        foreach (var entry in samples)
        {
            var badge = _formatter.FormatClipBadgeLabel(entry, includeLanSyncBadge: true);
            badge.Should().NotBeNullOrWhiteSpace();
            badge.Should().NotStartWith("[");
            badge.Should().NotBe("TEXT");

            foreach (var forbidden in ForbiddenTechnicalTokens)
            {
                badge.Should().NotContainEquivalentOf(forbidden);
            }
        }
    }

    [Fact]
    public void FormatClipBadgeLabel_ReturnsExpectedBilingualPlainLabels()
    {
        var plainText = new ClipboardEntry { ContentType = ClipboardContentType.Text, SemanticKind = SemanticClipKind.Text };
        var richText = new ClipboardEntry
        {
            ContentType = ClipboardContentType.Text,
            SemanticKind = SemanticClipKind.Text,
            AvailableFormats = [ClipboardFormatNames.Html, ClipboardFormatNames.Rtf]
        };
        var image = new ClipboardEntry { ContentType = ClipboardContentType.Image, SemanticKind = SemanticClipKind.Image };
        var link = new ClipboardEntry { ContentType = ClipboardContentType.Text, SemanticKind = SemanticClipKind.Link };
        var files = new ClipboardEntry { ContentType = ClipboardContentType.Files, SemanticKind = SemanticClipKind.Files };
        var formula = new ClipboardEntry { ContentType = ClipboardContentType.Text, SemanticKind = SemanticClipKind.Latex };
        var code = new ClipboardEntry { ContentType = ClipboardContentType.Text, SemanticKind = SemanticClipKind.Code };
        var lanClip = new ClipboardEntry { ContentType = ClipboardContentType.Text, SemanticKind = SemanticClipKind.Text, IsFromLan = true };

        using (Loc.BeginScopedLanguage(AppLanguage.ZhCn))
        {
            _formatter.FormatClipBadgeLabel(plainText).Should().Be("文本");
            _formatter.FormatClipBadgeLabel(richText).Should().Be("富文本");
            _formatter.FormatClipBadgeLabel(image).Should().Be("图片");
            _formatter.FormatClipBadgeLabel(link).Should().Be("链接");
            _formatter.FormatClipBadgeLabel(files).Should().Be("文件");
            _formatter.FormatClipBadgeLabel(formula).Should().Be("公式");
            _formatter.FormatClipBadgeLabel(code).Should().Be("代码");
            _formatter.FormatClipBadgeLabel(lanClip, includeLanSyncBadge: true).Should().Be("同步");
            _formatter.FormatClipBadgeLabel(lanClip, includeLanSyncBadge: false).Should().Be("文本");
        }

        using (Loc.BeginScopedLanguage(AppLanguage.EnUs))
        {
            _formatter.FormatClipBadgeLabel(plainText).Should().Be("Text");
            _formatter.FormatClipBadgeLabel(richText).Should().Be("Rich Text");
            _formatter.FormatClipBadgeLabel(image).Should().Be("Image");
            _formatter.FormatClipBadgeLabel(link).Should().Be("Link");
            _formatter.FormatClipBadgeLabel(files).Should().Be("Files");
            _formatter.FormatClipBadgeLabel(formula).Should().Be("Formula");
            _formatter.FormatClipBadgeLabel(code).Should().Be("Code");
            _formatter.FormatClipBadgeLabel(lanClip, includeLanSyncBadge: true).Should().Be("Sync");
            _formatter.FormatClipBadgeLabel(lanClip, includeLanSyncBadge: false).Should().Be("Text");
        }
    }

    [Fact]
    public void FormatRichFormatBadge_ReturnsPlainRichTextLabelOrEmpty()
    {
        var htmlAndRtf = new ClipboardEntry { AvailableFormats = [ClipboardFormatNames.Html, ClipboardFormatNames.Rtf] };
        var htmlOnly = new ClipboardEntry { AvailableFormats = [ClipboardFormatNames.Html] };
        var rtfOnly = new ClipboardEntry { AvailableFormats = [ClipboardFormatNames.Rtf] };
        var plain = new ClipboardEntry { AvailableFormats = [ClipboardFormatNames.UnicodeText] };

        using (Loc.BeginScopedLanguage(AppLanguage.ZhCn))
        {
            _formatter.FormatRichFormatBadge(htmlAndRtf).Should().Be("富文本");
            _formatter.FormatRichFormatBadge(htmlOnly).Should().Be("富文本");
            _formatter.FormatRichFormatBadge(rtfOnly).Should().Be("富文本");
            _formatter.FormatRichFormatBadge(plain).Should().BeEmpty();
        }

        using (Loc.BeginScopedLanguage(AppLanguage.EnUs))
        {
            _formatter.FormatRichFormatBadge(htmlAndRtf).Should().Be("Rich Text");
            _formatter.FormatRichFormatBadge(htmlOnly).Should().Be("Rich Text");
            _formatter.FormatRichFormatBadge(rtfOnly).Should().Be("Rich Text");
            _formatter.FormatRichFormatBadge(plain).Should().BeEmpty();
        }
    }

    [Fact]
    public void FormatQuickPasteRecordingStatus_And_LanSyncStatusBadge_ArePlainLanguageAndBilingual()
    {
        using (Loc.BeginScopedLanguage(AppLanguage.ZhCn))
        {
            _formatter.FormatQuickPasteRecordingStatus(isRecording: true).Should().Be("自动记录中");
            _formatter.FormatQuickPasteRecordingStatus(isRecording: false).Should().Be("已暂停记录");
            _formatter.FormatLanSyncStatusBadge(isLanSyncActive: true).Should().Be("已加密");
            _formatter.FormatLanSyncStatusBadge(isLanSyncActive: false).Should().Be("未启用");
        }

        using (Loc.BeginScopedLanguage(AppLanguage.EnUs))
        {
            _formatter.FormatQuickPasteRecordingStatus(isRecording: true).Should().Be("Auto-recording");
            _formatter.FormatQuickPasteRecordingStatus(isRecording: false).Should().Be("Recording paused");
            _formatter.FormatLanSyncStatusBadge(isLanSyncActive: true).Should().Be("Encrypted");
            _formatter.FormatLanSyncStatusBadge(isLanSyncActive: false).Should().Be("Disabled");
        }
    }

    [Theory]
    [InlineData(AppLanguage.ZhCn)]
    [InlineData(AppLanguage.EnUs)]
    public void FormatContentTypeLabel_MapsAllEntriesToPlainLanguageWithoutMimeOrEncodingTokens(AppLanguage language)
    {
        using var _ = Loc.BeginScopedLanguage(language);

        string[] forbiddenMimeTokens =
        [
            "text/plain",
            "text/uri-list",
            "text/x-",
            "application/",
            "image/png",
            "UTF-8",
            "CF_HDROP",
            "XAML",
            "LaTeX"
        ];

        var entries = new[]
        {
            new ClipboardEntry { ContentType = ClipboardContentType.Text, SemanticKind = SemanticClipKind.Text, TextContent = "Hello world" },
            new ClipboardEntry
            {
                ContentType = ClipboardContentType.Text,
                SemanticKind = SemanticClipKind.Text,
                TextContent = "Styled text",
                AvailableFormats = [ClipboardFormatNames.Html]
            },
            new ClipboardEntry { ContentType = ClipboardContentType.Text, SemanticKind = SemanticClipKind.Json, TextContent = "{\"a\":1}" },
            new ClipboardEntry { ContentType = ClipboardContentType.Text, SemanticKind = SemanticClipKind.Code, TextContent = "SELECT * FROM users" },
            new ClipboardEntry { ContentType = ClipboardContentType.Text, SemanticKind = SemanticClipKind.Code, TextContent = "<Window Title=\"Test\" />" },
            new ClipboardEntry { ContentType = ClipboardContentType.Text, SemanticKind = SemanticClipKind.Code, TextContent = "var x = 42;" },
            new ClipboardEntry { ContentType = ClipboardContentType.Text, SemanticKind = SemanticClipKind.Cli, TextContent = "git status" },
            new ClipboardEntry { ContentType = ClipboardContentType.Text, SemanticKind = SemanticClipKind.Link, TextContent = "https://example.com" },
            new ClipboardEntry { ContentType = ClipboardContentType.Text, SemanticKind = SemanticClipKind.Latex, TextContent = @"$$E=mc^2$$" },
            new ClipboardEntry { ContentType = ClipboardContentType.Image, SemanticKind = SemanticClipKind.Image },
            new ClipboardEntry { ContentType = ClipboardContentType.Files, SemanticKind = SemanticClipKind.Files, FilePaths = [@"C:\a.txt"] }
        };

        foreach (var entry in entries)
        {
            var label = _formatter.FormatContentTypeLabel(entry);
            label.Should().NotBeNullOrWhiteSpace();
            label.Should().NotStartWith("[");

            foreach (var forbidden in forbiddenMimeTokens)
            {
                label.Should().NotContainEquivalentOf(
                    forbidden,
                    "content type label for {0}/{1} in {2} must not expose '{3}'",
                    entry.ContentType,
                    entry.SemanticKind,
                    language,
                    forbidden);
            }
        }
    }

    [Theory]
    [InlineData(AppLanguage.ZhCn)]
    [InlineData(AppLanguage.EnUs)]
    public void FormatClipboardFormatName_MapsWin32AndMimeIdentifiersToPlainNames(AppLanguage language)
    {
        using var _ = Loc.BeginScopedLanguage(language);

        string[] rawFormats =
        [
            "CF_UNICODETEXT",
            "CF_TEXT",
            "CF_HDROP",
            "PNG / CF_DIB",
            "CF_DIB",
            "HTML Format",
            "Rich Text Format",
            "text/plain",
            "application/x-tex",
            "image/png",
            "CF_CUSTOM_UNKNOWN"
        ];

        string[] forbiddenFormatTokens =
        [
            "CF_UNICODETEXT",
            "CF_TEXT",
            "CF_HDROP",
            "CF_DIB",
            "CF_CUSTOM",
            "PNG",
            "HTML",
            "RTF",
            "UTF-8",
            "UTF-16",
            "text/",
            "application/",
            "image/",
            "32-bit RGBA",
            "位图",
            "载荷",
            "payload"
        ];

        foreach (var raw in rawFormats)
        {
            var label = _formatter.FormatClipboardFormatName(raw);
            label.Should().NotBeNullOrWhiteSpace();
            label.Should().NotStartWith("[");

            foreach (var forbidden in forbiddenFormatTokens)
            {
                label.Should().NotContainEquivalentOf(
                    forbidden,
                    "format name for '{0}' in {1} must not expose '{2}'",
                    raw,
                    language,
                    forbidden);
            }
        }
    }

    [Fact]
    public void FormatClipboardFormatName_ReturnsExpectedBilingualLabels()
    {
        using (Loc.BeginScopedLanguage(AppLanguage.ZhCn))
        {
            _formatter.FormatClipboardFormatName("CF_UNICODETEXT").Should().Be("纯文本");
            _formatter.FormatClipboardFormatName("CF_HDROP").Should().Be("文件列表");
            _formatter.FormatClipboardFormatName("PNG / CF_DIB").Should().Be("图片");
            _formatter.FormatClipboardFormatName("HTML Format").Should().Be("网页格式文本");
            _formatter.FormatClipboardFormatName("Rich Text Format").Should().Be("富文本样式");
        }

        using (Loc.BeginScopedLanguage(AppLanguage.EnUs))
        {
            _formatter.FormatClipboardFormatName("CF_UNICODETEXT").Should().Be("Plain Text");
            _formatter.FormatClipboardFormatName("CF_HDROP").Should().Be("File List");
            _formatter.FormatClipboardFormatName("PNG / CF_DIB").Should().Be("Image");
            _formatter.FormatClipboardFormatName("HTML Format").Should().Be("Web Formatted Text");
            _formatter.FormatClipboardFormatName("Rich Text Format").Should().Be("Styled Rich Text");
        }
    }
}
