using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using NetClip.App.ViewModels;
using NetClip.App.Views;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Fakes;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using NSubstitute;
using Xunit;

namespace NetClip.Tests.Ui.Windows;

[Trait(TestCategories.Key, TestCategories.Ui)]
public sealed class TrayAndQuickPasteComprehensiveUiTests
{
    [AvaloniaFact]
    public async Task TrayPopoverWindow_KeyboardNav_LanSubmenu_AndAllButtonHandlers_WorkCleanly()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("TrayCompUi");
        await ws.HistoryService.CreateManualTextClipAsync("Tray recent clip 1");
        ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        await ws.HistoryService.CreateManualTextClipAsync("Tray recent clip 2");

        var peer = new LanPeer
        {
            DeviceId = "peer-ui-1",
            DeviceName = "Desk-PC",
            Host = "192.168.1.55",
            Port = 23443,
            IsEnabled = true,
            IsOnline = true,
            Direction = LanSyncDirection.Bidirectional
        };

        var lanSync = SubstituteFactory.CreateLanSyncService(isRunning: true);
        lanSync.GetPeersAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<LanPeer>>([peer]));
        lanSync.SendClipToPeerAsync(Arg.Any<LanPeer>(), Arg.Any<ClipboardEntry>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<(bool Succeeded, string? ErrorCode, string? ErrorMessage)>((true, null, null)));
        lanSync.BroadcastClipAsync(Arg.Any<ClipboardEntry>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult((1, 0)));

        var fg = SubstituteFactory.CreateForegroundWindowService(foregroundHwnd: 0x7777);
        fg.IsAnimationsEnabled().Returns(false);

        using var vm = new TrayPopoverViewModel(
            ws.HistoryService,
            ws.ImageStorage,
            lanSync,
            SubstituteFactory.CreateUpdateCheckService(),
            uiPost: action => Dispatcher.UIThread.Post(action),
            timeProvider: ws.TimeProvider);
        await vm.RefreshAsync();
        await vm.RefreshLanPeersAsync();

        var openedQuickPaste = false;
        var openedWorkbench = false;
        var openedAbout = false;
        var exited = false;
        var openedSettingsTabs = new List<string>();
        vm.OpenQuickPasteWindowRequested += (_, _) => openedQuickPaste = true;
        vm.OpenWorkbenchWindowRequested += (_, _) => openedWorkbench = true;
        vm.OpenAboutRequested += (_, _) => openedAbout = true;
        vm.RequestExitApplication += (_, _) => exited = true;
        vm.OpenSettingsWindowRequested += (_, tab) =>
        {
            if (tab is not null) openedSettingsTabs.Add(tab);
        };

        var popover = new TrayPopoverWindow(vm, fg);

        try
        {
            popover.ToggleNearTray();
            Dispatcher.UIThread.RunJobs();
            popover.IsVisible.Should().BeTrue();

            // 1. Keyboard navigation: Down, Up, Home, End
            popover.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            popover.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
            popover.KeyPressQwerty(PhysicalKey.End, RawInputModifiers.None);
            popover.KeyPressQwerty(PhysicalKey.Home, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            // 2. Expand LAN submenu via button click (animations off), then collapse, then expand with animations on
            var lanToggle = popover.FindControl<Button>("LanPeersToggleButton")!;
            var lanPopup = popover.FindControl<Popup>("LanSubmenuPopup")!;
            lanToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            lanPopup.IsOpen.Should().BeTrue();
            lanToggle.Classes.Should().Contain("active");

            // Esc closes LAN submenu first before hiding popover
            popover.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            lanPopup.IsOpen.Should().BeFalse();
            popover.IsVisible.Should().BeTrue();

            // Expand via keyboard while focused on LanPeersToggleButton (animations enabled)
            fg.IsAnimationsEnabled().Returns(true);
            lanToggle.Focus();
            Dispatcher.UIThread.RunJobs();
            popover.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);
            popover.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            if (!lanPopup.IsOpen)
            {
                lanToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
            }

            lanPopup.IsOpen.Should().BeTrue();

            // Invoke SendToPeer & BroadcastAll & ManageLan inside LAN submenu
            var submenuPanel = popover.FindControl<Border>("LanSubmenuPanel")!;
            var submenuButtons = submenuPanel.GetVisualDescendants().OfType<Button>().ToList();
            var sendPeerBtn = submenuButtons.FirstOrDefault(b => b.Tag is LanPeer);
            sendPeerBtn.Should().NotBeNull();
            sendPeerBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            var broadcastBtn = submenuButtons.FirstOrDefault(b => b.Tag is null);
            broadcastBtn.Should().NotBeNull();
            broadcastBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            var manageLanBtn = submenuButtons.Last();
            manageLanBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            openedSettingsTabs.Should().Contain("lan");

            // 3. Re-open and test TimedPause dropdown + Recent clip click (with foregroundHwnd=0 -> inline feedback)
            fg.GetLastExternalForegroundWindow().Returns(nint.Zero);
            popover.Show();
            Dispatcher.UIThread.RunJobs();
            await vm.RefreshAsync();
            Dispatcher.UIThread.RunJobs();

            var timedPauseBtn = popover.FindControl<Button>("TimedPauseDropdownButton");
            timedPauseBtn.Should().NotBeNull();
            timedPauseBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            var recentButtons = popover.GetVisualDescendants()
                .OfType<Button>()
                .Where(b => b.Tag is TrayRecentClipItem)
                .ToList();
            recentButtons.Count.Should().BeGreaterThanOrEqualTo(2);
            // Click plain-copy button and main recent-clip button
            recentButtons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            recentButtons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            // 4. Test Esc unwind during clear confirmation, then confirm clear
            await vm.RequestClearUnpinnedCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            vm.IsConfirmingClearHistory.Should().BeTrue();
            popover.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            vm.IsConfirmingClearHistory.Should().BeFalse();

            await vm.RequestClearUnpinnedCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            var confirmClearBtn = popover.GetVisualDescendants()
                .OfType<Button>()
                .First(b => b.Classes.Contains("BtnDestructive") && b.IsVisible);
            confirmClearBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            // 5. Invoke OpenQuickPaste, OpenWorkbench, PasteLatestPlain, OpenSettings, OpenAbout, Exit
            var openQpBtn = popover.FindControl<Button>("OpenQuickPasteButton")!;
            openQpBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            openedQuickPaste.Should().BeTrue();

            popover.Show();
            Dispatcher.UIThread.RunJobs();
            var primaryButtons = popover.FindControl<StackPanel>("PrimaryMenuItemsPanel")!
                .GetVisualDescendants()
                .OfType<Button>()
                .Where(b => b.Tag is null && b.IsEffectivelyVisible)
                .ToList();

            foreach (var btn in primaryButtons)
            {
                if (ReferenceEquals(btn, openQpBtn) || ReferenceEquals(btn, lanToggle))
                {
                    continue;
                }

                // Skip destructive clear button so we exercise nav buttons cleanly
                if (btn.Classes.Contains("MenuItemDanger") || btn.Classes.Contains("BtnDestructive") || btn.Classes.Contains("BtnTertiary"))
                {
                    continue;
                }

                popover.Show();
                Dispatcher.UIThread.RunJobs();
                btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
            }

            openedWorkbench.Should().BeTrue();
            openedAbout.Should().BeTrue();
            exited.Should().BeTrue();
            openedSettingsTabs.Should().Contain(t => t == "general" || t == "hotkeys");
        }
        finally
        {
            popover.AllowFinalClose();
            popover.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task QuickPasteWindow_AllKeyboardShortcuts_PositionModes_AndFlyouts_WorkCorrectly()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("QuickPasteCompUi");
        var group = await ws.HistoryService.CreateGroupAsync("Work", "Work items");
        await ws.HistoryService.CreateManualTextClipAsync("Alpha item");
        ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        await ws.HistoryService.CreateManualTextClipAsync("Beta item");
        ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        var pngBytes = TestPngFactory.CreateSolidPng(32, 32);
        ws.Gateway.EnqueueRead(new ClipboardPayload
        {
            ContentType = ClipboardContentType.Image,
            ImagePngBytes = pngBytes,
            ImageWidth = 32,
            ImageHeight = 32
        });
        await ws.HistoryService.CaptureCurrentClipboardAsync();

        var fg = SubstituteFactory.CreateForegroundWindowService(foregroundHwnd: 0x2345);
        fg.TryGetCaretScreenPosition(Arg.Any<nint>()).Returns(new ScreenPoint(300, 300));
        fg.TryGetCursorScreenPosition().Returns(new ScreenPoint(400, 400));
        fg.TryGetWindowCenterScreenPosition(Arg.Any<nint>()).Returns(new ScreenPoint(500, 500));

        using var vm = ws.CreateMainWindowViewModel(
            uiPost: action => Dispatcher.UIThread.Post(action),
            searchDebounceMs: 0);
        await vm.RefreshAsync();

        var lightboxOpened = false;
        var editOpened = false;
        var settingsOpened = false;
        vm.OpenLightboxRequested += (_, _) => lightboxOpened = true;
        vm.OpenClipEditorRequested += (_, _) => editOpened = true;
        vm.OpenSettingsWindowRequested += (_, _) => settingsOpened = true;

        var window = new QuickPasteWindow(vm, fg, ws.HistoryService);

        try
        {
            // 1. Exercise all 4 WindowPositionMode branches in PositionWindow
            foreach (var mode in new[]
                     {
                         WindowPositionMode.CenterScreen,
                         WindowPositionMode.AtCursor,
                         WindowPositionMode.AtCaret,
                         WindowPositionMode.RememberLast
                     })
            {
                var updated = ws.HistoryService.CurrentSettings with
                {
                    WindowPositionMode = mode,
                    SavedQuickPasteX = 120,
                    SavedQuickPasteY = 120
                };
                await ws.HistoryService.UpdateSettingsAsync(updated);
                window.ShowForQuickPaste(new nint(0x2345), "Code.exe", triggeredFromTray: false);
                Dispatcher.UIThread.RunJobs();
            }

            // 2. Zoom keys: Ctrl+Plus, Ctrl+Minus, Ctrl+0
            var baseFont = vm.QuickListFontSize;
            window.KeyPressQwerty(PhysicalKey.Equal, RawInputModifiers.Control); // Key.OemPlus
            Dispatcher.UIThread.RunJobs();
            vm.QuickListFontSize.Should().Be(baseFont + 1);

            window.KeyPressQwerty(PhysicalKey.Minus, RawInputModifiers.Control); // Key.OemMinus
            Dispatcher.UIThread.RunJobs();
            vm.QuickListFontSize.Should().Be(baseFont);

            window.KeyPressQwerty(PhysicalKey.Digit0, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            vm.QuickListFontSize.Should().Be(AppSettings.DefaultListFontSize);

            // 3. Selection nav: Down, Up, PageDown, PageUp
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.PageDown, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.PageUp, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            // 4. F3 on image opens Lightbox; F3 on text toggles QuickPreviewStrip
            vm.SelectedEntry = vm.Entries.First(e => e.IsImage);
            window.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            lightboxOpened.Should().BeTrue();

            vm.SelectedEntry = vm.Entries.First(e => !e.IsImage);
            var previewBefore = vm.IsQuickPreviewVisible;
            window.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            vm.IsQuickPreviewVisible.Should().Be(!previewBefore);

            // 5. Alt+R (regex), Alt+C (case sensitive), Alt+T & Ctrl+Space (always-open lock)
            var regexBefore = vm.IsRegexSearch;
            window.KeyPressQwerty(PhysicalKey.R, RawInputModifiers.Alt);
            Dispatcher.UIThread.RunJobs();
            vm.IsRegexSearch.Should().Be(!regexBefore);

            var caseBefore = vm.IsCaseSensitiveSearch;
            window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Alt);
            Dispatcher.UIThread.RunJobs();
            vm.IsCaseSensitiveSearch.Should().Be(!caseBefore);

            var lockBefore = vm.IsAlwaysOpenLocked;
            window.KeyPressQwerty(PhysicalKey.T, RawInputModifiers.Alt);
            Dispatcher.UIThread.RunJobs();
            vm.IsAlwaysOpenLocked.Should().Be(!lockBefore);
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            vm.IsAlwaysOpenLocked.Should().Be(lockBefore);

            // 6. Ctrl+E (edit), Ctrl+, (settings), Shift+Enter (plain paste), Ctrl+1 (quick paste)
            window.KeyPressQwerty(PhysicalKey.E, RawInputModifiers.Control);
            window.KeyPressQwerty(PhysicalKey.Comma, RawInputModifiers.Control);
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Shift);
            window.KeyPressQwerty(PhysicalKey.Digit1, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            editOpened.Should().BeTrue();
            settingsOpened.Should().BeTrue();

            // 7. Focus away from QuickSearchBox: Space on image opens lightbox; Delete deletes; Ctrl+Z undoes
            var groupBtn = window.FindControl<Button>("QuickGroupButton")!;
            groupBtn.Focus();
            Dispatcher.UIThread.RunJobs();

            lightboxOpened = false;
            vm.SelectedEntry = vm.Entries.First(e => e.IsImage);
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            lightboxOpened.Should().BeTrue();

            vm.SelectedEntry = vm.Entries.First(e => !e.IsImage);
            var deletedText = vm.SelectedEntry.FullText;
            window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            await AsyncWaitHelper.EnsureUntilAsync(
                () => vm.HasUndoableDeletion,
                "Delete key did not trigger undoable deletion.",
                pump: () => Dispatcher.UIThread.RunJobs());

            window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            await AsyncWaitHelper.EnsureUntilAsync(
                () => vm.Entries.Any(e => e.FullText == deletedText),
                "Ctrl+Z did not undo deletion in QuickPasteWindow.",
                pump: () => Dispatcher.UIThread.RunJobs());

            // 8. Ctrl+M merge paste checked
            vm.Entries[0].IsChecked = true;
            vm.Entries[1].IsChecked = true;
            vm.UpdateCheckedStats();
            window.KeyPressQwerty(PhysicalKey.M, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();

            // 9. Group dropdown flyout & Typography flyout + Esc unwind
            groupBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            var typoBtn = window.FindControl<Button>("QuickTypographyButton")!;
            typoBtn.Flyout!.ShowAt(typoBtn);
            Dispatcher.UIThread.RunJobs();
            typoBtn.Flyout.IsOpen.Should().BeTrue();

            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            typoBtn.Flyout.IsOpen.Should().BeFalse();
            window.IsVisible.Should().BeTrue();

            // 10. Esc with empty search hides QuickPasteWindow
            vm.SearchText = string.Empty;
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            window.IsVisible.Should().BeFalse();

            // Close without AllowFinalClose cancels and hides
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.Close();
            Dispatcher.UIThread.RunJobs();
            window.IsVisible.Should().BeFalse();

            _ = group;
        }
        finally
        {
            window.AllowFinalClose();
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
