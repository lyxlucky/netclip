using System.Diagnostics;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;

namespace NetClip.Infrastructure.Updates;

/// <summary>
/// Lightweight GitHub Releases update checker with strict SemVer comparison and offline-safe error handling.
/// </summary>
public sealed class GitHubUpdateCheckService : IUpdateCheckService
{
    private const string DefaultLatestReleaseEndpoint = "https://api.github.com/repos/lyxlucky/netclip/releases/latest";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);

    private readonly string _endpointUrl;
    private readonly HttpClient _httpClient;
    private readonly ILogger<GitHubUpdateCheckService> _logger;

    public string CurrentVersion { get; }

    public GitHubUpdateCheckService(
        string? currentVersion = null,
        string? endpointUrl = null,
        HttpClient? httpClient = null,
        ILogger<GitHubUpdateCheckService>? logger = null)
    {
        CurrentVersion = NormalizeVersion(currentVersion ?? ResolveAssemblyVersion());
        _endpointUrl = string.IsNullOrWhiteSpace(endpointUrl) ? DefaultLatestReleaseEndpoint : endpointUrl;
        _httpClient = httpClient ?? CreateDefaultClient();
        _logger = logger ?? NullLogger<GitHubUpdateCheckService>.Instance;
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        var sw = Stopwatch.GetTimestamp();
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(RequestTimeout);

            using var request = new HttpRequestMessage(HttpMethod.Get, _endpointUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("NetClip", CurrentVersion));

            using var response = await _httpClient.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
            var elapsedMs = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    new EventId(8002, "UpdateCheckHttpError"),
                    "Update check returned HTTP {StatusCode} (CurrentVersion={CurrentVersion}, ElapsedMs={ElapsedMs:F1}).",
                    (int)response.StatusCode,
                    CurrentVersion,
                    elapsedMs);
                return new UpdateCheckResult(
                    Succeeded: false,
                    HasUpdate: false,
                    CurrentVersion: CurrentVersion,
                    LatestVersion: null,
                    ReleaseUrl: null,
                    ReleaseNotes: null,
                    Message: $"检查更新失败（HTTP {(int)response.StatusCode}），当前版本 v{CurrentVersion}。");
            }

            var json = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            var parsed = ParseLatestReleaseJson(json, CurrentVersion);
            if (parsed.Succeeded)
            {
                _logger.LogInformation(
                    new EventId(8001, "UpdateCheckCompleted"),
                    "Update check completed (CurrentVersion={CurrentVersion}, LatestVersion={LatestVersion}, HasUpdate={HasUpdate}, ElapsedMs={ElapsedMs:F1}).",
                    parsed.CurrentVersion,
                    parsed.LatestVersion,
                    parsed.HasUpdate,
                    Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
            }
            else
            {
                _logger.LogWarning(
                    new EventId(8005, "UpdateCheckParseFailed"),
                    "Update check response metadata was invalid (CurrentVersion={CurrentVersion}, ElapsedMs={ElapsedMs:F1}).",
                    CurrentVersion,
                    Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
            }

            return parsed;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                new EventId(8003, "UpdateCheckTimeout"),
                "Update check timed out after {ElapsedMs:F1}ms (CurrentVersion={CurrentVersion}).",
                Stopwatch.GetElapsedTime(sw).TotalMilliseconds,
                CurrentVersion);
            return new UpdateCheckResult(
                Succeeded: false,
                HasUpdate: false,
                CurrentVersion: CurrentVersion,
                LatestVersion: null,
                ReleaseUrl: null,
                ReleaseNotes: null,
                Message: $"检查更新超时（离线或网络不可达），当前版本 v{CurrentVersion}。");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                new EventId(8004, "UpdateCheckNetworkError"),
                ex,
                "Update check failed due to network error after {ElapsedMs:F1}ms (CurrentVersion={CurrentVersion}).",
                Stopwatch.GetElapsedTime(sw).TotalMilliseconds,
                CurrentVersion);
            return new UpdateCheckResult(
                Succeeded: false,
                HasUpdate: false,
                CurrentVersion: CurrentVersion,
                LatestVersion: null,
                ReleaseUrl: null,
                ReleaseNotes: null,
                Message: $"无法连接更新服务器：{ex.Message}");
        }
    }

    public static UpdateCheckResult ParseLatestReleaseJson(string json, string currentVersion)
    {
        var normalizedCurrent = NormalizeVersion(currentVersion);
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var tagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() : null;
            var htmlUrl = root.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString() : null;
            var body = root.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() : null;

            if (string.IsNullOrWhiteSpace(tagName))
            {
                return new UpdateCheckResult(
                    Succeeded: false,
                    HasUpdate: false,
                    CurrentVersion: normalizedCurrent,
                    LatestVersion: null,
                    ReleaseUrl: htmlUrl,
                    ReleaseNotes: null,
                    Message: "发布元数据缺少版本号（tag_name）。");
            }

            var latest = NormalizeVersion(tagName);
            var cmp = CompareSemVer(latest, normalizedCurrent);
            var hasUpdate = cmp > 0;
            var msg = hasUpdate
                ? $"发现新版本 v{latest}（当前 v{normalizedCurrent}）"
                : $"当前已是最新版本（v{normalizedCurrent}）";

            return new UpdateCheckResult(
                Succeeded: true,
                HasUpdate: hasUpdate,
                CurrentVersion: normalizedCurrent,
                LatestVersion: latest,
                ReleaseUrl: htmlUrl,
                ReleaseNotes: body,
                Message: msg);
        }
        catch (JsonException)
        {
            return new UpdateCheckResult(
                Succeeded: false,
                HasUpdate: false,
                CurrentVersion: normalizedCurrent,
                LatestVersion: null,
                ReleaseUrl: null,
                ReleaseNotes: null,
                Message: "更新服务器返回了无效的 JSON 响应。");
        }
    }

    public static int CompareSemVer(string left, string right)
    {
        var a = ParseCoreTuple(left);
        var b = ParseCoreTuple(right);

        var cmp = a.Major.CompareTo(b.Major);
        if (cmp != 0) return cmp;
        cmp = a.Minor.CompareTo(b.Minor);
        if (cmp != 0) return cmp;
        cmp = a.Patch.CompareTo(b.Patch);
        if (cmp != 0) return cmp;

        // Release version (no prerelease suffix) > prerelease version
        if (string.IsNullOrEmpty(a.PreRelease) && !string.IsNullOrEmpty(b.PreRelease)) return 1;
        if (!string.IsNullOrEmpty(a.PreRelease) && string.IsNullOrEmpty(b.PreRelease)) return -1;
        return string.Compare(a.PreRelease, b.PreRelease, StringComparison.OrdinalIgnoreCase);
    }

    public static string NormalizeVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "1.0.0";
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        var plusIdx = trimmed.IndexOf('+');
        if (plusIdx >= 0)
        {
            trimmed = trimmed[..plusIdx];
        }

        return string.IsNullOrWhiteSpace(trimmed) ? "1.0.0" : trimmed;
    }

    private static (int Major, int Minor, int Patch, string PreRelease) ParseCoreTuple(string raw)
    {
        var norm = NormalizeVersion(raw);
        var dashIdx = norm.IndexOf('-');
        var core = dashIdx >= 0 ? norm[..dashIdx] : norm;
        var pre = dashIdx >= 0 ? norm[(dashIdx + 1)..] : string.Empty;

        var parts = core.Split('.');
        var major = parts.Length > 0 && int.TryParse(parts[0], out var m) ? m : 0;
        var minor = parts.Length > 1 && int.TryParse(parts[1], out var n) ? n : 0;
        var patch = parts.Length > 2 && int.TryParse(parts[2], out var p) ? p : 0;
        return (major, minor, patch, pre);
    }

    private static string ResolveAssemblyVersion()
    {
        var entry = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var info = entry.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            return NormalizeVersion(info);
        }

        var ver = entry.GetName().Version;
        return ver is not null ? $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}" : "1.0.0";
    }

    private static HttpClient CreateDefaultClient()
    {
        var client = new HttpClient
        {
            Timeout = RequestTimeout
        };
        return client;
    }
}
