using System.Diagnostics;
using System.Globalization;
using System.Text;
using NetClip.Core.Abstractions;

namespace NetClip.Infrastructure.Logging;

public sealed class RollingFileLogger : IAppLogger
{
    public const long DefaultMaxFileSizeBytes = 10L * 1024L * 1024L;
    public const int DefaultRetentionDays = 14;
    public const int DefaultMaxRetainedFiles = 30;

    private readonly object _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly long _maxFileSizeBytes;
    private readonly int _retentionDays;
    private readonly int _maxRetainedFiles;
    private readonly AppLogLevel _minimumLevel;

    private DateOnly _currentLogDate;
    private int _currentSequence;
    private FileStream? _stream;
    private StreamWriter? _writer;
    private bool _disposed;

    public string LogsDirectory { get; }

    public RollingFileLogger(
        string logsDirectory,
        AppLogLevel minimumLevel = AppLogLevel.Info,
        long maxFileSizeBytes = DefaultMaxFileSizeBytes,
        int retentionDays = DefaultRetentionDays,
        int maxRetainedFiles = DefaultMaxRetainedFiles,
        TimeProvider? timeProvider = null)
    {
        LogsDirectory = logsDirectory;
        _minimumLevel = minimumLevel;
        _maxFileSizeBytes = Math.Max(4096, maxFileSizeBytes);
        _retentionDays = Math.Max(1, retentionDays);
        _maxRetainedFiles = Math.Max(2, maxRetainedFiles);
        _timeProvider = timeProvider ?? TimeProvider.System;

        try
        {
            Directory.CreateDirectory(LogsDirectory);
            PruneOldLogs(_timeProvider.GetLocalNow());
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[NetClip] Failed to initialize log directory '{LogsDirectory}': {ex.Message}");
        }
    }

    public void Log(AppLogLevel level, string category, string message, Exception? exception = null)
    {
        if (level < _minimumLevel)
        {
            return;
        }

        var now = _timeProvider.GetLocalNow();
        var formatted = FormatEntry(now, level, category, message, exception);

        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                EnsureWriterFor(now);
                _writer?.Write(formatted);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[NetClip] RollingFileLogger write failed: {ex.Message}");
                CloseWriterLocked();
            }
        }
    }

    private void EnsureWriterFor(DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.DateTime);
        var needRotate = _writer is null
            || _stream is null
            || today != _currentLogDate
            || _stream.Length >= _maxFileSizeBytes;

        if (!needRotate)
        {
            return;
        }

        var dateChanged = today != _currentLogDate;
        CloseWriterLocked();
        Directory.CreateDirectory(LogsDirectory);

        if (dateChanged)
        {
            _currentLogDate = today;
            _currentSequence = 0;
            PruneOldLogs(now);
        }

        var path = ResolveNextWritablePath(today, ref _currentSequence);
        _stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        _writer = new StreamWriter(_stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = true
        };
    }

    private string ResolveNextWritablePath(DateOnly date, ref int sequence)
    {
        var dateStamp = date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        while (true)
        {
            var fileName = sequence == 0
                ? $"netclip-{dateStamp}.log"
                : $"netclip-{dateStamp}.{sequence}.log";
            var candidate = Path.Combine(LogsDirectory, fileName);

            if (!File.Exists(candidate) || new FileInfo(candidate).Length < _maxFileSizeBytes)
            {
                return candidate;
            }

            sequence++;
        }
    }

    private void PruneOldLogs(DateTimeOffset now)
    {
        try
        {
            if (!Directory.Exists(LogsDirectory))
            {
                return;
            }

            var cutoffDate = DateOnly.FromDateTime(now.DateTime).AddDays(-_retentionDays);
            var files = Directory.GetFiles(LogsDirectory, "netclip-*.log")
                .Select(path => new FileInfo(path))
                .OrderByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            for (var i = 0; i < files.Count; i++)
            {
                var file = files[i];
                var tooMany = i >= _maxRetainedFiles;
                var tooOld = TryParseLogDate(file.Name, out var logDate) && logDate < cutoffDate;

                if (tooMany || tooOld)
                {
                    try
                    {
                        file.Delete();
                    }
                    catch (IOException)
                    {
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[NetClip] RollingFileLogger prune failed: {ex.Message}");
        }
    }

    private static bool TryParseLogDate(string fileName, out DateOnly date)
    {
        // Expected: netclip-YYYYMMDD.log or netclip-YYYYMMDD.N.log
        date = default;
        if (!fileName.StartsWith("netclip-", StringComparison.OrdinalIgnoreCase) || fileName.Length < 16)
        {
            return false;
        }

        var datePart = fileName.AsSpan(8, 8);
        return DateOnly.TryParseExact(datePart, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    private static string FormatEntry(DateTimeOffset timestamp, AppLogLevel level, string category, string message, Exception? exception)
    {
        var sb = new StringBuilder(160);
        sb.Append(timestamp.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture));
        sb.Append(" [");
        sb.Append(level switch
        {
            AppLogLevel.Debug => "DEBUG",
            AppLogLevel.Info => "INFO",
            AppLogLevel.Warning => "WARN",
            AppLogLevel.Error => "ERROR",
            AppLogLevel.Fatal => "FATAL",
            _ => "INFO"
        });
        sb.Append("] [");
        sb.Append(string.IsNullOrWhiteSpace(category) ? "App" : category);
        sb.Append("] ");
        sb.Append(message.Replace("\r\n", " ").Replace('\n', ' '));
        sb.AppendLine();

        if (exception is not null)
        {
            foreach (var line in exception.ToString().Split('\n'))
            {
                sb.Append("  ");
                sb.AppendLine(line.TrimEnd('\r'));
            }
        }

        return sb.ToString();
    }

    private void CloseWriterLocked()
    {
        try
        {
            _writer?.Dispose();
        }
        catch
        {
        }

        try
        {
            _stream?.Dispose();
        }
        catch
        {
        }

        _writer = null;
        _stream = null;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CloseWriterLocked();
        }
    }
}
