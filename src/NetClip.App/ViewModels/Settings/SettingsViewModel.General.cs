using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Localization;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.App.ViewModels;

public sealed partial class SettingsViewModel
{
    // --- Tab 1: General & Rules (Screen 03) ---
    [ObservableProperty] private int _selectedLanguageIndex;

    public IReadOnlyList<LocalizedOption> LanguageOptions { get; } =
    [
        new(LKeys.Language_Auto),
        new(LKeys.Language_ZhCn),
        new(LKeys.Language_EnUs)
    ];

    partial void OnSelectedLanguageIndexChanged(int value)
    {
        if (_suppressLivePreview)
        {
            return;
        }

        var lang = (AppLanguage)Math.Clamp(value, 0, LanguageOptions.Count - 1);
        Loc.ApplyLanguage(lang);
    }

    [ObservableProperty] private bool _launchAtStartup;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStartupToggleEnabled))]
    [NotifyPropertyChangedFor(nameof(HasStartupStateWarning))]
    [NotifyPropertyChangedFor(nameof(IsStartupPathMismatch))]
    [NotifyPropertyChangedFor(nameof(CanRepairStartupRegistration))]
    [NotifyPropertyChangedFor(nameof(StartupRepairButtonLabel))]
    [NotifyPropertyChangedFor(nameof(StartupStateBadgeText))]
    [NotifyPropertyChangedFor(nameof(StartupStateHintText))]
    private StartupRegistrationState _startupState = StartupRegistrationState.Disabled;

    public bool IsStartupToggleEnabled => StartupState != StartupRegistrationState.Unsupported;
    public bool HasStartupStateWarning => StartupState is StartupRegistrationState.DisabledByTaskManager or StartupRegistrationState.PathMismatch;
    public bool IsStartupPathMismatch => StartupState == StartupRegistrationState.PathMismatch;
    public bool CanRepairStartupRegistration => StartupState is StartupRegistrationState.PathMismatch or StartupRegistrationState.DisabledByTaskManager;
    public string StartupRepairButtonLabel => StartupState == StartupRegistrationState.DisabledByTaskManager
        ? Loc.T(LKeys.Settings_General_StartupRepairRecover)
        : Loc.T(LKeys.Settings_General_StartupRepairPath);

    public string StartupStateBadgeText => StartupState switch
    {
        StartupRegistrationState.DisabledByTaskManager => Loc.T(LKeys.Settings_General_StartupBadgeDisabled),
        StartupRegistrationState.PathMismatch => Loc.T(LKeys.Settings_General_StartupBadgeMismatch),
        StartupRegistrationState.Unsupported => Loc.T(LKeys.Settings_General_StartupBadgeUnsupported),
        _ => string.Empty
    };

    public string StartupStateHintText => StartupState switch
    {
        StartupRegistrationState.DisabledByTaskManager => Loc.T(LKeys.Settings_General_StartupHintDisabled),
        StartupRegistrationState.PathMismatch => Loc.T(LKeys.Settings_General_StartupHintMismatch),
        StartupRegistrationState.Unsupported => Loc.T(LKeys.Settings_General_StartupHintUnsupported),
        _ => Loc.T(LKeys.Settings_General_StartupHintDefault)
    };

    [ObservableProperty] private bool _startMinimizedToTray;
    [ObservableProperty] private bool _showRecentClipsInTray = true;
    [ObservableProperty] private bool _autoCheckUpdatesOnStartup = true;
    [ObservableProperty] private bool _autoDeduplicateAndPromote = true;
    [ObservableProperty] private int _selectedTrayLeftClickActionIndex;

    public IReadOnlyList<LocalizedOption> TrayLeftClickActionOptions { get; } =
    [
        new(LKeys.Settings_General_TrayActionPopover),
        new(LKeys.Settings_General_TrayActionQuickPaste),
        new(LKeys.Settings_General_TrayActionWorkbench)
    ];

    // --- Tab 1: Auto-Classification Rules Center ---
    public ObservableCollection<AutoRuleViewModel> AutoRules { get; } = new();
    public ObservableCollection<ClipGroup> AvailableGroups { get; } = new();

    public IReadOnlyList<LocalizedOption> AutoRuleConditionOptions { get; } =
    [
        new(LKeys.Settings_General_RuleCondJson),
        new(LKeys.Settings_General_RuleCondRegex),
        new(LKeys.Settings_General_RuleCondUrl),
        new(LKeys.Settings_General_RuleCondSourceApp)
    ];

    public string AutoRulesSummaryText => AutoRules.Count == 0
        ? Loc.T(LKeys.Settings_General_AutoRulesEmptySummary)
        : Loc.F(LKeys.Settings_General_AutoRulesCountSummary, AutoRules.Count(r => r.IsEnabled), AutoRules.Count);

    public bool HasAutoRules => AutoRules.Count > 0;
    public bool HasAvailableGroups => AvailableGroups.Count > 0;

    [ObservableProperty] private bool _isAutoRuleEditorOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoRuleEditorTitle))]
    [NotifyPropertyChangedFor(nameof(AutoRuleSubmitButtonText))]
    private long? _editingAutoRuleId;

    public string AutoRuleEditorTitle => EditingAutoRuleId.HasValue
        ? Loc.T(LKeys.Settings_General_EditorTitleEdit)
        : Loc.T(LKeys.Settings_General_EditorTitleNew);
    public string AutoRuleSubmitButtonText => EditingAutoRuleId.HasValue
        ? Loc.T(LKeys.Settings_General_SubmitEditRule)
        : Loc.T(LKeys.Settings_General_SubmitCreateRule);

    [ObservableProperty] private string _newAutoRuleName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAutoRulePatternVisible))]
    [NotifyPropertyChangedFor(nameof(IsAutoRuleSourceAppVisible))]
    [NotifyPropertyChangedFor(nameof(AutoRuleTargetGroupColumn))]
    [NotifyPropertyChangedFor(nameof(AutoRuleTargetGroupColumnSpan))]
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
    [ObservableProperty] private string _newInlineAutoRuleGroupName = string.Empty;

    public bool IsAutoRulePatternVisible => SelectedAutoRuleConditionIndex != (int)AutoRuleConditionType.Json;
    public bool IsAutoRuleSourceAppVisible => SelectedAutoRuleConditionIndex != (int)AutoRuleConditionType.SourceApp;
    public int AutoRuleTargetGroupColumn => IsAutoRuleSourceAppVisible ? 1 : 0;
    public int AutoRuleTargetGroupColumnSpan => IsAutoRuleSourceAppVisible ? 1 : 2;

    // Pending auto-rules imported from v2 config JSON ([SET-P1-4])
    private IReadOnlyList<ExportedAutoRule> _pendingImportedAutoRules = Array.Empty<ExportedAutoRule>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingImportedAutoRules))]
    [NotifyPropertyChangedFor(nameof(PendingImportedAutoRulesBannerText))]
    private int _pendingImportedAutoRulesCount;

    public bool HasPendingImportedAutoRules => PendingImportedAutoRulesCount > 0;
    public string PendingImportedAutoRulesBannerText =>
        Loc.F(LKeys.Settings_General_PendingImportedRulesBanner, PendingImportedAutoRulesCount);

    public string AutoRulePatternPlaceholder => (AutoRuleConditionType)Math.Clamp(SelectedAutoRuleConditionIndex, 0, 3) switch
    {
        AutoRuleConditionType.Regex => Loc.T(LKeys.Settings_General_PlaceholderRegex),
        AutoRuleConditionType.UrlContains => Loc.T(LKeys.Settings_General_PlaceholderUrl),
        AutoRuleConditionType.SourceApp => Loc.T(LKeys.Settings_General_PlaceholderSourceApp),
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
                return Loc.F(LKeys.Settings_General_RegexSyntaxError, ex.Message);
            }
        }
    }

    public bool HasAutoRulePatternError => !string.IsNullOrEmpty(AutoRulePatternValidationError);

    // --- Auto-Rules Live Test Sandbox ---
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
                return Loc.T(LKeys.Settings_General_SandboxEmptyHint);
            }

            var matched = EvaluateRuleSandbox();
            return matched is not null
                ? Loc.F(LKeys.Settings_General_SandboxMatched, matched.Name, matched.Priority, matched.TargetGroupName)
                : Loc.T(LKeys.Settings_General_SandboxNoMatch);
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
    private void OpenAboutAndUpdates() => RequestOpenAbout?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void ToggleRuleSandbox() => IsRuleSandboxOpen = !IsRuleSandboxOpen;

    public void RefreshStartupState()
    {
        StartupState = _startupService.GetStartupState();
    }

    [RelayCommand]
    private void RepairStartupRegistration()
    {
        var wasTaskMgrDisabled = StartupState == StartupRegistrationState.DisabledByTaskManager;
        var ok = _startupService.SetLaunchAtStartup(true, StartMinimizedToTray);
        RefreshStartupState();
        if (ok)
        {
            LaunchAtStartup = true;
            SetStatus(
                wasTaskMgrDisabled
                    ? Loc.T(LKeys.Settings_General_StartupRestored)
                    : Loc.T(LKeys.Settings_General_StartupPathRepaired),
                SettingsStatusSeverity.Success);
        }
        else
        {
            SetStatus(Loc.T(LKeys.Settings_General_StartupUpdateFailed), SettingsStatusSeverity.Error);
        }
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
        OnPropertyChanged(nameof(HasAvailableGroups));

        AutoRules.Clear();
        for (var i = 0; i < rules.Count; i++)
        {
            AutoRules.Add(new AutoRuleViewModel(rules[i], canMoveUp: i > 0, canMoveDown: i < rules.Count - 1));
        }

        OnPropertyChanged(nameof(AutoRulesSummaryText));
        OnPropertyChanged(nameof(HasAutoRules));
        OnPropertyChanged(nameof(RuleSandboxResultText));
        OnPropertyChanged(nameof(RuleSandboxHasMatch));
    }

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
    private async Task CreateInlineAutoRuleGroupAsync()
    {
        var name = NewInlineAutoRuleGroupName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name))
        {
            SetStatus(Loc.T(LKeys.Settings_General_InlineGroupEmpty), SettingsStatusSeverity.Warning);
            return;
        }

        var existing = AvailableGroups.FirstOrDefault(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            SelectedAutoRuleTargetGroup = existing;
            NewInlineAutoRuleGroupName = string.Empty;
            SetStatus(Loc.F(LKeys.Settings_General_InlineGroupExists, existing.Name), SettingsStatusSeverity.Info);
            return;
        }

        var created = await _historyService.CreateGroupAsync(name, Loc.T(LKeys.Settings_General_InlineGroupCreatedDesc));
        NewInlineAutoRuleGroupName = string.Empty;
        await RefreshAutoRulesAsync();
        SelectedAutoRuleTargetGroup = AvailableGroups.FirstOrDefault(g => g.Id == created.Id) ?? AvailableGroups.FirstOrDefault();
        SetStatus(Loc.F(LKeys.Settings_General_InlineGroupCreated, created.Name), SettingsStatusSeverity.Success);
    }

    [RelayCommand]
    private void BeginDeleteAutoRule(AutoRuleViewModel? ruleVm)
    {
        if (ruleVm is null) return;
        foreach (var r in AutoRules)
        {
            r.IsConfirmingDelete = ReferenceEquals(r, ruleVm);
        }
    }

    [RelayCommand]
    private void CancelDeleteAutoRule(AutoRuleViewModel? ruleVm)
    {
        if (ruleVm is not null)
        {
            ruleVm.IsConfirmingDelete = false;
        }
    }

    [RelayCommand]
    private Task ApplyImportedAutoRulesMergeAsync() => ApplyImportedAutoRulesAsync(replaceExisting: false);

    [RelayCommand]
    private Task ApplyImportedAutoRulesReplaceAsync() => ApplyImportedAutoRulesAsync(replaceExisting: true);

    [RelayCommand]
    private void DismissImportedAutoRules()
    {
        _pendingImportedAutoRules = Array.Empty<ExportedAutoRule>();
        PendingImportedAutoRulesCount = 0;
        SetStatus(Loc.T(LKeys.Settings_General_DismissedImportedRules), SettingsStatusSeverity.Info);
    }

    private async Task ApplyImportedAutoRulesAsync(bool replaceExisting)
    {
        if (_pendingImportedAutoRules.Count == 0)
        {
            return;
        }

        var rulesToImport = _pendingImportedAutoRules.ToArray();
        if (replaceExisting)
        {
            var currentRules = await _historyService.GetAutoRulesAsync();
            foreach (var existing in currentRules)
            {
                await _historyService.DeleteAutoRuleAsync(existing.Id);
            }
        }

        var groups = (await _historyService.GetGroupsAsync()).ToList();
        var existingRules = replaceExisting
            ? new List<AutoRule>()
            : (await _historyService.GetAutoRulesAsync()).ToList();

        var importedCount = 0;
        var skippedCount = 0;
        foreach (var dto in rulesToImport)
        {
            var targetGroup = groups.FirstOrDefault(g =>
                string.Equals(g.Name, dto.TargetGroupName, StringComparison.OrdinalIgnoreCase));
            if (targetGroup is null)
            {
                targetGroup = await _historyService.CreateGroupAsync(dto.TargetGroupName, Loc.T(LKeys.Settings_General_ImportedGroupDesc));
                groups.Add(targetGroup);
            }

            if (!replaceExisting && existingRules.Any(r =>
                    string.Equals(r.Name, dto.Name, StringComparison.OrdinalIgnoreCase) &&
                    r.ConditionType == dto.ConditionType &&
                    string.Equals(r.Pattern, dto.Pattern, StringComparison.OrdinalIgnoreCase) &&
                    r.TargetGroupId == targetGroup.Id))
            {
                skippedCount++;
                continue;
            }

            var created = await _historyService.CreateAutoRuleAsync(new AutoRule
            {
                Name = dto.Name,
                ConditionType = dto.ConditionType,
                Pattern = dto.Pattern,
                SourceAppFilter = dto.SourceAppFilter,
                TargetGroupId = targetGroup.Id,
                TargetGroupName = targetGroup.Name,
                IsEnabled = dto.IsEnabled,
                Priority = dto.Priority
            });
            existingRules.Add(created);
            importedCount++;
        }

        _pendingImportedAutoRules = Array.Empty<ExportedAutoRule>();
        PendingImportedAutoRulesCount = 0;
        await RefreshAutoRulesAsync();

        var modeText = replaceExisting
            ? Loc.T(LKeys.Settings_General_ImportModeReplace)
            : Loc.T(LKeys.Settings_General_ImportModeMerge);
        var skipPart = skippedCount > 0 ? Loc.F(LKeys.Settings_General_ImportSkippedSuffix, skippedCount) : string.Empty;
        SetStatus(Loc.F(LKeys.Settings_General_ImportedRulesDone, modeText, importedCount, skipPart), SettingsStatusSeverity.Success);
    }

    [RelayCommand]
    private async Task SaveAutoRuleAsync()
    {
        var name = NewAutoRuleName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name))
        {
            SetStatus(Loc.T(LKeys.Settings_General_RuleNameRequired), SettingsStatusSeverity.Warning);
            return;
        }

        if (SelectedAutoRuleTargetGroup is null)
        {
            SetStatus(Loc.T(LKeys.Settings_General_RuleTargetRequired), SettingsStatusSeverity.Warning);
            return;
        }

        var condition = (AutoRuleConditionType)Math.Clamp(SelectedAutoRuleConditionIndex, 0, 3);
        var pattern = condition == AutoRuleConditionType.Json
            ? string.Empty
            : (NewAutoRulePattern?.Trim() ?? string.Empty);

        if (condition != AutoRuleConditionType.Json && string.IsNullOrWhiteSpace(pattern))
        {
            SetStatus(Loc.T(LKeys.Settings_General_RulePatternRequired), SettingsStatusSeverity.Warning);
            return;
        }

        if (HasAutoRulePatternError)
        {
            SetStatus(AutoRulePatternValidationError, SettingsStatusSeverity.Warning);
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
            SetStatus(Loc.F(LKeys.Settings_General_RuleUpdated, name), SettingsStatusSeverity.Success);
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
            SetStatus(Loc.F(LKeys.Settings_General_RuleCreated, name, SelectedAutoRuleTargetGroup.Name), SettingsStatusSeverity.Success);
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
        SetStatus(
            nextState
                ? Loc.F(LKeys.Settings_General_RuleEnabled, ruleVm.Name)
                : Loc.F(LKeys.Settings_General_RulePaused, ruleVm.Name),
            SettingsStatusSeverity.Success);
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
        SetStatus(Loc.F(LKeys.Settings_General_RuleDeleted, ruleVm.Name), SettingsStatusSeverity.Info);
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
        SetStatus(Loc.F(LKeys.Settings_General_RulePriorityUpdated, a.Name), SettingsStatusSeverity.Success);
    }

    /// <summary>
    /// Scoped reset for Tab 1 Global Hotkey Overview ([TAB1-P2-1]):
    /// resets ONLY the 4 visible Win32 global hotkeys without silently altering hidden Tab 2 in-window shortcuts or toggles.
    /// </summary>
    [RelayCommand]
    private void ResetGlobalHotkeysOnly()
    {
        var defaults = new AppSettings().WithHotkeyPreset("NetClip");
        QuickPasteHotkey = HotkeyParser.FormatGesture(defaults.HotkeyModifiers, defaults.HotkeyKey);
        WorkbenchHotkey = HotkeyParser.FormatGesture(defaults.WorkbenchHotkeyModifiers, defaults.WorkbenchHotkeyKey);
        PlainTextHotkey = HotkeyParser.FormatGesture(defaults.PlainTextPasteHotkeyModifiers, defaults.PlainTextPasteHotkeyKey);
        PauseCaptureHotkey = HotkeyParser.FormatGesture(defaults.PauseCaptureHotkeyModifiers, defaults.PauseCaptureHotkeyKey);
        RecordingActionKey = null;
        NotifyHotkeyStringsChanged();
        UpdateHotkeySummary();
        SetStatus(Loc.T(LKeys.Settings_General_GlobalHotkeysReset), SettingsStatusSeverity.Success);
    }
}
