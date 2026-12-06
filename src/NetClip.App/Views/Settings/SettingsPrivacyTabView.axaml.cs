using Avalonia.Controls;
using Avalonia.Input;
using NetClip.App.ViewModels;

namespace NetClip.App.Views.Settings;

public partial class SettingsPrivacyTabView : UserControl
{
    public SettingsPrivacyTabView()
    {
        InitializeComponent();
    }

    private void OnIgnoredAppInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is SettingsViewModel vm)
        {
            vm.AddIgnoredAppCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnPasteRuleProcessInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is SettingsViewModel vm)
        {
            vm.AddCustomPasteRuleCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnIgnoredDomainInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is SettingsViewModel vm)
        {
            vm.AddIgnoredPreviewDomainCommand.Execute(null);
            e.Handled = true;
        }
    }
}
