using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;

namespace NetClip.Core.Localization;

/// <summary>
/// Embedded JSON catalog localization service shared by Core, Infrastructure, Platform.Windows, and App.
/// Zero external satellite DLLs (PublishSingleFile-friendly) and lock-free O(1) runtime lookups.
/// </summary>
public sealed class LocalizationService : ILocalizationService
{
    public const string ZhCnResourceName = "NetClip.Core.Localization.Resources.zh-CN.json";
    public const string EnUsResourceName = "NetClip.Core.Localization.Resources.en-US.json";

    private static readonly CultureInfo ZhCnCulture = CultureInfo.GetCultureInfo("zh-CN");
    private static readonly CultureInfo EnUsCulture = CultureInfo.GetCultureInfo("en-US");

    private static readonly Lazy<FrozenDictionary<string, string>> EmbeddedZhCn =
        new(() => LoadEmbeddedCatalog(ZhCnResourceName));

    private static readonly Lazy<FrozenDictionary<string, string>> EmbeddedEnUs =
        new(() => LoadEmbeddedCatalog(EnUsResourceName));

    private readonly FrozenDictionary<string, string> _zhCn;
    private readonly FrozenDictionary<string, string> _enUs;
    private readonly AsyncLocal<AppLanguage?> _scopedLanguage = new();
    private readonly object _stateLock = new();

    private AppLanguage _configuredLanguage;
    private AppLanguage _effectiveLanguage;
    private CultureInfo? _defaultSystemCultureOverride;

    public static LocalizationService Default { get; } = new(AppLanguage.Auto);

    public LocalizationService(AppLanguage initialLanguage = AppLanguage.Auto, CultureInfo? systemCulture = null)
        : this(EmbeddedZhCn.Value, EmbeddedEnUs.Value, initialLanguage, systemCulture)
    {
    }

    internal LocalizationService(
        IReadOnlyDictionary<string, string> zhCnCatalog,
        IReadOnlyDictionary<string, string> enUsCatalog,
        AppLanguage initialLanguage = AppLanguage.Auto,
        CultureInfo? systemCulture = null)
    {
        ArgumentNullException.ThrowIfNull(zhCnCatalog);
        ArgumentNullException.ThrowIfNull(enUsCatalog);

        _zhCn = zhCnCatalog is FrozenDictionary<string, string> frozenZh
            ? frozenZh
            : zhCnCatalog.ToFrozenDictionary(StringComparer.Ordinal);
        _enUs = enUsCatalog is FrozenDictionary<string, string> frozenEn
            ? frozenEn
            : enUsCatalog.ToFrozenDictionary(StringComparer.Ordinal);

        _configuredLanguage = Enum.IsDefined(initialLanguage) ? initialLanguage : AppLanguage.Auto;
        _effectiveLanguage = ResolveEffectiveLanguage(_configuredLanguage, systemCulture);
    }

    public event EventHandler<AppLanguage>? LanguageChanged;

    public AppLanguage ConfiguredLanguage
    {
        get
        {
            lock (_stateLock)
            {
                return _configuredLanguage;
            }
        }
    }

    internal CultureInfo? DefaultSystemCultureOverride
    {
        get
        {
            lock (_stateLock)
            {
                return _defaultSystemCultureOverride;
            }
        }
        set
        {
            lock (_stateLock)
            {
                _defaultSystemCultureOverride = value;
            }
        }
    }

    public AppLanguage EffectiveLanguage
    {
        get
        {
            var scoped = _scopedLanguage.Value;
            if (scoped.HasValue)
            {
                return scoped.Value;
            }

            lock (_stateLock)
            {
                return _effectiveLanguage;
            }
        }
    }

    public CultureInfo EffectiveCulture =>
        EffectiveLanguage == AppLanguage.ZhCn ? ZhCnCulture : EnUsCulture;

    public static AppLanguage ResolveEffectiveLanguage(AppLanguage configured, CultureInfo? systemCulture = null)
    {
        return configured switch
        {
            AppLanguage.ZhCn => AppLanguage.ZhCn,
            AppLanguage.EnUs => AppLanguage.EnUs,
            _ => IsChineseCulture(systemCulture ?? CultureInfo.CurrentUICulture)
                ? AppLanguage.ZhCn
                : AppLanguage.EnUs
        };
    }

    public static string GetLanguageTag(AppLanguage effectiveLanguage) => effectiveLanguage switch
    {
        AppLanguage.ZhCn => "zh-CN",
        _ => "en-US"
    };

    public void ApplyLanguage(AppLanguage language, CultureInfo? systemCultureOverride = null)
    {
        var normalized = Enum.IsDefined(language) ? language : AppLanguage.Auto;
        var effectiveCulture = systemCultureOverride ?? DefaultSystemCultureOverride;
        var nextEffective = ResolveEffectiveLanguage(normalized, effectiveCulture);

        bool changed;
        lock (_stateLock)
        {
            changed = _configuredLanguage != normalized || _effectiveLanguage != nextEffective;
            _configuredLanguage = normalized;
            _effectiveLanguage = nextEffective;
        }

        if (changed)
        {
            LanguageChanged?.Invoke(this, nextEffective);
        }
    }

    public string GetString(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return string.Empty;
        }

        var lang = EffectiveLanguage;
        var primary = lang == AppLanguage.ZhCn ? _zhCn : _enUs;
        if (primary.TryGetValue(key, out var value) && !string.IsNullOrEmpty(value))
        {
            return value;
        }

        // Fallback chain: en-US -> zh-CN -> [key]
        if (_enUs.TryGetValue(key, out var enFallback) && !string.IsNullOrEmpty(enFallback))
        {
            return enFallback;
        }

        if (_zhCn.TryGetValue(key, out var zhFallback) && !string.IsNullOrEmpty(zhFallback))
        {
            return zhFallback;
        }

        return $"[{key}]";
    }

    public string Format(string key, params object?[] args)
    {
        var template = GetString(key);
        if (args is null || args.Length == 0)
        {
            return template;
        }

        try
        {
            return string.Format(EffectiveCulture, template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    public IDisposable BeginScopedLanguage(AppLanguage language)
    {
        var resolved = ResolveEffectiveLanguage(language, DefaultSystemCultureOverride);
        var previous = _scopedLanguage.Value;
        _scopedLanguage.Value = resolved;
        return new ScopedLanguageReset(_scopedLanguage, previous);
    }

    public IReadOnlyDictionary<string, string> GetCatalog(AppLanguage language)
    {
        var effective = ResolveEffectiveLanguage(language, DefaultSystemCultureOverride);
        return effective == AppLanguage.ZhCn ? _zhCn : _enUs;
    }

    private static bool IsChineseCulture(CultureInfo? culture)
    {
        if (culture is null)
        {
            return false;
        }

        return string.Equals(culture.TwoLetterISOLanguageName, "zh", StringComparison.OrdinalIgnoreCase) ||
               culture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
    }

    private static FrozenDictionary<string, string> LoadEmbeddedCatalog(string resourceName)
    {
        var assembly = typeof(LocalizationService).Assembly;
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded localization catalog '{resourceName}' was not found.");
        var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
            ?? throw new InvalidOperationException($"Embedded localization catalog '{resourceName}' could not be deserialized.");
        return parsed.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private sealed class ScopedLanguageReset(AsyncLocal<AppLanguage?> slot, AppLanguage? previous) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                slot.Value = previous;
            }
        }
    }
}
