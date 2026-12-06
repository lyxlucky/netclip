using System.Diagnostics;
using NetClip.Core.Logging;
using Serilog.Core;
using Serilog.Events;

namespace NetClip.Infrastructure.Logging;

/// <summary>
/// Formats active correlation scope IDs (e.g. [cap:7f3a9c] ) into a compact prefix for readable text logs.
/// </summary>
public sealed class CorrelationEnricher : ILogEventEnricher
{
    public const string CorrelationPrefixPropertyName = "CorrelationPrefix";

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        string? correlationId = null;
        if (logEvent.Properties.TryGetValue(LogCorrelation.CorrelationIdPropertyName, out var prop) &&
            prop is ScalarValue { Value: string id } &&
            !string.IsNullOrWhiteSpace(id))
        {
            correlationId = id;
        }
        else if (Activity.Current is { TraceId: var traceId } && traceId != default)
        {
            var traceHex = traceId.ToString();
            correlationId = traceHex.Length > 8 ? $"act:{traceHex[..8]}" : $"act:{traceHex}";
        }

        var prefix = string.IsNullOrEmpty(correlationId) ? string.Empty : $"[{correlationId}] ";
        logEvent.AddPropertyIfAbsent(new LogEventProperty(CorrelationPrefixPropertyName, new ScalarValue(prefix)));
    }
}
