using System.Diagnostics;
using System.Runtime.InteropServices;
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

    private readonly int _currentProcessId = Environment.ProcessId;
    private readonly bool _isCurrentProcessElevated = CheckCurrentProcessElevated();
    private readonly WindowsMessageWindow? _messageWindow;
    private readonly ILogger<WindowsForegroundWindowService> _logger;
    private Win32Api.WinEventDelegate? _winEventDelegate;
    private nint _foregroundWinEventHook;
    private long _lastValidExternalHwnd;
    private bool _disposed;

    public WindowsForegroundWindowService(
        WindowsMessageWindow? messageWindow = null,
        ILogger<WindowsForegroundWindowService>? logger = null)
    {
        _messageWindow = messageWindow;
        _logger = logger ?? NullLogger<WindowsForegroundWindowService>.Instance;
        if (OperatingSystem.IsWindows())
        {
            TryTrackCandidate(Win32Api.GetForegroundWindow());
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
            _foregroundWinEventHook = _messageWindow.Invoke(_ => Win32Api.SetWinEventHook(
                Win32Api.EVENT_SYSTEM_FOREGROUND,
                Win32Api.EVENT_SYSTEM_FOREGROUND,
                0,
                _winEventDelegate,
                0,
                0,
                Win32Api.WINEVENT_OUTOFCONTEXT | Win32Api.WINEVENT_SKIPOWNPROCESS));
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
        if (hwnd == 0 || !Win32Api.IsWindow(hwnd) || !Win32Api.IsWindowVisible(hwnd))
        {
            return false;
        }

        _ = Win32Api.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0 || pid == (uint)_currentProcessId)
        {
            return false;
        }

        var className = TryGetWindowClassName(hwnd);
        if (string.IsNullOrWhiteSpace(className))
        {
            return true;
        }

        string? procName = null;
        if (string.Equals(className, "Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase))
        {
            procName = TryGetProcessNameByPid(pid);
        }

        return !IsExcludedShellTarget(className, procName);
    }

    private static string? TryGetWindowClassName(nint hwnd)
    {
        var buffer = new char[256];
        var len = Win32Api.GetClassNameW(hwnd, buffer, buffer.Length);
        return len > 0 ? new string(buffer, 0, len) : null;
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
        var hwnd = Win32Api.GetForegroundWindow();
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
                _messageWindow.Invoke(_ => Win32Api.UnhookWinEvent(hook));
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
        var hwnd = Win32Api.GetForegroundWindow();
        return GetProcessNameForWindow(hwnd);
    }

    public string? GetProcessNameForWindow(nint windowHandle)
    {
        if (windowHandle == 0)
        {
            return null;
        }

        _ = Win32Api.GetWindowThreadProcessId(windowHandle, out var pid);
        if (pid == 0 || pid == (uint)_currentProcessId)
        {
            return null;
        }

        var name = TryGetProcessNameByPid(pid);
        if (string.Equals(name, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
        {
            // UWP / Windows 11 packaged apps host their real process in a child CoreWindow
            var childPid = FindUwpChildProcessId(windowHandle, pid);
            if (childPid != 0)
            {
                var childName = TryGetProcessNameByPid(childPid);
                if (!string.IsNullOrWhiteSpace(childName))
                {
                    return childName;
                }
            }
        }

        return name;
    }

    private static string? TryGetProcessNameByPid(uint pid)
    {
        var hProcess = Win32Api.OpenProcess(Win32Api.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProcess != 0)
        {
            try
            {
                var buffer = new char[1024];
                var size = (uint)buffer.Length;
                if (Win32Api.QueryFullProcessImageNameW(hProcess, 0, buffer, ref size) && size > 0)
                {
                    var fullPath = new string(buffer, 0, (int)size);
                    var fileName = Path.GetFileNameWithoutExtension(fullPath);
                    if (!string.IsNullOrWhiteSpace(fileName))
                    {
                        return fileName;
                    }
                }
            }
            finally
            {
                Win32Api.CloseHandle(hProcess);
            }
        }

        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    private static uint FindUwpChildProcessId(nint hostHwnd, uint hostPid)
    {
        uint foundPid = 0;
        Win32Api.EnumChildWindows(hostHwnd, (childHwnd, lParam) =>
        {
            _ = lParam;
            _ = Win32Api.GetWindowThreadProcessId(childHwnd, out var childPid);
            if (childPid != 0 && childPid != hostPid)
            {
                foundPid = childPid;
                return false; // Stop enumeration
            }

            return true;
        }, 0);
        return foundPid;
    }

    public ScreenPoint? TryGetCaretScreenPosition(nint targetWindowHandle)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var hwnd = targetWindowHandle != 0 ? targetWindowHandle : Win32Api.GetForegroundWindow();
        if (hwnd == 0)
        {
            return null;
        }

        var threadId = Win32Api.GetWindowThreadProcessId(hwnd, out _);
        if (threadId == 0)
        {
            return null;
        }

        // 1. Fast Win32 GetGUIThreadInfo (classic Win32 Edit/RichEdit controls)
        var guiInfo = new Win32Api.GUITHREADINFO
        {
            cbSize = (uint)Marshal.SizeOf<Win32Api.GUITHREADINFO>()
        };

        if (Win32Api.GetGUIThreadInfo(threadId, ref guiInfo))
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

                if (Win32Api.ClientToScreen(guiInfo.hwndCaret, ref pt))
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
        if (!OperatingSystem.IsWindows() || targetWindowHandle == 0 || !Win32Api.IsWindow(targetWindowHandle))
        {
            return null;
        }

        if (!Win32Api.GetWindowRect(targetWindowHandle, out var rect))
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
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            var iidAccessible = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
            if (Win32Api.AccessibleObjectFromWindow(hwnd, Win32Api.OBJID_CARET, ref iidAccessible, out var obj) == 0 &&
                obj is IAccessibleCaret acc)
            {
                try
                {
                    acc.accLocation(out var left, out var top, out var width, out var height, 0);
                    if ((left != 0 || top != 0) && height > 0 && height < 300)
                    {
                        return new ScreenPoint(left, top + height);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(obj);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.MsaaCaretLookupFailed(hwnd, ex.Message);
        }

        return null;
    }

    [ComImport]
    [Guid("618736E0-3C3D-11CF-810C-00AA00389B71")]
    [InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IAccessibleCaret
    {
        [DispId(-5000)] object? accParent { get; }
        [DispId(-5001)] int accChildCount { get; }
        [DispId(-5002)] object? get_accChild(object varChild);
        [DispId(-5003)] string? get_accName(object varChild);
        [DispId(-5004)] string? get_accValue(object varChild);
        [DispId(-5005)] string? get_accDescription(object varChild);
        [DispId(-5006)] object? get_accRole(object varChild);
        [DispId(-5007)] object? get_accState(object varChild);
        [DispId(-5008)] string? get_accHelp(object varChild);
        [DispId(-5009)] int get_accHelpTopic(out string pszHelpFile, object varChild);
        [DispId(-5010)] string? get_accKeyboardShortcut(object varChild);
        [DispId(-5011)] object? accFocus { get; }
        [DispId(-5012)] object? accSelection { get; }
        [DispId(-5013)] string? get_accDefaultAction(object varChild);
        [DispId(-5014)] void accSelect(int flagsSelect, object varChild);
        [DispId(-5015)] void accLocation(out int pxLeft, out int pyTop, out int pcxWidth, out int pcyHeight, object varChild);
    }

    public ScreenPoint? TryGetCursorScreenPosition()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        return Win32Api.GetCursorPos(out var pt)
            ? new ScreenPoint(pt.X, pt.Y)
            : null;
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
        Win32Api.SendInput((uint)arr.Length, arr, Marshal.SizeOf<Win32Api.INPUT>());
        await Task.Delay(90, ct).ConfigureAwait(false);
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
        if (targetWindowHandle == 0 || !Win32Api.IsWindow(targetWindowHandle))
        {
            return new PasteExecutionResult(
                Succeeded: false,
                BlockedByElevation: false,
                TargetProcessName: null,
                UsedShortcut: shortcut);
        }

        var targetProcess = GetProcessNameForWindow(targetWindowHandle);
        _ = Win32Api.GetWindowThreadProcessId(targetWindowHandle, out var targetPid);

        if (IsTargetBlockedByUipi(targetWindowHandle))
        {
            TryRestoreForeground(targetWindowHandle, targetPid);
            return new PasteExecutionResult(
                Succeeded: false,
                BlockedByElevation: true,
                TargetProcessName: targetProcess,
                UsedShortcut: shortcut);
        }

        if (Win32Api.IsIconic(targetWindowHandle))
        {
            Win32Api.ShowWindow(targetWindowHandle, Win32Api.SW_RESTORE);
        }

        TryRestoreForeground(targetWindowHandle, targetPid);

        // Wait up to safeDelay (polling in short slices) until the target window actually becomes foreground
        var safeDelay = Math.Clamp(delayMs, 20, 500);
        var deadline = Environment.TickCount64 + safeDelay;
        var focusConfirmed = IsWindowForegroundOrSameProcess(targetWindowHandle, targetPid);
        while (!focusConfirmed && Environment.TickCount64 < deadline)
        {
            await Task.Delay(15, ct).ConfigureAwait(false);
            focusConfirmed = IsWindowForegroundOrSameProcess(targetWindowHandle, targetPid);
        }

        if (!focusConfirmed)
        {
            // One final attempt before aborting so we never blind-paste into an unrelated window
            TryRestoreForeground(targetWindowHandle, targetPid);
            await Task.Delay(25, ct).ConfigureAwait(false);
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
            await Task.Delay(Math.Min(safeDelay, 35), ct).ConfigureAwait(false);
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
        if (windowHandle == 0 || !Win32Api.IsWindow(windowHandle))
        {
            return;
        }

        if (Win32Api.IsIconic(windowHandle))
        {
            Win32Api.ShowWindow(windowHandle, Win32Api.SW_RESTORE);
        }

        var wasTopMost = (Win32Api.GetWindowLongPtr(windowHandle, Win32Api.GWL_EXSTYLE) & Win32Api.WS_EX_TOPMOST) != 0;

        Win32Api.SetWindowPos(
            windowHandle,
            Win32Api.HWND_TOPMOST,
            0, 0, 0, 0,
            Win32Api.SWP_NOMOVE | Win32Api.SWP_NOSIZE | Win32Api.SWP_SHOWWINDOW);

        // Immediately restore HWND_NOTOPMOST for normal windows (e.g. MainWindow Workbench)
        // so they do not get permanently stuck Always-On-Top over other applications.
        if (!wasTopMost)
        {
            Win32Api.SetWindowPos(
                windowHandle,
                Win32Api.HWND_NOTOPMOST,
                0, 0, 0, 0,
                Win32Api.SWP_NOMOVE | Win32Api.SWP_NOSIZE | Win32Api.SWP_NOACTIVATE);
        }

        Win32Api.BringWindowToTop(windowHandle);
        _ = Win32Api.GetWindowThreadProcessId(windowHandle, out var pid);
        TryRestoreForeground(windowHandle, pid);
    }

    public void TryEnableRoundedGlassWindow(nint windowHandle)
    {
        if (windowHandle == 0 || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            return;
        }

        try
        {
            var preference = Win32Api.DWMWCP_ROUND;
            _ = Win32Api.DwmSetWindowAttribute(windowHandle, Win32Api.DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));
        }
        catch (Exception ex)
        {
            _logger.DwmWindowAttributeFailed(windowHandle, "DWMWA_WINDOW_CORNER_PREFERENCE", ex.Message);
        }
    }

    public void SetWindowCloaked(nint windowHandle, bool cloaked)
    {
        if (windowHandle == 0 || !OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var cloakValue = cloaked ? 1 : 0;
            _ = Win32Api.DwmSetWindowAttribute(windowHandle, Win32Api.DWMWA_CLOAK, ref cloakValue, sizeof(int));
        }
        catch (Exception ex)
        {
            _logger.DwmWindowAttributeFailed(windowHandle, "DWMWA_CLOAK", ex.Message);
        }
    }

    public void FlushDesktopComposition()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            _ = Win32Api.DwmFlush();
        }
        catch
        {
            // Ignore when DWM composition is unavailable (e.g. headless/RDP transitions)
        }
    }

    public bool IsAnimationsEnabled()
    {
        if (!OperatingSystem.IsWindows())
        {
            return true;
        }

        try
        {
            return !Win32Api.SystemParametersInfoW(Win32Api.SPI_GETCLIENTAREAANIMATION, 0, out var enabled, 0) || enabled;
        }
        catch
        {
            return true;
        }
    }

    private bool IsTargetBlockedByUipi(nint targetHwnd)
    {
        if (!OperatingSystem.IsWindows() || _isCurrentProcessElevated)
        {
            return false;
        }

        _ = Win32Api.GetWindowThreadProcessId(targetHwnd, out var pid);
        if (pid == 0 || pid == (uint)_currentProcessId)
        {
            return false;
        }

        var hProcess = Win32Api.OpenProcess(Win32Api.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProcess == 0)
        {
            // ERROR_ACCESS_DENIED when querying a higher-integrity / elevated process
            return Marshal.GetLastWin32Error() == Win32Api.ERROR_ACCESS_DENIED;
        }

        try
        {
            return IsProcessHandleElevated(hProcess);
        }
        finally
        {
            Win32Api.CloseHandle(hProcess);
        }
    }

    private static bool CheckCurrentProcessElevated()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            using var current = Process.GetCurrentProcess();
            return IsProcessHandleElevated(current.Handle);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsProcessHandleElevated(nint processHandle)
    {
        if (!Win32Api.OpenProcessToken(processHandle, Win32Api.TOKEN_QUERY, out var tokenHandle))
        {
            return Marshal.GetLastWin32Error() == Win32Api.ERROR_ACCESS_DENIED;
        }

        try
        {
            if (Win32Api.GetTokenInformation(
                    tokenHandle,
                    Win32Api.TokenElevation,
                    out var elevation,
                    Marshal.SizeOf<Win32Api.TOKEN_ELEVATION>(),
                    out _))
            {
                return elevation.TokenIsElevated != 0;
            }

            return false;
        }
        finally
        {
            Win32Api.CloseHandle(tokenHandle);
        }
    }

    private static bool IsWindowForegroundOrSameProcess(nint targetHwnd, uint targetPid)
    {
        var fg = Win32Api.GetForegroundWindow();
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
            _ = Win32Api.GetWindowThreadProcessId(fg, out var fgPid);
            return fgPid == targetPid;
        }

        return false;
    }

    private static void TryRestoreForeground(nint targetHwnd, uint targetPid)
    {
        if (targetPid != 0)
        {
            Win32Api.AllowSetForegroundWindow(targetPid);
        }

        if (Win32Api.SetForegroundWindow(targetHwnd))
        {
            return;
        }

        var currentThread = Win32Api.GetCurrentThreadId();
        var foregroundHwnd = Win32Api.GetForegroundWindow();
        var foregroundThread = foregroundHwnd != 0
            ? Win32Api.GetWindowThreadProcessId(foregroundHwnd, out _)
            : 0;
        var targetThread = Win32Api.GetWindowThreadProcessId(targetHwnd, out _);

        var attachedToFg = false;
        var attachedToTarget = false;
        try
        {
            if (foregroundThread != 0 && foregroundThread != currentThread)
            {
                attachedToFg = Win32Api.AttachThreadInput(currentThread, foregroundThread, true);
            }

            if (targetThread != 0 && targetThread != currentThread && targetThread != foregroundThread)
            {
                attachedToTarget = Win32Api.AttachThreadInput(currentThread, targetThread, true);
            }

            Win32Api.SetForegroundWindow(targetHwnd);
        }
        finally
        {
            if (attachedToTarget)
            {
                Win32Api.AttachThreadInput(currentThread, targetThread, false);
            }

            if (attachedToFg)
            {
                Win32Api.AttachThreadInput(currentThread, foregroundThread, false);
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
        var sent = Win32Api.SendInput((uint)arr.Length, arr, Marshal.SizeOf<Win32Api.INPUT>());
        if (sent != arr.Length)
        {
            _logger.SendInputIncomplete(sent, arr.Length, shortcut.ToString(), Marshal.GetLastWin32Error());
        }

        return sent == arr.Length;
    }

    private static bool IsKeyDown(ushort vk) => (Win32Api.GetAsyncKeyState(vk) & 0x8000) != 0;

    private static void ReleaseIfPressed(List<Win32Api.INPUT> inputs, ushort vk, bool extended = false)
    {
        if (IsKeyDown(vk))
        {
            inputs.Add(CreateKeyInput(vk, keyUp: true, extended: extended));
        }
    }

    private static Win32Api.INPUT CreateKeyInput(ushort vk, bool keyUp, bool extended = false)
    {
        var flags = 0u;
        if (extended) flags |= Win32Api.KEYEVENTF_EXTENDEDKEY;
        if (keyUp) flags |= Win32Api.KEYEVENTF_KEYUP;

        var scanCode = vk == Win32Api.VK_MASK_DUMMY
            ? (ushort)0
            : (ushort)Win32Api.MapVirtualKeyW(vk, Win32Api.MAPVK_VK_TO_VSC);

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
