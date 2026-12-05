using System.Text.Json;

namespace NetClip.Infrastructure.Data;

public sealed record ResolvedStoragePaths(
    bool IsPortableMode,
    string DataDirectory,
    string DatabasePath,
    string ImagesDirectory,
    string LogsDirectory,
    string? ConfiguredCustomDatabasePath);

/// <summary>
/// Resolves NetClip's database, image cache, and log paths with support for:
/// 1. Portable Mode: detected automatically when `portable.flag` exists next to the executable.
/// 2. Custom DB Path: persisted in `%LocalAppData%\NetClip\storage.json` with environment variable expansion
///    (e.g. `%USERPROFILE%\OneDrive\NetClip\%COMPUTERNAME%.db`).
/// 3. Standard Mode: defaults to `%LocalAppData%\NetClip\netclip.db`.
/// </summary>
public static class StoragePathResolver
{
    public const string PortableFlagFileName = "portable.flag";
    public const string StoragePointerFileName = "storage.json";

    private sealed record StoragePointerConfig(string? CustomDatabasePath);

    public static ResolvedStoragePaths Resolve(
        string? appBaseDirectory = null,
        string? defaultDataDirectory = null)
    {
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
                ConfiguredCustomDatabasePath: null);
        }

        // 2. Custom DB path (with environment variable expansion)
        var rawCustom = ReadConfiguredCustomDatabasePath(stdDir);
        if (!string.IsNullOrWhiteSpace(rawCustom))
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
                ConfiguredCustomDatabasePath: rawCustom);
        }

        // 3. Standard local app data
        return new ResolvedStoragePaths(
            IsPortableMode: false,
            DataDirectory: stdDir,
            DatabasePath: Path.Combine(stdDir, "netclip.db"),
            ImagesDirectory: Path.Combine(stdDir, "images"),
            LogsDirectory: Path.Combine(stdDir, "logs"),
            ConfiguredCustomDatabasePath: null);
    }

    public static string ExpandPath(string rawPath)
    {
        var expanded = Environment.ExpandEnvironmentVariables(rawPath.Trim());
        return Path.GetFullPath(expanded);
    }

    public static string? ReadConfiguredCustomDatabasePath(string? defaultDataDirectory = null)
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
        catch
        {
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
        File.WriteAllText(pointerPath, json);
    }
}
