using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace NetClip.Core.Services;

/// <summary>
/// Dynamic snippet/template placeholder expander supporting:
/// {{date}}, {{date:FORMAT}}, {{time}}, {{datetime}}, {{iso8601}}, {{unix}},
/// {{uuid}}, {{guid}}, {{random:N}}, {{clipboard}}, {{machine}}, {{user}}.
/// </summary>
public static class TemplateExpander
{
    private const string RandomAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";

    private static readonly Regex PlaceholderRegex = new(
        @"\{\{\s*([a-zA-Z0-9_]+)(?:\s*:\s*([^}]+?))?\s*\}\}",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking | RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(200));

    public static bool HasPlaceholders(string? text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains("{{", StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            return PlaceholderRegex.IsMatch(text);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    public static string Expand(
        string? template,
        string? currentClipboardText = null,
        TimeProvider? timeProvider = null,
        Func<Guid>? guidFactory = null)
    {
        if (string.IsNullOrEmpty(template) || !template.Contains("{{", StringComparison.Ordinal))
        {
            return template ?? string.Empty;
        }

        var now = (timeProvider ?? TimeProvider.System).GetLocalNow();

        try
        {
            return PlaceholderRegex.Replace(template, match =>
            {
                var key = match.Groups[1].Value.Trim().ToLowerInvariant();
                var arg = match.Groups[2].Success ? match.Groups[2].Value.Trim() : null;

                return key switch
                {
                    "date" => FormatDateTimeSafe(now, string.IsNullOrWhiteSpace(arg) ? "yyyy-MM-dd" : arg),
                    "time" => FormatDateTimeSafe(now, string.IsNullOrWhiteSpace(arg) ? "HH:mm:ss" : arg),
                    "datetime" => FormatDateTimeSafe(now, string.IsNullOrWhiteSpace(arg) ? "yyyy-MM-dd HH:mm:ss" : arg),
                    "iso8601" => now.ToString("O", CultureInfo.InvariantCulture),
                    "unix" => now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
                    "uuid" or "guid" => FormatGuidSafe(guidFactory?.Invoke() ?? Guid.NewGuid(), arg),
                    "random" => GenerateRandomToken(arg),
                    "clipboard" => currentClipboardText ?? string.Empty,
                    "machine" => Environment.MachineName,
                    "user" => Environment.UserName,
                    _ => match.Value
                };
            });
        }
        catch (RegexMatchTimeoutException)
        {
            return template;
        }
    }

    private static string FormatDateTimeSafe(DateTimeOffset now, string format)
    {
        try
        {
            return now.ToString(format, CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            return now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
    }

    private static string FormatGuidSafe(Guid guid, string? format)
    {
        var fmt = string.IsNullOrWhiteSpace(format) ? "D" : format.ToUpperInvariant();
        if (fmt is not ("N" or "D" or "B" or "P" or "X"))
        {
            fmt = "D";
        }

        return guid.ToString(fmt);
    }

    private static string GenerateRandomToken(string? lengthArg)
    {
        var length = 8;
        if (int.TryParse(lengthArg, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            length = Math.Clamp(parsed, 1, 64);
        }

        return RandomNumberGenerator.GetString(RandomAlphabet, length);
    }
}
