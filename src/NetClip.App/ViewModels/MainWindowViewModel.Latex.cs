using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Controls;
using NetClip.App.Services;
using NetClip.App.Services.Latex;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.App.ViewModels;

public sealed record LatexSegmentItemViewModel(
    bool IsFormula,
    bool IsDisplayMode,
    string RawText,
    string NormalizedFormula);

public sealed record SaveLatexPngRequestEventArgs(
    string FormulaExpression,
    LatexRenderOptions Options);

/// <summary>
/// LaTeX formula inspection, zoom/background controls, mixed-text segment view,
/// QuickPaste compact preview, and HD PNG clipboard export for MainWindowViewModel.
/// </summary>
public sealed partial class MainWindowViewModel
{
    private ILatexRenderService _latexRenderService = NullLatexRenderService.Instance;
    private AsyncLatexRenderCache? _latexRenderCache;
    private string? _lastLatexGuardReason;

    public event EventHandler<SaveLatexPngRequestEventArgs>? SaveLatexPngRequested;

    public AsyncLatexRenderCache EffectiveLatexRenderCache
        => _latexRenderCache ?? AsyncLatexRenderCache.Shared;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InspectorLatexZoomLabel))]
    private double _inspectorLatexZoom = 1.0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLatexBgTheme))]
    [NotifyPropertyChangedFor(nameof(IsLatexBgLight))]
    [NotifyPropertyChangedFor(nameof(IsLatexBgTransparent))]
    private LatexBackgroundMode _inspectorLatexBackgroundMode = LatexBackgroundMode.ThemeSurface;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInspectorStandaloneLatexVisible))]
    [NotifyPropertyChangedFor(nameof(IsInspectorMixedLatexVisible))]
    [NotifyPropertyChangedFor(nameof(IsInspectorLatexToolbarVisible))]
    [NotifyPropertyChangedFor(nameof(IsInspectorStandardCodeVisible))]
    [NotifyPropertyChangedFor(nameof(ShowInspectorLineGutter))]
    [NotifyPropertyChangedFor(nameof(IsEmbeddedModeTextActive))]
    [NotifyPropertyChangedFor(nameof(IsEmbeddedModeFormulaActive))]
    private bool _isInspectorEmbeddedLatexMode;

    [ObservableProperty]
    private string _inspectorLatexExpression = string.Empty;

    [ObservableProperty]
    private bool _inspectorLatexIsDisplayMode = true;

    [ObservableProperty]
    private string _inspectorLatexGuardNotice = string.Empty;

    public ObservableCollection<LatexSegmentItemViewModel> InspectorLatexSegments { get; } = new();

    public bool HasInspectorLatexGuardNotice => !string.IsNullOrEmpty(InspectorLatexGuardNotice);
    public string InspectorLatexZoomLabel => $"{(int)Math.Round(InspectorLatexZoom * 100)}%";
    public double InspectorLatexFontSize => Math.Clamp(CurrentSettingsSnapshot.LatexDefaultFontSize, 12, 36);
    public string InspectorLatexSubHeader => Loc.F(
        LKeys.MainLatex_SubHeader,
        InspectorLatexIsDisplayMode ? Loc.T(LKeys.MainLatex_DisplayMode) : Loc.T(LKeys.MainLatex_InlineMode),
        Math.Clamp(CurrentSettingsSnapshot.LatexExportDpiScale, 1, 4));

    public bool IsLatexBgTheme => InspectorLatexBackgroundMode == LatexBackgroundMode.ThemeSurface;
    public bool IsLatexBgLight => InspectorLatexBackgroundMode == LatexBackgroundMode.PaperLight;
    public bool IsLatexBgTransparent => InspectorLatexBackgroundMode == LatexBackgroundMode.Transparent;

    public bool IsEmbeddedModeTextActive => !IsInspectorEmbeddedLatexMode;
    public bool IsEmbeddedModeFormulaActive => IsInspectorEmbeddedLatexMode;

    public bool IsInspectorStandaloneLatexVisible =>
        IsInspectorTabPreview &&
        !IsInspectorDiffActive &&
        CurrentSettingsSnapshot.EnableLatexPreview &&
        SelectedEntry is { IsLatex: true };

    public bool IsInspectorEmbeddedLatexToggleVisible =>
        IsInspectorTabPreview &&
        !IsInspectorDiffActive &&
        CurrentSettingsSnapshot.EnableLatexPreview &&
        SelectedEntry is { IsText: true, IsLatex: false } &&
        InspectorLatexSegments.Any(s => s.IsFormula);

    public bool IsInspectorMixedLatexVisible =>
        IsInspectorEmbeddedLatexToggleVisible && IsInspectorEmbeddedLatexMode;

    public bool IsInspectorLatexToolbarVisible =>
        IsInspectorStandaloneLatexVisible || IsInspectorMixedLatexVisible;

    public string InspectorEmbeddedLatexPillLabel
    {
        get
        {
            var count = InspectorLatexSegments.Count(s => s.IsFormula);
            return Loc.F(LKeys.MainLatex_EmbeddedPill, count);
        }
    }

    public bool IsQuickPreviewLatex =>
        IsSelectedEntryText &&
        CurrentSettingsSnapshot.EnableLatexPreview &&
        SelectedEntry is { IsLatex: true };

    public bool IsQuickPreviewStandardText =>
        IsSelectedEntryText && !IsQuickPreviewLatex && !IsQuickPreviewUrl;

    // Placeholder overridden in Phase 4 partial; defaults to false until URL Preview UI lands
    public bool IsInspectorUrlPreviewVisible => IsInspectorUrlPreviewEnabledCore();
    public bool IsQuickPreviewUrl => IsQuickPreviewUrlEnabledCore();

    public bool IsInspectorStandardCodeVisible =>
        !IsInspectorTabFormats &&
        !IsInspectorStandaloneLatexVisible &&
        !IsInspectorMixedLatexVisible &&
        !IsInspectorUrlPreviewVisible;

    public string InspectorStandaloneLatexRawText => IsInspectorStandaloneLatexVisible ? SelectedFullText : string.Empty;

    public string QuickPreviewLatexExpression => SelectedEntry?.PrimaryLatexExpression ?? string.Empty;
    public bool QuickPreviewLatexIsDisplay => SelectedEntry?.IsPrimaryLatexDisplayMode ?? true;

    private partial bool IsInspectorUrlPreviewEnabledCore();
    private partial bool IsQuickPreviewUrlEnabledCore();

    private void SyncLatexInspectorForEntry(ClipboardEntryViewModel? entry)
    {
        InspectorLatexSegments.Clear();
        InspectorLatexZoom = 1.0;
        IsInspectorEmbeddedLatexMode = false;
        _lastLatexGuardReason = null;
        InspectorLatexGuardNotice = string.Empty;

        if (entry is null || !entry.IsText)
        {
            InspectorLatexExpression = string.Empty;
            InspectorLatexIsDisplayMode = true;
            NotifyLatexInspectorChanged();
            return;
        }

        var detection = LatexFormulaDetector.Analyze(
            entry.FullText,
            autoDetectBareLatex: CurrentSettingsSnapshot.AutoDetectBareLatex);

        if (detection.HasSafetyGuardWarning)
        {
            _lastLatexGuardReason = detection.GuardReason;
            InspectorLatexGuardNotice = FormatLatexGuardNotice(detection.GuardReason);
        }

        if (entry.IsLatex)
        {
            var first = detection.Segments.FirstOrDefault(s => s.IsFormula);
            InspectorLatexExpression = first?.NormalizedFormula ?? LatexNormalizer.StripDelimiters(entry.FullText);
            InspectorLatexIsDisplayMode = first?.IsDisplayMode ?? true;
        }
        else if (detection.MatchKind == LatexMatchKind.EmbeddedInText)
        {
            foreach (var seg in detection.Segments)
            {
                InspectorLatexSegments.Add(new LatexSegmentItemViewModel(
                    seg.IsFormula,
                    seg.IsDisplayMode,
                    seg.RawText,
                    seg.NormalizedFormula));
            }

            var first = detection.Segments.FirstOrDefault(s => s.IsFormula);
            InspectorLatexExpression = first?.NormalizedFormula ?? string.Empty;
            InspectorLatexIsDisplayMode = first?.IsDisplayMode ?? false;
        }
        else
        {
            InspectorLatexExpression = string.Empty;
            InspectorLatexIsDisplayMode = true;
        }

        NotifyLatexInspectorChanged();
    }

    private static string FormatLatexGuardNotice(string? reason) => reason switch
    {
        "formula_too_long" => Loc.F(LKeys.MainLatex_GuardTooLong, LatexFormulaDetector.MaxSingleFormulaChars),
        "brace_depth_exceeded" => Loc.F(LKeys.MainLatex_GuardBraceDepth, LatexFormulaDetector.MaxBraceNestingDepth),
        "formula_count_limit" => Loc.F(LKeys.MainLatex_GuardFormulaLimit, LatexFormulaDetector.MaxEmbeddedFormulas),
        "length_limit" => Loc.F(LKeys.MainLatex_GuardLengthLimit, LatexFormulaDetector.MaxLatexScanChars),
        _ => string.Empty
    };

    private void RefreshLatexLocalization()
    {
        if (!string.IsNullOrEmpty(_lastLatexGuardReason))
        {
            InspectorLatexGuardNotice = FormatLatexGuardNotice(_lastLatexGuardReason);
        }

        NotifyLatexInspectorChanged();
    }

    private void NotifyLatexInspectorChanged()
    {
        OnPropertyChanged(nameof(HasInspectorLatexGuardNotice));
        OnPropertyChanged(nameof(InspectorLatexFontSize));
        OnPropertyChanged(nameof(InspectorLatexSubHeader));
        OnPropertyChanged(nameof(IsInspectorStandaloneLatexVisible));
        OnPropertyChanged(nameof(InspectorStandaloneLatexRawText));
        OnPropertyChanged(nameof(IsInspectorEmbeddedLatexToggleVisible));
        OnPropertyChanged(nameof(IsInspectorMixedLatexVisible));
        OnPropertyChanged(nameof(IsInspectorLatexToolbarVisible));
        OnPropertyChanged(nameof(IsInspectorStandardCodeVisible));
        OnPropertyChanged(nameof(InspectorEmbeddedLatexPillLabel));
        OnPropertyChanged(nameof(IsQuickPreviewLatex));
        OnPropertyChanged(nameof(IsQuickPreviewUrl));
        OnPropertyChanged(nameof(IsQuickPreviewStandardText));
        OnPropertyChanged(nameof(QuickPreviewLatexExpression));
        OnPropertyChanged(nameof(QuickPreviewLatexIsDisplay));
        OnPropertyChanged(nameof(ShowInspectorLineGutter));
    }

    [RelayCommand]
    private void ZoomInLatex()
    {
        InspectorLatexZoom = Math.Clamp(Math.Round(InspectorLatexZoom + 0.25, 2), 0.5, 3.0);
    }

    [RelayCommand]
    private void ZoomOutLatex()
    {
        InspectorLatexZoom = Math.Clamp(Math.Round(InspectorLatexZoom - 0.25, 2), 0.5, 3.0);
    }

    [RelayCommand]
    private void ResetLatexZoom()
    {
        InspectorLatexZoom = 1.0;
    }

    [RelayCommand]
    private void SetLatexBackgroundMode(string mode)
    {
        InspectorLatexBackgroundMode = mode?.ToLowerInvariant() switch
        {
            "light" => LatexBackgroundMode.PaperLight,
            "dark" => LatexBackgroundMode.PaperDark,
            "transparent" => LatexBackgroundMode.Transparent,
            _ => LatexBackgroundMode.ThemeSurface
        };
    }

    [RelayCommand]
    private void SetEmbeddedLatexMode(string mode)
    {
        IsInspectorEmbeddedLatexMode = string.Equals(mode, "formula", StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    private void OpenLatexInWorkbench()
    {
        OpenWorkbenchWindowRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task CopySelectedLatexAsPngAsync(ClipboardEntryViewModel? entry = null)
    {
        var target = entry ?? SelectedEntry;
        if (target is null || !target.IsText) return;

        var expression = target.IsLatex
            ? target.PrimaryLatexExpression
            : (target.HasEmbeddedLatex ? target.PrimaryLatexExpression : LatexNormalizer.StripDelimiters(target.FullText));

        if (string.IsNullOrWhiteSpace(expression))
        {
            ShowTransientStatus(Loc.T(LKeys.MainLatex_NoExportableFormula));
            return;
        }

        await CopyLatexExpressionAsPngCoreAsync(expression, target.IsPrimaryLatexDisplayMode);
    }

    [RelayCommand]
    private async Task CopyLatexSegmentPngAsync(LatexSegmentItemViewModel? seg)
    {
        if (seg is null || !seg.IsFormula) return;
        await CopyLatexExpressionAsPngCoreAsync(seg.NormalizedFormula, seg.IsDisplayMode);
    }

    [RelayCommand]
    private async Task CopyLatexSegmentSourceAsync(LatexSegmentItemViewModel? seg)
    {
        if (seg is null) return;
        await _historyService.CopyTransientTextAsync(seg.RawText);
        ShowTransientStatus(Loc.T(LKeys.MainLatex_CopiedSegmentSource));
    }

    [RelayCommand]
    private void SaveSelectedLatexAsPng()
    {
        if (SelectedEntry is null || !SelectedEntry.IsText) return;
        var expression = SelectedEntry.IsLatex
            ? InspectorLatexExpression
            : SelectedEntry.PrimaryLatexExpression;
        if (string.IsNullOrWhiteSpace(expression))
        {
            ShowTransientStatus(Loc.T(LKeys.MainLatex_NoExportableFormula));
            return;
        }

        var options = BuildLatexExportOptions(InspectorLatexIsDisplayMode);
        SaveLatexPngRequested?.Invoke(this, new SaveLatexPngRequestEventArgs(expression, options));
    }

    public async Task<LatexRenderResult> RenderLatexForExportAsync(string expression, LatexRenderOptions options, CancellationToken ct = default)
    {
        return await _latexRenderService.RenderToPngAsync(expression, options, ct).ConfigureAwait(false);
    }

    private async Task CopyLatexExpressionAsPngCoreAsync(string expression, bool isDisplayMode)
    {
        var options = BuildLatexExportOptions(isDisplayMode);
        var result = await _latexRenderService.RenderToPngAsync(expression, options).ConfigureAwait(false);
        if (!result.Succeeded || result.PngBytes is null || result.PngBytes.Length == 0)
        {
            var reason = result.ErrorKind.HasValue
                ? UserErrorMessageMapper.Default.MapLatexError(result.ErrorKind.Value, result.ErrorLimit)
                : UserErrorMessageMapper.Default.MapLatexErrorFromRaw(result.ErrorMessage, result.ErrorLimit);
            ShowTransientStatus(Loc.F(LKeys.MainLatex_RenderFailed, reason));
            return;
        }

        var copied = await _historyService.CopyTransientImageAsync(
            result.PngBytes,
            result.PixelWidth,
            result.PixelHeight).ConfigureAwait(false);

        if (copied)
        {
            AppLoggerHub.CreateLogger<MainWindowViewModel>().LatexPngCopiedToClipboard(
                result.PixelWidth,
                result.PixelHeight,
                result.PngBytes.Length,
                options.DpiScale);
            ShowTransientStatus(Loc.F(LKeys.MainLatex_CopiedHdPng, result.PixelWidth, result.PixelHeight));
        }
        else
        {
            ShowTransientStatus(Loc.T(LKeys.MainLatex_ClipboardRetry));
        }
    }

    private LatexRenderOptions BuildLatexExportOptions(bool isDisplayMode)
    {
        var settings = CurrentSettingsSnapshot;
        var isDark = Application.Current?.ActualThemeVariant == ThemeVariant.Dark;
        var bgMode = settings.LatexExportTransparentBackground
            ? LatexBackgroundMode.Transparent
            : InspectorLatexBackgroundMode;
        var fgHex = LatexFormulaView.ResolveForegroundHex(bgMode, isDark);
        var bgHex = LatexFormulaView.ResolveExportBackgroundHex(bgMode, isDark, settings.LatexExportTransparentBackground);

        return new LatexRenderOptions(
            FontSize: Math.Clamp(settings.LatexDefaultFontSize, 12, 36),
            DpiScale: Math.Clamp(settings.LatexExportDpiScale, 1, 4),
            ForegroundColorHex: fgHex,
            BackgroundColorHex: bgHex,
            IsDisplayMode: isDisplayMode,
            MaxWidthPixels: 3200,
            PaddingPixels: 20);
    }
}
