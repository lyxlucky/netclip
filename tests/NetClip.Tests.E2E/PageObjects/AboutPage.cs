using FlaUI.Core.AutomationElements;
using NetClip.Tests.E2E.Harness;

namespace NetClip.Tests.E2E.PageObjects;

internal sealed class AboutPage
{
    public const string WindowAutomationId = "AboutDialog";

    public Window Window { get; }

    public AboutPage(Window window)
    {
        Window = window ?? throw new ArgumentNullException(nameof(window));
    }

    public static AboutPage WaitFor(NetClipAppSession session, TimeSpan? timeout = null)
        => new(session.WaitForWindowByAutomationId(WindowAutomationId, timeout));

    public string VersionText => Window.ReadTextValue("About.VersionText");

    public void ClickClose() => Window.InvokeButton("About.CloseButton");
}
