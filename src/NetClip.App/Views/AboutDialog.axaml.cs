using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using NetClip.App.Services;
using NetClip.App.ViewModels;

namespace NetClip.App.Views;

public partial class AboutDialog : Window
{
    public AboutDialog()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnDialogKeyDown, RoutingStrategies.Tunnel);
    }

    public AboutDialog(AboutViewModel vm) : this()
    {
        DataContext = vm;
        Icon = AppIconFactory.CreateWindowIcon();
        vm.RequestClose += (_, _) => Close();
        Closed += (_, _) => vm.Dispose();
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source is not Button)
        {
            BeginMoveDrag(e);
        }
    }

    private void OnDialogKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}
