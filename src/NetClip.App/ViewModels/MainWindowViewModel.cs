using System.Collections.ObjectModel;
using System.Text.Encodings.Web;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Converters;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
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
    private string _currentAllSourceAppsLabel = Loc.T(LKeys.MainVm_AllSourceApps);

    public static string AllSourceAppsOption => Loc.T(LKeys.MainVm_AllSourceApps);

    public ObservableCollection<ClipboardEntryViewModel> Entries { get; } = new();
    public ObservableCollection<ClipboardEntryViewModel> SelectedEntries { get; } = new();
    public ObservableCollection<ClipboardEntryViewModel> RecentTop4Entries { get; } = new();
    public ObservableCollection<ClipGroupViewModel> Groups { get; } = new();
    public ObservableCollection<CopyBufferViewModel> CopyBuffers { get; } = new();
    public ObservableCollection<string> IgnoredApps { get; } = new();
    public ObservableCollection<string> SourceAppFilterOptions { get; } = new([Loc.T(LKeys.MainVm_AllSourceApps)]);

    public IReadOnlyList<string> TimeRangeFilterOptions =>
    [
        Loc.T(LKeys.MainVm_TimeAll),
        Loc.T(LKeys.MainVm_TimeToday),
        Loc.T(LKeys.MainVm_Time7Days),
        Loc.T(LKeys.MainVm_Time30Days)
    ];

    public IReadOnlyList<string> AvailableHotkeyKeys { get; } = new[]
    {
        "V", "C", "B", "H", "K", "M", "Q", "W", "Space", "Insert", "F1", "F2", "F3", "F4", "F6", "F8", "F9", "F10"
    };

    public IReadOnlyList<string> ThemeOptions =>
    [
        Loc.T(LKeys.MainVm_ThemeLightGlass),
        Loc.T(LKeys.MainVm_ThemeDarkGlass),
        Loc.T(LKeys.MainVm_ThemeSystem)
    ];

    public IReadOnlyList<string> BlurOptions =>
    [
        Loc.T(LKeys.MainVm_BlurHigh),
        Loc.T(LKeys.MainVm_BlurMedium),
        Loc.T(LKeys.MainVm_BlurLow)
    ];

    public IReadOnlyList<string> WindowPositionModeOptions =>
    [
        Loc.T(LKeys.MainVm_PosCenter),
        Loc.T(LKeys.MainVm_PosCaret),
        Loc.T(LKeys.MainVm_PosCursor),
        Loc.T(LKeys.MainVm_PosRemember)
    ];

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
    [ObservableProperty] private string _selectedSourceAppFilter = Loc.T(LKeys.MainVm_AllSourceApps);
    [ObservableProperty] private int _selectedTimeRangeIndex;
    [ObservableProperty] private bool _filterRichFormatOnly;
    [ObservableProperty] private bool _filterHasHotkeyOnly;
    [ObservableProperty] private bool _isRichSourcePreviewMode;
    [ObservableProperty] private string _richSourceTabLabel = Loc.T(LKeys.MainVm_HtmlSourceTab);
    [ObservableProperty] private string _selectedEntryRichSourceText = string.Empty;
    [ObservableProperty] private bool _isLoadingRichSource;

    // Counts & Status
    [ObservableProperty] private int _allCount;
    [ObservableProperty] private int _pinnedCount;
    [ObservableProperty] private int _codeJsonCount;
    [ObservableProperty] private int _cliCount;
    [ObservableProperty] private int _imageCount;
    [ObservableProperty] private int _textLinkCount;
    [ObservableProperty] private int _linkCount;
    [ObservableProperty] private int _latexCount;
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

    // Groups creator state
    [ObservableProperty] private bool _isGroupCreatorOpen;
    [ObservableProperty] private string _newGroupName = string.Empty;
    [ObservableProperty] private string _newGroupDescription = string.Empty;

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
    [ObservableProperty] private string _primaryHotkeyStatusText = Loc.T(LKeys.MainVm_HotkeyActive);
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveHotkeyConflictCount))]
    [NotifyPropertyChangedFor(nameof(HasAnyHotkeyConflict))]
    [NotifyPropertyChangedFor(nameof(TrayHotkeyConflictBadge))]
    private bool _primaryHotkeyHasConflict;
    [ObservableProperty] private bool _primaryHotkeyIsActive = true;
    [ObservableProperty] private string _workbenchHotkeyGesture = "Ctrl+Alt+V";
    [ObservableProperty] private string _workbenchHotkeyStatusText = Loc.T(LKeys.MainVm_HotkeyActive);
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveHotkeyConflictCount))]
    [NotifyPropertyChangedFor(nameof(HasAnyHotkeyConflict))]
    [NotifyPropertyChangedFor(nameof(TrayHotkeyConflictBadge))]
    private bool _workbenchHotkeyHasConflict;
    [ObservableProperty] private bool _workbenchHotkeyIsActive = true;
    [ObservableProperty] private string _plainTextHotkeyGesture = "Alt+Shift+V";
    [ObservableProperty] private string _plainTextHotkeyStatusText = Loc.T(LKeys.MainVm_HotkeyActive);
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveHotkeyConflictCount))]
    [NotifyPropertyChangedFor(nameof(HasAnyHotkeyConflict))]
    [NotifyPropertyChangedFor(nameof(TrayHotkeyConflictBadge))]
    private bool _plainTextHotkeyHasConflict;
    [ObservableProperty] private bool _plainTextHotkeyIsActive = true;
    [ObservableProperty] private bool _enableCopyBufferHotkeys = true;
    [ObservableProperty] private int _selectedThemeIndex;
    [ObservableProperty] private string _selectedBlurIntensity = Loc.T(LKeys.MainVm_BlurHigh);
    [ObservableProperty] private int _windowOpacityPercent = 82;
    [ObservableProperty] private string _newIgnoredAppInput = string.Empty;
    [ObservableProperty] private bool _isAddingIgnoredApp;
    [ObservableProperty] private string _customDatabasePathInput = string.Empty;
    [ObservableProperty] private string _databaseSizeLabel = Loc.T(LKeys.MainVm_Calculating);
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
        ? Loc.F(LKeys.MainVm_DefaultDbPath, DatabasePathDisplay)
        : Loc.F(LKeys.MainVm_ExpandedDbPath, StoragePathResolver.ExpandPath(CustomDatabasePathInput));

    public string PrivacyFormatsStatusText => OperatingSystem.IsWindows()
        ? Loc.T(LKeys.MainVm_PrivacyWin32)
        : Loc.T(LKeys.MainVm_PrivacyCrossPlatform);

    public string LoadMoreButtonText => IsLoadingMore
        ? Loc.T(LKeys.MainVm_LoadingMore)
        : Loc.F(LKeys.MainVm_LoadMoreCount, Entries.Count, AllCount);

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
    public bool IsNavLink => ActiveNavKey == "link";
    public bool IsNavLatex => ActiveNavKey == "latex";

    // Filter chip active states
    public bool IsChipAll => QuickChipFilter == "all";
    public bool IsChipPinned => QuickChipFilter == "pinned";
    public bool IsChipCode => QuickChipFilter == "code";
    public bool IsChipCli => QuickChipFilter == "cli";
    public bool IsChipImage => QuickChipFilter == "image";
    public bool IsChipLink => QuickChipFilter == "link";
    public bool IsChipLatex => QuickChipFilter == "latex";

    public int SelectedCount => SelectedEntries.Count;
    public bool HasMultipleSelected => SelectedEntries.Count > 1;
    public string MultiSelectionSummary => Loc.F(LKeys.MainVm_MultiSelectSummary, SelectedEntries.Count);
    public bool ShowStatusToast => HasStatusMessage && !HasUndoableDeletion;
    public string ClearHistoryConfirmText => Loc.F(LKeys.TrayPopover_ClearConfirm, PendingClearCount);
    public bool IsPortableMode => _storagePaths?.IsPortableMode ?? false;
    public string StorageModeBadge => IsPortableMode
        ? Loc.T(LKeys.MainVm_StoragePortable)
        : (!string.IsNullOrWhiteSpace(_storagePaths?.ConfiguredCustomDatabasePath)
            ? Loc.T(LKeys.MainVm_StorageCustom)
            : Loc.T(LKeys.MainVm_StorageStandard));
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
        ? Loc.T(LKeys.MainVm_AlwaysOpenLockedTip)
        : Loc.T(LKeys.MainVm_AlwaysOpenUnlockedTip);
    public bool IsEmpty => Entries.Count == 0;
    public bool HasTargetApp => !string.IsNullOrWhiteSpace(TargetAppName);
    public string TargetAppDisplay => HasTargetApp
        ? Loc.F(LKeys.MainVm_TargetAppPrefix, TargetAppName)
        : Loc.T(LKeys.MainVm_RealtimeListening);
    public string VisibleCountSummary => HasMoreEntries
        ? Loc.F(LKeys.MainVm_VisibleCountMore, Entries.Count, AllCount)
        : Loc.F(LKeys.MainVm_VisibleCountAll, Entries.Count, AllCount);
    public string RecordCapacitySummary => $"{AllCount}/{MaxHistoryItems}";
    public string TotalRecordsBadge => Loc.F(LKeys.GroupRule_EntryCount, AllCount);
    public string GroupsHeaderTitle => Loc.F(LKeys.MainVm_GroupsHeader, Groups.Count);

    // Tray Popover computed properties
    public bool IsActivelyListening => IsCaptureEnabled && !IsTemporarilyPaused;
    public string TrayStatusSubtitle => Loc.F(LKeys.MainVm_TraySqliteSub, AllCount);

    // Editor computed properties (_1)
    public bool IsSelectedEntryText => SelectedEntry?.IsText ?? true;
    public bool IsSelectedEntryImage => SelectedEntry?.IsImage ?? false;
    public bool IsSelectedEntryFiles => SelectedEntry?.IsFiles ?? false;
    public bool IsSelectedEntryMedia => SelectedEntry is not null && !SelectedEntry.IsText;
    public string DetailFooterHint => SelectedEntry?.ContentType switch
    {
        ClipboardContentType.Image => Loc.T(LKeys.MainVm_DetailHintImage),
        ClipboardContentType.Files => Loc.T(LKeys.MainVm_DetailHintFiles),
        _ => Loc.T(LKeys.MainVm_DetailHintText)
    };
    public bool IsEditValidJson => SemanticClassifier.IsValidJson(EditBufferText);
    public string EditSyntaxStatus => IsEditValidJson
        ? Loc.T(LKeys.MainVm_EditValidJson)
        : Loc.T(LKeys.MainVm_EditPlainOrNonJson);
    public string EditLineCharStats
    {
        get
        {
            var lines = string.IsNullOrEmpty(EditBufferText) ? 0 : EditBufferText.Split('\n').Length;
            return Loc.F(LKeys.MainVm_EditLineCharStats, lines, EditBufferText.Length);
        }
    }

    // Glass appearance computed properties (_3)
    public double WindowGlassOpacity => Math.Clamp(WindowOpacityPercent / 100.0, 0.65, 1.0);
    public string WindowOpacityLabel => $"{WindowOpacityPercent}%";
    public string MaxHistoryItemsBadge => Loc.F(LKeys.MainVm_MaxHistoryBadge, MaxHistoryItems);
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
            return parts.Count > 0 ? string.Join(" + ", parts) : Loc.T(LKeys.MainVm_NotSet);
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
        Loc.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, AppLanguage e)
    {
        if (_disposed) return;
        _uiPost(() =>
        {
            if (_disposed) return;

            var newAllSources = AllSourceAppsOption;
            var oldAllSources = _currentAllSourceAppsLabel;
            _currentAllSourceAppsLabel = newAllSources;
            _isUpdatingFilterOptions = true;
            try
            {
                if (SourceAppFilterOptions.Count > 0 && string.Equals(SourceAppFilterOptions[0], oldAllSources, StringComparison.Ordinal))
                {
                    SourceAppFilterOptions[0] = newAllSources;
                }

                if (string.Equals(SelectedSourceAppFilter, oldAllSources, StringComparison.Ordinal))
                {
                    SelectedSourceAppFilter = newAllSources;
                }
            }
            finally
            {
                _isUpdatingFilterOptions = false;
            }

            foreach (var entry in Entries) entry.RefreshLocalization();
            foreach (var entry in RecentTop4Entries) entry.RefreshLocalization();
            foreach (var group in Groups) group.RefreshLocalization();
            foreach (var buffer in CopyBuffers) buffer.RefreshLocalization();
            foreach (var embedded in InspectorEmbeddedUrls) embedded.RefreshLocalization();
            _inspectorUrlPreview?.RefreshLocalization();

            if (LanPeers.Count > 0)
            {
                var snapshot = LanPeers.ToArray();
                LanPeers.Clear();
                foreach (var p in snapshot) LanPeers.Add(p);
            }

            UpdateRegexValidation();
            if (SelectedEntry is null || !SelectedEntry.HasRichFormats)
            {
                RichSourceTabLabel = Loc.T(LKeys.MainVm_HtmlSourceTab);
            }
            else
            {
                RichSourceTabLabel = SelectedEntry.Model.AvailableFormats.Any(f =>
                    string.Equals(f, ClipboardFormatNames.Html, StringComparison.OrdinalIgnoreCase))
                    ? Loc.T(LKeys.MainVm_HtmlSourceTab)
                    : Loc.T(LKeys.MainVm_RtfSourceTab);
            }

            var activeBlurTier = GlassAppearanceHelper.ResolveTier(SelectedBlurIntensity);
            OnPropertyChanged(nameof(TimeRangeFilterOptions));
            OnPropertyChanged(nameof(ThemeOptions));
            OnPropertyChanged(nameof(BlurOptions));
            var wasLoading = _isLoadingSettings;
            _isLoadingSettings = true;
            try
            {
                SelectedBlurIntensity = BlurOptions[(int)activeBlurTier];
            }
            finally
            {
                _isLoadingSettings = wasLoading;
            }
            OnPropertyChanged(nameof(WindowPositionModeOptions));
            OnPropertyChanged(nameof(CustomDatabasePathPreview));
            OnPropertyChanged(nameof(PrivacyFormatsStatusText));
            OnPropertyChanged(nameof(LoadMoreButtonText));
            OnPropertyChanged(nameof(MultiSelectionSummary));
            OnPropertyChanged(nameof(ClearHistoryConfirmText));
            OnPropertyChanged(nameof(StorageModeBadge));
            OnPropertyChanged(nameof(AlwaysOpenLockTooltip));
            OnPropertyChanged(nameof(TargetAppDisplay));
            OnPropertyChanged(nameof(VisibleCountSummary));
            OnPropertyChanged(nameof(TotalRecordsBadge));
            OnPropertyChanged(nameof(GroupsHeaderTitle));
            OnPropertyChanged(nameof(TrayStatusSubtitle));
            OnPropertyChanged(nameof(DetailFooterHint));
            OnPropertyChanged(nameof(EditSyntaxStatus));
            OnPropertyChanged(nameof(EditLineCharStats));
            OnPropertyChanged(nameof(MaxHistoryItemsBadge));
            OnPropertyChanged(nameof(HotkeyDisplayPill));
            OnPropertyChanged(nameof(TrayHotkeyConflictBadge));

            RefreshFluentLocalization();
            RefreshLatexLocalization();
            NotifyOcrPropertiesChanged();
            NotifyUrlPreviewComputedProperties();
            UpdateObservedSelectedEntry(SelectedEntry);
        });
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
            RegexErrorMessage = valid
                ? string.Empty
                : Loc.F(LKeys.MainVm_RegexSyntaxError, error ?? Loc.T(LKeys.MainVm_RegexSyntaxFallback));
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
            RichSourceTabLabel = Loc.T(LKeys.MainVm_HtmlSourceTab);
        }
        else
        {
            RichSourceTabLabel = value.Model.AvailableFormats.Any(f =>
                string.Equals(f, ClipboardFormatNames.Html, StringComparison.OrdinalIgnoreCase))
                ? Loc.T(LKeys.MainVm_HtmlSourceTab)
                : Loc.T(LKeys.MainVm_RtfSourceTab);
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
        IReadOnlyList<CopyBufferItem> buffers = Array.Empty<CopyBufferItem>();
        IReadOnlyList<string> topSourceApps = Array.Empty<string>();
        long dbSize = 0;

        if (!IsFluentWindowMode)
        {
            top4 = await _historyService.QueryAsync(new ClipboardQuery { Limit = 4 }, ct).ConfigureAwait(false);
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

            var quickRange = CurrentSettingsSnapshot.InWindowQuickPasteRange;
            var singleDigit = CurrentSettingsSnapshot.SingleDigitQuickPaste;
            var summaryMaxLines = EffectiveQuickPasteSummaryMaxLines;

            foreach (var old in Entries) old.Dispose();
            Entries.Clear();
            for (var i = 0; i < items.Count; i++)
            {
                var entry = items[i];
                var imgPath = !string.IsNullOrWhiteSpace(entry.ImagePath)
                    ? _imageStorage.GetFullPath(entry.ImagePath)
                    : null;
                Entries.Add(new ClipboardEntryViewModel(entry, imgPath, i + 1, now, quickRange, singleDigit, summaryMaxLines));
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
                RecentTop4Entries.Add(new ClipboardEntryViewModel(entry, imgPath, i + 1, now, quickRange, singleDigit, summaryMaxLines));
            }

            Groups.Clear();
            foreach (var g in groups)
            {
                var selected = ActiveNavKey == $"group:{g.Id}";
                Groups.Add(new ClipGroupViewModel(g, selected));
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
            LinkCount = stats.LinkCount;
            LatexCount = stats.LatexCount;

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
                    Entries.Add(new ClipboardEntryViewModel(
                        entry,
                        imgPath,
                        Entries.Count + 1,
                        now,
                        CurrentSettingsSnapshot.InWindowQuickPasteRange,
                        CurrentSettingsSnapshot.SingleDigitQuickPaste,
                        EffectiveQuickPasteSummaryMaxLines));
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
                case "link":
                    semanticKinds = new[] { SemanticClipKind.Link };
                    break;
                case "latex":
                    semanticKinds = new[] { SemanticClipKind.Latex };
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
                case "link": semanticKinds = new[] { SemanticClipKind.Link }; break;
                case "latex": semanticKinds = new[] { SemanticClipKind.Latex }; break;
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
        EditHotkeyStatusText = EditHotkeyIsActive
            ? Loc.T(LKeys.MainVm_HotkeyActive)
            : Loc.T(LKeys.Common_Unbound);
        ScreenMode = AppScreenMode.DetailEdit;
    }

    [RelayCommand]
    private void OpenGroupsRules()
    {
        IsGroupCreatorOpen = false;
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
        _fileInspectCts?.Cancel();
        _fileInspectCts?.Dispose();
        _fileInspectCts = null;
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
                SelectedEntryRichSourceText = string.IsNullOrEmpty(source)
                    ? Loc.T(LKeys.MainVm_NoRichSource)
                    : source;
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
            ShowTransientStatus(Loc.T(LKeys.MainVm_CannotReadImage));
            return false;
        }

        var dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        await File.WriteAllBytesAsync(destinationPath, bytes);
        ShowTransientStatus(Loc.F(LKeys.MainVm_SavedPngAs, Path.GetFileName(destinationPath)));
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
            ShowTransientStatus(err ?? Loc.T(LKeys.MainVm_CannotRevealImage));
        }
    }

    [RelayCommand]
    private void RevealFilePathInExplorer(string? path)
    {
        if (!ShellFileHelper.RevealInExplorer(path, out var err))
        {
            ShowTransientStatus(err ?? Loc.T(LKeys.MainVm_CannotRevealFile));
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
        ShowTransientStatus(IsWildcardSearch
            ? Loc.T(LKeys.MainVm_WildcardEnabled)
            : Loc.T(LKeys.MainVm_StandardSearch));
    }

    [RelayCommand]
    private void ToggleRegexSearch()
    {
        SearchMatchMode = SearchMatchMode == SearchMatchMode.Regex
            ? SearchMatchMode.Contains
            : SearchMatchMode.Regex;
        ShowTransientStatus(IsRegexSearch
            ? Loc.T(LKeys.MainVm_RegexEnabled)
            : Loc.T(LKeys.MainVm_StandardSearch));
    }

    [RelayCommand]
    private void ToggleAlwaysOpenLock()
    {
        IsAlwaysOpenLocked = !IsAlwaysOpenLocked;
        ShowTransientStatus(IsAlwaysOpenLocked
            ? Loc.T(LKeys.MainVm_PopupLocked)
            : Loc.T(LKeys.MainVm_PopupUnlocked));
    }

    private void NotifyNavProperties()
    {
        OnPropertyChanged(nameof(IsNavAll));
        OnPropertyChanged(nameof(IsNavPinned));
        OnPropertyChanged(nameof(IsNavCode));
        OnPropertyChanged(nameof(IsNavCli));
        OnPropertyChanged(nameof(IsNavImage));
        OnPropertyChanged(nameof(IsNavText));
        OnPropertyChanged(nameof(IsNavLink));
        OnPropertyChanged(nameof(IsNavLatex));
        OnPropertyChanged(nameof(IsChipAll));
        OnPropertyChanged(nameof(IsChipPinned));
        OnPropertyChanged(nameof(IsChipCode));
        OnPropertyChanged(nameof(IsChipCli));
        OnPropertyChanged(nameof(IsChipImage));
        OnPropertyChanged(nameof(IsChipLink));
        OnPropertyChanged(nameof(IsChipLatex));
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
                ShowTransientStatus(Loc.T(LKeys.MainVm_ClipboardWriteFailed));
                return;
            }

            var autoPaste = _historyService.CurrentSettings.AutoPasteOnSelect;
            ShowTransientStatus(autoPaste
                ? Loc.F(LKeys.MainVm_PastedTransform, SpecialPasteTransformer.GetDisplayName(transform))
                : Loc.F(LKeys.MainVm_CopiedTransform, SpecialPasteTransformer.GetDisplayName(transform)));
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
            ShowTransientStatus(Loc.T(LKeys.MainVm_ClipboardWriteFailed));
            return;
        }

        var shouldAutoPaste = _historyService.CurrentSettings.AutoPasteOnSelect;
        ShowTransientStatus(shouldAutoPaste
            ? Loc.F(LKeys.MainVm_SpecialPasted, SpecialPasteTransformer.GetDisplayName(transform))
            : Loc.F(LKeys.MainVm_SpecialCopied, SpecialPasteTransformer.GetDisplayName(transform)));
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
            ShowTransientStatus(Loc.T(LKeys.TrayPopover_CopyFailed));
            return;
        }

        var shouldAutoPaste = allowAutoPaste && _historyService.CurrentSettings.AutoPasteOnSelect;
        var effectivePlain = forcePlainText || _historyService.CurrentSettings.PasteAsPlainTextByDefault;
        ShowTransientStatus(shouldAutoPaste
            ? (effectivePlain ? Loc.T(LKeys.MainVm_PastedPlainToApp) : Loc.T(LKeys.MainVm_PastedToApp))
            : (effectivePlain ? Loc.T(LKeys.MainVm_CopiedPlainToClip) : Loc.T(LKeys.MainVm_CopiedToClip)));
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
            ShowTransientStatus(Loc.T(LKeys.MainVm_MergeWriteFailed));
            return;
        }

        var shouldAutoPaste = _historyService.CurrentSettings.AutoPasteOnSelect;
        ShowTransientStatus(shouldAutoPaste
            ? Loc.F(LKeys.MainVm_MergedPasted, parts.Length)
            : Loc.F(LKeys.MainVm_MergedCopied, parts.Length));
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
        ShowTransientStatus(Loc.F(LKeys.MainVm_BatchMovedToGroup, ids.Length, dest.Name));
    }

    [RelayCommand]
    private async Task BatchRemoveGroupAsync()
    {
        var ids = SelectedEntries.Count > 0
            ? SelectedEntries.Select(e => e.Id).ToArray()
            : (SelectedEntry is not null ? [SelectedEntry.Id] : Array.Empty<long>());
        if (ids.Length == 0) return;

        await _historyService.BatchAssignGroupAsync(ids, null);
        ShowTransientStatus(Loc.F(LKeys.MainVm_BatchRemovedGroup, ids.Length));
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
            ShowUndoBanner(snapshots, Loc.F(LKeys.MainVm_BatchDeleted, snapshots.Count));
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
            ? Loc.F(LKeys.MainVm_DraggedMultiToGroup, ids.Length, targetGroupName)
            : Loc.F(LKeys.MainVm_DraggedOneToGroup, targetGroupName));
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
            EditHotkeyStatusText = Loc.T(LKeys.Common_Unbound);
            await _historyService.SetEntryHotkeyAsync(target.Id, null);
            ShowTransientStatus(Loc.T(LKeys.MainVm_ClearedClipHotkey));
            return;
        }

        if (!HotkeyParser.TryParseGesture(raw, out var mods, out var key))
        {
            EditHotkeyHasConflict = true;
            EditHotkeyIsActive = false;
            EditHotkeyStatusText = Loc.T(LKeys.MainVm_HotkeyFormatInvalid);
            ShowTransientStatus(Loc.T(LKeys.MainVm_HotkeyFormatExample));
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
                EditHotkeyStatusText = Loc.T(LKeys.MainVm_HotkeyInUse);
                ShowTransientStatus(res.ErrorMessage ?? Loc.F(LKeys.MainVm_HotkeyOccupied, formatted));
                return;
            }
        }

        EditHotkeyGestureInput = formatted;
        EditHotkeyHasConflict = false;
        EditHotkeyIsActive = true;
        EditHotkeyStatusText = Loc.T(LKeys.MainVm_HotkeyActive);
        await _historyService.SetEntryHotkeyAsync(target.Id, formatted);
        ShowTransientStatus(Loc.F(LKeys.MainVm_BoundClipHotkey, formatted));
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
            ShowTransientStatus(Loc.F(LKeys.MainVm_StoredInBuffer, slot));
        }
    }

    [RelayCommand]
    private async Task PasteFromBufferAsync(CopyBufferViewModel? buffer)
    {
        if (buffer is null || buffer.IsEmpty)
        {
            ShowTransientStatus(Loc.T(LKeys.MainVm_BufferEmpty));
            return;
        }

        var ok = await _historyService.PasteFromCopyBufferAsync(buffer.Slot);
        if (!ok)
        {
            ShowTransientStatus(Loc.T(LKeys.MainVm_BufferPasteFailed));
            return;
        }

        var shouldAutoPaste = _historyService.CurrentSettings.AutoPasteOnSelect;
        ShowTransientStatus(shouldAutoPaste
            ? Loc.F(LKeys.MainVm_BufferPasted, buffer.Slot)
            : Loc.F(LKeys.MainVm_BufferCopied, buffer.Slot));
        HideAndPasteRequested?.Invoke(this, new PasteActionRequestedEventArgs(shouldAutoPaste));
    }

    [RelayCommand]
    private async Task ClearBufferAsync(CopyBufferViewModel? buffer)
    {
        if (buffer is null) return;
        await _historyService.ClearCopyBufferAsync(buffer.Slot);
        ShowTransientStatus(Loc.F(LKeys.MainVm_BufferCleared, buffer.Slot));
    }

    // --- Phase P2: Database Maintenance, Custom DB Path & Import/Export ---

    [RelayCommand]
    private async Task CompactDatabaseAsync()
    {
        var result = await _historyService.CompactDatabaseAsync();
        DatabaseSizeLabel = ClipboardConverters.FormatByteSize(result.SizeAfterBytes);
        var orphanPart = result.CleanedOrphanImages > 0
            ? Loc.F(LKeys.MainVm_VacuumOrphanPart, result.CleanedOrphanImages, ClipboardConverters.FormatByteSize(result.ReclaimedImageBytes))
            : string.Empty;
        PreferencesFeedback = result.ReclaimedBytes > 0
            ? Loc.F(LKeys.MainVm_VacuumReclaimed, ClipboardConverters.FormatByteSize(result.ReclaimedBytes), orphanPart, DatabaseSizeLabel)
            : Loc.F(LKeys.MainVm_VacuumCompact, orphanPart, DatabaseSizeLabel);
        ShowTransientStatus(PreferencesFeedback);
    }

    [RelayCommand]
    private void SaveCustomDatabasePath()
    {
        if (IsPortableMode)
        {
            PreferencesFeedback = Loc.T(LKeys.MainVm_PortableCustomPathBlocked);
            return;
        }

        StoragePathResolver.SaveCustomDatabasePath(CustomDatabasePathInput);
        PreferencesFeedback = string.IsNullOrWhiteSpace(CustomDatabasePathInput)
            ? Loc.T(LKeys.MainVm_DbPathReset)
            : Loc.F(LKeys.MainVm_DbPathSaved, StoragePathResolver.ExpandPath(CustomDatabasePathInput));
        ShowTransientStatus(Loc.T(LKeys.MainVm_DbPathToast));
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
        PreferencesFeedback = Loc.F(LKeys.MainVm_ExportedJson, count);
        ShowTransientStatus(PreferencesFeedback);
    }

    public async Task ExportZipAsync(string filePath)
    {
        if (_dataTransferService is null) return;
        var count = await _dataTransferService.ExportZipAsync(filePath);
        PreferencesFeedback = Loc.F(LKeys.MainVm_ExportedZip, count);
        ShowTransientStatus(PreferencesFeedback);
    }

    public async Task ImportFileAsync(string filePath)
    {
        if (_dataTransferService is null) return;
        var res = await _dataTransferService.ImportAsync(filePath);
        await RefreshAsync();
        PreferencesFeedback = Loc.F(LKeys.MainVm_ImportDone, res.ImportedEntries, res.ImportedGroups, res.ImportedImages, res.SkippedDuplicates);
        ShowTransientStatus(PreferencesFeedback);
    }

    public async Task ImportDittoDbAsync(string dittoDbPath)
    {
        if (_dataTransferService is null) return;
        var res = await _dataTransferService.ImportDittoDatabaseAsync(dittoDbPath);
        await RefreshAsync();
        PreferencesFeedback = Loc.F(LKeys.MainVm_DittoImportDone, res.ImportedEntries, res.ImportedGroups, res.SkippedDuplicates);
        ShowTransientStatus(PreferencesFeedback);
    }

    [RelayCommand]
    private async Task TogglePinAsync(ClipboardEntryViewModel? entry)
    {
        var target = entry ?? SelectedEntry;
        if (target is null) return;
        var nextPinned = !target.IsPinned;
        await _historyService.TogglePinAsync(target.Id, nextPinned);
        ShowTransientStatus(nextPinned ? Loc.T(LKeys.MainVm_PinnedToast) : Loc.T(LKeys.MainVm_UnpinnedToast));
    }

    [RelayCommand]
    private async Task ToggleNeverAutoDeleteAsync(ClipboardEntryViewModel? entry)
    {
        var target = entry ?? SelectedEntry;
        if (target is null) return;
        var nextValue = !target.NeverAutoDelete;
        await _historyService.ToggleNeverAutoDeleteAsync(target.Id, nextValue);
        ShowTransientStatus(nextValue ? Loc.T(LKeys.MainVm_NeverDeleteOn) : Loc.T(LKeys.MainVm_NeverDeleteOff));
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
            ShowUndoBanner(new[] { snapshot }, Loc.T(LKeys.MainVm_DeletedOne));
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
            ShowTransientStatus(Loc.F(LKeys.MainVm_UndoRestored, restored.Count));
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
        ShowTransientStatus(Loc.T(LKeys.MainVm_RemovedFromGroup));
    }

    [RelayCommand]
    private async Task AssignSelectedEntryToGroupAsync(ClipGroupViewModel? group)
    {
        var target = SelectedEntry;
        var dest = group ?? SelectedAssignGroup;
        if (target is null || dest is null) return;
        await _historyService.AssignGroupAsync(target.Id, dest.Id);
        ShowTransientStatus(Loc.F(LKeys.MainVm_AddedToGroup, dest.Name));
    }

    // --- Detail Editor (_1) Transform & Save Commands ---

    private static readonly JsonSerializerOptions IndentedRelaxedJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions CompactRelaxedJsonOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    [RelayCommand]
    private void FormatJson()
    {
        if (string.IsNullOrWhiteSpace(EditBufferText)) return;
        try
        {
            using var doc = JsonDocument.Parse(EditBufferText);
            EditBufferText = JsonSerializer.Serialize(doc.RootElement, IndentedRelaxedJsonOptions);
            ShowTransientStatus(Loc.T(LKeys.MainVm_JsonFormatted));
        }
        catch (JsonException)
        {
            ShowTransientStatus(Loc.T(LKeys.MainVm_NotValidJson));
        }
    }

    [RelayCommand]
    private void MinifyJson()
    {
        if (string.IsNullOrWhiteSpace(EditBufferText)) return;
        try
        {
            using var doc = JsonDocument.Parse(EditBufferText);
            EditBufferText = JsonSerializer.Serialize(doc.RootElement, CompactRelaxedJsonOptions);
            ShowTransientStatus(Loc.T(LKeys.MainVm_MinifiedJson));
        }
        catch (JsonException)
        {
            EditBufferText = string.Join(" ", EditBufferText
                .Replace("\r\n", "\n")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim()));
            ShowTransientStatus(Loc.T(LKeys.MainVm_MinifiedText));
        }
    }

    [RelayCommand]
    private void EscapeJsonString()
    {
        if (string.IsNullOrEmpty(EditBufferText)) return;
        EditBufferText = JsonSerializer.Serialize(EditBufferText, CompactRelaxedJsonOptions);
        ShowTransientStatus(Loc.T(LKeys.MainVm_EscapedJson));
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
            ShowTransientStatus(Loc.T(LKeys.Editor_StatusContentEmpty));
            return;
        }

        var updated = await _historyService.UpdateEntryContentAsync(target.Id, EditBufferText);
        if (updated is null)
        {
            ShowTransientStatus(Loc.T(LKeys.MainVm_SaveFailed));
            return;
        }

        await RefreshAsync(preferredSelectedId: updated.Id);
        ShowTransientStatus(Loc.T(LKeys.MainVm_SavedChanges));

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
    }

    [RelayCommand]
    private async Task CreateGroupAsync()
    {
        if (string.IsNullOrWhiteSpace(NewGroupName))
        {
            ShowTransientStatus(Loc.T(LKeys.MainVm_EnterGroupName));
            return;
        }

        try
        {
            await _historyService.CreateGroupAsync(NewGroupName.Trim(), NewGroupDescription.Trim(), "folder", "secondary");
            NewGroupName = string.Empty;
            NewGroupDescription = string.Empty;
            IsGroupCreatorOpen = false;
            ShowTransientStatus(Loc.T(LKeys.MainVm_GroupCreated));
        }
        catch
        {
            ShowTransientStatus(Loc.T(LKeys.MainVm_GroupExistsFailed));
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
        ShowTransientStatus(Loc.F(LKeys.MainVm_GroupDeleted, group.Name));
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
            ShowTransientStatus(Loc.T(LKeys.TrayPopover_NoUnprotected));
            ShowTrayFeedback(Loc.T(LKeys.TrayPopover_NoUnprotectedProtected), isError: false);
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
            _typographySaveTimer?.Dispose();
            _typographySaveTimer = null;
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
        ShowTransientStatus(removed > 0
            ? Loc.F(LKeys.MainVm_ClearedUnpinnedProtected, removed)
            : Loc.T(LKeys.TrayPopover_NoUnprotected));
    }

    [RelayCommand]
    private void PauseFor15Minutes()
    {
        _historyService.PauseCaptureFor(TimeSpan.FromMinutes(15));
        IsTemporarilyPaused = true;
        ShowTransientStatus(Loc.T(LKeys.MainVm_Paused15Min));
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
            PrimaryHotkeyStatusText = Loc.T(LKeys.MainVm_HotkeyDisabled);
            PreferencesFeedback = Loc.T(LKeys.MainVm_PrimaryHotkeyDisabled);
            await _historyService.UpdateSettingsAsync(prev with { HotkeyModifiers = HotkeyModifiers.None, HotkeyKey = string.Empty });
            return;
        }

        if (!HotkeyParser.TryParseGesture(raw, out var mods, out var key))
        {
            PrimaryHotkeyHasConflict = true;
            PrimaryHotkeyIsActive = false;
            PrimaryHotkeyStatusText = Loc.T(LKeys.MainVm_InvalidCombo);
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
                PrimaryHotkeyStatusText = Loc.T(LKeys.MainVm_HotkeyInUse);
                PreferencesFeedback = res.ErrorMessage ?? Loc.F(LKeys.MainVm_PrimaryHotkeyOccupied, formatted);
                return;
            }
        }

        PrimaryHotkeyGesture = formatted;
        PrimaryHotkeyHasConflict = false;
        PrimaryHotkeyIsActive = true;
        PrimaryHotkeyStatusText = Loc.T(LKeys.MainVm_HotkeyActive);
        PreferencesFeedback = Loc.F(LKeys.MainVm_PrimaryHotkeyActive, formatted);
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
            WorkbenchHotkeyStatusText = Loc.T(LKeys.MainVm_HotkeyDisabled);
            PreferencesFeedback = Loc.T(LKeys.MainVm_WorkbenchHotkeyDisabled);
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
            WorkbenchHotkeyStatusText = Loc.T(LKeys.MainVm_InvalidCombo);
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
                WorkbenchHotkeyStatusText = Loc.T(LKeys.MainVm_HotkeyInUse);
                PreferencesFeedback = res.ErrorMessage ?? Loc.F(LKeys.MainVm_WorkbenchHotkeyOccupied, formatted);
                return;
            }
        }

        WorkbenchHotkeyGesture = formatted;
        WorkbenchHotkeyHasConflict = false;
        WorkbenchHotkeyIsActive = true;
        WorkbenchHotkeyStatusText = Loc.T(LKeys.MainVm_HotkeyActive);
        PreferencesFeedback = Loc.F(LKeys.MainVm_WorkbenchHotkeyActive, formatted);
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
            PlainTextHotkeyStatusText = Loc.T(LKeys.MainVm_HotkeyDisabled);
            PreferencesFeedback = Loc.T(LKeys.MainVm_PlainHotkeyDisabled);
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
            PlainTextHotkeyStatusText = Loc.T(LKeys.MainVm_InvalidCombo);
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
                PlainTextHotkeyStatusText = Loc.T(LKeys.MainVm_HotkeyInUse);
                PreferencesFeedback = res.ErrorMessage ?? Loc.F(LKeys.MainVm_PlainHotkeyOccupied, formatted);
                return;
            }
        }

        PlainTextHotkeyGesture = formatted;
        PlainTextHotkeyHasConflict = false;
        PlainTextHotkeyIsActive = true;
        PlainTextHotkeyStatusText = Loc.T(LKeys.MainVm_HotkeyActive);
        PreferencesFeedback = Loc.F(LKeys.MainVm_PlainHotkeyActive, formatted);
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
        ? Loc.F(LKeys.MainVm_HotkeyConflictBadge, ActiveHotkeyConflictCount)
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
            ? Loc.T(LKeys.MainVm_HotkeyActive)
            : (isConflict ? Loc.T(LKeys.MainVm_HotkeyInUse) : Loc.T(LKeys.MainVm_PlatformUnavailable));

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
                PrimaryHotkeyStatusText = Loc.T(LKeys.MainVm_HotkeyDisabled);
                break;
            case HotkeyActionIds.Workbench:
                WorkbenchHotkeyHasConflict = false;
                WorkbenchHotkeyIsActive = false;
                WorkbenchHotkeyStatusText = Loc.T(LKeys.MainVm_HotkeyDisabled);
                break;
            case HotkeyActionIds.PlainTextPaste:
                PlainTextHotkeyHasConflict = false;
                PlainTextHotkeyIsActive = false;
                PlainTextHotkeyStatusText = Loc.T(LKeys.MainVm_HotkeyDisabled);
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
        PreferencesFeedback = Loc.T(LKeys.MainVm_ResetBoundsFeedback);
        ShowTransientStatus(Loc.T(LKeys.MainVm_ResetBoundsToast));
    }

    private async Task ApplyHotkeyAndPersistAsync()
    {
        var modifiers = BuildSelectedModifiers();
        if (modifiers == HotkeyModifiers.None)
        {
            PreferencesFeedback = Loc.T(LKeys.MainVm_ModifierRequired);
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
            IgnoredApps = IgnoredApps.ToArray()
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
            HotkeyHint = string.IsNullOrWhiteSpace(s.FormatHotkeyDisplay()) ? Loc.T(LKeys.Common_Unbound) : s.FormatHotkeyDisplay();
            PrimaryHotkeyGesture = HotkeyParser.FormatGesture(s.HotkeyModifiers, s.HotkeyKey);
            WorkbenchHotkeyGesture = HotkeyParser.FormatGesture(s.WorkbenchHotkeyModifiers, s.WorkbenchHotkeyKey);
            PlainTextHotkeyGesture = HotkeyParser.FormatGesture(s.PlainTextPasteHotkeyModifiers, s.PlainTextPasteHotkeyKey);
            if (string.IsNullOrEmpty(PrimaryHotkeyGesture))
            {
                PrimaryHotkeyIsActive = false;
                PrimaryHotkeyHasConflict = false;
                PrimaryHotkeyStatusText = Loc.T(LKeys.MainVm_HotkeyDisabled);
            }

            if (string.IsNullOrEmpty(WorkbenchHotkeyGesture))
            {
                WorkbenchHotkeyIsActive = false;
                WorkbenchHotkeyHasConflict = false;
                WorkbenchHotkeyStatusText = Loc.T(LKeys.MainVm_HotkeyDisabled);
            }

            if (string.IsNullOrEmpty(PlainTextHotkeyGesture))
            {
                PlainTextHotkeyIsActive = false;
                PlainTextHotkeyHasConflict = false;
                PlainTextHotkeyStatusText = Loc.T(LKeys.MainVm_HotkeyDisabled);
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
            SelectedBlurIntensity = BlurOptions[(int)GlassAppearanceHelper.ResolveTier(s.BlurIntensity)];
            WindowOpacityPercent = Math.Clamp(s.WindowOpacityPercent, 65, 100);

            IgnoredApps.Clear();
            foreach (var app in s.IgnoredApps)
            {
                IgnoredApps.Add(app);
            }

            SyncQuickTypographyFromSettings(s);

            foreach (var entryVm in Entries)
            {
                entryVm.UpdateQuickIndexFormat(s.InWindowQuickPasteRange, s.SingleDigitQuickPaste);
                entryVm.UpdateQuickPasteSummaryLines(EffectiveQuickPasteSummaryMaxLines);
            }

            foreach (var entryVm in RecentTop4Entries)
            {
                entryVm.UpdateQuickIndexFormat(s.InWindowQuickPasteRange, s.SingleDigitQuickPaste);
                entryVm.UpdateQuickPasteSummaryLines(EffectiveQuickPasteSummaryMaxLines);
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
            _typographySaveTimer?.Dispose();
            _typographySaveTimer = null;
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
    private void OnSettingsChanged(object? sender, AppSettings settings) => _uiPost(() =>
    {
        SyncFromSettings(settings);
        NotifyLatexInspectorChanged();
        NotifyOcrPropertiesChanged();
        if (SelectedEntry is { IsLink: true })
        {
            SyncUrlPreviewForEntry(SelectedEntry);
        }
        else
        {
            NotifyUrlPreviewComputedProperties();
        }
    });

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Loc.LanguageChanged -= OnLanguageChanged;
        _historyService.HistoryChanged -= OnHistoryChanged;
        _historyService.SettingsChanged -= OnSettingsChanged;
        DetachFluentServices();
        CancelPendingUrlPreview();
        CancelPendingInspectorOcr();
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _statusCts?.Cancel();
        _statusCts?.Dispose();
        _richSourceCts?.Cancel();
        _richSourceCts?.Dispose();
        _fileInspectCts?.Cancel();
        _fileInspectCts?.Dispose();
        _fileInspectCts = null;
        lock (_timerLock)
        {
            _undoBannerTimer?.Dispose();
            _undoBannerTimer = null;
            _pendingUndoSnapshots = null;
            _clearConfirmTimer?.Dispose();
            _clearConfirmTimer = null;
            _typographySaveTimer?.Dispose();
            _typographySaveTimer = null;
        }
        foreach (var e in Entries) e.Dispose();
        foreach (var e in RecentTop4Entries) e.Dispose();
        _eyedropperBitmap?.Dispose();
        _eyedropperBitmap = null;
        Entries.Clear();
        RecentTop4Entries.Clear();
    }
}
