using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using NetClip.Core.Models;

namespace NetClip.Core.Services;

/// <summary>
/// Single source of truth for normalizing and clamping <see cref="AppSettings"/>
/// across persistence, JSON configuration import/export, and UI draft saving.
/// </summary>
public static partial class AppSettingsSanitizer
{
    public static AppSettings Sanitize(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var defaults = new AppSettings();

        var accent = NormalizeAccentHex(settings.AccentColorHex, defaults.AccentColorHex);
        var preset = NormalizePreset(settings.HotkeyPreset);

        return settings with
        {
            MaxHistoryItems = Math.Clamp(settings.MaxHistoryItems, AppSettings.MinMaxHistoryItems, AppSettings.MaxAllowedHistoryItems),
            MaxClipSizeMB = Math.Clamp(settings.MaxClipSizeMB, AppSettings.MinMaxClipSizeMB, AppSettings.MaxAllowedClipSizeMB),
            AutoExpireDays = Math.Clamp(settings.AutoExpireDays, 0, 3650),
            Language = Enum.IsDefined(settings.Language) ? settings.Language : defaults.Language,
            PasteDelayMs = Math.Clamp(settings.PasteDelayMs, 0, 1000),
            TrayLeftClickAction = Enum.IsDefined(settings.TrayLeftClickAction)
                ? settings.TrayLeftClickAction
                : defaults.TrayLeftClickAction,
            HotkeyPreset = preset,
            HotkeyKey = settings.HotkeyModifiers == HotkeyModifiers.None
                ? string.Empty
                : (string.IsNullOrWhiteSpace(settings.HotkeyKey) ? "~" : HotkeyParser.NormalizeKeyName(settings.HotkeyKey)),
            WorkbenchHotkeyKey = HotkeyParser.NormalizeKeyName(settings.WorkbenchHotkeyKey),
            PlainTextPasteHotkeyKey = HotkeyParser.NormalizeKeyName(settings.PlainTextPasteHotkeyKey),
            PauseCaptureHotkeyKey = HotkeyParser.NormalizeKeyName(settings.PauseCaptureHotkeyKey),
            InWindowQuickPasteRange = HotkeyParser.NormalizeQuickPasteRange(settings.InWindowQuickPasteRange),
            InWindowPlainPasteShortcut = string.IsNullOrWhiteSpace(settings.InWindowPlainPasteShortcut)
                ? defaults.InWindowPlainPasteShortcut
                : settings.InWindowPlainPasteShortcut.Trim(),
            InWindowLightboxShortcut = string.IsNullOrWhiteSpace(settings.InWindowLightboxShortcut)
                ? defaults.InWindowLightboxShortcut
                : settings.InWindowLightboxShortcut.Trim(),
            InWindowMergePasteShortcut = string.IsNullOrWhiteSpace(settings.InWindowMergePasteShortcut)
                ? defaults.InWindowMergePasteShortcut
                : settings.InWindowMergePasteShortcut.Trim(),
            InWindowPinShortcut = string.IsNullOrWhiteSpace(settings.InWindowPinShortcut)
                ? defaults.InWindowPinShortcut
                : settings.InWindowPinShortcut.Trim(),
            ThemeMode = Enum.IsDefined(settings.ThemeMode) ? settings.ThemeMode : defaults.ThemeMode,
            AccentColorHex = accent,
            WindowMaterial = Enum.IsDefined(settings.WindowMaterial) ? settings.WindowMaterial : defaults.WindowMaterial,
            BlurIntensity = string.IsNullOrWhiteSpace(settings.BlurIntensity) ? defaults.BlurIntensity : settings.BlurIntensity.Trim(),
            WindowOpacityPercent = Math.Clamp(settings.WindowOpacityPercent, 60, 100),
            UiFontFamily = string.IsNullOrWhiteSpace(settings.UiFontFamily) ? defaults.UiFontFamily : settings.UiFontFamily.Trim(),
            CjkFallbackFontFamily = NormalizeCjkFallbackFontFamily(settings.CjkFallbackFontFamily),
            MonoFontFamily = string.IsNullOrWhiteSpace(settings.MonoFontFamily) ? defaults.MonoFontFamily : settings.MonoFontFamily.Trim(),
            ListFontSize = Math.Clamp(settings.ListFontSize, AppSettings.MinListFontSize, AppSettings.MaxListFontSize),
            MonoFontSize = Math.Clamp(settings.MonoFontSize, AppSettings.MinMonoFontSize, AppSettings.MaxMonoFontSize),
            ListFontWeight = Enum.IsDefined(settings.ListFontWeight) ? settings.ListFontWeight : defaults.ListFontWeight,
            RowDensity = Enum.IsDefined(settings.RowDensity) ? settings.RowDensity : defaults.RowDensity,
            QuickPasteSummaryMaxLines = Math.Clamp(
                settings.QuickPasteSummaryMaxLines,
                AppSettings.MinQuickPasteSummaryMaxLines,
                AppSettings.MaxQuickPasteSummaryMaxLines),
            WindowPositionMode = Enum.IsDefined(settings.WindowPositionMode) ? settings.WindowPositionMode : defaults.WindowPositionMode,
            IgnoredApps = (settings.IgnoredApps ?? Array.Empty<string>())
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .Select(a => a.Trim())
                .GroupBy(ProcessNameNormalizer.NormalizeKey, StringComparer.OrdinalIgnoreCase)
                .Where(g => !string.IsNullOrEmpty(g.Key))
                .Select(g => g.First())
                .ToArray(),
            CustomPasteRules = (settings.CustomPasteRules ?? Array.Empty<AppPasteRule>())
                .Where(r => r is not null && !string.IsNullOrWhiteSpace(r.ProcessName))
                .Select(r => new AppPasteRule(
                    ProcessNameNormalizer.NormalizeKey(r.ProcessName),
                    Enum.IsDefined(r.Shortcut) ? r.Shortcut : PasteShortcutStyle.CtrlV))
                .Where(r => !string.IsNullOrEmpty(r.ProcessName))
                .GroupBy(r => r.ProcessName, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.Last())
                .ToArray(),
            LanSyncPort = Math.Clamp(settings.LanSyncPort, 1024, 65534),
            LanSyncSharedKey = settings.LanSyncSharedKey?.Trim() ?? string.Empty,
            LanDeviceName = settings.LanDeviceName?.Trim() ?? string.Empty,
            LanDeviceId = settings.LanDeviceId?.Trim() ?? string.Empty,
            LanPreferredBindHost = settings.LanPreferredBindHost?.Trim() ?? string.Empty,
            LanMaxAutoSyncSizeMB = Math.Clamp(settings.LanMaxAutoSyncSizeMB, 1, 64),
            LogLevel = Enum.IsDefined(settings.LogLevel) ? settings.LogLevel : defaults.LogLevel,
            LogRetentionDays = Math.Clamp(settings.LogRetentionDays, 1, 365),
            LatexDefaultFontSize = Math.Clamp(settings.LatexDefaultFontSize, 12, 36),
            LatexExportDpiScale = Math.Clamp(settings.LatexExportDpiScale, 1, 4),
            UrlPreviewFetchMode = Enum.IsDefined(settings.UrlPreviewFetchMode)
                ? settings.UrlPreviewFetchMode
                : defaults.UrlPreviewFetchMode,
            UrlPreviewCacheTtlDays = Math.Clamp(settings.UrlPreviewCacheTtlDays, 1, 90),
            UrlPreviewMaxCacheMB = Math.Clamp(settings.UrlPreviewMaxCacheMB, 10, 500),
            UrlPreviewIgnoredDomains = SanitizeIgnoredPreviewDomains(settings.UrlPreviewIgnoredDomains),
            OcrProvider = Enum.IsDefined(settings.OcrProvider) ? settings.OcrProvider : defaults.OcrProvider,
            OcrRequestTimeoutSeconds = Math.Clamp(
                settings.OcrRequestTimeoutSeconds,
                AppSettings.MinOcrRequestTimeoutSeconds,
                AppSettings.MaxOcrRequestTimeoutSeconds),
            OcrMaxImageDimension = NormalizeOcrMaxImageDimension(settings.OcrMaxImageDimension),
            BaiduOcrApiKey = settings.BaiduOcrApiKey?.Trim() ?? string.Empty,
            BaiduOcrSecretKey = settings.BaiduOcrSecretKey?.Trim() ?? string.Empty,
            BaiduOcrEndpointMode = Enum.IsDefined(settings.BaiduOcrEndpointMode)
                ? settings.BaiduOcrEndpointMode
                : defaults.BaiduOcrEndpointMode,
            BaiduOcrLanguageType = NormalizeAllowedOption(
                settings.BaiduOcrLanguageType,
                OcrProviderMetadata.AllowedBaiduLanguages,
                OcrProviderMetadata.DefaultBaiduLanguage),
            TencentOcrSecretId = settings.TencentOcrSecretId?.Trim() ?? string.Empty,
            TencentOcrSecretKey = settings.TencentOcrSecretKey?.Trim() ?? string.Empty,
            TencentOcrEndpointMode = Enum.IsDefined(settings.TencentOcrEndpointMode)
                ? settings.TencentOcrEndpointMode
                : defaults.TencentOcrEndpointMode,
            TencentOcrRegion = NormalizeAllowedOption(
                settings.TencentOcrRegion,
                OcrProviderMetadata.AllowedTencentRegions,
                OcrProviderMetadata.DefaultTencentRegion),
            TencentOcrLanguageType = NormalizeAllowedOption(
                settings.TencentOcrLanguageType,
                OcrProviderMetadata.AllowedTencentLanguages,
                OcrProviderMetadata.DefaultTencentLanguage),
            AliyunOcrAccessKeyId = settings.AliyunOcrAccessKeyId?.Trim() ?? string.Empty,
            AliyunOcrAccessKeySecret = settings.AliyunOcrAccessKeySecret?.Trim() ?? string.Empty,
            AliyunOcrEndpointMode = Enum.IsDefined(settings.AliyunOcrEndpointMode)
                ? settings.AliyunOcrEndpointMode
                : defaults.AliyunOcrEndpointMode,
            AliyunOcrEndpoint = NormalizeAliyunEndpoint(settings.AliyunOcrEndpoint)
        };
    }

    public static bool AreEquivalent(AppSettings? a, AppSettings? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;

        var na = Sanitize(a);
        var nb = Sanitize(b);

        var scalarA = na with
        {
            IgnoredApps = Array.Empty<string>(),
            CustomPasteRules = Array.Empty<AppPasteRule>(),
            UrlPreviewIgnoredDomains = Array.Empty<string>()
        };
        var scalarB = nb with
        {
            IgnoredApps = Array.Empty<string>(),
            CustomPasteRules = Array.Empty<AppPasteRule>(),
            UrlPreviewIgnoredDomains = Array.Empty<string>()
        };
        if (scalarA != scalarB)
        {
            return false;
        }

        if (na.IgnoredApps.Count != nb.IgnoredApps.Count ||
            !na.IgnoredApps.SequenceEqual(nb.IgnoredApps, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        if (na.CustomPasteRules.Count != nb.CustomPasteRules.Count ||
            !na.CustomPasteRules.SequenceEqual(nb.CustomPasteRules))
        {
            return false;
        }

        if (na.UrlPreviewIgnoredDomains.Count != nb.UrlPreviewIgnoredDomains.Count ||
            !na.UrlPreviewIgnoredDomains.SequenceEqual(nb.UrlPreviewIgnoredDomains, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    public static AppSettings StripMachineSpecificFieldsForExport(AppSettings settings)
    {
        return Sanitize(settings) with
        {
            LanSyncSharedKey = string.Empty,
            LanDeviceId = string.Empty,
            LanPreferredBindHost = string.Empty,
            BaiduOcrApiKey = string.Empty,
            BaiduOcrSecretKey = string.Empty,
            TencentOcrSecretId = string.Empty,
            TencentOcrSecretKey = string.Empty,
            AliyunOcrAccessKeyId = string.Empty,
            AliyunOcrAccessKeySecret = string.Empty,
            SavedQuickPasteX = null,
            SavedQuickPasteY = null,
            SavedQuickPasteWidth = null,
            SavedQuickPasteHeight = null,
            SavedWorkbenchX = null,
            SavedWorkbenchY = null,
            SavedWorkbenchWidth = null,
            SavedWorkbenchHeight = null
        };
    }

    public static bool IsAutoCjkFallbackSelection([NotNullWhen(false)] string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        var trimmed = raw.Trim();
        return string.Equals(trimmed, AppSettings.DefaultCjkFallbackDisplay, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "自动", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "Auto", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "Auto (Microsoft YaHei UI)", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeCjkFallbackFontFamily(string? raw)
    {
        if (IsAutoCjkFallbackSelection(raw))
        {
            return string.Empty;
        }

        return raw.Trim();
    }

    private static string NormalizeAccentHex(string? hex, string fallback)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return fallback;
        }

        var candidate = hex.Trim();
        if (!candidate.StartsWith('#'))
        {
            candidate = "#" + candidate;
        }

        candidate = candidate.ToUpperInvariant();
        return HexColorRegex().IsMatch(candidate) ? candidate : fallback;
    }

    private static string NormalizePreset(string? preset)
    {
        if (string.Equals(preset, "Ditto", StringComparison.OrdinalIgnoreCase))
        {
            return "Ditto";
        }

        if (string.Equals(preset, "Custom", StringComparison.OrdinalIgnoreCase))
        {
            return "Custom";
        }

        return "NetClip";
    }

    public static string? NormalizeIgnoredPreviewDomain(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var candidate = raw.Trim().ToLowerInvariant();
        if (candidate.Length > 253)
        {
            return null;
        }

        var isWildcard = candidate.StartsWith("*.", StringComparison.Ordinal);
        var domainPart = isWildcard ? candidate[2..] : candidate;

        if (string.IsNullOrWhiteSpace(domainPart) ||
            domainPart.Contains('*') ||
            domainPart.StartsWith('.') ||
            domainPart.EndsWith('.') ||
            domainPart.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }

        var labels = domainPart.Split('.');
        foreach (var label in labels)
        {
            if (label.Length is 0 or > 63 ||
                label.StartsWith('-') ||
                label.EndsWith('-'))
            {
                return null;
            }

            foreach (var ch in label)
            {
                var isAsciiAlphaNum = (ch is >= 'a' and <= 'z') || (ch is >= '0' and <= '9') || ch == '-';
                if (!isAsciiAlphaNum)
                {
                    return null;
                }
            }
        }

        return isWildcard ? "*." + domainPart : domainPart;
    }

    private static string[] SanitizeIgnoredPreviewDomains(IReadOnlyList<string>? domains)
    {
        if (domains is null || domains.Count == 0)
        {
            return Array.Empty<string>();
        }

        return domains
            .Select(NormalizeIgnoredPreviewDomain)
            .Where(d => !string.IsNullOrEmpty(d))
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static int NormalizeOcrMaxImageDimension(int value)
    {
        if (OcrProviderMetadata.AllowedMaxImageDimensions.Contains(value))
        {
            return value;
        }

        if (value <= 0)
        {
            return 0;
        }

        return OcrProviderMetadata.AllowedMaxImageDimensions
            .Where(v => v > 0)
            .OrderBy(v => Math.Abs(v - value))
            .First();
    }

    private static string NormalizeAllowedOption(string? raw, IReadOnlyList<string> allowed, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        var trimmed = raw.Trim();
        foreach (var opt in allowed)
        {
            if (string.Equals(opt, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return opt;
            }
        }

        return fallback;
    }

    private static string NormalizeAliyunEndpoint(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return OcrProviderMetadata.DefaultAliyunEndpoint;
        }

        var candidate = raw.Trim().ToLowerInvariant();
        if (candidate.StartsWith("https://", StringComparison.Ordinal))
        {
            candidate = candidate["https://".Length..];
        }
        else if (candidate.StartsWith("http://", StringComparison.Ordinal))
        {
            candidate = candidate["http://".Length..];
        }

        candidate = candidate.TrimEnd('/');
        foreach (var allowed in OcrProviderMetadata.AllowedAliyunEndpoints)
        {
            if (string.Equals(allowed, candidate, StringComparison.OrdinalIgnoreCase))
            {
                return allowed;
            }
        }

        // Allow valid regional Aliyun OCR hosts only (prevents arbitrary SSRF host injection)
        if (candidate.StartsWith("ocr-api.", StringComparison.Ordinal) &&
            candidate.EndsWith(".aliyuncs.com", StringComparison.Ordinal) &&
            candidate.Length <= 128 &&
            NormalizeIgnoredPreviewDomain(candidate) is not null)
        {
            return candidate;
        }

        return OcrProviderMetadata.DefaultAliyunEndpoint;
    }

    [GeneratedRegex(@"^#([0-9A-F]{6}|[0-9A-F]{8})$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HexColorRegex();
}
