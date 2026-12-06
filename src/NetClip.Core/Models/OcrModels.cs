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
                ? "百度高精度"
                : "百度标准版",
            OcrProviderKind.TencentCloud => settings.TencentOcrEndpointMode == TencentOcrEndpointMode.GeneralAccurate
                ? "腾讯云高精度"
                : "腾讯云标准版",
            OcrProviderKind.AliyunCloud => settings.AliyunOcrEndpointMode == AliyunOcrEndpointMode.RecognizeAllText
                ? "阿里云高精版"
                : "阿里云通用版",
            _ => "Windows 离线"
        };
    }

    public static string GetDisplayName(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.OcrProvider switch
        {
            OcrProviderKind.BaiduCloud => settings.BaiduOcrEndpointMode == BaiduOcrEndpointMode.AccurateBasic
                ? "百度智能云 OCR（高精度版）"
                : "百度智能云 OCR（标准版）",
            OcrProviderKind.TencentCloud => settings.TencentOcrEndpointMode == TencentOcrEndpointMode.GeneralAccurate
                ? "腾讯云 OCR（高精度版）"
                : "腾讯云 OCR（通用印刷体）",
            OcrProviderKind.AliyunCloud => settings.AliyunOcrEndpointMode == AliyunOcrEndpointMode.RecognizeAllText
                ? "阿里云 OCR（全文高精版）"
                : "阿里云 OCR（通用文字）",
            _ => "Windows 离线 OCR"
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
