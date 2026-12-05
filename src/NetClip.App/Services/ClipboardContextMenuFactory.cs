using Avalonia.Controls;
using NetClip.App.ViewModels;
using NetClip.Core.Services;

namespace NetClip.App.Services;

/// <summary>
/// Builds the exact Screen 04/12 NetClip Fluent Context Menu and Ditto Special Paste submenu:
/// 立即粘贴, 纯文本粘贴, 特殊粘贴 ▸ (8 transforms), 置顶 / 永久保留, 加入分组 ▸, 编辑剪辑内容, 发送到局域网设备 ▸, 删除此条记录.
/// </summary>
public static class ClipboardContextMenuFactory
{
    public static ContextMenu BuildForEntry(MainWindowViewModel vm, ClipboardEntryViewModel? entry)
    {
        var target = entry ?? vm.SelectedEntry;
        var hasEntry = target is not null;

        var menu = new ContextMenu();
        var items = new List<object>();

        items.Add(CreateItem("立即粘贴    Enter", vm.PasteSelectedCommand, null, isEnabled: hasEntry));
        items.Add(CreateItem("纯文本粘贴    Shift+Enter", vm.CopyPlainSelectedCommand, null, isEnabled: hasEntry));

        // Exact 04_special_paste_editor Special Paste Submenu
        items.Add(new MenuItem
        {
            Header = "特殊粘贴",
            ItemsSource = BuildSpecialPasteItems(vm, target, hasEntry)
        });

        items.Add(new Separator());

        var pinLabel = target?.IsPinned == true ? "取消置顶    Ctrl+P" : "置顶 / 永久保留    Ctrl+P";
        items.Add(CreateItem(pinLabel, vm.TogglePinCommand, target, isEnabled: hasEntry));

        // Assign to Group Submenu
        var groupSubItems = new List<object>();
        foreach (var group in vm.Groups)
        {
            groupSubItems.Add(CreateItem(group.Name, vm.AssignCheckedToGroupCommand, group, isEnabled: hasEntry));
        }

        if (groupSubItems.Count > 0)
        {
            groupSubItems.Add(new Separator());
        }

        groupSubItems.Add(CreateItem("移出当前分组", vm.AssignCheckedToGroupCommand, null, isEnabled: hasEntry));
        items.Add(new MenuItem
        {
            Header = "加入分组",
            ItemsSource = groupSubItems
        });

        items.Add(CreateItem("编辑剪辑内容    Ctrl+E", vm.RequestEditClipModalCommand, target, isEnabled: hasEntry));

        // Send to LAN Peers Submenu
        var lanItems = new List<object>();
        foreach (var peer in vm.LanPeers)
        {
            lanItems.Add(CreateItem($"{peer.DeviceName} ({peer.Host})", vm.SendEntryToLanPeerCommand, peer, isEnabled: hasEntry));
        }

        if (lanItems.Count == 0)
        {
            lanItems.Add(CreateItem("尚未配对局域网设备...", vm.RequestOpenLanPairingCommand, null, isEnabled: true));
        }

        items.Add(new MenuItem
        {
            Header = "发送到局域网设备",
            ItemsSource = lanItems
        });

        items.Add(new Separator());
        items.Add(CreateItem("删除此条记录    Del", vm.DeleteEntryCommand, target, isEnabled: hasEntry));

        menu.ItemsSource = items;
        return menu;
    }

    public static MenuFlyout BuildSpecialPasteFlyout(MainWindowViewModel vm)
    {
        var target = vm.SelectedEntry;
        var hasEntry = target is not null;
        var flyout = new MenuFlyout();
        foreach (var item in BuildSpecialPasteItems(vm, target, hasEntry))
        {
            if (item is Control c)
            {
                flyout.Items.Add(c);
            }
        }

        return flyout;
    }

    public static IReadOnlyList<object> BuildSpecialPasteItems(
        MainWindowViewModel vm,
        ClipboardEntryViewModel? target,
        bool hasEntry)
    {
        return
        [
            CreateSpecialItem(vm, "转为全大写 (UPPERCASE)", SpecialPasteTransform.UpperCase, hasEntry),
            CreateSpecialItem(vm, "转为全小写 (lowercase)", SpecialPasteTransform.LowerCase, hasEntry),
            CreateSpecialItem(vm, "首字母大写 (Title Case)", SpecialPasteTransform.CapitalizeWords, hasEntry),
            CreateSpecialItem(vm, "去除首尾空白与空行 (Trim)", SpecialPasteTransform.TrimWhitespace, hasEntry),
            CreateSpecialItem(vm, "合并多行为单行 (Join)", SpecialPasteTransform.RemoveLineFeeds, hasEntry),
            CreateSpecialItem(vm, "格式化 JSON / SQL", SpecialPasteTransform.FormatJsonOrSql, hasEntry),
            new Separator(),
            CreateItem("粘贴并移至列表顶部", vm.PasteAndMoveToTopCommand, target, hasEntry),
            CreateItem("粘贴后自动追加换行", vm.PasteWithTrailingNewlineCommand, target, hasEntry)
        ];
    }

    private static MenuItem CreateSpecialItem(
        MainWindowViewModel vm,
        string label,
        SpecialPasteTransform transform,
        bool isEnabled)
    {
        return new MenuItem
        {
            Header = label,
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
