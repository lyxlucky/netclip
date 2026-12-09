using NetClip.App.Services;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Unit)]
public sealed class FlickerFreeWindowPresenterTests
{
    [Fact]
    public async Task RunCloakedRevealCoreAsync_ExecutesStrictlyInOrder_UncloaksAfterCompositionCommitThenActivates()
    {
        var events = new List<string>();
        var compositionGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runTask = FlickerFreeWindowPresenter.RunCloakedRevealCoreAsync(
            waitForUiRenderPassAsync: _ =>
            {
                events.Add("ui_render");
                return Task.CompletedTask;
            },
            waitForCompositionRenderedAsync: async _ =>
            {
                events.Add("composition_wait_start");
                await compositionGate.Task;
                events.Add("composition_rendered");
            },
            flushDwmAsync: _ =>
            {
                events.Add("dwm_flush");
                return Task.CompletedTask;
            },
            uncloak: () => events.Add("uncloak"),
            isStillVisible: () => true,
            activateAndBringToFront: () => events.Add("activate"),
            uiFrameTimeoutMs: 500,
            compositionTimeoutMs: 500,
            dwmFlushTimeoutMs: 500);

        // Give the coroutine time to pause at compositionGate; window MUST remain cloaked until GPU frame commits!
        await Task.Delay(30);
        Assert.DoesNotContain("uncloak", events);
        Assert.DoesNotContain("activate", events);

        compositionGate.SetResult();
        await runTask;

        Assert.Equal(
            ["ui_render", "composition_wait_start", "composition_rendered", "dwm_flush", "uncloak", "activate"],
            events);
    }

    [Fact]
    public async Task RunCloakedRevealCoreAsync_AlwaysUncloaksOnBoundedTimeout_WhenCompositionNeverCompletes()
    {
        var uncloaked = false;
        var activated = false;
        var neverCompletes = new TaskCompletionSource();

        await FlickerFreeWindowPresenter.RunCloakedRevealCoreAsync(
            waitForUiRenderPassAsync: _ => Task.CompletedTask,
            waitForCompositionRenderedAsync: _ => neverCompletes.Task,
            flushDwmAsync: _ => Task.CompletedTask,
            uncloak: () => uncloaked = true,
            isStillVisible: () => true,
            activateAndBringToFront: () => activated = true,
            uiFrameTimeoutMs: 50,
            compositionTimeoutMs: 40,
            dwmFlushTimeoutMs: 40);

        Assert.True(uncloaked);
        Assert.True(activated);
    }

    [Fact]
    public async Task RunCloakedRevealCoreAsync_WindowClosedEarly_StillUncloaksAndSkipsActivation()
    {
        using var cts = new CancellationTokenSource();
        var uncloaked = false;
        var activated = false;
        var gate = new TaskCompletionSource();

        var task = FlickerFreeWindowPresenter.RunCloakedRevealCoreAsync(
            waitForUiRenderPassAsync: _ => Task.CompletedTask,
            waitForCompositionRenderedAsync: ct => gate.Task.WaitAsync(ct),
            flushDwmAsync: _ => Task.CompletedTask,
            uncloak: () => uncloaked = true,
            isStillVisible: () => true,
            activateAndBringToFront: () => activated = true,
            uiFrameTimeoutMs: 500,
            compositionTimeoutMs: 500,
            dwmFlushTimeoutMs: 500,
            cancelReveal: cts.Token);

        await Task.Delay(20);
        cts.Cancel();
        await task;

        Assert.True(uncloaked);
        Assert.False(activated);
    }

    [Fact]
    public async Task RunCloakedRevealCoreAsync_StepThrowsException_StillUncloaksAndActivatesSafely()
    {
        var uncloaked = false;
        var activated = false;

        await FlickerFreeWindowPresenter.RunCloakedRevealCoreAsync(
            waitForUiRenderPassAsync: _ => Task.CompletedTask,
            waitForCompositionRenderedAsync: _ => throw new InvalidOperationException("Simulated GPU device lost"),
            flushDwmAsync: _ => Task.CompletedTask,
            uncloak: () => uncloaked = true,
            isStillVisible: () => true,
            activateAndBringToFront: () => activated = true);

        Assert.True(uncloaked);
        Assert.True(activated);
    }

    [Fact]
    public async Task RunCloakedRevealCoreAsync_HiddenBeforeReveal_UncloaksWithoutActivating()
    {
        var uncloaked = false;
        var activated = false;

        await FlickerFreeWindowPresenter.RunCloakedRevealCoreAsync(
            waitForUiRenderPassAsync: _ => Task.CompletedTask,
            waitForCompositionRenderedAsync: _ => Task.CompletedTask,
            flushDwmAsync: _ => Task.CompletedTask,
            uncloak: () => uncloaked = true,
            isStillVisible: () => false,
            activateAndBringToFront: () => activated = true);

        Assert.True(uncloaked);
        Assert.False(activated);
    }

    [Fact]
    public async Task RunCloakedRevealCoreAsync_WithDefaultTimeouts_WaitsForSlowColdStartUiAndCompositionBeforeUncloaking()
    {
        var events = new List<string>();

        await FlickerFreeWindowPresenter.RunCloakedRevealCoreAsync(
            waitForUiRenderPassAsync: async ct =>
            {
                await Task.Delay(280, ct);
                events.Add("ui_render_done");
            },
            waitForCompositionRenderedAsync: async ct =>
            {
                await Task.Delay(320, ct);
                events.Add("composition_rendered");
            },
            flushDwmAsync: _ =>
            {
                events.Add("dwm_flush");
                return Task.CompletedTask;
            },
            uncloak: () => events.Add("uncloak"),
            isStillVisible: () => true,
            activateAndBringToFront: () => events.Add("activate"));

        Assert.Equal(
            ["ui_render_done", "composition_rendered", "dwm_flush", "uncloak", "activate"],
            events);
    }
}
