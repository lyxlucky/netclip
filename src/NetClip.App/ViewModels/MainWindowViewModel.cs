using System.Collections.ObjectModel;
using System.Text.Encodings.Web;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Converters;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;

namespace NetClip.App.ViewModels;

public enum AppScreenMode
{
    QuickPaste = 0,   // glassclip_2: Compact Ditto-style floating popup
    Workbench = 1,    // glassclip_1: 3-pane Liquid Glass clipboard workbench
    DetailEdit = 2,   // _1: 2-column detail & editor view
    GroupsRules = 3,  // _2: Custom groups & auto-classification rules view
    Preferences = 4   // _3: 2-column Liquid Glass preferences & hotkeys view
}

public sealed class PasteActionRequestedEventArgs : EventArgs
{
    public bool AutoPaste { get; }
    public nint? TargetWindowHandle { get; }
    public bool UseLastExternalForeground { get; }

    public PasteActionRequestedEventArgs(
        bool autoPaste,
        nint? targetWindowHandle = null,
        bool useLastExternalForeground = false)
    {
        AutoPaste = autoPaste;
        TargetWindowHandle = targetWindowHandle;
        UseLastExternalForeground = useLastExternalForeground;
    }
}

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    public const int DefaultPageSize = 100;

    private readonly IClipboardHistoryService _historyService;
    private readonly IImageStorageService _imageStorage;
    private readonly IGlobalHotkeyService _hotkeyService;
    private readonly IStartupRegistrationService _startupService;
    private readonly IDataTransferService? _dataTransferService;
    private readonly ResolvedStoragePaths? _storagePaths;
    private readonly Action<Action> _uiPost;
    private readonly TimeProvider _timeProvider;
    private readonly int _searchDebounceMs;
    private readonly int _pageSize;

    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _statusCts;
    private readonly object _timerLock = new();
    private ITimer? _undoBannerTimer;
    private Guid _undoBannerToken;
    private IReadOnlyList<DeletedEntrySnapshot>? _pendingUndoSnapshots;
    private ITimer? _clearConfirmTimer;
    private Guid _clearConfirmToken;
    private bool _disposed;
    private bool _isLoadingSettings;
    private bool _isLoadingPage;
    private bool _isUpdatingFilterOptions;
    private CancellationTokenSource? _richSourceCts;

    public const string AllSourceAppsOption = "全部来源";

    public ObservableCollection<ClipboardEntryViewModel> Entries { get; } = new();
    public ObservableCollection<ClipboardEntryViewModel> SelectedEntries { get; } = new();
    public ObservableCollection<ClipboardEntryViewModel> RecentTop4Entries { get; } = new();
    public ObservableCollection<ClipGroupViewModel> Groups { get; } = new();
    public ObservableCollection<AutoRuleViewModel> AutoRules { get; } = new();
    public ObservableCollection<CopyBufferViewModel> CopyBuffers { get; } = new();
    public ObservableCollection<string> IgnoredApps { get; } = new();
    public ObservableCollection<AppPasteRuleViewModel> CustomPasteRules { get; } = new();
    public ObservableCollection<string> SourceAppFilterOptions { get; } = new([AllSourceAppsOption]);

    public IReadOnlyList<string> TimeRangeFilterOptions { get; } = new[]
    {
        "全部时间",
        "今天",
        "近 7 天",
        "近 30 天"
    };

    public IReadOnlyList<string> AvailableHotkeyKeys { get; } = new[]
    {
        "V", "C", "B", "H", "K", "M", "Q", "W", "Space", "Insert", "F1", "F2", "F3", "F4", "F6", "F8", "F9", "F10"
    };

    public IReadOnlyList<string> ThemeOptions { get; } = new[] { "浅色玻璃", "深色玻璃", "跟随系统" };
    public IReadOnlyList<string> BlurOptions { get; } = new[] { "高 (24px)", "中 (16px)", "低 (8px)" };
    public IReadOnlyList<string> RuleConditionOptions { get; } = new[] { "JSON 结构", "正则匹配", "URL 包含", "来源应用" };
    public IReadOnlyList<string> WindowPositionModeOptions { get; } = new[]
    {
        "屏幕居中",
        "跟随输入光标 (At Caret)",
        "跟随鼠标位置 (At Cursor)",
        "记忆上次位置"
    };
    public IReadOnlyList<string> PasteShortcutOptions { get; } = new[]
    {
        "Ctrl+V",
        "Shift+Insert",
        "Ctrl+Shift+V"
    };

    public string DataDirectoryPath { get; }

    // Screen Navigation Mode (drives all 5 in-window Stitch screens)
    [ObservableProperty] private AppScreenMode _screenMode = AppScreenMode.QuickPaste;
    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private SearchMatchMode _searchMatchMode = SearchMatchMode.Contains;
    [ObservableProperty] private bool _hasInvalidRegex;
    [ObservableProperty] private string _regexErrorMessage = string.Empty;
    [ObservableProperty] private string _activeNavKey = "all"; // all, pinned, code, cli, image, text, group:{id}
    [ObservableProperty] private string _quickChipFilter = "all"; // all, pinned, code, cli, image
    [ObservableProperty] private ClipboardEntryViewModel? _selectedEntry;
    [ObservableProperty] private bool _hasMoreEntries;
    [ObservableProperty] private bool _isLoadingMore;
    [ObservableProperty] private bool _isAlwaysOpenLocked;

    // Sprint 2: Workbench multi-dimensional filters & rich HTML/RTF preview state
    [ObservableProperty] private string _selectedSourceAppFilter = AllSourceAppsOption;
    [ObservableProperty] private int _selectedTimeRangeIndex;
    [ObservableProperty] private bool _filterRichFormatOnly;
    [ObservableProperty] private bool _filterHasHotkeyOnly;
    [ObservableProperty] private bool _isRichSourcePreviewMode;
    [ObservableProperty] private string _richSourceTabLabel = "HTML 源码";
    [ObservableProperty] private string _selectedEntryRichSourceText = string.Empty;
    [ObservableProperty] private bool _isLoadingRichSource;

    // Counts & Status
    [ObservableProperty] private int _allCount;
    [ObservableProperty] private int _pinnedCount;
    [ObservableProperty] private int _codeJsonCount;
    [ObservableProperty] private int _cliCount;
    [ObservableProperty] private int _imageCount;
    [ObservableProperty] private int _textLinkCount;
    [ObservableProperty] private string _hotkeyHint = "Alt+V";
    [ObservableProperty] private string _targetAppName = string.Empty;
    [ObservableProperty] private bool _isCaptureEnabled = true;
    [ObservableProperty] private bool _isTemporarilyPaused;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _hasStatusMessage;
    [ObservableProperty] private bool _hasUndoableDeletion;
    [ObservableProperty] private string _undoBannerMessage = string.Empty;
    [ObservableProperty] private bool _isConfirmingClearHistory;
    [ObservableProperty] private int _pendingClearCount;

    // Detail & Edit (_1) state
    [ObservableProperty] private string _editBufferText = string.Empty;
    [ObservableProperty] private string _editHotkeyGestureInput = string.Empty;
    [ObservableProperty] private string _editHotkeyStatusText = string.Empty;
    [ObservableProperty] private bool _editHotkeyHasConflict;
    [ObservableProperty] private bool _editHotkeyIsActive;
    [ObservableProperty] private ClipGroupViewModel? _selectedAssignGroup;
    [ObservableProperty] private ClipGroupViewModel? _selectedBatchGroup;

    // Groups & Rules (_2) creator state
    [ObservableProperty] private bool _isGroupCreatorOpen;
    [ObservableProperty] private string _newGroupName = string.Empty;
    [ObservableProperty] private string _newGroupDescription = string.Empty;
    [ObservableProperty] private bool _isRuleCreatorOpen;
    [ObservableProperty] private string _newRuleName = string.Empty;
    [ObservableProperty] private int _newRuleConditionIndex = 1;
    [ObservableProperty] private string _newRulePattern = string.Empty;
    [ObservableProperty] private string _newRuleSourceApp = string.Empty;
    [ObservableProperty] private ClipGroupViewModel? _newRuleTargetGroup;

    // Preferences (_3) state
    [ObservableProperty] private string _selectedPreferencesTab = "general"; // general, hotkeys, terminal_privacy, appearance, data_sync
    [ObservableProperty] private bool _launchAtStartup;
    [ObservableProperty] private int _maxHistoryItems = 2000;
    [ObservableProperty] private int _maxClipSizeMB = AppSettings.DefaultMaxClipSizeMB;
    [ObservableProperty] private int _autoExpireDays;
    [ObservableProperty] private bool _autoPasteOnSelect = true;
    [ObservableProperty] private bool _pasteAsPlainTextByDefault;
    [ObservableProperty] private int _pasteDelayMs = AppSettings.DefaultPasteDelayMs;
    [ObservableProperty] private int _selectedWindowPositionModeIndex;
    [ObservableProperty] private bool _hotkeyUseAlt = true;
    [ObservableProperty] private bool _hotkeyUseCtrl;
    [ObservableProperty] private bool _hotkeyUseShift;
    [ObservableProperty] private bool _hotkeyUseWin;
    [ObservableProperty] private string _hotkeySelectedKey = "V";
    [ObservableProperty] private string _primaryHotkeyGesture = "Alt+V";
    [ObservableProperty] private string _primaryHotkeyStatusText = "已生效";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveHotkeyConflictCount))]
    [NotifyPropertyChangedFor(nameof(HasAnyHotkeyConflict))]
    [NotifyPropertyChangedFor(nameof(TrayHotkeyConflictBadge))]
    private bool _primaryHotkeyHasConflict;
    [ObservableProperty] private bool _primaryHotkeyIsActive = true;
    [ObservableProperty] private string _workbenchHotkeyGesture = "Ctrl+Alt+V";
    [ObservableProperty] private string _workbenchHotkeyStatusText = "已生效";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveHotkeyConflictCount))]
    [NotifyPropertyChangedFor(nameof(HasAnyHotkeyConflict))]
    [NotifyPropertyChangedFor(nameof(TrayHotkeyConflictBadge))]
    private bool _workbenchHotkeyHasConflict;
    [ObservableProperty] private bool _workbenchHotkeyIsActive = true;
    [ObservableProperty] private string _plainTextHotkeyGesture = "Alt+Shift+V";
    [ObservableProperty] private string _plainTextHotkeyStatusText = "已生效";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveHotkeyConflictCount))]
    [NotifyPropertyChangedFor(nameof(HasAnyHotkeyConflict))]
    [NotifyPropertyChangedFor(nameof(TrayHotkeyConflictBadge))]
    private bool _plainTextHotkeyHasConflict;
    [ObservableProperty] private bool _plainTextHotkeyIsActive = true;
    [ObservableProperty] private bool _enableCopyBufferHotkeys = true;
    [ObservableProperty] private int _selectedThemeIndex;
    [ObservableProperty] private string _selectedBlurIntensity = "高 (24px)";
    [ObservableProperty] private int _windowOpacityPercent = 82;
    [ObservableProperty] private string _newIgnoredAppInput = string.Empty;
    [ObservableProperty] private bool _isAddingIgnoredApp;
    [ObservableProperty] private string _newPasteRuleAppInput = string.Empty;
    [ObservableProperty] private int _newPasteRuleShortcutIndex = 1;
    [ObservableProperty] private bool _isAddingPasteRule;
    [ObservableProperty] private string _customDatabasePathInput = string.Empty;
    [ObservableProperty] private string _databaseSizeLabel = "计算中...";
    [ObservableProperty] private string _preferencesFeedback = string.Empty;

    // Screen mode visibility helpers
    public bool IsQuickPasteMode => ScreenMode == AppScreenMode.QuickPaste;
    public bool IsWorkbenchMode => ScreenMode == AppScreenMode.Workbench;
    public bool IsDetailEditMode => ScreenMode == AppScreenMode.DetailEdit;
    public bool IsGroupsRulesMode => ScreenMode == AppScreenMode.GroupsRules;
    public bool IsPreferencesMode => ScreenMode == AppScreenMode.Preferences;
    public bool IsFullWindowMode => ScreenMode != AppScreenMode.QuickPaste;

    // Preferences sidebar active states
    public bool IsPrefsGeneral => SelectedPreferencesTab == "general";
    public bool IsPrefsHotkeys => SelectedPreferencesTab == "hotkeys";
    public bool IsPrefsTerminalPrivacy => SelectedPreferencesTab == "terminal_privacy";
    public bool IsPrefsAppearance => SelectedPreferencesTab == "appearance";
    public bool IsPrefsDataSync => SelectedPreferencesTab == "data_sync";

    public bool HasActiveAdvancedFilters =>
        !string.Equals(SelectedSourceAppFilter, AllSourceAppsOption, StringComparison.Ordinal) ||
        SelectedTimeRangeIndex > 0 ||
        FilterRichFormatOnly ||
        FilterHasHotkeyOnly;

    public string CustomDatabasePathPreview => string.IsNullOrWhiteSpace(CustomDatabasePathInput)
        ? $"默认路径：{DatabasePathDisplay}"
        : $"展开预览：{StoragePathResolver.ExpandPath(CustomDatabasePathInput)}";

    public string PrivacyFormatsStatusText => OperatingSystem.IsWindows()
        ? "已激活 · Win32 原生隐私格式拦截"
        : "跨平台模式 · 进程黑名单保护";

    public string LoadMoreButtonText => IsLoadingMore
        ? "正在加载更多记录..."
        : $"加载更多记录（已加载 {Entries.Count} / {AllCount}）";

    public bool ShowLoadMoreFooter => HasMoreEntries || IsLoadingMore;

    public string EffectiveHighlightQuery => QueryPrefixParser.Parse(SearchText, SearchMatchMode).SearchText ?? string.Empty;
    public SearchMatchMode EffectiveHighlightMatchMode => QueryPrefixParser.Parse(SearchText, SearchMatchMode).MatchMode;

    // Preview body visibility helpers (respecting Plain Text vs HTML/RTF Source toggle)
    public bool IsPreviewCodeOrCliVisible => SelectedEntry is not null && SelectedEntry.IsCodeOrCli && !IsRichSourcePreviewMode;
    public bool IsPreviewPlainTextVisible => SelectedEntry is not null && SelectedEntry.IsPlainTextBody && !IsRichSourcePreviewMode;
    public bool IsPreviewRichSourceVisible => SelectedEntry is not null && SelectedEntry.HasRichFormats && IsRichSourcePreviewMode;
    public bool IsPlainPreviewTabActive => !IsRichSourcePreviewMode;

    // Sidebar active states
    public bool IsNavAll => ActiveNavKey == "all";
    public bool IsNavPinned => ActiveNavKey == "pinned";
    public bool IsNavCode => ActiveNavKey == "code";
    public bool IsNavCli => ActiveNavKey == "cli";
    public bool IsNavImage => ActiveNavKey == "image";
    public bool IsNavText => ActiveNavKey == "text";

    // Filter chip active states
    public bool IsChipAll => QuickChipFilter == "all";
    public bool IsChipPinned => QuickChipFilter == "pinned";
    public bool IsChipCode => QuickChipFilter == "code";
    public bool IsChipCli => QuickChipFilter == "cli";
    public bool IsChipImage => QuickChipFilter == "image";

    public int SelectedCount => SelectedEntries.Count;
    public bool HasMultipleSelected => SelectedEntries.Count > 1;
    public string MultiSelectionSummary => $"已选中 {SelectedEntries.Count} 条";
    public bool ShowStatusToast => HasStatusMessage && !HasUndoableDeletion;
    public string ClearHistoryConfirmText => $"确认清空 {PendingClearCount} 条？";
    public bool IsPortableMode => _storagePaths?.IsPortableMode ?? false;
    public string StorageModeBadge => IsPortableMode
        ? "便携模式 (portable.flag)"
        : (!string.IsNullOrWhiteSpace(_storagePaths?.ConfiguredCustomDatabasePath) ? "自定义数据库路径" : "标准本地模式");
    public string DatabasePathDisplay => _storagePaths?.DatabasePath ?? Path.Combine(DataDirectoryPath, "netclip.db");
    public string WorkbenchHotkeyDisplay => HotkeyParser.FormatGesture(
        _historyService.CurrentSettings.WorkbenchHotkeyModifiers,
        _historyService.CurrentSettings.WorkbenchHotkeyKey);
    public string PlainTextHotkeyDisplay => HotkeyParser.FormatGesture(
        _historyService.CurrentSettings.PlainTextPasteHotkeyModifiers,
        _historyService.CurrentSettings.PlainTextPasteHotkeyKey);

    public bool HasSearchText => !string.IsNullOrEmpty(SearchText);
    public bool IsWildcardSearch => SearchMatchMode == SearchMatchMode.Wildcard;
    public bool IsRegexSearch => SearchMatchMode == SearchMatchMode.Regex;
    public string AlwaysOpenLockTooltip => IsAlwaysOpenLocked
        ? "已锁定常驻置顶（Ctrl+Space 取消锁定）"
        : "锁定悬浮窗常驻（Ctrl+Space）";
    public bool IsEmpty => Entries.Count == 0;
    public bool HasTargetApp => !string.IsNullOrWhiteSpace(TargetAppName);
    public string TargetAppDisplay => HasTargetApp ? $"目标应用：{TargetAppName}" : "实时监听中";
    public string VisibleCountSummary => HasMoreEntries
        ? $"已加载 {Entries.Count} / {AllCount} 条（滚到底部加载更多）"
        : $"显示 {Entries.Count} / {AllCount} 条";
    public string RecordCapacitySummary => $"{AllCount}/{MaxHistoryItems}";
    public string TotalRecordsBadge => $"{AllCount} 条记录";
    public string GroupsHeaderTitle => $"自定义分组 ({Groups.Count})";
    public string RulesHeaderTitle => $"自动归类规则 ({AutoRules.Count})";

    // Tray Popover computed properties
    public bool IsActivelyListening => IsCaptureEnabled && !IsTemporarilyPaused;
    public string TrayStatusSubtitle => $"已记录 {AllCount} 条 · 本地 SQLite";

    // Editor computed properties (_1)
    public bool IsSelectedEntryText => SelectedEntry?.IsText ?? true;
    public bool IsSelectedEntryImage => SelectedEntry?.IsImage ?? false;
    public bool IsSelectedEntryFiles => SelectedEntry?.IsFiles ?? false;
    public bool IsSelectedEntryMedia => SelectedEntry is not null && !SelectedEntry.IsText;
    public string DetailFooterHint => SelectedEntry?.ContentType switch
    {
        ClipboardContentType.Image => "修改图片备注后按 Ctrl+S 保存，可直接通过备注关键词检索此图片",
        ClipboardContentType.Files => "修改文件集合备注后按 Ctrl+S 保存，原始文件路径列表保持不变",
        _ => "支持实时编辑，保存后自动更新本地 SQLite 与全文检索索引"
    };
    public bool IsEditValidJson => SemanticClassifier.IsValidJson(EditBufferText);
    public string EditSyntaxStatus => IsEditValidJson ? "JSON 语法有效" : "纯文本 / 非标准 JSON";
    public string EditLineCharStats
    {
        get
        {
            var lines = string.IsNullOrEmpty(EditBufferText) ? 0 : EditBufferText.Split('\n').Length;
            return $"{lines} 行 · {EditBufferText.Length} 字符";
        }
    }

    // Glass appearance computed properties (_3)
    public double WindowGlassOpacity => Math.Clamp(WindowOpacityPercent / 100.0, 0.65, 1.0);
    public string WindowOpacityLabel => $"{WindowOpacityPercent}%";
    public string MaxHistoryItemsBadge => $"{MaxHistoryItems:N0} 条";
    public string HotkeyDisplayPill
    {
        get
        {
            var parts = new List<string>(5);
            if (HotkeyUseCtrl) parts.Add("Ctrl");
            if (HotkeyUseAlt) parts.Add("Alt");
            if (HotkeyUseShift) parts.Add("Shift");
            if (HotkeyUseWin) parts.Add("Win");
            if (!string.IsNullOrWhiteSpace(HotkeySelectedKey)) parts.Add(HotkeySelectedKey.ToUpperInvariant());
            return parts.Count > 0 ? string.Join(" + ", parts) : "未设置";
        }
    }

    public event EventHandler<PasteActionRequestedEventArgs>? HideAndPasteRequested;
    public event EventHandler<AppScreenMode>? ScreenModeChanged;
    public event EventHandler? RequestExitApplication;
    public event EventHandler<ClipboardEntryViewModel>? SaveImageAsRequested;

    public MainWindowViewModel(
        IClipboardHistoryService historyService,
        IImageStorageService imageStorage,
        IGlobalHotkeyService? hotkeyService = null,
        IStartupRegistrationService? startupService = null,
        string? dataDirectoryPath = null,
        Action<Action>? uiPost = null,
        TimeProvider? timeProvider = null,
        int searchDebounceMs = 100,
        int pageSize = DefaultPageSize,
        IDataTransferService? dataTransferService = null,
        ResolvedStoragePaths? storagePaths = null)
    {
        _historyService = historyService;
        _imageStorage = imageStorage;
        _hotkeyService = hotkeyService ?? new Services.NoOpGlobalHotkeyService();
        _startupService = startupService ?? new Services.NoOpStartupRegistrationService();
        _dataTransferService = dataTransferService;
        _storagePaths = storagePaths;
        DataDirectoryPath = dataDirectoryPath ?? storagePaths?.DataDirectory ?? string.Empty;
        _customDatabasePathInput = storagePaths?.ConfiguredCustomDatabasePath ?? string.Empty;
        _uiPost = uiPost ?? (action => action());
        _timeProvider = timeProvider ?? TimeProvider.System;
        _searchDebounceMs = searchDebounceMs;
        _pageSize = Math.Clamp(pageSize, 10, 500);

        SyncFromSettings(_historyService.CurrentSettings);

        _historyService.HistoryChanged += OnHistoryChanged;
        _historyService.SettingsChanged += OnSettingsChanged;
    }

    public AppSettings CurrentSettings => _historyService.CurrentSettings;

    public void NotifyStatus(string message) => ShowTransientStatus(message);

    partial void OnScreenModeChanged(AppScreenMode value)
    {
        OnPropertyChanged(nameof(IsQuickPasteMode));
        OnPropertyChanged(nameof(IsWorkbenchMode));
        OnPropertyChanged(nameof(IsDetailEditMode));
        OnPropertyChanged(nameof(IsGroupsRulesMode));
        OnPropertyChanged(nameof(IsPreferencesMode));
        OnPropertyChanged(nameof(IsFullWindowMode));
        ScreenModeChanged?.Invoke(this, value);
    }

    partial void OnSearchTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasSearchText));
        OnPropertyChanged(nameof(EffectiveHighlightQuery));
        OnPropertyChanged(nameof(EffectiveHighlightMatchMode));
        UpdateRegexValidation();
        ScheduleSearchRefresh();
    }

    partial void OnSearchMatchModeChanged(SearchMatchMode value)
    {
        OnPropertyChanged(nameof(IsWildcardSearch));
        OnPropertyChanged(nameof(IsRegexSearch));
        OnPropertyChanged(nameof(EffectiveHighlightQuery));
        OnPropertyChanged(nameof(EffectiveHighlightMatchMode));
        UpdateRegexValidation();
        ScheduleSearchRefresh();
    }

    partial void OnIsAlwaysOpenLockedChanged(bool value)
    {
        OnPropertyChanged(nameof(AlwaysOpenLockTooltip));
    }

    partial void OnHasMoreEntriesChanged(bool value)
    {
        OnPropertyChanged(nameof(VisibleCountSummary));
        OnPropertyChanged(nameof(LoadMoreButtonText));
        OnPropertyChanged(nameof(ShowLoadMoreFooter));
    }

    partial void OnIsLoadingMoreChanged(bool value)
    {
        OnPropertyChanged(nameof(LoadMoreButtonText));
        OnPropertyChanged(nameof(ShowLoadMoreFooter));
    }

    partial void OnSelectedPreferencesTabChanged(string value)
    {
        OnPropertyChanged(nameof(IsPrefsGeneral));
        OnPropertyChanged(nameof(IsPrefsHotkeys));
        OnPropertyChanged(nameof(IsPrefsTerminalPrivacy));
        OnPropertyChanged(nameof(IsPrefsAppearance));
        OnPropertyChanged(nameof(IsPrefsDataSync));
    }

    partial void OnCustomDatabasePathInputChanged(string value)
    {
        OnPropertyChanged(nameof(CustomDatabasePathPreview));
    }

    partial void OnSelectedSourceAppFilterChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            SelectedSourceAppFilter = AllSourceAppsOption;
            return;
        }

        OnPropertyChanged(nameof(HasActiveAdvancedFilters));
        if (!_isUpdatingFilterOptions)
        {
            _ = RefreshAsync();
        }
    }

    partial void OnSelectedTimeRangeIndexChanged(int value)
    {
        OnPropertyChanged(nameof(HasActiveAdvancedFilters));
        if (!_isUpdatingFilterOptions)
        {
            _ = RefreshAsync();
        }
    }

    partial void OnFilterRichFormatOnlyChanged(bool value)
    {
        OnPropertyChanged(nameof(HasActiveAdvancedFilters));
        if (!_isUpdatingFilterOptions)
        {
            _ = RefreshAsync();
        }
    }

    partial void OnFilterHasHotkeyOnlyChanged(bool value)
    {
        OnPropertyChanged(nameof(HasActiveAdvancedFilters));
        if (!_isUpdatingFilterOptions)
        {
            _ = RefreshAsync();
        }
    }

    partial void OnIsRichSourcePreviewModeChanged(bool value)
    {
        OnPropertyChanged(nameof(IsPlainPreviewTabActive));
        OnPropertyChanged(nameof(IsPreviewCodeOrCliVisible));
        OnPropertyChanged(nameof(IsPreviewPlainTextVisible));
        OnPropertyChanged(nameof(IsPreviewRichSourceVisible));
    }

    partial void OnHasStatusMessageChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowStatusToast));
    }

    partial void OnHasUndoableDeletionChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowStatusToast));
    }

    partial void OnPendingClearCountChanged(int value)
    {
        OnPropertyChanged(nameof(ClearHistoryConfirmText));
    }

    private void UpdateRegexValidation()
    {
        var parsed = QueryPrefixParser.Parse(SearchText, SearchMatchMode);
        if (parsed.MatchMode == SearchMatchMode.Regex && !string.IsNullOrWhiteSpace(parsed.SearchText))
        {
            var valid = SearchHighlightMatcher.TryValidateRegex(parsed.SearchText.Trim(), out var error);
            HasInvalidRegex = !valid;
            RegexErrorMessage = valid ? string.Empty : $"正则表达式语法错误：{error ?? "请检查括号或转义字符"}";
        }
        else
        {
            HasInvalidRegex = false;
            RegexErrorMessage = string.Empty;
        }
    }

    partial void OnTargetAppNameChanged(string value)
    {
        OnPropertyChanged(nameof(HasTargetApp));
        OnPropertyChanged(nameof(TargetAppDisplay));
    }

    partial void OnSelectedEntryChanged(ClipboardEntryViewModel? value)
    {
        OnPropertyChanged(nameof(IsSelectedEntryText));
        OnPropertyChanged(nameof(IsSelectedEntryImage));
        OnPropertyChanged(nameof(IsSelectedEntryFiles));
        OnPropertyChanged(nameof(IsSelectedEntryMedia));
        OnPropertyChanged(nameof(DetailFooterHint));

        if (value is null || !value.HasRichFormats)
        {
            IsRichSourcePreviewMode = false;
            SelectedEntryRichSourceText = string.Empty;
            RichSourceTabLabel = "HTML 源码";
        }
        else
        {
            RichSourceTabLabel = value.Model.AvailableFormats.Any(f =>
                string.Equals(f, ClipboardFormatNames.Html, StringComparison.OrdinalIgnoreCase))
                ? "HTML 源码"
                : "RTF 源码";
            if (IsRichSourcePreviewMode)
            {
                _ = LoadSelectedEntryRichSourceAsync();
            }
        }

        OnPropertyChanged(nameof(IsPreviewCodeOrCliVisible));
        OnPropertyChanged(nameof(IsPreviewPlainTextVisible));
        OnPropertyChanged(nameof(IsPreviewRichSourceVisible));
        SyncFluentInspectorForEntry(value);
    }

    partial void OnEditBufferTextChanged(string value)
    {
        OnPropertyChanged(nameof(IsEditValidJson));
        OnPropertyChanged(nameof(EditSyntaxStatus));
        OnPropertyChanged(nameof(EditLineCharStats));
    }

    partial void OnIsCaptureEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(IsActivelyListening));
        OnPropertyChanged(nameof(TrayStatusHeaderTitle));
        OnPropertyChanged(nameof(TrayPauseButtonLabel));
        OnPropertyChanged(nameof(MonitoringToggleLabel));
        OnPropertyChanged(nameof(QuickPasteFooterStatus));
        if (!_isLoadingSettings)
        {
            _ = PersistPreferencesAsync();
        }
    }

    partial void OnIsTemporarilyPausedChanged(bool value)
    {
        OnPropertyChanged(nameof(IsActivelyListening));
        OnPropertyChanged(nameof(TrayStatusHeaderTitle));
        OnPropertyChanged(nameof(TrayPauseButtonLabel));
        OnPropertyChanged(nameof(MonitoringToggleLabel));
        OnPropertyChanged(nameof(QuickPasteFooterStatus));
    }

    partial void OnLaunchAtStartupChanged(bool value)
    {
        if (!_isLoadingSettings)
        {
            _startupService.SetLaunchAtStartup(value);
            _ = PersistPreferencesAsync();
        }
    }

    partial void OnAutoPasteOnSelectChanged(bool value)
    {
        if (!_isLoadingSettings) _ = PersistPreferencesAsync();
    }

    partial void OnPasteAsPlainTextByDefaultChanged(bool value)
    {
        if (!_isLoadingSettings) _ = PersistPreferencesAsync();
    }

    partial void OnPasteDelayMsChanged(int value)
    {
        if (!_isLoadingSettings) _ = PersistPreferencesAsync();
    }

    partial void OnSelectedWindowPositionModeIndexChanged(int value)
    {
        if (!_isLoadingSettings) _ = PersistPreferencesAsync();
    }

    partial void OnMaxHistoryItemsChanged(int value)
    {
        OnPropertyChanged(nameof(MaxHistoryItemsBadge));
        OnPropertyChanged(nameof(RecordCapacitySummary));
        if (!_isLoadingSettings) _ = PersistPreferencesAsync();
    }

    partial void OnMaxClipSizeMBChanged(int value)
    {
        if (!_isLoadingSettings) _ = PersistPreferencesAsync();
    }

    partial void OnAutoExpireDaysChanged(int value)
    {
        if (!_isLoadingSettings) _ = PersistPreferencesAsync();
    }

    partial void OnEnableCopyBufferHotkeysChanged(bool value)
    {
        if (!_isLoadingSettings) _ = PersistPreferencesAsync();
    }

    partial void OnSelectedThemeIndexChanged(int value)
    {
        if (!_isLoadingSettings) _ = PersistPreferencesAsync();
    }

    partial void OnSelectedBlurIntensityChanged(string value)
    {
        if (!_isLoadingSettings) _ = PersistPreferencesAsync();
    }

    partial void OnWindowOpacityPercentChanged(int value)
    {
        OnPropertyChanged(nameof(WindowGlassOpacity));
        OnPropertyChanged(nameof(WindowOpacityLabel));
        if (!_isLoadingSettings) _ = PersistPreferencesAsync();
    }

    partial void OnHotkeyUseAltChanged(bool value) => OnHotkeySettingChanged();
    partial void OnHotkeyUseCtrlChanged(bool value) => OnHotkeySettingChanged();
    partial void OnHotkeyUseShiftChanged(bool value) => OnHotkeySettingChanged();
    partial void OnHotkeyUseWinChanged(bool value) => OnHotkeySettingChanged();
    partial void OnHotkeySelectedKeyChanged(string value) => OnHotkeySettingChanged();

    private void OnHotkeySettingChanged()
    {
        OnPropertyChanged(nameof(HotkeyDisplayPill));
        if (!_isLoadingSettings)
        {
            _ = ApplyHotkeyAndPersistAsync();
        }
    }

    /// <summary>
    /// When true (Fluent v2 desktop windows), RefreshAsync skips the 5 legacy single-window
    /// SQLite queries (RecentTop4, AutoRules, CopyBuffers, TopSourceApps, DbSize).
    /// </summary>
    public bool IsFluentWindowMode { get; set; }

    public async Task RefreshAsync(CancellationToken ct = default, long? preferredSelectedId = null)
    {
        var query = BuildActiveQuery(offset: 0, limit: _pageSize + 1);
        var rawItems = await _historyService.QueryAsync(query, ct).ConfigureAwait(false);
        var hasMore = rawItems.Count > _pageSize;
        var items = hasMore ? rawItems.Take(_pageSize).ToArray() : rawItems;

        var stats = await _historyService.GetStatsAsync(ct).ConfigureAwait(false);
        var groups = await _historyService.GetGroupsAsync(ct).ConfigureAwait(false);

        IReadOnlyList<ClipboardEntry> top4 = Array.Empty<ClipboardEntry>();
        IReadOnlyList<AutoRule> rules = Array.Empty<AutoRule>();
        IReadOnlyList<CopyBufferItem> buffers = Array.Empty<CopyBufferItem>();
        IReadOnlyList<string> topSourceApps = Array.Empty<string>();
        long dbSize = 0;

        if (!IsFluentWindowMode)
        {
            top4 = await _historyService.QueryAsync(new ClipboardQuery { Limit = 4 }, ct).ConfigureAwait(false);
            rules = await _historyService.GetAutoRulesAsync(ct).ConfigureAwait(false);
            buffers = await _historyService.GetCopyBuffersAsync(ct).ConfigureAwait(false);
            topSourceApps = await _historyService.GetTopSourceAppsAsync(15, ct).ConfigureAwait(false);
            dbSize = await _historyService.GetDatabaseSizeBytesAsync(ct).ConfigureAwait(false);
        }
        if (ct.IsCancellationRequested)
        {
            return;
        }

        _uiPost(() =>
        {
            if (_disposed) return;

            var now = _timeProvider.GetUtcNow();
            var keepId = preferredSelectedId ?? (ScreenMode == AppScreenMode.DetailEdit ? SelectedEntry?.Id : null);

            foreach (var old in Entries) old.Dispose();
            Entries.Clear();
            for (var i = 0; i < items.Count; i++)
            {
                var entry = items[i];
                var imgPath = !string.IsNullOrWhiteSpace(entry.ImagePath)
                    ? _imageStorage.GetFullPath(entry.ImagePath)
                    : null;
                Entries.Add(new ClipboardEntryViewModel(entry, imgPath, i + 1, now));
            }

            HasMoreEntries = hasMore;
            IsLoadingMore = false;

            foreach (var old in RecentTop4Entries) old.Dispose();
            RecentTop4Entries.Clear();
            for (var i = 0; i < top4.Count; i++)
            {
                var entry = top4[i];
                var imgPath = !string.IsNullOrWhiteSpace(entry.ImagePath)
                    ? _imageStorage.GetFullPath(entry.ImagePath)
                    : null;
                RecentTop4Entries.Add(new ClipboardEntryViewModel(entry, imgPath, i + 1, now));
            }

            Groups.Clear();
            foreach (var g in groups)
            {
                var selected = ActiveNavKey == $"group:{g.Id}";
                Groups.Add(new ClipGroupViewModel(g, selected));
            }

            if (NewRuleTargetGroup is null || Groups.All(g => g.Id != NewRuleTargetGroup.Id))
            {
                NewRuleTargetGroup = Groups.FirstOrDefault();
            }

            AutoRules.Clear();
            foreach (var r in rules)
            {
                AutoRules.Add(new AutoRuleViewModel(r));
            }

            CopyBuffers.Clear();
            foreach (var b in buffers)
            {
                CopyBuffers.Add(new CopyBufferViewModel(b));
            }

            // Refresh top source app filter choices while preserving current selection
            _isUpdatingFilterOptions = true;
            try
            {
                var prevSourceApp = SelectedSourceAppFilter;
                var desiredApps = new List<string>(topSourceApps.Count + 2) { AllSourceAppsOption };
                foreach (var app in topSourceApps)
                {
                    if (!desiredApps.Contains(app, StringComparer.OrdinalIgnoreCase))
                    {
                        desiredApps.Add(app);
                    }
                }

                if (!string.IsNullOrWhiteSpace(prevSourceApp) &&
                    !string.Equals(prevSourceApp, AllSourceAppsOption, StringComparison.Ordinal) &&
                    !desiredApps.Contains(prevSourceApp, StringComparer.OrdinalIgnoreCase))
                {
                    desiredApps.Add(prevSourceApp);
                }

                if (!SourceAppFilterOptions.SequenceEqual(desiredApps, StringComparer.Ordinal))
                {
                    SourceAppFilterOptions.Clear();
                    foreach (var app in desiredApps)
                    {
                        SourceAppFilterOptions.Add(app);
                    }
                }

                SelectedSourceAppFilter = desiredApps.FirstOrDefault(a =>
                    string.Equals(a, prevSourceApp, StringComparison.OrdinalIgnoreCase)) ?? AllSourceAppsOption;
            }
            finally
            {
                _isUpdatingFilterOptions = false;
            }

            if (SelectedBatchGroup is null || Groups.All(g => g.Id != SelectedBatchGroup.Id))
            {
                SelectedBatchGroup = Groups.FirstOrDefault();
            }

            DatabaseSizeLabel = ClipboardConverters.FormatByteSize(dbSize);

            SelectedEntries.Clear();
            OnPropertyChanged(nameof(SelectedCount));
            OnPropertyChanged(nameof(HasMultipleSelected));
            OnPropertyChanged(nameof(MultiSelectionSummary));

            AllCount = stats.TotalCount;
            PinnedCount = stats.PinnedCount;
            CodeJsonCount = stats.CodeJsonCount;
            CliCount = stats.CliCount;
            ImageCount = stats.ImageCount;
            TextLinkCount = stats.TextLinkCount;

            SelectedEntry = keepId.HasValue
                ? Entries.FirstOrDefault(e => e.Id == keepId.Value) ?? Entries.FirstOrDefault()
                : Entries.FirstOrDefault();

            IsTemporarilyPaused = _historyService.CapturePausedUntilUtc.HasValue;

            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(VisibleCountSummary));
            OnPropertyChanged(nameof(LoadMoreButtonText));
            OnPropertyChanged(nameof(RecordCapacitySummary));
            OnPropertyChanged(nameof(TotalRecordsBadge));
            OnPropertyChanged(nameof(GroupsHeaderTitle));
            OnPropertyChanged(nameof(RulesHeaderTitle));
            OnPropertyChanged(nameof(TrayStatusSubtitle));
            NotifyFluentAfterRefresh(stats);
        });
    }

    [RelayCommand]
    public async Task LoadNextPageAsync(CancellationToken ct = default)
    {
        if (_disposed || _isLoadingPage || !HasMoreEntries)
        {
            return;
        }

        _isLoadingPage = true;
        _uiPost(() => IsLoadingMore = true);
        try
        {
            var offset = Entries.Count;
            var query = BuildActiveQuery(offset: offset, limit: _pageSize + 1);
            var rawItems = await _historyService.QueryAsync(query, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested)
            {
                return;
            }

            var hasMore = rawItems.Count > _pageSize;
            var nextPage = hasMore ? rawItems.Take(_pageSize).ToArray() : rawItems;

            _uiPost(() =>
            {
                if (_disposed) return;

                var now = _timeProvider.GetUtcNow();
                var existingIds = new HashSet<long>(Entries.Select(e => e.Id));
                foreach (var entry in nextPage)
                {
                    if (!existingIds.Add(entry.Id))
                    {
                        continue;
                    }

                    var imgPath = !string.IsNullOrWhiteSpace(entry.ImagePath)
                        ? _imageStorage.GetFullPath(entry.ImagePath)
                        : null;
                    Entries.Add(new ClipboardEntryViewModel(entry, imgPath, Entries.Count + 1, now));
                }

                HasMoreEntries = hasMore;
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(VisibleCountSummary));
                OnPropertyChanged(nameof(LoadMoreButtonText));
            });
        }
        finally
        {
            _isLoadingPage = false;
            _uiPost(() => IsLoadingMore = false);
        }
    }

    private ClipboardQuery BuildActiveQuery(int offset = 0, int? limit = null)
    {
        var parsed = QueryPrefixParser.Parse(SearchText, SearchMatchMode);
        var search = parsed.SearchText;
        var effectiveMatchMode = parsed.MatchMode;
        var pinnedOnly = IsQuickPinnedToggle;
        var fromLanOnly = parsed.FromLanOnly;
        long? groupId = SelectedQuickGroupId;
        IReadOnlyList<SemanticClipKind>? semanticKinds = parsed.SemanticFilter;
        ClipboardContentType? contentType = parsed.TypeFilter;
        DateTimeOffset? smartSinceUtc = null;

        if (ActiveNavKey.StartsWith("group:", StringComparison.Ordinal) &&
            long.TryParse(ActiveNavKey["group:".Length..], out var gid))
        {
            groupId = gid;
        }
        else
        {
            var effective = ActiveNavKey != "all" ? ActiveNavKey : QuickChipFilter;
            switch (effective)
            {
                case "pinned":
                    pinnedOnly = true;
                    break;
                case "today":
                    var nowUtc = _timeProvider.GetUtcNow();
                    smartSinceUtc = new DateTimeOffset(
                        TimeZoneInfo.ConvertTime(nowUtc, _timeProvider.LocalTimeZone).Date,
                        _timeProvider.LocalTimeZone.GetUtcOffset(nowUtc)).ToUniversalTime();
                    break;
                case "lan":
                    fromLanOnly = true;
                    break;
                case "code":
                    semanticKinds = new[] { SemanticClipKind.Json, SemanticClipKind.Code, SemanticClipKind.Cli };
                    break;
                case "cli":
                    semanticKinds = new[] { SemanticClipKind.Cli };
                    break;
                case "image":
                    contentType = ClipboardContentType.Image;
                    break;
                case "files":
                    contentType = ClipboardContentType.Files;
                    break;
                case "text":
                    contentType = ClipboardContentType.Text;
                    break;
            }
        }

        // Apply secondary chip filter inside a group or workbench if active
        if (groupId.HasValue && QuickChipFilter != "all")
        {
            switch (QuickChipFilter)
            {
                case "pinned": pinnedOnly = true; break;
                case "code": semanticKinds = new[] { SemanticClipKind.Json, SemanticClipKind.Code, SemanticClipKind.Cli }; break;
                case "cli": semanticKinds = new[] { SemanticClipKind.Cli }; break;
                case "image": contentType = ClipboardContentType.Image; break;
                case "files": contentType = ClipboardContentType.Files; break;
            }
        }

        var sourceAppFilter = ScreenMode == AppScreenMode.Workbench &&
                              !string.IsNullOrWhiteSpace(SelectedSourceAppFilter) &&
                              !string.Equals(SelectedSourceAppFilter, AllSourceAppsOption, StringComparison.Ordinal)
            ? SelectedSourceAppFilter
            : null;

        DateTimeOffset? sinceUtc = smartSinceUtc;
        if (sinceUtc is null && ScreenMode == AppScreenMode.Workbench && SelectedTimeRangeIndex > 0)
        {
            var nowUtc = _timeProvider.GetUtcNow();
            sinceUtc = SelectedTimeRangeIndex switch
            {
                1 => new DateTimeOffset(
                    TimeZoneInfo.ConvertTime(nowUtc, _timeProvider.LocalTimeZone).Date,
                    _timeProvider.LocalTimeZone.GetUtcOffset(nowUtc)).ToUniversalTime(),
                2 => nowUtc.AddDays(-7),
                3 => nowUtc.AddDays(-30),
                _ => null
            };
        }

        var richFormatOnly = ScreenMode == AppScreenMode.Workbench && FilterRichFormatOnly;
        var hasHotkeyOnly = ScreenMode == AppScreenMode.Workbench && FilterHasHotkeyOnly;

        return new ClipboardQuery
        {
            SearchText = search,
            MatchMode = effectiveMatchMode,
            CaseSensitive = IsCaseSensitiveSearch,
            ContentType = contentType,
            SemanticKinds = semanticKinds,
            GroupId = groupId,
            PinnedOnly = pinnedOnly,
            FromLanOnly = fromLanOnly,
            SourceApp = sourceAppFilter,
            SinceUtc = sinceUtc,
            RichFormatOnly = richFormatOnly,
            HasHotkeyOnly = hasHotkeyOnly,
            SortOrder = (ClipboardSortOrder)Math.Clamp(SelectedSortOrderIndex, 0, 2),
            Limit = limit ?? _pageSize,
            Offset = Math.Max(0, offset)
        };
    }

    public void MoveSelection(int delta)
    {
        if (Entries.Count == 0) return;
        var currentIndex = SelectedEntry is not null ? Entries.IndexOf(SelectedEntry) : -1;
        var nextIndex = currentIndex < 0
            ? (delta > 0 ? 0 : Entries.Count - 1)
            : Math.Clamp(currentIndex + delta, 0, Entries.Count - 1);
        SelectedEntry = Entries[nextIndex];
    }

    // --- Navigation Commands ---

    [RelayCommand]
    private void OpenQuickPaste()
    {
        ActiveNavKey = "all";
        QuickChipFilter = "all";
        NotifyNavProperties();
        ScreenMode = AppScreenMode.QuickPaste;
        _ = RefreshAsync();
    }

    [RelayCommand]
    private void OpenWorkbench()
    {
        ScreenMode = AppScreenMode.Workbench;
        _ = RefreshAsync(preferredSelectedId: SelectedEntry?.Id);
    }

    [RelayCommand]
    private void OpenDetailEdit(ClipboardEntryViewModel? entry)
    {
        var target = entry ?? SelectedEntry;
        if (target is null) return;
        SelectedEntry = target;
        EditBufferText = target.IsText ? target.FullText : target.PreviewText;
        EditHotkeyGestureInput = target.HotkeyGesture ?? string.Empty;
        EditHotkeyHasConflict = false;
        EditHotkeyIsActive = !string.IsNullOrWhiteSpace(target.HotkeyGesture);
        EditHotkeyStatusText = EditHotkeyIsActive ? "已生效" : "未绑定";
        ScreenMode = AppScreenMode.DetailEdit;
    }

    [RelayCommand]
    private void OpenGroupsRules()
    {
        IsGroupCreatorOpen = false;
        IsRuleCreatorOpen = false;
        ScreenMode = AppScreenMode.GroupsRules;
        _ = RefreshAsync();
    }

    [RelayCommand]
    private void OpenPreferences()
    {
        PreferencesFeedback = string.Empty;
        ScreenMode = AppScreenMode.Preferences;
    }

    [RelayCommand]
    private void SelectPreferencesTab(string tabKey)
    {
        if (!string.IsNullOrWhiteSpace(tabKey))
        {
            SelectedPreferencesTab = tabKey;
        }
    }

    [RelayCommand]
    private void ToggleRichFormatFilter()
    {
        FilterRichFormatOnly = !FilterRichFormatOnly;
    }

    [RelayCommand]
    private void ToggleHasHotkeyFilter()
    {
        FilterHasHotkeyOnly = !FilterHasHotkeyOnly;
    }

    [RelayCommand]
    private void ResetAdvancedFilters()
    {
        _isUpdatingFilterOptions = true;
        try
        {
            SelectedSourceAppFilter = AllSourceAppsOption;
            SelectedTimeRangeIndex = 0;
            FilterRichFormatOnly = false;
            FilterHasHotkeyOnly = false;
        }
        finally
        {
            _isUpdatingFilterOptions = false;
        }

        OnPropertyChanged(nameof(HasActiveAdvancedFilters));
        _ = RefreshAsync();
    }

    [RelayCommand]
    private void SelectPlainPreviewMode()
    {
        IsRichSourcePreviewMode = false;
    }

    [RelayCommand]
    private async Task SelectRichSourcePreviewModeAsync()
    {
        if (SelectedEntry is null || !SelectedEntry.HasRichFormats)
        {
            IsRichSourcePreviewMode = false;
            return;
        }

        IsRichSourcePreviewMode = true;
        await LoadSelectedEntryRichSourceAsync();
    }

    public async Task LoadSelectedEntryRichSourceAsync(CancellationToken ct = default)
    {
        var target = SelectedEntry;
        if (target is null || !target.HasRichFormats)
        {
            SelectedEntryRichSourceText = string.Empty;
            return;
        }

        _richSourceCts?.Cancel();
        _richSourceCts?.Dispose();
        _richSourceCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = _richSourceCts.Token;

        _uiPost(() => IsLoadingRichSource = true);
        try
        {
            var formats = await _historyService.GetEntryFormatsAsync(target.Id, token).ConfigureAwait(false);
            if (token.IsCancellationRequested)
            {
                return;
            }

            var (label, source) = RichFormatDecoder.DecodeBestRichSource(formats);
            _uiPost(() =>
            {
                if (_disposed || token.IsCancellationRequested || SelectedEntry?.Id != target.Id)
                {
                    return;
                }

                RichSourceTabLabel = label;
                SelectedEntryRichSourceText = string.IsNullOrEmpty(source) ? "（无富文本源码内容）" : source;
            });
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _uiPost(() => IsLoadingRichSource = false);
        }
    }

    [RelayCommand]
    private void RequestSaveImageAs(ClipboardEntryViewModel? entry)
    {
        var target = entry ?? SelectedEntry;
        if (target is null || !target.IsImage) return;
        SaveImageAsRequested?.Invoke(this, target);
    }

    public async Task<bool> SaveImageAsAsync(ClipboardEntryViewModel? entry, string destinationPath)
    {
        var target = entry ?? SelectedEntry;
        if (target is null || !target.IsImage || string.IsNullOrWhiteSpace(destinationPath))
        {
            return false;
        }

        byte[]? bytes = null;
        if (!string.IsNullOrWhiteSpace(target.Model.ImagePath))
        {
            bytes = await _imageStorage.ReadPngAsync(target.Model.ImagePath);
        }
        else if (!string.IsNullOrWhiteSpace(target.FullImagePath) && File.Exists(target.FullImagePath))
        {
            bytes = await File.ReadAllBytesAsync(target.FullImagePath);
        }

        if (bytes is null || bytes.Length == 0)
        {
            ShowTransientStatus("无法读取原始图片文件");
            return false;
        }

        var dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        await File.WriteAllBytesAsync(destinationPath, bytes);
        ShowTransientStatus($"已另存为 PNG：{Path.GetFileName(destinationPath)}");
        return true;
    }

    [RelayCommand]
    private void RevealImageInExplorer(ClipboardEntryViewModel? entry)
    {
        var target = entry ?? SelectedEntry;
        if (target is null || !target.IsImage) return;

        var fullPath = target.FullImagePath;
        if (!ShellFileHelper.RevealInExplorer(fullPath, out var err))
        {
            ShowTransientStatus(err ?? "无法定位图片文件");
        }
    }

    [RelayCommand]
    private void RevealFilePathInExplorer(string? path)
    {
        if (!ShellFileHelper.RevealInExplorer(path, out var err))
        {
            ShowTransientStatus(err ?? "无法定位文件");
        }
    }

    [RelayCommand]
    private void SelectNav(string navKey)
    {
        ActiveNavKey = navKey;
        QuickChipFilter = "all";
        NotifyNavProperties();
        _ = RefreshAsync();
    }

    [RelayCommand]
    private void SelectGroup(ClipGroupViewModel? group)
    {
        if (group is null) return;
        ActiveNavKey = $"group:{group.Id}";
        QuickChipFilter = "all";
        if (ScreenMode != AppScreenMode.Workbench)
        {
            ScreenMode = AppScreenMode.Workbench;
        }

        NotifyNavProperties();
        _ = RefreshAsync();
    }

    [RelayCommand]
    private void SelectQuickChip(string filterKey)
    {
        QuickChipFilter = filterKey;
        if (ScreenMode == AppScreenMode.QuickPaste)
        {
            ActiveNavKey = "all";
        }

        NotifyNavProperties();
        _ = RefreshAsync();
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    [RelayCommand]
    private void ToggleWildcardSearch()
    {
        SearchMatchMode = SearchMatchMode == SearchMatchMode.Wildcard
            ? SearchMatchMode.Contains
            : SearchMatchMode.Wildcard;
        ShowTransientStatus(IsWildcardSearch ? "已启用通配符搜索 (* / ?)" : "已切换回标准搜索");
    }

    [RelayCommand]
    private void ToggleRegexSearch()
    {
        SearchMatchMode = SearchMatchMode == SearchMatchMode.Regex
            ? SearchMatchMode.Contains
            : SearchMatchMode.Regex;
        ShowTransientStatus(IsRegexSearch ? "已启用正则表达式搜索 (.*)" : "已切换回标准搜索");
    }

    [RelayCommand]
    private void ToggleAlwaysOpenLock()
    {
        IsAlwaysOpenLocked = !IsAlwaysOpenLocked;
        ShowTransientStatus(IsAlwaysOpenLocked
            ? "已锁定悬浮窗常驻 (Ctrl+Space 取消)"
            : "已取消悬浮窗常驻锁定");
    }

    private void NotifyNavProperties()
    {
        OnPropertyChanged(nameof(IsNavAll));
        OnPropertyChanged(nameof(IsNavPinned));
        OnPropertyChanged(nameof(IsNavCode));
        OnPropertyChanged(nameof(IsNavCli));
        OnPropertyChanged(nameof(IsNavImage));
        OnPropertyChanged(nameof(IsNavText));
        OnPropertyChanged(nameof(IsChipAll));
        OnPropertyChanged(nameof(IsChipPinned));
        OnPropertyChanged(nameof(IsChipCode));
        OnPropertyChanged(nameof(IsChipCli));
        OnPropertyChanged(nameof(IsChipImage));
        foreach (var g in Groups)
        {
            g.IsSelected = ActiveNavKey == $"group:{g.Id}";
        }
    }

    // --- Paste & Clipboard Item Commands ---

    [RelayCommand]
    private async Task PasteSelectedAsync() => await ActivateEntryAsync(SelectedEntry, allowAutoPaste: true, forcePlainText: false);

    [RelayCommand]
    private async Task CopyPlainSelectedAsync() => await ActivateEntryAsync(SelectedEntry, allowAutoPaste: true, forcePlainText: true);

    [RelayCommand]
    private async Task CopyOnlySelectedAsync(ClipboardEntryViewModel? entry)
        => await ActivateEntryAsync(entry ?? SelectedEntry, allowAutoPaste: false, forcePlainText: false);

    [RelayCommand]
    private async Task PastePlainEntryAsync(ClipboardEntryViewModel? entry)
        => await ActivateEntryAsync(entry ?? SelectedEntry, allowAutoPaste: true, forcePlainText: true);

    [RelayCommand]
    private async Task ActivateEntryItemAsync(ClipboardEntryViewModel? entry)
        => await ActivateEntryAsync(entry ?? SelectedEntry, allowAutoPaste: true, forcePlainText: false);

    [RelayCommand]
    private async Task SpecialPasteAsync(string? transformName)
    {
        if (string.IsNullOrWhiteSpace(transformName) ||
            !Enum.TryParse<SpecialPasteTransform>(transformName, ignoreCase: true, out var transform))
        {
            return;
        }

        await ExecuteSpecialPasteAsync(SelectedEntry, transform);
    }

    public async Task ExecuteSpecialPasteAsync(ClipboardEntryViewModel? entry, SpecialPasteTransform transform)
    {
        if (transform == SpecialPasteTransform.PlainText)
        {
            await ActivateEntryAsync(entry ?? SelectedEntry, allowAutoPaste: true, forcePlainText: true);
            return;
        }

        if (SpecialPasteTransformer.IsDynamicGenerator(transform))
        {
            var generated = SpecialPasteTransformer.Transform(null, transform, _timeProvider);
            var wrote = await _historyService.CopyTransientTextAsync(generated);
            if (!wrote)
            {
                ShowTransientStatus("写入剪贴板失败");
                return;
            }

            var autoPaste = _historyService.CurrentSettings.AutoPasteOnSelect;
            ShowTransientStatus(autoPaste
                ? $"已粘贴：{SpecialPasteTransformer.GetDisplayName(transform)}"
                : $"已复制：{SpecialPasteTransformer.GetDisplayName(transform)}");
            HideAndPasteRequested?.Invoke(this, new PasteActionRequestedEventArgs(autoPaste));
            return;
        }

        var target = entry ?? SelectedEntry;
        if (target is null)
        {
            return;
        }

        SelectedEntry = target;
        var sourceText = target.IsText ? target.FullText : target.PreviewText;
        var transformed = SpecialPasteTransformer.Transform(sourceText, transform, _timeProvider);

        var ok = await _historyService.CopyToClipboardAsync(
            target.Model,
            countAsPaste: true,
            forcePlainText: true,
            textOverride: transformed);
        if (!ok)
        {
            ShowTransientStatus("写入剪贴板失败");
            return;
        }

        var shouldAutoPaste = _historyService.CurrentSettings.AutoPasteOnSelect;
        ShowTransientStatus(shouldAutoPaste
            ? $"特殊粘贴：{SpecialPasteTransformer.GetDisplayName(transform)}"
            : $"已复制转换结果：{SpecialPasteTransformer.GetDisplayName(transform)}");
        HideAndPasteRequested?.Invoke(this, new PasteActionRequestedEventArgs(shouldAutoPaste));
    }

    public async Task ActivateEntryAsync(ClipboardEntryViewModel? entry, bool allowAutoPaste, bool forcePlainText = false)
    {
        if (entry is null) return;
        SelectedEntry = entry;

        var ok = await _historyService.CopyToClipboardAsync(
            entry.Model,
            countAsPaste: allowAutoPaste,
            forcePlainText: forcePlainText);
        if (!ok)
        {
            ShowTransientStatus("写入剪贴板失败（文件或图片可能已移除）");
            return;
        }

        var shouldAutoPaste = allowAutoPaste && _historyService.CurrentSettings.AutoPasteOnSelect;
        var effectivePlain = forcePlainText || _historyService.CurrentSettings.PasteAsPlainTextByDefault;
        ShowTransientStatus(shouldAutoPaste
            ? (effectivePlain ? "已以纯文本粘贴到当前应用" : "已粘贴到当前应用")
            : (effectivePlain ? "已复制纯文本到剪贴板" : "已复制到剪贴板"));
        HideAndPasteRequested?.Invoke(this, new PasteActionRequestedEventArgs(shouldAutoPaste));
    }

    public async Task QuickPasteByIndexAsync(int oneBasedIndex, bool allowAutoPaste = true, bool forcePlainText = false)
    {
        var idx = oneBasedIndex - 1;
        if (idx >= 0 && idx < Entries.Count)
        {
            await ActivateEntryAsync(Entries[idx], allowAutoPaste, forcePlainText);
        }
    }

    // --- Phase P2: Multi-Select, Merge Paste, Batch Actions & Drag-Drop ---

    public void UpdateSelectedEntries(IEnumerable<ClipboardEntryViewModel> selected)
    {
        SelectedEntries.Clear();
        foreach (var item in selected)
        {
            SelectedEntries.Add(item);
        }

        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasMultipleSelected));
        OnPropertyChanged(nameof(MultiSelectionSummary));
    }

    [RelayCommand]
    private async Task MergePasteNewLineAsync() => await MergePasteAsync(Environment.NewLine);

    [RelayCommand]
    private async Task MergePasteCommaAsync() => await MergePasteAsync(", ");

    [RelayCommand]
    private async Task MergePasteSpaceAsync() => await MergePasteAsync(" ");

    public async Task MergePasteAsync(string separator)
    {
        var targets = SelectedEntries.Count > 0
            ? SelectedEntries.ToArray()
            : (SelectedEntry is not null ? [SelectedEntry] : Array.Empty<ClipboardEntryViewModel>());
        if (targets.Length == 0)
        {
            return;
        }

        var parts = targets
            .Select(e => e.IsText ? e.FullText : e.PreviewText)
            .Where(s => !string.IsNullOrEmpty(s))
            .ToArray();
        if (parts.Length == 0)
        {
            return;
        }

        var merged = string.Join(separator, parts);
        var ok = await _historyService.CopyTransientTextAsync(merged);
        if (!ok)
        {
            ShowTransientStatus("合并粘贴写入剪贴板失败");
            return;
        }

        var shouldAutoPaste = _historyService.CurrentSettings.AutoPasteOnSelect;
        ShowTransientStatus($"已合并 {parts.Length} 条记录并{(shouldAutoPaste ? "粘贴" : "复制")}");
        HideAndPasteRequested?.Invoke(this, new PasteActionRequestedEventArgs(shouldAutoPaste));
    }

    [RelayCommand]
    private async Task BatchAssignGroupAsync(ClipGroupViewModel? group)
    {
        var dest = group ?? SelectedBatchGroup;
        if (dest is null) return;

        var ids = SelectedEntries.Count > 0
            ? SelectedEntries.Select(e => e.Id).ToArray()
            : (SelectedEntry is not null ? [SelectedEntry.Id] : Array.Empty<long>());
        if (ids.Length == 0) return;

        await _historyService.BatchAssignGroupAsync(ids, dest.Id);
        ShowTransientStatus($"已将 {ids.Length} 条记录移入分组：{dest.Name}");
    }

    [RelayCommand]
    private async Task BatchRemoveGroupAsync()
    {
        var ids = SelectedEntries.Count > 0
            ? SelectedEntries.Select(e => e.Id).ToArray()
            : (SelectedEntry is not null ? [SelectedEntry.Id] : Array.Empty<long>());
        if (ids.Length == 0) return;

        await _historyService.BatchAssignGroupAsync(ids, null);
        ShowTransientStatus($"已将 {ids.Length} 条记录移出分组");
    }

    [RelayCommand]
    private async Task BatchDeleteSelectedAsync()
    {
        var ids = SelectedEntries.Count > 0
            ? SelectedEntries.Select(e => e.Id).ToArray()
            : (SelectedEntry is not null ? [SelectedEntry.Id] : Array.Empty<long>());
        if (ids.Length == 0) return;

        var snapshots = await _historyService.BatchDeleteWithUndoAsync(ids);
        if (snapshots.Count > 0)
        {
            ShowUndoBanner(snapshots, $"已批量删除 {snapshots.Count} 条记录");
        }
    }

    public async Task AssignEntryOrSelectionToGroupAsync(long draggedEntryId, long targetGroupId, string targetGroupName)
    {
        var selectedIds = SelectedEntries.Select(e => e.Id).ToArray();
        var ids = selectedIds.Length > 1 && selectedIds.Contains(draggedEntryId)
            ? selectedIds
            : new[] { draggedEntryId };

        await _historyService.BatchAssignGroupAsync(ids, targetGroupId);
        ShowTransientStatus(ids.Length > 1
            ? $"已拖入 {ids.Length} 条记录到分组：{targetGroupName}"
            : $"已拖入分组：{targetGroupName}");
    }

    // --- Phase P2: Per-Clip Dedicated Hotkey ---

    [RelayCommand]
    private async Task CommitEntryHotkeyAsync(string? recordedGesture)
    {
        var target = SelectedEntry;
        if (target is null) return;

        var raw = (recordedGesture ?? EditHotkeyGestureInput).Trim();
        if (string.IsNullOrEmpty(raw))
        {
            _hotkeyService.UnregisterNamed(HotkeyActionIds.ForClip(target.Id));
            EditHotkeyGestureInput = string.Empty;
            EditHotkeyHasConflict = false;
            EditHotkeyIsActive = false;
            EditHotkeyStatusText = "未绑定";
            await _historyService.SetEntryHotkeyAsync(target.Id, null);
            ShowTransientStatus("已清除专属全局热键");
            return;
        }

        if (!HotkeyParser.TryParseGesture(raw, out var mods, out var key))
        {
            EditHotkeyHasConflict = true;
            EditHotkeyIsActive = false;
            EditHotkeyStatusText = "格式无效";
            ShowTransientStatus("热键格式无效，示例：Ctrl+Alt+M");
            return;
        }

        var formatted = HotkeyParser.FormatGesture(mods, key);
        if (_hotkeyService is not NoOpGlobalHotkeyService)
        {
            var res = _hotkeyService.RegisterNamed(HotkeyActionIds.ForClip(target.Id), mods, key);
            if (!res.Success)
            {
                // Restore previous per-clip hotkey if one existed
                if (HotkeyParser.TryParseGesture(target.HotkeyGesture, out var prevMods, out var prevKey))
                {
                    _hotkeyService.RegisterNamed(HotkeyActionIds.ForClip(target.Id), prevMods, prevKey);
                }

                EditHotkeyHasConflict = true;
                EditHotkeyIsActive = false;
                EditHotkeyStatusText = "已被其他应用占用";
                ShowTransientStatus(res.ErrorMessage ?? $"热键 {formatted} 已被占用");
                return;
            }
        }

        EditHotkeyGestureInput = formatted;
        EditHotkeyHasConflict = false;
        EditHotkeyIsActive = true;
        EditHotkeyStatusText = "已生效";
        await _historyService.SetEntryHotkeyAsync(target.Id, formatted);
        ShowTransientStatus($"已绑定专属热键：{formatted}");
    }

    [RelayCommand]
    private async Task SaveEntryHotkeyAsync()
        => await CommitEntryHotkeyAsync(EditHotkeyGestureInput);

    [RelayCommand]
    private async Task ClearEntryHotkeyAsync()
        => await CommitEntryHotkeyAsync(string.Empty);

    // --- Phase P2: Independent Copy Buffers (1..3) ---

    [RelayCommand]
    private async Task StoreEntryToBufferAsync(string? slotText)
    {
        if (!int.TryParse(slotText, out var slot) || slot is < 1 or > 3) return;
        var target = SelectedEntry;
        if (target is null) return;

        var saved = await _historyService.StoreEntryToBufferAsync(slot, target.Model);
        if (saved is not null)
        {
            ShowTransientStatus($"已存入独立缓冲区 B{slot}");
        }
    }

    [RelayCommand]
    private async Task PasteFromBufferAsync(CopyBufferViewModel? buffer)
    {
        if (buffer is null || buffer.IsEmpty)
        {
            ShowTransientStatus("该缓冲区为空");
            return;
        }

        var ok = await _historyService.PasteFromCopyBufferAsync(buffer.Slot);
        if (!ok)
        {
            ShowTransientStatus("从缓冲区粘贴失败");
            return;
        }

        var shouldAutoPaste = _historyService.CurrentSettings.AutoPasteOnSelect;
        ShowTransientStatus($"已从缓冲区 B{buffer.Slot} {(shouldAutoPaste ? "粘贴" : "复制")}");
        HideAndPasteRequested?.Invoke(this, new PasteActionRequestedEventArgs(shouldAutoPaste));
    }

    [RelayCommand]
    private async Task ClearBufferAsync(CopyBufferViewModel? buffer)
    {
        if (buffer is null) return;
        await _historyService.ClearCopyBufferAsync(buffer.Slot);
        ShowTransientStatus($"已清空缓冲区 B{buffer.Slot}");
    }

    // --- Phase P2: Database Maintenance, Custom DB Path & Import/Export ---

    [RelayCommand]
    private async Task CompactDatabaseAsync()
    {
        var result = await _historyService.CompactDatabaseAsync();
        DatabaseSizeLabel = ClipboardConverters.FormatByteSize(result.SizeAfterBytes);
        var orphanPart = result.CleanedOrphanImages > 0
            ? $"，另回收 {result.CleanedOrphanImages} 张孤儿图片（{ClipboardConverters.FormatByteSize(result.ReclaimedImageBytes)}）"
            : string.Empty;
        PreferencesFeedback = result.ReclaimedBytes > 0
            ? $"已完成 VACUUM 压缩，回收 {ClipboardConverters.FormatByteSize(result.ReclaimedBytes)}{orphanPart}（当前 {DatabaseSizeLabel}）"
            : $"数据库已处于紧凑状态{orphanPart}（当前 {DatabaseSizeLabel}）";
        ShowTransientStatus(PreferencesFeedback);
    }

    [RelayCommand]
    private void SaveCustomDatabasePath()
    {
        if (IsPortableMode)
        {
            PreferencesFeedback = "当前为便携模式 (portable.flag)，如需自定义路径请先移除程序目录下的 portable.flag。";
            return;
        }

        StoragePathResolver.SaveCustomDatabasePath(CustomDatabasePathInput);
        PreferencesFeedback = string.IsNullOrWhiteSpace(CustomDatabasePathInput)
            ? "已恢复默认数据库路径，重启 NetClip 后生效。"
            : $"已保存自定义路径（展开为 {StoragePathResolver.ExpandPath(CustomDatabasePathInput)}），重启 NetClip 后生效。";
        ShowTransientStatus("数据库路径配置已保存（重启生效）");
    }

    [RelayCommand]
    private void ResetCustomDatabasePath()
    {
        CustomDatabasePathInput = string.Empty;
        SaveCustomDatabasePath();
    }

    public async Task ExportJsonAsync(string filePath)
    {
        if (_dataTransferService is null) return;
        var count = await _dataTransferService.ExportJsonAsync(filePath);
        PreferencesFeedback = $"已导出 {count} 条记录到 JSON 文件";
        ShowTransientStatus(PreferencesFeedback);
    }

    public async Task ExportZipAsync(string filePath)
    {
        if (_dataTransferService is null) return;
        var count = await _dataTransferService.ExportZipAsync(filePath);
        PreferencesFeedback = $"已打包导出 {count} 条记录及图片到 ZIP 备份";
        ShowTransientStatus(PreferencesFeedback);
    }

    public async Task ImportFileAsync(string filePath)
    {
        if (_dataTransferService is null) return;
        var res = await _dataTransferService.ImportAsync(filePath);
        await RefreshAsync();
        PreferencesFeedback = $"导入完成：新增 {res.ImportedEntries} 条记录、{res.ImportedGroups} 个分组、{res.ImportedImages} 张图片（跳过重复 {res.SkippedDuplicates} 条）";
        ShowTransientStatus(PreferencesFeedback);
    }

    public async Task ImportDittoDbAsync(string dittoDbPath)
    {
        if (_dataTransferService is null) return;
        var res = await _dataTransferService.ImportDittoDatabaseAsync(dittoDbPath);
        await RefreshAsync();
        PreferencesFeedback = $"Ditto 迁移完成：导入 {res.ImportedEntries} 条记录、{res.ImportedGroups} 个分组（跳过重复 {res.SkippedDuplicates} 条）";
        ShowTransientStatus(PreferencesFeedback);
    }

    [RelayCommand]
    private async Task TogglePinAsync(ClipboardEntryViewModel? entry)
    {
        var target = entry ?? SelectedEntry;
        if (target is null) return;
        var nextPinned = !target.IsPinned;
        await _historyService.TogglePinAsync(target.Id, nextPinned);
        ShowTransientStatus(nextPinned ? "已固定到顶部" : "已取消固定");
    }

    [RelayCommand]
    private async Task ToggleNeverAutoDeleteAsync(ClipboardEntryViewModel? entry)
    {
        var target = entry ?? SelectedEntry;
        if (target is null) return;
        var nextValue = !target.NeverAutoDelete;
        await _historyService.ToggleNeverAutoDeleteAsync(target.Id, nextValue);
        ShowTransientStatus(nextValue ? "已开启永不自动删除保护" : "已取消永不自动删除保护");
    }

    [RelayCommand]
    private async Task DeleteEntryAsync(ClipboardEntryViewModel? entry)
    {
        var target = entry ?? SelectedEntry;
        if (target is null) return;
        var snapshot = await _historyService.DeleteWithUndoAsync(target.Id);
        if (ScreenMode == AppScreenMode.DetailEdit)
        {
            ScreenMode = AppScreenMode.Workbench;
        }

        if (snapshot is not null)
        {
            ShowUndoBanner(new[] { snapshot }, "已删除 1 条记录");
        }
    }

    [RelayCommand]
    private async Task UndoLastDeletionAsync()
    {
        IReadOnlyList<DeletedEntrySnapshot>? snapshots;
        lock (_timerLock)
        {
            snapshots = _pendingUndoSnapshots;
            _pendingUndoSnapshots = null;
            _undoBannerToken = Guid.Empty;
            _undoBannerTimer?.Dispose();
            _undoBannerTimer = null;
        }

        _uiPost(() =>
        {
            HasUndoableDeletion = false;
            UndoBannerMessage = string.Empty;
        });

        if (snapshots is null || snapshots.Count == 0)
        {
            return;
        }

        var restored = await _historyService.RestoreDeletedEntriesAsync(snapshots);
        if (restored.Count > 0)
        {
            await RefreshAsync(preferredSelectedId: restored[0].Id);
            ShowTransientStatus($"已撤销删除，恢复 {restored.Count} 条记录");
        }
    }

    [RelayCommand]
    private void DismissUndoBanner()
    {
        lock (_timerLock)
        {
            _pendingUndoSnapshots = null;
            _undoBannerToken = Guid.Empty;
            _undoBannerTimer?.Dispose();
            _undoBannerTimer = null;
        }

        _uiPost(() =>
        {
            HasUndoableDeletion = false;
            UndoBannerMessage = string.Empty;
        });
    }

    [RelayCommand]
    private async Task RemoveEntryGroupAsync(ClipboardEntryViewModel? entry)
    {
        var target = entry ?? SelectedEntry;
        if (target is null) return;
        await _historyService.AssignGroupAsync(target.Id, null);
        ShowTransientStatus("已移出分组");
    }

    [RelayCommand]
    private async Task AssignSelectedEntryToGroupAsync(ClipGroupViewModel? group)
    {
        var target = SelectedEntry;
        var dest = group ?? SelectedAssignGroup;
        if (target is null || dest is null) return;
        await _historyService.AssignGroupAsync(target.Id, dest.Id);
        ShowTransientStatus($"已加入分组：{dest.Name}");
    }

    // --- Detail Editor (_1) Transform & Save Commands ---

    [RelayCommand]
    private void FormatJson()
    {
        if (string.IsNullOrWhiteSpace(EditBufferText)) return;
        try
        {
            using var doc = JsonDocument.Parse(EditBufferText);
            EditBufferText = JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            ShowTransientStatus("已格式化 JSON");
        }
        catch (JsonException)
        {
            ShowTransientStatus("当前内容不是有效 JSON");
        }
    }

    [RelayCommand]
    private void MinifyJson()
    {
        if (string.IsNullOrWhiteSpace(EditBufferText)) return;
        try
        {
            using var doc = JsonDocument.Parse(EditBufferText);
            EditBufferText = JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions
            {
                WriteIndented = false,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            ShowTransientStatus("已压缩为单行 JSON");
        }
        catch (JsonException)
        {
            EditBufferText = string.Join(" ", EditBufferText
                .Replace("\r\n", "\n")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim()));
            ShowTransientStatus("已压缩为单行文本");
        }
    }

    [RelayCommand]
    private void EscapeJsonString()
    {
        if (string.IsNullOrEmpty(EditBufferText)) return;
        EditBufferText = JsonSerializer.Serialize(EditBufferText, new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        ShowTransientStatus("已转义为 JSON 字符串");
    }

    [RelayCommand]
    private async Task SaveDetailEditAsync() => await SaveDetailEditCoreAsync(pasteAfterSave: false);

    [RelayCommand]
    private async Task SaveAndPasteDetailEditAsync() => await SaveDetailEditCoreAsync(pasteAfterSave: true);

    private async Task SaveDetailEditCoreAsync(bool pasteAfterSave)
    {
        var target = SelectedEntry;
        if (target is null || string.IsNullOrWhiteSpace(EditBufferText))
        {
            ShowTransientStatus("内容不能为空");
            return;
        }

        var updated = await _historyService.UpdateEntryContentAsync(target.Id, EditBufferText);
        if (updated is null)
        {
            ShowTransientStatus("保存失败");
            return;
        }

        await RefreshAsync(preferredSelectedId: updated.Id);
        ShowTransientStatus("已保存修改");

        if (pasteAfterSave)
        {
            var refreshed = Entries.FirstOrDefault(e => e.Id == updated.Id);
            if (refreshed is not null)
            {
                await ActivateEntryAsync(refreshed, allowAutoPaste: true);
            }
        }
    }

    // --- Groups & Auto-Rules (_2) Commands ---

    [RelayCommand]
    private void ToggleGroupCreator()
    {
        IsGroupCreatorOpen = !IsGroupCreatorOpen;
        if (IsGroupCreatorOpen) IsRuleCreatorOpen = false;
    }

    [RelayCommand]
    private void ToggleRuleCreator()
    {
        IsRuleCreatorOpen = !IsRuleCreatorOpen;
        if (IsRuleCreatorOpen) IsGroupCreatorOpen = false;
    }

    [RelayCommand]
    private async Task CreateGroupAsync()
    {
        if (string.IsNullOrWhiteSpace(NewGroupName))
        {
            ShowTransientStatus("请输入分组名称");
            return;
        }

        try
        {
            await _historyService.CreateGroupAsync(NewGroupName.Trim(), NewGroupDescription.Trim(), "folder", "secondary");
            NewGroupName = string.Empty;
            NewGroupDescription = string.Empty;
            IsGroupCreatorOpen = false;
            ShowTransientStatus("已新建自定义分组");
        }
        catch
        {
            ShowTransientStatus("分组名称已存在或创建失败");
        }
    }

    [RelayCommand]
    private async Task DeleteGroupAsync(ClipGroupViewModel? group)
    {
        if (group is null) return;
        if (ActiveNavKey == $"group:{group.Id}")
        {
            ActiveNavKey = "all";
            NotifyNavProperties();
        }

        await _historyService.DeleteGroupAsync(group.Id);
        ShowTransientStatus($"已删除分组：{group.Name}");
    }

    [RelayCommand]
    private async Task CreateAutoRuleAsync()
    {
        if (string.IsNullOrWhiteSpace(NewRuleName) || NewRuleTargetGroup is null)
        {
            ShowTransientStatus("请填写规则名称并选择目标分组");
            return;
        }

        var cond = (AutoRuleConditionType)Math.Clamp(NewRuleConditionIndex, 0, 3);
        var rule = new AutoRule
        {
            Name = NewRuleName.Trim(),
            ConditionType = cond,
            Pattern = NewRulePattern.Trim(),
            SourceAppFilter = string.IsNullOrWhiteSpace(NewRuleSourceApp) ? null : NewRuleSourceApp.Trim(),
            TargetGroupId = NewRuleTargetGroup.Id,
            TargetGroupName = NewRuleTargetGroup.Name,
            IsEnabled = true,
            Priority = (AutoRules.Count + 1) * 10
        };

        await _historyService.CreateAutoRuleAsync(rule);
        NewRuleName = string.Empty;
        NewRulePattern = string.Empty;
        NewRuleSourceApp = string.Empty;
        IsRuleCreatorOpen = false;
        ShowTransientStatus("已新建自动归类规则");
    }

    [RelayCommand]
    private async Task ToggleAutoRuleAsync(AutoRuleViewModel? rule)
    {
        if (rule is null) return;
        await _historyService.ToggleAutoRuleAsync(rule.Id, !rule.IsEnabled);
        ShowTransientStatus(rule.IsEnabled ? "规则已暂停" : "规则已启用");
    }

    [RelayCommand]
    private async Task DeleteAutoRuleAsync(AutoRuleViewModel? rule)
    {
        if (rule is null) return;
        await _historyService.DeleteAutoRuleAsync(rule.Id);
        ShowTransientStatus("已删除自动规则");
    }

    // --- Preferences (_3) & Tray Popover (glassclip_3) Commands ---

    [RelayCommand]
    private void ToggleAddIgnoredApp()
    {
        IsAddingIgnoredApp = !IsAddingIgnoredApp;
        NewIgnoredAppInput = string.Empty;
    }

    [RelayCommand]
    private async Task AddIgnoredAppAsync()
    {
        var clean = NewIgnoredAppInput.Trim();
        if (string.IsNullOrWhiteSpace(clean)) return;
        if (!IgnoredApps.Any(a => string.Equals(a, clean, StringComparison.OrdinalIgnoreCase)))
        {
            IgnoredApps.Add(clean);
            await PersistPreferencesAsync();
        }

        NewIgnoredAppInput = string.Empty;
        IsAddingIgnoredApp = false;
    }

    [RelayCommand]
    private async Task RemoveIgnoredAppAsync(string? appName)
    {
        if (string.IsNullOrWhiteSpace(appName)) return;
        if (IgnoredApps.Remove(appName))
        {
            await PersistPreferencesAsync();
        }
    }

    [RelayCommand]
    private void ToggleAddPasteRule()
    {
        IsAddingPasteRule = !IsAddingPasteRule;
        NewPasteRuleAppInput = string.Empty;
        NewPasteRuleShortcutIndex = 1; // Default to Shift+Insert
    }

    [RelayCommand]
    private async Task AddPasteRuleAsync()
    {
        var clean = NewPasteRuleAppInput.Trim();
        if (string.IsNullOrWhiteSpace(clean)) return;

        var style = (PasteShortcutStyle)Math.Clamp(NewPasteRuleShortcutIndex, 0, 2);
        var existing = CustomPasteRules.FirstOrDefault(r =>
            string.Equals(r.ProcessName, clean, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            CustomPasteRules.Remove(existing);
        }

        CustomPasteRules.Add(new AppPasteRuleViewModel(new AppPasteRule(clean, style)));
        NewPasteRuleAppInput = string.Empty;
        IsAddingPasteRule = false;
        await PersistPreferencesAsync();
        ShowTransientStatus($"已配置 {clean} 使用 {AppPasteRuleViewModel.FormatShortcut(style)}");
    }

    [RelayCommand]
    private async Task RemovePasteRuleAsync(AppPasteRuleViewModel? rule)
    {
        if (rule is null) return;
        if (CustomPasteRules.Remove(rule))
        {
            await PersistPreferencesAsync();
        }
    }

    public async Task SaveWindowBoundsAsync(AppScreenMode mode, int x, int y, double width, double height)
    {
        if (_disposed || width < 400 || height < 300)
        {
            return;
        }

        var current = _historyService.CurrentSettings;
        AppSettings updated;
        if (mode == AppScreenMode.QuickPaste)
        {
            if (current.SavedQuickPasteX == x &&
                current.SavedQuickPasteY == y &&
                current.SavedQuickPasteWidth == width &&
                current.SavedQuickPasteHeight == height)
            {
                return;
            }

            updated = current with
            {
                SavedQuickPasteX = x,
                SavedQuickPasteY = y,
                SavedQuickPasteWidth = width,
                SavedQuickPasteHeight = height
            };
        }
        else
        {
            if (current.SavedWorkbenchX == x &&
                current.SavedWorkbenchY == y &&
                current.SavedWorkbenchWidth == width &&
                current.SavedWorkbenchHeight == height)
            {
                return;
            }

            updated = current with
            {
                SavedWorkbenchX = x,
                SavedWorkbenchY = y,
                SavedWorkbenchWidth = width,
                SavedWorkbenchHeight = height
            };
        }

        await _historyService.UpdateSettingsAsync(updated);
    }

    public const int ClearConfirmTimeoutSeconds = 9;

    [RelayCommand]
    private async Task RequestClearUnpinnedAsync()
    {
        var unprotectedCount = await _historyService.GetUnprotectedCountAsync();
        if (unprotectedCount <= 0)
        {
            CancelClearUnpinned();
            ShowTransientStatus("没有可清空的普通记录");
            ShowTrayFeedback("没有可清空的普通记录（置顶/分组/热键项已受保护）", isError: false);
            return;
        }

        Guid token;
        lock (_timerLock)
        {
            if (_disposed) return;
            _clearConfirmTimer?.Dispose();
            token = Guid.NewGuid();
            _clearConfirmToken = token;
            _clearConfirmTimer = _timeProvider.CreateTimer(
                OnClearConfirmExpired,
                token,
                TimeSpan.FromSeconds(ClearConfirmTimeoutSeconds),
                Timeout.InfiniteTimeSpan);
        }

        _uiPost(() =>
        {
            if (_disposed) return;
            PendingClearCount = unprotectedCount;
            IsConfirmingClearHistory = true;
        });
    }

    [RelayCommand]
    private void CancelClearUnpinned()
    {
        lock (_timerLock)
        {
            _clearConfirmToken = Guid.Empty;
            _clearConfirmTimer?.Dispose();
            _clearConfirmTimer = null;
        }

        _uiPost(() =>
        {
            IsConfirmingClearHistory = false;
            PendingClearCount = 0;
        });
    }

    [RelayCommand]
    private async Task ClearUnpinnedAsync()
    {
        CancelClearUnpinned();
        var removed = await _historyService.ClearUnpinnedAsync();
        ShowTransientStatus(removed > 0 ? $"已清空 {removed} 条普通记录（已保护固定/分组/热键/永不删除）" : "没有可清空的普通记录");
    }

    [RelayCommand]
    private void PauseFor15Minutes()
    {
        _historyService.PauseCaptureFor(TimeSpan.FromMinutes(15));
        IsTemporarilyPaused = true;
        ShowTransientStatus("已暂停监听 15 分钟");
    }

    [RelayCommand]
    private async Task ToggleListeningAsync()
    {
        if (IsTemporarilyPaused)
        {
            _historyService.ResumeTemporaryPause();
            IsTemporarilyPaused = false;
            IsCaptureEnabled = true;
            await PersistPreferencesAsync();
            return;
        }

        IsCaptureEnabled = !IsCaptureEnabled;
    }

    [RelayCommand]
    private void ExitApplication()
    {
        RequestExitApplication?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task CommitPrimaryHotkeyAsync(string? recordedGesture)
    {
        var raw = (recordedGesture ?? string.Empty).Trim();
        var prev = _historyService.CurrentSettings;

        if (string.IsNullOrEmpty(raw))
        {
            _hotkeyService.Unregister();
            PrimaryHotkeyGesture = string.Empty;
            PrimaryHotkeyHasConflict = false;
            PrimaryHotkeyIsActive = false;
            PrimaryHotkeyStatusText = "已禁用";
            PreferencesFeedback = "已禁用主呼出热键（仍可通过托盘呼出）";
            await _historyService.UpdateSettingsAsync(prev with { HotkeyModifiers = HotkeyModifiers.None, HotkeyKey = string.Empty });
            return;
        }

        if (!HotkeyParser.TryParseGesture(raw, out var mods, out var key))
        {
            PrimaryHotkeyHasConflict = true;
            PrimaryHotkeyIsActive = false;
            PrimaryHotkeyStatusText = "组合键无效";
            return;
        }

        var formatted = HotkeyParser.FormatGesture(mods, key);
        if (_hotkeyService is not NoOpGlobalHotkeyService)
        {
            var res = _hotkeyService.Register(mods, key);
            if (!res.Success)
            {
                if (prev.HotkeyModifiers != HotkeyModifiers.None && !string.IsNullOrWhiteSpace(prev.HotkeyKey))
                {
                    _hotkeyService.Register(prev.HotkeyModifiers, prev.HotkeyKey);
                }

                PrimaryHotkeyGesture = HotkeyParser.FormatGesture(prev.HotkeyModifiers, prev.HotkeyKey);
                PrimaryHotkeyHasConflict = true;
                PrimaryHotkeyIsActive = false;
                PrimaryHotkeyStatusText = "已被其他应用占用";
                PreferencesFeedback = res.ErrorMessage ?? $"快捷键 {formatted} 已被其他应用占用。";
                return;
            }
        }

        PrimaryHotkeyGesture = formatted;
        PrimaryHotkeyHasConflict = false;
        PrimaryHotkeyIsActive = true;
        PrimaryHotkeyStatusText = "已生效";
        PreferencesFeedback = $"主呼出热键已生效：{formatted}";
        await _historyService.UpdateSettingsAsync(prev with { HotkeyModifiers = mods, HotkeyKey = key });
    }

    [RelayCommand]
    private async Task CommitWorkbenchHotkeyAsync(string? recordedGesture)
    {
        var raw = (recordedGesture ?? string.Empty).Trim();
        var prev = _historyService.CurrentSettings;

        if (string.IsNullOrEmpty(raw))
        {
            _hotkeyService.UnregisterNamed(HotkeyActionIds.Workbench);
            WorkbenchHotkeyGesture = string.Empty;
            WorkbenchHotkeyHasConflict = false;
            WorkbenchHotkeyIsActive = false;
            WorkbenchHotkeyStatusText = "已禁用";
            PreferencesFeedback = "已禁用三栏工作台全局热键";
            await _historyService.UpdateSettingsAsync(prev with
            {
                WorkbenchHotkeyModifiers = HotkeyModifiers.None,
                WorkbenchHotkeyKey = string.Empty
            });
            return;
        }

        if (!HotkeyParser.TryParseGesture(raw, out var mods, out var key))
        {
            WorkbenchHotkeyHasConflict = true;
            WorkbenchHotkeyIsActive = false;
            WorkbenchHotkeyStatusText = "组合键无效";
            return;
        }

        var formatted = HotkeyParser.FormatGesture(mods, key);
        if (_hotkeyService is not NoOpGlobalHotkeyService)
        {
            var res = _hotkeyService.RegisterNamed(HotkeyActionIds.Workbench, mods, key);
            if (!res.Success)
            {
                if (prev.WorkbenchHotkeyModifiers != HotkeyModifiers.None && !string.IsNullOrWhiteSpace(prev.WorkbenchHotkeyKey))
                {
                    _hotkeyService.RegisterNamed(HotkeyActionIds.Workbench, prev.WorkbenchHotkeyModifiers, prev.WorkbenchHotkeyKey);
                }

                WorkbenchHotkeyGesture = HotkeyParser.FormatGesture(prev.WorkbenchHotkeyModifiers, prev.WorkbenchHotkeyKey);
                WorkbenchHotkeyHasConflict = true;
                WorkbenchHotkeyIsActive = false;
                WorkbenchHotkeyStatusText = "已被其他应用占用";
                PreferencesFeedback = res.ErrorMessage ?? $"工作台热键 {formatted} 已被占用。";
                return;
            }
        }

        WorkbenchHotkeyGesture = formatted;
        WorkbenchHotkeyHasConflict = false;
        WorkbenchHotkeyIsActive = true;
        WorkbenchHotkeyStatusText = "已生效";
        PreferencesFeedback = $"工作台热键已生效：{formatted}";
        await _historyService.UpdateSettingsAsync(prev with
        {
            WorkbenchHotkeyModifiers = mods,
            WorkbenchHotkeyKey = key
        });
    }

    [RelayCommand]
    private async Task CommitPlainTextHotkeyAsync(string? recordedGesture)
    {
        var raw = (recordedGesture ?? string.Empty).Trim();
        var prev = _historyService.CurrentSettings;

        if (string.IsNullOrEmpty(raw))
        {
            _hotkeyService.UnregisterNamed(HotkeyActionIds.PlainTextPaste);
            PlainTextHotkeyGesture = string.Empty;
            PlainTextHotkeyHasConflict = false;
            PlainTextHotkeyIsActive = false;
            PlainTextHotkeyStatusText = "已禁用";
            PreferencesFeedback = "已禁用全局纯文本粘贴热键";
            await _historyService.UpdateSettingsAsync(prev with
            {
                PlainTextPasteHotkeyModifiers = HotkeyModifiers.None,
                PlainTextPasteHotkeyKey = string.Empty
            });
            return;
        }

        if (!HotkeyParser.TryParseGesture(raw, out var mods, out var key))
        {
            PlainTextHotkeyHasConflict = true;
            PlainTextHotkeyIsActive = false;
            PlainTextHotkeyStatusText = "组合键无效";
            return;
        }

        var formatted = HotkeyParser.FormatGesture(mods, key);
        if (_hotkeyService is not NoOpGlobalHotkeyService)
        {
            var res = _hotkeyService.RegisterNamed(HotkeyActionIds.PlainTextPaste, mods, key);
            if (!res.Success)
            {
                if (prev.PlainTextPasteHotkeyModifiers != HotkeyModifiers.None && !string.IsNullOrWhiteSpace(prev.PlainTextPasteHotkeyKey))
                {
                    _hotkeyService.RegisterNamed(HotkeyActionIds.PlainTextPaste, prev.PlainTextPasteHotkeyModifiers, prev.PlainTextPasteHotkeyKey);
                }

                PlainTextHotkeyGesture = HotkeyParser.FormatGesture(prev.PlainTextPasteHotkeyModifiers, prev.PlainTextPasteHotkeyKey);
                PlainTextHotkeyHasConflict = true;
                PlainTextHotkeyIsActive = false;
                PlainTextHotkeyStatusText = "已被其他应用占用";
                PreferencesFeedback = res.ErrorMessage ?? $"纯文本粘贴热键 {formatted} 已被占用。";
                return;
            }
        }

        PlainTextHotkeyGesture = formatted;
        PlainTextHotkeyHasConflict = false;
        PlainTextHotkeyIsActive = true;
        PlainTextHotkeyStatusText = "已生效";
        PreferencesFeedback = $"全局纯文本粘贴热键已生效：{formatted}";
        await _historyService.UpdateSettingsAsync(prev with
        {
            PlainTextPasteHotkeyModifiers = mods,
            PlainTextPasteHotkeyKey = key
        });
    }

    public bool PauseCaptureHotkeyHasConflict { get; private set; }
    public int ActiveHotkeyConflictCount =>
        (PrimaryHotkeyHasConflict ? 1 : 0) +
        (WorkbenchHotkeyHasConflict ? 1 : 0) +
        (PlainTextHotkeyHasConflict ? 1 : 0) +
        (PauseCaptureHotkeyHasConflict ? 1 : 0);
    public bool HasAnyHotkeyConflict => ActiveHotkeyConflictCount > 0;
    public string TrayHotkeyConflictBadge => ActiveHotkeyConflictCount > 0
        ? $"{ActiveHotkeyConflictCount} 项热键冲突"
        : string.Empty;

    private void NotifyHotkeyConflictSummaryChanged()
    {
        OnPropertyChanged(nameof(ActiveHotkeyConflictCount));
        OnPropertyChanged(nameof(HasAnyHotkeyConflict));
        OnPropertyChanged(nameof(TrayHotkeyConflictBadge));
    }

    public void ReportHotkeyRegistrationStatus(string actionId, HotkeyRegistrationResult result)
    {
        var isConflict = !result.Success && _hotkeyService is not NoOpGlobalHotkeyService;
        var status = result.Success
            ? "已生效"
            : (isConflict ? "已被其他应用占用" : "当前平台不可用");

        switch (actionId)
        {
            case HotkeyActionIds.QuickPaste:
                PrimaryHotkeyHasConflict = isConflict;
                PrimaryHotkeyIsActive = result.Success;
                PrimaryHotkeyStatusText = status;
                break;
            case HotkeyActionIds.Workbench:
                WorkbenchHotkeyHasConflict = isConflict;
                WorkbenchHotkeyIsActive = result.Success;
                WorkbenchHotkeyStatusText = status;
                break;
            case HotkeyActionIds.PlainTextPaste:
                PlainTextHotkeyHasConflict = isConflict;
                PlainTextHotkeyIsActive = result.Success;
                PlainTextHotkeyStatusText = status;
                break;
            case HotkeyActionIds.PauseCapture:
                PauseCaptureHotkeyHasConflict = isConflict;
                break;
        }

        NotifyHotkeyConflictSummaryChanged();
    }

    public void ReportHotkeyDisabled(string actionId)
    {
        switch (actionId)
        {
            case HotkeyActionIds.QuickPaste:
                PrimaryHotkeyHasConflict = false;
                PrimaryHotkeyIsActive = false;
                PrimaryHotkeyStatusText = "已禁用";
                break;
            case HotkeyActionIds.Workbench:
                WorkbenchHotkeyHasConflict = false;
                WorkbenchHotkeyIsActive = false;
                WorkbenchHotkeyStatusText = "已禁用";
                break;
            case HotkeyActionIds.PlainTextPaste:
                PlainTextHotkeyHasConflict = false;
                PlainTextHotkeyIsActive = false;
                PlainTextHotkeyStatusText = "已禁用";
                break;
            case HotkeyActionIds.PauseCapture:
                PauseCaptureHotkeyHasConflict = false;
                break;
        }

        NotifyHotkeyConflictSummaryChanged();
    }

    [RelayCommand]
    private async Task ResetWindowBoundsAsync()
    {
        var current = _historyService.CurrentSettings;
        await _historyService.UpdateSettingsAsync(current with
        {
            SavedQuickPasteX = null,
            SavedQuickPasteY = null,
            SavedQuickPasteWidth = null,
            SavedQuickPasteHeight = null,
            SavedWorkbenchX = null,
            SavedWorkbenchY = null,
            SavedWorkbenchWidth = null,
            SavedWorkbenchHeight = null
        });
        PreferencesFeedback = "已重置悬浮窗与工作台的默认尺寸与屏幕位置";
        ShowTransientStatus("已重置窗口默认尺寸与位置");
    }

    private async Task ApplyHotkeyAndPersistAsync()
    {
        var modifiers = BuildSelectedModifiers();
        if (modifiers == HotkeyModifiers.None)
        {
            PreferencesFeedback = "全局热键至少需要一个修饰键（Alt / Ctrl / Shift / Win）。";
            return;
        }

        await CommitPrimaryHotkeyAsync(HotkeyParser.FormatGesture(modifiers, HotkeySelectedKey));
    }

    private async Task PersistPreferencesAsync()
    {
        var current = _historyService.CurrentSettings;
        var updated = current with
        {
            MaxHistoryItems = Math.Clamp(MaxHistoryItems, 20, 100000),
            MaxClipSizeMB = Math.Clamp(MaxClipSizeMB, AppSettings.MinMaxClipSizeMB, AppSettings.MaxAllowedClipSizeMB),
            AutoExpireDays = Math.Clamp(AutoExpireDays, 0, 3650),
            EnableCopyBufferHotkeys = EnableCopyBufferHotkeys,
            AutoPasteOnSelect = AutoPasteOnSelect,
            PasteAsPlainTextByDefault = PasteAsPlainTextByDefault,
            PasteDelayMs = Math.Clamp(PasteDelayMs, 0, 1000),
            LaunchAtStartup = LaunchAtStartup,
            ThemeMode = (AppThemeMode)Math.Clamp(SelectedThemeIndex, 0, 2),
            BlurIntensity = SelectedBlurIntensity,
            WindowOpacityPercent = Math.Clamp(WindowOpacityPercent, 60, 100),
            WindowPositionMode = (WindowPositionMode)Math.Clamp(SelectedWindowPositionModeIndex, 0, 3),
            CaptureEnabled = IsCaptureEnabled,
            IgnoredApps = IgnoredApps.ToArray(),
            CustomPasteRules = CustomPasteRules.Select(r => r.Model).ToArray()
        };

        await _historyService.UpdateSettingsAsync(updated);
    }

    private HotkeyModifiers BuildSelectedModifiers()
    {
        var modifiers = HotkeyModifiers.None;
        if (HotkeyUseAlt) modifiers |= HotkeyModifiers.Alt;
        if (HotkeyUseCtrl) modifiers |= HotkeyModifiers.Control;
        if (HotkeyUseShift) modifiers |= HotkeyModifiers.Shift;
        if (HotkeyUseWin) modifiers |= HotkeyModifiers.Win;
        return modifiers;
    }

    public AppSettings CurrentSettingsSnapshot => _historyService.CurrentSettings;

    private void SyncFromSettings(AppSettings s)
    {
        _isLoadingSettings = true;
        try
        {
            OnPropertyChanged(nameof(IsHoverBubblePreviewEnabled));
            OnPropertyChanged(nameof(LanListenPortBadge));
            IsCaptureEnabled = s.CaptureEnabled;
            IsTemporarilyPaused = _historyService.CapturePausedUntilUtc.HasValue;
            HotkeyHint = string.IsNullOrWhiteSpace(s.FormatHotkeyDisplay()) ? "未绑定" : s.FormatHotkeyDisplay();
            PrimaryHotkeyGesture = HotkeyParser.FormatGesture(s.HotkeyModifiers, s.HotkeyKey);
            WorkbenchHotkeyGesture = HotkeyParser.FormatGesture(s.WorkbenchHotkeyModifiers, s.WorkbenchHotkeyKey);
            PlainTextHotkeyGesture = HotkeyParser.FormatGesture(s.PlainTextPasteHotkeyModifiers, s.PlainTextPasteHotkeyKey);
            if (string.IsNullOrEmpty(PrimaryHotkeyGesture))
            {
                PrimaryHotkeyIsActive = false;
                PrimaryHotkeyHasConflict = false;
                PrimaryHotkeyStatusText = "已禁用";
            }

            if (string.IsNullOrEmpty(WorkbenchHotkeyGesture))
            {
                WorkbenchHotkeyIsActive = false;
                WorkbenchHotkeyHasConflict = false;
                WorkbenchHotkeyStatusText = "已禁用";
            }

            if (string.IsNullOrEmpty(PlainTextHotkeyGesture))
            {
                PlainTextHotkeyIsActive = false;
                PlainTextHotkeyHasConflict = false;
                PlainTextHotkeyStatusText = "已禁用";
            }

            LaunchAtStartup = s.LaunchAtStartup;
            MaxHistoryItems = s.MaxHistoryItems;
            MaxClipSizeMB = Math.Clamp(s.MaxClipSizeMB, AppSettings.MinMaxClipSizeMB, AppSettings.MaxAllowedClipSizeMB);
            AutoExpireDays = Math.Clamp(s.AutoExpireDays, 0, 3650);
            EnableCopyBufferHotkeys = s.EnableCopyBufferHotkeys;
            AutoPasteOnSelect = s.AutoPasteOnSelect;
            PasteAsPlainTextByDefault = s.PasteAsPlainTextByDefault;
            PasteDelayMs = Math.Clamp(s.PasteDelayMs, 20, 500);
            SelectedWindowPositionModeIndex = Math.Clamp((int)s.WindowPositionMode, 0, 3);
            HotkeyUseAlt = s.HotkeyModifiers.HasFlag(HotkeyModifiers.Alt);
            HotkeyUseCtrl = s.HotkeyModifiers.HasFlag(HotkeyModifiers.Control);
            HotkeyUseShift = s.HotkeyModifiers.HasFlag(HotkeyModifiers.Shift);
            HotkeyUseWin = s.HotkeyModifiers.HasFlag(HotkeyModifiers.Win);
            HotkeySelectedKey = AvailableHotkeyKeys.FirstOrDefault(k => string.Equals(k, s.HotkeyKey, StringComparison.OrdinalIgnoreCase)) ?? "V";
            SelectedThemeIndex = (int)s.ThemeMode;
            SelectedBlurIntensity = BlurOptions.Contains(s.BlurIntensity) ? s.BlurIntensity : BlurOptions[0];
            WindowOpacityPercent = Math.Clamp(s.WindowOpacityPercent, 65, 100);

            IgnoredApps.Clear();
            foreach (var app in s.IgnoredApps)
            {
                IgnoredApps.Add(app);
            }

            CustomPasteRules.Clear();
            foreach (var rule in s.CustomPasteRules)
            {
                CustomPasteRules.Add(new AppPasteRuleViewModel(rule));
            }
        }
        finally
        {
            _isLoadingSettings = false;
        }

        OnPropertyChanged(nameof(HotkeyDisplayPill));
        OnPropertyChanged(nameof(QuickPasteTitleHotkey));
        OnPropertyChanged(nameof(TrayQuickPasteHotkeyDisplay));
        OnPropertyChanged(nameof(WorkbenchHotkeyDisplay));
        OnPropertyChanged(nameof(PlainTextHotkeyDisplay));
        OnPropertyChanged(nameof(MaxHistoryItemsBadge));
        OnPropertyChanged(nameof(RecordCapacitySummary));
        OnPropertyChanged(nameof(WindowGlassOpacity));
        OnPropertyChanged(nameof(WindowOpacityLabel));
        OnPropertyChanged(nameof(IsActivelyListening));
        OnPropertyChanged(nameof(TrayStatusHeaderTitle));
        OnPropertyChanged(nameof(TrayPauseButtonLabel));
        OnPropertyChanged(nameof(MonitoringToggleLabel));
        OnPropertyChanged(nameof(QuickPasteFooterStatus));
        OnPropertyChanged(nameof(IsLanSyncActive));
        OnPropertyChanged(nameof(LanListenPortBadge));
        OnPropertyChanged(nameof(LanSidebarBadgeText));
    }

    private void ScheduleSearchRefresh()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        var token = _searchCts.Token;

        if (_searchDebounceMs <= 0)
        {
            _ = RefreshAsync(token);
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(_searchDebounceMs, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested)
                {
                    await RefreshAsync(token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, token);
    }

    private void ShowUndoBanner(IReadOnlyList<DeletedEntrySnapshot> snapshots, string message)
    {
        Guid token;
        lock (_timerLock)
        {
            if (_disposed) return;
            _undoBannerTimer?.Dispose();
            _pendingUndoSnapshots = snapshots;
            token = Guid.NewGuid();
            _undoBannerToken = token;
            _undoBannerTimer = _timeProvider.CreateTimer(
                OnUndoBannerExpired,
                token,
                TimeSpan.FromSeconds(5),
                Timeout.InfiniteTimeSpan);
        }

        _statusCts?.Cancel();
        _uiPost(() =>
        {
            if (_disposed) return;
            HasStatusMessage = false;
            StatusMessage = string.Empty;
            UndoBannerMessage = message;
            HasUndoableDeletion = true;
        });
    }

    private void OnUndoBannerExpired(object? state)
    {
        if (state is not Guid token) return;
        lock (_timerLock)
        {
            if (_disposed || _undoBannerToken != token) return;
            _pendingUndoSnapshots = null;
            _undoBannerToken = Guid.Empty;
            _undoBannerTimer?.Dispose();
            _undoBannerTimer = null;
        }

        _uiPost(() =>
        {
            if (_disposed) return;
            HasUndoableDeletion = false;
            UndoBannerMessage = string.Empty;
        });
    }

    private void OnClearConfirmExpired(object? state)
    {
        if (state is not Guid token) return;
        lock (_timerLock)
        {
            if (_disposed || _clearConfirmToken != token) return;
            _clearConfirmToken = Guid.Empty;
            _clearConfirmTimer?.Dispose();
            _clearConfirmTimer = null;
        }

        _uiPost(() =>
        {
            if (_disposed) return;
            IsConfirmingClearHistory = false;
            PendingClearCount = 0;
        });
    }

    private void ShowTransientStatus(string message)
    {
        _statusCts?.Cancel();
        _statusCts?.Dispose();
        _statusCts = new CancellationTokenSource();
        var token = _statusCts.Token;

        _uiPost(() =>
        {
            StatusMessage = message;
            HasStatusMessage = true;
        });

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(2000, token).ConfigureAwait(false);
                _uiPost(() =>
                {
                    if (!token.IsCancellationRequested)
                    {
                        HasStatusMessage = false;
                        StatusMessage = string.Empty;
                    }
                });
            }
            catch (OperationCanceledException)
            {
            }
        }, token);
    }

    private void OnHistoryChanged(object? sender, EventArgs e) => _ = RefreshAsync();
    private void OnSettingsChanged(object? sender, AppSettings settings) => _uiPost(() => SyncFromSettings(settings));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _historyService.HistoryChanged -= OnHistoryChanged;
        _historyService.SettingsChanged -= OnSettingsChanged;
        DetachFluentServices();
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _statusCts?.Cancel();
        _statusCts?.Dispose();
        _richSourceCts?.Cancel();
        _richSourceCts?.Dispose();
        lock (_timerLock)
        {
            _undoBannerTimer?.Dispose();
            _undoBannerTimer = null;
            _pendingUndoSnapshots = null;
            _clearConfirmTimer?.Dispose();
            _clearConfirmTimer = null;
        }
        foreach (var e in Entries) e.Dispose();
        foreach (var e in RecentTop4Entries) e.Dispose();
        _eyedropperBitmap?.Dispose();
        _eyedropperBitmap = null;
        Entries.Clear();
        RecentTop4Entries.Clear();
    }
}
