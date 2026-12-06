using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Infrastructure.Data;

namespace NetClip.App.ViewModels;

public delegate bool TryLaunchUpdateInstallerDelegate(string installerPath, out string? errorMessage);

/// <summary>
/// Dedicated ViewModel for AboutDialog ("关于 NetClip &amp; 检查更新"),
/// supporting both manual Release page links (portable/dev) and in-app verified
/// Inno Setup auto-update (download -> SHA-256 verify -> silent upgrade &amp; relaunch).
/// </summary>
public sealed partial class AboutViewModel : ObservableObject, IDisposable
{
    private const string ProjectRepositoryUrl = "https://github.com/lyxlucky/netclip";

    private readonly IUpdateCheckService? _updateCheckService;
    private readonly IAppUpdateService? _appUpdateService;
    private readonly ResolvedStoragePaths? _storagePaths;
    private readonly TryLaunchUpdateInstallerDelegate? _launchInstaller;
    private readonly UpdateInstallCapability? _installCapability;

    private UpdateCheckResult? _latestUpdateResult;
    private string? _downloadedInstallerPath;
    private CancellationTokenSource? _downloadCts;
    private bool _disposed;

    public event EventHandler? RequestClose;

    public string CurrentVersionLabel => $"v{_updateCheckService?.CurrentVersion ?? AppVersionHelper.GetAppVersion()}";
    public string RuntimeSummary => AppVersionHelper.BuildRuntimeSummary();
    public string DataDirectoryPath => _storagePaths?.DataDirectory ?? string.Empty;
    public string LogsDirectoryPath => _storagePaths?.LogsDirectory ?? string.Empty;
    public bool HasStoragePaths => _storagePaths is not null;

    public string InstallModeBadgeText => _installCapability?.Mode switch
    {
        UpdateInstallMode.InnoUser => "用户级安装版 · 自动更新",
        UpdateInstallMode.InnoMachine => "系统级安装版 · 自动更新",
        UpdateInstallMode.Portable => "便携免安装版",
        UpdateInstallMode.Development => "开发模式",
        _ => string.Empty
    };

    public bool HasInstallModeBadge => !string.IsNullOrWhiteSpace(InstallModeBadgeText);

    public string InstallModeHintText => _installCapability is { CanAutoInstall: false } cap
        ? cap.Reason
        : string.Empty;

    public bool ShowInstallModeHint =>
        HasUpdateAvailable &&
        !CanAutoInstallUpdate &&
        !string.IsNullOrWhiteSpace(InstallModeHintText);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckForUpdates))]
    [NotifyPropertyChangedFor(nameof(CanStartAutoInstall))]
    private bool _isCheckingUpdates;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckForUpdates))]
    [NotifyPropertyChangedFor(nameof(CanStartAutoInstall))]
    [NotifyPropertyChangedFor(nameof(CanCancelDownload))]
    private bool _isDownloadingUpdate;

    [ObservableProperty] private double _downloadProgressPercent;
    [ObservableProperty] private bool _isDownloadProgressIndeterminate;
    [ObservableProperty] private string _downloadProgressText = string.Empty;

    [ObservableProperty] private string _updateStatusText = "点击「检查更新」获取 GitHub Releases 最新版本信息。";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLatestReleaseUrl))]
    [NotifyPropertyChangedFor(nameof(ShowPrimaryManualDownloadButton))]
    [NotifyPropertyChangedFor(nameof(ShowSecondaryManualDownloadLink))]
    private string? _latestReleaseUrl;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReleaseNotes))]
    private string _releaseNotesPreview = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAutoInstallUpdate))]
    [NotifyPropertyChangedFor(nameof(CanStartAutoInstall))]
    [NotifyPropertyChangedFor(nameof(AutoInstallButtonText))]
    [NotifyPropertyChangedFor(nameof(ShowPrimaryManualDownloadButton))]
    [NotifyPropertyChangedFor(nameof(ShowSecondaryManualDownloadLink))]
    [NotifyPropertyChangedFor(nameof(ShowInstallModeHint))]
    private bool _hasUpdateAvailable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoInstallButtonText))]
    private bool _hasDownloadedVerifiedInstaller;

    public bool HasLatestReleaseUrl => !string.IsNullOrWhiteSpace(LatestReleaseUrl);
    public bool HasReleaseNotes => !string.IsNullOrWhiteSpace(ReleaseNotesPreview);
    public bool CanCheckForUpdates => !IsCheckingUpdates && !IsDownloadingUpdate && _updateCheckService is not null;
    public bool CanCancelDownload => IsDownloadingUpdate;

    public bool CanAutoInstallUpdate =>
        HasUpdateAvailable &&
        _appUpdateService is not null &&
        _installCapability is { CanAutoInstall: true } &&
        _latestUpdateResult?.InstallerAsset is not null;

    public bool CanStartAutoInstall => CanAutoInstallUpdate && !IsCheckingUpdates && !IsDownloadingUpdate;
    public bool ShowPrimaryManualDownloadButton => HasLatestReleaseUrl && !CanAutoInstallUpdate;
    public bool ShowSecondaryManualDownloadLink => HasLatestReleaseUrl && CanAutoInstallUpdate;

    public string AutoInstallButtonText
    {
        get
        {
            var latestVer = _latestUpdateResult?.LatestVersion;
            if (HasDownloadedVerifiedInstaller)
            {
                return string.IsNullOrWhiteSpace(latestVer)
                    ? "立即安装并重启"
                    : $"立即安装 v{latestVer} 并重启";
            }

            var sizeBytes = _latestUpdateResult?.InstallerAsset?.SizeBytes ?? 0;
            var sizeSuffix = sizeBytes > 0
                ? string.Create(CultureInfo.InvariantCulture, $" ({sizeBytes / (1024.0 * 1024.0):F1} MB)")
                : string.Empty;

            return string.IsNullOrWhiteSpace(latestVer)
                ? $"下载并自动更新{sizeSuffix}"
                : $"下载并安装 v{latestVer}{sizeSuffix}";
        }
    }

    public AboutViewModel(
        IUpdateCheckService? updateCheckService = null,
        ResolvedStoragePaths? storagePaths = null,
        TryLaunchUpdateInstallerDelegate? launchInstaller = null)
    {
        _updateCheckService = updateCheckService;
        _appUpdateService = updateCheckService as IAppUpdateService;
        _storagePaths = storagePaths;
        _launchInstaller = launchInstaller;
        _installCapability = _appUpdateService?.GetInstallCapability();

        if (_appUpdateService?.LatestCheckResult is { Succeeded: true } cached)
        {
            ApplyUpdateCheckResult(cached);
        }
    }

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        if (IsCheckingUpdates || IsDownloadingUpdate || _updateCheckService is null)
        {
            return;
        }

        IsCheckingUpdates = true;
        UpdateStatusText = "正在检查 GitHub Releases 最新版本...";
        try
        {
            var res = await _updateCheckService.CheckForUpdatesAsync();
            ApplyUpdateCheckResult(res);
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<AboutViewModel>().ViewModelOperationFailed(ex, nameof(AboutViewModel), "CheckForUpdates");
            UpdateStatusText = $"检查更新失败：{ex.Message}";
            ClearUpdateState();
        }
        finally
        {
            IsCheckingUpdates = false;
        }
    }

    [RelayCommand]
    private async Task DownloadAndInstallUpdateAsync()
    {
        if (!CanStartAutoInstall || _appUpdateService is null || _latestUpdateResult is null)
        {
            return;
        }

        // If already downloaded & verified during this session, launch immediately without re-downloading
        if (!string.IsNullOrWhiteSpace(_downloadedInstallerPath) && File.Exists(_downloadedInstallerPath))
        {
            TryStartVerifiedInstaller(_downloadedInstallerPath);
            return;
        }

        HasDownloadedVerifiedInstaller = false;
        _downloadedInstallerPath = null;
        IsDownloadingUpdate = true;
        DownloadProgressPercent = 0;
        IsDownloadProgressIndeterminate = true;
        DownloadProgressText = "正在连接 GitHub 下载更新安装包并获取 SHA-256 校验摘要...";
        UpdateStatusText = $"正在下载 NetClip v{_latestUpdateResult.LatestVersion} 安装包...";

        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();
        var ct = _downloadCts.Token;

        var progress = new Progress<UpdateDownloadProgress>(p =>
        {
            if (_disposed) return;
            if (p.Percentage.HasValue)
            {
                IsDownloadProgressIndeterminate = false;
                DownloadProgressPercent = p.Percentage.Value;
                var receivedMb = p.BytesReceived / (1024.0 * 1024.0);
                var totalMb = (p.TotalBytes ?? p.BytesReceived) / (1024.0 * 1024.0);
                DownloadProgressText = string.Create(
                    CultureInfo.InvariantCulture,
                    $"正在下载：{receivedMb:F1} MB / {totalMb:F1} MB ({p.Percentage.Value:F0}%)");
            }
            else
            {
                IsDownloadProgressIndeterminate = true;
                var receivedMb = p.BytesReceived / (1024.0 * 1024.0);
                DownloadProgressText = string.Create(CultureInfo.InvariantCulture, $"正在下载：{receivedMb:F1} MB...");
            }
        });

        try
        {
            var result = await _appUpdateService.DownloadAndVerifyUpdateAsync(_latestUpdateResult, progress, ct);
            UpdateStatusText = result.Message;

            if (!result.Succeeded || string.IsNullOrWhiteSpace(result.InstallerFilePath))
            {
                DownloadProgressText = string.Empty;
                return;
            }

            _downloadedInstallerPath = result.InstallerFilePath;
            HasDownloadedVerifiedInstaller = true;
            DownloadProgressPercent = 100;
            IsDownloadProgressIndeterminate = false;
            DownloadProgressText = "SHA-256 校验通过，正在启动静默安装程序...";

            TryStartVerifiedInstaller(result.InstallerFilePath);
        }
        catch (OperationCanceledException)
        {
            UpdateStatusText = "已取消下载更新。";
            DownloadProgressText = string.Empty;
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<AboutViewModel>().ViewModelOperationFailed(ex, nameof(AboutViewModel), "DownloadAndInstallUpdate");
            UpdateStatusText = $"自动更新失败：{ex.Message}";
            DownloadProgressText = string.Empty;
        }
        finally
        {
            IsDownloadingUpdate = false;
        }
    }

    [RelayCommand]
    private void CancelDownload()
    {
        try
        {
            _downloadCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    [RelayCommand]
    private void OpenLatestRelease()
    {
        if (!ShellFileHelper.OpenExternalUrl(LatestReleaseUrl, out var error) && !string.IsNullOrWhiteSpace(error))
        {
            UpdateStatusText = error;
        }
    }

    [RelayCommand]
    private void OpenProjectRepository()
    {
        if (!ShellFileHelper.OpenExternalUrl(ProjectRepositoryUrl, out var error) && !string.IsNullOrWhiteSpace(error))
        {
            UpdateStatusText = error;
        }
    }

    [RelayCommand]
    private void OpenDataDirectory()
    {
        if (!string.IsNullOrWhiteSpace(DataDirectoryPath) &&
            !ShellFileHelper.OpenDirectory(DataDirectoryPath, out var error) &&
            !string.IsNullOrWhiteSpace(error))
        {
            UpdateStatusText = error;
        }
    }

    [RelayCommand]
    private void OpenLogsDirectory()
    {
        if (!string.IsNullOrWhiteSpace(LogsDirectoryPath) &&
            !ShellFileHelper.OpenDirectory(LogsDirectoryPath, out var error) &&
            !string.IsNullOrWhiteSpace(error))
        {
            UpdateStatusText = error;
        }
    }

    [RelayCommand]
    private void Close() => RequestClose?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _downloadCts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _downloadCts?.Dispose(); } catch { }
        _downloadCts = null;
    }

    private void ApplyUpdateCheckResult(UpdateCheckResult res)
    {
        var previousVersion = _latestUpdateResult?.LatestVersion;
        _latestUpdateResult = res;

        if (!string.Equals(previousVersion, res.LatestVersion, StringComparison.OrdinalIgnoreCase))
        {
            _downloadedInstallerPath = null;
            HasDownloadedVerifiedInstaller = false;
        }

        UpdateStatusText = res.Message;
        LatestReleaseUrl = res.HasUpdate ? res.ReleaseUrl : null;
        ReleaseNotesPreview = res.HasUpdate && !string.IsNullOrWhiteSpace(res.ReleaseNotes)
            ? FormatReleaseNotesPreview(res.ReleaseNotes)
            : string.Empty;
        HasUpdateAvailable = res.Succeeded && res.HasUpdate;
        NotifyUpdatePresentationChanged();
    }

    private void ClearUpdateState()
    {
        _latestUpdateResult = null;
        _downloadedInstallerPath = null;
        HasDownloadedVerifiedInstaller = false;
        LatestReleaseUrl = null;
        ReleaseNotesPreview = string.Empty;
        HasUpdateAvailable = false;
        NotifyUpdatePresentationChanged();
    }

    private void NotifyUpdatePresentationChanged()
    {
        OnPropertyChanged(nameof(CanAutoInstallUpdate));
        OnPropertyChanged(nameof(CanStartAutoInstall));
        OnPropertyChanged(nameof(AutoInstallButtonText));
        OnPropertyChanged(nameof(ShowPrimaryManualDownloadButton));
        OnPropertyChanged(nameof(ShowSecondaryManualDownloadLink));
        OnPropertyChanged(nameof(ShowInstallModeHint));
    }

    private void TryStartVerifiedInstaller(string installerPath)
    {
        if (_launchInstaller is null)
        {
            UpdateStatusText = "安装包已校验完成，但当前环境未配置自动启动安装程序。";
            return;
        }

        if (_launchInstaller(installerPath, out var launchError))
        {
            UpdateStatusText = "已启动安装程序，NetClip 将自动关闭并在更新完成后重新启动...";
            return;
        }

        UpdateStatusText = string.IsNullOrWhiteSpace(launchError)
            ? "未能启动安装程序（可能已取消权限确认），可点击上方按钮重试。"
            : launchError;
        DownloadProgressText = string.Empty;
    }

    private static string FormatReleaseNotesPreview(string raw)
    {
        var trimmed = raw.Trim();
        return trimmed.Length > 1200 ? trimmed[..1200] + "\n..." : trimmed;
    }
}
