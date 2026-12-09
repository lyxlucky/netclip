using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using AwesomeAssertions;
using NetClip.App.Services;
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

            // Keyboard Ctrl+0 resets typography zoom back to defaults
            window.KeyPressQwerty(PhysicalKey.Digit0, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            vm.QuickListFontSize.Should().Be(NetClip.Core.Models.AppSettings.DefaultListFontSize);

            // Ctrl+P toggles pin on selected entry
            var targetEntry = vm.SelectedEntry!;
            var wasPinned = targetEntry.IsPinned;
            window.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            await AsyncWaitHelper.EnsureUntilAsync(
                () => vm.Entries.Any(e => e.Id == targetEntry.Id && e.IsPinned != wasPinned),
                "Ctrl+P did not toggle pin state on selected entry.",
                pump: () => Dispatcher.UIThread.RunJobs());

            // Enter triggers HideAndPasteRequested and writes entry to gateway
            PasteActionRequestedEventArgs? pasteArgs = null;
            vm.HideAndPasteRequested += (_, args) => pasteArgs = args;
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            await AsyncWaitHelper.EnsureUntilAsync(
                () => pasteArgs is not null,
                "Enter key did not dispatch HideAndPasteRequested.",
                pump: () => Dispatcher.UIThread.RunJobs());
            pasteArgs!.AutoPaste.Should().BeTrue();
            ws.Gateway.LastWrittenEntry.Should().NotBeNull();
        }
        finally
        {
            window.AllowFinalClose();
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task QuickPasteWindow_ShowForQuickPaste_And_ToggleFromTray_ManageVisibilityCleanly()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("QuickPasteShowUi");
        await ws.HistoryService.CreateManualTextClipAsync("QuickPaste toggle clip");

        using var vm = ws.CreateMainWindowViewModel(
            uiPost: action => Dispatcher.UIThread.Post(action),
            searchDebounceMs: 0);

        var window = new QuickPasteWindow(vm, ws.ForegroundWindowService, ws.HistoryService);
        try
        {
            window.ShowForQuickPaste(new nint(0x2222), "Code.exe");
            Dispatcher.UIThread.RunJobs();

            window.IsVisible.Should().BeTrue();
            window.CapturedTargetWindowHandle.Should().Be(new nint(0x2222));
            vm.TargetAppName.Should().Be("Code.exe");
            window.CaptureRenderedFrame().Should().NotBeNull();

            // Calling ToggleFromTray while visible hides window
            window.ToggleFromTray(new nint(0x2222), "Code.exe");
            Dispatcher.UIThread.RunJobs();
            window.IsVisible.Should().BeFalse();
        }
        finally
        {
            window.AllowFinalClose();
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task QuickPasteWindow_HidingWindow_ClearsSearchTextForNextOpen()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("QuickPasteClearSearchUi");
        await ws.HistoryService.CreateManualTextClipAsync("First quick clip alpha");
        ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        await ws.HistoryService.CreateManualTextClipAsync("Second quick clip beta");
        ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        await ws.HistoryService.CreateManualTextClipAsync("Third quick clip gamma");

        using var vm = ws.CreateMainWindowViewModel(
            uiPost: action => Dispatcher.UIThread.Post(action),
            searchDebounceMs: 0);
        await vm.RefreshAsync();

        var window = new QuickPasteWindow(vm, ws.ForegroundWindowService, ws.HistoryService);
        try
        {
            window.ShowForQuickPaste(new nint(0x2223), "Code.exe");
            Dispatcher.UIThread.RunJobs();

            vm.SearchText = "beta";
            await AsyncWaitHelper.EnsureUntilAsync(
                () => vm.Entries.Count == 1,
                "QuickPaste search did not narrow list to 1 entry.",
                pump: () => Dispatcher.UIThread.RunJobs());

            // Hiding via ToggleFromTray clears search so the next open shows full history
            window.ToggleFromTray(new nint(0x2223), "Code.exe");
            Dispatcher.UIThread.RunJobs();
            window.IsVisible.Should().BeFalse();
            vm.SearchText.Should().BeEmpty("hiding QuickPaste should clear active search text");

            window.ShowForQuickPaste(new nint(0x2224), "Code.exe");
            Dispatcher.UIThread.RunJobs();
            window.IsVisible.Should().BeTrue();
            vm.SearchText.Should().BeEmpty();
            await AsyncWaitHelper.EnsureUntilAsync(
                () => vm.Entries.Count == 3,
                "Reopening QuickPaste did not show all 3 entries.",
                pump: () => Dispatcher.UIThread.RunJobs());

            // Closing without AllowFinalClose hides and clears search too
            vm.SearchText = "gamma";
            await AsyncWaitHelper.EnsureUntilAsync(
                () => vm.Entries.Count == 1,
                "QuickPaste search did not narrow list to gamma.",
                pump: () => Dispatcher.UIThread.RunJobs());

            window.Close();
            Dispatcher.UIThread.RunJobs();
            window.IsVisible.Should().BeFalse();
            vm.SearchText.Should().BeEmpty("closing/hiding QuickPaste should clear active search text");
        }
        finally
        {
            window.AllowFinalClose();
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task QuickPasteWindow_FirstColdShow_ArmsCloakedRevealPipeline_AndDoesNotExposeEmptyFrame()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("QuickPasteColdCloakUi");
        await ws.HistoryService.CreateManualTextClipAsync("Cold start clip");

        using var vm = ws.CreateMainWindowViewModel(
            uiPost: action => Dispatcher.UIThread.Post(action),
            searchDebounceMs: 0);

        var window = new QuickPasteWindow(vm, ws.ForegroundWindowService, ws.HistoryService);
        try
        {
            window.ShowForQuickPaste(new nint(0x4444), "Code.exe");

            FlickerFreeWindowPresenter.IsCloakRevealPending(window).Should().BeTrue(
                "first cold ShowForQuickPaste must cloak via FlickerFreeWindowPresenter until initial render commits");

            Dispatcher.UIThread.RunJobs();
            window.IsVisible.Should().BeTrue();
        }
        finally
        {
            window.AllowFinalClose();
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
