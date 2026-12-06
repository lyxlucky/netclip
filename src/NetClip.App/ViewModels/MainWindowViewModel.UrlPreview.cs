using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.App.ViewModels;

public sealed partial class EmbeddedUrlItemViewModel : ObservableObject
{
    public ParsedUrlDetails Details { get; }
    public string DisplayHost => Details.DisplayHost;
    public string OriginalUrl => Details.OriginalUrl;
    public string? KnownSiteBadge => Details.KnownSiteBadge;
    public bool HasKnownSiteBadge => !string.IsNullOrWhiteSpace(Details.KnownSiteBadge);

    [ObservableProperty] private string _previewTitle = string.Empty;
    [ObservableProperty] private string _previewStatusText = "点击「加载预览」按需抓取网页标题";
    [ObservableProperty] private bool _isLoaded;
    [ObservableProperty] private bool _isLoading;

    public bool HasPreviewTitle => !string.IsNullOrWhiteSpace(PreviewTitle);

    public EmbeddedUrlItemViewModel(ParsedUrlDetails details)
    {
        Details = details;
    }

    partial void OnPreviewTitleChanged(string value) => OnPropertyChanged(nameof(HasPreviewTitle));
}

/// <summary>
/// URL L1/L2 preview state machine, 250ms selection debounce + cancellation,
/// embedded prose URL detection, QuickPaste compact URL preview, and
/// Clean-URL / Markdown-link quick actions for MainWindowViewModel.
/// </summary>
public sealed partial class MainWindowViewModel
{
    private IUrlPreviewService _urlPreviewService = NullUrlPreviewService.Instance;
    private UrlPreviewCardViewModel? _inspectorUrlPreview;
    private CancellationTokenSource? _urlPreviewCts;
    private int _urlPreviewGeneration;

    internal int UrlPreviewDebounceMs { get; set; } = 250;

    public UrlPreviewCardViewModel InspectorUrlPreview => _inspectorUrlPreview ??= CreateInspectorUrlPreviewVm();

    public ObservableCollection<EmbeddedUrlItemViewModel> InspectorEmbeddedUrls { get; } = new();

    public bool HasInspectorEmbeddedUrls =>
        IsInspectorStandardCodeVisible &&
        IsInspectorTabPreview &&
        !IsInspectorDiffActive &&
        InspectorEmbeddedUrls.Count > 0;

    public string EmbeddedUrlsHeaderLabel => $"检测到 {InspectorEmbeddedUrls.Count} 个网页链接（点击展开预览）";

    public string InspectorUrlSubHeader => SelectedEntry?.ParsedUrl is { } p
        ? $"text/uri-list · {(p.IsHttps ? "HTTPS 安全连接" : "HTTP 明文链接")} · {InspectorUrlPreview.CacheStatusBadge}"
        : "text/uri-list";

    // QuickPaste compact URL preview bindings
    public string QuickUrlTitle => !string.IsNullOrWhiteSpace(InspectorUrlPreview.DisplayTitle)
        ? InspectorUrlPreview.DisplayTitle
        : (SelectedEntry?.ParsedUrl?.DisplayHost ?? SelectedEntry?.SingleLineSummary ?? string.Empty);

    public string QuickUrlSubtitle
    {
        get
        {
            if (InspectorUrlPreview.IsLoading)
            {
                return $"{InspectorUrlPreview.HostDisplay} · 正在安全抓取预览...";
            }

            if (InspectorUrlPreview.IsBlockedByPolicy)
            {
                return $"{InspectorUrlPreview.HostDisplay} · {InspectorUrlPreview.BlockedHeadline}";
            }

            if (InspectorUrlPreview.IsNonHtmlResource)
            {
                return InspectorUrlPreview.NonHtmlSummary;
            }

            if (InspectorUrlPreview.IsSucceeded && InspectorUrlPreview.HasDescription)
            {
                return $"{InspectorUrlPreview.HostDisplay} · {InspectorUrlPreview.DisplayDescription}";
            }

            return SelectedEntry?.ParsedUrl is { } p
                ? $"{p.DisplayHost}{p.Path}"
                : string.Empty;
        }
    }

    public string QuickUrlHeaderBadge => SelectedEntry?.ParsedUrl is { } p
        ? $"{(p.IsHttps ? "HTTPS" : "HTTP")} · {InspectorUrlPreview.CacheStatusBadge}"
        : "URL";

    public Bitmap? QuickUrlThumbnail => InspectorUrlPreview.ThumbnailBitmap;
    public Bitmap? QuickUrlFavicon => InspectorUrlPreview.FaviconBitmap;
    public bool HasQuickUrlThumbnail => InspectorUrlPreview.HasThumbnail;
    public bool HasQuickUrlFavicon => !HasQuickUrlThumbnail && InspectorUrlPreview.HasFavicon;
    public bool ShowQuickUrlFallbackIcon => !HasQuickUrlThumbnail && !HasQuickUrlFavicon;

    private partial bool IsInspectorUrlPreviewEnabledCore() =>
        IsInspectorTabPreview &&
        !IsInspectorDiffActive &&
        SelectedEntry is { IsLink: true, ParsedUrl: not null };

    private partial bool IsQuickPreviewUrlEnabledCore() =>
        IsSelectedEntryText &&
        SelectedEntry is { IsLink: true, ParsedUrl: not null };

    private UrlPreviewCardViewModel CreateInspectorUrlPreviewVm()
    {
        var vm = new UrlPreviewCardViewModel(
            requestFetch: allowSensitive => _ = TriggerUrlPreviewFetchAsync(forceRefresh: false, allowSensitiveOverride: allowSensitive, debounceMs: 0),
            requestRefresh: () => _ = TriggerUrlPreviewFetchAsync(forceRefresh: true, allowSensitiveOverride: false, debounceMs: 0),
            requestCancel: CancelPendingUrlPreview,
            requestOpen: () => OpenSelectedUrl(SelectedEntry),
            requestCopyClean: () => _ = CopyCleanSelectedUrlAsync(SelectedEntry),
            requestCopyMarkdown: () => _ = CopySelectedUrlAsMarkdownAsync(SelectedEntry));

        vm.PropertyChanged += (_, _) => NotifyUrlPreviewComputedProperties();
        return vm;
    }

    private void SyncUrlPreviewForEntry(ClipboardEntryViewModel? entry)
    {
        CancelPendingUrlPreview();
        InspectorEmbeddedUrls.Clear();

        if (entry is null || !entry.IsText)
        {
            InspectorUrlPreview.Reset();
            NotifyUrlPreviewComputedProperties();
            return;
        }

        if (entry.IsLink && entry.ParsedUrl is { } parsed)
        {
            var settings = CurrentSettingsSnapshot;
            var fetchMode = settings.UrlPreviewFetchMode;
            InspectorUrlPreview.ApplyL1Details(parsed, fetchMode);

            if (fetchMode == UrlPreviewFetchMode.Disabled)
            {
                NotifyUrlPreviewComputedProperties();
                return;
            }

            // [TAB3-P1-2] Always evaluate privacy / ignored-domain / SSRF policy BEFORE checking L1 memory cache
            // so newly added privacy rules or ignored domains take effect immediately without exposing stale cache.
            var staticPolicy = UrlPrivacyGuard.Evaluate(parsed, settings, allowSensitiveOverride: false);
            if (!staticPolicy.Allowed)
            {
                var now = _timeProvider.GetUtcNow();
                InspectorUrlPreview.ApplyRecord(
                    new UrlPreviewRecord
                    {
                        UrlHash = parsed.UrlHash,
                        CanonicalUrl = parsed.CleanUrl,
                        Host = parsed.Host,
                        Status = UrlPreviewStatus.BlockedByPolicy,
                        ErrorCode = staticPolicy.BlockedReason,
                        FetchedAtUtc = now,
                        ExpiresAtUtc = now,
                        LastAccessedAtUtc = now
                    },
                    _urlPreviewService.ResolveAssetFullPath,
                    now,
                    settings.UrlPreviewLoadImages);
                NotifyUrlPreviewComputedProperties();
                return;
            }

            // Check L1 memory cache immediately for zero-latency display
            var memHit = _urlPreviewService.TryGetMemoryCached(parsed.OriginalUrl);
            if (memHit is not null)
            {
                InspectorUrlPreview.ApplyRecord(
                    memHit,
                    _urlPreviewService.ResolveAssetFullPath,
                    _timeProvider.GetUtcNow(),
                    settings.UrlPreviewLoadImages);
                NotifyUrlPreviewComputedProperties();
                return;
            }

            if (fetchMode == UrlPreviewFetchMode.OnSelect)
            {
                _ = TriggerUrlPreviewFetchAsync(forceRefresh: false, allowSensitiveOverride: false, debounceMs: UrlPreviewDebounceMs);
            }
        }
        else
        {
            InspectorUrlPreview.Reset();
            if (entry.HasExtractedUrls)
            {
                foreach (var url in entry.ExtractedUrls)
                {
                    InspectorEmbeddedUrls.Add(new EmbeddedUrlItemViewModel(url));
                }
            }
        }

        NotifyUrlPreviewComputedProperties();
    }

    private async Task TriggerUrlPreviewFetchAsync(bool forceRefresh, bool allowSensitiveOverride, int debounceMs)
    {
        var entry = SelectedEntry;
        var parsed = entry?.ParsedUrl;
        if (entry is null || parsed is null)
        {
            return;
        }

        CancelPendingUrlPreview();
        var cts = new CancellationTokenSource();
        _urlPreviewCts = cts;
        var generation = Interlocked.Increment(ref _urlPreviewGeneration);
        var urlToFetch = parsed.OriginalUrl;

        try
        {
            if (debounceMs > 0)
            {
                await Task.Delay(debounceMs, cts.Token).ConfigureAwait(false);
            }

            if (cts.IsCancellationRequested || generation != Volatile.Read(ref _urlPreviewGeneration))
            {
                return;
            }

            _uiPost(() =>
            {
                if (_disposed || generation != Volatile.Read(ref _urlPreviewGeneration)) return;
                InspectorUrlPreview.SetLoading();
            });

            var record = forceRefresh
                ? await _urlPreviewService.RefreshPreviewAsync(urlToFetch, allowSensitiveOverride, cts.Token).ConfigureAwait(false)
                : await _urlPreviewService.GetPreviewAsync(urlToFetch, allowSensitiveOverride, cts.Token).ConfigureAwait(false);

            if (cts.IsCancellationRequested || generation != Volatile.Read(ref _urlPreviewGeneration))
            {
                return;
            }

            var loadImages = CurrentSettingsSnapshot.UrlPreviewLoadImages;
            var now = _timeProvider.GetUtcNow();
            _uiPost(() =>
            {
                if (_disposed || generation != Volatile.Read(ref _urlPreviewGeneration) || !ReferenceEquals(SelectedEntry, entry))
                {
                    return;
                }

                InspectorUrlPreview.ApplyRecord(record, _urlPreviewService.ResolveAssetFullPath, now, loadImages);
                NotifyUrlPreviewComputedProperties();
            });
        }
        catch (OperationCanceledException)
        {
            _uiPost(() =>
            {
                if (_disposed || !ReferenceEquals(SelectedEntry, entry)) return;
                if (InspectorUrlPreview.IsLoading && entry.ParsedUrl is { } p)
                {
                    InspectorUrlPreview.ApplyL1Details(p, CurrentSettingsSnapshot.UrlPreviewFetchMode);
                }
            });
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<MainWindowViewModel>().ViewModelOperationFailed(ex, nameof(MainWindowViewModel), "FetchUrlPreview");
        }
    }

    private void CancelPendingUrlPreview()
    {
        Interlocked.Increment(ref _urlPreviewGeneration);
        try
        {
            _urlPreviewCts?.Cancel();
            _urlPreviewCts?.Dispose();
        }
        catch
        {
        }
        finally
        {
            _urlPreviewCts = null;
        }
    }

    private void NotifyUrlPreviewComputedProperties()
    {
        OnPropertyChanged(nameof(IsInspectorUrlPreviewVisible));
        OnPropertyChanged(nameof(IsInspectorStandardCodeVisible));
        OnPropertyChanged(nameof(HasInspectorEmbeddedUrls));
        OnPropertyChanged(nameof(EmbeddedUrlsHeaderLabel));
        OnPropertyChanged(nameof(InspectorUrlSubHeader));
        OnPropertyChanged(nameof(IsQuickPreviewUrl));
        OnPropertyChanged(nameof(IsQuickPreviewStandardText));
        OnPropertyChanged(nameof(QuickUrlTitle));
        OnPropertyChanged(nameof(QuickUrlSubtitle));
        OnPropertyChanged(nameof(QuickUrlHeaderBadge));
        OnPropertyChanged(nameof(QuickUrlThumbnail));
        OnPropertyChanged(nameof(QuickUrlFavicon));
        OnPropertyChanged(nameof(HasQuickUrlThumbnail));
        OnPropertyChanged(nameof(HasQuickUrlFavicon));
        OnPropertyChanged(nameof(ShowQuickUrlFallbackIcon));
    }

    [RelayCommand]
    private async Task RefreshSelectedUrlPreviewAsync()
    {
        if (SelectedEntry?.ParsedUrl is null) return;
        if (CurrentSettingsSnapshot.UrlPreviewFetchMode == UrlPreviewFetchMode.Disabled)
        {
            ShowTransientStatus("URL 预览已在设置中禁用（离线模式）");
            return;
        }

        await TriggerUrlPreviewFetchAsync(forceRefresh: true, allowSensitiveOverride: false, debounceMs: 0);
    }

    [RelayCommand]
    private async Task CopyCleanSelectedUrlAsync(ClipboardEntryViewModel? entry = null)
    {
        var target = entry ?? SelectedEntry;
        var parsed = target?.ParsedUrl;
        if (parsed is null)
        {
            ShowTransientStatus("当前条目不是有效的 HTTP/HTTPS 链接");
            return;
        }

        await _historyService.CopyTransientTextAsync(parsed.CleanUrl);
        ShowTransientStatus(parsed.TrackingParamCount > 0
            ? $"已复制纯净链接（移除 {parsed.TrackingParamCount} 个追踪参数）"
            : "已复制规范化链接到剪贴板");
    }

    [RelayCommand]
    private async Task CopySelectedUrlAsMarkdownAsync(ClipboardEntryViewModel? entry = null)
    {
        var target = entry ?? SelectedEntry;
        var parsed = target?.ParsedUrl;
        if (parsed is null)
        {
            ShowTransientStatus("当前条目不是有效的 HTTP/HTTPS 链接");
            return;
        }

        var cached = _urlPreviewService.TryGetMemoryCached(parsed.OriginalUrl)
            ?? (ReferenceEquals(target, SelectedEntry) ? InspectorUrlPreview.CurrentRecord : null);
        var title = !string.IsNullOrWhiteSpace(cached?.Title)
            ? cached.Title!
            : parsed.DisplayHost;
        var escapedTitle = title.Replace("[", "\\[").Replace("]", "\\]");
        var markdown = $"[{escapedTitle}]({parsed.CleanUrl})";

        await _historyService.CopyTransientTextAsync(markdown);
        ShowTransientStatus("已复制为 Markdown 链接到剪贴板");
    }

    [RelayCommand]
    private void OpenUrlDirect(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (ShellFileHelper.OpenExternalUrl(url, out var error))
        {
            ShowTransientStatus("已在默认浏览器中打开链接");
        }
        else if (!string.IsNullOrWhiteSpace(error))
        {
            ShowTransientStatus(error);
        }
    }

    [RelayCommand]
    private async Task LoadEmbeddedUrlPreviewAsync(EmbeddedUrlItemViewModel? item)
    {
        if (item is null || item.IsLoading) return;
        if (CurrentSettingsSnapshot.UrlPreviewFetchMode == UrlPreviewFetchMode.Disabled)
        {
            item.PreviewStatusText = "当前处于离线模式，无法加载外部网页预览。";
            return;
        }

        item.IsLoading = true;
        item.PreviewStatusText = "正在安全抓取网页标题...";
        try
        {
            var record = await _urlPreviewService.GetPreviewAsync(item.OriginalUrl).ConfigureAwait(false);
            _uiPost(() =>
            {
                if (_disposed) return;
                item.IsLoading = false;
                item.IsLoaded = true;
                if (record.Status == UrlPreviewStatus.Succeeded)
                {
                    item.PreviewTitle = !string.IsNullOrWhiteSpace(record.Title) ? record.Title! : item.DisplayHost;
                    item.PreviewStatusText = !string.IsNullOrWhiteSpace(record.Description)
                        ? record.Description!
                        : $"{item.DisplayHost} · HTTP {record.HttpStatusCode ?? 200}";
                }
                else if (record.Status == UrlPreviewStatus.BlockedByPolicy)
                {
                    var (headline, _, _) = UrlPreviewCardViewModel.DescribePolicyBlock(record.ErrorCode, item.Details);
                    item.PreviewTitle = string.Empty;
                    item.PreviewStatusText = headline;
                }
                else if (record.Status == UrlPreviewStatus.NonHtmlResource)
                {
                    item.PreviewTitle = item.DisplayHost;
                    item.PreviewStatusText = $"非 HTML 资源 ({record.ContentType ?? "binary"})";
                }
                else
                {
                    item.PreviewTitle = string.Empty;
                    item.PreviewStatusText = UrlPreviewCardViewModel.DescribeFailure(record.ErrorCode, record.HttpStatusCode);
                }
            });
        }
        catch
        {
            _uiPost(() =>
            {
                item.IsLoading = false;
                item.PreviewStatusText = "预览加载失败。";
            });
        }
    }
}
