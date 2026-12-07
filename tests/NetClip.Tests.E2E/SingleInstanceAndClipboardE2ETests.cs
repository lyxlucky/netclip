using AwesomeAssertions;
using NetClip.Core.Models;
using NetClip.TestKit.Traits;
using NetClip.Tests.E2E.Harness;
using NetClip.Tests.E2E.PageObjects;
using Xunit;

namespace NetClip.Tests.E2E;

[Trait(TestCategories.Key, TestCategories.E2E)]
public sealed class SingleInstanceAndClipboardE2ETests
{
    [Fact]
    public async Task CloseToTrayAndLaunchSecondaryInstance_ReactivatesPrimaryWorkbench()
    {
        using var session = NetClipAppSession.Create();
        await session.SeedDatabaseAsync(
            settings: NetClipAppSession.CreateIsolatedWorkbenchSettings(AppLanguage.EnUs));

        session.Launch();
        var workbench = WorkbenchPage.WaitFor(session);

        // Clicking Close hides MainWindow to tray without terminating NetClip.exe
        workbench.ClickCloseToTray();
        session.WaitForWindowClosed(WorkbenchPage.WindowAutomationId).Should().BeTrue(
            "closing Workbench should hide MainWindow to the system tray");
        session.Application!.HasExited.Should().BeFalse(
            "NetClip primary process must stay alive in tray after hiding MainWindow");

        // Launching a second process with the same --instance-id must signal primary and exit 0
        var secondaryExitCode = session.LaunchSecondaryInstanceAndWaitForExit();
        secondaryExitCode.Should().Be(0);

        var reactivated = WorkbenchPage.WaitFor(session);
        reactivated.TitleText.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task RealWindowsClipboardWrite_IsCapturedIntoWorkbenchAndSqlite()
    {
        var previousClipboardText = WindowsClipboardTestHelper.TryGetUnicodeText();
        var marker = $"NetClip_FlaUI_Clipboard_E2E_{Guid.NewGuid():N}";

        try
        {
            using var session = NetClipAppSession.Create();
            await session.SeedDatabaseAsync(
                settings: NetClipAppSession.CreateIsolatedWorkbenchSettings(AppLanguage.EnUs));

            session.Launch();
            var workbench = WorkbenchPage.WaitFor(session);

            // Give the Win32 clipboard listener message window a brief moment to settle after first render
            Thread.Sleep(350);

            WindowsClipboardTestHelper.TrySetUnicodeText(marker).Should().BeTrue(
                "Win32 clipboard write should succeed during E2E test");

            workbench.WaitForClipContaining(marker, TimeSpan.FromSeconds(10)).Should().BeTrue(
                "real OS clipboard updates must be captured by WindowsClipboardMonitor and displayed in Workbench");

            var persisted = await session.ReadEntriesAsync();
            persisted.Should().Contain(e => e.TextContent == marker);
        }
        finally
        {
            if (previousClipboardText is not null)
            {
                WindowsClipboardTestHelper.TrySetUnicodeText(previousClipboardText);
            }
        }
    }
}
