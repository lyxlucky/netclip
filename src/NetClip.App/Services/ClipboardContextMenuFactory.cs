using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NetClip.App.ViewModels;
using NetClip.Core.Services;

namespace NetClip.App.Services;

/// <summary>
/// Builds the exact Screen 04/12 NetClip Fluent Context Menu and Ditto Special Paste submenu:
/// Colored Material Symbols icons, right-aligned monospace shortcut column, destructive delete styling,
/// and all 8 Ditto Special Paste transforms.
/// </summary>
public static class ClipboardContextMenuFactory
{
    public static ContextMenu BuildForEntry(MainWindowViewModel vm, ClipboardEntryViewModel? entry)
    {
        var target = entry ?? vm.SelectedEntry;
        var hasEntry = target is not null;

        var menu = new ContextMenu();
        var items = new List<object>();

        items.Add(CreateFluentItem("立即粘贴", "Enter", "IconContentPaste", "PrimaryBrush", vm.PasteSelectedCommand, null, hasEntry));
        items.Add(CreateFluentItem("纯文本粘贴", "Shift+Enter", "IconTextFields", "SecondaryBrush", vm.CopyPlainSelectedCommand, null, hasEntry));

        // Exact 04_special_paste_editor Special Paste Submenu
        items.Add(new MenuItem
        {
            Header = BuildHeader("特殊粘贴", null, isDanger: false),
            Icon = CreateIcon("IconAutoFixHigh", "PrimaryBrush"),
            ItemsSource = BuildSpecialPasteItems(vm, target, hasEntry)
        });

        items.Add(new Separator());

        var pinLabel = target?.IsPinned == true ? "取消置顶" : "置顶 / 永久保留";
        items.Add(CreateFluentItem(pinLabel, "Ctrl+P", "IconKeep", "PrimaryBrush", vm.TogglePinCommand, target, hasEntry));

        // Assign to Group Submenu
        var groupSubItems = new List<object>();
        foreach (var group in vm.Groups)
        {
            groupSubItems.Add(CreateSimpleItem(group.Name, vm.AssignCheckedToGroupCommand, group, hasEntry));
        }

        if (groupSubItems.Count > 0)
        {
            groupSubItems.Add(new Separator());
        }

        groupSubItems.Add(CreateSimpleItem("移出当前分组", vm.AssignCheckedToGroupCommand, null, hasEntry));
        items.Add(new MenuItem
        {
            Header = BuildHeader("加入分组", null, isDanger: false),
            Icon = CreateIcon("IconFolderOpen", "SecondaryBrush"),
            ItemsSource = groupSubItems
        });

        items.Add(CreateFluentItem("编辑剪辑内容", "Ctrl+E", "IconEdit", "OnSurfaceVariantBrush", vm.RequestEditClipModalCommand, target, hasEntry));
        items.Add(CreateFluentItem("加入顺序粘贴队列", null, "IconMergeType", "SecondaryBrush", vm.EnqueueCheckedToPasteQueueCommand, null, hasEntry));

        // Send to LAN Peers Submenu
        var lanItems = new List<object>();
        foreach (var peer in vm.LanPeers)
        {
            lanItems.Add(CreateSimpleItem($"{peer.DeviceName} ({peer.Host})", vm.SendEntryToLanPeerCommand, peer, hasEntry));
        }

        if (lanItems.Count == 0)
        {
            lanItems.Add(CreateSimpleItem("尚未配对局域网设备...", vm.RequestOpenLanPairingCommand, null, true));
        }

        items.Add(new MenuItem
        {
            Header = BuildHeader("发送到局域网设备", null, isDanger: false),
            Icon = CreateIcon("IconLan", "InfoIconBrush"),
            ItemsSource = lanItems
        });

        items.Add(new Separator());
        items.Add(CreateFluentItem("删除此条记录", "Del", "IconDelete", "ErrorBrush", vm.DeleteEntryCommand, target, hasEntry, isDanger: true));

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
            CreateSpecialItem(vm, "句首大写 (Sentence case)", SpecialPasteTransform.SentenceCase, hasEntry),
            CreateSpecialItem(vm, "反转大小写 (iNVERT cASE)", SpecialPasteTransform.InvertCase, hasEntry),
            CreateSpecialItem(vm, "驼峰命名 (camelCase)", SpecialPasteTransform.CamelCase, hasEntry),
            new Separator(),
            CreateSpecialItem(vm, "去除首尾空白 (Trim)", SpecialPasteTransform.TrimWhitespace, hasEntry),
            CreateSpecialItem(vm, "去除空行 (Remove Empty Lines)", SpecialPasteTransform.RemoveEmptyLines, hasEntry),
            CreateSpecialItem(vm, "合并多行为单行 (Join)", SpecialPasteTransform.RemoveLineFeeds, hasEntry),
            CreateSpecialItem(vm, "格式化 JSON / SQL", SpecialPasteTransform.FormatJsonOrSql, hasEntry),
            CreateSpecialItem(vm, "Base64 编解码", SpecialPasteTransform.Base64Toggle, hasEntry),
            CreateSpecialItem(vm, "Posixify 路径 (\\ → /)", SpecialPasteTransform.PosixifyPaths, hasEntry),
            CreateSpecialItem(vm, "URL 友好格式 (url-slug)", SpecialPasteTransform.Slugify, hasEntry),
            CreateSpecialItem(vm, "仅保留 ASCII 字符", SpecialPasteTransform.AsciiOnly, hasEntry),
            new Separator(),
            CreateSpecialItem(vm, "粘贴并追加 1 个换行", SpecialPasteTransform.AppendOneLineFeed, hasEntry),
            CreateSpecialItem(vm, "粘贴并追加 2 个换行", SpecialPasteTransform.AppendTwoLineFeeds, hasEntry),
            CreateSimpleItem("粘贴并移至列表顶部", vm.PasteAndMoveToTopCommand, target, hasEntry),
            new Separator(),
            CreateSpecialItem(vm, "插入新 GUID", SpecialPasteTransform.NewGuid, true),
            CreateSpecialItem(vm, "插入当前日期时间", SpecialPasteTransform.CurrentDateTime, true),
            CreateSpecialItem(vm, "展开模板变量 ({{date}}/{{uuid}})", SpecialPasteTransform.ExpandTemplate, hasEntry)
        ];
    }

    private static MenuItem CreateFluentItem(
        string label,
        string? shortcut,
        string iconKey,
        string iconBrushKey,
        System.Windows.Input.ICommand command,
        object? parameter,
        bool isEnabled,
        bool isDanger = false)
    {
        return new MenuItem
        {
            Header = BuildHeader(label, shortcut, isDanger),
            Icon = CreateIcon(iconKey, iconBrushKey),
            Command = command,
            CommandParameter = parameter,
            IsEnabled = isEnabled
        };
    }

    private static Control BuildHeader(string label, string? shortcut, bool isDanger)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            MinWidth = 176
        };

        var title = new TextBlock
        {
            Text = label,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (isDanger)
        {
            title.Bind(TextBlock.ForegroundProperty, title.GetResourceObservable("ErrorBrush"));
        }

        Grid.SetColumn(title, 0);
        grid.Children.Add(title);

        if (!string.IsNullOrWhiteSpace(shortcut))
        {
            var kbd = new TextBlock
            {
                Text = shortcut,
                FontSize = 11,
                Margin = new Thickness(16, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            kbd.Bind(TextBlock.FontFamilyProperty, kbd.GetResourceObservable("MonoFontFamily"));
            kbd.Bind(TextBlock.ForegroundProperty, kbd.GetResourceObservable(isDanger ? "ErrorBrush" : "OnSurfaceVariantBrush"));
            Grid.SetColumn(kbd, 1);
            grid.Children.Add(kbd);
        }

        return grid;
    }

    private static PathIcon? CreateIcon(string resourceKey, string brushKey)
    {
        if (Application.Current is null ||
            !Application.Current.TryGetResource(resourceKey, Application.Current.ActualThemeVariant, out var res) ||
            res is not StreamGeometry geom)
        {
            return null;
        }

        var icon = new PathIcon
        {
            Data = geom,
            Width = 14,
            Height = 14
        };
        icon.Bind(PathIcon.ForegroundProperty, icon.GetResourceObservable(brushKey));
        return icon;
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

    private static MenuItem CreateSimpleItem(string header, System.Windows.Input.ICommand command, object? parameter, bool isEnabled)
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
