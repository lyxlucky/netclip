using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Localization;

namespace NetClip.App.Views;

public partial class QuickPasteLightboxWindow : Window
{
    private Point? _panStartPoint;
    private Vector _panStartOffset;
    public QuickPasteLightboxWindow()
    {
        InitializeComponent();
        BorderlessWindowResizeHelper.Attach(this);
        AddHandler(KeyDownEvent, OnLightboxKeyDown, RoutingStrategies.Tunnel);
    }

    public QuickPasteLightboxWindow(LightboxViewModel vm) : this()
    {
        DataContext = vm;
        Icon = AppIconFactory.CreateWindowIcon();
        vm.RequestClose += (_, _) => Close();
        Opened += async (_, _) =>
        {
            try
            {
                await vm.RunOcrAsync();
            }
            catch (Exception ex)
            {
                vm.StatusMessage = Loc.F(LKeys.Lightbox_OcrInitFailed, ex.Message);
            }
        };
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

    private void OnZoomPanPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(LightboxZoomScrollViewer).Properties.IsLeftButtonPressed) return;
        _panStartPoint = e.GetPosition(LightboxZoomScrollViewer);
        _panStartOffset = LightboxZoomScrollViewer.Offset;
    }

    private void OnZoomPanMoved(object? sender, PointerEventArgs e)
    {
        if (_panStartPoint is null) return;
        if (!e.GetCurrentPoint(LightboxZoomScrollViewer).Properties.IsLeftButtonPressed)
        {
            _panStartPoint = null;
            return;
        }

        var current = e.GetPosition(LightboxZoomScrollViewer);
        var delta = _panStartPoint.Value - current;
        LightboxZoomScrollViewer.Offset = new Vector(
            Math.Max(0, _panStartOffset.X + delta.X),
            Math.Max(0, _panStartOffset.Y + delta.Y));
    }

    private void OnZoomPanReleased(object? sender, PointerReleasedEventArgs e)
    {
        _panStartPoint = null;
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
            e.Handled = true;
        }
        else if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.C)
        {
            vm.CopyOcrTextCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.C)
        {
            var activeSelectable = e.Source as SelectableTextBlock ?? (e.Source as Visual)?.FindAncestorOfType<SelectableTextBlock>();
            if (activeSelectable is not null && !string.IsNullOrEmpty(activeSelectable.SelectedText))
            {
                return;
            }

            vm.CopyOriginalImageCommand.Execute(null);
            e.Handled = true;
        }
    }
}
