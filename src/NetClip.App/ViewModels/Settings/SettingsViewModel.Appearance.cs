using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Localization;
using NetClip.App.Services;
using NetClip.App.Services.Latex;
using NetClip.Core.Localization;
using NetClip.Core.Models;

namespace NetClip.App.ViewModels;

public sealed partial class SettingsViewModel
{
    private static string DefaultPreviewSampleText => Loc.T(LKeys.Settings_Appearance_DefaultSampleText);
    private string _lastDefaultPreviewSampleText = DefaultPreviewSampleText;

    private FontCatalogSnapshot? _fontCatalogSnapshot;
    private bool _isUpdatingFontFilter;

    // --- Tab 5: Appearance & Quick Paste (Screen 05/13) ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsThemeSystem))]
    [NotifyPropertyChangedFor(nameof(IsThemeLight))]
    [NotifyPropertyChangedFor(nameof(IsThemeDark))]
    private AppThemeMode _themeMode = AppThemeMode.Light;

    public bool IsThemeSystem => ThemeMode == AppThemeMode.System;
    public bool IsThemeLight => ThemeMode == AppThemeMode.Light;
    public bool IsThemeDark => ThemeMode == AppThemeMode.Dark;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAccentCrimson))]
    [NotifyPropertyChangedFor(nameof(IsAccentSlate))]
    [NotifyPropertyChangedFor(nameof(IsAccentOcean))]
    [NotifyPropertyChangedFor(nameof(IsAccentForest))]
    [NotifyPropertyChangedFor(nameof(IsAccentHexInvalid))]
    [NotifyPropertyChangedFor(nameof(AccentColorValidationError))]
    private string _accentColorHex = AppSettings.DefaultAccentColorHex;

    public bool IsAccentCrimson => string.Equals(AccentColorHex, "#900708", StringComparison.OrdinalIgnoreCase);
    public bool IsAccentSlate => string.Equals(AccentColorHex, "#33628B", StringComparison.OrdinalIgnoreCase);
    public bool IsAccentOcean => string.Equals(AccentColorHex, "#004978", StringComparison.OrdinalIgnoreCase);
    public bool IsAccentForest => string.Equals(AccentColorHex, "#146C2E", StringComparison.OrdinalIgnoreCase);
    public bool IsAccentHexInvalid => !SyncWindowsAccentColor && !IsValidAccentHex(AccentColorHex);
    public string AccentColorValidationError => IsAccentHexInvalid
        ? Loc.T(LKeys.Settings_Appearance_AccentInvalidHex)
        : string.Empty;

    private static bool IsValidAccentHex(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var candidate = raw.Trim().StartsWith('#') ? raw.Trim() : "#" + raw.Trim();
        return Regex.IsMatch(candidate, @"^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAccentHexInvalid))]
    [NotifyPropertyChangedFor(nameof(AccentColorValidationError))]
    [NotifyPropertyChangedFor(nameof(ManualAccentControlsOpacity))]
    private bool _syncWindowsAccentColor;

    public double ManualAccentControlsOpacity => SyncWindowsAccentColor ? 0.65 : 1.0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpacitySliderEnabled))]
    [NotifyPropertyChangedFor(nameof(EffectiveOpacityDisplay))]
    private int _windowMaterialIndex; // 0=Mica, 1=Acrylic, 2=Solid

    public bool IsOpacitySliderEnabled => WindowMaterialIndex != 2;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveOpacityDisplay))]
    private int _windowOpacityPercent = 92;

    public string EffectiveOpacityDisplay => WindowMaterialIndex == 2 ? "100%" : $"{WindowOpacityPercent}%";

    // --- System Font Catalog & Filter State ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FontCatalogSummaryText))]
    private bool _isLoadingSystemFonts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FontCatalogSummaryText))]
    private int _installedSystemFontCount;

    public string FontCatalogSummaryText => IsLoadingSystemFonts
        ? Loc.T(LKeys.Settings_Appearance_FontCatalogScanning)
        : (_fontCatalogSnapshot is { IsScanned: true }
            ? Loc.F(LKeys.Settings_Appearance_FontCatalogDetected, InstalledSystemFontCount)
            : Loc.T(LKeys.Settings_Appearance_FontCatalogBuiltIn));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFontSearchQuery))]
    [NotifyPropertyChangedFor(nameof(CanApplyCustomFontFromSearch))]
    [NotifyPropertyChangedFor(nameof(CustomFontSearchHint))]
    private string _fontSearchQuery = string.Empty;

    [ObservableProperty]
    private bool _showInstalledFontsOnly;

    public bool HasFontSearchQuery => !string.IsNullOrWhiteSpace(FontSearchQuery);
    public bool HasNoUiFontSearchMatch => HasFontSearchQuery && FilteredUiFontItems.Count == 0;
    public bool HasNoCjkFontSearchMatch => HasFontSearchQuery && FilteredCjkFontItems.Count == 0;
    public bool HasNoMonoFontSearchMatch => HasFontSearchQuery && FilteredMonoFontItems.Count == 0;
    public bool CanApplyCustomFontFromSearch =>
        HasFontSearchQuery &&
        (HasNoUiFontSearchMatch || HasNoCjkFontSearchMatch || HasNoMonoFontSearchMatch);
    public string CustomFontSearchHint => HasFontSearchQuery
        ? Loc.F(LKeys.Settings_Appearance_CustomFontSearchHint, FontSearchQuery.Trim())
        : string.Empty;

    public ObservableCollection<FontChoiceItem> FilteredUiFontItems { get; } = new();
    public ObservableCollection<FontChoiceItem> FilteredCjkFontItems { get; } = new();
    public ObservableCollection<FontChoiceItem> FilteredMonoFontItems { get; } = new();

    [ObservableProperty] private FontChoiceItem? _selectedUiFontItem;
    [ObservableProperty] private FontChoiceItem? _selectedCjkFontItem;
    [ObservableProperty] private FontChoiceItem? _selectedMonoFontItem;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewUiFontFamily))]
    [NotifyPropertyChangedFor(nameof(PreviewHeadlineFontFamily))]
    [NotifyPropertyChangedFor(nameof(HasMissingUiFont))]
    [NotifyPropertyChangedFor(nameof(UiFontWarningText))]
    [NotifyPropertyChangedFor(nameof(UiFontStatusBadge))]
    [NotifyPropertyChangedFor(nameof(HasAnyMissingFont))]
    private string _uiFontFamily = AppSettings.DefaultUiFontFamily;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewUiFontFamily))]
    [NotifyPropertyChangedFor(nameof(PreviewHeadlineFontFamily))]
    [NotifyPropertyChangedFor(nameof(PreviewMonoFontFamily))]
    [NotifyPropertyChangedFor(nameof(HasMissingCjkFont))]
    [NotifyPropertyChangedFor(nameof(CjkFontWarningText))]
    [NotifyPropertyChangedFor(nameof(CjkFontStatusBadge))]
    [NotifyPropertyChangedFor(nameof(HasAnyMissingFont))]
    private string _cjkFallbackFontFamily = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewMonoFontFamily))]
    [NotifyPropertyChangedFor(nameof(HasMissingMonoFont))]
    [NotifyPropertyChangedFor(nameof(MonoFontWarningText))]
    [NotifyPropertyChangedFor(nameof(MonoFontStatusBadge))]
    [NotifyPropertyChangedFor(nameof(HasAnyMissingFont))]
    private string _monoFontFamily = AppSettings.DefaultMonoFontFamily;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDecreaseListFontSize))]
    [NotifyPropertyChangedFor(nameof(CanIncreaseListFontSize))]
    [NotifyPropertyChangedFor(nameof(PreviewListFontSize))]
    [NotifyPropertyChangedFor(nameof(PreviewListLineHeight))]
    [NotifyPropertyChangedFor(nameof(PreviewSubFontSize))]
    [NotifyPropertyChangedFor(nameof(PreviewSubLineHeight))]
    [NotifyPropertyChangedFor(nameof(PreviewSummaryBadgeText))]
    private int _listFontSize = AppSettings.DefaultListFontSize;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDecreaseMonoFontSize))]
    [NotifyPropertyChangedFor(nameof(CanIncreaseMonoFontSize))]
    [NotifyPropertyChangedFor(nameof(PreviewMonoFontSize))]
    [NotifyPropertyChangedFor(nameof(PreviewMonoLineHeight))]
    [NotifyPropertyChangedFor(nameof(PreviewSummaryBadgeText))]
    private int _monoFontSize = AppSettings.DefaultMonoFontSize;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWeightRegular))]
    [NotifyPropertyChangedFor(nameof(IsWeightMedium))]
    [NotifyPropertyChangedFor(nameof(IsWeightSemiBold))]
    [NotifyPropertyChangedFor(nameof(PreviewListFontWeight))]
    [NotifyPropertyChangedFor(nameof(PreviewWeightLabel))]
    [NotifyPropertyChangedFor(nameof(PreviewSummaryBadgeText))]
    private ListFontWeightPreset _listFontWeight = ListFontWeightPreset.Regular;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSummaryLines1))]
    [NotifyPropertyChangedFor(nameof(IsSummaryLines2))]
    [NotifyPropertyChangedFor(nameof(IsSummaryLines3))]
    [NotifyPropertyChangedFor(nameof(PreviewSummaryMaxLines))]
    [NotifyPropertyChangedFor(nameof(PreviewSummaryTextWrapping))]
    [NotifyPropertyChangedFor(nameof(PreviewSummarySampleText))]
    [NotifyPropertyChangedFor(nameof(PreviewSummaryBadgeText))]
    private int _quickPasteSummaryMaxLines = AppSettings.DefaultQuickPasteSummaryMaxLines;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewSummarySampleText))]
    private string _customPreviewSampleText = DefaultPreviewSampleText;

    public bool CanDecreaseListFontSize => ListFontSize > AppSettings.MinListFontSize;
    public bool CanIncreaseListFontSize => ListFontSize < AppSettings.MaxListFontSize;
    public bool CanDecreaseMonoFontSize => MonoFontSize > AppSettings.MinMonoFontSize;
    public bool CanIncreaseMonoFontSize => MonoFontSize < AppSettings.MaxMonoFontSize;

    public bool IsWeightRegular => ListFontWeight == ListFontWeightPreset.Regular;
    public bool IsWeightMedium => ListFontWeight == ListFontWeightPreset.Medium;
    public bool IsWeightSemiBold => ListFontWeight == ListFontWeightPreset.SemiBold;

    public bool IsSummaryLines1 => QuickPasteSummaryMaxLines <= 1;
    public bool IsSummaryLines2 => QuickPasteSummaryMaxLines == 2;
    public bool IsSummaryLines3 => QuickPasteSummaryMaxLines >= 3;

    public bool HasMissingUiFont =>
        _fontCatalogSnapshot is { IsScanned: true } &&
        !_fontCatalogService.IsFontInstalled(UiFontFamily, _fontCatalogSnapshot, FontCategory.Ui);

    public bool HasMissingCjkFont =>
        _fontCatalogSnapshot is { IsScanned: true } &&
        !string.IsNullOrWhiteSpace(CjkFallbackFontFamily) &&
        !_fontCatalogService.IsFontInstalled(CjkFallbackFontFamily, _fontCatalogSnapshot, FontCategory.CjkFallback);

    public bool HasMissingMonoFont =>
        _fontCatalogSnapshot is { IsScanned: true } &&
        !_fontCatalogService.IsFontInstalled(MonoFontFamily, _fontCatalogSnapshot, FontCategory.Monospace);

    public bool HasAnyMissingFont => HasMissingUiFont || HasMissingCjkFont || HasMissingMonoFont;

    public string UiFontStatusBadge => ResolveActiveFontStatusBadge(UiFontFamily, FontCategory.Ui, HasMissingUiFont);
    public string CjkFontStatusBadge => ResolveActiveFontStatusBadge(CjkFallbackFontFamily, FontCategory.CjkFallback, HasMissingCjkFont);
    public string MonoFontStatusBadge => ResolveActiveFontStatusBadge(MonoFontFamily, FontCategory.Monospace, HasMissingMonoFont);

    public string UiFontWarningText => HasMissingUiFont
        ? Loc.F(LKeys.Settings_Appearance_MissingUiFont, UiFontFamily)
        : string.Empty;

    public string CjkFontWarningText => HasMissingCjkFont
        ? Loc.F(LKeys.Settings_Appearance_MissingCjkFont, CjkFallbackFontFamily)
        : string.Empty;

    public string MonoFontWarningText => HasMissingMonoFont
        ? Loc.F(LKeys.Settings_Appearance_MissingMonoFont, MonoFontFamily)
        : string.Empty;

    private string ResolveActiveFontStatusBadge(string? value, FontCategory category, bool isMissing)
    {
        if (isMissing)
        {
            return Loc.T(LKeys.Settings_Appearance_FontBadgeMissing);
        }

        if (category == FontCategory.CjkFallback && string.IsNullOrWhiteSpace(value))
        {
            return Loc.T(LKeys.Settings_Appearance_FontBadgeAuto);
        }

        if ((category == FontCategory.Ui &&
             (string.IsNullOrWhiteSpace(value) ||
              string.Equals(value.Trim(), AppSettings.DefaultUiFontFamily, StringComparison.OrdinalIgnoreCase) ||
              string.Equals(value.Trim(), FontCatalogService.BundledInterFontValue, StringComparison.OrdinalIgnoreCase))) ||
            (category == FontCategory.Monospace &&
             (string.IsNullOrWhiteSpace(value) ||
              string.Equals(value.Trim(), AppSettings.DefaultMonoFontFamily, StringComparison.OrdinalIgnoreCase))))
        {
            return Loc.T(LKeys.Settings_Appearance_FontBadgeBundled);
        }

        return _fontCatalogSnapshot is { IsScanned: true }
            ? Loc.T(LKeys.Settings_Appearance_FontBadgeInstalled)
            : Loc.T(LKeys.Settings_Appearance_FontBadgePending);
    }

    private TypographyMetrics CurrentPreviewMetrics => ThemeAppearanceService.ComputeTypographyMetrics(new AppSettings
    {
        UiFontFamily = UiFontFamily,
        CjkFallbackFontFamily = CjkFallbackFontFamily,
        MonoFontFamily = MonoFontFamily,
        ListFontSize = ListFontSize,
        MonoFontSize = MonoFontSize,
        ListFontWeight = ListFontWeight,
        RowDensity = RowDensity,
        QuickPasteSummaryMaxLines = QuickPasteSummaryMaxLines
    });

    public double PreviewListFontSize => CurrentPreviewMetrics.ListFontSize;
    public double PreviewListLineHeight => CurrentPreviewMetrics.ListLineHeight;
    public double PreviewSubFontSize => CurrentPreviewMetrics.ListSubFontSize;
    public double PreviewSubLineHeight => CurrentPreviewMetrics.ListSubLineHeight;
    public double PreviewMonoFontSize => CurrentPreviewMetrics.MonoFontSize;
    public double PreviewMonoLineHeight => CurrentPreviewMetrics.MonoLineHeight;
    public FontWeight PreviewListFontWeight => CurrentPreviewMetrics.ListFontWeight;
    public int PreviewSummaryMaxLines => CurrentPreviewMetrics.QuickPasteSummaryMaxLines;
    public TextWrapping PreviewSummaryTextWrapping => CurrentPreviewMetrics.QuickPasteSummaryWrapping;

    public FontFamily PreviewHeadlineFontFamily => ThemeAppearanceService.ResolveHeadlineFontFamily(UiFontFamily, CjkFallbackFontFamily);
    public FontFamily PreviewUiFontFamily => ThemeAppearanceService.ResolveUiFontFamily(UiFontFamily, CjkFallbackFontFamily);
    public FontFamily PreviewMonoFontFamily => ThemeAppearanceService.ResolveMonoFontFamily(MonoFontFamily, CjkFallbackFontFamily);

    public string PreviewSummarySampleText
    {
        get
        {
            var raw = string.IsNullOrWhiteSpace(CustomPreviewSampleText)
                ? DefaultPreviewSampleText
                : CustomPreviewSampleText.Trim();
            if (QuickPasteSummaryMaxLines <= 1)
            {
                return Regex.Replace(raw, @"\s*\r?\n\s*", " ", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            }

            return raw;
        }
    }

    public string PreviewWeightLabel => ListFontWeight switch
    {
        ListFontWeightPreset.Medium => Loc.T(LKeys.Settings_Appearance_WeightMedium),
        ListFontWeightPreset.SemiBold => Loc.T(LKeys.Settings_Appearance_WeightSemiBold),
        _ => Loc.T(LKeys.Settings_Appearance_WeightRegular)
    };

    public string PreviewSummaryBadgeText =>
        Loc.F(LKeys.Settings_Appearance_PreviewSummaryBadge, PreviewDensityLabel, PreviewWeightLabel, ListFontSize, MonoFontSize, QuickPasteSummaryMaxLines);

    public string QuickPasteSpawnPositionDesc =>
        Loc.F(LKeys.Settings_Appearance_SpawnPosDesc, QuickPasteHotkeySpaced);

    partial void OnSyncWindowsAccentColorChanged(bool value) { if (!_suppressLivePreview) PreviewAppearanceLive(); }
    partial void OnWindowMaterialIndexChanged(int value) { if (!_suppressLivePreview) PreviewAppearanceLive(); }
    partial void OnWindowOpacityPercentChanged(int value) { if (!_suppressLivePreview) PreviewAppearanceLive(); }

    partial void OnFontSearchQueryChanged(string value)
    {
        RebuildFilteredFontLists();
    }

    partial void OnShowInstalledFontsOnlyChanged(bool value)
    {
        RebuildFilteredFontLists();
    }

    partial void OnSelectedUiFontItemChanged(FontChoiceItem? value)
    {
        if (_isUpdatingFontFilter || value is null)
        {
            return;
        }

        if (!string.Equals(UiFontFamily, value.Value, StringComparison.Ordinal))
        {
            UiFontFamily = value.Value;
        }
    }

    partial void OnSelectedCjkFontItemChanged(FontChoiceItem? value)
    {
        if (_isUpdatingFontFilter || value is null)
        {
            return;
        }

        if (!string.Equals(CjkFallbackFontFamily, value.Value, StringComparison.Ordinal))
        {
            CjkFallbackFontFamily = value.Value;
        }
    }

    partial void OnSelectedMonoFontItemChanged(FontChoiceItem? value)
    {
        if (_isUpdatingFontFilter || value is null)
        {
            return;
        }

        if (!string.Equals(MonoFontFamily, value.Value, StringComparison.Ordinal))
        {
            MonoFontFamily = value.Value;
        }
    }

    partial void OnUiFontFamilyChanged(string value)
    {
        EnsureLegacyFontOptionPresent(UiFontOptions, value);
        if (!_isUpdatingFontFilter)
        {
            SyncSelectedChoiceItem(FilteredUiFontItems, value, item => SelectedUiFontItem = item, FontCategory.Ui);
        }

        if (!_suppressLivePreview)
        {
            PreviewAppearanceLive();
        }
    }

    partial void OnCjkFallbackFontFamilyChanged(string value)
    {
        if (!_isUpdatingFontFilter)
        {
            // Changing CJK fallback also refreshes preview font chains of UI/Mono items
            RebuildFilteredFontLists();
        }

        if (!_suppressLivePreview)
        {
            PreviewAppearanceLive();
        }
    }

    partial void OnMonoFontFamilyChanged(string value)
    {
        EnsureLegacyFontOptionPresent(MonoFontOptions, value);
        if (!_isUpdatingFontFilter)
        {
            SyncSelectedChoiceItem(FilteredMonoFontItems, value, item => SelectedMonoFontItem = item, FontCategory.Monospace);
        }

        if (!_suppressLivePreview)
        {
            PreviewAppearanceLive();
        }
    }

    partial void OnListFontSizeChanged(int value)
    {
        if (!_suppressLivePreview) PreviewAppearanceLive();
    }

    partial void OnMonoFontSizeChanged(int value)
    {
        if (!_suppressLivePreview) PreviewAppearanceLive();
    }

    partial void OnListFontWeightChanged(ListFontWeightPreset value)
    {
        if (!_suppressLivePreview) PreviewAppearanceLive();
    }

    partial void OnQuickPasteSummaryMaxLinesChanged(int value)
    {
        if (!_suppressLivePreview) PreviewAppearanceLive();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDensityCompact))]
    [NotifyPropertyChangedFor(nameof(IsDensityStandard))]
    [NotifyPropertyChangedFor(nameof(IsDensityComfortable))]
    [NotifyPropertyChangedFor(nameof(PreviewRowPadding))]
    [NotifyPropertyChangedFor(nameof(PreviewDensityLabel))]
    [NotifyPropertyChangedFor(nameof(PreviewSummaryBadgeText))]
    private ListRowDensity _rowDensity = ListRowDensity.Standard;

    public bool IsDensityCompact => RowDensity == ListRowDensity.Compact;
    public bool IsDensityStandard => RowDensity == ListRowDensity.Standard;
    public bool IsDensityComfortable => RowDensity == ListRowDensity.Comfortable;

    public Thickness PreviewRowPadding => RowDensity switch
    {
        ListRowDensity.Compact => new Thickness(10, 4),
        ListRowDensity.Comfortable => new Thickness(10, 11),
        _ => new Thickness(10, 7)
    };

    public string PreviewDensityLabel => RowDensity switch
    {
        ListRowDensity.Compact => Loc.T(LKeys.Settings_Appearance_DensityCompact),
        ListRowDensity.Comfortable => Loc.T(LKeys.Settings_Appearance_DensityComfortable),
        _ => Loc.T(LKeys.Settings_Appearance_DensityStandard)
    };

    [ObservableProperty] private int _windowPositionIndex = 1; // 0=Center, 1=AtCaret, 2=AtCursor, 3=RememberLast
    [ObservableProperty] private bool _autoHideQuickPasteAfterPaste = true;
    [ObservableProperty] private bool _hoverBubblePreviewEnabled = true;

    // --- Tab 5: LaTeX Math Rendering & Export ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LatexSubOptionsOpacity))]
    private bool _enableLatexPreview = true;

    public double LatexSubOptionsOpacity => EnableLatexPreview ? 1.0 : 0.55;

    [ObservableProperty] private bool _autoDetectBareLatex = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDecreaseLatexFontSize))]
    [NotifyPropertyChangedFor(nameof(CanIncreaseLatexFontSize))]
    [NotifyPropertyChangedFor(nameof(PreviewLatexFontSize))]
    private int _latexDefaultFontSize = 18;

    public bool CanDecreaseLatexFontSize => LatexDefaultFontSize > 12;
    public bool CanIncreaseLatexFontSize => LatexDefaultFontSize < 36;
    public double PreviewLatexFontSize => Math.Clamp(LatexDefaultFontSize, 12, 36);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLatexDpi1x))]
    [NotifyPropertyChangedFor(nameof(IsLatexDpi2x))]
    [NotifyPropertyChangedFor(nameof(IsLatexDpi3x))]
    [NotifyPropertyChangedFor(nameof(IsLatexDpi4x))]
    private int _latexExportDpiScale = 2;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewLatexBackgroundMode))]
    private bool _latexExportTransparentBackground;

    public bool IsLatexDpi1x => LatexExportDpiScale == 1;
    public bool IsLatexDpi2x => LatexExportDpiScale == 2;
    public bool IsLatexDpi3x => LatexExportDpiScale == 3;
    public bool IsLatexDpi4x => LatexExportDpiScale == 4;

    public string SampleLatexFormula => @"\frac{-b \pm \sqrt{b^2 - 4ac}}{2a}";
    public LatexBackgroundMode PreviewLatexBackgroundMode => LatexExportTransparentBackground
        ? LatexBackgroundMode.Transparent
        : LatexBackgroundMode.ThemeSurface;

    public AsyncLatexRenderCache PreviewLatexRenderCache => AsyncLatexRenderCache.Shared;

    public IReadOnlyList<LocalizedOption> MaterialOptions { get; } =
    [
        new(LKeys.Settings_Appearance_MaterialMica),
        new(LKeys.Settings_Appearance_MaterialAcrylic),
        new(LKeys.Settings_Appearance_MaterialSolid)
    ];

    public ObservableCollection<string> UiFontOptions { get; } = new()
    {
        AppSettings.DefaultUiFontFamily,
        FontCatalogService.BundledInterFontValue,
        "Segoe UI Variable",
        "Noto Sans SC 思源黑体"
    };

    public ObservableCollection<string> MonoFontOptions { get; } = new()
    {
        AppSettings.DefaultMonoFontFamily,
        "JetBrains Mono",
        "Cascadia Code"
    };

    public IReadOnlyList<LocalizedOption> SpawnPositionOptions { get; } =
    [
        new(LKeys.Settings_Appearance_SpawnPosCenter),
        new(LKeys.Settings_Appearance_SpawnPosCaret),
        new(LKeys.Settings_Appearance_SpawnPosCursor),
        new(LKeys.Settings_Appearance_SpawnPosRemember)
    ];

    public async Task RefreshFontCatalogAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        if (_disposed)
        {
            return;
        }

        IsLoadingSystemFonts = true;
        try
        {
            var snapshot = await _fontCatalogService.GetSnapshotAsync(forceRefresh, ct);
            if (_disposed)
            {
                return;
            }

            _fontCatalogSnapshot = snapshot;
            InstalledSystemFontCount = snapshot.InstalledCount;
            SyncLegacyFontOptionLists(snapshot);
            RebuildFilteredFontLists();
            NotifyTypographyPreviewChanged();
        }
        finally
        {
            IsLoadingSystemFonts = false;
        }
    }

    [RelayCommand]
    private async Task RefreshSystemFontsAsync()
    {
        await RefreshFontCatalogAsync(forceRefresh: true);
        SetStatus(Loc.F(LKeys.Settings_Appearance_RefreshedSystemFonts, InstalledSystemFontCount), SettingsStatusSeverity.Success);
    }

    [RelayCommand]
    private void ClearFontSearch() => FontSearchQuery = string.Empty;

    [RelayCommand]
    private void ApplySearchAsCustomUiFont()
    {
        var custom = FontSearchQuery?.Trim();
        if (string.IsNullOrWhiteSpace(custom)) return;
        UiFontFamily = custom;
        FontSearchQuery = string.Empty;
        RebuildFilteredFontLists();
        PreviewAppearanceLive();
        SetStatus(Loc.F(LKeys.Settings_Appearance_AppliedCustomUiFont, custom), SettingsStatusSeverity.Info);
    }

    [RelayCommand]
    private void ApplySearchAsCustomCjkFont()
    {
        var custom = FontSearchQuery?.Trim();
        if (string.IsNullOrWhiteSpace(custom)) return;
        CjkFallbackFontFamily = custom;
        FontSearchQuery = string.Empty;
        RebuildFilteredFontLists();
        PreviewAppearanceLive();
        SetStatus(Loc.F(LKeys.Settings_Appearance_AppliedCustomCjkFont, custom), SettingsStatusSeverity.Info);
    }

    [RelayCommand]
    private void ApplySearchAsCustomMonoFont()
    {
        var custom = FontSearchQuery?.Trim();
        if (string.IsNullOrWhiteSpace(custom)) return;
        MonoFontFamily = custom;
        FontSearchQuery = string.Empty;
        RebuildFilteredFontLists();
        PreviewAppearanceLive();
        SetStatus(Loc.F(LKeys.Settings_Appearance_AppliedCustomMonoFont, custom), SettingsStatusSeverity.Info);
    }

    [RelayCommand]
    private void ResetTypographyToDefaults()
    {
        _suppressLivePreview = true;
        try
        {
            FontSearchQuery = string.Empty;
            ShowInstalledFontsOnly = false;
            UiFontFamily = AppSettings.DefaultUiFontFamily;
            CjkFallbackFontFamily = string.Empty;
            MonoFontFamily = AppSettings.DefaultMonoFontFamily;
            ListFontSize = AppSettings.DefaultListFontSize;
            MonoFontSize = AppSettings.DefaultMonoFontSize;
            ListFontWeight = ListFontWeightPreset.Regular;
            RowDensity = ListRowDensity.Standard;
            QuickPasteSummaryMaxLines = AppSettings.DefaultQuickPasteSummaryMaxLines;
        }
        finally
        {
            _suppressLivePreview = false;
        }

        RebuildFilteredFontLists();
        NotifyTypographyPreviewChanged();
        PreviewAppearanceLive();
        RecomputeDirtyState();
        SetStatus(Loc.T(LKeys.Settings_Appearance_ResetTypographyDone), SettingsStatusSeverity.Success);
    }

    private void SyncLegacyFontOptionLists(FontCatalogSnapshot snapshot)
    {
        foreach (var choice in _fontCatalogService.BuildChoices(FontCategory.Ui, snapshot, UiFontFamily, CjkFallbackFontFamily))
        {
            EnsureLegacyFontOptionPresent(UiFontOptions, choice.Value);
        }

        foreach (var choice in _fontCatalogService.BuildChoices(FontCategory.Monospace, snapshot, MonoFontFamily, CjkFallbackFontFamily))
        {
            EnsureLegacyFontOptionPresent(MonoFontOptions, choice.Value);
        }
    }

    private static void EnsureLegacyFontOptionPresent(ObservableCollection<string> target, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        var trimmed = value.Trim();
        if (!target.Any(existing => string.Equals(existing, trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            target.Add(trimmed);
        }
    }

    private void RebuildFilteredFontLists()
    {
        _isUpdatingFontFilter = true;
        try
        {
            var uiAll = _fontCatalogService.BuildChoices(FontCategory.Ui, _fontCatalogSnapshot, UiFontFamily, CjkFallbackFontFamily);
            var cjkAll = _fontCatalogService.BuildChoices(FontCategory.CjkFallback, _fontCatalogSnapshot, CjkFallbackFontFamily, CjkFallbackFontFamily);
            var monoAll = _fontCatalogService.BuildChoices(FontCategory.Monospace, _fontCatalogSnapshot, MonoFontFamily, CjkFallbackFontFamily);

            PopulateFilteredCollection(FilteredUiFontItems, uiAll, UiFontFamily, item => SelectedUiFontItem = item);
            PopulateFilteredCollection(FilteredCjkFontItems, cjkAll, CjkFallbackFontFamily, item => SelectedCjkFontItem = item);
            PopulateFilteredCollection(FilteredMonoFontItems, monoAll, MonoFontFamily, item => SelectedMonoFontItem = item);
        }
        finally
        {
            _isUpdatingFontFilter = false;
        }

        OnPropertyChanged(nameof(HasFontSearchQuery));
        OnPropertyChanged(nameof(HasNoUiFontSearchMatch));
        OnPropertyChanged(nameof(HasNoCjkFontSearchMatch));
        OnPropertyChanged(nameof(HasNoMonoFontSearchMatch));
        OnPropertyChanged(nameof(CanApplyCustomFontFromSearch));
        OnPropertyChanged(nameof(CustomFontSearchHint));
        OnPropertyChanged(nameof(HasMissingUiFont));
        OnPropertyChanged(nameof(HasMissingCjkFont));
        OnPropertyChanged(nameof(HasMissingMonoFont));
        OnPropertyChanged(nameof(HasAnyMissingFont));
        OnPropertyChanged(nameof(UiFontWarningText));
        OnPropertyChanged(nameof(CjkFontWarningText));
        OnPropertyChanged(nameof(MonoFontWarningText));
        OnPropertyChanged(nameof(UiFontStatusBadge));
        OnPropertyChanged(nameof(CjkFontStatusBadge));
        OnPropertyChanged(nameof(MonoFontStatusBadge));
    }

    private void PopulateFilteredCollection(
        ObservableCollection<FontChoiceItem> target,
        IReadOnlyList<FontChoiceItem> source,
        string? currentValue,
        Action<FontChoiceItem?> setSelected)
    {
        var query = FontSearchQuery?.Trim();
        var hasQuery = !string.IsNullOrWhiteSpace(query);
        var normalizedCurrent = currentValue?.Trim() ?? string.Empty;

        setSelected(null);
        target.Clear();
        FontChoiceItem? matchedCurrent = null;
        foreach (var item in source)
        {
            if (ShowInstalledFontsOnly && !item.IsInstalled)
            {
                continue;
            }

            if (hasQuery &&
                !item.DisplayName.Contains(query!, StringComparison.OrdinalIgnoreCase) &&
                !item.Value.Contains(query!, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            target.Add(item);
            if (matchedCurrent is null &&
                string.Equals(item.Value, normalizedCurrent, StringComparison.OrdinalIgnoreCase))
            {
                matchedCurrent = item;
            }
        }

        setSelected(matchedCurrent);
    }

    private void SyncSelectedChoiceItem(
        ObservableCollection<FontChoiceItem> filtered,
        string? currentValue,
        Action<FontChoiceItem?> setSelected,
        FontCategory category)
    {
        var normalized = currentValue?.Trim() ?? string.Empty;
        var existing = filtered.FirstOrDefault(x => string.Equals(x.Value, normalized, StringComparison.OrdinalIgnoreCase));
        if (existing is null && !HasFontSearchQuery)
        {
            RebuildFilteredFontLists();
            return;
        }

        _isUpdatingFontFilter = true;
        try
        {
            setSelected(existing);
        }
        finally
        {
            _isUpdatingFontFilter = false;
        }
    }

    private void NotifyTypographyPreviewChanged()
    {
        var nextDefaultSample = DefaultPreviewSampleText;
        if (string.Equals(CustomPreviewSampleText, _lastDefaultPreviewSampleText, StringComparison.Ordinal))
        {
            CustomPreviewSampleText = nextDefaultSample;
        }
        _lastDefaultPreviewSampleText = nextDefaultSample;

        OnPropertyChanged(nameof(AccentColorValidationError));
        OnPropertyChanged(nameof(QuickPasteSpawnPositionDesc));
        OnPropertyChanged(nameof(FontCatalogSummaryText));
        OnPropertyChanged(nameof(PreviewHeadlineFontFamily));
        OnPropertyChanged(nameof(PreviewUiFontFamily));
        OnPropertyChanged(nameof(PreviewMonoFontFamily));
        OnPropertyChanged(nameof(PreviewListFontSize));
        OnPropertyChanged(nameof(PreviewListLineHeight));
        OnPropertyChanged(nameof(PreviewSubFontSize));
        OnPropertyChanged(nameof(PreviewSubLineHeight));
        OnPropertyChanged(nameof(PreviewMonoFontSize));
        OnPropertyChanged(nameof(PreviewMonoLineHeight));
        OnPropertyChanged(nameof(PreviewListFontWeight));
        OnPropertyChanged(nameof(PreviewSummaryMaxLines));
        OnPropertyChanged(nameof(PreviewSummaryTextWrapping));
        OnPropertyChanged(nameof(PreviewSummarySampleText));
        OnPropertyChanged(nameof(PreviewDensityLabel));
        OnPropertyChanged(nameof(PreviewWeightLabel));
        OnPropertyChanged(nameof(PreviewSummaryBadgeText));
        OnPropertyChanged(nameof(HasMissingUiFont));
        OnPropertyChanged(nameof(HasMissingCjkFont));
        OnPropertyChanged(nameof(HasMissingMonoFont));
        OnPropertyChanged(nameof(HasAnyMissingFont));
        OnPropertyChanged(nameof(UiFontWarningText));
        OnPropertyChanged(nameof(CjkFontWarningText));
        OnPropertyChanged(nameof(MonoFontWarningText));
        OnPropertyChanged(nameof(UiFontStatusBadge));
        OnPropertyChanged(nameof(CjkFontStatusBadge));
        OnPropertyChanged(nameof(MonoFontStatusBadge));
    }

    [RelayCommand]
    private void SetThemeMode(string mode)
    {
        ThemeMode = mode switch
        {
            "system" => AppThemeMode.System,
            "dark" => AppThemeMode.Dark,
            _ => AppThemeMode.Light
        };
        PreviewAppearanceLive();
    }

    [RelayCommand]
    private void SelectAccentPreset(string hex)
    {
        AccentColorHex = hex;
        SyncWindowsAccentColor = false;
        PreviewAppearanceLive();
    }

    [RelayCommand]
    private void ApplyCustomAccentColor()
    {
        if (string.IsNullOrWhiteSpace(AccentColorHex)) return;
        var candidate = AccentColorHex.Trim().StartsWith('#')
            ? AccentColorHex.Trim().ToUpperInvariant()
            : "#" + AccentColorHex.Trim().ToUpperInvariant();
        if (!Regex.IsMatch(candidate, @"^#([0-9A-F]{6}|[0-9A-F]{8})$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
        {
            SetStatus(Loc.T(LKeys.Settings_Appearance_AccentPreviewInvalidHex), SettingsStatusSeverity.Warning);
            return;
        }

        AccentColorHex = candidate;
        SyncWindowsAccentColor = false;
        PreviewAppearanceLive();
        SetStatus(Loc.F(LKeys.Settings_Appearance_AccentPreviewApplied, AccentColorHex), SettingsStatusSeverity.Success);
    }

    [RelayCommand]
    private void DecreaseListFontSize()
    {
        ListFontSize = Math.Max(AppSettings.MinListFontSize, ListFontSize - 1);
        PreviewAppearanceLive();
    }

    [RelayCommand]
    private void IncreaseListFontSize()
    {
        ListFontSize = Math.Min(AppSettings.MaxListFontSize, ListFontSize + 1);
        PreviewAppearanceLive();
    }

    [RelayCommand]
    private void DecreaseMonoFontSize()
    {
        MonoFontSize = Math.Max(AppSettings.MinMonoFontSize, MonoFontSize - 1);
        PreviewAppearanceLive();
    }

    [RelayCommand]
    private void IncreaseMonoFontSize()
    {
        MonoFontSize = Math.Min(AppSettings.MaxMonoFontSize, MonoFontSize + 1);
        PreviewAppearanceLive();
    }

    [RelayCommand]
    private void SetListFontWeight(string weight)
    {
        ListFontWeight = weight switch
        {
            "medium" => ListFontWeightPreset.Medium,
            "semibold" => ListFontWeightPreset.SemiBold,
            _ => ListFontWeightPreset.Regular
        };
        PreviewAppearanceLive();
    }

    [RelayCommand]
    private void SetQuickPasteSummaryMaxLines(string linesStr)
    {
        if (int.TryParse(linesStr, out var lines))
        {
            QuickPasteSummaryMaxLines = Math.Clamp(
                lines,
                AppSettings.MinQuickPasteSummaryMaxLines,
                AppSettings.MaxQuickPasteSummaryMaxLines);
            PreviewAppearanceLive();
        }
    }

    [RelayCommand]
    private void SetRowDensity(string density)
    {
        RowDensity = density switch
        {
            "compact" => ListRowDensity.Compact,
            "comfortable" => ListRowDensity.Comfortable,
            _ => ListRowDensity.Standard
        };
        PreviewAppearanceLive();
    }

    [RelayCommand]
    private void DecreaseLatexFontSize() => LatexDefaultFontSize = Math.Max(12, LatexDefaultFontSize - 1);

    [RelayCommand]
    private void IncreaseLatexFontSize() => LatexDefaultFontSize = Math.Min(36, LatexDefaultFontSize + 1);

    [RelayCommand]
    private void SetLatexExportDpi(string scaleStr)
    {
        if (int.TryParse(scaleStr, out var scale))
        {
            LatexExportDpiScale = Math.Clamp(scale, 1, 4);
        }
    }

    public void PreviewAppearanceLive()
    {
        var draft = BuildSettingsDraft();
        ThemeAppearanceService.ApplyAll(draft);
        NetClip.Core.Localization.Loc.ApplyLanguage(draft.Language);
    }

    public void RevertLivePreviewIfUnsaved()
    {
        // Always restore to the latest persisted CurrentSettings so even after a partial save failure
        // (e.g., LAN bind failure) any subsequent unsaved appearance or language preview is cleanly reverted.
        var persisted = _historyService.CurrentSettings;
        ThemeAppearanceService.ApplyAll(persisted);
        NetClip.Core.Localization.Loc.ApplyLanguage(persisted.Language);
    }
}
