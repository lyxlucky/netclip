using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Logging;

namespace NetClip.App.ViewModels;

public sealed partial class SettingsViewModel
{
    // --- Tab 6: Storage & Maintenance (Screen 06/14) ---
    [ObservableProperty] private string _databaseSizeDisplay = "0.0 MB";
    [ObservableProperty] private string _databaseCountSubtitle = "含 0 条剪辑记录";
    [ObservableProperty] private string _imageCacheSizeDisplay = "0.0 MB";
    [ObservableProperty] private string _imageCacheCountSubtitle = "0 张 PNG/DIB 截图";
    [ObservableProperty] private string _urlPreviewCacheSizeDisplay = "0 B";
    [ObservableProperty] private string _urlPreviewCacheCountSubtitle = "0 条网页预览缓存";
    [ObservableProperty] private string _pinnedCountDisplay = "0 条";

    private string _committedDatabaseFilePath = string.Empty;
    private string? _committedConfiguredPointerValue;
    private string? _pendingOverwriteMigrateTarget;

    [ObservableProperty] private string _databaseFilePath = string.Empty;

    partial void OnDatabaseFilePathChanged(string value)
    {
        if (IsConfirmingOverwriteMigrateDb)
        {
            IsConfirmingOverwriteMigrateDb = false;
            _pendingOverwriteMigrateTarget = null;
        }

        ReevaluateDatabasePathInputState();
        if (!_suppressDirtyTracking)
        {
            RecomputeDirtyState();
        }
    }

    public bool IsPortableMode => _storagePaths.IsPortableMode;
    public bool CanEditDatabasePath => !IsPortableMode && !IsMaintenanceBusy;
    public bool CanMigrateDatabasePath => !IsPortableMode && !IsMaintenanceBusy;
    public string MigrateDatabaseButtonLabel => HasDatabasePathInputChanges ? "迁移数据并切换" : "迁移路径...";
    public string MigrateDatabaseTooltip => IsPortableMode
        ? "当前处于便携模式 (portable.flag)，数据目录固定跟随程序目录，不支持迁移。"
        : HasDatabasePathInputChanges
            ? "将当前 SQLite 数据库与图片缓存安全在线备份至上方自定义路径并切换（重启后生效）"
            : "选择新目录或自定义 .db 路径，将当前数据库与图片缓存安全迁移至新位置（重启后生效）";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingDatabasePathChange))]
    [NotifyPropertyChangedFor(nameof(PendingDatabasePathBannerText))]
    [NotifyPropertyChangedFor(nameof(CanResetDatabasePathToDefault))]
    [NotifyPropertyChangedFor(nameof(IsUsingCustomDatabasePath))]
    [NotifyPropertyChangedFor(nameof(IsUsingDefaultDatabasePath))]
    [NotifyPropertyChangedFor(nameof(StorageModeBadgeText))]
    private string? _pendingDatabaseFilePath;

    public bool HasPendingDatabasePathChange => !string.IsNullOrWhiteSpace(PendingDatabaseFilePath);
    public string PendingDatabasePathBannerText => HasPendingDatabasePathChange
        ? $"新数据库路径已就绪：{PendingDatabaseFilePath}（当前会话仍运行于 {_storagePaths.DatabasePath}，重启 NetClip 后切换生效）"
        : string.Empty;

    public bool IsUsingCustomDatabasePath =>
        !IsPortableMode &&
        (!StoragePathResolver.IsSamePath(GetEffectiveCommittedDatabasePath(), GetDefaultDatabasePath()) ||
         !string.IsNullOrWhiteSpace(_committedConfiguredPointerValue));

    public bool IsUsingDefaultDatabasePath => !IsPortableMode && !IsUsingCustomDatabasePath;

    public string StorageModeBadgeText => IsPortableMode
        ? "便携模式 (portable.flag)"
        : IsUsingCustomDatabasePath
            ? "自定义路径"
            : "默认路径";

    public bool CanResetDatabasePathToDefault =>
        !IsPortableMode &&
        (!StoragePathResolver.IsSamePath(GetEffectiveCommittedDatabasePath(), GetDefaultDatabasePath()) ||
         !string.IsNullOrWhiteSpace(_committedConfiguredPointerValue));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApplyCustomDatabasePath))]
    [NotifyPropertyChangedFor(nameof(MigrateDatabaseButtonLabel))]
    [NotifyPropertyChangedFor(nameof(MigrateDatabaseTooltip))]
    private bool _hasDatabasePathInputChanges;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApplyCustomDatabasePath))]
    private bool _isDatabasePathInvalid;

    [ObservableProperty] private string _databasePathValidationError = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDatabasePathHint))]
    private string _databasePathHintText = string.Empty;

    public bool HasDatabasePathHint => !IsDatabasePathInvalid && !string.IsNullOrWhiteSpace(DatabasePathHintText);

    public bool CanApplyCustomDatabasePath =>
        !IsPortableMode &&
        !IsMaintenanceBusy &&
        HasDatabasePathInputChanges &&
        !IsDatabasePathInvalid;

    [ObservableProperty] private bool _isConfirmingOverwriteMigrateDb;
    [ObservableProperty] private string _confirmOverwriteMigratePrompt = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MaxHistoryItemsInput))]
    [NotifyPropertyChangedFor(nameof(IsQuotaTightenedWarningVisible))]
    [NotifyPropertyChangedFor(nameof(QuotaTightenedWarningText))]
    private int _maxHistoryItems = 5000;

    public decimal? MaxHistoryItemsInput
    {
        get => MaxHistoryItems;
        set { if (value.HasValue) MaxHistoryItems = Math.Clamp((int)Math.Round(value.Value), AppSettings.MinMaxHistoryItems, AppSettings.MaxAllowedHistoryItems); }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoExpireDaysInput))]
    [NotifyPropertyChangedFor(nameof(IsQuotaTightenedWarningVisible))]
    [NotifyPropertyChangedFor(nameof(QuotaTightenedWarningText))]
    private int _autoExpireDays = 30;

    public decimal? AutoExpireDaysInput
    {
        get => AutoExpireDays;
        set { if (value.HasValue) AutoExpireDays = Math.Clamp((int)Math.Round(value.Value), 0, 3650); }
    }

    public bool IsQuotaTightenedWarningVisible =>
        MaxHistoryItems < _savedSnapshot.MaxHistoryItems ||
        (AutoExpireDays > 0 && (_savedSnapshot.AutoExpireDays == 0 || AutoExpireDays < _savedSnapshot.AutoExpireDays));

    public string QuotaTightenedWarningText =>
        "提示：保存后将立即按新配额清理超出保留上限或已过期的非置顶记录（置顶与永不清理项不受影响）。";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MaxClipSizeMBInput))]
    private int _maxClipSizeMB = 50;

    public decimal? MaxClipSizeMBInput
    {
        get => MaxClipSizeMB;
        set { if (value.HasValue) MaxClipSizeMB = Math.Clamp((int)Math.Round(value.Value), AppSettings.MinMaxClipSizeMB, AppSettings.MaxAllowedClipSizeMB); }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UrlPreviewCacheTtlDaysInput))]
    private int _urlPreviewCacheTtlDays = 7;

    public decimal? UrlPreviewCacheTtlDaysInput
    {
        get => UrlPreviewCacheTtlDays;
        set { if (value.HasValue) UrlPreviewCacheTtlDays = Math.Clamp((int)Math.Round(value.Value), 1, 90); }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UrlPreviewMaxCacheMBInput))]
    private int _urlPreviewMaxCacheMB = 50;

    public decimal? UrlPreviewMaxCacheMBInput
    {
        get => UrlPreviewMaxCacheMB;
        set { if (value.HasValue) UrlPreviewMaxCacheMB = Math.Clamp((int)Math.Round(value.Value), 10, 500); }
    }

    [ObservableProperty] private string _urlPreviewCacheSummaryDisplay = "URL 预览缓存: 0 条 · 0 B";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotMaintenanceBusy))]
    [NotifyPropertyChangedFor(nameof(CanEditDatabasePath))]
    [NotifyPropertyChangedFor(nameof(CanMigrateDatabasePath))]
    [NotifyPropertyChangedFor(nameof(CanApplyCustomDatabasePath))]
    private bool _isMaintenanceBusy;

    public bool IsNotMaintenanceBusy => !IsMaintenanceBusy;

    [ObservableProperty] private string _maintenanceBusyMessage = string.Empty;

    // --- Tab 6: Diagnostics & Logging ---
    public IReadOnlyList<string> LogLevelOptions { get; } =
    [
        "仅警告 (Warning)",
        "标准 (Information · 推荐)",
        "调试 (Debug · 排障)",
        "追踪 (Trace · 详尽)"
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDebugLogSelected))]
    private int _selectedLogLevelIndex = (int)AppLogLevelOption.Information;

    public bool IsDebugLogSelected => SelectedLogLevelIndex >= (int)AppLogLevelOption.Debug;

    [ObservableProperty] private bool _autoRevertDebugLogAfter30Min = true;
    [ObservableProperty] private bool _enableStructuredJsonLog;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogRetentionDaysInput))]
    private int _logRetentionDays = 14;

    public decimal? LogRetentionDaysInput
    {
        get => LogRetentionDays;
        set { if (value.HasValue) LogRetentionDays = Math.Clamp((int)Math.Round(value.Value), 1, 365); }
    }

    [ObservableProperty] private string _logStorageSummaryDisplay = "logs/ · 0 个文件 · 0 B";

    public bool IsLogLevelOverriddenByStartup => _loggingControl.IsLevelOverriddenByStartup;
    public bool IsLogLevelSelectorEnabled => !IsLogLevelOverriddenByStartup;

    public string EffectiveLogStatusBadge
    {
        get
        {
            var level = _loggingControl.EffectiveLevel;
            var source = _loggingControl.EffectiveLevelSource;
            if (_loggingControl.IsLevelOverriddenByStartup)
            {
                var srcLabel = source == LogLevelSource.CommandLine ? "CLI 覆盖" : "环境变量覆盖";
                return $"{srcLabel}: {level}";
            }

            if (level >= AppLogLevelOption.Debug && _loggingControl.DebugAutoRevertAtUtc is { } revertAt)
            {
                var remainingMin = Math.Max(1, (int)Math.Ceiling((revertAt - DateTimeOffset.UtcNow).TotalMinutes));
                return $"{level} · 约 {remainingMin} 分钟后自动降回";
            }

            if (source == LogLevelSource.AutoReverted)
            {
                return $"当前生效: {level}（已自动降回）";
            }

            return $"当前生效: {level}";
        }
    }

    public string LogLevelOverrideNoticeText => IsLogLevelOverriddenByStartup
        ? $"当前日志级别正由{(_loggingControl.EffectiveLevelSource == LogLevelSource.CommandLine ? "命令行参数 (--log-level)" : "环境变量 (NETCLIP_LOG_LEVEL)")}强制覆盖为 {_loggingControl.EffectiveLevel}，此处修改将在移除启动覆盖后生效。"
        : string.Empty;

    private void OnLoggingControlStateChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        if (_loggingControl.EffectiveLevelSource == LogLevelSource.AutoReverted &&
            SelectedLogLevelIndex >= (int)AppLogLevelOption.Debug)
        {
            var prevSuppress = _suppressDirtyTracking;
            _suppressDirtyTracking = true;
            try
            {
                SelectedLogLevelIndex = (int)AppLogLevelOption.Information;
                _savedSnapshot = _savedSnapshot with { LogLevel = AppLogLevelOption.Information };
                _draftBaseSettings = _draftBaseSettings with { LogLevel = AppLogLevelOption.Information };
            }
            finally
            {
                _suppressDirtyTracking = prevSuppress;
            }
        }

        RefreshLoggingRuntimeBadges();
    }

    public void RefreshLoggingRuntimeBadges()
    {
        OnPropertyChanged(nameof(IsLogLevelOverriddenByStartup));
        OnPropertyChanged(nameof(IsLogLevelSelectorEnabled));
        OnPropertyChanged(nameof(EffectiveLogStatusBadge));
        OnPropertyChanged(nameof(LogLevelOverrideNoticeText));
    }

    private string GetDefaultDatabasePath() =>
        StoragePathResolver.GetDefaultDatabasePath(_storagePaths.StoragePointerDirectory);

    private string GetEffectiveCommittedDatabasePath() =>
        !string.IsNullOrWhiteSpace(_committedDatabaseFilePath)
            ? _committedDatabaseFilePath
            : !string.IsNullOrWhiteSpace(PendingDatabaseFilePath)
                ? PendingDatabaseFilePath!
                : _storagePaths.DatabasePath;

    private void InitializeDatabasePathState()
    {
        var (pendingPath, pendingPointer) = StoragePathResolver.ReadPendingDatabasePathChange(_storagePaths);
        PendingDatabaseFilePath = pendingPath;
        _committedDatabaseFilePath = !string.IsNullOrWhiteSpace(pendingPath)
            ? pendingPath
            : _storagePaths.DatabasePath;
        _committedConfiguredPointerValue = !string.IsNullOrWhiteSpace(pendingPath)
            ? pendingPointer
            : _storagePaths.ConfiguredCustomDatabasePath;

        var prevSuppress = _suppressDirtyTracking;
        _suppressDirtyTracking = true;
        try
        {
            DatabaseFilePath = _committedDatabaseFilePath;
        }
        finally
        {
            _suppressDirtyTracking = prevSuppress;
        }

        ReevaluateDatabasePathInputState();
        NotifyDatabasePathModeProperties();
    }

    private void NotifyDatabasePathModeProperties()
    {
        OnPropertyChanged(nameof(CanResetDatabasePathToDefault));
        OnPropertyChanged(nameof(IsUsingCustomDatabasePath));
        OnPropertyChanged(nameof(IsUsingDefaultDatabasePath));
        OnPropertyChanged(nameof(StorageModeBadgeText));
        OnPropertyChanged(nameof(HasDatabasePathHint));
        OnPropertyChanged(nameof(MigrateDatabaseButtonLabel));
        OnPropertyChanged(nameof(MigrateDatabaseTooltip));
    }

    private void ReevaluateDatabasePathInputState()
    {
        if (IsPortableMode)
        {
            HasDatabasePathInputChanges = false;
            IsDatabasePathInvalid = false;
            DatabasePathValidationError = string.Empty;
            DatabasePathHintText = "便携模式已启用（程序目录存在 portable.flag），数据固定保存在便携 data\\ 目录下；删除该标记文件并重启后即可自定义路径。";
            OnPropertyChanged(nameof(HasDatabasePathHint));
            return;
        }

        var committedDb = GetEffectiveCommittedDatabasePath();
        if (!StoragePathResolver.TryResolveCustomDatabaseTarget(DatabaseFilePath, out var target, out var resolveError) ||
            target is null)
        {
            HasDatabasePathInputChanges = true;
            IsDatabasePathInvalid = true;
            DatabasePathValidationError = resolveError;
            DatabasePathHintText = string.Empty;
            OnPropertyChanged(nameof(HasDatabasePathHint));
            return;
        }

        var root = Path.GetPathRoot(target.DataDirectory);
        var isLocalDriveRoot = !string.IsNullOrWhiteSpace(root) &&
                               root.Length >= 2 &&
                               char.IsLetter(root[0]) &&
                               root[1] == ':';
        if (isLocalDriveRoot && !Directory.Exists(root))
        {
            HasDatabasePathInputChanges = true;
            IsDatabasePathInvalid = true;
            DatabasePathValidationError = $"磁盘驱动器 {root} 不存在或未就绪，请检查路径。";
            DatabasePathHintText = string.Empty;
            OnPropertyChanged(nameof(HasDatabasePathHint));
            return;
        }

        var isSameAsCommitted = target.UsesEnvironmentVariables
            ? string.Equals(target.RawInput, _committedConfiguredPointerValue, StringComparison.OrdinalIgnoreCase)
            : StoragePathResolver.IsSamePath(target.DatabasePath, committedDb);

        HasDatabasePathInputChanges = !isSameAsCommitted;

        if (!isSameAsCommitted)
        {
            if (isLocalDriveRoot && File.Exists(target.DatabasePath))
            {
                if (!StoragePathResolver.ValidateExistingSqliteFile(target.DatabasePath, out var sqliteErr))
                {
                    IsDatabasePathInvalid = true;
                    DatabasePathValidationError = sqliteErr;
                    DatabasePathHintText = string.Empty;
                    OnPropertyChanged(nameof(HasDatabasePathHint));
                    return;
                }

                long existingBytes = 0;
                try { existingBytes = new FileInfo(target.DatabasePath).Length; } catch { }

                IsDatabasePathInvalid = false;
                DatabasePathValidationError = string.Empty;
                DatabasePathHintText = StoragePathResolver.IsSamePath(target.DatabasePath, _storagePaths.DatabasePath)
                    ? "将取消待重启的路径变更，继续使用当前运行中的数据库。"
                    : $"检测到已有 SQLite 数据库（{ImageInspectionHelper.FormatBytes(existingBytes)}）：{target.DatabasePath}。点「仅切换路径」可直接加载不覆盖；点「迁移数据并切换」将确认后覆盖目标文件。";
                OnPropertyChanged(nameof(HasDatabasePathHint));
                return;
            }

            IsDatabasePathInvalid = false;
            DatabasePathValidationError = string.Empty;
            DatabasePathHintText = StoragePathResolver.IsSamePath(target.DatabasePath, _storagePaths.DatabasePath)
                ? "将取消待重启的路径变更，继续使用当前运行中的数据库。"
                : $"目标位置尚无数据库：{target.DatabasePath}。推荐点「迁移数据并切换」保留当前历史与截图；点「仅切换路径」将在重启后新建空库。";
            OnPropertyChanged(nameof(HasDatabasePathHint));
            return;
        }

        IsDatabasePathInvalid = false;
        DatabasePathValidationError = string.Empty;
        DatabasePathHintText = !string.IsNullOrWhiteSpace(_committedConfiguredPointerValue) &&
                               _committedConfiguredPointerValue.Contains('%', StringComparison.Ordinal)
            ? $"当前环境变量模板：{_committedConfiguredPointerValue} · 图片缓存自动关联同级 images\\ 目录。"
            : "支持直接输入或选择自定义 .db / .sqlite 文件路径、目录路径及环境变量（如 %OneDrive%\\NetClip\\netclip.db），图片缓存将自动关联同级 images\\ 目录。";
        OnPropertyChanged(nameof(HasDatabasePathHint));
    }

    public void SetCustomDatabasePathDraft(string pickedPath)
    {
        if (IsPortableMode || string.IsNullOrWhiteSpace(pickedPath))
        {
            return;
        }

        DatabaseFilePath = pickedPath;
        if (IsDatabasePathInvalid)
        {
            SetStatus(DatabasePathValidationError, SettingsStatusSeverity.Error);
        }
        else if (HasDatabasePathInputChanges)
        {
            SetStatus("已填入自定义数据库路径，请点击「迁移数据并切换」或「仅切换路径」（也可点底部「应用 / 保存并关闭」）。", SettingsStatusSeverity.Info);
        }
    }

    public async Task RefreshStorageKpiMetricsAsync()
    {
        var stats = await _historyService.GetStatsAsync();
        var dbBytes = await _historyService.GetDatabaseSizeBytesAsync();
        DatabaseSizeDisplay = ImageInspectionHelper.FormatBytes(dbBytes);
        DatabaseCountSubtitle = $"含 {stats.TotalCount:N0} 条剪辑记录";
        ImageCacheSizeDisplay = ImageInspectionHelper.FormatBytes(stats.ImageCacheBytes);
        ImageCacheCountSubtitle = $"{stats.ImageCount:N0} 张 PNG/DIB 截图";
        PinnedCountDisplay = $"{stats.PinnedCount:N0} 条";
        if (!HasDatabasePathInputChanges)
        {
            var prevSuppress = _suppressDirtyTracking;
            _suppressDirtyTracking = true;
            try
            {
                DatabaseFilePath = GetEffectiveCommittedDatabasePath();
            }
            finally
            {
                _suppressDirtyTracking = prevSuppress;
            }

            ReevaluateDatabasePathInputState();
        }

        await RefreshUrlPreviewCacheStatsAsync();
    }

    private async Task RefreshUrlPreviewCacheStatsAsync()
    {
        try
        {
            var cacheStats = await _urlPreviewService.GetCacheStatsAsync();
            UrlPreviewCacheSizeDisplay = ImageInspectionHelper.FormatBytes(cacheStats.TotalBytes);
            UrlPreviewCacheCountSubtitle = $"{cacheStats.EntryCount:N0} 条网页预览缓存";
            UrlPreviewCacheSummaryDisplay = $"URL 预览缓存: {cacheStats.EntryCount:N0} 条 · {UrlPreviewCacheSizeDisplay}";
        }
        catch
        {
            UrlPreviewCacheSizeDisplay = "0 B";
            UrlPreviewCacheCountSubtitle = "0 条网页预览缓存";
            UrlPreviewCacheSummaryDisplay = "URL 预览缓存: 0 条 · 0 B";
        }
    }

    private void RefreshLogStorageSummary()
    {
        var summary = _loggingControl.GetLogStorageSummary();
        if (string.IsNullOrWhiteSpace(summary.LogsDirectory) && !string.IsNullOrWhiteSpace(_storagePaths.LogsDirectory) && Directory.Exists(_storagePaths.LogsDirectory))
        {
            var files = Directory.GetFiles(_storagePaths.LogsDirectory, "netclip-*.*")
                .Where(f => f.EndsWith(".log", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".clef", StringComparison.OrdinalIgnoreCase))
                .Select(f => new FileInfo(f))
                .ToArray();
            summary = new LogStorageSummary(_storagePaths.LogsDirectory, files.Length, files.Sum(f => f.Length));
        }

        LogStorageSummaryDisplay = $"logs/ · {summary.FileCount} 个文件 · 共 {ImageInspectionHelper.FormatBytes(summary.TotalBytes)}";
    }

    [RelayCommand]
    private void OpenDatabaseFolder()
    {
        string? dir = null;
        if (!string.IsNullOrWhiteSpace(DatabaseFilePath) &&
            StoragePathResolver.TryResolveCustomDatabaseTarget(DatabaseFilePath, out var target, out _) &&
            target is not null &&
            Directory.Exists(target.DataDirectory))
        {
            dir = target.DataDirectory;
        }

        if (string.IsNullOrWhiteSpace(dir))
        {
            var preferredPath = GetEffectiveCommittedDatabasePath();
            dir = Path.GetDirectoryName(preferredPath);
        }

        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            dir = Path.GetDirectoryName(_storagePaths.DatabasePath);
        }

        if (!string.IsNullOrWhiteSpace(dir))
        {
            if (!ShellFileHelper.OpenDirectory(dir, out var error) && !string.IsNullOrWhiteSpace(error))
            {
                SetStatus(error, SettingsStatusSeverity.Error);
            }
        }
    }

    [RelayCommand]
    private void RevertDatabasePathInput()
    {
        IsConfirmingOverwriteMigrateDb = false;
        _pendingOverwriteMigrateTarget = null;
        var prevSuppress = _suppressDirtyTracking;
        _suppressDirtyTracking = true;
        try
        {
            DatabaseFilePath = GetEffectiveCommittedDatabasePath();
        }
        finally
        {
            _suppressDirtyTracking = prevSuppress;
        }

        ReevaluateDatabasePathInputState();
        RecomputeDirtyState();
        SetStatus("已撤销未应用的自定义数据库路径输入。", SettingsStatusSeverity.Info);
    }

    [RelayCommand]
    private async Task ApplyCustomDatabasePathAsync()
    {
        if (IsMaintenanceBusy)
        {
            return;
        }

        await CommitCustomDatabasePathCoreAsync(DatabaseFilePath, emitStatusBanner: true);
    }

    internal async Task<CustomDatabasePathUpdateResult> CommitCustomDatabasePathCoreAsync(
        string rawTargetPath,
        bool emitStatusBanner)
    {
        if (IsPortableMode)
        {
            var portableRes = new CustomDatabasePathUpdateResult(
                false,
                _storagePaths.DatabasePath,
                false,
                false,
                false,
                "当前处于便携模式（portable.flag），不支持自定义数据库路径。");
            if (emitStatusBanner)
            {
                SetStatus(portableRes.Message, SettingsStatusSeverity.Warning);
            }

            return portableRes;
        }

        IsConfirmingOverwriteMigrateDb = false;
        _pendingOverwriteMigrateTarget = null;
        IsMaintenanceBusy = true;
        MaintenanceBusyMessage = "正在校验并保存自定义数据库路径...";
        try
        {
            var configuredPointer = StoragePathResolver.TryResolveCustomDatabaseTarget(rawTargetPath, out var parsedTarget, out _) &&
                                    parsedTarget is not null
                ? parsedTarget.ConfiguredPointerValue
                : rawTargetPath.Trim();

            var result = await StoragePathResolver.ConfigureCustomDatabasePathAsync(
                _storagePaths,
                rawTargetPath,
                _storagePaths.StoragePointerDirectory);

            if (result.Succeeded)
            {
                PendingDatabaseFilePath = result.RequiresRestart ? result.TargetDatabasePath : null;
                _committedDatabaseFilePath = result.TargetDatabasePath;
                _committedConfiguredPointerValue = result.IsResetToDefault ? null : configuredPointer;

                var prevSuppress = _suppressDirtyTracking;
                _suppressDirtyTracking = true;
                try
                {
                    DatabaseFilePath = result.TargetDatabasePath;
                }
                finally
                {
                    _suppressDirtyTracking = prevSuppress;
                }

                ReevaluateDatabasePathInputState();
                NotifyDatabasePathModeProperties();
                RecomputeDirtyState();

                if (emitStatusBanner)
                {
                    SetStatus(result.Message, SettingsStatusSeverity.Success);
                }
            }
            else
            {
                IsDatabasePathInvalid = true;
                DatabasePathValidationError = result.Message;
                OnPropertyChanged(nameof(HasDatabasePathHint));
                if (emitStatusBanner)
                {
                    SetStatus(result.Message, SettingsStatusSeverity.Error);
                }
            }

            return result;
        }
        catch (Exception ex)
        {
            var errMsg = $"设置自定义数据库路径失败：{ex.Message}";
            IsDatabasePathInvalid = true;
            DatabasePathValidationError = errMsg;
            OnPropertyChanged(nameof(HasDatabasePathHint));
            if (emitStatusBanner)
            {
                SetStatus(errMsg, SettingsStatusSeverity.Error);
            }

            return new CustomDatabasePathUpdateResult(false, _storagePaths.DatabasePath, false, false, false, errMsg);
        }
        finally
        {
            IsMaintenanceBusy = false;
            MaintenanceBusyMessage = string.Empty;
        }
    }

    [RelayCommand]
    private void ResetDatabasePathToDefault()
    {
        if (IsPortableMode)
        {
            SetStatus("当前处于便携模式（portable.flag），无法恢复默认路径。", SettingsStatusSeverity.Warning);
            return;
        }

        IsConfirmingOverwriteMigrateDb = false;
        _pendingOverwriteMigrateTarget = null;
        StoragePathResolver.SaveCustomDatabasePath(null, _storagePaths.StoragePointerDirectory);
        var defaultDb = GetDefaultDatabasePath();
        var requiresRestart = !StoragePathResolver.IsSamePath(defaultDb, _storagePaths.DatabasePath);
        PendingDatabaseFilePath = requiresRestart ? defaultDb : null;
        _committedDatabaseFilePath = defaultDb;
        _committedConfiguredPointerValue = null;

        var prevSuppress = _suppressDirtyTracking;
        _suppressDirtyTracking = true;
        try
        {
            DatabaseFilePath = defaultDb;
        }
        finally
        {
            _suppressDirtyTracking = prevSuppress;
        }

        ReevaluateDatabasePathInputState();
        NotifyDatabasePathModeProperties();
        RecomputeDirtyState();
        SetStatus(
            requiresRestart
                ? $"已恢复默认数据库路径（{defaultDb}），重启 NetClip 后生效。"
                : $"已恢复默认数据库路径（{defaultDb}，与当前运行路径一致，无需重启）。",
            SettingsStatusSeverity.Success);
    }

    [RelayCommand]
    private void RestartApplication()
    {
        RequestRestartApplication?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task CompactDatabaseAsync()
    {
        if (IsMaintenanceBusy) return;
        IsMaintenanceBusy = true;
        MaintenanceBusyMessage = "正在清理孤儿图片并压缩 SQLite 数据库 (VACUUM)...";
        try
        {
            var orphan = await _historyService.CleanupOrphanImagesAsync();
            var res = await _historyService.CompactDatabaseAsync();
            await RefreshDynamicMetricsAsync();
            SetStatus(
                $"数据库已压缩（释放 {ImageInspectionHelper.FormatBytes(res.ReclaimedBytes + orphan.ReclaimedBytes)}，清理孤儿图 {orphan.DeletedFileCount} 张）。",
                SettingsStatusSeverity.Success);
        }
        finally
        {
            IsMaintenanceBusy = false;
            MaintenanceBusyMessage = string.Empty;
        }
    }

    [RelayCommand]
    private void BeginClearUnpinned() => ConfirmingClearUnpinned = true;

    [RelayCommand]
    private void CancelClearUnpinned() => ConfirmingClearUnpinned = false;

    [RelayCommand]
    private async Task ConfirmClearUnpinnedAsync()
    {
        if (IsMaintenanceBusy) return;
        ConfirmingClearUnpinned = false;
        IsMaintenanceBusy = true;
        MaintenanceBusyMessage = "正在清空全部非置顶历史记录...";
        try
        {
            var deleted = await _historyService.ClearUnpinnedAsync();
            await RefreshDynamicMetricsAsync();
            SetStatus($"已清空 {deleted} 条非置顶历史记录。", SettingsStatusSeverity.Success);
        }
        finally
        {
            IsMaintenanceBusy = false;
            MaintenanceBusyMessage = string.Empty;
        }
    }

    public async Task ExportBackupNcbakAsync(string filePath)
    {
        if (IsMaintenanceBusy) return;
        IsMaintenanceBusy = true;
        MaintenanceBusyMessage = "正在打包导出全量剪贴板备份 (.ncbak)...";
        try
        {
            var count = await _dataTransferService.ExportZipAsync(filePath);
            SetStatus($"已导出全量备份 (.ncbak)，共 {count} 条剪辑记录。", SettingsStatusSeverity.Success);
        }
        finally
        {
            IsMaintenanceBusy = false;
            MaintenanceBusyMessage = string.Empty;
        }
    }

    public async Task RestoreBackupAsync(string filePath)
    {
        if (IsMaintenanceBusy) return;
        IsMaintenanceBusy = true;
        MaintenanceBusyMessage = "正在从备份包合并恢复剪贴板历史...";
        try
        {
            var res = await _dataTransferService.ImportAsync(filePath);
            await RefreshDynamicMetricsAsync();
            SetStatus($"已恢复备份：新增 {res.ImportedEntries} 条，跳过重复 {res.SkippedDuplicates} 条。", SettingsStatusSeverity.Success);
        }
        finally
        {
            IsMaintenanceBusy = false;
            MaintenanceBusyMessage = string.Empty;
        }
    }

    public async Task RequestMigrateCustomDatabasePathAsync(string? targetPathOverride = null)
    {
        if (IsMaintenanceBusy)
        {
            return;
        }

        if (_storagePaths.IsPortableMode)
        {
            SetStatus("当前处于便携模式（portable.flag），不支持迁移数据库路径。", SettingsStatusSeverity.Warning);
            return;
        }

        var rawTarget = !string.IsNullOrWhiteSpace(targetPathOverride)
            ? targetPathOverride
            : DatabaseFilePath;

        if (!StoragePathResolver.TryResolveCustomDatabaseTarget(rawTarget, out var target, out var resolveError) ||
            target is null)
        {
            IsDatabasePathInvalid = true;
            DatabasePathValidationError = resolveError;
            OnPropertyChanged(nameof(HasDatabasePathHint));
            SetStatus(resolveError, SettingsStatusSeverity.Error);
            return;
        }

        if (StoragePathResolver.IsSamePath(target.DatabasePath, _storagePaths.DatabasePath))
        {
            SetStatus("目标路径与当前数据库路径相同，无需迁移。", SettingsStatusSeverity.Warning);
            return;
        }

        if (File.Exists(target.DatabasePath))
        {
            long existingBytes = 0;
            try { existingBytes = new FileInfo(target.DatabasePath).Length; } catch { }
            _pendingOverwriteMigrateTarget = rawTarget;
            ConfirmOverwriteMigratePrompt =
                $"目标位置已存在文件（{ImageInspectionHelper.FormatBytes(existingBytes)}）：{target.DatabasePath}。继续迁移将覆盖该文件；如仅需直接加载已有数据库，请点击「仅切换路径」。";
            IsConfirmingOverwriteMigrateDb = true;
            SetStatus("目标位置已存在数据库文件，请确认是否覆盖并迁移。", SettingsStatusSeverity.Warning);
            return;
        }

        await MigrateDatabasePathAsync(rawTarget);
    }

    [RelayCommand]
    private void CancelOverwriteMigrateDb()
    {
        IsConfirmingOverwriteMigrateDb = false;
        _pendingOverwriteMigrateTarget = null;
        if (StatusSeverity == SettingsStatusSeverity.Warning)
        {
            SetStatus(string.Empty, SettingsStatusSeverity.Info);
        }
    }

    [RelayCommand]
    private async Task ConfirmOverwriteMigrateDbAsync()
    {
        var target = _pendingOverwriteMigrateTarget;
        IsConfirmingOverwriteMigrateDb = false;
        _pendingOverwriteMigrateTarget = null;
        if (!string.IsNullOrWhiteSpace(target))
        {
            await MigrateDatabasePathAsync(target);
        }
    }

    public async Task MigrateDatabasePathAsync(string targetFolder)
    {
        if (string.IsNullOrWhiteSpace(targetFolder) || IsMaintenanceBusy)
        {
            return;
        }

        if (_storagePaths.IsPortableMode)
        {
            SetStatus("当前处于便携模式（portable.flag），不支持迁移数据库路径。", SettingsStatusSeverity.Warning);
            return;
        }

        IsConfirmingOverwriteMigrateDb = false;
        _pendingOverwriteMigrateTarget = null;
        IsMaintenanceBusy = true;
        MaintenanceBusyMessage = "正在在线备份并迁移数据库与图片缓存...";
        try
        {
            SetStatus("正在备份并迁移数据库与图片缓存...", SettingsStatusSeverity.Info);
            var parsedOk = StoragePathResolver.TryResolveCustomDatabaseTarget(targetFolder, out var parsedTarget, out _);
            var result = await StoragePathResolver.MigrateStorageDataAsync(
                _storagePaths,
                targetFolder,
                _storagePaths.StoragePointerDirectory);
            if (result.Succeeded)
            {
                var defaultDb = GetDefaultDatabasePath();
                var isResetToDefault = parsedOk && parsedTarget is not null &&
                                       !parsedTarget.UsesEnvironmentVariables &&
                                       StoragePathResolver.IsSamePath(result.TargetDatabasePath, defaultDb);
                PendingDatabaseFilePath = StoragePathResolver.IsSamePath(result.TargetDatabasePath, _storagePaths.DatabasePath)
                    ? null
                    : result.TargetDatabasePath;
                _committedDatabaseFilePath = result.TargetDatabasePath;
                _committedConfiguredPointerValue = isResetToDefault
                    ? null
                    : (parsedOk && parsedTarget is not null ? parsedTarget.ConfiguredPointerValue : result.TargetDatabasePath);

                var prevSuppress = _suppressDirtyTracking;
                _suppressDirtyTracking = true;
                try
                {
                    DatabaseFilePath = result.TargetDatabasePath;
                }
                finally
                {
                    _suppressDirtyTracking = prevSuppress;
                }

                ReevaluateDatabasePathInputState();
                NotifyDatabasePathModeProperties();
                RecomputeDirtyState();
            }

            SetStatus(result.Message, result.Succeeded ? SettingsStatusSeverity.Success : SettingsStatusSeverity.Warning);
        }
        catch (Exception ex)
        {
            SetStatus($"迁移数据库路径失败：{ex.Message}", SettingsStatusSeverity.Error);
        }
        finally
        {
            IsMaintenanceBusy = false;
            MaintenanceBusyMessage = string.Empty;
        }
    }

    [RelayCommand]
    private async Task ClearUrlPreviewCacheAsync()
    {
        if (IsMaintenanceBusy) return;
        IsMaintenanceBusy = true;
        MaintenanceBusyMessage = "正在清空 URL 预览缓存与本地缩略图...";
        try
        {
            await _urlPreviewService.ClearCacheAsync();
            await RefreshUrlPreviewCacheStatsAsync();
            SetStatus("已清空全部 URL 预览缓存记录与本地缩略图文件。", SettingsStatusSeverity.Success);
            StatusFeedback?.Invoke(this, "已清空 URL 预览缓存");
        }
        catch (Exception ex)
        {
            SetStatus($"清空 URL 预览缓存失败：{ex.Message}", SettingsStatusSeverity.Error);
        }
        finally
        {
            IsMaintenanceBusy = false;
            MaintenanceBusyMessage = string.Empty;
        }
    }

    [RelayCommand]
    private void OpenLogsDirectory()
    {
        var logsDir = !string.IsNullOrWhiteSpace(_loggingControl.LogsDirectory)
            ? _loggingControl.LogsDirectory
            : _storagePaths.LogsDirectory;
        if (!string.IsNullOrWhiteSpace(logsDir))
        {
            Directory.CreateDirectory(logsDir);
            if (!ShellFileHelper.OpenDirectory(logsDir, out var error) && !string.IsNullOrWhiteSpace(error))
            {
                SetStatus(error, SettingsStatusSeverity.Error);
            }
        }
    }

    [RelayCommand]
    private void CleanupHistoricalLogs()
    {
        var deleted = _loggingControl.CleanupHistoricalLogs();
        RefreshLogStorageSummary();
        SetStatus(
            deleted > 0
                ? $"已清理 {deleted} 个历史日志文件（当前活跃日志已保留）"
                : "当前无历史日志文件可清理",
            deleted > 0 ? SettingsStatusSeverity.Success : SettingsStatusSeverity.Info);
    }

    public async Task ExportDiagnosticsBundleAsync(string outputZipPath)
    {
        if (IsMaintenanceBusy) return;
        IsMaintenanceBusy = true;
        MaintenanceBusyMessage = "正在采集并打包脱敏诊断信息 (.zip)...";
        try
        {
            var stats = await _historyService.GetStatsAsync();
            var dbBytes = await _historyService.GetDatabaseSizeBytesAsync();
            var peers = await _lanSyncService.GetPeersAsync();
            var urlCacheStats = await _urlPreviewService.GetCacheStatsAsync();
            var svc = new DiagnosticsBundleService(AppLoggerHub.CreateLogger<DiagnosticsBundleService>());
            var result = await svc.ExportBundleAsync(
                outputZipPath,
                _storagePaths,
                _historyService.CurrentSettings,
                stats,
                dbBytes,
                _lanSyncService.IsRunning,
                peers.Count,
                _activeHotkeyConflictCount,
                _loggingControl,
                urlPreviewCacheEntries: urlCacheStats.EntryCount,
                urlPreviewCacheBytes: urlCacheStats.TotalBytes);
            var bundleMsg = $"已导出脱敏诊断包（含 {result.IncludedLogFiles} 个日志，{ImageInspectionHelper.FormatBytes(result.BundleBytes)}）";
            SetStatus(bundleMsg, SettingsStatusSeverity.Success);
            StatusFeedback?.Invoke(this, bundleMsg);
        }
        finally
        {
            IsMaintenanceBusy = false;
            MaintenanceBusyMessage = string.Empty;
        }
    }
}
