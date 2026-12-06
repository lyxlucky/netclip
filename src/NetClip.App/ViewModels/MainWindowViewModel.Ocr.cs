using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;

namespace NetClip.App.ViewModels;

/// <summary>
/// Manages debounced, cancellable auto-OCR for the Workbench image inspector,
/// one-click QuickPaste OCR copy, manual cache-bypass re-recognition, and active engine badges.
/// </summary>
public sealed partial class MainWindowViewModel
{
    private IOcrService _ocrService = PluggablePlaceholderOcrService.Instance;
    private CancellationTokenSource? _inspectorOcrCts;
    private int _inspectorOcrGeneration;

    internal int InspectorOcrDebounceMs { get; set; } = 250;

    [ObservableProperty] private bool _isImageOcrPanelActive = true;
    [ObservableProperty] private string _inspectorOcrText = "正在等待 OCR 识别结果...";
    [ObservableProperty] private bool _hasInspectorOcrText;
    [ObservableProperty] private string _inspectorOcrStatusBadge = string.Empty;
    [ObservableProperty] private bool _isInspectorOcrError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotInspectorOcrBusy))]
    private bool _isInspectorOcrBusy;

    public bool IsNotInspectorOcrBusy => !IsInspectorOcrBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotQuickOcrBusy))]
    private bool _isQuickOcrBusy;

    public bool IsNotQuickOcrBusy => !IsQuickOcrBusy;

    public string InspectorOcrProviderBadge => OcrProviderMetadata.GetShortName(CurrentSettingsSnapshot);

    public string QuickOcrButtonTooltip =>
        $"使用当前引擎（{OcrProviderMetadata.GetDisplayName(CurrentSettingsSnapshot)}）提取并复制图片文字";

    private void NotifyOcrPropertiesChanged()
    {
        OnPropertyChanged(nameof(InspectorOcrProviderBadge));
        OnPropertyChanged(nameof(QuickOcrButtonTooltip));
    }

    private void CancelPendingInspectorOcr()
    {
        Interlocked.Increment(ref _inspectorOcrGeneration);
        var old = Interlocked.Exchange(ref _inspectorOcrCts, null);
        if (old is not null)
        {
            try { old.Cancel(); } catch { }
            old.Dispose();
        }

        IsInspectorOcrBusy = false;
    }

    private Task TriggerInspectorOcrAsync(ClipboardEntryViewModel entry, bool bypassCache, int debounceMs)
    {
        CancelPendingInspectorOcr();
        NotifyOcrPropertiesChanged();

        if (string.IsNullOrWhiteSpace(entry.FullImagePath) || !File.Exists(entry.FullImagePath))
        {
            InspectorOcrText = "未找到本地截图文件。";
            InspectorOcrStatusBadge = "无位图文件";
            HasInspectorOcrText = false;
            IsInspectorOcrError = true;
            IsInspectorOcrBusy = false;
            return Task.CompletedTask;
        }

        var cts = new CancellationTokenSource();
        _inspectorOcrCts = cts;
        var generation = Interlocked.Increment(ref _inspectorOcrGeneration);
        var providerDisplay = OcrProviderMetadata.GetDisplayName(CurrentSettingsSnapshot);
        var imagePath = entry.FullImagePath;
        var cacheKey = entry.Model.ContentHash;

        IsInspectorOcrBusy = true;
        IsInspectorOcrError = false;
        HasInspectorOcrText = false;
        InspectorOcrStatusBadge = "识别中...";
        InspectorOcrText = $"正在调用 {providerDisplay} 识别文字...";

        return ExecuteInspectorOcrCoreAsync(entry, imagePath, cacheKey, bypassCache, debounceMs, generation, cts.Token);
    }

    private async Task ExecuteInspectorOcrCoreAsync(
        ClipboardEntryViewModel entry,
        string imagePath,
        string cacheKey,
        bool bypassCache,
        int debounceMs,
        int generation,
        CancellationToken ct)
    {
        try
        {
            if (debounceMs > 0)
            {
                await Task.Delay(debounceMs, ct).ConfigureAwait(false);
            }

            if (ct.IsCancellationRequested || generation != Volatile.Read(ref _inspectorOcrGeneration))
            {
                return;
            }

            var bytes = await File.ReadAllBytesAsync(imagePath, ct).ConfigureAwait(false);
            var res = _ocrService is IOcrManagerService mgr
                ? await mgr.RecognizeAsync(bytes, imageCacheKey: cacheKey, bypassCache: bypassCache, ct).ConfigureAwait(false)
                : await _ocrService.RecognizeAsync(bytes, ct).ConfigureAwait(false);

            if (ct.IsCancellationRequested || generation != Volatile.Read(ref _inspectorOcrGeneration))
            {
                return;
            }

            _uiPost(() =>
            {
                if (_disposed ||
                    generation != Volatile.Read(ref _inspectorOcrGeneration) ||
                    !ReferenceEquals(SelectedEntry, entry))
                {
                    return;
                }

                IsInspectorOcrBusy = false;
                if (res.IsConfigured && res.Succeeded)
                {
                    var hasText = !string.IsNullOrWhiteSpace(res.ExtractedText);
                    HasInspectorOcrText = hasText;
                    InspectorOcrText = hasText
                        ? res.ExtractedText
                        : (res.NoticeMessage ?? "未在图片中检测到可识别文字。");
                    InspectorOcrStatusBadge = hasText
                        ? (res.FromCache ? $"已识别 {res.LineCount} 行 · 缓存" : $"已识别 {res.LineCount} 行")
                        : "未检测到文字";
                    IsInspectorOcrError = false;
                }
                else
                {
                    HasInspectorOcrText = false;
                    InspectorOcrText = res.NoticeMessage ?? "OCR 识别失败，请检查引擎凭证配置与网络状态。";
                    InspectorOcrStatusBadge = !res.IsConfigured
                        ? "未配置凭证"
                        : (string.IsNullOrWhiteSpace(res.ErrorCode) ? "识别失败" : $"失败 · {res.ErrorCode}");
                    IsInspectorOcrError = true;
                }

                NotifyOcrPropertiesChanged();
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<MainWindowViewModel>().ViewModelOperationFailed(ex, nameof(MainWindowViewModel), "RunInspectorOcr");
            _uiPost(() =>
            {
                if (_disposed ||
                    generation != Volatile.Read(ref _inspectorOcrGeneration) ||
                    !ReferenceEquals(SelectedEntry, entry))
                {
                    return;
                }

                IsInspectorOcrBusy = false;
                HasInspectorOcrText = false;
                IsInspectorOcrError = true;
                InspectorOcrStatusBadge = "识别异常";
                InspectorOcrText = $"OCR 识别异常：{ex.Message}";
            });
        }
    }

    [RelayCommand]
    private void ToggleImageOcrPanel() => IsImageOcrPanelActive = !IsImageOcrPanelActive;

    [RelayCommand]
    private void ReRunInspectorOcr()
    {
        if (SelectedEntry is not { IsImage: true } entry)
        {
            return;
        }

        IsImageOcrPanelActive = true;
        _ = TriggerInspectorOcrAsync(entry, bypassCache: true, debounceMs: 0);
    }

    [RelayCommand]
    private async Task QuickCopyOcrFromSelectedImageAsync()
    {
        if (IsQuickOcrBusy)
        {
            return;
        }

        var entry = SelectedEntry;
        if (entry is not { IsImage: true } || string.IsNullOrWhiteSpace(entry.FullImagePath) || !File.Exists(entry.FullImagePath))
        {
            ShowTransientStatus("请先选择一张有效的截图条目");
            return;
        }

        var providerDisplay = OcrProviderMetadata.GetDisplayName(CurrentSettingsSnapshot);
        IsQuickOcrBusy = true;
        ShowTransientStatus($"正在调用 {providerDisplay} 识别...");
        try
        {
            var bytes = await File.ReadAllBytesAsync(entry.FullImagePath).ConfigureAwait(false);
            var res = _ocrService is IOcrManagerService mgr
                ? await mgr.RecognizeAsync(bytes, imageCacheKey: entry.Model.ContentHash, bypassCache: false).ConfigureAwait(false)
                : await _ocrService.RecognizeAsync(bytes).ConfigureAwait(false);

            if (res.IsConfigured && res.Succeeded && !string.IsNullOrWhiteSpace(res.ExtractedText))
            {
                await _historyService.CopyTransientTextAsync(res.ExtractedText).ConfigureAwait(false);
                _uiPost(() => ShowTransientStatus($"已通过 {res.ProviderName} 复制 {res.LineCount} 行识别文本"));
            }
            else
            {
                _uiPost(() => ShowTransientStatus(res.NoticeMessage ?? "未从当前截图中识别出文字"));
            }
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<MainWindowViewModel>().ViewModelOperationFailed(ex, nameof(MainWindowViewModel), "CopyOcrText");
            _uiPost(() => ShowTransientStatus($"OCR 识别失败：{ex.Message}"));
        }
        finally
        {
            _uiPost(() => IsQuickOcrBusy = false);
        }
    }

    [RelayCommand]
    private async Task CopyInspectorOcrTextAsync()
    {
        if (!HasInspectorOcrText || string.IsNullOrWhiteSpace(InspectorOcrText))
        {
            ShowTransientStatus("暂无可复制的 OCR 识别文本");
            return;
        }

        await _historyService.CopyTransientTextAsync(InspectorOcrText);
        ShowTransientStatus("已复制 OCR 识别文本");
    }
}
