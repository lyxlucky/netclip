using NetClip.Core.Abstractions;
using NetClip.Core.Localization;

namespace NetClip.Core.Models;

public enum WindowPositionMode
{
    CenterScreen = 0,
    AtCaret = 1,
    AtCursor = 2,
    RememberLast = 3
}

public enum PasteShortcutStyle
{
    CtrlV = 0,
    ShiftInsert = 1,
    CtrlShiftV = 2
}

public enum WindowBackdropMaterial
{
    Mica = 0,
    Acrylic = 1,
    Solid = 2
}

public enum ListRowDensity
{
    Compact = 0,
    Standard = 1,
    Comfortable = 2
}

public enum ListFontWeightPreset
{
    Regular = 0,
    Medium = 1,
    SemiBold = 2
}

public enum TrayLeftClickAction
{
    OpenTrayPopover = 0,
    OpenQuickPaste = 1,
    OpenWorkbench = 2
}

public sealed record AppPasteRule(string ProcessName, PasteShortcutStyle Shortcut);

public sealed record AppSettings
{
    public const int MinMaxHistoryItems = 20;
    public const int MaxAllowedHistoryItems = 100000;
    public const int DefaultMaxClipSizeMB = 50;
    public const int MinMaxClipSizeMB = 1;
    public const int MaxAllowedClipSizeMB = 500;
    public const int DefaultPasteDelayMs = 70;
    public const int DefaultLanSyncPort = 23443;
    public const string DefaultAccentColorHex = "#900708";
    public const string DefaultUiFontFamily = "Reddit Sans + 微软雅黑 UI";
    public const string DefaultMonoFontFamily = "Reddit Mono";
    public const string DefaultCjkFallbackDisplay = "自动 (微软雅黑 UI)";
    public const int MinListFontSize = 10;
    public const int MaxListFontSize = 24;
    public const int DefaultListFontSize = 13;
    public const int MinMonoFontSize = 10;
    public const int MaxMonoFontSize = 24;
    public const int DefaultMonoFontSize = 12;
    public const int MinQuickPasteSummaryMaxLines = 1;
    public const int MaxQuickPasteSummaryMaxLines = 3;
    public const int DefaultQuickPasteSummaryMaxLines = 1;
    public const int MinOcrRequestTimeoutSeconds = 3;
    public const int MaxOcrRequestTimeoutSeconds = 60;
    public const int DefaultOcrRequestTimeoutSeconds = 15;
    public const int DefaultOcrMaxImageDimension = 2048;

    // Storage & Quotas (Screen 06)
    public int MaxHistoryItems { get; init; } = 5000;
    public int MaxClipSizeMB { get; init; } = DefaultMaxClipSizeMB;
    public int AutoExpireDays { get; init; } = 30; // 0 = disabled
    public bool AutoCompressLargeImages { get; init; } = true;

    // General & Behavior (Screen 03 / 05 / 19)
    public AppLanguage Language { get; init; } = AppLanguage.Auto;
    public bool LaunchAtStartup { get; init; } = false;
    public bool AutoDeduplicateAndPromote { get; init; } = true;
    public bool AutoPasteOnSelect { get; init; } = true;
    public bool PasteAsPlainTextByDefault { get; init; } = false;
    public bool AutoHideQuickPasteAfterPaste { get; init; } = true;
    public bool HoverBubblePreviewEnabled { get; init; } = true;
    public bool TrayBadgeAndSoundEnabled { get; init; } = false;
    public TrayLeftClickAction TrayLeftClickAction { get; init; } = TrayLeftClickAction.OpenTrayPopover;
    public bool StartMinimizedToTray { get; init; } = false;
    public bool ShowRecentClipsInTray { get; init; } = true;
    public bool AutoCheckUpdatesOnStartup { get; init; } = true;
    public bool HasCompletedOnboarding { get; init; } = false;
    public int PasteDelayMs { get; init; } = DefaultPasteDelayMs;
    public bool CaptureEnabled { get; init; } = true;

    // Global & In-Window Hotkeys (Screen 03 / 20)
    public string HotkeyPreset { get; init; } = "NetClip";
    public HotkeyModifiers HotkeyModifiers { get; init; } = HotkeyModifiers.Control;
    public string HotkeyKey { get; init; } = "~";
    public HotkeyModifiers WorkbenchHotkeyModifiers { get; init; } = HotkeyModifiers.Control | HotkeyModifiers.Alt;
    public string WorkbenchHotkeyKey { get; init; } = "V";
    public HotkeyModifiers PlainTextPasteHotkeyModifiers { get; init; } = HotkeyModifiers.Control | HotkeyModifiers.Shift;
    public string PlainTextPasteHotkeyKey { get; init; } = "V";
    public HotkeyModifiers PauseCaptureHotkeyModifiers { get; init; } = HotkeyModifiers.Control | HotkeyModifiers.Shift;
    public string PauseCaptureHotkeyKey { get; init; } = "P";
    public bool EnableCopyBufferHotkeys { get; init; } = false;
    public bool SingleDigitQuickPaste { get; init; } = true;
    public bool AllowWinKeyModifier { get; init; } = false;
    public string InWindowQuickPasteRange { get; init; } = "Ctrl + 1 .. 9";
    public string InWindowPlainPasteShortcut { get; init; } = "Shift+Enter";
    public string InWindowLightboxShortcut { get; init; } = "Space";
    public string InWindowMergePasteShortcut { get; init; } = "Ctrl+M";
    public string InWindowPinShortcut { get; init; } = "Ctrl+P";

    // Appearance & Typography (Screen 05 / 13)
    public AppThemeMode ThemeMode { get; init; } = AppThemeMode.Light;
    public string AccentColorHex { get; init; } = DefaultAccentColorHex;
    public bool SyncWindowsAccentColor { get; init; } = false;
    public WindowBackdropMaterial WindowMaterial { get; init; } = WindowBackdropMaterial.Mica;
    public string BlurIntensity { get; init; } = "Mica";
    public int WindowOpacityPercent { get; init; } = 92;
    public string UiFontFamily { get; init; } = DefaultUiFontFamily;
    public string CjkFallbackFontFamily { get; init; } = string.Empty;
    public string MonoFontFamily { get; init; } = DefaultMonoFontFamily;
    public int ListFontSize { get; init; } = DefaultListFontSize;
    public int MonoFontSize { get; init; } = DefaultMonoFontSize;
    public ListFontWeightPreset ListFontWeight { get; init; } = ListFontWeightPreset.Regular;
    public ListRowDensity RowDensity { get; init; } = ListRowDensity.Standard;
    public int QuickPasteSummaryMaxLines { get; init; } = DefaultQuickPasteSummaryMaxLines;

    // Window Position & Persisted Geometry (Screen 05)
    public WindowPositionMode WindowPositionMode { get; init; } = WindowPositionMode.AtCaret;
    public int? SavedQuickPasteX { get; init; }
    public int? SavedQuickPasteY { get; init; }
    public double? SavedQuickPasteWidth { get; init; }
    public double? SavedQuickPasteHeight { get; init; }
    public int? SavedWorkbenchX { get; init; }
    public int? SavedWorkbenchY { get; init; }
    public double? SavedWorkbenchWidth { get; init; }
    public double? SavedWorkbenchHeight { get; init; }

    // Privacy & Rules (Screen 03)
    public IReadOnlyList<string> IgnoredApps { get; init; } = DefaultIgnoredApps;
    public IReadOnlyList<AppPasteRule> CustomPasteRules { get; init; } = DefaultCustomPasteRules;

    // LAN Encrypted Sync (Screen 03 / 19 / 24)
    public bool LanSyncEnabled { get; init; } = false;
    public int LanSyncPort { get; init; } = DefaultLanSyncPort;
    public string LanSyncSharedKey { get; init; } = string.Empty;
    public string LanDeviceName { get; init; } = string.Empty;
    public string LanDeviceId { get; init; } = string.Empty;
    public string LanPreferredBindHost { get; init; } = string.Empty;
    public bool LanRequirePairedPeerWhitelist { get; init; } = false;
    public bool LanAutoBroadcastEnabled { get; init; } = true;
    public bool LanAutoWriteReceivedToClipboard { get; init; } = false;
    public bool LanAutoSyncImages { get; init; } = true;
    public int LanMaxAutoSyncSizeMB { get; init; } = 10;
    public bool LanHeartbeatEnabled { get; init; } = true;

    // Diagnostics & Logging (Screen 06)
    public AppLogLevelOption LogLevel { get; init; } = AppLogLevelOption.Information;
    public int LogRetentionDays { get; init; } = 14;
    public bool EnableStructuredJsonLog { get; init; } = false;
    public bool AutoRevertDebugLogAfter30Min { get; init; } = true;

    // LaTeX Formula Preview & Export (Tab 5)
    public bool EnableLatexPreview { get; init; } = true;
    public bool AutoDetectBareLatex { get; init; } = true;
    public int LatexDefaultFontSize { get; init; } = 18;
    public int LatexExportDpiScale { get; init; } = 2;
    public bool LatexExportTransparentBackground { get; init; } = false;

    // URL Preview & Network Privacy (Tab 3 & Tab 6)
    public UrlPreviewFetchMode UrlPreviewFetchMode { get; init; } = UrlPreviewFetchMode.OnSelect;
    public bool UrlPreviewLoadImages { get; init; } = true;
    public bool UrlPreviewSkipSensitiveUrls { get; init; } = true;
    public bool UrlPreviewBlockPrivateNetworks { get; init; } = true;
    public int UrlPreviewCacheTtlDays { get; init; } = 7;
    public int UrlPreviewMaxCacheMB { get; init; } = 50;
    public IReadOnlyList<string> UrlPreviewIgnoredDomains { get; init; } = DefaultIgnoredPreviewDomains;

    // OCR & Third-Party Cloud Engines (Tab 7)
    public OcrProviderKind OcrProvider { get; init; } = OcrProviderKind.WindowsOffline;
    public int OcrRequestTimeoutSeconds { get; init; } = DefaultOcrRequestTimeoutSeconds;
    public int OcrMaxImageDimension { get; init; } = DefaultOcrMaxImageDimension;

    public string BaiduOcrApiKey { get; init; } = string.Empty;
    public string BaiduOcrSecretKey { get; init; } = string.Empty;
    public BaiduOcrEndpointMode BaiduOcrEndpointMode { get; init; } = BaiduOcrEndpointMode.AccurateBasic;
    public string BaiduOcrLanguageType { get; init; } = OcrProviderMetadata.DefaultBaiduLanguage;
    public bool BaiduOcrDetectDirection { get; init; } = true;

    public string TencentOcrSecretId { get; init; } = string.Empty;
    public string TencentOcrSecretKey { get; init; } = string.Empty;
    public TencentOcrEndpointMode TencentOcrEndpointMode { get; init; } = TencentOcrEndpointMode.GeneralAccurate;
    public string TencentOcrRegion { get; init; } = OcrProviderMetadata.DefaultTencentRegion;
    public string TencentOcrLanguageType { get; init; } = OcrProviderMetadata.DefaultTencentLanguage;

    public string AliyunOcrAccessKeyId { get; init; } = string.Empty;
    public string AliyunOcrAccessKeySecret { get; init; } = string.Empty;
    public AliyunOcrEndpointMode AliyunOcrEndpointMode { get; init; } = AliyunOcrEndpointMode.RecognizeAllText;
    public string AliyunOcrEndpoint { get; init; } = OcrProviderMetadata.DefaultAliyunEndpoint;

    public long MaxClipSizeBytes => (long)Math.Clamp(MaxClipSizeMB, MinMaxClipSizeMB, MaxAllowedClipSizeMB) * 1024L * 1024L;

    public static IReadOnlyList<string> DefaultIgnoredApps { get; } = new[]
    {
        "1Password.exe",
        "KeePassXC.exe",
        "Bitwarden.exe"
    };

    public static IReadOnlyList<string> DefaultIgnoredPreviewDomains { get; } = Array.Empty<string>();

    public static IReadOnlyList<AppPasteRule> DefaultCustomPasteRules { get; } = new[]
    {
        new AppPasteRule("WindowsTerminal", PasteShortcutStyle.CtrlShiftV),
        new AppPasteRule("putty", PasteShortcutStyle.ShiftInsert),
        new AppPasteRule("mintty", PasteShortcutStyle.ShiftInsert),
        new AppPasteRule("xshell", PasteShortcutStyle.ShiftInsert)
    };

    public AppSettings WithHotkeyPreset(string presetName)
    {
        if (string.Equals(presetName, "Ditto", StringComparison.OrdinalIgnoreCase))
        {
            return this with
            {
                HotkeyPreset = "Ditto",
                HotkeyModifiers = HotkeyModifiers.Control,
                HotkeyKey = "~",
                WorkbenchHotkeyModifiers = HotkeyModifiers.Control | HotkeyModifiers.Alt,
                WorkbenchHotkeyKey = "D",
                PlainTextPasteHotkeyModifiers = HotkeyModifiers.Control | HotkeyModifiers.Shift,
                PlainTextPasteHotkeyKey = "V",
                PauseCaptureHotkeyModifiers = HotkeyModifiers.Control | HotkeyModifiers.Shift,
                PauseCaptureHotkeyKey = "P",
                InWindowQuickPasteRange = Services.HotkeyParser.QuickPasteRangeCtrl,
                InWindowPlainPasteShortcut = "Shift+Enter",
                InWindowLightboxShortcut = "Space",
                InWindowMergePasteShortcut = "Ctrl+M",
                InWindowPinShortcut = "Ctrl+P"
            };
        }

        return this with
        {
            HotkeyPreset = "NetClip",
            HotkeyModifiers = HotkeyModifiers.Control,
            HotkeyKey = "~",
            WorkbenchHotkeyModifiers = HotkeyModifiers.Control | HotkeyModifiers.Alt,
            WorkbenchHotkeyKey = "V",
            PlainTextPasteHotkeyModifiers = HotkeyModifiers.Control | HotkeyModifiers.Shift,
            PlainTextPasteHotkeyKey = "V",
            PauseCaptureHotkeyModifiers = HotkeyModifiers.Control | HotkeyModifiers.Shift,
            PauseCaptureHotkeyKey = "P",
            InWindowQuickPasteRange = Services.HotkeyParser.QuickPasteRangeCtrl,
            InWindowPlainPasteShortcut = "Shift+Enter",
            InWindowLightboxShortcut = "Space",
            InWindowMergePasteShortcut = "Ctrl+M",
            InWindowPinShortcut = "Ctrl+P"
        };
    }

    public PasteShortcutStyle ResolvePasteShortcut(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return PasteShortcutStyle.CtrlV;
        }

        var clean = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? processName[..^4]
            : processName;

        foreach (var rule in CustomPasteRules)
        {
            var ruleClean = rule.ProcessName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? rule.ProcessName[..^4]
                : rule.ProcessName;

            if (string.Equals(ruleClean, clean, StringComparison.OrdinalIgnoreCase))
            {
                return rule.Shortcut;
            }
        }

        return PasteShortcutStyle.CtrlV;
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasQuickPasteHotkey => HasHotkey(HotkeyModifiers, HotkeyKey);

    public static bool HasHotkey(HotkeyModifiers modifiers, string? key)
    {
        if (modifiers == HotkeyModifiers.None || string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        return !string.IsNullOrEmpty(Services.HotkeyParser.NormalizeKeyName(key));
    }

    public string FormatHotkeyDisplay() => FormatHotkey(HotkeyModifiers, HotkeyKey);

    public static string FormatHotkey(HotkeyModifiers modifiers, string? key, bool spaced = false)
    {
        if (modifiers == HotkeyModifiers.None || string.IsNullOrWhiteSpace(key))
        {
            return Loc.T(LKeys.Common_Unbound);
        }

        var parts = new List<string>(5);
        if (modifiers.HasFlag(HotkeyModifiers.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(HotkeyModifiers.Win)) parts.Add("Win");
        var norm = Services.HotkeyParser.NormalizeKeyName(key);
        if (string.IsNullOrEmpty(norm))
        {
            return Loc.T(LKeys.Common_Unbound);
        }

        parts.Add(norm);
        return string.Join(spaced ? " + " : "+", parts);
    }
}
