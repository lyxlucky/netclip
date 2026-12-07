using System.Buffers.Binary;
using System.Text;
using AwesomeAssertions;
using Microsoft.Extensions.Time.Testing;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Logging;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Traits;
using NSubstitute;
using Xunit;

namespace NetClip.Tests.Coverage;

[Trait(TestCategories.Key, TestCategories.Unit)]
public sealed class CoreServicesAndModelsComprehensiveTests
{
    [Fact]
    public void SpecialPasteTransformer_DisplayNames_EmptyGuards_Base64AndSlugEdges()
    {
        foreach (var transform in Enum.GetValues<SpecialPasteTransform>())
        {
            SpecialPasteTransformer.GetDisplayName(transform).Should().NotBeNullOrWhiteSpace();
        }

        SpecialPasteTransformer.GetDisplayName((SpecialPasteTransform)999).Should().Be("999");
        SpecialPasteTransformer.Transform("abc", (SpecialPasteTransform)999).Should().Be("abc");
        SpecialPasteTransformer.Transform(null!, SpecialPasteTransform.PlainText).Should().BeEmpty();

        SpecialPasteTransformer.Transform("   ", SpecialPasteTransform.FormatJsonOrSql).Should().Be("   ");
        SpecialPasteTransformer.Transform("", SpecialPasteTransform.RemoveEmptyLines).Should().BeEmpty();
        SpecialPasteTransformer.Transform("   ", SpecialPasteTransform.CapitalizeWords).Should().Be("   ");
        SpecialPasteTransformer.Transform("   ", SpecialPasteTransform.SentenceCase).Should().Be("   ");
        SpecialPasteTransformer.Transform("   ", SpecialPasteTransform.InvertCase).Should().Be("   ");
        SpecialPasteTransformer.Transform("!!!---...", SpecialPasteTransform.CamelCase).Should().BeEmpty();
        SpecialPasteTransformer.Transform("   ", SpecialPasteTransform.CamelCase).Should().BeEmpty();
        SpecialPasteTransformer.Transform("   ", SpecialPasteTransform.Slugify).Should().BeEmpty();
        SpecialPasteTransformer.Transform("   ", SpecialPasteTransform.AsciiOnly).Should().Be("   ");

        // Base64Toggle edge cases: non-UTF8, non-canonical pad, NUL byte, control chars, tabs, >2 '=', digits-only, mixed
        SpecialPasteTransformer.Transform("//79/Pv6", SpecialPasteTransform.Base64Toggle).Should().Be(Convert.ToBase64String(Encoding.UTF8.GetBytes("//79/Pv6")));
        SpecialPasteTransformer.Transform("YR==", SpecialPasteTransform.Base64Toggle).Should().Be(Convert.ToBase64String(Encoding.UTF8.GetBytes("YR==")));
        SpecialPasteTransformer.Transform("QUFBAA==", SpecialPasteTransform.Base64Toggle).Should().Be(Convert.ToBase64String(Encoding.UTF8.GetBytes("QUFBAA==")));
        SpecialPasteTransformer.Transform("AQIDBA==", SpecialPasteTransform.Base64Toggle).Should().Be(Convert.ToBase64String(Encoding.UTF8.GetBytes("AQIDBA==")));
        SpecialPasteTransformer.Transform("aGVsbG8J", SpecialPasteTransform.Base64Toggle).Should().Be("hello\t");
        SpecialPasteTransformer.Transform("AAAA===", SpecialPasteTransform.Base64Toggle).Should().Be(Convert.ToBase64String(Encoding.UTF8.GetBytes("AAAA===")));
        SpecialPasteTransformer.Transform("12345678", SpecialPasteTransform.Base64Toggle).Should().Be(Convert.ToBase64String(Encoding.UTF8.GetBytes("12345678")));
        SpecialPasteTransformer.Transform("ABCD1234", SpecialPasteTransform.Base64Toggle).Should().NotBeNullOrEmpty();
        SpecialPasteTransformer.Transform("abcd1234", SpecialPasteTransform.Base64Toggle).Should().NotBeNullOrEmpty();
        SpecialPasteTransformer.Transform("ab+c", SpecialPasteTransform.Base64Toggle).Should().NotBeNullOrEmpty();

        // Slugify with valid surrogate pair + unpaired surrogate triggers fallback normalization catch
        var malformedUnicode = "Hello \uD83D\uDE00 world \uD800 test";
        var slug = SpecialPasteTransformer.Transform(malformedUnicode, SpecialPasteTransform.Slugify);
        slug.Should().Be("hello-world-test");
    }

    [Fact]
    public void UrlCanonicalizer_CoversBadgesPunycodeHomographIpv6AndQueryEdges()
    {
        UrlCanonicalizer.IsTrackingParameter(null).Should().BeFalse();
        UrlCanonicalizer.IsTrackingParameter("   ").Should().BeFalse();
        UrlCanonicalizer.TryParse(null, out _).Should().BeFalse();
        UrlCanonicalizer.TryParse("   ", out _).Should().BeFalse();
        UrlCanonicalizer.StripTrackingParameters(null!).Should().BeEmpty();

        // Pure-script Punycode decodes cleanly without mixed-script homograph risk
        UrlCanonicalizer.TryParse("https://xn--fiqs8s.com/path?flag&utm_source=x&a=1", out var puny).Should().BeTrue();
        puny!.DisplayHost.Should().NotBe("xn--fiqs8s.com");
        puny.HasIdnSpoofingRisk.Should().BeFalse();
        puny.QueryParams.Should().Contain(p => p.Key == "flag" && p.Value == string.Empty);

        // Mixed-script Greek+Latin homograph -> spoofing risk flagged
        UrlCanonicalizer.TryParse("https://xn--a-0tb.com/", out var homograph).Should().BeTrue();
        homograph!.HasIdnSpoofingRisk.Should().BeTrue();

        // Malformed Punycode (valid DNS chars, invalid punycode encoding) triggers IdnMapping catch -> spoofing risk flagged
        UrlCanonicalizer.TryParse("https://xn--zzzzzzzzzzzzzzzzzzzz.example.com/", out var badPuny).Should().BeTrue();
        badPuny!.HasIdnSpoofingRisk.Should().BeTrue();

        // IPv6 literal with non-default port
        UrlCanonicalizer.TryParse("https://[2001:db8::1]:8443/api", out var ipv6).Should().BeTrue();
        ipv6!.CleanUrl.Should().Contain("[2001:db8::1]:8443");

        // All ResolveKnownSiteBadge branches
        var badgeUrls = new[]
        {
            "https://github.com/org/repo/commit/abcdef1234",
            "https://github.com/org",
            "https://arxiv.org/pdf/2401.12345.pdf",
            "https://arxiv.org/list/cs.AI/recent",
            "https://www.nuget.org/packages/Newtonsoft.Json",
            "https://www.nuget.org/",
            "https://www.npmjs.com/package/typescript",
            "https://www.npmjs.com/",
            "https://www.bilibili.com/video/BV1xx411c7mD",
            "https://www.bilibili.com/",
            "https://b23.tv/abc123",
            "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
            "https://youtu.be/dQw4w9WgXcQ",
            "https://www.youtube.com/channel/UC123",
            "https://stackoverflow.com/questions/12345/test",
            "https://stackoverflow.com/tags",
            "https://learn.microsoft.com/en-us/dotnet/"
        };

        foreach (var url in badgeUrls)
        {
            UrlCanonicalizer.TryParse(url, out var parsed).Should().BeTrue(url);
            parsed!.KnownSiteBadge.Should().NotBeNullOrWhiteSpace(url);
        }
    }

    [Fact]
    public void QueryPrefixParser_HotkeyParser_AndActionIds_CoverAllAliasesAndBounds()
    {
        QueryPrefixParser.Parse("type:sql select", SearchMatchMode.Contains).SemanticFilter.Should().Contain(SemanticClipKind.Code);
        QueryPrefixParser.Parse("type:cli git", SearchMatchMode.Contains).SemanticFilter.Should().Contain(SemanticClipKind.Cli);
        QueryPrefixParser.Parse("type:files report", SearchMatchMode.Contains).TypeFilter.Should().Be(ClipboardContentType.Files);
        QueryPrefixParser.Parse("type:text hello", SearchMatchMode.Contains).TypeFilter.Should().Be(ClipboardContentType.Text);
        QueryPrefixParser.Parse("type:png screen", SearchMatchMode.Contains).TypeFilter.Should().Be(ClipboardContentType.Image);
        QueryPrefixParser.Parse("type:sync peer", SearchMatchMode.Contains).FromLanOnly.Should().BeTrue();
        QueryPrefixParser.Parse("type:math euler", SearchMatchMode.Contains).SemanticFilter.Should().Contain(SemanticClipKind.Latex);
        QueryPrefixParser.Parse("type:link docs", SearchMatchMode.Contains).SemanticFilter.Should().Contain(SemanticClipKind.Link);
        QueryPrefixParser.Parse("type:unknownword rest", SearchMatchMode.Contains).SearchText.Should().Contain("type:unknownword");
        QueryPrefixParser.Parse("/api/v[0-9]+/", SearchMatchMode.Contains).MatchMode.Should().Be(SearchMatchMode.Regex);
        QueryPrefixParser.Parse("/usr/local/bin/", SearchMatchMode.Contains).MatchMode.Should().Be(SearchMatchMode.Contains);
        QueryPrefixParser.Parse("//", SearchMatchMode.Contains).MatchMode.Should().Be(SearchMatchMode.Contains);
        QueryPrefixParser.Parse("/a/", SearchMatchMode.Contains).MatchMode.Should().Be(SearchMatchMode.Regex);

        HotkeyParser.TryParseGesture("Win+Shift+K", out var mods, out var key).Should().BeTrue();
        mods.Should().Be(HotkeyModifiers.Win | HotkeyModifiers.Shift);
        key.Should().Be("K");
        HotkeyParser.TryParseGesture("Ctrl+Shift", out _, out _).Should().BeFalse();
        HotkeyParser.NormalizeKeyName("INS").Should().Be("Insert");
        HotkeyParser.NormalizeKeyName("HOME").Should().Be("Home");
        HotkeyParser.NormalizeKeyName("END").Should().Be("End");
        HotkeyParser.NormalizeKeyName("LEFT").Should().Be("Left");
        HotkeyParser.NormalizeKeyName("UP").Should().Be("Up");
        HotkeyParser.NormalizeKeyName("RIGHT").Should().Be("Right");
        HotkeyParser.NormalizeKeyName("DOWN").Should().Be("Down");
        HotkeyParser.NormalizeKeyName("F0").Should().BeEmpty();
        HotkeyParser.NormalizeKeyName("F25").Should().BeEmpty();

        HotkeyParser.NormalizeQuickPasteRange("None").Should().Be(HotkeyParser.QuickPasteRangeDisabled);
        HotkeyParser.NormalizeQuickPasteRange("Off").Should().Be(HotkeyParser.QuickPasteRangeDisabled);
        HotkeyParser.NormalizeQuickPasteRange("禁用").Should().Be(HotkeyParser.QuickPasteRangeDisabled);

        HotkeyParser.FormatQuickIndexLabel(HotkeyParser.QuickPasteRangeAlt, 0, singleDigitEnabled: false).Should().BeEmpty();
        HotkeyParser.FormatQuickIndexLabel(HotkeyParser.QuickPasteRangeAlt, 10, singleDigitEnabled: false).Should().BeEmpty();
        HotkeyParser.FormatQuickIndexLabel(HotkeyParser.QuickPasteRangeDisabled, 3, singleDigitEnabled: true).Should().Be("3");
        HotkeyParser.FormatQuickIndexLabel(HotkeyParser.QuickPasteRangeDisabled, 3, singleDigitEnabled: false).Should().BeEmpty();

        HotkeyParser.FormatCompactQuickIndexLabel(HotkeyParser.QuickPasteRangeAlt, 1, singleDigitEnabled: false).Should().Be("Alt+1");
        HotkeyParser.FormatCompactQuickIndexLabel(HotkeyParser.QuickPasteRangeCtrl, 2, singleDigitEnabled: false).Should().Be("^2");
        HotkeyParser.FormatCompactQuickIndexLabel(HotkeyParser.QuickPasteRangeCtrlAlt, 3, singleDigitEnabled: false).Should().Be("^!3");
        HotkeyParser.FormatCompactQuickIndexLabel(HotkeyParser.QuickPasteRangeDisabled, 4, singleDigitEnabled: true).Should().Be("#4");
        HotkeyParser.FormatCompactQuickIndexLabel(HotkeyParser.QuickPasteRangeDisabled, 4, singleDigitEnabled: false).Should().BeEmpty();
        HotkeyParser.FormatCompactQuickIndexLabel(HotkeyParser.QuickPasteRangeAlt, 0, singleDigitEnabled: false).Should().BeEmpty();

        HotkeyActionIds.TryParseCopyBufferStoreSlot("copy_buffer_store_0", out _).Should().BeFalse();
        HotkeyActionIds.TryParseCopyBufferStoreSlot("copy_buffer_store_4", out _).Should().BeFalse();
        HotkeyActionIds.TryParseCopyBufferPasteSlot("copy_buffer_paste_abc", out _).Should().BeFalse();
    }

    [Fact]
    public void AppSettingsSanitizer_AndLanPairingCodeHelper_CoverAllValidationAndMalformedBranches()
    {
        var dirty = new AppSettings
        {
            TrayLeftClickAction = (TrayLeftClickAction)99,
            ThemeMode = (AppThemeMode)99,
            WindowMaterial = (WindowBackdropMaterial)99,
            ListFontWeight = (ListFontWeightPreset)99,
            RowDensity = (ListRowDensity)99,
            WindowPositionMode = (WindowPositionMode)99,
            LogLevel = (AppLogLevelOption)99,
            UrlPreviewFetchMode = (UrlPreviewFetchMode)99,
            OcrProvider = (OcrProviderKind)99,
            BaiduOcrEndpointMode = (BaiduOcrEndpointMode)99,
            TencentOcrEndpointMode = (TencentOcrEndpointMode)99,
            AliyunOcrEndpointMode = (AliyunOcrEndpointMode)99,
            AliyunOcrEndpoint = "https://ocr-api.cn-chengdu.aliyuncs.com/",
            OcrMaxImageDimension = 1700,
            HotkeyModifiers = HotkeyModifiers.None,
            HotkeyKey = "V",
            WorkbenchHotkeyModifiers = HotkeyModifiers.Control,
            WorkbenchHotkeyKey = "",
            AccentColorHex = "   ",
            IgnoredApps = null!,
            UrlPreviewIgnoredDomains = [new string('a', 260), "-bad.com", "ok-.com", new string('b', 65) + ".com", "good.example.com"],
            CustomPasteRules =
            [
                new AppPasteRule("code.exe", PasteShortcutStyle.CtrlV),
                new AppPasteRule("CODE", PasteShortcutStyle.CtrlShiftV),
                new AppPasteRule("", PasteShortcutStyle.CtrlV)
            ]
        };

        var sanitized = AppSettingsSanitizer.Sanitize(dirty);
        sanitized.AliyunOcrEndpoint.Should().Be("ocr-api.cn-chengdu.aliyuncs.com");
        sanitized.OcrMaxImageDimension.Should().Be(2048);
        sanitized.HotkeyKey.Should().BeEmpty();
        sanitized.WorkbenchHotkeyKey.Should().BeEmpty();
        AppSettingsSanitizer.Sanitize(new AppSettings { HotkeyModifiers = HotkeyModifiers.Control, HotkeyKey = "" }).HotkeyKey.Should().Be("~");
        sanitized.AccentColorHex.Should().Be(AppSettings.DefaultAccentColorHex);
        sanitized.UrlPreviewIgnoredDomains.Should().ContainSingle("good.example.com");

        AppSettingsSanitizer.Sanitize(new AppSettings { OcrMaxImageDimension = 0 }).OcrMaxImageDimension.Should().Be(0);
        AppSettingsSanitizer.Sanitize(new AppSettings { OcrMaxImageDimension = 100 }).OcrMaxImageDimension.Should().Be(1280);
        AppSettingsSanitizer.Sanitize(new AppSettings { OcrMaxImageDimension = 1600 }).OcrMaxImageDimension.Should().Be(1280);
        AppSettingsSanitizer.Sanitize(new AppSettings { OcrMaxImageDimension = 9999 }).OcrMaxImageDimension.Should().Be(4096);
        AppSettingsSanitizer.Sanitize(new AppSettings { AliyunOcrEndpoint = "   " }).AliyunOcrEndpoint.Should().Be("ocr-api.cn-hangzhou.aliyuncs.com");
        AppSettingsSanitizer.Sanitize(new AppSettings { AliyunOcrEndpoint = "http://evil.example.com" }).AliyunOcrEndpoint.Should().Be("ocr-api.cn-hangzhou.aliyuncs.com");

        AppSettingsSanitizer.AreEquivalent(sanitized, sanitized).Should().BeTrue();
        AppSettingsSanitizer.AreEquivalent(sanitized, null!).Should().BeFalse();
        AppSettingsSanitizer.AreEquivalent(null!, sanitized).Should().BeFalse();
        AppSettingsSanitizer.AreEquivalent(sanitized, sanitized with { IgnoredApps = ["a.exe"] }).Should().BeFalse();

        // LanPairingCodeHelper.Encode guards
        FluentActions.Invoking(() => LanPairingCodeHelper.Encode("", 1234, "PC", "secretkey12345678")).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => LanPairingCodeHelper.Encode("10.0.0.1", 1234, "PC", "")).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => LanPairingCodeHelper.Encode(new string('h', 260), 1234, "PC", "secretkey12345678")).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => LanPairingCodeHelper.Encode("10.0.0.1", 1234, new string('d', 260), "secretkey12345678")).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => LanPairingCodeHelper.Encode("10.0.0.1", 1234, "PC", new string('k', 260))).Should().Throw<ArgumentException>();

        var clampedLow = LanPairingCodeHelper.Encode("10.0.0.1", 0, "  ", "secretkey12345678");
        LanPairingCodeHelper.TryDecode(clampedLow, out var decodedLow).Should().BeTrue();
        decodedLow!.Port.Should().Be(1);
        decodedLow.DeviceName.Should().Be("10.0.0.1");

        var clampedHigh = LanPairingCodeHelper.Encode("10.0.0.1", 70000, "Dev", "secretkey12345678");
        LanPairingCodeHelper.TryDecode(clampedHigh, out var decodedHigh).Should().BeTrue();
        decodedHigh!.Port.Should().Be(65535);

        // LanPairingCodeHelper.TryDecode malformed inputs & crafted valid-FNV1a frames
        LanPairingCodeHelper.TryDecode(null, out _).Should().BeFalse();
        LanPairingCodeHelper.TryDecode("NC2-not+valid/base64!", out _).Should().BeFalse();
        LanPairingCodeHelper.TryDecode("NC2-AAA", out _).Should().BeFalse();
        LanPairingCodeHelper.TryDecode(BuildSignedPairingCode([1, 2, 3]), out _).Should().BeFalse();
        LanPairingCodeHelper.TryDecode(BuildSignedPairingCode([9, 0x1F, 0x90, 1, (byte)'a', 1, (byte)'b', 1, (byte)'c']), out _).Should().BeFalse();
        LanPairingCodeHelper.TryDecode(BuildSignedPairingCode([2, 0x00, 0x00, 1, (byte)'a', 1, (byte)'b', 1, (byte)'c']), out _).Should().BeFalse();
        LanPairingCodeHelper.TryDecode(BuildSignedPairingCode([2, 0x1F, 0x90, 20, (byte)'a', (byte)'b']), out _).Should().BeFalse();
        LanPairingCodeHelper.TryDecode(BuildSignedPairingCode([2, 0x1F, 0x90, 1, (byte)'a', 1, (byte)'b', 1, (byte)'c', 0xFF]), out _).Should().BeFalse();
        LanPairingCodeHelper.TryDecode(BuildSignedPairingCode([2, 0x1F, 0x90, 1, (byte)' ', 1, (byte)'b', 1, (byte)'c']), out _).Should().BeFalse();
        LanPairingCodeHelper.TryDecode(BuildSignedPairingCode([2, 0x1F, 0x90, 1, (byte)'a', 1, (byte)'b', 1, (byte)' ']), out _).Should().BeFalse();
        LanPairingCodeHelper.TryDecode(BuildSignedPairingCode([2, 0x1F, 0x90, 1, (byte)'a', 1, (byte)'b']), out _).Should().BeFalse();
    }

    [Fact]
    public void TemplateExpander_SyntaxTokenizer_SemanticClassifier_AndQueue_CoverUncoveredBranches()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 7, 15, 14, 30, 45, TimeSpan.Zero));
        var fixedGuid = Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00");

        TemplateExpander.HasPlaceholders(null).Should().BeFalse();
        TemplateExpander.HasPlaceholders("plain").Should().BeFalse();
        TemplateExpander.Expand(null!, null, clock).Should().BeEmpty();
        TemplateExpander.Expand("no placeholders", null, clock).Should().Be("no placeholders");

        var expanded = TemplateExpander.Expand(
            "{{datetime}}|{{datetime:yyyy}}|{{iso8601}}|{{unix}}|{{guid}}|{{uuid:B}}|{{uuid:P}}|{{uuid:X}}|{{uuid:Z}}|{{machine}}|{{user}}|{{clipboard}}|{{random}}|{{random:abc}}",
            currentClipboardText: null,
            timeProvider: clock,
            guidFactory: () => fixedGuid);
        expanded.Should().Contain("2026|");
        expanded.Should().Contain(fixedGuid.ToString("B"));
        expanded.Should().Contain(fixedGuid.ToString("P"));
        expanded.Should().Contain(fixedGuid.ToString("X"));
        expanded.Should().Contain(fixedGuid.ToString("D"));

        // SyntaxTokenizer edges
        SyntaxTokenizer.Tokenize(null!, SemanticClipKind.Text).Should().BeEmpty();
        SyntaxTokenizer.Tokenize(" 1  \n", SemanticClipKind.Code).Should().NotBeEmpty();
        SyntaxTokenizer.Tokenize("a\rb\r\nc", SemanticClipKind.Text).Should().NotBeEmpty();
        SyntaxTokenizer.Tokenize("echo hi | grep hi && curl https://example.com > out.txt; ls", SemanticClipKind.Cli).Should().NotBeEmpty();
        SyntaxTokenizer.Tokenize("$x$ & \\[a\\] \\(b\\) \\\\ \\begin* \\% \\$ \\{ \\", SemanticClipKind.Latex).Should().NotBeEmpty();
        SyntaxTokenizer.Tokenize("Visit https://example.com/a and http://example.org/b now!", SemanticClipKind.Text).Should().NotBeEmpty();
        SyntaxTokenizer.Tokenize("\n+added\n-removed", SemanticClipKind.Text).Should().NotBeEmpty();

        // SemanticClassifier edges
        SemanticClassifier.Classify(ClipboardContentType.Text, "   ").Should().Be(SemanticClipKind.Text);
        SemanticClassifier.IsValidJson("{bad}").Should().BeFalse();
        SemanticClassifier.IsValidJson("[1,2]").Should().BeTrue();
        SemanticClassifier.IsValidJson(new string('a', 600_000)).Should().BeFalse();
        SemanticClassifier.Classify(ClipboardContentType.Text, "const f = (x) =>\n  run();\n<div></div>").Should().Be(SemanticClipKind.Code);

        var urlRule = new AutoRule { IsEnabled = true, ConditionType = AutoRuleConditionType.UrlContains, Pattern = "github.com", TargetGroupId = 1 };
        var appRule = new AutoRule { IsEnabled = true, ConditionType = AutoRuleConditionType.SourceApp, Pattern = "code", TargetGroupId = 2 };
        var regexRule = new AutoRule { IsEnabled = true, ConditionType = AutoRuleConditionType.Regex, Pattern = "(?=foo)foobar", TargetGroupId = 3 };
        var backRefRule = new AutoRule { IsEnabled = true, ConditionType = AutoRuleConditionType.Regex, Pattern = @"(a)\1", TargetGroupId = 4 };
        var badRegexRule = new AutoRule { IsEnabled = true, ConditionType = AutoRuleConditionType.Regex, Pattern = "[bad", TargetGroupId = 5 };
        var unknownRule = new AutoRule { IsEnabled = true, ConditionType = (AutoRuleConditionType)99, Pattern = "x", TargetGroupId = 6 };

        SemanticClassifier.MatchAutoRule([urlRule], new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "See https://github.com/org/repo", SourceApp = "notepad" }, SemanticClipKind.Text).Should().Be(1);
        SemanticClassifier.MatchAutoRule([appRule], new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "hello", SourceApp = "code.exe" }, SemanticClipKind.Text).Should().Be(2);
        SemanticClassifier.MatchAutoRule([regexRule], new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "foobar" }, SemanticClipKind.Text).Should().Be(3);
        SemanticClassifier.MatchAutoRule([backRefRule], new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "aa" }, SemanticClipKind.Text).Should().Be(4);
        SemanticClassifier.MatchAutoRule([badRegexRule, unknownRule], new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = "text" }, SemanticClipKind.Text).Should().BeNull();
        SemanticClassifier.MatchAutoRule([backRefRule], new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = new string('a', 20_000) }, SemanticClipKind.Text).Should().Be(4);

        // SequentialPasteQueue
        var queue = new SequentialPasteQueue();
        queue.PeekNext().Should().BeNull();
        queue.EnqueueRange([new QueuedPasteItem(1, "one")]);
        queue.EnqueueRange(
            [new QueuedPasteItem(2, "two"), new QueuedPasteItem(3, "three")],
            replaceExisting: true);
        var snap = queue.Snapshot();
        snap.Select(i => i.EntryId).Should().Equal(2, 3);
        queue.DequeueNext()!.EntryId.Should().Be(2);
        snap.Should().HaveCount(2);
    }

    [Fact]
    public async Task PasteExecutionCoordinator_CoversFallbacksAndFailureBranches()
    {
        var history = Substitute.For<IClipboardHistoryService>();
        history.CurrentSettings.Returns(new AppSettings { AutoPasteOnSelect = false });
        var fg = Substitute.For<IForegroundWindowService>();
        fg.GetProcessNameForWindow(100).Returns((string?)null);
        fg.RestoreAndPasteAsync(Arg.Any<nint>(), Arg.Any<PasteShortcutStyle>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new PasteExecutionResult(false, false, null, PasteShortcutStyle.CtrlV));

        var coord = new PasteExecutionCoordinator(history, fg);

        // Non-elevation failure + fallback process name resolution
        var r1 = await coord.RestoreAndPasteToTargetAsync(100, fallbackProcessName: "FallbackApp");
        r1.Succeeded.Should().BeFalse();

        var r2 = await coord.RestoreAndPasteToTargetAsync(100, fallbackProcessName: null);
        r2.Succeeded.Should().BeFalse();

        // Copy failures return Succeeded=false early
        var entry = ClipboardEntryBuilder.Text("hi").Build();
        history.CopyToClipboardAsync(entry, true, false, null, Arg.Any<CancellationToken>()).Returns(false);
        (await coord.PasteEntryToTargetAsync(entry, 100, forcePlainText: false, allowAutoPaste: true)).Succeeded.Should().BeFalse();

        // Copy succeeds but AutoPasteOnSelect=false -> returns Succeeded=true without calling fg
        history.CopyToClipboardAsync(entry, true, false, null, Arg.Any<CancellationToken>()).Returns(true);
        (await coord.PasteEntryToTargetAsync(entry, 100, forcePlainText: false, allowAutoPaste: true)).Succeeded.Should().BeTrue();

        // CopyBuffer copy fail + no-auto-paste
        history.PasteFromCopyBufferAsync(1, Arg.Any<CancellationToken>()).Returns(false);
        (await coord.PasteCopyBufferToTargetAsync(1, 100, allowAutoPaste: true)).Succeeded.Should().BeFalse();
        history.PasteFromCopyBufferAsync(1, Arg.Any<CancellationToken>()).Returns(true);
        (await coord.PasteCopyBufferToTargetAsync(1, 0, allowAutoPaste: true)).Succeeded.Should().BeTrue();

        // Transient text copy fail + targetHwnd == 0
        history.CopyTransientTextAsync("t", Arg.Any<CancellationToken>()).Returns(false);
        (await coord.PasteTransientTextToTargetAsync("t", 100, allowAutoPaste: true)).Succeeded.Should().BeFalse();
        history.CopyTransientTextAsync("t", Arg.Any<CancellationToken>()).Returns(true);
        (await coord.PasteTransientTextToTargetAsync("t", 0, allowAutoPaste: true)).Succeeded.Should().BeTrue();
    }

    [Fact]
    public void UrlExtraction_AndLatexDetectorAndNormalizer_CoverBoundaryBranches()
    {
        UrlExtractionHelper.ExtractUrls(null).Should().BeEmpty();
        UrlExtractionHelper.ExtractUrls("https://a.com", maxUrls: 0).Should().BeEmpty();
        var longPrefix = new string('x', 17_000) + " https://aftercap.example.com";
        UrlExtractionHelper.ExtractUrls(longPrefix).Should().BeEmpty();
        var extracted = UrlExtractionHelper.ExtractUrls("See (https://en.wikipedia.org/wiki/Foo_(bar))。 and https://a.com/x,");
        extracted.Select(u => u.NormalizedUrl).Should().Contain("https://en.wikipedia.org/wiki/Foo_(bar)");
        extracted.Select(u => u.NormalizedUrl).Should().Contain("https://a.com/x");

        LatexFormulaDetector.Analyze(null).HasLatex.Should().BeFalse();
        LatexFormulaDetector.Analyze("   ").HasLatex.Should().BeFalse();
        var longFormula = "$$" + new string('x', 4100) + "$$";
        var longRes = LatexFormulaDetector.Analyze(longFormula);
        longRes.GuardReason.Should().Be("formula_too_long");

        LatexFormulaDetector.Analyze(@"\[   \]").HasLatex.Should().BeFalse();
        LatexFormulaDetector.Analyze(@"\(   \)").HasLatex.Should().BeFalse();
        LatexFormulaDetector.Analyze("$a + b\n  \nc + d$").HasLatex.Should().BeFalse();
        LatexFormulaDetector.Analyze("$env:PATH$ and $global:VAR$").HasLatex.Should().BeFalse();
        LatexFormulaDetector.Analyze(@"\alpha{x} + \beta{y} = 1", autoDetectBareLatex: true).HasLatex.Should().BeTrue();
        LatexFormulaDetector.Analyze("https://a.com/\\frac{1}{2}", autoDetectBareLatex: true).HasLatex.Should().BeFalse();
        LatexFormulaDetector.Analyze("[1, 2, 3]", autoDetectBareLatex: true).HasLatex.Should().BeFalse();
        LatexFormulaDetector.Analyze("#!/bin/bash\n\\frac{1}{2}", autoDetectBareLatex: true).HasLatex.Should().BeFalse();
        LatexFormulaDetector.Analyze("<div>\\frac{1}{2}</div>", autoDetectBareLatex: true).HasLatex.Should().BeFalse();

        var nestedMatrix = @"\begin{matrix} \begin{matrix} 1 & 2 \end{matrix} \\ 3 & 4 \end{matrix}";
        LatexFormulaDetector.Analyze(nestedMatrix).HasLatex.Should().BeTrue();
        var unclosedNested = @"\begin{matrix} \begin{matrix} 1 & 2 \end{matrix}";
        LatexFormulaDetector.Analyze(unclosedNested).HasLatex.Should().BeFalse();

        LatexFormulaDetector.Analyze("```\n$x+1$").HasLatex.Should().BeFalse();
        LatexFormulaDetector.Analyze("`$x+1$\n$y=2$").HasLatex.Should().BeTrue();

        LatexNormalizer.StripOuterDelimiters("   ", out _).Should().BeEmpty();
        LatexNormalizer.StripOuterDelimiters("$a$ + $b$", out _).Should().Be("$a$ + $b$");
        LatexNormalizer.StripOuterDelimiters(@"$a + \$5$", out _).Should().Be(@"a + \$5");
        LatexNormalizer.NormalizeForRender("$$  $$", out _).Should().BeEmpty();
        LatexNormalizer.NormalizeForRender(@"\begin{gather*} a \geqslant b \iff c \implies d \impliedby e \dots \tag*{1} \nonumber \notag \end{gather*}", out _)
            .Should().Contain(@"\begin{matrix}");
        LatexNormalizer.NormalizeForRender(@"\begin{dcases} x & 1 \end{dcases}", out _).Should().Contain(@"\begin{cases}");
        LatexNormalizer.WrapInline("  ").Should().BeEmpty();
        LatexNormalizer.WrapDisplay("  ").Should().BeEmpty();
    }

    [Fact]
    public async Task Models_NullServices_Localization_AndLogCorrelation_CoverRemainingContracts()
    {
        OcrProviderMetadata.IsCloudProvider(OcrProviderKind.WindowsOffline).Should().BeFalse();
        OcrProviderMetadata.IsCloudProvider(OcrProviderKind.BaiduCloud).Should().BeTrue();
        OcrProviderMetadata.HasCompleteCredentials(new AppSettings(), OcrProviderKind.WindowsOffline).Should().BeTrue();
        OcrProviderMetadata.HasCompleteCredentials(new AppSettings(), (OcrProviderKind)99).Should().BeFalse();
        OcrProviderMetadata.HasAnyCloudCredentials(new AppSettings()).Should().BeFalse();
        OcrProviderMetadata.HasAnyCloudCredentials(new AppSettings { BaiduOcrApiKey = "k", BaiduOcrSecretKey = "s" }).Should().BeTrue();
        OcrProviderMetadata.HasAnyCloudCredentials(new AppSettings { TencentOcrSecretId = "id", TencentOcrSecretKey = "k" }).Should().BeTrue();
        OcrProviderMetadata.HasAnyCloudCredentials(new AppSettings { AliyunOcrAccessKeyId = "id", AliyunOcrAccessKeySecret = "s" }).Should().BeTrue();

        foreach (var kind in Enum.GetValues<OcrProviderKind>())
        {
            OcrProviderMetadata.GetConsoleDocUrl(kind).Should().NotBeNull();
        }

        OcrProviderMetadata.GetConsoleDocUrl((OcrProviderKind)99).Should().Be("ms-settings:regionlanguage");

        var variants = new[]
        {
            new AppSettings { OcrProvider = OcrProviderKind.BaiduCloud, BaiduOcrEndpointMode = BaiduOcrEndpointMode.GeneralBasic },
            new AppSettings { OcrProvider = OcrProviderKind.TencentCloud, TencentOcrEndpointMode = TencentOcrEndpointMode.GeneralBasic },
            new AppSettings { OcrProvider = OcrProviderKind.TencentCloud, TencentOcrEndpointMode = TencentOcrEndpointMode.GeneralAccurate },
            new AppSettings { OcrProvider = OcrProviderKind.AliyunCloud, AliyunOcrEndpointMode = AliyunOcrEndpointMode.RecognizeGeneral },
            new AppSettings { OcrProvider = OcrProviderKind.AliyunCloud, AliyunOcrEndpointMode = AliyunOcrEndpointMode.RecognizeAllText }
        };
        foreach (var s in variants)
        {
            OcrProviderMetadata.GetShortName(s).Should().NotBeNullOrWhiteSpace();
            OcrProviderMetadata.GetDisplayName(s).Should().NotBeNullOrWhiteSpace();
        }

        var onlineNoLatency = new LanPeer { Host = "192.168.1.42", IsEnabled = true, IsOnline = true, Direction = LanSyncDirection.SendOnly };
        onlineNoLatency.EnabledToggleLabel.Should().NotBeNullOrWhiteSpace();
        onlineNoLatency.StatusSummaryLabel.Should().NotBeNullOrWhiteSpace();
        onlineNoLatency.DirectionLabel.Should().NotBeNullOrWhiteSpace();
        onlineNoLatency.ShortDirectionLabel.Should().NotBeNullOrWhiteSpace();
        onlineNoLatency.LastOctetHint.Should().Be(".42");
        onlineNoLatency.IsOfflineNoError.Should().BeFalse();

        var offlineWithErr = new LanPeer { Host = "myhost", IsEnabled = true, IsOnline = false, LastErrorCode = "TIMEOUT", LastErrorMessage = "timeout", Direction = LanSyncDirection.ReceiveOnly };
        offlineWithErr.StatusSummaryLabel.Should().NotBeNullOrWhiteSpace();
        offlineWithErr.ShortDirectionLabel.Should().NotBeNullOrWhiteSpace();
        offlineWithErr.LastOctetHint.Should().Be("myhost");
        offlineWithErr.IsOfflineNoError.Should().BeFalse();

        var offlineNoErr = new LanPeer { Host = "10.0.0.", IsEnabled = true, IsOnline = false, Direction = LanSyncDirection.Bidirectional };
        offlineNoErr.IsOfflineNoError.Should().BeTrue();
        offlineNoErr.LastOctetHint.Should().Be("10.0.0.");
        new LanPeer { Host = "", Direction = (LanSyncDirection)99 }.LastOctetHint.Should().BeEmpty();
        new LanPeer { Direction = (LanSyncDirection)99 }.DirectionLabel.Should().NotBeNullOrWhiteSpace();
        new LanPeer { Direction = (LanSyncDirection)99 }.ShortDirectionLabel.Should().NotBeNullOrWhiteSpace();

        var logSendOk = new LanSyncTransferLogEntry(DateTimeOffset.UtcNow, "send", "DevA", "10.0.0.1:23443", 12, 8, true, null);
        logSendOk.DisplayLine.Should().Contain("DevA");
        var logRecvFail = new LanSyncTransferLogEntry(DateTimeOffset.UtcNow, "receive", "DevB", "10.0.0.2:23443", 100, 15, false, "AUTH_FAIL");
        logRecvFail.DisplayLine.Should().Contain("AUTH_FAIL");
        var logOtherFail = new LanSyncTransferLogEntry(DateTimeOffset.UtcNow, "other", "DevC", "10.0.0.3:23443", 5, 2, false, null);
        logOtherFail.DisplayLine.Should().Contain("DevC");

        (await NullUrlPreviewService.Instance.GetPreviewAsync("https://example.com")).Status.Should().Be(UrlPreviewStatus.BlockedByPolicy);
        (await NullUrlPreviewService.Instance.GetPreviewAsync(null!)).Status.Should().Be(UrlPreviewStatus.BlockedByPolicy);
        (await NullUrlPreviewService.Instance.RefreshPreviewAsync("https://example.com")).Status.Should().Be(UrlPreviewStatus.BlockedByPolicy);
        NullUrlPreviewService.Instance.ResolveAssetFullPath("a.png").Should().BeNull();
        await NullUrlPreviewService.Instance.ClearCacheAsync();
        await NullUrlPreviewService.Instance.PruneCacheAsync();
        ((IUrlPreviewService)NullUrlPreviewService.Instance).InvalidateMemoryCache();

        var nullLog = NullLoggingControlService.Instance;
        nullLog.LogsDirectory.Should().BeEmpty();
        nullLog.StructuredJsonLogEnabled.Should().BeFalse();
        nullLog.DebugAutoRevertAtUtc.Should().BeNull();
        nullLog.DroppedEventCount.Should().Be(0);
        EventHandler handler = (_, _) => { };
        nullLog.LoggingStateChanged += handler;
        nullLog.LoggingStateChanged -= handler;
        nullLog.SetMinimumLevel(AppLogLevelOption.Debug);
        nullLog.ApplySettings(AppLogLevelOption.Information, autoRevertDebugAfter30Min: true, enableStructuredJsonLog: false);
        nullLog.GetLogStorageSummary().FileCount.Should().Be(0);
        nullLog.CleanupHistoricalLogs().Should().Be(0);
        nullLog.Flush();
        ((ILoggingControlService)nullLog).PruneExpiredLogs(7).Should().Be(0);

        NullRichClipboardFormatService.Instance.ReadRichFormats().Should().BeEmpty();
        NullRichClipboardFormatService.Instance.TryWriteTextWithRichFormats("a", []).Should().BeFalse();
        (await NullLatexRenderService.Instance.RenderToPngAsync("x=1", new LatexRenderOptions())).Succeeded.Should().BeFalse();
        PluggablePlaceholderOcrService.Instance.IsConfigured.Should().BeFalse();

        var snap = new GlobalHotkeySyncSnapshot(true, false, true, false);
        snap.ConflictCount.Should().Be(2);
        snap.HasAnyConflict.Should().BeTrue();
        new GlobalHotkeySyncSnapshot(false, false, false, false).HasAnyConflict.Should().BeFalse();

        AppSettings.FormatHotkey(HotkeyModifiers.Control, "INVALID_KEY_XYZ").Should().NotBeNullOrWhiteSpace();
        var ruleSettings = new AppSettings { CustomPasteRules = [new AppPasteRule("wt.exe", PasteShortcutStyle.CtrlShiftV)] };
        ruleSettings.ResolvePasteShortcut("wt.exe").Should().Be(PasteShortcutStyle.CtrlShiftV);

        new ClipboardPayload { ContentType = (ClipboardContentType)99 }.IsEmpty.Should().BeTrue();
        new ClipboardPayload { ContentType = ClipboardContentType.Image, ImagePngBytes = [] }.IsEmpty.Should().BeTrue();
        new DatabaseMaintenanceResult(100, 40).ReclaimedBytes.Should().Be(60);
        new DatabaseMaintenanceResult(40, 100).ReclaimedBytes.Should().Be(0);
        ProcessNameNormalizer.NormalizeKey(null).Should().BeEmpty();
        ProcessNameNormalizer.NormalizeKey("   ").Should().BeEmpty();

        Loc.EffectiveCulture.Should().NotBeNull();
        LocalizationService.GetLanguageTag(AppLanguage.ZhCn).Should().Be("zh-CN");
        LocalizationService.GetLanguageTag(AppLanguage.EnUs).Should().Be("en-US");
        LocalizationService.GetLanguageTag(AppLanguage.Auto).Should().Be("en-US");

        var customLoc = new LocalizationService(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["bad_fmt"] = "Hello {0} {1}", ["ok"] = "Hi" },
            new Dictionary<string, string>(StringComparer.Ordinal) { ["bad_fmt"] = "Hello {0} {1}", ["ok"] = "Hi" },
            (AppLanguage)999);
        customLoc.GetString("   ").Should().BeEmpty();
        customLoc.Format("ok").Should().Be("Hi");
        customLoc.Format("bad_fmt", "onlyOneArg").Should().Be("Hello {0} {1}");
        customLoc.ApplyLanguage((AppLanguage)999);
        customLoc.GetCatalog(AppLanguage.EnUs).Should().ContainKey("ok");
        var scope = customLoc.BeginScopedLanguage(AppLanguage.ZhCn);
        scope.Dispose();
        scope.Dispose();

        LogCorrelation.Hash8(null).Should().Be("none");
        LogCorrelation.Hash8("  ").Should().Be("none");
        LogCorrelation.Hash8("abcd").Should().Be("abcd");
        LogCorrelation.Hash8("0123456789abcdef").Should().Be("01234567");
        LogCorrelation.FileNameOnly(null).Should().Be("(none)");
        LogCorrelation.FileNameOnly(@"C:\temp\netclip.db").Should().Be("netclip.db");

        IDataTransferService stubTransfer = new StubDataTransferService();
        (await stubTransfer.ImportSettingsPackageJsonAsync("null.json")).Should().BeNull();
        (await stubTransfer.ImportSettingsPackageJsonAsync("valid.json")).Should().NotBeNull();
    }

    private sealed class StubDataTransferService : IDataTransferService
    {
        public Task<int> ExportJsonAsync(string filePath, CancellationToken ct = default) => Task.FromResult(0);
        public Task<int> ExportSelectedJsonAsync(IReadOnlyList<long> entryIds, string filePath, CancellationToken ct = default) => Task.FromResult(0);
        public Task ExportSettingsJsonAsync(AppSettings settings, string filePath, CancellationToken ct = default) => Task.CompletedTask;
        public Task<AppSettings?> ImportSettingsJsonAsync(string filePath, CancellationToken ct = default)
            => Task.FromResult<AppSettings?>(filePath == "valid.json" ? new AppSettings() : null);
        public Task<int> ExportZipAsync(string filePath, CancellationToken ct = default) => Task.FromResult(0);
        public Task<DataImportResult> ImportAsync(string filePath, CancellationToken ct = default) => Task.FromResult(new DataImportResult(0, 0, 0, 0));
        public Task<DataImportResult> ImportDittoDatabaseAsync(string dittoDbPath, CancellationToken ct = default) => Task.FromResult(new DataImportResult(0, 0, 0, 0));
    }

    private static string BuildSignedPairingCode(byte[] body)
    {
        uint hash = 2166136261u;
        foreach (var b in body)
        {
            hash ^= b;
            hash *= 16777619u;
        }

        var full = new byte[body.Length + 4];
        Buffer.BlockCopy(body, 0, full, 0, body.Length);
        BinaryPrimitives.WriteUInt32BigEndian(full.AsSpan(body.Length, 4), hash);
        var b64Url = Convert.ToBase64String(full).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return "NC2-" + b64Url;
    }
}
