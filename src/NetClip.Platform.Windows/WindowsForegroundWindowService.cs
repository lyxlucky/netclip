using System.Diagnostics;
using System.Runtime.InteropServices;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Platform.Windows.Native;

namespace NetClip.Platform.Windows;

public sealed class WindowsForegroundWindowService : IForegroundWindowService
{
    private readonly int _currentProcessId = Environment.ProcessId;
    private readonly bool _isCurrentProcessElevated = CheckCurrentProcessElevated();

    public nint CaptureForegroundWindow()
    {
        var hwnd = Win32Api.GetForegroundWindow();
        if (hwnd == 0)
        {
            return 0;
        }

        _ = Win32Api.GetWindowThreadProcessId(hwnd, out var pid);
        return pid == (uint)_currentProcessId ? 0 : hwnd;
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

        var guiInfo = new Win32Api.GUITHREADINFO
        {
            cbSize = (uint)Marshal.SizeOf<Win32Api.GUITHREADINFO>()
        };

        if (!Win32Api.GetGUIThreadInfo(threadId, ref guiInfo) || guiInfo.hwndCaret == 0)
        {
            return null;
        }

        if (guiInfo.rcCaret.Left == 0 && guiInfo.rcCaret.Top == 0 &&
            guiInfo.rcCaret.Right == 0 && guiInfo.rcCaret.Bottom == 0)
        {
            return null;
        }

        var pt = new Win32Api.POINT
        {
            X = guiInfo.rcCaret.Left,
            Y = guiInfo.rcCaret.Bottom
        };

        if (!Win32Api.ClientToScreen(guiInfo.hwndCaret, ref pt))
        {
            return null;
        }

        return new ScreenPoint(pt.X, pt.Y);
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
        var targetProcess = GetProcessNameForWindow(targetWindowHandle);

        if (targetWindowHandle != 0 && Win32Api.IsWindow(targetWindowHandle))
        {
            if (IsTargetBlockedByUipi(targetWindowHandle))
            {
                TryRestoreForeground(targetWindowHandle);
                return new PasteExecutionResult(
                    Succeeded: false,
                    BlockedByElevation: true,
                    TargetProcessName: targetProcess,
                    UsedShortcut: shortcut);
            }

            TryRestoreForeground(targetWindowHandle);
        }

        // Wait briefly for the target window to become active and ready for keyboard input
        var safeDelay = Math.Clamp(delayMs, 20, 500);
        await Task.Delay(safeDelay, ct).ConfigureAwait(false);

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

        Win32Api.SetWindowPos(
            windowHandle,
            Win32Api.HWND_TOPMOST,
            0, 0, 0, 0,
            Win32Api.SWP_NOMOVE | Win32Api.SWP_NOSIZE | Win32Api.SWP_SHOWWINDOW);
        Win32Api.BringWindowToTop(windowHandle);
        TryRestoreForeground(windowHandle);
    }

    public void TryEnableRoundedGlassWindow(nint windowHandle)
    {
        if (windowHandle == 0 || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            return;
        }

        try
        {
            var preference = Win32Api.DWMWCP_DONOTROUND;
            _ = Win32Api.DwmSetWindowAttribute(windowHandle, Win32Api.DWMWA_WINDOW_CORNER_PREFERENCE, ref preference, sizeof(int));
        }
        catch
        {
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

    private static void TryRestoreForeground(nint targetHwnd)
    {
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

    private static bool SendPasteShortcut(PasteShortcutStyle shortcut)
    {
        var inputs = new List<Win32Api.INPUT>(12);

        // Release any lingering modifier keys (Alt/Shift/Ctrl/Win) cleanly
        ReleaseIfPressed(inputs, Win32Api.VK_MENU);
        ReleaseIfPressed(inputs, Win32Api.VK_SHIFT);
        ReleaseIfPressed(inputs, Win32Api.VK_CONTROL);
        ReleaseIfPressed(inputs, Win32Api.VK_LWIN);
        ReleaseIfPressed(inputs, Win32Api.VK_RWIN);

        switch (shortcut)
        {
            case PasteShortcutStyle.ShiftInsert:
                inputs.Add(CreateKeyInput(Win32Api.VK_SHIFT, keyUp: false));
                inputs.Add(CreateKeyInput(Win32Api.VK_INSERT, keyUp: false, extended: true));
                inputs.Add(CreateKeyInput(Win32Api.VK_INSERT, keyUp: true, extended: true));
                inputs.Add(CreateKeyInput(Win32Api.VK_SHIFT, keyUp: true));
                break;

            case PasteShortcutStyle.CtrlShiftV:
                inputs.Add(CreateKeyInput(Win32Api.VK_CONTROL, keyUp: false));
                inputs.Add(CreateKeyInput(Win32Api.VK_SHIFT, keyUp: false));
                inputs.Add(CreateKeyInput(Win32Api.VK_V, keyUp: false));
                inputs.Add(CreateKeyInput(Win32Api.VK_V, keyUp: true));
                inputs.Add(CreateKeyInput(Win32Api.VK_SHIFT, keyUp: true));
                inputs.Add(CreateKeyInput(Win32Api.VK_CONTROL, keyUp: true));
                break;

            default: // Ctrl+V
                inputs.Add(CreateKeyInput(Win32Api.VK_CONTROL, keyUp: false));
                inputs.Add(CreateKeyInput(Win32Api.VK_V, keyUp: false));
                inputs.Add(CreateKeyInput(Win32Api.VK_V, keyUp: true));
                inputs.Add(CreateKeyInput(Win32Api.VK_CONTROL, keyUp: true));
                break;
        }

        var arr = inputs.ToArray();
        var sent = Win32Api.SendInput((uint)arr.Length, arr, Marshal.SizeOf<Win32Api.INPUT>());
        return sent == arr.Length;
    }

    private static void ReleaseIfPressed(List<Win32Api.INPUT> inputs, ushort vk)
    {
        if ((Win32Api.GetAsyncKeyState(vk) & 0x8000) != 0)
        {
            inputs.Add(CreateKeyInput(vk, keyUp: true));
        }
    }

    private static Win32Api.INPUT CreateKeyInput(ushort vk, bool keyUp, bool extended = false)
    {
        var flags = 0u;
        if (extended) flags |= Win32Api.KEYEVENTF_EXTENDEDKEY;
        if (keyUp) flags |= Win32Api.KEYEVENTF_KEYUP;

        return new Win32Api.INPUT
        {
            type = Win32Api.INPUT_KEYBOARD,
            U = new Win32Api.INPUTUNION
            {
                ki = new Win32Api.KEYBDINPUT
                {
                    wVk = vk,
                    wScan = 0,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = 0
                }
            }
        };
    }
}
