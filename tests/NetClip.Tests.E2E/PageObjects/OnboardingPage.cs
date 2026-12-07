using FlaUI.Core.AutomationElements;
using NetClip.Tests.E2E.Harness;

namespace NetClip.Tests.E2E.PageObjects;

internal sealed class OnboardingPage
{
    public const string WindowAutomationId = "OnboardingWindow";

    public Window Window { get; }

    public OnboardingPage(Window window)
    {
        Window = window ?? throw new ArgumentNullException(nameof(window));
    }

    public static OnboardingPage WaitFor(NetClipAppSession session, TimeSpan? timeout = null)
        => new(session.WaitForWindowByAutomationId(WindowAutomationId, timeout));

    public void SetLaunchAtStartup(bool enabled)
        => Window.ToggleCheckBox("Onboarding.LaunchAtStartupCheckBox", enabled);

    public void SetPasswordShield(bool enabled)
        => Window.ToggleCheckBox("Onboarding.PasswordShieldCheckBox", enabled);

    public void SetLanDiscovery(bool enabled)
        => Window.ToggleCheckBox("Onboarding.LanDiscoveryCheckBox", enabled);

    public void SelectLanguageByIndex(int index)
        => Window.SelectComboBoxByIndex("Onboarding.LanguageComboBox", index);

    public void ClickStartUsingNetClip()
        => Window.InvokeButton("Onboarding.StartButton");

    public void ClickSkipAndMinimize()
        => Window.InvokeButton("Onboarding.SkipMinimizeButton");
}
