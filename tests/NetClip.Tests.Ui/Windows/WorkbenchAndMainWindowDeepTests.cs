using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using NetClip.App.Controls;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.App.Views;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Ui.Windows;

[Trait(TestCategories.Key, TestCategories.Ui)]
public sealed class WorkbenchAndMainWindowDeepTests
{
    [AvaloniaFact]
    public void MainWindow_IsInsideDedicatedZoomSurface_DetectsImageScrollViewerAndNonCompactLatexOnly()
    {
        MainWindow.IsInsideDedicatedZoomSurface(null).Should().BeFalse();

        var plainText = new TextBlock { Text = "hello" };
        var image = new Image();
        var taggedBorder = new Border { Tag = "InspectorImageZoomSurface", Child = new TextBlock() };
        var zoomScroll = new ScrollViewer { Name = "InspectorZoomScrollViewer", Content = new TextBlock() };
        var fullLatex = new LatexFormulaView { CompactMode = false };
        var compactLatex = new LatexFormulaView { CompactMode = true };

        var host = new Window
        {
            Width = 400,
            Height = 300,
            Content = new StackPanel
            {
                Children = { plainText, image, taggedBorder, zoomScroll, fullLatex, compactLatex }
            }
        };
        host.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            MainWindow.IsInsideDedicatedZoomSurface(plainText).Should().BeFalse();
            MainWindow.IsInsideDedicatedZoomSurface(image).Should().BeTrue();
            MainWindow.IsInsideDedicatedZoomSurface((Visual)taggedBorder.Child!).Should().BeTrue();
            MainWindow.IsInsideDedicatedZoomSurface((Visual)zoomScroll.Content!).Should().BeTrue();
            MainWindow.IsInsideDedicatedZoomSurface(fullLatex).Should().BeTrue();
            MainWindow.IsInsideDedicatedZoomSurface(compactLatex).Should().BeFalse();
        }
        finally
        {
            host.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_KeyboardShortcuts_MaximizeChrome_CloseToHide_AndWorkbenchGroupDragDrop()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("WorkbenchDeepUi");
        var customGroup = await ws.HistoryService.CreateGroupAsync("架构文档", "测试拖拽归组");
        var entry1 = await ws.HistoryService.CreateManualTextClipAsync("First clip to drag into group");
        ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        var entry2 = await ws.HistoryService.CreateManualTextClipAsync("Second clip for shortcuts");

        using var vm = ws.CreateMainWindowViewModel(
            uiPost: action => action(),
            searchDebounceMs: 0);
        await vm.RefreshAsync();

        var settingsRequestedTab = string.Empty;
        vm.OpenSettingsWindowRequested += (_, tab) => settingsRequestedTab = tab;

        NetClip.Core.Models.ClipboardEntry? editRequestedEntry = null;
        vm.OpenClipEditorRequested += (_, e) => editRequestedEntry = e;

        var window = new MainWindow(vm, ws.ForegroundWindowService, ws.DataTransferService);
        window.ShowWorkbench(new nint(0x3333));
        Dispatcher.UIThread.RunJobs();

        try
        {
            window.IsVisible.Should().BeTrue();
            window.CapturedTargetWindowHandle.Should().Be(new nint(0x3333));

            var workbench = window.GetVisualDescendants().OfType<WorkbenchView>().Single();

            // 1. Maximize / Normal chrome sync
            window.WindowState = WindowState.Maximized;
            Dispatcher.UIThread.RunJobs();
            window.WindowState = WindowState.Normal;
            Dispatcher.UIThread.RunJobs();
            workbench.UpdateMaximizeIcon(true);
            workbench.UpdateMaximizeIcon(false);

            // 2. Keyboard shortcuts: Ctrl+, (settings), Ctrl+E (edit), Ctrl+F (focus search), Ctrl+0 (reset zoom)
            vm.SelectedEntry = vm.Entries.First(e => e.Id == entry2!.Id);
            window.KeyPressQwerty(PhysicalKey.Comma, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            settingsRequestedTab.Should().Be("general");

            window.KeyPressQwerty(PhysicalKey.E, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            editRequestedEntry.Should().NotBeNull();
            editRequestedEntry!.Id.Should().Be(entry2!.Id);

            window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();

            vm.AdjustTypographyZoom(+2).Should().BeTrue();
            window.KeyPressQwerty(PhysicalKey.Digit0, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            vm.QuickListFontSize.Should().Be(NetClip.Core.Models.AppSettings.DefaultListFontSize);

            // 3. Real DragOver -> DragLeave -> Drop onto custom group sidebar button assigns entry in SQLite!
            var groupBtn = workbench.GetVisualDescendants()
                .OfType<Button>()
                .FirstOrDefault(b => b.DataContext is ClipGroupViewModel g && g.Id == customGroup.Id);
            groupBtn.Should().NotBeNull("Custom group button should be rendered in Workbench sidebar");

            var transfer = new DataTransfer();
            var idItem = new DataTransferItem();
            idItem.Set(ClipboardDragDropHelper.EntryIdFormat, entry1!.Id.ToString());
            transfer.Add(idItem);

            var dragOverArgs = new DragEventArgs(DragDrop.DragOverEvent, transfer, groupBtn!, new Point(10, 10), KeyModifiers.None);
            groupBtn!.RaiseEvent(dragOverArgs);
            groupBtn.Classes.Should().Contain("drop-target");
            dragOverArgs.DragEffects.Should().Be(DragDropEffects.Move);

            var dragLeaveArgs = new DragEventArgs(DragDrop.DragLeaveEvent, transfer, groupBtn, new Point(10, 10), KeyModifiers.None);
            groupBtn.RaiseEvent(dragLeaveArgs);
            groupBtn.Classes.Should().NotContain("drop-target");

            var dropArgs = new DragEventArgs(DragDrop.DropEvent, transfer, groupBtn, new Point(10, 10), KeyModifiers.None);
            groupBtn.RaiseEvent(dropArgs);
            Dispatcher.UIThread.RunJobs();

            await AsyncWaitHelper.EnsureUntilAsync(
                () =>
                {
                    var updated = ws.HistoryService.GetByIdAsync(entry1.Id).GetAwaiter().GetResult();
                    return updated?.GroupId == customGroup.Id;
                },
                "Dropping entry onto Workbench sidebar group button did not persist GroupId.",
                pump: () => Dispatcher.UIThread.RunJobs());

            // 4. Closing without AllowFinalClose() hides instead of closing
            window.Close();
            Dispatcher.UIThread.RunJobs();
            window.IsVisible.Should().BeFalse();

            // ToggleFromTray brings it right back
            window.ToggleFromTray(new nint(0x4444));
            Dispatcher.UIThread.RunJobs();
            window.IsVisible.Should().BeTrue();
        }
        finally
        {
            window.AllowFinalClose();
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_SearchLifecycle_ClearsOnHide_PreservesOnMinimize_HandlesEsc_AndFocusesOnShow()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("WorkbenchSearchLifecycleUi");
        await ws.HistoryService.CreateManualTextClipAsync("Alpha workbench search target");
        ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        await ws.HistoryService.CreateManualTextClipAsync("Beta workbench other entry");
        ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        await ws.HistoryService.CreateManualTextClipAsync("Gamma workbench third entry");

        using var vm = ws.CreateMainWindowViewModel(
            uiPost: action => Dispatcher.UIThread.Post(action),
            searchDebounceMs: 0);
        await vm.RefreshAsync();

        var window = new MainWindow(vm, ws.ForegroundWindowService, ws.DataTransferService);
        window.ShowWorkbench(new nint(0x5555));
        Dispatcher.UIThread.RunJobs();

        try
        {
            var workbench = window.GetVisualDescendants().OfType<WorkbenchView>().Single();
            var searchBox = workbench.FindControl<TextBox>("WorkbenchSearchBox")!;
            var clipList = workbench.FindControl<ListBox>("WorkbenchClipList")!;

            // 1. Opening workbench focuses the search box
            searchBox.IsFocused.Should().BeTrue("ShowWorkbench should focus the search box");

            // 2. Minimizing and restoring preserves the active search query
            vm.SearchText = "Alpha";
            await AsyncWaitHelper.EnsureUntilAsync(
                () => vm.Entries.Count == 1,
                "Search filter did not narrow entries to 1 before minimize.",
                pump: () => Dispatcher.UIThread.RunJobs());

            window.WindowState = WindowState.Minimized;
            Dispatcher.UIThread.RunJobs();
            vm.SearchText.Should().Be("Alpha", "minimizing workbench should preserve active search text");

            window.ShowWorkbench(new nint(0x5556));
            Dispatcher.UIThread.RunJobs();
            window.WindowState.Should().Be(WindowState.Normal);
            vm.SearchText.Should().Be("Alpha", "restoring minimized workbench should preserve active search text");
            searchBox.IsFocused.Should().BeTrue();

            // 3. Pressing Esc inside search box clears search without hiding workbench
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            vm.SearchText.Should().BeEmpty("Esc should clear active search text in workbench");
            window.IsVisible.Should().BeTrue("Esc in workbench should not hide the main window");
            await AsyncWaitHelper.EnsureUntilAsync(
                () => vm.Entries.Count == 3,
                "Clearing search via Esc did not restore all 3 entries.",
                pump: () => Dispatcher.UIThread.RunJobs());

            // 4. Pressing Esc while focused in another TextBox (inline New Group input) must not clear SearchText
            vm.SearchText = "Beta";
            await AsyncWaitHelper.EnsureUntilAsync(
                () => vm.Entries.Count == 1,
                "Search filter did not narrow entries to Beta.",
                pump: () => Dispatcher.UIThread.RunJobs());

            vm.IsSidebarNewGroupOpen = true;
            Dispatcher.UIThread.RunJobs();
            var newGroupBox = workbench.GetVisualDescendants()
                .OfType<TextBox>()
                .First(tb => !workbench.IsSearchTextBox(tb) && tb.IsEffectivelyVisible);
            newGroupBox.Focus();
            Dispatcher.UIThread.RunJobs();

            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            vm.SearchText.Should().Be("Beta", "Esc while typing in a non-search TextBox must not clear search text");
            vm.IsSidebarNewGroupOpen = false;
            Dispatcher.UIThread.RunJobs();

            // 5. Pressing Esc while focused on a clip list item clears search without stealing focus back to search box
            var clipItem = clipList.ContainerFromItem(vm.SelectedEntry!) as Control
                           ?? clipList.GetVisualDescendants().OfType<ListBoxItem>().First();
            clipItem.Focus();
            Dispatcher.UIThread.RunJobs();
            clipItem.IsFocused.Should().BeTrue();
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            vm.SearchText.Should().BeEmpty();
            window.IsVisible.Should().BeTrue();
            searchBox.IsFocused.Should().BeFalse("clearing search from clip list should not steal focus away from list shortcuts");

            // 6. Closing workbench (hides to tray) clears search so reopening shows all entries and focuses search box
            vm.SearchText = "Gamma";
            await AsyncWaitHelper.EnsureUntilAsync(
                () => vm.Entries.Count == 1,
                "Search filter did not narrow entries to Gamma.",
                pump: () => Dispatcher.UIThread.RunJobs());

            window.Close();
            Dispatcher.UIThread.RunJobs();
            window.IsVisible.Should().BeFalse();
            vm.SearchText.Should().BeEmpty("closing/hiding workbench should clear search text");

            window.ShowWorkbench(new nint(0x5557));
            Dispatcher.UIThread.RunJobs();
            window.IsVisible.Should().BeTrue();
            vm.SearchText.Should().BeEmpty();
            searchBox.IsFocused.Should().BeTrue("reopening workbench should focus the search box");
            await AsyncWaitHelper.EnsureUntilAsync(
                () => vm.Entries.Count == 3,
                "Reopening workbench after close did not restore all 3 entries.",
                pump: () => Dispatcher.UIThread.RunJobs());

            // 7. Hiding directly via Hide() (e.g., titlebar X button, hotkey toggle, or auto-hide after paste) also clears search
            vm.SearchText = "Alpha";
            await AsyncWaitHelper.EnsureUntilAsync(
                () => vm.Entries.Count == 1,
                "Search filter did not narrow entries to Alpha.",
                pump: () => Dispatcher.UIThread.RunJobs());

            window.Hide();
            Dispatcher.UIThread.RunJobs();
            vm.SearchText.Should().BeEmpty("hiding workbench via Hide() should clear search text");
            await AsyncWaitHelper.EnsureUntilAsync(
                () => vm.Entries.Count == 3,
                "Hiding workbench did not refresh entries back to full history.",
                pump: () => Dispatcher.UIThread.RunJobs());
        }
        finally
        {
            window.AllowFinalClose();
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
