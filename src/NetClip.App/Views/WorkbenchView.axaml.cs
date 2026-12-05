using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using NetClip.App.Services;
using NetClip.App.ViewModels;

namespace NetClip.App.Views;

public partial class WorkbenchView : UserControl
{
    public WorkbenchView()
    {
        InitializeComponent();
        WorkbenchClipList.AddHandler(PointerPressedEvent, OnClipListTunnelPointerPressed, RoutingStrategies.Tunnel);
    }

    public void FocusSearch()
    {
        WorkbenchSearchBox.Focus();
        WorkbenchSearchBox.SelectAll();
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
            e.Source is not Button &&
            TopLevel.GetTopLevel(this) is Window win)
        {
            if (e.ClickCount == 2)
            {
                win.WindowState = win.WindowState == WindowState.Maximized
                    ? WindowState.Normal
                    : WindowState.Maximized;
            }
            else
            {
                win.BeginMoveDrag(e);
            }
        }
    }

    private void OnMinimizeClicked(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window win)
        {
            win.WindowState = WindowState.Minimized;
        }
    }

    private void OnMaximizeRestoreClicked(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window win)
        {
            win.WindowState = win.WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
        }
    }

    private void OnCloseClicked(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window win)
        {
            win.Hide();
        }
    }

    private void OnRowCheckboxClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            vm.UpdateCheckedStats();
        }
    }

    private void OnListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && vm.SelectedEntry is not null)
        {
            vm.PasteSelectedCommand.Execute(null);
        }
    }

    private void OnEntryContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control control || DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        var entry = control.DataContext as ClipboardEntryViewModel ?? vm.SelectedEntry;
        if (entry is not null)
        {
            vm.SelectedEntry = entry;
        }

        var menu = ClipboardContextMenuFactory.BuildForEntry(vm, entry);
        menu.Open(control);
        e.Handled = true;
    }

    private void OnSpecialPasteFlyoutClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control control || DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        var flyout = ClipboardContextMenuFactory.BuildSpecialPasteFlyout(vm);
        flyout.ShowAt(control);
    }

    private void OnMoveToGroupToolbarClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control control || DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        var flyout = new MenuFlyout();
        foreach (var group in vm.Groups)
        {
            flyout.Items.Add(new MenuItem
            {
                Header = group.Name,
                Command = vm.AssignCheckedToGroupCommand,
                CommandParameter = group
            });
        }

        if (vm.Groups.Count > 0)
        {
            flyout.Items.Add(new Separator());
        }

        flyout.Items.Add(new MenuItem
        {
            Header = "移出当前分组",
            Command = vm.AssignCheckedToGroupCommand,
            CommandParameter = null
        });

        flyout.ShowAt(control);
    }

    private void OnInspectorImagePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        SampleImagePixel(e, forceSample: true);
    }

    private void OnInspectorImagePointerMoved(object? sender, PointerEventArgs e)
    {
        if (DataContext is MainWindowViewModel { IsEyedropperActive: true })
        {
            SampleImagePixel(e, forceSample: false);
        }
    }

    private void SampleImagePixel(PointerEventArgs e, bool forceSample)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (!forceSample && !vm.IsEyedropperActive) return;
        if (InspectorPreviewImage.Bounds.Width <= 1 || InspectorPreviewImage.Bounds.Height <= 1) return;

        var pos = e.GetPosition(InspectorPreviewImage);
        var nx = Math.Clamp(pos.X / InspectorPreviewImage.Bounds.Width, 0, 1);
        var ny = Math.Clamp(pos.Y / InspectorPreviewImage.Bounds.Height, 0, 1);
        vm.TryPickInspectorPixel(nx, ny);
    }

    // Drag-to-Group support
    private async void OnClipListTunnelPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(WorkbenchClipList).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (e.Source is Visual v && v.FindAncestorOfType<CheckBox>() is not null)
        {
            return;
        }

        await Task.CompletedTask;
    }

    private void OnGroupButtonDragOver(object? sender, DragEventArgs e)
    {
        if (sender is Button btn)
        {
            btn.Classes.Add("drop-target");
        }

        e.DragEffects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void OnGroupButtonDragLeave(object? sender, DragEventArgs e)
    {
        if (sender is Button btn)
        {
            btn.Classes.Remove("drop-target");
        }
    }

    private void OnGroupButtonDrop(object? sender, DragEventArgs e)
    {
        if (sender is Button btn)
        {
            btn.Classes.Remove("drop-target");
            if (btn.DataContext is ClipGroupViewModel group && DataContext is MainWindowViewModel vm)
            {
                vm.AssignCheckedToGroupCommand.Execute(group);
            }
        }

        e.Handled = true;
    }
}
