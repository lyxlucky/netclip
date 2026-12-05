using Avalonia.Controls;
using Avalonia.Input;

namespace NetClip.App.Views;

public partial class DetailEditView : UserControl
{
    public event EventHandler<PointerPressedEventArgs>? DragChromeRequested;

    public DetailEditView()
    {
        InitializeComponent();
    }

    public void FocusEditor()
    {
        if (DetailEditorBox.IsVisible)
        {
            DetailEditorBox.Focus();
            DetailEditorBox.CaretIndex = DetailEditorBox.Text?.Length ?? 0;
        }
        else if (MediaNoteEditorBox.IsVisible)
        {
            MediaNoteEditorBox.Focus();
            MediaNoteEditorBox.CaretIndex = MediaNoteEditorBox.Text?.Length ?? 0;
        }
    }

    private void OnChromePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            DragChromeRequested?.Invoke(this, e);
        }
    }
}
