using Avalonia.Controls;
using Avalonia.Interactivity;

namespace NetClip.App.Views.Settings;

public partial class SettingsStorageTabView : UserControl
{
    public SettingsStorageTabView()
    {
        InitializeComponent();
    }

    private async void OnBrowseDbFileClicked(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is SettingsWindow window)
        {
            await window.TriggerBrowseDbFilePickerAsync();
        }
    }

    private async void OnBrowseDbFolderClicked(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is SettingsWindow window)
        {
            await window.TriggerBrowseDbFolderPickerAsync();
        }
    }

    private async void OnMigrateDbPathClicked(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is SettingsWindow window)
        {
            await window.TriggerMigrateDbPathPickerAsync();
        }
    }

    private async void OnExportNcbakClicked(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is SettingsWindow window)
        {
            await window.TriggerExportNcbakPickerAsync();
        }
    }

    private async void OnRestoreNcbakClicked(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is SettingsWindow window)
        {
            await window.TriggerRestoreNcbakPickerAsync();
        }
    }

    private async void OnExportDiagnosticsBundleClicked(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is SettingsWindow window)
        {
            await window.TriggerExportDiagnosticsBundlePickerAsync();
        }
    }
}
