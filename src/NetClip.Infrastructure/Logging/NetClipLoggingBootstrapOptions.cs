using NetClip.Core.Abstractions;

namespace NetClip.Infrastructure.Logging;

public sealed record NetClipLoggingBootstrapOptions(
    AppLogLevelOption? StartupLevelOverride = null,
    LogLevelSource StartupLevelSource = LogLevelSource.Default,
    bool? EnableStructuredJsonLogOverride = null,
    long MaxFileSizeBytes = 10L * 1024L * 1024L,
    int RetentionDays = 14,
    int MaxRetainedFiles = 30,
    int AsyncBufferSize = 4096,
    bool UseAsyncSink = true)
{
    public const string LogLevelEnvVar = "NETCLIP_LOG_LEVEL";
    public const string DiagnosticLogEnvVar = "NETCLIP_DIAGNOSTIC_LOG";

    public static NetClipLoggingBootstrapOptions Parse(
        string[]? args,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        getEnvironmentVariable ??= Environment.GetEnvironmentVariable;

        AppLogLevelOption? levelOverride = null;
        var levelSource = LogLevelSource.Default;
        bool? jsonOverride = null;

        // 1. Environment variables (lower precedence than CLI args)
        var envLevelRaw = getEnvironmentVariable(LogLevelEnvVar);
        if (TryParseLogLevel(envLevelRaw, out var envLevel))
        {
            levelOverride = envLevel;
            levelSource = LogLevelSource.Environment;
        }

        var envDiagRaw = getEnvironmentVariable(DiagnosticLogEnvVar);
        if (TryParseBool(envDiagRaw, out var envDiag))
        {
            jsonOverride = envDiag;
        }

        // 2. CLI arguments (highest precedence)
        if (args is not null)
        {
            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (string.IsNullOrWhiteSpace(arg))
                {
                    continue;
                }

                if (arg.StartsWith("--log-level=", StringComparison.OrdinalIgnoreCase))
                {
                    var val = arg["--log-level=".Length..];
                    if (TryParseLogLevel(val, out var cliLevel))
                    {
                        levelOverride = cliLevel;
                        levelSource = LogLevelSource.CommandLine;
                    }
                }
                else if (string.Equals(arg, "--log-level", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    if (TryParseLogLevel(args[i + 1], out var cliLevel))
                    {
                        levelOverride = cliLevel;
                        levelSource = LogLevelSource.CommandLine;
                        i++;
                    }
                }
                else if (string.Equals(arg, "--verbose", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(arg, "--debug-log", StringComparison.OrdinalIgnoreCase))
                {
                    levelOverride = AppLogLevelOption.Debug;
                    levelSource = LogLevelSource.CommandLine;
                }
                else if (string.Equals(arg, "--trace-log", StringComparison.OrdinalIgnoreCase))
                {
                    levelOverride = AppLogLevelOption.Trace;
                    levelSource = LogLevelSource.CommandLine;
                }
                else if (string.Equals(arg, "--diagnostic-log", StringComparison.OrdinalIgnoreCase))
                {
                    jsonOverride = true;
                }
            }
        }

        return new NetClipLoggingBootstrapOptions(
            StartupLevelOverride: levelOverride,
            StartupLevelSource: levelSource,
            EnableStructuredJsonLogOverride: jsonOverride);
    }

    public static bool TryParseLogLevel(string? raw, out AppLogLevelOption level)
    {
        level = AppLogLevelOption.Information;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "warn":
            case "warning":
                level = AppLogLevelOption.Warning;
                return true;
            case "info":
            case "information":
                level = AppLogLevelOption.Information;
                return true;
            case "debug":
                level = AppLogLevelOption.Debug;
                return true;
            case "trace":
            case "verbose":
                level = AppLogLevelOption.Trace;
                return true;
            default:
                return false;
        }
    }

    private static bool TryParseBool(string? raw, out bool value)
    {
        value = false;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "1":
            case "true":
            case "yes":
            case "on":
                value = true;
                return true;
            case "0":
            case "false":
            case "no":
            case "off":
                value = false;
                return true;
            default:
                return false;
        }
    }
}
