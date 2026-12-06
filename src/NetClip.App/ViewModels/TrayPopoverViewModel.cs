using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.App.ViewModels;

public sealed partial class TrayRecentClipItem : ObservableObject
{
    public ClipboardEntry Model { get; }
    public long Id => Model.Id;
    public string SingleLineSummary { get; }
    public string TypeLabel { get; }
    public bool IsImage => Model.ContentType == ClipboardContentType.Image;
    public bool IsFiles => Model.ContentType == ClipboardContentType.Files;
    public bool IsCode => !IsImage && !IsFiles && Model.SemanticKind is SemanticClipKind.Json or SemanticClipKind.Code or SemanticClipKind.Cli;
    public bool IsText => !IsImage && !IsFiles && !IsCode;
    public bool CanPlainTextCopy => !IsImage;
    public string TooltipText { get; }
    public string AutomationLabel => $"{TypeLabel}剪辑：{SingleLineSummary}";

    [ObservableProperty] private Bitmap? _thumbnail;
    public bool HasThumbnail => Thumbnail is not null;

    partial void OnThumbnailChanged(Bitmap? value) => OnPropertyChanged(nameof(HasThumbnail));

    public TrayRecentClipItem(ClipboardEntry model, string? fullImagePath, Action<Action> uiPost)
    {
        Model = model;
        TypeLabel = model.ContentType switch
        {
            ClipboardContentType.Image => "图片",
            ClipboardContentType.Files => "文件",
            _ => model.SemanticKind switch
            {
                SemanticClipKind.Json => "JSON",
                SemanticClipKind.Code => "代码",
                SemanticClipKind.Cli => "CLI",
                SemanticClipKind.Link => "链接",
                _ => "文本"
            }
        };

        var raw = !string.IsNullOrWhiteSpace(model.Alias)
            ? model.Alias!
            : (model.ContentType == ClipboardContentType.Image
                ? (model.ImageWidth > 0 && model.ImageHeight > 0
                    ? $"PNG 截图 ({model.ImageWidth}×{model.ImageHeight})"
                    : "PNG 图片剪辑")
                : (model.PreviewText ?? model.TextContent ?? string.Empty));

        SingleLineSummary = NormalizeSingleLine(raw);

        var sourcePart = string.IsNullOrWhiteSpace(model.SourceApp) ? string.Empty : $" · {model.SourceApp}";
        var timePart = model.LastUsedAtUtc.ToLocalTime().ToString("HH:mm:ss");
        TooltipText = $"[{TypeLabel}] {SingleLineSummary}{sourcePart} ({timePart})\n点击直接复制/粘贴";

        if (IsImage && !string.IsNullOrWhiteSpace(fullImagePath))
        {
            var cached = AsyncBitmapCache.Shared.TryGetCached(fullImagePath, 40);
            if (cached is not null)
            {
                Thumbnail = cached;
            }
            else
            {
                _ = LoadThumbnailAsync(fullImagePath, uiPost);
            }
        }
    }

    private async Task LoadThumbnailAsync(string fullImagePath, Action<Action> uiPost)
    {
        var bmp = await AsyncBitmapCache.Shared.LoadAsync(fullImagePath, 40).ConfigureAwait(false);
        if (bmp is not null)
        {
            uiPost(() => Thumbnail = bmp);
        }
    }

    private static string NormalizeSingleLine(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "(空内容)";
        }

        var normalized = text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ').Trim();
        while (normalized.Contains("  ", StringComparison.Ordinal))
        {
            normalized = normalized.Replace("  ", " ", StringComparison.Ordinal);
        }

        return normalized.Length > 84 ? normalized[..84] + "…" : normalized;
    }
}

/// <summary>
/// Dedicated lightweight ViewModel for TrayPopoverWindow (Stage T3 decoupling).
/// Subscribes directly to IClipboardHistoryService, ILanSyncService, and IUpdateCheckService
/// so tray state, Top 3 micro-previews, LAN broadcasts, and timed DND countdowns are never
/// contaminated by Workbench search, filters, or selection state.
/// </summary>
public sealed partial class TrayPopoverViewModel : ObservableObject, IDisposable
{
    public const int ClearConfirmTimeoutSeconds = 9;
    public const int MaxRecentClipsCount = 3;

    private readonly IClipboardHistoryService _historyService;
    private readonly IImageStorageService _imageStorage;
    private readonly ILanSyncService? _lanSyncService;
    private readonly IUpdateCheckService? _updateCheckService;
    private readonly IAppUpdateService? _appUpdateService;
    private readonly Action<Action> _uiPost;
    private readonly TimeProvider _timeProvider;

    private readonly object _timerLock = new();
    private ITimer? _clearConfirmTimer;
    private Guid _clearConfirmToken;
    private bool _disposed;

    // Window / lifecycle dispatch events wired by App.axaml.cs
    public event EventHandler? OpenQuickPasteWindowRequested;
    public event EventHandler? OpenWorkbenchWindowRequested;
    public event EventHandler<string?>? OpenSettingsWindowRequested;
    public event EventHandler? OpenAboutRequested;
    public event EventHandler? RequestExitApplication;
    public event EventHandler<PasteActionRequestedEventArgs>? HideAndPasteRequested;
    public event EventHandler? TrayVisualStateChanged;

    public ObservableCollection<LanPeer> LanPeers { get; } = new();
    public ObservableCollection<TrayRecentClipItem> RecentClips { get; } = new();

    [ObservableProperty] private int _todayCount;
    [ObservableProperty] private int _allCount;
    [ObservableProperty] private int _onlineLanPeerCount;
    [ObservableProperty] private bool _isCaptureEnabled = true;
    [ObservableProperty] private bool _isTemporarilyPaused;
    [ObservableProperty] private DateTimeOffset? _capturePausedUntilUtc;
    [ObservableProperty] private bool _showRecentClipsInTray = true;

    [ObservableProperty] private bool _isConfirmingClearHistory;
    [ObservableProperty] private int _pendingClearCount;
    [ObservableProperty] private string _trayFeedbackMessage = string.Empty;
    [ObservableProperty] private bool _hasTrayFeedback;
    [ObservableProperty] private bool _isTrayFeedbackError;

    [ObservableProperty] private bool _primaryHotkeyHasConflict;
    [ObservableProperty] private bool _workbenchHotkeyHasConflict;
    [ObservableProperty] private bool _plainTextHotkeyHasConflict;
    [ObservableProperty] private bool _pauseCaptureHotkeyHasConflict;

    [ObservableProperty] private LanSyncErrorState? _activeLanSyncError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvailableUpdate))]
    [NotifyPropertyChangedFor(nameof(AvailableUpdateBadgeText))]
    private string? _availableUpdateVersion;

    public bool HasAvailableUpdate => !string.IsNullOrWhiteSpace(AvailableUpdateVersion);
    public string AvailableUpdateBadgeText => HasAvailableUpdate ? $"有新版 {AvailableUpdateVersion}" : string.Empty;

    public bool IsActivelyListening => IsCaptureEnabled && !IsTemporarilyPaused;
    public bool IsShowingPauseCountdown => IsTemporarilyPaused && CapturePausedUntilUtc.HasValue;

    public string TrayStatusHeaderTitle => IsActivelyListening
        ? "NetClip 正在监听"
        : (IsTemporarilyPaused ? "NetClip 临时免打扰" : "NetClip 已暂停监听");

    public string TrayStatusHeaderSubtitle
    {
        get
        {
            if (IsTemporarilyPaused && CapturePausedUntilUtc.HasValue)
            {
                var remaining = CapturePausedUntilUtc.Value - _timeProvider.GetUtcNow();
                return $"免打扰中 · {TrayStatusFormatter.FormatRemainingCountdown(remaining)} 后自动恢复";
            }

            return $"今日 {TodayCount:N0} 条 · 共 {AllCount:N0} 条";
        }
    }

    public string TrayPauseButtonLabel => IsActivelyListening ? "暂停" : "恢复";
    public string TrayPauseButtonAutomationName => IsActivelyListening ? "暂停剪贴板监听" : "恢复剪贴板监听";
    public string TrayLanMenuLabel => $"局域网同步节点 ({OnlineLanPeerCount} 在线)";
    public bool HasAnyLanPeers => LanPeers.Count > 0;
    public bool IsLanSyncActive => _lanSyncService?.IsRunning == true;
    public string LanListenPortBadge => IsLanSyncActive
        ? $"端口 {_historyService.CurrentSettings.LanSyncPort}"
        : "未启用";

    public string TrayQuickPasteHotkeyDisplay => HotkeyParser.FormatGesture(
        _historyService.CurrentSettings.HotkeyModifiers,
        _historyService.CurrentSettings.HotkeyKey);

    public string WorkbenchHotkeyDisplay => HotkeyParser.FormatGesture(
        _historyService.CurrentSettings.WorkbenchHotkeyModifiers,
        _historyService.CurrentSettings.WorkbenchHotkeyKey);

    public string PlainTextHotkeyDisplay => HotkeyParser.FormatGesture(
        _historyService.CurrentSettings.PlainTextPasteHotkeyModifiers,
        _historyService.CurrentSettings.PlainTextPasteHotkeyKey);

    public int ActiveHotkeyConflictCount =>
        (PrimaryHotkeyHasConflict ? 1 : 0) +
        (WorkbenchHotkeyHasConflict ? 1 : 0) +
        (PlainTextHotkeyHasConflict ? 1 : 0) +
        (PauseCaptureHotkeyHasConflict ? 1 : 0);

    public bool HasAnyHotkeyConflict => ActiveHotkeyConflictCount > 0;
    public string TrayHotkeyConflictBadge => ActiveHotkeyConflictCount > 0 ? $"{ActiveHotkeyConflictCount} 项冲突" : string.Empty;
    public string HotkeyConflictAlertText => $"存在 {ActiveHotkeyConflictCount} 项全局热键冲突 · 点击排查 →";

    public bool HasLanSyncError => ActiveLanSyncError is not null;
    public string LanErrorAlertText => ActiveLanSyncError is not null
        ? $"局域网同步异常 ({ActiveLanSyncError.ErrorCode}) · 点击排查 →"
        : string.Empty;

    public bool ShowRecentClipsSection => ShowRecentClipsInTray && RecentClips.Count > 0;
    public string ClearHistoryConfirmText => $"确认清空 {PendingClearCount} 条？";

    public string CurrentAppVersionLabel
    {
        get
        {
            var ver = _updateCheckService?.CurrentVersion;
            if (string.IsNullOrWhiteSpace(ver))
            {
                var asmVer = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version;
                ver = asmVer is not null ? $"{asmVer.Major}.{asmVer.Minor}.{Math.Max(0, asmVer.Build)}" : "1.0.0";
            }

            return ver.StartsWith('v') || ver.StartsWith('V') ? ver : $"v{ver}";
        }
    }

    public TrayIconVisualState CurrentIconVisualState => TrayStatusFormatter.ResolveIconState(
        IsActivelyListening,
        ActiveHotkeyConflictCount,
        HasLanSyncError);

    public TrayPopoverViewModel(
        IClipboardHistoryService historyService,
        IImageStorageService imageStorage,
        ILanSyncService? lanSyncService = null,
        IUpdateCheckService? updateCheckService = null,
        Action<Action>? uiPost = null,
        TimeProvider? timeProvider = null)
    {
        _historyService = historyService;
        _imageStorage = imageStorage;
        _lanSyncService = lanSyncService;
        _updateCheckService = updateCheckService;
        _appUpdateService = updateCheckService as IAppUpdateService;
        _uiPost = uiPost ?? (action => action());
        _timeProvider = timeProvider ?? TimeProvider.System;

        _historyService.SettingsChanged += OnSettingsChanged;
        _historyService.HistoryChanged += OnHistoryChanged;
        if (_lanSyncService is not null)
        {
            _lanSyncService.PeersChanged += OnLanPeersChanged;
            _lanSyncService.SyncErrorOccurred += OnLanSyncErrorOccurred;
        }

        if (_appUpdateService is not null)
        {
            _appUpdateService.UpdateCheckCompleted += OnUpdateCheckCompleted;
            ApplyUpdateCheckState(_appUpdateService.LatestCheckResult);
        }

        SyncFromSettings(_historyService.CurrentSettings);
    }

    public string BuildTrayToolTip() => TrayStatusFormatter.BuildTrayToolTip(
        _historyService.CurrentSettings,
        IsActivelyListening,
        IsTemporarilyPaused,
        CapturePausedUntilUtc,
        _timeProvider.GetUtcNow(),
        TodayCount,
        AllCount,
        IsLanSyncActive,
        OnlineLanPeerCount,
        ActiveHotkeyConflictCount,
        HasLanSyncError);

    public void UpdateHotkeyConflictState(
        bool primaryConflict,
        bool workbenchConflict,
        bool plainTextConflict,
        bool pauseConflict)
    {
        _uiPost(() =>
        {
            if (_disposed) return;
            PrimaryHotkeyHasConflict = primaryConflict;
            WorkbenchHotkeyHasConflict = workbenchConflict;
            PlainTextHotkeyHasConflict = plainTextConflict;
            PauseCaptureHotkeyHasConflict = pauseConflict;
            NotifyHotkeyConflictProperties();
            TrayVisualStateChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    public void RefreshCountdownTick()
    {
        if (_disposed) return;

        var pausedUntil = _historyService.CapturePausedUntilUtc;
        if (pausedUntil != CapturePausedUntilUtc || (pausedUntil.HasValue && pausedUntil.Value <= _timeProvider.GetUtcNow()))
        {
            CapturePausedUntilUtc = pausedUntil;
            IsTemporarilyPaused = pausedUntil.HasValue && pausedUntil.Value > _timeProvider.GetUtcNow();
            NotifyListeningStatusProperties();
            TrayVisualStateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (IsTemporarilyPaused)
        {
            OnPropertyChanged(nameof(TrayStatusHeaderSubtitle));
        }
    }

    public async Task RefreshAsync()
    {
        if (_disposed) return;

        var stats = await _historyService.GetStatsAsync().ConfigureAwait(false);
        var recent = await _historyService.QueryAsync(new ClipboardQuery
        {
            SortOrder = ClipboardSortOrder.RecentUsed,
            IgnorePinnedPriority = true,
            Limit = MaxRecentClipsCount
        }).ConfigureAwait(false);

        _uiPost(() =>
        {
            if (_disposed) return;
            TodayCount = stats.TodayCount;
            AllCount = stats.TotalCount;

            RecentClips.Clear();
            foreach (var entry in recent)
            {
                var fullImagePath = entry.ContentType == ClipboardContentType.Image && !string.IsNullOrWhiteSpace(entry.ImagePath)
                    ? _imageStorage.GetFullPath(entry.ImagePath)
                    : null;
                RecentClips.Add(new TrayRecentClipItem(entry, fullImagePath, _uiPost));
            }

            OnPropertyChanged(nameof(ShowRecentClipsSection));
            OnPropertyChanged(nameof(TrayStatusHeaderSubtitle));
            TrayVisualStateChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    public async Task RefreshLanPeersAsync()
    {
        if (_disposed || _lanSyncService is null) return;

        var peers = await _lanSyncService.GetPeersAsync().ConfigureAwait(false);
        _uiPost(() =>
        {
            if (_disposed) return;
            LanPeers.Clear();
            foreach (var peer in peers)
            {
                LanPeers.Add(peer);
            }

            OnlineLanPeerCount = peers.Count(p => p.IsOnline);
            ActiveLanSyncError = _lanSyncService.LastError;
            OnPropertyChanged(nameof(HasAnyLanPeers));
            OnPropertyChanged(nameof(TrayLanMenuLabel));
            OnPropertyChanged(nameof(IsLanSyncActive));
            OnPropertyChanged(nameof(LanListenPortBadge));
            OnPropertyChanged(nameof(HasLanSyncError));
            OnPropertyChanged(nameof(LanErrorAlertText));
            OnPropertyChanged(nameof(CurrentIconVisualState));
            TrayVisualStateChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    public async Task<bool> ActivateRecentClipAsync(
        TrayRecentClipItem? item,
        bool forcePlainText,
        bool allowAutoPaste,
        nint? explicitTargetHwnd = null)
    {
        if (item is null)
        {
            return false;
        }

        var ok = await _historyService.CopyToClipboardAsync(
            item.Model,
            countAsPaste: allowAutoPaste,
            forcePlainText: forcePlainText);
        if (!ok)
        {
            ShowTrayFeedback("写入剪贴板失败（文件或图片可能已移除）", isError: true);
            return false;
        }

        var shouldAutoPaste = allowAutoPaste && _historyService.CurrentSettings.AutoPasteOnSelect;
        if (shouldAutoPaste)
        {
            HideAndPasteRequested?.Invoke(
                this,
                new PasteActionRequestedEventArgs(
                    autoPaste: true,
                    targetWindowHandle: explicitTargetHwnd,
                    useLastExternalForeground: !explicitTargetHwnd.HasValue));
        }

        return true;
    }

    public async Task<bool> ExecuteLatestPlainTextAsync(bool allowAutoPaste, nint? explicitTargetHwnd = null)
    {
        var latest = await QueryTrueLatestEntryAsync();
        if (latest is null)
        {
            ShowTrayFeedback("剪贴板历史为空，暂无可操作记录", isError: true);
            return false;
        }

        var ok = await _historyService.CopyToClipboardAsync(
            latest,
            countAsPaste: allowAutoPaste,
            forcePlainText: true);
        if (!ok)
        {
            ShowTrayFeedback("纯文本写入剪贴板失败（文件或图片可能已移除）", isError: true);
            return false;
        }

        var shouldAutoPaste = allowAutoPaste && _historyService.CurrentSettings.AutoPasteOnSelect;
        if (shouldAutoPaste)
        {
            HideAndPasteRequested?.Invoke(
                this,
                new PasteActionRequestedEventArgs(
                    autoPaste: true,
                    targetWindowHandle: explicitTargetHwnd,
                    useLastExternalForeground: !explicitTargetHwnd.HasValue));
        }

        return true;
    }

    public async Task<(bool Succeeded, string Message)> SendLatestClipToLanPeerWithResultAsync(LanPeer? peer)
    {
        if (peer is null || _lanSyncService is null)
        {
            return (false, "局域网同步服务未就绪");
        }

        if (!peer.CanSendFromTray)
        {
            var reason = !peer.IsEnabled
                ? "该节点已停用"
                : (peer.Direction == LanSyncDirection.ReceiveOnly ? "该节点为仅接收模式" : "该节点当前离线");
            return (false, $"无法发送至 {peer.DeviceName}：{reason}");
        }

        var latest = await QueryTrueLatestEntryAsync();
        if (latest is null)
        {
            return (false, "暂无可发送的本地剪辑");
        }

        var (ok, errCode, errMsg) = await _lanSyncService.SendClipToPeerAsync(peer, latest);
        return ok
            ? (true, $"✓ 已将最新剪辑加密发送至 {peer.DeviceName}")
            : (false, $"发送失败 ({errCode}): {errMsg}");
    }

    public async Task<(bool Succeeded, string Message)> BroadcastLatestClipWithResultAsync()
    {
        if (_lanSyncService is null)
        {
            return (false, "局域网同步服务未就绪");
        }

        if (!IsLanSyncActive)
        {
            return (false, "局域网同步未启用，请先在设置中开启");
        }

        var latest = await QueryTrueLatestEntryAsync();
        if (latest is null)
        {
            return (false, "暂无可广播的本地剪辑");
        }

        var (sent, failed) = await _lanSyncService.BroadcastClipAsync(latest);
        return sent > 0
            ? (true, $"✓ 已广播至 {sent} 台局域网设备" + (failed > 0 ? $"（{failed} 台失败）" : ""))
            : (false, "未发送到任何设备（请先配对并启用双向/发送节点）");
    }

    [RelayCommand]
    private async Task ToggleMonitoringCaptureAsync()
    {
        if (IsTemporarilyPaused)
        {
            _historyService.ResumeTemporaryPause();
            if (!IsCaptureEnabled)
            {
                await _historyService.UpdateSettingsAsync(_historyService.CurrentSettings with { CaptureEnabled = true });
            }

            ShowTrayFeedback("✓ 已恢复剪贴板监听", isError: false);
            return;
        }

        var nextEnabled = !IsCaptureEnabled;
        await _historyService.UpdateSettingsAsync(_historyService.CurrentSettings with { CaptureEnabled = nextEnabled });
        ShowTrayFeedback(nextEnabled ? "✓ 已开启剪贴板监听" : "已暂停剪贴板监听", isError: false);
    }

    [RelayCommand]
    private void PauseForMinutes(int minutes)
    {
        if (minutes <= 0)
        {
            return;
        }

        _historyService.PauseCaptureFor(TimeSpan.FromMinutes(minutes));
        var label = minutes >= 60 ? $"{minutes / 60} 小时" : $"{minutes} 分钟";
        ShowTrayFeedback($"已开启隐私免打扰 {label}（到期自动恢复）", isError: false);
    }

    [RelayCommand]
    private async Task PauseIndefinitelyAsync()
    {
        if (IsTemporarilyPaused)
        {
            _historyService.ResumeTemporaryPause();
        }

        if (_historyService.CurrentSettings.CaptureEnabled)
        {
            await _historyService.UpdateSettingsAsync(_historyService.CurrentSettings with { CaptureEnabled = false });
        }

        ShowTrayFeedback("已持续暂停监听，直到手动恢复", isError: false);
    }

    [RelayCommand]
    private async Task RequestClearUnpinnedAsync()
    {
        var unprotectedCount = await _historyService.GetUnprotectedCountAsync();
        if (unprotectedCount <= 0)
        {
            CancelClearUnpinned();
            ShowTrayFeedback("没有可清空的普通记录（置顶/分组/热键项已受保护）", isError: false);
            return;
        }

        Guid token;
        lock (_timerLock)
        {
            if (_disposed) return;
            _clearConfirmTimer?.Dispose();
            token = Guid.NewGuid();
            _clearConfirmToken = token;
            _clearConfirmTimer = _timeProvider.CreateTimer(
                OnClearConfirmExpired,
                token,
                TimeSpan.FromSeconds(ClearConfirmTimeoutSeconds),
                Timeout.InfiniteTimeSpan);
        }

        _uiPost(() =>
        {
            if (_disposed) return;
            PendingClearCount = unprotectedCount;
            IsConfirmingClearHistory = true;
            OnPropertyChanged(nameof(ClearHistoryConfirmText));
        });
    }

    [RelayCommand]
    private void CancelClearUnpinned()
    {
        lock (_timerLock)
        {
            _clearConfirmToken = Guid.Empty;
            _clearConfirmTimer?.Dispose();
            _clearConfirmTimer = null;
        }

        _uiPost(() =>
        {
            if (_disposed) return;
            IsConfirmingClearHistory = false;
            PendingClearCount = 0;
        });
    }

    [RelayCommand]
    private async Task ClearUnpinnedAsync()
    {
        CancelClearUnpinned();
        var removed = await _historyService.ClearUnpinnedAsync();
        ShowTrayFeedback(
            removed > 0 ? $"✓ 已清空 {removed} 条普通记录" : "没有可清空的普通记录",
            isError: false);
        await RefreshAsync();
    }

    [RelayCommand]
    private void RequestOpenQuickPasteWindow() => OpenQuickPasteWindowRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void RequestOpenWorkbenchWindow() => OpenWorkbenchWindowRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void RequestOpenSettingsWindow(string? tabKey = null) => OpenSettingsWindowRequested?.Invoke(this, tabKey);

    [RelayCommand]
    private void RequestOpenAbout() => OpenAboutRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void ExitApplication() => RequestExitApplication?.Invoke(this, EventArgs.Empty);

    public void ShowTrayFeedback(string message, bool isError = false)
    {
        _uiPost(() =>
        {
            if (_disposed) return;
            TrayFeedbackMessage = message;
            IsTrayFeedbackError = isError;
            HasTrayFeedback = !string.IsNullOrWhiteSpace(message);
        });
    }

    public void ClearTrayFeedback()
    {
        _uiPost(() =>
        {
            if (_disposed) return;
            HasTrayFeedback = false;
            IsTrayFeedbackError = false;
            TrayFeedbackMessage = string.Empty;
        });
    }

    private async Task<ClipboardEntry?> QueryTrueLatestEntryAsync()
    {
        var items = await _historyService.QueryAsync(new ClipboardQuery
        {
            SortOrder = ClipboardSortOrder.RecentUsed,
            IgnorePinnedPriority = true,
            Limit = 1
        });
        return items.FirstOrDefault();
    }

    private void SyncFromSettings(AppSettings settings)
    {
        IsCaptureEnabled = settings.CaptureEnabled;
        CapturePausedUntilUtc = _historyService.CapturePausedUntilUtc;
        IsTemporarilyPaused = CapturePausedUntilUtc.HasValue && CapturePausedUntilUtc.Value > _timeProvider.GetUtcNow();
        ShowRecentClipsInTray = settings.ShowRecentClipsInTray;

        NotifyListeningStatusProperties();
        OnPropertyChanged(nameof(ShowRecentClipsSection));
        OnPropertyChanged(nameof(TrayQuickPasteHotkeyDisplay));
        OnPropertyChanged(nameof(WorkbenchHotkeyDisplay));
        OnPropertyChanged(nameof(PlainTextHotkeyDisplay));
        OnPropertyChanged(nameof(IsLanSyncActive));
        OnPropertyChanged(nameof(LanListenPortBadge));
        OnPropertyChanged(nameof(CurrentIconVisualState));
        TrayVisualStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void NotifyListeningStatusProperties()
    {
        OnPropertyChanged(nameof(IsActivelyListening));
        OnPropertyChanged(nameof(IsShowingPauseCountdown));
        OnPropertyChanged(nameof(TrayStatusHeaderTitle));
        OnPropertyChanged(nameof(TrayStatusHeaderSubtitle));
        OnPropertyChanged(nameof(TrayPauseButtonLabel));
        OnPropertyChanged(nameof(TrayPauseButtonAutomationName));
        OnPropertyChanged(nameof(CurrentIconVisualState));
    }

    private void NotifyHotkeyConflictProperties()
    {
        OnPropertyChanged(nameof(ActiveHotkeyConflictCount));
        OnPropertyChanged(nameof(HasAnyHotkeyConflict));
        OnPropertyChanged(nameof(TrayHotkeyConflictBadge));
        OnPropertyChanged(nameof(HotkeyConflictAlertText));
        OnPropertyChanged(nameof(CurrentIconVisualState));
    }

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        if (_disposed) return;
        _uiPost(() =>
        {
            if (_disposed) return;
            SyncFromSettings(settings);
        });
    }

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            _ = RefreshAsync();
        }
    }

    private void OnLanPeersChanged(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            _ = RefreshLanPeersAsync();
        }
    }

    private void OnLanSyncErrorOccurred(object? sender, LanSyncErrorState err)
    {
        if (_disposed) return;
        _uiPost(() =>
        {
            if (_disposed) return;
            ActiveLanSyncError = err;
            OnPropertyChanged(nameof(HasLanSyncError));
            OnPropertyChanged(nameof(LanErrorAlertText));
            OnPropertyChanged(nameof(CurrentIconVisualState));
            TrayVisualStateChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private void OnUpdateCheckCompleted(object? sender, UpdateCheckResult result)
    {
        if (_disposed) return;
        _uiPost(() =>
        {
            if (_disposed) return;
            ApplyUpdateCheckState(result);
        });
    }

    private void ApplyUpdateCheckState(UpdateCheckResult? result)
    {
        if (result is { Succeeded: true, HasUpdate: true } && !string.IsNullOrWhiteSpace(result.LatestVersion))
        {
            var latest = result.LatestVersion.Trim();
            AvailableUpdateVersion = latest.StartsWith('v') || latest.StartsWith('V') ? latest : $"v{latest}";
        }
        else if (result is { Succeeded: true, HasUpdate: false })
        {
            AvailableUpdateVersion = null;
        }
    }

    private void OnClearConfirmExpired(object? state)
    {
        if (state is not Guid token) return;
        lock (_timerLock)
        {
            if (_disposed || _clearConfirmToken != token) return;
            _clearConfirmToken = Guid.Empty;
            _clearConfirmTimer?.Dispose();
            _clearConfirmTimer = null;
        }

        _uiPost(() =>
        {
            if (_disposed) return;
            IsConfirmingClearHistory = false;
            PendingClearCount = 0;
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _historyService.SettingsChanged -= OnSettingsChanged;
        _historyService.HistoryChanged -= OnHistoryChanged;
        if (_lanSyncService is not null)
        {
            _lanSyncService.PeersChanged -= OnLanPeersChanged;
            _lanSyncService.SyncErrorOccurred -= OnLanSyncErrorOccurred;
        }

        if (_appUpdateService is not null)
        {
            _appUpdateService.UpdateCheckCompleted -= OnUpdateCheckCompleted;
        }

        lock (_timerLock)
        {
            _clearConfirmTimer?.Dispose();
            _clearConfirmTimer = null;
        }
    }
}
