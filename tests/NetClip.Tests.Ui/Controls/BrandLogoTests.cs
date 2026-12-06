using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using AwesomeAssertions;
using NetClip.App.Controls;
using NetClip.App.Services;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Ui.Controls;

[Trait(TestCategories.Key, TestCategories.Ui)]
public sealed class BrandLogoTests
{
    [AvaloniaFact]
    public void BrandLogo_SwitchesAutomaticallyBetweenLightAndDarkAssetsOnThemeChange()
    {
        var app = Application.Current;
        app.Should().NotBeNull();
        var originalTheme = app!.RequestedThemeVariant;

        var lightBitmap = AppIconFactory.GetCachedLogoBitmap(isDark: false);
        var darkBitmap = AppIconFactory.GetCachedLogoBitmap(isDark: true);
        lightBitmap.Should().NotBeNull();
        darkBitmap.Should().NotBeNull();
        ReferenceEquals(lightBitmap, darkBitmap).Should().BeFalse("light and dark logos must resolve to distinct bitmaps");

        var logo = new BrandLogo { Width = 48, Height = 48 };
        var window = new Window
        {
            Width = 120,
            Height = 120,
            Content = logo
        };

        try
        {
            app.RequestedThemeVariant = ThemeVariant.Light;
            window.Show();
            Dispatcher.UIThread.RunJobs();

            logo.IsDarkVariantActive.Should().BeFalse();
            ReferenceEquals(logo.Source, lightBitmap).Should().BeTrue();
            window.CaptureRenderedFrame().Should().NotBeNull();

            // Switch to Dark theme -> BrandLogo updates live
            app.RequestedThemeVariant = ThemeVariant.Dark;
            Dispatcher.UIThread.RunJobs();

            logo.IsDarkVariantActive.Should().BeTrue();
            ReferenceEquals(logo.Source, darkBitmap).Should().BeTrue();
            window.CaptureRenderedFrame().Should().NotBeNull();

            // Verify dark/light window & tray icon factories succeed cleanly
            AppIconFactory.CreateWindowIcon(isDark: true).Should().NotBeNull();
            AppIconFactory.CreateWindowIcon(isDark: false).Should().NotBeNull();
            AppIconFactory.CreateTrayIcon(TrayIconVisualState.Listening, isDark: true).Should().NotBeNull();
            AppIconFactory.CreateTrayIcon(TrayIconVisualState.Paused, isDark: true).Should().NotBeNull();
            AppIconFactory.CreateTrayIcon(TrayIconVisualState.Warning, isDark: true).Should().NotBeNull();

            // Switch back to Light theme -> BrandLogo restores light asset
            app.RequestedThemeVariant = ThemeVariant.Light;
            Dispatcher.UIThread.RunJobs();

            logo.IsDarkVariantActive.Should().BeFalse();
            ReferenceEquals(logo.Source, lightBitmap).Should().BeTrue();
        }
        finally
        {
            window.Close();
            app.RequestedThemeVariant = originalTheme;
            Dispatcher.UIThread.RunJobs();
        }
    }
}
