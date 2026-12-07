using System.Text.RegularExpressions;
using Serilog.Core;
using Serilog.Events;

namespace NetClip.Infrastructure.Logging;

/// <summary>
/// Enriches every log event with the current managed ThreadId and enforces the Never-Log privacy policy
/// by scrubbing any structured property whose name indicates secrets or raw clipboard content.
/// </summary>
public sealed partial class SensitivePropertyRedactionEnricher : ILogEventEnricher
{
    public const string RedactedPlaceholder = "[REDACTED]";

    [GeneratedRegex(
        @"(password|passwd|secret|secretid|secretkey|accesskey|sharedkey|privatekey|apikey|accesstoken|refreshtoken|token|textcontent|previewtext|ocrtext|rawpayload|htmlcontent|rtfcontent|filepaths|clipboardtext|clipboardcontent|rawurl|fullurl|canonicalurl|finalurl|querystring|latexcontent|formulasource|latexexpression|pagetitle|pagedescription)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex SensitivePropertyNameRegex();

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty("ThreadId", Environment.CurrentManagedThreadId));

        if (logEvent.Properties.Count == 0)
        {
            return;
        }

        List<string>? sensitiveKeys = null;
        foreach (var kvp in logEvent.Properties)
        {
            if (IsSensitivePropertyName(kvp.Key))
            {
                sensitiveKeys ??= new List<string>(2);
                sensitiveKeys.Add(kvp.Key);
            }
        }

        if (sensitiveKeys is null)
        {
            return;
        }

        foreach (var key in sensitiveKeys)
        {
            logEvent.AddOrUpdateProperty(new LogEventProperty(key, new ScalarValue(RedactedPlaceholder)));
        }
    }

    public static bool IsSensitivePropertyName(string propertyName)
        => !string.IsNullOrWhiteSpace(propertyName) && SensitivePropertyNameRegex().IsMatch(propertyName);
}
