using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Converters;
using NetClip.App.Services;
using NetClip.Core.Localization;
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
    public string RevealToggleLabel => IsRevealed
        ? Loc.T(LKeys.Settings_Lan_HideSecret)
        : Loc.T(LKeys.UrlCard_ParamReveal);

    public UrlQueryParamViewModel(UrlQueryParamItem item)
    {
        Key = item.Key;
        RawValue = item.Value;
        IsSensitive = item.IsSensitive;
        IsTrackingParam = item.IsTrackingParam;
    }

    public void RefreshLocalization() => OnPropertyChanged(nameof(RevealToggleLabel));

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
    private DateTimeOffset? _lastRecordNowUtc;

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
    [ObservableProperty] private string _cacheStatusBadge = Loc.T(LKeys.UrlCard_CacheL1);
    [ObservableProperty] private string _nonHtmlSummary = string.Empty;
    [ObservableProperty] private string _nonHtmlContentTypeBadge = string.Empty;
    [ObservableProperty] private string _blockedHeadline = string.Empty;
    [ObservableProperty] private string _blockedDetail = string.Empty;
    [ObservableProperty] private bool _canManualOverrideSensitive;
    [ObservableProperty] private string _failedDetail = string.Empty;
    [ObservableProperty] private string _manualWaitHint = Loc.T(LKeys.UrlCard_ManualHintDefault);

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
    public string SecurityBadgeText => IsHttps
        ? Loc.T(LKeys.UrlCard_HttpsBadge)
        : Loc.T(LKeys.UrlCard_HttpBadge);
    public string TrackingSummaryText => TrackingParamCount > 0
        ? Loc.F(LKeys.UrlCard_TrackingSummary, TrackingParamCount)
        : string.Empty;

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
        CacheStatusBadge = Loc.T(LKeys.UrlCard_CacheL1);
        NonHtmlSummary = string.Empty;
        NonHtmlContentTypeBadge = string.Empty;
        BlockedHeadline = string.Empty;
        BlockedDetail = string.Empty;
        CanManualOverrideSensitive = false;
        FailedDetail = string.Empty;
        _lastRecordNowUtc = null;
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
        CacheStatusBadge = fetchMode == UrlPreviewFetchMode.Disabled
            ? Loc.T(LKeys.UrlCard_CacheDisabled)
            : Loc.T(LKeys.UrlCard_CacheL1Ready);
        ManualWaitHint = fetchMode == UrlPreviewFetchMode.Disabled
            ? Loc.T(LKeys.UrlCard_ManualHintDisabled)
            : Loc.T(LKeys.UrlCard_ManualHintDefault);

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
        CacheStatusBadge = Loc.T(LKeys.UrlCard_CacheFetching);
    }

    public void ApplyRecord(
        UrlPreviewRecord record,
        Func<string?, string?> assetPathResolver,
        DateTimeOffset nowUtc,
        bool loadImages = true)
    {
        CurrentRecord = record;
        _lastRecordNowUtc = nowUtc;
        HttpStatusBadge = record.HttpStatusCode.HasValue ? $"{record.HttpStatusCode.Value}" : string.Empty;
        HasHttpStatusBadge = record.HttpStatusCode.HasValue;

        var ageText = ClipboardConverters.FormatRelativeTime(record.FetchedAtUtc, nowUtc);
        CacheStatusBadge = record.Status is UrlPreviewStatus.Succeeded or UrlPreviewStatus.NonHtmlResource
            ? Loc.F(LKeys.UrlCard_CacheTime, ageText)
            : Loc.T(LKeys.UrlCard_CacheLocal);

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
                NonHtmlSummary = Loc.F(LKeys.UrlCard_NonHtmlSummary, friendlyKind, sizePart);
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

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(SecurityBadgeText));
        OnPropertyChanged(nameof(TrackingSummaryText));
        foreach (var param in QueryParams)
        {
            param.RefreshLocalization();
        }

        ManualWaitHint = IsPreviewDisabledMode
            ? Loc.T(LKeys.UrlCard_ManualHintDisabled)
            : Loc.T(LKeys.UrlCard_ManualHintDefault);

        if (UiState == UrlPreviewUiState.Loading)
        {
            CacheStatusBadge = Loc.T(LKeys.UrlCard_CacheFetching);
            return;
        }

        if (CurrentRecord is null)
        {
            CacheStatusBadge = ParsedDetails is null
                ? Loc.T(LKeys.UrlCard_CacheL1)
                : (IsPreviewDisabledMode ? Loc.T(LKeys.UrlCard_CacheDisabled) : Loc.T(LKeys.UrlCard_CacheL1Ready));
            return;
        }

        var nowUtc = _lastRecordNowUtc ?? DateTimeOffset.UtcNow;
        var ageText = ClipboardConverters.FormatRelativeTime(CurrentRecord.FetchedAtUtc, nowUtc);
        CacheStatusBadge = CurrentRecord.Status is UrlPreviewStatus.Succeeded or UrlPreviewStatus.NonHtmlResource
            ? Loc.F(LKeys.UrlCard_CacheTime, ageText)
            : Loc.T(LKeys.UrlCard_CacheLocal);

        switch (CurrentRecord.Status)
        {
            case UrlPreviewStatus.NonHtmlResource:
                var friendlyKind = DescribeContentType(CurrentRecord.ContentType);
                var sizePart = CurrentRecord.ContentLength is > 0
                    ? $" · {ClipboardConverters.FormatByteSize(CurrentRecord.ContentLength.Value)}"
                    : string.Empty;
                NonHtmlSummary = Loc.F(LKeys.UrlCard_NonHtmlSummary, friendlyKind, sizePart);
                DisplayTitle = $"{friendlyKind} · {HostDisplay}";
                break;

            case UrlPreviewStatus.BlockedByPolicy:
                (BlockedHeadline, BlockedDetail, CanManualOverrideSensitive) = DescribePolicyBlock(CurrentRecord.ErrorCode, ParsedDetails);
                break;

            case UrlPreviewStatus.Succeeded:
                break;

            default:
                FailedDetail = DescribeFailure(CurrentRecord.ErrorCode, CurrentRecord.HttpStatusCode);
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
                Loc.T(LKeys.UrlCard_BlockSensitiveTitle),
                string.IsNullOrWhiteSpace(sensitiveKey)
                    ? Loc.T(LKeys.UrlCard_BlockSensitiveGeneric)
                    : Loc.F(LKeys.UrlCard_BlockSensitiveKey, sensitiveKey),
                true),
            "ignored_domain" => (
                Loc.T(LKeys.UrlCard_BlockDomainTitle),
                Loc.F(LKeys.UrlCard_BlockDomainDetail, details?.DisplayHost ?? ""),
                false),
            "loopback" => (
                Loc.T(LKeys.UrlCard_BlockLoopbackTitle),
                Loc.F(LKeys.UrlCard_BlockLoopbackDetail, details?.DisplayHost ?? ""),
                false),
            "private_network" or "private_ipv4" or "private_ipv6" or "link_local" or "cgnat" => (
                Loc.T(LKeys.UrlCard_BlockPrivateTitle),
                Loc.F(LKeys.UrlCard_BlockPrivateDetail, details?.DisplayHost ?? ""),
                false),
            "redirect_downgrade" => (
                Loc.T(LKeys.UrlCard_BlockDowngradeTitle),
                Loc.T(LKeys.UrlCard_BlockDowngradeDetail),
                false),
            "preview_disabled" => (
                Loc.T(LKeys.UrlCard_BlockDisabledTitle),
                Loc.T(LKeys.UrlCard_BlockDisabledDetail),
                false),
            _ => (
                Loc.T(LKeys.UrlCard_BlockGenericTitle),
                Loc.F(LKeys.UrlCard_BlockGenericDetail, errorCode ?? "policy_blocked"),
                false)
        };
    }

    public static string DescribeFailure(string? errorCode, int? statusCode) => errorCode switch
    {
        "timeout" => Loc.T(LKeys.UrlCard_FailTimeout),
        "too_many_redirects" => Loc.T(LKeys.UrlCard_FailTooManyRedirects),
        "redirect_loop" => Loc.T(LKeys.UrlCard_FailRedirectLoop),
        "network_error" => Loc.T(LKeys.UrlCard_FailNetwork),
        _ when statusCode.HasValue => Loc.F(LKeys.UrlCard_FailHttpStatus, statusCode.Value),
        _ => Loc.F(LKeys.UrlCard_FailGeneric, errorCode ?? "unknown_error")
    };

    private static string DescribeContentType(string? contentType) => contentType?.ToLowerInvariant() switch
    {
        "application/pdf" => Loc.T(LKeys.UrlCard_TypePdf),
        "application/zip" or "application/x-zip-compressed" or "application/gzip" => Loc.T(LKeys.UrlCard_TypeArchive),
        "application/json" => Loc.T(LKeys.UrlCard_TypeJson),
        "text/plain" => Loc.T(LKeys.UrlCard_TypePlainText),
        var ct when ct is not null && ct.StartsWith("image/", StringComparison.Ordinal) => Loc.T(LKeys.UrlCard_TypeImage),
        var ct when ct is not null && ct.StartsWith("video/", StringComparison.Ordinal) => Loc.T(LKeys.UrlCard_TypeVideo),
        var ct when ct is not null && ct.StartsWith("audio/", StringComparison.Ordinal) => Loc.T(LKeys.UrlCard_TypeAudio),
        _ => contentType ?? Loc.T(LKeys.UrlCard_TypeBinary)
    };
}
