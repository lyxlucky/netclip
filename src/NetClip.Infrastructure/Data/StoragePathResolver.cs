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
    string UrlPreviewCacheDirectory = "");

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

    private sealed record StoragePointerConfig(string? CustomDatabasePath);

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
                UrlPreviewCacheDirectory: Path.Combine(portableDataDir, "cache", "url_previews"));
        }

        // 2. Custom DB path (with environment variable expansion + safe error fallback)
        var rawCustom = ReadConfiguredCustomDatabasePath(stdDir, log);
        if (!string.IsNullOrWhiteSpace(rawCustom))
        {
            try
            {
                var expanded = ExpandPath(rawCustom);
                var dbPath = expanded.EndsWith(".db", StringComparison.OrdinalIgnoreCase)
                    ? expanded
                    : Path.Combine(expanded, "netclip.db");
                var customDataDir = Path.GetDirectoryName(dbPath) ?? stdDir;

                return new ResolvedStoragePaths(
                    IsPortableMode: false,
                    DataDirectory: customDataDir,
                    DatabasePath: dbPath,
                    ImagesDirectory: Path.Combine(customDataDir, "images"),
                    LogsDirectory: Path.Combine(stdDir, "logs"),
                    ConfiguredCustomDatabasePath: rawCustom,
                    UrlPreviewCacheDirectory: Path.Combine(customDataDir, "cache", "url_previews"));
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
            UrlPreviewCacheDirectory: Path.Combine(stdDir, "cache", "url_previews"));
    }

    public static string ExpandPath(string rawPath)
    {
        var expanded = Environment.ExpandEnvironmentVariables(rawPath.Trim());
        if (expanded.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ||
            expanded.IndexOfAny(['*', '?', '<', '>', '|', '"']) >= 0)
        {
            throw new ArgumentException("路径包含非法字符。", nameof(rawPath));
        }

        return Path.GetFullPath(expanded);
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
    /// Safely migrates the live SQLite database (using SQLite Online Backup API) and images cache
    /// to <paramref name="targetFolder"/> before updating storage.json atomically.
    /// </summary>
    public static async Task<StorageMigrationResult> MigrateStorageDataAsync(
        ResolvedStoragePaths currentPaths,
        string targetFolder,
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

        if (string.IsNullOrWhiteSpace(targetFolder))
        {
            return new StorageMigrationResult(false, currentPaths.DatabasePath, 0, "请选择有效的目标文件夹。");
        }

        var expandedTargetDir = ExpandPath(targetFolder);
        var targetDbPath = Path.Combine(expandedTargetDir, "netclip.db");
        var currentDbFull = Path.GetFullPath(currentPaths.DatabasePath);

        if (string.Equals(targetDbPath, currentDbFull, StringComparison.OrdinalIgnoreCase))
        {
            return new StorageMigrationResult(false, targetDbPath, 0, "目标路径与当前数据库路径相同，无需迁移。");
        }

        log.StorageMigrationStarted(targetDbPath);
        Directory.CreateDirectory(expandedTargetDir);
        var targetImagesDir = Path.Combine(expandedTargetDir, "images");
        Directory.CreateDirectory(targetImagesDir);
        // Create clean empty URL preview cache directory (do not migrate transient preview thumbnails)
        Directory.CreateDirectory(Path.Combine(expandedTargetDir, "cache", "url_previews"));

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
                        Pooling = false
                    };
                    var dstBuilder = new SqliteConnectionStringBuilder
                    {
                        DataSource = tempDbPath,
                        Mode = SqliteOpenMode.ReadWriteCreate,
                        Pooling = false
                    };

                    using var src = new SqliteConnection(srcBuilder.ToString());
                    using var dst = new SqliteConnection(dstBuilder.ToString());
                    src.Open();
                    dst.Open();
                    src.BackupDatabase(dst);
                }, ct).ConfigureAwait(false);

                SqliteConnection.ClearAllPools();
                var info = new FileInfo(tempDbPath);
                if (!info.Exists || info.Length == 0)
                {
                    throw new IOException("数据库备份校验失败：目标文件为空。");
                }

                backupBytes = info.Length;
                File.Move(tempDbPath, targetDbPath, overwrite: true);
            }
            catch (Exception ex)
            {
                log.StorageMigrationFailed(ex, targetDbPath);
                try { if (File.Exists(tempDbPath)) File.Delete(tempDbPath); } catch { }
                throw;
            }
        }

        // 2. Copy image cache PNGs
        var copiedImages = 0;
        if (Directory.Exists(currentPaths.ImagesDirectory))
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
        SaveCustomDatabasePath(targetDbPath, defaultDataDirectory);
        log.StorageMigrationCompleted(targetDbPath, backupBytes, copiedImages, Stopwatch.GetElapsedTime(sw).TotalMilliseconds);

        return new StorageMigrationResult(
            true,
            targetDbPath,
            copiedImages,
            $"已迁移数据库与 {copiedImages} 张图片至 {targetDbPath}（重启应用后切换生效）。");
    }
}
