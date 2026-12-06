using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using AwesomeAssertions;
using NetClip.App.ViewModels;
using NetClip.App.Views;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Ui.Windows;

[Trait(TestCategories.Key, TestCategories.Ui)]
public sealed class SettingsWindowTests
{
    [AvaloniaFact]
    public async Task SettingsWindow_RendersAllSixTabsCleanly_TracksDirtyState_AndAppliesSettings()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("SettingsUi");
        using var settingsVm = ws.CreateSettingsViewModel();

        var window = new SettingsWindow(settingsVm);
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            // Render all 6 tabs sequentially to catch any missing DynamicResource or compiled binding error
            foreach (var tabKey in SettingsViewModel.OrderedTabKeys)
            {
                settingsVm.SelectTabCommand.Execute(tabKey);
                Dispatcher.UIThread.RunJobs();
                settingsVm.ActiveTab.Should().Be(tabKey);
                window.CaptureRenderedFrame().Should().NotBeNull();
            }

            // Mutate Appearance setting -> marks dirty -> ApplyOnly persists and clears dirty
            settingsVm.SelectTabCommand.Execute("appearance");
            Dispatcher.UIThread.RunJobs();
            settingsVm.ListFontSize = 18;
            settingsVm.HasUnsavedChanges.Should().BeTrue();

            await settingsVm.ApplyOnlyCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();

            settingsVm.HasUnsavedChanges.Should().BeFalse();
            ws.HistoryService.CurrentSettings.ListFontSize.Should().Be(18);
            window.CaptureRenderedFrame().Should().NotBeNull();
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
