namespace NetClip.Core.Abstractions;

public enum UpdateInstallMode
{
    InnoUser = 0,
    InnoMachine = 1,
    Portable = 2,
    Development = 3,
    Unsupported = 4
}

public sealed record UpdateInstallCapability(
    UpdateInstallMode Mode,
    bool CanAutoInstall,
    bool RequiresElevation,
    string? InstallDirectory,
    string Reason);

public sealed record UpdateAssetInfo(
    string FileName,
    string DownloadUrl,
    long SizeBytes,
    string? ExpectedSha256 = null);

public sealed record UpdateDownloadProgress(
    long BytesReceived,
    long? TotalBytes,
    double? Percentage);

public sealed record UpdateDownloadResult(
    bool Succeeded,
    string? InstallerFilePath,
    string? VerifiedSha256,
    string Message);

public sealed record InstallerLaunchPlan(
    string ExecutablePath,
    IReadOnlyList<string> Arguments,
    string ArgumentString,
    bool UseShellExecute,
    string WorkingDirectory);

public sealed record UpdateCheckResult(
    bool Succeeded,
    bool HasUpdate,
    string CurrentVersion,
    string? LatestVersion,
    string? ReleaseUrl,
    string? ReleaseNotes,
    string Message,
    UpdateAssetInfo? InstallerAsset = null,
    string? ChecksumsUrl = null);

public interface IUpdateCheckService
{
    string CurrentVersion { get; }
    Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default);
}

public interface IAppUpdateService : IUpdateCheckService
{
    UpdateCheckResult? LatestCheckResult { get; }
    event EventHandler<UpdateCheckResult>? UpdateCheckCompleted;

    UpdateInstallCapability GetInstallCapability();

    Task<UpdateDownloadResult> DownloadAndVerifyUpdateAsync(
        UpdateCheckResult update,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default);

    bool TryCreateInstallerLaunchPlan(
        string installerPath,
        int currentProcessId,
        bool launchMinimizedAfterUpdate,
        out InstallerLaunchPlan? plan,
        out string error);

    void CleanupStaleUpdateDownloads();
}
