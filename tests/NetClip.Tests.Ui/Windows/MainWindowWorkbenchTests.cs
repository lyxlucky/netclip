using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using NetClip.App.ViewModels;
using NetClip.App.Views;
using NetClip.Core.Localization;
using NetClip.Core.Models;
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

            // Delete an entry -> Undo restores all 4 entries while Workbench stays mounted
            var victim = vm.Entries[0];
            await vm.DeleteEntryCommand.ExecuteAsync(victim);
            Dispatcher.UIThread.RunJobs();
            vm.HasUndoableDeletion.Should().BeTrue();

            await vm.UndoLastDeletionCommand.ExecuteAsync(null);
            await vm.RefreshAsync();
            Dispatcher.UIThread.RunJobs();
            vm.Entries.Should().HaveCount(4);

            // Multi-select two entries and activate Diff view in Workbench inspector
            vm.SelectedEntries.Clear();
            vm.SelectedEntries.Add(vm.Entries[0]);
            vm.SelectedEntries.Add(vm.Entries[1]);
            vm.CompareSelectedClipsCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            vm.IsInspectorDiffActive.Should().BeTrue();
            vm.InspectorDiffText.Should().NotBeNullOrWhiteSpace();
            window.CaptureRenderedFrame().Should().NotBeNull();

            vm.CloseInspectorDiffCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            vm.IsInspectorDiffActive.Should().BeFalse();
        }
        finally
        {
            window.AllowFinalClose();
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task WorkbenchTextPreview_DecluttersMetadataAndSubHeader_AndRoutesDeveloperViewsThroughDropdown()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("WorkbenchDeclutterUi");
        await ws.HistoryService.CreateManualTextClipAsync("{\"hello\":\"world\"}\nHello {{date}}");
        ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        await ws.HistoryService.CreateManualTextClipAsync("https://example.com/docs?utm_source=test");
        ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        await ws.HistoryService.CreateManualTextClipAsync(@"$$\frac{1}{2}$$");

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
            var workbench = window.GetVisualDescendants().OfType<WorkbenchView>().Single();
            var jsonEntry = vm.Entries.Single(e => e.FullText.Contains("hello", StringComparison.Ordinal));
            vm.SelectedEntry = jsonEntry;
            Dispatcher.UIThread.RunJobs();

            // 1. Default text preview has no SHA-256, UTF-8, or raw MIME text in visible UI
            var visibleTexts = workbench.GetVisualDescendants()
                .OfType<TextBlock>()
                .Where(tb => tb.IsEffectivelyVisible)
                .Select(tb => tb.Text)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .ToList();

            string[] forbiddenNoise = ["SHA-256", "UTF-8", "text/plain", "application/json", "application/x-tex", "CF_UNICODETEXT", "CF_HDROP", "PNG / CF_DIB"];
            foreach (var noise in forbiddenNoise)
            {
                visibleTexts.Should().NotContain(
                    t => t!.Contains(noise, StringComparison.OrdinalIgnoreCase),
                    "default text preview must not display '{0}'",
                    noise);
            }

            // 2. Developer view & text action buttons are tucked inside Workbench.DeveloperViewButton MenuFlyout
            var visibleButtonIds = workbench.GetVisualDescendants()
                .OfType<Button>()
                .Where(b => b.IsEffectivelyVisible)
                .Select(AutomationProperties.GetAutomationId)
                .ToList();
            visibleButtonIds.Should().Contain("Workbench.DeveloperViewButton");
            visibleButtonIds.Should().NotContain(["Workbench.InspectorTabSource", "Workbench.InspectorTabHex", "Workbench.InspectorTabFormats"]);

            var devButton = workbench.GetVisualDescendants()
                .OfType<Button>()
                .Single(b => AutomationProperties.GetAutomationId(b) == "Workbench.DeveloperViewButton");
            var flyout = devButton.Flyout.Should().BeOfType<MenuFlyout>().Subject;
            flyout.ShowAt(devButton);
            Dispatcher.UIThread.RunJobs();
            var menuItems = flyout.Items.OfType<MenuItem>().ToList();

            var sourceItem = menuItems.Single(m => AutomationProperties.GetAutomationId(m) == "Workbench.InspectorTabSource");
            var hexItem = menuItems.Single(m => AutomationProperties.GetAutomationId(m) == "Workbench.InspectorTabHex");
            var formatsItem = menuItems.Single(m => AutomationProperties.GetAutomationId(m) == "Workbench.InspectorTabFormats");
            var previewItem = menuItems.Single(m => AutomationProperties.GetAutomationId(m) == "Workbench.InspectorTabPreview");
            var expandItem = menuItems.Single(m => AutomationProperties.GetAutomationId(m) == "Workbench.DeveloperExpandTemplateItem");
            var minifyItem = menuItems.Single(m => AutomationProperties.GetAutomationId(m) == "Workbench.DeveloperMinifyItem");
            var escapeItem = menuItems.Single(m => AutomationProperties.GetAutomationId(m) == "Workbench.DeveloperEscapeItem");

            sourceItem.Command.Should().NotBeNull();
            sourceItem.Command!.Execute(sourceItem.CommandParameter);
            Dispatcher.UIThread.RunJobs();
            vm.IsInspectorTabSource.Should().BeTrue();

            hexItem.Command!.Execute(hexItem.CommandParameter);
            Dispatcher.UIThread.RunJobs();
            vm.IsInspectorTabHex.Should().BeTrue();

            formatsItem.Command!.Execute(formatsItem.CommandParameter);
            Dispatcher.UIThread.RunJobs();
            vm.IsInspectorTabFormats.Should().BeTrue();
            vm.InspectorFormatsList.Should().NotBeEmpty();
            foreach (var row in vm.InspectorFormatsList)
            {
                row.FormatName.Should().NotContainEquivalentOf("CF_UNICODETEXT")
                    .And.NotContainEquivalentOf("CF_HDROP")
                    .And.NotContainEquivalentOf("CF_DIB");
                row.Description.Should().NotContainEquivalentOf("UTF-8")
                    .And.NotContainEquivalentOf("UTF-16")
                    .And.NotContainEquivalentOf("32-bit RGBA");
            }

            // Developer actions execute cleanly
            expandItem.Command!.Execute(expandItem.CommandParameter);
            minifyItem.Command!.Execute(minifyItem.CommandParameter);
            escapeItem.Command!.Execute(escapeItem.CommandParameter);

            previewItem.Command!.Execute(previewItem.CommandParameter);
            flyout.Hide();
            Dispatcher.UIThread.RunJobs();
            vm.IsInspectorTabPreview.Should().BeTrue();

            // 3. Standalone formula preview sub-header contains no raw application/x-tex
            var latexEntry = vm.Entries.Single(e => e.IsLatex);
            vm.SelectedEntry = latexEntry;
            Dispatcher.UIThread.RunJobs();
            vm.InspectorLatexSubHeader.Should().NotContainEquivalentOf("application/x-tex");

            // 4. Web link preview sub-header contains no raw text/uri-list
            var urlEntry = vm.Entries.Single(e => e.IsLink);
            vm.SelectedEntry = urlEntry;
            Dispatcher.UIThread.RunJobs();
            vm.InspectorUrlSubHeader.Should().NotContainEquivalentOf("text/uri-list");
            workbench.GetVisualDescendants()
                .OfType<TextBlock>()
                .Where(tb => tb.IsEffectivelyVisible)
                .Select(tb => tb.Text)
                .Should().NotContain(t => t != null && t.Contains("text/uri-list", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            window.AllowFinalClose();
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
