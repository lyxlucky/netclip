using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using NetClip.App.Services;

namespace NetClip.App.Controls;

/// <summary>
/// Theme-aware NetClip brand logo that automatically switches between the light
/// and dark high-resolution rasterized SVG assets whenever <see cref="StyledElement.ActualThemeVariant"/> changes.
/// </summary>
public sealed class BrandLogo : Image
{
    public bool IsDarkVariantActive { get; private set; }

    public BrandLogo()
    {
        Stretch = Stretch.Uniform;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        UpdateLogoForCurrentTheme();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnActualThemeVariantChanged;
        UpdateLogoForCurrentTheme();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e)
    {
        UpdateLogoForCurrentTheme();
    }

    private void UpdateLogoForCurrentTheme()
    {
        var isDark = ActualThemeVariant == ThemeVariant.Dark;
        IsDarkVariantActive = isDark;
        Source = AppIconFactory.GetCachedLogoBitmap(isDark);
    }
}
