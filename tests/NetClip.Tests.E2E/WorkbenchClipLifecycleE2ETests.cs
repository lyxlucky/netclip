using AwesomeAssertions;
using NetClip.Core.Models;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Traits;
using NetClip.Tests.E2E.Harness;
using NetClip.Tests.E2E.PageObjects;
using Xunit;

namespace NetClip.Tests.E2E;

[Trait(TestCategories.Key, TestCategories.E2E)]
public sealed class WorkbenchClipLifecycleE2ETests
{
    [Fact]
    public async Task CreateClipViaEditorWithTransform_AppearsInWorkbenchAndPersistsToSqlite()
    {
        using var session = NetClipAppSession.Create();
        await session.SeedDatabaseAsync(
            settings: NetClipAppSession.CreateIsolatedWorkbenchSettings(AppLanguage.EnUs));

        session.Launch();
        var workbench = WorkbenchPage.WaitFor(session);

        workbench.ClickNewClip();
        var editor = ClipEditorPage.WaitFor(session);

        const string alias = "E2E Deploy Snippet";
        const string rawText = "line-alpha\n\nline-beta\n\nline-gamma";

        editor.SetAlias(alias);
        editor.SetContent(rawText);
        editor.ClickRemoveEmptyLines();

        FlaUiExtensions.WaitUntil(
            () => !editor.GetContent().Contains("\n\n", StringComparison.Ordinal) &&
                  editor.GetContent().Contains("line-beta", StringComparison.Ordinal),
            TimeSpan.FromSeconds(5)).Should().BeTrue("Remove Empty Lines transform should compact blank lines");

        editor.SetNeverAutoDelete(true);
        editor.ClickSaveChanges();

        session.WaitForWindowClosed(ClipEditorPage.WindowAutomationId).Should().BeTrue(
            "saving clip should close ClipEditorDialog");

        workbench.WaitForClipContaining(alias).Should().BeTrue(
            "newly created clip should appear in WorkbenchClipList");

        var persisted = await session.ReadEntriesAsync();
        persisted.Should().ContainSingle(e =>
            e.Alias == alias &&
            e.TextContent != null &&
            e.TextContent.Contains("line-alpha", StringComparison.Ordinal) &&
            e.TextContent.Contains("line-gamma", StringComparison.Ordinal) &&
            !e.TextContent.Contains("\n\n", StringComparison.Ordinal) &&
            e.NeverAutoDelete);
    }

    [Fact]
    public async Task SearchFilterCaseSensitivityAndEmptyStateRecovery_WorksEndToEnd()
    {
        using var session = NetClipAppSession.Create();
        var now = DateTimeOffset.UtcNow;
        await session.SeedDatabaseAsync(
            settings: NetClipAppSession.CreateIsolatedWorkbenchSettings(AppLanguage.EnUs),
            entries:
            [
                ClipboardEntryBuilder.Text("AlphaToken-101").WithAlias("Alpha Note").WithTimestamps(now.AddMinutes(-3)).Build(),
                ClipboardEntryBuilder.Code("public sealed class BetaService {}").WithAlias("Beta Code").WithTimestamps(now.AddMinutes(-2)).Build(),
                ClipboardEntryBuilder.Text("gamma_lower_value").WithAlias("Gamma Entry").WithTimestamps(now.AddMinutes(-1)).Build()
            ]);

        session.Launch();
        var workbench = WorkbenchPage.WaitFor(session);

        workbench.WaitForClipCount(3).Should().BeTrue("all 3 seeded entries should render in WorkbenchClipList");

        // 1. Substring search narrows results to 1 matching entry
        workbench.SetSearchQuery("BetaService");
        workbench.WaitForClipCount(1).Should().BeTrue("search for 'BetaService' should narrow list to 1 entry");
        workbench.ClipListContainsText("Beta Code").Should().BeTrue();

        // 2. Non-matching query displays empty no-match recovery state with Clear Filters CTA
        workbench.SetSearchQuery("ZZZ_NO_MATCH_99999");
        FlaUiExtensions.WaitUntil(
            () => workbench.HasVisibleElement("Workbench.ClearFiltersButton"),
            TimeSpan.FromSeconds(6)).Should().BeTrue("no-match query should reveal the Clear Filters recovery button");

        // 3. Clicking Clear Filters restores all 3 entries
        workbench.ClickClearFiltersFromEmptyState();
        workbench.WaitForClipCount(3).Should().BeTrue("clearing filters should restore all 3 seeded entries");

        // 4. Case-sensitive search toggle ('Aa') distinguishes 'ALPHA' vs 'Alpha'
        workbench.ClickToggleCaseSensitiveSearch();
        workbench.SetSearchQuery("ALPHA");
        FlaUiExtensions.WaitUntil(
            () => workbench.HasVisibleElement("Workbench.ClearFiltersButton"),
            TimeSpan.FromSeconds(6)).Should().BeTrue("case-sensitive search for 'ALPHA' should not match 'AlphaToken-101'");

        workbench.SetSearchQuery("Alpha");
        workbench.WaitForClipCount(1).Should().BeTrue("case-sensitive search for 'Alpha' should match 'AlphaToken-101'");
    }

    [Fact]
    public async Task PinDeleteAndUndoDeletion_RestoresClipInUiAndSqlite()
    {
        using var session = NetClipAppSession.Create();
        var now = DateTimeOffset.UtcNow;
        await session.SeedDatabaseAsync(
            settings: NetClipAppSession.CreateIsolatedWorkbenchSettings(AppLanguage.EnUs),
            entries:
            [
                ClipboardEntryBuilder.Text("Important clip for pin and undo").WithAlias("UndoTargetClip").WithTimestamps(now).Build()
            ]);

        session.Launch();
        var workbench = WorkbenchPage.WaitFor(session);

        workbench.WaitForClipCount(1).Should().BeTrue();
        workbench.SelectClipContaining("UndoTargetClip").Should().BeTrue();

        // Pin entry and verify Pinned smart view shows it
        workbench.ClickTogglePin();
        FlaUiExtensions.WaitUntil(() => workbench.NavPinnedCountText.Trim() == "1", TimeSpan.FromSeconds(6))
            .Should().BeTrue("pinning clip should increment Pinned count to 1");

        workbench.ClickNavPinned();
        workbench.WaitForClipCount(1).Should().BeTrue("Pinned view should display the pinned entry");

        // Unpin, switch back to All, delete, and verify floating Undo bar restores it
        workbench.ClickTogglePin();
        FlaUiExtensions.WaitUntil(() => workbench.NavPinnedCountText.Trim() == "0", TimeSpan.FromSeconds(6))
            .Should().BeTrue("unpinning clip should decrement Pinned count back to 0");

        workbench.ClickNavAll();
        workbench.WaitForClipCount(1).Should().BeTrue();
        workbench.SelectClipContaining("UndoTargetClip").Should().BeTrue();

        workbench.ClickDeleteSelected();
        FlaUiExtensions.WaitUntil(
            () => workbench.HasVisibleElement("MainWindow.UndoButton"),
            TimeSpan.FromSeconds(6)).Should().BeTrue("deleting a clip should display the floating Undo bar");

        workbench.ClickUndoDeletion();
        workbench.WaitForClipContaining("UndoTargetClip").Should().BeTrue(
            "clicking Undo should restore the deleted clip back into the Workbench list");

        var persisted = await session.ReadEntriesAsync();
        persisted.Should().ContainSingle(e => e.Alias == "UndoTargetClip");
    }

    [Fact]
    public async Task CreateCustomGroupAndToggleMonitoring_UpdatesUiAndDatabase()
    {
        using var session = NetClipAppSession.Create();
        await session.SeedDatabaseAsync(
            settings: NetClipAppSession.CreateIsolatedWorkbenchSettings(AppLanguage.EnUs));

        session.Launch();
        var workbench = WorkbenchPage.WaitFor(session);

        // 1. Create custom group inline in left sidebar
        const string groupName = "E2E Snippets";
        workbench.CreateCustomGroup(groupName);

        var groupPersisted = FlaUiExtensions.WaitUntil(
            () => session.ReadGroupsAsync().GetAwaiter().GetResult().Any(g => g.Name == groupName),
            TimeSpan.FromSeconds(8));
        groupPersisted.Should().BeTrue("custom group created from sidebar should persist in SQLite");

        // 2. Toggle clipboard monitoring status pill twice and verify label flips cleanly
        var initialLabel = workbench.MonitoringLabelText;
        initialLabel.Should().NotBeNullOrWhiteSpace();

        workbench.ClickToggleMonitoring();
        FlaUiExtensions.WaitUntil(
            () => !string.Equals(workbench.MonitoringLabelText, initialLabel, StringComparison.Ordinal),
            TimeSpan.FromSeconds(5)).Should().BeTrue("toggling monitoring should switch the pill status label");

        workbench.ClickToggleMonitoring();
        FlaUiExtensions.WaitUntil(
            () => string.Equals(workbench.MonitoringLabelText, initialLabel, StringComparison.Ordinal),
            TimeSpan.FromSeconds(5)).Should().BeTrue("toggling monitoring a second time should restore original label");
    }
}
