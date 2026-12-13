using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Logging;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Logging;

namespace NetClip.Infrastructure.Updates;

/// <summary>
/// GitHub Releases update checker &amp; secure in-app Inno Setup updater with strict SemVer comparison,
/// HTTPS GitHub host allowlist, redirect validation, mandatory SHA-256 verification, and offline-safe handling.
/// </summary>
public sealed class GitHubUpdateCheckService : IAppUpdateService
{
    public const string DefaultLatestReleaseEndpoint = "https://api.github.com/repos/lyxlucky/netclip/releases/latest";
    public const long MaxInstallerBytes = 256L * 1024 * 1024; // 256 MB hard cap
    public const int MaxChecksumsFileBytes = 1024 * 1024; // 1 MB hard cap
    private const int MaxRedirects = 5;

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(10);

    private static readonly string[] AllowedExactHosts =
    [
        "github.com",
        "api.github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "github-releases.githubusercontent.com"
    ];

    private readonly string _endpointUrl;
    private readonly HttpClient _httpClient;
    private readonly ILogger<GitHubUpdateCheckService> _logger;
    private readonly string _updatesStagingDirectory;
    private readonly Func<UpdateInstallCapability> _installCapabilityDetector;
    private readonly bool _enforceAllowedDownloadHosts;
    private readonly IUserErrorMessageMapper _errorMapper;
    private volatile UpdateCheckResult? _latestCheckResult;

    public string CurrentVersion { get; }
    public UpdateCheckResult? LatestCheckResult => _latestCheckResult;
    public event EventHandler<UpdateCheckResult>? UpdateCheckCompleted;

    public GitHubUpdateCheckService(
        string? currentVersion = null,
        string? endpointUrl = null,
        HttpClient? httpClient = null,
        ILogger<GitHubUpdateCheckService>? logger = null,
        string? updatesStagingDirectory = null,
        Func<UpdateInstallCapability>? installCapabilityDetector = null,
        bool enforceAllowedDownloadHosts = true,
        IUserErrorMessageMapper? errorMapper = null)
    {
        CurrentVersion = NormalizeVersion(currentVersion ?? ResolveAssemblyVersion());
        _endpointUrl = string.IsNullOrWhiteSpace(endpointUrl) ? DefaultLatestReleaseEndpoint : endpointUrl;
        _httpClient = httpClient ?? CreateDefaultClient();
        _logger = logger ?? NullLogger<GitHubUpdateCheckService>.Instance;
        _updatesStagingDirectory = string.IsNullOrWhiteSpace(updatesStagingDirectory)
            ? Path.Combine(SqliteConnectionFactory.GetDefaultDataDirectory(), "updates")
            : Path.GetFullPath(updatesStagingDirectory);
        _installCapabilityDetector = installCapabilityDetector ?? DetectCurrentInstallCapability;
        _enforceAllowedDownloadHosts = enforceAllowedDownloadHosts;
        _errorMapper = errorMapper ?? UserErrorMessageMapper.Default;
    }

    public UpdateInstallCapability GetInstallCapability() => _installCapabilityDetector();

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
                    Message: _errorMapper.MapUpdateError(UpdateErrorKind.CheckHttpError, CurrentVersion));
            }

            var json = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            var parsed = ParseLatestReleaseJson(json, CurrentVersion, _errorMapper);
            if (parsed.Succeeded)
            {
                _latestCheckResult = parsed;
                _logger.LogInformation(
                    new EventId(8001, "UpdateCheckCompleted"),
                    "Update check completed (CurrentVersion={CurrentVersion}, LatestVersion={LatestVersion}, HasUpdate={HasUpdate}, HasInstaller={HasInstaller}, ElapsedMs={ElapsedMs:F1}).",
                    parsed.CurrentVersion,
                    parsed.LatestVersion,
                    parsed.HasUpdate,
                    parsed.InstallerAsset is not null,
                    Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
                UpdateCheckCompleted?.Invoke(this, parsed);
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
                Message: _errorMapper.MapUpdateError(UpdateErrorKind.CheckTimeout, CurrentVersion));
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
                Message: _errorMapper.MapUpdateError(UpdateErrorKind.CheckNetworkError, CurrentVersion));
        }
    }

    public async Task<UpdateDownloadResult> DownloadAndVerifyUpdateAsync(
        UpdateCheckResult update,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(update);

        if (!update.Succeeded || !update.HasUpdate || update.InstallerAsset is null)
        {
            return FailedDownload(UpdateErrorKind.NoWindowsInstaller);
        }

        var asset = update.InstallerAsset;
        if (!IsSafeInstallerFileName(asset.FileName))
        {
            _logger.UpdateDownloadRejected("invalid_filename", LogCorrelation.FileNameOnly(asset.FileName));
            return FailedDownload(UpdateErrorKind.InvalidPackageFileName);
        }

        if (asset.SizeBytes > MaxInstallerBytes)
        {
            _logger.UpdateDownloadRejected("asset_too_large", asset.FileName);
            return FailedDownload(UpdateErrorKind.InvalidPackage);
        }

        if (!IsAllowedDownloadUrl(asset.DownloadUrl, _enforceAllowedDownloadHosts))
        {
            _logger.LogWarning(
                new EventId(8010, "UpdateDownloadUrlRejected"),
                "Rejected update download URL outside allowed HTTPS GitHub hosts (FileName={FileName}).",
                asset.FileName);
            return FailedDownload(UpdateErrorKind.UntrustedSource);
        }

        var sw = Stopwatch.GetTimestamp();
        using var downloadTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        downloadTimeoutCts.CancelAfter(DownloadTimeout);
        var effectiveCt = downloadTimeoutCts.Token;
        string? expectedSha256 = NormalizeSha256Hex(asset.ExpectedSha256);
        var partPath = string.Empty;
        try
        {
            if (expectedSha256 is null && !string.IsNullOrWhiteSpace(update.ChecksumsUrl))
            {
                if (!IsAllowedDownloadUrl(update.ChecksumsUrl, _enforceAllowedDownloadHosts))
                {
                    _logger.UpdateDownloadRejected("untrusted_checksums_host", asset.FileName);
                    return FailedDownload(UpdateErrorKind.UntrustedSource);
                }

                expectedSha256 = await FetchExpectedSha256Async(update.ChecksumsUrl, asset.FileName, effectiveCt).ConfigureAwait(false);
            }

            if (expectedSha256 is null)
            {
                _logger.LogWarning(
                    new EventId(8012, "UpdateMissingChecksum"),
                    "Aborted auto-update because release v{LatestVersion} lacks SHA-256 verification metadata.",
                    update.LatestVersion ?? "unknown");
                return FailedDownload(UpdateErrorKind.VerificationUnavailable);
            }

            var versionDirName = SanitizeVersionDirectoryName(update.LatestVersion ?? "latest");
            var versionDir = Path.Combine(_updatesStagingDirectory, versionDirName);
            Directory.CreateDirectory(versionDir);

            var finalPath = Path.Combine(versionDir, asset.FileName);
            if (File.Exists(finalPath))
            {
                if (TryVerifyExistingInstallerFile(finalPath, expectedSha256))
                {
                    var existingLen = new FileInfo(finalPath).Length;
                    progress?.Report(new UpdateDownloadProgress(existingLen, existingLen, 100.0));
                    _logger.LogInformation(
                        new EventId(8011, "UpdateDownloadVerified"),
                        "Reused cached verified update installer (Version={LatestVersion}, FileName={FileName}, Bytes={Bytes}).",
                        update.LatestVersion,
                        asset.FileName,
                        existingLen);
                    return new UpdateDownloadResult(
                        Succeeded: true,
                        InstallerFilePath: finalPath,
                        VerifiedSha256: expectedSha256,
                        Message: Loc.F(LKeys.Infra_Update_VerifiedReadyToLaunch, update.LatestVersion));
                }

                TryDeleteFileSafe(finalPath);
            }

            partPath = Path.Combine(versionDir, $"{asset.FileName}.{Guid.NewGuid():N}.part");
            using var response = await SendGetWithValidatedRedirectsAsync(asset.DownloadUrl, effectiveCt).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger.UpdateDownloadHttpFailed((int)response.StatusCode, update.LatestVersion ?? "unknown", asset.FileName);
                return FailedDownload(UpdateErrorKind.DownloadHttpError);
            }

            var contentLength = response.Content.Headers.ContentLength ?? (asset.SizeBytes > 0 ? asset.SizeBytes : null);
            if (contentLength.HasValue && contentLength.Value > MaxInstallerBytes)
            {
                _logger.UpdateDownloadRejected("content_length_too_large", asset.FileName);
                return FailedDownload(UpdateErrorKind.InvalidPackage);
            }

            long totalReceived = 0;
            byte[] computedDigest;
            await using (var remoteStream = await response.Content.ReadAsStreamAsync(effectiveCt).ConfigureAwait(false))
            await using (var fileStream = new FileStream(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[81920];
                var lastReportTimestamp = Stopwatch.GetTimestamp();
                long lastReportedBytes = 0;
                progress?.Report(new UpdateDownloadProgress(0, contentLength, contentLength is > 0 ? 0.0 : null));

                while (true)
                {
                    var read = await remoteStream.ReadAsync(buffer.AsMemory(0, buffer.Length), effectiveCt).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    totalReceived += read;
                    if (totalReceived > MaxInstallerBytes)
                    {
                        throw new UpdateDownloadBlockedException(UpdateErrorKind.InvalidPackage, "Installer download exceeded MaxInstallerBytes.");
                    }

                    await fileStream.WriteAsync(buffer.AsMemory(0, read), effectiveCt).ConfigureAwait(false);
                    hasher.AppendData(buffer, 0, read);

                    var now = Stopwatch.GetTimestamp();
                    if (totalReceived - lastReportedBytes >= 65536 ||
                        Stopwatch.GetElapsedTime(lastReportTimestamp, now).TotalMilliseconds >= 100)
                    {
                        lastReportedBytes = totalReceived;
                        lastReportTimestamp = now;
                        var pct = contentLength is > 0
                            ? Math.Clamp(totalReceived * 100.0 / contentLength.Value, 0.0, 100.0)
                            : (double?)null;
                        progress?.Report(new UpdateDownloadProgress(totalReceived, contentLength, pct));
                    }
                }

                await fileStream.FlushAsync(effectiveCt).ConfigureAwait(false);
                computedDigest = hasher.GetHashAndReset();
            }

            if (totalReceived < 2 || !HasPeMzHeader(partPath))
            {
                TryDeleteFileSafe(partPath);
                _logger.UpdateInvalidPeHeader(update.LatestVersion ?? "unknown", asset.FileName, totalReceived);
                return FailedDownload(UpdateErrorKind.VerificationFailed);
            }

            var expectedBytes = Convert.FromHexString(expectedSha256);
            if (!CryptographicOperations.FixedTimeEquals(computedDigest, expectedBytes))
            {
                TryDeleteFileSafe(partPath);
                _logger.LogWarning(
                    new EventId(8013, "UpdateChecksumMismatch"),
                    "Update installer SHA-256 verification failed (Version={LatestVersion}, FileName={FileName}, Bytes={Bytes}).",
                    update.LatestVersion,
                    asset.FileName,
                    totalReceived);
                return FailedDownload(UpdateErrorKind.VerificationFailed);
            }

            File.Move(partPath, finalPath, overwrite: true);
            var finalTotal = contentLength ?? totalReceived;
            progress?.Report(new UpdateDownloadProgress(totalReceived, finalTotal, 100.0));

            _logger.LogInformation(
                new EventId(8011, "UpdateDownloadVerified"),
                "Update installer downloaded and SHA-256 verified (Version={LatestVersion}, FileName={FileName}, Bytes={Bytes}, ElapsedMs={ElapsedMs:F1}).",
                update.LatestVersion,
                asset.FileName,
                totalReceived,
                Stopwatch.GetElapsedTime(sw).TotalMilliseconds);

            return new UpdateDownloadResult(
                Succeeded: true,
                InstallerFilePath: finalPath,
                VerifiedSha256: expectedSha256,
                Message: Loc.F(LKeys.Infra_Update_DownloadVerified, update.LatestVersion));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            TryDeleteFileSafe(partPath);
            return FailedDownload(UpdateErrorKind.DownloadCancelled);
        }
        catch (OperationCanceledException)
        {
            TryDeleteFileSafe(partPath);
            _logger.LogWarning(
                new EventId(8014, "UpdateDownloadTimeout"),
                "Update installer download timed out after {ElapsedMs:F1}ms (Version={LatestVersion}).",
                Stopwatch.GetElapsedTime(sw).TotalMilliseconds,
                update.LatestVersion);
            return FailedDownload(UpdateErrorKind.DownloadTimeout);
        }
        catch (UpdateDownloadBlockedException ex)
        {
            TryDeleteFileSafe(partPath);
            _logger.UpdateDownloadBlocked(ex, Stopwatch.GetElapsedTime(sw).TotalMilliseconds, update.LatestVersion ?? "unknown");
            return FailedDownload(ex.ErrorKind);
        }
        catch (Exception ex)
        {
            TryDeleteFileSafe(partPath);
            _logger.LogWarning(
                new EventId(8015, "UpdateDownloadFailed"),
                ex,
                "Update installer download failed after {ElapsedMs:F1}ms (Version={LatestVersion}).",
                Stopwatch.GetElapsedTime(sw).TotalMilliseconds,
                update.LatestVersion);
            return FailedDownload(UpdateErrorKind.DownloadFailed);
        }
    }

    public bool TryCreateInstallerLaunchPlan(
        string installerPath,
        int currentProcessId,
        bool launchMinimizedAfterUpdate,
        out InstallerLaunchPlan? plan,
        out string error)
    {
        plan = null;
        error = string.Empty;

        var capability = GetInstallCapability();
        if (!capability.CanAutoInstall)
        {
            error = capability.Reason;
            return false;
        }

        if (string.IsNullOrWhiteSpace(installerPath))
        {
            _logger.UpdateLaunchPlanRejected(null, "empty_path", string.Empty);
            error = _errorMapper.MapUpdateError(UpdateErrorKind.LaunchInvalidInstaller);
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(installerPath);
        }
        catch (Exception ex)
        {
            _logger.UpdateLaunchPlanRejected(ex, "invalid_path", LogCorrelation.FileNameOnly(installerPath));
            error = _errorMapper.MapUpdateError(UpdateErrorKind.LaunchInvalidInstaller);
            return false;
        }

        if (!IsPathInsideDirectory(fullPath, _updatesStagingDirectory))
        {
            _logger.UpdateLaunchPlanRejected(null, "outside_staging", LogCorrelation.FileNameOnly(fullPath));
            error = _errorMapper.MapUpdateError(UpdateErrorKind.LaunchInvalidInstaller);
            return false;
        }

        if (!fullPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
        {
            _logger.UpdateLaunchPlanRejected(null, "missing_or_bad_extension", LogCorrelation.FileNameOnly(fullPath));
            error = _errorMapper.MapUpdateError(UpdateErrorKind.LaunchInvalidInstaller);
            return false;
        }

        if (!HasPeMzHeader(fullPath))
        {
            _logger.UpdateLaunchPlanRejected(null, "invalid_pe_header", LogCorrelation.FileNameOnly(fullPath));
            error = _errorMapper.MapUpdateError(UpdateErrorKind.VerificationFailed);
            return false;
        }

        var args = new List<string>
        {
            "/SP-",
            "/SILENT",
            "/SUPPRESSMSGBOXES",
            "/NORESTART",
            "/CLOSEAPPLICATIONS",
            "/LAUNCHAFTERUPDATE"
        };

        if (launchMinimizedAfterUpdate)
        {
            args.Add("/LAUNCHMINIMIZED");
        }

        if (currentProcessId > 0)
        {
            args.Add($"/WAITPID={currentProcessId.ToString(CultureInfo.InvariantCulture)}");
        }

        var workingDir = Path.GetDirectoryName(fullPath) ?? _updatesStagingDirectory;
        plan = new InstallerLaunchPlan(
            ExecutablePath: fullPath,
            Arguments: args,
            ArgumentString: string.Join(' ', args),
            UseShellExecute: true,
            WorkingDirectory: workingDir);
        return true;
    }

    public void CleanupStaleUpdateDownloads()
    {
        try
        {
            if (!Directory.Exists(_updatesStagingDirectory))
            {
                return;
            }

            var removedFiles = 0;
            var removedDirs = 0;
            var cutoffUtc = DateTime.UtcNow.AddDays(-7);

            foreach (var partFile in Directory.EnumerateFiles(_updatesStagingDirectory, "*.part", SearchOption.AllDirectories))
            {
                if (TryDeleteFileSafe(partFile))
                {
                    removedFiles++;
                }
            }

            foreach (var dir in Directory.EnumerateDirectories(_updatesStagingDirectory))
            {
                var dirName = Path.GetFileName(dir);
                var isOlderOrCurrentVersion =
                    !string.IsNullOrWhiteSpace(dirName) &&
                    char.IsDigit(dirName[0]) &&
                    CompareSemVer(dirName, CurrentVersion) <= 0;

                var lastWriteUtc = Directory.GetLastWriteTimeUtc(dir);
                var isExpired = lastWriteUtc < cutoffUtc;

                if (isOlderOrCurrentVersion || isExpired)
                {
                    try
                    {
                        Directory.Delete(dir, recursive: true);
                        removedDirs++;
                    }
                    catch
                    {
                        // Best-effort cleanup; ignore locked files
                    }
                }
            }

            if (removedFiles > 0 || removedDirs > 0)
            {
                _logger.LogInformation(
                    new EventId(8016, "UpdateStagingCleaned"),
                    "Cleaned stale update staging artifacts (RemovedPartFiles={RemovedFiles}, RemovedVersionDirs={RemovedDirs}).",
                    removedFiles,
                    removedDirs);
            }
        }
        catch
        {
            // Never allow startup staging cleanup to crash app startup
        }
    }

    public static UpdateInstallCapability DetectCurrentInstallCapability()
    {
        var baseDir = AppContext.BaseDirectory;
        var isPortableFlag = !string.IsNullOrWhiteSpace(baseDir) &&
                             File.Exists(Path.Combine(baseDir, StoragePathResolver.PortableFlagFileName));
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

        return DetectInstallCapability(
            isWindows: OperatingSystem.IsWindows(),
            isPortableMode: isPortableFlag,
            processPath: Environment.ProcessPath,
            appBaseDirectory: baseDir,
            programFilesDirectory: programFiles,
            programFilesX86Directory: programFilesX86);
    }

    public static UpdateInstallCapability DetectInstallCapability(
        bool isWindows,
        bool isPortableMode,
        string? processPath,
        string? appBaseDirectory,
        string? programFilesDirectory = null,
        string? programFilesX86Directory = null)
    {
        if (!isWindows)
        {
            return new UpdateInstallCapability(
                UpdateInstallMode.Unsupported,
                CanAutoInstall: false,
                RequiresElevation: false,
                InstallDirectory: null,
                Reason: Loc.T(LKeys.Infra_Update_InstallModeUnsupportedOs));
        }

        if (isPortableMode)
        {
            return new UpdateInstallCapability(
                UpdateInstallMode.Portable,
                CanAutoInstall: false,
                RequiresElevation: false,
                InstallDirectory: appBaseDirectory,
                Reason: Loc.T(LKeys.Infra_Update_InstallModePortable));
        }

        if (string.IsNullOrWhiteSpace(processPath) ||
            string.Equals(Path.GetFileName(processPath), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            return new UpdateInstallCapability(
                UpdateInstallMode.Development,
                CanAutoInstall: false,
                RequiresElevation: false,
                InstallDirectory: appBaseDirectory,
                Reason: Loc.T(LKeys.Infra_Update_InstallModeDevHost));
        }

        if (string.IsNullOrWhiteSpace(appBaseDirectory) || !Directory.Exists(appBaseDirectory))
        {
            return new UpdateInstallCapability(
                UpdateInstallMode.Portable,
                CanAutoInstall: false,
                RequiresElevation: false,
                InstallDirectory: appBaseDirectory,
                Reason: Loc.T(LKeys.Infra_Update_InstallModeNoDir));
        }

        var hasInnoUninstaller = false;
        try
        {
            hasInnoUninstaller = Directory.EnumerateFiles(appBaseDirectory, "unins*.exe", SearchOption.TopDirectoryOnly).Any();
        }
        catch
        {
            hasInnoUninstaller = false;
        }

        if (!hasInnoUninstaller)
        {
            return new UpdateInstallCapability(
                UpdateInstallMode.Portable,
                CanAutoInstall: false,
                RequiresElevation: false,
                InstallDirectory: appBaseDirectory,
                Reason: Loc.T(LKeys.Infra_Update_InstallModeZip));
        }

        var inProgramFiles =
            (!string.IsNullOrWhiteSpace(programFilesDirectory) && IsPathInsideDirectory(appBaseDirectory, programFilesDirectory)) ||
            (!string.IsNullOrWhiteSpace(programFilesX86Directory) && IsPathInsideDirectory(appBaseDirectory, programFilesX86Directory));

        if (inProgramFiles)
        {
            return new UpdateInstallCapability(
                UpdateInstallMode.InnoMachine,
                CanAutoInstall: true,
                RequiresElevation: true,
                InstallDirectory: Path.GetFullPath(appBaseDirectory),
                Reason: Loc.T(LKeys.Infra_Update_InstallModePerMachine));
        }

        return new UpdateInstallCapability(
            UpdateInstallMode.InnoUser,
            CanAutoInstall: true,
            RequiresElevation: false,
            InstallDirectory: Path.GetFullPath(appBaseDirectory),
            Reason: Loc.T(LKeys.Infra_Update_InstallModePerUser));
    }

    public static UpdateCheckResult ParseLatestReleaseJson(
        string json,
        string currentVersion,
        IUserErrorMessageMapper? errorMapper = null)
    {
        var mapper = errorMapper ?? UserErrorMessageMapper.Default;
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
                    Message: mapper.MapUpdateError(UpdateErrorKind.CheckInvalidResponse, normalizedCurrent));
            }

            var (installerAsset, checksumsUrl) = ParseReleaseAssets(root);
            var latest = NormalizeVersion(tagName);
            var cmp = CompareSemVer(latest, normalizedCurrent);
            var hasUpdate = cmp > 0;
            var msg = hasUpdate
                ? Loc.F(LKeys.Infra_Update_NewVersionFound, latest, normalizedCurrent)
                : Loc.F(LKeys.Infra_Update_UpToDate, normalizedCurrent);

            return new UpdateCheckResult(
                Succeeded: true,
                HasUpdate: hasUpdate,
                CurrentVersion: normalizedCurrent,
                LatestVersion: latest,
                ReleaseUrl: htmlUrl,
                ReleaseNotes: body,
                Message: msg,
                InstallerAsset: installerAsset,
                ChecksumsUrl: checksumsUrl);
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
                Message: mapper.MapUpdateError(UpdateErrorKind.CheckInvalidResponse, normalizedCurrent));
        }
    }

    public static bool IsAllowedDownloadUrl(string? url, bool enforceAllowedHosts = true)
    {
        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        if (!enforceAllowedHosts)
        {
            return true;
        }

        var host = uri.Host;
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        foreach (var allowed in AllowedExactHosts)
        {
            if (string.Equals(host, allowed, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase) &&
               host.Length > ".githubusercontent.com".Length;
    }

    public static bool TryParseSha256FromChecksumsFile(string content, string targetFileName, out string sha256)
    {
        sha256 = string.Empty;
        if (string.IsNullOrWhiteSpace(content) || string.IsNullOrWhiteSpace(targetFileName))
        {
            return false;
        }

        var targetBaseName = Path.GetFileName(targetFileName.Trim());
        var nonEmptyLines = new List<string>();

        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#'))
            {
                continue;
            }

            nonEmptyLines.Add(trimmed);

            // Standard sha256sum format: "<64-hex>  <filename>" or "<64-hex> *<filename>"
            var sepIdx = trimmed.IndexOfAny([' ', '\t']);
            if (sepIdx <= 0)
            {
                continue;
            }

            var candidateHash = NormalizeSha256Hex(trimmed[..sepIdx]);
            if (candidateHash is null)
            {
                continue;
            }

            var rawFilePart = trimmed[(sepIdx + 1)..].Trim();
            if (rawFilePart.StartsWith('*'))
            {
                rawFilePart = rawFilePart[1..].Trim();
            }

            if (string.IsNullOrEmpty(rawFilePart))
            {
                continue;
            }

            var entryBaseName = Path.GetFileName(rawFilePart.Replace('\\', '/'));
            if (string.Equals(entryBaseName, targetBaseName, StringComparison.OrdinalIgnoreCase))
            {
                sha256 = candidateHash;
                return true;
            }
        }

        // Single-file .sha256 fallback containing only a bare 64-hex digest
        if (nonEmptyLines.Count == 1)
        {
            var bare = NormalizeSha256Hex(nonEmptyLines[0]);
            if (bare is not null)
            {
                sha256 = bare;
                return true;
            }
        }

        return false;
    }

    public static string? NormalizeSha256Hex(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed["sha256:".Length..].Trim();
        }

        if (trimmed.Length != 64)
        {
            return null;
        }

        for (var i = 0; i < trimmed.Length; i++)
        {
            var ch = trimmed[i];
            var isHex = (ch is >= '0' and <= '9') ||
                        (ch is >= 'a' and <= 'f') ||
                        (ch is >= 'A' and <= 'F');
            if (!isHex)
            {
                return null;
            }
        }

        return trimmed.ToLowerInvariant();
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

    private static (UpdateAssetInfo? InstallerAsset, string? ChecksumsUrl) ParseReleaseAssets(JsonElement root)
    {
        if (!root.TryGetProperty("assets", out var assetsProp) || assetsProp.ValueKind != JsonValueKind.Array)
        {
            return (null, null);
        }

        UpdateAssetInfo? preferredInstaller = null;
        UpdateAssetInfo? fallbackInstaller = null;
        string? checksumsUrl = null;

        foreach (var item in assetsProp.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var name = item.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
            var downloadUrl = item.TryGetProperty("browser_download_url", out var dlProp) ? dlProp.GetString() : null;
            var size = item.TryGetProperty("size", out var sizeProp) && sizeProp.TryGetInt64(out var parsedSize)
                ? parsedSize
                : 0L;
            var digest = item.TryGetProperty("digest", out var digestProp) ? digestProp.GetString() : null;

            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(downloadUrl))
            {
                continue;
            }

            var trimmedName = name.Trim();
            var trimmedUrl = downloadUrl.Trim();

            if (IsChecksumsAssetName(trimmedName))
            {
                if (checksumsUrl is null || trimmedName.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    checksumsUrl = trimmedUrl;
                }

                continue;
            }

            if (trimmedName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                trimmedName.Contains("Setup", StringComparison.OrdinalIgnoreCase) &&
                IsSafeInstallerFileName(trimmedName))
            {
                var info = new UpdateAssetInfo(
                    FileName: trimmedName,
                    DownloadUrl: trimmedUrl,
                    SizeBytes: Math.Max(0, size),
                    ExpectedSha256: NormalizeSha256Hex(digest));

                if (trimmedName.Contains("win-x64", StringComparison.OrdinalIgnoreCase))
                {
                    preferredInstaller ??= info;
                }
                else
                {
                    fallbackInstaller ??= info;
                }
            }
        }

        return (preferredInstaller ?? fallbackInstaller, checksumsUrl);
    }

    private static bool IsChecksumsAssetName(string fileName)
        => fileName.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase) ||
           fileName.Equals("SHA256SUMS", StringComparison.OrdinalIgnoreCase) ||
           fileName.Equals("checksums.txt", StringComparison.OrdinalIgnoreCase) ||
           fileName.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase);

    private static bool IsSafeInstallerFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        var trimmed = fileName.Trim();
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
               !Path.IsPathRooted(trimmed) &&
               !trimmed.Contains("..", StringComparison.Ordinal) &&
               trimmed.IndexOfAny(['/', '\\']) < 0 &&
               trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
               string.Equals(Path.GetFileName(trimmed), trimmed, StringComparison.Ordinal);
    }

    private async Task<string?> FetchExpectedSha256Async(string checksumsUrl, string targetFileName, CancellationToken ct)
    {
        try
        {
            using var response = await SendGetWithValidatedRedirectsAsync(checksumsUrl, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            if (response.Content.Headers.ContentLength is > MaxChecksumsFileBytes)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var ms = new MemoryStream();
            var buffer = new byte[16384];
            var total = 0;
            while (true)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                total += read;
                if (total > MaxChecksumsFileBytes)
                {
                    return null;
                }

                ms.Write(buffer, 0, read);
            }

            var content = System.Text.Encoding.UTF8.GetString(ms.ToArray());
            return TryParseSha256FromChecksumsFile(content, targetFileName, out var sha256)
                ? sha256
                : null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task<HttpResponseMessage> SendGetWithValidatedRedirectsAsync(string initialUrl, CancellationToken ct)
    {
        var currentUrl = initialUrl;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!IsAllowedDownloadUrl(currentUrl, _enforceAllowedDownloadHosts))
            {
                throw new UpdateDownloadBlockedException(UpdateErrorKind.UntrustedSource, "Redirect target host failed allowlist validation.");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, currentUrl);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("NetClip", CurrentVersion));

            var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (IsRedirectStatusCode(response.StatusCode) && response.Headers.Location is not null)
            {
                var nextUri = response.Headers.Location.IsAbsoluteUri
                    ? response.Headers.Location
                    : new Uri(new Uri(currentUrl, UriKind.Absolute), response.Headers.Location);
                response.Dispose();

                if (hop == MaxRedirects)
                {
                    throw new UpdateDownloadBlockedException(UpdateErrorKind.TooManyRedirects, "Download redirect limit exceeded.");
                }

                currentUrl = nextUri.AbsoluteUri;
                continue;
            }

            var finalUri = response.RequestMessage?.RequestUri;
            if (finalUri is not null && !IsAllowedDownloadUrl(finalUri.AbsoluteUri, _enforceAllowedDownloadHosts))
            {
                response.Dispose();
                throw new UpdateDownloadBlockedException(UpdateErrorKind.UntrustedSource, "Final download response host failed allowlist validation.");
            }

            return response;
        }

        throw new UpdateDownloadBlockedException(UpdateErrorKind.TooManyRedirects, "Download redirect limit exceeded.");
    }

    private static bool IsRedirectStatusCode(HttpStatusCode code)
        => code is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static bool TryVerifyExistingInstallerFile(string filePath, string expectedSha256)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length < 2 || info.Length > MaxInstallerBytes || !HasPeMzHeader(filePath))
            {
                return false;
            }

            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var actual = SHA256.HashData(fs);
            var expected = Convert.FromHexString(expectedSha256);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch
        {
            return false;
        }
    }

    private static bool HasPeMzHeader(string filePath)
    {
        try
        {
            Span<byte> magic = stackalloc byte[2];
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return fs.Read(magic) == 2 && magic[0] == (byte)'M' && magic[1] == (byte)'Z';
        }
        catch
        {
            return false;
        }
    }

    private static string SanitizeVersionDirectoryName(string rawVersion)
    {
        var norm = NormalizeVersion(rawVersion);
        var chars = norm.Select(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_' ? ch : '_').ToArray();
        var cleaned = new string(chars).Trim('.');
        return string.IsNullOrWhiteSpace(cleaned) ? "latest" : cleaned;
    }

    private static bool IsPathInsideDirectory(string candidatePath, string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(candidatePath) || string.IsNullOrWhiteSpace(directoryPath))
        {
            return false;
        }

        try
        {
            var fullCandidate = Path.GetFullPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fullDir = Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            if (string.Equals(fullCandidate, fullDir, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return fullCandidate.StartsWith(fullDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryDeleteFileSafe(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
                return true;
            }
        }
        catch
        {
        }

        return false;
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

    private UpdateDownloadResult FailedDownload(UpdateErrorKind kind)
        => new(false, null, null, _errorMapper.MapUpdateError(kind));

    private sealed class UpdateDownloadBlockedException(UpdateErrorKind errorKind, string message) : Exception(message)
    {
        public UpdateErrorKind ErrorKind { get; } = errorKind;
    }

    private static HttpClient CreateDefaultClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        return new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }
}
