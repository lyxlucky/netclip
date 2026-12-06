using CommunityToolkit.Mvvm.ComponentModel;
using NetClip.Core.Localization;
using NetClip.Core.Models;

namespace NetClip.App.ViewModels;

public sealed partial class ClipGroupViewModel : ObservableObject
{
    public ClipGroup Model { get; }

    public long Id => Model.Id;
    public string Name => Model.Name;
    public string Description => string.IsNullOrWhiteSpace(Model.Description) ? Loc.T(LKeys.GroupRule_DefaultDesc) : Model.Description;
    public string IconKey => Model.IconKey;
    public string AccentKind => Model.AccentKind;
    public int EntryCount => Model.EntryCount;
    public string EntryCountLabel => Loc.F(LKeys.GroupRule_EntryCount, Model.EntryCount);
    public string RuleSummaryLabel => Model.RuleSummaryLabel;
    public bool HasEnabledAutoRule => Model.HasEnabledAutoRule;

    [ObservableProperty]
    private bool _isSelected;

    public ClipGroupViewModel(ClipGroup model, bool isSelected = false)
    {
        Model = model;
        _isSelected = isSelected;
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(EntryCountLabel));
        OnPropertyChanged(nameof(RuleSummaryLabel));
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

    public string StatusBadgeText => Model.IsEnabled
        ? Loc.T(LKeys.Common_Enabled)
        : Loc.T(LKeys.GroupRule_RulePaused);

    public string ConditionTypeBadge => Model.ConditionType switch
    {
        AutoRuleConditionType.Json => "JSON",
        AutoRuleConditionType.Regex => Loc.T(LKeys.GroupRule_CondRegex),
        AutoRuleConditionType.UrlContains => "URL",
        AutoRuleConditionType.SourceApp => Loc.T(LKeys.GroupRule_CondSourceApp),
        _ => Loc.T(LKeys.GroupRule_CondRule)
    };

    public string ConditionDescription
    {
        get
        {
            var appPart = string.IsNullOrWhiteSpace(Model.SourceAppFilter)
                ? string.Empty
                : Loc.F(LKeys.GroupRule_AndAppPart, Model.SourceAppFilter);

            var condText = Model.ConditionType switch
            {
                AutoRuleConditionType.Json => Loc.F(LKeys.GroupRule_DescJson, appPart),
                AutoRuleConditionType.Regex => Loc.F(LKeys.GroupRule_DescRegex, Model.Pattern, appPart),
                AutoRuleConditionType.UrlContains => Loc.F(LKeys.GroupRule_DescUrl, Model.Pattern, appPart),
                AutoRuleConditionType.SourceApp => Loc.F(LKeys.GroupRule_DescSourceApp, Model.Pattern),
                _ => Model.Pattern
            };

            return Loc.F(LKeys.GroupRule_ConditionFormat, condText, Model.TargetGroupName);
        }
    }

    public AutoRuleViewModel(AutoRule model, bool canMoveUp = true, bool canMoveDown = true)
    {
        Model = model;
        CanMoveUp = canMoveUp;
        CanMoveDown = canMoveDown;
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(ConditionTypeBadge));
        OnPropertyChanged(nameof(ConditionDescription));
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

public sealed partial class CopyBufferViewModel : ObservableObject
{
    public CopyBufferItem Model { get; }
    public int Slot => Model.Slot;
    public bool IsEmpty => Model.IsEmpty;
    public bool HasContent => !Model.IsEmpty;
    public string SlotBadge => $"B{Model.Slot}";
    public string DisplayText => Model.IsEmpty ? Loc.T(LKeys.GroupRule_EmptyBuffer) : Model.PreviewText;
    public string CompactTrayText => Model.IsEmpty ? Loc.T(LKeys.GroupRule_EmptyBufferShort) : Model.PreviewText;
    public string HotkeyTooltip => Loc.F(LKeys.GroupRule_BufferHotkeyTip, Model.Slot);
    public string TrayTooltip => Model.IsEmpty
        ? Loc.F(LKeys.GroupRule_BufferTrayTipEmpty, Model.Slot, HotkeyTooltip)
        : Loc.F(LKeys.GroupRule_BufferTrayTipFilled, Model.Slot, Model.PreviewText, HotkeyTooltip);

    public CopyBufferViewModel(CopyBufferItem model)
    {
        Model = model;
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(DisplayText));
        OnPropertyChanged(nameof(CompactTrayText));
        OnPropertyChanged(nameof(HotkeyTooltip));
        OnPropertyChanged(nameof(TrayTooltip));
    }
}
