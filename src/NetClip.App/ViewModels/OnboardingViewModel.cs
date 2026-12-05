using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Infrastructure.Sync;

namespace NetClip.App.ViewModels;

/// <summary>
/// ViewModel for First-Run OnboardingWindow (Screen 19/26).
/// </summary>
public sealed partial class OnboardingViewModel : ObservableObject
{
    private readonly IClipboardHistoryService _historyService;
    private readonly IStartupRegistrationService _startupService;
    private readonly ILanSyncService _lanSyncService;
    private readonly IDataTransferService _dataTransferService;
    private readonly IUpdateCheckService? _updateCheckService;

    public event EventHandler<bool>? Completed; // bool minimizeToTray
    public event EventHandler? RequestPickDittoDatabase;

    [ObservableProperty] private bool _launchAtStartup = true;
    [ObservableProperty] private bool _enablePasswordManagerShield = true;
    [ObservableProperty] private bool _enableLanDiscovery = true;
    [ObservableProperty] private string _importStatusText = string.Empty;
    [ObservableProperty] private bool _isCheckingUpdates;
    [ObservableProperty] private string _updateStatusText = string.Empty;
    [ObservableProperty] private string? _latestReleaseUrl;

    public string CurrentVersionLabel => $"v{_updateCheckService?.CurrentVersion ?? "1.0.0"} · Win11";

    public OnboardingViewModel(
        IClipboardHistoryService historyService,
        IStartupRegistrationService startupService,
        ILanSyncService lanSyncService,
        IDataTransferService dataTransferService,
        IUpdateCheckService? updateCheckService = null)
    {
        _historyService = historyService;
        _startupService = startupService;
        _lanSyncService = lanSyncService;
        _dataTransferService = dataTransferService;
        _updateCheckService = updateCheckService;
    }

    public async Task ImportDittoDatabaseAsync(string dittoDbPath)
    {
        try
        {
            var res = await _dataTransferService.ImportDittoDatabaseAsync(dittoDbPath);
            ImportStatusText = $"已成功从 Ditto 导入 {res.ImportedEntries} 条历史与 {res.ImportedGroups} 个分组";
        }
        catch (Exception ex)
        {
            ImportStatusText = $"导入失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        if (IsCheckingUpdates || _updateCheckService is null) return;
        IsCheckingUpdates = true;
        UpdateStatusText = "正在检查 GitHub 最新版本...";
        try
        {
            var res = await _updateCheckService.CheckForUpdatesAsync();
            UpdateStatusText = res.Message;
            LatestReleaseUrl = res.HasUpdate ? res.ReleaseUrl : null;
        }
        finally
        {
            IsCheckingUpdates = false;
        }
    }

    [RelayCommand]
    private void TriggerDittoImport() => RequestPickDittoDatabase?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private Task SkipAndMinimizeToTrayAsync() => FinishAsync(minimizeToTray: true);

    [RelayCommand]
    private Task StartUsingNetClipAsync() => FinishAsync(minimizeToTray: false);

    private async Task FinishAsync(bool minimizeToTray)
    {
        var cur = _historyService.CurrentSettings;
        var sharedKey = string.IsNullOrWhiteSpace(cur.LanSyncSharedKey)
            ? LanCryptoHelper.GenerateRandomSharedKey()
            : cur.LanSyncSharedKey;

        var updated = cur with
        {
            HasCompletedOnboarding = true,
            LaunchAtStartup = LaunchAtStartup,
            IgnoredApps = EnablePasswordManagerShield ? AppSettings.DefaultIgnoredApps : Array.Empty<string>(),
            LanSyncEnabled = EnableLanDiscovery,
            LanSyncSharedKey = sharedKey,
            LanDeviceName = string.IsNullOrWhiteSpace(cur.LanDeviceName) ? Environment.MachineName : cur.LanDeviceName
        };

        _startupService.SetLaunchAtStartup(updated.LaunchAtStartup);
        await _historyService.UpdateSettingsAsync(updated);

        if (updated.LanSyncEnabled)
        {
            await _lanSyncService.StartAsync(updated.LanSyncPort, updated.LanSyncSharedKey, updated.LanDeviceName);
        }

        Completed?.Invoke(this, minimizeToTray);
    }
}
