using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using NetClip.Core.Logging;
using NetClip.Core.Models;

namespace NetClip.Core.Services;

public sealed record UrlPolicyDecision(
    bool Allowed,
    string BlockedReason,
    bool CanManualOverride);

/// <summary>
/// Static privacy & domain policy guard (L2 & L3 of the 8-layer defense):
/// blocks sensitive query params / JWT tokens / magic links, private/local hostnames,
/// and user-configured ignored preview domains before any network call is attempted.
/// </summary>
public static partial class UrlPrivacyGuard
{
    private static readonly HashSet<string> SensitiveParamNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "token", "access_token", "id_token", "refresh_token",
        "auth", "auth_token", "authorization",
        "secret", "client_secret", "api_secret",
        "key", "apikey", "api_key", "appkey", "app_key",
        "sig", "signature",
        "x-amz-signature", "x-amz-security-token", "x-amz-credential",
        "x-goog-signature", "x-goog-credential",
        "password", "passwd", "pwd",
        "session", "session_id", "sessionid", "sid",
        "ticket", "code", "magic", "magic_token",
        "reset", "reset_token", "verify", "verify_token",
        "invite", "invite_code", "unsubscribe",
        "jwt", "bearer", "cookie", "nonce", "otp"
    };

    private static readonly string[] PrivateDomainSuffixes =
    [
        ".localhost",
        ".local",
        ".internal",
        ".lan",
        ".home.arpa",
        ".localdomain",
        ".intranet"
    ];

    public static bool IsSensitiveParam(string? key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(key))
        {
            var k = key.Trim();
            if (SensitiveParamNames.Contains(k))
            {
                return true;
            }

            if (k.EndsWith("_token", StringComparison.OrdinalIgnoreCase) ||
                k.EndsWith("_secret", StringComparison.OrdinalIgnoreCase) ||
                k.EndsWith("_apikey", StringComparison.OrdinalIgnoreCase) ||
                k.EndsWith("_signature", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(value) && LooksLikeJwt(value))
        {
            return true;
        }

        return false;
    }

    public static bool LooksLikeJwt(string? value)
        => !string.IsNullOrWhiteSpace(value) && value.Length <= 4096 && JwtRegex().IsMatch(value);

    public static bool HasSensitivePathOrJwt(ParsedUrlDetails details)
    {
        if (details.HasSensitiveParams)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(details.Path))
        {
            if (LooksLikeJwt(details.Path))
            {
                return true;
            }

            foreach (var seg in details.PathSegments)
            {
                if (seg.Equals("unsubscribe", StringComparison.OrdinalIgnoreCase) ||
                    seg.Equals("magic-link", StringComparison.OrdinalIgnoreCase) ||
                    seg.Equals("reset-password", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(details.Fragment) && LooksLikeJwt(details.Fragment))
        {
            return true;
        }

        return false;
    }

    public static bool IsPrivateOrLocalHostname(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return true;
        }

        var normalized = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (normalized.Length == 0)
        {
            return true;
        }

        if (normalized is "localhost" or "ip6-localhost" or "ip6-loopback")
        {
            return true;
        }

        // If it is an IP literal (IPv4 or IPv6), defer exact CIDR classification to IP validator
        // but still flag obvious loopback / bracketed IPv6 if needed
        var bareHost = normalized.StartsWith('[') && normalized.EndsWith(']')
            ? normalized[1..^1]
            : normalized;
        if (IPAddress.TryParse(bareHost, out _))
        {
            return false;
        }

        // Reject single-label hostnames without dot (e.g. http://intranet/, http://nas/)
        if (!normalized.Contains('.'))
        {
            return true;
        }

        foreach (var suffix in PrivateDomainSuffixes)
        {
            if (normalized.EndsWith(suffix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static bool MatchesIgnoredDomain(string? host, IReadOnlyList<string>? ignoredDomains)
    {
        if (string.IsNullOrWhiteSpace(host) || ignoredDomains is null || ignoredDomains.Count == 0)
        {
            return false;
        }

        var normalizedHost = host.Trim().TrimEnd('.').ToLowerInvariant();
        foreach (var rawRule in ignoredDomains)
        {
            var rule = AppSettingsSanitizer.NormalizeIgnoredPreviewDomain(rawRule);
            if (string.IsNullOrEmpty(rule))
            {
                continue;
            }

            if (rule.StartsWith("*.", StringComparison.Ordinal))
            {
                var suffix = rule[2..];
                if (normalizedHost.Equals(suffix, StringComparison.Ordinal) ||
                    normalizedHost.EndsWith("." + suffix, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            else if (normalizedHost.Equals(rule, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static UrlPolicyDecision Evaluate(
        ParsedUrlDetails details,
        AppSettings settings,
        bool allowSensitiveOverride = false,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(settings);

        var hash8 = LogCorrelation.Hash8(details.UrlHash);

        if (MatchesIgnoredDomain(details.Host, settings.UrlPreviewIgnoredDomains))
        {
            logger?.UrlPreviewPolicyEvaluated(details.Host, hash8, allowed: false, "ignored_domain");
            return new UrlPolicyDecision(false, "ignored_domain", CanManualOverride: false);
        }

        if (settings.UrlPreviewBlockPrivateNetworks && IsPrivateOrLocalHostname(details.Host))
        {
            logger?.UrlPreviewPolicyEvaluated(details.Host, hash8, allowed: false, "private_network");
            return new UrlPolicyDecision(false, "private_network", CanManualOverride: false);
        }

        if (settings.UrlPreviewSkipSensitiveUrls && !allowSensitiveOverride && HasSensitivePathOrJwt(details))
        {
            logger?.UrlPreviewPolicyEvaluated(details.Host, hash8, allowed: false, "sensitive_query_param");
            return new UrlPolicyDecision(false, "sensitive_query_param", CanManualOverride: true);
        }

        logger?.UrlPreviewPolicyEvaluated(details.Host, hash8, allowed: true, "none");
        return new UrlPolicyDecision(true, string.Empty, CanManualOverride: false);
    }

    [GeneratedRegex(@"eyJ[A-Za-z0-9_-]{6,}\.eyJ[A-Za-z0-9_-]{6,}(?:\.[A-Za-z0-9_-]+)?", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]
    private static partial Regex JwtRegex();
}
