using System.Collections.ObjectModel;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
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

public enum SettingsStatusSeverity
{
    Info = 0,
    Success = 1,
    Warning = 2,
    Error = 3
}

public sealed record SettingsSearchEntry(string Title, string Subtitle, string TabKey, string TabLabel, string Keywords);

/// <summary>
/// Dedicated ViewModel for SettingsWindow covering all 6 left-navigation tabs:
/// 03 General & Rules, 20 Hotkeys, Filters & Privacy, LAN Sync & Encryption, 05 Appearance, 06 Storage & Maintenance.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    public static readonly string[] OrderedTabKeys =
    [
        "general",
        "hotkeys",
        "privacy",
        "lan",
        "appearance",
        "storage"
    ];

    private readonly IClipboardHistoryService _historyService;
    private readonly ILanSyncService _lanSyncService;
    private readonly IDataTransferService _dataTransferService;
    private readonly IStartupRegistrationService _startupService;
    private readonly IGlobalHotkeyService? _hotkeyService;
    private readonly ILoggingControlService _loggingControl;
    private readonly IUrlPreviewService _urlPreviewService;
    private readonly ResolvedStoragePaths _storagePaths;
    private readonly Func<Task<GlobalHotkeySyncSnapshot>>? _syncGlobalHotkeysAsync;
    private int _activeHotkeyConflictCount;
    private bool _primaryHotkeyConflict;
    private bool _workbenchHotkeyConflict;
    private bool _plainTextHotkeyConflict;
    private bool _pauseCaptureHotkeyConflict;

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
        "general" => "全局设置 · 常规与规则",
        "hotkeys" => "全局设置 · 快捷键与热键",
        "privacy" => "全局设置 · 监听过滤与隐私",
        "lan" => "全局设置 · 局域网同步与加密",
        "appearance" => "全局设置 · 外观与快捷弹窗",
        "storage" => "全局设置 · 存储配额与清理",
        _ => "全局设置与规则中心"
    };

    public string AppVersionLabel { get; } = AppVersionHelper.BuildSettingsHeaderVersionLabel();

    // --- Cross-Tab Settings Command Search (G-ENH-3) ---
    private static readonly SettingsSearchEntry[] AllSearchableSettings =
    [
        new("随 Windows 开机自启", "系统登录自动启动与路径自检", "general", "常规与规则", "开机 自启 startup launch windows"),
        new("启动时静默最小化到托盘", "后台常驻与托盘最近 3 条剪辑", "general", "常规与规则", "托盘 最小化 tray minimized recent"),
        new("自动去重并置顶相同复制", "重复内容合并更新与保留副本策略", "general", "常规与规则", "去重 置顶 deduplicate duplicate promote"),
        new("托盘左键单击行为", "托盘面板 / 快捷粘贴 / 主工作台切换", "general", "常规与规则", "托盘 左键 click tray action"),
        new("自动归组规则 (Auto-Rules)", "JSON / 正则 / URL / 来源应用自动分类与沙盒测试", "general", "常规与规则", "规则 自动归组 auto rule regex json url sandbox"),
        new("全局热键与快捷键方案", "呼出快捷粘贴、主窗口、纯文本粘贴、暂停监听", "hotkeys", "快捷键与热键", "快捷键 热键 hotkey preset shortcut keycap"),
        new("窗口内快捷键与单按数字键", "Ctrl+1..9、Shift+Enter、Space、Ctrl+M/P、Win 键", "hotkeys", "快捷键与热键", "窗口内 数字键 win key single digit merge pin"),
        new("忽略敏感进程名单", "密码管理器与远程桌面自动屏蔽捕获", "privacy", "监听过滤与隐私", "隐私 忽略 进程 密码 1password keepass bitwarden privacy ignore"),
        new("模拟粘贴与延迟设置", "自动粘贴、纯文本默认粘贴、焦点还原延迟 ms", "privacy", "监听过滤与隐私", "模拟粘贴 延迟 纯文本 paste delay plain text"),
        new("按应用定制粘贴快捷键", "Windows Terminal / PuTTY / Alacritty 终端适配", "privacy", "监听过滤与隐私", "终端 粘贴规则 terminal putty alacritty shift+insert ctrl+shift+v"),
        new("URL 链接预览与外网隐私策略", "按需加载、敏感参数跳过、SSRF 私网防护、忽略域名黑名单", "privacy", "监听过滤与隐私", "url 链接 预览 隐私 ssrf 内网 黑名单 域名 link preview privacy domain"),
        new("局域网端到端加密同步", "TCP 端口、共享密钥、短配对码、设备白名单", "lan", "局域网同步与加密", "局域网 同步 端口 加密 密钥 配对 防火墙 lan sync port key peer"),
        new("主题模式与强调色", "浅色 / 深色 / 跟随系统、强调色与系统色同步", "appearance", "外观与快捷弹窗", "外观 主题 深色 浅色 强调色 颜色 theme dark light accent color"),
        new("窗口材质与透明度", "Mica 云母、Acrylic 亚克力、纯色与透明滑块", "appearance", "外观与快捷弹窗", "材质 透明 mica acrylic solid opacity blur"),
        new("字体与列表行距", "界面字体、等宽字体、字号与紧凑/标准/舒适密度", "appearance", "外观与快捷弹窗", "字体 字号 密度 font mono density"),
        new("快捷弹窗弹出位置", "跟随光标 Caret / 鼠标 / 屏幕居中 / 记忆位置", "appearance", "外观与快捷弹窗", "位置 光标 弹出 气泡 caret cursor position hover"),
        new("LaTeX 数学公式渲染", "公式预览、无定界符裸公式识别、字号、DPI 清晰度与透明底导出", "appearance", "外观与快捷弹窗", "latex 数学 公式 渲染 字号 dpi png transparent math formula"),
        new("历史上限与自动过期", "最大条目数、过期天数、单条剪辑大小配额", "storage", "存储配额与清理", "存储 上限 过期 大小 配额 quota expire max size"),
        new("URL 预览缓存配额与清理", "预览缓存有效期、空间上限 MB 与一键清空缓存", "storage", "存储配额与清理", "url 预览 缓存 清理 配额 ttl mb cache clear"),
        new("数据库压缩、迁移与备份", "VACUUM、.ncbak 备份恢复、清空非置顶", "storage", "存储配额与清理", "数据库 压缩 迁移 备份 清理 vacuum backup ncbak sqlite"),
        new("诊断与运行日志", "日志级别、结构化 .clef 日志、脱敏诊断包导出", "storage", "存储配额与清理", "日志 诊断 排障 log debug trace diagnostics")
    ];

    public ObservableCollection<SettingsSearchEntry> SettingsSearchResults { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearchingSettings))]
    [NotifyPropertyChangedFor(nameof(HasSettingsSearchResults))]
    private string _settingsSearchQuery = string.Empty;

    public bool IsSearchingSettings => !string.IsNullOrWhiteSpace(SettingsSearchQuery);
    public bool HasSettingsSearchResults => SettingsSearchResults.Count > 0;

    partial void OnSettingsSearchQueryChanged(string value)
    {
        SettingsSearchResults.Clear();
        var q = value?.Trim();
        if (string.IsNullOrWhiteSpace(q))
        {
            OnPropertyChanged(nameof(HasSettingsSearchResults));
            return;
        }

        var tokens = q.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var entry in AllSearchableSettings)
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

        OnPropertyChanged(nameof(HasSettingsSearchResults));
    }

    [RelayCommand]
    private void JumpToSearchResult(SettingsSearchEntry? entry)
    {
        if (entry is null) return;
        SelectTab(entry.TabKey);
        SettingsSearchQuery = string.Empty;
        SetStatus($"已定位至「{entry.TabLabel} · {entry.Title}」", SettingsStatusSeverity.Info);
    }

    [RelayCommand]
    private void ClearSettingsSearch()
    {
        SettingsSearchQuery = string.Empty;
    }

    // --- Tab 1: General & Rules (Screen 03) ---
    [ObservableProperty] private bool _launchAtStartup;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStartupToggleEnabled))]
    [NotifyPropertyChangedFor(nameof(HasStartupStateWarning))]
    [NotifyPropertyChangedFor(nameof(IsStartupPathMismatch))]
    [NotifyPropertyChangedFor(nameof(StartupStateBadgeText))]
    [NotifyPropertyChangedFor(nameof(StartupStateHintText))]
    private StartupRegistrationState _startupState = StartupRegistrationState.Disabled;

    public bool IsStartupToggleEnabled => StartupState != StartupRegistrationState.Unsupported;
    public bool HasStartupStateWarning => StartupState is StartupRegistrationState.DisabledByTaskManager or StartupRegistrationState.PathMismatch;
    public bool IsStartupPathMismatch => StartupState == StartupRegistrationState.PathMismatch;

    public string StartupStateBadgeText => StartupState switch
    {
        StartupRegistrationState.DisabledByTaskManager => "任务管理器已禁用",
        StartupRegistrationState.PathMismatch => "路径已变更",
        StartupRegistrationState.Unsupported => "当前系统不支持",
        _ => string.Empty
    };

    public string StartupStateHintText => StartupState switch
    {
        StartupRegistrationState.DisabledByTaskManager => "Windows 任务管理器「启动应用」已禁用 NetClip，请开启开关并保存以尝试恢复。",
        StartupRegistrationState.PathMismatch => "检测到程序目录已移动，注册表开机自启仍指向旧路径，点击右侧按钮一键修复。",
        StartupRegistrationState.Unsupported => "当前操作系统暂不支持自动写入开机自启项。",
        _ => "系统登录时自动后台启动并静默驻留任务栏托盘。"
    };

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

    // --- Tab 1: Auto-Classification Rules Center (G-P0-1) ---
    public ObservableCollection<AutoRuleViewModel> AutoRules { get; } = new();
    public ObservableCollection<ClipGroup> AvailableGroups { get; } = new();

    public IReadOnlyList<string> AutoRuleConditionOptions { get; } =
    [
        "内容为有效 JSON",
        "正则表达式匹配",
        "URL 包含关键词",
        "来源应用进程名"
    ];

    public string AutoRulesSummaryText => AutoRules.Count == 0
        ? "暂无自动归组规则"
        : $"已启用 {AutoRules.Count(r => r.IsEnabled)} / {AutoRules.Count} 条自动归组规则";

    public bool HasAutoRules => AutoRules.Count > 0;

    [ObservableProperty] private bool _isAutoRuleEditorOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoRuleEditorTitle))]
    [NotifyPropertyChangedFor(nameof(AutoRuleSubmitButtonText))]
    private long? _editingAutoRuleId;

    public string AutoRuleEditorTitle => EditingAutoRuleId.HasValue ? "编辑自动归组规则" : "新建自动归组规则";
    public string AutoRuleSubmitButtonText => EditingAutoRuleId.HasValue ? "保存规则修改" : "添加规则";

    [ObservableProperty] private string _newAutoRuleName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAutoRulePatternVisible))]
    [NotifyPropertyChangedFor(nameof(IsAutoRuleSourceAppVisible))]
    [NotifyPropertyChangedFor(nameof(AutoRulePatternPlaceholder))]
    [NotifyPropertyChangedFor(nameof(AutoRulePatternValidationError))]
    [NotifyPropertyChangedFor(nameof(HasAutoRulePatternError))]
    private int _selectedAutoRuleConditionIndex = 1; // Default Regex

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoRulePatternValidationError))]
    [NotifyPropertyChangedFor(nameof(HasAutoRulePatternError))]
    private string _newAutoRulePattern = string.Empty;

    [ObservableProperty] private string _newAutoRuleSourceAppFilter = string.Empty;
    [ObservableProperty] private ClipGroup? _selectedAutoRuleTargetGroup;

    public bool IsAutoRulePatternVisible => SelectedAutoRuleConditionIndex != (int)AutoRuleConditionType.Json;
    public bool IsAutoRuleSourceAppVisible => SelectedAutoRuleConditionIndex != (int)AutoRuleConditionType.SourceApp;

    public string AutoRulePatternPlaceholder => (AutoRuleConditionType)Math.Clamp(SelectedAutoRuleConditionIndex, 0, 3) switch
    {
        AutoRuleConditionType.Regex => "输入正则表达式，例如 ^(docker|kubectl|git)\\s+",
        AutoRuleConditionType.UrlContains => "输入 URL 关键词，例如 github.com 或 docs.microsoft.com",
        AutoRuleConditionType.SourceApp => "输入进程名关键词，例如 Code、Cursor、WindowsTerminal",
        _ => string.Empty
    };

    public string AutoRulePatternValidationError
    {
        get
        {
            var cond = (AutoRuleConditionType)Math.Clamp(SelectedAutoRuleConditionIndex, 0, 3);
            if (cond != AutoRuleConditionType.Regex || string.IsNullOrWhiteSpace(NewAutoRulePattern))
            {
                return string.Empty;
            }

            try
            {
                _ = new Regex(NewAutoRulePattern.Trim(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
                return string.Empty;
            }
            catch (ArgumentException ex)
            {
                return $"正则表达式语法错误：{ex.Message}";
            }
        }
    }

    public bool HasAutoRulePatternError => !string.IsNullOrEmpty(AutoRulePatternValidationError);

    // --- Auto-Rules Live Test Sandbox (G-ENH-1) ---
    [ObservableProperty] private bool _isRuleSandboxOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RuleSandboxResultText))]
    [NotifyPropertyChangedFor(nameof(RuleSandboxHasMatch))]
    private string _ruleSandboxSampleText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RuleSandboxResultText))]
    [NotifyPropertyChangedFor(nameof(RuleSandboxHasMatch))]
    private string _ruleSandboxSourceApp = string.Empty;

    public bool RuleSandboxHasMatch => EvaluateRuleSandbox() is not null;

    public string RuleSandboxResultText
    {
        get
        {
            if (string.IsNullOrWhiteSpace(RuleSandboxSampleText) && string.IsNullOrWhiteSpace(RuleSandboxSourceApp))
            {
                return "输入一段样例文本（如 JSON、命令或 URL）及可选来源进程名，即可实时预览命中结果。";
            }

            var matched = EvaluateRuleSandbox();
            return matched is not null
                ? $"✓ 命中规则「{matched.Name}」（优先级 #{matched.Priority}）→ 自动归入分组「{matched.TargetGroupName}」"
                : "未命中任何已启用的自动归组规则（将保留在默认全部历史中）。";
        }
    }

    private AutoRule? EvaluateRuleSandbox()
    {
        if (AutoRules.Count == 0 ||
            (string.IsNullOrWhiteSpace(RuleSandboxSampleText) && string.IsNullOrWhiteSpace(RuleSandboxSourceApp)))
        {
            return null;
        }

        var payload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = RuleSandboxSampleText,
            SourceApp = string.IsNullOrWhiteSpace(RuleSandboxSourceApp) ? null : RuleSandboxSourceApp.Trim()
        };
        var kind = SemanticClassifier.Classify(ClipboardContentType.Text, payload.TextContent);
        var enabledRules = AutoRules.Select(r => r.Model).Where(r => r.IsEnabled).OrderBy(r => r.Priority).ThenBy(r => r.Id).ToArray();
        foreach (var rule in enabledRules)
        {
            if (SemanticClassifier.MatchAutoRule([rule], payload, kind) == rule.TargetGroupId)
            {
                return rule;
            }
        }

        return null;
    }

    [RelayCommand]
    private void ToggleRuleSandbox() => IsRuleSandboxOpen = !IsRuleSandboxOpen;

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
    [ObservableProperty] private string _inWindowQuickRange = HotkeyParser.QuickPasteRangeCtrl;
    [ObservableProperty] private int _selectedInWindowQuickRangeIndex;
    private bool _isSyncingQuickRange;

    public IReadOnlyList<string> QuickPasteRangeOptions { get; } =
    [
        "Ctrl + 1 .. 9",
        "Alt + 1 .. 9",
        "Ctrl + Alt + 1 .. 9",
        "禁用组合键（仅单按数字键）"
    ];

    partial void OnInWindowQuickRangeChanged(string value)
    {
        if (_isSyncingQuickRange) return;
        _isSyncingQuickRange = true;
        try
        {
            var normalized = HotkeyParser.NormalizeQuickPasteRange(value);
            if (!string.Equals(value, normalized, StringComparison.Ordinal))
            {
                InWindowQuickRange = normalized;
            }

            SelectedInWindowQuickRangeIndex = QuickPasteRangeToIndex(normalized);
        }
        finally
        {
            _isSyncingQuickRange = false;
        }
    }

    partial void OnSelectedInWindowQuickRangeIndexChanged(int value)
    {
        if (_isSyncingQuickRange) return;
        _isSyncingQuickRange = true;
        try
        {
            InWindowQuickRange = IndexToQuickPasteRange(value);
        }
        finally
        {
            _isSyncingQuickRange = false;
        }

        if (!_suppressDirtyTracking)
        {
            SelectedHotkeyPresetIndex = 2;
            HotkeyPreset = "Custom";
            UpdateHotkeySummary();
        }
    }

    private static int QuickPasteRangeToIndex(string? range) => HotkeyParser.NormalizeQuickPasteRange(range) switch
    {
        HotkeyParser.QuickPasteRangeAlt => 1,
        HotkeyParser.QuickPasteRangeCtrlAlt => 2,
        HotkeyParser.QuickPasteRangeDisabled => 3,
        _ => 0
    };

    private static string IndexToQuickPasteRange(int index) => index switch
    {
        1 => HotkeyParser.QuickPasteRangeAlt,
        2 => HotkeyParser.QuickPasteRangeCtrlAlt,
        3 => HotkeyParser.QuickPasteRangeDisabled,
        _ => HotkeyParser.QuickPasteRangeCtrl
    };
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

    public bool QuickPasteHotkeyHasConflict => _primaryHotkeyConflict && !string.IsNullOrWhiteSpace(QuickPasteHotkey);
    public bool IsQuickPasteHotkeyOk => !QuickPasteHotkeyHasConflict && !string.IsNullOrWhiteSpace(QuickPasteHotkey);
    public bool IsQuickPasteHotkeyUnbound => string.IsNullOrWhiteSpace(QuickPasteHotkey);

    public bool WorkbenchHotkeyHasConflict => _workbenchHotkeyConflict && !string.IsNullOrWhiteSpace(WorkbenchHotkey);
    public bool IsWorkbenchHotkeyOk => !WorkbenchHotkeyHasConflict && !string.IsNullOrWhiteSpace(WorkbenchHotkey);
    public bool IsWorkbenchHotkeyUnbound => string.IsNullOrWhiteSpace(WorkbenchHotkey);

    public bool PlainTextHotkeyHasConflict => _plainTextHotkeyConflict && !string.IsNullOrWhiteSpace(PlainTextHotkey);
    public bool IsPlainTextHotkeyOk => !PlainTextHotkeyHasConflict && !string.IsNullOrWhiteSpace(PlainTextHotkey);
    public bool IsPlainTextHotkeyUnbound => string.IsNullOrWhiteSpace(PlainTextHotkey);

    public bool PauseCaptureHotkeyHasConflict => _pauseCaptureHotkeyConflict && !string.IsNullOrWhiteSpace(PauseCaptureHotkey);
    public bool IsPauseCaptureHotkeyOk => !PauseCaptureHotkeyHasConflict && !string.IsNullOrWhiteSpace(PauseCaptureHotkey);
    public bool IsPauseCaptureHotkeyUnbound => string.IsNullOrWhiteSpace(PauseCaptureHotkey);

    // --- Tab 3: Privacy, Ignored Apps & Custom Paste Rules ---
    public ObservableCollection<string> IgnoredApps { get; } = new();
    [ObservableProperty] private string _newIgnoredAppText = string.Empty;
    public string IgnoredAppsSummaryText => IgnoredApps.Count > 0
        ? $"已屏蔽 {IgnoredApps.Count} 个敏感进程（{string.Join("、", IgnoredApps.Take(3))}{(IgnoredApps.Count > 3 ? " 等" : string.Empty)}）"
        : "当前未配置自定义忽略进程（仍受 Windows 隐私剪贴板格式保护）";

    public ObservableCollection<AppPasteRuleViewModel> CustomPasteRules { get; } = new();
    [ObservableProperty] private string _newPasteRuleProcessName = string.Empty;
    [ObservableProperty] private int _selectedPasteRuleShortcutIndex = (int)PasteShortcutStyle.ShiftInsert;

    public IReadOnlyList<string> PasteShortcutStyleOptions { get; } =
    [
        "Ctrl + V（标准粘贴）",
        "Shift + Insert（终端推荐）",
        "Ctrl + Shift + V（Windows Terminal）"
    ];

    public string CustomPasteRulesSummaryText => CustomPasteRules.Count > 0
        ? $"已配置 {CustomPasteRules.Count} 条应用专属粘贴快捷键（{string.Join("、", CustomPasteRules.Take(3).Select(r => r.ProcessName))}{(CustomPasteRules.Count > 3 ? " 等" : string.Empty)}）"
        : "全部应用均使用默认 Ctrl+V 模拟粘贴";

    // --- Tab 3: URL Preview & Network Privacy ---
    public IReadOnlyList<string> UrlPreviewFetchModeOptions { get; } =
    [
        "选中条目时按需加载（推荐）",
        "仅手动点击加载",
        "完全禁用（离线模式）"
    ];

    [ObservableProperty] private int _selectedUrlPreviewFetchModeIndex = (int)UrlPreviewFetchMode.OnSelect;
    [ObservableProperty] private bool _urlPreviewSkipSensitiveUrls = true;
    [ObservableProperty] private bool _urlPreviewBlockPrivateNetworks = true;
    [ObservableProperty] private bool _urlPreviewLoadImages = true;
    public ObservableCollection<string> UrlPreviewIgnoredDomains { get; } = new();
    [ObservableProperty] private string _newIgnoredPreviewDomainText = string.Empty;
    public bool HasUrlPreviewIgnoredDomains => UrlPreviewIgnoredDomains.Count > 0;
    public string UrlPreviewIgnoredDomainsSummaryText => UrlPreviewIgnoredDomains.Count > 0
        ? $"已忽略 {UrlPreviewIgnoredDomains.Count} 条预览域名规则"
        : "未添加自定义忽略预览域名（可添加如 *.corp.local、mail.google.com）";

    // --- Tab 4: LAN Sync & Encryption (Screen 03 + Dedicated Tab + Error State C) ---
    public const string AutoDetectLanHostOption = "自动选择最佳物理网卡";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LanPeersSummaryText))]
    [NotifyPropertyChangedFor(nameof(IsLanSharedKeyInvalid))]
    [NotifyPropertyChangedFor(nameof(LanSharedKeyValidationError))]
    private bool _lanSyncEnabled;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LanPeersSummaryText))]
    private int _lanSyncPort = AppSettings.DefaultLanSyncPort;
    [ObservableProperty] private string _lanDeviceName = Environment.MachineName;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LanSharedKeyLength))]
    [NotifyPropertyChangedFor(nameof(LanSharedKeyLengthBadge))]
    [NotifyPropertyChangedFor(nameof(IsLanSharedKeyInvalid))]
    [NotifyPropertyChangedFor(nameof(LanSharedKeyValidationError))]
    private string _lanSharedKey = string.Empty;
    public int LanSharedKeyLength => (LanSharedKey ?? string.Empty).Trim().Length;
    public string LanSharedKeyLengthBadge => $"{LanSharedKeyLength} / ≥{LanCryptoHelper.MinSharedKeyLength}";
    public bool IsLanSharedKeyInvalid => LanSyncEnabled && LanSharedKeyLength < LanCryptoHelper.MinSharedKeyLength;
    public string LanSharedKeyValidationError => IsLanSharedKeyInvalid
        ? $"共享密钥至少需要 {LanCryptoHelper.MinSharedKeyLength} 位非空白字符（当前 {LanSharedKeyLength} 位），请补全或点击「重新生成」。"
        : string.Empty;
    [ObservableProperty] private string _lanKeyFingerprint = "UNSET";
    [ObservableProperty] private bool _lanAutoBroadcastEnabled = true;
    [ObservableProperty] private bool _lanAutoWriteReceivedToClipboard;
    [ObservableProperty] private bool _lanAutoSyncImages = true;
    [ObservableProperty] private int _lanMaxAutoSyncSizeMB = 10;
    [ObservableProperty] private bool _lanRequirePairedPeerWhitelist;
    [ObservableProperty] private bool _lanHeartbeatEnabled = true;
    [ObservableProperty] private string _selectedPreferredLanHost = AutoDetectLanHostOption;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLanHealthyBadgeVisible))]
    private bool _isLanListenerRunning;
    [ObservableProperty] private string _lanListenerStatusText = "未启动监听";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LanSharedKeyToggleLabel))]
    private bool _isLanSharedKeyVisible;
    public string LanSharedKeyToggleLabel => IsLanSharedKeyVisible ? "隐藏" : "显示";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveLanError))]
    [NotifyPropertyChangedFor(nameof(IsLanHealthyBadgeVisible))]
    [NotifyPropertyChangedFor(nameof(ActiveLanErrorMessage))]
    [NotifyPropertyChangedFor(nameof(ActiveLanErrorEndpoint))]
    [NotifyPropertyChangedFor(nameof(ActiveLanErrorCode))]
    [NotifyPropertyChangedFor(nameof(IsActiveLanErrorPortBind))]
    [NotifyPropertyChangedFor(nameof(LanErrorCardHeadline))]
    [NotifyPropertyChangedFor(nameof(LanErrorEndpointPrefix))]
    [NotifyPropertyChangedFor(nameof(LanErrorSecondaryActionLabel))]
    [NotifyPropertyChangedFor(nameof(LanErrorPrimaryActionLabel))]
    private LanSyncErrorState? _activeLanError;
    public bool HasActiveLanError => ActiveLanError is not null;
    public bool IsLanHealthyBadgeVisible => IsLanListenerRunning && !HasActiveLanError;
    public string ActiveLanErrorMessage => ActiveLanError?.ErrorMessage ?? string.Empty;
    public string ActiveLanErrorEndpoint => ActiveLanError?.Endpoint ?? string.Empty;
    public string ActiveLanErrorCode => ActiveLanError?.ErrorCode ?? string.Empty;
    public bool IsActiveLanErrorPortBind =>
        ActiveLanError is not null &&
        (string.Equals(ActiveLanError.ErrorCode, "PORT_BIND_FAILED", StringComparison.OrdinalIgnoreCase) ||
         ActiveLanError.PeerId == 0);
    public string LanErrorCardHeadline => IsActiveLanErrorPortBind
        ? "本地监听端口绑定失败"
        : "无法与对端节点建立加密通道";
    public string LanErrorEndpointPrefix => IsActiveLanErrorPortBind ? "监听地址: " : "对端: ";
    public string LanErrorSecondaryActionLabel => IsActiveLanErrorPortBind ? "切换至随机可用端口" : "核对同步密钥";
    public string LanErrorPrimaryActionLabel => IsActiveLanErrorPortBind ? "重试启动监听" : "立即重试连接";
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
    private bool _suppressDirtyTracking;
    private AppSettings _draftBaseSettings = new();
    private AppSettings _savedSnapshot = new();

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

    // --- Tab 5: LaTeX Math Rendering & Export ---
    [ObservableProperty] private bool _enableLatexPreview = true;
    [ObservableProperty] private bool _autoDetectBareLatex = true;
    [ObservableProperty] private int _latexDefaultFontSize = 18;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLatexDpi1x))]
    [NotifyPropertyChangedFor(nameof(IsLatexDpi2x))]
    [NotifyPropertyChangedFor(nameof(IsLatexDpi3x))]
    [NotifyPropertyChangedFor(nameof(IsLatexDpi4x))]
    private int _latexExportDpiScale = 2;
    [ObservableProperty] private bool _latexExportTransparentBackground;

    public bool IsLatexDpi1x => LatexExportDpiScale == 1;
    public bool IsLatexDpi2x => LatexExportDpiScale == 2;
    public bool IsLatexDpi3x => LatexExportDpiScale == 3;
    public bool IsLatexDpi4x => LatexExportDpiScale == 4;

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
    [ObservableProperty] private int _urlPreviewCacheTtlDays = 7;
    [ObservableProperty] private int _urlPreviewMaxCacheMB = 50;
    [ObservableProperty] private string _urlPreviewCacheSummaryDisplay = "URL 预览缓存: 0 条 · 0 B";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusBanner))]
    private string _statusBannerText = string.Empty;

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
        ILoggingControlService? loggingControl = null,
        bool primaryHotkeyConflict = false,
        bool workbenchHotkeyConflict = false,
        bool plainTextHotkeyConflict = false,
        bool pauseCaptureHotkeyConflict = false,
        IUrlPreviewService? urlPreviewService = null,
        Func<Task<GlobalHotkeySyncSnapshot>>? syncGlobalHotkeysAsync = null)
    {
        _historyService = historyService;
        _lanSyncService = lanSyncService;
        _dataTransferService = dataTransferService;
        _startupService = startupService;
        _storagePaths = storagePaths;
        _hotkeyService = hotkeyService;
        _syncGlobalHotkeysAsync = syncGlobalHotkeysAsync;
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

        IgnoredApps.CollectionChanged += (_, _) => RecomputeDirtyState();
        CustomPasteRules.CollectionChanged += (_, _) => RecomputeDirtyState();
        UrlPreviewIgnoredDomains.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasUrlPreviewIgnoredDomains));
            OnPropertyChanged(nameof(UrlPreviewIgnoredDomainsSummaryText));
            RecomputeDirtyState();
        };

        LoadFromSettings(_historyService.CurrentSettings, updateSavedSnapshot: true);
    }

    private static readonly HashSet<string> DirtyTrackedPropertyNames = new(StringComparer.Ordinal)
    {
        nameof(LaunchAtStartup),
        nameof(StartMinimizedToTray),
        nameof(ShowRecentClipsInTray),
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
        nameof(MonoFontFamily),
        nameof(ListFontSize),
        nameof(RowDensity),
        nameof(WindowPositionIndex),
        nameof(AutoHideQuickPasteAfterPaste),
        nameof(HoverBubblePreviewEnabled),
        nameof(TrayBadgeAndSoundEnabled),
        nameof(MaxHistoryItems),
        nameof(AutoExpireDays),
        nameof(MaxClipSizeMB),
        nameof(AutoCompressLargeImages),
        nameof(SelectedLogLevelIndex),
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
        nameof(UrlPreviewMaxCacheMB)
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

        var dirty = !AppSettingsSanitizer.AreEquivalent(BuildSettingsDraft(), _savedSnapshot);
        HasUnsavedChanges = dirty;
        if (!dirty && IsConfirmingDiscardChanges)
        {
            IsConfirmingDiscardChanges = false;
        }
    }

    public void RefreshStartupState()
    {
        StartupState = _startupService.GetStartupState();
    }

    [RelayCommand]
    private void RepairStartupRegistration()
    {
        var ok = _startupService.SetLaunchAtStartup(true);
        RefreshStartupState();
        if (ok)
        {
            LaunchAtStartup = true;
            SetStatus("已修复开机自启注册表路径指向当前程序位置。", SettingsStatusSeverity.Success);
        }
        else
        {
            SetStatus("无法更新开机自启注册表（可能处于开发模式 dotnet.exe 运行或权限受限）。", SettingsStatusSeverity.Error);
        }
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
        await RefreshUrlPreviewCacheStatsAsync();

        var peers = await _lanSyncService.GetPeersAsync();
        LanPeers.Clear();
        foreach (var peer in peers)
        {
            LanPeers.Add(peer);
        }

        RefreshAvailableLanHosts();
        SyncLanRuntimeStatus();

        RecentLanTransferLogs.Clear();
        foreach (var log in _lanSyncService.GetRecentTransferLogs().Take(15))
        {
            RecentLanTransferLogs.Add(log);
        }

        OnPropertyChanged(nameof(HasRecentLanTransferLogs));
        RefreshLogStorageSummary();
        RefreshStartupState();
        await RefreshAutoRulesAsync();
    }

    public void UpdateHotkeyConflictState(
        bool primaryConflict,
        bool workbenchConflict,
        bool plainTextConflict,
        bool pauseCaptureConflict,
        int? explicitConflictCount = null)
    {
        _primaryHotkeyConflict = primaryConflict;
        _workbenchHotkeyConflict = workbenchConflict;
        _plainTextHotkeyConflict = plainTextConflict;
        _pauseCaptureHotkeyConflict = pauseCaptureConflict;
        var computed = (primaryConflict ? 1 : 0) +
                       (workbenchConflict ? 1 : 0) +
                       (plainTextConflict ? 1 : 0) +
                       (pauseCaptureConflict ? 1 : 0);
        _activeHotkeyConflictCount = explicitConflictCount.HasValue
            ? Math.Max(Math.Max(0, explicitConflictCount.Value), computed)
            : computed;
        NotifyHotkeyStringsChanged();
        UpdateHotkeySummary();
    }

    public void SyncLanRuntimeStatus()
    {
        IsLanListenerRunning = _lanSyncService.IsRunning;
        var effectiveHost = ResolveEffectivePairingHost();
        LanListenerStatusText = _lanSyncService.IsRunning
            ? $"监听运行中 · {effectiveHost}:{_lanSyncService.ListenPort} (v3 ECDHE-PSK)"
            : (_lanSyncService.LastError?.ErrorCode == "PORT_BIND_FAILED"
                ? $"端口绑定失败 (:{_lanSyncService.ListenPort})"
                : "未启动监听");
        ActiveLanError = _lanSyncService.LastError;
        OnPropertyChanged(nameof(HasActiveLanError));
        OnPropertyChanged(nameof(IsLanHealthyBadgeVisible));
        OnPropertyChanged(nameof(LanPeersSummaryText));
    }

    public async Task RefreshAutoRulesAsync()
    {
        var groups = await _historyService.GetGroupsAsync();
        var rules = await _historyService.GetAutoRulesAsync();

        var previousGroupId = SelectedAutoRuleTargetGroup?.Id;
        AvailableGroups.Clear();
        foreach (var group in groups)
        {
            AvailableGroups.Add(group);
        }

        SelectedAutoRuleTargetGroup = AvailableGroups.FirstOrDefault(g => g.Id == previousGroupId)
                                      ?? AvailableGroups.FirstOrDefault();

        AutoRules.Clear();
        foreach (var rule in rules)
        {
            AutoRules.Add(new AutoRuleViewModel(rule));
        }

        OnPropertyChanged(nameof(AutoRulesSummaryText));
        OnPropertyChanged(nameof(HasAutoRules));
        OnPropertyChanged(nameof(RuleSandboxResultText));
        OnPropertyChanged(nameof(RuleSandboxHasMatch));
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

    public void LoadFromSettings(AppSettings s, bool updateSavedSnapshot = false)
    {
        var sanitized = AppSettingsSanitizer.Sanitize(s);
        _draftBaseSettings = sanitized;
        _suppressLivePreview = true;
        _suppressDirtyTracking = true;
        try
        {
        RefreshStartupState();
        LaunchAtStartup = StartupState switch
        {
            StartupRegistrationState.Unsupported => false,
            StartupRegistrationState.Enabled => true,
            _ => sanitized.LaunchAtStartup
        };
        StartMinimizedToTray = sanitized.StartMinimizedToTray;
        ShowRecentClipsInTray = sanitized.ShowRecentClipsInTray;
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

        OnPropertyChanged(nameof(IgnoredAppsSummaryText));

        CustomPasteRules.Clear();
        foreach (var rule in sanitized.CustomPasteRules)
        {
            CustomPasteRules.Add(new AppPasteRuleViewModel(rule));
        }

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
        UiFontFamily = sanitized.UiFontFamily;
        MonoFontFamily = sanitized.MonoFontFamily;
        ListFontSize = sanitized.ListFontSize;
        RowDensity = sanitized.RowDensity;
        WindowPositionIndex = Math.Clamp((int)sanitized.WindowPositionMode, 0, SpawnPositionOptions.Count - 1);
        AutoHideQuickPasteAfterPaste = sanitized.AutoHideQuickPasteAfterPaste;
        HoverBubblePreviewEnabled = sanitized.HoverBubblePreviewEnabled;
        TrayBadgeAndSoundEnabled = sanitized.TrayBadgeAndSoundEnabled;

        EnableLatexPreview = sanitized.EnableLatexPreview;
        AutoDetectBareLatex = sanitized.AutoDetectBareLatex;
        LatexDefaultFontSize = sanitized.LatexDefaultFontSize;
        LatexExportDpiScale = sanitized.LatexExportDpiScale;
        LatexExportTransparentBackground = sanitized.LatexExportTransparentBackground;

        MaxHistoryItems = sanitized.MaxHistoryItems;
        AutoExpireDays = sanitized.AutoExpireDays;
        MaxClipSizeMB = sanitized.MaxClipSizeMB;
        AutoCompressLargeImages = sanitized.AutoCompressLargeImages;
        UrlPreviewCacheTtlDays = sanitized.UrlPreviewCacheTtlDays;
        UrlPreviewMaxCacheMB = sanitized.UrlPreviewMaxCacheMB;
        DatabaseFilePath = _storagePaths.DatabasePath;

        SelectedLogLevelIndex = Math.Clamp((int)sanitized.LogLevel, 0, LogLevelOptions.Count - 1);
        AutoRevertDebugLogAfter30Min = sanitized.AutoRevertDebugLogAfter30Min;
        EnableStructuredJsonLog = sanitized.EnableStructuredJsonLog;
        RefreshLogStorageSummary();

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
    }

    partial void OnLanSharedKeyChanged(string value)
    {
        LanKeyFingerprint = _lanSyncService.ComputeKeyFingerprint(value ?? string.Empty);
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
        OnPropertyChanged(nameof(QuickPasteHotkeyHasConflict));
        OnPropertyChanged(nameof(IsQuickPasteHotkeyOk));
        OnPropertyChanged(nameof(IsQuickPasteHotkeyUnbound));
        OnPropertyChanged(nameof(WorkbenchHotkeyHasConflict));
        OnPropertyChanged(nameof(IsWorkbenchHotkeyOk));
        OnPropertyChanged(nameof(IsWorkbenchHotkeyUnbound));
        OnPropertyChanged(nameof(PlainTextHotkeyHasConflict));
        OnPropertyChanged(nameof(IsPlainTextHotkeyOk));
        OnPropertyChanged(nameof(IsPlainTextHotkeyUnbound));
        OnPropertyChanged(nameof(PauseCaptureHotkeyHasConflict));
        OnPropertyChanged(nameof(IsPauseCaptureHotkeyOk));
        OnPropertyChanged(nameof(IsPauseCaptureHotkeyUnbound));
    }

    [RelayCommand]
    private void SelectTab(string tabKey)
    {
        ActiveTab = tabKey;
        RecordingActionKey = null;
        ConfirmingClearUnpinned = false;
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

    [RelayCommand]
    private void EditHotkeyFromOverview(string actionKey)
    {
        ActiveTab = "hotkeys";
        HotkeySearchText = string.Empty;
        ConfirmingClearUnpinned = false;
        RecordingActionKey = actionKey;
        SetStatus("请按下新的组合键以绑定热键，按 Esc 取消录制。", SettingsStatusSeverity.Info);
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

        var actionKey = RecordingActionKey;
        if (string.IsNullOrWhiteSpace(gesture))
        {
            RecordingActionKey = null;
            return;
        }

        if (actionKey is "quick_paste" or "workbench" or "plain_text" or "pause_capture")
        {
            if (!HotkeyParser.TryParseGesture(gesture, out var newMods, out var newKey))
            {
                SetStatus("无法识别该组合键，请重新录制或按 Esc 取消。", SettingsStatusSeverity.Warning);
                return;
            }

            var canonicalGesture = HotkeyParser.FormatGesture(newMods, newKey);
            var duplicateGlobal = FindDuplicateGlobalHotkeyLabel(actionKey, newMods, newKey);
            if (duplicateGlobal is not null)
            {
                RecordingActionKey = null;
                SetStatus(
                    $"热键 {FormatSpaced(canonicalGesture)} 已被「{duplicateGlobal}」使用，请更换其他组合键或先清除原绑定。",
                    SettingsStatusSeverity.Warning);
                return;
            }

            switch (actionKey)
            {
                case "quick_paste": QuickPasteHotkey = canonicalGesture; break;
                case "workbench": WorkbenchHotkey = canonicalGesture; break;
                case "plain_text": PlainTextHotkey = canonicalGesture; break;
                case "pause_capture": PauseCaptureHotkey = canonicalGesture; break;
            }
        }
        else if (actionKey == "in_quick")
        {
            InWindowQuickRange = HotkeyParser.NormalizeQuickPasteRange(gesture);
        }
        else
        {
            if (!InWindowShortcutMatcher.TryParse(gesture, out _, out _))
            {
                SetStatus("无法识别该窗口内快捷键，请重新录制或按 Esc 取消。", SettingsStatusSeverity.Warning);
                return;
            }

            if (InWindowShortcutMatcher.TryGetReservedShortcutConflict(gesture, InWindowQuickRange, out var reservedName))
            {
                RecordingActionKey = null;
                SetStatus(
                    $"快捷键 {FormatSpaced(gesture)} 为窗口内置保留快捷键（{reservedName}），不可覆盖，请更换其他组合键。",
                    SettingsStatusSeverity.Warning);
                return;
            }

            var duplicateInWindow = FindDuplicateInWindowShortcutLabel(actionKey, gesture);
            if (duplicateInWindow is not null)
            {
                RecordingActionKey = null;
                SetStatus(
                    $"窗口内快捷键 {FormatSpaced(gesture)} 已被「{duplicateInWindow}」使用，请更换其他按键。",
                    SettingsStatusSeverity.Warning);
                return;
            }

            switch (actionKey)
            {
                case "in_plain": InWindowPlainPaste = FormatSpaced(gesture); break;
                case "in_lightbox": InWindowLightbox = FormatSpaced(gesture); break;
                case "in_merge": InWindowMergePaste = FormatSpaced(gesture); break;
                case "in_pin": InWindowPin = FormatSpaced(gesture); break;
            }
        }

        RecordingActionKey = null;
        SelectedHotkeyPresetIndex = 2;
        HotkeyPreset = "Custom";
        NotifyHotkeyStringsChanged();
        UpdateHotkeySummary();
    }

    private string? FindDuplicateGlobalHotkeyLabel(string excludeActionKey, HotkeyModifiers targetMods, string targetKey)
    {
        var entries = new (string Key, string Label, string Gesture)[]
        {
            ("quick_paste", "呼出快捷粘贴弹窗", QuickPasteHotkey),
            ("workbench", "打开完整管理主窗口", WorkbenchHotkey),
            ("plain_text", "纯文本粘贴最近剪辑", PlainTextHotkey),
            ("pause_capture", "全局暂停 / 恢复监听", PauseCaptureHotkey)
        };

        foreach (var entry in entries)
        {
            if (string.Equals(entry.Key, excludeActionKey, StringComparison.Ordinal)) continue;
            if (HotkeyParser.TryParseGesture(entry.Gesture, out var mods, out var key) &&
                mods == targetMods &&
                string.Equals(key, targetKey, StringComparison.OrdinalIgnoreCase))
            {
                return entry.Label;
            }
        }

        return null;
    }

    private string? FindDuplicateInWindowShortcutLabel(string excludeActionKey, string targetGesture)
    {
        var entries = new (string Key, string Label, string Gesture)[]
        {
            ("in_plain", "纯文本粘贴当前选中项", InWindowPlainPaste),
            ("in_lightbox", "图片大图预览 / OCR", InWindowLightbox),
            ("in_merge", "合并粘贴多选条目", InWindowMergePaste),
            ("in_pin", "置顶 / 取消置顶", InWindowPin)
        };

        foreach (var entry in entries)
        {
            if (string.Equals(entry.Key, excludeActionKey, StringComparison.Ordinal)) continue;
            if (InWindowShortcutMatcher.AreSameGesture(entry.Gesture, targetGesture))
            {
                return entry.Label;
            }
        }

        return null;
    }

    private bool TryValidateDuplicateHotkeys(AppSettings draft, out string errorMessage)
    {
        var globals = new (string Label, HotkeyModifiers Mods, string Key)[]
        {
            ("呼出快捷粘贴弹窗", draft.HotkeyModifiers, draft.HotkeyKey),
            ("打开完整管理主窗口", draft.WorkbenchHotkeyModifiers, draft.WorkbenchHotkeyKey),
            ("纯文本粘贴最近剪辑", draft.PlainTextPasteHotkeyModifiers, draft.PlainTextPasteHotkeyKey),
            ("全局暂停 / 恢复监听", draft.PauseCaptureHotkeyModifiers, draft.PauseCaptureHotkeyKey)
        };

        for (var i = 0; i < globals.Length; i++)
        {
            if (globals[i].Mods == HotkeyModifiers.None || string.IsNullOrWhiteSpace(globals[i].Key)) continue;
            for (var j = i + 1; j < globals.Length; j++)
            {
                if (globals[j].Mods == HotkeyModifiers.None || string.IsNullOrWhiteSpace(globals[j].Key)) continue;
                if (globals[i].Mods == globals[j].Mods &&
                    string.Equals(globals[i].Key, globals[j].Key, StringComparison.OrdinalIgnoreCase))
                {
                    var display = FormatSpaced(HotkeyParser.FormatGesture(globals[i].Mods, globals[i].Key));
                    errorMessage = $"全局热键冲突：「{globals[i].Label}」与「{globals[j].Label}」绑定了相同热键 {display}，请修改后再保存。";
                    return false;
                }
            }
        }

        var inWindows = new (string Label, string Gesture)[]
        {
            ("纯文本粘贴当前选中项", draft.InWindowPlainPasteShortcut),
            ("图片大图预览 / OCR", draft.InWindowLightboxShortcut),
            ("合并粘贴多选条目", draft.InWindowMergePasteShortcut),
            ("置顶 / 取消置顶", draft.InWindowPinShortcut)
        };

        for (var i = 0; i < inWindows.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(inWindows[i].Gesture)) continue;
            for (var j = i + 1; j < inWindows.Length; j++)
            {
                if (string.IsNullOrWhiteSpace(inWindows[j].Gesture)) continue;
                if (InWindowShortcutMatcher.AreSameGesture(inWindows[i].Gesture, inWindows[j].Gesture))
                {
                    errorMessage = $"窗口内快捷键冲突：「{inWindows[i].Label}」与「{inWindows[j].Label}」使用了相同按键 {FormatSpaced(inWindows[i].Gesture)}，请修改后再保存。";
                    return false;
                }
            }
        }

        errorMessage = string.Empty;
        return true;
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
        var defaults = new AppSettings().WithHotkeyPreset("NetClip");
        SelectedHotkeyPresetIndex = 0;
        HotkeyPreset = defaults.HotkeyPreset;
        QuickPasteHotkey = HotkeyParser.FormatGesture(defaults.HotkeyModifiers, defaults.HotkeyKey);
        WorkbenchHotkey = HotkeyParser.FormatGesture(defaults.WorkbenchHotkeyModifiers, defaults.WorkbenchHotkeyKey);
        PlainTextHotkey = HotkeyParser.FormatGesture(defaults.PlainTextPasteHotkeyModifiers, defaults.PlainTextPasteHotkeyKey);
        PauseCaptureHotkey = HotkeyParser.FormatGesture(defaults.PauseCaptureHotkeyModifiers, defaults.PauseCaptureHotkeyKey);
        InWindowQuickRange = defaults.InWindowQuickPasteRange;
        InWindowPlainPaste = FormatSpaced(defaults.InWindowPlainPasteShortcut);
        InWindowLightbox = FormatSpaced(defaults.InWindowLightboxShortcut);
        InWindowMergePaste = FormatSpaced(defaults.InWindowMergePasteShortcut);
        InWindowPin = FormatSpaced(defaults.InWindowPinShortcut);
        SingleDigitQuickPaste = defaults.SingleDigitQuickPaste;
        AllowWinKeyModifier = defaults.AllowWinKeyModifier;
        RecordingActionKey = null;
        NotifyHotkeyStringsChanged();
        UpdateHotkeySummary();
        SetStatus("已恢复 NetClip 默认全局热键、窗口内快捷键与高级按键开关。", SettingsStatusSeverity.Success);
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

    // --- Auto-Rules CRUD Commands (G-P0-1) ---

    [RelayCommand]
    private void BeginCreateAutoRule()
    {
        EditingAutoRuleId = null;
        NewAutoRuleName = string.Empty;
        SelectedAutoRuleConditionIndex = (int)AutoRuleConditionType.Regex;
        NewAutoRulePattern = string.Empty;
        NewAutoRuleSourceAppFilter = string.Empty;
        if (SelectedAutoRuleTargetGroup is null && AvailableGroups.Count > 0)
        {
            SelectedAutoRuleTargetGroup = AvailableGroups[0];
        }

        IsAutoRuleEditorOpen = true;
    }

    [RelayCommand]
    private void BeginEditAutoRule(AutoRuleViewModel? ruleVm)
    {
        if (ruleVm is null) return;
        EditingAutoRuleId = ruleVm.Id;
        NewAutoRuleName = ruleVm.Name;
        SelectedAutoRuleConditionIndex = Math.Clamp((int)ruleVm.ConditionType, 0, AutoRuleConditionOptions.Count - 1);
        NewAutoRulePattern = ruleVm.Pattern;
        NewAutoRuleSourceAppFilter = ruleVm.SourceAppFilter ?? string.Empty;
        SelectedAutoRuleTargetGroup = AvailableGroups.FirstOrDefault(g => g.Id == ruleVm.TargetGroupId)
                                      ?? AvailableGroups.FirstOrDefault();
        IsAutoRuleEditorOpen = true;
    }

    [RelayCommand]
    private void CancelAutoRuleEditor()
    {
        IsAutoRuleEditorOpen = false;
        EditingAutoRuleId = null;
    }

    [RelayCommand]
    private async Task SaveAutoRuleAsync()
    {
        var name = NewAutoRuleName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name))
        {
            StatusBannerText = "请填写自动归组规则名称。";
            return;
        }

        if (SelectedAutoRuleTargetGroup is null)
        {
            StatusBannerText = "请选择规则命中后的目标分组。";
            return;
        }

        var condition = (AutoRuleConditionType)Math.Clamp(SelectedAutoRuleConditionIndex, 0, 3);
        var pattern = condition == AutoRuleConditionType.Json
            ? string.Empty
            : (NewAutoRulePattern?.Trim() ?? string.Empty);

        if (condition != AutoRuleConditionType.Json && string.IsNullOrWhiteSpace(pattern))
        {
            StatusBannerText = "请填写该条件类型所需的匹配模式或关键词。";
            return;
        }

        if (HasAutoRulePatternError)
        {
            StatusBannerText = AutoRulePatternValidationError;
            return;
        }

        var sourceFilter = condition == AutoRuleConditionType.SourceApp || string.IsNullOrWhiteSpace(NewAutoRuleSourceAppFilter)
            ? null
            : NewAutoRuleSourceAppFilter.Trim();

        if (EditingAutoRuleId.HasValue)
        {
            var existing = AutoRules.FirstOrDefault(r => r.Id == EditingAutoRuleId.Value)?.Model;
            var updated = new AutoRule
            {
                Id = EditingAutoRuleId.Value,
                Name = name,
                ConditionType = condition,
                Pattern = pattern,
                SourceAppFilter = sourceFilter,
                TargetGroupId = SelectedAutoRuleTargetGroup.Id,
                TargetGroupName = SelectedAutoRuleTargetGroup.Name,
                IsEnabled = existing?.IsEnabled ?? true,
                Priority = existing?.Priority ?? ((AutoRules.Count + 1) * 10)
            };
            await _historyService.UpdateAutoRuleAsync(updated);
            StatusBannerText = $"已更新自动归组规则「{name}」。";
        }
        else
        {
            var nextPriority = AutoRules.Count == 0 ? 10 : AutoRules.Max(r => r.Priority) + 10;
            var created = new AutoRule
            {
                Name = name,
                ConditionType = condition,
                Pattern = pattern,
                SourceAppFilter = sourceFilter,
                TargetGroupId = SelectedAutoRuleTargetGroup.Id,
                TargetGroupName = SelectedAutoRuleTargetGroup.Name,
                IsEnabled = true,
                Priority = nextPriority
            };
            await _historyService.CreateAutoRuleAsync(created);
            StatusBannerText = $"已新增自动归组规则「{name}」→ {SelectedAutoRuleTargetGroup.Name}。";
        }

        IsAutoRuleEditorOpen = false;
        EditingAutoRuleId = null;
        NewAutoRuleName = string.Empty;
        NewAutoRulePattern = string.Empty;
        NewAutoRuleSourceAppFilter = string.Empty;
        await RefreshAutoRulesAsync();
    }

    [RelayCommand]
    private async Task ToggleAutoRuleAsync(AutoRuleViewModel? ruleVm)
    {
        if (ruleVm is null) return;
        var nextState = !ruleVm.IsEnabled;
        await _historyService.ToggleAutoRuleAsync(ruleVm.Id, nextState);
        await RefreshAutoRulesAsync();
        StatusBannerText = nextState
            ? $"已启用自动归组规则「{ruleVm.Name}」。"
            : $"已暂停自动归组规则「{ruleVm.Name}」。";
    }

    [RelayCommand]
    private async Task DeleteAutoRuleAsync(AutoRuleViewModel? ruleVm)
    {
        if (ruleVm is null) return;
        await _historyService.DeleteAutoRuleAsync(ruleVm.Id);
        if (EditingAutoRuleId == ruleVm.Id)
        {
            IsAutoRuleEditorOpen = false;
            EditingAutoRuleId = null;
        }

        await RefreshAutoRulesAsync();
        SetStatus($"已删除自动归组规则「{ruleVm.Name}」。", SettingsStatusSeverity.Info);
    }

    [RelayCommand]
    private async Task MoveAutoRuleUpAsync(AutoRuleViewModel? ruleVm)
    {
        if (ruleVm is null) return;
        var index = AutoRules.IndexOf(ruleVm);
        if (index <= 0) return;

        await SwapAutoRulePriorityAsync(AutoRules[index].Model, AutoRules[index - 1].Model);
    }

    [RelayCommand]
    private async Task MoveAutoRuleDownAsync(AutoRuleViewModel? ruleVm)
    {
        if (ruleVm is null) return;
        var index = AutoRules.IndexOf(ruleVm);
        if (index < 0 || index >= AutoRules.Count - 1) return;

        await SwapAutoRulePriorityAsync(AutoRules[index].Model, AutoRules[index + 1].Model);
    }

    private async Task SwapAutoRulePriorityAsync(AutoRule a, AutoRule b)
    {
        var priorityA = a.Priority;
        var priorityB = b.Priority;
        if (priorityA == priorityB)
        {
            priorityA = (AutoRules.IndexOf(AutoRules.First(r => r.Id == a.Id)) + 1) * 10;
            priorityB = (AutoRules.IndexOf(AutoRules.First(r => r.Id == b.Id)) + 1) * 10;
        }

        await _historyService.UpdateAutoRuleAsync(a with { Priority = priorityB });
        await _historyService.UpdateAutoRuleAsync(b with { Priority = priorityA });
        await RefreshAutoRulesAsync();
        SetStatus($"已调整规则「{a.Name}」的匹配优先级。", SettingsStatusSeverity.Success);
    }

    // --- Reset All Settings to Defaults (G-ENH-4) ---

    [RelayCommand]
    private void BeginResetAllDefaults()
    {
        IsConfirmingResetAllDefaults = true;
        SetStatus("将重置全部设置项为出厂默认（保留剪贴板历史、分组与配对设备），确认继续？", SettingsStatusSeverity.Warning);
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
            HasCompletedOnboarding = cur.HasCompletedOnboarding
        };
        LoadFromSettings(reset, updateSavedSnapshot: false);
        PreviewAppearanceLive();
        SetStatus("已恢复全部默认配置到草稿（保留本机密钥与历史数据），点击「应用」或「保存并关闭」生效。", SettingsStatusSeverity.Success);
    }

    // --- Custom Per-App Paste Rules Commands (G-P0-1) ---

    [RelayCommand]
    private void AddCustomPasteRule()
    {
        var clean = NewPasteRuleProcessName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(clean))
        {
            StatusBannerText = "请输入目标应用进程名（如 alacritty 或 WindowsTerminal）。";
            return;
        }

        var style = (PasteShortcutStyle)Math.Clamp(SelectedPasteRuleShortcutIndex, 0, PasteShortcutStyleOptions.Count - 1);
        var existing = CustomPasteRules.FirstOrDefault(r =>
            string.Equals(r.ProcessName, clean, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            CustomPasteRules.Remove(existing);
        }

        CustomPasteRules.Add(new AppPasteRuleViewModel(new AppPasteRule(clean, style)));
        NewPasteRuleProcessName = string.Empty;
        OnPropertyChanged(nameof(CustomPasteRulesSummaryText));
        StatusBannerText = $"已添加粘贴规则：{clean} → {AppPasteRuleViewModel.FormatShortcut(style)}（点击「保存并应用」生效）。";
    }

    [RelayCommand]
    private void RemoveCustomPasteRule(AppPasteRuleViewModel? rule)
    {
        if (rule is not null && CustomPasteRules.Remove(rule))
        {
            OnPropertyChanged(nameof(CustomPasteRulesSummaryText));
            StatusBannerText = $"已移除 {rule.ProcessName} 的专属粘贴规则。";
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
        var preserved = string.IsNullOrWhiteSpace(SelectedPreferredLanHost)
            ? AutoDetectLanHostOption
            : SelectedPreferredLanHost.Trim();

        var desired = new List<string> { AutoDetectLanHostOption };
        try
        {
            foreach (var c in LanNetworkHelper.EnumerateActiveIpv4Candidates())
            {
                if (!LanNetworkHelper.IsApipa(c.Address))
                {
                    var ip = c.Address.ToString();
                    if (!desired.Contains(ip, StringComparer.Ordinal))
                    {
                        desired.Add(ip);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<SettingsViewModel>().ViewModelOperationFailed(ex, nameof(SettingsViewModel), "RefreshAvailableLanHosts");
        }

        if (!desired.Contains(preserved, StringComparer.Ordinal))
        {
            desired.Add(preserved);
        }

        var prevSuppress = _suppressDirtyTracking;
        _suppressDirtyTracking = true;
        try
        {
            // Avoid resetting AvailableLanHosts when unchanged so Avalonia ComboBox never clears SelectedItem unnecessarily
            if (AvailableLanHosts.Count != desired.Count || !AvailableLanHosts.SequenceEqual(desired, StringComparer.Ordinal))
            {
                AvailableLanHosts.Clear();
                foreach (var host in desired)
                {
                    AvailableLanHosts.Add(host);
                }
            }

            if (!string.Equals(SelectedPreferredLanHost, preserved, StringComparison.Ordinal))
            {
                SelectedPreferredLanHost = preserved;
            }
        }
        finally
        {
            _suppressDirtyTracking = prevSuppress;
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
        if (IsActiveLanErrorPortBind)
        {
            var nextPort = FindAvailableLanPort(LanSyncPort);
            LanSyncPort = nextPort;
            SetStatus($"已切换至可用端口 TCP :{nextPort}，点击「重试启动监听」或「应用」生效。", SettingsStatusSeverity.Info);
            return;
        }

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

    private static int FindAvailableLanPort(int currentPort)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                using var probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                var candidate = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
                if (candidate is >= 1024 and <= 65534 && candidate != currentPort)
                {
                    return candidate;
                }
            }
            catch
            {
                break;
            }
        }

        return currentPort is >= 1024 and < 65530 ? currentPort + 2 : AppSettings.DefaultLanSyncPort + 10;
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

        if (IsActiveLanErrorPortBind)
        {
            var trimmedKey = (LanSharedKey ?? string.Empty).Trim();
            if (trimmedKey.Length < LanCryptoHelper.MinSharedKeyLength)
            {
                SetStatus(
                    $"无法启动监听：共享密钥至少需要 {LanCryptoHelper.MinSharedKeyLength} 位字符，请先补全或重新生成密钥。",
                    SettingsStatusSeverity.Error);
                return;
            }

            var targetPort = Math.Clamp(LanSyncPort, 1024, 65534);
            var deviceName = string.IsNullOrWhiteSpace(LanDeviceName) ? Environment.MachineName : LanDeviceName.Trim();
            await _lanSyncService.StartAsync(targetPort, trimmedKey, deviceName);
            SyncLanRuntimeStatus();

            if (_lanSyncService.IsRunning)
            {
                var updated = BuildSettingsDraft();
                await _historyService.UpdateSettingsAsync(updated);
                _draftBaseSettings = _historyService.CurrentSettings;
                _savedSnapshot = BuildSettingsDraft();
                HasUnsavedChanges = false;
                SettingsApplied?.Invoke(this, updated);
                SetStatus($"局域网监听已在端口 TCP :{_lanSyncService.ListenPort} 成功启动。", SettingsStatusSeverity.Success);
            }
            else
            {
                var errMsg = _lanSyncService.LastError?.ErrorMessage ?? $"端口 {targetPort} 仍无法绑定，请更换端口后重试。";
                SetStatus(errMsg, SettingsStatusSeverity.Error);
            }

            return;
        }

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
            SetStatus($"与 {peer.DeviceName} 重新握手成功（{res.LatencyMs} ms）。", SettingsStatusSeverity.Success);
        }
        else
        {
            SetStatus(res.ErrorMessage ?? "重试连接失败。", SettingsStatusSeverity.Error);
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
        AppSettings? loaded;
        try
        {
            loaded = await _dataTransferService.ImportSettingsJsonAsync(filePath);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
        {
            SetStatus($"导入配置失败：{ex.Message}", SettingsStatusSeverity.Error);
            return;
        }

        if (loaded is null)
        {
            SetStatus("未找到或无法解析配置文件，当前设置未更改。", SettingsStatusSeverity.Error);
            return;
        }

        // Preserve local machine-specific fields when the exported config intentionally stripped them
        var cur = _historyService.CurrentSettings;
        var merged = loaded with
        {
            LanSyncSharedKey = string.IsNullOrWhiteSpace(loaded.LanSyncSharedKey) && !string.IsNullOrWhiteSpace(LanSharedKey)
                ? LanSharedKey
                : loaded.LanSyncSharedKey,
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
        SetStatus("已加载配置 JSON（已保留本机现有局域网密钥与窗口几何），点击「保存并应用」生效。", SettingsStatusSeverity.Success);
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
        var baseSettings = _draftBaseSettings;
        var (qpMod, qpKey) = ParseOrClear(QuickPasteHotkey);
        var (wbMod, wbKey) = ParseOrClear(WorkbenchHotkey);
        var (ptMod, ptKey) = ParseOrClear(PlainTextHotkey);
        var (psMod, psKey) = ParseOrClear(PauseCaptureHotkey);

        var draft = baseSettings with
        {
            LaunchAtStartup = LaunchAtStartup,
            StartMinimizedToTray = StartMinimizedToTray,
            ShowRecentClipsInTray = ShowRecentClipsInTray,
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
            MonoFontFamily = MonoFontFamily ?? string.Empty,
            ListFontSize = Math.Clamp(ListFontSize, 11, 18),
            RowDensity = RowDensity,
            WindowPositionMode = (WindowPositionMode)Math.Clamp(WindowPositionIndex, 0, 3),
            AutoHideQuickPasteAfterPaste = AutoHideQuickPasteAfterPaste,
            HoverBubblePreviewEnabled = HoverBubblePreviewEnabled,
            TrayBadgeAndSoundEnabled = TrayBadgeAndSoundEnabled,
            MaxHistoryItems = Math.Clamp(MaxHistoryItems, 20, 100000),
            AutoExpireDays = Math.Clamp(AutoExpireDays, 0, 3650),
            MaxClipSizeMB = Math.Clamp(MaxClipSizeMB, AppSettings.MinMaxClipSizeMB, AppSettings.MaxAllowedClipSizeMB),
            AutoCompressLargeImages = AutoCompressLargeImages,
            LogLevel = (AppLogLevelOption)Math.Clamp(SelectedLogLevelIndex, 0, LogLevelOptions.Count - 1),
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

        return AppSettingsSanitizer.Sanitize(draft);
    }

    [RelayCommand]
    private void DecreaseLatexFontSize() => LatexDefaultFontSize = Math.Max(12, LatexDefaultFontSize - 1);

    [RelayCommand]
    private void IncreaseLatexFontSize() => LatexDefaultFontSize = Math.Min(36, LatexDefaultFontSize + 1);

    [RelayCommand]
    private void SetLatexExportDpi(string scaleStr)
    {
        if (int.TryParse(scaleStr, out var scale))
        {
            LatexExportDpiScale = Math.Clamp(scale, 1, 4);
        }
    }

    [RelayCommand]
    private void AddIgnoredPreviewDomain()
    {
        var normalized = AppSettingsSanitizer.NormalizeIgnoredPreviewDomain(NewIgnoredPreviewDomainText);
        if (string.IsNullOrEmpty(normalized))
        {
            SetStatus("无效的域名规则（示例：mail.google.com 或 *.corp.local）。", SettingsStatusSeverity.Warning);
            return;
        }

        if (UrlPreviewIgnoredDomains.Any(d => string.Equals(d, normalized, StringComparison.OrdinalIgnoreCase)))
        {
            SetStatus($"域名规则「{normalized}」已在黑名单中。", SettingsStatusSeverity.Info);
            NewIgnoredPreviewDomainText = string.Empty;
            return;
        }

        UrlPreviewIgnoredDomains.Add(normalized);
        NewIgnoredPreviewDomainText = string.Empty;
        SetStatus($"已添加预览忽略域名「{normalized}」，点击「保存并应用」生效。", SettingsStatusSeverity.Success);
    }

    [RelayCommand]
    private void RemoveIgnoredPreviewDomain(string? domain)
    {
        if (string.IsNullOrWhiteSpace(domain)) return;
        if (UrlPreviewIgnoredDomains.Remove(domain))
        {
            SetStatus($"已移除预览忽略域名「{domain}」。", SettingsStatusSeverity.Info);
        }
    }

    private async Task RefreshUrlPreviewCacheStatsAsync()
    {
        try
        {
            var cacheStats = await _urlPreviewService.GetCacheStatsAsync();
            UrlPreviewCacheSummaryDisplay = $"URL 预览缓存: {cacheStats.EntryCount:N0} 条 · {ImageInspectionHelper.FormatBytes(cacheStats.TotalBytes)}";
        }
        catch
        {
            UrlPreviewCacheSummaryDisplay = "URL 预览缓存: 0 条 · 0 B";
        }
    }

    [RelayCommand]
    private async Task ClearUrlPreviewCacheAsync()
    {
        try
        {
            await _urlPreviewService.ClearCacheAsync();
            await RefreshUrlPreviewCacheStatsAsync();
            SetStatus("已清空全部 URL 预览缓存记录与本地缩略图文件。", SettingsStatusSeverity.Success);
            StatusFeedback?.Invoke(this, "已清空 URL 预览缓存");
        }
        catch (Exception ex)
        {
            SetStatus($"清空 URL 预览缓存失败：{ex.Message}", SettingsStatusSeverity.Error);
        }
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
        var urlCacheStats = await _urlPreviewService.GetCacheStatsAsync();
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
            _loggingControl,
            urlPreviewCacheEntries: urlCacheStats.EntryCount,
            urlPreviewCacheBytes: urlCacheStats.TotalBytes);
        StatusBannerText = $"已导出脱敏诊断包（含 {result.IncludedLogFiles} 个日志，{ImageInspectionHelper.FormatBytes(result.BundleBytes)}）";
        StatusFeedback?.Invoke(this, StatusBannerText);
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

            // [TAB4-P0-1] Block invalid LAN shared key (< 12 chars) before persisting or starting daemon
            if (updated.LanSyncEnabled && updated.LanSyncSharedKey.Trim().Length < LanCryptoHelper.MinSharedKeyLength)
            {
                ActiveTab = "lan";
                SetStatus(
                    $"无法保存：启用局域网同步时，共享密钥至少需要 {LanCryptoHelper.MinSharedKeyLength} 位非空白字符（当前 {updated.LanSyncSharedKey.Trim().Length} 位），请补全或点击「重新生成」。",
                    SettingsStatusSeverity.Error);
                return;
            }

            // [TAB2-P0-3] Block duplicate intra-app hotkeys before persisting
            if (!TryValidateDuplicateHotkeys(updated, out var duplicateHotkeyError))
            {
                ActiveTab = "hotkeys";
                SetStatus(duplicateHotkeyError, SettingsStatusSeverity.Error);
                return;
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

            var needsStartupUpdate = IsStartupToggleEnabled &&
                (updated.LaunchAtStartup != _savedSnapshot.LaunchAtStartup ||
                 (updated.LaunchAtStartup && StartupState != StartupRegistrationState.Enabled));

            if (needsStartupUpdate)
            {
                var startupOk = _startupService.SetLaunchAtStartup(updated.LaunchAtStartup);
                RefreshStartupState();
                if (!startupOk)
                {
                    var actualEnabled = StartupState is StartupRegistrationState.Enabled or StartupRegistrationState.PathMismatch;
                    LaunchAtStartup = actualEnabled;
                    SetStatus(
                        "开机自启注册表写入失败（可能处于开发模式 dotnet.exe 运行或权限受限），已回滚开关状态。",
                        SettingsStatusSeverity.Error);
                    return;
                }
            }

            await _historyService.UpdateSettingsAsync(updated);
            _loggingControl.ApplySettings(
                updated.LogLevel,
                updated.AutoRevertDebugLogAfter30Min,
                updated.EnableStructuredJsonLog);

            _draftBaseSettings = _historyService.CurrentSettings;
            _savedSnapshot = BuildSettingsDraft();
            HasUnsavedChanges = false;

            // [TAB2-P0-3] Dynamically sync global hotkeys & refresh conflict indicators immediately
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
                    var bindMsg = _lanSyncService.LastError?.ErrorMessage ?? $"无法监听 TCP 端口 {updated.LanSyncPort}";
                    SetStatus(bindMsg, SettingsStatusSeverity.Error);
                    StatusFeedback?.Invoke(this, $"设置已保存，但局域网监听启动失败：{bindMsg}");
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
                    newlyConflictedLabels.Add($"呼出快捷粘贴 ({QuickPasteHotkeySpaced})");
                if (hotkeySync.WorkbenchConflict && (workbenchHotkeyChanged || !prevWorkbenchConflict))
                    newlyConflictedLabels.Add($"打开主窗口 ({WorkbenchHotkeySpaced})");
                if (hotkeySync.PlainTextConflict && (plainTextHotkeyChanged || !prevPlainTextConflict))
                    newlyConflictedLabels.Add($"纯文本粘贴 ({PlainTextHotkeySpaced})");
                if (hotkeySync.PauseCaptureConflict && (pauseHotkeyChanged || !prevPauseConflict))
                    newlyConflictedLabels.Add($"暂停监听 ({PauseCaptureHotkeySpaced})");

                if (newlyConflictedLabels.Count > 0)
                {
                    ActiveTab = "hotkeys";
                    var conflictMsg = $"设置已保存，但以下全局热键被其他应用占用：{string.Join("、", newlyConflictedLabels)}，请更换组合键。";
                    SetStatus(conflictMsg, SettingsStatusSeverity.Warning);
                    StatusFeedback?.Invoke(this, conflictMsg);
                    return;
                }
            }

            var okMsg = closeAfterSave ? "设置已保存并立即应用" : "设置已应用并生效";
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
            SetStatus($"保存设置失败：{ex.Message}", SettingsStatusSeverity.Error);
        }
        finally
        {
            IsSaving = false;
        }
    }

    public void RevertLivePreviewIfUnsaved()
    {
        // Always restore to the latest persisted CurrentSettings so even after a partial save failure
        // (e.g., LAN bind failure) any subsequent unsaved appearance preview is cleanly reverted.
        ThemeAppearanceService.ApplyAll(_historyService.CurrentSettings);
    }

    [RelayCommand]
    private void Cancel()
    {
        if (HasUnsavedChanges && !IsConfirmingDiscardChanges)
        {
            IsConfirmingDiscardChanges = true;
            SetStatus("检测到未保存的设置更改，是否放弃并关闭？", SettingsStatusSeverity.Warning);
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

    private GlobalHotkeySyncSnapshot SyncGlobalHotkeysDirectly(AppSettings s)
    {
        if (_hotkeyService is null)
        {
            return new GlobalHotkeySyncSnapshot(false, false, false, false);
        }

        bool SyncOne(string actionId, HotkeyModifiers mods, string key)
        {
            if (mods == HotkeyModifiers.None || string.IsNullOrWhiteSpace(key))
            {
                _hotkeyService.UnregisterNamed(actionId);
                return false;
            }

            var res = _hotkeyService.RegisterNamed(actionId, mods, key);
            return !res.Success;
        }

        return new GlobalHotkeySyncSnapshot(
            SyncOne(HotkeyActionIds.QuickPaste, s.HotkeyModifiers, s.HotkeyKey),
            SyncOne(HotkeyActionIds.Workbench, s.WorkbenchHotkeyModifiers, s.WorkbenchHotkeyKey),
            SyncOne(HotkeyActionIds.PlainTextPaste, s.PlainTextPasteHotkeyModifiers, s.PlainTextPasteHotkeyKey),
            SyncOne(HotkeyActionIds.PauseCapture, s.PauseCaptureHotkeyModifiers, s.PauseCaptureHotkeyKey));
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
