using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Localization;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Sync;

namespace NetClip.App.ViewModels;

/// <summary>
/// ViewModel for First-Run OnboardingWindow (Screen 19/26).
/// </summary>
public sealed partial class OnboardingViewModel : ObservableObject, IDisposable
{
    private readonly IClipboardHistoryService _historyService;
    private readonly IStartupRegistrationService _startupService;
    private readonly ILanSyncService _lanSyncService;
    private readonly IDataTransferService _dataTransferService;
    private readonly IUpdateCheckService? _updateCheckService;
    private readonly IUserErrorMessageMapper _errorMapper;
    private readonly IClipDisplayFormatter _displayFormatter;
    private bool _suppressLanguageApply;
    private bool _disposed;

    public event EventHandler<bool>? Completed; // bool minimizeToTray
    public event EventHandler? Dismissed;
    public event EventHandler? RequestPickDittoDatabase;

    public IReadOnlyList<LocalizedOption> LanguageOptions { get; } =
    [
        new(LKeys.Language_Auto),
        new(LKeys.Language_ZhCn),
        new(LKeys.Language_EnUs)
    ];

    [ObservableProperty] private int _selectedLanguageIndex;
    [ObservableProperty] private bool _launchAtStartup = true;
    [ObservableProperty] private bool _enablePasswordManagerShield = true;
    [ObservableProperty] private bool _enableLanDiscovery = false;
    [ObservableProperty] private string _importStatusText = string.Empty;
    [ObservableProperty] private bool _isCheckingUpdates;
    [ObservableProperty] private string _updateStatusText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLatestReleaseUrl))]
    private string? _latestReleaseUrl;

    public bool HasLatestReleaseUrl => !string.IsNullOrWhiteSpace(LatestReleaseUrl);

    public string CurrentVersionLabel => _displayFormatter.FormatVersionLabel(_updateCheckService?.CurrentVersion ?? AppVersionHelper.GetAppVersion());

    public OnboardingViewModel(
        IClipboardHistoryService historyService,
        IStartupRegistrationService startupService,
        ILanSyncService lanSyncService,
        IDataTransferService dataTransferService,
        IUpdateCheckService? updateCheckService = null,
        IUserErrorMessageMapper? errorMapper = null,
        IClipDisplayFormatter? displayFormatter = null)
    {
        _historyService = historyService;
        _startupService = startupService;
        _lanSyncService = lanSyncService;
        _dataTransferService = dataTransferService;
        _updateCheckService = updateCheckService;
        _errorMapper = errorMapper ?? UserErrorMessageMapper.Default;
        _displayFormatter = displayFormatter ?? ClipDisplayFormatter.Default;

        var cur = _historyService.CurrentSettings;
        _suppressLanguageApply = true;
        try
        {
            SelectedLanguageIndex = Math.Clamp((int)cur.Language, 0, LanguageOptions.Count - 1);
            if (cur.HasCompletedOnboarding)
            {
                LaunchAtStartup = cur.LaunchAtStartup;
                EnablePasswordManagerShield = cur.IgnoredApps.Count > 0;
                EnableLanDiscovery = cur.LanSyncEnabled;
            }
        }
        finally
        {
            _suppressLanguageApply = false;
        }

        Loc.LanguageChanged += OnLanguageChanged;
    }

    partial void OnSelectedLanguageIndexChanged(int value)
    {
        if (_suppressLanguageApply)
        {
            return;
        }

        var lang = (AppLanguage)Math.Clamp(value, 0, LanguageOptions.Count - 1);
        Loc.ApplyLanguage(lang);
    }

    private void OnLanguageChanged(object? sender, AppLanguage e)
    {
        UiLoc.DispatchToUi(() =>
        {
            if (_disposed) return;
            LocalizedOption.RefreshAll(LanguageOptions);
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Loc.LanguageChanged -= OnLanguageChanged;
    }

    public async Task ImportDittoDatabaseAsync(string dittoDbPath)
    {
        try
        {
            var res = await _dataTransferService.ImportDittoDatabaseAsync(dittoDbPath);
            ImportStatusText = Loc.F(LKeys.Onboarding_ImportSuccess, res.ImportedEntries, res.ImportedGroups);
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<OnboardingViewModel>().ViewModelOperationFailed(ex, nameof(OnboardingViewModel), "ImportDittoDatabase");
            ImportStatusText = _errorMapper.MapDittoImportFailure(ex);
        }
    }

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        if (IsCheckingUpdates || _updateCheckService is null) return;
        IsCheckingUpdates = true;
        UpdateStatusText = Loc.T(LKeys.Onboarding_CheckingUpdates);
        try
        {
            var res = await _updateCheckService.CheckForUpdatesAsync();
            UpdateStatusText = res.Message;
            LatestReleaseUrl = res.HasUpdate ? res.ReleaseUrl : null;
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<OnboardingViewModel>().ViewModelOperationFailed(ex, nameof(OnboardingViewModel), "CheckForUpdates");
            UpdateStatusText = _errorMapper.MapUpdateError(UpdateErrorKind.CheckUnexpectedFailure, _updateCheckService.CurrentVersion);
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
        if (!ShellFileHelper.OpenExternalUrl(LatestReleaseUrl, out _))
        {
            UpdateStatusText = _errorMapper.MapExternalOpenFailure(isUrl: true);
        }
    }

    [RelayCommand]
    private void Dismiss() => Dismissed?.Invoke(this, EventArgs.Empty);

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

        // Preserve any user-customized ignored apps when toggling the default password manager shield
        var mergedIgnoredApps = EnablePasswordManagerShield
            ? cur.IgnoredApps
                .Union(AppSettings.DefaultIgnoredApps, StringComparer.OrdinalIgnoreCase)
                .ToArray()
            : cur.IgnoredApps
                .Except(AppSettings.DefaultIgnoredApps, StringComparer.OrdinalIgnoreCase)
                .ToArray();

        var selectedLanguage = (AppLanguage)Math.Clamp(SelectedLanguageIndex, 0, LanguageOptions.Count - 1);
        var updated = cur with
        {
            Language = selectedLanguage,
            HasCompletedOnboarding = true,
            LaunchAtStartup = LaunchAtStartup,
            IgnoredApps = mergedIgnoredApps,
            LanSyncEnabled = EnableLanDiscovery,
            LanSyncSharedKey = sharedKey,
            LanDeviceName = string.IsNullOrWhiteSpace(cur.LanDeviceName) ? Environment.MachineName : cur.LanDeviceName
        };

        _startupService.SetLaunchAtStartup(updated.LaunchAtStartup);
        await _historyService.UpdateSettingsAsync(updated);
        Loc.ApplyLanguage(updated.Language);

        if (updated.LanSyncEnabled)
        {
            await _lanSyncService.StartAsync(updated.LanSyncPort, updated.LanSyncSharedKey, updated.LanDeviceName);
        }
        else
        {
            await _lanSyncService.StopAsync();
        }

        Completed?.Invoke(this, minimizeToTray);
    }
}
