using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using NetClip.App.Services;
using NetClip.App.ViewModels;

namespace NetClip.App.Views;

public partial class QuickPasteView : UserControl
{
    public QuickPasteView()
    {
        InitializeComponent();
        QuickPasteListBox.AddHandler(ScrollViewer.ScrollChangedEvent, OnListScrollChanged, RoutingStrategies.Bubble);
    }

    public void FocusSearch()
    {
        QuickSearchBox.Focus();
        QuickSearchBox.SelectAll();
    }

    public bool IsSearchFocused => QuickSearchBox.IsFocused;

    public void ScrollSelectedIntoView(ClipboardEntryViewModel? item)
    {
        if (item is not null)
        {
            QuickPasteListBox.ScrollIntoView(item);
        }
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
        if (!e.GetCurrentPoint(QuickPasteListBox).Properties.IsRightButtonPressed)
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
        QuickPasteListBox.ContextMenu = menu;
        menu.Open(QuickPasteListBox);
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
            if (remaining <= 140)
            {
                _ = vm.LoadNextPageAsync();
            }
        }
    }
}
