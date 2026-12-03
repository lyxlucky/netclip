using System.Diagnostics;
using System.Runtime.InteropServices;
using NetClip.Core.Abstractions;
using NetClip.Platform.Windows.Native;

namespace NetClip.Platform.Windows;

public sealed class WindowsForegroundWindowService : IForegroundWindowService
{
    private readonly int _currentProcessId = Environment.ProcessId;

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
        if (hwnd == 0)
        {
            return null;
        }

        _ = Win32Api.GetWindowThreadProcessId(hwnd, out var pid);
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

    public async Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default)
    {
        if (targetWindowHandle != 0 && Win32Api.IsWindow(targetWindowHandle))
        {
            TryRestoreForeground(targetWindowHandle);
        }

        // Wait briefly for the target window to become active and ready for keyboard input
        await Task.Delay(70, ct).ConfigureAwait(false);
        SendCtrlV();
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

    private static void SendCtrlV()
    {
        var inputs = new List<Win32Api.INPUT>(8);

        // Release any lingering modifier keys (Alt/Shift/Win) so Ctrl+V isn't turned into Alt+Ctrl+V
        ReleaseIfPressed(inputs, Win32Api.VK_MENU);
        ReleaseIfPressed(inputs, Win32Api.VK_SHIFT);
        ReleaseIfPressed(inputs, Win32Api.VK_LWIN);
        ReleaseIfPressed(inputs, Win32Api.VK_RWIN);

        inputs.Add(CreateKeyInput(Win32Api.VK_CONTROL, keyUp: false));
        inputs.Add(CreateKeyInput(Win32Api.VK_V, keyUp: false));
        inputs.Add(CreateKeyInput(Win32Api.VK_V, keyUp: true));
        inputs.Add(CreateKeyInput(Win32Api.VK_CONTROL, keyUp: true));

        var arr = inputs.ToArray();
        Win32Api.SendInput((uint)arr.Length, arr, Marshal.SizeOf<Win32Api.INPUT>());
    }

    private static void ReleaseIfPressed(List<Win32Api.INPUT> inputs, ushort vk)
    {
        if ((Win32Api.GetAsyncKeyState(vk) & 0x8000) != 0)
        {
            inputs.Add(CreateKeyInput(vk, keyUp: true));
        }
    }

    private static Win32Api.INPUT CreateKeyInput(ushort vk, bool keyUp)
    {
        return new Win32Api.INPUT
        {
            type = Win32Api.INPUT_KEYBOARD,
            U = new Win32Api.INPUTUNION
            {
                ki = new Win32Api.KEYBDINPUT
                {
                    wVk = vk,
                    wScan = 0,
                    dwFlags = keyUp ? Win32Api.KEYEVENTF_KEYUP : 0,
                    time = 0,
                    dwExtraInfo = 0
                }
            }
        };
    }
}
