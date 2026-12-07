using System.Collections.Concurrent;
using Avalonia.Logging;
using AwesomeAssertions;

namespace NetClip.Tests.Ui.Harness;

/// <summary>
/// RAII guard that temporarily replaces Avalonia's global <see cref="Logger.Sink"/> to capture
/// all <see cref="LogArea.Binding"/> warnings/errors during headless UI tests and restores the
/// previous sink on disposal.
/// </summary>
internal sealed class BindingWarningCaptureScope : IDisposable
{
    private readonly ILogSink? _previousSink;
    private readonly CaptureSink _sink = new();
    private bool _disposed;

    private BindingWarningCaptureScope()
    {
        _previousSink = Logger.Sink;
        Logger.Sink = _sink;
    }

    public static BindingWarningCaptureScope Start() => new();

    public IReadOnlyCollection<string> Warnings => _sink.Warnings;

    public void AssertZeroWarnings(string because)
    {
        _sink.Warnings.Should().BeEmpty(because);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Logger.Sink = _previousSink;
    }

    private sealed class CaptureSink : ILogSink
    {
        public ConcurrentQueue<string> Warnings { get; } = new();

        public bool IsEnabled(LogEventLevel level, string area) =>
            level >= LogEventLevel.Warning && string.Equals(area, LogArea.Binding, StringComparison.Ordinal);

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate)
        {
            if (IsEnabled(level, area))
            {
                Warnings.Enqueue($"({source?.GetType().Name}) {messageTemplate}");
            }
        }

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
        {
            if (IsEnabled(level, area))
            {
                Warnings.Enqueue($"({source?.GetType().Name}) {messageTemplate} | Args=[{string.Join(", ", propertyValues)}]");
            }
        }
    }
}
