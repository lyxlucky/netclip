using System.Reflection;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using AwesomeAssertions;
using NetClip.Core.Models;
using NetClip.Infrastructure.Logging;
using NetClip.Platform.Windows;
using NetClip.TestKit.Traits;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace NetClip.Tests.Architecture;

[Trait(TestCategories.Key, TestCategories.Architecture)]
[Trait(TestCategories.Key, TestCategories.Security)]
public sealed class PrivacyAndSecurityRulesTests
{
    private static readonly XNamespace AvaloniaNs = "https://github.com/avaloniaui";
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void PlatformWindowsAssembly_MustEnforceSystem32DllImportSearchPath()
    {
        var asm = typeof(WindowsClipboardMonitor).Assembly;
        var attr = asm.GetCustomAttribute<DefaultDllImportSearchPathsAttribute>();

        attr.Should().NotBeNull("Portable Windows apps must lock P/Invoke search paths to prevent DLL hijacking");
        attr!.Paths.Should().Be(DllImportSearchPath.System32);
    }

    [Fact]
    public void SensitiveDataRedactionPolicy_MustCoverAllFourSensitiveDomainModels()
    {
        var policy = new SensitiveDataRedactionPolicy();
        var factory = new DummyPropFactory();

        object[] sensitiveModels =
        [
            new ClipboardEntry { TextContent = "SENSITIVE_CLIP", PreviewText = "SENSITIVE_PREVIEW" },
            new ClipboardPayload { TextContent = "SENSITIVE_PAYLOAD" },
            new AppSettings
            {
                LanSyncSharedKey = "SENSITIVE_KEY_123456",
                BaiduOcrApiKey = "SENSITIVE_BAIDU_AK",
                BaiduOcrSecretKey = "SENSITIVE_BAIDU_SK",
                TencentOcrSecretId = "SENSITIVE_TENCENT_ID",
                TencentOcrSecretKey = "SENSITIVE_TENCENT_SK",
                AliyunOcrAccessKeyId = "SENSITIVE_ALIYUN_AK",
                AliyunOcrAccessKeySecret = "SENSITIVE_ALIYUN_SK"
            },
            new LanPeer { SharedKey = "SENSITIVE_PEER_KEY_123456" }
        ];

        foreach (var model in sensitiveModels)
        {
            policy.TryDestructure(model, factory, out var destructured).Should().BeTrue(
                "{0} must be redacted by SensitiveDataRedactionPolicy", model.GetType().Name);
            var text = destructured.ToString();
            text.Should().NotContain("SENSITIVE_");
        }
    }

    [Fact]
    public void DesignTokens_LightAndDarkThemeDictionaries_MustHaveSymmetricResourceKeys()
    {
        var tokensPath = Path.Combine(LocateRepoRoot(), "src", "NetClip.App", "Styles", "DesignTokens.axaml");
        var doc = XDocument.Load(tokensPath);

        var lightKeys = ExtractThemeKeys(doc, "Light");
        var darkKeys = ExtractThemeKeys(doc, "Dark");

        lightKeys.Should().NotBeEmpty();
        darkKeys.Should().NotBeEmpty();

        var onlyInLight = lightKeys.Except(darkKeys, StringComparer.Ordinal).OrderBy(x => x).ToList();
        var onlyInDark = darkKeys.Except(lightKeys, StringComparer.Ordinal).OrderBy(x => x).ToList();

        onlyInLight.Should().BeEmpty("Every Light theme token must have a matching Dark counterpart");
        onlyInDark.Should().BeEmpty("Every Dark theme token must have a matching Light counterpart");
    }

    private static HashSet<string> ExtractThemeKeys(XDocument doc, string themeKey)
    {
        var dict = doc.Descendants(AvaloniaNs + "ResourceDictionary")
            .First(d => string.Equals(d.Attribute(XamlNs + "Key")?.Value, themeKey, StringComparison.Ordinal));

        return dict.Elements()
            .Select(e => e.Attribute(XamlNs + "Key")?.Value)
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k!)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NetClip.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate NetClip.sln.");
    }

    private sealed class DummyPropFactory : ILogEventPropertyValueFactory
    {
        public LogEventPropertyValue CreatePropertyValue(object? value, bool destructureObjects = false)
            => new ScalarValue(value);
    }
}
