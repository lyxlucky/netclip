using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Unit)]
public sealed class SemanticAndAutoRuleTests
{
    [Theory]
    [InlineData("{\"workspace\": \"glassclip\"}", SemanticClipKind.Json)]
    [InlineData("https://developer.apple.com/design/hig/materials", SemanticClipKind.Link)]
    [InlineData("docker compose up -d --build", SemanticClipKind.Cli)]
    [InlineData("git rebase -i HEAD~3", SemanticClipKind.Cli)]
    [InlineData("public sealed class Demo {}", SemanticClipKind.Code)]
    [InlineData("export function test() {}", SemanticClipKind.Code)]
    [InlineData("周四下午 3 点同步桌面悬浮窗交互细节", SemanticClipKind.Text)]
    public void Classify_IdentifiesSemanticClipKind(string text, SemanticClipKind expected)
    {
        var kind = SemanticClassifier.Classify(ClipboardContentType.Text, text);
        Assert.Equal(expected, kind);
    }

    [Fact]
    public void MatchAutoRule_MatchesJsonWithSourceAppAndRegexCli()
    {
        var rules = new[]
        {
            new AutoRule
            {
                Id = 1,
                Name = "JSON 结构自动入组",
                ConditionType = AutoRuleConditionType.Json,
                SourceAppFilter = "Code,Cursor",
                TargetGroupId = 10,
                IsEnabled = true,
                Priority = 10
            },
            new AutoRule
            {
                Id = 2,
                Name = "终端高频命令",
                ConditionType = AutoRuleConditionType.Regex,
                Pattern = @"^(docker|git|kubectl)\s+",
                TargetGroupId = 20,
                IsEnabled = true,
                Priority = 20
            },
            new AutoRule
            {
                Id = 3,
                Name = "已暂停规则",
                ConditionType = AutoRuleConditionType.UrlContains,
                Pattern = "apple.com",
                TargetGroupId = 30,
                IsEnabled = false,
                Priority = 5
            }
        };

        var jsonFromCode = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = "{\"sync\":true}",
            SourceApp = "Code"
        };
        Assert.Equal(10L, SemanticClassifier.MatchAutoRule(rules, jsonFromCode, SemanticClipKind.Json));

        var jsonFromNotepad = jsonFromCode with { SourceApp = "Notepad" };
        Assert.Null(SemanticClassifier.MatchAutoRule(rules, jsonFromNotepad, SemanticClipKind.Json));

        var dockerCmd = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = "docker compose up -d",
            SourceApp = "WindowsTerminal"
        };
        Assert.Equal(20L, SemanticClassifier.MatchAutoRule(rules, dockerCmd, SemanticClipKind.Cli));

        // Disabled rule must not match
        var appleUrl = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = "https://developer.apple.com/design"
        };
        Assert.Null(SemanticClassifier.MatchAutoRule(rules, appleUrl, SemanticClipKind.Link));
    }
}
