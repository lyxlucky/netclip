using System.Collections.ObjectModel;
using System.Text.Encodings.Web;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;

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
    public PasteActionRequestedEventArgs(bool autoPaste) => AutoPaste = autoPaste;
}

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    public const int DefaultPageSize = 100;

    private readonly IClipboardHistoryService _historyService;
    private readonly IImageStorageService _imageStorage;
    private readonly IGlobalHotkeyService _hotkeyService;
    private readonly IStartupRegistrationService _startupService;
    private readonly Action<Action> _uiPost;
    private readonly TimeProvider _timeProvider;
    private readonly int _searchDebounceMs;
    private readonly int _pageSize;

    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _statusCts;
    private bool _disposed;
    private bool _isLoadingSettings;
    private bool _isLoadingPage;

    public ObservableCollection<ClipboardEntryViewModel> Entries { get; } = new();
    public ObservableCollection<ClipboardEntryViewModel> RecentTop4Entries { get; } = new();
    public ObservableCollection<ClipGroupViewModel> Groups { get; } = new();
    public ObservableCollection<AutoRuleViewModel> AutoRules { get; } = new();
    public ObservableCollection<string> IgnoredApps { get; } = new();
    public ObservableCollection<AppPasteRuleViewModel> CustomPasteRules { get; } = new();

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
    [ObservableProperty] private string _activeNavKey = "all"; // all, pinned, code, cli, image, text, group:{id}
    [ObservableProperty] private string _quickChipFilter = "all"; // all, pinned, code, cli, image
    [ObservableProperty] private ClipboardEntryViewModel? _selectedEntry;
    [ObservableProperty] private bool _hasMoreEntries;
    [ObservableProperty] private bool _isLoadingMore;
    [ObservableProperty] private bool _isAlwaysOpenLocked;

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

    // Detail & Edit (_1) state
    [ObservableProperty] private string _editBufferText = string.Empty;
    [ObservableProperty] private ClipGroupViewModel? _selectedAssignGroup;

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
    [ObservableProperty] private bool _launchAtStartup;
    [ObservableProperty] private int _maxHistoryItems = 2000;
    [ObservableProperty] private int _maxClipSizeMB = AppSettings.DefaultMaxClipSizeMB;
    [ObservableProperty] private bool _autoPasteOnSelect = true;
    [ObservableProperty] private bool _pasteAsPlainTextByDefault;
    [ObservableProperty] private int _pasteDelayMs = AppSettings.DefaultPasteDelayMs;
    [ObservableProperty] private int _selectedWindowPositionModeIndex;
    [ObservableProperty] private bool _hotkeyUseAlt = true;
    [ObservableProperty] private bool _hotkeyUseCtrl;
    [ObservableProperty] private bool _hotkeyUseShift;
    [ObservableProperty] private bool _hotkeyUseWin;
    [ObservableProperty] private string _hotkeySelectedKey = "V";
    [ObservableProperty] private int _selectedThemeIndex;
    [ObservableProperty] private string _selectedBlurIntensity = "高 (24px)";
    [ObservableProperty] private int _windowOpacityPercent = 82;
    [ObservableProperty] private string _newIgnoredAppInput = string.Empty;
    [ObservableProperty] private bool _isAddingIgnoredApp;
    [ObservableProperty] private string _newPasteRuleAppInput = string.Empty;
    [ObservableProperty] private int _newPasteRuleShortcutIndex = 1;
    [ObservableProperty] private bool _isAddingPasteRule;
    [ObservableProperty] private string _preferencesFeedback = string.Empty;

    // Screen mode visibility helpers
    public bool IsQuickPasteMode => ScreenMode == AppScreenMode.QuickPaste;
    public bool IsWorkbenchMode => ScreenMode == AppScreenMode.Workbench;
    public bool IsDetailEditMode => ScreenMode == AppScreenMode.DetailEdit;
    public bool IsGroupsRulesMode => ScreenMode == AppScreenMode.GroupsRules;
    public bool IsPreferencesMode => ScreenMode == AppScreenMode.Preferences;
    public bool IsFullWindowMode => ScreenMode != AppScreenMode.QuickPaste;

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

    // Tray Popover computed properties (glassclip_3)
    public bool IsActivelyListening => IsCaptureEnabled && !IsTemporarilyPaused;
    public string TrayStatusTitle => IsActivelyListening
        ? "正在监听剪贴板"
        : (IsTemporarilyPaused ? "已暂停监听 (15 分钟)" : "已暂停剪贴板监听");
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

    public MainWindowViewModel(
        IClipboardHistoryService historyService,
        IImageStorageService imageStorage,
        IGlobalHotkeyService? hotkeyService = null,
        IStartupRegistrationService? startupService = null,
        string? dataDirectoryPath = null,
        Action<Action>? uiPost = null,
        TimeProvider? timeProvider = null,
        int searchDebounceMs = 100,
        int pageSize = DefaultPageSize)
    {
        _historyService = historyService;
        _imageStorage = imageStorage;
        _hotkeyService = hotkeyService ?? new Services.NoOpGlobalHotkeyService();
        _startupService = startupService ?? new Services.NoOpStartupRegistrationService();
        DataDirectoryPath = dataDirectoryPath ?? string.Empty;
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
        UpdateRegexValidation();
        ScheduleSearchRefresh();
    }

    partial void OnSearchMatchModeChanged(SearchMatchMode value)
    {
        OnPropertyChanged(nameof(IsWildcardSearch));
        OnPropertyChanged(nameof(IsRegexSearch));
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
    }

    private void UpdateRegexValidation()
    {
        if (SearchMatchMode == SearchMatchMode.Regex && !string.IsNullOrWhiteSpace(SearchText))
        {
            HasInvalidRegex = !SearchHighlightMatcher.TryValidateRegex(SearchText.Trim(), out _);
        }
        else
        {
            HasInvalidRegex = false;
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
        OnPropertyChanged(nameof(TrayStatusTitle));
        if (!_isLoadingSettings)
        {
            _ = PersistPreferencesAsync();
        }
    }

    partial void OnIsTemporarilyPausedChanged(bool value)
    {
        OnPropertyChanged(nameof(IsActivelyListening));
        OnPropertyChanged(nameof(TrayStatusTitle));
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

    public async Task RefreshAsync(CancellationToken ct = default, long? preferredSelectedId = null)
    {
        var query = BuildActiveQuery(offset: 0, limit: _pageSize + 1);
        var rawItems = await _historyService.QueryAsync(query, ct).ConfigureAwait(false);
        var hasMore = rawItems.Count > _pageSize;
        var items = hasMore ? rawItems.Take(_pageSize).ToArray() : rawItems;

        var top4 = await _historyService.QueryAsync(new ClipboardQuery { Limit = 4 }, ct).ConfigureAwait(false);
        var stats = await _historyService.GetStatsAsync(ct).ConfigureAwait(false);
        var groups = await _historyService.GetGroupsAsync(ct).ConfigureAwait(false);
        var rules = await _historyService.GetAutoRulesAsync(ct).ConfigureAwait(false);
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
            OnPropertyChanged(nameof(RecordCapacitySummary));
            OnPropertyChanged(nameof(TotalRecordsBadge));
            OnPropertyChanged(nameof(GroupsHeaderTitle));
            OnPropertyChanged(nameof(RulesHeaderTitle));
            OnPropertyChanged(nameof(TrayStatusSubtitle));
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
        var search = string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim();
        var pinnedOnly = false;
        long? groupId = null;
        IReadOnlyList<SemanticClipKind>? semanticKinds = null;
        ClipboardContentType? contentType = null;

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
                case "code":
                    semanticKinds = ScreenMode == AppScreenMode.QuickPaste
                        ? new[] { SemanticClipKind.Json, SemanticClipKind.Code, SemanticClipKind.Cli }
                        : new[] { SemanticClipKind.Json, SemanticClipKind.Code };
                    break;
                case "cli":
                    semanticKinds = new[] { SemanticClipKind.Cli };
                    break;
                case "image":
                    contentType = ClipboardContentType.Image;
                    break;
                case "text":
                    semanticKinds = new[] { SemanticClipKind.Text, SemanticClipKind.Link, SemanticClipKind.Files };
                    break;
            }
        }

        // Apply secondary chip filter inside a group or workbench if active
        if (groupId.HasValue && QuickChipFilter != "all")
        {
            switch (QuickChipFilter)
            {
                case "pinned": pinnedOnly = true; break;
                case "code": semanticKinds = new[] { SemanticClipKind.Json, SemanticClipKind.Code }; break;
                case "cli": semanticKinds = new[] { SemanticClipKind.Cli }; break;
                case "image": contentType = ClipboardContentType.Image; break;
            }
        }

        return new ClipboardQuery
        {
            SearchText = search,
            MatchMode = SearchMatchMode,
            ContentType = contentType,
            SemanticKinds = semanticKinds,
            GroupId = groupId,
            PinnedOnly = pinnedOnly,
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
        await _historyService.DeleteAsync(target.Id);
        if (ScreenMode == AppScreenMode.DetailEdit)
        {
            ScreenMode = AppScreenMode.Workbench;
        }

        ShowTransientStatus("已删除记录");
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

    [RelayCommand]
    private async Task ClearUnpinnedAsync()
    {
        var removed = await _historyService.ClearUnpinnedAsync();
        ShowTransientStatus(removed > 0 ? $"已清空 {removed} 条普通记录（已保护固定/分组/永不删除）" : "没有可清空的普通记录");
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

    private async Task ApplyHotkeyAndPersistAsync()
    {
        var modifiers = BuildSelectedModifiers();
        if (modifiers == HotkeyModifiers.None)
        {
            PreferencesFeedback = "全局热键至少需要一个修饰键（Alt / Ctrl / Shift / Win）。";
            return;
        }

        var prev = _historyService.CurrentSettings;
        var res = _hotkeyService.Register(modifiers, HotkeySelectedKey);
        if (!res.Success && OperatingSystem.IsWindows())
        {
            _hotkeyService.Register(prev.HotkeyModifiers, prev.HotkeyKey);
            PreferencesFeedback = res.ErrorMessage ?? "热键已被占用。";
            return;
        }

        PreferencesFeedback = $"已即时生效：{HotkeyDisplayPill}";
        await PersistPreferencesAsync();
    }

    private async Task PersistPreferencesAsync()
    {
        var modifiers = BuildSelectedModifiers();
        if (modifiers == HotkeyModifiers.None)
        {
            modifiers = _historyService.CurrentSettings.HotkeyModifiers;
        }

        var current = _historyService.CurrentSettings;
        var updated = current with
        {
            MaxHistoryItems = Math.Clamp(MaxHistoryItems, 20, 10000),
            MaxClipSizeMB = Math.Clamp(MaxClipSizeMB, AppSettings.MinMaxClipSizeMB, AppSettings.MaxAllowedClipSizeMB),
            HotkeyModifiers = modifiers,
            HotkeyKey = HotkeySelectedKey,
            AutoPasteOnSelect = AutoPasteOnSelect,
            PasteAsPlainTextByDefault = PasteAsPlainTextByDefault,
            PasteDelayMs = Math.Clamp(PasteDelayMs, 20, 500),
            LaunchAtStartup = LaunchAtStartup,
            ThemeMode = (AppThemeMode)Math.Clamp(SelectedThemeIndex, 0, 2),
            BlurIntensity = SelectedBlurIntensity,
            WindowOpacityPercent = Math.Clamp(WindowOpacityPercent, 65, 100),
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

    private void SyncFromSettings(AppSettings s)
    {
        _isLoadingSettings = true;
        try
        {
            IsCaptureEnabled = s.CaptureEnabled;
            IsTemporarilyPaused = _historyService.CapturePausedUntilUtc.HasValue;
            HotkeyHint = s.FormatHotkeyDisplay();
            LaunchAtStartup = s.LaunchAtStartup;
            MaxHistoryItems = s.MaxHistoryItems;
            MaxClipSizeMB = Math.Clamp(s.MaxClipSizeMB, AppSettings.MinMaxClipSizeMB, AppSettings.MaxAllowedClipSizeMB);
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
        OnPropertyChanged(nameof(MaxHistoryItemsBadge));
        OnPropertyChanged(nameof(RecordCapacitySummary));
        OnPropertyChanged(nameof(WindowGlassOpacity));
        OnPropertyChanged(nameof(WindowOpacityLabel));
        OnPropertyChanged(nameof(IsActivelyListening));
        OnPropertyChanged(nameof(TrayStatusTitle));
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
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _statusCts?.Cancel();
        _statusCts?.Dispose();
        foreach (var e in Entries) e.Dispose();
        foreach (var e in RecentTop4Entries) e.Dispose();
        Entries.Clear();
        RecentTop4Entries.Clear();
    }
}
