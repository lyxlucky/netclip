using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace NetClip.TestKit.Harness;

public sealed record TestLogEntry(
    string Category,
    LogLevel Level,
    EventId EventId,
    string Message,
    Exception? Exception,
    IReadOnlyDictionary<string, object?> Properties);

/// <summary>
/// Thread-safe in-memory ILoggerProvider with Never-Log secret leak assertion helpers.
/// </summary>
public sealed class TestInMemoryLoggerProvider : ILoggerProvider, ISupportExternalScope
{
    private readonly ConcurrentQueue<TestLogEntry> _entries = new();
    private IExternalScopeProvider _scopeProvider = new LoggerExternalScopeProvider();

    public IReadOnlyList<TestLogEntry> Entries => _entries.ToArray();

    public ILogger CreateLogger(string categoryName)
        => new ScopedLogger(categoryName, _entries, () => _scopeProvider);

    public ILogger<T> CreateLogger<T>()
        => new TypedLogger<T>(CreateLogger(typeof(T).FullName ?? typeof(T).Name));

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopeProvider = scopeProvider;

    public void Clear()
    {
        while (_entries.TryDequeue(out _))
        {
        }
    }

    public bool ContainsText(string forbiddenText)
    {
        if (string.IsNullOrEmpty(forbiddenText))
        {
            return false;
        }

        foreach (var entry in _entries)
        {
            if (entry.Message.Contains(forbiddenText, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (entry.Exception?.ToString().Contains(forbiddenText, StringComparison.OrdinalIgnoreCase) == true)
            {
                return true;
            }

            foreach (var kv in entry.Properties)
            {
                if (kv.Value?.ToString()?.Contains(forbiddenText, StringComparison.OrdinalIgnoreCase) == true)
                {
                    return true;
                }
            }
        }

        return false;
    }

    public void Dispose()
    {
    }

    private sealed class TypedLogger<T>(ILogger inner) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);
        public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => inner.Log(logLevel, eventId, state, exception, formatter);
    }

    private sealed class ScopedLogger(
        string category,
        ConcurrentQueue<TestLogEntry> entries,
        Func<IExternalScopeProvider> scopeProviderAccessor) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
            => scopeProviderAccessor().Push(state);

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var props = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

            scopeProviderAccessor().ForEachScope((scope, acc) =>
            {
                if (scope is IEnumerable<KeyValuePair<string, object?>> kvs)
                {
                    foreach (var kv in kvs)
                    {
                        acc[kv.Key] = kv.Value;
                    }
                }
            }, props);

            if (state is IEnumerable<KeyValuePair<string, object?>> stateKvs)
            {
                foreach (var kv in stateKvs)
                {
                    props[kv.Key] = kv.Value;
                }
            }

            entries.Enqueue(new TestLogEntry(
                category,
                logLevel,
                eventId,
                formatter(state, exception),
                exception,
                props));
        }
    }
}
