using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NetClip.Core.Localization;
using NetClip.Core.Models;

namespace NetClip.Core.Services;

/// <summary>
/// L1 zero-network URL parser, canonicalizer, tracking-parameter stripper,
/// cache hash generator, IDN spoofing inspector, and known-site semantic badge resolver.
/// </summary>
public static class UrlCanonicalizer
{
    public const int MaxUrlLength = 2048;

    private static readonly IdnMapping IdnMapper = new();

    private static readonly HashSet<string> KnownTrackingParams = new(StringComparer.OrdinalIgnoreCase)
    {
        "utm_source", "utm_medium", "utm_campaign", "utm_term", "utm_content",
        "utm_id", "utm_cid", "utm_reader", "utm_name", "utm_social", "utm_social-type",
        "fbclid", "gclid", "dclid", "gbraid", "wbraid", "msclkid",
        "spm", "spm_id_from", "vd_source", "from_spmid", "buvid", "share_source",
        "igshid", "igsh", "si", "ref_src", "ref_url",
        "mc_cid", "mc_eid", "yclid", "_hsenc", "_hsmi", "mkt_tok",
        "vero_id", "oly_enc_id", "oly_anon_id", "twclid", "ttclid", "scid"
    };

    public static bool IsTrackingParameter(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        var k = key.Trim();
        return KnownTrackingParams.Contains(k) || k.StartsWith("utm_", StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryParse(string? rawUrl, out ParsedUrlDetails? details)
    {
        details = null;
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return false;
        }

        var trimmed = rawUrl.Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxUrlLength)
        {
            return false;
        }

        for (var i = 0; i < trimmed.Length; i++)
        {
            var ch = trimmed[i];
            if (char.IsWhiteSpace(ch) || char.IsControl(ch))
            {
                return false;
            }
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // L1 defense: reject credentials in URL (user:pass@host)
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        var host = uri.IdnHost.ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var scheme = uri.Scheme.ToLowerInvariant();
        var isHttps = scheme == Uri.UriSchemeHttps;
        var defaultPort = isHttps ? 443 : 80;
        int? nonDefaultPort = uri.Port > 0 && uri.Port != defaultPort ? uri.Port : null;

        // IDN Punycode decode with mixed-script homograph spoofing detection
        var displayHost = host;
        var hasIdnSpoofingRisk = false;
        if (host.Contains("xn--", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var unicodeHost = IdnMapper.GetUnicode(host);
                if (HasMixedScriptHomographRisk(unicodeHost))
                {
                    hasIdnSpoofingRisk = true;
                    displayHost = host; // Keep Punycode visible to warn user
                }
                else
                {
                    displayHost = unicodeHost;
                }
            }
            catch (ArgumentException)
            {
                hasIdnSpoofingRisk = true;
                displayHost = host;
            }
        }

        var path = string.IsNullOrEmpty(uri.AbsolutePath) ? "/" : uri.AbsolutePath;
        var pathSegments = path
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(SafeUnescape)
            .ToArray();

        var fragment = string.IsNullOrEmpty(uri.Fragment) ? null : uri.Fragment.TrimStart('#');

        var rawPairs = ParseRawQueryPairs(uri.Query);
        var queryItems = new List<UrlQueryParamItem>(rawPairs.Count);
        var keptRawPairs = new List<(string RawKey, string? RawVal)>(rawPairs.Count);
        var trackingCount = 0;
        var hasSensitive = false;

        foreach (var (rawKey, rawVal) in rawPairs)
        {
            var decodedKey = SafeDecodeQueryComponent(rawKey);
            var decodedVal = rawVal is null ? string.Empty : SafeDecodeQueryComponent(rawVal);
            var isTracking = IsTrackingParameter(decodedKey);
            var isSensitive = UrlPrivacyGuard.IsSensitiveParam(decodedKey, decodedVal);

            queryItems.Add(new UrlQueryParamItem(decodedKey, decodedVal, isSensitive, isTracking));
            if (isTracking)
            {
                trackingCount++;
            }
            else
            {
                keptRawPairs.Add((rawKey, rawVal));
            }

            if (isSensitive)
            {
                hasSensitive = true;
            }
        }

        var authority = BuildAuthority(host, nonDefaultPort);
        var normalizedUrl = BuildUrl(scheme, authority, path, rawPairs, fragment);
        var cleanUrl = BuildUrl(scheme, authority, path, keptRawPairs, fragment);
        var cacheKeyUrl = BuildUrl(scheme, authority, path, keptRawPairs, fragment: null);
        var urlHash = ComputeUrlHash(cacheKeyUrl);
        var knownSiteBadge = ResolveKnownSiteBadge(host, pathSegments, queryItems);

        details = new ParsedUrlDetails(
            OriginalUrl: trimmed,
            NormalizedUrl: normalizedUrl,
            CleanUrl: cleanUrl,
            CacheKeyUrl: cacheKeyUrl,
            UrlHash: urlHash,
            Scheme: scheme,
            IsHttps: isHttps,
            Host: host,
            DisplayHost: displayHost,
            HasIdnSpoofingRisk: hasIdnSpoofingRisk,
            NonDefaultPort: nonDefaultPort,
            Path: path,
            PathSegments: pathSegments,
            Fragment: fragment,
            QueryParams: queryItems,
            TrackingParamCount: trackingCount,
            HasSensitiveParams: hasSensitive,
            KnownSiteBadge: knownSiteBadge);
        return true;
    }

    public static string StripTrackingParameters(string? rawUrl)
    {
        if (TryParse(rawUrl, out var details) && details is not null)
        {
            return details.CleanUrl;
        }

        return rawUrl ?? string.Empty;
    }

    public static string ComputeUrlHash(string cacheKeyUrl)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(cacheKeyUrl)));

    private static string BuildAuthority(string host, int? nonDefaultPort)
    {
        var formattedHost = host.Contains(':') && !host.StartsWith('[')
            ? $"[{host}]"
            : host;
        return nonDefaultPort.HasValue ? $"{formattedHost}:{nonDefaultPort.Value}" : formattedHost;
    }

    private static string BuildUrl(
        string scheme,
        string authority,
        string path,
        List<(string RawKey, string? RawVal)> queryPairs,
        string? fragment)
    {
        var sb = new StringBuilder(scheme.Length + authority.Length + path.Length + 32);
        sb.Append(scheme).Append("://").Append(authority).Append(path);

        if (queryPairs.Count > 0)
        {
            sb.Append('?');
            for (var i = 0; i < queryPairs.Count; i++)
            {
                if (i > 0) sb.Append('&');
                sb.Append(queryPairs[i].RawKey);
                if (queryPairs[i].RawVal is not null)
                {
                    sb.Append('=').Append(queryPairs[i].RawVal);
                }
            }
        }

        if (!string.IsNullOrEmpty(fragment))
        {
            sb.Append('#').Append(fragment);
        }

        return sb.ToString();
    }

    private static List<(string RawKey, string? RawVal)> ParseRawQueryPairs(string? query)
    {
        var list = new List<(string, string?)>();
        if (string.IsNullOrEmpty(query))
        {
            return list;
        }

        var trimmed = query.StartsWith('?') ? query[1..] : query;
        if (string.IsNullOrEmpty(trimmed))
        {
            return list;
        }

        var parts = trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            var eq = part.IndexOf('=');
            if (eq >= 0)
            {
                list.Add((part[..eq], part[(eq + 1)..]));
            }
            else
            {
                list.Add((part, null));
            }
        }

        return list;
    }

    private static string SafeUnescape(string value)
    {
        try
        {
            return Uri.UnescapeDataString(value);
        }
        catch
        {
            return value;
        }
    }

    private static string SafeDecodeQueryComponent(string value)
    {
        try
        {
            return Uri.UnescapeDataString(value.Replace('+', ' '));
        }
        catch
        {
            return value;
        }
    }

    private static bool HasMixedScriptHomographRisk(string unicodeHost)
    {
        foreach (var label in unicodeHost.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var hasLatin = false;
            var hasCyrillic = false;
            var hasGreek = false;

            foreach (var ch in label)
            {
                if (ch is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z'))
                {
                    hasLatin = true;
                }
                else if (ch is >= '\u0400' and <= '\u04FF')
                {
                    hasCyrillic = true;
                }
                else if (ch is >= '\u0370' and <= '\u03FF')
                {
                    hasGreek = true;
                }
            }

            if (hasLatin && (hasCyrillic || hasGreek))
            {
                return true;
            }
        }

        return false;
    }

    private static string? ResolveKnownSiteBadge(
        string host,
        string[] segments,
        IReadOnlyList<UrlQueryParamItem> queryParams)
    {
        if (host is "github.com" or "www.github.com")
        {
            if (segments.Length >= 4 && segments[2].Equals("pull", StringComparison.OrdinalIgnoreCase))
            {
                return $"GitHub PR #{segments[3]}";
            }

            if (segments.Length >= 4 && segments[2].Equals("issues", StringComparison.OrdinalIgnoreCase))
            {
                return $"GitHub Issue #{segments[3]}";
            }

            if (segments.Length >= 4 && segments[2].Equals("commit", StringComparison.OrdinalIgnoreCase))
            {
                return "GitHub Commit";
            }

            if (segments.Length >= 2)
            {
                return $"GitHub · {segments[0]}/{segments[1]}";
            }

            return "GitHub";
        }

        if (host is "arxiv.org" or "www.arxiv.org")
        {
            if (segments.Length >= 2 && (segments[0].Equals("abs", StringComparison.OrdinalIgnoreCase) || segments[0].Equals("pdf", StringComparison.OrdinalIgnoreCase)))
            {
                var id = segments[1].EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
                    ? segments[1][..^4]
                    : segments[1];
                return Loc.F(LKeys.Core_Url_ArxivPaper, id);
            }

            return "arXiv";
        }

        if (host is "nuget.org" or "www.nuget.org")
        {
            return segments.Length >= 2 && segments[0].Equals("packages", StringComparison.OrdinalIgnoreCase)
                ? Loc.F(LKeys.Core_Url_NuGetPackage, segments[1])
                : "NuGet";
        }

        if (host is "npmjs.com" or "www.npmjs.com")
        {
            return segments.Length >= 2 && segments[0].Equals("package", StringComparison.OrdinalIgnoreCase)
                ? Loc.F(LKeys.Core_Url_NpmPackage, string.Join('/', segments.Skip(1)))
                : "npm";
        }

        if (host is "bilibili.com" or "www.bilibili.com" or "b23.tv")
        {
            return segments.Length >= 2 && segments[0].Equals("video", StringComparison.OrdinalIgnoreCase)
                ? Loc.F(LKeys.Core_Url_VideoLink, segments[1])
                : "Bilibili";
        }

        if (host is "youtube.com" or "www.youtube.com" or "youtu.be" or "m.youtube.com")
        {
            var isWatch = segments.Length >= 1 && segments[0].Equals("watch", StringComparison.OrdinalIgnoreCase) &&
                          queryParams.Any(q => q.Key.Equals("v", StringComparison.OrdinalIgnoreCase));
            return isWatch || host == "youtu.be" ? Loc.T(LKeys.Core_Url_YouTubeVideo) : "YouTube";
        }

        if (host is "stackoverflow.com" or "www.stackoverflow.com")
        {
            return segments.Length >= 2 && segments[0].Equals("questions", StringComparison.OrdinalIgnoreCase)
                ? $"Stack Overflow #{segments[1]}"
                : "Stack Overflow";
        }

        if (host.Equals("learn.microsoft.com", StringComparison.OrdinalIgnoreCase))
        {
            return "Microsoft Docs";
        }

        return null;
    }
}
