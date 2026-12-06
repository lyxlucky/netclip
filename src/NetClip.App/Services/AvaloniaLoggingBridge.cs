using System.Collections.Concurrent;
using Avalonia.Logging;
using Microsoft.Extensions.Logging;

namespace NetClip.App.Services;

/// <summary>
/// Bridges Avalonia internal diagnostic logs (Binding, Layout, Visual, Platform, Render)
/// into NetClip's unified Microsoft.Extensions.Logging + Serilog pipeline.
/// Warning+ events are always forwarded; lower levels are forwarded only when Trace is active.
/// </summary>
public sealed class AvaloniaLoggingBridge : ILogSink
{
    private readonly ILoggerFactory _loggerFactory;
    private readonly ConcurrentDictionary<string, ILogger> _areaLoggers = new(StringComparer.Ordinal);

    public AvaloniaLoggingBridge(ILoggerFactory loggerFactory)
    {
        _loggerFactory = loggerFactory;
    }

    public bool IsEnabled(LogEventLevel level, string area)
    {
        var mapped = MapLevel(level);
        if (level < LogEventLevel.Warning)
        {
            return GetLogger(area).IsEnabled(LogLevel.Trace);
        }

        return GetLogger(area).IsEnabled(mapped);
    }

    public void Log(LogEventLevel level, string area, object? source, string messageTemplate)
    {
        if (!IsEnabled(level, area))
        {
            return;
        }

        var logger = GetLogger(area);
        var mapped = MapLevel(level);
        logger.Log(
            mapped,
            new EventId(7090, "AvaloniaInternalLog"),
            "[Avalonia.{Area}] ({SourceType}) {AvaloniaMessage}",
            area,
            source?.GetType().Name ?? "none",
            messageTemplate);
    }

    public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
    {
        if (!IsEnabled(level, area))
        {
            return;
        }

        var logger = GetLogger(area);
        var mapped = MapLevel(level);
        var rendered = FormatSafely(messageTemplate, propertyValues);
        logger.Log(
            mapped,
            new EventId(7090, "AvaloniaInternalLog"),
            "[Avalonia.{Area}] ({SourceType}) {AvaloniaMessage}",
            area,
            source?.GetType().Name ?? "none",
            rendered);
    }

    private ILogger GetLogger(string area)
    {
        var key = string.IsNullOrWhiteSpace(area) ? "General" : area;
        return _areaLoggers.GetOrAdd(key, a => _loggerFactory.CreateLogger($"Avalonia.{a}"));
    }

    private static LogLevel MapLevel(LogEventLevel level) => level switch
    {
        LogEventLevel.Verbose => LogLevel.Trace,
        LogEventLevel.Debug => LogLevel.Trace,
        LogEventLevel.Information => LogLevel.Trace,
        LogEventLevel.Warning => LogLevel.Warning,
        LogEventLevel.Error => LogLevel.Error,
        LogEventLevel.Fatal => LogLevel.Critical,
        _ => LogLevel.Debug
    };

    private static string FormatSafely(string template, object?[] values)
    {
        if (values is null || values.Length == 0)
        {
            return template;
        }

        try
        {
            return $"{template} | Args=[{string.Join(", ", values.Select(v => v?.ToString() ?? "null"))}]";
        }
        catch
        {
            return template;
        }
    }
}
