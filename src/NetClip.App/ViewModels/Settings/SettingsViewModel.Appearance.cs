using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Services;
using NetClip.App.Services.Latex;
using NetClip.Core.Models;

namespace NetClip.App.ViewModels;

public sealed partial class SettingsViewModel
{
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
        ? "HEX 格式无效（请输入 6 位或 8 位十六进制色值，如 #900708）。"
        : string.Empty;

    private static bool IsValidAccentHex(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var candidate = raw.Trim().StartsWith('#') ? raw.Trim() : "#" + raw.Trim();
        return Regex.IsMatch(candidate, @"^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$");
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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewUiFontFamily))]
    private string _uiFontFamily = "Reddit Sans + 微软雅黑 UI";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewMonoFontFamily))]
    private string _monoFontFamily = "Reddit Mono";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDecreaseListFontSize))]
    [NotifyPropertyChangedFor(nameof(CanIncreaseListFontSize))]
    [NotifyPropertyChangedFor(nameof(PreviewListFontSize))]
    [NotifyPropertyChangedFor(nameof(PreviewSubFontSize))]
    private int _listFontSize = 13;

    public bool CanDecreaseListFontSize => ListFontSize > 11;
    public bool CanIncreaseListFontSize => ListFontSize < 18;
    public double PreviewListFontSize => Math.Clamp(ListFontSize, 11, 18);
    public double PreviewSubFontSize => Math.Max(10, PreviewListFontSize - 1);
    public FontFamily PreviewUiFontFamily => ThemeAppearanceService.ResolveUiFontFamily(UiFontFamily);
    public FontFamily PreviewMonoFontFamily => ThemeAppearanceService.ResolveMonoFontFamily(MonoFontFamily);

    partial void OnSyncWindowsAccentColorChanged(bool value) { if (!_suppressLivePreview) PreviewAppearanceLive(); }
    partial void OnWindowMaterialIndexChanged(int value) { if (!_suppressLivePreview) PreviewAppearanceLive(); }
    partial void OnWindowOpacityPercentChanged(int value) { if (!_suppressLivePreview) PreviewAppearanceLive(); }
    partial void OnUiFontFamilyChanged(string value) { if (!_suppressLivePreview) PreviewAppearanceLive(); }
    partial void OnMonoFontFamilyChanged(string value) { if (!_suppressLivePreview) PreviewAppearanceLive(); }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDensityCompact))]
    [NotifyPropertyChangedFor(nameof(IsDensityStandard))]
    [NotifyPropertyChangedFor(nameof(IsDensityComfortable))]
    [NotifyPropertyChangedFor(nameof(PreviewRowPadding))]
    [NotifyPropertyChangedFor(nameof(PreviewDensityLabel))]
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
        ListRowDensity.Compact => "紧凑",
        ListRowDensity.Comfortable => "宽松",
        _ => "标准"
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

    public IReadOnlyList<string> MaterialOptions { get; } =
    [
        "Mica 云母材质 (推荐 Win11)",
        "Acrylic 亚克力半透明模糊",
        "纯色无透明 (最高性能)"
    ];

    public ObservableCollection<string> UiFontOptions { get; } = new()
    {
        "Reddit Sans + 微软雅黑 UI",
        "Segoe UI Variable",
        "Noto Sans SC 思源黑体"
    };

    public ObservableCollection<string> MonoFontOptions { get; } = new()
    {
        "Reddit Mono",
        "JetBrains Mono",
        "Cascadia Code"
    };

    public IReadOnlyList<string> SpawnPositionOptions { get; } =
    [
        "当前活动屏幕居中",
        "跟随文本输入光标 (Caret)",
        "跟随鼠标指针位置",
        "记忆上次关闭时的位置"
    ];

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
        if (!Regex.IsMatch(candidate, @"^#([0-9A-F]{6}|[0-9A-F]{8})$"))
        {
            SetStatus("无效的 HEX 颜色格式（示例：#900708）。", SettingsStatusSeverity.Warning);
            return;
        }

        AccentColorHex = candidate;
        SyncWindowsAccentColor = false;
        PreviewAppearanceLive();
        SetStatus($"已预览主题强调色 {AccentColorHex}（已切换为手动强调色）。", SettingsStatusSeverity.Success);
    }

    [RelayCommand]
    private void DecreaseListFontSize()
    {
        ListFontSize = Math.Max(11, ListFontSize - 1);
        PreviewAppearanceLive();
    }

    [RelayCommand]
    private void IncreaseListFontSize()
    {
        ListFontSize = Math.Min(18, ListFontSize + 1);
        PreviewAppearanceLive();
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
        ThemeAppearanceService.ApplyAll(BuildSettingsDraft());
    }

    public void RevertLivePreviewIfUnsaved()
    {
        // Always restore to the latest persisted CurrentSettings so even after a partial save failure
        // (e.g., LAN bind failure) any subsequent unsaved appearance preview is cleanly reverted.
        ThemeAppearanceService.ApplyAll(_historyService.CurrentSettings);
    }
}
