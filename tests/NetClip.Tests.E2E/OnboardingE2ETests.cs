using AwesomeAssertions;
using NetClip.Core.Models;
using NetClip.TestKit.Traits;
using NetClip.Tests.E2E.Harness;
using NetClip.Tests.E2E.PageObjects;
using Xunit;

namespace NetClip.Tests.E2E;

[Trait(TestCategories.Key, TestCategories.E2E)]
public sealed class OnboardingE2ETests
{
    [Fact]
    public async Task FirstRun_CompletingOnboarding_OpensWorkbenchAndPersistsCompletion()
    {
        using var session = NetClipAppSession.Create();
        // Seed only non-disruptive defaults while keeping HasCompletedOnboarding = false
        await session.SeedDatabaseAsync(
            settings: NetClipAppSession.CreateIsolatedWorkbenchSettings(
                language: AppLanguage.EnUs,
                hasCompletedOnboarding: false));

        session.Launch();

        var onboarding = OnboardingPage.WaitFor(session);
        // Ensure test never registers a Windows Startup registry key
        onboarding.SetLaunchAtStartup(false);
        onboarding.SetLanDiscovery(false);
        onboarding.ClickStartUsingNetClip();

        session.WaitForWindowClosed(OnboardingPage.WindowAutomationId).Should().BeTrue(
            "completing onboarding must close OnboardingWindow");

        var workbench = WorkbenchPage.WaitFor(session);
        workbench.TitleText.Should().NotBeNullOrWhiteSpace();

        var persisted = await session.ReadSettingsAsync();
        persisted.HasCompletedOnboarding.Should().BeTrue();
        persisted.LaunchAtStartup.Should().BeFalse();
        persisted.LanSyncEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task FirstRun_SkipAndMinimizeToTray_KeepsProcessAliveAndAllowsReactivation()
    {
        using var session = NetClipAppSession.Create();
        await session.SeedDatabaseAsync(
            settings: NetClipAppSession.CreateIsolatedWorkbenchSettings(
                language: AppLanguage.EnUs,
                hasCompletedOnboarding: false));

        session.Launch();

        var onboarding = OnboardingPage.WaitFor(session);
        onboarding.SetLaunchAtStartup(false);
        onboarding.ClickSkipAndMinimize();

        session.WaitForWindowClosed(OnboardingPage.WindowAutomationId).Should().BeTrue(
            "skipping onboarding should dismiss OnboardingWindow");

        session.Application!.HasExited.Should().BeFalse(
            "skipping to tray must keep NetClip resident in the background");

        var persisted = await session.ReadSettingsAsync();
        persisted.HasCompletedOnboarding.Should().BeTrue();

        // Signaling via a secondary instance with the same --instance-id must bring up Workbench
        var exitCode = session.LaunchSecondaryInstanceAndWaitForExit();
        exitCode.Should().Be(0);

        var workbench = WorkbenchPage.WaitFor(session);
        workbench.TitleText.Should().NotBeNullOrWhiteSpace();
    }
}
