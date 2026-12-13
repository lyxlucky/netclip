using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AwesomeAssertions;
using NetClip.Core.Localization;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Architecture;

[Trait(TestCategories.Key, TestCategories.Architecture)]
public sealed partial class LocalizationGuardrailTests
{
    private static readonly string[] UserFacingAxamlAttributes =
    [
        "Text",
        "Content",
        "Title",
        "PlaceholderText",
        "ToolTip.Tip",
        "AutomationProperties.Name",
        "AutomationProperties.HelpText",
        "Header"
    ];

    [GeneratedRegex(@"\{loc:Tr\s+([A-Za-z0-9_.]+)\s*\}", RegexOptions.Compiled)]
    private static partial Regex LocTrMarkupRegex();

    [GeneratedRegex(@"(?<!\{)\{(\d+)(?:,-?\d+)?(?::[^}]+)?\}(?!\})", RegexOptions.Compiled)]
    private static partial Regex FormatPlaceholderRegex();

    [GeneratedRegex(@"[\u4e00-\u9fff]", RegexOptions.Compiled)]
    private static partial Regex CjkRegex();

    [Fact]
    public void LocalizationCatalogs_ZhCnAndEnUs_MustHaveExactKeySymmetry()
    {
        var zh = LoadCatalog("zh-CN.json");
        var en = LoadCatalog("en-US.json");

        zh.Should().NotBeEmpty();
        en.Should().NotBeEmpty();

        var onlyInZh = zh.Keys.Except(en.Keys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var onlyInEn = en.Keys.Except(zh.Keys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToList();

        onlyInZh.Should().BeEmpty("every zh-CN key must exist in en-US.json");
        onlyInEn.Should().BeEmpty("every en-US key must exist in zh-CN.json");
    }

    [Fact]
    public void LocalizationCatalogs_MustUseUtf8NoBomAndLfLineEndings()
    {
        foreach (var file in new[] { "zh-CN.json", "en-US.json" })
        {
            var path = Path.Combine(LocateRepoRoot(), "src", "NetClip.Core", "Localization", "Resources", file);
            var bytes = File.ReadAllBytes(path);

            var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            hasBom.Should().BeFalse("{0} must be UTF-8 without BOM", file);
            Array.IndexOf(bytes, (byte)'\r').Should().Be(-1, "{0} must use LF line endings (no CR/CRLF)", file);
            Array.IndexOf(bytes, (byte)'\t').Should().Be(-1, "{0} must use spaces instead of tabs", file);
        }
    }

    [Fact]
    public void LocalizationCatalogs_KeysMustRemainSortedCaseInsensitively()
    {
        foreach (var file in new[] { "zh-CN.json", "en-US.json" })
        {
            var path = Path.Combine(LocateRepoRoot(), "src", "NetClip.Core", "Localization", "Resources", file);
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var keys = doc.RootElement.EnumerateObject().Select(p => p.Name).ToList();
            var expectedOrder = keys
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                .ThenBy(k => k, StringComparer.Ordinal)
                .ToList();

            keys.Should().Equal(
                expectedOrder,
                "{0} keys must stay sorted case-insensitively (use scripts/sync_loc.py to avoid diff churn)",
                file);
        }
    }

    [Fact]
    public void LocalizationCatalogs_MustHaveNoEmptyOrWhitespaceValues()
    {
        foreach (var file in new[] { "zh-CN.json", "en-US.json" })
        {
            var catalog = LoadCatalog(file);
            var emptyKeys = catalog
                .Where(kv => string.IsNullOrWhiteSpace(kv.Value))
                .Select(kv => kv.Key)
                .OrderBy(k => k, StringComparer.Ordinal)
                .ToList();

            emptyKeys.Should().BeEmpty("{0} must not contain empty or whitespace translations", file);
        }
    }

    [Fact]
    public void LocalizationCatalogs_MustHaveMatchingFormatPlaceholdersForEveryKey()
    {
        var zh = LoadCatalog("zh-CN.json");
        var en = LoadCatalog("en-US.json");

        var mismatches = new List<string>();
        foreach (var (key, zhValue) in zh)
        {
            if (!en.TryGetValue(key, out var enValue))
            {
                continue;
            }

            var zhPlaceholders = ExtractPlaceholderIndices(zhValue);
            var enPlaceholders = ExtractPlaceholderIndices(enValue);
            if (!zhPlaceholders.SetEquals(enPlaceholders))
            {
                mismatches.Add($"{key}: zh=[{string.Join(',', zhPlaceholders)}] vs en=[{string.Join(',', enPlaceholders)}]");
            }
        }

        mismatches.Should().BeEmpty("format placeholders must match between zh-CN and en-US");
    }

    [Fact]
    public void LKeysConstants_MustMatchCatalogKeysOneToOne()
    {
        var catalog = LoadCatalog("zh-CN.json");
        var lkeyValues = typeof(LKeys)
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .Where(f => f.IsLiteral && !f.IsInitOnly && f.FieldType == typeof(string))
            .Select(f => (Name: f.Name, Value: (string)f.GetRawConstantValue()!))
            .ToList();

        lkeyValues.Should().NotBeEmpty();

        var missingInCatalog = lkeyValues
            .Where(f => !catalog.ContainsKey(f.Value))
            .Select(f => $"{f.Name} => {f.Value}")
            .ToList();

        var keySet = lkeyValues.Select(f => f.Value).ToHashSet(StringComparer.Ordinal);
        var missingInLKeys = catalog.Keys
            .Where(k => !keySet.Contains(k))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        missingInCatalog.Should().BeEmpty("every LKeys constant must exist in the JSON catalogs");
        missingInLKeys.Should().BeEmpty("every JSON catalog key must have a corresponding LKeys constant");
    }

    [Fact]
    public void AxamlFiles_EveryLocTrReference_MustExistInCatalog()
    {
        var catalog = LoadCatalog("zh-CN.json");
        var appDir = Path.Combine(LocateRepoRoot(), "src", "NetClip.App");
        var axamlFiles = Directory.EnumerateFiles(appDir, "*.axaml", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
                        !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase));

        var missingRefs = new List<string>();
        var totalRefs = 0;

        foreach (var file in axamlFiles)
        {
            var content = File.ReadAllText(file);
            foreach (Match m in LocTrMarkupRegex().Matches(content))
            {
                totalRefs++;
                var key = m.Groups[1].Value;
                if (!catalog.ContainsKey(key))
                {
                    missingRefs.Add($"{Path.GetRelativePath(appDir, file)}: {key}");
                }
            }
        }

        totalRefs.Should().BeGreaterThan(100, "the UI must actively bind through {{loc:Tr ...}}");
        missingRefs.Should().BeEmpty("every {{loc:Tr Key}} markup extension in AXAML must reference an existing catalog key");
    }

    [Fact]
    public void AxamlFiles_UserFacingAttributes_MustNotContainHardcodedCjkStrings()
    {
        var appDir = Path.Combine(LocateRepoRoot(), "src", "NetClip.App");
        var axamlFiles = Directory.EnumerateFiles(appDir, "*.axaml", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
                        !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase));

        var violations = new List<string>();
        var attrSet = UserFacingAxamlAttributes.ToHashSet(StringComparer.Ordinal);

        foreach (var file in axamlFiles)
        {
            var doc = XDocument.Load(file);
            var relPath = Path.GetRelativePath(appDir, file);
            foreach (var elem in doc.Descendants())
            {
                foreach (var attr in elem.Attributes())
                {
                    if (!attrSet.Contains(attr.Name.LocalName))
                    {
                        continue;
                    }

                    var value = attr.Value.Trim();
                    if (string.IsNullOrEmpty(value))
                    {
                        continue;
                    }

                    // Skip Avalonia markup extensions ({Binding ...}, {loc:Tr ...}, {StaticResource ...}, etc.)
                    if (value.StartsWith('{') && value.EndsWith('}'))
                    {
                        continue;
                    }

                    if (CjkRegex().IsMatch(value))
                    {
                        violations.Add($"{relPath} <{elem.Name.LocalName} {attr.Name.LocalName}=\"{value}\">");
                    }
                }
            }
        }

        violations.Should().BeEmpty("user-facing AXAML attributes must use {{loc:Tr ...}} or localized bindings instead of hardcoded CJK text");
    }

    private static Dictionary<string, string> LoadCatalog(string fileName)
    {
        var path = Path.Combine(LocateRepoRoot(), "src", "NetClip.Core", "Localization", "Resources", fileName);
        File.Exists(path).Should().BeTrue("catalog file {0} must exist", path);

        var json = File.ReadAllText(path);
        var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
        dict.Should().NotBeNull();
        return dict!;
    }

    private static HashSet<int> ExtractPlaceholderIndices(string template)
    {
        var indices = new HashSet<int>();
        foreach (Match m in FormatPlaceholderRegex().Matches(template))
        {
            if (int.TryParse(m.Groups[1].Value, out var idx))
            {
                indices.Add(idx);
            }
        }

        return indices;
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

        throw new InvalidOperationException("Unable to locate NetClip.sln from test output directory.");
    }
}
