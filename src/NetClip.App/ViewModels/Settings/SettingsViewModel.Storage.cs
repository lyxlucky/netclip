using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Localization;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Logging;

namespace NetClip.App.ViewModels;

public sealed partial class SettingsViewModel
{
    // --- Tab 6: Storage & Maintenance (Screen 06/14) ---
    private long _lastDbTotalCount;
    private long _lastImageCount;
    private long _lastPinnedCount;
    private int _lastUrlCacheEntryCount;
    private long _lastUrlCacheTotalBytes;

    [ObservableProperty] private string _databaseSizeDisplay = "0.0 MB";
    [ObservableProperty] private string _databaseCountSubtitle = Loc.F(LKeys.Settings_Storage_DbCountSubtitle, "0");
    [ObservableProperty] private string _imageCacheSizeDisplay = "0.0 MB";
    [ObservableProperty] private string _imageCacheCountSubtitle = Loc.F(LKeys.Settings_Storage_ImageCacheSubtitle, "0");
    [ObservableProperty] private string _urlPreviewCacheSizeDisplay = "0 B";
    [ObservableProperty] private string _urlPreviewCacheCountSubtitle = Loc.F(LKeys.Settings_Storage_UrlCacheSubtitle, "0");
    [ObservableProperty] private string _pinnedCountDisplay = Loc.F(LKeys.Settings_Storage_PinnedCountDisplay, "0");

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
    public string MigrateDatabaseButtonLabel => HasDatabasePathInputChanges
        ? Loc.T(LKeys.Settings_Storage_MigrateBtnMove)
        : Loc.T(LKeys.Settings_Storage_MigrateBtnPick);
    public string MigrateDatabaseTooltip => IsPortableMode
        ? Loc.T(LKeys.Settings_Storage_MigrateTipPortable)
        : HasDatabasePathInputChanges
            ? Loc.T(LKeys.Settings_Storage_MigrateTipMove)
            : Loc.T(LKeys.Settings_Storage_MigrateTipPick);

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
        ? Loc.F(LKeys.Settings_Storage_PendingDbBanner, PendingDatabaseFilePath!, _storagePaths.DatabasePath)
        : string.Empty;

    public bool IsUsingCustomDatabasePath =>
        !IsPortableMode &&
        (!StoragePathResolver.IsSamePath(GetEffectiveCommittedDatabasePath(), GetDefaultDatabasePath()) ||
         !string.IsNullOrWhiteSpace(_committedConfiguredPointerValue));

    public bool IsUsingDefaultDatabasePath => !IsPortableMode && !IsUsingCustomDatabasePath;

    public string StorageModeBadgeText => IsPortableMode
        ? Loc.T(LKeys.Settings_Storage_BadgePortable)
        : IsUsingCustomDatabasePath
            ? Loc.T(LKeys.Settings_Storage_BadgeCustomPath)
            : Loc.T(LKeys.Settings_Storage_BadgeDefaultPath);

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
        Loc.T(LKeys.Settings_Storage_QuotaTightenedWarning);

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

    [ObservableProperty] private string _urlPreviewCacheSummaryDisplay = Loc.F(LKeys.Settings_Storage_UrlCacheSummary, "0", "0 B");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotMaintenanceBusy))]
    [NotifyPropertyChangedFor(nameof(CanEditDatabasePath))]
    [NotifyPropertyChangedFor(nameof(CanMigrateDatabasePath))]
    [NotifyPropertyChangedFor(nameof(CanApplyCustomDatabasePath))]
    private bool _isMaintenanceBusy;

    public bool IsNotMaintenanceBusy => !IsMaintenanceBusy;

    [ObservableProperty] private string _maintenanceBusyMessage = string.Empty;

    // --- Tab 6: Diagnostics & Logging ---
    public IReadOnlyList<LocalizedOption> LogLevelOptions { get; } =
    [
        new(LKeys.Settings_Storage_LogLevelWarning),
        new(LKeys.Settings_Storage_LogLevelInfo),
        new(LKeys.Settings_Storage_LogLevelDebug),
        new(LKeys.Settings_Storage_LogLevelTrace)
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

    [ObservableProperty] private string _logStorageSummaryDisplay = Loc.F(LKeys.Settings_Storage_LogStorageSummary, 0, "0 B");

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
                var srcLabel = source == LogLevelSource.CommandLine
                    ? Loc.T(LKeys.Settings_Storage_LogSourceCli)
                    : Loc.T(LKeys.Settings_Storage_LogSourceEnv);
                return $"{srcLabel}: {level}";
            }

            if (level >= AppLogLevelOption.Debug && _loggingControl.DebugAutoRevertAtUtc is { } revertAt)
            {
                var remainingMin = Math.Max(1, (int)Math.Ceiling((revertAt - DateTimeOffset.UtcNow).TotalMinutes));
                return Loc.F(LKeys.Settings_Storage_LogBadgeAutoRevert, level, remainingMin);
            }

            if (source == LogLevelSource.AutoReverted)
            {
                return Loc.F(LKeys.Settings_Storage_LogBadgeAutoReverted, level);
            }

            return Loc.F(LKeys.Settings_Storage_LogBadgeEffective, level);
        }
    }

    public string LogLevelOverrideNoticeText => IsLogLevelOverriddenByStartup
        ? Loc.F(
            LKeys.Settings_Storage_LogOverrideNotice,
            _loggingControl.EffectiveLevelSource == LogLevelSource.CommandLine
                ? Loc.T(LKeys.Settings_Storage_LogOverrideCli)
                : Loc.T(LKeys.Settings_Storage_LogOverrideEnv),
            _loggingControl.EffectiveLevel)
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
            DatabasePathHintText = Loc.T(LKeys.Settings_Storage_PortableHint);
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
            DatabasePathValidationError = Loc.F(LKeys.Settings_Storage_DriveNotFound, root!);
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
                    ? Loc.T(LKeys.Settings_Storage_RevertPendingHint)
                    : Loc.F(LKeys.Settings_Storage_ExistingDbHint, ImageInspectionHelper.FormatBytes(existingBytes), target.DatabasePath);
                OnPropertyChanged(nameof(HasDatabasePathHint));
                return;
            }

            IsDatabasePathInvalid = false;
            DatabasePathValidationError = string.Empty;
            DatabasePathHintText = StoragePathResolver.IsSamePath(target.DatabasePath, _storagePaths.DatabasePath)
                ? Loc.T(LKeys.Settings_Storage_RevertPendingHint)
                : Loc.F(LKeys.Settings_Storage_NewDbHint, target.DatabasePath);
            OnPropertyChanged(nameof(HasDatabasePathHint));
            return;
        }

        IsDatabasePathInvalid = false;
        DatabasePathValidationError = string.Empty;
        DatabasePathHintText = !string.IsNullOrWhiteSpace(_committedConfiguredPointerValue) &&
                               _committedConfiguredPointerValue.Contains('%', StringComparison.Ordinal)
            ? Loc.F(LKeys.Settings_Storage_EnvTemplateHint, _committedConfiguredPointerValue)
            : Loc.T(LKeys.Settings_Storage_DefaultPathHint);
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
            SetStatus(Loc.T(LKeys.Settings_Storage_DraftPathFilled), SettingsStatusSeverity.Info);
        }
    }

    private void ReformatStorageKpiLocalizedLabels()
    {
        DatabaseCountSubtitle = Loc.F(LKeys.Settings_Storage_DbCountSubtitle, _lastDbTotalCount.ToString("N0"));
        ImageCacheCountSubtitle = Loc.F(LKeys.Settings_Storage_ImageCacheSubtitle, _lastImageCount.ToString("N0"));
        PinnedCountDisplay = Loc.F(LKeys.Settings_Storage_PinnedCountDisplay, _lastPinnedCount.ToString("N0"));
        var urlBytesLabel = ImageInspectionHelper.FormatBytes(_lastUrlCacheTotalBytes);
        UrlPreviewCacheSizeDisplay = urlBytesLabel;
        UrlPreviewCacheCountSubtitle = Loc.F(LKeys.Settings_Storage_UrlCacheSubtitle, _lastUrlCacheEntryCount.ToString("N0"));
        UrlPreviewCacheSummaryDisplay = Loc.F(LKeys.Settings_Storage_UrlCacheSummary, _lastUrlCacheEntryCount.ToString("N0"), urlBytesLabel);
    }

    public async Task RefreshStorageKpiMetricsAsync()
    {
        var stats = await _historyService.GetStatsAsync();
        var dbBytes = await _historyService.GetDatabaseSizeBytesAsync();
        _lastDbTotalCount = stats.TotalCount;
        _lastImageCount = stats.ImageCount;
        _lastPinnedCount = stats.PinnedCount;
        DatabaseSizeDisplay = ImageInspectionHelper.FormatBytes(dbBytes);
        DatabaseCountSubtitle = Loc.F(LKeys.Settings_Storage_DbCountSubtitle, stats.TotalCount.ToString("N0"));
        ImageCacheSizeDisplay = ImageInspectionHelper.FormatBytes(stats.ImageCacheBytes);
        ImageCacheCountSubtitle = Loc.F(LKeys.Settings_Storage_ImageCacheSubtitle, stats.ImageCount.ToString("N0"));
        PinnedCountDisplay = Loc.F(LKeys.Settings_Storage_PinnedCountDisplay, stats.PinnedCount.ToString("N0"));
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
            _lastUrlCacheEntryCount = cacheStats.EntryCount;
            _lastUrlCacheTotalBytes = cacheStats.TotalBytes;
            UrlPreviewCacheSizeDisplay = ImageInspectionHelper.FormatBytes(cacheStats.TotalBytes);
            UrlPreviewCacheCountSubtitle = Loc.F(LKeys.Settings_Storage_UrlCacheSubtitle, cacheStats.EntryCount.ToString("N0"));
            UrlPreviewCacheSummaryDisplay = Loc.F(LKeys.Settings_Storage_UrlCacheSummary, cacheStats.EntryCount.ToString("N0"), UrlPreviewCacheSizeDisplay);
        }
        catch
        {
            _lastUrlCacheEntryCount = 0;
            _lastUrlCacheTotalBytes = 0;
            UrlPreviewCacheSizeDisplay = "0 B";
            UrlPreviewCacheCountSubtitle = Loc.F(LKeys.Settings_Storage_UrlCacheSubtitle, "0");
            UrlPreviewCacheSummaryDisplay = Loc.F(LKeys.Settings_Storage_UrlCacheSummary, "0", "0 B");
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

        LogStorageSummaryDisplay = Loc.F(LKeys.Settings_Storage_LogStorageSummary, summary.FileCount, ImageInspectionHelper.FormatBytes(summary.TotalBytes));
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
        SetStatus(Loc.T(LKeys.Settings_Storage_RevertedPathInput), SettingsStatusSeverity.Info);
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
                Loc.T(LKeys.Settings_Storage_PortableUnsupported));
            if (emitStatusBanner)
            {
                SetStatus(portableRes.Message, SettingsStatusSeverity.Warning);
            }

            return portableRes;
        }

        IsConfirmingOverwriteMigrateDb = false;
        _pendingOverwriteMigrateTarget = null;
        IsMaintenanceBusy = true;
        MaintenanceBusyMessage = Loc.T(LKeys.Settings_Storage_BusyValidatingPath);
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
            var errMsg = Loc.F(LKeys.Settings_Storage_SetCustomPathFailed, ex.Message);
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
            SetStatus(Loc.T(LKeys.Settings_Storage_PortableResetBlocked), SettingsStatusSeverity.Warning);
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
                ? Loc.F(LKeys.Settings_Storage_ResetDefaultRestart, defaultDb)
                : Loc.F(LKeys.Settings_Storage_ResetDefaultImmediate, defaultDb),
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
        MaintenanceBusyMessage = Loc.T(LKeys.Settings_Storage_BusyVacuum);
        try
        {
            var orphan = await _historyService.CleanupOrphanImagesAsync();
            var res = await _historyService.CompactDatabaseAsync();
            await RefreshDynamicMetricsAsync();
            SetStatus(
                Loc.F(LKeys.Settings_Storage_VacuumDone, ImageInspectionHelper.FormatBytes(res.ReclaimedBytes + orphan.ReclaimedBytes), orphan.DeletedFileCount),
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
        MaintenanceBusyMessage = Loc.T(LKeys.Settings_Storage_BusyClearUnpinned);
        try
        {
            var deleted = await _historyService.ClearUnpinnedAsync();
            await RefreshDynamicMetricsAsync();
            SetStatus(Loc.F(LKeys.Settings_Storage_ClearUnpinnedDone, deleted), SettingsStatusSeverity.Success);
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
        MaintenanceBusyMessage = Loc.T(LKeys.Settings_Storage_BusyExportBackup);
        try
        {
            var count = await _dataTransferService.ExportZipAsync(filePath);
            SetStatus(Loc.F(LKeys.Settings_Storage_ExportBackupDone, count), SettingsStatusSeverity.Success);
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
        MaintenanceBusyMessage = Loc.T(LKeys.Settings_Storage_BusyRestoreBackup);
        try
        {
            var res = await _dataTransferService.ImportAsync(filePath);
            await RefreshDynamicMetricsAsync();
            SetStatus(Loc.F(LKeys.Settings_Storage_RestoreBackupDone, res.ImportedEntries, res.SkippedDuplicates), SettingsStatusSeverity.Success);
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
            SetStatus(Loc.T(LKeys.Settings_Storage_PortableMigrateBlocked), SettingsStatusSeverity.Warning);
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
            SetStatus(Loc.T(LKeys.Settings_Storage_MigrateSamePath), SettingsStatusSeverity.Warning);
            return;
        }

        if (File.Exists(target.DatabasePath))
        {
            long existingBytes = 0;
            try { existingBytes = new FileInfo(target.DatabasePath).Length; } catch { }
            _pendingOverwriteMigrateTarget = rawTarget;
            ConfirmOverwriteMigratePrompt =
                Loc.F(LKeys.Settings_Storage_ConfirmOverwritePrompt, ImageInspectionHelper.FormatBytes(existingBytes), target.DatabasePath);
            IsConfirmingOverwriteMigrateDb = true;
            SetStatus(Loc.T(LKeys.Settings_Storage_ConfirmOverwriteStatus), SettingsStatusSeverity.Warning);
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
            SetStatus(Loc.T(LKeys.Settings_Storage_PortableMigrateBlocked), SettingsStatusSeverity.Warning);
            return;
        }

        IsConfirmingOverwriteMigrateDb = false;
        _pendingOverwriteMigrateTarget = null;
        IsMaintenanceBusy = true;
        MaintenanceBusyMessage = Loc.T(LKeys.Settings_Storage_BusyMigrate);
        try
        {
            SetStatus(Loc.T(LKeys.Settings_Storage_MigrateStarting), SettingsStatusSeverity.Info);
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
            SetStatus(Loc.F(LKeys.Settings_Storage_MigrateFailed, ex.Message), SettingsStatusSeverity.Error);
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
        MaintenanceBusyMessage = Loc.T(LKeys.Settings_Storage_BusyClearUrlCache);
        try
        {
            await _urlPreviewService.ClearCacheAsync();
            await RefreshUrlPreviewCacheStatsAsync();
            SetStatus(Loc.T(LKeys.Settings_Storage_ClearUrlCacheDone), SettingsStatusSeverity.Success);
            StatusFeedback?.Invoke(this, Loc.T(LKeys.Settings_Storage_ClearUrlCacheFeedback));
        }
        catch (Exception ex)
        {
            SetStatus(Loc.F(LKeys.Settings_Storage_ClearUrlCacheFailed, ex.Message), SettingsStatusSeverity.Error);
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
                ? Loc.F(LKeys.Settings_Storage_LogsCleaned, deleted)
                : Loc.T(LKeys.Settings_Storage_LogsNoneToClean),
            deleted > 0 ? SettingsStatusSeverity.Success : SettingsStatusSeverity.Info);
    }

    public async Task ExportDiagnosticsBundleAsync(string outputZipPath)
    {
        if (IsMaintenanceBusy) return;
        IsMaintenanceBusy = true;
        MaintenanceBusyMessage = Loc.T(LKeys.Settings_Storage_BusyExportDiag);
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
            var bundleMsg = Loc.F(LKeys.Settings_Storage_ExportDiagDone, result.IncludedLogFiles, ImageInspectionHelper.FormatBytes(result.BundleBytes));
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
