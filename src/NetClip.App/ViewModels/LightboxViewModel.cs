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

    public event EventHandler? RequestClose;
    public event EventHandler<ClipboardEntryViewModel>? RequestPasteImage;
    public event EventHandler<ClipboardEntryViewModel>? RequestSaveAsPng;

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
    [ObservableProperty] private string _ocrStatusBadge = "可插拔 OCR 就绪";
    [ObservableProperty] private string _ocrExtractedText = string.Empty;
    [ObservableProperty] private bool _hasOcrText;
    [ObservableProperty] private string _statusMessage = string.Empty;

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

    public async Task RunOcrAsync()
    {
        if (string.IsNullOrWhiteSpace(Entry.FullImagePath) || !File.Exists(Entry.FullImagePath))
        {
            OcrStatusBadge = "无位图文件";
            OcrExtractedText = "未找到本地 PNG 缓存文件。";
            return;
        }

        var bytes = await File.ReadAllBytesAsync(Entry.FullImagePath);
        var result = await _ocrService.RecognizeAsync(bytes);
        if (result.IsConfigured && result.Succeeded)
        {
            OcrStatusBadge = $"已识别 {result.LineCount} 行";
            OcrExtractedText = result.ExtractedText;
            HasOcrText = !string.IsNullOrWhiteSpace(result.ExtractedText);
        }
        else
        {
            OcrStatusBadge = "未检测到 OCR 引擎";
            OcrExtractedText = result.NoticeMessage ?? "当前系统未启用离线 OCR 引擎（可在 Windows 语言设置中安装对应语言包）。";
            HasOcrText = false;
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
        if (_ownsPreviewBitmap)
        {
            PreviewBitmap?.Dispose();
        }

        PreviewBitmap = null;
    }
}
