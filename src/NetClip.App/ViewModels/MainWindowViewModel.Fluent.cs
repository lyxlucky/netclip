using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Services;
using NetClip.App.Services.Latex;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.App.ViewModels;

/// <summary>
/// Fluent Design System v2 partial extension for MainWindowViewModel:
/// Powers QuickPaste (01/10), Main Manager Workbench (02/09), Media/File Inspectors (08/16),
/// Empty/Error States (17/18), Tray Menu + LAN Peers (07/15), and multi-window coordination.
/// </summary>
public sealed partial class MainWindowViewModel
{
    private ILanSyncService? _lanSyncService;
    private IUpdateCheckService? _updateCheckService;
    private WriteableBitmap? _eyedropperBitmap;

    // --- QuickPaste & Workbench Live Typography Zoom + Aa Flyout State ---
    private const int TypographySaveDebounceMs = 250;
    private ITimer? _typographySaveTimer;
    private long _typographySaveVersion;
    private int? _pendingQuickListFontSize;
    private int? _pendingQuickMonoFontSize;
    private ListRowDensity? _pendingQuickRowDensity;
    private int? _pendingQuickSummaryMaxLines;
    private Task _lastTypographyPersistTask = Task.CompletedTask;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QuickListFontSizeLabel))]
    [NotifyPropertyChangedFor(nameof(CanDecreaseQuickListFontSize))]
    [NotifyPropertyChangedFor(nameof(CanIncreaseQuickListFontSize))]
    private int _quickListFontSize = AppSettings.DefaultListFontSize;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QuickMonoFontSizeLabel))]
    [NotifyPropertyChangedFor(nameof(CanDecreaseQuickMonoFontSize))]
    [NotifyPropertyChangedFor(nameof(CanIncreaseQuickMonoFontSize))]
    private int _quickMonoFontSize = AppSettings.DefaultMonoFontSize;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsQuickDensityCompact))]
    [NotifyPropertyChangedFor(nameof(IsQuickDensityStandard))]
    [NotifyPropertyChangedFor(nameof(IsQuickDensityComfortable))]
    private ListRowDensity _quickRowDensity = ListRowDensity.Standard;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsQuickSummaryLines1))]
    [NotifyPropertyChangedFor(nameof(IsQuickSummaryLines2))]
    [NotifyPropertyChangedFor(nameof(IsQuickSummaryLines3))]
    private int _quickSummaryMaxLines = AppSettings.DefaultQuickPasteSummaryMaxLines;

    public string QuickListFontSizeLabel => $"{QuickListFontSize} px";
    public string QuickMonoFontSizeLabel => $"{QuickMonoFontSize} px";
    public bool CanDecreaseQuickListFontSize => QuickListFontSize > AppSettings.MinListFontSize;
    public bool CanIncreaseQuickListFontSize => QuickListFontSize < AppSettings.MaxListFontSize;
    public bool CanDecreaseQuickMonoFontSize => QuickMonoFontSize > AppSettings.MinMonoFontSize;
    public bool CanIncreaseQuickMonoFontSize => QuickMonoFontSize < AppSettings.MaxMonoFontSize;
    public bool IsQuickDensityCompact => QuickRowDensity == ListRowDensity.Compact;
    public bool IsQuickDensityStandard => QuickRowDensity == ListRowDensity.Standard;
    public bool IsQuickDensityComfortable => QuickRowDensity == ListRowDensity.Comfortable;
    public bool IsQuickSummaryLines1 => QuickSummaryMaxLines <= 1;
    public bool IsQuickSummaryLines2 => QuickSummaryMaxLines == 2;
    public bool IsQuickSummaryLines3 => QuickSummaryMaxLines >= 3;
    private int EffectiveQuickPasteSummaryMaxLines => Math.Clamp(
        QuickSummaryMaxLines,
        AppSettings.MinQuickPasteSummaryMaxLines,
        AppSettings.MaxQuickPasteSummaryMaxLines);

    // Multi-window / modal request events wired by App.axaml.cs
    public event EventHandler? OpenWorkbenchWindowRequested;
    public event EventHandler? OpenQuickPasteWindowRequested;
    public event EventHandler<string?>? OpenSettingsWindowRequested;
    public event EventHandler<ClipboardEntry?>? OpenClipEditorRequested;
    public event EventHandler<ClipboardEntryViewModel>? OpenLightboxRequested;
    public event EventHandler? OpenLanPairingRequested;
    public event EventHandler? OpenOnboardingRequested;
    public event EventHandler? OpenAboutRequested;
    public event EventHandler<IReadOnlyList<long>>? ExportSelectedRequested;
    public event EventHandler<ClipboardEntryViewModel>? RelocateBrokenFileRequested;

    // --- Fluent Smart Views, Search & Sorting (01 / 02) ---
    [ObservableProperty] private int _todayCount;
    [ObservableProperty] private int _lanReceivedCount;
    [ObservableProperty] private bool _isCaseSensitiveSearch;
    [ObservableProperty] private bool _isQuickPinnedToggle;
    [ObservableProperty] private int _selectedSortOrderIndex; // 0=RecentUsed, 1=CreatedNewest, 2=MostPasted
    [ObservableProperty] private string _selectedQuickGroupLabel = Loc.T(LKeys.MainFluent_QuickGroupAll);
    [ObservableProperty] private long? _selectedQuickGroupId;
    [ObservableProperty] private bool _isQuickPreviewVisible = true;
    [ObservableProperty] private ClipboardEntryViewModel? _quickPreviewImageEntry;

    public IReadOnlyList<string> SortOrderOptions =>
    [
        Loc.T(LKeys.MainFluent_SortRecent),
        Loc.T(LKeys.MainFluent_SortCreated),
        Loc.T(LKeys.MainFluent_SortMostPasted)
    ];

    public string CurrentSortLabel => SortOrderOptions[Math.Clamp(SelectedSortOrderIndex, 0, SortOrderOptions.Count - 1)];

    // --- Workbench Checkbox Multi-Selection (02 / 09) ---
    [ObservableProperty] private bool _isAllChecked;
    [ObservableProperty] private int _checkedCount;
    public string CheckedCountLabel => CheckedCount > 0
        ? Loc.F(LKeys.MainFluent_CheckedCount, CheckedCount)
        : Loc.T(LKeys.MainFluent_SelectAll);
    public string DeleteSelectedButtonLabel => CheckedCount > 0
        ? Loc.F(LKeys.MainFluent_DeleteCheckedCount, CheckedCount)
        : Loc.T(LKeys.MainFluent_DeleteChecked);
    public bool HasCheckedItems => CheckedCount > 0;

    // --- Workbench Smart View Active States (02 / 09) ---
    public bool IsNavToday => ActiveNavKey == "today";
    public bool IsNavLan => ActiveNavKey == "lan";
    public bool IsNavFiles => ActiveNavKey == "files";
    public bool IsChipFiles => QuickChipFilter == "files";

    // --- QuickPaste & Workbench Header Summaries (01 / 02 / 07) ---
    public string QuickPasteTitleHotkey => AppSettings.FormatHotkey(
        _historyService.CurrentSettings.HotkeyModifiers,
        _historyService.CurrentSettings.HotkeyKey,
        spaced: true);

    public string TrayQuickPasteHotkeyDisplay => HotkeyParser.FormatGesture(
        _historyService.CurrentSettings.HotkeyModifiers,
        _historyService.CurrentSettings.HotkeyKey);

    public string CurrentAppVersionLabel
    {
        get
        {
            var ver = _updateCheckService?.CurrentVersion;
            if (string.IsNullOrWhiteSpace(ver))
            {
                var asmVer = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version;
                ver = asmVer is not null ? $"{asmVer.Major}.{asmVer.Minor}.{Math.Max(0, asmVer.Build)}" : "1.0.0";
            }

            return ver.StartsWith('v') || ver.StartsWith('V') ? ver : $"v{ver}";
        }
    }

    // --- Inline Tray Action Feedback Banner ---
    [ObservableProperty] private string _trayFeedbackMessage = string.Empty;
    [ObservableProperty] private bool _hasTrayFeedback;
    [ObservableProperty] private bool _isTrayFeedbackError;

    public void ShowTrayFeedback(string message, bool isError = false)
    {
        _uiPost(() =>
        {
            if (_disposed) return;
            TrayFeedbackMessage = message;
            IsTrayFeedbackError = isError;
            HasTrayFeedback = !string.IsNullOrWhiteSpace(message);
        });
    }

    public void ClearTrayFeedback()
    {
        _uiPost(() =>
        {
            if (_disposed) return;
            HasTrayFeedback = false;
            IsTrayFeedbackError = false;
            TrayFeedbackMessage = string.Empty;
        });
    }

    public string WorkbenchSubtitlePill => Loc.F(LKeys.MainFluent_WorkbenchSubtitle, AllCount, OnlineLanPeerCount);
    public string MonitoringToggleLabel => IsActivelyListening
        ? Loc.T(LKeys.MainFluent_MonitoringActive)
        : Loc.T(LKeys.MainFluent_MonitoringPaused);
    public string TrayStatusHeaderTitle => IsActivelyListening
        ? Loc.T(LKeys.TrayPopover_HeaderListening)
        : (IsTemporarilyPaused ? Loc.T(LKeys.TrayPopover_HeaderTempPaused) : Loc.T(LKeys.TrayPopover_HeaderPaused));
    public string TrayStatusHeaderSubtitle => Loc.F(LKeys.TrayPopover_SubtitleCounts, TodayCount, AllCount);
    public string TrayPauseButtonLabel => IsActivelyListening
        ? Loc.T(LKeys.TrayPopover_PauseBtn)
        : Loc.T(LKeys.TrayPopover_ResumeBtn);
    public string TrayLanMenuLabel => Loc.F(LKeys.TrayPopover_LanMenuLabel, OnlineLanPeerCount);
    public string QuickPasteAllChipLabel => Loc.F(LKeys.MainFluent_QuickAllChip, AllCount);
    public string QuickPastePinnedChipLabel => Loc.F(LKeys.MainFluent_QuickPinnedChip, PinnedCount);
    public string QuickPasteMatchHint => Loc.F(LKeys.MainFluent_QuickMatchHint, Entries.Count);
    public string QuickPasteFooterStatus => ClipDisplayFormatter.Default.FormatQuickPasteRecordingStatus(IsActivelyListening);
    public string QuickPasteTextPreviewTitle => SelectedEntry is not null
        ? Loc.F(LKeys.MainFluent_QuickTextPreviewItem, Math.Max(1, Entries.IndexOf(SelectedEntry) + 1), SelectedEntry.ShortFormatBadge)
        : Loc.T(LKeys.MainFluent_QuickTextPreview);
    public string QuickPasteImagePreviewTitle => QuickPreviewImageEntry is not null
        ? Loc.F(LKeys.MainFluent_QuickImagePreviewItem, Math.Max(1, Entries.IndexOf(QuickPreviewImageEntry) + 1))
        : Loc.T(LKeys.MainFluent_QuickImagePreview);
    public bool HasQuickPreviewImage => QuickPreviewImageEntry is not null;

    // --- Right Inspector Tabs & State (02 / 08 / 16) ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInspectorTabPreview))]
    [NotifyPropertyChangedFor(nameof(IsInspectorTabSource))]
    [NotifyPropertyChangedFor(nameof(IsInspectorTabHex))]
    [NotifyPropertyChangedFor(nameof(IsInspectorTabFormats))]
    [NotifyPropertyChangedFor(nameof(InspectorMainCodeText))]
    [NotifyPropertyChangedFor(nameof(ShowInspectorLineGutter))]
    [NotifyPropertyChangedFor(nameof(IsInspectorStandaloneLatexVisible))]
    [NotifyPropertyChangedFor(nameof(IsInspectorEmbeddedLatexToggleVisible))]
    [NotifyPropertyChangedFor(nameof(IsInspectorMixedLatexVisible))]
    [NotifyPropertyChangedFor(nameof(IsInspectorLatexToolbarVisible))]
    [NotifyPropertyChangedFor(nameof(IsInspectorUrlPreviewVisible))]
    [NotifyPropertyChangedFor(nameof(IsInspectorStandardCodeVisible))]
    private string _inspectorTab = "preview"; // preview, source, hex, formats

    public bool IsInspectorTabPreview => InspectorTab == "preview";
    public bool IsInspectorTabSource => InspectorTab == "source";
    public bool IsInspectorTabHex => InspectorTab == "hex";
    public bool IsInspectorTabFormats => InspectorTab == "formats";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowInspectorLineGutter))]
    private bool _isInspectorWordWrap;
    [ObservableProperty] private string _inspectorHexText = string.Empty;
    public string InspectorNumberedCode => SelectedEntry is { IsText: true } entry ? ImageInspectionHelper.BuildNumberedCode(entry.FullText) : string.Empty;
    [ObservableProperty] private string _inspectorPreviewCodeBody = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowInspectorLineGutter))]
    private string _inspectorLineNumbersText = string.Empty;
    [ObservableProperty] private string _inspectorRawSourceText = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InspectorMainCodeText))]
    [NotifyPropertyChangedFor(nameof(ShowInspectorLineGutter))]
    [NotifyPropertyChangedFor(nameof(IsInspectorStandaloneLatexVisible))]
    [NotifyPropertyChangedFor(nameof(IsInspectorEmbeddedLatexToggleVisible))]
    [NotifyPropertyChangedFor(nameof(IsInspectorMixedLatexVisible))]
    [NotifyPropertyChangedFor(nameof(IsInspectorLatexToolbarVisible))]
    [NotifyPropertyChangedFor(nameof(IsInspectorUrlPreviewVisible))]
    [NotifyPropertyChangedFor(nameof(IsInspectorStandardCodeVisible))]
    private bool _isInspectorDiffActive;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InspectorMainCodeText))]
    private string _inspectorDiffText = string.Empty;
    [ObservableProperty] private string _inspectorDiffSummary = string.Empty;
    public ObservableCollection<FormatListRow> InspectorFormatsList { get; } = new();

    public bool ShowInspectorLineGutter =>
        IsInspectorTabPreview &&
        !IsInspectorDiffActive &&
        !IsInspectorWordWrap &&
        !string.IsNullOrEmpty(InspectorLineNumbersText);

    // --- Sequential Paste Queue (P3) ---
    private readonly SequentialPasteQueue _pasteQueue = new();
    public int PasteQueueRemainingCount => _pasteQueue.RemainingCount;
    public bool HasActivePasteQueue => _pasteQueue.IsActive;
    public string PasteQueueButtonLabel => Loc.F(LKeys.MainFluent_PasteQueueNext, _pasteQueue.RemainingCount);

    public SemanticClipKind SelectedEntrySemanticKind => SelectedEntry?.Model.SemanticKind ?? SemanticClipKind.Text;
    public bool IsSelectedEntryOpenableUrl => SelectedEntry?.HasOpenableUrl == true;

    public string InspectorMainCodeText => IsInspectorDiffActive
        ? InspectorDiffText
        : InspectorTab switch
        {
            "source" => InspectorRawSourceText,
            "hex" => InspectorHexText,
            _ => InspectorPreviewCodeBody
        };

    // --- PNG Image Inspector State (08 / 16) ---
    [ObservableProperty] private bool _isEyedropperActive;
    [ObservableProperty] private double _inspectorImageZoom = 1.0;
    [ObservableProperty] private bool _isInspectorImageFit = true;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveInspectorZoomBitmap))]
    private Bitmap? _inspectorZoomBitmap;
    [ObservableProperty] private string _pickedColorHex = "#146C2E";
    public Bitmap? EffectiveInspectorZoomBitmap => InspectorZoomBitmap ?? SelectedEntry?.FullImage;
    public string InspectorZoomLabel => $"{(int)Math.Round(InspectorImageZoom * 100)}%";
    public string ImageCompressionStatusLabel => Loc.T(LKeys.MainFluent_PngLossless);

    // --- HDROP File List Inspector State (08 / 16 + 17 Scenario B) ---
    public ObservableCollection<FileInspectItem> InspectedFiles { get; } = new();
    private int? _lastFileValidCount;
    private int? _lastFileTotalCount;
    private long? _lastFileTotalSizeBytes;
    [ObservableProperty] private string _fileValidityBadge = Loc.F(LKeys.MainFluent_FileValidity, 0, 0);
    [ObservableProperty] private string _fileTotalSizeLabel = Loc.F(LKeys.MainFluent_FileTotalSize, 0, "0 B");
    [ObservableProperty] private string _filePathFormatMode = "win"; // win, unix, quoted
    [ObservableProperty] private string _formattedFilePathsPreview = string.Empty;
    [ObservableProperty] private bool _hasBrokenFilePaths;
    [ObservableProperty] private string _firstMissingFilePath = string.Empty;

    public bool IsPathFormatWin => FilePathFormatMode == "win";
    public bool IsPathFormatUnix => FilePathFormatMode == "unix";
    public bool IsPathFormatQuoted => FilePathFormatMode == "quoted";

    // --- Empty & Error States (17 / 18) ---
    public bool HasActiveFiltersOrSearch =>
        !string.IsNullOrWhiteSpace(SearchText) ||
        ActiveNavKey != "all" ||
        QuickChipFilter != "all" ||
        IsQuickPinnedToggle ||
        SelectedQuickGroupId.HasValue;

    public bool ShowSearchNoMatchState => Entries.Count == 0 && HasActiveFiltersOrSearch;
    public bool ShowEmptyLibraryState => Entries.Count == 0 && !HasActiveFiltersOrSearch;

    public string SearchNoMatchDiagnostic
    {
        get
        {
            var q = string.IsNullOrWhiteSpace(SearchText) ? Loc.T(LKeys.MainFluent_NoKeyword) : SearchText.Trim();
            var scope = ActiveNavKey.StartsWith("group:", StringComparison.Ordinal)
                ? (Groups.FirstOrDefault(g => $"group:{g.Id}" == ActiveNavKey)?.Name ?? Loc.T(LKeys.MainFluent_GroupScopeFallback))
                : ActiveNavKey;
            return Loc.F(LKeys.MainFluent_NoMatchDiag, q, scope);
        }
    }

    public bool ShowBrokenFileState => IsSelectedEntryFiles && HasBrokenFilePaths;
    public bool ShowHealthyFileInspector => IsSelectedEntryFiles && !HasBrokenFilePaths;

    // --- LAN Sync Peers & Error State C (02 / 07 / 17) ---
    public ObservableCollection<LanPeer> LanPeers { get; } = new();
    [ObservableProperty] private int _onlineLanPeerCount;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLanSyncError))]
    [NotifyPropertyChangedFor(nameof(IsActiveLanErrorPortBind))]
    [NotifyPropertyChangedFor(nameof(LanErrorCardHeadline))]
    [NotifyPropertyChangedFor(nameof(LanErrorEndpointPrefix))]
    [NotifyPropertyChangedFor(nameof(LanErrorStatusLine))]
    [NotifyPropertyChangedFor(nameof(LanErrorSecondaryActionLabel))]
    [NotifyPropertyChangedFor(nameof(LanErrorPrimaryActionLabel))]
    [NotifyPropertyChangedFor(nameof(LanErrorMessage))]
    [NotifyPropertyChangedFor(nameof(LanErrorEndpoint))]
    [NotifyPropertyChangedFor(nameof(LanErrorCode))]
    private LanSyncErrorState? _activeLanSyncError;
    public bool HasLanSyncError => ActiveLanSyncError is not null;
    public string LanErrorMessage => ActiveLanSyncError?.ErrorMessage ?? string.Empty;
    public string LanErrorEndpoint => ActiveLanSyncError?.Endpoint ?? string.Empty;
    public string LanErrorCode => ActiveLanSyncError?.ErrorCode ?? string.Empty;
    public bool IsActiveLanErrorPortBind =>
        ActiveLanSyncError is not null &&
        (string.Equals(ActiveLanSyncError.ErrorCode, "PORT_BIND_FAILED", StringComparison.OrdinalIgnoreCase) ||
         ActiveLanSyncError.PeerId == 0);
    public string LanErrorCardHeadline => IsActiveLanErrorPortBind
        ? Loc.T(LKeys.MainFluent_LanErrPortHeadline)
        : Loc.T(LKeys.MainFluent_LanErrPeerHeadline);
    public string LanErrorEndpointPrefix => IsActiveLanErrorPortBind
        ? Loc.T(LKeys.MainFluent_LanErrListenPrefix)
        : Loc.T(LKeys.MainFluent_LanErrPeerPrefix);
    public string LanErrorStatusLine => Loc.F(LKeys.Workbench_LanErrorStatusLine, LanErrorEndpointPrefix, LanErrorEndpoint, LanErrorCode);
    public string LanErrorSecondaryActionLabel => IsActiveLanErrorPortBind
        ? Loc.T(LKeys.MainFluent_LanErrFixPortBtn)
        : Loc.T(LKeys.MainFluent_LanErrCheckKeyBtn);
    public string LanErrorPrimaryActionLabel => IsActiveLanErrorPortBind
        ? Loc.T(LKeys.MainFluent_LanErrRetryListenBtn)
        : Loc.T(LKeys.MainFluent_LanErrRetryPeerBtn);
    public string LanListenPortBadge => IsLanSyncActive
        ? Loc.F(LKeys.TrayPopover_PortBadge, _historyService.CurrentSettings.LanSyncPort)
        : Loc.T(LKeys.TrayPopover_NotEnabled);
    public bool HasAnyLanPeers => LanPeers.Count > 0;
    public bool IsLanSyncActive => _lanSyncService?.IsRunning == true;
    public string LanSidebarBadgeText => ClipDisplayFormatter.Default.FormatLanSyncStatusBadge(IsLanSyncActive);

    // --- Inline New Group Creator inside Workbench Sidebar (02) ---
    [ObservableProperty] private bool _isSidebarNewGroupOpen;
    [ObservableProperty] private string _sidebarNewGroupName = string.Empty;

    public void AttachFluentServices(
        ILanSyncService lanSyncService,
        IOcrService? ocrService = null,
        IUpdateCheckService? updateCheckService = null,
        ILatexRenderService? latexRenderService = null,
        AsyncLatexRenderCache? latexRenderCache = null,
        IUrlPreviewService? urlPreviewService = null)
    {
        DetachFluentServices();
        _lanSyncService = lanSyncService;
        if (ocrService is not null)
        {
            _ocrService = ocrService;
        }

        if (updateCheckService is not null)
        {
            _updateCheckService = updateCheckService;
            OnPropertyChanged(nameof(CurrentAppVersionLabel));
        }

        if (latexRenderService is not null)
        {
            _latexRenderService = latexRenderService;
        }

        if (latexRenderCache is not null)
        {
            _latexRenderCache = latexRenderCache;
        }

        if (urlPreviewService is not null)
        {
            _urlPreviewService = urlPreviewService;
        }

        _lanSyncService.PeersChanged += OnLanPeersChanged;
        _lanSyncService.SyncErrorOccurred += OnLanSyncErrorOccurred;
        _lanSyncService.ClipReceivedFromPeer += OnLanClipReceivedFromPeer;

        _ = RefreshLanPeersAsync();
    }

    private ClipboardEntryViewModel? _observedSelectedEntry;

    // --- Null-safe SelectedEntry projections (eliminates Avalonia.Binding null-chain warnings when SelectedEntry is null) ---
    public string SelectedFullText => SelectedEntry?.FullText ?? string.Empty;
    public string QuickPasteSelectedPreviewText => ImageInspectionHelper.BuildBoundedQuickPreviewText(SelectedEntry?.FullText);
    public bool SelectedIsMonoPreview => SelectedEntry?.IsMonoPreview ?? false;
    public string SelectedCharOrSizeLabel => SelectedEntry?.CharOrSizeLabel ?? string.Empty;
    public Avalonia.Media.Imaging.Bitmap? SelectedThumbnail => SelectedEntry?.Thumbnail;
    public Avalonia.Media.Imaging.Bitmap? SelectedFullImage => SelectedEntry?.FullImage;
    public string SelectedWorkbenchDisplayTitle => SelectedEntry?.WorkbenchDisplayTitle ?? string.Empty;
    public string SelectedQuickPasteMetaLine => SelectedEntry?.QuickPasteMetaLine ?? string.Empty;
    public string SelectedInspectorCodeSubHeader => SelectedEntry?.InspectorCodeSubHeader ?? string.Empty;
    public string SelectedSourceApp => SelectedEntry?.SourceApp ?? string.Empty;
    public string SelectedExactTimestampDisplay => SelectedEntry?.ExactTimestampDisplay ?? string.Empty;
    public string SelectedSizeAndPasteCount => SelectedEntry?.SizeAndPasteCount ?? string.Empty;
    public string SelectedGroupNameDisplay => SelectedEntry?.GroupName ?? Loc.T(LKeys.Editor_Ungrouped);
    public string SelectedSha256Summary => SelectedEntry?.Sha256Summary ?? string.Empty;
    public string SelectedTimeOnlyDisplay => SelectedEntry?.TimeOnlyDisplay ?? string.Empty;

    private void UpdateObservedSelectedEntry(ClipboardEntryViewModel? next)
    {
        if (!ReferenceEquals(_observedSelectedEntry, next))
        {
            if (_observedSelectedEntry is not null)
            {
                _observedSelectedEntry.PropertyChanged -= OnObservedSelectedEntryPropertyChanged;
            }

            _observedSelectedEntry = next;
            if (_observedSelectedEntry is not null)
            {
                _observedSelectedEntry.PropertyChanged += OnObservedSelectedEntryPropertyChanged;
            }
        }

        OnPropertyChanged(nameof(SelectedFullText));
        OnPropertyChanged(nameof(QuickPasteSelectedPreviewText));
        OnPropertyChanged(nameof(SelectedIsMonoPreview));
        OnPropertyChanged(nameof(SelectedCharOrSizeLabel));
        OnPropertyChanged(nameof(SelectedThumbnail));
        OnPropertyChanged(nameof(SelectedFullImage));
        OnPropertyChanged(nameof(SelectedWorkbenchDisplayTitle));
        OnPropertyChanged(nameof(SelectedQuickPasteMetaLine));
        OnPropertyChanged(nameof(SelectedInspectorCodeSubHeader));
        OnPropertyChanged(nameof(SelectedSourceApp));
        OnPropertyChanged(nameof(SelectedExactTimestampDisplay));
        OnPropertyChanged(nameof(SelectedSizeAndPasteCount));
        OnPropertyChanged(nameof(SelectedGroupNameDisplay));
        OnPropertyChanged(nameof(SelectedSha256Summary));
        OnPropertyChanged(nameof(SelectedTimeOnlyDisplay));
    }

    private void OnObservedSelectedEntryPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ClipboardEntryViewModel.Thumbnail))
        {
            OnPropertyChanged(nameof(SelectedThumbnail));
        }
        else if (e.PropertyName == nameof(ClipboardEntryViewModel.FullImage))
        {
            OnPropertyChanged(nameof(SelectedFullImage));
        }
    }

    private void DetachFluentServices()
    {
        if (_observedSelectedEntry is not null)
        {
            _observedSelectedEntry.PropertyChanged -= OnObservedSelectedEntryPropertyChanged;
            _observedSelectedEntry = null;
        }

        if (_lanSyncService is null)
        {
            return;
        }

        _lanSyncService.PeersChanged -= OnLanPeersChanged;
        _lanSyncService.SyncErrorOccurred -= OnLanSyncErrorOccurred;
        _lanSyncService.ClipReceivedFromPeer -= OnLanClipReceivedFromPeer;
        _lanSyncService = null;
    }

    private void OnLanPeersChanged(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            _ = RefreshLanPeersAsync();
        }
    }

    private void OnLanSyncErrorOccurred(object? sender, LanSyncErrorState err)
    {
        if (_disposed) return;
        _uiPost(() =>
        {
            if (_disposed) return;
            ActiveLanSyncError = err;
            OnPropertyChanged(nameof(HasLanSyncError));
            ShowTransientStatus(Loc.F(LKeys.MainFluent_LanErrorToast, err.ErrorCode, err.PeerName));
        });
    }

    private void OnLanClipReceivedFromPeer(object? sender, ClipboardEntry entry)
    {
        if (_disposed) return;
        _uiPost(() =>
        {
            if (_disposed) return;
            ShowTransientStatus(Loc.F(LKeys.MainFluent_LanReceivedToast, entry.OriginDeviceName ?? Loc.T(LKeys.MainFluent_LanPeerFallback)));
        });
    }

    public async Task RefreshLanPeersAsync()
    {
        if (_lanSyncService is null) return;
        var peers = await _lanSyncService.GetPeersAsync().ConfigureAwait(false);
        _uiPost(() =>
        {
            if (_disposed || _lanSyncService is null) return;
            LanPeers.Clear();
            foreach (var p in peers)
            {
                LanPeers.Add(p);
            }

            OnlineLanPeerCount = peers.Count(p => p.IsOnline);
            ActiveLanSyncError = _lanSyncService.LastError;
            OnPropertyChanged(nameof(HasLanSyncError));
            OnPropertyChanged(nameof(HasAnyLanPeers));
            OnPropertyChanged(nameof(WorkbenchSubtitlePill));
            OnPropertyChanged(nameof(TrayLanMenuLabel));
            OnPropertyChanged(nameof(LanListenPortBadge));
            OnPropertyChanged(nameof(IsLanSyncActive));
            OnPropertyChanged(nameof(LanSidebarBadgeText));
        });
    }

    partial void OnIsCaseSensitiveSearchChanged(bool value)
    {
        _ = RefreshAsync();
    }

    partial void OnIsQuickPinnedToggleChanged(bool value)
    {
        _ = RefreshAsync();
    }

    partial void OnSelectedSortOrderIndexChanged(int value)
    {
        OnPropertyChanged(nameof(CurrentSortLabel));
        _ = RefreshAsync();
    }

    partial void OnFilePathFormatModeChanged(string value)
    {
        OnPropertyChanged(nameof(IsPathFormatWin));
        OnPropertyChanged(nameof(IsPathFormatUnix));
        OnPropertyChanged(nameof(IsPathFormatQuoted));
        if (SelectedEntry is not null && SelectedEntry.IsFiles)
        {
            FormattedFilePathsPreview = ImageInspectionHelper.FormatFilePaths(SelectedEntry.FilePaths, value);
        }
    }

    private CancellationTokenSource? _fileInspectCts;
    private string? _eyedropperBitmapPath;

    public double ScaledInspectorImageWidth =>
        SelectedEntry?.Model.ImageWidth is > 0
            ? SelectedEntry.Model.ImageWidth.Value * InspectorImageZoom
            : 520 * InspectorImageZoom;

    public double ScaledInspectorImageHeight =>
        SelectedEntry?.Model.ImageHeight is > 0
            ? SelectedEntry.Model.ImageHeight.Value * InspectorImageZoom
            : 260 * InspectorImageZoom;

    partial void OnInspectorImageZoomChanged(double value)
    {
        OnPropertyChanged(nameof(InspectorZoomLabel));
        OnPropertyChanged(nameof(ScaledInspectorImageWidth));
        OnPropertyChanged(nameof(ScaledInspectorImageHeight));
    }

    private void SyncFluentInspectorForEntry(ClipboardEntryViewModel? entry)
    {
        UpdateObservedSelectedEntry(entry);
        SyncSelectedListEntryState(entry);

        _fileInspectCts?.Cancel();
        _fileInspectCts?.Dispose();
        _fileInspectCts = null;
        CancelPendingInspectorOcr();

        _eyedropperBitmap?.Dispose();
        _eyedropperBitmap = null;
        _eyedropperBitmapPath = null;
        InspectorZoomBitmap = null;
        InspectedFiles.Clear();
        InspectorFormatsList.Clear();
        HasBrokenFilePaths = false;
        FirstMissingFilePath = string.Empty;
        InspectorImageZoom = 1.0;
        IsInspectorImageFit = true;
        IsInspectorDiffActive = false;
        InspectorDiffText = string.Empty;
        InspectorDiffSummary = string.Empty;

        if (entry is null)
        {
            _inspectorHexSourceEntry = null;
            InspectorPreviewCodeBody = string.Empty;
            InspectorLineNumbersText = string.Empty;
            InspectorRawSourceText = string.Empty;
            InspectorHexText = string.Empty;
            FormattedFilePathsPreview = string.Empty;
            SyncLatexInspectorForEntry(null);
            SyncUrlPreviewForEntry(null);
            NotifyFluentInspectorChanged();
            return;
        }

        if (entry.IsText)
        {
            var (codeBody, lineNums) = ImageInspectionHelper.BuildSeparatedCodeAndLineNumbers(entry.FullText);
            InspectorPreviewCodeBody = codeBody;
            InspectorLineNumbersText = lineNums;
            InspectorRawSourceText = entry.FullText;
            SyncInspectorHexForEntry(entry);

            RebuildInspectorFormatsList(entry);
        }
        else if (entry.IsImage)
        {
            // Defer full-resolution WriteableBitmap decode until the user actually activates/clicks eyedropper
            _eyedropperBitmapPath = entry.FullImagePath;
            QuickPreviewImageEntry = entry;
            RebuildInspectorFormatsList(entry);
            _ = TriggerInspectorOcrAsync(entry, bypassCache: false, debounceMs: InspectorOcrDebounceMs);
        }
        else if (entry.IsFiles)
        {
            _lastFileValidCount = null;
            _lastFileTotalCount = entry.FilePaths.Count;
            _lastFileTotalSizeBytes = null;
            FileValidityBadge = Loc.T(LKeys.MainFluent_CheckingPaths);
            FileTotalSizeLabel = Loc.F(LKeys.MainFluent_FileCountOnly, entry.FilePaths.Count);
            FormattedFilePathsPreview = ImageInspectionHelper.FormatFilePaths(entry.FilePaths, FilePathFormatMode);
            RebuildInspectorFormatsList(entry);
            _fileInspectCts = new CancellationTokenSource();
            _ = InspectSelectedFilesAsync(entry, _fileInspectCts.Token);
        }

        // Update QuickPaste image preview to latest image entry if current isn't image
        if (!entry.IsImage)
        {
            QuickPreviewImageEntry = Entries.FirstOrDefault(e => e.IsImage);
        }

        SyncLatexInspectorForEntry(entry);
        SyncUrlPreviewForEntry(entry);
        NotifyFluentInspectorChanged();
    }

    private void NotifyFluentInspectorChanged()
    {
        OnPropertyChanged(nameof(InspectorMainCodeText));
        OnPropertyChanged(nameof(ShowInspectorLineGutter));
        OnPropertyChanged(nameof(EffectiveInspectorZoomBitmap));
        OnPropertyChanged(nameof(ShowBrokenFileState));
        OnPropertyChanged(nameof(ShowHealthyFileInspector));
        OnPropertyChanged(nameof(QuickPasteTextPreviewTitle));
        OnPropertyChanged(nameof(QuickPasteImagePreviewTitle));
        OnPropertyChanged(nameof(HasQuickPreviewImage));
        OnPropertyChanged(nameof(ImageCompressionStatusLabel));
        OnPropertyChanged(nameof(ScaledInspectorImageWidth));
        OnPropertyChanged(nameof(ScaledInspectorImageHeight));
        OnPropertyChanged(nameof(SelectedEntrySemanticKind));
        OnPropertyChanged(nameof(IsSelectedEntryOpenableUrl));
        NotifyLatexInspectorChanged();
        NotifyUrlPreviewComputedProperties();
        NotifyOcrPropertiesChanged();
    }

    private async Task InspectSelectedFilesAsync(ClipboardEntryViewModel entry, CancellationToken ct)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
            var inspected = await Task.Run(
                () => ImageInspectionHelper.InspectFiles(entry.FilePaths, timeoutCts.Token),
                timeoutCts.Token).ConfigureAwait(false);

            if (ct.IsCancellationRequested) return;

            _uiPost(() =>
            {
                if (_disposed || !ReferenceEquals(SelectedEntry, entry)) return;

                InspectedFiles.Clear();
                long totalSize = 0;
                var validCount = 0;
                FirstMissingFilePath = string.Empty;
                foreach (var fi in inspected)
                {
                    InspectedFiles.Add(fi);
                    totalSize += fi.SizeBytes;
                    if (fi.Exists) validCount++;
                    else if (string.IsNullOrEmpty(FirstMissingFilePath)) FirstMissingFilePath = fi.FullPath;
                }

                _lastFileValidCount = validCount;
                _lastFileTotalCount = inspected.Count;
                _lastFileTotalSizeBytes = totalSize;
                FileValidityBadge = Loc.F(LKeys.MainFluent_FileValidity, validCount, inspected.Count);
                FileTotalSizeLabel = Loc.F(LKeys.MainFluent_FileTotalSize, inspected.Count, ImageInspectionHelper.FormatBytes(totalSize));
                HasBrokenFilePaths = inspected.Count > 0 && validCount < inspected.Count;
                NotifyFluentInspectorChanged();
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<MainWindowViewModel>().ViewModelOperationFailed(ex, nameof(MainWindowViewModel), "InspectFilePaths");
        }
    }

    public bool TryPickInspectorPixel(double normalizedX, double normalizedY)
    {
        if (_eyedropperBitmap is null && !string.IsNullOrWhiteSpace(_eyedropperBitmapPath))
        {
            _eyedropperBitmap = ImageInspectionHelper.LoadWriteableBitmap(_eyedropperBitmapPath);
        }

        if (_eyedropperBitmap is null) return false;
        if (ImageInspectionHelper.TryPickPixelHex(_eyedropperBitmap, normalizedX, normalizedY, out var hex))
        {
            PickedColorHex = hex;
            return true;
        }

        return false;
    }

    public void UpdateCheckedStats()
    {
        var count = Entries.Count(e => e.IsChecked);
        CheckedCount = count;
        IsAllChecked = Entries.Count > 0 && count == Entries.Count;
        OnPropertyChanged(nameof(CheckedCountLabel));
        OnPropertyChanged(nameof(DeleteSelectedButtonLabel));
        OnPropertyChanged(nameof(HasCheckedItems));
    }

    // --- Fluent Commands ---

    [RelayCommand]
    private void ToggleCaseSensitiveSearch() => IsCaseSensitiveSearch = !IsCaseSensitiveSearch;

    [RelayCommand]
    private void ToggleQuickPinned() => IsQuickPinnedToggle = !IsQuickPinnedToggle;

    [RelayCommand]
    private void ClearSearchInput() => SearchText = string.Empty;

    [RelayCommand]
    private void ToggleQuickPreviewStrip() => IsQuickPreviewVisible = !IsQuickPreviewVisible;

    [RelayCommand]
    private void SelectQuickGroup(ClipGroupViewModel? group)
    {
        if (group is null)
        {
            SelectedQuickGroupId = null;
            SelectedQuickGroupLabel = Loc.T(LKeys.MainFluent_QuickGroupAll);
        }
        else
        {
            SelectedQuickGroupId = group.Id;
            SelectedQuickGroupLabel = Loc.F(LKeys.MainFluent_QuickGroupNamed, group.Name);
        }

        _ = RefreshAsync();
    }

    [RelayCommand]
    private void CycleSortOrder()
    {
        SelectedSortOrderIndex = (SelectedSortOrderIndex + 1) % SortOrderOptions.Count;
    }

    [RelayCommand]
    private void SelectSortOrder(string indexStr)
    {
        if (int.TryParse(indexStr, out var idx))
        {
            SelectedSortOrderIndex = Math.Clamp(idx, 0, SortOrderOptions.Count - 1);
        }
    }

    [RelayCommand]
    private void ToggleAllChecked()
    {
        var target = !IsAllChecked;
        foreach (var e in Entries)
        {
            e.IsChecked = target;
        }

        UpdateCheckedStats();
    }

    [RelayCommand]
    private void SelectInspectorTab(string tab)
    {
        InspectorTab = tab;
    }

    [RelayCommand]
    private void ToggleInspectorWordWrap() => IsInspectorWordWrap = !IsInspectorWordWrap;

    [RelayCommand]
    private void OpenSelectedUrl(ClipboardEntryViewModel? entry = null)
    {
        var target = entry ?? SelectedEntry;
        var url = target?.DetectedUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            ShowTransientStatus(Loc.T(LKeys.MainFluent_InvalidHttpUrl));
            return;
        }

        if (ShellFileHelper.OpenExternalUrl(url, out var error))
        {
            ShowTransientStatus(Loc.T(LKeys.MainFluent_OpenedInBrowser));
        }
        else if (!string.IsNullOrWhiteSpace(error))
        {
            ShowTransientStatus(error);
        }
    }

    [RelayCommand]
    private async Task CopyInspectorTextAsync()
    {
        if (SelectedEntry is null) return;
        await _historyService.CopyTransientTextAsync(SelectedEntry.FullText);
        ShowTransientStatus(Loc.T(LKeys.MainFluent_CopiedToSysClip));
    }

    [RelayCommand]
    private async Task InspectorMinifyJsonAsync()
    {
        if (SelectedEntry is null || !SelectedEntry.IsText) return;
        var minified = SpecialPasteTransformer.Transform(SelectedEntry.FullText, SpecialPasteTransform.RemoveLineFeeds);
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(SelectedEntry.FullText);
            minified = System.Text.Json.JsonSerializer.Serialize(doc.RootElement);
        }
        catch { }

        await _historyService.CopyTransientTextAsync(minified);
        ShowTransientStatus(Loc.T(LKeys.MainFluent_CopiedMinified));
    }

    [RelayCommand]
    private async Task InspectorEscapeTextAsync()
    {
        if (SelectedEntry is null || !SelectedEntry.IsText) return;
        var escaped = System.Text.Json.JsonSerializer.Serialize(SelectedEntry.FullText);
        await _historyService.CopyTransientTextAsync(escaped);
        ShowTransientStatus(Loc.T(LKeys.MainFluent_CopiedEscaped));
    }

    [RelayCommand]
    private async Task InspectorExpandTemplateAsync()
    {
        if (SelectedEntry is null || !SelectedEntry.IsText) return;
        var latestClipboardText = Entries.FirstOrDefault(e => e.IsText)?.FullText;
        var expanded = TemplateExpander.Expand(SelectedEntry.FullText, currentClipboardText: latestClipboardText);
        await _historyService.CopyTransientTextAsync(expanded);
        ShowTransientStatus(TemplateExpander.HasPlaceholders(SelectedEntry.FullText)
            ? Loc.T(LKeys.MainFluent_ExpandedTemplate)
            : Loc.T(LKeys.MainFluent_NoTemplateFound));
    }

    [RelayCommand]
    private void CompareSelectedClips()
    {
        var checkedText = Entries.Where(e => e.IsChecked && e.IsText).ToList();
        ClipboardEntryViewModel? left;
        ClipboardEntryViewModel? right;

        if (checkedText.Count >= 2)
        {
            left = checkedText[0];
            right = checkedText[1];
        }
        else if (SelectedEntry is { IsText: true })
        {
            var other = Entries.FirstOrDefault(e => e.IsText && e.Id != SelectedEntry.Id);
            if (other is null)
            {
                ShowTransientStatus(Loc.T(LKeys.MainFluent_DiffNeedTwoClips));
                return;
            }

            left = other;
            right = SelectedEntry;
        }
        else
        {
            ShowTransientStatus(Loc.T(LKeys.MainFluent_DiffSelectTwo));
            return;
        }

        var diff = TextDiffService.ComputeUnifiedDiff(
            left.FullText,
            right.FullText,
            leftLabel: $"#{left.Id} ({left.SourceApp})",
            rightLabel: $"#{right.Id} ({right.SourceApp})");

        InspectorDiffText = diff.UnifiedDiffText;
        InspectorDiffSummary = diff.SummaryLabel;
        IsInspectorDiffActive = true;
        InspectorTab = "preview";
        ShowTransientStatus(Loc.F(LKeys.MainFluent_DiffCompleted, diff.SummaryLabel));
    }

    [RelayCommand]
    private void CloseInspectorDiff()
    {
        IsInspectorDiffActive = false;
        InspectorDiffText = string.Empty;
        InspectorDiffSummary = string.Empty;
    }

    [RelayCommand]
    private void EnqueueCheckedToPasteQueue()
    {
        var targets = GetEffectiveBatchTargets();
        if (targets.Count == 0)
        {
            ShowTransientStatus(Loc.T(LKeys.MainFluent_QueueSelectFirst));
            return;
        }

        var added = _pasteQueue.EnqueueRange(targets.Select(t => new QueuedPasteItem(t.Id, t.WorkbenchDisplayTitle)));
        NotifyPasteQueueChanged();
        ShowTransientStatus(Loc.F(LKeys.MainFluent_QueueAdded, added, _pasteQueue.RemainingCount));
    }

    [RelayCommand]
    private async Task PasteNextFromQueueAsync()
    {
        var next = _pasteQueue.DequeueNext();
        NotifyPasteQueueChanged();
        if (next is null)
        {
            ShowTransientStatus(Loc.T(LKeys.MainFluent_QueueEmpty));
            return;
        }

        var entry = await _historyService.GetByIdAsync(next.EntryId);
        if (entry is null)
        {
            ShowTransientStatus(Loc.T(LKeys.MainFluent_QueueEntryMissing));
            return;
        }

        var ok = await _historyService.CopyToClipboardAsync(entry, countAsPaste: true);
        if (!ok)
        {
            ShowTransientStatus(Loc.T(LKeys.MainFluent_QueueWriteFailed));
            return;
        }

        HideAndPasteRequested?.Invoke(this, new PasteActionRequestedEventArgs(AutoPasteOnSelect));
        ShowTransientStatus(_pasteQueue.RemainingCount > 0
            ? Loc.F(LKeys.MainFluent_QueuePastedMore, next.Label, _pasteQueue.RemainingCount)
            : Loc.F(LKeys.MainFluent_QueuePastedLast, next.Label));
    }

    [RelayCommand]
    private void ClearPasteQueue()
    {
        _pasteQueue.Clear();
        NotifyPasteQueueChanged();
        ShowTransientStatus(Loc.T(LKeys.MainFluent_QueueCleared));
    }

    private void NotifyPasteQueueChanged()
    {
        OnPropertyChanged(nameof(PasteQueueRemainingCount));
        OnPropertyChanged(nameof(HasActivePasteQueue));
        OnPropertyChanged(nameof(PasteQueueButtonLabel));
    }

    [RelayCommand]
    private void ToggleImageEyedropper()
    {
        IsEyedropperActive = !IsEyedropperActive;
        if (IsEyedropperActive)
        {
            ShowTransientStatus(Loc.T(LKeys.MainFluent_EyedropperActive));
        }
    }

    [RelayCommand]
    private void InspectorImageFit()
    {
        IsInspectorImageFit = true;
        InspectorImageZoom = 1.0;
    }

    [RelayCommand]
    private void InspectorImageZoom100()
    {
        IsInspectorImageFit = false;
        InspectorImageZoom = 1.0;
        _ = EnsureFullResolutionZoomBitmapAsync(SelectedEntry);
    }

    [RelayCommand]
    private void InspectorImageZoomIn()
    {
        IsInspectorImageFit = false;
        InspectorImageZoom = Math.Min(4.0, Math.Round(InspectorImageZoom + 0.25, 2));
        _ = EnsureFullResolutionZoomBitmapAsync(SelectedEntry);
    }

    [RelayCommand]
    private void InspectorImageZoomOut()
    {
        IsInspectorImageFit = false;
        InspectorImageZoom = Math.Max(0.25, Math.Round(InspectorImageZoom - 0.25, 2));
        _ = EnsureFullResolutionZoomBitmapAsync(SelectedEntry);
    }

    private async Task EnsureFullResolutionZoomBitmapAsync(ClipboardEntryViewModel? entry)
    {
        if (entry is not { IsImage: true } || string.IsNullOrWhiteSpace(entry.FullImagePath))
        {
            return;
        }

        var fullRes = await AsyncBitmapCache.Shared.LoadAsync(entry.FullImagePath, decodeWidth: 0).ConfigureAwait(false);
        if (fullRes is null)
        {
            return;
        }

        _uiPost(() =>
        {
            if (!_disposed && ReferenceEquals(SelectedEntry, entry))
            {
                InspectorZoomBitmap = fullRes;
            }
        });
    }

    [RelayCommand]
    private async Task CopyPickedColorHexAsync()
    {
        await _historyService.CopyTransientTextAsync(PickedColorHex);
        ShowTransientStatus(Loc.F(LKeys.MainFluent_CopiedHexColor, PickedColorHex));
    }

    [RelayCommand]
    private async Task CopySelectedImageToClipboardAsync()
    {
        if (SelectedEntry is null || !SelectedEntry.IsImage) return;
        await _historyService.CopyToClipboardAsync(SelectedEntry.Model, countAsPaste: false);
        ShowTransientStatus(Loc.T(LKeys.MainFluent_CopiedImage));
    }

    [RelayCommand]
    private void SetFilePathFormatMode(string mode) => FilePathFormatMode = mode;

    [RelayCommand]
    private async Task CopyAllInspectedFilePathsAsync()
    {
        if (SelectedEntry is null || !SelectedEntry.IsFiles) return;
        var text = ImageInspectionHelper.FormatFilePaths(SelectedEntry.FilePaths, FilePathFormatMode);
        await _historyService.CopyTransientTextAsync(text);
        ShowTransientStatus(Loc.F(LKeys.MainFluent_CopiedFilePaths, SelectedEntry.FilePaths.Count));
    }

    [RelayCommand]
    private async Task CopySingleFilePathAsync(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var formatted = FilePathFormatMode switch
        {
            "unix" => path.Replace('\\', '/'),
            "quoted" => $"\"{path}\"",
            _ => path
        };
        await _historyService.CopyTransientTextAsync(formatted);
        ShowTransientStatus(Loc.T(LKeys.MainFluent_CopiedSinglePath));
    }

    [RelayCommand]
    private async Task PasteFilePathsOnlyAsync()
    {
        if (SelectedEntry is null || !SelectedEntry.IsFiles) return;
        var text = ImageInspectionHelper.FormatFilePaths(SelectedEntry.FilePaths, FilePathFormatMode);
        await _historyService.CopyTransientTextAsync(text);
        HideAndPasteRequested?.Invoke(this, new PasteActionRequestedEventArgs(AutoPasteOnSelect));
    }

    [RelayCommand]
    private void OpenSelectedFilesParentFolder()
    {
        if (SelectedEntry is null || SelectedEntry.FilePaths.Count == 0) return;
        ShellFileHelper.RevealInExplorer(SelectedEntry.FilePaths[0]);
    }

    [RelayCommand]
    private void RequestRelocateBrokenFile()
    {
        if (SelectedEntry is not null)
        {
            RelocateBrokenFileRequested?.Invoke(this, SelectedEntry);
        }
    }

    public async Task RelocateSelectedBrokenFileAsync(string newFilePath)
    {
        if (SelectedEntry is null || string.IsNullOrWhiteSpace(newFilePath)) return;
        var updatedPaths = SelectedEntry.FilePaths.Select(p =>
            string.Equals(p, FirstMissingFilePath, StringComparison.OrdinalIgnoreCase) ? newFilePath : p).ToArray();
        await _historyService.UpdateEntryFilePathsAsync(SelectedEntry.Id, updatedPaths);
        await RefreshAsync(preferredSelectedId: SelectedEntry.Id);
        ShowTransientStatus(Loc.T(LKeys.MainFluent_RelocatedFile));
    }

    [RelayCommand]
    private void SearchAllHistoryFromEmptyState()
    {
        ActiveNavKey = "all";
        QuickChipFilter = "all";
        IsQuickPinnedToggle = false;
        SelectedQuickGroupId = null;
        SelectedQuickGroupLabel = Loc.T(LKeys.MainFluent_QuickGroupAll);
        NotifyNavProperties();
        _ = RefreshAsync();
    }

    [RelayCommand]
    private void ClearAllFiltersFromEmptyState()
    {
        SearchText = string.Empty;
        SearchMatchMode = SearchMatchMode.Contains;
        IsCaseSensitiveSearch = false;
        IsQuickPinnedToggle = false;
        ActiveNavKey = "all";
        QuickChipFilter = "all";
        SelectedQuickGroupId = null;
        SelectedQuickGroupLabel = Loc.T(LKeys.MainFluent_QuickGroupAll);
        NotifyNavProperties();
        _ = RefreshAsync();
    }

    [RelayCommand]
    private void ToggleMonitoringCapture()
    {
        if (IsTemporarilyPaused)
        {
            _historyService.ResumeTemporaryPause();
            IsTemporarilyPaused = false;
            IsCaptureEnabled = true;
            ShowTransientStatus(Loc.T(LKeys.MainFluent_MonitoringResumed));
        }
        else
        {
            IsCaptureEnabled = !IsCaptureEnabled;
            ShowTransientStatus(IsCaptureEnabled
                ? Loc.T(LKeys.MainFluent_MonitoringEnabled)
                : Loc.T(LKeys.TrayPopover_MonitoringPaused));
        }

        OnPropertyChanged(nameof(MonitoringToggleLabel));
        OnPropertyChanged(nameof(TrayStatusHeaderTitle));
        OnPropertyChanged(nameof(TrayPauseButtonLabel));
        OnPropertyChanged(nameof(QuickPasteFooterStatus));
    }

    [RelayCommand]
    private async Task MergePasteCheckedAsync()
    {
        var targets = GetEffectiveBatchTargets();
        if (targets.Count == 0)
        {
            ShowTransientStatus(Loc.T(LKeys.MainFluent_MergeSelectFirst));
            return;
        }

        var merged = string.Join(Environment.NewLine, targets.Select(e => e.FullText));
        await _historyService.CopyTransientTextAsync(merged);
        HideAndPasteRequested?.Invoke(this, new PasteActionRequestedEventArgs(AutoPasteOnSelect));
        ShowTransientStatus(Loc.F(LKeys.MainFluent_MergedClips, targets.Count));
    }

    [RelayCommand]
    private async Task DeleteCheckedOrSelectedAsync()
    {
        var targets = GetEffectiveBatchTargets();
        if (targets.Count == 0) return;
        var ids = targets.Select(e => e.Id).ToArray();
        var snapshots = await _historyService.BatchDeleteWithUndoAsync(ids);
        if (snapshots.Count > 0)
        {
            ShowUndoBanner(snapshots, Loc.F(LKeys.MainFluent_DeletedCount, snapshots.Count));
        }

        await RefreshAsync();
    }

    [RelayCommand]
    private async Task AssignCheckedToGroupAsync(ClipGroupViewModel? group)
    {
        var targets = GetEffectiveBatchTargets();
        if (targets.Count == 0) return;
        await _historyService.BatchAssignGroupAsync(targets.Select(t => t.Id), group?.Id);
        await RefreshAsync(preferredSelectedId: SelectedEntry?.Id);
        ShowTransientStatus(group is null
            ? Loc.F(LKeys.MainFluent_MovedOutGroup, targets.Count)
            : Loc.F(LKeys.MainFluent_MovedIntoGroup, targets.Count, group.Name));
    }

    [RelayCommand]
    private void ExportCheckedOrSelected()
    {
        var targets = GetEffectiveBatchTargets();
        if (targets.Count == 0) return;
        ExportSelectedRequested?.Invoke(this, targets.Select(t => t.Id).ToArray());
    }

    [RelayCommand]
    private async Task ClearUnpinnedDirectAsync()
    {
        var deleted = await _historyService.ClearUnpinnedAsync();
        await RefreshAsync();
        ShowTransientStatus(Loc.F(LKeys.MainFluent_ClearedUnpinnedDirect, deleted));
    }

    [RelayCommand]
    private void ToggleSidebarNewGroup()
    {
        IsSidebarNewGroupOpen = !IsSidebarNewGroupOpen;
        SidebarNewGroupName = string.Empty;
    }

    [RelayCommand]
    private async Task CreateSidebarGroupAsync()
    {
        var name = SidebarNewGroupName?.Trim();
        if (string.IsNullOrWhiteSpace(name)) return;
        var created = await _historyService.CreateGroupAsync(name, Loc.T(LKeys.Editor_CustomGroupDesc));
        SidebarNewGroupName = string.Empty;
        IsSidebarNewGroupOpen = false;
        await RefreshAsync();
        ShowTransientStatus(Loc.F(LKeys.MainFluent_CreatedGroup, created.Name));
    }

    public bool IsHoverBubblePreviewEnabled => _historyService.CurrentSettings.HoverBubblePreviewEnabled;

    [ObservableProperty] private bool _isSidebarRenameGroupOpen;
    [ObservableProperty] private long _renamingGroupId;
    [ObservableProperty] private string _renamingGroupName = string.Empty;

    [RelayCommand]
    private void BeginRenameSidebarGroup(ClipGroupViewModel? group)
    {
        if (group is null || group.Id <= 0) return;
        IsSidebarNewGroupOpen = false;
        RenamingGroupId = group.Id;
        RenamingGroupName = group.Name;
        IsSidebarRenameGroupOpen = true;
    }

    [RelayCommand]
    private void CancelRenameSidebarGroup()
    {
        IsSidebarRenameGroupOpen = false;
        RenamingGroupId = 0;
        RenamingGroupName = string.Empty;
    }

    [RelayCommand]
    private async Task CommitRenameSidebarGroupAsync()
    {
        var name = RenamingGroupName?.Trim();
        if (RenamingGroupId <= 0 || string.IsNullOrWhiteSpace(name)) return;
        await _historyService.RenameGroupAsync(RenamingGroupId, name);
        IsSidebarRenameGroupOpen = false;
        RenamingGroupId = 0;
        RenamingGroupName = string.Empty;
        await RefreshAsync();
        ShowTransientStatus(Loc.F(LKeys.MainFluent_RenamedGroup, name));
    }

    [RelayCommand]
    private async Task DeleteSidebarGroupAsync(ClipGroupViewModel? group)
    {
        if (group is null || group.Id <= 0) return;
        await _historyService.DeleteGroupAsync(group.Id);
        if (ActiveNavKey == $"group:{group.Id}")
        {
            SelectNav("all");
        }
        else
        {
            await RefreshAsync();
        }

        ShowTransientStatus(Loc.F(LKeys.MainFluent_DeletedGroupQuoted, group.Name));
    }

    private async Task<ClipboardEntry?> QueryTrueLatestEntryAsync()
    {
        var items = await _historyService.QueryAsync(new ClipboardQuery
        {
            SortOrder = ClipboardSortOrder.RecentUsed,
            IgnorePinnedPriority = true,
            Limit = 1
        });
        return items.FirstOrDefault();
    }

    [RelayCommand]
    private async Task SendLatestClipToLanPeerAsync(LanPeer? peer)
    {
        _ = await SendLatestClipToLanPeerWithResultAsync(peer);
    }

    public async Task<(bool Succeeded, string Message)> SendLatestClipToLanPeerWithResultAsync(LanPeer? peer)
    {
        if (peer is null || _lanSyncService is null)
        {
            return (false, Loc.T(LKeys.TrayPopover_LanNotReady));
        }

        if (!peer.CanSendFromTray)
        {
            var reason = !peer.IsEnabled
                ? Loc.T(LKeys.TrayPopover_PeerDisabled)
                : (peer.Direction == LanSyncDirection.ReceiveOnly
                    ? Loc.T(LKeys.TrayPopover_PeerReceiveOnly)
                    : Loc.T(LKeys.TrayPopover_PeerOffline));
            var blockedMsg = Loc.F(LKeys.TrayPopover_CannotSendToPeer, peer.DeviceName, reason);
            ShowTransientStatus(blockedMsg);
            return (false, blockedMsg);
        }

        var latest = await QueryTrueLatestEntryAsync();
        if (latest is null)
        {
            var emptyMsg = Loc.T(LKeys.TrayPopover_NoClipToSend);
            ShowTransientStatus(emptyMsg);
            return (false, emptyMsg);
        }

        var (ok, errCode, errMsg) = await _lanSyncService.SendClipToPeerAsync(peer, latest);
        var msg = ok
            ? Loc.F(LKeys.TrayPopover_SentToPeerOk, peer.DeviceName)
            : Loc.F(LKeys.TrayPopover_SendFailed, errCode ?? string.Empty, errMsg ?? string.Empty);
        ShowTransientStatus(msg);
        return (ok, msg);
    }

    [RelayCommand]
    private async Task SendEntryToLanPeerAsync(LanPeer? peer)
    {
        if (peer is null || SelectedEntry is null || _lanSyncService is null) return;
        var (ok, errCode, errMsg) = await _lanSyncService.SendClipToPeerAsync(peer, SelectedEntry.Model);
        ShowTransientStatus(ok
            ? Loc.F(LKeys.MainFluent_SentEntryPeer, peer.DeviceName)
            : Loc.F(LKeys.TrayPopover_SendFailed, errCode ?? string.Empty, errMsg ?? string.Empty));
    }

    [RelayCommand]
    private async Task BroadcastLatestClipToAllPeersAsync()
    {
        _ = await BroadcastLatestClipWithResultAsync();
    }

    public async Task<(bool Succeeded, string Message)> BroadcastLatestClipWithResultAsync()
    {
        if (_lanSyncService is null)
        {
            return (false, Loc.T(LKeys.TrayPopover_LanNotReady));
        }

        if (!IsLanSyncActive)
        {
            var disabledMsg = Loc.T(LKeys.TrayPopover_LanDisabledHint);
            ShowTransientStatus(disabledMsg);
            return (false, disabledMsg);
        }

        var latest = await QueryTrueLatestEntryAsync();
        if (latest is null)
        {
            var emptyMsg = Loc.T(LKeys.TrayPopover_NoClipToBroadcast);
            ShowTransientStatus(emptyMsg);
            return (false, emptyMsg);
        }

        var (sent, failed) = await _lanSyncService.BroadcastClipAsync(latest);
        var msg = sent > 0
            ? (failed > 0
                ? Loc.F(LKeys.TrayPopover_BroadcastOkWithFailed, sent, failed)
                : Loc.F(LKeys.TrayPopover_BroadcastOk, sent))
            : Loc.T(LKeys.TrayPopover_BroadcastNone);
        ShowTransientStatus(msg);
        return (sent > 0, msg);
    }

    [RelayCommand]
    private async Task RetryActiveLanErrorAsync()
    {
        if (_lanSyncService is null || ActiveLanSyncError is null) return;

        if (IsActiveLanErrorPortBind)
        {
            var s = _historyService.CurrentSettings;
            if (!s.LanSyncEnabled)
            {
                ActiveLanSyncError = null;
                return;
            }

            await _lanSyncService.StartAsync(s.LanSyncPort, s.LanSyncSharedKey, s.LanDeviceName);
            await RefreshLanPeersAsync();
            if (_lanSyncService.IsRunning)
            {
                ActiveLanSyncError = null;
                ShowTransientStatus(Loc.F(LKeys.MainFluent_LanListenStarted, _lanSyncService.ListenPort));
            }
            else
            {
                ShowTransientStatus(_lanSyncService.LastError?.ErrorMessage ?? Loc.F(LKeys.MainFluent_LanPortStillBlocked, s.LanSyncPort));
            }

            return;
        }

        var peer = LanPeers.FirstOrDefault(p => p.Id == ActiveLanSyncError.PeerId);
        if (peer is null) return;
        var effectiveKey = string.IsNullOrWhiteSpace(peer.SharedKey)
            ? _historyService.CurrentSettings.LanSyncSharedKey
            : peer.SharedKey;
        var res = await _lanSyncService.TestHandshakeAsync(peer.Host, peer.Port, effectiveKey);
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
            ActiveLanSyncError = null;
            ShowTransientStatus(Loc.F(LKeys.MainFluent_LanReconnected, peer.DeviceName));
        }
        else
        {
            ShowTransientStatus(Loc.F(LKeys.MainFluent_LanReconnectFailed, res.ErrorCode ?? string.Empty, res.ErrorMessage ?? string.Empty));
        }
    }

    // --- Window / Modal Dispatch Commands ---

    [RelayCommand]
    private void RequestOpenWorkbenchWindow() => OpenWorkbenchWindowRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void RequestOpenQuickPasteWindow() => OpenQuickPasteWindowRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void RequestOpenSettingsWindow(string? tabKey = null) => OpenSettingsWindowRequested?.Invoke(this, tabKey);

    [RelayCommand]
    private void OpenAppearanceTypographySettings() =>
        OpenSettingsWindowRequested?.Invoke(this, "appearance:card_appearance_typography");

    private void SyncQuickTypographyFromSettings(AppSettings s)
    {
        int effectiveList;
        int effectiveMono;
        ListRowDensity effectiveDensity;
        int effectiveSummaryLines;

        lock (_timerLock)
        {
            effectiveList = _pendingQuickListFontSize ?? Math.Clamp(s.ListFontSize, AppSettings.MinListFontSize, AppSettings.MaxListFontSize);
            effectiveMono = _pendingQuickMonoFontSize ?? Math.Clamp(s.MonoFontSize, AppSettings.MinMonoFontSize, AppSettings.MaxMonoFontSize);
            effectiveDensity = _pendingQuickRowDensity ?? s.RowDensity;
            effectiveSummaryLines = _pendingQuickSummaryMaxLines ?? Math.Clamp(
                s.QuickPasteSummaryMaxLines,
                AppSettings.MinQuickPasteSummaryMaxLines,
                AppSettings.MaxQuickPasteSummaryMaxLines);
        }

        QuickListFontSize = effectiveList;
        QuickMonoFontSize = effectiveMono;
        QuickRowDensity = effectiveDensity;
        QuickSummaryMaxLines = effectiveSummaryLines;
    }

    public bool AdjustTypographyZoom(int delta)
    {
        if (delta == 0 || _disposed)
        {
            return false;
        }

        var nextList = Math.Clamp(QuickListFontSize + delta, AppSettings.MinListFontSize, AppSettings.MaxListFontSize);
        var nextMono = Math.Clamp(QuickMonoFontSize + delta, AppSettings.MinMonoFontSize, AppSettings.MaxMonoFontSize);

        if (nextList == QuickListFontSize && nextMono == QuickMonoFontSize)
        {
            ShowTransientStatus(delta > 0
                ? Loc.F(LKeys.MainFluent_MaxFontReached, AppSettings.MaxListFontSize)
                : Loc.F(LKeys.MainFluent_MinFontReached, AppSettings.MinListFontSize));
            return false;
        }

        ApplyQuickTypographyChange(
            listFontSize: nextList,
            monoFontSize: nextMono,
            rowDensity: null,
            summaryMaxLines: null,
            toastMessage: Loc.F(LKeys.MainFluent_FontZoomChanged, nextList, nextMono));
        return true;
    }

    [RelayCommand]
    public void ResetQuickTypographyZoom()
    {
        if (_disposed) return;

        ApplyQuickTypographyChange(
            listFontSize: AppSettings.DefaultListFontSize,
            monoFontSize: AppSettings.DefaultMonoFontSize,
            rowDensity: null,
            summaryMaxLines: null,
            toastMessage: Loc.F(LKeys.MainFluent_FontZoomReset, AppSettings.DefaultListFontSize, AppSettings.DefaultMonoFontSize));
    }

    [RelayCommand]
    private void DecreaseQuickListFontSize()
    {
        if (_disposed) return;
        var next = Math.Max(AppSettings.MinListFontSize, QuickListFontSize - 1);
        if (next == QuickListFontSize) return;
        ApplyQuickTypographyChange(next, null, null, null, Loc.F(LKeys.MainFluent_ListFontToast, next));
    }

    [RelayCommand]
    private void IncreaseQuickListFontSize()
    {
        if (_disposed) return;
        var next = Math.Min(AppSettings.MaxListFontSize, QuickListFontSize + 1);
        if (next == QuickListFontSize) return;
        ApplyQuickTypographyChange(next, null, null, null, Loc.F(LKeys.MainFluent_ListFontToast, next));
    }

    [RelayCommand]
    private void DecreaseQuickMonoFontSize()
    {
        if (_disposed) return;
        var next = Math.Max(AppSettings.MinMonoFontSize, QuickMonoFontSize - 1);
        if (next == QuickMonoFontSize) return;
        ApplyQuickTypographyChange(null, next, null, null, Loc.F(LKeys.MainFluent_CodeFontToast, next));
    }

    [RelayCommand]
    private void IncreaseQuickMonoFontSize()
    {
        if (_disposed) return;
        var next = Math.Min(AppSettings.MaxMonoFontSize, QuickMonoFontSize + 1);
        if (next == QuickMonoFontSize) return;
        ApplyQuickTypographyChange(null, next, null, null, Loc.F(LKeys.MainFluent_CodeFontToast, next));
    }

    [RelayCommand]
    private void SetQuickRowDensity(string? density)
    {
        if (_disposed) return;
        var target = density?.Trim().ToLowerInvariant() switch
        {
            "compact" => ListRowDensity.Compact,
            "comfortable" => ListRowDensity.Comfortable,
            _ => ListRowDensity.Standard
        };
        var label = target switch
        {
            ListRowDensity.Compact => Loc.T(LKeys.Settings_Appearance_DensityCompact),
            ListRowDensity.Comfortable => Loc.T(LKeys.Settings_Appearance_DensityComfortable),
            _ => Loc.T(LKeys.Settings_Appearance_DensityStandard)
        };
        ApplyQuickTypographyChange(null, null, target, null, Loc.F(LKeys.MainFluent_DensitySwitched, label));
    }

    [RelayCommand]
    private void SetQuickSummaryMaxLines(string? linesStr)
    {
        if (_disposed || !int.TryParse(linesStr, out var parsed)) return;
        var clamped = Math.Clamp(
            parsed,
            AppSettings.MinQuickPasteSummaryMaxLines,
            AppSettings.MaxQuickPasteSummaryMaxLines);
        ApplyQuickTypographyChange(null, null, null, clamped, Loc.F(LKeys.MainFluent_SummaryLinesSwitched, clamped));
    }

    private void ApplyQuickTypographyChange(
        int? listFontSize,
        int? monoFontSize,
        ListRowDensity? rowDensity,
        int? summaryMaxLines,
        string toastMessage)
    {
        AppSettings previewSettings;
        lock (_timerLock)
        {
            if (_disposed) return;

            if (listFontSize.HasValue)
            {
                _pendingQuickListFontSize = Math.Clamp(listFontSize.Value, AppSettings.MinListFontSize, AppSettings.MaxListFontSize);
            }

            if (monoFontSize.HasValue)
            {
                _pendingQuickMonoFontSize = Math.Clamp(monoFontSize.Value, AppSettings.MinMonoFontSize, AppSettings.MaxMonoFontSize);
            }

            if (rowDensity.HasValue)
            {
                _pendingQuickRowDensity = rowDensity.Value;
            }

            if (summaryMaxLines.HasValue)
            {
                _pendingQuickSummaryMaxLines = Math.Clamp(
                    summaryMaxLines.Value,
                    AppSettings.MinQuickPasteSummaryMaxLines,
                    AppSettings.MaxQuickPasteSummaryMaxLines);
            }

            previewSettings = BuildMergedPendingTypographySettings(_historyService.CurrentSettings);

            var nextVersion = ++_typographySaveVersion;
            _typographySaveTimer?.Dispose();
            _typographySaveTimer = _timeProvider.CreateTimer(
                OnTypographySaveTimerTick,
                nextVersion,
                TimeSpan.FromMilliseconds(TypographySaveDebounceMs),
                Timeout.InfiniteTimeSpan);
        }

        QuickListFontSize = previewSettings.ListFontSize;
        QuickMonoFontSize = previewSettings.MonoFontSize;
        QuickRowDensity = previewSettings.RowDensity;
        QuickSummaryMaxLines = previewSettings.QuickPasteSummaryMaxLines;

        if (summaryMaxLines.HasValue)
        {
            foreach (var entryVm in Entries)
            {
                entryVm.UpdateQuickPasteSummaryLines(previewSettings.QuickPasteSummaryMaxLines);
            }

            foreach (var entryVm in RecentTop4Entries)
            {
                entryVm.UpdateQuickPasteSummaryLines(previewSettings.QuickPasteSummaryMaxLines);
            }
        }

        ThemeAppearanceService.ApplyAll(previewSettings);
        ShowTransientStatus(toastMessage);
    }

    private AppSettings BuildMergedPendingTypographySettings(AppSettings baseSettings)
    {
        return AppSettingsSanitizer.Sanitize(baseSettings with
        {
            ListFontSize = _pendingQuickListFontSize ?? baseSettings.ListFontSize,
            MonoFontSize = _pendingQuickMonoFontSize ?? baseSettings.MonoFontSize,
            RowDensity = _pendingQuickRowDensity ?? baseSettings.RowDensity,
            QuickPasteSummaryMaxLines = _pendingQuickSummaryMaxLines ?? baseSettings.QuickPasteSummaryMaxLines
        });
    }

    private void OnTypographySaveTimerTick(object? state)
    {
        if (state is not long version) return;

        AppSettings? toPersist = null;
        lock (_timerLock)
        {
            if (_disposed || _typographySaveVersion != version)
            {
                return;
            }

            _typographySaveTimer?.Dispose();
            _typographySaveTimer = null;

            if (_pendingQuickListFontSize is null &&
                _pendingQuickMonoFontSize is null &&
                _pendingQuickRowDensity is null &&
                _pendingQuickSummaryMaxLines is null)
            {
                return;
            }

            toPersist = BuildMergedPendingTypographySettings(_historyService.CurrentSettings);
            _pendingQuickListFontSize = null;
            _pendingQuickMonoFontSize = null;
            _pendingQuickRowDensity = null;
            _pendingQuickSummaryMaxLines = null;
        }

        if (toPersist is not null)
        {
            _lastTypographyPersistTask = PersistQuickTypographyAsync(toPersist);
        }
    }

    private async Task PersistQuickTypographyAsync(AppSettings updated)
    {
        try
        {
            await _historyService.UpdateSettingsAsync(updated).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<MainWindowViewModel>().ViewModelOperationFailed(ex, nameof(MainWindowViewModel), "PersistQuickTypographyAsync");
        }
    }

    internal Task WaitForPendingTypographyPersistAsync() => _lastTypographyPersistTask;

    [RelayCommand]
    private void RequestNewClipEditor() => OpenClipEditorRequested?.Invoke(this, null);

    [RelayCommand]
    private void RequestEditClipModal(ClipboardEntryViewModel? entry)
    {
        var target = entry ?? SelectedEntry;
        if (target is null) return;
        OpenClipEditorRequested?.Invoke(this, target.Model);
    }

    [RelayCommand]
    private void RequestOpenLightbox(ClipboardEntryViewModel? entry)
    {
        var target = entry ?? (SelectedEntry is { IsImage: true } ? SelectedEntry : QuickPreviewImageEntry);
        if (target is null || !target.IsImage) return;
        OpenLightboxRequested?.Invoke(this, target);
    }

    [RelayCommand]
    private void RequestOpenLanPairing() => OpenLanPairingRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void RequestOpenOnboarding() => OpenOnboardingRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void RequestOpenAbout() => OpenAboutRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private async Task PasteLatestPlainTextAsync()
    {
        await ExecuteLatestPlainTextAsync(allowAutoPaste: true);
    }

    [RelayCommand]
    private async Task CopyLatestPlainTextAsync()
    {
        await ExecuteLatestPlainTextAsync(allowAutoPaste: false);
    }

    public async Task<bool> ExecuteLatestPlainTextAsync(bool allowAutoPaste, nint? explicitTargetHwnd = null)
    {
        var latest = await QueryTrueLatestEntryAsync();
        if (latest is null)
        {
            ShowTransientStatus(Loc.T(LKeys.TrayPopover_HistoryEmpty));
            return false;
        }

        var ok = await _historyService.CopyToClipboardAsync(
            latest,
            countAsPaste: allowAutoPaste,
            forcePlainText: true);
        if (!ok)
        {
            ShowTransientStatus(Loc.T(LKeys.TrayPopover_PlainCopyFailed));
            return false;
        }

        var shouldAutoPaste = allowAutoPaste && _historyService.CurrentSettings.AutoPasteOnSelect;
        if (shouldAutoPaste)
        {
            ShowTransientStatus(Loc.T(LKeys.MainFluent_PastedLatestPlain));
            HideAndPasteRequested?.Invoke(
                this,
                new PasteActionRequestedEventArgs(
                    autoPaste: true,
                    targetWindowHandle: explicitTargetHwnd,
                    useLastExternalForeground: !explicitTargetHwnd.HasValue));
        }
        else
        {
            ShowTransientStatus(Loc.T(LKeys.MainFluent_CopiedLatestPlain));
        }

        return true;
    }

    [RelayCommand]
    private async Task PasteAndMoveToTopAsync(ClipboardEntryViewModel? entry)
    {
        var target = entry ?? SelectedEntry;
        if (target is null) return;
        SelectedEntry = target;
        await PasteSelectedCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private async Task PasteWithTrailingNewlineAsync(ClipboardEntryViewModel? entry)
    {
        var target = entry ?? SelectedEntry;
        if (target is null) return;
        SelectedEntry = target;
        await SpecialPasteCommand.ExecuteAsync(SpecialPasteTransform.AppendOneLineFeed.ToString());
    }

    private List<ClipboardEntryViewModel> GetEffectiveBatchTargets()
    {
        var checkedItems = Entries.Where(e => e.IsChecked).ToList();
        if (checkedItems.Count > 0) return checkedItems;
        if (SelectedEntries.Count > 0) return SelectedEntries.ToList();
        if (SelectedEntry is not null) return [SelectedEntry];
        return new List<ClipboardEntryViewModel>();
    }

    private void RebuildInspectorFormatsList(ClipboardEntryViewModel? entry)
    {
        InspectorFormatsList.Clear();
        if (entry is null) return;

        if (entry.IsText)
        {
            InspectorFormatsList.Add(new FormatListRow("CF_UNICODETEXT", Loc.T(LKeys.MainFluent_FmtUnicodeDesc), entry.SizeLabel));
            foreach (var fmt in entry.Model.AvailableFormats)
            {
                InspectorFormatsList.Add(new FormatListRow(fmt, Loc.T(LKeys.MainFluent_FmtRichDesc), Loc.T(LKeys.MainFluent_FmtCached)));
            }
        }
        else if (entry.IsImage)
        {
            InspectorFormatsList.Add(new FormatListRow(
                "PNG / CF_DIB",
                $"{entry.ImageDimensionsLabel ?? Loc.T(LKeys.MainFluent_FmtBitmapFallback)} · 32-bit RGBA",
                entry.SizeLabel));
        }
        else if (entry.IsFiles)
        {
            InspectorFormatsList.Add(new FormatListRow(
                "CF_HDROP",
                Loc.F(LKeys.MainFluent_FmtFilesDesc, entry.FilePaths.Count),
                FileTotalSizeLabel));
        }
    }

    private void RefreshFluentLocalization()
    {
        SelectedQuickGroupLabel = SelectedQuickGroupId is null
            ? Loc.T(LKeys.MainFluent_QuickGroupAll)
            : Loc.F(LKeys.MainFluent_QuickGroupNamed, Groups.FirstOrDefault(g => g.Id == SelectedQuickGroupId)?.Name ?? string.Empty);

        if (_lastFileValidCount.HasValue && _lastFileTotalCount.HasValue && _lastFileTotalSizeBytes.HasValue)
        {
            FileValidityBadge = Loc.F(LKeys.MainFluent_FileValidity, _lastFileValidCount.Value, _lastFileTotalCount.Value);
            FileTotalSizeLabel = Loc.F(LKeys.MainFluent_FileTotalSize, _lastFileTotalCount.Value, ImageInspectionHelper.FormatBytes(_lastFileTotalSizeBytes.Value));
        }
        else if (_lastFileTotalCount.HasValue)
        {
            FileValidityBadge = Loc.T(LKeys.MainFluent_CheckingPaths);
            FileTotalSizeLabel = Loc.F(LKeys.MainFluent_FileCountOnly, _lastFileTotalCount.Value);
        }
        else
        {
            FileValidityBadge = Loc.F(LKeys.MainFluent_FileValidity, 0, 0);
            FileTotalSizeLabel = Loc.F(LKeys.MainFluent_FileTotalSize, 0, "0 B");
        }

        RebuildInspectorFormatsList(SelectedEntry);

        OnPropertyChanged(nameof(SortOrderOptions));
        OnPropertyChanged(nameof(CurrentSortLabel));
        OnPropertyChanged(nameof(CheckedCountLabel));
        OnPropertyChanged(nameof(DeleteSelectedButtonLabel));
        OnPropertyChanged(nameof(WorkbenchSubtitlePill));
        OnPropertyChanged(nameof(MonitoringToggleLabel));
        OnPropertyChanged(nameof(TrayStatusHeaderTitle));
        OnPropertyChanged(nameof(TrayStatusHeaderSubtitle));
        OnPropertyChanged(nameof(TrayPauseButtonLabel));
        OnPropertyChanged(nameof(TrayLanMenuLabel));
        OnPropertyChanged(nameof(QuickPasteAllChipLabel));
        OnPropertyChanged(nameof(QuickPastePinnedChipLabel));
        OnPropertyChanged(nameof(QuickPasteMatchHint));
        OnPropertyChanged(nameof(QuickPasteFooterStatus));
        OnPropertyChanged(nameof(QuickPasteTextPreviewTitle));
        OnPropertyChanged(nameof(QuickPasteImagePreviewTitle));
        OnPropertyChanged(nameof(PasteQueueButtonLabel));
        OnPropertyChanged(nameof(ImageCompressionStatusLabel));
        OnPropertyChanged(nameof(SearchNoMatchDiagnostic));
        OnPropertyChanged(nameof(LanErrorCardHeadline));
        OnPropertyChanged(nameof(LanErrorEndpointPrefix));
        OnPropertyChanged(nameof(LanErrorStatusLine));
        OnPropertyChanged(nameof(LanErrorSecondaryActionLabel));
        OnPropertyChanged(nameof(LanErrorPrimaryActionLabel));
        OnPropertyChanged(nameof(LanListenPortBadge));
        OnPropertyChanged(nameof(LanSidebarBadgeText));
    }

    private void NotifyFluentAfterRefresh(ClipboardStats stats)
    {
        TodayCount = stats.TodayCount;
        LanReceivedCount = stats.LanReceivedCount;
        UpdateCheckedStats();
        QuickPreviewImageEntry = SelectedEntry is { IsImage: true }
            ? SelectedEntry
            : Entries.FirstOrDefault(e => e.IsImage);

        OnPropertyChanged(nameof(WorkbenchSubtitlePill));
        OnPropertyChanged(nameof(TrayStatusHeaderTitle));
        OnPropertyChanged(nameof(TrayStatusHeaderSubtitle));
        OnPropertyChanged(nameof(TrayPauseButtonLabel));
        OnPropertyChanged(nameof(MonitoringToggleLabel));
        OnPropertyChanged(nameof(QuickPasteFooterStatus));
        OnPropertyChanged(nameof(QuickPasteAllChipLabel));
        OnPropertyChanged(nameof(QuickPastePinnedChipLabel));
        OnPropertyChanged(nameof(QuickPasteMatchHint));
        OnPropertyChanged(nameof(QuickPasteTitleHotkey));
        OnPropertyChanged(nameof(TrayQuickPasteHotkeyDisplay));
        OnPropertyChanged(nameof(WorkbenchHotkeyDisplay));
        OnPropertyChanged(nameof(PlainTextHotkeyDisplay));
        OnPropertyChanged(nameof(ShowSearchNoMatchState));
        OnPropertyChanged(nameof(ShowEmptyLibraryState));
        OnPropertyChanged(nameof(SearchNoMatchDiagnostic));
        OnPropertyChanged(nameof(IsNavToday));
        OnPropertyChanged(nameof(IsNavLan));
        OnPropertyChanged(nameof(IsNavFiles));
        OnPropertyChanged(nameof(IsNavLink));
        OnPropertyChanged(nameof(IsNavLatex));
        OnPropertyChanged(nameof(IsChipFiles));
        OnPropertyChanged(nameof(IsChipLink));
        OnPropertyChanged(nameof(IsChipLatex));
    }
}
