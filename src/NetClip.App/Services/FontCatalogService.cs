using Avalonia.Media;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using SkiaSharp;

namespace NetClip.App.Services;

public enum FontSourceKind
{
    Auto = 0,
    Bundled = 1,
    Recommended = 2,
    System = 3,
    Missing = 4
}

public enum FontCategory
{
    Ui = 0,
    CjkFallback = 1,
    Monospace = 2
}

public sealed record FontFamilyDescriptor(string FamilyName, bool IsMonospace, bool SupportsCjk);

public sealed record FontChoiceItem(
    string Value,
    string DisplayName,
    FontSourceKind SourceKind,
    bool IsInstalled,
    FontFamily PreviewFontFamily,
    string StatusBadgeText)
{
    public bool IsAuto => SourceKind == FontSourceKind.Auto;
    public bool IsBundled => SourceKind == FontSourceKind.Bundled;
    public bool IsRecommended => SourceKind == FontSourceKind.Recommended;
    public bool IsSystem => SourceKind == FontSourceKind.System;
    public bool IsMissing => SourceKind == FontSourceKind.Missing || !IsInstalled;
    public bool IsInstalledBadge => IsInstalled && SourceKind is FontSourceKind.Recommended or FontSourceKind.System;
    public bool HasStatusBadge => !string.IsNullOrWhiteSpace(StatusBadgeText);

    public override string ToString() => DisplayName;
}

public sealed class FontCatalogSnapshot
{
    public static FontCatalogSnapshot Empty { get; } = new(Array.Empty<FontFamilyDescriptor>(), isScanned: false);

    private readonly Dictionary<string, FontFamilyDescriptor> _byName;

    public IReadOnlyList<FontFamilyDescriptor> Families { get; }
    public bool IsScanned { get; }
    public int InstalledCount => Families.Count;

    public FontCatalogSnapshot(IEnumerable<FontFamilyDescriptor> families, bool isScanned = true)
    {
        var list = families
            .Where(f => f is not null && !string.IsNullOrWhiteSpace(f.FamilyName) && !f.FamilyName.StartsWith('@'))
            .GroupBy(f => f.FamilyName.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var first = g.First();
                return first with { FamilyName = first.FamilyName.Trim() };
            })
            .OrderBy(f => f.FamilyName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Families = list;
        IsScanned = isScanned;
        _byName = new Dictionary<string, FontFamilyDescriptor>(list.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var item in list)
        {
            _byName[item.FamilyName] = item;
        }
    }

    public bool ContainsFamily(string? familyName)
    {
        if (string.IsNullOrWhiteSpace(familyName))
        {
            return false;
        }

        return _byName.ContainsKey(familyName.Trim());
    }

    public bool TryGetDescriptor(string? familyName, out FontFamilyDescriptor? descriptor)
    {
        descriptor = null;
        if (string.IsNullOrWhiteSpace(familyName))
        {
            return false;
        }

        return _byName.TryGetValue(familyName.Trim(), out descriptor);
    }
}

public interface IFontCatalogProvider
{
    Task<IReadOnlyList<FontFamilyDescriptor>> GetInstalledFamiliesAsync(CancellationToken ct = default);
}

public sealed class SkiaFontCatalogProvider : IFontCatalogProvider
{
    public static SkiaFontCatalogProvider Instance { get; } = new();

    private static readonly string[] KnownMonoSubstrings =
    [
        "consolas",
        "courier",
        "cascadia",
        "fira code",
        "firacode",
        "jetbrains",
        "source code",
        "inconsolata",
        "iosevka",
        "menlo",
        "monaco",
        "meslo",
        "sarasa term",
        "sarasa fixed",
        "sarasa mono",
        "maple mono",
        "victor mono",
        "ubuntu mono",
        "dejavu sans mono",
        "sf mono",
        "ibm plex mono",
        "anonymous pro",
        "fantasque",
        "agave",
        "fixedsys",
        "terminal",
        "caskaydia"
    ];

    public Task<IReadOnlyList<FontFamilyDescriptor>> GetInstalledFamiliesAsync(CancellationToken ct = default)
    {
        return Task.Run<IReadOnlyList<FontFamilyDescriptor>>(() =>
        {
            ct.ThrowIfCancellationRequested();
            var fontManager = SKFontManager.Default;
            if (fontManager is null)
            {
                return Array.Empty<FontFamilyDescriptor>();
            }

            var familyNames = fontManager.FontFamilies
                .Where(n => !string.IsNullOrWhiteSpace(n) && !n.StartsWith('@'))
                .Select(n => n.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var results = new List<FontFamilyDescriptor>(familyNames.Length);
            foreach (var name in familyNames)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var typeface = fontManager.MatchFamily(name);
                    if (typeface is null)
                    {
                        continue;
                    }

                    var supportsCjk = typeface.ContainsGlyph('中') && typeface.ContainsGlyph('文');
                    var isMono = DetectMonospace(name, typeface);
                    results.Add(new FontFamilyDescriptor(name, isMono, supportsCjk));
                }
                catch
                {
                    // Skip broken/unreadable system typefaces gracefully without aborting scan
                }
            }

            return results;
        }, ct);
    }

    internal static bool DetectMonospace(string familyName, SKTypeface typeface)
    {
        if (typeface.IsFixedPitch)
        {
            return true;
        }

        if (IsKnownMonospaceName(familyName))
        {
            return true;
        }

        try
        {
            if (typeface.ContainsGlyph('i') && typeface.ContainsGlyph('W') && typeface.ContainsGlyph('0'))
            {
                using var font = new SKFont(typeface, 16f);
                var wI = font.MeasureText("i");
                var wW = font.MeasureText("W");
                var w0 = font.MeasureText("0");
                if (wW > 0.5f &&
                    Math.Abs(wI - wW) <= 0.4f &&
                    Math.Abs(wW - w0) <= 0.4f)
                {
                    return true;
                }
            }
        }
        catch
        {
            // Fall through to non-mono when glyph measurement fails
        }

        return false;
    }

    internal static bool IsKnownMonospaceName(string familyName)
    {
        if (string.IsNullOrWhiteSpace(familyName))
        {
            return false;
        }

        var lower = familyName.Trim().ToLowerInvariant();
        if (lower.Contains("mono", StringComparison.Ordinal) &&
            !lower.Contains("monotype", StringComparison.Ordinal))
        {
            return true;
        }

        if (lower.Equals("hack", StringComparison.Ordinal) ||
            lower.StartsWith("hack ", StringComparison.Ordinal))
        {
            return true;
        }

        foreach (var token in KnownMonoSubstrings)
        {
            if (lower.Contains(token, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}

public sealed class FontCatalogService
{
    public const string BundledInterFontValue = "Inter";

    private sealed record PresetFontDefinition(
        string Value,
        string DisplayName,
        FontSourceKind SourceKind,
        string[] Aliases);

    private static readonly PresetFontDefinition[] UiPresets =
    [
        new(AppSettings.DefaultUiFontFamily, AppSettings.DefaultUiFontFamily, FontSourceKind.Bundled, Array.Empty<string>()),
        new(BundledInterFontValue, "Inter (内置无衬线)", FontSourceKind.Bundled, ["Inter"]),
        new("Segoe UI Variable", "Segoe UI Variable", FontSourceKind.Recommended, ["Segoe UI Variable", "Segoe UI Variable Text", "Segoe UI Variable Display", "Segoe UI Variable Small"]),
        new("Noto Sans SC 思源黑体", "Noto Sans SC 思源黑体", FontSourceKind.Recommended, ["Noto Sans SC", "Noto Sans CJK SC", "Source Han Sans SC", "Source Han Sans CN", "思源黑体", "思源黑体 CN"]),
        new("Microsoft YaHei UI", "Microsoft YaHei UI (微软雅黑 UI)", FontSourceKind.Recommended, ["Microsoft YaHei UI", "微软雅黑 UI"]),
        new("HarmonyOS Sans SC", "HarmonyOS Sans SC", FontSourceKind.Recommended, ["HarmonyOS Sans SC", "HarmonyOS Sans"]),
        new("MiSans", "MiSans", FontSourceKind.Recommended, ["MiSans", "MiSans VF"]),
        new("Sarasa UI SC", "Sarasa UI SC (更纱黑体 UI)", FontSourceKind.Recommended, ["Sarasa UI SC", "更纱黑体 UI SC"]),
        new("Segoe UI", "Segoe UI", FontSourceKind.Recommended, ["Segoe UI"])
    ];

    private static readonly PresetFontDefinition[] CjkPresets =
    [
        new(string.Empty, AppSettings.DefaultCjkFallbackDisplay, FontSourceKind.Auto, Array.Empty<string>()),
        new("Microsoft YaHei UI", "Microsoft YaHei UI (微软雅黑 UI)", FontSourceKind.Recommended, ["Microsoft YaHei UI", "微软雅黑 UI"]),
        new("Microsoft YaHei", "Microsoft YaHei (微软雅黑)", FontSourceKind.Recommended, ["Microsoft YaHei", "微软雅黑"]),
        new("Noto Sans SC 思源黑体", "Noto Sans SC 思源黑体", FontSourceKind.Recommended, ["Noto Sans SC", "Noto Sans CJK SC", "Source Han Sans SC", "Source Han Sans CN", "思源黑体", "思源黑体 CN"]),
        new("HarmonyOS Sans SC", "HarmonyOS Sans SC", FontSourceKind.Recommended, ["HarmonyOS Sans SC", "HarmonyOS Sans"]),
        new("MiSans", "MiSans", FontSourceKind.Recommended, ["MiSans", "MiSans VF"]),
        new("Sarasa UI SC", "Sarasa UI SC (更纱黑体 UI)", FontSourceKind.Recommended, ["Sarasa UI SC", "更纱黑体 UI SC"]),
        new("DengXian", "DengXian (等线)", FontSourceKind.Recommended, ["DengXian", "等线"]),
        new("PingFang SC", "PingFang SC (苹方-简)", FontSourceKind.Recommended, ["PingFang SC", "苹方-简"])
    ];

    private static readonly PresetFontDefinition[] MonoPresets =
    [
        new(AppSettings.DefaultMonoFontFamily, AppSettings.DefaultMonoFontFamily, FontSourceKind.Bundled, Array.Empty<string>()),
        new("JetBrains Mono", "JetBrains Mono", FontSourceKind.Recommended, ["JetBrains Mono", "JetBrainsMono Nerd Font", "JetBrainsMono NF", "JetBrains Mono NL"]),
        new("Cascadia Code", "Cascadia Code", FontSourceKind.Recommended, ["Cascadia Code", "Cascadia Mono", "CaskaydiaCove Nerd Font"]),
        new("Consolas", "Consolas", FontSourceKind.Recommended, ["Consolas"]),
        new("Fira Code", "Fira Code", FontSourceKind.Recommended, ["Fira Code", "FiraCode Nerd Font", "FiraCode NF"]),
        new("Maple Mono", "Maple Mono", FontSourceKind.Recommended, ["Maple Mono", "Maple Mono NF", "Maple Mono SC NF", "Maple Mono CN"]),
        new("Sarasa Mono SC", "Sarasa Mono SC (更纱等宽)", FontSourceKind.Recommended, ["Sarasa Mono SC", "Sarasa Fixed SC", "更纱黑体 Mono SC"])
    ];

    private readonly IFontCatalogProvider _provider;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private FontCatalogSnapshot? _cachedSnapshot;

    public static FontCatalogService Default { get; } = new(SkiaFontCatalogProvider.Instance);

    public FontCatalogService(IFontCatalogProvider? provider = null)
    {
        _provider = provider ?? SkiaFontCatalogProvider.Instance;
    }

    public FontCatalogSnapshot? TryGetCachedSnapshot() => Volatile.Read(ref _cachedSnapshot);

    public async Task<FontCatalogSnapshot> GetSnapshotAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        if (!forceRefresh)
        {
            var existing = Volatile.Read(ref _cachedSnapshot);
            if (existing is not null)
            {
                return existing;
            }
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!forceRefresh && _cachedSnapshot is not null)
            {
                return _cachedSnapshot;
            }

            var families = await _provider.GetInstalledFamiliesAsync(ct).ConfigureAwait(false);
            var snapshot = new FontCatalogSnapshot(families, isScanned: true);
            Volatile.Write(ref _cachedSnapshot, snapshot);
            return snapshot;
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool IsFontInstalled(string? selection, FontCatalogSnapshot? snapshot, FontCategory category)
    {
        var normalized = NormalizeSelectionForCategory(selection, category);
        var presets = GetPresets(category);

        var preset = presets.FirstOrDefault(p => string.Equals(p.Value, normalized, StringComparison.OrdinalIgnoreCase));
        if (preset is not null)
        {
            if (preset.SourceKind is FontSourceKind.Auto or FontSourceKind.Bundled)
            {
                return true;
            }

            if (snapshot is null || !snapshot.IsScanned)
            {
                return true;
            }

            return IsAnyAliasInstalled(preset.Aliases, snapshot);
        }

        if (category == FontCategory.CjkFallback && string.IsNullOrEmpty(normalized))
        {
            return true;
        }

        if (category == FontCategory.Ui &&
            (string.IsNullOrEmpty(normalized) ||
             string.Equals(normalized, AppSettings.DefaultUiFontFamily, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(normalized, BundledInterFontValue, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (category == FontCategory.Monospace &&
            (string.IsNullOrEmpty(normalized) ||
             string.Equals(normalized, AppSettings.DefaultMonoFontFamily, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (snapshot is null || !snapshot.IsScanned)
        {
            return true;
        }

        if (snapshot.ContainsFamily(normalized))
        {
            return true;
        }

        // Check if the user entered an alias of any known preset that is installed
        foreach (var candidatePreset in presets)
        {
            if (candidatePreset.Aliases.Any(a => string.Equals(a, normalized, StringComparison.OrdinalIgnoreCase)))
            {
                return IsAnyAliasInstalled(candidatePreset.Aliases, snapshot);
            }
        }

        // Support comma-separated custom font stack by checking its primary family
        if (normalized.Contains(',', StringComparison.Ordinal))
        {
            var firstToken = normalized.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(firstToken))
            {
                return snapshot.ContainsFamily(firstToken);
            }
        }

        return false;
    }

    public IReadOnlyList<FontChoiceItem> BuildChoices(
        FontCategory category,
        FontCatalogSnapshot? snapshot,
        string? currentSelection,
        string? activeCjkFallback = null)
    {
        var normalizedSelection = NormalizeSelectionForCategory(currentSelection, category);
        var isScanned = snapshot is { IsScanned: true };
        var presets = GetPresets(category);
        var items = new List<FontChoiceItem>(presets.Length + (snapshot?.InstalledCount ?? 0) + 1);
        var seenValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Auto & Bundled presets first
        foreach (var preset in presets.Where(p => p.SourceKind is FontSourceKind.Auto or FontSourceKind.Bundled))
        {
            seenValues.Add(preset.Value);
            items.Add(new FontChoiceItem(
                preset.Value,
                ResolvePresetDisplayName(preset),
                preset.SourceKind,
                IsInstalled: true,
                ResolvePreviewFont(category, preset.Value, activeCjkFallback),
                preset.SourceKind == FontSourceKind.Auto ? Loc.T(LKeys.Fonts_Badge_Auto) : Loc.T(LKeys.Fonts_Badge_Bundled)));
        }

        // 2. Recommended presets (installed first, then uninstalled when scanned)
        var recommendedEntries = presets
            .Where(p => p.SourceKind == FontSourceKind.Recommended)
            .Select(p =>
            {
                var installed = !isScanned || IsAnyAliasInstalled(p.Aliases, snapshot!);
                return (Preset: p, Installed: installed);
            })
            .OrderByDescending(x => x.Installed)
            .ToArray();

        foreach (var (preset, installed) in recommendedEntries)
        {
            seenValues.Add(preset.Value);
            var badge = !isScanned
                ? Loc.T(LKeys.Fonts_Badge_Recommended)
                : (installed ? Loc.T(LKeys.Fonts_Badge_Recommended) : Loc.T(LKeys.Fonts_Badge_Missing));
            items.Add(new FontChoiceItem(
                preset.Value,
                preset.DisplayName,
                FontSourceKind.Recommended,
                installed,
                ResolvePreviewFont(category, preset.Value, activeCjkFallback),
                badge));
        }

        // 3. Installed system fonts filtered by category
        if (snapshot is not null && snapshot.Families.Count > 0)
        {
            IEnumerable<FontFamilyDescriptor> systemCandidates = category switch
            {
                FontCategory.CjkFallback => snapshot.Families.Where(f => f.SupportsCjk),
                FontCategory.Monospace => snapshot.Families.Where(f => f.IsMonospace),
                _ => snapshot.Families
            };

            foreach (var family in systemCandidates)
            {
                if (!seenValues.Add(family.FamilyName))
                {
                    continue;
                }

                items.Add(new FontChoiceItem(
                    family.FamilyName,
                    family.FamilyName,
                    FontSourceKind.System,
                    IsInstalled: true,
                    ResolvePreviewFont(category, family.FamilyName, activeCjkFallback),
                    Loc.T(LKeys.Fonts_Badge_Installed)));
            }
        }

        // 4. Preserve current custom/imported selection if not yet present in catalog
        if (!seenValues.Contains(normalizedSelection))
        {
            var installed = !isScanned || IsFontInstalled(normalizedSelection, snapshot, category);
            var displayName = string.IsNullOrEmpty(normalizedSelection)
                ? Loc.T(LKeys.Fonts_Display_DefaultCjkFallback)
                : normalizedSelection;

            items.Add(new FontChoiceItem(
                normalizedSelection,
                displayName,
                installed ? FontSourceKind.System : FontSourceKind.Missing,
                installed,
                ResolvePreviewFont(category, normalizedSelection, activeCjkFallback),
                installed ? Loc.T(LKeys.Fonts_Badge_Installed) : Loc.T(LKeys.Fonts_Badge_Missing)));
        }

        return items;
    }

    private static string ResolvePresetDisplayName(PresetFontDefinition preset)
    {
        if (preset.SourceKind == FontSourceKind.Auto)
        {
            return Loc.T(LKeys.Fonts_Display_DefaultCjkFallback);
        }

        if (string.Equals(preset.Value, AppSettings.DefaultUiFontFamily, StringComparison.OrdinalIgnoreCase))
        {
            return Loc.T(LKeys.Fonts_Display_DefaultUi);
        }

        if (string.Equals(preset.Value, BundledInterFontValue, StringComparison.OrdinalIgnoreCase))
        {
            return Loc.T(LKeys.Fonts_Display_BundledInter);
        }

        return preset.DisplayName;
    }

    private static string NormalizeSelectionForCategory(string? selection, FontCategory category)
    {
        if (category == FontCategory.CjkFallback)
        {
            if (string.IsNullOrWhiteSpace(selection) ||
                string.Equals(selection.Trim(), AppSettings.DefaultCjkFallbackDisplay, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(selection.Trim(), "自动", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(selection.Trim(), "Auto", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(selection.Trim(), "Auto (Microsoft YaHei UI)", StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }

            return selection.Trim();
        }

        if (string.IsNullOrWhiteSpace(selection))
        {
            return category == FontCategory.Monospace
                ? AppSettings.DefaultMonoFontFamily
                : AppSettings.DefaultUiFontFamily;
        }

        return selection.Trim();
    }

    private static PresetFontDefinition[] GetPresets(FontCategory category) => category switch
    {
        FontCategory.CjkFallback => CjkPresets,
        FontCategory.Monospace => MonoPresets,
        _ => UiPresets
    };

    private static bool IsAnyAliasInstalled(string[] aliases, FontCatalogSnapshot snapshot)
    {
        foreach (var alias in aliases)
        {
            if (snapshot.ContainsFamily(alias))
            {
                return true;
            }
        }

        return false;
    }

    private static FontFamily ResolvePreviewFont(FontCategory category, string value, string? activeCjkFallback) => category switch
    {
        FontCategory.CjkFallback => ThemeAppearanceService.ResolveCjkPreviewFontFamily(value),
        FontCategory.Monospace => ThemeAppearanceService.ResolveMonoFontFamily(value, activeCjkFallback),
        _ => ThemeAppearanceService.ResolveUiFontFamily(value, activeCjkFallback)
    };
}
