using NetClip.Core.Abstractions;
using Serilog.Events;

namespace NetClip.Infrastructure.Logging;

/// <summary>
/// Transitional adapter that routes legacy IAppLogger calls into the unified Serilog pipeline
/// during phased migration to Microsoft.Extensions.Logging.ILogger&lt;T&gt;.
/// </summary>
internal sealed class SerilogAppLoggerAdapter : IAppLogger
{
    private readonly Serilog.ILogger _serilogLogger;

    public string? LogsDirectory { get; }

    public SerilogAppLoggerAdapter(Serilog.ILogger serilogLogger, string? logsDirectory)
    {
        _serilogLogger = serilogLogger;
        LogsDirectory = logsDirectory;
    }

    public void Log(AppLogLevel level, string category, string message, Exception? exception = null)
    {
        var serilogLevel = level switch
        {
            AppLogLevel.Debug => LogEventLevel.Debug,
            AppLogLevel.Info => LogEventLevel.Information,
            AppLogLevel.Warning => LogEventLevel.Warning,
            AppLogLevel.Error => LogEventLevel.Error,
            AppLogLevel.Fatal => LogEventLevel.Fatal,
            _ => LogEventLevel.Information
        };

        var contextual = _serilogLogger.ForContext("SourceContext", string.IsNullOrWhiteSpace(category) ? "App" : category);
        if (exception is not null)
        {
            contextual.Write(serilogLevel, exception, "{Message}", message);
        }
        else
        {
            contextual.Write(serilogLevel, "{Message}", message);
        }
    }

    public void Dispose()
    {
        // Lifetime is owned by NetClipLoggingRuntime.
    }
}
