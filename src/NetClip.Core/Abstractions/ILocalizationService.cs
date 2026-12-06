using System.Globalization;
using NetClip.Core.Models;

namespace NetClip.Core.Abstractions;

/// <summary>
/// Provides runtime localization lookup, formatting, and hot-switch notifications across all layers.
/// </summary>
public interface ILocalizationService
{
    AppLanguage ConfiguredLanguage { get; }
    AppLanguage EffectiveLanguage { get; }
    CultureInfo EffectiveCulture { get; }

    event EventHandler<AppLanguage>? LanguageChanged;

    void ApplyLanguage(AppLanguage language, CultureInfo? systemCultureOverride = null);
    string GetString(string key);
    string Format(string key, params object?[] args);
    IDisposable BeginScopedLanguage(AppLanguage language);
}
