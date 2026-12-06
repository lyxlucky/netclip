using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;
using NetClip.Core.Abstractions;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Serilog.Formatting.Compact;
using Serilog.Sinks.Async;

namespace NetClip.Infrastructure.Logging;

/// <summary>
/// Owns the live Serilog + Microsoft.Extensions.Logging pipeline, dynamic LoggingLevelSwitch,
/// optional CLEF JSONL output toggle, 30-minute Debug auto-revert timer, and crash-safe flush.
/// </summary>
public sealed class NetClipLoggingRuntime : ILoggingControlService, IDisposable
{
    public static readonly TimeSpan DefaultDebugAutoRevertDuration = TimeSpan.FromMinutes(30);

    public const string DefaultTextOutputTemplate =
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [T:{ThreadId:D2}] [{SourceContext}] {CorrelationPrefix}{Message:lj}{NewLine}{Exception}";

    private readonly object _gate = new();
    private readonly TimeProvider _timeProvider;
    private readonly LoggingLevelSwitch _levelSwitch;
    private readonly AsyncSinkMonitor _asyncMonitor;
    private readonly Logger _serilogLogger;
    private readonly SerilogLoggerFactory _loggerFactory;
    private readonly bool _hasStartupLevelOverride;
    private readonly bool _hasStartupJsonOverride;

    private AppLogLevelOption _effectiveLevel;
    private LogLevelSource _effectiveLevelSource;
    private volatile bool _structuredJsonLogEnabled;
    private DateTimeOffset? _debugAutoRevertAtUtc;
    private ITimer? _autoRevertTimer;
    private bool _disposed;

    public string LogsDirectory { get; }
    public ILoggerFactory LoggerFactory => _loggerFactory;
    public Serilog.ILogger RootSerilogLogger => _serilogLogger;

    public AppLogLevelOption EffectiveLevel
    {
        get { lock (_gate) return _effectiveLevel; }
    }

    public LogLevelSource EffectiveLevelSource
    {
        get { lock (_gate) return _effectiveLevelSource; }
    }

    public bool IsLevelOverriddenByStartup => _hasStartupLevelOverride;
    public bool StructuredJsonLogEnabled => _structuredJsonLogEnabled;

    public DateTimeOffset? DebugAutoRevertAtUtc
    {
        get { lock (_gate) return _debugAutoRevertAtUtc; }
    }

    public long DroppedEventCount => _asyncMonitor.DroppedMessagesCount;

    public event EventHandler? LoggingStateChanged;

    internal NetClipLoggingRuntime(
        string logsDirectory,
        NetClipLoggingBootstrapOptions options,
        TimeProvider? timeProvider = null,
        Action<LoggerConfiguration>? configureAdditionalSinks = null)
    {
        LogsDirectory = logsDirectory;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _hasStartupLevelOverride = options.StartupLevelOverride.HasValue;
        _hasStartupJsonOverride = options.EnableStructuredJsonLogOverride.HasValue;
        _effectiveLevel = options.StartupLevelOverride ?? AppLogLevelOption.Information;
        _effectiveLevelSource = options.StartupLevelOverride.HasValue ? options.StartupLevelSource : LogLevelSource.Default;
        _structuredJsonLogEnabled = options.EnableStructuredJsonLogOverride ?? false;
        _levelSwitch = new LoggingLevelSwitch(ToSerilogLevel(_effectiveLevel));
        _asyncMonitor = new AsyncSinkMonitor();

        try
        {
            Directory.CreateDirectory(LogsDirectory);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[NetClip] Failed to create logs directory '{LogsDirectory}': {ex.Message}");
        }

        var textLogPath = Path.Combine(LogsDirectory, "netclip-.log");
        var clefLogPath = Path.Combine(LogsDirectory, "netclip-.clef");
        var maxFileSize = Math.Max(4096L, options.MaxFileSizeBytes);
        var retainedFiles = Math.Max(2, options.MaxRetainedFiles);
        var retentionSpan = TimeSpan.FromDays(Math.Max(1, options.RetentionDays));
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var bufferSize = Math.Max(256, options.AsyncBufferSize);

        var config = new LoggerConfiguration()
            .MinimumLevel.ControlledBy(_levelSwitch)
            .Enrich.FromLogContext()
            .Enrich.With<SensitivePropertyRedactionEnricher>()
            .Enrich.With<CorrelationEnricher>()
            .Destructure.With<SensitiveDataRedactionPolicy>();

        if (options.UseAsyncSink)
        {
            config.WriteTo.Async(
                wt => wt.File(
                    path: textLogPath,
                    outputTemplate: DefaultTextOutputTemplate,
                    rollingInterval: RollingInterval.Day,
                    rollOnFileSizeLimit: true,
                    fileSizeLimitBytes: maxFileSize,
                    retainedFileCountLimit: retainedFiles,
                    retainedFileTimeLimit: retentionSpan,
                    encoding: utf8NoBom,
                    shared: false,
                    flushToDiskInterval: TimeSpan.FromSeconds(2)),
                bufferSize: bufferSize,
                blockWhenFull: false,
                monitor: _asyncMonitor);

            config.WriteTo.Conditional(
                _ => _structuredJsonLogEnabled,
                cond => cond.Async(
                    wt => wt.File(
                        formatter: new CompactJsonFormatter(),
                        path: clefLogPath,
                        rollingInterval: RollingInterval.Day,
                        rollOnFileSizeLimit: true,
                        fileSizeLimitBytes: maxFileSize,
                        retainedFileCountLimit: retainedFiles,
                        retainedFileTimeLimit: retentionSpan,
                        encoding: utf8NoBom,
                        shared: false,
                        flushToDiskInterval: TimeSpan.FromSeconds(2)),
                    bufferSize: bufferSize,
                    blockWhenFull: false));
        }
        else
        {
            config.WriteTo.File(
                path: textLogPath,
                outputTemplate: DefaultTextOutputTemplate,
                rollingInterval: RollingInterval.Day,
                rollOnFileSizeLimit: true,
                fileSizeLimitBytes: maxFileSize,
                retainedFileCountLimit: retainedFiles,
                retainedFileTimeLimit: retentionSpan,
                encoding: utf8NoBom,
                shared: false);

            config.WriteTo.Conditional(
                _ => _structuredJsonLogEnabled,
                cond => cond.File(
                    formatter: new CompactJsonFormatter(),
                    path: clefLogPath,
                    rollingInterval: RollingInterval.Day,
                    rollOnFileSizeLimit: true,
                    fileSizeLimitBytes: maxFileSize,
                    retainedFileCountLimit: retainedFiles,
                    retainedFileTimeLimit: retentionSpan,
                    encoding: utf8NoBom,
                    shared: false));
        }

#if DEBUG
        config.WriteTo.Debug(outputTemplate: DefaultTextOutputTemplate);
#endif

        configureAdditionalSinks?.Invoke(config);

        _serilogLogger = config.CreateLogger();
        _loggerFactory = new SerilogLoggerFactory(_serilogLogger, dispose: false);
    }

    public ILogger<T> CreateLogger<T>() => _loggerFactory.CreateLogger<T>();

    public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName)
        => _loggerFactory.CreateLogger(categoryName);

    public void SetMinimumLevel(AppLogLevelOption level, bool autoRevertAfter30Min = false)
    {
        AppLogLevelOption oldLevel;
        bool changed;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            oldLevel = _effectiveLevel;
            changed = oldLevel != level;
            _effectiveLevel = level;
            _effectiveLevelSource = LogLevelSource.RuntimeSwitch;
            _levelSwitch.MinimumLevel = ToSerilogLevel(level);

            ConfigureAutoRevertLocked(level, autoRevertAfter30Min);
        }

        if (changed)
        {
            _serilogLogger.ForContext("SourceContext", nameof(NetClipLoggingRuntime)).Information(
                "Runtime log level changed from {OldLevel} to {NewLevel} (AutoRevert30Min={AutoRevert}).",
                oldLevel,
                level,
                autoRevertAfter30Min && level >= AppLogLevelOption.Debug);
        }

        LoggingStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ApplySettings(
        AppLogLevelOption configuredLevel,
        bool autoRevertDebugAfter30Min,
        bool enableStructuredJsonLog)
    {
        AppLogLevelOption previousLevel;
        AppLogLevelOption appliedLevel;
        LogLevelSource appliedSource;
        bool levelChanged = false;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (!_hasStartupJsonOverride)
            {
                _structuredJsonLogEnabled = enableStructuredJsonLog;
            }

            previousLevel = _effectiveLevel;
            if (_hasStartupLevelOverride)
            {
                appliedLevel = _effectiveLevel;
                appliedSource = _effectiveLevelSource;
            }
            else
            {
                appliedLevel = configuredLevel;
                appliedSource = LogLevelSource.Settings;
                levelChanged = previousLevel != appliedLevel;
                _effectiveLevel = appliedLevel;
                _effectiveLevelSource = appliedSource;
                _levelSwitch.MinimumLevel = ToSerilogLevel(appliedLevel);
                ConfigureAutoRevertLocked(appliedLevel, autoRevertDebugAfter30Min);
            }
        }

        if (levelChanged)
        {
            _serilogLogger.ForContext("SourceContext", nameof(NetClipLoggingRuntime)).Information(
                "Applied logging settings: Level={NewLevel} (Source={Source}, Previous={OldLevel}, ClefJson={ClefEnabled}, AutoRevert30Min={AutoRevert}).",
                appliedLevel,
                appliedSource,
                previousLevel,
                _structuredJsonLogEnabled,
                autoRevertDebugAfter30Min);
        }

        LoggingStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public LogStorageSummary GetLogStorageSummary()
    {
        if (string.IsNullOrWhiteSpace(LogsDirectory) || !Directory.Exists(LogsDirectory))
        {
            return new LogStorageSummary(LogsDirectory, 0, 0);
        }

        var count = 0;
        long totalBytes = 0;
        try
        {
            foreach (var file in EnumerateLogFiles())
            {
                try
                {
                    var info = new FileInfo(file);
                    if (info.Exists)
                    {
                        count++;
                        totalBytes += info.Length;
                    }
                }
                catch
                {
                }
            }
        }
        catch
        {
        }

        return new LogStorageSummary(LogsDirectory, count, totalBytes);
    }

    public int CleanupHistoricalLogs()
    {
        if (string.IsNullOrWhiteSpace(LogsDirectory) || !Directory.Exists(LogsDirectory))
        {
            return 0;
        }

        var deleted = 0;
        foreach (var file in EnumerateLogFiles())
        {
            try
            {
                // Skip currently open/active log files cleanly when locked by the file sink
                File.Delete(file);
                deleted++;
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        if (deleted > 0)
        {
            _serilogLogger.ForContext("SourceContext", nameof(NetClipLoggingRuntime)).Information(
                "Cleaned up {DeletedLogFiles} historical log file(s) from logs directory.",
                deleted);
        }

        return deleted;
    }

    public int PruneExpiredLogs(int retentionDays)
    {
        if (string.IsNullOrWhiteSpace(LogsDirectory) || !Directory.Exists(LogsDirectory))
        {
            return 0;
        }

        var cutoffUtc = _timeProvider.GetUtcNow().AddDays(-Math.Clamp(retentionDays, 1, 365));
        var deleted = 0;
        foreach (var file in EnumerateLogFiles())
        {
            try
            {
                var info = new FileInfo(file);
                if (info.Exists && info.LastWriteTimeUtc < cutoffUtc.UtcDateTime)
                {
                    info.Delete();
                    deleted++;
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return deleted;
    }

    public void Flush()
    {
        // Note: SerilogLogger.Dispose() drains the async sink queue completely.
        // For mid-lifetime critical flush without tearing down the runtime, emit a barrier flush when disposing.
        // Callers terminating the process should call Dispose() (or FlushAndClose()).
        var dropped = DroppedEventCount;
        if (dropped > 0)
        {
            _serilogLogger.ForContext("SourceContext", nameof(NetClipLoggingRuntime)).Warning(
                "Async log sink dropped {DroppedCount} event(s) due to queue saturation.",
                dropped);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _autoRevertTimer?.Dispose();
            _autoRevertTimer = null;
            _debugAutoRevertAtUtc = null;
        }

        try
        {
            Flush();
        }
        catch
        {
        }

        try
        {
            _loggerFactory.Dispose();
        }
        catch
        {
        }

        try
        {
            _serilogLogger.Dispose();
        }
        catch
        {
        }
    }

    private void ConfigureAutoRevertLocked(AppLogLevelOption level, bool autoRevertAfter30Min)
    {
        _autoRevertTimer?.Dispose();
        _autoRevertTimer = null;
        _debugAutoRevertAtUtc = null;

        if (autoRevertAfter30Min && level >= AppLogLevelOption.Debug)
        {
            _debugAutoRevertAtUtc = _timeProvider.GetUtcNow().Add(DefaultDebugAutoRevertDuration);
            _autoRevertTimer = _timeProvider.CreateTimer(
                OnAutoRevertTimerElapsed,
                null,
                DefaultDebugAutoRevertDuration,
                Timeout.InfiniteTimeSpan);
        }
    }

    private void OnAutoRevertTimerElapsed(object? state)
    {
        AppLogLevelOption oldLevel;
        lock (_gate)
        {
            if (_disposed || _effectiveLevel < AppLogLevelOption.Debug)
            {
                return;
            }

            oldLevel = _effectiveLevel;
            _effectiveLevel = AppLogLevelOption.Information;
            _effectiveLevelSource = LogLevelSource.AutoReverted;
            _levelSwitch.MinimumLevel = LogEventLevel.Information;
            _debugAutoRevertAtUtc = null;
            _autoRevertTimer?.Dispose();
            _autoRevertTimer = null;
        }

        _serilogLogger.ForContext("SourceContext", nameof(NetClipLoggingRuntime)).Information(
            "Debug logging auto-reverted from {OldLevel} to {NewLevel} after {AutoRevertMinutes} minutes.",
            oldLevel,
            AppLogLevelOption.Information,
            (int)DefaultDebugAutoRevertDuration.TotalMinutes);

        LoggingStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private IEnumerable<string> EnumerateLogFiles()
    {
        foreach (var f in Directory.EnumerateFiles(LogsDirectory, "netclip-*.log", SearchOption.TopDirectoryOnly))
        {
            yield return f;
        }

        foreach (var f in Directory.EnumerateFiles(LogsDirectory, "netclip-*.clef", SearchOption.TopDirectoryOnly))
        {
            yield return f;
        }
    }

    public static LogEventLevel ToSerilogLevel(AppLogLevelOption level) => level switch
    {
        AppLogLevelOption.Warning => LogEventLevel.Warning,
        AppLogLevelOption.Information => LogEventLevel.Information,
        AppLogLevelOption.Debug => LogEventLevel.Debug,
        AppLogLevelOption.Trace => LogEventLevel.Verbose,
        _ => LogEventLevel.Information
    };

    private sealed class AsyncSinkMonitor : IAsyncLogEventSinkMonitor
    {
        private volatile IAsyncLogEventSinkInspector? _inspector;

        public long DroppedMessagesCount
        {
            get
            {
                var inspector = _inspector;
                if (inspector is null)
                {
                    return 0;
                }

                try
                {
                    return inspector.DroppedMessagesCount;
                }
                catch (ObjectDisposedException)
                {
                    return 0;
                }
            }
        }

        public void StartMonitoring(IAsyncLogEventSinkInspector inspector) => _inspector = inspector;

        public void StopMonitoring(IAsyncLogEventSinkInspector inspector) => _inspector = null;
    }
}
