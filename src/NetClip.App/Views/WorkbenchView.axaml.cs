using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Localization;

namespace NetClip.App.Views;

public partial class WorkbenchView : UserControl
{
    private const double DragThresholdPixels = 6.0;
    private Point? _dragStartPoint;
    private PointerPressedEventArgs? _dragPressEvent;
    private ClipboardEntryViewModel? _dragCandidateEntry;
    private bool _isDraggingEntry;
    private Point? _panStartPoint;
    private Vector _panStartOffset;

    public WorkbenchView()
    {
        InitializeComponent();
        ListBoxRowRecyclingHelper.EnableRowTemplateRecycling(WorkbenchClipList);
        WorkbenchClipList.AddHandler(PointerPressedEvent, OnClipListTunnelPointerPressed, RoutingStrategies.Tunnel);
        WorkbenchClipList.AddHandler(PointerMovedEvent, OnClipListTunnelPointerMoved, RoutingStrategies.Tunnel);
        WorkbenchClipList.AddHandler(PointerReleasedEvent, OnClipListTunnelPointerReleased, RoutingStrategies.Tunnel);
        WorkbenchClipList.AddHandler(ScrollViewer.ScrollChangedEvent, OnClipListScrollChanged);
    }

    private void OnClipListScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (e.Source is not ScrollViewer sv || DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        if (!vm.HasMoreEntries || vm.IsLoadingMore)
        {
            return;
        }

        var remaining = sv.Extent.Height - sv.Viewport.Height - sv.Offset.Y;
        if (sv.Extent.Height > sv.Viewport.Height && remaining <= 120)
        {
            vm.LoadNextPageCommand.Execute(null);
        }
    }

    public void FocusSearch()
    {
        WorkbenchSearchBox.Focus();
        WorkbenchSearchBox.SelectAll();
    }

    public bool IsSearchTextBox(TextBox? textBox) => ReferenceEquals(textBox, WorkbenchSearchBox);

    public void UpdateMaximizeIcon(bool isMaximized)
    {
        MaximizeGlyph.IsVisible = !isMaximized;
        RestoreGlyph.IsVisible = isMaximized;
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
            Header = Loc.T(LKeys.ContextMenu_RemoveFromGroup),
            Command = vm.AssignCheckedToGroupCommand,
            CommandParameter = null
        });

        flyout.ShowAt(control);
    }

    private void OnInspectorImagePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { IsEyedropperActive: true })
        {
            SampleImagePixel(sender as Image, e, forceSample: true);
        }
    }

    private void OnInspectorZoomPanPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { IsEyedropperActive: true }) return;
        if (!e.GetCurrentPoint(InspectorZoomScrollViewer).Properties.IsLeftButtonPressed) return;
        _panStartPoint = e.GetPosition(InspectorZoomScrollViewer);
        _panStartOffset = InspectorZoomScrollViewer.Offset;
    }

    private void OnInspectorZoomPanMoved(object? sender, PointerEventArgs e)
    {
        if (_panStartPoint is null) return;
        if (!e.GetCurrentPoint(InspectorZoomScrollViewer).Properties.IsLeftButtonPressed)
        {
            _panStartPoint = null;
            return;
        }

        var current = e.GetPosition(InspectorZoomScrollViewer);
        var delta = _panStartPoint.Value - current;
        InspectorZoomScrollViewer.Offset = new Vector(
            Math.Max(0, _panStartOffset.X + delta.X),
            Math.Max(0, _panStartOffset.Y + delta.Y));
    }

    private void OnInspectorZoomPanReleased(object? sender, PointerReleasedEventArgs e)
    {
        _panStartPoint = null;
    }

    private void OnInspectorImagePointerMoved(object? sender, PointerEventArgs e)
    {
        if (DataContext is MainWindowViewModel { IsEyedropperActive: true })
        {
            SampleImagePixel(sender as Image, e, forceSample: false);
        }
    }

    private void SampleImagePixel(Image? targetImage, PointerEventArgs e, bool forceSample)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (!forceSample && !vm.IsEyedropperActive) return;

        var img = targetImage ?? InspectorPreviewImage;
        if (img.Bounds.Width <= 1 || img.Bounds.Height <= 1) return;

        var pos = e.GetPosition(img);
        var pixelSize = img.Source?.Size ?? img.Bounds.Size;
        var renderedRect = ImageInspectionHelper.ComputeUniformRenderedImageRect(img.Bounds.Size, pixelSize);
        if (renderedRect.Width <= 1 || renderedRect.Height <= 1) return;

        var nx = Math.Clamp((pos.X - renderedRect.X) / renderedRect.Width, 0, 1);
        var ny = Math.Clamp((pos.Y - renderedRect.Y) / renderedRect.Height, 0, 1);
        vm.TryPickInspectorPixel(nx, ny);
    }

    // Drag-to-Group & External Drag-Out support
    private void OnClipListTunnelPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _dragStartPoint = null;
        _dragPressEvent = null;
        _dragCandidateEntry = null;

        if (!e.GetCurrentPoint(WorkbenchClipList).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (e.Source is Visual v)
        {
            if (v.FindAncestorOfType<CheckBox>() is not null || v.FindAncestorOfType<Button>() is not null)
            {
                return;
            }

            var listItem = v.FindAncestorOfType<ListBoxItem>();
            if (listItem?.DataContext is ClipboardEntryViewModel entry)
            {
                _dragStartPoint = e.GetPosition(WorkbenchClipList);
                _dragPressEvent = e;
                _dragCandidateEntry = entry;
            }
        }
    }

    private async void OnClipListTunnelPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_isDraggingEntry || _dragStartPoint is null || _dragPressEvent is null || _dragCandidateEntry is null)
        {
            return;
        }

        if (!e.GetCurrentPoint(WorkbenchClipList).Properties.IsLeftButtonPressed)
        {
            ClearPendingDrag();
            return;
        }

        var current = e.GetPosition(WorkbenchClipList);
        var dx = current.X - _dragStartPoint.Value.X;
        var dy = current.Y - _dragStartPoint.Value.Y;
        if ((dx * dx) + (dy * dy) < DragThresholdPixels * DragThresholdPixels)
        {
            return;
        }

        var entry = _dragCandidateEntry;
        var triggerEvent = _dragPressEvent;
        ClearPendingDrag();
        _isDraggingEntry = true;

        try
        {
            await ClipboardDragDropHelper.StartEntryDragAsync(TopLevel.GetTopLevel(this), triggerEvent, entry);
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<WorkbenchView>().ViewActionFailed(ex, nameof(WorkbenchView), "StartEntryDrag");
            if (DataContext is MainWindowViewModel vm)
            {
                vm.NotifyStatus(Loc.F(LKeys.Workbench_DragFailed, ex.Message));
            }
        }
        finally
        {
            _isDraggingEntry = false;
        }
    }

    private void OnClipListTunnelPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        ClearPendingDrag();
    }

    private void ClearPendingDrag()
    {
        _dragStartPoint = null;
        _dragPressEvent = null;
        _dragCandidateEntry = null;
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

    private async void OnGroupButtonDrop(object? sender, DragEventArgs e)
    {
        if (sender is Button btn)
        {
            btn.Classes.Remove("drop-target");
            if (btn.DataContext is ClipGroupViewModel group && DataContext is MainWindowViewModel vm)
            {
                try
                {
                    if (ClipboardDragDropHelper.TryReadDraggedEntryId(e, out var draggedEntryId) && draggedEntryId > 0)
                    {
                        await vm.AssignEntryOrSelectionToGroupAsync(draggedEntryId, group.Id, group.Name);
                    }
                    else
                    {
                        vm.AssignCheckedToGroupCommand.Execute(group);
                    }
                }
                catch (Exception ex)
                {
                    AppLoggerHub.CreateLogger<WorkbenchView>().ViewActionFailed(ex, nameof(WorkbenchView), "GroupDrop");
                    vm.NotifyStatus(Loc.F(LKeys.Workbench_MoveGroupFailed, ex.Message));
                }
            }
        }

        e.Handled = true;
    }
}
