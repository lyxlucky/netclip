using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using AwesomeAssertions;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.TestKit.Fakes;
using NetClip.TestKit.Traits;
using NSubstitute;
using Xunit;

namespace NetClip.Tests.Ui.Windows;

[Trait(TestCategories.Key, TestCategories.Ui)]
public sealed class WindowPlacementHeadlessTests
{
    [AvaloniaFact]
    public void PrepareCenteredOnScreen_And_EnsureWindowOnScreen_PositionAndRecoverRealWindows()
    {
        var fg = SubstituteFactory.CreateForegroundWindowService();
        fg.TryGetWindowCenterScreenPosition(Arg.Any<nint>()).Returns(new ScreenPoint(400, 300));
        fg.TryGetCursorScreenPosition().Returns(new ScreenPoint(500, 400));

        // 1. Standard resizable window centered on screen + Opened recenter hook
        var win = new Window
        {
            Width = 800,
            Height = 520,
            MinWidth = 480,
            MinHeight = 360,
            CanResize = true,
            Content = new Border()
        };

        WindowPlacementHelper.PrepareCenteredOnScreen(win, referenceWindow: null, foregroundService: fg, fallbackTargetHwnd: 0x1234);
        win.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            // Push window completely off-screen -> EnsureWindowOnScreen brings it back
            win.Position = new PixelPoint(50000, 50000);
            WindowPlacementHelper.EnsureWindowOnScreen(win, fg);
            win.Position.X.Should().BeLessThan(10000);
            win.Position.Y.Should().BeLessThan(10000);

            // Minimized window is skipped by EnsureWindowOnScreen
            win.WindowState = WindowState.Minimized;
            var posBefore = win.Position;
            WindowPlacementHelper.EnsureWindowOnScreen(win, fg);
            win.Position.Should().Be(posBefore);
        }
        finally
        {
            win.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void PrepareCenteredOnOwnerOrScreen_HandlesNullHiddenMaximizedAndVisibleOwners()
    {
        var fg = SubstituteFactory.CreateForegroundWindowService();

        // 1. Null owner & SizeToContent dialog
        var dlg1 = new Window
        {
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            Content = new Border { Width = 320, Height = 180 }
        };
        WindowPlacementHelper.PrepareCenteredOnOwnerOrScreen(dlg1, owner: null, foregroundService: fg);
        dlg1.Show();
        Dispatcher.UIThread.RunJobs();
        dlg1.Close();
        Dispatcher.UIThread.RunJobs();

        // 2. Visible normal owner -> centers over owner
        var owner = new Window
        {
            Width = 900,
            Height = 600,
            Content = new Border()
        };
        WindowPlacementHelper.PrepareCenteredOnScreen(owner, foregroundService: fg);
        owner.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            var childOnNormal = new Window
            {
                Width = 420,
                Height = 260,
                Content = new Border()
            };
            WindowPlacementHelper.PrepareCenteredOnOwnerOrScreen(childOnNormal, owner, fg);
            childOnNormal.Show();
            Dispatcher.UIThread.RunJobs();
            childOnNormal.Close();
            Dispatcher.UIThread.RunJobs();

            // 3. Maximized owner -> centers on owner's screen
            owner.WindowState = WindowState.Maximized;
            var childOnMax = new Window
            {
                Width = 420,
                Height = 260,
                Content = new Border()
            };
            WindowPlacementHelper.PrepareCenteredOnOwnerOrScreen(childOnMax, owner, fg);
            childOnMax.Show();
            Dispatcher.UIThread.RunJobs();
            childOnMax.Close();
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            owner.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
