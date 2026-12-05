namespace NetClip.Core.Abstractions;

public enum AppLogLevel
{
    Debug = 0,
    Info = 1,
    Warning = 2,
    Error = 3,
    Fatal = 4
}

public interface IAppLogger : IDisposable
{
    string? LogsDirectory { get; }
    void Log(AppLogLevel level, string category, string message, Exception? exception = null);
}

public static class AppLoggerExtensions
{
    public static void LogDebug(this IAppLogger logger, string category, string message)
        => logger.Log(AppLogLevel.Debug, category, message);

    public static void LogInfo(this IAppLogger logger, string category, string message)
        => logger.Log(AppLogLevel.Info, category, message);

    public static void LogWarning(this IAppLogger logger, string category, string message, Exception? exception = null)
        => logger.Log(AppLogLevel.Warning, category, message, exception);

    public static void LogError(this IAppLogger logger, string category, string message, Exception? exception = null)
        => logger.Log(AppLogLevel.Error, category, message, exception);

    public static void LogFatal(this IAppLogger logger, string category, string message, Exception? exception = null)
        => logger.Log(AppLogLevel.Fatal, category, message, exception);
}

public sealed class NullAppLogger : IAppLogger
{
    public static NullAppLogger Instance { get; } = new();

    private NullAppLogger()
    {
    }

    public string? LogsDirectory => null;

    public void Log(AppLogLevel level, string category, string message, Exception? exception = null)
    {
    }

    public void Dispose()
    {
    }
}
