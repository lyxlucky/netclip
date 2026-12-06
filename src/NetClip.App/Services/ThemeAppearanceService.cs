using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using NetClip.Core.Models;
using NetClip.Platform.Windows;

namespace NetClip.App.Services;

/// <summary>
/// Central live appearance engine implementing Screen 05/13:
/// - Light Fluent / Dark Mica / Follow System theme switching
/// - Dynamic Primary Accent Color (4 presets, custom HEX, or Windows DWM Accent sync)
/// - Backdrop Material (Mica / Acrylic / Solid) & Opacity (60-100%)
/// - UI & Monospace font family selection, List font size stepper, and Row density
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

        // 3. Dynamic Font Families
        app.Resources["AppFontFamily"] = ResolveUiFontFamily(settings.UiFontFamily);
        app.Resources["MonoFontFamily"] = ResolveMonoFontFamily(settings.MonoFontFamily);

        // 4. Dynamic List Font Size & Row Density
        var listFontSize = Math.Clamp(settings.ListFontSize, 11, 18);
        app.Resources["DynamicListFontSize"] = (double)listFontSize;
        app.Resources["DynamicListSubFontSize"] = (double)Math.Max(10, listFontSize - 1);

        var (qpPad, wbPad) = settings.RowDensity switch
        {
            ListRowDensity.Compact => (new Thickness(16, 4), new Thickness(12, 5)),
            ListRowDensity.Comfortable => (new Thickness(16, 12), new Thickness(12, 12)),
            _ => (new Thickness(16, 8), new Thickness(12, 8))
        };
        app.Resources["DynamicListRowPadding"] = qpPad;
        app.Resources["DynamicWorkbenchRowPadding"] = wbPad;

        // 5. Apply surface backdrop alpha (keeping Window.Opacity = 1.0 so text & icons stay razor-sharp!)
        ApplySurfaceOpacity(app.Resources, settings);

        // 6. Apply Window Material to every tracked window
        TrackedWindows.RemoveAll(entry => !entry.WindowRef.TryGetTarget(out _));
        foreach (var entry in TrackedWindows)
        {
            if (entry.WindowRef.TryGetTarget(out var win))
            {
                ApplyWindowMaterial(win, settings, entry.AllowBackdropMaterial);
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

    public static FontFamily ResolveUiFontFamily(string? selection)
    {
        if (string.IsNullOrWhiteSpace(selection) ||
            string.Equals(selection.Trim(), "Reddit Sans + 微软雅黑 UI", StringComparison.OrdinalIgnoreCase))
        {
            return new FontFamily("avares://NetClip/Assets/Fonts#Reddit Sans, Microsoft YaHei UI, Segoe UI, sans-serif");
        }

        return selection.Trim() switch
        {
            "Segoe UI Variable" => new FontFamily("Segoe UI Variable, Segoe UI, Microsoft YaHei UI, sans-serif"),
            "Noto Sans SC 思源黑体" => new FontFamily("Noto Sans SC, Source Han Sans SC, Microsoft YaHei UI, sans-serif"),
            var custom => new FontFamily($"{custom}, Microsoft YaHei UI, Segoe UI, sans-serif")
        };
    }

    public static FontFamily ResolveMonoFontFamily(string? selection)
    {
        if (string.IsNullOrWhiteSpace(selection) ||
            string.Equals(selection.Trim(), "Reddit Mono", StringComparison.OrdinalIgnoreCase))
        {
            return new FontFamily("avares://NetClip/Assets/Fonts#Reddit Mono, Cascadia Code, Consolas, monospace");
        }

        return selection.Trim() switch
        {
            "JetBrains Mono" => new FontFamily("JetBrains Mono, Cascadia Code, Consolas, monospace"),
            "Cascadia Code" => new FontFamily("Cascadia Code, Consolas, monospace"),
            var custom => new FontFamily($"{custom}, Cascadia Code, Consolas, monospace")
        };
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
