using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Services;
using NetClip.Core.Abstractions;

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

    public string HeaderTitle => $"屏幕截图大图预览 ({Entry.SourceApp})";
    public string PixelDimensionsText => Entry.ImageDimensionsLabel is not null
        ? $"{Entry.ImageDimensionsLabel} px"
        : "未知尺寸";
    public string BitmapSizeText => $"{Entry.SizeLabel} · 32-bit";

    [ObservableProperty] private Bitmap? _previewBitmap;
    [ObservableProperty] private double _zoomScale = 1.0;
    [ObservableProperty] private bool _isFitToWindow = true;
    [ObservableProperty] private string _ocrProviderBadge = "Windows 离线 OCR";
    [ObservableProperty] private string _ocrStatusBadge = "OCR 就绪";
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

        return string.IsNullOrWhiteSpace(_ocrService.ProviderName) ? "OCR 引擎" : _ocrService.ProviderName;
    }

    private async Task RunOcrCoreAsync(bool bypassCache)
    {
        OcrProviderBadge = ResolveProviderBadge();
        if (string.IsNullOrWhiteSpace(Entry.FullImagePath) || !File.Exists(Entry.FullImagePath))
        {
            OcrStatusBadge = "无位图文件";
            OcrExtractedText = "未找到本地 PNG 缓存文件。";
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
        OcrStatusBadge = "识别中...";
        OcrExtractedText = $"正在调用 {OcrProviderBadge} 识别文字...";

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
                    ? (result.FromCache ? $"已识别 {result.LineCount} 行 · 缓存" : $"已识别 {result.LineCount} 行")
                    : "未检测到文字";
                OcrExtractedText = hasText
                    ? result.ExtractedText
                    : (result.NoticeMessage ?? "未在图片中检测到可识别文字。");
                HasOcrText = hasText;
                IsOcrError = false;
            }
            else
            {
                OcrStatusBadge = !result.IsConfigured
                    ? "未配置凭证"
                    : (string.IsNullOrWhiteSpace(result.ErrorCode) ? "识别失败" : $"失败 · {result.ErrorCode}");
                OcrExtractedText = result.NoticeMessage ?? "OCR 识别失败，请检查引擎配置与网络状态。";
                HasOcrText = false;
                IsOcrError = true;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            OcrStatusBadge = "识别异常";
            OcrExtractedText = $"OCR 识别异常：{ex.Message}";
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
            StatusMessage = "暂无可复制的 OCR 识别文本";
            return;
        }

        await _historyService.CopyTransientTextAsync(OcrExtractedText);
        StatusMessage = "已复制识别出的文本";
    }

    [RelayCommand]
    private async Task CopyOriginalImageAsync()
    {
        await _historyService.CopyToClipboardAsync(Entry.Model, countAsPaste: false);
        StatusMessage = "已复制原图到系统剪贴板";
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
