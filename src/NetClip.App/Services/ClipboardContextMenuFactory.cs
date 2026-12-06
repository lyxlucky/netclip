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
        var settings = vm.CurrentSettingsSnapshot;
        var plainShortcut = string.IsNullOrWhiteSpace(settings.InWindowPlainPasteShortcut) ? "Shift+Enter" : settings.InWindowPlainPasteShortcut;
        var pinShortcut = string.IsNullOrWhiteSpace(settings.InWindowPinShortcut) ? "Ctrl+P" : settings.InWindowPinShortcut;

        var menu = new ContextMenu();
        var items = new List<object>();

        items.Add(CreateFluentItem("立即粘贴", "Enter", "IconContentPaste", "PrimaryBrush", vm.PasteSelectedCommand, null, hasEntry));
        items.Add(CreateFluentItem("纯文本粘贴", plainShortcut, "IconTextFields", "SecondaryBrush", vm.CopyPlainSelectedCommand, null, hasEntry));

        if (target is { HasAnyLatex: true })
        {
            items.Add(CreateFluentItem("复制为高清 PNG 图片", null, "IconImage", "PrimaryBrush", vm.CopySelectedLatexAsPngCommand, target, true));
        }

        if (target is { HasOpenableUrl: true })
        {
            items.Add(CreateFluentItem("在默认浏览器中打开链接", null, "IconOpenInNew", "SecondaryBrush", vm.OpenSelectedUrlCommand, target, true));
            items.Add(CreateFluentItem("复制纯净链接（去除追踪参数）", null, "IconLink", "SecondaryBrush", vm.CopyCleanSelectedUrlCommand, target, true));
            items.Add(CreateFluentItem("复制为 Markdown 链接", null, "IconCode", "SecondaryBrush", vm.CopySelectedUrlAsMarkdownCommand, target, true));
        }

        // Categorized Special Paste Submenu (4 logical sub-groups)
        items.Add(new MenuItem
        {
            Header = BuildHeader("特殊粘贴", null, isDanger: false),
            Icon = CreateIcon("IconAutoFixHigh", "PrimaryBrush"),
            ItemsSource = BuildSpecialPasteItems(vm, target, hasEntry)
        });

        items.Add(new Separator());

        var pinLabel = target?.IsPinned == true ? "取消置顶" : "置顶 / 永久保留";
        items.Add(CreateFluentItem(pinLabel, pinShortcut, "IconKeep", "PrimaryBrush", vm.TogglePinCommand, target, hasEntry));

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

        // Send to LAN Peers Submenu (filter out disabled & ReceiveOnly peers, and disable for CF_HDROP Files)
        var canSendToLan = hasEntry && target is { IsFiles: false };
        var lanItems = new List<object>();
        foreach (var peer in vm.LanPeers.Where(p => p.IsEnabled && p.Direction != NetClip.Core.Models.LanSyncDirection.ReceiveOnly))
        {
            lanItems.Add(CreateSimpleItem($"{peer.DeviceName} ({peer.Host})", vm.SendEntryToLanPeerCommand, peer, canSendToLan));
        }

        if (lanItems.Count == 0)
        {
            lanItems.Add(CreateSimpleItem("尚未配对可发送的局域网设备...", vm.RequestOpenLanPairingCommand, null, true));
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
        var isTextEntry = hasEntry && target is { IsText: true };

        var caseSubmenu = new MenuItem
        {
            Header = BuildHeader("大小写转换", null, isDanger: false),
            Icon = CreateIcon("IconTextFields", "SecondaryBrush"),
            IsEnabled = isTextEntry,
            ItemsSource = new object[]
            {
                CreateSpecialItem(vm, "转为全大写 (UPPERCASE)", SpecialPasteTransform.UpperCase, isTextEntry),
                CreateSpecialItem(vm, "转为全小写 (lowercase)", SpecialPasteTransform.LowerCase, isTextEntry),
                CreateSpecialItem(vm, "首字母大写 (Title Case)", SpecialPasteTransform.CapitalizeWords, isTextEntry),
                CreateSpecialItem(vm, "句首大写 (Sentence case)", SpecialPasteTransform.SentenceCase, isTextEntry),
                CreateSpecialItem(vm, "反转大小写 (iNVERT cASE)", SpecialPasteTransform.InvertCase, isTextEntry),
                CreateSpecialItem(vm, "驼峰命名 (camelCase)", SpecialPasteTransform.CamelCase, isTextEntry)
            }
        };

        var formatSubmenu = new MenuItem
        {
            Header = BuildHeader("空白与代码整理", null, isDanger: false),
            Icon = CreateIcon("IconCode", "SecondaryBrush"),
            IsEnabled = isTextEntry,
            ItemsSource = new object[]
            {
                CreateSpecialItem(vm, "去除首尾空白 (Trim)", SpecialPasteTransform.TrimWhitespace, isTextEntry),
                CreateSpecialItem(vm, "去除空行 (Remove Empty Lines)", SpecialPasteTransform.RemoveEmptyLines, isTextEntry),
                CreateSpecialItem(vm, "合并多行为单行 (Join)", SpecialPasteTransform.RemoveLineFeeds, isTextEntry),
                new Separator(),
                CreateSpecialItem(vm, "格式化 JSON / SQL", SpecialPasteTransform.FormatJsonOrSql, isTextEntry),
                CreateSpecialItem(vm, "Base64 编解码", SpecialPasteTransform.Base64Toggle, isTextEntry),
                CreateSpecialItem(vm, "Posixify 路径 (\\ → /)", SpecialPasteTransform.PosixifyPaths, isTextEntry),
                CreateSpecialItem(vm, "URL 友好格式 (url-slug)", SpecialPasteTransform.Slugify, isTextEntry),
                CreateSpecialItem(vm, "仅保留 ASCII 字符", SpecialPasteTransform.AsciiOnly, isTextEntry)
            }
        };

        var pasteBoostSubmenu = new MenuItem
        {
            Header = BuildHeader("粘贴增强", null, isDanger: false),
            Icon = CreateIcon("IconContentPaste", "PrimaryBrush"),
            IsEnabled = hasEntry,
            ItemsSource = new object[]
            {
                CreateSpecialItem(vm, "粘贴并追加 1 个换行", SpecialPasteTransform.AppendOneLineFeed, isTextEntry),
                CreateSpecialItem(vm, "粘贴并追加 2 个换行", SpecialPasteTransform.AppendTwoLineFeeds, isTextEntry),
                new Separator(),
                CreateSimpleItem("粘贴并移至列表顶部", vm.PasteAndMoveToTopCommand, target, hasEntry)
            }
        };

        var dynamicSubmenu = new MenuItem
        {
            Header = BuildHeader("动态生成与模板", null, isDanger: false),
            Icon = CreateIcon("IconAutoFixHigh", "PrimaryBrush"),
            ItemsSource = new object[]
            {
                CreateSpecialItem(vm, "展开模板变量 ({{date}}/{{uuid}})", SpecialPasteTransform.ExpandTemplate, isTextEntry),
                new Separator(),
                CreateSpecialItem(vm, "插入新 GUID", SpecialPasteTransform.NewGuid, true),
                CreateSpecialItem(vm, "插入当前日期时间", SpecialPasteTransform.CurrentDateTime, true)
            }
        };

        var formulaLinkSubmenu = new MenuItem
        {
            Header = BuildHeader("公式与链接整理", null, isDanger: false),
            Icon = CreateIcon("IconFunctions", "SecondaryBrush"),
            IsEnabled = isTextEntry,
            ItemsSource = new object[]
            {
                CreateSpecialItem(vm, "包裹为行内公式 ($...$)", SpecialPasteTransform.WrapLatexInline, isTextEntry),
                CreateSpecialItem(vm, "包裹为块级公式 ($$...$$)", SpecialPasteTransform.WrapLatexDisplay, isTextEntry),
                CreateSpecialItem(vm, "剥离 LaTeX 定界符", SpecialPasteTransform.StripLatexDelimiters, isTextEntry),
                new Separator(),
                CreateSpecialItem(vm, "清理 URL 追踪参数 (纯净链接)", SpecialPasteTransform.CleanUrlTrackingParams, isTextEntry)
            }
        };

        return
        [
            caseSubmenu,
            formatSubmenu,
            formulaLinkSubmenu,
            pasteBoostSubmenu,
            dynamicSubmenu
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
