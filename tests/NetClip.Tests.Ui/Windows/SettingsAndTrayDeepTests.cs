using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using AwesomeAssertions;
using NetClip.App.ViewModels;
using NetClip.App.Views;
using NetClip.TestKit.Fakes;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using NSubstitute;
using Xunit;

namespace NetClip.Tests.Ui.Windows;

[Trait(TestCategories.Key, TestCategories.Ui)]
public sealed class SettingsAndTrayDeepTests
{
    [AvaloniaFact]
    public async Task SettingsWindow_LazyTabCaching_NavigationParsing_SearchJump_AnchorHighlight_AndEscapeFlow()
    {
        // Pure static helpers
        SettingsWindow.ShouldHandleEscapeToClose(isRecordingHotkey: false, hasOpenComboBoxDropDown: false, alreadyHandled: false)
            .Should().BeTrue();
        SettingsWindow.ShouldHandleEscapeToClose(isRecordingHotkey: true, hasOpenComboBoxDropDown: false, alreadyHandled: false)
            .Should().BeFalse();
        SettingsWindow.ShouldHandleEscapeToClose(isRecordingHotkey: false, hasOpenComboBoxDropDown: true, alreadyHandled: false)
            .Should().BeFalse();

        SettingsWindow.ParseNavigationTarget(null).Should().Be(("general", null));
        SettingsWindow.ParseNavigationTarget("appearance").Should().Be(("appearance", null));
        SettingsWindow.ParseNavigationTarget("appearance:card_typography").Should().Be(("appearance", "card_typography"));
        SettingsWindow.ParseNavigationTarget(":only_anchor").Should().Be(("general", "only_anchor"));
        SettingsWindow.ParseNavigationTarget("lan:").Should().Be(("lan", null));

        await using var ws = await NetClipWorkspaceFixture.CreateAsync("SettingsDeepUi");
        using var vm = ws.CreateSettingsViewModel();

        var window = new SettingsWindow(vm, initialAnchorKey: "card_general_startup");
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            // Only the active tab is initially instantiated (lazy tab cache)
            window.InstantiatedTabCount.Should().Be(1);
            window.IsTabInstantiated("general").Should().BeTrue();
            window.IsTabInstantiated("lan").Should().BeFalse();

            // Search command jump switches tab to "lan" and triggers anchor scroll
            vm.SettingsSearchQuery = "局域网";
            vm.SettingsSearchResults.Should().NotBeEmpty();
            vm.JumpToSelectedSearchResultCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();

            vm.ActiveTab.Should().Be("lan");
            window.IsTabInstantiated("lan").Should().BeTrue();
            window.InstantiatedTabCount.Should().Be(2);
            window.CaptureRenderedFrame().Should().NotBeNull();

            // Maximize / Normal chrome sync works cleanly
            window.WindowState = WindowState.Maximized;
            Dispatcher.UIThread.RunJobs();
            window.WindowState = WindowState.Normal;
            Dispatcher.UIThread.RunJobs();

            // Ctrl+K focuses search box cleanly
            window.KeyPressQwerty(PhysicalKey.K, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();

            // Dirty state + Esc asks for discard confirmation instead of immediately closing
            vm.ListFontSize = 20;
            vm.HasUnsavedChanges.Should().BeTrue();
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            vm.IsConfirmingDiscardChanges.Should().BeTrue();
            window.IsVisible.Should().BeTrue();
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task TrayPopoverWindow_ToggleNearTray_AnimationsToggle_EscHide_AndCloseToHide()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("TrayDeepUi");
        await ws.HistoryService.CreateManualTextClipAsync("Tray item alpha");

        var fg = SubstituteFactory.CreateForegroundWindowService(foregroundHwnd: 0x5555);
        fg.IsAnimationsEnabled().Returns(false); // exercise reduced-motion path first

        using var vm = new TrayPopoverViewModel(
            ws.HistoryService,
            ws.ImageStorage,
            SubstituteFactory.CreateLanSyncService(isRunning: true),
            SubstituteFactory.CreateUpdateCheckService(),
            uiPost: action => action(),
            timeProvider: ws.TimeProvider);

        var popover = new TrayPopoverWindow(vm, fg);

        try
        {
            // 1. Open near tray (animations disabled)
            popover.ToggleNearTray();
            Dispatcher.UIThread.RunJobs();
            popover.IsVisible.Should().BeTrue();
            popover.CapturedTargetWindowHandle.Should().Be(new nint(0x5555));
            popover.CaptureRenderedFrame().Should().NotBeNull();

            // 2. Escape hides popover cleanly
            popover.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            popover.IsVisible.Should().BeFalse();

            // 3. Re-open with animations enabled
            fg.IsAnimationsEnabled().Returns(true);
            popover.ToggleNearTray();
            Dispatcher.UIThread.RunJobs();
            popover.IsVisible.Should().BeTrue();
            popover.CaptureRenderedFrame().Should().NotBeNull();

            // 4. Closing without AllowFinalClose() cancels and hides
            popover.Close();
            Dispatcher.UIThread.RunJobs();
            popover.IsVisible.Should().BeFalse();
        }
        finally
        {
            popover.AllowFinalClose();
            popover.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
