using System.Reflection;
using System.Xml.Linq;
using Avalonia.Animation;
using Avalonia.Media;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Unit)]
public sealed class ItemSwitchTransitionTests
{
    private static readonly XNamespace AvaloniaNs = "https://github.com/avaloniaui";
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void DesignTokens_DefinesThemeMatchedZeroAlphaTransparentSurfaceBrush_WithZeroDarkLuminanceOvershoot()
    {
        var tokensPath = Path.Combine(LocateRepoRoot(), "src", "NetClip.App", "Styles", "DesignTokens.axaml");
        var doc = XDocument.Load(tokensPath);

        var lightColors = LoadThemeBrushColors(doc, "Light");
        var darkColors = LoadThemeBrushColors(doc, "Dark");

        Assert.True(lightColors.TryGetValue("TransparentSurfaceBrush", out var lightTransparent),
            "Light ThemeDictionary must define TransparentSurfaceBrush.");
        Assert.True(darkColors.TryGetValue("TransparentSurfaceBrush", out var darkTransparent),
            "Dark ThemeDictionary must define TransparentSurfaceBrush.");

        // Both must be completely invisible (A == 0)
        Assert.Equal((byte)0, lightTransparent.A);
        Assert.Equal((byte)0, darkTransparent.A);

        // Dark transparent brush must NOT use transparent white (#00FFFFFF), which causes a bright gray flash
        // when Avalonia's unpremultiplied gamma-2.2 BrushTransition interpolates toward dark colors.
        Assert.True(RelativeLuminance255(darkTransparent) < 40.0,
            $"Dark TransparentSurfaceBrush RGB ({darkTransparent}) is too bright and will flash gray during BrushTransition.");

        // Measure actual Avalonia ISolidColorBrushAnimator interpolation across Dark & Light state brushes.
        string[] darkTargets =
        [
            "SurfaceContainerLowBrush",
            "SurfaceContainerHighBrush",
            "SurfaceContainerHighestBrush",
            "SecondaryContainerBrush",
            "ActiveTabBrush",
            "PrimaryContainerBrush",
            "ErrorContainerBrush",
            "ErrorBrush",
            "SecondaryBrush"
        ];
        var darkBackdrop = darkColors["SurfaceContainerLowBrush"];
        foreach (var key in darkTargets)
        {
            var overshoot = MeasureMaxLuminanceOvershoot(darkTransparent, darkColors[key], darkBackdrop);
            Assert.True(overshoot <= 2.0,
                $"Dark transition TransparentSurfaceBrush -> {key} ({darkColors[key]}) had luminance overshoot {overshoot:F2} (> 2.0).");
        }

        string[] lightTargets =
        [
            "SurfaceContainerLowBrush",
            "SurfaceContainerHighBrush",
            "SurfaceContainerHighestBrush",
            "SecondaryContainerBrush",
            "ActiveTabBrush",
            "PrimaryContainerBrush",
            "ErrorContainerBrush",
            "ErrorBrush",
            "SecondaryBrush"
        ];
        var lightBackdrop = lightColors["SurfaceContainerLowBrush"];
        foreach (var key in lightTargets)
        {
            var overshoot = MeasureMaxLuminanceOvershoot(lightTransparent, lightColors[key], lightBackdrop);
            Assert.True(overshoot <= 2.0,
                $"Light transition TransparentSurfaceBrush -> {key} ({lightColors[key]}) had luminance overshoot {overshoot:F2} (> 2.0).");
        }
    }

    [Fact]
    public void ControlsAxaml_ClipListItems_HaveNoBackgroundBrushTransition_AndCoverAllPressedSelectedStates()
    {
        var controlsPath = Path.Combine(LocateRepoRoot(), "src", "NetClip.App", "Styles", "Controls.axaml");
        var doc = XDocument.Load(controlsPath);
        var styles = doc.Descendants(AvaloniaNs + "Style").ToList();

        // 1. ListBox.ClipList ListBoxItem must NOT attach BrushTransition on ContentPresenter Background
        // (avoids white-dip lag in Light mode, gray flash in Dark mode, and desync with instant ActiveLeftIndicator/badges).
        var clipListTransitionStyles = styles
            .Where(s =>
            {
                var sel = s.Attribute("Selector")?.Value ?? string.Empty;
                return sel.Contains("ListBoxItem", StringComparison.Ordinal) &&
                       s.Descendants(AvaloniaNs + "BrushTransition").Any();
            })
            .ToList();
        Assert.Empty(clipListTransitionStyles);

        // 2. ListBox.ClipList ListBoxItem must explicitly override :pressed and :selected:pressed so FluentTheme's
        // translucent white (#33FFFFFF) / black (#33000000) pressed brush never leaks during clicks.
        var selectors = styles.Select(s => s.Attribute("Selector")?.Value ?? string.Empty).ToList();
        Assert.Contains(selectors, s => s.Contains("ListBox.ClipList ListBoxItem:pressed", StringComparison.Ordinal));
        Assert.Contains(selectors, s => s.Contains("ListBox.ClipList ListBoxItem:selected:pressed", StringComparison.Ordinal));
        Assert.Contains(selectors, s => s.Contains("ListBox.ClipList ListBoxItem:selected:not(:focus)", StringComparison.Ordinal));
    }

    [Fact]
    public void ControlsAxaml_NoTransitionedButtonOrListItem_UsesRawTransparentWhiteBrush()
    {
        var controlsPath = Path.Combine(LocateRepoRoot(), "src", "NetClip.App", "Styles", "Controls.axaml");
        var doc = XDocument.Load(controlsPath);
        var styles = doc.Descendants(AvaloniaNs + "Style").ToList();

        var offenders = new List<string>();
        foreach (var style in styles)
        {
            var selector = style.Attribute("Selector")?.Value ?? string.Empty;
            var isButtonOrListItem = selector.Contains("Button", StringComparison.Ordinal) ||
                                     selector.Contains("ListBoxItem", StringComparison.Ordinal);
            if (!isButtonOrListItem)
            {
                continue;
            }

            foreach (var setter in style.Elements(AvaloniaNs + "Setter"))
            {
                var prop = setter.Attribute("Property")?.Value;
                var val = setter.Attribute("Value")?.Value;
                if ((prop is "Background" or "BorderBrush") &&
                    string.Equals(val, "Transparent", StringComparison.OrdinalIgnoreCase))
                {
                    offenders.Add($"{selector} -> {prop}=\"{val}\"");
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "Button/ListBoxItem styles must use {DynamicResource TransparentSurfaceBrush} instead of raw Transparent (#00FFFFFF):\n" +
            string.Join("\n", offenders));
    }

    [Fact]
    public void ControlsAxaml_TabBtnNavItemChipFilter_CoverHoverAndPressedWithoutFluentThemeLeaks()
    {
        var controlsPath = Path.Combine(LocateRepoRoot(), "src", "NetClip.App", "Styles", "Controls.axaml");
        var doc = XDocument.Load(controlsPath);
        var styles = doc.Descendants(AvaloniaNs + "Style").ToList();

        static bool HasSetter(IEnumerable<XElement> allStyles, string selectorSubstring, string propertyName) =>
            allStyles.Any(s =>
                (s.Attribute("Selector")?.Value ?? string.Empty).Contains(selectorSubstring, StringComparison.Ordinal) &&
                s.Elements(AvaloniaNs + "Setter").Any(st => st.Attribute("Property")?.Value == propertyName));

        // TabBtn previously omitted Background on :pointerover and :pressed, leaking FluentTheme's #66FFFFFF press flash!
        Assert.True(HasSetter(styles, "Button.TabBtn:pointerover", "Background"),
            "Button.TabBtn:pointerover must explicitly set Background.");
        Assert.True(HasSetter(styles, "Button.TabBtn:pressed", "Background"),
            "Button.TabBtn:pressed must explicitly set Background.");
        Assert.True(HasSetter(styles, "Button.TabBtn.active:pressed", "Background"),
            "Button.TabBtn.active:pressed must preserve active tab Background.");

        // NavItem / MenuItemBtn / BtnIcon must preserve active background on .active:pressed
        Assert.True(HasSetter(styles, "Button.NavItem.active:pressed", "Background"),
            "Button.NavItem.active:pressed must preserve active Background.");
        Assert.True(HasSetter(styles, "Button.MenuItemBtn.active:pressed", "Background"),
            "Button.MenuItemBtn.active:pressed must preserve active Background.");
        Assert.True(HasSetter(styles, "Button.BtnIcon.active:pressed", "Background"),
            "Button.BtnIcon.active:pressed must preserve active Background.");

        // ChipFilter:pointerover must explicitly preserve BorderBrush so FluentTheme's Transparent border doesn't leak
        Assert.True(HasSetter(styles, "Button.ChipFilter:pointerover", "BorderBrush"),
            "Button.ChipFilter:pointerover must explicitly preserve BorderBrush.");
        Assert.True(HasSetter(styles, "Button.ChipFilter:pressed", "Background"),
            "Button.ChipFilter:pressed must explicitly set Background.");
        Assert.True(HasSetter(styles, "Button.ChipFilter.active:pressed", "Background"),
            "Button.ChipFilter.active:pressed must preserve active Background.");

        // ChipPrimaryActive must explicitly style :pointerover and :pressed
        Assert.True(HasSetter(styles, "Button.ChipPrimaryActive:pointerover", "Background"),
            "Button.ChipPrimaryActive:pointerover must explicitly set Background.");
        Assert.True(HasSetter(styles, "Button.ChipPrimaryActive:pressed", "Background"),
            "Button.ChipPrimaryActive:pressed must explicitly set Background.");
    }

    private static Dictionary<string, Color> LoadThemeBrushColors(XDocument doc, string themeKey)
    {
        var themeDict = doc.Descendants(AvaloniaNs + "ResourceDictionary")
            .First(d => string.Equals(d.Attribute(XamlNs + "Key")?.Value, themeKey, StringComparison.Ordinal));

        var map = new Dictionary<string, Color>(StringComparer.Ordinal);
        foreach (var brush in themeDict.Elements(AvaloniaNs + "SolidColorBrush"))
        {
            var key = brush.Attribute(XamlNs + "Key")?.Value;
            var colorText = brush.Attribute("Color")?.Value;
            if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(colorText) &&
                Color.TryParse(colorText, out var parsed))
            {
                map[key] = parsed;
            }
        }

        return map;
    }

    private static double MeasureMaxLuminanceOvershoot(Color fromColor, Color toColor, Color backdropColor)
    {
        var animatorType = typeof(BrushTransition).Assembly
            .GetType("Avalonia.Animation.Animators.ISolidColorBrushAnimator", throwOnError: true)!;
        var animator = Activator.CreateInstance(animatorType)!;
        var interpolate = animatorType.GetMethod("Interpolate", BindingFlags.Instance | BindingFlags.Public)!;

        var startBrush = new SolidColorBrush(fromColor);
        var endBrush = new SolidColorBrush(toColor);

        var startLum = CompositeLuminance(startBrush, backdropColor);
        var endLum = CompositeLuminance(endBrush, backdropColor);
        var minLum = Math.Min(startLum, endLum);
        var maxLum = Math.Max(startLum, endLum);

        var worstOvershoot = 0.0;
        for (var i = 0; i <= 20; i++)
        {
            var t = i / 20.0;
            var mid = (ISolidColorBrush)interpolate.Invoke(animator, [t, startBrush, endBrush])!;
            var midLum = CompositeLuminance(mid, backdropColor);
            var overshoot = Math.Max(0.0, Math.Max(midLum - maxLum, minLum - midLum));
            if (overshoot > worstOvershoot)
            {
                worstOvershoot = overshoot;
            }
        }

        return worstOvershoot;
    }

    private static double CompositeLuminance(ISolidColorBrush brush, Color backdrop)
    {
        var a = (brush.Color.A / 255.0) * brush.Opacity;
        var r = brush.Color.R * a + backdrop.R * (1.0 - a);
        var g = brush.Color.G * a + backdrop.G * (1.0 - a);
        var b = brush.Color.B * a + backdrop.B * (1.0 - a);
        return 0.299 * r + 0.587 * g + 0.114 * b;
    }

    private static double RelativeLuminance255(Color c)
        => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;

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

        throw new DirectoryNotFoundException("Could not locate NetClip.sln from test base directory.");
    }
}
