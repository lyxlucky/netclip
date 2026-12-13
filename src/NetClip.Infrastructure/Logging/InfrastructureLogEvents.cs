using Microsoft.Extensions.Logging;

namespace NetClip.Infrastructure.Logging;

/// <summary>
/// Source-generated high-performance structured log definitions for SQLite data layer,
/// schema migrations, storage path resolution/migration, image cache, and backup/restore (EventIds 4000–4099).
/// </summary>
internal static partial class InfrastructureLogEvents
{
    public const double SlowQueryThresholdMs = 100.0;

    // --- 4000-4009: SqliteConnectionFactory ---
    [LoggerMessage(EventId = 4001, Level = LogLevel.Information,
        Message = "SQLite WAL mode initialized (DbFile={DbFile}, Pooling={Pooling}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void SqliteWalInitialized(this ILogger logger, string dbFile, bool pooling, double elapsedMs);

    [LoggerMessage(EventId = 4002, Level = LogLevel.Error,
        Message = "Failed to open SQLite connection (DbFile={DbFile}, SqliteErrorCode={SqliteErrorCode}).")]
    public static partial void SqliteConnectionOpenFailed(this ILogger logger, Exception exception, string dbFile, int sqliteErrorCode);

    // --- 4010-4019: SchemaMigrator ---
    [LoggerMessage(EventId = 4010, Level = LogLevel.Information,
        Message = "Starting SQLite schema migration (FromVersion={FromVersion}, TargetVersion={TargetVersion}).")]
    public static partial void SchemaMigrationStarted(this ILogger logger, int fromVersion, int targetVersion);

    [LoggerMessage(EventId = 4011, Level = LogLevel.Debug,
        Message = "Applied SQLite schema migration step v{StepVersion} in {ElapsedMs:F1}ms.")]
    public static partial void SchemaMigrationStepApplied(this ILogger logger, int stepVersion, double elapsedMs);

    [LoggerMessage(EventId = 4012, Level = LogLevel.Information,
        Message = "Completed SQLite schema migration (FromVersion={FromVersion}, ToVersion={ToVersion}, TotalElapsedMs={ElapsedMs:F1}).")]
    public static partial void SchemaMigrationCompleted(this ILogger logger, int fromVersion, int toVersion, double elapsedMs);

    [LoggerMessage(EventId = 4013, Level = LogLevel.Error,
        Message = "SQLite schema migration failed and was rolled back (FromVersion={FromVersion}, TargetVersion={TargetVersion}).")]
    public static partial void SchemaMigrationFailed(this ILogger logger, Exception exception, int fromVersion, int targetVersion);

    // --- 4020-4029: SqliteClipboardRepository ---
    [LoggerMessage(EventId = 4020, Level = LogLevel.Debug,
        Message = "Clipboard query completed (SearchMode={SearchMode}, HasSearch={HasSearch}, Limit={Limit}, Offset={Offset}, RowCount={RowCount}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void ClipboardQueryCompleted(this ILogger logger, string searchMode, bool hasSearch, int limit, int offset, int rowCount, double elapsedMs);

    [LoggerMessage(EventId = 4021, Level = LogLevel.Warning,
        Message = "Slow SQLite clipboard query detected (SearchMode={SearchMode}, HasSearch={HasSearch}, Limit={Limit}, Offset={Offset}, RowCount={RowCount}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void ClipboardQuerySlow(this ILogger logger, string searchMode, bool hasSearch, int limit, int offset, int rowCount, double elapsedMs);

    [LoggerMessage(EventId = 4022, Level = LogLevel.Debug,
        Message = "Upserted clipboard entry #{EntryId} (ContentType={ContentType}, PromoteOnDup={PromoteOnDup}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void ClipboardEntryUpserted(this ILogger logger, long entryId, string contentType, bool promoteOnDup, double elapsedMs);

    [LoggerMessage(EventId = 4023, Level = LogLevel.Warning,
        Message = "Regex search compilation fell back or failed (CaseSensitive={CaseSensitive}, PatternLength={PatternLength}, Reason={Reason}).")]
    public static partial void ClipboardRegexSearchFallback(this ILogger logger, bool caseSensitive, int patternLength, string reason);

    [LoggerMessage(EventId = 4024, Level = LogLevel.Warning,
        Message = "Regex search timed out while evaluating clipboard entry #{EntryId}.")]
    public static partial void ClipboardRegexSearchTimeout(this ILogger logger, long entryId);

    [LoggerMessage(EventId = 4025, Level = LogLevel.Information,
        Message = "SQLite maintenance VACUUM completed (BeforeBytes={BeforeBytes}, AfterBytes={AfterBytes}, ReclaimedBytes={ReclaimedBytes}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void SqliteVacuumCompleted(this ILogger logger, long beforeBytes, long afterBytes, long reclaimedBytes, double elapsedMs);

    [LoggerMessage(EventId = 4026, Level = LogLevel.Information,
        Message = "SQLite cleanup operation '{Operation}' completed (DeletedCount={DeletedCount}, RemovedImages={RemovedImages}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void SqliteCleanupCompleted(this ILogger logger, string operation, int deletedCount, int removedImages, double elapsedMs);

    [LoggerMessage(EventId = 4027, Level = LogLevel.Error,
        Message = "SQLite transaction rolled back in '{Operation}' (EntryId={EntryId}).")]
    public static partial void SqliteTransactionRolledBack(this ILogger logger, Exception exception, string operation, long entryId);

    // --- 4030-4039: SqliteSettingsRepository & SqliteLanPeerRepository ---
    [LoggerMessage(EventId = 4030, Level = LogLevel.Warning,
        Message = "Stored app_settings JSON is corrupted; falling back to default AppSettings.")]
    public static partial void SettingsJsonCorruptedFallback(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 4031, Level = LogLevel.Debug,
        Message = "Saved AppSettings to SQLite (LogLevel={LogLevel}, LanEnabled={LanEnabled}, CaptureEnabled={CaptureEnabled}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void SettingsSaved(this ILogger logger, string logLevel, bool lanEnabled, bool captureEnabled, double elapsedMs);

    [LoggerMessage(EventId = 4035, Level = LogLevel.Information,
        Message = "Upserted LAN peer #{PeerId} (DeviceName={DeviceName}, Host={Host}, Port={Port}, Direction={Direction}, Enabled={IsEnabled}).")]
    public static partial void LanPeerUpserted(this ILogger logger, long peerId, string deviceName, string host, int port, string direction, bool isEnabled);

    [LoggerMessage(EventId = 4036, Level = LogLevel.Information,
        Message = "Deleted LAN peer #{PeerId}.")]
    public static partial void LanPeerDeleted(this ILogger logger, long peerId);

    // --- 4040-4049: StoragePathResolver ---
    [LoggerMessage(EventId = 4040, Level = LogLevel.Warning,
        Message = "Custom database path in storage.json is invalid or corrupted; falling back to default local AppData path.")]
    public static partial void StoragePointerInvalidFallback(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 4041, Level = LogLevel.Information,
        Message = "Starting online storage migration (TargetDb={TargetDbPath}).")]
    public static partial void StorageMigrationStarted(this ILogger logger, string targetDbPath);

    [LoggerMessage(EventId = 4042, Level = LogLevel.Information,
        Message = "Completed online storage migration (TargetDb={TargetDbPath}, BackupBytes={BackupBytes}, CopiedImages={CopiedImages}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void StorageMigrationCompleted(this ILogger logger, string targetDbPath, long backupBytes, int copiedImages, double elapsedMs);

    [LoggerMessage(EventId = 4043, Level = LogLevel.Error,
        Message = "Online storage migration failed (TargetDb={TargetDbPath}).")]
    public static partial void StorageMigrationFailed(this ILogger logger, Exception exception, string targetDbPath);

    [LoggerMessage(EventId = 4044, Level = LogLevel.Information,
        Message = "Configured custom SQLite database path (TargetDb={TargetDbPath}, IsDefaultReset={IsDefaultReset}).")]
    public static partial void StorageCustomPathConfigured(this ILogger logger, string targetDbPath, bool isDefaultReset);

    // --- 4050-4059: LocalImageStorageService ---
    [LoggerMessage(EventId = 4050, Level = LogLevel.Warning,
        Message = "Rejected unsafe image storage path or hash (Reason={Reason}).")]
    public static partial void ImageStoragePathRejected(this ILogger logger, string reason);

    [LoggerMessage(EventId = 4051, Level = LogLevel.Debug,
        Message = "Saved PNG image '{FileName}' ({ByteSize} bytes, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void ImageSaved(this ILogger logger, string fileName, int byteSize, double elapsedMs);

    [LoggerMessage(EventId = 4052, Level = LogLevel.Error,
        Message = "Failed to atomically write PNG image '{FileName}' ({ByteSize} bytes).")]
    public static partial void ImageSaveFailed(this ILogger logger, Exception exception, string fileName, int byteSize);

    [LoggerMessage(EventId = 4053, Level = LogLevel.Debug,
        Message = "Skipped deleting locked image file '{FileName}': {ErrorMessage}.")]
    public static partial void ImageDeleteSkippedLocked(this ILogger logger, string fileName, string errorMessage);

    [LoggerMessage(EventId = 4054, Level = LogLevel.Information,
        Message = "Orphan image cleanup completed (DeletedFiles={DeletedFiles}, ReclaimedBytes={ReclaimedBytes}, SkippedLocked={SkippedLocked}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void OrphanImageCleanupCompleted(this ILogger logger, int deletedFiles, long reclaimedBytes, int skippedLocked, double elapsedMs);

    // --- 4060-4069: DataTransferService ---
    [LoggerMessage(EventId = 4060, Level = LogLevel.Information,
        Message = "Exported {EntryCount} entries ({ImageCount} images) as {Format} to '{TargetFile}' in {ElapsedMs:F1}ms.")]
    public static partial void DataExportCompleted(this ILogger logger, int entryCount, int imageCount, string format, string targetFile, double elapsedMs);

    [LoggerMessage(EventId = 4061, Level = LogLevel.Error,
        Message = "Data export failed (Format={Format}, TargetFile={TargetFile}).")]
    public static partial void DataExportFailed(this ILogger logger, Exception exception, string format, string targetFile);

    [LoggerMessage(EventId = 4062, Level = LogLevel.Information,
        Message = "Data import completed (Source={SourceType}, ImportedEntries={ImportedEntries}, SkippedDuplicates={SkippedDuplicates}, ImportedGroups={ImportedGroups}, ImportedImages={ImportedImages}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void DataImportCompleted(this ILogger logger, string sourceType, int importedEntries, int skippedDuplicates, int importedGroups, int importedImages, double elapsedMs);

    [LoggerMessage(EventId = 4063, Level = LogLevel.Warning,
        Message = "Skipped non-PNG or invalid image entry '{ImageFile}' during import.")]
    public static partial void DataImportSkippedInvalidImage(this ILogger logger, string imageFile);

    [LoggerMessage(EventId = 4064, Level = LogLevel.Warning,
        Message = "Rejected oversized backup stream during import (LimitBytes={LimitBytes}, Reason={Reason}).")]
    public static partial void DataImportOversizedRejected(this ILogger logger, long limitBytes, string reason);

    [LoggerMessage(EventId = 4065, Level = LogLevel.Information,
        Message = "Settings JSON {Operation} completed (File='{TargetFile}').")]
    public static partial void SettingsTransferCompleted(this ILogger logger, string operation, string targetFile);

    // --- 8030-8034: GitHubUpdateCheckService additional structured diagnostics (8020-8029 reserved for DiagnosticsBundleService) ---
    [LoggerMessage(EventId = 8030, Level = LogLevel.Warning,
        Message = "Update installer download returned HTTP {StatusCode} (Version={LatestVersion}, FileName={FileName}).")]
    public static partial void UpdateDownloadHttpFailed(this ILogger logger, int statusCode, string latestVersion, string fileName);

    [LoggerMessage(EventId = 8031, Level = LogLevel.Warning,
        Message = "Update installer rejected due to invalid PE MZ header (Version={LatestVersion}, FileName={FileName}, Bytes={Bytes}).")]
    public static partial void UpdateInvalidPeHeader(this ILogger logger, string latestVersion, string fileName, long bytes);

    [LoggerMessage(EventId = 8032, Level = LogLevel.Warning,
        Message = "Rejected update installer launch plan (Reason={Reason}, FileName={FileName}).")]
    public static partial void UpdateLaunchPlanRejected(this ILogger logger, Exception? exception, string reason, string fileName);

    [LoggerMessage(EventId = 8033, Level = LogLevel.Warning,
        Message = "Rejected update installer download (Reason={Reason}, FileName={FileName}).")]
    public static partial void UpdateDownloadRejected(this ILogger logger, string reason, string fileName);

    [LoggerMessage(EventId = 8034, Level = LogLevel.Warning,
        Message = "Update installer download blocked after {ElapsedMs:F1}ms (Version={LatestVersion}).")]
    public static partial void UpdateDownloadBlocked(this ILogger logger, Exception exception, double elapsedMs, string latestVersion);
}
