using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Infrastructure.Data;

namespace NetClip.App.ViewModels;

/// <summary>
/// Dedicated ViewModel for AboutDialog ("关于 NetClip &amp; 检查更新"),
/// decoupled from First-Run Onboarding so inspecting version/updates never mutates user settings.
/// </summary>
public sealed partial class AboutViewModel : ObservableObject
{
    private const string ProjectRepositoryUrl = "https://github.com/lyxlucky/netclip";

    private readonly IUpdateCheckService? _updateCheckService;
    private readonly ResolvedStoragePaths? _storagePaths;

    public event EventHandler? RequestClose;

    public string CurrentVersionLabel => $"v{_updateCheckService?.CurrentVersion ?? AppVersionHelper.GetAppVersion()}";
    public string RuntimeSummary => AppVersionHelper.BuildRuntimeSummary();
    public string DataDirectoryPath => _storagePaths?.DataDirectory ?? string.Empty;
    public string LogsDirectoryPath => _storagePaths?.LogsDirectory ?? string.Empty;
    public bool HasStoragePaths => _storagePaths is not null;

    [ObservableProperty] private bool _isCheckingUpdates;
    [ObservableProperty] private string _updateStatusText = "点击「检查更新」获取 GitHub Releases 最新版本信息。";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLatestReleaseUrl))]
    private string? _latestReleaseUrl;

    public bool HasLatestReleaseUrl => !string.IsNullOrWhiteSpace(LatestReleaseUrl);

    public AboutViewModel(
        IUpdateCheckService? updateCheckService = null,
        ResolvedStoragePaths? storagePaths = null)
    {
        _updateCheckService = updateCheckService;
        _storagePaths = storagePaths;
    }

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        if (IsCheckingUpdates || _updateCheckService is null)
        {
            return;
        }

        IsCheckingUpdates = true;
        UpdateStatusText = "正在检查 GitHub Releases 最新版本...";
        try
        {
            var res = await _updateCheckService.CheckForUpdatesAsync();
            UpdateStatusText = res.Message;
            LatestReleaseUrl = res.HasUpdate ? res.ReleaseUrl : null;
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<AboutViewModel>().ViewModelOperationFailed(ex, nameof(AboutViewModel), "CheckForUpdates");
            UpdateStatusText = $"检查更新失败：{ex.Message}";
            LatestReleaseUrl = null;
        }
        finally
        {
            IsCheckingUpdates = false;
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
}
