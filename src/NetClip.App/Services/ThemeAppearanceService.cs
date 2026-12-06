using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using NetClip.Core.Models;
using NetClip.Platform.Windows;

namespace NetClip.App.Services;

public sealed record TypographyMetrics(
    double ListFontSize,
    double ListLineHeight,
    double ListSubFontSize,
    double ListSubLineHeight,
    double PreviewFontSize,
    double PreviewLineHeight,
    double MonoFontSize,
    double MonoLineHeight,
    FontWeight ListFontWeight,
    int QuickPasteSummaryMaxLines,
    TextWrapping QuickPasteSummaryWrapping,
    double QuickPreviewBoxHeight,
    Thickness ListRowPadding,
    Thickness WorkbenchRowPadding);

/// <summary>
/// Central live appearance engine implementing Screen 05/13:
/// - Light Fluent / Dark Mica / Follow System theme switching
/// - Dynamic Primary Accent Color (4 presets, custom HEX, or Windows DWM Accent sync)
/// - Backdrop Material (Mica / Acrylic / Solid) & Opacity (60-100%)
/// - UI, Headline, CJK Fallback & Monospace font stacks, adaptive line heights, weights, and row density
/// </summary>
public static class ThemeAppearanceService
{
    private sealed record TrackedWindowEntry(WeakReference<Window> WindowRef, bool AllowBackdropMaterial);

    private static readonly List<TrackedWindowEntry> TrackedWindows = new();

    public static Action<nint>? NativeRoundedShadowHook { get; set; }

    public static void RegisterWindow(
        Window window,
        AppSettings? currentSettings = null,
        bool enableNativeRoundedShadow = true,
        bool allowBackdropMaterial = true)
    {
        TrackedWindows.RemoveAll(entry => !entry.WindowRef.TryGetTarget(out _));
        var existingIndex = TrackedWindows.FindIndex(entry =>
            entry.WindowRef.TryGetTarget(out var w) && ReferenceEquals(w, window));
        if (existingIndex < 0)
        {
            TrackedWindows.Add(new TrackedWindowEntry(new WeakReference<Window>(window), allowBackdropMaterial));
            EventHandler? onClosed = null;
            onClosed = (_, _) =>
            {
                window.Closed -= onClosed;
                UnregisterWindow(window);
            };
            window.Closed += onClosed;

            if (enableNativeRoundedShadow)
            {
                void ApplyNativeChrome()
                {
                    var hwnd = window.TryGetPlatformHandle()?.Handle ?? nint.Zero;
                    if (hwnd != nint.Zero)
                    {
                        NativeRoundedShadowHook?.Invoke(hwnd);
                    }
                }

                window.Opened += (_, _) => ApplyNativeChrome();
                ApplyNativeChrome();
            }
        }
        else
        {
            TrackedWindows[existingIndex] = TrackedWindows[existingIndex] with
            {
                AllowBackdropMaterial = allowBackdropMaterial
            };
        }

        if (!allowBackdropMaterial)
        {
            ApplyWindowMaterial(window, currentSettings ?? new AppSettings(), allowBackdropMaterial: false);
        }
        else if (currentSettings is not null)
        {
            ApplyWindowMaterial(window, currentSettings, allowBackdropMaterial: true);
        }
    }

    public static void UnregisterWindow(Window window)
    {
        TrackedWindows.RemoveAll(entry =>
            !entry.WindowRef.TryGetTarget(out var w) || ReferenceEquals(w, window));
    }

    public static int TrackedWindowCount
    {
        get
        {
            TrackedWindows.RemoveAll(entry => !entry.WindowRef.TryGetTarget(out _));
            return TrackedWindows.Count;
        }
    }

    public static void ApplyAll(AppSettings settings)
    {
        var app = Application.Current;
        if (app is null)
        {
            return;
        }

        // 1. Theme variant
        app.RequestedThemeVariant = settings.ThemeMode switch
        {
            AppThemeMode.Light => ThemeVariant.Light,
            AppThemeMode.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };

        // 2. Dynamic Accent Color (with optional Windows System Accent sync)
        var effectiveHex = settings.AccentColorHex;
        if (settings.SyncWindowsAccentColor)
        {
            var winHex = WindowsAccentColorHelper.TryGetSystemAccentColorHex();
            if (!string.IsNullOrWhiteSpace(winHex))
            {
                effectiveHex = winHex;
            }
        }

        ApplyAccentColor(app.Resources, effectiveHex);

        // 3 & 4. Dynamic Font Families, Adaptive Line Heights, Weights, Density & Preview Sizing
        ApplyTypographyResources(app.Resources, settings);

        // 5. Apply surface backdrop alpha (keeping Window.Opacity = 1.0 so text & icons stay razor-sharp!)
        ApplySurfaceOpacity(app.Resources, settings);

        // 6. Apply Window Material & theme-matching icon to every tracked window
        var isDark = app.ActualThemeVariant == ThemeVariant.Dark;
        var themedWindowIcon = AppIconFactory.CreateWindowIcon(isDark);
        TrackedWindows.RemoveAll(entry => !entry.WindowRef.TryGetTarget(out _));
        foreach (var entry in TrackedWindows)
        {
            if (entry.WindowRef.TryGetTarget(out var win))
            {
                ApplyWindowMaterial(win, settings, entry.AllowBackdropMaterial);
                win.Icon = themedWindowIcon;
            }
        }
    }

    public static IReadOnlyList<WindowTransparencyLevel> ResolveTransparencyLevels(
        AppSettings settings,
        bool allowBackdropMaterial = true)
    {
        if (!allowBackdropMaterial)
        {
            return [WindowTransparencyLevel.Transparent];
        }

        return settings.WindowMaterial switch
        {
            WindowBackdropMaterial.Mica => [WindowTransparencyLevel.Mica, WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Transparent],
            WindowBackdropMaterial.Acrylic => [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.Transparent],
            _ => [WindowTransparencyLevel.Transparent, WindowTransparencyLevel.None]
        };
    }

    public static void ApplyWindowMaterial(Window window, AppSettings settings, bool allowBackdropMaterial = true)
    {
        window.TransparencyLevelHint = ResolveTransparencyLevels(settings, allowBackdropMaterial);

        // Keep window opacity at 1.0 so text/icons never wash out; translucency is applied to background surface brushes.
        window.Opacity = 1.0;
    }

    private static readonly (string Key, string LightHex, string DarkHex)[] TranslucentSurfaceTokens =
    [
        ("SurfaceBrush", "#F8F9FA", "#111415"),
        ("SurfaceContainerLowBrush", "#F3F4F5", "#191C1D"),
        ("SurfaceContainerLowestBrush", "#FFFFFF", "#0C0F10"),
        ("ToolbarSurfaceBrush", "#FFFFFF", "#191C1D"),
        ("ListSurfaceBrush", "#FFFFFF", "#111415")
    ];

    public static void ApplySurfaceOpacity(IResourceDictionary rootResources, AppSettings settings)
    {
        var alpha = settings.WindowMaterial == WindowBackdropMaterial.Solid
            ? (byte)255
            : (byte)Math.Clamp((int)Math.Round(Math.Clamp(settings.WindowOpacityPercent, 60, 100) * 2.55), 153, 255);

        foreach (var dict in EnumerateResourceDictionaries(rootResources))
        {
            ApplySurfaceAlphaToVariant(dict, ThemeVariant.Light, alpha, isDark: false);
            ApplySurfaceAlphaToVariant(dict, ThemeVariant.Dark, alpha, isDark: true);
        }
    }

    private static IEnumerable<ResourceDictionary> EnumerateResourceDictionaries(IResourceProvider? provider)
    {
        if (provider is null)
        {
            yield break;
        }

        if (provider is ResourceInclude include)
        {
            foreach (var nested in EnumerateResourceDictionaries(include.Loaded))
            {
                yield return nested;
            }

            yield break;
        }

        if (provider is ResourceDictionary dict)
        {
            yield return dict;
            foreach (var merged in dict.MergedDictionaries)
            {
                foreach (var nested in EnumerateResourceDictionaries(merged))
                {
                    yield return nested;
                }
            }
        }
    }

    private static void ApplySurfaceAlphaToVariant(ResourceDictionary dict, ThemeVariant variant, byte alpha, bool isDark)
    {
        if (!dict.ThemeDictionaries.TryGetValue(variant, out var themeProvider) ||
            themeProvider is not ResourceDictionary themeDict)
        {
            return;
        }

        foreach (var (key, lightHex, darkHex) in TranslucentSurfaceTokens)
        {
            var baseColor = Color.Parse(isDark ? darkHex : lightHex);
            themeDict[key] = new SolidColorBrush(Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B));
        }
    }

    public static void ApplyAccentColor(IResourceDictionary rootResources, string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex) || !Color.TryParse(hex.Trim(), out var lightPrimary))
        {
            lightPrimary = Color.Parse(AppSettings.DefaultAccentColorHex);
        }

        // Compute tonal light & dark primary tokens faithfully
        var isDefaultCrimson = lightPrimary == Color.Parse("#900708");
        var lightOnPrimary = RelativeLuminance(lightPrimary) > 0.55 ? Colors.Black : Colors.White;
        var lightContainer = isDefaultCrimson
            ? Color.Parse("#FFDAD5")
            : Blend(lightPrimary, Colors.White, 0.82);
        var lightOnContainer = isDefaultCrimson
            ? Color.Parse("#410001")
            : Blend(lightPrimary, Colors.Black, 0.55);

        var darkPrimary = isDefaultCrimson
            ? Color.Parse("#FFB4AA")
            : Blend(lightPrimary, Colors.White, 0.58);
        var darkOnPrimary = isDefaultCrimson
            ? Color.Parse("#690003")
            : Blend(lightPrimary, Colors.Black, 0.65);
        var darkContainer = isDefaultCrimson
            ? Color.Parse("#910809")
            : Blend(lightPrimary, Colors.Black, 0.15);
        var darkOnContainer = isDefaultCrimson
            ? Color.Parse("#FFDAD5")
            : Blend(lightPrimary, Colors.White, 0.82);

        UpdateThemeDict(rootResources, ThemeVariant.Light, lightPrimary, lightOnPrimary, lightContainer, lightOnContainer);
        UpdateThemeDict(rootResources, ThemeVariant.Dark, darkPrimary, darkOnPrimary, darkContainer, darkOnContainer);
    }

    private static void UpdateThemeDict(
        IResourceDictionary rootResources,
        ThemeVariant variant,
        Color primary,
        Color onPrimary,
        Color container,
        Color onContainer)
    {
        foreach (var dict in EnumerateResourceDictionaries(rootResources))
        {
            if (dict.ThemeDictionaries.TryGetValue(variant, out var themeProvider) &&
                themeProvider is ResourceDictionary themeDict)
            {
                themeDict["PrimaryBrush"] = new SolidColorBrush(primary);
                themeDict["OnPrimaryBrush"] = new SolidColorBrush(onPrimary);
                themeDict["PrimaryContainerBrush"] = new SolidColorBrush(container);
                themeDict["OnPrimaryContainerBrush"] = new SolidColorBrush(onContainer);
                themeDict["AccentBrush"] = new SolidColorBrush(primary);
                themeDict["AccentStrongBrush"] = new SolidColorBrush(primary);
                themeDict["AccentSoftBrush"] = new SolidColorBrush(container);
            }
        }
    }

    public static TypographyMetrics ComputeTypographyMetrics(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var listFontSize = (double)Math.Clamp(settings.ListFontSize, AppSettings.MinListFontSize, AppSettings.MaxListFontSize);
        var listLineHeight = Math.Round(listFontSize * 1.42);
        var subFontSize = Math.Max(AppSettings.MinListFontSize, listFontSize - 1);
        var subLineHeight = Math.Round(subFontSize * 1.42);

        var previewFontSize = Math.Clamp(listFontSize - 1, AppSettings.MinListFontSize, AppSettings.MaxListFontSize);
        var previewLineHeight = Math.Round(previewFontSize * 1.45);

        var monoFontSize = (double)Math.Clamp(settings.MonoFontSize, AppSettings.MinMonoFontSize, AppSettings.MaxMonoFontSize);
        var monoLineHeight = Math.Round(monoFontSize * 1.50);

        var listWeight = settings.ListFontWeight switch
        {
            ListFontWeightPreset.Medium => FontWeight.Medium,
            ListFontWeightPreset.SemiBold => FontWeight.SemiBold,
            _ => FontWeight.Normal
        };

        var summaryMaxLines = Math.Clamp(
            settings.QuickPasteSummaryMaxLines,
            AppSettings.MinQuickPasteSummaryMaxLines,
            AppSettings.MaxQuickPasteSummaryMaxLines);
        var summaryWrapping = summaryMaxLines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap;

        var dominantPreviewLineHeight = Math.Max(previewLineHeight, monoLineHeight);
        var quickPreviewBoxHeight = Math.Clamp(Math.Round(dominantPreviewLineHeight * 3.8 + 8.0), 76.0, 148.0);

        var (qpPad, wbPad) = settings.RowDensity switch
        {
            ListRowDensity.Compact => (new Thickness(16, 4), new Thickness(12, 5)),
            ListRowDensity.Comfortable => (new Thickness(16, 12), new Thickness(12, 12)),
            _ => (new Thickness(16, 8), new Thickness(12, 8))
        };

        return new TypographyMetrics(
            listFontSize,
            listLineHeight,
            subFontSize,
            subLineHeight,
            previewFontSize,
            previewLineHeight,
            monoFontSize,
            monoLineHeight,
            listWeight,
            summaryMaxLines,
            summaryWrapping,
            quickPreviewBoxHeight,
            qpPad,
            wbPad);
    }

    public static void ApplyTypographyResources(IResourceDictionary resources, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(settings);

        var metrics = ComputeTypographyMetrics(settings);

        resources["AppFontFamily"] = ResolveUiFontFamily(settings.UiFontFamily, settings.CjkFallbackFontFamily);
        resources["HeadlineFontFamily"] = ResolveHeadlineFontFamily(settings.UiFontFamily, settings.CjkFallbackFontFamily);
        resources["MonoFontFamily"] = ResolveMonoFontFamily(settings.MonoFontFamily, settings.CjkFallbackFontFamily);

        resources["DynamicListFontSize"] = metrics.ListFontSize;
        resources["DynamicListLineHeight"] = metrics.ListLineHeight;
        resources["DynamicListSubFontSize"] = metrics.ListSubFontSize;
        resources["DynamicListSubLineHeight"] = metrics.ListSubLineHeight;
        resources["DynamicPreviewFontSize"] = metrics.PreviewFontSize;
        resources["DynamicPreviewLineHeight"] = metrics.PreviewLineHeight;
        resources["DynamicMonoFontSize"] = metrics.MonoFontSize;
        resources["DynamicMonoLineHeight"] = metrics.MonoLineHeight;
        resources["DynamicListFontWeight"] = metrics.ListFontWeight;
        resources["DynamicQuickPasteSummaryMaxLines"] = metrics.QuickPasteSummaryMaxLines;
        resources["DynamicQuickPasteSummaryWrapping"] = metrics.QuickPasteSummaryWrapping;
        resources["DynamicQuickPreviewBoxHeight"] = metrics.QuickPreviewBoxHeight;
        resources["DynamicListRowPadding"] = metrics.ListRowPadding;
        resources["DynamicWorkbenchRowPadding"] = metrics.WorkbenchRowPadding;
    }

    public static FontFamily ResolveUiFontFamily(string? selection)
        => ResolveUiFontFamily(selection, cjkFallback: null);

    public static FontFamily ResolveUiFontFamily(string? selection, string? cjkFallback)
    {
        var cjkChain = ResolveCjkChain(cjkFallback);
        var trimmed = selection?.Trim();
        var tokens = new List<string>(8);

        if (string.IsNullOrWhiteSpace(trimmed) ||
            string.Equals(trimmed, AppSettings.DefaultUiFontFamily, StringComparison.OrdinalIgnoreCase))
        {
            tokens.Add("avares://NetClip/Assets/Fonts#Reddit Sans");
            tokens.AddRange(cjkChain);
            tokens.Add("Segoe UI");
            tokens.Add("sans-serif");
            return BuildSafeFontFamily(tokens, "avares://NetClip/Assets/Fonts#Reddit Sans, Microsoft YaHei UI, Segoe UI, sans-serif");
        }

        if (string.Equals(trimmed, FontCatalogService.BundledInterFontValue, StringComparison.OrdinalIgnoreCase))
        {
            tokens.Add("fonts:Inter#Inter");
            tokens.AddRange(cjkChain);
            tokens.Add("Segoe UI");
            tokens.Add("sans-serif");
            return BuildSafeFontFamily(tokens, "fonts:Inter#Inter, Microsoft YaHei UI, Segoe UI, sans-serif");
        }

        if (string.Equals(trimmed, "Segoe UI Variable", StringComparison.OrdinalIgnoreCase))
        {
            tokens.Add("Segoe UI Variable");
            tokens.Add("Segoe UI");
            tokens.AddRange(cjkChain);
            tokens.Add("sans-serif");
            return BuildSafeFontFamily(tokens, "Segoe UI Variable, Segoe UI, Microsoft YaHei UI, sans-serif");
        }

        if (string.Equals(trimmed, "Noto Sans SC 思源黑体", StringComparison.OrdinalIgnoreCase))
        {
            tokens.Add("Noto Sans SC");
            tokens.Add("Source Han Sans SC");
            tokens.AddRange(cjkChain);
            tokens.Add("Segoe UI");
            tokens.Add("sans-serif");
            return BuildSafeFontFamily(tokens, "Noto Sans SC, Source Han Sans SC, Microsoft YaHei UI, sans-serif");
        }

        var customTokens = ExtractSafeFontTokens(trimmed);
        if (customTokens.Count == 0)
        {
            tokens.Add("avares://NetClip/Assets/Fonts#Reddit Sans");
        }
        else
        {
            tokens.AddRange(customTokens);
        }

        tokens.AddRange(cjkChain);
        tokens.Add("Segoe UI");
        tokens.Add("sans-serif");
        return BuildSafeFontFamily(tokens, "avares://NetClip/Assets/Fonts#Reddit Sans, Microsoft YaHei UI, Segoe UI, sans-serif");
    }

    public static FontFamily ResolveHeadlineFontFamily(string? uiSelection, string? cjkFallback = null)
    {
        var trimmed = uiSelection?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed) ||
            string.Equals(trimmed, AppSettings.DefaultUiFontFamily, StringComparison.OrdinalIgnoreCase))
        {
            var tokens = new List<string>(6)
            {
                "avares://NetClip/Assets/Fonts#Red Hat Display"
            };
            tokens.AddRange(ResolveCjkChain(cjkFallback));
            tokens.Add("Segoe UI");
            tokens.Add("sans-serif");
            return BuildSafeFontFamily(tokens, "avares://NetClip/Assets/Fonts#Red Hat Display, Microsoft YaHei UI, Segoe UI, sans-serif");
        }

        return ResolveUiFontFamily(trimmed, cjkFallback);
    }

    public static FontFamily ResolveMonoFontFamily(string? selection)
        => ResolveMonoFontFamily(selection, cjkFallback: null);

    public static FontFamily ResolveMonoFontFamily(string? selection, string? cjkFallback)
    {
        var cjkChain = ResolveCjkChain(cjkFallback);
        var trimmed = selection?.Trim();
        var tokens = new List<string>(8);

        if (string.IsNullOrWhiteSpace(trimmed) ||
            string.Equals(trimmed, AppSettings.DefaultMonoFontFamily, StringComparison.OrdinalIgnoreCase))
        {
            tokens.Add("avares://NetClip/Assets/Fonts#Reddit Mono");
            tokens.Add("Cascadia Code");
            tokens.Add("Consolas");
        }
        else if (string.Equals(trimmed, "JetBrains Mono", StringComparison.OrdinalIgnoreCase))
        {
            tokens.Add("JetBrains Mono");
            tokens.Add("Cascadia Code");
            tokens.Add("Consolas");
        }
        else if (string.Equals(trimmed, "Cascadia Code", StringComparison.OrdinalIgnoreCase))
        {
            tokens.Add("Cascadia Code");
            tokens.Add("Consolas");
        }
        else
        {
            var customTokens = ExtractSafeFontTokens(trimmed);
            if (customTokens.Count == 0)
            {
                tokens.Add("avares://NetClip/Assets/Fonts#Reddit Mono");
            }
            else
            {
                tokens.AddRange(customTokens);
            }

            tokens.Add("Cascadia Code");
            tokens.Add("Consolas");
        }

        tokens.AddRange(cjkChain);
        tokens.Add("monospace");
        return BuildSafeFontFamily(tokens, "avares://NetClip/Assets/Fonts#Reddit Mono, Cascadia Code, Consolas, Microsoft YaHei UI, monospace");
    }

    public static FontFamily ResolveCjkPreviewFontFamily(string? cjkFallback)
    {
        var tokens = new List<string>(6);
        tokens.AddRange(ResolveCjkChain(cjkFallback));
        tokens.Add("Segoe UI");
        tokens.Add("sans-serif");
        return BuildSafeFontFamily(tokens, "Microsoft YaHei UI, Segoe UI, sans-serif");
    }

    private static List<string> ResolveCjkChain(string? cjkFallback)
    {
        var chain = new List<string>(3);
        var trimmed = cjkFallback?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed) ||
            string.Equals(trimmed, AppSettings.DefaultCjkFallbackDisplay, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "自动", StringComparison.OrdinalIgnoreCase))
        {
            chain.Add("Microsoft YaHei UI");
            return chain;
        }

        if (string.Equals(trimmed, "Noto Sans SC 思源黑体", StringComparison.OrdinalIgnoreCase))
        {
            chain.Add("Noto Sans SC");
            chain.Add("Source Han Sans SC");
            chain.Add("Microsoft YaHei UI");
            return chain;
        }

        var safeTokens = ExtractSafeFontTokens(trimmed);
        chain.AddRange(safeTokens);
        chain.Add("Microsoft YaHei UI");
        return chain;
    }

    private static List<string> ExtractSafeFontTokens(string raw)
    {
        var result = new List<string>(2);
        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var cleaned = new string(part.Where(ch => !char.IsControl(ch) && ch != ';').ToArray()).Trim();
            if (!string.IsNullOrWhiteSpace(cleaned))
            {
                result.Add(cleaned);
            }
        }

        return result;
    }

    private static FontFamily BuildSafeFontFamily(IEnumerable<string> rawTokens, string fallbackSpec)
    {
        var deduped = new List<string>(8);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var token in rawTokens)
        {
            if (string.IsNullOrWhiteSpace(token)) continue;
            var trimmed = token.Trim();
            if (seen.Add(trimmed))
            {
                deduped.Add(trimmed);
            }
        }

        var spec = deduped.Count > 0 ? string.Join(", ", deduped) : fallbackSpec;
        try
        {
            return new FontFamily(spec);
        }
        catch
        {
            return new FontFamily(fallbackSpec);
        }
    }

    private static Color Blend(Color a, Color b, double amountB)
    {
        var t = Math.Clamp(amountB, 0, 1);
        return Color.FromArgb(
            255,
            (byte)Math.Round(a.R * (1 - t) + b.R * t),
            (byte)Math.Round(a.G * (1 - t) + b.G * t),
            (byte)Math.Round(a.B * (1 - t) + b.B * t));
    }

    private static double RelativeLuminance(Color c)
        => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
}
