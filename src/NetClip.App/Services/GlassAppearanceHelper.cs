using Avalonia.Controls;

namespace NetClip.App.Services;

public static class GlassAppearanceHelper
{
    private static readonly IReadOnlyList<WindowTransparencyLevel> HighBlurLevels =
    [
        WindowTransparencyLevel.AcrylicBlur,
        WindowTransparencyLevel.Blur,
        WindowTransparencyLevel.Transparent
    ];

    private static readonly IReadOnlyList<WindowTransparencyLevel> MediumBlurLevels =
    [
        WindowTransparencyLevel.Blur,
        WindowTransparencyLevel.Transparent
    ];

    private static readonly IReadOnlyList<WindowTransparencyLevel> LowBlurLevels =
    [
        WindowTransparencyLevel.Transparent
    ];

    public static IReadOnlyList<WindowTransparencyLevel> ResolveTransparencyLevels(string? blurIntensity)
    {
        if (string.IsNullOrWhiteSpace(blurIntensity))
        {
            return HighBlurLevels;
        }

        if (blurIntensity.Contains("低", StringComparison.Ordinal) ||
            blurIntensity.Contains("8px", StringComparison.OrdinalIgnoreCase))
        {
            return LowBlurLevels;
        }

        if (blurIntensity.Contains("中", StringComparison.Ordinal) ||
            blurIntensity.Contains("16px", StringComparison.OrdinalIgnoreCase))
        {
            return MediumBlurLevels;
        }

        return HighBlurLevels;
    }
}
