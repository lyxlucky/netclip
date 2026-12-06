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
    [ObservableProperty] private string _databaseFilePath = string.Empty;

    public bool IsPortableMode => _storagePaths.IsPortableMode;
    public bool CanMigrateDatabasePath => !IsPortableMode && !IsMaintenanceBusy;
    public string MigrateDatabaseTooltip => IsPortableMode
        ? "当前处于便携模式 (portable.flag)，数据目录固定跟随程序目录，不支持迁移。"
        : "将 SQLite 数据库与图片缓存安全迁移至新目录（重启后生效）";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingDatabasePathChange))]
    [NotifyPropertyChangedFor(nameof(PendingDatabasePathBannerText))]
    [NotifyPropertyChangedFor(nameof(CanResetDatabasePathToDefault))]
    private string? _pendingDatabaseFilePath;

    public bool HasPendingDatabasePathChange => !string.IsNullOrWhiteSpace(PendingDatabaseFilePath);
    public string PendingDatabasePathBannerText => HasPendingDatabasePathChange
        ? $"新数据库路径已就绪：{PendingDatabaseFilePath}（重启 NetClip 后切换生效）"
        : string.Empty;
    public bool CanResetDatabasePathToDefault =>
        !IsPortableMode &&
        (!string.IsNullOrWhiteSpace(_storagePaths.ConfiguredCustomDatabasePath) ||
         (HasPendingDatabasePathChange &&
          !string.Equals(PendingDatabaseFilePath, Path.Combine(SqliteConnectionFactory.GetDefaultDataDirectory(), "netclip.db"), StringComparison.OrdinalIgnoreCase)));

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
    [NotifyPropertyChangedFor(nameof(CanMigrateDatabasePath))]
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

    public async Task RefreshStorageKpiMetricsAsync()
    {
        var stats = await _historyService.GetStatsAsync();
        var dbBytes = await _historyService.GetDatabaseSizeBytesAsync();
        DatabaseSizeDisplay = ImageInspectionHelper.FormatBytes(dbBytes);
        DatabaseCountSubtitle = $"含 {stats.TotalCount:N0} 条剪辑记录";
        ImageCacheSizeDisplay = ImageInspectionHelper.FormatBytes(stats.ImageCacheBytes);
        ImageCacheCountSubtitle = $"{stats.ImageCount:N0} 张 PNG/DIB 截图";
        PinnedCountDisplay = $"{stats.PinnedCount:N0} 条";
        DatabaseFilePath = !string.IsNullOrWhiteSpace(PendingDatabaseFilePath)
            ? PendingDatabaseFilePath!
            : _storagePaths.DatabasePath;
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
        var preferredPath = !string.IsNullOrWhiteSpace(DatabaseFilePath)
            ? DatabaseFilePath
            : _storagePaths.DatabasePath;
        var dir = Path.GetDirectoryName(preferredPath);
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
    private void ResetDatabasePathToDefault()
    {
        if (IsPortableMode)
        {
            SetStatus("当前处于便携模式（portable.flag），无法恢复默认路径。", SettingsStatusSeverity.Warning);
            return;
        }

        StoragePathResolver.SaveCustomDatabasePath(null);
        var defaultDb = Path.Combine(SqliteConnectionFactory.GetDefaultDataDirectory(), "netclip.db");
        PendingDatabaseFilePath = defaultDb;
        DatabaseFilePath = defaultDb;
        SetStatus($"已恢复默认数据库路径（{defaultDb}），重启 NetClip 后生效。", SettingsStatusSeverity.Success);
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

        IsMaintenanceBusy = true;
        MaintenanceBusyMessage = "正在在线备份并迁移数据库与图片缓存...";
        try
        {
            SetStatus("正在备份并迁移数据库与图片缓存...", SettingsStatusSeverity.Info);
            var result = await StoragePathResolver.MigrateStorageDataAsync(_storagePaths, targetFolder);
            if (result.Succeeded)
            {
                PendingDatabaseFilePath = result.TargetDatabasePath;
                DatabaseFilePath = result.TargetDatabasePath;
            }

            SetStatus(result.Message, result.Succeeded ? SettingsStatusSeverity.Success : SettingsStatusSeverity.Warning);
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
