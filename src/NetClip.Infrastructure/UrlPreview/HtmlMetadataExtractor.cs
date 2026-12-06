using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace NetClip.Infrastructure.UrlPreview;

public sealed record HtmlExtractedMetadata(
    string? Title,
    string? Description,
    string? SiteName,
    string? ThumbnailUrl,
    string? FaviconUrl,
    string? CanonicalUrl,
    int BytesRead,
    bool HeadClosedEarly,
    bool TruncatedByLimit);

/// <summary>
/// Zero-dependency streaming HTML &lt;head&gt; metadata extractor:
/// - Streams at most 256 KB and aborts immediately upon encountering &lt;/head&gt;.
/// - Auto-detects HTTP charset and &lt;meta charset&gt; (including GBK / GB18030 / UTF-8).
/// - Extracts OpenGraph, Twitter Card, &lt;title&gt;, meta description, favicon, and canonical URL.
/// - Strips HTML entities, control characters, and Unicode BiDi override/isolate spoofing controls.
/// </summary>
public static partial class HtmlMetadataExtractor
{
    public const int MaxHtmlBytes = 256 * 1024;
    public const int MaxTitleLength = 200;
    public const int MaxDescriptionLength = 400;
    public const int MaxSiteNameLength = 80;

    private static readonly byte[] HeadCloseLower = "</head>"u8.ToArray();

    static HtmlMetadataExtractor()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static async Task<HtmlExtractedMetadata> ReadAndExtractAsync(
        Stream stream,
        string? headerCharset,
        Uri finalUrl,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(finalUrl);

        using var ms = new MemoryStream(capacity: 16 * 1024);
        var buffer = new byte[8192];
        var headClosedEarly = false;
        var truncatedByLimit = false;
        var searchStart = 0;

        while (ms.Length < MaxHtmlBytes)
        {
            var remaining = (int)Math.Min(buffer.Length, MaxHtmlBytes - ms.Length);
            var read = await stream.ReadAsync(buffer.AsMemory(0, remaining), ct).ConfigureAwait(false);
            if (read <= 0)
            {
                break;
            }

            ms.Write(buffer, 0, read);

            var data = ms.GetBuffer().AsSpan(0, (int)ms.Length);
            if (ContainsAsciiIgnoreCase(data[searchStart..], HeadCloseLower))
            {
                headClosedEarly = true;
                break;
            }

            searchStart = Math.Max(0, (int)ms.Length - HeadCloseLower.Length);
        }

        if (!headClosedEarly && ms.Length >= MaxHtmlBytes)
        {
            // Peek 1 byte to check if stream actually had more data beyond limit
            var probe = new byte[1];
            try
            {
                if (await stream.ReadAsync(probe.AsMemory(0, 1), ct).ConfigureAwait(false) > 0)
                {
                    truncatedByLimit = true;
                }
            }
            catch
            {
                truncatedByLimit = true;
            }
        }

        var span = ms.GetBuffer().AsSpan(0, (int)ms.Length);
        return ExtractFromBytes(span, headerCharset, finalUrl, headClosedEarly, truncatedByLimit);
    }

    public static HtmlExtractedMetadata ExtractFromBytes(
        ReadOnlySpan<byte> htmlBytes,
        string? headerCharset,
        Uri finalUrl,
        bool headClosedEarly = false,
        bool truncatedByLimit = false)
    {
        if (htmlBytes.Length > MaxHtmlBytes)
        {
            htmlBytes = htmlBytes[..MaxHtmlBytes];
            truncatedByLimit = true;
        }

        var encoding = ResolveEncoding(htmlBytes, headerCharset);
        var html = encoding.GetString(htmlBytes);

        // Restrict parsing to content before </head> when present so huge body scripts never interfere
        var headEndIdx = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        var headScope = headEndIdx >= 0 ? html[..(headEndIdx + 7)] : html;

        string? ogTitle = null, twitterTitle = null, htmlTitle = null;
        string? ogDesc = null, twitterDesc = null, metaDesc = null;
        string? ogSiteName = null, appName = null;
        string? ogImageSecure = null, ogImage = null, twitterImage = null;
        string? rasterFavicon = null, appleTouchIcon = null, fallbackIcon = null;
        string? canonicalUrl = null;

        // 1. Extract <title>...</title>
        try
        {
            var titleMatch = TitleTagRegex().Match(headScope);
            if (titleMatch.Success)
            {
                htmlTitle = titleMatch.Groups["val"].Value;
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }

        // 2. Extract <meta ...> tags
        try
        {
            foreach (Match m in MetaTagRegex().Matches(headScope))
            {
                var attrs = ParseAttributes(m.Groups["attrs"].Value);
                if (!attrs.TryGetValue("content", out var content) || string.IsNullOrWhiteSpace(content))
                {
                    continue;
                }

                attrs.TryGetValue("property", out var prop);
                attrs.TryGetValue("name", out var name);
                var key = (!string.IsNullOrWhiteSpace(prop) ? prop : name)?.Trim().ToLowerInvariant();
                if (string.IsNullOrEmpty(key))
                {
                    continue;
                }

                switch (key)
                {
                    case "og:title": ogTitle ??= content; break;
                    case "twitter:title": twitterTitle ??= content; break;
                    case "og:description": ogDesc ??= content; break;
                    case "twitter:description": twitterDesc ??= content; break;
                    case "description": metaDesc ??= content; break;
                    case "og:site_name": ogSiteName ??= content; break;
                    case "application-name": appName ??= content; break;
                    case "og:image:secure_url": ogImageSecure ??= content; break;
                    case "og:image": ogImage ??= content; break;
                    case "twitter:image":
                    case "twitter:image:src": twitterImage ??= content; break;
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }

        // 3. Extract <link ...> tags (favicon & canonical)
        try
        {
            foreach (Match m in LinkTagRegex().Matches(headScope))
            {
                var attrs = ParseAttributes(m.Groups["attrs"].Value);
                if (!attrs.TryGetValue("rel", out var relRaw) || !attrs.TryGetValue("href", out var hrefRaw) ||
                    string.IsNullOrWhiteSpace(hrefRaw))
                {
                    continue;
                }

                var rel = relRaw.Trim().ToLowerInvariant();
                var decodedHref = WebUtility.HtmlDecode(hrefRaw.Trim());

                if (rel == "canonical")
                {
                    canonicalUrl ??= ResolveAbsoluteHttpUrl(decodedHref, finalUrl);
                    continue;
                }

                var isIcon = rel == "icon" || rel == "shortcut icon" || rel.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("icon");
                var isApple = rel.Contains("apple-touch-icon", StringComparison.Ordinal);
                if (!isIcon && !isApple)
                {
                    continue;
                }

                var resolved = ResolveAbsoluteHttpUrl(decodedHref, finalUrl);
                if (string.IsNullOrEmpty(resolved))
                {
                    continue;
                }

                attrs.TryGetValue("type", out var linkType);
                var looksLikeSvg = resolved.Contains(".svg", StringComparison.OrdinalIgnoreCase) ||
                                   (linkType?.Contains("svg", StringComparison.OrdinalIgnoreCase) == true);

                if (isIcon && !looksLikeSvg)
                {
                    rasterFavicon ??= resolved;
                }
                else if (isApple && !looksLikeSvg)
                {
                    appleTouchIcon ??= resolved;
                }
                else if (!looksLikeSvg)
                {
                    fallbackIcon ??= resolved;
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }

        var title = SanitizeText(ogTitle ?? twitterTitle ?? htmlTitle, MaxTitleLength);
        var description = SanitizeText(ogDesc ?? twitterDesc ?? metaDesc, MaxDescriptionLength);
        var siteName = SanitizeText(ogSiteName ?? appName, MaxSiteNameLength) ?? finalUrl.Host.ToLowerInvariant();

        var rawThumb = ogImageSecure ?? ogImage ?? twitterImage;
        var thumbnailUrl = !string.IsNullOrWhiteSpace(rawThumb)
            ? ResolveAbsoluteHttpUrl(WebUtility.HtmlDecode(rawThumb.Trim()), finalUrl)
            : null;

        var defaultFavicon = $"{finalUrl.Scheme.ToLowerInvariant()}://{finalUrl.Authority}/favicon.ico";
        var faviconUrl = rasterFavicon ?? appleTouchIcon ?? fallbackIcon ?? defaultFavicon;

        return new HtmlExtractedMetadata(
            Title: title,
            Description: description,
            SiteName: siteName,
            ThumbnailUrl: thumbnailUrl,
            FaviconUrl: faviconUrl,
            CanonicalUrl: canonicalUrl,
            BytesRead: htmlBytes.Length,
            HeadClosedEarly: headClosedEarly,
            TruncatedByLimit: truncatedByLimit);
    }

    public static string? SanitizeText(string? raw, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var decoded = WebUtility.HtmlDecode(raw);
        var sb = new StringBuilder(Math.Min(decoded.Length, maxLength + 4));
        var lastWasSpace = true;

        foreach (var ch in decoded)
        {
            // Strip Unicode BiDi override / isolate spoofing controls (U+202A..U+202E, U+2066..U+2069, U+200E/F, U+061C)
            if ((ch >= '\u202A' && ch <= '\u202E') ||
                (ch >= '\u2066' && ch <= '\u2069') ||
                ch is '\u200E' or '\u200F' or '\u061C' or '\uFEFF')
            {
                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                if (!lastWasSpace && sb.Length < maxLength)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }

                continue;
            }

            if (char.IsControl(ch))
            {
                continue;
            }

            if (sb.Length >= maxLength)
            {
                break;
            }

            sb.Append(ch);
            lastWasSpace = false;
        }

        var cleaned = sb.ToString().Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }

    private static Encoding ResolveEncoding(ReadOnlySpan<byte> htmlBytes, string? headerCharset)
    {
        if (TryGetEncodingByName(headerCharset, out var headerEnc))
        {
            return headerEnc;
        }

        // Sniff UTF-8 BOM
        if (htmlBytes.Length >= 3 && htmlBytes[0] == 0xEF && htmlBytes[1] == 0xBB && htmlBytes[2] == 0xBF)
        {
            return Encoding.UTF8;
        }

        // Sniff first 4 KB ASCII for <meta charset="..."> or http-equiv content-type charset
        var probeLen = Math.Min(htmlBytes.Length, 4096);
        var asciiProbe = Encoding.ASCII.GetString(htmlBytes[..probeLen]);
        try
        {
            var m = MetaCharsetRegex().Match(asciiProbe);
            if (m.Success && TryGetEncodingByName(m.Groups["cs"].Value, out var metaEnc))
            {
                return metaEnc;
            }

            var m2 = HttpEquivCharsetRegex().Match(asciiProbe);
            if (m2.Success && TryGetEncodingByName(m2.Groups["cs"].Value, out var equivEnc))
            {
                return equivEnc;
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }

        return Encoding.UTF8;
    }

    private static bool TryGetEncodingByName(string? name, out Encoding encoding)
    {
        encoding = Encoding.UTF8;
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var clean = name.Trim().Trim('"', '\'').ToLowerInvariant();
        if (clean is "utf8" or "utf-8")
        {
            encoding = Encoding.UTF8;
            return true;
        }

        // Promote gb2312 / gbk to gb18030 (superset) for accurate Chinese decoding
        if (clean is "gb2312" or "gbk" or "gb_2312-80" or "csgb2312" or "x-gbk")
        {
            clean = "gb18030";
        }

        try
        {
            encoding = Encoding.GetEncoding(clean);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static Dictionary<string, string> ParseAttributes(string attrText)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(attrText))
        {
            return dict;
        }

        foreach (Match am in AttributeRegex().Matches(attrText))
        {
            var k = am.Groups["k"].Value.Trim();
            var v = am.Groups["dq"].Success
                ? am.Groups["dq"].Value
                : (am.Groups["sq"].Success ? am.Groups["sq"].Value : am.Groups["uq"].Value);
            if (!string.IsNullOrEmpty(k))
            {
                dict[k] = v;
            }
        }

        return dict;
    }

    private static string? ResolveAbsoluteHttpUrl(string href, Uri baseUri)
    {
        if (string.IsNullOrWhiteSpace(href) || href.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
            href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (Uri.TryCreate(baseUri, href, out var resolved) &&
            (resolved.Scheme == Uri.UriSchemeHttp || resolved.Scheme == Uri.UriSchemeHttps) &&
            string.IsNullOrEmpty(resolved.UserInfo) &&
            resolved.AbsoluteUri.Length <= 2048)
        {
            return resolved.AbsoluteUri;
        }

        return null;
    }

    private static bool ContainsAsciiIgnoreCase(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needleLower)
    {
        if (needleLower.Length == 0 || haystack.Length < needleLower.Length)
        {
            return false;
        }

        var last = haystack.Length - needleLower.Length;
        for (var i = 0; i <= last; i++)
        {
            var matched = true;
            for (var j = 0; j < needleLower.Length; j++)
            {
                var b = haystack[i + j];
                if (b is >= (byte)'A' and <= (byte)'Z')
                {
                    b = (byte)(b + 32);
                }

                if (b != needleLower[j])
                {
                    matched = false;
                    break;
                }
            }

            if (matched)
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"<title\b[^>]*>(?<val>[\s\S]*?)</title>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]
    private static partial Regex TitleTagRegex();

    [GeneratedRegex(@"<meta\b(?<attrs>[^>]*?)/?>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]
    private static partial Regex MetaTagRegex();

    [GeneratedRegex(@"<link\b(?<attrs>[^>]*?)/?>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]
    private static partial Regex LinkTagRegex();

    [GeneratedRegex(@"(?<k>[a-zA-Z_:][-a-zA-Z0-9_:.]*)\s*=\s*(?:""(?<dq>[^""]*)""|'(?<sq>[^']*)'|(?<uq>[^\s""'=<>`]+))", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]
    private static partial Regex AttributeRegex();

    [GeneratedRegex(@"<meta\b[^>]*\bcharset\s*=\s*[""']?(?<cs>[A-Za-z0-9_\-]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]
    private static partial Regex MetaCharsetRegex();

    [GeneratedRegex(@"charset\s*=\s*(?<cs>[A-Za-z0-9_\-]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 80)]
    private static partial Regex HttpEquivCharsetRegex();
}
