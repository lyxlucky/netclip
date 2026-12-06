using NetClip.Infrastructure.Data;
using Serilog;

namespace NetClip.Infrastructure.Logging;

/// <summary>
/// Bootstraps NetClip's unified Serilog + Microsoft.Extensions.Logging pipeline.
/// </summary>
public static class NetClipLoggingHost
{
    public static NetClipLoggingBootstrapOptions ParseBootstrapOptions(
        string[]? args,
        Func<string, string?>? getEnvironmentVariable = null)
        => NetClipLoggingBootstrapOptions.Parse(args, getEnvironmentVariable);

    public static NetClipLoggingRuntime Initialize(
        ResolvedStoragePaths storagePaths,
        NetClipLoggingBootstrapOptions? options = null,
        TimeProvider? timeProvider = null)
    {
        return new NetClipLoggingRuntime(
            storagePaths.LogsDirectory,
            options ?? new NetClipLoggingBootstrapOptions(),
            timeProvider);
    }

    public static NetClipLoggingRuntime InitializeDirectory(
        string logsDirectory,
        NetClipLoggingBootstrapOptions? options = null,
        TimeProvider? timeProvider = null,
        Action<LoggerConfiguration>? configureAdditionalSinks = null)
    {
        return new NetClipLoggingRuntime(
            logsDirectory,
            options ?? new NetClipLoggingBootstrapOptions(),
            timeProvider,
            configureAdditionalSinks);
    }
}
