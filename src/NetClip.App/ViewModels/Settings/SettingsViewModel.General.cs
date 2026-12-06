using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.App.ViewModels;

public sealed partial class SettingsViewModel
{
    // --- Tab 1: General & Rules (Screen 03) ---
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
        ? "一键恢复自启"
        : "修复自启路径";

    public string StartupStateBadgeText => StartupState switch
    {
        StartupRegistrationState.DisabledByTaskManager => "任务管理器已禁用",
        StartupRegistrationState.PathMismatch => "路径已变更",
        StartupRegistrationState.Unsupported => "当前系统不支持",
        _ => string.Empty
    };

    public string StartupStateHintText => StartupState switch
    {
        StartupRegistrationState.DisabledByTaskManager => "Windows 任务管理器「启动应用」已禁用 NetClip，点击右侧「一键恢复自启」按钮尝试恢复。",
        StartupRegistrationState.PathMismatch => "检测到程序目录已移动，注册表开机自启仍指向旧路径，点击右侧按钮一键修复。",
        StartupRegistrationState.Unsupported => "当前操作系统暂不支持自动写入开机自启项。",
        _ => "系统登录时自动启动 NetClip；是否静默最小化到托盘由下方「静默最小化」开关统一控制。"
    };

    [ObservableProperty] private bool _startMinimizedToTray;
    [ObservableProperty] private bool _showRecentClipsInTray = true;
    [ObservableProperty] private bool _autoCheckUpdatesOnStartup = true;
    [ObservableProperty] private bool _autoDeduplicateAndPromote = true;
    [ObservableProperty] private int _selectedTrayLeftClickActionIndex;

    public IReadOnlyList<string> TrayLeftClickActionOptions { get; } =
    [
        "打开托盘快捷状态面板",
        "打开快捷粘贴弹窗",
        "打开完整管理主窗口"
    ];

    // --- Tab 1: Auto-Classification Rules Center ---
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
    public bool HasAvailableGroups => AvailableGroups.Count > 0;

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
        $"已从配置 JSON 读取 {PendingImportedAutoRulesCount} 条自动归组规则（缺失目标分组将自动创建），请选择导入方式：";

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
                    ? "已尝试恢复 Windows 任务管理器中的开机自启状态。"
                    : "已修复开机自启注册表路径指向当前程序位置。",
                SettingsStatusSeverity.Success);
        }
        else
        {
            SetStatus("无法更新开机自启注册表（可能处于开发模式 dotnet.exe 运行或权限受限）。", SettingsStatusSeverity.Error);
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
            SetStatus("请输入新分组名称。", SettingsStatusSeverity.Warning);
            return;
        }

        var existing = AvailableGroups.FirstOrDefault(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            SelectedAutoRuleTargetGroup = existing;
            NewInlineAutoRuleGroupName = string.Empty;
            SetStatus($"分组「{existing.Name}」已存在，已自动选中。", SettingsStatusSeverity.Info);
            return;
        }

        var created = await _historyService.CreateGroupAsync(name, "由自动归组规则快速创建");
        NewInlineAutoRuleGroupName = string.Empty;
        await RefreshAutoRulesAsync();
        SelectedAutoRuleTargetGroup = AvailableGroups.FirstOrDefault(g => g.Id == created.Id) ?? AvailableGroups.FirstOrDefault();
        SetStatus($"已新建目标分组「{created.Name}」并自动选中。", SettingsStatusSeverity.Success);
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
        SetStatus("已跳过配置 JSON 中的自动归组规则。", SettingsStatusSeverity.Info);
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
                targetGroup = await _historyService.CreateGroupAsync(dto.TargetGroupName, "由配置 JSON 导入自动创建");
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

        var modeText = replaceExisting ? "覆盖导入" : "合并导入";
        var skipPart = skippedCount > 0 ? $"（跳过 {skippedCount} 条重复规则）" : string.Empty;
        SetStatus($"已{modeText} {importedCount} 条自动归组规则{skipPart}。", SettingsStatusSeverity.Success);
    }

    [RelayCommand]
    private async Task SaveAutoRuleAsync()
    {
        var name = NewAutoRuleName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name))
        {
            SetStatus("请填写自动归组规则名称。", SettingsStatusSeverity.Warning);
            return;
        }

        if (SelectedAutoRuleTargetGroup is null)
        {
            SetStatus("请选择规则命中后的目标分组。", SettingsStatusSeverity.Warning);
            return;
        }

        var condition = (AutoRuleConditionType)Math.Clamp(SelectedAutoRuleConditionIndex, 0, 3);
        var pattern = condition == AutoRuleConditionType.Json
            ? string.Empty
            : (NewAutoRulePattern?.Trim() ?? string.Empty);

        if (condition != AutoRuleConditionType.Json && string.IsNullOrWhiteSpace(pattern))
        {
            SetStatus("请填写该条件类型所需的匹配模式或关键词。", SettingsStatusSeverity.Warning);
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
            SetStatus($"已更新自动归组规则「{name}」。", SettingsStatusSeverity.Success);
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
            SetStatus($"已新增自动归组规则「{name}」→ {SelectedAutoRuleTargetGroup.Name}。", SettingsStatusSeverity.Success);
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
                ? $"已启用自动归组规则「{ruleVm.Name}」。"
                : $"已暂停自动归组规则「{ruleVm.Name}」。",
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
        SetStatus("已重置 4 项全局热键为默认值（窗口内快捷键与高级按键设置保持不变）。", SettingsStatusSeverity.Success);
    }
}
