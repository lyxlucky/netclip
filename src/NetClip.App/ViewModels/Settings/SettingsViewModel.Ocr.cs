using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Localization;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;

namespace NetClip.App.ViewModels;

public sealed partial class SettingsViewModel
{
    // --- Tab 7: OCR & Third-Party Cloud Engines ---

    public IReadOnlyList<LocalizedOption> BaiduEndpointModeOptions { get; } =
    [
        new(LKeys.Settings_Ocr_BaiduModeStandard),
        new(LKeys.Settings_Ocr_BaiduModeAccurate)
    ];

    public IReadOnlyList<LocalizedOption> BaiduLanguageOptions { get; } =
    [
        new(LKeys.Settings_Ocr_BaiduLangAuto),
        new(LKeys.Settings_Ocr_BaiduLangChnEng),
        new(LKeys.Settings_Ocr_BaiduLangEng),
        new(LKeys.Settings_Ocr_BaiduLangJap),
        new(LKeys.Settings_Ocr_BaiduLangKor)
    ];

    public IReadOnlyList<LocalizedOption> TencentEndpointModeOptions { get; } =
    [
        new(LKeys.Settings_Ocr_TencentModeStandard),
        new(LKeys.Settings_Ocr_TencentModeAccurate)
    ];

    public IReadOnlyList<LocalizedOption> TencentRegionOptions { get; } =
    [
        new(LKeys.Settings_Ocr_TencentRegGz),
        new(LKeys.Settings_Ocr_TencentRegSh),
        new(LKeys.Settings_Ocr_TencentRegBj),
        new(LKeys.Settings_Ocr_TencentRegCd),
        new(LKeys.Settings_Ocr_TencentRegHk),
        new(LKeys.Settings_Ocr_TencentRegSg)
    ];

    public IReadOnlyList<LocalizedOption> TencentLanguageOptions { get; } =
    [
        new(LKeys.Settings_Ocr_TencentLangAuto),
        new(LKeys.Settings_Ocr_TencentLangZh),
        new(LKeys.Settings_Ocr_TencentLangZhRare),
        new(LKeys.Settings_Ocr_TencentLangMix),
        new(LKeys.Settings_Ocr_TencentLangJap),
        new(LKeys.Settings_Ocr_TencentLangKor)
    ];

    public IReadOnlyList<LocalizedOption> AliyunEndpointModeOptions { get; } =
    [
        new(LKeys.Settings_Ocr_AliyunModeGeneral),
        new(LKeys.Settings_Ocr_AliyunModeAllText)
    ];

    public IReadOnlyList<LocalizedOption> AliyunEndpointOptions { get; } =
    [
        new(LKeys.Settings_Ocr_AliyunEpHz),
        new(LKeys.Settings_Ocr_AliyunEpSh),
        new(LKeys.Settings_Ocr_AliyunEpBj),
        new(LKeys.Settings_Ocr_AliyunEpSz),
        new(LKeys.Settings_Ocr_AliyunEpHk),
        new(LKeys.Settings_Ocr_AliyunEpSg)
    ];

    public IReadOnlyList<LocalizedOption> OcrMaxDimensionOptions { get; } =
    [
        new(LKeys.Settings_Ocr_MaxDimOriginal),
        new(LKeys.Settings_Ocr_MaxDim1280),
        new(LKeys.Settings_Ocr_MaxDim2048),
        new(LKeys.Settings_Ocr_MaxDim3072),
        new(LKeys.Settings_Ocr_MaxDim4096)
    ];

    private CancellationTokenSource? _ocrTestCts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOcrProviderWindows))]
    [NotifyPropertyChangedFor(nameof(IsOcrProviderBaidu))]
    [NotifyPropertyChangedFor(nameof(IsOcrProviderTencent))]
    [NotifyPropertyChangedFor(nameof(IsOcrProviderAliyun))]
    [NotifyPropertyChangedFor(nameof(IsCloudOcrProviderSelected))]
    [NotifyPropertyChangedFor(nameof(ActiveOcrProviderSummaryBadge))]
    [NotifyPropertyChangedFor(nameof(IsSelectedOcrProviderConfigured))]
    [NotifyPropertyChangedFor(nameof(HasOcrConfigWarning))]
    [NotifyPropertyChangedFor(nameof(IsCloudOcrReadyBadgeVisible))]
    [NotifyPropertyChangedFor(nameof(OcrCredentialsValidationError))]
    [NotifyPropertyChangedFor(nameof(TestOcrConnectionButtonLabel))]
    private OcrProviderKind _ocrProvider = OcrProviderKind.WindowsOffline;

    public bool IsOcrProviderWindows => OcrProvider == OcrProviderKind.WindowsOffline;
    public bool IsOcrProviderBaidu => OcrProvider == OcrProviderKind.BaiduCloud;
    public bool IsOcrProviderTencent => OcrProvider == OcrProviderKind.TencentCloud;
    public bool IsOcrProviderAliyun => OcrProvider == OcrProviderKind.AliyunCloud;
    public bool IsCloudOcrProviderSelected => OcrProvider != OcrProviderKind.WindowsOffline;

    // --- Baidu Cloud OCR Draft Fields ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBaiduConfigured))]
    [NotifyPropertyChangedFor(nameof(BaiduConfigStatusBadge))]
    [NotifyPropertyChangedFor(nameof(IsSelectedOcrProviderConfigured))]
    [NotifyPropertyChangedFor(nameof(HasOcrConfigWarning))]
    [NotifyPropertyChangedFor(nameof(IsCloudOcrReadyBadgeVisible))]
    [NotifyPropertyChangedFor(nameof(OcrCredentialsValidationError))]
    private string _baiduOcrApiKey = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBaiduConfigured))]
    [NotifyPropertyChangedFor(nameof(BaiduConfigStatusBadge))]
    [NotifyPropertyChangedFor(nameof(IsSelectedOcrProviderConfigured))]
    [NotifyPropertyChangedFor(nameof(HasOcrConfigWarning))]
    [NotifyPropertyChangedFor(nameof(IsCloudOcrReadyBadgeVisible))]
    [NotifyPropertyChangedFor(nameof(OcrCredentialsValidationError))]
    private string _baiduOcrSecretKey = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BaiduSecretToggleLabel))]
    private bool _isBaiduSecretVisible;

    public string BaiduSecretToggleLabel => IsBaiduSecretVisible
        ? Loc.T(LKeys.Settings_Lan_HideSecret)
        : Loc.T(LKeys.Settings_Lan_ShowSecret);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveOcrProviderSummaryBadge))]
    private int _selectedBaiduEndpointModeIndex = (int)BaiduOcrEndpointMode.AccurateBasic;

    [ObservableProperty]
    private int _selectedBaiduLanguageIndex;

    [ObservableProperty]
    private bool _baiduOcrDetectDirection = true;

    // --- Tencent Cloud OCR Draft Fields ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTencentConfigured))]
    [NotifyPropertyChangedFor(nameof(TencentConfigStatusBadge))]
    [NotifyPropertyChangedFor(nameof(IsSelectedOcrProviderConfigured))]
    [NotifyPropertyChangedFor(nameof(HasOcrConfigWarning))]
    [NotifyPropertyChangedFor(nameof(IsCloudOcrReadyBadgeVisible))]
    [NotifyPropertyChangedFor(nameof(OcrCredentialsValidationError))]
    private string _tencentOcrSecretId = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTencentConfigured))]
    [NotifyPropertyChangedFor(nameof(TencentConfigStatusBadge))]
    [NotifyPropertyChangedFor(nameof(IsSelectedOcrProviderConfigured))]
    [NotifyPropertyChangedFor(nameof(HasOcrConfigWarning))]
    [NotifyPropertyChangedFor(nameof(IsCloudOcrReadyBadgeVisible))]
    [NotifyPropertyChangedFor(nameof(OcrCredentialsValidationError))]
    private string _tencentOcrSecretKey = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TencentSecretToggleLabel))]
    private bool _isTencentSecretVisible;

    public string TencentSecretToggleLabel => IsTencentSecretVisible
        ? Loc.T(LKeys.Settings_Lan_HideSecret)
        : Loc.T(LKeys.Settings_Lan_ShowSecret);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveOcrProviderSummaryBadge))]
    [NotifyPropertyChangedFor(nameof(IsTencentLanguageSelectorEnabled))]
    [NotifyPropertyChangedFor(nameof(TencentLanguageSelectorOpacity))]
    private int _selectedTencentEndpointModeIndex = (int)TencentOcrEndpointMode.GeneralAccurate;

    public bool IsTencentLanguageSelectorEnabled => SelectedTencentEndpointModeIndex == (int)TencentOcrEndpointMode.GeneralBasic;
    public double TencentLanguageSelectorOpacity => IsTencentLanguageSelectorEnabled ? 1.0 : 0.55;

    [ObservableProperty]
    private int _selectedTencentRegionIndex;

    [ObservableProperty]
    private int _selectedTencentLanguageIndex;

    // --- Aliyun Cloud OCR Draft Fields ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAliyunConfigured))]
    [NotifyPropertyChangedFor(nameof(AliyunConfigStatusBadge))]
    [NotifyPropertyChangedFor(nameof(IsSelectedOcrProviderConfigured))]
    [NotifyPropertyChangedFor(nameof(HasOcrConfigWarning))]
    [NotifyPropertyChangedFor(nameof(IsCloudOcrReadyBadgeVisible))]
    [NotifyPropertyChangedFor(nameof(OcrCredentialsValidationError))]
    private string _aliyunOcrAccessKeyId = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAliyunConfigured))]
    [NotifyPropertyChangedFor(nameof(AliyunConfigStatusBadge))]
    [NotifyPropertyChangedFor(nameof(IsSelectedOcrProviderConfigured))]
    [NotifyPropertyChangedFor(nameof(HasOcrConfigWarning))]
    [NotifyPropertyChangedFor(nameof(IsCloudOcrReadyBadgeVisible))]
    [NotifyPropertyChangedFor(nameof(OcrCredentialsValidationError))]
    private string _aliyunOcrAccessKeySecret = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AliyunSecretToggleLabel))]
    private bool _isAliyunSecretVisible;

    public string AliyunSecretToggleLabel => IsAliyunSecretVisible
        ? Loc.T(LKeys.Settings_Lan_HideSecret)
        : Loc.T(LKeys.Settings_Lan_ShowSecret);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveOcrProviderSummaryBadge))]
    private int _selectedAliyunEndpointModeIndex = (int)AliyunOcrEndpointMode.RecognizeAllText;

    [ObservableProperty]
    private int _selectedAliyunEndpointIndex;

    // --- Policy, Timeout, Compression & Cache ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OcrRequestTimeoutSecondsInput))]
    private int _ocrRequestTimeoutSeconds = AppSettings.DefaultOcrRequestTimeoutSeconds;

    public decimal? OcrRequestTimeoutSecondsInput
    {
        get => OcrRequestTimeoutSeconds;
        set
        {
            if (value.HasValue)
            {
                OcrRequestTimeoutSeconds = Math.Clamp(
                    (int)Math.Round(value.Value),
                    AppSettings.MinOcrRequestTimeoutSeconds,
                    AppSettings.MaxOcrRequestTimeoutSeconds);
            }
        }
    }

    [ObservableProperty]
    private int _selectedOcrMaxDimensionIndex = 2; // 2048 px default

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OcrCachedCountBadge))]
    [NotifyPropertyChangedFor(nameof(HasOcrCachedEntries))]
    private int _ocrCachedCount;

    public string OcrCachedCountBadge => Loc.F(LKeys.Settings_Ocr_CachedCountBadge, OcrCachedCount);
    public bool HasOcrCachedEntries => OcrCachedCount > 0;

    // --- Connection Test State ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotTestingOcrConnection))]
    [NotifyPropertyChangedFor(nameof(TestOcrConnectionButtonLabel))]
    private bool _isTestingOcrConnection;

    public bool IsNotTestingOcrConnection => !IsTestingOcrConnection;
    public string TestOcrConnectionButtonLabel => IsTestingOcrConnection
        ? Loc.T(LKeys.Settings_Ocr_TestingBtn)
        : (IsOcrProviderWindows ? Loc.T(LKeys.Settings_Ocr_TestWinBtn) : Loc.T(LKeys.Settings_Ocr_TestCloudBtn));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOcrTestResult))]
    private string _ocrTestResultMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOcrTestFailed))]
    private bool _isOcrTestSucceeded;

    public bool HasOcrTestResult => !string.IsNullOrWhiteSpace(OcrTestResultMessage);
    public bool IsOcrTestFailed => HasOcrTestResult && !IsOcrTestSucceeded;

    // --- Derived Badges & Inline Validation ---
    public bool IsWindowsOfflineOcrSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763);
    public string WindowsOcrAvailabilityBadge => IsWindowsOfflineOcrSupported
        ? Loc.T(LKeys.Settings_Ocr_WinAvailable)
        : Loc.T(LKeys.Settings_Ocr_WinUnavailable);

    public bool IsBaiduConfigured =>
        !string.IsNullOrWhiteSpace(BaiduOcrApiKey) && !string.IsNullOrWhiteSpace(BaiduOcrSecretKey);
    public string BaiduConfigStatusBadge => IsBaiduConfigured
        ? Loc.T(LKeys.Settings_Ocr_Configured)
        : Loc.T(LKeys.Settings_Ocr_Unconfigured);

    public bool IsTencentConfigured =>
        !string.IsNullOrWhiteSpace(TencentOcrSecretId) && !string.IsNullOrWhiteSpace(TencentOcrSecretKey);
    public string TencentConfigStatusBadge => IsTencentConfigured
        ? Loc.T(LKeys.Settings_Ocr_Configured)
        : Loc.T(LKeys.Settings_Ocr_Unconfigured);

    public bool IsAliyunConfigured =>
        !string.IsNullOrWhiteSpace(AliyunOcrAccessKeyId) && !string.IsNullOrWhiteSpace(AliyunOcrAccessKeySecret);
    public string AliyunConfigStatusBadge => IsAliyunConfigured
        ? Loc.T(LKeys.Settings_Ocr_Configured)
        : Loc.T(LKeys.Settings_Ocr_Unconfigured);

    public bool IsSelectedOcrProviderConfigured => OcrProvider switch
    {
        OcrProviderKind.BaiduCloud => IsBaiduConfigured,
        OcrProviderKind.TencentCloud => IsTencentConfigured,
        OcrProviderKind.AliyunCloud => IsAliyunConfigured,
        _ => IsWindowsOfflineOcrSupported
    };

    public bool HasOcrConfigWarning => IsCloudOcrProviderSelected && !IsSelectedOcrProviderConfigured;
    public bool IsCloudOcrReadyBadgeVisible => IsCloudOcrProviderSelected && IsSelectedOcrProviderConfigured;

    public string OcrCredentialsValidationError => OcrProvider switch
    {
        OcrProviderKind.BaiduCloud when !IsBaiduConfigured => Loc.T(LKeys.Settings_Ocr_BaiduCredsMissing),
        OcrProviderKind.TencentCloud when !IsTencentConfigured => Loc.T(LKeys.Settings_Ocr_TencentCredsMissing),
        OcrProviderKind.AliyunCloud when !IsAliyunConfigured => Loc.T(LKeys.Settings_Ocr_AliyunCredsMissing),
        _ => string.Empty
    };

    public string ActiveOcrProviderSummaryBadge => OcrProvider switch
    {
        OcrProviderKind.BaiduCloud => SelectedBaiduEndpointModeIndex == (int)BaiduOcrEndpointMode.AccurateBasic
            ? Loc.T(LKeys.Settings_Ocr_SummaryBaiduAccurate)
            : Loc.T(LKeys.Settings_Ocr_SummaryBaiduStandard),
        OcrProviderKind.TencentCloud => SelectedTencentEndpointModeIndex == (int)TencentOcrEndpointMode.GeneralAccurate
            ? Loc.T(LKeys.Settings_Ocr_SummaryTencentAccurate)
            : Loc.T(LKeys.Settings_Ocr_SummaryTencentBasic),
        OcrProviderKind.AliyunCloud => SelectedAliyunEndpointModeIndex == (int)AliyunOcrEndpointMode.RecognizeAllText
            ? Loc.T(LKeys.Settings_Ocr_SummaryAliyunAllText)
            : Loc.T(LKeys.Settings_Ocr_SummaryAliyunGeneral),
        _ => Loc.T(LKeys.Settings_Ocr_WinTitle)
    };

    partial void OnOcrProviderChanged(OcrProviderKind value)
    {
        // Clear stale connection test banner when switching provider cards
        OcrTestResultMessage = string.Empty;
        IsOcrTestSucceeded = false;
    }

    [RelayCommand]
    private void SelectOcrProvider(string? providerKey)
    {
        OcrProvider = providerKey?.Trim().ToLowerInvariant() switch
        {
            "baidu" => OcrProviderKind.BaiduCloud,
            "tencent" => OcrProviderKind.TencentCloud,
            "aliyun" => OcrProviderKind.AliyunCloud,
            _ => OcrProviderKind.WindowsOffline
        };
    }

    [RelayCommand]
    private void ToggleBaiduSecretVisibility() => IsBaiduSecretVisible = !IsBaiduSecretVisible;

    [RelayCommand]
    private void ToggleTencentSecretVisibility() => IsTencentSecretVisible = !IsTencentSecretVisible;

    [RelayCommand]
    private void ToggleAliyunSecretVisibility() => IsAliyunSecretVisible = !IsAliyunSecretVisible;

    [RelayCommand]
    private void OpenOcrProviderConsole()
    {
        var url = OcrProviderMetadata.GetConsoleDocUrl(OcrProvider);
        if (OcrProvider == OcrProviderKind.WindowsOffline)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                SetStatus(Loc.F(LKeys.Settings_Ocr_OpenWinLangFailed, ex.Message), SettingsStatusSeverity.Warning);
            }

            return;
        }

        if (!ShellFileHelper.OpenExternalUrl(url, out var err))
        {
            SetStatus(Loc.F(LKeys.Settings_Ocr_OpenConsoleFailed, err ?? string.Empty), SettingsStatusSeverity.Warning);
        }
    }

    [RelayCommand]
    private async Task TestOcrConnectionAsync()
    {
        if (IsTestingOcrConnection)
        {
            return;
        }

        if (HasOcrConfigWarning)
        {
            IsOcrTestSucceeded = false;
            OcrTestResultMessage = OcrCredentialsValidationError;
            SetStatus(OcrCredentialsValidationError, SettingsStatusSeverity.Warning);
            return;
        }

        if (_ocrManagerService is null)
        {
            IsOcrTestSucceeded = false;
            OcrTestResultMessage = Loc.T(LKeys.Settings_Ocr_NoOcrRouter);
            SetStatus(OcrTestResultMessage, SettingsStatusSeverity.Warning);
            return;
        }

        _ocrTestCts?.Cancel();
        _ocrTestCts?.Dispose();
        _ocrTestCts = new CancellationTokenSource();

        IsTestingOcrConnection = true;
        OcrTestResultMessage = string.Empty;
        try
        {
            var draft = BuildSettingsDraft();
            var result = await _ocrManagerService.TestConnectionAsync(draft, _ocrTestCts.Token);
            IsOcrTestSucceeded = result.Succeeded;
            OcrTestResultMessage = result.Message;
            SetStatus(
                result.Succeeded
                    ? Loc.F(LKeys.Settings_Ocr_TestPassed, result.ProviderName)
                    : Loc.F(LKeys.Settings_Ocr_TestFailed, result.ProviderName, result.Message),
                result.Succeeded ? SettingsStatusSeverity.Success : SettingsStatusSeverity.Error);
        }
        catch (OperationCanceledException)
        {
            IsOcrTestSucceeded = false;
            OcrTestResultMessage = Loc.T(LKeys.Settings_Ocr_TestCancelled);
        }
        catch (Exception ex)
        {
            IsOcrTestSucceeded = false;
            OcrTestResultMessage = Loc.F(LKeys.Settings_Ocr_TestException, ex.Message);
            SetStatus(OcrTestResultMessage, SettingsStatusSeverity.Error);
        }
        finally
        {
            IsTestingOcrConnection = false;
            RefreshOcrMetrics();
        }
    }

    [RelayCommand]
    private void ClearOcrCache()
    {
        if (_ocrManagerService is null)
        {
            OcrCachedCount = 0;
            return;
        }

        var prev = _ocrManagerService.CachedResultCount;
        _ocrManagerService.ClearCache();
        RefreshOcrMetrics();
        SetStatus(
            prev > 0 ? Loc.F(LKeys.Settings_Ocr_CacheCleared, prev) : Loc.T(LKeys.Settings_Ocr_CacheEmpty),
            SettingsStatusSeverity.Success);
    }

    private void RefreshOcrMetrics()
    {
        OcrCachedCount = _ocrManagerService?.CachedResultCount ?? 0;
        OnPropertyChanged(nameof(OcrCachedCountBadge));
        OnPropertyChanged(nameof(BaiduSecretToggleLabel));
        OnPropertyChanged(nameof(TencentSecretToggleLabel));
        OnPropertyChanged(nameof(AliyunSecretToggleLabel));
        OnPropertyChanged(nameof(TestOcrConnectionButtonLabel));
        OnPropertyChanged(nameof(WindowsOcrAvailabilityBadge));
        OnPropertyChanged(nameof(BaiduConfigStatusBadge));
        OnPropertyChanged(nameof(TencentConfigStatusBadge));
        OnPropertyChanged(nameof(AliyunConfigStatusBadge));
        OnPropertyChanged(nameof(OcrCredentialsValidationError));
        OnPropertyChanged(nameof(ActiveOcrProviderSummaryBadge));
    }

    private void LoadOcrSettings(AppSettings sanitized)
    {
        OcrProvider = sanitized.OcrProvider;
        OcrRequestTimeoutSeconds = sanitized.OcrRequestTimeoutSeconds;
        SelectedOcrMaxDimensionIndex = FindIndexOrDefault(
            OcrProviderMetadata.AllowedMaxImageDimensions,
            sanitized.OcrMaxImageDimension,
            fallbackIndex: 2);

        BaiduOcrApiKey = sanitized.BaiduOcrApiKey;
        BaiduOcrSecretKey = sanitized.BaiduOcrSecretKey;
        SelectedBaiduEndpointModeIndex = Math.Clamp((int)sanitized.BaiduOcrEndpointMode, 0, BaiduEndpointModeOptions.Count - 1);
        SelectedBaiduLanguageIndex = FindStringIndexOrDefault(
            OcrProviderMetadata.AllowedBaiduLanguages,
            sanitized.BaiduOcrLanguageType,
            fallbackIndex: 0);
        BaiduOcrDetectDirection = sanitized.BaiduOcrDetectDirection;

        TencentOcrSecretId = sanitized.TencentOcrSecretId;
        TencentOcrSecretKey = sanitized.TencentOcrSecretKey;
        SelectedTencentEndpointModeIndex = Math.Clamp((int)sanitized.TencentOcrEndpointMode, 0, TencentEndpointModeOptions.Count - 1);
        SelectedTencentRegionIndex = FindStringIndexOrDefault(
            OcrProviderMetadata.AllowedTencentRegions,
            sanitized.TencentOcrRegion,
            fallbackIndex: 0);
        SelectedTencentLanguageIndex = FindStringIndexOrDefault(
            OcrProviderMetadata.AllowedTencentLanguages,
            sanitized.TencentOcrLanguageType,
            fallbackIndex: 0);

        AliyunOcrAccessKeyId = sanitized.AliyunOcrAccessKeyId;
        AliyunOcrAccessKeySecret = sanitized.AliyunOcrAccessKeySecret;
        SelectedAliyunEndpointModeIndex = Math.Clamp((int)sanitized.AliyunOcrEndpointMode, 0, AliyunEndpointModeOptions.Count - 1);
        SelectedAliyunEndpointIndex = FindStringIndexOrDefault(
            OcrProviderMetadata.AllowedAliyunEndpoints,
            sanitized.AliyunOcrEndpoint,
            fallbackIndex: 0);

        OcrTestResultMessage = string.Empty;
        IsOcrTestSucceeded = false;
        RefreshOcrMetrics();
    }

    private AppSettings ApplyOcrFieldsToDraft(AppSettings draft)
    {
        var maxDimIdx = Math.Clamp(SelectedOcrMaxDimensionIndex, 0, OcrProviderMetadata.AllowedMaxImageDimensions.Count - 1);
        var baiduLangIdx = Math.Clamp(SelectedBaiduLanguageIndex, 0, OcrProviderMetadata.AllowedBaiduLanguages.Count - 1);
        var tencentRegionIdx = Math.Clamp(SelectedTencentRegionIndex, 0, OcrProviderMetadata.AllowedTencentRegions.Count - 1);
        var tencentLangIdx = Math.Clamp(SelectedTencentLanguageIndex, 0, OcrProviderMetadata.AllowedTencentLanguages.Count - 1);
        var aliyunEpIdx = Math.Clamp(SelectedAliyunEndpointIndex, 0, OcrProviderMetadata.AllowedAliyunEndpoints.Count - 1);

        return draft with
        {
            OcrProvider = OcrProvider,
            OcrRequestTimeoutSeconds = Math.Clamp(
                OcrRequestTimeoutSeconds,
                AppSettings.MinOcrRequestTimeoutSeconds,
                AppSettings.MaxOcrRequestTimeoutSeconds),
            OcrMaxImageDimension = OcrProviderMetadata.AllowedMaxImageDimensions[maxDimIdx],
            BaiduOcrApiKey = (BaiduOcrApiKey ?? string.Empty).Trim(),
            BaiduOcrSecretKey = (BaiduOcrSecretKey ?? string.Empty).Trim(),
            BaiduOcrEndpointMode = (BaiduOcrEndpointMode)Math.Clamp(SelectedBaiduEndpointModeIndex, 0, BaiduEndpointModeOptions.Count - 1),
            BaiduOcrLanguageType = OcrProviderMetadata.AllowedBaiduLanguages[baiduLangIdx],
            BaiduOcrDetectDirection = BaiduOcrDetectDirection,
            TencentOcrSecretId = (TencentOcrSecretId ?? string.Empty).Trim(),
            TencentOcrSecretKey = (TencentOcrSecretKey ?? string.Empty).Trim(),
            TencentOcrEndpointMode = (TencentOcrEndpointMode)Math.Clamp(SelectedTencentEndpointModeIndex, 0, TencentEndpointModeOptions.Count - 1),
            TencentOcrRegion = OcrProviderMetadata.AllowedTencentRegions[tencentRegionIdx],
            TencentOcrLanguageType = OcrProviderMetadata.AllowedTencentLanguages[tencentLangIdx],
            AliyunOcrAccessKeyId = (AliyunOcrAccessKeyId ?? string.Empty).Trim(),
            AliyunOcrAccessKeySecret = (AliyunOcrAccessKeySecret ?? string.Empty).Trim(),
            AliyunOcrEndpointMode = (AliyunOcrEndpointMode)Math.Clamp(SelectedAliyunEndpointModeIndex, 0, AliyunEndpointModeOptions.Count - 1),
            AliyunOcrEndpoint = OcrProviderMetadata.AllowedAliyunEndpoints[aliyunEpIdx]
        };
    }

    private static int FindIndexOrDefault(IReadOnlyList<int> list, int value, int fallbackIndex)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i] == value) return i;
        }

        return fallbackIndex;
    }

    private static int FindStringIndexOrDefault(IReadOnlyList<string> list, string? value, int fallbackIndex)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            for (var i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], value.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
        }

        return fallbackIndex;
    }
}
