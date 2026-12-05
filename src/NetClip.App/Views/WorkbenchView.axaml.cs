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
    public event EventHandler<PointerPressedEventArgs>? DragChromeRequested;
    public event EventHandler? HideRequested;

    public WorkbenchView()
    {
        InitializeComponent();
        WorkbenchListBox.AddHandler(ScrollViewer.ScrollChangedEvent, OnListScrollChanged, RoutingStrategies.Bubble);
    }

    public void FocusSearch()
    {
        WorkbenchSearchBox.Focus();
        WorkbenchSearchBox.SelectAll();
    }

    public bool IsSearchFocused => WorkbenchSearchBox.IsFocused;

    public void ScrollSelectedIntoView(ClipboardEntryViewModel? item)
    {
        if (item is not null)
        {
            WorkbenchListBox.ScrollIntoView(item);
        }
    }

    private void OnChromePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            DragChromeRequested?.Invoke(this, e);
        }
    }

    private void OnHideClicked(object? sender, RoutedEventArgs e)
    {
        HideRequested?.Invoke(this, EventArgs.Empty);
    }

    private async void OnEntryDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && vm.SelectedEntry is not null)
        {
            await vm.ActivateEntryAsync(vm.SelectedEntry, allowAutoPaste: true);
        }
    }

    private void OnListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(WorkbenchListBox).Properties.IsRightButtonPressed)
        {
            return;
        }

        if (DataContext is MainWindowViewModel vm && e.Source is Visual visual)
        {
            var container = visual.FindAncestorOfType<ListBoxItem>();
            if (container?.DataContext is ClipboardEntryViewModel clickedEntry)
            {
                vm.SelectedEntry = clickedEntry;
            }
        }
    }

    private void OnListContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        var menu = ClipboardContextMenuFactory.BuildForEntry(vm, vm.SelectedEntry);
        WorkbenchListBox.ContextMenu = menu;
        menu.Open(WorkbenchListBox);
        e.Handled = true;
    }

    private void OnPreviewContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || vm.SelectedEntry is null)
        {
            return;
        }

        var menu = ClipboardContextMenuFactory.BuildForEntry(vm, vm.SelectedEntry);
        PreviewWellBorder.ContextMenu = menu;
        menu.Open(PreviewWellBorder);
        e.Handled = true;
    }

    private void OnListScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || !vm.HasMoreEntries || vm.IsLoadingMore)
        {
            return;
        }

        if (e.Source is ScrollViewer sv && sv.Extent.Height > sv.Viewport.Height)
        {
            var remaining = sv.Extent.Height - sv.Viewport.Height - sv.Offset.Y;
            if (remaining <= 160)
            {
                _ = vm.LoadNextPageAsync();
            }
        }
    }
}
