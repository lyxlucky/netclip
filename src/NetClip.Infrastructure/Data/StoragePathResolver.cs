using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Logging;
using NetClip.Infrastructure.Logging;

namespace NetClip.Infrastructure.Data;

public sealed record ResolvedStoragePaths(
    bool IsPortableMode,
    string DataDirectory,
    string DatabasePath,
    string ImagesDirectory,
    string LogsDirectory,
    string? ConfiguredCustomDatabasePath,
    string UrlPreviewCacheDirectory = "",
    string? StoragePointerDirectory = null);

public sealed record ResolvedCustomDatabaseTarget(
    string RawInput,
    string ConfiguredPointerValue,
    string DataDirectory,
    string DatabasePath,
    string ImagesDirectory,
    string UrlPreviewCacheDirectory,
    bool UsesEnvironmentVariables,
    bool IsExplicitFilePath);

public sealed record CustomDatabasePathUpdateResult(
    bool Succeeded,
    string TargetDatabasePath,
    bool IsResetToDefault,
    bool RequiresRestart,
    bool ExistingDatabaseDetected,
    string Message);

public sealed record StorageMigrationResult(
    bool Succeeded,
    string TargetDatabasePath,
    int CopiedImagesCount,
    string Message);

/// <summary>
/// Resolves NetClip's database, image cache, and log paths with support for:
/// 1. Portable Mode: detected automatically when `portable.flag` exists next to the executable.
/// 2. Custom DB Path: persisted in `%LocalAppData%\NetClip\storage.json` with environment variable expansion.
/// 3. Standard Mode: defaults to `%LocalAppData%\NetClip\netclip.db`.
/// </summary>
public static class StoragePathResolver
{
    public const string PortableFlagFileName = "portable.flag";
    public const string StoragePointerFileName = "storage.json";

    private static readonly string[] DatabaseFileExtensions = [".db", ".sqlite", ".sqlite3", ".db3"];
    private static readonly byte[] SqliteHeaderMagic = "SQLite format 3\0"u8.ToArray();

    private sealed record StoragePointerConfig(string? CustomDatabasePath);

    public static string GetDefaultDatabasePath(string? defaultDataDirectory = null)
    {
        var stdDir = string.IsNullOrWhiteSpace(defaultDataDirectory)
            ? SqliteConnectionFactory.GetDefaultDataDirectory()
            : defaultDataDirectory;
        return Path.Combine(stdDir, "netclip.db");
    }

    public static bool IsDatabaseFileExtension(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        foreach (var ext in DatabaseFileExtensions)
        {
            if (path.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static ResolvedStoragePaths Resolve(
        string? appBaseDirectory = null,
        string? defaultDataDirectory = null,
        ILogger? logger = null)
    {
        var log = logger ?? NullLogger.Instance;
        var baseDir = string.IsNullOrWhiteSpace(appBaseDirectory) ? AppContext.BaseDirectory : appBaseDirectory;
        var stdDir = string.IsNullOrWhiteSpace(defaultDataDirectory)
            ? SqliteConnectionFactory.GetDefaultDataDirectory()
            : defaultDataDirectory;

        // 1. Portable mode takes highest precedence
        var portableFlagPath = Path.Combine(baseDir, PortableFlagFileName);
        if (File.Exists(portableFlagPath))
        {
            var portableDataDir = Path.Combine(baseDir, "data");
            return new ResolvedStoragePaths(
                IsPortableMode: true,
                DataDirectory: portableDataDir,
                DatabasePath: Path.Combine(portableDataDir, "netclip.db"),
                ImagesDirectory: Path.Combine(portableDataDir, "images"),
                LogsDirectory: Path.Combine(portableDataDir, "logs"),
                ConfiguredCustomDatabasePath: null,
                UrlPreviewCacheDirectory: Path.Combine(portableDataDir, "cache", "url_previews"),
                StoragePointerDirectory: stdDir);
        }

        // 2. Custom DB path (with environment variable expansion + safe error fallback)
        var rawCustom = ReadConfiguredCustomDatabasePath(stdDir, log);
        if (!string.IsNullOrWhiteSpace(rawCustom))
        {
            try
            {
                if (!TryResolveCustomDatabaseTarget(rawCustom, out var target, out var resolveError) || target is null)
                {
                    throw new ArgumentException(resolveError, nameof(rawCustom));
                }

                return new ResolvedStoragePaths(
                    IsPortableMode: false,
                    DataDirectory: target.DataDirectory,
                    DatabasePath: target.DatabasePath,
                    ImagesDirectory: target.ImagesDirectory,
                    LogsDirectory: Path.Combine(stdDir, "logs"),
                    ConfiguredCustomDatabasePath: rawCustom,
                    UrlPreviewCacheDirectory: target.UrlPreviewCacheDirectory,
                    StoragePointerDirectory: stdDir);
            }
            catch (Exception ex)
            {
                log.StoragePointerInvalidFallback(ex);
            }
        }

        // 3. Standard local app data
        return new ResolvedStoragePaths(
            IsPortableMode: false,
            DataDirectory: stdDir,
            DatabasePath: Path.Combine(stdDir, "netclip.db"),
            ImagesDirectory: Path.Combine(stdDir, "images"),
            LogsDirectory: Path.Combine(stdDir, "logs"),
            ConfiguredCustomDatabasePath: null,
            UrlPreviewCacheDirectory: Path.Combine(stdDir, "cache", "url_previews"),
            StoragePointerDirectory: stdDir);
    }

    public static string NormalizeRawPathInput(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return string.Empty;
        }

        var trimmed = rawPath.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            trimmed = trimmed[1..^1].Trim();
        }

        return trimmed;
    }

    public static string ExpandPath(string rawPath)
    {
        var cleaned = NormalizeRawPathInput(rawPath);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            throw new ArgumentException("路径不能为空。", nameof(rawPath));
        }

        var expanded = Environment.ExpandEnvironmentVariables(cleaned);
        if (expanded.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ||
            expanded.IndexOfAny(['*', '?', '<', '>', '|', '"']) >= 0)
        {
            throw new ArgumentException("路径包含非法字符。", nameof(rawPath));
        }

        if (!Path.IsPathFullyQualified(expanded))
        {
            throw new ArgumentException("路径必须为绝对路径（如 D:\\NetClip\\netclip.db），或确保环境变量已正确定义。", nameof(rawPath));
        }

        return Path.GetFullPath(expanded);
    }

    public static bool TryResolveCustomDatabaseTarget(
        string? rawPath,
        out ResolvedCustomDatabaseTarget? target,
        out string error)
    {
        target = null;
        var cleaned = NormalizeRawPathInput(rawPath);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            error = "请输入自定义数据库文件路径或目录路径。";
            return false;
        }

        string expanded;
        try
        {
            expanded = ExpandPath(cleaned);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = ex.Message;
            return false;
        }

        var endsWithSeparator =
            cleaned.EndsWith(Path.DirectorySeparatorChar) ||
            cleaned.EndsWith(Path.AltDirectorySeparatorChar);
        var hasDbExtension = !endsWithSeparator && IsDatabaseFileExtension(expanded);

        string dataDir;
        string dbPath;
        bool isExplicitFilePath;

        if (hasDbExtension && !Directory.Exists(expanded))
        {
            var fileName = Path.GetFileName(expanded);
            var stem = Path.GetFileNameWithoutExtension(expanded);
            if (string.IsNullOrWhiteSpace(fileName) ||
                string.IsNullOrWhiteSpace(stem) ||
                fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                error = "数据库文件名无效，请指定有效名称（例如 netclip.db）。";
                return false;
            }

            var parentDir = Path.GetDirectoryName(expanded);
            if (string.IsNullOrWhiteSpace(parentDir))
            {
                error = "无法解析数据库文件所在目录，请指定完整的绝对路径。";
                return false;
            }

            dataDir = parentDir;
            dbPath = expanded;
            isExplicitFilePath = true;
        }
        else
        {
            if (!endsWithSeparator && !Directory.Exists(expanded) && File.Exists(expanded))
            {
                error = "目标路径已存在非数据库文件，请选择目录或 .db / .sqlite / .sqlite3 / .db3 文件路径。";
                return false;
            }

            var root = Path.GetPathRoot(expanded) ?? string.Empty;
            dataDir = expanded.Length > root.Length
                ? expanded.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                : expanded;
            dbPath = Path.Combine(dataDir, "netclip.db");
            isExplicitFilePath = false;
        }

        var rawExpanded = Environment.ExpandEnvironmentVariables(cleaned);
        var usesEnvironmentVariables =
            cleaned.Contains('%', StringComparison.Ordinal) &&
            !string.Equals(rawExpanded, cleaned, StringComparison.Ordinal);

        var configuredPointerValue = usesEnvironmentVariables ? cleaned : dbPath;
        target = new ResolvedCustomDatabaseTarget(
            RawInput: cleaned,
            ConfiguredPointerValue: configuredPointerValue,
            DataDirectory: dataDir,
            DatabasePath: dbPath,
            ImagesDirectory: Path.Combine(dataDir, "images"),
            UrlPreviewCacheDirectory: Path.Combine(dataDir, "cache", "url_previews"),
            UsesEnvironmentVariables: usesEnvironmentVariables,
            IsExplicitFilePath: isExplicitFilePath);
        error = string.Empty;
        return true;
    }

    public static bool ValidateExistingSqliteFile(string databasePath, out string error)
    {
        error = string.Empty;
        if (!File.Exists(databasePath))
        {
            return true;
        }

        try
        {
            var info = new FileInfo(databasePath);
            if (info.Length == 0)
            {
                return true;
            }

            if (info.Length < SqliteHeaderMagic.Length)
            {
                error = "目标文件不是有效的 SQLite 数据库文件（文件头不完整）。";
                return false;
            }

            Span<byte> header = stackalloc byte[SqliteHeaderMagic.Length];
            using var stream = new FileStream(databasePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var totalRead = 0;
            while (totalRead < header.Length)
            {
                var read = stream.Read(header[totalRead..]);
                if (read == 0)
                {
                    break;
                }

                totalRead += read;
            }

            if (totalRead < SqliteHeaderMagic.Length || !header.SequenceEqual(SqliteHeaderMagic))
            {
                error = "目标文件不是有效的 SQLite 3 数据库文件，请选择正确的 .db 文件或新路径。";
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = $"无法读取目标数据库文件：{ex.Message}";
            return false;
        }
    }

    public static void EnsureDirectoryWritable(string directoryPath)
    {
        Directory.CreateDirectory(directoryPath);
        var probeFile = Path.Combine(directoryPath, $".netclip_write_probe_{Guid.NewGuid():N}.tmp");
        try
        {
            using (File.Create(probeFile, bufferSize: 1, FileOptions.DeleteOnClose))
            {
            }
        }
        finally
        {
            try { if (File.Exists(probeFile)) File.Delete(probeFile); } catch { }
        }
    }

    public static bool IsSamePath(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return false;
        }

        try
        {
            return string.Equals(
                Path.GetFullPath(left),
                Path.GetFullPath(right),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Inspects storage.json in the pointer directory to determine whether a custom path change
    /// is already queued for the next application restart.
    /// </summary>
    public static (string? PendingDatabasePath, string? ConfiguredPointerValue) ReadPendingDatabasePathChange(
        ResolvedStoragePaths currentPaths,
        string? defaultDataDirectory = null,
        ILogger? logger = null)
    {
        if (currentPaths.IsPortableMode)
        {
            return (null, null);
        }

        var stdDir = string.IsNullOrWhiteSpace(defaultDataDirectory)
            ? currentPaths.StoragePointerDirectory
            : defaultDataDirectory;
        if (string.IsNullOrWhiteSpace(stdDir))
        {
            return (null, null);
        }

        var configuredRaw = ReadConfiguredCustomDatabasePath(stdDir, logger);
        string nextStartupDbPath;
        if (!string.IsNullOrWhiteSpace(configuredRaw) &&
            TryResolveCustomDatabaseTarget(configuredRaw, out var target, out _) &&
            target is not null)
        {
            nextStartupDbPath = target.DatabasePath;
        }
        else
        {
            nextStartupDbPath = GetDefaultDatabasePath(stdDir);
            configuredRaw = null;
        }

        return IsSamePath(nextStartupDbPath, currentPaths.DatabasePath)
            ? (null, configuredRaw)
            : (nextStartupDbPath, configuredRaw);
    }

    public static string? ReadConfiguredCustomDatabasePath(string? defaultDataDirectory = null, ILogger? logger = null)
    {
        var stdDir = string.IsNullOrWhiteSpace(defaultDataDirectory)
            ? SqliteConnectionFactory.GetDefaultDataDirectory()
            : defaultDataDirectory;
        var pointerPath = Path.Combine(stdDir, StoragePointerFileName);
        if (!File.Exists(pointerPath))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(pointerPath);
            var cfg = JsonSerializer.Deserialize<StoragePointerConfig>(json);
            return string.IsNullOrWhiteSpace(cfg?.CustomDatabasePath) ? null : cfg.CustomDatabasePath.Trim();
        }
        catch (Exception ex)
        {
            (logger ?? NullLogger.Instance).StoragePointerInvalidFallback(ex);
            return null;
        }
    }

    public static void SaveCustomDatabasePath(string? rawPath, string? defaultDataDirectory = null)
    {
        var stdDir = string.IsNullOrWhiteSpace(defaultDataDirectory)
            ? SqliteConnectionFactory.GetDefaultDataDirectory()
            : defaultDataDirectory;
        Directory.CreateDirectory(stdDir);
        var pointerPath = Path.Combine(stdDir, StoragePointerFileName);

        if (string.IsNullOrWhiteSpace(rawPath))
        {
            if (File.Exists(pointerPath))
            {
                File.Delete(pointerPath);
            }

            return;
        }

        var json = JsonSerializer.Serialize(
            new StoragePointerConfig(rawPath.Trim()),
            new JsonSerializerOptions { WriteIndented = true });

        var tempPath = $"{pointerPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, pointerPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    /// <summary>
    /// Validates and persists a custom SQLite database path in storage.json WITHOUT copying or overwriting
    /// any existing database at the target location (for switching to an existing DB or starting fresh on restart).
    /// </summary>
    public static async Task<CustomDatabasePathUpdateResult> ConfigureCustomDatabasePathAsync(
        ResolvedStoragePaths currentPaths,
        string rawTargetPath,
        string? defaultDataDirectory = null,
        CancellationToken ct = default,
        ILogger? logger = null)
    {
        var log = logger ?? NullLogger.Instance;

        if (currentPaths.IsPortableMode)
        {
            return new CustomDatabasePathUpdateResult(
                false,
                currentPaths.DatabasePath,
                false,
                false,
                false,
                "当前处于便携模式（portable.flag），不支持自定义数据库路径。");
        }

        if (!TryResolveCustomDatabaseTarget(rawTargetPath, out var target, out var resolveError) || target is null)
        {
            return new CustomDatabasePathUpdateResult(
                false,
                currentPaths.DatabasePath,
                false,
                false,
                false,
                resolveError);
        }

        var stdDir = string.IsNullOrWhiteSpace(defaultDataDirectory)
            ? (currentPaths.StoragePointerDirectory ?? SqliteConnectionFactory.GetDefaultDataDirectory())
            : defaultDataDirectory;
        var defaultDbPath = GetDefaultDatabasePath(stdDir);

        var (validSqlite, sqliteError, existingDbDetected, dirError) = await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var exists = File.Exists(target.DatabasePath);
            if (!ValidateExistingSqliteFile(target.DatabasePath, out var valErr))
            {
                return (false, valErr, exists, string.Empty);
            }

            try
            {
                EnsureDirectoryWritable(target.DataDirectory);
                return (true, string.Empty, exists, string.Empty);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return (true, string.Empty, exists, $"目标目录不可写或无法访问：{ex.Message}");
            }
        }, ct).ConfigureAwait(false);

        if (!validSqlite)
        {
            return new CustomDatabasePathUpdateResult(
                false,
                target.DatabasePath,
                false,
                false,
                existingDbDetected,
                sqliteError);
        }

        if (!string.IsNullOrWhiteSpace(dirError))
        {
            return new CustomDatabasePathUpdateResult(
                false,
                target.DatabasePath,
                false,
                false,
                existingDbDetected,
                dirError);
        }

        var isResetToDefault = !target.UsesEnvironmentVariables && IsSamePath(target.DatabasePath, defaultDbPath);
        SaveCustomDatabasePath(isResetToDefault ? null : target.ConfiguredPointerValue, stdDir);
        log.StorageCustomPathConfigured(target.DatabasePath, isResetToDefault);

        var sameAsCurrent = IsSamePath(target.DatabasePath, currentPaths.DatabasePath);
        if (sameAsCurrent)
        {
            return new CustomDatabasePathUpdateResult(
                true,
                target.DatabasePath,
                isResetToDefault,
                RequiresRestart: false,
                existingDbDetected,
                isResetToDefault
                    ? $"已恢复默认数据库路径（{target.DatabasePath}，与当前运行路径一致，无需重启）。"
                    : $"已保持当前数据库路径（{target.DatabasePath}，无需重启）。");
        }

        var message = isResetToDefault
            ? $"已恢复默认数据库路径（{target.DatabasePath}），重启 NetClip 后生效。"
            : existingDbDetected
                ? $"已切换自定义数据库路径至已有数据库：{target.DatabasePath}（未覆盖原文件，重启 NetClip 后加载生效）。"
                : $"已设置自定义数据库路径：{target.DatabasePath}（重启 NetClip 后将在此位置创建新数据库；如需保留当前历史请点击「迁移数据并切换」）。";

        return new CustomDatabasePathUpdateResult(
            true,
            target.DatabasePath,
            isResetToDefault,
            RequiresRestart: true,
            existingDbDetected,
            message);
    }

    /// <summary>
    /// Safely migrates the live SQLite database (using SQLite Online Backup API) and images cache
    /// to <paramref name="targetPath"/> (accepting either a directory path or a custom .db/.sqlite file path)
    /// before updating storage.json atomically.
    /// </summary>
    public static async Task<StorageMigrationResult> MigrateStorageDataAsync(
        ResolvedStoragePaths currentPaths,
        string targetPath,
        string? defaultDataDirectory = null,
        CancellationToken ct = default,
        ILogger? logger = null)
    {
        var log = logger ?? NullLogger.Instance;
        using var scope = LogCorrelation.BeginTransferScope(log, out _);
        var sw = Stopwatch.GetTimestamp();

        if (currentPaths.IsPortableMode)
        {
            return new StorageMigrationResult(
                false,
                currentPaths.DatabasePath,
                0,
                "当前处于便携模式（portable.flag），不支持迁移数据库路径。");
        }

        if (string.IsNullOrWhiteSpace(targetPath))
        {
            return new StorageMigrationResult(false, currentPaths.DatabasePath, 0, "请选择有效的目标路径。");
        }

        if (!TryResolveCustomDatabaseTarget(targetPath, out var target, out var resolveError) || target is null)
        {
            return new StorageMigrationResult(false, currentPaths.DatabasePath, 0, resolveError);
        }

        var targetDbPath = target.DatabasePath;
        var expandedTargetDir = target.DataDirectory;
        var currentDbFull = Path.GetFullPath(currentPaths.DatabasePath);

        if (string.Equals(targetDbPath, currentDbFull, StringComparison.OrdinalIgnoreCase))
        {
            return new StorageMigrationResult(false, targetDbPath, 0, "目标路径与当前数据库路径相同，无需迁移。");
        }

        var stdDir = string.IsNullOrWhiteSpace(defaultDataDirectory)
            ? (currentPaths.StoragePointerDirectory ?? SqliteConnectionFactory.GetDefaultDataDirectory())
            : defaultDataDirectory;

        log.StorageMigrationStarted(targetDbPath);
        var targetImagesDir = target.ImagesDirectory;
        await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            EnsureDirectoryWritable(expandedTargetDir);
            Directory.CreateDirectory(targetImagesDir);
            // Create clean empty URL preview cache directory (do not migrate transient preview thumbnails)
            Directory.CreateDirectory(target.UrlPreviewCacheDirectory);
        }, ct).ConfigureAwait(false);

        long backupBytes = 0;

        // 1. Copy SQLite database safely via SQLite Online Backup API (handles live WAL cleanly)
        if (File.Exists(currentDbFull))
        {
            var tempDbPath = Path.Combine(expandedTargetDir, $"netclip.{Guid.NewGuid():N}.migrating.db");
            try
            {
                await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    var srcBuilder = new SqliteConnectionStringBuilder
                    {
                        DataSource = currentDbFull,
                        Mode = SqliteOpenMode.ReadOnly,
                        Pooling = false,
                        DefaultTimeout = 10
                    };
                    var dstBuilder = new SqliteConnectionStringBuilder
                    {
                        DataSource = tempDbPath,
                        Mode = SqliteOpenMode.ReadWriteCreate,
                        Pooling = false,
                        DefaultTimeout = 10
                    };

                    const int maxAttempts = 4;
                    for (var attempt = 1; ; attempt++)
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            using var src = new SqliteConnection(srcBuilder.ToString());
                            using var dst = new SqliteConnection(dstBuilder.ToString());
                            src.Open();
                            dst.Open();
                            src.BackupDatabase(dst);
                            break;
                        }
                        catch (SqliteException ex) when (attempt < maxAttempts && (ex.SqliteErrorCode is 5 or 6))
                        {
                            Thread.Sleep(150 * attempt);
                        }
                    }
                }, ct).ConfigureAwait(false);

                SqliteConnection.ClearAllPools();
                var info = new FileInfo(tempDbPath);
                if (!info.Exists || info.Length == 0)
                {
                    throw new IOException("数据库备份校验失败：目标文件为空。");
                }

                backupBytes = info.Length;
                // Remove stale WAL/SHM sidecars if overwriting an existing WAL-mode DB so SQLite never replays old frames
                TryDeleteFileIfExists(targetDbPath + "-wal");
                TryDeleteFileIfExists(targetDbPath + "-shm");
                File.Move(tempDbPath, targetDbPath, overwrite: true);
            }
            catch (Exception ex)
            {
                log.StorageMigrationFailed(ex, targetDbPath);
                try { if (File.Exists(tempDbPath)) File.Delete(tempDbPath); } catch { }
                throw;
            }
        }

        // 2. Copy image cache PNGs (skip if migrating to a renamed .db file inside the same directory)
        var copiedImages = 0;
        var sameImagesDir = IsSamePath(targetImagesDir, currentPaths.ImagesDirectory);
        if (!sameImagesDir && Directory.Exists(currentPaths.ImagesDirectory))
        {
            await Task.Run(() =>
            {
                foreach (var srcImg in Directory.EnumerateFiles(currentPaths.ImagesDirectory, "*.png", SearchOption.TopDirectoryOnly))
                {
                    ct.ThrowIfCancellationRequested();
                    var dstImg = Path.Combine(targetImagesDir, Path.GetFileName(srcImg));
                    if (!File.Exists(dstImg))
                    {
                        File.Copy(srcImg, dstImg, overwrite: false);
                        copiedImages++;
                    }
                }
            }, ct).ConfigureAwait(false);
        }

        // 3. Persist pointer atomically only after backup + images succeed
        var defaultDbPath = GetDefaultDatabasePath(stdDir);
        var isResetToDefault = !target.UsesEnvironmentVariables && IsSamePath(targetDbPath, defaultDbPath);
        SaveCustomDatabasePath(isResetToDefault ? null : target.ConfiguredPointerValue, stdDir);
        log.StorageMigrationCompleted(targetDbPath, backupBytes, copiedImages, Stopwatch.GetElapsedTime(sw).TotalMilliseconds);

        return new StorageMigrationResult(
            true,
            targetDbPath,
            copiedImages,
            $"已迁移数据库与 {copiedImages} 张图片至 {targetDbPath}（重启应用后切换生效）。");
    }

    private static void TryDeleteFileIfExists(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }
}
