using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using NetClip.App.Services;
using NetClip.App.ViewModels;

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

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source is not Button)
        {
            BeginMoveDrag(e);
        }
    }

    private async void OnImportDittoClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not OnboardingViewModel vm) return;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择 Ditto 数据库文件 (Ditto.db)",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Ditto SQLite 数据库") { Patterns = ["*.db", "*.sqlite"] }]
            });
            var path = files.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                await vm.ImportDittoDatabaseAsync(path);
            }
        }
        catch (Exception ex)
        {
            vm.ImportStatusText = $"导入 Ditto 失败：{ex.Message}";
        }
    }
}
