using CommunityToolkit.Mvvm.ComponentModel;
using NetClip.Core.Models;

namespace NetClip.App.ViewModels;

public sealed partial class ClipGroupViewModel : ObservableObject
{
    public ClipGroup Model { get; }

    public long Id => Model.Id;
    public string Name => Model.Name;
    public string Description => string.IsNullOrWhiteSpace(Model.Description) ? "自定义剪贴板分组" : Model.Description;
    public string IconKey => Model.IconKey;
    public string AccentKind => Model.AccentKind;
    public int EntryCount => Model.EntryCount;
    public string EntryCountLabel => $"{Model.EntryCount} 条记录";
    public string RuleSummaryLabel => Model.RuleSummaryLabel;
    public bool HasEnabledAutoRule => Model.HasEnabledAutoRule;

    [ObservableProperty]
    private bool _isSelected;

    public ClipGroupViewModel(ClipGroup model, bool isSelected = false)
    {
        Model = model;
        _isSelected = isSelected;
    }
}

public sealed partial class AutoRuleViewModel : ObservableObject
{
    public AutoRule Model { get; }

    public long Id => Model.Id;
    public string Name => Model.Name;
    public AutoRuleConditionType ConditionType => Model.ConditionType;
    public string Pattern => Model.Pattern;
    public string? SourceAppFilter => Model.SourceAppFilter;
    public long TargetGroupId => Model.TargetGroupId;
    public string TargetGroupName => Model.TargetGroupName;
    public int Priority => Model.Priority;
    public bool IsEnabled => Model.IsEnabled;
    public bool CanMoveUp { get; }
    public bool CanMoveDown { get; }

    [ObservableProperty]
    private bool _isConfirmingDelete;

    public string StatusBadgeText => Model.IsEnabled ? "已启用" : "已暂停";

    public string ConditionTypeBadge => Model.ConditionType switch
    {
        AutoRuleConditionType.Json => "JSON",
        AutoRuleConditionType.Regex => "正则",
        AutoRuleConditionType.UrlContains => "URL",
        AutoRuleConditionType.SourceApp => "来源应用",
        _ => "规则"
    };

    public string ConditionDescription
    {
        get
        {
            var appPart = string.IsNullOrWhiteSpace(Model.SourceAppFilter)
                ? string.Empty
                : $" 且来源为 {Model.SourceAppFilter}";

            var condText = Model.ConditionType switch
            {
                AutoRuleConditionType.Json => $"内容为有效 JSON{appPart}",
                AutoRuleConditionType.Regex => $"正则匹配 {Model.Pattern}{appPart}",
                AutoRuleConditionType.UrlContains => $"URL 包含 {Model.Pattern}{appPart}",
                AutoRuleConditionType.SourceApp => $"来源应用包含 {Model.Pattern}",
                _ => Model.Pattern
            };

            return $"条件：{condText} → {Model.TargetGroupName}";
        }
    }

    public AutoRuleViewModel(AutoRule model, bool canMoveUp = true, bool canMoveDown = true)
    {
        Model = model;
        CanMoveUp = canMoveUp;
        CanMoveDown = canMoveDown;
    }
}

public sealed class AppPasteRuleViewModel
{
    public AppPasteRule Model { get; }
    public string ProcessName => Model.ProcessName;
    public PasteShortcutStyle Shortcut => Model.Shortcut;
    public string ShortcutDisplay => FormatShortcut(Model.Shortcut);
    public string Summary => $"{ProcessName} → {ShortcutDisplay}";

    public AppPasteRuleViewModel(AppPasteRule model)
    {
        Model = model;
    }

    public static string FormatShortcut(PasteShortcutStyle style) => style switch
    {
        PasteShortcutStyle.ShiftInsert => "Shift+Insert",
        PasteShortcutStyle.CtrlShiftV => "Ctrl+Shift+V",
        _ => "Ctrl+V"
    };
}

public sealed class CopyBufferViewModel
{
    public CopyBufferItem Model { get; }
    public int Slot => Model.Slot;
    public bool IsEmpty => Model.IsEmpty;
    public bool HasContent => !Model.IsEmpty;
    public string SlotBadge => $"B{Model.Slot}";
    public string DisplayText => Model.IsEmpty ? "（空缓冲区）" : Model.PreviewText;
    public string CompactTrayText => Model.IsEmpty ? "空" : Model.PreviewText;
    public string HotkeyTooltip => $"存入 Ctrl+Alt+{Model.Slot} · 粘贴 Ctrl+Shift+Alt+{Model.Slot}";
    public string TrayTooltip => Model.IsEmpty
        ? $"独立缓冲区 B{Model.Slot}（空）· {HotkeyTooltip}"
        : $"点击立即粘贴 B{Model.Slot}：{Model.PreviewText}\n{HotkeyTooltip}";

    public CopyBufferViewModel(CopyBufferItem model)
    {
        Model = model;
    }
}
