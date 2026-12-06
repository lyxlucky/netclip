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
}
