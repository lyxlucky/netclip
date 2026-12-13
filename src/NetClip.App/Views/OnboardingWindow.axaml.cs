using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.Core.Localization;
using NetClip.Core.Services;

namespace NetClip.App.Views;

public partial class OnboardingWindow : Window
{
    public bool MinimizeToTray { get; private set; }

    public OnboardingWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                MinimizeToTray = true;
                Close(true);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    public OnboardingWindow(OnboardingViewModel vm) : this()
    {
        DataContext = vm;
        Icon = AppIconFactory.CreateWindowIcon();
        vm.Completed += (_, minimize) =>
        {
            MinimizeToTray = minimize;
            Close(minimize);
        };
        vm.Dismissed += (_, _) =>
        {
            MinimizeToTray = true;
            Close(true);
        };
    }

    protected override void OnClosed(EventArgs e)
    {
        if (DataContext is OnboardingViewModel vm)
        {
            vm.Dispose();
        }

        base.OnClosed(e);
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (e.Source is Button or ComboBox ||
            (e.Source as Visual)?.FindAncestorOfType<Button>() is not null ||
            (e.Source as Visual)?.FindAncestorOfType<ComboBox>() is not null)
        {
            return;
        }

        BeginMoveDrag(e);
    }

    private async void OnImportDittoClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not OnboardingViewModel vm) return;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Loc.T(LKeys.Onboarding_Picker_DittoTitle),
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(Loc.T(LKeys.Onboarding_Picker_DittoFilter)) { Patterns = ["*.db", "*.sqlite"] }]
            });
            var path = files.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                await vm.ImportDittoDatabaseAsync(path);
            }
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<OnboardingWindow>().ViewActionFailed(ex, nameof(OnboardingWindow), "ImportDitto");
            vm.ImportStatusText = UserErrorMessageMapper.Default.MapDittoImportFailure(ex);
        }
    }
}
