using Avalonia.Controls;
using Avalonia.Input;

namespace NetClip.App.Views;

public partial class PreferencesView : UserControl
{
    public event EventHandler<PointerPressedEventArgs>? DragChromeRequested;

    public PreferencesView()
    {
        InitializeComponent();
    }

    private void OnChromePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            DragChromeRequested?.Invoke(this, e);
        }
    }
}
