using NetClip.Core.Models;

namespace NetClip.TestKit.Builders;

/// <summary>
/// Fluent builder for AppSettings test scenarios.
/// </summary>
public sealed class AppSettingsBuilder
{
    private AppSettings _settings = new();

    public static AppSettingsBuilder Default() => new();

    public AppSettingsBuilder WithTheme(AppThemeMode mode, WindowBackdropMaterial material = WindowBackdropMaterial.Mica)
    {
        _settings = _settings with { ThemeMode = mode, WindowMaterial = material };
        return this;
    }

    public AppSettingsBuilder WithLanSync(bool enabled, string sharedKey = "TestStrongSharedKey-1234567890!", int port = 23443)
    {
        _settings = _settings with
        {
            LanSyncEnabled = enabled,
            LanSyncSharedKey = sharedKey,
            LanSyncPort = port
        };
        return this;
    }

    public AppSettingsBuilder WithUrlPreview(
        UrlPreviewFetchMode mode,
        params string[] ignoredDomains)
    {
        _settings = _settings with
        {
            UrlPreviewFetchMode = mode,
            UrlPreviewIgnoredDomains = ignoredDomains.ToList()
        };
        return this;
    }

    public AppSettingsBuilder WithTypography(
        string uiFont = "Inter",
        string monoFont = "Cascadia Mono",
        int listFontSize = 15,
        int monoFontSize = 14,
        int summaryMaxLines = 2)
    {
        _settings = _settings with
        {
            UiFontFamily = uiFont,
            MonoFontFamily = monoFont,
            ListFontSize = listFontSize,
            MonoFontSize = monoFontSize,
            QuickPasteSummaryMaxLines = summaryMaxLines
        };
        return this;
    }

    public AppSettingsBuilder WithIgnoredApps(params string[] apps)
    {
        _settings = _settings with { IgnoredApps = apps.ToList() };
        return this;
    }

    public AppSettingsBuilder With(Func<AppSettings, AppSettings> mutator)
    {
        _settings = mutator(_settings);
        return this;
    }

    public AppSettings Build() => _settings;
}
