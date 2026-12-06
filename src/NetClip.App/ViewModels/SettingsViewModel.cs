using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Localization;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Logging;
using NetClip.Infrastructure.Sync;

namespace NetClip.App.ViewModels;

public enum SettingsStatusSeverity
{
    Info = 0,
    Success = 1,
    Warning = 2,
    Error = 3
}

public sealed record SettingsSearchEntry(
    string Title,
    string Subtitle,
    string TabKey,
    string TabLabel,
    string Keywords,
    string AnchorKey = "");

/// <summary>
/// Modular coordinator ViewModel for SettingsWindow covering all 7 left-navigation tabs.
/// Tab-specific state and commands live in partial modules under ViewModels/Settings/:
/// General, Hotkeys, Privacy, LanSync, Appearance, Storage, and Ocr.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    public static readonly string[] OrderedTabKeys =
    [
        "general",
        "hotkeys",
        "privacy",
        "lan",
        "appearance",
        "storage",
        "ocr"
    ];

    private readonly IClipboardHistoryService _historyService;
    private readonly ILanSyncService _lanSyncService;
    private readonly IDataTransferService _dataTransferService;
    private readonly IStartupRegistrationService _startupService;
    private readonly IGlobalHotkeyService? _hotkeyService;
    private readonly ILoggingControlService _loggingControl;
    private readonly IUrlPreviewService _urlPreviewService;
    private readonly IOcrManagerService? _ocrManagerService;
    private readonly ResolvedStoragePaths _storagePaths;
    private readonly Func<Task<GlobalHotkeySyncSnapshot>>? _syncGlobalHotkeysAsync;
    private readonly FontCatalogService _fontCatalogService;
    private int _activeHotkeyConflictCount;
    private bool _primaryHotkeyConflict;
    private bool _workbenchHotkeyConflict;
    private bool _plainTextHotkeyConflict;
    private bool _pauseCaptureHotkeyConflict;

    private bool _suppressLivePreview;
    private bool _suppressDirtyTracking;
    private AppSettings _draftBaseSettings = new();
    private AppSettings _savedSnapshot = new();
    private bool _disposed;

    public event EventHandler? RequestClose;
    public event EventHandler? RequestOpenLanPairing;
    public event EventHandler<LanPeer>? RequestEditLanPeer;
    public event EventHandler? RequestRestartApplication;
    public event EventHandler? RequestOpenAbout;
    public event EventHandler<string>? ScrollToAnchorRequested;
    public event EventHandler<AppSettings>? SettingsApplied;
    public event EventHandler<string>? StatusFeedback;

    // Navigation (7 tabs matching Screen 03/05/06/20 + OCR)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTabGeneral))]
    [NotifyPropertyChangedFor(nameof(IsTabHotkeys))]
    [NotifyPropertyChangedFor(nameof(IsTabPrivacy))]
    [NotifyPropertyChangedFor(nameof(IsTabLanSync))]
    [NotifyPropertyChangedFor(nameof(IsTabAppearance))]
    [NotifyPropertyChangedFor(nameof(IsTabStorage))]
    [NotifyPropertyChangedFor(nameof(IsTabOcr))]
    [NotifyPropertyChangedFor(nameof(WindowHeaderTitle))]
    private string _activeTab = "general";

    public bool IsTabGeneral => ActiveTab == "general";
    public bool IsTabHotkeys => ActiveTab == "hotkeys";
    public bool IsTabPrivacy => ActiveTab == "privacy";
    public bool IsTabLanSync => ActiveTab == "lan";
    public bool IsTabAppearance => ActiveTab == "appearance";
    public bool IsTabStorage => ActiveTab == "storage";
    public bool IsTabOcr => ActiveTab == "ocr";

    public string WindowHeaderTitle => ActiveTab switch
    {
        "general" => Loc.T(LKeys.Settings_Header_General),
        "hotkeys" => Loc.T(LKeys.Settings_Header_Hotkeys),
        "privacy" => Loc.T(LKeys.Settings_Header_Privacy),
        "lan" => Loc.T(LKeys.Settings_Header_Lan),
        "appearance" => Loc.T(LKeys.Settings_Header_Appearance),
        "storage" => Loc.T(LKeys.Settings_Header_Storage),
        "ocr" => Loc.T(LKeys.Settings_Header_Ocr),
        _ => Loc.T(LKeys.Settings_Header_Default)
    };

    public string AppVersionLabel { get; } = AppVersionHelper.BuildSettingsHeaderVersionLabel();

    // --- Cross-Tab Settings Command Search (Ctrl+K / Ctrl+F) ---
    private static SettingsSearchEntry[] BuildSearchableSettings()
    {
        var generalTab = Loc.T(LKeys.Settings_Nav_General);
        var hotkeysTab = Loc.T(LKeys.Settings_Nav_Hotkeys);
        var privacyTab = Loc.T(LKeys.Settings_Nav_Privacy);
        var lanTab = Loc.T(LKeys.Settings_Nav_Lan);
        var appearanceTab = Loc.T(LKeys.Settings_Nav_Appearance);
        var storageTab = Loc.T(LKeys.Settings_Nav_Storage);
        var ocrTab = Loc.T(LKeys.Settings_Nav_Ocr);

        return
        [
            new(Loc.T(LKeys.Settings_Search_LanguageTitle), Loc.T(LKeys.Settings_Search_LanguageSub), "general", generalTab, "语言 界面语言 中文 英文 国际化 language locale english chinese i18n auto", "card_general_startup"),
            new(Loc.T(LKeys.Settings_Search_StartupTitle), Loc.T(LKeys.Settings_Search_StartupSub), "general", generalTab, "开机 自启 startup launch windows boot", "card_general_startup"),
            new(Loc.T(LKeys.Settings_Search_StartMinTitle), Loc.T(LKeys.Settings_Search_StartMinSub), "general", generalTab, "托盘 最小化 tray minimized recent silent", "card_general_startup"),
            new(Loc.T(LKeys.Settings_Search_AutoUpdateTitle), Loc.T(LKeys.Settings_Search_AutoUpdateSub), "general", generalTab, "自动更新 检查更新 升级 版本 update auto check release inno", "card_general_startup"),
            new(Loc.T(LKeys.Settings_Search_DedupeTitle), Loc.T(LKeys.Settings_Search_DedupeSub), "general", generalTab, "去重 置顶 deduplicate duplicate promote", "card_general_startup"),
            new(Loc.T(LKeys.Settings_Search_TrayClickTitle), Loc.T(LKeys.Settings_Search_TrayClickSub), "general", generalTab, "托盘 左键 click tray action popover", "card_general_startup"),
            new(Loc.T(LKeys.Settings_Search_AutoRulesTitle), Loc.T(LKeys.Settings_Search_AutoRulesSub), "general", generalTab, "规则 自动归组 auto rule regex json url sandbox group", "card_general_rules"),
            new(Loc.T(LKeys.Settings_Search_GlobalHotkeysTitle), Loc.T(LKeys.Settings_Search_GlobalHotkeysSub), "hotkeys", hotkeysTab, "快捷键 热键 hotkey preset shortcut keycap global", "card_hotkeys_global"),
            new(Loc.T(LKeys.Settings_Search_InWindowHotkeysTitle), Loc.T(LKeys.Settings_Search_InWindowHotkeysSub), "hotkeys", hotkeysTab, "窗口内 数字键 win key single digit merge pin shortcut", "card_hotkeys_inwindow"),
            new(Loc.T(LKeys.Settings_Search_IgnoredAppsTitle), Loc.T(LKeys.Settings_Search_IgnoredAppsSub), "privacy", privacyTab, "隐私 忽略 进程 密码 1password keepass bitwarden privacy ignore", "card_privacy_ignored"),
            new(Loc.T(LKeys.Settings_Search_PasteBehaviorTitle), Loc.T(LKeys.Settings_Search_PasteBehaviorSub), "privacy", privacyTab, "模拟粘贴 延迟 纯文本 paste delay plain text", "card_privacy_paste"),
            new(Loc.T(LKeys.Settings_Search_CustomPasteTitle), Loc.T(LKeys.Settings_Search_CustomPasteSub), "privacy", privacyTab, "终端 粘贴规则 terminal putty alacritty shift+insert ctrl+shift+v", "card_privacy_pasterules"),
            new(Loc.T(LKeys.Settings_Search_UrlPrivacyTitle), Loc.T(LKeys.Settings_Search_UrlPrivacySub), "privacy", privacyTab, "url 链接 预览 隐私 ssrf 内网 黑名单 域名 link preview privacy domain", "card_privacy_url"),
            new(Loc.T(LKeys.Settings_Search_LanSyncTitle), Loc.T(LKeys.Settings_Search_LanSyncSub), "lan", lanTab, "局域网 同步 端口 加密 密钥 配对 防火墙 lan sync port key peer", "card_lan_core"),
            new(Loc.T(LKeys.Settings_Search_ThemeTitle), Loc.T(LKeys.Settings_Search_ThemeSub), "appearance", appearanceTab, "外观 主题 深色 浅色 强调色 颜色 theme dark light accent color", "card_appearance_theme"),
            new(Loc.T(LKeys.Settings_Search_MaterialTitle), Loc.T(LKeys.Settings_Search_MaterialSub), "appearance", appearanceTab, "材质 透明 mica acrylic solid opacity blur backdrop", "card_appearance_material"),
            new(Loc.T(LKeys.Settings_Search_TypographyTitle), Loc.T(LKeys.Settings_Search_TypographySub), "appearance", appearanceTab, "字体 字号 密度 等宽 中文 回退 粗细 字重 摘要 摘要行数 行数 系统字体 缩放 font mono cjk weight lines zoom typography", "card_appearance_typography"),
            new(Loc.T(LKeys.Settings_Search_PopupPosTitle), Loc.T(LKeys.Settings_Search_PopupPosSub), "appearance", appearanceTab, "位置 光标 弹出 气泡 caret cursor position hover popup", "card_appearance_popup"),
            new(Loc.T(LKeys.Settings_Search_LatexTitle), Loc.T(LKeys.Settings_Search_LatexSub), "appearance", appearanceTab, "latex 数学 公式 渲染 字号 dpi png transparent math formula", "card_appearance_latex"),
            new(Loc.T(LKeys.Settings_Search_DbPathTitle), Loc.T(LKeys.Settings_Search_DbPathSub), "storage", storageTab, "自定义 数据库 路径 db sqlite custom path migrate 迁移 位置 存储目录 环境变量", "card_storage_overview"),
            new(Loc.T(LKeys.Settings_Search_QuotasTitle), Loc.T(LKeys.Settings_Search_QuotasSub), "storage", storageTab, "存储 上限 过期 大小 配额 quota expire max size", "card_storage_quotas"),
            new(Loc.T(LKeys.Settings_Search_UrlCacheTitle), Loc.T(LKeys.Settings_Search_UrlCacheSub), "storage", storageTab, "url 预览 缓存 清理 配额 ttl mb cache clear", "card_storage_quotas"),
            new(Loc.T(LKeys.Settings_Search_MaintenanceTitle), Loc.T(LKeys.Settings_Search_MaintenanceSub), "storage", storageTab, "数据库 压缩 迁移 备份 清理 vacuum backup ncbak sqlite", "card_storage_maintenance"),
            new(Loc.T(LKeys.Settings_Search_LoggingTitle), Loc.T(LKeys.Settings_Search_LoggingSub), "storage", storageTab, "日志 诊断 排障 保留天数 log debug trace diagnostics retention", "card_storage_logging"),
            new(Loc.T(LKeys.Settings_Search_OcrProviderTitle), Loc.T(LKeys.Settings_Search_OcrProviderSub), "ocr", ocrTab, "ocr 文字识别 引擎 百度 腾讯 阿里 windows cloud baidu tencent aliyun", "card_ocr_provider"),
            new(Loc.T(LKeys.Settings_Search_OcrCredsTitle), Loc.T(LKeys.Settings_Search_OcrCredsSub), "ocr", ocrTab, "ocr 密钥 凭证 api key secret id access key 百度 腾讯云 阿里云 精度 语言 地域 测试连接 credentials", "card_ocr_credentials"),
            new(Loc.T(LKeys.Settings_Search_OcrPolicyTitle), Loc.T(LKeys.Settings_Search_OcrPolicySub), "ocr", ocrTab, "ocr 超时 压缩 缩放 缓存 timeout compress cache clear", "card_ocr_policy")
        ];
    }

    public ObservableCollection<SettingsSearchEntry> SettingsSearchResults { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearchingSettings))]
    [NotifyPropertyChangedFor(nameof(HasSettingsSearchResults))]
    private string _settingsSearchQuery = string.Empty;

    [ObservableProperty]
    private int _selectedSearchResultIndex = -1;

    public bool IsSearchingSettings => !string.IsNullOrWhiteSpace(SettingsSearchQuery);
    public bool HasSettingsSearchResults => SettingsSearchResults.Count > 0;

    partial void OnSettingsSearchQueryChanged(string value)
    {
        SettingsSearchResults.Clear();
        var q = value?.Trim();
        if (string.IsNullOrWhiteSpace(q))
        {
            SelectedSearchResultIndex = -1;
            OnPropertyChanged(nameof(HasSettingsSearchResults));
            return;
        }

        var tokens = q.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var entry in BuildSearchableSettings())
        {
            var matchedAll = tokens.All(t =>
                entry.Title.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                entry.Subtitle.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                entry.TabLabel.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                entry.Keywords.Contains(t, StringComparison.OrdinalIgnoreCase));
            if (matchedAll)
            {
                SettingsSearchResults.Add(entry);
            }
        }

        SelectedSearchResultIndex = SettingsSearchResults.Count > 0 ? 0 : -1;
        OnPropertyChanged(nameof(HasSettingsSearchResults));
    }

    public void MoveSearchSelection(int delta)
    {
        if (SettingsSearchResults.Count == 0)
        {
            SelectedSearchResultIndex = -1;
            return;
        }

        var current = SelectedSearchResultIndex < 0 ? 0 : SelectedSearchResultIndex;
        SelectedSearchResultIndex = (current + delta + SettingsSearchResults.Count) % SettingsSearchResults.Count;
    }

    [RelayCommand]
    private void JumpToSelectedSearchResult()
    {
        if (SettingsSearchResults.Count == 0) return;
        var idx = SelectedSearchResultIndex is >= 0 && SelectedSearchResultIndex < SettingsSearchResults.Count
            ? SelectedSearchResultIndex
            : 0;
        JumpToSearchResult(SettingsSearchResults[idx]);
    }

    [RelayCommand]
    private void JumpToSearchResult(SettingsSearchEntry? entry)
    {
        if (entry is null) return;
        SelectTab(entry.TabKey);
        SettingsSearchQuery = string.Empty;
        SetStatus(Loc.F(LKeys.Settings_Status_NavigatedTo, entry.TabLabel, entry.Title), SettingsStatusSeverity.Info);
        if (!string.IsNullOrWhiteSpace(entry.AnchorKey))
        {
            ScrollToAnchorRequested?.Invoke(this, entry.AnchorKey);
        }
    }

    [RelayCommand]
    private void ClearSettingsSearch() => SettingsSearchQuery = string.Empty;

    // --- Footer Status Banner & Confirmation State ---
    private string _statusBannerText = string.Empty;
    public string StatusBannerText
    {
        get => _statusBannerText;
        private set
        {
            if (SetProperty(ref _statusBannerText, value))
            {
                OnPropertyChanged(nameof(HasStatusBanner));
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStatusInfo))]
    [NotifyPropertyChangedFor(nameof(IsStatusSuccess))]
    [NotifyPropertyChangedFor(nameof(IsStatusWarning))]
    [NotifyPropertyChangedFor(nameof(IsStatusError))]
    private SettingsStatusSeverity _statusSeverity = SettingsStatusSeverity.Info;

    public bool HasStatusBanner => !string.IsNullOrWhiteSpace(StatusBannerText);
    public bool IsStatusInfo => StatusSeverity == SettingsStatusSeverity.Info;
    public bool IsStatusSuccess => StatusSeverity == SettingsStatusSeverity.Success;
    public bool IsStatusWarning => StatusSeverity == SettingsStatusSeverity.Warning;
    public bool IsStatusError => StatusSeverity == SettingsStatusSeverity.Error;

    [ObservableProperty] private bool _confirmingClearUnpinned;
    [ObservableProperty] private bool _isConfirmingResetAllDefaults;
    [ObservableProperty] private bool _hasUnsavedChanges;
    [ObservableProperty] private bool _isConfirmingDiscardChanges;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotSaving))]
    private bool _isSaving;
    public bool IsNotSaving => !IsSaving;

    public void SetStatus(string message, SettingsStatusSeverity severity = SettingsStatusSeverity.Info)
    {
        StatusSeverity = severity;
        StatusBannerText = message;
    }

    [RelayCommand]
    private void DismissStatusBanner()
    {
        StatusBannerText = string.Empty;
        StatusSeverity = SettingsStatusSeverity.Info;
    }

    public SettingsViewModel(
        IClipboardHistoryService historyService,
        ILanSyncService lanSyncService,
        IDataTransferService dataTransferService,
        IStartupRegistrationService startupService,
        ResolvedStoragePaths storagePaths,
        IGlobalHotkeyService? hotkeyService = null,
        int activeHotkeyConflictCount = 0,
        ILoggingControlService? loggingControl = null,
        bool primaryHotkeyConflict = false,
        bool workbenchHotkeyConflict = false,
        bool plainTextHotkeyConflict = false,
        bool pauseCaptureHotkeyConflict = false,
        IUrlPreviewService? urlPreviewService = null,
        Func<Task<GlobalHotkeySyncSnapshot>>? syncGlobalHotkeysAsync = null,
        IFontCatalogProvider? fontCatalogProvider = null,
        IOcrManagerService? ocrManagerService = null)
    {
        _historyService = historyService;
        _lanSyncService = lanSyncService;
        _dataTransferService = dataTransferService;
        _startupService = startupService;
        _storagePaths = storagePaths;
        _hotkeyService = hotkeyService;
        _syncGlobalHotkeysAsync = syncGlobalHotkeysAsync;
        _ocrManagerService = ocrManagerService;
        _fontCatalogService = fontCatalogProvider is not null
            ? new FontCatalogService(fontCatalogProvider)
            : FontCatalogService.Default;
        _fontCatalogSnapshot = _fontCatalogService.TryGetCachedSnapshot();
        if (_fontCatalogSnapshot is { IsScanned: true })
        {
            _installedSystemFontCount = _fontCatalogSnapshot.InstalledCount;
        }
        _primaryHotkeyConflict = primaryHotkeyConflict;
        _workbenchHotkeyConflict = workbenchHotkeyConflict;
        _plainTextHotkeyConflict = plainTextHotkeyConflict;
        _pauseCaptureHotkeyConflict = pauseCaptureHotkeyConflict;
        var computedConflicts = (primaryHotkeyConflict ? 1 : 0) +
                                (workbenchHotkeyConflict ? 1 : 0) +
                                (plainTextHotkeyConflict ? 1 : 0) +
                                (pauseCaptureHotkeyConflict ? 1 : 0);
        _activeHotkeyConflictCount = Math.Max(Math.Max(0, activeHotkeyConflictCount), computedConflicts);
        _loggingControl = loggingControl ?? NullLoggingControlService.Instance;
        _urlPreviewService = urlPreviewService ?? NullUrlPreviewService.Instance;
        _loggingControl.LoggingStateChanged += OnLoggingControlStateChanged;

        IgnoredApps.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasIgnoredApps));
            RecomputeDirtyState();
        };
        CustomPasteRules.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasCustomPasteRules));
            RecomputeDirtyState();
        };
        UrlPreviewIgnoredDomains.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasUrlPreviewIgnoredDomains));
            OnPropertyChanged(nameof(UrlPreviewIgnoredDomainsSummaryText));
            RecomputeDirtyState();
        };

        LoadFromSettings(_historyService.CurrentSettings, updateSavedSnapshot: true);
        Loc.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, AppLanguage e)
    {
        UiLoc.DispatchToUi(() =>
        {
            if (_disposed) return;

            LocalizedOption.RefreshAll(
                LanguageOptions,
                TrayLeftClickActionOptions,
                AutoRuleConditionOptions,
                HotkeyPresetOptions,
                QuickPasteRangeOptions,
                PasteShortcutStyleOptions,
                UrlPreviewFetchModeOptions,
                MaterialOptions,
                SpawnPositionOptions,
                LogLevelOptions,
                BaiduEndpointModeOptions,
                BaiduLanguageOptions,
                TencentEndpointModeOptions,
                TencentRegionOptions,
                TencentLanguageOptions,
                AliyunEndpointModeOptions,
                AliyunEndpointOptions,
                OcrMaxDimensionOptions);

            if (IsSearchingSettings)
            {
                OnSettingsSearchQueryChanged(SettingsSearchQuery);
            }

            RefreshAvailableLanHosts();
            if (LanPeers.Count > 0)
            {
                var peerSnapshot = LanPeers.ToArray();
                LanPeers.Clear();
                foreach (var p in peerSnapshot) LanPeers.Add(p);
            }

            if (RecentLanTransferLogs.Count > 0)
            {
                var logSnapshot = RecentLanTransferLogs.ToArray();
                RecentLanTransferLogs.Clear();
                foreach (var l in logSnapshot) RecentLanTransferLogs.Add(l);
            }

            foreach (var rule in AutoRules)
            {
                rule.RefreshLocalization();
            }

            RebuildFilteredFontLists();
            NotifyTypographyPreviewChanged();

            OnPropertyChanged(nameof(WindowHeaderTitle));
            OnPropertyChanged(nameof(StartupRepairButtonLabel));
            OnPropertyChanged(nameof(StartupStateBadgeText));
            OnPropertyChanged(nameof(StartupStateHintText));
            OnPropertyChanged(nameof(AutoRulesSummaryText));
            OnPropertyChanged(nameof(AutoRuleEditorTitle));
            OnPropertyChanged(nameof(AutoRuleSubmitButtonText));
            OnPropertyChanged(nameof(PendingImportedAutoRulesBannerText));
            OnPropertyChanged(nameof(AutoRulePatternPlaceholder));
            OnPropertyChanged(nameof(AutoRulePatternValidationError));
            OnPropertyChanged(nameof(RuleSandboxResultText));
            RefreshLocalizedTabComputedProperties();
        });
    }

    private void RefreshLocalizedTabComputedProperties()
    {
        NotifyHotkeyStringsChanged();
        UpdateHotkeySummary();
        OnPropertyChanged(nameof(IgnoredAppsSummaryText));
        OnPropertyChanged(nameof(CustomPasteRulesSummaryText));
        OnPropertyChanged(nameof(UrlPreviewIgnoredDomainsSummaryText));
        OnPropertyChanged(nameof(LanPeersSummaryText));
        SyncLanRuntimeStatus();
        ReformatStorageKpiLocalizedLabels();
        ReevaluateDatabasePathInputState();
        NotifyDatabasePathModeProperties();
        OnPropertyChanged(nameof(PendingDatabasePathBannerText));
        OnPropertyChanged(nameof(QuotaTightenedWarningText));
        RefreshLogStorageSummary();
        RefreshLoggingRuntimeBadges();
        RefreshOcrMetrics();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _ocrTestCts?.Cancel();
        _ocrTestCts?.Dispose();
        _ocrTestCts = null;
        _loggingControl.LoggingStateChanged -= OnLoggingControlStateChanged;
        Loc.LanguageChanged -= OnLanguageChanged;
    }

    private static readonly HashSet<string> DirtyTrackedPropertyNames = new(StringComparer.Ordinal)
    {
        nameof(SelectedLanguageIndex),
        nameof(LaunchAtStartup),
        nameof(StartMinimizedToTray),
        nameof(ShowRecentClipsInTray),
        nameof(AutoCheckUpdatesOnStartup),
        nameof(AutoDeduplicateAndPromote),
        nameof(AutoPasteOnSelect),
        nameof(PasteAsPlainTextByDefault),
        nameof(PasteDelayMs),
        nameof(SelectedTrayLeftClickActionIndex),
        nameof(HotkeyPreset),
        nameof(SelectedHotkeyPresetIndex),
        nameof(QuickPasteHotkey),
        nameof(WorkbenchHotkey),
        nameof(PlainTextHotkey),
        nameof(PauseCaptureHotkey),
        nameof(InWindowQuickRange),
        nameof(InWindowPlainPaste),
        nameof(InWindowLightbox),
        nameof(InWindowMergePaste),
        nameof(InWindowPin),
        nameof(SingleDigitQuickPaste),
        nameof(AllowWinKeyModifier),
        nameof(LanSyncEnabled),
        nameof(LanSyncPort),
        nameof(LanDeviceName),
        nameof(LanSharedKey),
        nameof(LanAutoBroadcastEnabled),
        nameof(LanAutoWriteReceivedToClipboard),
        nameof(LanAutoSyncImages),
        nameof(LanMaxAutoSyncSizeMB),
        nameof(LanRequirePairedPeerWhitelist),
        nameof(LanHeartbeatEnabled),
        nameof(SelectedPreferredLanHost),
        nameof(ThemeMode),
        nameof(AccentColorHex),
        nameof(SyncWindowsAccentColor),
        nameof(WindowMaterialIndex),
        nameof(WindowOpacityPercent),
        nameof(UiFontFamily),
        nameof(CjkFallbackFontFamily),
        nameof(MonoFontFamily),
        nameof(ListFontSize),
        nameof(MonoFontSize),
        nameof(ListFontWeight),
        nameof(RowDensity),
        nameof(QuickPasteSummaryMaxLines),
        nameof(WindowPositionIndex),
        nameof(AutoHideQuickPasteAfterPaste),
        nameof(HoverBubblePreviewEnabled),
        nameof(MaxHistoryItems),
        nameof(AutoExpireDays),
        nameof(MaxClipSizeMB),
        nameof(SelectedLogLevelIndex),
        nameof(LogRetentionDays),
        nameof(AutoRevertDebugLogAfter30Min),
        nameof(EnableStructuredJsonLog),
        nameof(EnableLatexPreview),
        nameof(AutoDetectBareLatex),
        nameof(LatexDefaultFontSize),
        nameof(LatexExportDpiScale),
        nameof(LatexExportTransparentBackground),
        nameof(SelectedUrlPreviewFetchModeIndex),
        nameof(UrlPreviewSkipSensitiveUrls),
        nameof(UrlPreviewBlockPrivateNetworks),
        nameof(UrlPreviewLoadImages),
        nameof(UrlPreviewCacheTtlDays),
        nameof(UrlPreviewMaxCacheMB),
        nameof(OcrProvider),
        nameof(OcrRequestTimeoutSeconds),
        nameof(SelectedOcrMaxDimensionIndex),
        nameof(BaiduOcrApiKey),
        nameof(BaiduOcrSecretKey),
        nameof(SelectedBaiduEndpointModeIndex),
        nameof(SelectedBaiduLanguageIndex),
        nameof(BaiduOcrDetectDirection),
        nameof(TencentOcrSecretId),
        nameof(TencentOcrSecretKey),
        nameof(SelectedTencentEndpointModeIndex),
        nameof(SelectedTencentRegionIndex),
        nameof(SelectedTencentLanguageIndex),
        nameof(AliyunOcrAccessKeyId),
        nameof(AliyunOcrAccessKeySecret),
        nameof(SelectedAliyunEndpointModeIndex),
        nameof(SelectedAliyunEndpointIndex)
    };

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_suppressDirtyTracking || e.PropertyName is null || !DirtyTrackedPropertyNames.Contains(e.PropertyName))
        {
            return;
        }

        RecomputeDirtyState();
    }

    private void RecomputeDirtyState()
    {
        if (_suppressDirtyTracking)
        {
            return;
        }

        var dirty = !AppSettingsSanitizer.AreEquivalent(BuildSettingsDraft(), _savedSnapshot) ||
                    HasDatabasePathInputChanges;
        HasUnsavedChanges = dirty;
        if (!dirty && IsConfirmingDiscardChanges)
        {
            IsConfirmingDiscardChanges = false;
        }
    }

    public async Task RefreshDynamicMetricsAsync()
    {
        await RefreshStorageKpiMetricsAsync();

        var peers = await _lanSyncService.GetPeersAsync();
        LanPeers.Clear();
        foreach (var peer in peers)
        {
            LanPeers.Add(peer);
        }

        OnPropertyChanged(nameof(HasLanPeers));
        RefreshAvailableLanHosts();
        SyncLanRuntimeStatus();

        RecentLanTransferLogs.Clear();
        foreach (var log in _lanSyncService.GetRecentTransferLogs().Take(15))
        {
            RecentLanTransferLogs.Add(log);
        }

        OnPropertyChanged(nameof(HasRecentLanTransferLogs));
        RefreshLogStorageSummary();
        RefreshLoggingRuntimeBadges();
        RefreshStartupState();
        RefreshOcrMetrics();
        await RefreshFontCatalogAsync(forceRefresh: false);
        await RefreshRecentSourceAppsAsync();
        await RefreshAutoRulesAsync();
    }

    public bool SyncFromExternalSettingsIfClean(AppSettings externalSettings)
    {
        if (_disposed || IsSaving || HasUnsavedChanges)
        {
            return false;
        }

        if (AppSettingsSanitizer.AreEquivalent(externalSettings, _savedSnapshot))
        {
            return false;
        }

        LoadFromSettings(externalSettings, updateSavedSnapshot: true);
        return true;
    }

    public void RequestNavigateToTabAndAnchor(string tabKey, string? anchorKey = null)
    {
        SelectTab(string.IsNullOrWhiteSpace(tabKey) ? "general" : tabKey);
        if (!string.IsNullOrWhiteSpace(anchorKey))
        {
            ScrollToAnchorRequested?.Invoke(this, anchorKey);
        }
    }

    public void LoadFromSettings(AppSettings s, bool updateSavedSnapshot = false)
    {
        var sanitized = AppSettingsSanitizer.Sanitize(s);
        _draftBaseSettings = sanitized;
        _suppressLivePreview = true;
        _suppressDirtyTracking = true;
        try
        {
            SelectedLanguageIndex = Math.Clamp((int)sanitized.Language, 0, LanguageOptions.Count - 1);
            RefreshStartupState();
            LaunchAtStartup = StartupState switch
            {
                StartupRegistrationState.Unsupported => false,
                StartupRegistrationState.Enabled => true,
                StartupRegistrationState.Disabled => false,
                _ => sanitized.LaunchAtStartup
            };
            StartMinimizedToTray = sanitized.StartMinimizedToTray;
            ShowRecentClipsInTray = sanitized.ShowRecentClipsInTray;
            AutoCheckUpdatesOnStartup = sanitized.AutoCheckUpdatesOnStartup;
            AutoDeduplicateAndPromote = sanitized.AutoDeduplicateAndPromote;
            AutoPasteOnSelect = sanitized.AutoPasteOnSelect;
            PasteAsPlainTextByDefault = sanitized.PasteAsPlainTextByDefault;
            PasteDelayMs = sanitized.PasteDelayMs;
            SelectedTrayLeftClickActionIndex = Math.Clamp((int)sanitized.TrayLeftClickAction, 0, TrayLeftClickActionOptions.Count - 1);

            HotkeyPreset = sanitized.HotkeyPreset;
            SelectedHotkeyPresetIndex = sanitized.HotkeyPreset switch
            {
                "Ditto" => 1,
                "Custom" => 2,
                _ => 0
            };
            QuickPasteHotkey = HotkeyParser.FormatGesture(sanitized.HotkeyModifiers, sanitized.HotkeyKey);
            WorkbenchHotkey = HotkeyParser.FormatGesture(sanitized.WorkbenchHotkeyModifiers, sanitized.WorkbenchHotkeyKey);
            PlainTextHotkey = HotkeyParser.FormatGesture(sanitized.PlainTextPasteHotkeyModifiers, sanitized.PlainTextPasteHotkeyKey);
            PauseCaptureHotkey = HotkeyParser.FormatGesture(sanitized.PauseCaptureHotkeyModifiers, sanitized.PauseCaptureHotkeyKey);
            InWindowQuickRange = sanitized.InWindowQuickPasteRange;
            InWindowPlainPaste = FormatSpaced(sanitized.InWindowPlainPasteShortcut);
            InWindowLightbox = FormatSpaced(sanitized.InWindowLightboxShortcut);
            InWindowMergePaste = FormatSpaced(sanitized.InWindowMergePasteShortcut);
            InWindowPin = FormatSpaced(sanitized.InWindowPinShortcut);
            SingleDigitQuickPaste = sanitized.SingleDigitQuickPaste;
            AllowWinKeyModifier = sanitized.AllowWinKeyModifier;
            NotifyHotkeyStringsChanged();

            IgnoredApps.Clear();
            foreach (var app in sanitized.IgnoredApps)
            {
                IgnoredApps.Add(app);
            }

            OnPropertyChanged(nameof(HasIgnoredApps));
            OnPropertyChanged(nameof(IgnoredAppsSummaryText));

            CustomPasteRules.Clear();
            foreach (var rule in sanitized.CustomPasteRules)
            {
                CustomPasteRules.Add(new AppPasteRuleViewModel(rule));
            }

            OnPropertyChanged(nameof(HasCustomPasteRules));
            OnPropertyChanged(nameof(CustomPasteRulesSummaryText));

            SelectedUrlPreviewFetchModeIndex = Math.Clamp((int)sanitized.UrlPreviewFetchMode, 0, UrlPreviewFetchModeOptions.Count - 1);
            UrlPreviewSkipSensitiveUrls = sanitized.UrlPreviewSkipSensitiveUrls;
            UrlPreviewBlockPrivateNetworks = sanitized.UrlPreviewBlockPrivateNetworks;
            UrlPreviewLoadImages = sanitized.UrlPreviewLoadImages;
            UrlPreviewIgnoredDomains.Clear();
            foreach (var domain in sanitized.UrlPreviewIgnoredDomains)
            {
                UrlPreviewIgnoredDomains.Add(domain);
            }

            OnPropertyChanged(nameof(HasUrlPreviewIgnoredDomains));
            OnPropertyChanged(nameof(UrlPreviewIgnoredDomainsSummaryText));

            LanSyncEnabled = sanitized.LanSyncEnabled;
            LanSyncPort = sanitized.LanSyncPort;
            LanDeviceName = string.IsNullOrWhiteSpace(sanitized.LanDeviceName) ? Environment.MachineName : sanitized.LanDeviceName;
            LanSharedKey = string.IsNullOrWhiteSpace(sanitized.LanSyncSharedKey)
                ? LanCryptoHelper.GenerateRandomSharedKey()
                : sanitized.LanSyncSharedKey;
            LanKeyFingerprint = _lanSyncService.ComputeKeyFingerprint(LanSharedKey);
            LanAutoBroadcastEnabled = sanitized.LanAutoBroadcastEnabled;
            LanAutoWriteReceivedToClipboard = sanitized.LanAutoWriteReceivedToClipboard;
            LanAutoSyncImages = sanitized.LanAutoSyncImages;
            LanMaxAutoSyncSizeMB = sanitized.LanMaxAutoSyncSizeMB;
            LanRequirePairedPeerWhitelist = sanitized.LanRequirePairedPeerWhitelist;
            LanHeartbeatEnabled = sanitized.LanHeartbeatEnabled;
            RefreshAvailableLanHosts();
            SelectedPreferredLanHost = string.IsNullOrWhiteSpace(sanitized.LanPreferredBindHost)
                ? AutoDetectLanHostOption
                : sanitized.LanPreferredBindHost;
            if (!AvailableLanHosts.Contains(SelectedPreferredLanHost))
            {
                AvailableLanHosts.Add(SelectedPreferredLanHost);
            }

            ThemeMode = sanitized.ThemeMode;
            AccentColorHex = sanitized.AccentColorHex;
            SyncWindowsAccentColor = sanitized.SyncWindowsAccentColor;
            WindowMaterialIndex = Math.Clamp((int)sanitized.WindowMaterial, 0, MaterialOptions.Count - 1);
            WindowOpacityPercent = sanitized.WindowOpacityPercent;
            if (!string.IsNullOrWhiteSpace(sanitized.UiFontFamily) &&
                !UiFontOptions.Contains(sanitized.UiFontFamily))
            {
                UiFontOptions.Add(sanitized.UiFontFamily);
            }
            if (!string.IsNullOrWhiteSpace(sanitized.MonoFontFamily) &&
                !MonoFontOptions.Contains(sanitized.MonoFontFamily))
            {
                MonoFontOptions.Add(sanitized.MonoFontFamily);
            }
            UiFontFamily = sanitized.UiFontFamily;
            CjkFallbackFontFamily = sanitized.CjkFallbackFontFamily;
            MonoFontFamily = sanitized.MonoFontFamily;
            ListFontSize = sanitized.ListFontSize;
            MonoFontSize = sanitized.MonoFontSize;
            ListFontWeight = sanitized.ListFontWeight;
            RowDensity = sanitized.RowDensity;
            QuickPasteSummaryMaxLines = sanitized.QuickPasteSummaryMaxLines;
            RebuildFilteredFontLists();
            NotifyTypographyPreviewChanged();
            WindowPositionIndex = Math.Clamp((int)sanitized.WindowPositionMode, 0, SpawnPositionOptions.Count - 1);
            AutoHideQuickPasteAfterPaste = sanitized.AutoHideQuickPasteAfterPaste;
            HoverBubblePreviewEnabled = sanitized.HoverBubblePreviewEnabled;

            EnableLatexPreview = sanitized.EnableLatexPreview;
            AutoDetectBareLatex = sanitized.AutoDetectBareLatex;
            LatexDefaultFontSize = sanitized.LatexDefaultFontSize;
            LatexExportDpiScale = sanitized.LatexExportDpiScale;
            LatexExportTransparentBackground = sanitized.LatexExportTransparentBackground;

            MaxHistoryItems = sanitized.MaxHistoryItems;
            AutoExpireDays = sanitized.AutoExpireDays;
            MaxClipSizeMB = sanitized.MaxClipSizeMB;
            UrlPreviewCacheTtlDays = sanitized.UrlPreviewCacheTtlDays;
            UrlPreviewMaxCacheMB = sanitized.UrlPreviewMaxCacheMB;
            if (updateSavedSnapshot)
            {
                InitializeDatabasePathState();
            }

            SelectedLogLevelIndex = Math.Clamp((int)sanitized.LogLevel, 0, LogLevelOptions.Count - 1);
            LogRetentionDays = sanitized.LogRetentionDays;
            AutoRevertDebugLogAfter30Min = sanitized.AutoRevertDebugLogAfter30Min;
            EnableStructuredJsonLog = sanitized.EnableStructuredJsonLog;
            RefreshLogStorageSummary();
            RefreshLoggingRuntimeBadges();
            LoadOcrSettings(sanitized);

            UpdateHotkeySummary();
        }
        finally
        {
            _suppressLivePreview = false;
            _suppressDirtyTracking = false;
        }

        if (updateSavedSnapshot)
        {
            _savedSnapshot = BuildSettingsDraft();
            HasUnsavedChanges = false;
            IsConfirmingDiscardChanges = false;
        }
        else
        {
            RecomputeDirtyState();
        }

        OnPropertyChanged(nameof(IsQuotaTightenedWarningVisible));
    }

    [RelayCommand]
    private void SelectTab(string tabKey)
    {
        ActiveTab = tabKey;
        RecordingActionKey = null;
        ConfirmingClearUnpinned = false;
        IsConfirmingOverwriteMigrateDb = false;
        _pendingOverwriteMigrateTarget = null;
        ConfirmingRemoveLanPeer = null;
        IsConfirmingRegenerateSharedKey = false;
        if (StatusSeverity is SettingsStatusSeverity.Info or SettingsStatusSeverity.Success)
        {
            SetStatus(string.Empty, SettingsStatusSeverity.Info);
        }
    }

    public void SelectTabByIndex(int zeroBasedIndex)
    {
        if (zeroBasedIndex >= 0 && zeroBasedIndex < OrderedTabKeys.Length)
        {
            SelectTab(OrderedTabKeys[zeroBasedIndex]);
        }
    }

    public void SelectRelativeTab(int delta)
    {
        var currentIndex = Array.IndexOf(OrderedTabKeys, ActiveTab);
        if (currentIndex < 0) currentIndex = 0;
        var nextIndex = (currentIndex + delta + OrderedTabKeys.Length) % OrderedTabKeys.Length;
        SelectTab(OrderedTabKeys[nextIndex]);
    }

    public bool TryDismissTopTransientOverlay()
    {
        if (IsSearchingSettings)
        {
            ClearSettingsSearch();
            return true;
        }

        if (IsAutoRuleEditorOpen)
        {
            CancelAutoRuleEditor();
            return true;
        }

        var confirmingRule = AutoRules.FirstOrDefault(r => r.IsConfirmingDelete);
        if (confirmingRule is not null)
        {
            confirmingRule.IsConfirmingDelete = false;
            return true;
        }

        if (HasConfirmingRemoveLanPeer)
        {
            CancelRemoveLanPeer();
            return true;
        }

        if (IsConfirmingRegenerateSharedKey)
        {
            CancelRegenerateSharedKey();
            return true;
        }

        if (IsConfirmingResetAllDefaults)
        {
            CancelResetAllDefaults();
            return true;
        }

        if (ConfirmingClearUnpinned)
        {
            CancelClearUnpinned();
            return true;
        }

        if (IsConfirmingOverwriteMigrateDb)
        {
            CancelOverwriteMigrateDb();
            return true;
        }

        if (IsConfirmingDiscardChanges)
        {
            ContinueEditing();
            return true;
        }

        return false;
    }

    // --- Reset All Settings to Defaults ---
    [RelayCommand]
    private void BeginResetAllDefaults()
    {
        IsConfirmingResetAllDefaults = true;
        SetStatus(Loc.T(LKeys.Settings_Status_ConfirmResetAll), SettingsStatusSeverity.Warning);
    }

    [RelayCommand]
    private void CancelResetAllDefaults()
    {
        IsConfirmingResetAllDefaults = false;
        if (StatusSeverity == SettingsStatusSeverity.Warning)
        {
            SetStatus(string.Empty, SettingsStatusSeverity.Info);
        }
    }

    [RelayCommand]
    private void ConfirmResetAllDefaults()
    {
        IsConfirmingResetAllDefaults = false;
        var cur = _historyService.CurrentSettings;
        var reset = new AppSettings
        {
            LanSyncSharedKey = cur.LanSyncSharedKey,
            LanDeviceId = cur.LanDeviceId,
            HasCompletedOnboarding = cur.HasCompletedOnboarding,
            BaiduOcrApiKey = cur.BaiduOcrApiKey,
            BaiduOcrSecretKey = cur.BaiduOcrSecretKey,
            TencentOcrSecretId = cur.TencentOcrSecretId,
            TencentOcrSecretKey = cur.TencentOcrSecretKey,
            AliyunOcrAccessKeyId = cur.AliyunOcrAccessKeyId,
            AliyunOcrAccessKeySecret = cur.AliyunOcrAccessKeySecret
        };
        LoadFromSettings(reset, updateSavedSnapshot: false);
        PreviewAppearanceLive();
        SetStatus(Loc.T(LKeys.Settings_Status_ResetAllAppliedToDraft), SettingsStatusSeverity.Success);
    }

    // --- Config JSON Export / Import ---
    public async Task ExportConfigJsonAsync(string filePath)
    {
        await _dataTransferService.ExportSettingsJsonAsync(BuildSettingsDraft(), filePath);
        SetStatus(Loc.T(LKeys.Settings_Status_ConfigExported), SettingsStatusSeverity.Success);
    }

    public async Task ImportConfigJsonAsync(string filePath)
    {
        ImportedSettingsPackage? package;
        try
        {
            package = await _dataTransferService.ImportSettingsPackageJsonAsync(filePath);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
        {
            SetStatus(Loc.F(LKeys.Settings_Status_ConfigImportFailed, ex.Message), SettingsStatusSeverity.Error);
            return;
        }

        if (package?.Settings is null)
        {
            SetStatus(Loc.T(LKeys.Settings_Status_ConfigParseEmpty), SettingsStatusSeverity.Error);
            return;
        }

        var loaded = package.Settings;

        // Preserve local machine-specific fields when the exported config intentionally stripped them
        var cur = _historyService.CurrentSettings;
        var merged = loaded with
        {
            LanSyncSharedKey = string.IsNullOrWhiteSpace(loaded.LanSyncSharedKey) && !string.IsNullOrWhiteSpace(LanSharedKey)
                ? LanSharedKey
                : loaded.LanSyncSharedKey,
            BaiduOcrApiKey = string.IsNullOrWhiteSpace(loaded.BaiduOcrApiKey) && !string.IsNullOrWhiteSpace(BaiduOcrApiKey)
                ? BaiduOcrApiKey
                : loaded.BaiduOcrApiKey,
            BaiduOcrSecretKey = string.IsNullOrWhiteSpace(loaded.BaiduOcrSecretKey) && !string.IsNullOrWhiteSpace(BaiduOcrSecretKey)
                ? BaiduOcrSecretKey
                : loaded.BaiduOcrSecretKey,
            TencentOcrSecretId = string.IsNullOrWhiteSpace(loaded.TencentOcrSecretId) && !string.IsNullOrWhiteSpace(TencentOcrSecretId)
                ? TencentOcrSecretId
                : loaded.TencentOcrSecretId,
            TencentOcrSecretKey = string.IsNullOrWhiteSpace(loaded.TencentOcrSecretKey) && !string.IsNullOrWhiteSpace(TencentOcrSecretKey)
                ? TencentOcrSecretKey
                : loaded.TencentOcrSecretKey,
            AliyunOcrAccessKeyId = string.IsNullOrWhiteSpace(loaded.AliyunOcrAccessKeyId) && !string.IsNullOrWhiteSpace(AliyunOcrAccessKeyId)
                ? AliyunOcrAccessKeyId
                : loaded.AliyunOcrAccessKeyId,
            AliyunOcrAccessKeySecret = string.IsNullOrWhiteSpace(loaded.AliyunOcrAccessKeySecret) && !string.IsNullOrWhiteSpace(AliyunOcrAccessKeySecret)
                ? AliyunOcrAccessKeySecret
                : loaded.AliyunOcrAccessKeySecret,
            LanDeviceId = string.IsNullOrWhiteSpace(loaded.LanDeviceId) ? cur.LanDeviceId : loaded.LanDeviceId,
            LanPreferredBindHost = string.IsNullOrWhiteSpace(loaded.LanPreferredBindHost) ? cur.LanPreferredBindHost : loaded.LanPreferredBindHost,
            SavedQuickPasteX = loaded.SavedQuickPasteX ?? cur.SavedQuickPasteX,
            SavedQuickPasteY = loaded.SavedQuickPasteY ?? cur.SavedQuickPasteY,
            SavedQuickPasteWidth = loaded.SavedQuickPasteWidth ?? cur.SavedQuickPasteWidth,
            SavedQuickPasteHeight = loaded.SavedQuickPasteHeight ?? cur.SavedQuickPasteHeight,
            SavedWorkbenchX = loaded.SavedWorkbenchX ?? cur.SavedWorkbenchX,
            SavedWorkbenchY = loaded.SavedWorkbenchY ?? cur.SavedWorkbenchY,
            SavedWorkbenchWidth = loaded.SavedWorkbenchWidth ?? cur.SavedWorkbenchWidth,
            SavedWorkbenchHeight = loaded.SavedWorkbenchHeight ?? cur.SavedWorkbenchHeight
        };

        LoadFromSettings(merged, updateSavedSnapshot: false);
        PreviewAppearanceLive();

        _pendingImportedAutoRules = package.AutoRules;
        PendingImportedAutoRulesCount = package.AutoRules.Count;

        var rulesHint = package.AutoRules.Count > 0
            ? Loc.F(LKeys.Settings_Status_ConfigImportedRulesHint, package.AutoRules.Count)
            : string.Empty;
        SetStatus(Loc.F(LKeys.Settings_Status_ConfigImportedSuccess, rulesHint), SettingsStatusSeverity.Success);
    }

    private AppSettings BuildSettingsDraft()
    {
        var baseSettings = _draftBaseSettings;
        var (qpMod, qpKey) = ParseOrClear(QuickPasteHotkey);
        var (wbMod, wbKey) = ParseOrClear(WorkbenchHotkey);
        var (ptMod, ptKey) = ParseOrClear(PlainTextHotkey);
        var (psMod, psKey) = ParseOrClear(PauseCaptureHotkey);

        var draft = baseSettings with
        {
            Language = (AppLanguage)Math.Clamp(SelectedLanguageIndex, 0, LanguageOptions.Count - 1),
            LaunchAtStartup = LaunchAtStartup,
            StartMinimizedToTray = StartMinimizedToTray,
            ShowRecentClipsInTray = ShowRecentClipsInTray,
            AutoCheckUpdatesOnStartup = AutoCheckUpdatesOnStartup,
            AutoDeduplicateAndPromote = AutoDeduplicateAndPromote,
            AutoPasteOnSelect = AutoPasteOnSelect,
            PasteAsPlainTextByDefault = PasteAsPlainTextByDefault,
            PasteDelayMs = Math.Clamp(PasteDelayMs, 0, 1000),
            TrayLeftClickAction = (TrayLeftClickAction)Math.Clamp(SelectedTrayLeftClickActionIndex, 0, TrayLeftClickActionOptions.Count - 1),
            HotkeyPreset = string.IsNullOrWhiteSpace(HotkeyPreset) ? "NetClip" : HotkeyPreset,
            HotkeyModifiers = qpMod,
            HotkeyKey = qpKey,
            WorkbenchHotkeyModifiers = wbMod,
            WorkbenchHotkeyKey = wbKey,
            PlainTextPasteHotkeyModifiers = ptMod,
            PlainTextPasteHotkeyKey = ptKey,
            PauseCaptureHotkeyModifiers = psMod,
            PauseCaptureHotkeyKey = psKey,
            SingleDigitQuickPaste = SingleDigitQuickPaste,
            AllowWinKeyModifier = AllowWinKeyModifier,
            InWindowQuickPasteRange = InWindowQuickRange ?? string.Empty,
            InWindowPlainPasteShortcut = InWindowPlainPaste ?? string.Empty,
            InWindowLightboxShortcut = InWindowLightbox ?? string.Empty,
            InWindowMergePasteShortcut = InWindowMergePaste ?? string.Empty,
            InWindowPinShortcut = InWindowPin ?? string.Empty,
            IgnoredApps = IgnoredApps.ToArray(),
            CustomPasteRules = CustomPasteRules.Select(r => r.Model).ToArray(),
            LanSyncEnabled = LanSyncEnabled,
            LanSyncPort = Math.Clamp(LanSyncPort, 1024, 65534),
            LanDeviceName = string.IsNullOrWhiteSpace(LanDeviceName) ? Environment.MachineName : LanDeviceName.Trim(),
            LanSyncSharedKey = (LanSharedKey ?? string.Empty).Trim(),
            LanPreferredBindHost = string.IsNullOrWhiteSpace(SelectedPreferredLanHost) ||
                                   string.Equals(SelectedPreferredLanHost, AutoDetectLanHostOption, StringComparison.Ordinal)
                ? string.Empty
                : SelectedPreferredLanHost.Trim(),
            LanAutoBroadcastEnabled = LanAutoBroadcastEnabled,
            LanAutoWriteReceivedToClipboard = LanAutoWriteReceivedToClipboard,
            LanAutoSyncImages = LanAutoSyncImages,
            LanMaxAutoSyncSizeMB = Math.Clamp(LanMaxAutoSyncSizeMB, 1, 64),
            LanRequirePairedPeerWhitelist = LanRequirePairedPeerWhitelist,
            LanHeartbeatEnabled = LanHeartbeatEnabled,
            ThemeMode = ThemeMode,
            AccentColorHex = AccentColorHex ?? AppSettings.DefaultAccentColorHex,
            SyncWindowsAccentColor = SyncWindowsAccentColor,
            WindowMaterial = (WindowBackdropMaterial)Math.Clamp(WindowMaterialIndex, 0, 2),
            WindowOpacityPercent = Math.Clamp(WindowOpacityPercent, 60, 100),
            UiFontFamily = UiFontFamily ?? string.Empty,
            CjkFallbackFontFamily = CjkFallbackFontFamily ?? string.Empty,
            MonoFontFamily = MonoFontFamily ?? string.Empty,
            ListFontSize = Math.Clamp(ListFontSize, AppSettings.MinListFontSize, AppSettings.MaxListFontSize),
            MonoFontSize = Math.Clamp(MonoFontSize, AppSettings.MinMonoFontSize, AppSettings.MaxMonoFontSize),
            ListFontWeight = ListFontWeight,
            RowDensity = RowDensity,
            QuickPasteSummaryMaxLines = Math.Clamp(
                QuickPasteSummaryMaxLines,
                AppSettings.MinQuickPasteSummaryMaxLines,
                AppSettings.MaxQuickPasteSummaryMaxLines),
            WindowPositionMode = (WindowPositionMode)Math.Clamp(WindowPositionIndex, 0, 3),
            AutoHideQuickPasteAfterPaste = AutoHideQuickPasteAfterPaste,
            HoverBubblePreviewEnabled = HoverBubblePreviewEnabled,
            MaxHistoryItems = Math.Clamp(MaxHistoryItems, AppSettings.MinMaxHistoryItems, AppSettings.MaxAllowedHistoryItems),
            AutoExpireDays = Math.Clamp(AutoExpireDays, 0, 3650),
            MaxClipSizeMB = Math.Clamp(MaxClipSizeMB, AppSettings.MinMaxClipSizeMB, AppSettings.MaxAllowedClipSizeMB),
            LogLevel = (AppLogLevelOption)Math.Clamp(SelectedLogLevelIndex, 0, LogLevelOptions.Count - 1),
            LogRetentionDays = Math.Clamp(LogRetentionDays, 1, 365),
            AutoRevertDebugLogAfter30Min = AutoRevertDebugLogAfter30Min,
            EnableStructuredJsonLog = EnableStructuredJsonLog,
            EnableLatexPreview = EnableLatexPreview,
            AutoDetectBareLatex = AutoDetectBareLatex,
            LatexDefaultFontSize = Math.Clamp(LatexDefaultFontSize, 12, 36),
            LatexExportDpiScale = Math.Clamp(LatexExportDpiScale, 1, 4),
            LatexExportTransparentBackground = LatexExportTransparentBackground,
            UrlPreviewFetchMode = (UrlPreviewFetchMode)Math.Clamp(SelectedUrlPreviewFetchModeIndex, 0, UrlPreviewFetchModeOptions.Count - 1),
            UrlPreviewLoadImages = UrlPreviewLoadImages,
            UrlPreviewSkipSensitiveUrls = UrlPreviewSkipSensitiveUrls,
            UrlPreviewBlockPrivateNetworks = UrlPreviewBlockPrivateNetworks,
            UrlPreviewCacheTtlDays = Math.Clamp(UrlPreviewCacheTtlDays, 1, 90),
            UrlPreviewMaxCacheMB = Math.Clamp(UrlPreviewMaxCacheMB, 10, 500),
            UrlPreviewIgnoredDomains = UrlPreviewIgnoredDomains.ToArray()
        };

        draft = ApplyOcrFieldsToDraft(draft);
        return AppSettingsSanitizer.Sanitize(draft);
    }

    [RelayCommand]
    private Task ApplyOnlyAsync() => SaveSettingsCoreAsync(closeAfterSave: false);

    [RelayCommand]
    private Task SaveAndApplyAsync() => SaveSettingsCoreAsync(closeAfterSave: true);

    private async Task SaveSettingsCoreAsync(bool closeAfterSave)
    {
        if (IsSaving)
        {
            return;
        }

        IsSaving = true;
        IsConfirmingDiscardChanges = false;
        try
        {
            var updated = BuildSettingsDraft();

            if (!SyncWindowsAccentColor && IsAccentHexInvalid)
            {
                ActiveTab = "appearance";
                SetStatus(Loc.T(LKeys.Settings_Status_InvalidAccentOnSave), SettingsStatusSeverity.Error);
                return;
            }

            if (updated.LanSyncEnabled && updated.LanSyncSharedKey.Trim().Length < LanCryptoHelper.MinSharedKeyLength)
            {
                ActiveTab = "lan";
                SetStatus(
                    Loc.F(LKeys.Settings_Status_InvalidLanKeyOnSave, LanCryptoHelper.MinSharedKeyLength, updated.LanSyncSharedKey.Trim().Length),
                    SettingsStatusSeverity.Error);
                return;
            }

            if (!TryValidateDuplicateHotkeys(updated, out var duplicateHotkeyError))
            {
                ActiveTab = "hotkeys";
                SetStatus(duplicateHotkeyError, SettingsStatusSeverity.Error);
                return;
            }

            if (HasDatabasePathInputChanges && IsDatabasePathInvalid)
            {
                ActiveTab = "storage";
                SetStatus(Loc.F(LKeys.Settings_Status_InvalidDbPathOnSave, DatabasePathValidationError), SettingsStatusSeverity.Error);
                return;
            }

            if (updated.OcrProvider != OcrProviderKind.WindowsOffline &&
                !OcrProviderMetadata.HasCompleteCredentials(updated, updated.OcrProvider))
            {
                ActiveTab = "ocr";
                SetStatus(Loc.F(LKeys.Settings_Status_InvalidOcrOnSave, OcrCredentialsValidationError), SettingsStatusSeverity.Error);
                return;
            }

            CustomDatabasePathUpdateResult? customDbPathResult = null;
            if (HasDatabasePathInputChanges)
            {
                customDbPathResult = await CommitCustomDatabasePathCoreAsync(DatabaseFilePath, emitStatusBanner: false);
                if (!customDbPathResult.Succeeded)
                {
                    ActiveTab = "storage";
                    SetStatus(Loc.F(LKeys.Settings_Status_InvalidDbPathOnSave, customDbPathResult.Message), SettingsStatusSeverity.Error);
                    return;
                }
            }

            var prevSnapshot = _savedSnapshot;
            var prevPrimaryConflict = _primaryHotkeyConflict;
            var prevWorkbenchConflict = _workbenchHotkeyConflict;
            var prevPlainTextConflict = _plainTextHotkeyConflict;
            var prevPauseConflict = _pauseCaptureHotkeyConflict;

            var primaryHotkeyChanged = updated.HotkeyModifiers != prevSnapshot.HotkeyModifiers ||
                                       !string.Equals(updated.HotkeyKey, prevSnapshot.HotkeyKey, StringComparison.OrdinalIgnoreCase);
            var workbenchHotkeyChanged = updated.WorkbenchHotkeyModifiers != prevSnapshot.WorkbenchHotkeyModifiers ||
                                         !string.Equals(updated.WorkbenchHotkeyKey, prevSnapshot.WorkbenchHotkeyKey, StringComparison.OrdinalIgnoreCase);
            var plainTextHotkeyChanged = updated.PlainTextPasteHotkeyModifiers != prevSnapshot.PlainTextPasteHotkeyModifiers ||
                                         !string.Equals(updated.PlainTextPasteHotkeyKey, prevSnapshot.PlainTextPasteHotkeyKey, StringComparison.OrdinalIgnoreCase);
            var pauseHotkeyChanged = updated.PauseCaptureHotkeyModifiers != prevSnapshot.PauseCaptureHotkeyModifiers ||
                                     !string.Equals(updated.PauseCaptureHotkeyKey, prevSnapshot.PauseCaptureHotkeyKey, StringComparison.OrdinalIgnoreCase);

            var urlPrivacyChanged = updated.UrlPreviewFetchMode != prevSnapshot.UrlPreviewFetchMode ||
                                    updated.UrlPreviewSkipSensitiveUrls != prevSnapshot.UrlPreviewSkipSensitiveUrls ||
                                    updated.UrlPreviewBlockPrivateNetworks != prevSnapshot.UrlPreviewBlockPrivateNetworks ||
                                    updated.UrlPreviewLoadImages != prevSnapshot.UrlPreviewLoadImages ||
                                    !updated.UrlPreviewIgnoredDomains.SequenceEqual(prevSnapshot.UrlPreviewIgnoredDomains, StringComparer.OrdinalIgnoreCase);

            var needsStartupUpdate = IsStartupToggleEnabled &&
                (updated.LaunchAtStartup != _savedSnapshot.LaunchAtStartup ||
                 (updated.LaunchAtStartup && updated.StartMinimizedToTray != _savedSnapshot.StartMinimizedToTray) ||
                 (updated.LaunchAtStartup && StartupState != StartupRegistrationState.Enabled));

            if (needsStartupUpdate)
            {
                var startupOk = _startupService.SetLaunchAtStartup(updated.LaunchAtStartup, updated.StartMinimizedToTray);
                RefreshStartupState();
                if (!startupOk)
                {
                    var actualEnabled = StartupState is StartupRegistrationState.Enabled or StartupRegistrationState.PathMismatch;
                    LaunchAtStartup = actualEnabled;
                    SetStatus(
                        Loc.T(LKeys.Settings_Status_StartupRegistryFailed),
                        SettingsStatusSeverity.Error);
                    return;
                }
            }

            await _historyService.UpdateSettingsAsync(updated);
            Loc.ApplyLanguage(updated.Language);
            if (urlPrivacyChanged)
            {
                _urlPreviewService.InvalidateMemoryCache();
            }

            _loggingControl.ApplySettings(
                updated.LogLevel,
                updated.AutoRevertDebugLogAfter30Min,
                updated.EnableStructuredJsonLog);
            _loggingControl.PruneExpiredLogs(updated.LogRetentionDays);
            RefreshLogStorageSummary();
            RefreshLoggingRuntimeBadges();

            _draftBaseSettings = _historyService.CurrentSettings;
            _savedSnapshot = BuildSettingsDraft();
            HasUnsavedChanges = false;
            OnPropertyChanged(nameof(IsQuotaTightenedWarningVisible));

            if (!closeAfterSave)
            {
                await RefreshStorageKpiMetricsAsync();
            }

            GlobalHotkeySyncSnapshot? hotkeySync = null;
            if (_syncGlobalHotkeysAsync is not null)
            {
                hotkeySync = await _syncGlobalHotkeysAsync();
            }
            else if (_hotkeyService is not null && _hotkeyService is not NoOpGlobalHotkeyService)
            {
                hotkeySync = SyncGlobalHotkeysDirectly(updated);
            }

            if (hotkeySync is not null)
            {
                UpdateHotkeyConflictState(
                    hotkeySync.PrimaryConflict,
                    hotkeySync.WorkbenchConflict,
                    hotkeySync.PlainTextConflict,
                    hotkeySync.PauseCaptureConflict);
            }

            if (updated.LanSyncEnabled)
            {
                await _lanSyncService.StartAsync(updated.LanSyncPort, updated.LanSyncSharedKey, updated.LanDeviceName);
                SyncLanRuntimeStatus();
                if (!_lanSyncService.IsRunning)
                {
                    var bindMsg = _lanSyncService.LastError?.ErrorMessage ?? Loc.F(LKeys.Settings_Status_LanBindFallback, updated.LanSyncPort);
                    SetStatus(bindMsg, SettingsStatusSeverity.Error);
                    StatusFeedback?.Invoke(this, Loc.F(LKeys.Settings_Status_SavedButLanFailed, bindMsg));
                    SettingsApplied?.Invoke(this, updated);
                    return;
                }
            }
            else
            {
                await _lanSyncService.StopAsync();
                SyncLanRuntimeStatus();
            }

            SettingsApplied?.Invoke(this, updated);

            if (hotkeySync is not null)
            {
                var newlyConflictedLabels = new List<string>();
                if (hotkeySync.PrimaryConflict && (primaryHotkeyChanged || !prevPrimaryConflict))
                    newlyConflictedLabels.Add(Loc.F(LKeys.Settings_Status_ConflictLabelQuickPaste, QuickPasteHotkeySpaced));
                if (hotkeySync.WorkbenchConflict && (workbenchHotkeyChanged || !prevWorkbenchConflict))
                    newlyConflictedLabels.Add(Loc.F(LKeys.Settings_Status_ConflictLabelWorkbench, WorkbenchHotkeySpaced));
                if (hotkeySync.PlainTextConflict && (plainTextHotkeyChanged || !prevPlainTextConflict))
                    newlyConflictedLabels.Add(Loc.F(LKeys.Settings_Status_ConflictLabelPlainText, PlainTextHotkeySpaced));
                if (hotkeySync.PauseCaptureConflict && (pauseHotkeyChanged || !prevPauseConflict))
                    newlyConflictedLabels.Add(Loc.F(LKeys.Settings_Status_ConflictLabelPause, PauseCaptureHotkeySpaced));

                if (newlyConflictedLabels.Count > 0)
                {
                    ActiveTab = "hotkeys";
                    var conflictMsg = Loc.F(
                        LKeys.Settings_Status_SavedWithHotkeyConflict,
                        string.Join(Loc.T(LKeys.Settings_Status_ConflictSeparator), newlyConflictedLabels));
                    SetStatus(conflictMsg, SettingsStatusSeverity.Warning);
                    StatusFeedback?.Invoke(this, conflictMsg);
                    return;
                }
            }

            var okMsg = closeAfterSave
                ? Loc.T(LKeys.Settings_Status_SavedAndApplied)
                : Loc.T(LKeys.Settings_Status_Applied);
            if (customDbPathResult is { Succeeded: true, RequiresRestart: true })
            {
                okMsg += Loc.T(LKeys.Settings_Status_DbPathRestartSuffix);
            }

            SetStatus(okMsg, SettingsStatusSeverity.Success);
            StatusFeedback?.Invoke(this, okMsg);

            if (closeAfterSave)
            {
                RequestClose?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<SettingsViewModel>().ViewModelOperationFailed(ex, nameof(SettingsViewModel), "SaveSettingsCoreAsync");
            SetStatus(Loc.F(LKeys.Settings_Status_SaveFailed, ex.Message), SettingsStatusSeverity.Error);
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        if (HasUnsavedChanges && !IsConfirmingDiscardChanges)
        {
            IsConfirmingDiscardChanges = true;
            SetStatus(Loc.T(LKeys.Settings_Status_ConfirmDiscardChanges), SettingsStatusSeverity.Warning);
            return;
        }

        ConfirmDiscardAndClose();
    }

    [RelayCommand]
    private void ContinueEditing()
    {
        IsConfirmingDiscardChanges = false;
        if (StatusSeverity == SettingsStatusSeverity.Warning)
        {
            SetStatus(string.Empty, SettingsStatusSeverity.Info);
        }
    }

    [RelayCommand]
    private void ConfirmDiscardAndClose()
    {
        IsConfirmingDiscardChanges = false;
        RevertLivePreviewIfUnsaved();
        RequestClose?.Invoke(this, EventArgs.Empty);
    }
}
