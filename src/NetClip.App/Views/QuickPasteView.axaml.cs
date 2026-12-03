using Avalonia.Controls;
using Avalonia.Input;
using NetClip.App.ViewModels;

namespace NetClip.App.Views;

public partial class QuickPasteView : UserControl
{
    public QuickPasteView()
    {
        InitializeComponent();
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
}
