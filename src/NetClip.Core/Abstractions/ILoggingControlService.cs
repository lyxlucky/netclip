namespace NetClip.Core.Abstractions;

public enum AppLogLevelOption
{
    Warning = 0,
    Information = 1,
    Debug = 2,
    Trace = 3
}

public enum LogLevelSource
{
    Default = 0,
    Settings = 1,
    Environment = 2,
    CommandLine = 3,
    RuntimeSwitch = 4,
    AutoReverted = 5
}

public sealed record LogStorageSummary(
    string LogsDirectory,
    int FileCount,
    long TotalBytes);

/// <summary>
/// Controls runtime logging level, structured JSON output, log directory maintenance,
/// and crash-safe flushing without coupling consumers to a concrete logging framework.
/// </summary>
public interface ILoggingControlService
{
    string LogsDirectory { get; }
    AppLogLevelOption EffectiveLevel { get; }
    LogLevelSource EffectiveLevelSource { get; }
    bool IsLevelOverriddenByStartup { get; }
    bool StructuredJsonLogEnabled { get; }
    DateTimeOffset? DebugAutoRevertAtUtc { get; }
    long DroppedEventCount { get; }

    event EventHandler? LoggingStateChanged;

    void SetMinimumLevel(AppLogLevelOption level, bool autoRevertAfter30Min = false);
    void ApplySettings(AppLogLevelOption configuredLevel, bool autoRevertDebugAfter30Min, bool enableStructuredJsonLog);
    LogStorageSummary GetLogStorageSummary();
    int CleanupHistoricalLogs();
    int PruneExpiredLogs(int retentionDays) => 0;
    void Flush();
}

public sealed class NullLoggingControlService : ILoggingControlService
{
    public static NullLoggingControlService Instance { get; } = new();

    private NullLoggingControlService()
    {
    }

    public string LogsDirectory => string.Empty;
    public AppLogLevelOption EffectiveLevel => AppLogLevelOption.Information;
    public LogLevelSource EffectiveLevelSource => LogLevelSource.Default;
    public bool IsLevelOverriddenByStartup => false;
    public bool StructuredJsonLogEnabled => false;
    public DateTimeOffset? DebugAutoRevertAtUtc => null;
    public long DroppedEventCount => 0;

    public event EventHandler? LoggingStateChanged
    {
        add { }
        remove { }
    }

    public void SetMinimumLevel(AppLogLevelOption level, bool autoRevertAfter30Min = false)
    {
    }

    public void ApplySettings(AppLogLevelOption configuredLevel, bool autoRevertDebugAfter30Min, bool enableStructuredJsonLog)
    {
    }

    public LogStorageSummary GetLogStorageSummary() => new(string.Empty, 0, 0);

    public int CleanupHistoricalLogs() => 0;

    public void Flush()
    {
    }
}
