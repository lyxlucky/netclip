using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Localization;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.App.ViewModels;

public sealed partial class SettingsViewModel
{
    // --- Tab 2: Hotkeys & Shortcuts (Screen 20/21) ---
    [ObservableProperty] private string _hotkeyPreset = "NetClip";

    public IReadOnlyList<LocalizedOption> HotkeyPresetOptions { get; } =
    [
        new(LKeys.Settings_Hotkeys_PresetNetClip),
        new(LKeys.Settings_Hotkeys_PresetDitto),
        new(LKeys.Settings_Hotkeys_PresetCustom)
    ];

    [ObservableProperty] private int _selectedHotkeyPresetIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowQuickPasteHotkeyRow))]
    [NotifyPropertyChangedFor(nameof(ShowWorkbenchHotkeyRow))]
    [NotifyPropertyChangedFor(nameof(ShowPlainTextHotkeyRow))]
    [NotifyPropertyChangedFor(nameof(ShowPauseHotkeyRow))]
    [NotifyPropertyChangedFor(nameof(ShowInWindowQuickRangeRow))]
    [NotifyPropertyChangedFor(nameof(ShowInWindowPlainPasteRow))]
    [NotifyPropertyChangedFor(nameof(ShowInWindowLightboxRow))]
    [NotifyPropertyChangedFor(nameof(ShowInWindowMergePasteRow))]
    [NotifyPropertyChangedFor(nameof(ShowInWindowPinRow))]
    [NotifyPropertyChangedFor(nameof(ShowGlobalHotkeysSection))]
    [NotifyPropertyChangedFor(nameof(ShowInWindowHotkeysSection))]
    [NotifyPropertyChangedFor(nameof(IsHotkeySearchEmpty))]
    private string _hotkeySearchText = string.Empty;

    public bool ShowQuickPasteHotkeyRow => MatchesHotkeyFilter("呼出快捷粘贴弹窗 quick paste", QuickPasteHotkey);
    public bool ShowWorkbenchHotkeyRow => MatchesHotkeyFilter("打开完整管理与预览主窗口 workbench", WorkbenchHotkey);
    public bool ShowPlainTextHotkeyRow => MatchesHotkeyFilter("纯文本粘贴最近一次剪辑 plain text", PlainTextHotkey);
    public bool ShowPauseHotkeyRow => MatchesHotkeyFilter("全局暂停 恢复剪贴板监听 pause", PauseCaptureHotkey);
    public bool ShowInWindowQuickRangeRow => MatchesHotkeyFilter("快速粘贴列表第 1 9 项 数字键 quick paste range", InWindowQuickRange);
    public bool ShowInWindowPlainPasteRow => MatchesHotkeyFilter("以纯文本格式粘贴当前选中项 plain paste", InWindowPlainPaste);
    public bool ShowInWindowLightboxRow => MatchesHotkeyFilter("图片大图预览 唤起内置 OCR lightbox", InWindowLightbox);
    public bool ShowInWindowMergePasteRow => MatchesHotkeyFilter("合并粘贴多选条目 merge paste", InWindowMergePaste);
    public bool ShowInWindowPinRow => MatchesHotkeyFilter("置顶 取消置顶当前条目 pin", InWindowPin);
    public bool ShowGlobalHotkeysSection => ShowQuickPasteHotkeyRow || ShowWorkbenchHotkeyRow || ShowPlainTextHotkeyRow || ShowPauseHotkeyRow;
    public bool ShowInWindowHotkeysSection => ShowInWindowQuickRangeRow || ShowInWindowPlainPasteRow || ShowInWindowLightboxRow || ShowInWindowMergePasteRow || ShowInWindowPinRow;
    public bool IsHotkeySearchEmpty => !ShowGlobalHotkeysSection && !ShowInWindowHotkeysSection;

    [RelayCommand]
    private void ClearHotkeySearch() => HotkeySearchText = string.Empty;

    private bool MatchesHotkeyFilter(string label, string gesture)
    {
        if (string.IsNullOrWhiteSpace(HotkeySearchText)) return true;
        var q = HotkeySearchText.Trim();
        var compact = gesture.Replace(" ", string.Empty);
        return label.Contains(q, StringComparison.OrdinalIgnoreCase) ||
               gesture.Contains(q, StringComparison.OrdinalIgnoreCase) ||
               compact.Contains(q.Replace(" ", string.Empty), StringComparison.OrdinalIgnoreCase);
    }

    [ObservableProperty] private string _quickPasteHotkey = "Ctrl+~";
    [ObservableProperty] private string _workbenchHotkey = "Ctrl+Alt+V";
    [ObservableProperty] private string _plainTextHotkey = "Ctrl+Shift+V";
    [ObservableProperty] private string _pauseCaptureHotkey = "Ctrl+Shift+P";
    [ObservableProperty] private string _inWindowQuickRange = HotkeyParser.QuickPasteRangeCtrl;
    [ObservableProperty] private int _selectedInWindowQuickRangeIndex;
    private bool _isSyncingQuickRange;

    public IReadOnlyList<LocalizedOption> QuickPasteRangeOptions { get; } =
    [
        LocalizedOption.FromLiteral("Ctrl + 1 .. 9"),
        LocalizedOption.FromLiteral("Alt + 1 .. 9"),
        LocalizedOption.FromLiteral("Ctrl + Alt + 1 .. 9"),
        new(LKeys.Settings_Hotkeys_InQuickDisabled)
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
    [ObservableProperty] private string _hotkeyRegistrationSummary = string.Empty;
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
    [NotifyPropertyChangedFor(nameof(RecordingKeycapPrompt))]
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

    public string RecordingKeycapPrompt => Loc.F(LKeys.Settings_Hotkeys_RecordingKeycap, RecordingPreviousGesture);

    public string QuickPasteHotkeySpaced => FormatSpaced(QuickPasteHotkey);
    public string WorkbenchHotkeySpaced => FormatSpaced(WorkbenchHotkey);
    public string PlainTextHotkeySpaced => FormatSpaced(PlainTextHotkey);
    public string PauseCaptureHotkeySpaced => FormatSpaced(PauseCaptureHotkey);

    public bool QuickPasteHotkeyHasConflict => _primaryHotkeyConflict && !string.IsNullOrWhiteSpace(QuickPasteHotkey);
    public bool IsQuickPasteHotkeyOk => !QuickPasteHotkeyHasConflict && !string.IsNullOrWhiteSpace(QuickPasteHotkey);
    public bool IsQuickPasteHotkeyUnbound => string.IsNullOrWhiteSpace(QuickPasteHotkey);
    public string QuickPasteHotkeyStatusBadge => IsQuickPasteHotkeyUnbound
        ? Loc.T(LKeys.Common_Unbound)
        : (QuickPasteHotkeyHasConflict ? Loc.T(LKeys.Settings_Hotkeys_BadgeConflict) : Loc.T(LKeys.Settings_Hotkeys_BadgeRegistered));

    public bool WorkbenchHotkeyHasConflict => _workbenchHotkeyConflict && !string.IsNullOrWhiteSpace(WorkbenchHotkey);
    public bool IsWorkbenchHotkeyOk => !WorkbenchHotkeyHasConflict && !string.IsNullOrWhiteSpace(WorkbenchHotkey);
    public bool IsWorkbenchHotkeyUnbound => string.IsNullOrWhiteSpace(WorkbenchHotkey);
    public string WorkbenchHotkeyStatusBadge => IsWorkbenchHotkeyUnbound
        ? Loc.T(LKeys.Common_Unbound)
        : (WorkbenchHotkeyHasConflict ? Loc.T(LKeys.Settings_Hotkeys_BadgeConflict) : Loc.T(LKeys.Settings_Hotkeys_BadgeRegistered));

    public bool PlainTextHotkeyHasConflict => _plainTextHotkeyConflict && !string.IsNullOrWhiteSpace(PlainTextHotkey);
    public bool IsPlainTextHotkeyOk => !PlainTextHotkeyHasConflict && !string.IsNullOrWhiteSpace(PlainTextHotkey);
    public bool IsPlainTextHotkeyUnbound => string.IsNullOrWhiteSpace(PlainTextHotkey);
    public string PlainTextHotkeyStatusBadge => IsPlainTextHotkeyUnbound
        ? Loc.T(LKeys.Common_Unbound)
        : (PlainTextHotkeyHasConflict ? Loc.T(LKeys.Settings_Hotkeys_BadgeConflict) : Loc.T(LKeys.Settings_Hotkeys_BadgeRegistered));

    public bool PauseCaptureHotkeyHasConflict => _pauseCaptureHotkeyConflict && !string.IsNullOrWhiteSpace(PauseCaptureHotkey);
    public bool IsPauseCaptureHotkeyOk => !PauseCaptureHotkeyHasConflict && !string.IsNullOrWhiteSpace(PauseCaptureHotkey);
    public bool IsPauseCaptureHotkeyUnbound => string.IsNullOrWhiteSpace(PauseCaptureHotkey);
    public string PauseCaptureHotkeyStatusBadge => IsPauseCaptureHotkeyUnbound
        ? Loc.T(LKeys.Common_Unbound)
        : (PauseCaptureHotkeyHasConflict ? Loc.T(LKeys.Settings_Hotkeys_BadgeConflict) : Loc.T(LKeys.Settings_Hotkeys_BadgeRegistered));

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
        InWindowQuickRange = updated.InWindowQuickPasteRange;
        InWindowPlainPaste = FormatSpaced(updated.InWindowPlainPasteShortcut);
        InWindowLightbox = FormatSpaced(updated.InWindowLightboxShortcut);
        InWindowMergePaste = FormatSpaced(updated.InWindowMergePasteShortcut);
        InWindowPin = FormatSpaced(updated.InWindowPinShortcut);
        NotifyHotkeyStringsChanged();
        UpdateHotkeySummary();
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
        OnPropertyChanged(nameof(QuickPasteHotkeyStatusBadge));
        OnPropertyChanged(nameof(WorkbenchHotkeyHasConflict));
        OnPropertyChanged(nameof(IsWorkbenchHotkeyOk));
        OnPropertyChanged(nameof(IsWorkbenchHotkeyUnbound));
        OnPropertyChanged(nameof(WorkbenchHotkeyStatusBadge));
        OnPropertyChanged(nameof(PlainTextHotkeyHasConflict));
        OnPropertyChanged(nameof(IsPlainTextHotkeyOk));
        OnPropertyChanged(nameof(IsPlainTextHotkeyUnbound));
        OnPropertyChanged(nameof(PlainTextHotkeyStatusBadge));
        OnPropertyChanged(nameof(PauseCaptureHotkeyHasConflict));
        OnPropertyChanged(nameof(IsPauseCaptureHotkeyOk));
        OnPropertyChanged(nameof(IsPauseCaptureHotkeyUnbound));
        OnPropertyChanged(nameof(PauseCaptureHotkeyStatusBadge));
        OnPropertyChanged(nameof(RecordingPreviousGesture));
        OnPropertyChanged(nameof(RecordingKeycapPrompt));
    }

    [RelayCommand]
    private void EditHotkeyFromOverview(string actionKey)
    {
        ActiveTab = "hotkeys";
        HotkeySearchText = string.Empty;
        ConfirmingClearUnpinned = false;
        RecordingActionKey = actionKey;
        SetStatus(Loc.T(LKeys.Settings_Hotkeys_EditOverviewHint), SettingsStatusSeverity.Info);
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
        UpdateHotkeySummary();
    }

    /// <summary>
    /// Single-row restore-to-default for both global and in-window shortcuts ([TAB2-P2-1]).
    /// </summary>
    [RelayCommand]
    private void ResetSingleHotkey(string actionKey)
    {
        var defaults = new AppSettings().WithHotkeyPreset("NetClip");
        string label;
        switch (actionKey)
        {
            case "quick_paste":
                QuickPasteHotkey = HotkeyParser.FormatGesture(defaults.HotkeyModifiers, defaults.HotkeyKey);
                label = Loc.T(LKeys.Settings_Hotkeys_LabelQuickPaste);
                break;
            case "workbench":
                WorkbenchHotkey = HotkeyParser.FormatGesture(defaults.WorkbenchHotkeyModifiers, defaults.WorkbenchHotkeyKey);
                label = Loc.T(LKeys.Settings_Hotkeys_LabelWorkbench);
                break;
            case "plain_text":
                PlainTextHotkey = HotkeyParser.FormatGesture(defaults.PlainTextPasteHotkeyModifiers, defaults.PlainTextPasteHotkeyKey);
                label = Loc.T(LKeys.Settings_Hotkeys_PlainTextTitle);
                break;
            case "pause_capture":
                PauseCaptureHotkey = HotkeyParser.FormatGesture(defaults.PauseCaptureHotkeyModifiers, defaults.PauseCaptureHotkeyKey);
                label = Loc.T(LKeys.Settings_General_HotkeyPauseLabel);
                break;
            case "in_quick":
                InWindowQuickRange = defaults.InWindowQuickPasteRange;
                label = Loc.T(LKeys.Settings_Hotkeys_InQuickTitle);
                break;
            case "in_plain":
                InWindowPlainPaste = FormatSpaced(defaults.InWindowPlainPasteShortcut);
                label = Loc.T(LKeys.Settings_Hotkeys_InPlainTitle);
                break;
            case "in_lightbox":
                InWindowLightbox = FormatSpaced(defaults.InWindowLightboxShortcut);
                label = Loc.T(LKeys.Settings_Hotkeys_LabelInLightbox);
                break;
            case "in_merge":
                InWindowMergePaste = FormatSpaced(defaults.InWindowMergePasteShortcut);
                label = Loc.T(LKeys.Settings_Hotkeys_InMergeTitle);
                break;
            case "in_pin":
                InWindowPin = FormatSpaced(defaults.InWindowPinShortcut);
                label = Loc.T(LKeys.Settings_Hotkeys_InPinTitle);
                break;
            default:
                return;
        }

        RecordingActionKey = null;
        NotifyHotkeyStringsChanged();
        UpdateHotkeySummary();
        SetStatus(Loc.F(LKeys.Settings_Hotkeys_ResetSingleDone, label), SettingsStatusSeverity.Success);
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
                SetStatus(Loc.T(LKeys.Settings_Hotkeys_InvalidGesture), SettingsStatusSeverity.Warning);
                return;
            }

            var canonicalGesture = HotkeyParser.FormatGesture(newMods, newKey);
            var duplicateGlobal = FindDuplicateGlobalHotkeyLabel(actionKey, newMods, newKey);
            if (duplicateGlobal is not null)
            {
                RecordingActionKey = null;
                SetStatus(
                    Loc.F(LKeys.Settings_Hotkeys_DuplicateGlobal, FormatSpaced(canonicalGesture), duplicateGlobal),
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
                SetStatus(Loc.T(LKeys.Settings_Hotkeys_InvalidInWindow), SettingsStatusSeverity.Warning);
                return;
            }

            if (InWindowShortcutMatcher.TryGetReservedShortcutConflict(gesture, InWindowQuickRange, out var reservedName))
            {
                RecordingActionKey = null;
                SetStatus(
                    Loc.F(LKeys.Settings_Hotkeys_ReservedConflict, FormatSpaced(gesture), reservedName),
                    SettingsStatusSeverity.Warning);
                return;
            }

            var duplicateInWindow = FindDuplicateInWindowShortcutLabel(actionKey, gesture);
            if (duplicateInWindow is not null)
            {
                RecordingActionKey = null;
                SetStatus(
                    Loc.F(LKeys.Settings_Hotkeys_DuplicateInWindow, FormatSpaced(gesture), duplicateInWindow),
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
            ("quick_paste", Loc.T(LKeys.Settings_Hotkeys_LabelQuickPaste), QuickPasteHotkey),
            ("workbench", Loc.T(LKeys.Settings_Hotkeys_LabelWorkbench), WorkbenchHotkey),
            ("plain_text", Loc.T(LKeys.Settings_Hotkeys_LabelPlainText), PlainTextHotkey),
            ("pause_capture", Loc.T(LKeys.Settings_Hotkeys_LabelPause), PauseCaptureHotkey)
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
            ("in_plain", Loc.T(LKeys.Settings_Hotkeys_InPlainTitle), InWindowPlainPaste),
            ("in_lightbox", Loc.T(LKeys.Settings_Hotkeys_LabelInLightbox), InWindowLightbox),
            ("in_merge", Loc.T(LKeys.Settings_Hotkeys_InMergeTitle), InWindowMergePaste),
            ("in_pin", Loc.T(LKeys.Settings_Hotkeys_InPinTitle), InWindowPin)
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
            (Loc.T(LKeys.Settings_Hotkeys_LabelQuickPaste), draft.HotkeyModifiers, draft.HotkeyKey),
            (Loc.T(LKeys.Settings_Hotkeys_LabelWorkbench), draft.WorkbenchHotkeyModifiers, draft.WorkbenchHotkeyKey),
            (Loc.T(LKeys.Settings_Hotkeys_LabelPlainText), draft.PlainTextPasteHotkeyModifiers, draft.PlainTextPasteHotkeyKey),
            (Loc.T(LKeys.Settings_Hotkeys_LabelPause), draft.PauseCaptureHotkeyModifiers, draft.PauseCaptureHotkeyKey)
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
                    errorMessage = Loc.F(LKeys.Settings_Hotkeys_SaveDuplicateGlobal, globals[i].Label, globals[j].Label, display);
                    return false;
                }
            }
        }

        var inWindows = new (string Label, string Gesture)[]
        {
            (Loc.T(LKeys.Settings_Hotkeys_InPlainTitle), draft.InWindowPlainPasteShortcut),
            (Loc.T(LKeys.Settings_Hotkeys_LabelInLightbox), draft.InWindowLightboxShortcut),
            (Loc.T(LKeys.Settings_Hotkeys_InMergeTitle), draft.InWindowMergePasteShortcut),
            (Loc.T(LKeys.Settings_Hotkeys_InPinTitle), draft.InWindowPinShortcut)
        };

        for (var i = 0; i < inWindows.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(inWindows[i].Gesture)) continue;
            for (var j = i + 1; j < inWindows.Length; j++)
            {
                if (string.IsNullOrWhiteSpace(inWindows[j].Gesture)) continue;
                if (InWindowShortcutMatcher.AreSameGesture(inWindows[i].Gesture, inWindows[j].Gesture))
                {
                    errorMessage = Loc.F(LKeys.Settings_Hotkeys_SaveDuplicateInWindow, inWindows[i].Label, inWindows[j].Label, FormatSpaced(inWindows[i].Gesture));
                    return false;
                }
            }
        }

        errorMessage = string.Empty;
        return true;
    }

    private void UpdateHotkeySummary()
    {
        var globalCount = 0;
        if (!string.IsNullOrWhiteSpace(QuickPasteHotkey)) globalCount++;
        if (!string.IsNullOrWhiteSpace(WorkbenchHotkey)) globalCount++;
        if (!string.IsNullOrWhiteSpace(PlainTextHotkey)) globalCount++;
        if (!string.IsNullOrWhiteSpace(PauseCaptureHotkey)) globalCount++;

        var inWindowCount = 4 + (string.Equals(
            HotkeyParser.NormalizeQuickPasteRange(InWindowQuickRange),
            HotkeyParser.QuickPasteRangeDisabled,
            StringComparison.Ordinal) ? 0 : 1);

        HasHotkeyConflict = _activeHotkeyConflictCount > 0;
        HotkeyRegistrationSummary = HasHotkeyConflict
            ? Loc.F(LKeys.Settings_Hotkeys_SummaryWithConflict, globalCount, _activeHotkeyConflictCount, inWindowCount)
            : Loc.F(LKeys.Settings_Hotkeys_SummaryClean, globalCount, inWindowCount);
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
        SetStatus(Loc.T(LKeys.Settings_Hotkeys_ResetAllDone), SettingsStatusSeverity.Success);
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
        if (string.IsNullOrWhiteSpace(gesture)) return Loc.T(LKeys.Common_Unbound);
        return string.Join(" + ", gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }
}
