using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Logging;
using NetClip.Infrastructure.Sync;

namespace NetClip.App.ViewModels;

/// <summary>
/// Dedicated ViewModel for SettingsWindow covering all 6 left-navigation tabs:
/// 03 General & Rules, 20 Hotkeys, Filters & Privacy, LAN Sync & Encryption, 05 Appearance, 06 Storage & Maintenance.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly IClipboardHistoryService _historyService;
    private readonly ILanSyncService _lanSyncService;
    private readonly IDataTransferService _dataTransferService;
    private readonly IStartupRegistrationService _startupService;
    private readonly IGlobalHotkeyService? _hotkeyService;
    private readonly ILoggingControlService _loggingControl;
    private readonly ResolvedStoragePaths _storagePaths;
    private readonly int _activeHotkeyConflictCount;

    public event EventHandler? RequestClose;
    public event EventHandler? RequestOpenLanPairing;
    public event EventHandler<LanPeer>? RequestEditLanPeer;
    public event EventHandler<AppSettings>? SettingsApplied;
    public event EventHandler<string>? StatusFeedback;

    // Navigation (6 tabs matching Screen 03/05/06/20)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTabGeneral))]
    [NotifyPropertyChangedFor(nameof(IsTabHotkeys))]
    [NotifyPropertyChangedFor(nameof(IsTabPrivacy))]
    [NotifyPropertyChangedFor(nameof(IsTabLanSync))]
    [NotifyPropertyChangedFor(nameof(IsTabAppearance))]
    [NotifyPropertyChangedFor(nameof(IsTabStorage))]
    [NotifyPropertyChangedFor(nameof(WindowHeaderTitle))]
    private string _activeTab = "general";

    public bool IsTabGeneral => ActiveTab == "general";
    public bool IsTabHotkeys => ActiveTab == "hotkeys";
    public bool IsTabPrivacy => ActiveTab == "privacy";
    public bool IsTabLanSync => ActiveTab == "lan";
    public bool IsTabAppearance => ActiveTab == "appearance";
    public bool IsTabStorage => ActiveTab == "storage";

    public string WindowHeaderTitle => ActiveTab switch
    {
        "hotkeys" => "全局设置与规则中心 (快捷键与热键映射)",
        _ => "全局设置与规则中心 (Ditto 完整配置)"
    };

    // --- Tab 1: General & Rules (Screen 03) ---
    [ObservableProperty] private bool _launchAtStartup;
    [ObservableProperty] private bool _startMinimizedToTray;
    [ObservableProperty] private bool _showRecentClipsInTray = true;
    [ObservableProperty] private bool _autoDeduplicateAndPromote = true;
    [ObservableProperty] private bool _autoPasteOnSelect = true;
    [ObservableProperty] private bool _pasteAsPlainTextByDefault;
    [ObservableProperty] private int _pasteDelayMs = 70;
    [ObservableProperty] private int _selectedTrayLeftClickActionIndex;

    public IReadOnlyList<string> TrayLeftClickActionOptions { get; } =
    [
        "打开托盘快捷状态面板",
        "打开快捷粘贴弹窗",
        "打开完整管理主窗口"
    ];

    // --- Tab 2: Hotkeys & Shortcuts (Screen 20/21) ---
    [ObservableProperty] private string _hotkeyPreset = "NetClip";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowQuickPasteHotkeyRow))]
    [NotifyPropertyChangedFor(nameof(ShowWorkbenchHotkeyRow))]
    [NotifyPropertyChangedFor(nameof(ShowPlainTextHotkeyRow))]
    [NotifyPropertyChangedFor(nameof(ShowPauseHotkeyRow))]
    private string _hotkeySearchText = string.Empty;

    public bool ShowQuickPasteHotkeyRow => MatchesHotkeyFilter("呼出快捷粘贴弹窗 quick paste", QuickPasteHotkey);
    public bool ShowWorkbenchHotkeyRow => MatchesHotkeyFilter("打开完整管理与预览主窗口 workbench", WorkbenchHotkey);
    public bool ShowPlainTextHotkeyRow => MatchesHotkeyFilter("纯文本粘贴最近一次剪辑 plain text", PlainTextHotkey);
    public bool ShowPauseHotkeyRow => MatchesHotkeyFilter("全局暂停 恢复剪贴板监听 pause", PauseCaptureHotkey);

    private bool MatchesHotkeyFilter(string label, string gesture)
    {
        if (string.IsNullOrWhiteSpace(HotkeySearchText)) return true;
        var q = HotkeySearchText.Trim();
        return label.Contains(q, StringComparison.OrdinalIgnoreCase) ||
               gesture.Contains(q, StringComparison.OrdinalIgnoreCase);
    }
    [ObservableProperty] private string _quickPasteHotkey = "Ctrl+~";
    [ObservableProperty] private string _workbenchHotkey = "Ctrl+Alt+V";
    [ObservableProperty] private string _plainTextHotkey = "Ctrl+Shift+V";
    [ObservableProperty] private string _pauseCaptureHotkey = "Ctrl+Shift+P";
    [ObservableProperty] private string _inWindowQuickRange = "Ctrl + 1 .. 9";
    [ObservableProperty] private string _inWindowPlainPaste = "Shift+Enter";
    [ObservableProperty] private string _inWindowLightbox = "Space";
    [ObservableProperty] private string _inWindowMergePaste = "Ctrl+M";
    [ObservableProperty] private string _inWindowPin = "Ctrl+P";
    [ObservableProperty] private bool _singleDigitQuickPaste = true;
    [ObservableProperty] private bool _allowWinKeyModifier;
    [ObservableProperty] private string _hotkeyRegistrationSummary = "10 项热键已注册 · 无系统冲突";
    [ObservableProperty] private bool _hasHotkeyConflict;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRecordingQuickPaste))]
    [NotifyPropertyChangedFor(nameof(IsRecordingWorkbench))]
    [NotifyPropertyChangedFor(nameof(IsRecordingPlainText))]
    [NotifyPropertyChangedFor(nameof(IsRecordingPauseCapture))]
    [NotifyPropertyChangedFor(nameof(IsRecordingInQuick))]
    [NotifyPropertyChangedFor(nameof(IsRecordingInPlain))]
    [NotifyPropertyChangedFor(nameof(IsRecordingInLightbox))]
    [NotifyPropertyChangedFor(nameof(IsRecordingInMerge))]
    [NotifyPropertyChangedFor(nameof(IsRecordingInPin))]
    [NotifyPropertyChangedFor(nameof(IsRecordingInWindow))]
    [NotifyPropertyChangedFor(nameof(RecordingPreviousGesture))]
    private string? _recordingActionKey;

    public bool IsRecordingQuickPaste => RecordingActionKey == "quick_paste";
    public bool IsRecordingWorkbench => RecordingActionKey == "workbench";
    public bool IsRecordingPlainText => RecordingActionKey == "plain_text";
    public bool IsRecordingPauseCapture => RecordingActionKey == "pause_capture";
    public bool IsRecordingInQuick => RecordingActionKey == "in_quick";
    public bool IsRecordingInPlain => RecordingActionKey == "in_plain";
    public bool IsRecordingInLightbox => RecordingActionKey == "in_lightbox";
    public bool IsRecordingInMerge => RecordingActionKey == "in_merge";
    public bool IsRecordingInPin => RecordingActionKey == "in_pin";
    public bool IsRecordingInWindow => RecordingActionKey is "in_quick" or "in_plain" or "in_lightbox" or "in_merge" or "in_pin";

    public string RecordingPreviousGesture => RecordingActionKey switch
    {
        "quick_paste" => QuickPasteHotkeySpaced,
        "workbench" => WorkbenchHotkeySpaced,
        "plain_text" => PlainTextHotkeySpaced,
        "pause_capture" => PauseCaptureHotkeySpaced,
        "in_quick" => InWindowQuickRange,
        "in_plain" => FormatSpaced(InWindowPlainPaste),
        "in_lightbox" => FormatSpaced(InWindowLightbox),
        "in_merge" => FormatSpaced(InWindowMergePaste),
        "in_pin" => FormatSpaced(InWindowPin),
        _ => string.Empty
    };

    public string QuickPasteHotkeySpaced => FormatSpaced(QuickPasteHotkey);
    public string WorkbenchHotkeySpaced => FormatSpaced(WorkbenchHotkey);
    public string PlainTextHotkeySpaced => FormatSpaced(PlainTextHotkey);
    public string PauseCaptureHotkeySpaced => FormatSpaced(PauseCaptureHotkey);

    // --- Tab 3: Privacy & Ignored Apps (Screen 03 + Dedicated Tab) ---
    public ObservableCollection<string> IgnoredApps { get; } = new();
    [ObservableProperty] private string _newIgnoredAppText = string.Empty;
    public string IgnoredAppsSummaryText => IgnoredApps.Count > 0
        ? $"已屏蔽 {IgnoredApps.Count} 个敏感进程（{string.Join("、", IgnoredApps.Take(3))}{(IgnoredApps.Count > 3 ? " 等" : string.Empty)}）"
        : "当前未配置自定义忽略进程（仍受 Windows 隐私剪贴板格式保护）";

    // --- Tab 4: LAN Sync & Encryption (Screen 03 + Dedicated Tab + Error State C) ---
    public const string AutoDetectLanHostOption = "自动选择最佳物理网卡";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LanPeersSummaryText))]
    private bool _lanSyncEnabled;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LanPeersSummaryText))]
    private int _lanSyncPort = AppSettings.DefaultLanSyncPort;
    [ObservableProperty] private string _lanDeviceName = Environment.MachineName;
    [ObservableProperty] private string _lanSharedKey = string.Empty;
    [ObservableProperty] private string _lanKeyFingerprint = "UNSET";
    [ObservableProperty] private bool _lanAutoBroadcastEnabled = true;
    [ObservableProperty] private bool _lanAutoWriteReceivedToClipboard;
    [ObservableProperty] private bool _lanAutoSyncImages = true;
    [ObservableProperty] private int _lanMaxAutoSyncSizeMB = 10;
    [ObservableProperty] private bool _lanRequirePairedPeerWhitelist;
    [ObservableProperty] private bool _lanHeartbeatEnabled = true;
    [ObservableProperty] private string _selectedPreferredLanHost = AutoDetectLanHostOption;
    [ObservableProperty] private bool _isLanListenerRunning;
    [ObservableProperty] private string _lanListenerStatusText = "未启动监听";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LanSharedKeyToggleLabel))]
    private bool _isLanSharedKeyVisible;
    public string LanSharedKeyToggleLabel => IsLanSharedKeyVisible ? "隐藏" : "显示";
    [ObservableProperty] private LanSyncErrorState? _activeLanError;
    public bool HasActiveLanError => ActiveLanError is not null;
    public ObservableCollection<LanPeer> LanPeers { get; } = new();
    public ObservableCollection<string> AvailableLanHosts { get; } = new();
    public ObservableCollection<LanSyncTransferLogEntry> RecentLanTransferLogs { get; } = new();
    public bool HasRecentLanTransferLogs => RecentLanTransferLogs.Count > 0;
    public string LanPeersSummaryText => LanSyncEnabled
        ? $"已启用局域网同步（TCP :{LanSyncPort}）· 已配对 {LanPeers.Count} 台信任设备"
        : $"局域网同步未启用 · 已保存 {LanPeers.Count} 台配对设备";

    // --- Tab 5: Appearance & Quick Paste (Screen 05/13) ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsThemeSystem))]
    [NotifyPropertyChangedFor(nameof(IsThemeLight))]
    [NotifyPropertyChangedFor(nameof(IsThemeDark))]
    private AppThemeMode _themeMode = AppThemeMode.Light;

    public bool IsThemeSystem => ThemeMode == AppThemeMode.System;
    public bool IsThemeLight => ThemeMode == AppThemeMode.Light;
    public bool IsThemeDark => ThemeMode == AppThemeMode.Dark;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAccentCrimson))]
    [NotifyPropertyChangedFor(nameof(IsAccentSlate))]
    [NotifyPropertyChangedFor(nameof(IsAccentOcean))]
    [NotifyPropertyChangedFor(nameof(IsAccentForest))]
    private string _accentColorHex = AppSettings.DefaultAccentColorHex;

    public bool IsAccentCrimson => string.Equals(AccentColorHex, "#900708", StringComparison.OrdinalIgnoreCase);
    public bool IsAccentSlate => string.Equals(AccentColorHex, "#33628B", StringComparison.OrdinalIgnoreCase);
    public bool IsAccentOcean => string.Equals(AccentColorHex, "#004978", StringComparison.OrdinalIgnoreCase);
    public bool IsAccentForest => string.Equals(AccentColorHex, "#146C2E", StringComparison.OrdinalIgnoreCase);

    [ObservableProperty] private bool _syncWindowsAccentColor;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpacitySliderEnabled))]
    private int _windowMaterialIndex; // 0=Mica, 1=Acrylic, 2=Solid
    public bool IsOpacitySliderEnabled => WindowMaterialIndex != 2;
    [ObservableProperty] private int _windowOpacityPercent = 92;
    [ObservableProperty] private string _uiFontFamily = "Reddit Sans + 微软雅黑 UI";
    [ObservableProperty] private string _monoFontFamily = "Reddit Mono";
    [ObservableProperty] private int _listFontSize = 13;

    private bool _suppressLivePreview;
    private bool _hasSaved;

    partial void OnSyncWindowsAccentColorChanged(bool value) { if (!_suppressLivePreview) PreviewAppearanceLive(); }
    partial void OnWindowMaterialIndexChanged(int value) { if (!_suppressLivePreview) PreviewAppearanceLive(); }
    partial void OnWindowOpacityPercentChanged(int value) { if (!_suppressLivePreview) PreviewAppearanceLive(); }
    partial void OnUiFontFamilyChanged(string value) { if (!_suppressLivePreview) PreviewAppearanceLive(); }
    partial void OnMonoFontFamilyChanged(string value) { if (!_suppressLivePreview) PreviewAppearanceLive(); }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDensityCompact))]
    [NotifyPropertyChangedFor(nameof(IsDensityStandard))]
    [NotifyPropertyChangedFor(nameof(IsDensityComfortable))]
    private ListRowDensity _rowDensity = ListRowDensity.Standard;

    public bool IsDensityCompact => RowDensity == ListRowDensity.Compact;
    public bool IsDensityStandard => RowDensity == ListRowDensity.Standard;
    public bool IsDensityComfortable => RowDensity == ListRowDensity.Comfortable;

    [ObservableProperty] private int _windowPositionIndex = 1; // 0=Center, 1=AtCaret, 2=AtCursor, 3=RememberLast
    [ObservableProperty] private bool _autoHideQuickPasteAfterPaste = true;
    [ObservableProperty] private bool _hoverBubblePreviewEnabled = true;
    [ObservableProperty] private bool _trayBadgeAndSoundEnabled;

    public IReadOnlyList<string> MaterialOptions { get; } =
    [
        "Mica 云母材质 (推荐 Win11)",
        "Acrylic 亚克力半透明模糊",
        "纯色无透明 (最高性能)"
    ];

    public IReadOnlyList<string> UiFontOptions { get; } =
    [
        "Reddit Sans + 微软雅黑 UI",
        "Segoe UI Variable",
        "Noto Sans SC 思源黑体"
    ];

    public IReadOnlyList<string> MonoFontOptions { get; } =
    [
        "Reddit Mono",
        "JetBrains Mono",
        "Cascadia Code"
    ];

    public IReadOnlyList<string> SpawnPositionOptions { get; } =
    [
        "当前活动屏幕居中",
        "跟随文本输入光标 (Caret)",
        "跟随鼠标指针位置",
        "记忆上次关闭时的位置"
    ];

    public IReadOnlyList<string> HotkeyPresetOptions { get; } =
    [
        "NetClip 推荐方案",
        "Ditto 经典方案",
        "自定义方案"
    ];

    [ObservableProperty] private int _selectedHotkeyPresetIndex;

    // --- Tab 6: Storage & Maintenance (Screen 06/14) ---
    [ObservableProperty] private string _databaseSizeDisplay = "0.0 MB";
    [ObservableProperty] private string _databaseCountSubtitle = "含 0 条剪辑记录";
    [ObservableProperty] private string _imageCacheSizeDisplay = "0.0 MB";
    [ObservableProperty] private string _imageCacheCountSubtitle = "0 张 PNG/DIB 截图";
    [ObservableProperty] private string _pinnedCountDisplay = "0 条";
    [ObservableProperty] private string _databaseFilePath = string.Empty;
    [ObservableProperty] private int _maxHistoryItems = 5000;
    [ObservableProperty] private int _autoExpireDays = 30;
    [ObservableProperty] private int _maxClipSizeMB = 50;
    [ObservableProperty] private bool _autoCompressLargeImages = true;
    [ObservableProperty] private string _statusBannerText = string.Empty;
    [ObservableProperty] private bool _confirmingClearUnpinned;

    // --- Tab 6: Diagnostics & Logging ---
    public IReadOnlyList<string> LogLevelOptions { get; } =
    [
        "仅警告 (Warning)",
        "标准 (Information · 推荐)",
        "调试 (Debug · 排障)",
        "追踪 (Trace · 详尽)"
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDebugLogSelected))]
    private int _selectedLogLevelIndex = (int)AppLogLevelOption.Information;

    public bool IsDebugLogSelected => SelectedLogLevelIndex >= (int)AppLogLevelOption.Debug;

    [ObservableProperty] private bool _autoRevertDebugLogAfter30Min = true;
    [ObservableProperty] private bool _enableStructuredJsonLog;
    [ObservableProperty] private string _logStorageSummaryDisplay = "logs/ · 0 个文件 · 0 B";

    public SettingsViewModel(
        IClipboardHistoryService historyService,
        ILanSyncService lanSyncService,
        IDataTransferService dataTransferService,
        IStartupRegistrationService startupService,
        ResolvedStoragePaths storagePaths,
        IGlobalHotkeyService? hotkeyService = null,
        int activeHotkeyConflictCount = 0,
        ILoggingControlService? loggingControl = null)
    {
        _historyService = historyService;
        _lanSyncService = lanSyncService;
        _dataTransferService = dataTransferService;
        _startupService = startupService;
        _storagePaths = storagePaths;
        _hotkeyService = hotkeyService;
        _activeHotkeyConflictCount = Math.Max(0, activeHotkeyConflictCount);
        _loggingControl = loggingControl ?? NullLoggingControlService.Instance;

        LoadFromSettings(_historyService.CurrentSettings);
    }

    public async Task RefreshDynamicMetricsAsync()
    {
        var stats = await _historyService.GetStatsAsync();
        var dbBytes = await _historyService.GetDatabaseSizeBytesAsync();
        DatabaseSizeDisplay = ImageInspectionHelper.FormatBytes(dbBytes);
        DatabaseCountSubtitle = $"含 {stats.TotalCount:N0} 条剪辑记录";
        ImageCacheSizeDisplay = ImageInspectionHelper.FormatBytes(stats.ImageCacheBytes);
        ImageCacheCountSubtitle = $"{stats.ImageCount:N0} 张 PNG/DIB 截图";
        PinnedCountDisplay = $"{stats.PinnedCount:N0} 条";
        DatabaseFilePath = _storagePaths.DatabasePath;

        var peers = await _lanSyncService.GetPeersAsync();
        LanPeers.Clear();
        foreach (var peer in peers)
        {
            LanPeers.Add(peer);
        }

        RefreshAvailableLanHosts();
        IsLanListenerRunning = _lanSyncService.IsRunning;
        var effectiveHost = ResolveEffectivePairingHost();
        LanListenerStatusText = _lanSyncService.IsRunning
            ? $"监听运行中 · {effectiveHost}:{_lanSyncService.ListenPort} (v3 ECDHE-PSK)"
            : (_lanSyncService.LastError?.ErrorCode == "PORT_BIND_FAILED"
                ? $"端口绑定失败 (:{_lanSyncService.ListenPort})"
                : "未启动监听");

        RecentLanTransferLogs.Clear();
        foreach (var log in _lanSyncService.GetRecentTransferLogs().Take(15))
        {
            RecentLanTransferLogs.Add(log);
        }

        OnPropertyChanged(nameof(HasRecentLanTransferLogs));
        ActiveLanError = _lanSyncService.LastError;
        OnPropertyChanged(nameof(HasActiveLanError));
        OnPropertyChanged(nameof(LanPeersSummaryText));
        RefreshLogStorageSummary();
    }

    private void RefreshLogStorageSummary()
    {
        var summary = _loggingControl.GetLogStorageSummary();
        if (string.IsNullOrWhiteSpace(summary.LogsDirectory) && !string.IsNullOrWhiteSpace(_storagePaths.LogsDirectory) && Directory.Exists(_storagePaths.LogsDirectory))
        {
            var files = Directory.GetFiles(_storagePaths.LogsDirectory, "netclip-*.*")
                .Where(f => f.EndsWith(".log", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".clef", StringComparison.OrdinalIgnoreCase))
                .Select(f => new FileInfo(f))
                .ToArray();
            summary = new LogStorageSummary(_storagePaths.LogsDirectory, files.Length, files.Sum(f => f.Length));
        }

        LogStorageSummaryDisplay = $"logs/ · {summary.FileCount} 个文件 · 共 {ImageInspectionHelper.FormatBytes(summary.TotalBytes)}";
    }

    public void LoadFromSettings(AppSettings s)
    {
        _suppressLivePreview = true;
        try
        {
        LaunchAtStartup = s.LaunchAtStartup;
        StartMinimizedToTray = s.StartMinimizedToTray;
        ShowRecentClipsInTray = s.ShowRecentClipsInTray;
        AutoDeduplicateAndPromote = s.AutoDeduplicateAndPromote;
        AutoPasteOnSelect = s.AutoPasteOnSelect;
        PasteAsPlainTextByDefault = s.PasteAsPlainTextByDefault;
        PasteDelayMs = s.PasteDelayMs;
        SelectedTrayLeftClickActionIndex = Math.Clamp((int)s.TrayLeftClickAction, 0, TrayLeftClickActionOptions.Count - 1);

        HotkeyPreset = s.HotkeyPreset;
        SelectedHotkeyPresetIndex = s.HotkeyPreset switch
        {
            "Ditto" => 1,
            "Custom" => 2,
            _ => 0
        };
        QuickPasteHotkey = HotkeyParser.FormatGesture(s.HotkeyModifiers, s.HotkeyKey);
        WorkbenchHotkey = HotkeyParser.FormatGesture(s.WorkbenchHotkeyModifiers, s.WorkbenchHotkeyKey);
        PlainTextHotkey = HotkeyParser.FormatGesture(s.PlainTextPasteHotkeyModifiers, s.PlainTextPasteHotkeyKey);
        PauseCaptureHotkey = HotkeyParser.FormatGesture(s.PauseCaptureHotkeyModifiers, s.PauseCaptureHotkeyKey);
        InWindowQuickRange = s.InWindowQuickPasteRange;
        InWindowPlainPaste = FormatSpaced(s.InWindowPlainPasteShortcut);
        InWindowLightbox = FormatSpaced(s.InWindowLightboxShortcut);
        InWindowMergePaste = FormatSpaced(s.InWindowMergePasteShortcut);
        InWindowPin = FormatSpaced(s.InWindowPinShortcut);
        SingleDigitQuickPaste = s.SingleDigitQuickPaste;
        AllowWinKeyModifier = s.AllowWinKeyModifier;
        NotifyHotkeyStringsChanged();

        IgnoredApps.Clear();
        foreach (var app in s.IgnoredApps)
        {
            IgnoredApps.Add(app);
        }

        OnPropertyChanged(nameof(IgnoredAppsSummaryText));

        LanSyncEnabled = s.LanSyncEnabled;
        LanSyncPort = s.LanSyncPort;
        LanDeviceName = string.IsNullOrWhiteSpace(s.LanDeviceName) ? Environment.MachineName : s.LanDeviceName;
        LanSharedKey = string.IsNullOrWhiteSpace(s.LanSyncSharedKey)
            ? LanCryptoHelper.GenerateRandomSharedKey()
            : s.LanSyncSharedKey;
        LanKeyFingerprint = _lanSyncService.ComputeKeyFingerprint(LanSharedKey);
        LanAutoBroadcastEnabled = s.LanAutoBroadcastEnabled;
        LanAutoWriteReceivedToClipboard = s.LanAutoWriteReceivedToClipboard;
        LanAutoSyncImages = s.LanAutoSyncImages;
        LanMaxAutoSyncSizeMB = Math.Clamp(s.LanMaxAutoSyncSizeMB, 1, 64);
        LanRequirePairedPeerWhitelist = s.LanRequirePairedPeerWhitelist;
        LanHeartbeatEnabled = s.LanHeartbeatEnabled;
        RefreshAvailableLanHosts();
        SelectedPreferredLanHost = string.IsNullOrWhiteSpace(s.LanPreferredBindHost)
            ? AutoDetectLanHostOption
            : s.LanPreferredBindHost;
        if (!AvailableLanHosts.Contains(SelectedPreferredLanHost))
        {
            AvailableLanHosts.Add(SelectedPreferredLanHost);
        }

        ThemeMode = s.ThemeMode;
        AccentColorHex = s.AccentColorHex;
        SyncWindowsAccentColor = s.SyncWindowsAccentColor;
        WindowMaterialIndex = (int)s.WindowMaterial;
        WindowOpacityPercent = s.WindowOpacityPercent;
        UiFontFamily = s.UiFontFamily;
        MonoFontFamily = s.MonoFontFamily;
        ListFontSize = s.ListFontSize;
        RowDensity = s.RowDensity;
        WindowPositionIndex = (int)s.WindowPositionMode;
        AutoHideQuickPasteAfterPaste = s.AutoHideQuickPasteAfterPaste;
        HoverBubblePreviewEnabled = s.HoverBubblePreviewEnabled;
        TrayBadgeAndSoundEnabled = s.TrayBadgeAndSoundEnabled;

        MaxHistoryItems = s.MaxHistoryItems;
        AutoExpireDays = s.AutoExpireDays;
        MaxClipSizeMB = s.MaxClipSizeMB;
        AutoCompressLargeImages = s.AutoCompressLargeImages;
        DatabaseFilePath = _storagePaths.DatabasePath;

        SelectedLogLevelIndex = Math.Clamp((int)s.LogLevel, 0, LogLevelOptions.Count - 1);
        AutoRevertDebugLogAfter30Min = s.AutoRevertDebugLogAfter30Min;
        EnableStructuredJsonLog = s.EnableStructuredJsonLog;
        RefreshLogStorageSummary();

        UpdateHotkeySummary();
        }
        finally
        {
            _suppressLivePreview = false;
        }
    }

    partial void OnLanSharedKeyChanged(string value)
    {
        LanKeyFingerprint = _lanSyncService.ComputeKeyFingerprint(value);
    }

    partial void OnSelectedHotkeyPresetIndexChanged(int value)
    {
        if (value == 0)
        {
            ApplyPreset("NetClip");
        }
        else if (value == 1)
        {
            ApplyPreset("Ditto");
        }
    }

    private void ApplyPreset(string preset)
    {
        var updated = _historyService.CurrentSettings.WithHotkeyPreset(preset);
        HotkeyPreset = updated.HotkeyPreset;
        QuickPasteHotkey = HotkeyParser.FormatGesture(updated.HotkeyModifiers, updated.HotkeyKey);
        WorkbenchHotkey = HotkeyParser.FormatGesture(updated.WorkbenchHotkeyModifiers, updated.WorkbenchHotkeyKey);
        PlainTextHotkey = HotkeyParser.FormatGesture(updated.PlainTextPasteHotkeyModifiers, updated.PlainTextPasteHotkeyKey);
        PauseCaptureHotkey = HotkeyParser.FormatGesture(updated.PauseCaptureHotkeyModifiers, updated.PauseCaptureHotkeyKey);
        NotifyHotkeyStringsChanged();
    }

    private void NotifyHotkeyStringsChanged()
    {
        OnPropertyChanged(nameof(QuickPasteHotkeySpaced));
        OnPropertyChanged(nameof(WorkbenchHotkeySpaced));
        OnPropertyChanged(nameof(PlainTextHotkeySpaced));
        OnPropertyChanged(nameof(PauseCaptureHotkeySpaced));
    }

    [RelayCommand]
    private void SelectTab(string tabKey)
    {
        ActiveTab = tabKey;
        RecordingActionKey = null;
        ConfirmingClearUnpinned = false;
    }

    [RelayCommand]
    private void SetThemeMode(string mode)
    {
        ThemeMode = mode switch
        {
            "system" => AppThemeMode.System,
            "dark" => AppThemeMode.Dark,
            _ => AppThemeMode.Light
        };
        PreviewAppearanceLive();
    }

    [RelayCommand]
    private void SelectAccentPreset(string hex)
    {
        AccentColorHex = hex;
        SyncWindowsAccentColor = false;
        PreviewAppearanceLive();
    }

    [RelayCommand]
    private void ApplyCustomAccentColor()
    {
        if (string.IsNullOrWhiteSpace(AccentColorHex)) return;
        var candidate = AccentColorHex.Trim().StartsWith('#')
            ? AccentColorHex.Trim().ToUpperInvariant()
            : "#" + AccentColorHex.Trim().ToUpperInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(candidate, @"^#([0-9A-F]{6}|[0-9A-F]{8})$"))
        {
            StatusBannerText = "无效的 HEX 颜色格式（示例：#900708）。";
            return;
        }

        AccentColorHex = candidate;
        PreviewAppearanceLive();
        StatusBannerText = $"已预览主题强调色 {AccentColorHex}";
    }

    [RelayCommand]
    private void DecreaseListFontSize()
    {
        ListFontSize = Math.Max(11, ListFontSize - 1);
        PreviewAppearanceLive();
    }

    [RelayCommand]
    private void IncreaseListFontSize()
    {
        ListFontSize = Math.Min(18, ListFontSize + 1);
        PreviewAppearanceLive();
    }

    [RelayCommand]
    private void SetRowDensity(string density)
    {
        RowDensity = density switch
        {
            "compact" => ListRowDensity.Compact,
            "comfortable" => ListRowDensity.Comfortable,
            _ => ListRowDensity.Standard
        };
        PreviewAppearanceLive();
    }

    [RelayCommand]
    private void StartRecordingHotkey(string actionKey)
    {
        RecordingActionKey = RecordingActionKey == actionKey ? null : actionKey;
    }

    [RelayCommand]
    private void CancelRecordingHotkey() => RecordingActionKey = null;

    [RelayCommand]
    private void ClearHotkey(string actionKey)
    {
        switch (actionKey)
        {
            case "quick_paste": QuickPasteHotkey = string.Empty; break;
            case "workbench": WorkbenchHotkey = string.Empty; break;
            case "plain_text": PlainTextHotkey = string.Empty; break;
            case "pause_capture": PauseCaptureHotkey = string.Empty; break;
        }

        SelectedHotkeyPresetIndex = 2;
        HotkeyPreset = "Custom";
        NotifyHotkeyStringsChanged();
    }

    public void CommitRecordedHotkey(string gesture)
    {
        if (string.IsNullOrWhiteSpace(RecordingActionKey))
        {
            return;
        }

        switch (RecordingActionKey)
        {
            case "quick_paste": QuickPasteHotkey = gesture; break;
            case "workbench": WorkbenchHotkey = gesture; break;
            case "plain_text": PlainTextHotkey = gesture; break;
            case "pause_capture": PauseCaptureHotkey = gesture; break;
            case "in_quick": InWindowQuickRange = FormatSpaced(gesture); break;
            case "in_plain": InWindowPlainPaste = FormatSpaced(gesture); break;
            case "in_lightbox": InWindowLightbox = FormatSpaced(gesture); break;
            case "in_merge": InWindowMergePaste = FormatSpaced(gesture); break;
            case "in_pin": InWindowPin = FormatSpaced(gesture); break;
        }

        RecordingActionKey = null;
        SelectedHotkeyPresetIndex = 2;
        HotkeyPreset = "Custom";
        NotifyHotkeyStringsChanged();
        UpdateHotkeySummary();
    }

    private void UpdateHotkeySummary()
    {
        var count = 5; // 5 in-window shortcuts
        if (!string.IsNullOrWhiteSpace(QuickPasteHotkey)) count++;
        if (!string.IsNullOrWhiteSpace(WorkbenchHotkey)) count++;
        if (!string.IsNullOrWhiteSpace(PlainTextHotkey)) count++;
        if (!string.IsNullOrWhiteSpace(PauseCaptureHotkey)) count++;
        HasHotkeyConflict = _activeHotkeyConflictCount > 0;
        HotkeyRegistrationSummary = HasHotkeyConflict
            ? $"{count} 项热键已配置 · 检测到 {_activeHotkeyConflictCount} 项系统占用冲突"
            : $"{count} 项热键已注册 · 无系统冲突";
    }

    [RelayCommand]
    private void ResetAllHotkeysToDefault()
    {
        SelectedHotkeyPresetIndex = 0;
        ApplyPreset("NetClip");
        StatusBannerText = "已恢复 NetClip 默认快捷键方案。";
    }

    [RelayCommand]
    private void AddIgnoredApp()
    {
        var clean = NewIgnoredAppText?.Trim();
        if (string.IsNullOrWhiteSpace(clean))
        {
            return;
        }

        if (!IgnoredApps.Any(a => string.Equals(a, clean, StringComparison.OrdinalIgnoreCase)))
        {
            IgnoredApps.Add(clean);
            OnPropertyChanged(nameof(IgnoredAppsSummaryText));
        }

        NewIgnoredAppText = string.Empty;
    }

    [RelayCommand]
    private void RemoveIgnoredApp(string appName)
    {
        if (IgnoredApps.Remove(appName))
        {
            OnPropertyChanged(nameof(IgnoredAppsSummaryText));
        }
    }

    [RelayCommand]
    private void ToggleLanSharedKeyVisibility() => IsLanSharedKeyVisible = !IsLanSharedKeyVisible;

    [RelayCommand]
    private async Task CopyLocalPairingCodeAsync()
    {
        if (string.IsNullOrWhiteSpace(LanSharedKey) || LanSharedKey.Trim().Length < LanCryptoHelper.MinSharedKeyLength)
        {
            StatusBannerText = $"请先生成或填写有效的 AES-256-GCM 共享密钥（至少 {LanCryptoHelper.MinSharedKeyLength} 位）。";
            return;
        }

        var localHost = ResolveEffectivePairingHost();
        var deviceName = string.IsNullOrWhiteSpace(LanDeviceName) ? Environment.MachineName : LanDeviceName.Trim();
        var port = Math.Clamp(LanSyncPort, 1024, 65534);
        var code = LanPairingCodeHelper.Encode(localHost, port, deviceName, LanSharedKey.Trim());
        await _historyService.CopySensitiveTransientTextAsync(code);
        var unsavedHint = !LanSyncEnabled ||
                          !string.Equals(LanSharedKey.Trim(), _historyService.CurrentSettings.LanSyncSharedKey.Trim(), StringComparison.Ordinal) ||
                          port != _historyService.CurrentSettings.LanSyncPort
            ? "（注意：当前有未保存的局域网设置变更，请点击「保存并应用」使配对码生效）"
            : string.Empty;
        StatusBannerText = $"已安全复制本机短配对码（{localHost}:{port}，已屏蔽系统云剪贴板历史）{unsavedHint}";
    }

    private void RefreshAvailableLanHosts()
    {
        var current = SelectedPreferredLanHost;
        AvailableLanHosts.Clear();
        AvailableLanHosts.Add(AutoDetectLanHostOption);
        try
        {
            foreach (var c in LanNetworkHelper.EnumerateActiveIpv4Candidates())
            {
                if (!LanNetworkHelper.IsApipa(c.Address))
                {
                    var ip = c.Address.ToString();
                    if (!AvailableLanHosts.Contains(ip))
                    {
                        AvailableLanHosts.Add(ip);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<SettingsViewModel>().ViewModelOperationFailed(ex, nameof(SettingsViewModel), "RefreshAvailableLanHosts");
        }

        if (!string.IsNullOrWhiteSpace(current) && !AvailableLanHosts.Contains(current))
        {
            AvailableLanHosts.Add(current);
        }
    }

    private string ResolveEffectivePairingHost()
    {
        if (!string.IsNullOrWhiteSpace(SelectedPreferredLanHost) &&
            !string.Equals(SelectedPreferredLanHost, AutoDetectLanHostOption, StringComparison.Ordinal))
        {
            return SelectedPreferredLanHost.Trim();
        }

        return LanNetworkHelper.ResolvePreferredLanHost();
    }

    [RelayCommand]
    private async Task CopyFirewallRuleCommandAsync()
    {
        var tcpPort = Math.Clamp(LanSyncPort, 1024, 65534);
        var udpPort = tcpPort + 1;
        var script =
            $"netsh advfirewall firewall add rule name=\"NetClip LAN Sync TCP {tcpPort}\" dir=in action=allow protocol=TCP localport={tcpPort} profile=private" +
            Environment.NewLine +
            $"netsh advfirewall firewall add rule name=\"NetClip LAN Discovery UDP {udpPort}\" dir=in action=allow protocol=UDP localport={udpPort} profile=private";
        await _historyService.CopyTransientTextAsync(script);
        StatusBannerText = $"已复制 Windows 防火墙放行命令（TCP :{tcpPort} / UDP :{udpPort}），请以管理员 PowerShell 执行。";
    }

    [RelayCommand]
    private void EditLanPeer(LanPeer? peer)
    {
        if (peer is null) return;
        RequestEditLanPeer?.Invoke(this, peer);
    }

    [RelayCommand]
    private void EditActiveErrorLanPeer()
    {
        if (ActiveLanError is not null)
        {
            var peer = LanPeers.FirstOrDefault(p =>
                p.Id == ActiveLanError.PeerId ||
                string.Equals(p.Endpoint, ActiveLanError.Endpoint, StringComparison.OrdinalIgnoreCase));
            if (peer is not null)
            {
                RequestEditLanPeer?.Invoke(this, peer);
                return;
            }
        }

        RequestOpenLanPairing?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task TestLanPeerAsync(LanPeer? peer)
    {
        if (peer is null) return;
        var key = string.IsNullOrWhiteSpace(peer.SharedKey) ? LanSharedKey : peer.SharedKey;
        StatusBannerText = $"正在与 {peer.DeviceName} ({peer.Endpoint}) 建立加密握手测试...";
        var res = await _lanSyncService.TestHandshakeAsync(peer.Host, peer.Port, key);
        if (res.Success)
        {
            await _lanSyncService.AddOrUpdatePeerAsync(peer with
            {
                DeviceName = string.IsNullOrWhiteSpace(res.RemoteDeviceName) ? peer.DeviceName : res.RemoteDeviceName,
                DeviceId = string.IsNullOrWhiteSpace(res.RemoteDeviceId) ? peer.DeviceId : res.RemoteDeviceId,
                IsOnline = true,
                LatencyMs = res.LatencyMs,
                LastErrorCode = null,
                LastErrorMessage = null,
                LastAttemptUtc = DateTimeOffset.UtcNow
            });
            StatusBannerText = $"与 {peer.DeviceName} 握手成功（{res.LatencyMs} ms）。";
        }
        else
        {
            StatusBannerText = $"与 {peer.DeviceName} 握手失败（{res.ErrorCode}）：{res.ErrorMessage}";
        }

        await RefreshDynamicMetricsAsync();
    }

    [RelayCommand]
    private async Task ToggleLanPeerEnabledAsync(LanPeer? peer)
    {
        if (peer is null) return;
        var next = !peer.IsEnabled;
        await _lanSyncService.AddOrUpdatePeerAsync(peer with { IsEnabled = next });
        await RefreshDynamicMetricsAsync();
        StatusBannerText = next
            ? $"已恢复与 {peer.DeviceName} 的局域网同步。"
            : $"已暂停与 {peer.DeviceName} 的局域网同步。";
    }

    [RelayCommand]
    private async Task ProbeAllLanPeersAsync()
    {
        StatusBannerText = "正在检测全部已启用局域网节点在线状态...";
        var online = await _lanSyncService.ProbePeersHealthAsync();
        await RefreshDynamicMetricsAsync();
        StatusBannerText = $"心跳探测完成：{online}/{LanPeers.Count(p => p.IsEnabled)} 台节点在线。";
    }

    [RelayCommand]
    private void RegenerateSharedKey()
    {
        LanSharedKey = LanCryptoHelper.GenerateRandomSharedKey();
        StatusBannerText = $"已生成新的 AES-256-GCM 共享密钥（指纹 {LanKeyFingerprint}）。";
    }

    [RelayCommand]
    private void OpenLanPairingDialog()
    {
        RequestOpenLanPairing?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task RemoveLanPeerAsync(LanPeer? peer)
    {
        if (peer is null) return;
        await _lanSyncService.RemovePeerAsync(peer.Id);
        await RefreshDynamicMetricsAsync();
        StatusBannerText = $"已移除局域网节点 {peer.DeviceName}。";
    }

    [RelayCommand]
    private async Task RetryLanPeerConnectionAsync()
    {
        if (ActiveLanError is null) return;
        var peer = LanPeers.FirstOrDefault(p => p.Id == ActiveLanError.PeerId);
        if (peer is null) return;

        var res = await _lanSyncService.TestHandshakeAsync(peer.Host, peer.Port, string.IsNullOrWhiteSpace(peer.SharedKey) ? LanSharedKey : peer.SharedKey);
        if (res.Success)
        {
            await _lanSyncService.AddOrUpdatePeerAsync(peer with
            {
                IsOnline = true,
                LatencyMs = res.LatencyMs,
                LastErrorCode = null,
                LastErrorMessage = null,
                LastAttemptUtc = DateTimeOffset.UtcNow
            });
            StatusBannerText = $"与 {peer.DeviceName} 重新握手成功（{res.LatencyMs} ms）。";
        }
        else
        {
            StatusBannerText = res.ErrorMessage ?? "重试连接失败。";
        }

        await RefreshDynamicMetricsAsync();
    }

    [RelayCommand]
    private void OpenDatabaseFolder()
    {
        var dir = Path.GetDirectoryName(_storagePaths.DatabasePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            ShellFileHelper.OpenDirectory(dir);
        }
    }

    [RelayCommand]
    private async Task CompactDatabaseAsync()
    {
        var orphan = await _historyService.CleanupOrphanImagesAsync();
        var res = await _historyService.CompactDatabaseAsync();
        await RefreshDynamicMetricsAsync();
        StatusBannerText = $"数据库已压缩（释放 {ImageInspectionHelper.FormatBytes(res.ReclaimedBytes + orphan.ReclaimedBytes)}，清理孤儿图 {orphan.DeletedFileCount} 张）。";
    }

    [RelayCommand]
    private void BeginClearUnpinned() => ConfirmingClearUnpinned = true;

    [RelayCommand]
    private void CancelClearUnpinned() => ConfirmingClearUnpinned = false;

    [RelayCommand]
    private async Task ConfirmClearUnpinnedAsync()
    {
        ConfirmingClearUnpinned = false;
        var deleted = await _historyService.ClearUnpinnedAsync();
        await RefreshDynamicMetricsAsync();
        StatusBannerText = $"已清空 {deleted} 条非置顶历史记录。";
    }

    public async Task ExportBackupNcbakAsync(string filePath)
    {
        var count = await _dataTransferService.ExportZipAsync(filePath);
        StatusBannerText = $"已导出全量备份 (.ncbak)，共 {count} 条剪辑记录。";
    }

    public async Task RestoreBackupAsync(string filePath)
    {
        var res = await _dataTransferService.ImportAsync(filePath);
        await RefreshDynamicMetricsAsync();
        StatusBannerText = $"已恢复备份：新增 {res.ImportedEntries} 条，跳过重复 {res.SkippedDuplicates} 条。";
    }

    public async Task ExportConfigJsonAsync(string filePath)
    {
        await _dataTransferService.ExportSettingsJsonAsync(BuildSettingsDraft(), filePath);
        StatusBannerText = "已导出 NetClip 配置 JSON。";
    }

    public async Task ImportConfigJsonAsync(string filePath)
    {
        var loaded = await _dataTransferService.ImportSettingsJsonAsync(filePath);
        if (loaded is not null)
        {
            // Exported config.json redacts LanSyncSharedKey; preserve the existing local key so paired peers stay connected
            if (string.IsNullOrWhiteSpace(loaded.LanSyncSharedKey) && !string.IsNullOrWhiteSpace(LanSharedKey))
            {
                loaded = loaded with { LanSyncSharedKey = LanSharedKey };
            }

            LoadFromSettings(loaded);
            PreviewAppearanceLive();
            StatusBannerText = "已加载配置 JSON（已保留本机现有局域网密钥），点击「保存并应用设置」生效。";
        }
    }

    public async Task MigrateDatabasePathAsync(string targetFolder)
    {
        if (string.IsNullOrWhiteSpace(targetFolder))
        {
            return;
        }

        if (_storagePaths.IsPortableMode)
        {
            StatusBannerText = "当前处于便携模式（portable.flag），不支持迁移数据库路径。";
            return;
        }

        StatusBannerText = "正在备份并迁移数据库与图片缓存...";
        var result = await StoragePathResolver.MigrateStorageDataAsync(_storagePaths, targetFolder);
        if (result.Succeeded)
        {
            DatabaseFilePath = result.TargetDatabasePath;
        }

        StatusBannerText = result.Message;
    }

    public void PreviewAppearanceLive()
    {
        ThemeAppearanceService.ApplyAll(BuildSettingsDraft());
    }

    private AppSettings BuildSettingsDraft()
    {
        var cur = _historyService.CurrentSettings;
        var (qpMod, qpKey) = ParseOrClear(QuickPasteHotkey);
        var (wbMod, wbKey) = ParseOrClear(WorkbenchHotkey);
        var (ptMod, ptKey) = ParseOrClear(PlainTextHotkey);
        var (psMod, psKey) = ParseOrClear(PauseCaptureHotkey);

        return cur with
        {
            LaunchAtStartup = LaunchAtStartup,
            StartMinimizedToTray = StartMinimizedToTray,
            ShowRecentClipsInTray = ShowRecentClipsInTray,
            AutoDeduplicateAndPromote = AutoDeduplicateAndPromote,
            AutoPasteOnSelect = AutoPasteOnSelect,
            PasteAsPlainTextByDefault = PasteAsPlainTextByDefault,
            PasteDelayMs = Math.Clamp(PasteDelayMs, 0, 1000),
            TrayLeftClickAction = (TrayLeftClickAction)Math.Clamp(SelectedTrayLeftClickActionIndex, 0, TrayLeftClickActionOptions.Count - 1),
            HotkeyPreset = HotkeyPreset,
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
            InWindowPlainPasteShortcut = InWindowPlainPaste,
            InWindowLightboxShortcut = InWindowLightbox,
            InWindowMergePasteShortcut = InWindowMergePaste,
            InWindowPinShortcut = InWindowPin,
            IgnoredApps = IgnoredApps.ToArray(),
            LanSyncEnabled = LanSyncEnabled,
            LanSyncPort = Math.Clamp(LanSyncPort, 1024, 65534),
            LanDeviceName = string.IsNullOrWhiteSpace(LanDeviceName) ? Environment.MachineName : LanDeviceName.Trim(),
            LanSyncSharedKey = LanSharedKey.Trim(),
            LanPreferredBindHost = string.Equals(SelectedPreferredLanHost, AutoDetectLanHostOption, StringComparison.Ordinal)
                ? string.Empty
                : SelectedPreferredLanHost.Trim(),
            LanAutoBroadcastEnabled = LanAutoBroadcastEnabled,
            LanAutoWriteReceivedToClipboard = LanAutoWriteReceivedToClipboard,
            LanAutoSyncImages = LanAutoSyncImages,
            LanMaxAutoSyncSizeMB = Math.Clamp(LanMaxAutoSyncSizeMB, 1, 64),
            LanRequirePairedPeerWhitelist = LanRequirePairedPeerWhitelist,
            LanHeartbeatEnabled = LanHeartbeatEnabled,
            ThemeMode = ThemeMode,
            AccentColorHex = AccentColorHex,
            SyncWindowsAccentColor = SyncWindowsAccentColor,
            WindowMaterial = (WindowBackdropMaterial)Math.Clamp(WindowMaterialIndex, 0, 2),
            WindowOpacityPercent = Math.Clamp(WindowOpacityPercent, 60, 100),
            UiFontFamily = UiFontFamily,
            MonoFontFamily = MonoFontFamily,
            ListFontSize = Math.Clamp(ListFontSize, 11, 18),
            RowDensity = RowDensity,
            WindowPositionMode = (WindowPositionMode)Math.Clamp(WindowPositionIndex, 0, 3),
            AutoHideQuickPasteAfterPaste = AutoHideQuickPasteAfterPaste,
            HoverBubblePreviewEnabled = HoverBubblePreviewEnabled,
            TrayBadgeAndSoundEnabled = TrayBadgeAndSoundEnabled,
            MaxHistoryItems = Math.Clamp(MaxHistoryItems, 100, 100000),
            AutoExpireDays = Math.Clamp(AutoExpireDays, 0, 3650),
            MaxClipSizeMB = Math.Clamp(MaxClipSizeMB, AppSettings.MinMaxClipSizeMB, AppSettings.MaxAllowedClipSizeMB),
            AutoCompressLargeImages = AutoCompressLargeImages,
            LogLevel = (AppLogLevelOption)Math.Clamp(SelectedLogLevelIndex, 0, LogLevelOptions.Count - 1),
            AutoRevertDebugLogAfter30Min = AutoRevertDebugLogAfter30Min,
            EnableStructuredJsonLog = EnableStructuredJsonLog
        };
    }

    [RelayCommand]
    private void OpenLogsDirectory()
    {
        var logsDir = !string.IsNullOrWhiteSpace(_loggingControl.LogsDirectory)
            ? _loggingControl.LogsDirectory
            : _storagePaths.LogsDirectory;
        if (!string.IsNullOrWhiteSpace(logsDir))
        {
            Directory.CreateDirectory(logsDir);
            if (!ShellFileHelper.OpenDirectory(logsDir, out var error) && !string.IsNullOrWhiteSpace(error))
            {
                StatusBannerText = error;
            }
        }
    }

    [RelayCommand]
    private void CleanupHistoricalLogs()
    {
        var deleted = _loggingControl.CleanupHistoricalLogs();
        RefreshLogStorageSummary();
        StatusBannerText = deleted > 0
            ? $"已清理 {deleted} 个历史日志文件（当前活跃日志已保留）"
            : "当前无历史日志文件可清理";
    }

    public async Task ExportDiagnosticsBundleAsync(string outputZipPath)
    {
        var stats = await _historyService.GetStatsAsync();
        var dbBytes = await _historyService.GetDatabaseSizeBytesAsync();
        var peers = await _lanSyncService.GetPeersAsync();
        var svc = new DiagnosticsBundleService(AppLoggerHub.CreateLogger<DiagnosticsBundleService>());
        var result = await svc.ExportBundleAsync(
            outputZipPath,
            _storagePaths,
            _historyService.CurrentSettings,
            stats,
            dbBytes,
            _lanSyncService.IsRunning,
            peers.Count,
            _activeHotkeyConflictCount,
            _loggingControl);
        StatusBannerText = $"已导出脱敏诊断包（含 {result.IncludedLogFiles} 个日志，{ImageInspectionHelper.FormatBytes(result.BundleBytes)}）";
        StatusFeedback?.Invoke(this, StatusBannerText);
    }

    [RelayCommand]
    private async Task SaveAndApplyAsync()
    {
        var updated = BuildSettingsDraft();
        _startupService.SetLaunchAtStartup(updated.LaunchAtStartup);
        await _historyService.UpdateSettingsAsync(updated);
        _loggingControl.ApplySettings(
            updated.LogLevel,
            updated.AutoRevertDebugLogAfter30Min,
            updated.EnableStructuredJsonLog);
        ThemeAppearanceService.ApplyAll(updated);

        if (updated.LanSyncEnabled)
        {
            await _lanSyncService.StartAsync(updated.LanSyncPort, updated.LanSyncSharedKey, updated.LanDeviceName);
            if (!_lanSyncService.IsRunning)
            {
                var bindMsg = _lanSyncService.LastError?.ErrorMessage ?? $"无法监听 TCP 端口 {updated.LanSyncPort}";
                ActiveLanError = _lanSyncService.LastError;
                OnPropertyChanged(nameof(HasActiveLanError));
                StatusBannerText = bindMsg;
                StatusFeedback?.Invoke(this, $"设置已保存，但局域网监听启动失败：{bindMsg}");
                _hasSaved = true;
                SettingsApplied?.Invoke(this, updated);
                return;
            }
        }
        else
        {
            await _lanSyncService.StopAsync();
        }

        _hasSaved = true;
        SettingsApplied?.Invoke(this, updated);
        StatusFeedback?.Invoke(this, "设置已保存并立即应用");
        RequestClose?.Invoke(this, EventArgs.Empty);
    }

    public void RevertLivePreviewIfUnsaved()
    {
        if (!_hasSaved)
        {
            ThemeAppearanceService.ApplyAll(_historyService.CurrentSettings);
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        RevertLivePreviewIfUnsaved();
        RequestClose?.Invoke(this, EventArgs.Empty);
    }

    private static (HotkeyModifiers Modifiers, string Key) ParseOrClear(string gesture)
    {
        if (HotkeyParser.TryParseGesture(gesture, out var mods, out var key))
        {
            return (mods, key);
        }

        return (HotkeyModifiers.None, string.Empty);
    }

    private static string FormatSpaced(string gesture)
    {
        if (string.IsNullOrWhiteSpace(gesture)) return "未绑定";
        return string.Join(" + ", gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }
}
