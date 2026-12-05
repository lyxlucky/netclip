using Avalonia.Controls;
using NetClip.App.ViewModels;
using NetClip.Core.Services;

namespace NetClip.App.Services;

/// <summary>
/// Builds the Ditto-style context menu with Special Paste (15+ transforms),
/// plain-text paste, pin, never-auto-delete protection, edit, and delete actions.
/// </summary>
public static class ClipboardContextMenuFactory
{
    public static ContextMenu BuildForEntry(MainWindowViewModel vm, ClipboardEntryViewModel? entry)
    {
        var target = entry ?? vm.SelectedEntry;
        var hasEntry = target is not null;

        var menu = new ContextMenu();
        var items = new List<object>();

        items.Add(CreateItem("立即粘贴 (Enter)", vm.PasteSelectedCommand, null, isEnabled: hasEntry));
        items.Add(CreateItem("纯文本粘贴 (Shift+Enter)", vm.CopyPlainSelectedCommand, null, isEnabled: hasEntry));
        items.Add(CreateItem("仅复制到剪贴板", vm.CopyOnlySelectedCommand, target, isEnabled: hasEntry));

        // Special Paste Submenu
        var specialMenu = new MenuItem
        {
            Header = "特殊粘贴 (Special Paste)",
            ItemsSource = BuildSpecialPasteItems(vm, hasEntry)
        };
        items.Add(specialMenu);

        items.Add(new Separator());

        var pinLabel = target?.IsPinned == true ? "取消固定 (Ctrl+P)" : "固定到顶部 (Ctrl+P)";
        items.Add(CreateItem(pinLabel, vm.TogglePinCommand, target, isEnabled: hasEntry));

        var protectLabel = target?.NeverAutoDelete == true ? "取消永不自动删除保护" : "设为永不自动删除";
        items.Add(CreateItem(protectLabel, vm.ToggleNeverAutoDeleteCommand, target, isEnabled: hasEntry));

        items.Add(CreateItem("详情与编辑 (Ctrl+E)", vm.OpenDetailEditCommand, target, isEnabled: hasEntry));

        items.Add(new Separator());
        items.Add(CreateItem("删除记录 (Del)", vm.DeleteEntryCommand, target, isEnabled: hasEntry));

        menu.ItemsSource = items;
        return menu;
    }

    private static IReadOnlyList<object> BuildSpecialPasteItems(MainWindowViewModel vm, bool hasEntry)
    {
        var list = new List<object>
        {
            CreateSpecialItem(vm, SpecialPasteTransform.UpperCase, hasEntry),
            CreateSpecialItem(vm, SpecialPasteTransform.LowerCase, hasEntry),
            CreateSpecialItem(vm, SpecialPasteTransform.CapitalizeWords, hasEntry),
            CreateSpecialItem(vm, SpecialPasteTransform.SentenceCase, hasEntry),
            CreateSpecialItem(vm, SpecialPasteTransform.InvertCase, hasEntry),
            CreateSpecialItem(vm, SpecialPasteTransform.CamelCase, hasEntry),
            new Separator(),
            CreateSpecialItem(vm, SpecialPasteTransform.TrimWhitespace, hasEntry),
            CreateSpecialItem(vm, SpecialPasteTransform.RemoveLineFeeds, hasEntry),
            CreateSpecialItem(vm, SpecialPasteTransform.AppendOneLineFeed, hasEntry),
            CreateSpecialItem(vm, SpecialPasteTransform.AppendTwoLineFeeds, hasEntry),
            new Separator(),
            CreateSpecialItem(vm, SpecialPasteTransform.PosixifyPaths, hasEntry),
            CreateSpecialItem(vm, SpecialPasteTransform.Slugify, hasEntry),
            CreateSpecialItem(vm, SpecialPasteTransform.AsciiOnly, hasEntry),
            new Separator(),
            CreateSpecialItem(vm, SpecialPasteTransform.NewGuid, isEnabled: true),
            CreateSpecialItem(vm, SpecialPasteTransform.CurrentDateTime, isEnabled: true)
        };
        return list;
    }

    private static MenuItem CreateSpecialItem(MainWindowViewModel vm, SpecialPasteTransform transform, bool isEnabled)
    {
        return new MenuItem
        {
            Header = SpecialPasteTransformer.GetDisplayName(transform),
            Command = vm.SpecialPasteCommand,
            CommandParameter = transform.ToString(),
            IsEnabled = isEnabled
        };
    }

    private static MenuItem CreateItem(string header, System.Windows.Input.ICommand command, object? parameter, bool isEnabled)
    {
        return new MenuItem
        {
            Header = header,
            Command = command,
            CommandParameter = parameter,
            IsEnabled = isEnabled
        };
    }
}
