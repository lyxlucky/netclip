using NetClip.Core.Localization;

namespace NetClip.Core.Models;

public enum OcrProviderKind
{
    WindowsOffline = 0,
    BaiduCloud = 1,
    TencentCloud = 2,
    AliyunCloud = 3
}

public enum BaiduOcrEndpointMode
{
    GeneralBasic = 0,
    AccurateBasic = 1
}

public enum TencentOcrEndpointMode
{
    GeneralBasic = 0,
    GeneralAccurate = 1
}

public enum AliyunOcrEndpointMode
{
    RecognizeGeneral = 0,
    RecognizeAllText = 1
}

public sealed record OcrConnectionTestResult(
    bool Succeeded,
    string ProviderName,
    double ElapsedMs,
    string Message,
    string? SampleText = null,
    string? ErrorCode = null);

public static class OcrProviderMetadata
{
    public const string DefaultBaiduLanguage = "auto_detect";
    public const string DefaultTencentRegion = "ap-guangzhou";
    public const string DefaultTencentLanguage = "auto";
    public const string DefaultAliyunEndpoint = "ocr-api.cn-hangzhou.aliyuncs.com";

    public static readonly IReadOnlyList<string> AllowedBaiduLanguages =
    [
        "auto_detect",
        "CHN_ENG",
        "ENG",
        "JAP",
        "KOR"
    ];

    public static readonly IReadOnlyList<string> AllowedTencentRegions =
    [
        "ap-guangzhou",
        "ap-shanghai",
        "ap-beijing",
        "ap-chengdu",
        "ap-hongkong",
        "ap-singapore"
    ];

    public static readonly IReadOnlyList<string> AllowedTencentLanguages =
    [
        "auto",
        "zh",
        "zh_rare",
        "mix",
        "jap",
        "kor"
    ];

    public static readonly IReadOnlyList<string> AllowedAliyunEndpoints =
    [
        "ocr-api.cn-hangzhou.aliyuncs.com",
        "ocr-api.cn-shanghai.aliyuncs.com",
        "ocr-api.cn-beijing.aliyuncs.com",
        "ocr-api.cn-shenzhen.aliyuncs.com",
        "ocr-api.cn-hongkong.aliyuncs.com",
        "ocr-api.ap-southeast-1.aliyuncs.com"
    ];

    public static readonly IReadOnlyList<int> AllowedMaxImageDimensions =
    [
        0,
        1280,
        2048,
        3072,
        4096
    ];

    public static bool IsCloudProvider(OcrProviderKind kind) => kind != OcrProviderKind.WindowsOffline;

    public static bool HasCompleteCredentials(AppSettings settings, OcrProviderKind kind)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return kind switch
        {
            OcrProviderKind.WindowsOffline => true,
            OcrProviderKind.BaiduCloud =>
                !string.IsNullOrWhiteSpace(settings.BaiduOcrApiKey) &&
                !string.IsNullOrWhiteSpace(settings.BaiduOcrSecretKey),
            OcrProviderKind.TencentCloud =>
                !string.IsNullOrWhiteSpace(settings.TencentOcrSecretId) &&
                !string.IsNullOrWhiteSpace(settings.TencentOcrSecretKey),
            OcrProviderKind.AliyunCloud =>
                !string.IsNullOrWhiteSpace(settings.AliyunOcrAccessKeyId) &&
                !string.IsNullOrWhiteSpace(settings.AliyunOcrAccessKeySecret),
            _ => false
        };
    }

    public static bool HasAnyCloudCredentials(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return HasCompleteCredentials(settings, OcrProviderKind.BaiduCloud) ||
               HasCompleteCredentials(settings, OcrProviderKind.TencentCloud) ||
               HasCompleteCredentials(settings, OcrProviderKind.AliyunCloud);
    }

    public static string GetShortName(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.OcrProvider switch
        {
            OcrProviderKind.BaiduCloud => settings.BaiduOcrEndpointMode == BaiduOcrEndpointMode.AccurateBasic
                ? Loc.T(LKeys.Core_Ocr_ShortBaiduAccurate)
                : Loc.T(LKeys.Core_Ocr_ShortBaiduStandard),
            OcrProviderKind.TencentCloud => settings.TencentOcrEndpointMode == TencentOcrEndpointMode.GeneralAccurate
                ? Loc.T(LKeys.Core_Ocr_ShortTencentAccurate)
                : Loc.T(LKeys.Core_Ocr_ShortTencentStandard),
            OcrProviderKind.AliyunCloud => settings.AliyunOcrEndpointMode == AliyunOcrEndpointMode.RecognizeAllText
                ? Loc.T(LKeys.Core_Ocr_ShortAliyunAccurate)
                : Loc.T(LKeys.Core_Ocr_ShortAliyunGeneral),
            _ => Loc.T(LKeys.Core_Ocr_ShortWindowsOffline)
        };
    }

    public static string GetDisplayName(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.OcrProvider switch
        {
            OcrProviderKind.BaiduCloud => settings.BaiduOcrEndpointMode == BaiduOcrEndpointMode.AccurateBasic
                ? Loc.T(LKeys.Core_Ocr_FullBaiduAccurate)
                : Loc.T(LKeys.Core_Ocr_FullBaiduStandard),
            OcrProviderKind.TencentCloud => settings.TencentOcrEndpointMode == TencentOcrEndpointMode.GeneralAccurate
                ? Loc.T(LKeys.Core_Ocr_FullTencentAccurate)
                : Loc.T(LKeys.Core_Ocr_FullTencentStandard),
            OcrProviderKind.AliyunCloud => settings.AliyunOcrEndpointMode == AliyunOcrEndpointMode.RecognizeAllText
                ? Loc.T(LKeys.Core_Ocr_FullAliyunAccurate)
                : Loc.T(LKeys.Core_Ocr_FullAliyunGeneral),
            _ => Loc.T(LKeys.Core_Ocr_FullWindowsOffline)
        };
    }

    public static string GetConsoleDocUrl(OcrProviderKind kind) => kind switch
    {
        OcrProviderKind.BaiduCloud => "https://console.bce.baidu.com/ai/#/ai/ocr/overview/index",
        OcrProviderKind.TencentCloud => "https://console.cloud.tencent.com/cam/capi",
        OcrProviderKind.AliyunCloud => "https://ocr.console.aliyun.com/overview",
        _ => "ms-settings:regionlanguage"
    };
}
