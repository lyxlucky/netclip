using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using NetClip.App.Controls;
using NetClip.App.Services;
using NetClip.App.Services.Latex;
using NetClip.App.ViewModels;
using NetClip.App.Views;
using NetClip.App.Views.Settings;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Fakes;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using NSubstitute;
using Xunit;

namespace NetClip.Tests.Ui.Windows;

[Trait(TestCategories.Key, TestCategories.Ui)]
public sealed class WorkbenchSettingsAndDialogsComprehensiveUiTests
{
    [AvaloniaFact]
    public async Task SettingsWindow_KeyboardShortcuts_HotkeyRecording_ToggleRowClick_AndTabHandlers_WorkCleanly()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("SettingsCompUi");
        using var vm = ws.CreateSettingsViewModel();

        var window = new SettingsWindow(vm);
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            // 1. Ctrl+1..7 quick tab navigation + Ctrl+Tab / Ctrl+Shift+Tab
            window.KeyPressQwerty(PhysicalKey.Digit2, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            vm.ActiveTab.Should().Be("hotkeys");

            window.KeyPressQwerty(PhysicalKey.Digit3, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            vm.ActiveTab.Should().Be("privacy");

            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            vm.ActiveTab.Should().Be("lan");

            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Control | RawInputModifiers.Shift);
            Dispatcher.UIThread.RunJobs();
            vm.ActiveTab.Should().Be("privacy");

            // 2. SettingsPrivacyTabView Enter-key handlers for IgnoredApp, PasteRuleProcess, IgnoredDomain
            var privacyTab = window.GetVisualDescendants().OfType<SettingsPrivacyTabView>().Single();
            var ignoredAppBox = privacyTab.FindControl<TextBox>("IgnoredAppInputBox")!;
            vm.NewIgnoredAppText = "keepassxc.exe";
            ignoredAppBox.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.Enter,
                Source = ignoredAppBox
            });
            Dispatcher.UIThread.RunJobs();
            vm.IgnoredApps.Should().Contain(a => a.Equals("keepassxc.exe", StringComparison.OrdinalIgnoreCase));

            var pasteRuleBox = privacyTab.FindControl<TextBox>("PasteRuleProcessInputBox")!;
            vm.NewPasteRuleProcessName = "wezterm.exe";
            pasteRuleBox.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.Enter,
                Source = pasteRuleBox
            });
            Dispatcher.UIThread.RunJobs();
            vm.CustomPasteRules.Should().Contain(r => r.ProcessName.Equals("wezterm", StringComparison.OrdinalIgnoreCase));

            vm.SelectedUrlPreviewFetchModeIndex = 0; // Auto so remote options are enabled
            var ignoredDomainBox = privacyTab.FindControl<TextBox>("IgnoredDomainInputBox")!;
            vm.NewIgnoredPreviewDomainText = "intranet.local";
            ignoredDomainBox.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.Enter,
                Source = ignoredDomainBox
            });
            Dispatcher.UIThread.RunJobs();
            vm.UrlPreviewIgnoredDomains.Should().Contain("intranet.local");

            // 3. SettingToggleRow full-row click toggles inner ToggleSwitch
            var toggleRow = privacyTab.GetVisualDescendants()
                .OfType<Border>()
                .First(b => b.Classes.Contains("SettingToggleRow") && b.IsEffectivelyVisible);
            var innerToggle = toggleRow.GetVisualDescendants().OfType<ToggleSwitch>().First();
            var checkedBefore = innerToggle.IsChecked ?? false;
            var labelChild = toggleRow.GetVisualDescendants().OfType<TextBlock>().First();
            var pointer = new Avalonia.Input.Pointer(1, PointerType.Mouse, isPrimary: true);
            var props = new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased);
            var releasedArgs = new PointerReleasedEventArgs(
                labelChild,
                pointer,
                toggleRow,
                new Point(5, 5),
                timestamp: 1,
                props,
                KeyModifiers.None,
                MouseButton.Left);
            labelChild.RaiseEvent(releasedArgs);
            Dispatcher.UIThread.RunJobs();
            (innerToggle.IsChecked ?? false).Should().Be(!checkedBefore);

            // 4. Inline hotkey recording tunnel in SettingsWindow:
            //    modifier-only ignored, no-modifier warning, Win blocked when disabled, valid commit, Esc cancel
            window.KeyPressQwerty(PhysicalKey.Digit2, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            vm.AllowWinKeyModifier = false;
            vm.StartRecordingHotkeyCommand.Execute("quick_paste");
            vm.RecordingActionKey.Should().Be("quick_paste");

            // Modifier-only key is swallowed without ending recording
            window.KeyPressQwerty(PhysicalKey.ControlLeft, RawInputModifiers.Control);
            vm.RecordingActionKey.Should().Be("quick_paste");

            // Single key without modifier on global hotkey warns and keeps recording
            window.KeyPressQwerty(PhysicalKey.K, RawInputModifiers.None);
            vm.StatusSeverity.Should().Be(SettingsStatusSeverity.Warning);
            vm.RecordingActionKey.Should().Be("quick_paste");

            // Win+K blocked when AllowWinKeyModifier=false
            window.KeyPressQwerty(PhysicalKey.K, RawInputModifiers.Meta);
            vm.StatusSeverity.Should().Be(SettingsStatusSeverity.Warning);
            vm.RecordingActionKey.Should().Be("quick_paste");

            // Valid Alt+Shift+Q commits and ends recording
            window.KeyPressQwerty(PhysicalKey.Q, RawInputModifiers.Alt | RawInputModifiers.Shift);
            vm.RecordingActionKey.Should().BeNullOrEmpty();
            vm.QuickPasteHotkey.Should().Contain("Q");

            // Start recording again then Esc cancels recording (does NOT close window)
            vm.StartRecordingHotkeyCommand.Execute("quick_paste");
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            vm.RecordingActionKey.Should().BeNullOrEmpty();
            window.IsVisible.Should().BeTrue();

            // 5. Search keyboard navigation (Ctrl+F, Down, Up, Enter)
            window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control);
            vm.SettingsSearchQuery = "OCR";
            Dispatcher.UIThread.RunJobs();
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            vm.ActiveTab.Should().Be("ocr");

            // 6. Left sidebar Up/Down navigation
            var navPanel = window.FindControl<StackPanel>("NavSidebarPanel")!;
            navPanel.Children.OfType<Button>().First().Focus();
            Dispatcher.UIThread.RunJobs();
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            // 7. Storage tab + Migrate button when HasDatabasePathInputChanges == true (skips OS picker)
            window.KeyPressQwerty(PhysicalKey.Digit6, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            vm.ActiveTab.Should().Be("storage");
            var storageTab = window.GetVisualDescendants().OfType<SettingsStorageTabView>().Single();
            storageTab.Should().NotBeNull();
            var customTarget = Path.Combine(ws.TempDirectory, "migrated_ui", "netclip.db");
            vm.SetCustomDatabasePathDraft(customTarget);
            vm.HasDatabasePathInputChanges.Should().BeTrue();
            await window.TriggerMigrateDbPathPickerAsync();
            Dispatcher.UIThread.RunJobs();

            // 8. Ctrl+S applies settings cleanly
            window.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_AndWorkbenchView_Shortcuts_TextBoxSuppressionRegression_Chrome_AndFlyouts()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("MainWorkbenchCompUi");
        await ws.HistoryService.CreateGroupAsync("Docs", "Documentation");
        var e1 = await ws.HistoryService.CreateManualTextClipAsync("First workbench clip");
        ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        var pngBytes = TestPngFactory.CreateSolidPng(32, 32, new SkiaSharp.SKColor(0x22, 0x88, 0xCC, 0xFF));
        ws.Gateway.EnqueueRead(new ClipboardPayload
        {
            ContentType = ClipboardContentType.Image,
            ImagePngBytes = pngBytes,
            ImageWidth = 32,
            ImageHeight = 32
        });
        var imgEntry = await ws.HistoryService.CaptureCurrentClipboardAsync();

        using var vm = ws.CreateMainWindowViewModel(
            uiPost: action => Dispatcher.UIThread.Post(action),
            searchDebounceMs: 0);
        await vm.RefreshAsync();

        var lightboxCount = 0;
        var pasteCount = 0;
        vm.OpenLightboxRequested += (_, _) => lightboxCount++;
        vm.HideAndPasteRequested += (_, _) => pasteCount++;

        var window = new MainWindow(vm, ws.ForegroundWindowService, ws.DataTransferService);
        window.ShowWorkbench(new nint(0x8888));
        Dispatcher.UIThread.RunJobs();

        try
        {
            var workbench = window.GetVisualDescendants().OfType<WorkbenchView>().Single();
            var searchBox = workbench.FindControl<TextBox>("WorkbenchSearchBox")!;

            // REGRESSION: Delete / Enter / Space / Ctrl+Z must be suppressed when e.Source is a child visual (TextPresenter) inside TextBox!
            Interactive textPresenter = searchBox.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault() ?? (Interactive)searchBox;
            vm.SelectedEntry = vm.Entries.First(e => e.Id == imgEntry!.Id);
            var countBefore = vm.Entries.Count;

            textPresenter.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.Delete,
                Source = textPresenter
            });
            textPresenter.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.Space,
                Source = textPresenter
            });
            textPresenter.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.Enter,
                Source = textPresenter
            });
            Dispatcher.UIThread.RunJobs();

            vm.Entries.Count.Should().Be(countBefore, "Delete inside TextBox child visual must not delete clipboard entries");
            lightboxCount.Should().Be(0, "Space inside TextBox child visual must not open image lightbox");
            pasteCount.Should().Be(0, "Enter inside TextBox child visual must not trigger paste");

            // Focus list item outside TextBox -> Space opens lightbox, Shift+Enter plain-pastes, Enter pastes, Ctrl+P pins, Delete + Ctrl+Z undoes
            var clipList = workbench.FindControl<ListBox>("WorkbenchClipList")!;
            var selectedItem = clipList.ContainerFromItem(vm.SelectedEntry!) as Control
                               ?? clipList.GetVisualDescendants().OfType<ListBoxItem>().First();
            selectedItem.Focus();
            Dispatcher.UIThread.RunJobs();
            searchBox.IsFocused.Should().BeFalse();

            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            lightboxCount.Should().Be(1);

            vm.SelectedEntry = vm.Entries.First(e => e.Id == e1!.Id);
            window.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();

            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Shift);
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            await AsyncWaitHelper.EnsureUntilAsync(() => pasteCount > 0, "Enter did not trigger paste in MainWindow.", pump: () => Dispatcher.UIThread.RunJobs());

            window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            await AsyncWaitHelper.EnsureUntilAsync(() => vm.HasUndoableDeletion, "Delete did not delete in MainWindow.", pump: () => Dispatcher.UIThread.RunJobs());

            window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            await AsyncWaitHelper.EnsureUntilAsync(() => vm.Entries.Any(e => e.FullText == "First workbench clip"), "Ctrl+Z did not undo in MainWindow.", pump: () => Dispatcher.UIThread.RunJobs());

            // Ctrl+M merge paste
            vm.Entries[0].IsChecked = true;
            vm.UpdateCheckedStats();
            window.KeyPressQwerty(PhysicalKey.M, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();

            // Build context menu & special paste flyout (covers ClipboardContextMenuFactory branches)
            var latexEntry = await ws.HistoryService.CreateManualTextClipAsync(@"$$E = mc^2$$ https://example.com/?utm_source=test");
            await vm.RefreshAsync();
            Dispatcher.UIThread.RunJobs();
            var latexVm = vm.Entries.First(e => e.Id == latexEntry!.Id);
            var ctxMenu = ClipboardContextMenuFactory.BuildForEntry(vm, latexVm);
            ctxMenu.ItemsSource.Should().NotBeNull();
            var specialFlyout = ClipboardContextMenuFactory.BuildSpecialPasteFlyout(vm);
            specialFlyout.Items.Should().NotBeEmpty();

            // Workbench chrome: minimize -> ShowWorkbench restores from minimized
            window.WindowState = WindowState.Minimized;
            window.ShowWorkbench(new nint(0x9999), skipRefresh: true);
            Dispatcher.UIThread.RunJobs();
            window.WindowState.Should().Be(WindowState.Normal);
            window.CapturedTargetWindowHandle.Should().Be(new nint(0x9999));
        }
        finally
        {
            window.AllowFinalClose();
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task Lightbox_OcrCtrlCRegression_ZoomPan_AndDialogs_EscAndSave_WorkCleanly()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("LightboxAndDialogsCompUi");
        var pngPath = TestPngFactory.WritePngToFile(ws.ImagesDirectory, "lb.png", 64, 48);
        var entry = ClipboardEntryBuilder.Image("lb.png", 64, 48, 1024).WithId(501).Build();
        using var entryVm = new ClipboardEntryViewModel(entry, pngPath, 1, ws.TimeProvider.GetUtcNow());

        var ocrService = Substitute.For<IOcrService>();
        ocrService.RecognizeAsync(Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new OcrExtractionResult(true, true, "Extracted Invoice #42", 1, "Windows OCR")));

        using var lightboxVm = new LightboxViewModel(entryVm, ocrService, ws.HistoryService);
        var pasteRequested = false;
        lightboxVm.RequestPasteImage += (_, _) => pasteRequested = true;

        var lightbox = new QuickPasteLightboxWindow(lightboxVm);
        lightbox.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            await AsyncWaitHelper.EnsureUntilAsync(
                () => lightboxVm.HasOcrText,
                "Lightbox did not populate OCR text on Opened.",
                pump: () => Dispatcher.UIThread.RunJobs());

            ws.Gateway.ResetWrites();

            // REGRESSION: Ctrl+C when SelectableTextBlock has SelectedText MUST NOT override with CopyOriginalImage!
            var selectable = lightbox.GetVisualDescendants().OfType<SelectableTextBlock>().First();
            selectable.SelectionStart = 0;
            selectable.SelectionEnd = 9;
            selectable.SelectedText.Should().NotBeEmpty();

            selectable.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.C,
                KeyModifiers = KeyModifiers.Control,
                Source = selectable
            });
            Dispatcher.UIThread.RunJobs();
            ws.Gateway.Writes.Should().BeEmpty("Ctrl+C with selected OCR text must copy the selected text, not overwrite with original image");

            // Ctrl+C when NO text is selected -> copies original image
            selectable.SelectionStart = 0;
            selectable.SelectionEnd = 0;
            lightbox.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            await AsyncWaitHelper.EnsureUntilAsync(
                () => ws.Gateway.Writes.Count == 1,
                "Ctrl+C without selection did not copy original image.",
                pump: () => Dispatcher.UIThread.RunJobs());

            // Ctrl+Shift+C -> copies full OCR text
            lightbox.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
            Dispatcher.UIThread.RunJobs();
            await AsyncWaitHelper.EnsureUntilAsync(
                () => ws.Gateway.Writes.Count >= 2,
                "Ctrl+Shift+C did not copy full OCR text.",
                pump: () => Dispatcher.UIThread.RunJobs());

            // Mouse wheel zoom in/out (raise on ScrollViewer inside canvas Border so event bubbles through OnCanvasPointerWheelChanged)
            var pointer = new Avalonia.Input.Pointer(2, PointerType.Mouse, isPrimary: true);
            var zoomScroll = lightbox.FindControl<ScrollViewer>("LightboxZoomScrollViewer")!;
            var initialZoom = lightboxVm.ZoomScale;
            zoomScroll.RaiseEvent(new PointerWheelEventArgs(
                zoomScroll,
                pointer,
                zoomScroll,
                new Point(20, 20),
                1,
                new PointerPointProperties(),
                KeyModifiers.None,
                new Vector(0, 1)));
            lightboxVm.ZoomScale.Should().BeGreaterThan(initialZoom);
            zoomScroll.RaiseEvent(new PointerWheelEventArgs(
                zoomScroll,
                pointer,
                zoomScroll,
                new Point(20, 20),
                2,
                new PointerPointProperties(),
                KeyModifiers.None,
                new Vector(0, -1)));

            // Enter triggers RequestPasteImage and closes the lightbox
            lightbox.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            pasteRequested.Should().BeTrue();
            lightbox.IsVisible.Should().BeFalse();
        }
        finally
        {
            if (lightbox.IsVisible)
            {
                lightbox.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }

        // Verify Esc also closes a fresh lightbox cleanly
        using var escLightboxVm = new LightboxViewModel(entryVm, ocrService, ws.HistoryService);
        var escLightbox = new QuickPasteLightboxWindow(escLightboxVm);
        escLightbox.Show();
        Dispatcher.UIThread.RunJobs();
        escLightbox.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        escLightbox.IsVisible.Should().BeFalse();

        // ClipEditorDialog: Esc unwinds IsAddingGroup, Ctrl+S saves, Esc closes
        var renderCache = new AsyncLatexRenderCache(new SkiaLatexRenderer(), maxEntries: 8);
        var editorVm = new ClipEditorViewModel(ws.HistoryService, [], entryToEdit: null, latexRenderCache: renderCache)
        {
            ContentText = "Edited clip content"
        };
        var editor = new ClipEditorDialog(editorVm);
        editor.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            editorVm.ToggleAddGroupCommand.Execute(null);
            editorVm.IsAddingGroup.Should().BeTrue();
            editor.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            editorVm.IsAddingGroup.Should().BeFalse();
            editor.IsVisible.Should().BeTrue();

            editor.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            await AsyncWaitHelper.EnsureUntilAsync(
                () => editor.SavedEntry is not null,
                "Ctrl+S did not save clip in ClipEditorDialog.",
                pump: () => Dispatcher.UIThread.RunJobs());
        }
        finally
        {
            if (editor.IsVisible)
            {
                editor.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }

        // AboutDialog, LanPeerPairingDialog, OnboardingWindow Esc close
        using var aboutVm = new AboutViewModel(SubstituteFactory.CreateAppUpdateService("1.0.0", hasUpdate: false));
        var about = new AboutDialog(aboutVm);
        about.Show();
        Dispatcher.UIThread.RunJobs();
        about.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        about.IsVisible.Should().BeFalse();

        var lanSync = SubstituteFactory.CreateLanSyncService();
        var pairingVm = new LanPeerPairingViewModel(lanSync, "SharedKey123456", 23443);
        var pairing = new LanPeerPairingDialog(pairingVm);
        pairing.Show();
        Dispatcher.UIThread.RunJobs();
        pairing.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        pairing.IsVisible.Should().BeFalse();

        var onboardingVm = new OnboardingViewModel(ws.HistoryService, ws.StartupService, lanSync, ws.DataTransferService);
        var onboarding = new OnboardingWindow(onboardingVm);
        onboarding.Show();
        Dispatcher.UIThread.RunJobs();
        onboarding.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        onboarding.IsVisible.Should().BeFalse();
        onboarding.MinimizeToTray.Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task LatexFormulaView_AndHotkeyRecorderBox_CoverRenderingModes_Errors_AndRecordingFlows()
    {
        var originalLanguage = Loc.ConfiguredLanguage;
        var cache = new AsyncLatexRenderCache(new SkiaLatexRenderer(), maxEntries: 8);
        var latexView = new LatexFormulaView
        {
            RenderCache = cache,
            DebounceMs = 0,
            LatexText = @"\frac{a+b}{c}",
            BackgroundMode = LatexBackgroundMode.PaperLight
        };

        var committedGestures = new List<string>();
        var recorder = new HotkeyRecorderBox
        {
            AllowClear = true,
            AllowWinKeyModifier = false,
            Placeholder = "Press keys",
            StatusText = "Ready",
            IsActive = true
        };
        recorder.GestureCommitted += (_, g) => committedGestures.Add(g);

        var host = new Window
        {
            Width = 520,
            Height = 400,
            Content = new StackPanel { Children = { latexView, recorder } }
        };
        host.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            // 1. LatexFormulaView static helpers + background modes + compact mode + error fallback + language switch
            LatexFormulaView.ResolveForegroundHex(LatexBackgroundMode.PaperLight, isDarkTheme: true).Should().Be("#191C1D");
            LatexFormulaView.ResolveForegroundHex(LatexBackgroundMode.PaperDark, isDarkTheme: false).Should().Be("#E1E3E4");
            LatexFormulaView.ResolveForegroundHex(LatexBackgroundMode.ThemeSurface, isDarkTheme: true).Should().Be("#E1E3E4");
            LatexFormulaView.ResolveForegroundHex(LatexBackgroundMode.ThemeSurface, isDarkTheme: false).Should().Be("#191C1D");

            LatexFormulaView.ResolveExportBackgroundHex(LatexBackgroundMode.Transparent, false, false).Should().BeNull();
            LatexFormulaView.ResolveExportBackgroundHex(LatexBackgroundMode.PaperLight, false, exportTransparent: true).Should().BeNull();
            LatexFormulaView.ResolveExportBackgroundHex(LatexBackgroundMode.PaperLight, false, false).Should().Be("#FFFFFF");
            LatexFormulaView.ResolveExportBackgroundHex(LatexBackgroundMode.PaperDark, false, false).Should().Be("#191C1D");
            LatexFormulaView.ResolveExportBackgroundHex(LatexBackgroundMode.ThemeSurface, isDarkTheme: true, false).Should().Be("#191C1D");
            LatexFormulaView.ResolveExportBackgroundHex(LatexBackgroundMode.ThemeSurface, isDarkTheme: false, false).Should().Be("#FFFFFF");

            var formulaImage = latexView.FindControl<Image>("FormulaImage")!;
            await AsyncWaitHelper.EnsureUntilAsync(
                () => formulaImage.Source is not null,
                "LatexFormulaView did not render valid formula.",
                pump: () => Dispatcher.UIThread.RunJobs());

            latexView.BackgroundMode = LatexBackgroundMode.PaperDark;
            latexView.BackgroundMode = LatexBackgroundMode.Transparent;
            latexView.BackgroundMode = LatexBackgroundMode.ThemeSurface;
            latexView.ZoomFactor = 1.5;
            latexView.MaxFormulaHeight = 120;
            latexView.CompactMode = true;
            Dispatcher.UIThread.RunJobs();
            latexView.CompactMode = false;

            // Syntax error triggers ErrorBanner & language change re-formats error banner
            latexView.LatexText = @"\frac{unclosed";
            var errorBanner = latexView.FindControl<Control>("ErrorBanner")!;
            await AsyncWaitHelper.EnsureUntilAsync(
                () => errorBanner.IsVisible,
                "LatexFormulaView did not show ErrorBanner on invalid LaTeX.",
                pump: () => Dispatcher.UIThread.RunJobs());
            Loc.ApplyLanguage(AppLanguage.EnUs);
            Dispatcher.UIThread.RunJobs();

            // Clear visual when text cleared
            latexView.LatexText = string.Empty;
            Dispatcher.UIThread.RunJobs();
            errorBanner.IsVisible.Should().BeFalse();

            // 2. HotkeyRecorderBox interactive recording & key mapping
            HotkeyRecorderBox.FormatDisplayGesture(string.Empty).Should().BeEmpty();
            HotkeyRecorderBox.FormatDisplayGesture("Ctrl+Shift+V").Should().Be("Ctrl + Shift + V");
            HotkeyRecorderBox.TryMapKey(Key.NumPad5, out var np5).Should().BeTrue();
            np5.Should().Be("5");
            HotkeyRecorderBox.TryMapKey(Key.F12, out var f12).Should().BeTrue();
            f12.Should().Be("F12");
            HotkeyRecorderBox.TryMapKey(Key.OemTilde, out var tilde).Should().BeTrue();
            tilde.Should().Be("~");
            HotkeyRecorderBox.TryBuildGestureFromKey(Key.K, KeyModifiers.None, allowSingleKey: true, out _, out _, out var singleFormatted).Should().BeTrue();
            singleFormatted.Should().Be("K");

            recorder.Focus();
            Dispatcher.UIThread.RunJobs();
            // Enter enters recording mode
            recorder.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = recorder });
            recorder.IsRecording.Should().BeTrue();
            HotkeyRecorderBox.IsAnyRecording.Should().BeTrue();

            // Modifier-only ignored
            recorder.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.LeftCtrl, KeyModifiers = KeyModifiers.Control, Source = recorder });
            recorder.IsRecording.Should().BeTrue();

            // Single key without modifier shows hint & stays recording
            recorder.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.K, KeyModifiers = KeyModifiers.None, Source = recorder });
            recorder.IsRecording.Should().BeTrue();

            // Win+K blocked because AllowWinKeyModifier == false
            recorder.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.K, KeyModifiers = KeyModifiers.Meta, Source = recorder });
            recorder.IsRecording.Should().BeTrue();

            // Valid Ctrl+Alt+K commits and stops recording
            recorder.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.K, KeyModifiers = KeyModifiers.Control | KeyModifiers.Alt, Source = recorder });
            recorder.IsRecording.Should().BeFalse();
            recorder.Gesture.Should().Be("Ctrl+Alt+K");
            committedGestures.Should().Contain("Ctrl+Alt+K");

            // Space starts recording, Back clears when AllowClear=true
            recorder.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space, Source = recorder });
            recorder.IsRecording.Should().BeTrue();
            recorder.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Back, Source = recorder });
            recorder.IsRecording.Should().BeFalse();
            recorder.Gesture.Should().BeEmpty();

            // Conflict & Esc cancel paths
            recorder.IsConflict = true;
            recorder.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = recorder });
            recorder.IsRecording.Should().BeTrue();
            recorder.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = recorder });
            recorder.IsRecording.Should().BeFalse();
            HotkeyRecorderBox.IsAnyRecording.Should().BeFalse();
        }
        finally
        {
            host.Close();
            Dispatcher.UIThread.RunJobs();
            Loc.ApplyLanguage(originalLanguage);
        }
    }
}
