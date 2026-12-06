using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace NetClip.Tests.TestHelpers;

public sealed record CapturedLogRecord(
    string Category,
    LogLevel Level,
    EventId EventId,
    string Message,
    Exception? Exception,
    IReadOnlyDictionary<string, object?> Properties);

/// <summary>
/// Thread-safe in-memory ILoggerProvider for asserting structured log events, EventIds, and scopes in unit tests.
/// </summary>
public sealed class InMemoryLoggerProvider : ILoggerProvider, ISupportExternalScope
{
    private readonly ConcurrentQueue<CapturedLogRecord> _records = new();
    private IExternalScopeProvider _scopeProvider = new LoggerExternalScopeProvider();

    public IReadOnlyList<CapturedLogRecord> Records => _records.ToArray();

    public ILogger CreateLogger(string categoryName) => new InMemoryLogger(categoryName, _records, () => _scopeProvider);

    public ILogger<T> CreateLogger<T>() => new TypedInMemoryLogger<T>(CreateLogger(typeof(T).FullName ?? typeof(T).Name));

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopeProvider = scopeProvider;

    public void Clear()
    {
        while (_records.TryDequeue(out _))
        {
        }
    }

    public void Dispose()
    {
    }

    private sealed class TypedInMemoryLogger<T> : ILogger<T>
    {
        private readonly ILogger _inner;
        public TypedInMemoryLogger(ILogger inner) => _inner = inner;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => _inner.BeginScope(state);
        public bool IsEnabled(LogLevel logLevel) => _inner.IsEnabled(logLevel);
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => _inner.Log(logLevel, eventId, state, exception, formatter);
    }

    private sealed class InMemoryLogger : ILogger
    {
        private readonly string _category;
        private readonly ConcurrentQueue<CapturedLogRecord> _records;
        private readonly Func<IExternalScopeProvider> _scopeProviderAccessor;

        public InMemoryLogger(
            string category,
            ConcurrentQueue<CapturedLogRecord> records,
            Func<IExternalScopeProvider> scopeProviderAccessor)
        {
            _category = category;
            _records = records;
            _scopeProviderAccessor = scopeProviderAccessor;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
            => _scopeProviderAccessor().Push(state);

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var props = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

            _scopeProviderAccessor().ForEachScope((scope, acc) =>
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

            _records.Enqueue(new CapturedLogRecord(
                _category,
                logLevel,
                eventId,
                formatter(state, exception),
                exception,
                props));
        }
    }
}
