using System.Xml.Linq;
using AwesomeAssertions;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Architecture;

[Trait(TestCategories.Key, TestCategories.Architecture)]
public sealed class UiAccessibilityAndDesignGuardrailTests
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

    private static readonly string[] RequiredDynamicTypographyKeys =
    [
        "HeadlineFontFamily",
        "AppFontFamily",
        "MonoFontFamily",
        "DynamicListFontSize",
        "DynamicListLineHeight",
        "DynamicListSubFontSize",
        "DynamicListSubLineHeight",
        "DynamicPreviewFontSize",
        "DynamicPreviewLineHeight",
        "DynamicMonoFontSize",
        "DynamicMonoLineHeight",
        "DynamicListFontWeight",
        "DynamicQuickPasteSummaryMaxLines",
        "DynamicQuickPasteSummaryWrapping",
        "DynamicQuickPreviewBoxHeight"
    ];

    [Fact]
    public void SettingsWindow_And_AllModularTabViews_PassWcagAccessibilityAndFluentComboGuardrail()
    {
        var viewsDir = Path.Combine(LocateRepoRoot(), "src", "NetClip.App", "Views");
        var settingsTabsDir = Path.Combine(viewsDir, "Settings");

        // 1. SettingsWindow.axaml must keep its lazy ActiveTabHost ContentControl shell
        var shellDoc = XDocument.Load(Path.Combine(viewsDir, "SettingsWindow.axaml"));
        shellDoc.Descendants()
            .Where(e => e.Name.LocalName == "ContentControl")
            .Should()
            .Contain(
                c => c.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "ActiveTabHost"),
                "SettingsWindow must host modular tab views lazily via ActiveTabHost");

        // 2. Dynamically discover ALL Settings*TabView.axaml views (including OCR and any future tabs)
        var tabFiles = Directory.EnumerateFiles(settingsTabsDir, "Settings*TabView.axaml", SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        tabFiles.Count.Should().BeGreaterThanOrEqualTo(
            7,
            "all modular Settings tab views (General, Hotkeys, Privacy, LanSync, Appearance, Storage, Ocr) must be discovered");

        var missingA11y = new List<string>();
        var hardcodedA11y = new List<string>();
        var missingFluentCombo = new List<string>();

        foreach (var fullPath in tabFiles)
        {
            var fileName = Path.GetFileName(fullPath);
            var doc = XDocument.Load(fullPath);

            // 100% localized WCAG AutomationProperties.Name coverage on interactive form controls
            foreach (var elem in doc.Descendants().Where(e => InteractiveFormControlNames.Contains(e.Name.LocalName)))
            {
                var autoName = elem.Attributes().FirstOrDefault(a => a.Name.LocalName == "AutomationProperties.Name")?.Value?.Trim();
                if (string.IsNullOrWhiteSpace(autoName))
                {
                    missingA11y.Add($"{fileName}: <{elem.Name.LocalName}>");
                }
                else if (!(autoName.StartsWith('{') && autoName.EndsWith('}')))
                {
                    hardcodedA11y.Add($"{fileName}: <{elem.Name.LocalName} AutomationProperties.Name=\"{autoName}\">");
                }
            }

            // 100% FluentCombo style class coverage on all ComboBoxes
            foreach (var combo in doc.Descendants().Where(e => e.Name.LocalName == "ComboBox"))
            {
                var classes = combo.Attribute("Classes")?.Value ?? string.Empty;
                if (!classes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("FluentCombo"))
                {
                    missingFluentCombo.Add($"{fileName}: ComboBox missing FluentCombo");
                }
            }
        }

        missingA11y.Should().BeEmpty("every interactive Settings form control must declare AutomationProperties.Name");
        hardcodedA11y.Should().BeEmpty("Settings AutomationProperties.Name values must use {{loc:Tr ...}} or bindings instead of hardcoded text");
        missingFluentCombo.Should().BeEmpty("every Settings ComboBox must apply the FluentCombo style class");
    }

    [Fact]
    public void DesignTokens_MustDeclareAllRequiredDynamicTypographyKeys()
    {
        var tokensPath = Path.Combine(LocateRepoRoot(), "src", "NetClip.App", "Styles", "DesignTokens.axaml");
        var doc = XDocument.Load(tokensPath);

        var declaredKeys = doc.Descendants()
            .Select(e => e.Attribute(XamlNs + "Key")?.Value)
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k!)
            .ToHashSet(StringComparer.Ordinal);

        var missingTokens = RequiredDynamicTypographyKeys
            .Where(k => !declaredKeys.Contains(k))
            .ToList();

        missingTokens.Should().BeEmpty("DesignTokens.axaml must declare every dynamic typography resource key");
    }

    [Fact]
    public void TypographyAndQuickPasteViews_MustPreserveDynamicMonoBindingsAndFlyoutAccessibility()
    {
        var appDir = Path.Combine(LocateRepoRoot(), "src", "NetClip.App");

        // 1. QuickPasteWindow: QuickTypographyButton and every button in its Flyout declare AutomationProperties.Name
        var qpDoc = XDocument.Load(Path.Combine(appDir, "Views", "QuickPasteWindow.axaml"));
        var aaButton = qpDoc.Descendants().FirstOrDefault(e =>
            e.Name.LocalName == "Button" &&
            e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "QuickTypographyButton"));
        aaButton.Should().NotBeNull("QuickPasteWindow must expose QuickTypographyButton");
        aaButton!.Attributes().FirstOrDefault(a => a.Name.LocalName == "AutomationProperties.Name")?.Value
            .Should().NotBeNullOrWhiteSpace();

        var missingFlyoutAria = aaButton.Descendants()
            .Where(e => e.Name.LocalName == "Button")
            .Where(b => string.IsNullOrWhiteSpace(b.Attributes().FirstOrDefault(a => a.Name.LocalName == "AutomationProperties.Name")?.Value))
            .Select(b => b.Attribute(XamlNs + "Name")?.Value ?? b.ToString())
            .ToList();
        missingFlyoutAria.Should().BeEmpty("every button inside QuickTypographyFlyout must set AutomationProperties.Name");

        // 2. WorkbenchView: line gutter & code/LaTeX SyntaxHighlightedTextBlock align on DynamicMonoFontSize + DynamicMonoLineHeight
        var wbDoc = XDocument.Load(Path.Combine(appDir, "Views", "WorkbenchView.axaml"));
        var gutterTb = wbDoc.Descendants().First(e =>
            e.Name.LocalName == "TextBlock" &&
            e.Attribute("Text")?.Value == "{Binding InspectorLineNumbersText}");
        var codeTb = wbDoc.Descendants().First(e =>
            e.Name.LocalName == "SyntaxHighlightedTextBlock" &&
            e.Attribute("CodeText")?.Value == "{Binding InspectorMainCodeText}");

        gutterTb.Attribute("FontSize")?.Value.Should().Be("{DynamicResource DynamicMonoFontSize}");
        gutterTb.Attribute("LineHeight")?.Value.Should().Be("{DynamicResource DynamicMonoLineHeight}");
        codeTb.Attribute("FontSize")?.Value.Should().Be(gutterTb.Attribute("FontSize")?.Value);
        codeTb.Attribute("LineHeight")?.Value.Should().Be(gutterTb.Attribute("LineHeight")?.Value);

        var latexSourceTb = wbDoc.Descendants().First(e =>
            e.Name.LocalName == "SyntaxHighlightedTextBlock" &&
            e.Attribute("LanguageKind")?.Value == "Latex");
        latexSourceTb.Attribute("FontSize")?.Value.Should().Be("{DynamicResource DynamicMonoFontSize}");
        latexSourceTb.Attribute("LineHeight")?.Value.Should().Be("{DynamicResource DynamicMonoLineHeight}");

        // 3. ClipEditorDialog & LatexFormulaView use dynamic monospace typography tokens
        var clipEditorDoc = XDocument.Load(Path.Combine(appDir, "Views", "ClipEditorDialog.axaml"));
        var editorTextBox = clipEditorDoc.Descendants().First(e =>
            e.Name.LocalName == "TextBox" &&
            e.Attribute("Text")?.Value == "{Binding ContentText}");
        editorTextBox.Attribute("FontSize")?.Value.Should().Be("{DynamicResource DynamicMonoFontSize}");

        var latexControlDoc = XDocument.Load(Path.Combine(appDir, "Controls", "LatexFormulaView.axaml"));
        var fallbackSource = latexControlDoc.Descendants().First(e => e.Name.LocalName == "SyntaxHighlightedTextBlock");
        fallbackSource.Attribute("FontSize")?.Value.Should().Be("{DynamicResource DynamicMonoFontSize}");
        fallbackSource.Attribute("LineHeight")?.Value.Should().Be("{DynamicResource DynamicMonoLineHeight}");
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
}
