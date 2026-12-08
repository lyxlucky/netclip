using System.Xml.Linq;
using Avalonia;
using NetClip.App.Services;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Unit)]
public sealed class WindowPlacementHelperTests
{
    [Fact]
    public void ComputeCenteredPlacement_CentersMainAndSettingsWindowsDeadCenter_At125PercentDpi()
    {
        var workArea = new PixelRect(0, 0, 2560, 1380);

        var main = WindowPlacementHelper.ComputeCenteredPlacement(
            workArea,
            desiredWidthDip: 1240,
            desiredHeightDip: 800,
            minWidthDip: 920,
            minHeightDip: 600,
            scaling: 1.25);

        Assert.Equal(1240, main.WidthDip);
        Assert.Equal(800, main.HeightDip);
        Assert.Equal(new PixelPoint(505, 190), main.Position);

        var settings = WindowPlacementHelper.ComputeCenteredPlacement(
            workArea,
            desiredWidthDip: 1060,
            desiredHeightDip: 740,
            minWidthDip: 880,
            minHeightDip: 580,
            scaling: 1.25);

        Assert.Equal(1060, settings.WidthDip);
        Assert.Equal(740, settings.HeightDip);
        Assert.Equal(new PixelPoint(617, 227), settings.Position);
    }

    [Fact]
    public void ComputeCenteredPlacement_ShrinksToFitHighDpiCompactScreen_WithoutClippingTitleBar()
    {
        // 1920x1080 @ 150% DPI -> WorkingArea 1920x1020 px (1280x680 DIPs)
        var workArea = new PixelRect(0, 0, 1920, 1020);

        var main = WindowPlacementHelper.ComputeCenteredPlacement(
            workArea,
            desiredWidthDip: 1240,
            desiredHeightDip: 800,
            minWidthDip: 920,
            minHeightDip: 600,
            scaling: 1.5);

        Assert.Equal(1240, main.WidthDip);
        Assert.Equal(656, main.HeightDip);
        Assert.Equal(30, main.Position.X);
        Assert.Equal(18, main.Position.Y);
        Assert.True(main.Position.Y >= workArea.Y);
        Assert.True(main.Position.Y + (int)Math.Round(main.HeightDip * 1.5) <= workArea.Bottom);

        var settings = WindowPlacementHelper.ComputeCenteredPlacement(
            workArea,
            desiredWidthDip: 1060,
            desiredHeightDip: 740,
            minWidthDip: 880,
            minHeightDip: 580,
            scaling: 1.5);

        Assert.Equal(1060, settings.WidthDip);
        Assert.Equal(656, settings.HeightDip);
        Assert.Equal(165, settings.Position.X);
        Assert.Equal(18, settings.Position.Y);
    }

    [Fact]
    public void ComputeCenteredPlacement_ExtremeSmallScreen_NeverProducesNegativeTopCoordinate()
    {
        // WorkingArea smaller than MinHeight (560 < 580)
        var tinyWorkArea = new PixelRect(0, 40, 1024, 560);

        var settings = WindowPlacementHelper.ComputeCenteredPlacement(
            tinyWorkArea,
            desiredWidthDip: 1060,
            desiredHeightDip: 740,
            minWidthDip: 880,
            minHeightDip: 580,
            scaling: 1.0);

        Assert.Equal(1000, settings.WidthDip);
        Assert.Equal(580, settings.HeightDip);
        Assert.Equal(12, settings.Position.X);
        Assert.Equal(tinyWorkArea.Y, settings.Position.Y);
    }

    [Fact]
    public void ComputeCenteredPlacement_MultiMonitorNegativeAndOffsetCoordinates_CentersOnTargetMonitor()
    {
        // Left secondary monitor with negative X origin
        var leftMonitor = new PixelRect(-1920, 0, 1920, 1040);
        var leftSettings = WindowPlacementHelper.ComputeCenteredPlacement(
            leftMonitor, 1060, 740, 880, 580, scaling: 1.0);
        Assert.Equal(new PixelPoint(-1920 + (1920 - 1060) / 2, (1040 - 740) / 2), leftSettings.Position);

        // Right 4K secondary monitor at 200% scaling with top taskbar inset
        var right4k = new PixelRect(2560, 60, 3840, 2100);
        var rightMain = WindowPlacementHelper.ComputeCenteredPlacement(
            right4k, 1240, 800, 920, 600, scaling: 2.0);
        Assert.Equal(new PixelPoint(2560 + (3840 - 2480) / 2, 60 + (2100 - 1600) / 2), rightMain.Position);
    }

    [Fact]
    public void ComputeCenteredOnOwnerPlacement_CentersOnOwnerAndClampsInsideWorkingArea()
    {
        var workArea = new PixelRect(0, 0, 2560, 1380);
        var centeredOwner = new PixelRect(505, 190, 1550, 1000);

        var normalDialog = WindowPlacementHelper.ComputeCenteredOnOwnerPlacement(
            centeredOwner,
            workArea,
            desiredWidthDip: 660,
            desiredHeightDip: 560,
            minWidthDip: 540,
            minHeightDip: 460,
            scaling: 1.25);

        // Dialog physical size = 825x700 -> centered on (505,190,1550,1000) => (867, 340)
        Assert.Equal(new PixelPoint(867, 340), normalDialog.Position);

        // Owner dragged partially off top-left corner -> dialog must clamp inside WorkingArea with margin
        var edgeOwner = new PixelRect(-400, -100, 1550, 1000);
        var clampedDialog = WindowPlacementHelper.ComputeCenteredOnOwnerPlacement(
            edgeOwner,
            workArea,
            desiredWidthDip: 660,
            desiredHeightDip: 560,
            minWidthDip: 540,
            minHeightDip: 460,
            scaling: 1.25);

        Assert.Equal(15, clampedDialog.Position.X);
        Assert.Equal(50, clampedDialog.Position.Y);
    }

    [Fact]
    public void IsWindowVisibleInAnyWorkingArea_DetectsOnScreenOffScreenAndClippedHeaders()
    {
        var screens = new[] { new PixelRect(0, 0, 2560, 1380) };

        Assert.True(WindowPlacementHelper.IsWindowVisibleInAnyWorkingArea(
            new PixelRect(505, 190, 1550, 1000), screens));

        // Disconnected right monitor
        Assert.False(WindowPlacementHelper.IsWindowVisibleInAnyWorkingArea(
            new PixelRect(2900, 200, 1200, 800), screens));

        // Titlebar clipped above top of screen
        Assert.False(WindowPlacementHelper.IsWindowVisibleInAnyWorkingArea(
            new PixelRect(500, -40, 1200, 800), screens));

        // Win32 minimized off-screen coordinates
        Assert.False(WindowPlacementHelper.IsWindowVisibleInAnyWorkingArea(
            new PixelRect(-32000, -32000, 1200, 800), screens));
    }

    [Theory]
    [InlineData(1366, 728, 1.0)]   // 1366x768 @ 100%
    [InlineData(1920, 1032, 1.0)]  // 1080p @ 100%
    [InlineData(1920, 1020, 1.25)] // 1080p @ 125%
    [InlineData(1920, 1020, 1.5)]  // 1080p @ 150%
    [InlineData(2560, 1380, 1.25)] // 1440p @ 125%
    [InlineData(2560, 1504, 2.0)]  // 2560x1600 @ 200%
    [InlineData(3440, 1392, 1.0)]  // Ultrawide 3440x1440 @ 100%
    [InlineData(3840, 2088, 1.5)]  // 4K @ 150%
    [InlineData(3840, 2064, 2.0)]  // 4K @ 200%
    [InlineData(1080, 1872, 1.0)]  // Portrait 1080x1920 @ 100%
    public void ComputeCenteredPlacement_AcrossDiverseResolutionsAndDpis_AlwaysCentersInsideWorkingArea(
        int workW,
        int workH,
        double scaling)
    {
        var workArea = new PixelRect(0, 0, workW, workH);

        foreach (var (w, h, minW, minH) in new (double, double, double, double)[]
        {
            (1240, 800, 920, 600), // MainWindow
            (1060, 740, 880, 580)  // SettingsWindow
        })
        {
            var placement = WindowPlacementHelper.ComputeCenteredPlacement(
                workArea, w, h, minW, minH, scaling);
            var pxW = (int)Math.Round(placement.WidthDip * scaling);
            var pxH = (int)Math.Round(placement.HeightDip * scaling);

            Assert.True(placement.Position.X >= workArea.X);
            Assert.True(placement.Position.Y >= workArea.Y);
            Assert.True(placement.Position.X + pxW <= workArea.Right);
            Assert.True(placement.Position.Y + pxH <= workArea.Bottom);

            // Horizontally and vertically centered within 1px rounding tolerance
            var leftMargin = placement.Position.X - workArea.X;
            var rightMargin = workArea.Right - (placement.Position.X + pxW);
            var topMargin = placement.Position.Y - workArea.Y;
            var bottomMargin = workArea.Bottom - (placement.Position.Y + pxH);
            Assert.InRange(Math.Abs(leftMargin - rightMargin), 0, 1);
            Assert.InRange(Math.Abs(topMargin - bottomMargin), 0, 1);
        }
    }

    [Fact]
    public void ComputeRecoveryPlacementIfNeeded_RecoversWhenResolutionShrinksAndRespectsValidMultiMonitorStraddle()
    {
        // 1. Resolution dropped from 2560x1440 to 1366x768 while MainWindow sat at (505, 190) 1240x800
        var smallWork = new PixelRect(0, 0, 1366, 728);
        var shrunkRecovery = WindowPlacementHelper.ComputeRecoveryPlacementIfNeeded(
            currentRectPx: new PixelRect(505, 190, 1240, 800),
            currentScreenWorkingArea: smallWork,
            currentScreenScaling: 1.0,
            fallbackTargetWorkingArea: smallWork,
            fallbackTargetScaling: 1.0,
            allWorkingAreas: [smallWork],
            desiredWidthDip: 1240,
            desiredHeightDip: 800,
            minWidthDip: 920,
            minHeightDip: 600);

        Assert.NotNull(shrunkRecovery);
        Assert.Equal(704, shrunkRecovery!.Value.HeightDip);
        Assert.True(shrunkRecovery.Value.Position.X + (int)shrunkRecovery.Value.WidthDip <= smallWork.Right);
        Assert.True(shrunkRecovery.Value.Position.Y + (int)shrunkRecovery.Value.HeightDip <= smallWork.Bottom);
        Assert.True(WindowPlacementHelper.IsWindowControlsCornerReachable(
            new PixelRect(
                shrunkRecovery.Value.Position.X,
                shrunkRecovery.Value.Position.Y,
                (int)shrunkRecovery.Value.WidthDip,
                (int)shrunkRecovery.Value.HeightDip),
            [smallWork]));

        // 2. User intentionally straddling dual monitors -> should NOT jump/reset
        var mon1 = new PixelRect(0, 0, 1920, 1040);
        var mon2 = new PixelRect(1920, 0, 1920, 1040);
        var straddleRecovery = WindowPlacementHelper.ComputeRecoveryPlacementIfNeeded(
            currentRectPx: new PixelRect(1400, 120, 1240, 800),
            currentScreenWorkingArea: mon1,
            currentScreenScaling: 1.0,
            fallbackTargetWorkingArea: mon1,
            fallbackTargetScaling: 1.0,
            allWorkingAreas: [mon1, mon2],
            desiredWidthDip: 1240,
            desiredHeightDip: 800,
            minWidthDip: 920,
            minHeightDip: 600);

        Assert.Null(straddleRecovery);

        // 3. Monitor 2 disconnected -> window at X=2300 must re-center onto Monitor 1
        var disconnectRecovery = WindowPlacementHelper.ComputeRecoveryPlacementIfNeeded(
            currentRectPx: new PixelRect(2300, 120, 1240, 800),
            currentScreenWorkingArea: mon1,
            currentScreenScaling: 1.0,
            fallbackTargetWorkingArea: mon1,
            fallbackTargetScaling: 1.0,
            allWorkingAreas: [mon1],
            desiredWidthDip: 1240,
            desiredHeightDip: 800,
            minWidthDip: 920,
            minHeightDip: 600);

        Assert.NotNull(disconnectRecovery);
        Assert.Equal(new PixelPoint(340, 120), disconnectRecovery!.Value.Position);
    }

    [Theory]
    [InlineData("MainWindow.axaml", "CenterScreen")]
    [InlineData("SettingsWindow.axaml", "CenterScreen")]
    [InlineData("AboutDialog.axaml", "CenterScreen")]
    [InlineData("OnboardingWindow.axaml", "CenterScreen")]
    [InlineData("ClipEditorDialog.axaml", "CenterOwner")]
    [InlineData("LanPeerPairingDialog.axaml", "CenterOwner")]
    [InlineData("QuickPasteLightboxWindow.axaml", "CenterOwner")]
    [InlineData("QuickPasteWindow.axaml", "Manual")]
    [InlineData("TrayPopoverWindow.axaml", "Manual")]
    public void AllPrimaryAndDialogWindows_DeclareExplicitWindowStartupLocation(string xamlFileName, string expectedLocation)
    {
        var repoRoot = FindRepoRoot();
        var xamlPath = Path.Combine(repoRoot, "src", "NetClip.App", "Views", xamlFileName);
        Assert.True(File.Exists(xamlPath), $"Expected view file at {xamlPath}");

        var doc = XDocument.Load(xamlPath);
        var startupAttr = doc.Root?.Attribute("WindowStartupLocation")?.Value;
        Assert.Equal(expectedLocation, startupAttr);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NetClip.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate NetClip.sln repository root.");
    }
}
