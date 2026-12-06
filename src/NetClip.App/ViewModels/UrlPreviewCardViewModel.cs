using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Converters;
using NetClip.App.Services;
using NetClip.Core.Models;

namespace NetClip.App.ViewModels;

public enum UrlPreviewUiState
{
    IdleManualWait = 0,
    Loading = 1,
    Succeeded = 2,
    NonHtmlResource = 3,
    BlockedByPolicy = 4,
    Failed = 5
}

public sealed partial class UrlQueryParamViewModel : ObservableObject
{
    public string Key { get; }
    public string RawValue { get; }
    public bool IsSensitive { get; }
    public bool IsTrackingParam { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayValue))]
    [NotifyPropertyChangedFor(nameof(RevealToggleLabel))]
    private bool _isRevealed;

    public string DisplayValue => IsSensitive && !IsRevealed ? "••••••••" : RawValue;
    public string RevealToggleLabel => IsRevealed ? "隐藏" : "显隐";

    public UrlQueryParamViewModel(UrlQueryParamItem item)
    {
        Key = item.Key;
        RawValue = item.Value;
        IsSensitive = item.IsSensitive;
        IsTrackingParam = item.IsTrackingParam;
    }

    [RelayCommand]
    private void ToggleReveal()
    {
        if (IsSensitive)
        {
            IsRevealed = !IsRevealed;
        }
    }
}

/// <summary>
/// Presentation ViewModel for the 6-state UrlPreviewCard control and always-available L1 offline URL breakdown.
/// </summary>
public sealed partial class UrlPreviewCardViewModel : ObservableObject
{
    private readonly Action<bool>? _requestFetch;
    private readonly Action? _requestRefresh;
    private readonly Action? _requestCancel;
    private readonly Action? _requestOpen;
    private readonly Action? _requestCopyClean;
    private readonly Action? _requestCopyMarkdown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsManualWait))]
    [NotifyPropertyChangedFor(nameof(IsLoading))]
    [NotifyPropertyChangedFor(nameof(IsSucceeded))]
    [NotifyPropertyChangedFor(nameof(IsNonHtmlResource))]
    [NotifyPropertyChangedFor(nameof(IsBlockedByPolicy))]
    [NotifyPropertyChangedFor(nameof(IsFailed))]
    [NotifyPropertyChangedFor(nameof(CanRefresh))]
    private UrlPreviewUiState _uiState = UrlPreviewUiState.IdleManualWait;

    [ObservableProperty] private string _originalUrl = string.Empty;
    [ObservableProperty] private string _cleanUrl = string.Empty;
    [ObservableProperty] private string _schemeDisplay = "HTTPS";
    [ObservableProperty] private bool _isHttps = true;
    [ObservableProperty] private string _hostDisplay = string.Empty;
    [ObservableProperty] private bool _hasIdnSpoofingRisk;
    [ObservableProperty] private string _nonDefaultPortDisplay = string.Empty;
    [ObservableProperty] private bool _hasNonDefaultPort;
    [ObservableProperty] private string _pathDisplay = "/";
    [ObservableProperty] private string _fragmentDisplay = string.Empty;
    [ObservableProperty] private bool _hasFragment;
    [ObservableProperty] private string _knownSiteBadge = string.Empty;
    [ObservableProperty] private bool _hasKnownSiteBadge;
    [ObservableProperty] private int _trackingParamCount;
    [ObservableProperty] private bool _hasTrackingParams;
    [ObservableProperty] private bool _hasSensitiveParams;
    [ObservableProperty] private bool _isPreviewDisabledMode;

    [ObservableProperty] private string _displayTitle = string.Empty;
    [ObservableProperty] private string _displayDescription = string.Empty;
    [ObservableProperty] private bool _hasDescription;
    [ObservableProperty] private string _displaySiteName = string.Empty;
    [ObservableProperty] private string _httpStatusBadge = string.Empty;
    [ObservableProperty] private bool _hasHttpStatusBadge;
    [ObservableProperty] private string _cacheStatusBadge = "L1 离线解析";
    [ObservableProperty] private string _nonHtmlSummary = string.Empty;
    [ObservableProperty] private string _nonHtmlContentTypeBadge = string.Empty;
    [ObservableProperty] private string _blockedHeadline = string.Empty;
    [ObservableProperty] private string _blockedDetail = string.Empty;
    [ObservableProperty] private bool _canManualOverrideSensitive;
    [ObservableProperty] private string _failedDetail = string.Empty;
    [ObservableProperty] private string _manualWaitHint = "当前为手动预览模式，尚未发起网络请求。";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasThumbnail))]
    private Bitmap? _thumbnailBitmap;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFavicon))]
    private Bitmap? _faviconBitmap;

    public ObservableCollection<UrlQueryParamViewModel> QueryParams { get; } = new();

    public bool HasQueryParams => QueryParams.Count > 0;
    public bool HasThumbnail => ThumbnailBitmap is not null;
    public bool HasFavicon => FaviconBitmap is not null;
    public string SecurityBadgeText => IsHttps ? "HTTPS 安全连接" : "HTTP 明文链接";
    public string TrackingSummaryText => TrackingParamCount > 0 ? $"已发现 {TrackingParamCount} 个追踪参数" : string.Empty;

    public bool IsManualWait => UiState == UrlPreviewUiState.IdleManualWait;
    public bool IsLoading => UiState == UrlPreviewUiState.Loading;
    public bool IsSucceeded => UiState == UrlPreviewUiState.Succeeded;
    public bool IsNonHtmlResource => UiState == UrlPreviewUiState.NonHtmlResource;
    public bool IsBlockedByPolicy => UiState == UrlPreviewUiState.BlockedByPolicy;
    public bool IsFailed => UiState == UrlPreviewUiState.Failed;
    public bool CanRefresh => !IsPreviewDisabledMode && !IsLoading;

    public ParsedUrlDetails? ParsedDetails { get; private set; }
    public UrlPreviewRecord? CurrentRecord { get; private set; }

    public UrlPreviewCardViewModel(
        Action<bool>? requestFetch = null,
        Action? requestRefresh = null,
        Action? requestCancel = null,
        Action? requestOpen = null,
        Action? requestCopyClean = null,
        Action? requestCopyMarkdown = null)
    {
        _requestFetch = requestFetch;
        _requestRefresh = requestRefresh;
        _requestCancel = requestCancel;
        _requestOpen = requestOpen;
        _requestCopyClean = requestCopyClean;
        _requestCopyMarkdown = requestCopyMarkdown;
    }

    public void Reset()
    {
        ParsedDetails = null;
        CurrentRecord = null;
        OriginalUrl = string.Empty;
        CleanUrl = string.Empty;
        HostDisplay = string.Empty;
        PathDisplay = "/";
        FragmentDisplay = string.Empty;
        HasFragment = false;
        KnownSiteBadge = string.Empty;
        HasKnownSiteBadge = false;
        TrackingParamCount = 0;
        HasTrackingParams = false;
        HasSensitiveParams = false;
        DisplayTitle = string.Empty;
        DisplayDescription = string.Empty;
        HasDescription = false;
        DisplaySiteName = string.Empty;
        HttpStatusBadge = string.Empty;
        HasHttpStatusBadge = false;
        CacheStatusBadge = "L1 离线解析";
        NonHtmlSummary = string.Empty;
        NonHtmlContentTypeBadge = string.Empty;
        BlockedHeadline = string.Empty;
        BlockedDetail = string.Empty;
        CanManualOverrideSensitive = false;
        FailedDetail = string.Empty;
        ThumbnailBitmap = null;
        FaviconBitmap = null;
        QueryParams.Clear();
        OnPropertyChanged(nameof(HasQueryParams));
        OnPropertyChanged(nameof(SecurityBadgeText));
        OnPropertyChanged(nameof(TrackingSummaryText));
        UiState = UrlPreviewUiState.IdleManualWait;
    }

    public void ApplyL1Details(ParsedUrlDetails details, UrlPreviewFetchMode fetchMode)
    {
        ParsedDetails = details;
        CurrentRecord = null;
        ThumbnailBitmap = null;
        FaviconBitmap = null;

        OriginalUrl = details.OriginalUrl;
        CleanUrl = details.CleanUrl;
        IsHttps = details.IsHttps;
        SchemeDisplay = details.IsHttps ? "HTTPS" : "HTTP";
        HostDisplay = details.DisplayHost;
        HasIdnSpoofingRisk = details.HasIdnSpoofingRisk;
        HasNonDefaultPort = details.NonDefaultPort.HasValue;
        NonDefaultPortDisplay = details.NonDefaultPort.HasValue ? $":{details.NonDefaultPort.Value}" : string.Empty;
        PathDisplay = details.Path;
        HasFragment = !string.IsNullOrEmpty(details.Fragment);
        FragmentDisplay = details.Fragment ?? string.Empty;
        KnownSiteBadge = details.KnownSiteBadge ?? string.Empty;
        HasKnownSiteBadge = !string.IsNullOrWhiteSpace(details.KnownSiteBadge);
        TrackingParamCount = details.TrackingParamCount;
        HasTrackingParams = details.TrackingParamCount > 0;
        HasSensitiveParams = details.HasSensitiveParams;
        IsPreviewDisabledMode = fetchMode == UrlPreviewFetchMode.Disabled;

        DisplaySiteName = details.DisplayHost;
        DisplayTitle = HasKnownSiteBadge ? $"{details.KnownSiteBadge} · {details.DisplayHost}" : details.DisplayHost;
        DisplayDescription = details.Path;
        HasDescription = !string.IsNullOrWhiteSpace(details.Path) && details.Path != "/";
        HttpStatusBadge = string.Empty;
        HasHttpStatusBadge = false;
        CacheStatusBadge = fetchMode == UrlPreviewFetchMode.Disabled ? "离线模式 · 仅 L1 本地解析" : "L1 本地解析就绪";
        ManualWaitHint = fetchMode == UrlPreviewFetchMode.Disabled
            ? "已开启离线模式，禁止外部网络预览请求（可在设置 → 隐私中更改）。"
            : "当前为手动预览模式，尚未发起网络请求。";

        QueryParams.Clear();
        foreach (var q in details.QueryParams)
        {
            QueryParams.Add(new UrlQueryParamViewModel(q));
        }

        OnPropertyChanged(nameof(HasQueryParams));
        OnPropertyChanged(nameof(SecurityBadgeText));
        OnPropertyChanged(nameof(TrackingSummaryText));
        OnPropertyChanged(nameof(CanRefresh));
        UiState = UrlPreviewUiState.IdleManualWait;
    }

    public void SetLoading()
    {
        UiState = UrlPreviewUiState.Loading;
        CacheStatusBadge = "正在安全抓取网页元数据...";
    }

    public void ApplyRecord(
        UrlPreviewRecord record,
        Func<string?, string?> assetPathResolver,
        DateTimeOffset nowUtc,
        bool loadImages = true)
    {
        CurrentRecord = record;
        HttpStatusBadge = record.HttpStatusCode.HasValue ? $"{record.HttpStatusCode.Value}" : string.Empty;
        HasHttpStatusBadge = record.HttpStatusCode.HasValue;

        var ageText = ClipboardConverters.FormatRelativeTime(record.FetchedAtUtc, nowUtc);
        CacheStatusBadge = record.Status is UrlPreviewStatus.Succeeded or UrlPreviewStatus.NonHtmlResource
            ? $"缓存时间: {ageText}"
            : "L1 本地解析";

        switch (record.Status)
        {
            case UrlPreviewStatus.Succeeded:
                DisplaySiteName = !string.IsNullOrWhiteSpace(record.SiteName) ? record.SiteName! : HostDisplay;
                DisplayTitle = !string.IsNullOrWhiteSpace(record.Title)
                    ? record.Title!
                    : (HasKnownSiteBadge ? $"{KnownSiteBadge} · {HostDisplay}" : HostDisplay);
                DisplayDescription = record.Description ?? string.Empty;
                HasDescription = !string.IsNullOrWhiteSpace(record.Description);
                UiState = UrlPreviewUiState.Succeeded;
                if (loadImages)
                {
                    LoadAssetBitmapAsync(assetPathResolver(record.FaviconPath), decodeWidth: 64, isThumbnail: false, record.UrlHash);
                    LoadAssetBitmapAsync(assetPathResolver(record.ThumbnailPath), decodeWidth: 480, isThumbnail: true, record.UrlHash);
                }
                break;

            case UrlPreviewStatus.NonHtmlResource:
                NonHtmlContentTypeBadge = record.ContentType ?? "application/octet-stream";
                var friendlyKind = DescribeContentType(record.ContentType);
                var sizePart = record.ContentLength is > 0
                    ? $" · {ClipboardConverters.FormatByteSize(record.ContentLength.Value)}"
                    : string.Empty;
                NonHtmlSummary = $"远端资源为 {friendlyKind}{sizePart}，已仅读取响应头，未自动下载正文。";
                DisplayTitle = $"{friendlyKind} · {HostDisplay}";
                UiState = UrlPreviewUiState.NonHtmlResource;
                break;

            case UrlPreviewStatus.BlockedByPolicy:
                (BlockedHeadline, BlockedDetail, CanManualOverrideSensitive) = DescribePolicyBlock(record.ErrorCode, ParsedDetails);
                UiState = UrlPreviewUiState.BlockedByPolicy;
                break;

            default:
                FailedDetail = DescribeFailure(record.ErrorCode, record.HttpStatusCode);
                UiState = UrlPreviewUiState.Failed;
                break;
        }
    }

    private void LoadAssetBitmapAsync(string? fullPath, int decodeWidth, bool isThumbnail, string expectedUrlHash)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            if (isThumbnail) ThumbnailBitmap = null;
            else FaviconBitmap = null;
            return;
        }

        var cached = AsyncBitmapCache.Shared.TryGetCached(fullPath, decodeWidth);
        if (cached is not null)
        {
            if (isThumbnail) ThumbnailBitmap = cached;
            else FaviconBitmap = cached;
            return;
        }

        _ = Task.Run(async () =>
        {
            var bmp = await AsyncBitmapCache.Shared.LoadAsync(fullPath, decodeWidth).ConfigureAwait(false);
            if (bmp is null) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!string.Equals(CurrentRecord?.UrlHash, expectedUrlHash, StringComparison.Ordinal))
                {
                    return;
                }

                if (isThumbnail) ThumbnailBitmap = bmp;
                else FaviconBitmap = bmp;
            });
        });
    }

    [RelayCommand]
    private void LoadPreview() => _requestFetch?.Invoke(false);

    [RelayCommand]
    private void ForceLoadSensitive() => _requestFetch?.Invoke(true);

    [RelayCommand]
    private void RefreshPreview() => _requestRefresh?.Invoke();

    [RelayCommand]
    private void CancelLoading() => _requestCancel?.Invoke();

    [RelayCommand]
    private void OpenUrl() => _requestOpen?.Invoke();

    [RelayCommand]
    private void CopyCleanUrl() => _requestCopyClean?.Invoke();

    [RelayCommand]
    private void CopyMarkdownLink() => _requestCopyMarkdown?.Invoke();

    public static (string Headline, string Detail, bool CanOverride) DescribePolicyBlock(string? errorCode, ParsedUrlDetails? details)
    {
        var sensitiveKey = details?.QueryParams.FirstOrDefault(q => q.IsSensitive)?.Key;
        return errorCode switch
        {
            "sensitive_query_param" => (
                "隐私保护：已暂停自动联网抓取",
                string.IsNullOrWhiteSpace(sensitiveKey)
                    ? "检测到 URL 含有敏感令牌、JWT 或一次性验证路径，已跳过自动外联，下方敏感参数值已默认打码。"
                    : $"检测到敏感参数 `{sensitiveKey}`（可能为一次性登录令牌或预签名链接），已跳过自动外联。",
                true),
            "ignored_domain" => (
                "域名策略：位于预览黑名单中",
                $"主机 `{details?.DisplayHost ?? ""}` 匹配了设置中的忽略预览域名规则，仅展示 L1 本地解析。",
                false),
            "loopback" => (
                "SSRF 安全拦截：已阻断本机回环地址",
                $"目标地址 `{details?.DisplayHost ?? ""}` 指向本机回环（127.0.0.0/8 或 ::1），严禁预览请求探测本机端口。",
                false),
            "private_network" or "private_ipv4" or "private_ipv6" or "link_local" or "cgnat" => (
                "SSRF 安全拦截：已阻断内网 / 保留地址",
                $"目标主机 `{details?.DisplayHost ?? ""}` 属于内网或云元数据保留网段，已拒绝发起网络请求。",
                false),
            "redirect_downgrade" => (
                "安全拦截：检测到 HTTPS → HTTP 协议降级重定向",
                "远端服务器尝试将加密链接降级跳转至明文 HTTP 地址，已中止预览加载。",
                false),
            "preview_disabled" => (
                "当前处于离线模式",
                "URL 外部预览已在设置中禁用，以下提供完整的 L1 本地结构化解析。",
                false),
            _ => (
                "安全策略已拦截外部预览",
                $"拦截原因：{errorCode ?? "policy_blocked"}，仅展示 L1 本地离线解析。",
                false)
        };
    }

    public static string DescribeFailure(string? errorCode, int? statusCode) => errorCode switch
    {
        "timeout" => "请求超时（> 5 秒），目标站点响应过慢或当前网络不可达。",
        "too_many_redirects" => "重定向次数过多（超过 3 跳上限），已中止抓取。",
        "redirect_loop" => "检测到重定向环路，无法获取网页元数据。",
        "network_error" => "网络连接失败（离线、DNS 解析失败或 TLS 握手被拒绝）。",
        _ when statusCode.HasValue => $"远端服务器返回 HTTP {statusCode.Value}（可能启用了防爬校验或页面不存在）。",
        _ => $"无法加载网页预览（{errorCode ?? "unknown_error"}），下方保留完整 L1 本地结构化解析。"
    };

    private static string DescribeContentType(string? contentType) => contentType?.ToLowerInvariant() switch
    {
        "application/pdf" => "PDF 文档",
        "application/zip" or "application/x-zip-compressed" or "application/gzip" => "压缩包文件",
        "application/json" => "JSON 数据接口",
        "text/plain" => "纯文本资源",
        var ct when ct is not null && ct.StartsWith("image/", StringComparison.Ordinal) => "图片直链",
        var ct when ct is not null && ct.StartsWith("video/", StringComparison.Ordinal) => "视频资源",
        var ct when ct is not null && ct.StartsWith("audio/", StringComparison.Ordinal) => "音频资源",
        _ => contentType ?? "非 HTML 二进制资源"
    };
}
