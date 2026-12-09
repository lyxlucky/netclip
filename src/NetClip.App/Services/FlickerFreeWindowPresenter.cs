using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using NetClip.Core.Abstractions;

namespace NetClip.App.Services;

/// <summary>
/// Eliminates the Windows 11 DWM empty-border/shadow flash on borderless Mica/Acrylic windows
/// (such as SettingsWindow, AboutDialog, ClipEditorDialog, MainWindow) by cloaking the Win32 HWND
/// via DWMWA_CLOAK prior to Show()/ShowDialog() and uncloaking atomically only after Avalonia has
/// completed its initial layout + UI render pass, the async Skia/GPU composition thread has rendered
/// and committed the batch, and DWM has flushed the surface.
/// </summary>
public static class FlickerFreeWindowPresenter
{
    public const int DefaultDataPrewarmTimeoutMs = 350;
    public const int DefaultUiFrameTimeoutMs = 1500;
    public const int DefaultCompositionCommitTimeoutMs = 1500;
    public const int DefaultDwmFlushTimeoutMs = 100;

    private sealed class RevealState
    {
        public volatile bool IsPending;
    }

    private static readonly ConditionalWeakTable<Window, RevealState> RevealStates = new();

    /// <summary>
    /// Returns true while the window is temporarily cloaked awaiting its first rendered composition frame.
    /// </summary>
    public static bool IsCloakRevealPending(Window? window)
        => window is not null && RevealStates.TryGetValue(window, out var state) && state.IsPending;

    /// <summary>
    /// Shows a non-modal window cloaked via DWMWA_CLOAK until its first frame is rasterized and committed,
    /// then atomically uncloaks and activates it.
    /// </summary>
    public static void Show(
        Window window,
        IForegroundWindowService? foregroundService,
        Action? afterShowWhileCloaked = null,
        Func<CancellationToken, Task>? waitBeforeRenderAsync = null,
        Action? onRevealed = null)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (window.IsVisible)
        {
            if (window.WindowState == WindowState.Minimized)
            {
                window.WindowState = WindowState.Normal;
            }

            if (!IsCloakRevealPending(window))
            {
                window.Activate();
                var visibleHandle = window.TryGetPlatformHandle()?.Handle ?? nint.Zero;
                if (visibleHandle != nint.Zero)
                {
                    foregroundService?.BringWindowToFront(visibleHandle);
                }

                onRevealed?.Invoke();
            }

            return;
        }

        if (foregroundService is null)
        {
            window.Show();
            afterShowWhileCloaked?.Invoke();
            window.Activate();
            onRevealed?.Invoke();
            return;
        }

        var session = ArmCloakedReveal(
            window,
            foregroundService,
            startRevealOnOpened: false,
            waitBeforeRenderAsync: waitBeforeRenderAsync,
            onRevealed: onRevealed);
        try
        {
            window.Show();
            afterShowWhileCloaked?.Invoke();
            session.EnsureRevealStarted();
        }
        catch
        {
            session.AbortAndUncloak();
            throw;
        }
    }

    /// <summary>
    /// Shows a modal dialog cloaked via DWMWA_CLOAK until its first frame is rasterized and committed.
    /// </summary>
    public static async Task<TResult?> ShowDialogAsync<TResult>(
        Window dialog,
        Window owner,
        IForegroundWindowService? foregroundService)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        ArgumentNullException.ThrowIfNull(owner);

        if (foregroundService is null)
        {
            return await dialog.ShowDialog<TResult?>(owner);
        }

        var session = ArmCloakedReveal(dialog, foregroundService);
        try
        {
            return await dialog.ShowDialog<TResult?>(owner);
        }
        catch
        {
            session.AbortAndUncloak();
            throw;
        }
    }

    /// <summary>
    /// Shows a modal dialog without a return value cloaked until its first frame is committed.
    /// </summary>
    public static async Task ShowDialogAsync(
        Window dialog,
        Window owner,
        IForegroundWindowService? foregroundService)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        ArgumentNullException.ThrowIfNull(owner);

        if (foregroundService is null)
        {
            await dialog.ShowDialog(owner);
            return;
        }

        var session = ArmCloakedReveal(dialog, foregroundService);
        try
        {
            await dialog.ShowDialog(owner);
        }
        catch
        {
            session.AbortAndUncloak();
            throw;
        }
    }

    private static CloakedRevealSession ArmCloakedReveal(
        Window window,
        IForegroundWindowService foregroundService,
        bool startRevealOnOpened = true,
        Func<CancellationToken, Task>? waitBeforeRenderAsync = null,
        Action? onRevealed = null)
    {
        var state = RevealStates.GetOrCreateValue(window);
        state.IsPending = true;

        var session = new CloakedRevealSession(
            window,
            foregroundService,
            state,
            startRevealOnOpened,
            waitBeforeRenderAsync,
            onRevealed);
        session.CloakPreShow();
        return session;
    }

    /// <summary>
    /// Deterministic, unit-testable core sequence guaranteeing:
    /// 1) Wait for UI layout &amp; render pass (bounded timeout)
    /// 2) Wait for GPU/composition batch commit (bounded timeout)
    /// 3) Flush DWM surface (bounded timeout)
    /// 4) Always uncloak in finally (even on timeout, error, or cancellation)
    /// 5) Activate &amp; bring to front only after uncloaking and only if still visible and not cancelled.
    /// </summary>
    internal static async Task RunCloakedRevealCoreAsync(
        Func<CancellationToken, Task> waitForUiRenderPassAsync,
        Func<CancellationToken, Task> waitForCompositionRenderedAsync,
        Func<CancellationToken, Task> flushDwmAsync,
        Action uncloak,
        Func<bool> isStillVisible,
        Action activateAndBringToFront,
        int uiFrameTimeoutMs = DefaultUiFrameTimeoutMs,
        int compositionTimeoutMs = DefaultCompositionCommitTimeoutMs,
        int dwmFlushTimeoutMs = DefaultDwmFlushTimeoutMs,
        CancellationToken cancelReveal = default)
    {
        try
        {
            if (!cancelReveal.IsCancellationRequested)
            {
                await WaitWithBoundedTimeoutAsync(waitForUiRenderPassAsync, uiFrameTimeoutMs, cancelReveal);
            }

            if (!cancelReveal.IsCancellationRequested)
            {
                await WaitWithBoundedTimeoutAsync(waitForCompositionRenderedAsync, compositionTimeoutMs, cancelReveal);
            }

            if (!cancelReveal.IsCancellationRequested)
            {
                await WaitWithBoundedTimeoutAsync(flushDwmAsync, dwmFlushTimeoutMs, cancelReveal);
            }
        }
        catch (OperationCanceledException)
        {
            // Window closed before reveal completed; finally block still guarantees uncloak cleanup.
        }
        catch
        {
            // Never allow render-sync diagnostics to leave a window cloaked.
        }
        finally
        {
            uncloak();

            if (!cancelReveal.IsCancellationRequested && isStillVisible())
            {
                activateAndBringToFront();
            }
        }
    }

    private static async Task WaitWithBoundedTimeoutAsync(
        Func<CancellationToken, Task> step,
        int timeoutMs,
        CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(Math.Max(1, timeoutMs));
        try
        {
            var task = step(timeoutCts.Token);
            if (!task.IsCompleted)
            {
                var delayTask = Task.Delay(Timeout.Infinite, timeoutCts.Token);
                var finished = await Task.WhenAny(task, delayTask);
                if (finished == task)
                {
                    await task;
                }
            }
            else
            {
                await task;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Step hit its bounded failsafe timeout -> proceed immediately to uncloak.
        }
    }

    private sealed class CloakedRevealSession
    {
        private readonly Window _window;
        private readonly IForegroundWindowService _foregroundService;
        private readonly RevealState _state;
        private readonly bool _startRevealOnOpened;
        private readonly Func<CancellationToken, Task>? _waitBeforeRenderAsync;
        private readonly Action? _onRevealed;
        private readonly CancellationTokenSource _closedCts = new();
        private nint _cloakedHandle;
        private int _revealStarted; // 0 = idle, 1 = running, -1 = aborted before start
        private int _uncloaked;

        public CloakedRevealSession(
            Window window,
            IForegroundWindowService foregroundService,
            RevealState state,
            bool startRevealOnOpened,
            Func<CancellationToken, Task>? waitBeforeRenderAsync,
            Action? onRevealed)
        {
            _window = window;
            _foregroundService = foregroundService;
            _state = state;
            _startRevealOnOpened = startRevealOnOpened;
            _waitBeforeRenderAsync = waitBeforeRenderAsync;
            _onRevealed = onRevealed;
            _window.Opened += OnWindowOpened;
            _window.Closed += OnWindowClosed;
        }

        public void CloakPreShow()
        {
            var preHandle = _window.TryGetPlatformHandle()?.Handle ?? nint.Zero;
            if (preHandle != nint.Zero)
            {
                _foregroundService.SetWindowCloaked(preHandle, true);
                _cloakedHandle = preHandle;
            }
        }

        public void EnsureRevealStarted()
        {
            if (Interlocked.CompareExchange(ref _revealStarted, 1, 0) == 0)
            {
                _ = ExecuteRevealAsync();
            }
        }

        public void AbortAndUncloak()
        {
            _window.Opened -= OnWindowOpened;
            _window.Closed -= OnWindowClosed;

            var abortedBeforeStart = Interlocked.CompareExchange(ref _revealStarted, -1, 0) == 0;
            try
            {
                _closedCts.Cancel();
            }
            catch
            {
            }

            UncloakOnce();
            if (abortedBeforeStart)
            {
                _closedCts.Dispose();
            }
        }

        private void OnWindowOpened(object? sender, EventArgs e)
        {
            _window.Opened -= OnWindowOpened;

            if (_cloakedHandle == nint.Zero && Volatile.Read(ref _uncloaked) == 0)
            {
                var openedHandle = _window.TryGetPlatformHandle()?.Handle ?? nint.Zero;
                if (openedHandle != nint.Zero)
                {
                    _foregroundService.SetWindowCloaked(openedHandle, true);
                    _cloakedHandle = openedHandle;
                }
            }

            if (_startRevealOnOpened)
            {
                EnsureRevealStarted();
            }
        }

        private void OnWindowClosed(object? sender, EventArgs e)
        {
            _window.Opened -= OnWindowOpened;
            _window.Closed -= OnWindowClosed;
            try
            {
                _closedCts.Cancel();
            }
            catch
            {
            }

            UncloakOnce();
        }

        private async Task ExecuteRevealAsync()
        {
            try
            {
                await RunCloakedRevealCoreAsync(
                    waitForUiRenderPassAsync: WaitForInitialUiRenderPassAsync,
                    waitForCompositionRenderedAsync: WaitForCompositionBatchRenderedAsync,
                    flushDwmAsync: FlushDwmOffUiThreadAsync,
                    uncloak: UncloakOnce,
                    isStillVisible: () => _window.IsVisible,
                    activateAndBringToFront: ActivateWindow,
                    cancelReveal: _closedCts.Token);
            }
            finally
            {
                _window.Opened -= OnWindowOpened;
                _window.Closed -= OnWindowClosed;
                _state.IsPending = false;
                _closedCts.Dispose();
            }
        }

        private async Task WaitForInitialUiRenderPassAsync(CancellationToken ct)
        {
            if (_waitBeforeRenderAsync is not null)
            {
                await WaitWithBoundedTimeoutAsync(_waitBeforeRenderAsync, DefaultDataPrewarmTimeoutMs, ct);
            }

            // DispatcherPriority.Loaded runs strictly after Avalonia's initial DataBind, Layout, Render, and UiThreadRender passes
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Loaded, ct);

            // In headless tests or non-HWND hosts there is no native DWM cloak to synchronize against GPU/compositor ticks
            if (_cloakedHandle == nint.Zero)
            {
                return;
            }

            // Guarantee the root visual (including any data populated above) is queued for the next compositor animation tick
            _window.InvalidateVisual();

            // Wait for the next compositor animation tick so newly realized templates/fonts are rendered into the composition batch
            var animFrameTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var reg = ct.Register(() => animFrameTcs.TrySetCanceled(ct));
            _window.RequestAnimationFrame(_ => animFrameTcs.TrySetResult());
            await animFrameTcs.Task;
        }

        private Task WaitForCompositionBatchRenderedAsync(CancellationToken ct)
        {
            if (_cloakedHandle == nint.Zero)
            {
                return Task.CompletedTask;
            }

            var compositor = ElementComposition.GetElementVisual(_window)?.Compositor;
            if (compositor is null)
            {
                return Task.CompletedTask;
            }

            var batch = compositor.RequestCompositionBatchCommitAsync();
            return batch.Rendered;
        }

        private Task FlushDwmOffUiThreadAsync(CancellationToken ct)
            => _cloakedHandle == nint.Zero
                ? Task.CompletedTask
                : Task.Run(() => _foregroundService.FlushDesktopComposition(), ct);

        private void UncloakOnce()
        {
            if (Interlocked.Exchange(ref _uncloaked, 1) != 0)
            {
                return;
            }

            _state.IsPending = false;
            var handle = _cloakedHandle != nint.Zero
                ? _cloakedHandle
                : (_window.TryGetPlatformHandle()?.Handle ?? nint.Zero);
            if (handle != nint.Zero)
            {
                _foregroundService.SetWindowCloaked(handle, false);
            }
        }

        private void ActivateWindow()
        {
            _window.Activate();
            var handle = _cloakedHandle != nint.Zero
                ? _cloakedHandle
                : (_window.TryGetPlatformHandle()?.Handle ?? nint.Zero);
            if (handle != nint.Zero)
            {
                _foregroundService.BringWindowToFront(handle);
            }

            _onRevealed?.Invoke();
        }
    }
}
