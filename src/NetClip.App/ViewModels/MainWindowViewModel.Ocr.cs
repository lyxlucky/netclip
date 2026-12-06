using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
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
    [ObservableProperty] private string _inspectorOcrText = Loc.T(LKeys.MainOcr_Waiting);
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
        Loc.F(LKeys.MainOcr_QuickBtnTip, OcrProviderMetadata.GetDisplayName(CurrentSettingsSnapshot));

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
            InspectorOcrText = Loc.T(LKeys.MainOcr_FileNotFound);
            InspectorOcrStatusBadge = Loc.T(LKeys.Lightbox_NoBitmapBadge);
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
        InspectorOcrStatusBadge = Loc.T(LKeys.Lightbox_RecognizingBadge);
        InspectorOcrText = Loc.F(LKeys.Lightbox_RecognizingDetail, providerDisplay);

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
                        : (res.NoticeMessage ?? Loc.T(LKeys.Lightbox_NoTextDetail));
                    InspectorOcrStatusBadge = hasText
                        ? (res.FromCache
                            ? Loc.F(LKeys.Lightbox_LinesCachedBadge, res.LineCount)
                            : Loc.F(LKeys.Lightbox_LinesBadge, res.LineCount))
                        : Loc.T(LKeys.Lightbox_NoTextBadge);
                    IsInspectorOcrError = false;
                }
                else
                {
                    HasInspectorOcrText = false;
                    InspectorOcrText = res.NoticeMessage ?? Loc.T(LKeys.Lightbox_FailedDefaultDetail);
                    InspectorOcrStatusBadge = !res.IsConfigured
                        ? Loc.T(LKeys.Lightbox_MissingCredsBadge)
                        : (string.IsNullOrWhiteSpace(res.ErrorCode)
                            ? Loc.T(LKeys.Lightbox_FailedBadge)
                            : Loc.F(LKeys.Lightbox_FailedWithCode, res.ErrorCode));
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
                InspectorOcrStatusBadge = Loc.T(LKeys.Lightbox_ExceptionBadge);
                InspectorOcrText = Loc.F(LKeys.Lightbox_ExceptionDetail, ex.Message);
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
            ShowTransientStatus(Loc.T(LKeys.MainOcr_SelectValidImage));
            return;
        }

        var providerDisplay = OcrProviderMetadata.GetDisplayName(CurrentSettingsSnapshot);
        IsQuickOcrBusy = true;
        ShowTransientStatus(Loc.F(LKeys.MainOcr_RunningQuick, providerDisplay));
        try
        {
            var bytes = await File.ReadAllBytesAsync(entry.FullImagePath).ConfigureAwait(false);
            var res = _ocrService is IOcrManagerService mgr
                ? await mgr.RecognizeAsync(bytes, imageCacheKey: entry.Model.ContentHash, bypassCache: false).ConfigureAwait(false)
                : await _ocrService.RecognizeAsync(bytes).ConfigureAwait(false);

            if (res.IsConfigured && res.Succeeded && !string.IsNullOrWhiteSpace(res.ExtractedText))
            {
                await _historyService.CopyTransientTextAsync(res.ExtractedText).ConfigureAwait(false);
                _uiPost(() => ShowTransientStatus(Loc.F(LKeys.MainOcr_QuickCopiedLines, res.ProviderName, res.LineCount)));
            }
            else
            {
                _uiPost(() => ShowTransientStatus(res.NoticeMessage ?? Loc.T(LKeys.MainOcr_QuickNoText)));
            }
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<MainWindowViewModel>().ViewModelOperationFailed(ex, nameof(MainWindowViewModel), "CopyOcrText");
            _uiPost(() => ShowTransientStatus(Loc.F(LKeys.MainOcr_QuickFailed, ex.Message)));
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
            ShowTransientStatus(Loc.T(LKeys.Lightbox_NoOcrToCopy));
            return;
        }

        await _historyService.CopyTransientTextAsync(InspectorOcrText);
        ShowTransientStatus(Loc.T(LKeys.MainOcr_CopiedInspector));
    }
}
