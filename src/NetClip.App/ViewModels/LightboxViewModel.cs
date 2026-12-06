using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Localization;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;

namespace NetClip.App.ViewModels;

/// <summary>
/// ViewModel for QuickPasteLightboxWindow (Screen 22/23):
/// Full-size zoomable PNG preview + Pluggable OCR sidebar + Save As PNG + Immediate Paste.
/// </summary>
public sealed partial class LightboxViewModel : ObservableObject, IDisposable
{
    private readonly IOcrService _ocrService;
    private readonly IClipboardHistoryService _historyService;
    private readonly bool _ownsPreviewBitmap;
    private CancellationTokenSource? _ocrCts;

    public event EventHandler? RequestClose;
    public event EventHandler<ClipboardEntryViewModel>? RequestPasteImage;
    public event EventHandler<ClipboardEntryViewModel>? RequestSaveAsPng;
    public event EventHandler? RequestOpenOcrSettings;

    public ClipboardEntryViewModel Entry { get; }

    public string HeaderBadge => Entry.ImageDimensionsLabel is not null
        ? $"PNG · {Entry.ImageDimensionsLabel}"
        : "PNG";

    public string HeaderTitle => Loc.F(LKeys.Lightbox_HeaderTitle, Entry.SourceApp);
    public string PixelDimensionsText => Entry.ImageDimensionsLabel is not null
        ? $"{Entry.ImageDimensionsLabel} px"
        : Loc.T(LKeys.Lightbox_UnknownDimensions);
    public string BitmapSizeText => $"{Entry.SizeLabel} · 32-bit";

    [ObservableProperty] private Bitmap? _previewBitmap;
    [ObservableProperty] private double _zoomScale = 1.0;
    [ObservableProperty] private bool _isFitToWindow = true;
    [ObservableProperty] private string _ocrProviderBadge = Loc.T(LKeys.Settings_Ocr_WinTitle);
    [ObservableProperty] private string _ocrStatusBadge = Loc.T(LKeys.Lightbox_OcrReady);
    [ObservableProperty] private string _ocrExtractedText = string.Empty;
    [ObservableProperty] private bool _hasOcrText;
    [ObservableProperty] private bool _isOcrError;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotOcrBusy))]
    private bool _isOcrBusy;
    [ObservableProperty] private string _statusMessage = string.Empty;

    public bool IsNotOcrBusy => !IsOcrBusy;

    public string ZoomPercentLabel => $"{(int)Math.Round(ZoomScale * 100)}%";
    public double ScaledImageWidth => PreviewBitmap is null ? 0 : PreviewBitmap.PixelSize.Width * ZoomScale;
    public double ScaledImageHeight => PreviewBitmap is null ? 0 : PreviewBitmap.PixelSize.Height * ZoomScale;

    public LightboxViewModel(
        ClipboardEntryViewModel entry,
        IOcrService ocrService,
        IClipboardHistoryService historyService)
    {
        Entry = entry;
        _ocrService = ocrService;
        _historyService = historyService;
        OcrProviderBadge = ResolveProviderBadge();

        if (!string.IsNullOrWhiteSpace(entry.FullImagePath) && File.Exists(entry.FullImagePath))
        {
            try
            {
                using var fs = File.OpenRead(entry.FullImagePath);
                PreviewBitmap = new Bitmap(fs);
                _ownsPreviewBitmap = true;
            }
            catch (Exception ex)
            {
                AppLoggerHub.CreateLogger<LightboxViewModel>().ViewModelOperationFailed(ex, nameof(LightboxViewModel), "DecodeLightboxPreview");
                PreviewBitmap = entry.FullImage;
            }
        }
        else
        {
            PreviewBitmap = entry.FullImage;
        }

        Loc.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, AppLanguage e)
    {
        UiLoc.DispatchToUi(() =>
        {
            OnPropertyChanged(nameof(HeaderTitle));
            OnPropertyChanged(nameof(PixelDimensionsText));
            OcrProviderBadge = ResolveProviderBadge();
        });
    }

    public Task RunOcrAsync() => RunOcrCoreAsync(bypassCache: false);

    [RelayCommand]
    private Task ReRunOcrAsync() => RunOcrCoreAsync(bypassCache: true);

    [RelayCommand]
    private void OpenOcrSettings() => RequestOpenOcrSettings?.Invoke(this, EventArgs.Empty);

    private string ResolveProviderBadge()
    {
        if (_ocrService is IOcrManagerService mgr)
        {
            return mgr.ActiveProviderShortName;
        }

        return string.IsNullOrWhiteSpace(_ocrService.ProviderName)
            ? Loc.T(LKeys.Lightbox_DefaultProvider)
            : _ocrService.ProviderName;
    }

    private async Task RunOcrCoreAsync(bool bypassCache)
    {
        OcrProviderBadge = ResolveProviderBadge();
        if (string.IsNullOrWhiteSpace(Entry.FullImagePath) || !File.Exists(Entry.FullImagePath))
        {
            OcrStatusBadge = Loc.T(LKeys.Lightbox_NoBitmapBadge);
            OcrExtractedText = Loc.T(LKeys.Lightbox_NoBitmapDetail);
            HasOcrText = false;
            IsOcrError = true;
            return;
        }

        _ocrCts?.Cancel();
        _ocrCts?.Dispose();
        var cts = new CancellationTokenSource();
        _ocrCts = cts;

        IsOcrBusy = true;
        IsOcrError = false;
        HasOcrText = false;
        OcrStatusBadge = Loc.T(LKeys.Lightbox_RecognizingBadge);
        OcrExtractedText = Loc.F(LKeys.Lightbox_RecognizingDetail, OcrProviderBadge);

        try
        {
            var bytes = await File.ReadAllBytesAsync(Entry.FullImagePath, cts.Token);
            var result = _ocrService is IOcrManagerService mgr
                ? await mgr.RecognizeAsync(bytes, imageCacheKey: Entry.Model.ContentHash, bypassCache: bypassCache, cts.Token)
                : await _ocrService.RecognizeAsync(bytes, cts.Token);

            if (cts.IsCancellationRequested)
            {
                return;
            }

            OcrProviderBadge = ResolveProviderBadge();
            if (result.IsConfigured && result.Succeeded)
            {
                var hasText = !string.IsNullOrWhiteSpace(result.ExtractedText);
                OcrStatusBadge = hasText
                    ? (result.FromCache
                        ? Loc.F(LKeys.Lightbox_LinesCachedBadge, result.LineCount)
                        : Loc.F(LKeys.Lightbox_LinesBadge, result.LineCount))
                    : Loc.T(LKeys.Lightbox_NoTextBadge);
                OcrExtractedText = hasText
                    ? result.ExtractedText
                    : (result.NoticeMessage ?? Loc.T(LKeys.Lightbox_NoTextDetail));
                HasOcrText = hasText;
                IsOcrError = false;
            }
            else
            {
                OcrStatusBadge = !result.IsConfigured
                    ? Loc.T(LKeys.Lightbox_MissingCredsBadge)
                    : (string.IsNullOrWhiteSpace(result.ErrorCode)
                        ? Loc.T(LKeys.Lightbox_FailedBadge)
                        : Loc.F(LKeys.Lightbox_FailedWithCode, result.ErrorCode));
                OcrExtractedText = result.NoticeMessage ?? Loc.T(LKeys.Lightbox_FailedDefaultDetail);
                HasOcrText = false;
                IsOcrError = true;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            OcrStatusBadge = Loc.T(LKeys.Lightbox_ExceptionBadge);
            OcrExtractedText = Loc.F(LKeys.Lightbox_ExceptionDetail, ex.Message);
            HasOcrText = false;
            IsOcrError = true;
        }
        finally
        {
            if (ReferenceEquals(_ocrCts, cts))
            {
                IsOcrBusy = false;
            }
        }
    }

    partial void OnZoomScaleChanged(double value)
    {
        OnPropertyChanged(nameof(ZoomPercentLabel));
        OnPropertyChanged(nameof(ScaledImageWidth));
        OnPropertyChanged(nameof(ScaledImageHeight));
    }

    [RelayCommand]
    private void FitToWindow()
    {
        IsFitToWindow = true;
        ZoomScale = 1.0;
    }

    [RelayCommand]
    private void SetZoom100()
    {
        IsFitToWindow = false;
        ZoomScale = 1.0;
    }

    [RelayCommand]
    private void ZoomIn()
    {
        IsFitToWindow = false;
        ZoomScale = Math.Min(4.0, Math.Round(ZoomScale + 0.25, 2));
    }

    [RelayCommand]
    private void ZoomOut()
    {
        IsFitToWindow = false;
        ZoomScale = Math.Max(0.25, Math.Round(ZoomScale - 0.25, 2));
    }

    [RelayCommand]
    private async Task CopyOcrTextAsync()
    {
        if (!HasOcrText || string.IsNullOrWhiteSpace(OcrExtractedText))
        {
            StatusMessage = Loc.T(LKeys.Lightbox_NoOcrToCopy);
            return;
        }

        await _historyService.CopyTransientTextAsync(OcrExtractedText);
        StatusMessage = Loc.T(LKeys.Lightbox_CopiedOcr);
    }

    [RelayCommand]
    private async Task CopyOriginalImageAsync()
    {
        await _historyService.CopyToClipboardAsync(Entry.Model, countAsPaste: false);
        StatusMessage = Loc.T(LKeys.Lightbox_CopiedOriginalImage);
    }

    [RelayCommand]
    private void SaveAsPng() => RequestSaveAsPng?.Invoke(this, Entry);

    [RelayCommand]
    private void PasteImageNow()
    {
        RequestPasteImage?.Invoke(this, Entry);
        RequestClose?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Close() => RequestClose?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        Loc.LanguageChanged -= OnLanguageChanged;
        _ocrCts?.Cancel();
        _ocrCts?.Dispose();
        _ocrCts = null;

        if (_ownsPreviewBitmap)
        {
            PreviewBitmap?.Dispose();
        }

        PreviewBitmap = null;
    }
}
