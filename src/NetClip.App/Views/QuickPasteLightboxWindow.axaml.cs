using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using NetClip.App.Services;
using NetClip.App.ViewModels;

namespace NetClip.App.Views;

public partial class QuickPasteLightboxWindow : Window
{
    public QuickPasteLightboxWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnLightboxKeyDown, RoutingStrategies.Tunnel);
    }

    public QuickPasteLightboxWindow(LightboxViewModel vm) : this()
    {
        DataContext = vm;
        Icon = AppIconFactory.CreateWindowIcon();
        vm.RequestClose += (_, _) => Close();
        Opened += async (_, _) => await vm.RunOcrAsync();
        Closed += (_, _) => vm.Dispose();
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source is not Button)
        {
            BeginMoveDrag(e);
        }
    }

    private void OnCanvasPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (DataContext is not LightboxViewModel vm) return;
        if (e.Delta.Y > 0) vm.ZoomInCommand.Execute(null);
        else if (e.Delta.Y < 0) vm.ZoomOutCommand.Execute(null);
        e.Handled = true;
    }

    private void OnLightboxKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not LightboxViewModel vm) return;
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            vm.PasteImageNowCommand.Execute(null);
            Close();
            e.Handled = true;
        }
    }
}
