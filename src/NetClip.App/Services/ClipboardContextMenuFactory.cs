using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NetClip.App.ViewModels;
using NetClip.Core.Localization;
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

        items.Add(CreateFluentItem(Loc.T(LKeys.ContextMenu_PasteNow), "Enter", "IconContentPaste", "PrimaryBrush", vm.PasteSelectedCommand, null, hasEntry));
        items.Add(CreateFluentItem(Loc.T(LKeys.ContextMenu_PastePlainText), plainShortcut, "IconTextFields", "SecondaryBrush", vm.CopyPlainSelectedCommand, null, hasEntry));

        if (target is { HasAnyLatex: true })
        {
            items.Add(CreateFluentItem(Loc.T(LKeys.ContextMenu_CopyLatexPng), null, "IconImage", "PrimaryBrush", vm.CopySelectedLatexAsPngCommand, target, true));
        }

        if (target is { HasOpenableUrl: true })
        {
            items.Add(CreateFluentItem(Loc.T(LKeys.ContextMenu_OpenUrl), null, "IconOpenInNew", "SecondaryBrush", vm.OpenSelectedUrlCommand, target, true));
            items.Add(CreateFluentItem(Loc.T(LKeys.ContextMenu_CopyCleanUrl), null, "IconLink", "SecondaryBrush", vm.CopyCleanSelectedUrlCommand, target, true));
            items.Add(CreateFluentItem(Loc.T(LKeys.ContextMenu_CopyUrlMarkdown), null, "IconCode", "SecondaryBrush", vm.CopySelectedUrlAsMarkdownCommand, target, true));
        }

        // Categorized Special Paste Submenu (4 logical sub-groups)
        items.Add(new MenuItem
        {
            Header = BuildHeader(Loc.T(LKeys.ContextMenu_SpecialPaste), null, isDanger: false),
            Icon = CreateIcon("IconAutoFixHigh", "PrimaryBrush"),
            ItemsSource = BuildSpecialPasteItems(vm, target, hasEntry)
        });

        items.Add(new Separator());

        var pinLabel = target?.IsPinned == true ? Loc.T(LKeys.ContextMenu_Unpin) : Loc.T(LKeys.ContextMenu_Pin);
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

        groupSubItems.Add(CreateSimpleItem(Loc.T(LKeys.ContextMenu_RemoveFromGroup), vm.AssignCheckedToGroupCommand, null, hasEntry));
        items.Add(new MenuItem
        {
            Header = BuildHeader(Loc.T(LKeys.ContextMenu_AssignToGroup), null, isDanger: false),
            Icon = CreateIcon("IconFolderOpen", "SecondaryBrush"),
            ItemsSource = groupSubItems
        });

        items.Add(CreateFluentItem(Loc.T(LKeys.ContextMenu_EditClip), "Ctrl+E", "IconEdit", "OnSurfaceVariantBrush", vm.RequestEditClipModalCommand, target, hasEntry));
        items.Add(CreateFluentItem(Loc.T(LKeys.ContextMenu_AddToPasteQueue), null, "IconMergeType", "SecondaryBrush", vm.EnqueueCheckedToPasteQueueCommand, null, hasEntry));

        // Send to LAN Peers Submenu (filter out disabled & ReceiveOnly peers, and disable for CF_HDROP Files)
        var canSendToLan = hasEntry && target is { IsFiles: false };
        var lanItems = new List<object>();
        foreach (var peer in vm.LanPeers.Where(p => p.IsEnabled && p.Direction != NetClip.Core.Models.LanSyncDirection.ReceiveOnly))
        {
            lanItems.Add(CreateSimpleItem($"{peer.DeviceName} ({peer.Host})", vm.SendEntryToLanPeerCommand, peer, canSendToLan));
        }

        if (lanItems.Count == 0)
        {
            lanItems.Add(CreateSimpleItem(Loc.T(LKeys.ContextMenu_NoPairedLanPeer), vm.RequestOpenLanPairingCommand, null, true));
        }

        items.Add(new MenuItem
        {
            Header = BuildHeader(Loc.T(LKeys.ContextMenu_SendToLan), null, isDanger: false),
            Icon = CreateIcon("IconLan", "InfoIconBrush"),
            ItemsSource = lanItems
        });

        items.Add(new Separator());
        items.Add(CreateFluentItem(Loc.T(LKeys.ContextMenu_DeleteClip), "Del", "IconDelete", "ErrorBrush", vm.DeleteEntryCommand, target, hasEntry, isDanger: true));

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
            Header = BuildHeader(Loc.T(LKeys.ContextMenu_Sub_Case), null, isDanger: false),
            Icon = CreateIcon("IconTextFields", "SecondaryBrush"),
            IsEnabled = isTextEntry,
            ItemsSource = new object[]
            {
                CreateSpecialItem(vm, Loc.T(LKeys.ContextMenu_Sub_CaseUpper), SpecialPasteTransform.UpperCase, isTextEntry),
                CreateSpecialItem(vm, Loc.T(LKeys.ContextMenu_Sub_CaseLower), SpecialPasteTransform.LowerCase, isTextEntry),
                CreateSpecialItem(vm, Loc.T(LKeys.ContextMenu_Sub_CaseTitle), SpecialPasteTransform.CapitalizeWords, isTextEntry),
                CreateSpecialItem(vm, Loc.T(LKeys.ContextMenu_Sub_CaseSentence), SpecialPasteTransform.SentenceCase, isTextEntry),
                CreateSpecialItem(vm, Loc.T(LKeys.ContextMenu_Sub_CaseInvert), SpecialPasteTransform.InvertCase, isTextEntry),
                CreateSpecialItem(vm, Loc.T(LKeys.ContextMenu_Sub_CaseCamel), SpecialPasteTransform.CamelCase, isTextEntry)
            }
        };

        var formatSubmenu = new MenuItem
        {
            Header = BuildHeader(Loc.T(LKeys.ContextMenu_Sub_Format), null, isDanger: false),
            Icon = CreateIcon("IconCode", "SecondaryBrush"),
            IsEnabled = isTextEntry,
            ItemsSource = new object[]
            {
                CreateSpecialItem(vm, Loc.T(LKeys.ContextMenu_Sub_Trim), SpecialPasteTransform.TrimWhitespace, isTextEntry),
                CreateSpecialItem(vm, Loc.T(LKeys.ContextMenu_Sub_RemoveEmptyLines), SpecialPasteTransform.RemoveEmptyLines, isTextEntry),
                CreateSpecialItem(vm, Loc.T(LKeys.ContextMenu_Sub_JoinLines), SpecialPasteTransform.RemoveLineFeeds, isTextEntry),
                new Separator(),
                CreateSpecialItem(vm, Loc.T(LKeys.ContextMenu_Sub_FormatJsonSql), SpecialPasteTransform.FormatJsonOrSql, isTextEntry),
                CreateSpecialItem(vm, Loc.T(LKeys.ContextMenu_Sub_Base64Toggle), SpecialPasteTransform.Base64Toggle, isTextEntry),
                CreateSpecialItem(vm, Loc.T(LKeys.ContextMenu_Sub_Posixify), SpecialPasteTransform.PosixifyPaths, isTextEntry),
                CreateSpecialItem(vm, Loc.T(LKeys.ContextMenu_Sub_Slugify), SpecialPasteTransform.Slugify, isTextEntry),
                CreateSpecialItem(vm, Loc.T(LKeys.ContextMenu_Sub_AsciiOnly), SpecialPasteTransform.AsciiOnly, isTextEntry)
            }
        };

        var pasteBoostSubmenu = new MenuItem
        {
            Header = BuildHeader(Loc.T(LKeys.ContextMenu_Sub_PasteBoost), null, isDanger: false),
            Icon = CreateIcon("IconContentPaste", "PrimaryBrush"),
            IsEnabled = hasEntry,
            ItemsSource = new object[]
            {
                CreateSpecialItem(vm, Loc.T(LKeys.ContextMenu_Sub_Append1Lf), SpecialPasteTransform.AppendOneLineFeed, isTextEntry),
                CreateSpecialItem(vm, Loc.T(LKeys.ContextMenu_Sub_Append2Lf), SpecialPasteTransform.AppendTwoLineFeeds, isTextEntry),
                new Separator(),
                CreateSimpleItem(Loc.T(LKeys.ContextMenu_Sub_PasteAndTop), vm.PasteAndMoveToTopCommand, target, hasEntry)
            }
        };

        var dynamicSubmenu = new MenuItem
        {
            Header = BuildHeader(Loc.T(LKeys.ContextMenu_Sub_Dynamic), null, isDanger: false),
            Icon = CreateIcon("IconAutoFixHigh", "PrimaryBrush"),
            ItemsSource = new object[]
            {
                CreateSpecialItem(vm, Loc.T(LKeys.ContextMenu_Sub_ExpandTemplate), SpecialPasteTransform.ExpandTemplate, isTextEntry),
                new Separator(),
                CreateSpecialItem(vm, Loc.T(LKeys.ContextMenu_Sub_InsertGuid), SpecialPasteTransform.NewGuid, true),
                CreateSpecialItem(vm, Loc.T(LKeys.ContextMenu_Sub_InsertDateTime), SpecialPasteTransform.CurrentDateTime, true)
            }
        };

        var formulaLinkSubmenu = new MenuItem
        {
            Header = BuildHeader(Loc.T(LKeys.ContextMenu_Sub_FormulaLink), null, isDanger: false),
            Icon = CreateIcon("IconFunctions", "SecondaryBrush"),
            IsEnabled = isTextEntry,
            ItemsSource = new object[]
            {
                CreateSpecialItem(vm, Loc.T(LKeys.ContextMenu_Sub_WrapLatexInline), SpecialPasteTransform.WrapLatexInline, isTextEntry),
                CreateSpecialItem(vm, Loc.T(LKeys.ContextMenu_Sub_WrapLatexDisplay), SpecialPasteTransform.WrapLatexDisplay, isTextEntry),
                CreateSpecialItem(vm, Loc.T(LKeys.ContextMenu_Sub_StripLatex), SpecialPasteTransform.StripLatexDelimiters, isTextEntry),
                new Separator(),
                CreateSpecialItem(vm, Loc.T(LKeys.ContextMenu_Sub_CleanUrl), SpecialPasteTransform.CleanUrlTrackingParams, isTextEntry)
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
