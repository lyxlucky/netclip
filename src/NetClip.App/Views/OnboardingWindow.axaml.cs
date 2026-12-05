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
}
