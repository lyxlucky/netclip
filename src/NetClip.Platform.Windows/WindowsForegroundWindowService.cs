using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Platform.Windows.Logging;
using NetClip.Platform.Windows.Native;

namespace NetClip.Platform.Windows;

public sealed class WindowsForegroundWindowService : IForegroundWindowService, IDisposable
{
    private static readonly HashSet<string> ExcludedShellWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland",
        "TrayNotifyWnd",
        "Progman",
        "WorkerW",
        "#32768",
        "TaskListThumbnailWnd",
        "MultitaskingViewFrame",
        "XamlExplorerHostIslandWindow",
        "ForegroundStaging"
    };

    private static readonly HashSet<string> ExcludedCoreWindowShellProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "ShellExperienceHost",
        "StartMenuExperienceHost",
        "SearchHost",
        "SearchApp",
        "LockApp",
        "explorer"
    };

    private readonly IForegroundWindowNative _native;
    private readonly int _currentProcessId;
    private readonly bool _isCurrentProcessElevated;
    private readonly IWindowsMessageInvoker? _messageWindow;
    private readonly ILogger<WindowsForegroundWindowService> _logger;
    private Win32Api.WinEventDelegate? _winEventDelegate;
    private nint _foregroundWinEventHook;
    private long _lastValidExternalHwnd;
    private bool _disposed;

    public WindowsForegroundWindowService(
        WindowsMessageWindow? messageWindow = null,
        ILogger<WindowsForegroundWindowService>? logger = null)
        : this(Win32ForegroundWindowNative.Instance, messageWindow, logger)
    {
    }

    internal WindowsForegroundWindowService(
        IForegroundWindowNative native,
        IWindowsMessageInvoker? messageWindow = null,
        ILogger<WindowsForegroundWindowService>? logger = null)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
        _currentProcessId = _native.CurrentProcessId;
        _isCurrentProcessElevated = _native.IsCurrentProcessElevated();
        _messageWindow = messageWindow;
        _logger = logger ?? NullLogger<WindowsForegroundWindowService>.Instance;
        if (_native.IsWindows)
        {
            TryTrackCandidate(_native.GetForegroundWindow());
            InstallForegroundHook();
            _logger.ForegroundServiceInitialized(_isCurrentProcessElevated, _foregroundWinEventHook != 0);
        }
    }

    public static bool IsExcludedShellTarget(string? windowClassName, string? processName)
    {
        if (string.IsNullOrWhiteSpace(windowClassName))
        {
            return false;
        }

        if (ExcludedShellWindowClasses.Contains(windowClassName))
        {
            return true;
        }

        if (string.Equals(windowClassName, "Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(processName))
        {
            var clean = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? processName[..^4]
                : processName;
            return ExcludedCoreWindowShellProcesses.Contains(clean);
        }

        return false;
    }

    private void InstallForegroundHook()
    {
        if (_messageWindow is null)
        {
            return;
        }

        try
        {
            _winEventDelegate = OnForegroundWinEvent;
            _foregroundWinEventHook = _messageWindow.Invoke(_ => _native.SetForegroundWinEventHook(_winEventDelegate));
        }
        catch
        {
            _foregroundWinEventHook = 0;
        }
    }

    private void OnForegroundWinEvent(
        nint hWinEventHook,
        uint eventType,
        nint hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_disposed || eventType != Win32Api.EVENT_SYSTEM_FOREGROUND || hwnd == 0)
        {
            return;
        }

        TryTrackCandidate(hwnd);
    }

    private bool IsValidExternalTargetWindow(nint hwnd)
    {
        if (hwnd == 0 || !_native.IsWindow(hwnd) || !_native.IsWindowVisible(hwnd))
        {
            return false;
        }

        _ = _native.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0 || pid == (uint)_currentProcessId)
        {
            return false;
        }

        var className = _native.GetWindowClassName(hwnd);
        if (string.IsNullOrWhiteSpace(className))
        {
            return true;
        }

        string? procName = null;
        if (string.Equals(className, "Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase))
        {
            procName = _native.TryGetProcessNameByPid(pid);
        }

        return !IsExcludedShellTarget(className, procName);
    }

    private void TryTrackCandidate(nint hwnd)
    {
        if (IsValidExternalTargetWindow(hwnd))
        {
            Volatile.Write(ref _lastValidExternalHwnd, (long)hwnd);
        }
    }

    public nint CaptureForegroundWindow()
    {
        var hwnd = _native.GetForegroundWindow();
        if (!IsValidExternalTargetWindow(hwnd))
        {
            return 0;
        }

        Volatile.Write(ref _lastValidExternalHwnd, (long)hwnd);
        return hwnd;
    }

    public nint GetLastExternalForegroundWindow()
    {
        var current = CaptureForegroundWindow();
        if (current != 0)
        {
            return current;
        }

        var tracked = (nint)Volatile.Read(ref _lastValidExternalHwnd);
        if (tracked == 0)
        {
            return 0;
        }

        if (IsValidExternalTargetWindow(tracked))
        {
            return tracked;
        }

        Volatile.Write(ref _lastValidExternalHwnd, 0);
        return 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var hook = _foregroundWinEventHook;
        _foregroundWinEventHook = 0;
        if (hook != 0 && _messageWindow is not null)
        {
            try
            {
                _messageWindow.Invoke(_ => _native.UnhookWinEvent(hook));
            }
            catch
            {
                // Message window may already be torn down on shutdown
            }
        }

        _winEventDelegate = null;
    }

    public string? GetForegroundProcessName()
    {
        var hwnd = _native.GetForegroundWindow();
        return GetProcessNameForWindow(hwnd);
    }

    public string? GetProcessNameForWindow(nint windowHandle)
    {
        if (windowHandle == 0)
        {
            return null;
        }

        _ = _native.GetWindowThreadProcessId(windowHandle, out var pid);
        if (pid == 0 || pid == (uint)_currentProcessId)
        {
            return null;
        }

        var name = _native.TryGetProcessNameByPid(pid);
        if (string.Equals(name, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
        {
            // UWP / Windows 11 packaged apps host their real process in a child CoreWindow
            var childPid = _native.FindUwpChildProcessId(windowHandle, pid);
            if (childPid != 0)
            {
                var childName = _native.TryGetProcessNameByPid(childPid);
                if (!string.IsNullOrWhiteSpace(childName))
                {
                    return childName;
                }
            }
        }

        return name;
    }

    public ScreenPoint? TryGetCaretScreenPosition(nint targetWindowHandle)
    {
        if (!_native.IsWindows)
        {
            return null;
        }

        var hwnd = targetWindowHandle != 0 ? targetWindowHandle : _native.GetForegroundWindow();
        if (hwnd == 0)
        {
            return null;
        }

        var threadId = _native.GetWindowThreadProcessId(hwnd, out _);
        if (threadId == 0)
        {
            return null;
        }

        // 1. Fast Win32 GetGUIThreadInfo (classic Win32 Edit/RichEdit controls)
        if (_native.GetGuiThreadInfo(threadId, out var guiInfo))
        {
            if (guiInfo.hwndCaret != 0 &&
                !(guiInfo.rcCaret.Left == 0 && guiInfo.rcCaret.Top == 0 &&
                  guiInfo.rcCaret.Right == 0 && guiInfo.rcCaret.Bottom == 0))
            {
                var pt = new Win32Api.POINT
                {
                    X = guiInfo.rcCaret.Left,
                    Y = guiInfo.rcCaret.Bottom
                };

                if (_native.ClientToScreen(guiInfo.hwndCaret, ref pt))
                {
                    return new ScreenPoint(pt.X, pt.Y);
                }
            }

            // 2. MSAA OBJID_CARET fallback (works for Chrome, Edge, VS Code, Electron, Office, Firefox)
            var focusHwnd = guiInfo.hwndFocus != 0 ? guiInfo.hwndFocus : hwnd;
            var msaaCaret = TryGetMsaaCaretPosition(focusHwnd);
            if (msaaCaret.HasValue)
            {
                return msaaCaret;
            }
        }

        return TryGetMsaaCaretPosition(hwnd);
    }

    public ScreenPoint? TryGetWindowCenterScreenPosition(nint targetWindowHandle)
    {
        if (!_native.IsWindows || targetWindowHandle == 0 || !_native.IsWindow(targetWindowHandle))
        {
            return null;
        }

        if (!_native.GetWindowRect(targetWindowHandle, out var rect))
        {
            return null;
        }

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        return new ScreenPoint(rect.Left + width / 2, rect.Top + height / 2);
    }

    private ScreenPoint? TryGetMsaaCaretPosition(nint hwnd)
    {
        if (!_native.IsWindows)
        {
            return null;
        }

        try
        {
            var location = _native.TryGetMsaaCaretLocation(hwnd);
            if (location.HasValue)
            {
                var (left, top, _, height) = location.Value;
                if ((left != 0 || top != 0) && height > 0 && height < 300)
                {
                    return new ScreenPoint(left, top + height);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.MsaaCaretLookupFailed(hwnd, ex.Message);
        }

        return null;
    }

    public ScreenPoint? TryGetCursorScreenPosition()
    {
        if (!_native.IsWindows)
        {
            return null;
        }

        return _native.GetCursorPos(out var pt)
            ? new ScreenPoint(pt.X, pt.Y)
            : null;
    }

    public ScreenRect? TryGetTaskbarScreenBounds()
    {
        if (!_native.IsWindows || !_native.TryGetTaskbarRect(out var rect))
        {
            return null;
        }

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        return new ScreenRect(rect.Left, rect.Top, width, height);
    }

    public async Task SendCopyShortcutAsync(CancellationToken ct = default)
    {
        var inputs = new List<Win32Api.INPUT>(10);
        ReleaseIfPressed(inputs, Win32Api.VK_MENU);
        ReleaseIfPressed(inputs, Win32Api.VK_SHIFT);
        ReleaseIfPressed(inputs, Win32Api.VK_CONTROL);
        ReleaseIfPressed(inputs, Win32Api.VK_LWIN);
        ReleaseIfPressed(inputs, Win32Api.VK_RWIN);

        inputs.Add(CreateKeyInput(Win32Api.VK_CONTROL, keyUp: false));
        inputs.Add(CreateKeyInput(Win32Api.VK_C, keyUp: false));
        inputs.Add(CreateKeyInput(Win32Api.VK_C, keyUp: true));
        inputs.Add(CreateKeyInput(Win32Api.VK_CONTROL, keyUp: true));

        var arr = inputs.ToArray();
        _ = _native.SendInput(arr, out _);
        await _native.DelayAsync(90, ct).ConfigureAwait(false);
    }

    public async Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default)
    {
        _ = await RestoreAndPasteAsync(targetWindowHandle, PasteShortcutStyle.CtrlV, AppSettings.DefaultPasteDelayMs, ct)
            .ConfigureAwait(false);
    }

    public async Task<PasteExecutionResult> RestoreAndPasteAsync(
        nint targetWindowHandle,
        PasteShortcutStyle shortcut,
        int delayMs = AppSettings.DefaultPasteDelayMs,
        CancellationToken ct = default)
    {
        if (targetWindowHandle == 0 || !_native.IsWindow(targetWindowHandle))
        {
            return new PasteExecutionResult(
                Succeeded: false,
                BlockedByElevation: false,
                TargetProcessName: null,
                UsedShortcut: shortcut);
        }

        var targetProcess = GetProcessNameForWindow(targetWindowHandle);
        _ = _native.GetWindowThreadProcessId(targetWindowHandle, out var targetPid);

        if (IsTargetBlockedByUipi(targetWindowHandle))
        {
            TryRestoreForeground(targetWindowHandle, targetPid);
            return new PasteExecutionResult(
                Succeeded: false,
                BlockedByElevation: true,
                TargetProcessName: targetProcess,
                UsedShortcut: shortcut);
        }

        if (_native.IsIconic(targetWindowHandle))
        {
            _native.ShowWindow(targetWindowHandle, Win32Api.SW_RESTORE);
        }

        TryRestoreForeground(targetWindowHandle, targetPid);

        // Wait up to safeDelay (polling in short slices) until the target window actually becomes foreground
        var safeDelay = Math.Clamp(delayMs, 20, 500);
        var deadline = _native.TickCount64 + safeDelay;
        var focusConfirmed = IsWindowForegroundOrSameProcess(targetWindowHandle, targetPid);
        while (!focusConfirmed && _native.TickCount64 < deadline)
        {
            await _native.DelayAsync(15, ct).ConfigureAwait(false);
            focusConfirmed = IsWindowForegroundOrSameProcess(targetWindowHandle, targetPid);
        }

        if (!focusConfirmed)
        {
            // One final attempt before aborting so we never blind-paste into an unrelated window
            TryRestoreForeground(targetWindowHandle, targetPid);
            await _native.DelayAsync(25, ct).ConfigureAwait(false);
            focusConfirmed = IsWindowForegroundOrSameProcess(targetWindowHandle, targetPid);
            if (!focusConfirmed)
            {
                _logger.ForegroundFocusRestoreTimedOut(targetProcess ?? "(unknown)", targetWindowHandle, safeDelay);
                return new PasteExecutionResult(
                    Succeeded: false,
                    BlockedByElevation: false,
                    TargetProcessName: targetProcess,
                    UsedShortcut: shortcut);
            }
        }
        else
        {
            // Give the target window a brief settle window so it is ready to consume Ctrl+V
            await _native.DelayAsync(Math.Min(safeDelay, 35), ct).ConfigureAwait(false);
        }

        var sent = SendPasteShortcut(shortcut);
        return new PasteExecutionResult(
            Succeeded: sent,
            BlockedByElevation: false,
            TargetProcessName: targetProcess,
            UsedShortcut: shortcut);
    }

    public void BringWindowToFront(nint windowHandle)
    {
        if (windowHandle == 0 || !_native.IsWindow(windowHandle))
        {
            return;
        }

        if (_native.IsIconic(windowHandle))
        {
            _native.ShowWindow(windowHandle, Win32Api.SW_RESTORE);
        }

        var wasTopMost = (_native.GetWindowLongPtr(windowHandle, Win32Api.GWL_EXSTYLE) & Win32Api.WS_EX_TOPMOST) != 0;

        _native.SetWindowPos(
            windowHandle,
            Win32Api.HWND_TOPMOST,
            0, 0, 0, 0,
            Win32Api.SWP_NOMOVE | Win32Api.SWP_NOSIZE | Win32Api.SWP_SHOWWINDOW);

        // Immediately restore HWND_NOTOPMOST for normal windows (e.g. MainWindow Workbench)
        // so they do not get permanently stuck Always-On-Top over other applications.
        if (!wasTopMost)
        {
            _native.SetWindowPos(
                windowHandle,
                Win32Api.HWND_NOTOPMOST,
                0, 0, 0, 0,
                Win32Api.SWP_NOMOVE | Win32Api.SWP_NOSIZE | Win32Api.SWP_NOACTIVATE);
        }

        _native.BringWindowToTop(windowHandle);
        _ = _native.GetWindowThreadProcessId(windowHandle, out var pid);
        TryRestoreForeground(windowHandle, pid);
    }

    public void TryEnableRoundedGlassWindow(nint windowHandle)
    {
        if (windowHandle == 0 || !_native.IsWindows11OrGreater)
        {
            return;
        }

        try
        {
            _ = _native.DwmSetWindowAttribute(windowHandle, Win32Api.DWMWA_WINDOW_CORNER_PREFERENCE, Win32Api.DWMWCP_ROUND);
        }
        catch (Exception ex)
        {
            _logger.DwmWindowAttributeFailed(windowHandle, "DWMWA_WINDOW_CORNER_PREFERENCE", ex.Message);
        }
    }

    public void SetWindowCloaked(nint windowHandle, bool cloaked)
    {
        if (windowHandle == 0 || !_native.IsWindows)
        {
            return;
        }

        try
        {
            var cloakValue = cloaked ? 1 : 0;
            _ = _native.DwmSetWindowAttribute(windowHandle, Win32Api.DWMWA_CLOAK, cloakValue);
        }
        catch (Exception ex)
        {
            _logger.DwmWindowAttributeFailed(windowHandle, "DWMWA_CLOAK", ex.Message);
        }
    }

    public void FlushDesktopComposition()
    {
        if (!_native.IsWindows)
        {
            return;
        }

        try
        {
            _ = _native.DwmFlush();
        }
        catch
        {
            // Ignore when DWM composition is unavailable (e.g. headless/RDP transitions)
        }
    }

    public bool IsAnimationsEnabled()
    {
        if (!_native.IsWindows)
        {
            return true;
        }

        try
        {
            return !_native.TryGetClientAreaAnimationsEnabled(out var enabled) || enabled;
        }
        catch
        {
            return true;
        }
    }

    private bool IsTargetBlockedByUipi(nint targetHwnd)
    {
        if (!_native.IsWindows || _isCurrentProcessElevated)
        {
            return false;
        }

        _ = _native.GetWindowThreadProcessId(targetHwnd, out var pid);
        if (pid == 0 || pid == (uint)_currentProcessId)
        {
            return false;
        }

        if (!_native.TryIsProcessElevated(pid, out var isElevated, out var lastError))
        {
            // ERROR_ACCESS_DENIED when querying a higher-integrity / elevated process
            return lastError == Win32Api.ERROR_ACCESS_DENIED;
        }

        return isElevated;
    }

    private bool IsWindowForegroundOrSameProcess(nint targetHwnd, uint targetPid)
    {
        var fg = _native.GetForegroundWindow();
        if (fg == 0)
        {
            return false;
        }

        if (fg == targetHwnd)
        {
            return true;
        }

        if (targetPid != 0)
        {
            _ = _native.GetWindowThreadProcessId(fg, out var fgPid);
            return fgPid == targetPid;
        }

        return false;
    }

    private void TryRestoreForeground(nint targetHwnd, uint targetPid)
    {
        if (targetPid != 0)
        {
            _native.AllowSetForegroundWindow(targetPid);
        }

        if (_native.SetForegroundWindow(targetHwnd))
        {
            return;
        }

        var currentThread = _native.CurrentThreadId;
        var foregroundHwnd = _native.GetForegroundWindow();
        var foregroundThread = foregroundHwnd != 0
            ? _native.GetWindowThreadProcessId(foregroundHwnd, out _)
            : 0;
        var targetThread = _native.GetWindowThreadProcessId(targetHwnd, out _);

        var attachedToFg = false;
        var attachedToTarget = false;
        try
        {
            if (foregroundThread != 0 && foregroundThread != currentThread)
            {
                attachedToFg = _native.AttachThreadInput(currentThread, foregroundThread, true);
            }

            if (targetThread != 0 && targetThread != currentThread && targetThread != foregroundThread)
            {
                attachedToTarget = _native.AttachThreadInput(currentThread, targetThread, true);
            }

            _native.SetForegroundWindow(targetHwnd);
        }
        finally
        {
            if (attachedToTarget)
            {
                _native.AttachThreadInput(currentThread, targetThread, false);
            }

            if (attachedToFg)
            {
                _native.AttachThreadInput(currentThread, foregroundThread, false);
            }
        }
    }

    private bool SendPasteShortcut(PasteShortcutStyle shortcut)
    {
        var inputs = new List<Win32Api.INPUT>(18);

        // If Win or Alt is currently held down, inject an unassigned mask key before releasing
        // so Windows Start Menu or the target app's menu bar is not accidentally activated.
        var winOrAltDown =
            IsKeyDown(Win32Api.VK_LWIN) || IsKeyDown(Win32Api.VK_RWIN) ||
            IsKeyDown(Win32Api.VK_LMENU) || IsKeyDown(Win32Api.VK_RMENU);
        if (winOrAltDown)
        {
            inputs.Add(CreateKeyInput(Win32Api.VK_MASK_DUMMY, keyUp: false));
            inputs.Add(CreateKeyInput(Win32Api.VK_MASK_DUMMY, keyUp: true));
        }

        // Release specific left/right modifiers cleanly with proper EXTENDEDKEY flags
        ReleaseIfPressed(inputs, Win32Api.VK_LMENU, extended: false);
        ReleaseIfPressed(inputs, Win32Api.VK_RMENU, extended: true);
        ReleaseIfPressed(inputs, Win32Api.VK_LSHIFT, extended: false);
        ReleaseIfPressed(inputs, Win32Api.VK_RSHIFT, extended: true);
        ReleaseIfPressed(inputs, Win32Api.VK_LCONTROL, extended: false);
        ReleaseIfPressed(inputs, Win32Api.VK_RCONTROL, extended: true);
        ReleaseIfPressed(inputs, Win32Api.VK_LWIN, extended: true);
        ReleaseIfPressed(inputs, Win32Api.VK_RWIN, extended: true);

        switch (shortcut)
        {
            case PasteShortcutStyle.ShiftInsert:
                inputs.Add(CreateKeyInput(Win32Api.VK_LSHIFT, keyUp: false));
                inputs.Add(CreateKeyInput(Win32Api.VK_INSERT, keyUp: false, extended: true));
                inputs.Add(CreateKeyInput(Win32Api.VK_INSERT, keyUp: true, extended: true));
                inputs.Add(CreateKeyInput(Win32Api.VK_LSHIFT, keyUp: true));
                break;

            case PasteShortcutStyle.CtrlShiftV:
                inputs.Add(CreateKeyInput(Win32Api.VK_LCONTROL, keyUp: false));
                inputs.Add(CreateKeyInput(Win32Api.VK_LSHIFT, keyUp: false));
                inputs.Add(CreateKeyInput(Win32Api.VK_V, keyUp: false));
                inputs.Add(CreateKeyInput(Win32Api.VK_V, keyUp: true));
                inputs.Add(CreateKeyInput(Win32Api.VK_LSHIFT, keyUp: true));
                inputs.Add(CreateKeyInput(Win32Api.VK_LCONTROL, keyUp: true));
                break;

            default: // Ctrl+V
                inputs.Add(CreateKeyInput(Win32Api.VK_LCONTROL, keyUp: false));
                inputs.Add(CreateKeyInput(Win32Api.VK_V, keyUp: false));
                inputs.Add(CreateKeyInput(Win32Api.VK_V, keyUp: true));
                inputs.Add(CreateKeyInput(Win32Api.VK_LCONTROL, keyUp: true));
                break;
        }

        var arr = inputs.ToArray();
        var sent = _native.SendInput(arr, out var lastError);
        if (sent != arr.Length)
        {
            _logger.SendInputIncomplete(sent, arr.Length, shortcut.ToString(), lastError);
        }

        return sent == arr.Length;
    }

    private bool IsKeyDown(ushort vk) => (_native.GetAsyncKeyState(vk) & 0x8000) != 0;

    private void ReleaseIfPressed(List<Win32Api.INPUT> inputs, ushort vk, bool extended = false)
    {
        if (IsKeyDown(vk))
        {
            inputs.Add(CreateKeyInput(vk, keyUp: true, extended: extended));
        }
    }

    private Win32Api.INPUT CreateKeyInput(ushort vk, bool keyUp, bool extended = false)
    {
        var flags = 0u;
        if (extended) flags |= Win32Api.KEYEVENTF_EXTENDEDKEY;
        if (keyUp) flags |= Win32Api.KEYEVENTF_KEYUP;

        var scanCode = vk == Win32Api.VK_MASK_DUMMY
            ? (ushort)0
            : (ushort)_native.MapVirtualKey(vk, Win32Api.MAPVK_VK_TO_VSC);

        return new Win32Api.INPUT
        {
            type = Win32Api.INPUT_KEYBOARD,
            U = new Win32Api.INPUTUNION
            {
                ki = new Win32Api.KEYBDINPUT
                {
                    wVk = vk,
                    wScan = scanCode,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = 0
                }
            }
        };
    }
}
