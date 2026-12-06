using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using AwesomeAssertions;
using NetClip.App.ViewModels;
using NetClip.App.Views;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Ui.Windows;

[Trait(TestCategories.Key, TestCategories.Ui)]
public sealed class QuickPasteWindowTests
{
    [AvaloniaFact]
    public async Task QuickPasteWindow_RendersEntries_SupportsKeyboardNavigation_Zoom_Search_AndEscFlow()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("QuickPasteUi");
        await ws.HistoryService.CreateManualTextClipAsync("First clip alpha");
        ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        await ws.HistoryService.CreateManualTextClipAsync("Second clip beta");
        ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        await ws.HistoryService.CreateManualTextClipAsync("Third clip gamma");

        using var vm = ws.CreateMainWindowViewModel(
            uiPost: action => Dispatcher.UIThread.Post(action),
            searchDebounceMs: 0);
        await vm.RefreshAsync();

        var window = new QuickPasteWindow(vm, ws.ForegroundWindowService, ws.HistoryService);
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            window.CaptureRenderedFrame().Should().NotBeNull();
            vm.Entries.Should().HaveCount(3);
            vm.SelectedEntry.Should().NotBeNull();
            var firstId = vm.SelectedEntry!.Id;

            // Down arrow moves selection forward
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            vm.SelectedEntry!.Id.Should().NotBe(firstId);

            // Search filtering updates visible list, then Esc clears search before hiding window
            vm.SearchText = "beta";
            await vm.RefreshAsync();
            Dispatcher.UIThread.RunJobs();
            vm.Entries.Should().ContainSingle(e => e.FullText.Contains("beta"));
            window.CaptureRenderedFrame().Should().NotBeNull();

            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            vm.SearchText.Should().BeEmpty();
            window.IsVisible.Should().BeTrue();

            // Typography zoom command works seamlessly while window is mounted
            var initialSize = vm.QuickListFontSize;
            vm.AdjustTypographyZoom(+1).Should().BeTrue();
            vm.QuickListFontSize.Should().Be(initialSize + 1);
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame().Should().NotBeNull();
        }
        finally
        {
            window.AllowFinalClose();
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
