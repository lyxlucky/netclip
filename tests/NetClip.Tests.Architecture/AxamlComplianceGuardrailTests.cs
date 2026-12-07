using System.Text.RegularExpressions;
using System.Xml.Linq;
using AwesomeAssertions;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Architecture;

[Trait(TestCategories.Key, TestCategories.Architecture)]
[Trait(TestCategories.Key, TestCategories.Compliance)]
public sealed partial class AxamlComplianceGuardrailTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly string[] InteractiveFormControlNames =
    [
        "TextBox",
        "ComboBox",
        "ToggleSwitch",
        "NumericUpDown",
        "Slider",
        "CheckBox"
    ];

    /// <summary>
    /// Explicit accent color swatch presets allowed in SettingsAppearanceTabView.axaml.
    /// </summary>
    private static readonly HashSet<string> AllowedAppearancePresetHexColors = new(StringComparer.OrdinalIgnoreCase)
    {
        "#900708",
        "#33628B",
        "#004978",
        "#146C2E"
    };

    /// <summary>
    /// Per-file accessibility ratchet baseline for non-Settings views (missing AutomationProperties.Name
    /// on interactive form controls and icon-only buttons). New views must strictly have 0; existing views may only decrease.
    /// </summary>
    private static readonly Dictionary<string, int> NonSettingsA11yGapRatchetBaseline = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Views/ClipEditorDialog.axaml"] = 5,
        ["Views/LanPeerPairingDialog.axaml"] = 5,
        ["Views/OnboardingWindow.axaml"] = 3,
        ["Views/QuickPasteWindow.axaml"] = 2,
        ["Views/WorkbenchView.axaml"] = 9
    };

    [GeneratedRegex(@"#(?:[0-9A-Fa-f]{3}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex InlineHexColorRegex();

    [GeneratedRegex(@"[A-Za-z0-9\u4e00-\u9fff]{2,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex VisibleLabelTextRegex();

    [Fact]
    public void AllBoundViewsAndControls_MustDeclareCompiledBindingDataType()
    {
        var appDir = Path.Combine(LocateRepoRoot(), "src", "NetClip.App");
        var missingDataType = new List<string>();
        var checkedBoundViews = 0;

        foreach (var file in EnumerateViewAndControlAxamlFiles(appDir))
        {
            var relPath = NormalizeRelPath(appDir, file);
            var raw = File.ReadAllText(file);
            if (!raw.Contains("{Binding", StringComparison.Ordinal))
            {
                continue;
            }

            checkedBoundViews++;
            var doc = XDocument.Load(file);
            var dataType = doc.Root?.Attribute(XamlNs + "DataType")?.Value;
            if (string.IsNullOrWhiteSpace(dataType))
            {
                missingDataType.Add(relPath);
            }
        }

        checkedBoundViews.Should().BeGreaterThanOrEqualTo(
            18,
            "all bound Avalonia Views and Controls must be discovered and verified for compiled bindings");
        missingDataType.Should().BeEmpty(
            "every View/Control AXAML using {{Binding ...}} must declare x:DataType for compiled binding safety");
    }

    [Fact]
    public void NonStyleAxamlFiles_MustNotContainInlineHexColors()
    {
        var appDir = Path.Combine(LocateRepoRoot(), "src", "NetClip.App");
        var violations = new List<string>();

        foreach (var file in EnumerateAppAxamlFiles(appDir))
        {
            var relPath = NormalizeRelPath(appDir, file);
            if (relPath.StartsWith("Styles/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var doc = XDocument.Load(file);
            foreach (var elem in doc.Descendants())
            {
                foreach (var attr in elem.Attributes())
                {
                    foreach (Match match in InlineHexColorRegex().Matches(attr.Value))
                    {
                        var hex = match.Value;
                        if (IsWhitelistedAccentPresetSwatch(relPath, elem.Name.LocalName, attr.Name.LocalName, hex))
                        {
                            continue;
                        }

                        violations.Add($"{relPath}: <{elem.Name.LocalName} {attr.Name.LocalName}=\"{attr.Value}\">");
                    }
                }
            }
        }

        violations.Should().BeEmpty(
            "non-style AXAML files must reference DesignTokens.axaml theme resources instead of hardcoding inline HEX colors");
    }

    [Fact]
    public void NonSettingsViews_InteractiveFormControlsAndIconButtons_MustRespectAccessibilityRatchet()
    {
        var appDir = Path.Combine(LocateRepoRoot(), "src", "NetClip.App");
        var formControlSet = InteractiveFormControlNames.ToHashSet(StringComparer.Ordinal);
        var violations = new List<string>();

        foreach (var file in EnumerateViewAndControlAxamlFiles(appDir))
        {
            var relPath = NormalizeRelPath(appDir, file);
            if (relPath.StartsWith("Views/Settings/Settings", StringComparison.OrdinalIgnoreCase) &&
                relPath.EndsWith("TabView.axaml", StringComparison.OrdinalIgnoreCase))
            {
                // Settings*TabView.axaml is enforced at 0 gaps by UiAccessibilityAndDesignGuardrailTests
                continue;
            }

            var doc = XDocument.Load(file);
            var gapCount = 0;

            foreach (var elem in doc.Descendants())
            {
                var localName = elem.Name.LocalName;
                var hasA11yName = HasAutomationName(elem);

                if (formControlSet.Contains(localName))
                {
                    if (!hasA11yName)
                    {
                        gapCount++;
                    }
                }
                else if (localName is "Button" or "ToggleButton")
                {
                    if (!hasA11yName && !HasVisibleButtonLabel(elem))
                    {
                        gapCount++;
                    }
                }
            }

            var baseline = NonSettingsA11yGapRatchetBaseline.GetValueOrDefault(relPath, 0);
            if (gapCount > baseline)
            {
                violations.Add($"{relPath}: found {gapCount} interactive form/icon-button accessibility gap(s), ratchet ceiling is {baseline}");
            }
        }

        violations.Should().BeEmpty(
            "non-Settings views must not introduce new interactive form controls or icon-only buttons without AutomationProperties.Name");
    }

    private static bool IsWhitelistedAccentPresetSwatch(string relPath, string elementName, string attrName, string hex)
        => string.Equals(relPath, "Views/Settings/SettingsAppearanceTabView.axaml", StringComparison.OrdinalIgnoreCase) &&
           AllowedAppearancePresetHexColors.Contains(hex) &&
           ((elementName == "Button" && attrName == "CommandParameter") ||
            (elementName == "Border" && attrName == "Background"));

    private static bool HasAutomationName(XElement elem)
    {
        var value = elem.Attributes()
            .FirstOrDefault(a => a.Name.LocalName == "AutomationProperties.Name")
            ?.Value;
        return !string.IsNullOrWhiteSpace(value);
    }

    private static bool HasVisibleButtonLabel(XElement button)
    {
        var contentAttr = button.Attribute("Content")?.Value;
        if (!string.IsNullOrWhiteSpace(contentAttr))
        {
            return true;
        }

        foreach (var tb in button.Descendants().Where(d => d.Name.LocalName == "TextBlock"))
        {
            var textAttr = tb.Attribute("Text")?.Value?.Trim();
            if (!string.IsNullOrWhiteSpace(textAttr))
            {
                if (textAttr.StartsWith('{') || VisibleLabelTextRegex().IsMatch(textAttr))
                {
                    return true;
                }
            }
            else if (!string.IsNullOrWhiteSpace(tb.Value) && VisibleLabelTextRegex().IsMatch(tb.Value.Trim()))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<string> EnumerateAppAxamlFiles(string appDir)
        => Directory.EnumerateFiles(appDir, "*.axaml", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
                        !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<string> EnumerateViewAndControlAxamlFiles(string appDir)
        => EnumerateAppAxamlFiles(appDir)
            .Where(file =>
            {
                var rel = NormalizeRelPath(appDir, file);
                return rel.StartsWith("Views/", StringComparison.OrdinalIgnoreCase) ||
                       rel.StartsWith("Controls/", StringComparison.OrdinalIgnoreCase);
            });

    private static string NormalizeRelPath(string rootDir, string fullPath)
        => Path.GetRelativePath(rootDir, fullPath).Replace('\\', '/');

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
}
