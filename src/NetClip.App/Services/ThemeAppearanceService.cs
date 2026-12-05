using Avalonia;
using Avalonia.Controls;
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
    private static readonly List<WeakReference<Window>> TrackedWindows = new();

    public static void RegisterWindow(Window window, AppSettings? currentSettings = null)
    {
        TrackedWindows.RemoveAll(wr => !wr.TryGetTarget(out _));
        if (!TrackedWindows.Any(wr => wr.TryGetTarget(out var w) && ReferenceEquals(w, window)))
        {
            TrackedWindows.Add(new WeakReference<Window>(window));
        }

        if (currentSettings is not null)
        {
            ApplyWindowMaterial(window, currentSettings);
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

        ApplyAccentColor(app, effectiveHex);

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

        // 5. Apply Window Material & Opacity to every tracked window
        TrackedWindows.RemoveAll(wr => !wr.TryGetTarget(out _));
        foreach (var wr in TrackedWindows)
        {
            if (wr.TryGetTarget(out var win))
            {
                ApplyWindowMaterial(win, settings);
            }
        }
    }

    public static void ApplyWindowMaterial(Window window, AppSettings settings)
    {
        window.TransparencyLevelHint = settings.WindowMaterial switch
        {
            WindowBackdropMaterial.Mica => [WindowTransparencyLevel.Mica, WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Transparent],
            WindowBackdropMaterial.Acrylic => [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.Transparent],
            _ => [WindowTransparencyLevel.Transparent, WindowTransparencyLevel.None]
        };

        var opacity = Math.Clamp(settings.WindowOpacityPercent, 60, 100) / 100.0;
        window.Opacity = settings.WindowMaterial == WindowBackdropMaterial.Solid ? 1.0 : opacity;
    }

    private static void ApplyAccentColor(Application app, string? hex)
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

        UpdateThemeDict(app, ThemeVariant.Light, lightPrimary, lightOnPrimary, lightContainer, lightOnContainer);
        UpdateThemeDict(app, ThemeVariant.Dark, darkPrimary, darkOnPrimary, darkContainer, darkOnContainer);
    }

    private static void UpdateThemeDict(
        Application app,
        ThemeVariant variant,
        Color primary,
        Color onPrimary,
        Color container,
        Color onContainer)
    {
        foreach (var provider in app.Resources.MergedDictionaries)
        {
            if (provider is ResourceDictionary dict &&
                dict.ThemeDictionaries.TryGetValue(variant, out var themeProvider) &&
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

    private static FontFamily ResolveUiFontFamily(string? selection) => selection switch
    {
        "Segoe UI Variable" => new FontFamily("Segoe UI Variable, Segoe UI, Microsoft YaHei UI, sans-serif"),
        "Noto Sans SC 思源黑体" => new FontFamily("Noto Sans SC, Source Han Sans SC, Microsoft YaHei UI, sans-serif"),
        _ => new FontFamily("avares://NetClip/Assets/Fonts#Reddit Sans, Microsoft YaHei UI, Segoe UI, sans-serif")
    };

    private static FontFamily ResolveMonoFontFamily(string? selection) => selection switch
    {
        "JetBrains Mono" => new FontFamily("JetBrains Mono, Cascadia Code, Consolas, monospace"),
        "Cascadia Code" => new FontFamily("Cascadia Code, Consolas, monospace"),
        _ => new FontFamily("avares://NetClip/Assets/Fonts#Reddit Mono, Cascadia Code, Consolas, monospace")
    };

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
