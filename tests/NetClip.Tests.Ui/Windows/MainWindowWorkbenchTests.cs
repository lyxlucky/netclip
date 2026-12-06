using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using NetClip.App.ViewModels;
using NetClip.App.Views;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Ui.Windows;

[Trait(TestCategories.Key, TestCategories.Ui)]
public sealed class MainWindowWorkbenchTests
{
    [AvaloniaFact]
    public async Task MainWindow_MountsWorkbenchView_AndSwitchesInspectorAcrossTextCodeUrlLatexEntries()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("WorkbenchUi");
        await ws.HistoryService.CreateManualTextClipAsync("Plain text note for workbench");
        ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        await ws.HistoryService.CreateManualTextClipAsync("public static int Fib(int n) => n <= 1 ? n : Fib(n - 1) + Fib(n - 2);");
        ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        await ws.HistoryService.CreateManualTextClipAsync("https://github.com/AvaloniaUI/Avalonia?utm_source=test");
        ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        await ws.HistoryService.CreateManualTextClipAsync(@"$$\sum_{i=1}^{n} i = \frac{n(n+1)}{2}$$");

        using var vm = ws.CreateMainWindowViewModel(
            uiPost: action => Dispatcher.UIThread.Post(action),
            searchDebounceMs: 0);
        vm.ScreenMode = AppScreenMode.Workbench;
        await vm.RefreshAsync();

        var window = new MainWindow(vm, ws.ForegroundWindowService, ws.DataTransferService);
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            window.GetVisualDescendants().OfType<WorkbenchView>().Should().ContainSingle();
            vm.Entries.Should().HaveCount(4);

            // Iterate every entry type in Workbench inspector to verify zero binding / layout faults
            foreach (var entry in vm.Entries)
            {
                vm.SelectedEntry = entry;
                Dispatcher.UIThread.RunJobs();
                window.CaptureRenderedFrame().Should().NotBeNull();
            }

            // Switch sidebar navigation tabs
            vm.SelectNavCommand.Execute("code");
            await vm.RefreshAsync();
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame().Should().NotBeNull();

            vm.SelectNavCommand.Execute("all");
            await vm.RefreshAsync();
            Dispatcher.UIThread.RunJobs();
            vm.Entries.Should().HaveCount(4);
        }
        finally
        {
            window.AllowFinalClose();
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
