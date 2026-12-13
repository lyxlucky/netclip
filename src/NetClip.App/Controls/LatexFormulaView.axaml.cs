using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using NetClip.App.Localization;
using NetClip.App.Services.Latex;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.App.Controls;

/// <summary>
/// Reusable Avalonia control that renders LaTeX expressions off the UI thread via
/// <see cref="AsyncLatexRenderCache"/>, automatically adapts to Light/Dark themes,
/// supports zoom/pan, and degrades gracefully to highlighted TeX source on parse errors.
/// </summary>
public partial class LatexFormulaView : UserControl
{
    public static readonly StyledProperty<string?> LatexTextProperty =
        AvaloniaProperty.Register<LatexFormulaView, string?>(nameof(LatexText));

    public static readonly StyledProperty<bool> IsDisplayModeProperty =
        AvaloniaProperty.Register<LatexFormulaView, bool>(nameof(IsDisplayMode), defaultValue: true);

    public static readonly StyledProperty<double> FontSizePxProperty =
        AvaloniaProperty.Register<LatexFormulaView, double>(nameof(FontSizePx), defaultValue: 18.0);

    public static readonly StyledProperty<double> ZoomFactorProperty =
        AvaloniaProperty.Register<LatexFormulaView, double>(nameof(ZoomFactor), defaultValue: 1.0);

    public static readonly StyledProperty<LatexBackgroundMode> BackgroundModeProperty =
        AvaloniaProperty.Register<LatexFormulaView, LatexBackgroundMode>(nameof(BackgroundMode), defaultValue: LatexBackgroundMode.ThemeSurface);

    public static readonly StyledProperty<bool> CompactModeProperty =
        AvaloniaProperty.Register<LatexFormulaView, bool>(nameof(CompactMode), defaultValue: false);

    public static readonly StyledProperty<double> MaxFormulaHeightProperty =
        AvaloniaProperty.Register<LatexFormulaView, double>(nameof(MaxFormulaHeight), defaultValue: double.PositiveInfinity);

    public static readonly StyledProperty<int> DebounceMsProperty =
        AvaloniaProperty.Register<LatexFormulaView, int>(nameof(DebounceMs), defaultValue: 80);

    public static readonly StyledProperty<AsyncLatexRenderCache?> RenderCacheProperty =
        AvaloniaProperty.Register<LatexFormulaView, AsyncLatexRenderCache?>(nameof(RenderCache));

    private CancellationTokenSource? _renderCts;
    private int _renderGeneration;
    private bool _isAttached;
    private Point? _panOrigin;
    private Vector _panStartOffset;
    private string? _lastErrorRawMessage;
    private LatexErrorKind? _lastErrorKind;
    private int? _lastErrorLimit;

    public string? LatexText
    {
        get => GetValue(LatexTextProperty);
        set => SetValue(LatexTextProperty, value);
    }

    public bool IsDisplayMode
    {
        get => GetValue(IsDisplayModeProperty);
        set => SetValue(IsDisplayModeProperty, value);
    }

    public double FontSizePx
    {
        get => GetValue(FontSizePxProperty);
        set => SetValue(FontSizePxProperty, value);
    }

    public double ZoomFactor
    {
        get => GetValue(ZoomFactorProperty);
        set => SetValue(ZoomFactorProperty, value);
    }

    public LatexBackgroundMode BackgroundMode
    {
        get => GetValue(BackgroundModeProperty);
        set => SetValue(BackgroundModeProperty, value);
    }

    public bool CompactMode
    {
        get => GetValue(CompactModeProperty);
        set => SetValue(CompactModeProperty, value);
    }

    public double MaxFormulaHeight
    {
        get => GetValue(MaxFormulaHeightProperty);
        set => SetValue(MaxFormulaHeightProperty, value);
    }

    public int DebounceMs
    {
        get => GetValue(DebounceMsProperty);
        set => SetValue(DebounceMsProperty, value);
    }

    public AsyncLatexRenderCache? RenderCache
    {
        get => GetValue(RenderCacheProperty);
        set => SetValue(RenderCacheProperty, value);
    }

    static LatexFormulaView()
    {
        LatexTextProperty.Changed.AddClassHandler<LatexFormulaView>((c, _) => c.ScheduleRender(immediate: false));
        IsDisplayModeProperty.Changed.AddClassHandler<LatexFormulaView>((c, _) => c.ScheduleRender(immediate: true));
        FontSizePxProperty.Changed.AddClassHandler<LatexFormulaView>((c, _) => c.ScheduleRender(immediate: true));
        ZoomFactorProperty.Changed.AddClassHandler<LatexFormulaView>((c, _) => c.UpdateZoomDisplay());
        BackgroundModeProperty.Changed.AddClassHandler<LatexFormulaView>((c, _) => c.ScheduleRender(immediate: true));
        CompactModeProperty.Changed.AddClassHandler<LatexFormulaView>((c, _) => c.ApplyLayoutMode());
        MaxFormulaHeightProperty.Changed.AddClassHandler<LatexFormulaView>((c, _) => c.UpdateZoomDisplay());
        RenderCacheProperty.Changed.AddClassHandler<LatexFormulaView>((c, _) => c.ScheduleRender(immediate: true));
    }

    public LatexFormulaView()
    {
        InitializeComponent();
        ApplyLayoutMode();
        FormulaScrollViewer.PointerPressed += OnFormulaPointerPressed;
        FormulaScrollViewer.PointerMoved += OnFormulaPointerMoved;
        FormulaScrollViewer.PointerReleased += OnFormulaPointerReleased;
        FormulaScrollViewer.PointerWheelChanged += OnFormulaPointerWheelChanged;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;
        ActualThemeVariantChanged += OnThemeVariantChanged;
        Loc.LanguageChanged += OnLanguageChanged;
        ApplyLayoutMode();
        ScheduleRender(immediate: true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _isAttached = false;
        ActualThemeVariantChanged -= OnThemeVariantChanged;
        Loc.LanguageChanged -= OnLanguageChanged;
        CancelPendingRender();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnLanguageChanged(object? sender, AppLanguage _)
    {
        if (!_isAttached || !ErrorBanner.IsVisible) return;
        UiLoc.DispatchToUi(() =>
        {
            ErrorMessageText.Text = FormatFallbackErrorMessage(_lastErrorKind, _lastErrorRawMessage, _lastErrorLimit);
        });
    }

    private static string FormatFallbackErrorMessage(LatexErrorKind? errorKind, string? rawError, int? limit) =>
        errorKind.HasValue
            ? UserErrorMessageMapper.Default.MapLatexError(errorKind.Value, limit)
            : UserErrorMessageMapper.Default.MapLatexErrorFromRaw(rawError, limit);

    private void OnThemeVariantChanged(object? sender, EventArgs e)
    {
        if (_isAttached)
        {
            ScheduleRender(immediate: true);
        }
    }

    private void ApplyLayoutMode()
    {
        if (CompactMode)
        {
            FormulaSurfaceBorder.IsVisible = false;
            CompactHost.IsVisible = true;
        }
        else
        {
            FormulaSurfaceBorder.IsVisible = true;
            CompactHost.IsVisible = false;
        }

        UpdateSurfaceBackdrop();
        UpdateZoomDisplay();
    }

    private void UpdateSurfaceBackdrop()
    {
        if (CompactMode)
        {
            FormulaSurfaceBorder.Background = Brushes.Transparent;
            return;
        }

        switch (BackgroundMode)
        {
            case LatexBackgroundMode.PaperLight:
                FormulaSurfaceBorder.Background = new SolidColorBrush(Color.Parse("#FFFFFF"));
                break;
            case LatexBackgroundMode.PaperDark:
                FormulaSurfaceBorder.Background = new SolidColorBrush(Color.Parse("#191C1D"));
                break;
            case LatexBackgroundMode.Transparent:
                if (this.TryFindResource("CheckerboardBrush", ActualThemeVariant, out var cb) && cb is IBrush cbBrush)
                {
                    FormulaSurfaceBorder.Background = cbBrush;
                }
                else
                {
                    FormulaSurfaceBorder.Background = Brushes.Transparent;
                }
                break;
            default:
                FormulaSurfaceBorder.Background = Brushes.Transparent;
                break;
        }
    }

    private void UpdateZoomDisplay()
    {
        var bmp = FormulaImage.Source as Bitmap ?? CompactFormulaImage.Source as Bitmap;
        if (bmp is null)
        {
            return;
        }

        const double renderDpi = 2.0;
        var baseW = bmp.PixelSize.Width / renderDpi;
        var baseH = bmp.PixelSize.Height / renderDpi;

        if (CompactMode)
        {
            var maxH = double.IsFinite(MaxFormulaHeight) && MaxFormulaHeight > 0 ? MaxFormulaHeight : 58.0;
            CompactFormulaImage.MaxHeight = maxH;
            CompactFormulaImage.Width = double.NaN;
            CompactFormulaImage.Height = double.NaN;
            return;
        }

        var zoom = Math.Clamp(ZoomFactor, 0.5, 3.0);
        FormulaImage.Width = Math.Max(1, baseW * zoom);
        FormulaImage.Height = Math.Max(1, baseH * zoom);
        if (double.IsFinite(MaxFormulaHeight) && MaxFormulaHeight > 0)
        {
            FormulaImage.MaxHeight = MaxFormulaHeight;
        }
        else
        {
            FormulaImage.MaxHeight = double.PositiveInfinity;
        }
    }

    private void CancelPendingRender()
    {
        try
        {
            _renderCts?.Cancel();
            _renderCts?.Dispose();
        }
        catch
        {
        }
        finally
        {
            _renderCts = null;
        }
    }

    private void ScheduleRender(bool immediate)
    {
        if (!_isAttached)
        {
            return;
        }

        CancelPendingRender();
        UpdateSurfaceBackdrop();

        var text = LatexText;
        if (string.IsNullOrWhiteSpace(text))
        {
            ClearVisual();
            return;
        }

        var isDark = ActualThemeVariant == ThemeVariant.Dark;
        var fgHex = ResolveForegroundHex(BackgroundMode, isDark);
        var options = new LatexRenderOptions(
            FontSize: (float)Math.Clamp(FontSizePx, 10.0, 48.0),
            DpiScale: 2f,
            ForegroundColorHex: fgHex,
            BackgroundColorHex: null, // Background rendered by Avalonia border for crisp theme switching
            IsDisplayMode: IsDisplayMode,
            MaxWidthPixels: CompactMode ? 1200 : 2400,
            PaddingPixels: CompactMode ? 6 : 16);

        var cache = RenderCache ?? AsyncLatexRenderCache.Shared;
        var cached = cache.TryGetCached(text, options);
        if (cached is not null)
        {
            ApplyResult(text, cached);
            return;
        }

        var cts = new CancellationTokenSource();
        _renderCts = cts;
        var generation = Interlocked.Increment(ref _renderGeneration);
        var delay = immediate ? 0 : Math.Clamp(DebounceMs, 0, 500);

        _ = RenderAsyncCore(cache, text, options, delay, generation, cts.Token);
    }

    private async Task RenderAsyncCore(
        AsyncLatexRenderCache cache,
        string text,
        LatexRenderOptions options,
        int delayMs,
        int generation,
        CancellationToken ct)
    {
        try
        {
            if (delayMs > 0)
            {
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
            }

            var entry = await cache.RenderAsync(text, options, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested || generation != Volatile.Read(ref _renderGeneration))
            {
                return;
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (!_isAttached || ct.IsCancellationRequested || generation != Volatile.Read(ref _renderGeneration))
                {
                    return;
                }

                ApplyResult(text, entry);
            });
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void ApplyResult(string rawText, LatexRenderCacheEntry entry)
    {
        if (entry.Succeeded && entry.Bitmap is not null)
        {
            ErrorBanner.IsVisible = false;
            FallbackSourceHost.IsVisible = false;

            if (CompactMode)
            {
                CompactFormulaImage.Source = entry.Bitmap;
                FormulaImage.Source = null;
                CompactHost.IsVisible = true;
                FormulaSurfaceBorder.IsVisible = false;
            }
            else
            {
                FormulaImage.Source = entry.Bitmap;
                CompactFormulaImage.Source = null;
                FormulaSurfaceBorder.IsVisible = true;
                CompactHost.IsVisible = false;
            }

            UpdateZoomDisplay();
            return;
        }

        // Smooth degradation on syntax / safety guard error
        FormulaImage.Source = null;
        CompactFormulaImage.Source = null;
        FormulaSurfaceBorder.IsVisible = false;
        CompactHost.IsVisible = false;

        _lastErrorRawMessage = entry.ErrorMessage;
        _lastErrorKind = entry.ErrorKind;
        _lastErrorLimit = entry.ErrorLimit;
        ErrorMessageText.Text = FormatFallbackErrorMessage(entry.ErrorKind, entry.ErrorMessage, entry.ErrorLimit);
        ErrorBanner.IsVisible = !CompactMode;
        FallbackSourceText.CodeText = rawText;
        FallbackSourceHost.IsVisible = true;
    }

    private void ClearVisual()
    {
        ErrorBanner.IsVisible = false;
        FallbackSourceHost.IsVisible = false;
        FormulaImage.Source = null;
        CompactFormulaImage.Source = null;
    }

    private void OnFormulaPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (CompactMode || !e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            return;
        }

        var step = e.Delta.Y > 0 ? 0.15 : -0.15;
        ZoomFactor = Math.Clamp(Math.Round(ZoomFactor + step, 2), 0.5, 3.0);
        e.Handled = true;
    }

    private void OnFormulaPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (CompactMode) return;
        if (e.GetCurrentPoint(FormulaScrollViewer).Properties.IsLeftButtonPressed)
        {
            _panOrigin = e.GetPosition(FormulaScrollViewer);
            _panStartOffset = FormulaScrollViewer.Offset;
            e.Pointer.Capture(FormulaScrollViewer);
        }
    }

    private void OnFormulaPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_panOrigin is not { } origin) return;
        var current = e.GetPosition(FormulaScrollViewer);
        var delta = current - origin;
        FormulaScrollViewer.Offset = new Vector(
            Math.Max(0, _panStartOffset.X - delta.X),
            Math.Max(0, _panStartOffset.Y - delta.Y));
    }

    private void OnFormulaPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_panOrigin.HasValue)
        {
            _panOrigin = null;
            e.Pointer.Capture(null);
        }
    }

    public static string ResolveForegroundHex(LatexBackgroundMode bgMode, bool isDarkTheme) => bgMode switch
    {
        LatexBackgroundMode.PaperLight => "#191C1D",
        LatexBackgroundMode.PaperDark => "#E1E3E4",
        _ => isDarkTheme ? "#E1E3E4" : "#191C1D"
    };

    public static string? ResolveExportBackgroundHex(LatexBackgroundMode bgMode, bool isDarkTheme, bool exportTransparent)
    {
        if (exportTransparent || bgMode == LatexBackgroundMode.Transparent)
        {
            return null;
        }

        return bgMode switch
        {
            LatexBackgroundMode.PaperLight => "#FFFFFF",
            LatexBackgroundMode.PaperDark => "#191C1D",
            _ => isDarkTheme ? "#191C1D" : "#FFFFFF"
        };
    }
}
