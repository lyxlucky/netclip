using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using NetClip.App.Controls;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Models;

namespace NetClip.App.Views;

public partial class ClipEditorDialog : Window
{
    public ClipboardEntry? SavedEntry { get; private set; }

    public ClipEditorDialog()
    {
        InitializeComponent();
        BorderlessWindowResizeHelper.Attach(this);
        AddHandler(KeyDownEvent, OnDialogKeyDown, RoutingStrategies.Tunnel);
    }

    public ClipEditorDialog(ClipEditorViewModel vm) : this()
    {
        DataContext = vm;
        Icon = AppIconFactory.CreateWindowIcon();
        vm.Completed += (_, entry) =>
        {
            SavedEntry = entry;
            Close(entry);
        };
        vm.Cancelled += (_, _) => Close(null);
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
        if (DataContext is not ClipEditorViewModel vm) return;

        if (e.Key == Key.Escape)
        {
            if (HotkeyRecorderBox.IsAnyRecording)
            {
                return;
            }

            if (vm.IsAddingGroup)
            {
                vm.ToggleAddGroupCommand.Execute(null);
                e.Handled = true;
                return;
            }

            Close(null);
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.S)
        {
            vm.SaveChangesCommand.Execute(null);
            e.Handled = true;
        }
    }
}
