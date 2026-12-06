using Avalonia;
using AwesomeAssertions;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Coverage;

[Trait(TestCategories.Key, TestCategories.Unit)]
public sealed class WindowPlacementAdvancedTests
{
    private static readonly PixelRect PrimaryArea = new(0, 0, 1920, 1040);

    [Fact]
    public void ComputeWindowPosition_HandlesAllModes_Fallbacks_AndBottomEdgeFlip()
    {
        // 1. AtCaret near top -> placed directly below caret
        var below = WindowPlacementHelper.ComputeWindowPosition(
            WindowPositionMode.AtCaret, PrimaryArea, 600, 400,
            caretPoint: new ScreenPoint(200, 150),
            cursorPoint: new ScreenPoint(500, 500),
            savedPosition: null);
        below.X.Should().Be(200);
        below.Y.Should().Be(150 + WindowPlacementHelper.CaretVerticalOffsetPx);

        // 2. AtCaret near bottom edge -> flips ABOVE caret
        var flipped = WindowPlacementHelper.ComputeWindowPosition(
            WindowPositionMode.AtCaret, PrimaryArea, 600, 400,
            caretPoint: new ScreenPoint(200, 900),
            cursorPoint: null,
            savedPosition: null);
        flipped.Y.Should().Be(900 - 400 - WindowPlacementHelper.CaretVerticalOffsetPx);

        // 3. AtCaret without caret falls back to cursor, and without both falls back to centered
        var fallbackCursor = WindowPlacementHelper.ComputeWindowPosition(
            WindowPositionMode.AtCaret, PrimaryArea, 600, 400,
            caretPoint: null,
            cursorPoint: new ScreenPoint(300, 200),
            savedPosition: null);
        fallbackCursor.Should().Be(new PixelPoint(308, 212));

        var fallbackCenter = WindowPlacementHelper.ComputeWindowPosition(
            WindowPositionMode.AtCaret, PrimaryArea, 600, 400,
            caretPoint: null, cursorPoint: null, savedPosition: null);
        fallbackCenter.Should().Be(WindowPlacementHelper.ComputeCentered(PrimaryArea, 600, 400));

        // 4. AtCursor with and without cursor point
        var atCursor = WindowPlacementHelper.ComputeWindowPosition(
            WindowPositionMode.AtCursor, PrimaryArea, 600, 400,
            caretPoint: null, cursorPoint: new ScreenPoint(100, 100), savedPosition: null);
        atCursor.Should().Be(new PixelPoint(108, 112));

        var atCursorFallback = WindowPlacementHelper.ComputeWindowPosition(
            WindowPositionMode.AtCursor, PrimaryArea, 600, 400,
            caretPoint: null, cursorPoint: null, savedPosition: null);
        atCursorFallback.Should().Be(WindowPlacementHelper.ComputeCentered(PrimaryArea, 600, 400));

        // 5. RememberLast with valid saved position (clamped) and null fallback
        var remembered = WindowPlacementHelper.ComputeWindowPosition(
            WindowPositionMode.RememberLast, PrimaryArea, 600, 400,
            caretPoint: null, cursorPoint: null, savedPosition: new PixelPoint(1800, 900));
        remembered.X.Should().Be(PrimaryArea.Right - 600 - WindowPlacementHelper.ScreenEdgeMarginPx);
        remembered.Y.Should().Be(PrimaryArea.Bottom - 400 - WindowPlacementHelper.ScreenEdgeMarginPx);

        var rememberFallback = WindowPlacementHelper.ComputeWindowPosition(
            WindowPositionMode.RememberLast, PrimaryArea, 600, 400,
            caretPoint: null, cursorPoint: null, savedPosition: null);
        rememberFallback.Should().Be(WindowPlacementHelper.ComputeCentered(PrimaryArea, 600, 400));
    }

    [Fact]
    public void VisibilityAndRecoveryChecks_HandleEdgeAndMultiMonitorDisconnectCases()
    {
        // Empty working areas & degenerate rects return false
        WindowPlacementHelper.IsWindowVisibleInAnyWorkingArea(new PixelRect(100, 100, 800, 600), []).Should().BeFalse();
        WindowPlacementHelper.IsWindowVisibleInAnyWorkingArea(new PixelRect(100, 100, 0, 600), [PrimaryArea]).Should().BeFalse();
        WindowPlacementHelper.IsWindowControlsCornerReachable(new PixelRect(100, 100, 800, 600), []).Should().BeFalse();
        WindowPlacementHelper.IsWindowControlsCornerReachable(new PixelRect(100, 100, 800, 0), [PrimaryArea]).Should().BeFalse();

        // Degenerate zero-area monitor is skipped safely
        var zeroScreen = new PixelRect(0, 0, 0, 0);
        WindowPlacementHelper.IsWindowVisibleInAnyWorkingArea(new PixelRect(100, 100, 800, 600), [zeroScreen, PrimaryArea]).Should().BeTrue();
        WindowPlacementHelper.IsWindowControlsCornerReachable(new PixelRect(100, 100, 800, 600), [zeroScreen, PrimaryArea]).Should().BeTrue();

        // On-screen normal window requires NO recovery (returns null)
        var noRecovery = WindowPlacementHelper.ComputeRecoveryPlacementIfNeeded(
            currentRectPx: new PixelRect(200, 120, 900, 600),
            currentScreenWorkingArea: PrimaryArea,
            currentScreenScaling: 1.0,
            fallbackTargetWorkingArea: PrimaryArea,
            fallbackTargetScaling: 1.0,
            allWorkingAreas: [PrimaryArea],
            desiredWidthDip: 900,
            desiredHeightDip: 600,
            minWidthDip: 640,
            minHeightDip: 420);
        noRecovery.Should().BeNull();

        // Window pushed off-screen right (close button unreachable) triggers recovery back inside work area
        var rightClippedRecovery = WindowPlacementHelper.ComputeRecoveryPlacementIfNeeded(
            currentRectPx: new PixelRect(1500, 100, 900, 600),
            currentScreenWorkingArea: PrimaryArea,
            currentScreenScaling: 1.0,
            fallbackTargetWorkingArea: PrimaryArea,
            fallbackTargetScaling: 1.0,
            allWorkingAreas: [PrimaryArea],
            desiredWidthDip: 900,
            desiredHeightDip: 600,
            minWidthDip: 640,
            minHeightDip: 420);
        rightClippedRecovery.Should().NotBeNull();
        (rightClippedRecovery!.Value.Position.X + 900).Should().BeLessThanOrEqualTo(PrimaryArea.Right);

        // Completely disconnected secondary monitor (x=3000) re-centers on fallback monitor
        var disconnectedRecovery = WindowPlacementHelper.ComputeRecoveryPlacementIfNeeded(
            currentRectPx: new PixelRect(3000, 200, 900, 600),
            currentScreenWorkingArea: PrimaryArea,
            currentScreenScaling: 1.0,
            fallbackTargetWorkingArea: PrimaryArea,
            fallbackTargetScaling: 1.0,
            allWorkingAreas: [PrimaryArea],
            desiredWidthDip: 900,
            desiredHeightDip: 600,
            minWidthDip: 640,
            minHeightDip: 420);
        disconnectedRecovery.Should().NotBeNull();
        disconnectedRecovery!.Value.Position.X.Should().BeInRange(0, PrimaryArea.Right - 900);
    }

    [Fact]
    public void ComputeCenteredOnOwnerPlacement_ClampsChildDialogInsideOwnerMonitor()
    {
        var ownerNearEdge = new PixelRect(1600, 800, 400, 300);
        var placement = WindowPlacementHelper.ComputeCenteredOnOwnerPlacement(
            ownerRectPx: ownerNearEdge,
            workingArea: PrimaryArea,
            desiredWidthDip: 700,
            desiredHeightDip: 500,
            minWidthDip: 480,
            minHeightDip: 360,
            scaling: 1.0);

        placement.Position.X.Should().BeLessThanOrEqualTo(PrimaryArea.Right - 700);
        placement.Position.Y.Should().BeLessThanOrEqualTo(PrimaryArea.Bottom - 500);
        placement.Position.X.Should().BeGreaterThanOrEqualTo(0);
        placement.Position.Y.Should().BeGreaterThanOrEqualTo(0);
    }
}
