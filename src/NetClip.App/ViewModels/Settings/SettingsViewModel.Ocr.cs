using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;

namespace NetClip.App.ViewModels;

public sealed partial class SettingsViewModel
{
    // --- Tab 7: OCR & Third-Party Cloud Engines ---

    public IReadOnlyList<string> BaiduEndpointModeOptions { get; } =
    [
        "通用文字识别（标准版）",
        "通用文字识别（高精度版 · 推荐）"
    ];

    public IReadOnlyList<string> BaiduLanguageOptions { get; } =
    [
        "自动检测 (auto_detect)",
        "中英文混合 (CHN_ENG)",
        "英文 (ENG)",
        "日语 (JAP)",
        "韩语 (KOR)"
    ];

    public IReadOnlyList<string> TencentEndpointModeOptions { get; } =
    [
        "通用印刷体识别（标准版）",
        "通用印刷体识别（高精度版 · 推荐）"
    ];

    public IReadOnlyList<string> TencentRegionOptions { get; } =
    [
        "华南地区 · 广州 (ap-guangzhou)",
        "华东地区 · 上海 (ap-shanghai)",
        "华北地区 · 北京 (ap-beijing)",
        "西南地区 · 成都 (ap-chengdu)",
        "港澳台 · 中国香港 (ap-hongkong)",
        "亚太东南 · 新加坡 (ap-singapore)"
    ];

    public IReadOnlyList<string> TencentLanguageOptions { get; } =
    [
        "自动检测 (auto)",
        "中英文混合 (zh)",
        "中文/生僻字/繁体 (zh_rare)",
        "多语种混排 (mix)",
        "日语 (jap)",
        "韩语 (kor)"
    ];

    public IReadOnlyList<string> AliyunEndpointModeOptions { get; } =
    [
        "通用文字识别 (RecognizeGeneral)",
        "全文识别高精版 (RecognizeAllText · 推荐)"
    ];

    public IReadOnlyList<string> AliyunEndpointOptions { get; } =
    [
        "华东 1 · 杭州 (ocr-api.cn-hangzhou.aliyuncs.com)",
        "华东 2 · 上海 (ocr-api.cn-shanghai.aliyuncs.com)",
        "华北 2 · 北京 (ocr-api.cn-beijing.aliyuncs.com)",
        "华南 1 · 深圳 (ocr-api.cn-shenzhen.aliyuncs.com)",
        "中国香港 (ocr-api.cn-hongkong.aliyuncs.com)",
        "新加坡 (ocr-api.ap-southeast-1.aliyuncs.com)"
    ];

    public IReadOnlyList<string> OcrMaxDimensionOptions { get; } =
    [
        "原图不缩放（保持原始分辨率）",
        "1280 px（极速 · 省流量）",
        "2048 px（均衡 · 推荐）",
        "3072 px（高清大图）",
        "4096 px（超清上限）"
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

    public string BaiduSecretToggleLabel => IsBaiduSecretVisible ? "隐藏" : "显示";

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

    public string TencentSecretToggleLabel => IsTencentSecretVisible ? "隐藏" : "显示";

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

    public string AliyunSecretToggleLabel => IsAliyunSecretVisible ? "隐藏" : "显示";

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

    public string OcrCachedCountBadge => $"当前已缓存 {OcrCachedCount} 条";
    public bool HasOcrCachedEntries => OcrCachedCount > 0;

    // --- Connection Test State ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotTestingOcrConnection))]
    [NotifyPropertyChangedFor(nameof(TestOcrConnectionButtonLabel))]
    private bool _isTestingOcrConnection;

    public bool IsNotTestingOcrConnection => !IsTestingOcrConnection;
    public string TestOcrConnectionButtonLabel => IsTestingOcrConnection
        ? "测试中..."
        : (IsOcrProviderWindows ? "测试本地 OCR" : "测试连接");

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
    public string WindowsOcrAvailabilityBadge => IsWindowsOfflineOcrSupported ? "系统内置可用" : "当前系统不可用";

    public bool IsBaiduConfigured =>
        !string.IsNullOrWhiteSpace(BaiduOcrApiKey) && !string.IsNullOrWhiteSpace(BaiduOcrSecretKey);
    public string BaiduConfigStatusBadge => IsBaiduConfigured ? "已配置" : "未配置";

    public bool IsTencentConfigured =>
        !string.IsNullOrWhiteSpace(TencentOcrSecretId) && !string.IsNullOrWhiteSpace(TencentOcrSecretKey);
    public string TencentConfigStatusBadge => IsTencentConfigured ? "已配置" : "未配置";

    public bool IsAliyunConfigured =>
        !string.IsNullOrWhiteSpace(AliyunOcrAccessKeyId) && !string.IsNullOrWhiteSpace(AliyunOcrAccessKeySecret);
    public string AliyunConfigStatusBadge => IsAliyunConfigured ? "已配置" : "未配置";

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
        OcrProviderKind.BaiduCloud when !IsBaiduConfigured =>
            "启用百度智能云 OCR 需要同时填写 API Key 与 Secret Key，否则无法保存或识别。",
        OcrProviderKind.TencentCloud when !IsTencentConfigured =>
            "启用腾讯云 OCR 需要同时填写 SecretId 与 SecretKey，否则无法保存或识别。",
        OcrProviderKind.AliyunCloud when !IsAliyunConfigured =>
            "启用阿里云 OCR 需要同时填写 AccessKey ID 与 AccessKey Secret，否则无法保存或识别。",
        _ => string.Empty
    };

    public string ActiveOcrProviderSummaryBadge => OcrProvider switch
    {
        OcrProviderKind.BaiduCloud => SelectedBaiduEndpointModeIndex == (int)BaiduOcrEndpointMode.AccurateBasic
            ? "百度智能云 · 高精度版"
            : "百度智能云 · 标准版",
        OcrProviderKind.TencentCloud => SelectedTencentEndpointModeIndex == (int)TencentOcrEndpointMode.GeneralAccurate
            ? "腾讯云 · 高精度版"
            : "腾讯云 · 通用印刷体",
        OcrProviderKind.AliyunCloud => SelectedAliyunEndpointModeIndex == (int)AliyunOcrEndpointMode.RecognizeAllText
            ? "阿里云 · 全文高精版"
            : "阿里云 · 通用文字",
        _ => "Windows 离线 OCR"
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
                SetStatus($"无法打开 Windows 语言设置：{ex.Message}", SettingsStatusSeverity.Warning);
            }

            return;
        }

        if (!ShellFileHelper.OpenExternalUrl(url, out var err))
        {
            SetStatus($"无法打开平台控制台：{err}", SettingsStatusSeverity.Warning);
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
            OcrTestResultMessage = "当前运行环境未挂载 OCR 路由服务，无法执行连接测试。";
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
                result.Succeeded ? $"{result.ProviderName} 连接测试通过" : $"{result.ProviderName} 测试失败：{result.Message}",
                result.Succeeded ? SettingsStatusSeverity.Success : SettingsStatusSeverity.Error);
        }
        catch (OperationCanceledException)
        {
            IsOcrTestSucceeded = false;
            OcrTestResultMessage = "已取消 OCR 连接测试。";
        }
        catch (Exception ex)
        {
            IsOcrTestSucceeded = false;
            OcrTestResultMessage = $"测试连接异常：{ex.Message}";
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
            prev > 0 ? $"已清空 {prev} 条会话级 OCR 识别缓存。" : "当前没有已缓存的 OCR 识别记录。",
            SettingsStatusSeverity.Success);
    }

    private void RefreshOcrMetrics()
    {
        OcrCachedCount = _ocrManagerService?.CachedResultCount ?? 0;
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
