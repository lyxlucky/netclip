using System.Globalization;
using NetClip.Core.Models;

namespace NetClip.Core.Localization;

/// <summary>
/// Convenience static facade over <see cref="LocalizationService.Default"/> for concise access across all layers.
/// </summary>
public static class Loc
{
    public static LocalizationService Service => LocalizationService.Default;

    public static AppLanguage ConfiguredLanguage => Service.ConfiguredLanguage;
    public static AppLanguage EffectiveLanguage => Service.EffectiveLanguage;
    public static CultureInfo EffectiveCulture => Service.EffectiveCulture;

    public static event EventHandler<AppLanguage>? LanguageChanged
    {
        add => Service.LanguageChanged += value;
        remove => Service.LanguageChanged -= value;
    }

    public static void ApplyLanguage(AppLanguage language, CultureInfo? systemCultureOverride = null)
        => Service.ApplyLanguage(language, systemCultureOverride);

    public static string T(string key) => Service.GetString(key);

    public static string F(string key, params object?[] args) => Service.Format(key, args);

    public static IDisposable BeginScopedLanguage(AppLanguage language)
        => Service.BeginScopedLanguage(language);
}
