using System.Text;
using NetClip.Infrastructure.Data;

namespace NetClip.App.Services;

/// <summary>
/// Parses desktop startup arguments and environment overrides for isolated profile/E2E runs
/// (<c>--data-dir</c>, <c>--instance-id</c>, <c>--minimized</c>).
/// </summary>
public sealed record AppLaunchOptions(
    string? DataDirectoryOverride = null,
    string? InstanceId = null,
    bool StartMinimized = false)
{
    public const string DataDirectoryArg = "--data-dir";
    public const string InstanceIdArg = "--instance-id";
    public const string DataDirectoryEnvVar = "NETCLIP_DATA_DIR";
    public const string InstanceIdEnvVar = "NETCLIP_INSTANCE_ID";

    public static AppLaunchOptions Parse(
        string[]? args,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        getEnvironmentVariable ??= Environment.GetEnvironmentVariable;

        string? dataDir = NormalizeOptionalPath(getEnvironmentVariable(DataDirectoryEnvVar));
        string? instanceId = SanitizeInstanceId(getEnvironmentVariable(InstanceIdEnvVar));
        var startMinimized = false;

        if (args is not null)
        {
            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (string.IsNullOrWhiteSpace(arg))
                {
                    continue;
                }

                if (string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(arg, "/minimized", StringComparison.OrdinalIgnoreCase))
                {
                    startMinimized = true;
                }
                else if (arg.StartsWith(DataDirectoryArg + "=", StringComparison.OrdinalIgnoreCase))
                {
                    var parsed = NormalizeOptionalPath(arg[(DataDirectoryArg.Length + 1)..]);
                    if (parsed is not null)
                    {
                        dataDir = parsed;
                    }
                }
                else if (string.Equals(arg, DataDirectoryArg, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    var parsed = NormalizeOptionalPath(args[++i]);
                    if (parsed is not null)
                    {
                        dataDir = parsed;
                    }
                }
                else if (arg.StartsWith(InstanceIdArg + "=", StringComparison.OrdinalIgnoreCase))
                {
                    var parsed = SanitizeInstanceId(arg[(InstanceIdArg.Length + 1)..]);
                    if (parsed is not null)
                    {
                        instanceId = parsed;
                    }
                }
                else if (string.Equals(arg, InstanceIdArg, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    var parsed = SanitizeInstanceId(args[++i]);
                    if (parsed is not null)
                    {
                        instanceId = parsed;
                    }
                }
            }
        }

        return new AppLaunchOptions(
            DataDirectoryOverride: dataDir,
            InstanceId: instanceId,
            StartMinimized: startMinimized);
    }

    public ResolvedStoragePaths ResolveStoragePaths(
        string? appBaseDirectory = null,
        string? defaultDataDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(DataDirectoryOverride))
        {
            return StoragePathResolver.Resolve(appBaseDirectory, defaultDataDirectory);
        }

        var fullDir = Path.GetFullPath(DataDirectoryOverride);
        return new ResolvedStoragePaths(
            IsPortableMode: false,
            DataDirectory: fullDir,
            DatabasePath: Path.Combine(fullDir, "netclip.db"),
            ImagesDirectory: Path.Combine(fullDir, "images"),
            LogsDirectory: Path.Combine(fullDir, "logs"),
            ConfiguredCustomDatabasePath: null,
            UrlPreviewCacheDirectory: Path.Combine(fullDir, "cache", "url_previews"),
            StoragePointerDirectory: fullDir);
    }

    public static string? SanitizeInstanceId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        var sb = new StringBuilder(Math.Min(trimmed.Length, 64));
        foreach (var ch in trimmed)
        {
            if (sb.Length >= 64)
            {
                break;
            }

            if (char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')
            {
                sb.Append(ch);
            }
        }

        return sb.Length == 0 ? null : sb.ToString();
    }

    private static string? NormalizeOptionalPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var cleaned = StoragePathResolver.NormalizeRawPathInput(raw);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return null;
        }

        var expanded = Environment.ExpandEnvironmentVariables(cleaned);
        try
        {
            return Path.GetFullPath(expanded);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
