using Avalonia.Controls;

namespace NetClip.App.Services;

public enum BlurIntensityTier
{
    High = 0,
    Medium = 1,
    Low = 2
}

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

    public static BlurIntensityTier ResolveTier(string? blurIntensity)
    {
        if (string.IsNullOrWhiteSpace(blurIntensity))
        {
            return BlurIntensityTier.High;
        }

        if (blurIntensity.Contains("低", StringComparison.Ordinal) ||
            blurIntensity.Contains("8px", StringComparison.OrdinalIgnoreCase) ||
            blurIntensity.Contains("low", StringComparison.OrdinalIgnoreCase))
        {
            return BlurIntensityTier.Low;
        }

        if (blurIntensity.Contains("中", StringComparison.Ordinal) ||
            blurIntensity.Contains("16px", StringComparison.OrdinalIgnoreCase) ||
            blurIntensity.Contains("medium", StringComparison.OrdinalIgnoreCase))
        {
            return BlurIntensityTier.Medium;
        }

        return BlurIntensityTier.High;
    }

    public static IReadOnlyList<WindowTransparencyLevel> ResolveTransparencyLevels(string? blurIntensity)
        => ResolveTier(blurIntensity) switch
        {
            BlurIntensityTier.Low => LowBlurLevels,
            BlurIntensityTier.Medium => MediumBlurLevels,
            _ => HighBlurLevels
        };
}
