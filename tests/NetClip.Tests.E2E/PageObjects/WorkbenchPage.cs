using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using NetClip.Tests.E2E.Harness;

namespace NetClip.Tests.E2E.PageObjects;

internal sealed class WorkbenchPage
{
    public const string WindowAutomationId = "MainWindow";

    public Window Window { get; }

    public WorkbenchPage(Window window)
    {
        Window = window ?? throw new ArgumentNullException(nameof(window));
    }

    public static WorkbenchPage WaitFor(NetClipAppSession session, TimeSpan? timeout = null)
        => new(session.WaitForWindowByAutomationId(WindowAutomationId, timeout));

    public string TitleText => Window.ReadTextValue("Workbench.TitleText");

    public string MonitoringLabelText => Window.ReadTextValue("Workbench.MonitoringLabelText");

    public string NavAllCountText => Window.ReadTextValue("Workbench.NavAllCountText");

    public string NavPinnedCountText => Window.ReadTextValue("Workbench.NavPinnedCountText");

    public void ClickNewClip() => Window.InvokeButton("Workbench.NewClipButton");

    public void ClickOpenSettings() => Window.InvokeButton("Workbench.OpenSettingsButton");

    public void ClickToggleMonitoring() => Window.InvokeButton("Workbench.ToggleMonitoringButton");

    public void ClickTogglePin() => Window.InvokeButton("Workbench.TogglePinButton");

    public void ClickDeleteSelected() => Window.InvokeButton("Workbench.DeleteSelectedButton");

    public void ClickUndoDeletion() => Window.InvokeButton("MainWindow.UndoButton");

    public void ClickCloseToTray() => Window.InvokeButton("Workbench.CloseToTrayButton");

    public void ClickNavAll() => Window.InvokeButton("Workbench.NavAllButton");

    public void ClickNavPinned() => Window.InvokeButton("Workbench.NavPinnedButton");

    public void ClickNavToday() => Window.InvokeButton("Workbench.NavTodayButton");

    public void ClickClearFiltersFromEmptyState() => Window.InvokeButton("Workbench.ClearFiltersButton");

    public void ClickClearSearch() => Window.InvokeButton("Workbench.ClearSearchButton");

    public void ClickToggleRegexSearch() => Window.InvokeButton("Workbench.RegexSearchButton");

    public void ClickToggleCaseSensitiveSearch() => Window.InvokeButton("Workbench.CaseSensitiveButton");

    public void ClickInspectorSourceTab()
    {
        Window.InvokeButton("Workbench.DeveloperViewButton");
        Window.InvokeButton("Workbench.InspectorTabSource");
    }

    public void ClickInspectorHexTab()
    {
        Window.InvokeButton("Workbench.DeveloperViewButton");
        Window.InvokeButton("Workbench.InspectorTabHex");
    }

    public void ClickInspectorPreviewTab()
    {
        Window.InvokeButton("Workbench.DeveloperViewButton");
        Window.InvokeButton("Workbench.InspectorTabPreview");
    }

    public void SetSearchQuery(string query) => Window.SetTextValue("Workbench.SearchTextBox", query);

    public void CreateCustomGroup(string groupName)
    {
        Window.InvokeButton("Workbench.ToggleNewGroupButton");
        Window.SetTextValue("Workbench.NewGroupNameTextBox", groupName);
        Window.InvokeButton("Workbench.CreateGroupButton");
    }

    public AutomationElement[] GetClipListItems()
    {
        var list = Window.FindFirstDescendant(cf => cf.ByAutomationId("Workbench.ClipList"));
        if (list is null)
        {
            return [];
        }

        return list.FindAllChildren(cf => cf.ByControlType(ControlType.ListItem));
    }

    public bool WaitForClipCount(int expectedCount, TimeSpan? timeout = null)
        => FlaUiExtensions.WaitUntil(() => GetClipListItems().Length == expectedCount, timeout ?? TimeSpan.FromSeconds(8));

    public bool WaitForClipContaining(string textFragment, TimeSpan? timeout = null)
        => FlaUiExtensions.WaitUntil(() => ClipListContainsText(textFragment), timeout ?? TimeSpan.FromSeconds(8));

    public bool ClipListContainsText(string textFragment)
    {
        var items = GetClipListItems();
        foreach (var item in items)
        {
            if (ElementContainsText(item, textFragment))
            {
                return true;
            }
        }

        return false;
    }

    public bool SelectClipContaining(string textFragment)
    {
        var items = GetClipListItems();
        foreach (var item in items)
        {
            if (!ElementContainsText(item, textFragment))
            {
                continue;
            }

            if (item.Patterns.SelectionItem.TryGetPattern(out var selectionPattern))
            {
                selectionPattern.Select();
                return true;
            }

            item.Click();
            return true;
        }

        return false;
    }

    public bool HasVisibleElement(string automationId)
    {
        try
        {
            var el = Window.FindFirstDescendant(cf => cf.ByAutomationId(automationId));
            return el is not null && !(el.Properties.IsOffscreen.TryGetValue(out var off) && off);
        }
        catch
        {
            return false;
        }
    }

    private static bool ElementContainsText(AutomationElement container, string fragment)
    {
        try
        {
            if (!string.IsNullOrEmpty(container.Name) &&
                container.Name.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            foreach (var textNode in container.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)))
            {
                var value = textNode.Name;
                if (!string.IsNullOrEmpty(value) &&
                    value.Contains(fragment, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch
        {
        }

        return false;
    }
}
