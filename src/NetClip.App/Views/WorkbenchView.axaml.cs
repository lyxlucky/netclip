using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using NetClip.App.ViewModels;

namespace NetClip.App.Views;

public partial class WorkbenchView : UserControl
{
    public event EventHandler<PointerPressedEventArgs>? DragChromeRequested;
    public event EventHandler? HideRequested;

    public WorkbenchView()
    {
        InitializeComponent();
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
}
