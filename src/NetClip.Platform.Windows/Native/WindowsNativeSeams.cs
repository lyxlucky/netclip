using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace NetClip.Platform.Windows.Native;

/// <summary>
/// Thin internal seam over Win32 clipboard privacy calls so WindowsClipboardPrivacyInspector's
/// fail-closed retry and format evaluation logic can be unit-tested without mutating host clipboard state.
/// </summary>
internal interface IWindowsPrivacyNative
{
    bool IsWindows { get; }
    uint RegisterClipboardFormat(string formatName);
    bool IsClipboardFormatAvailable(uint format);
    bool OpenClipboard(nint hWndNewOwner);
    bool CloseClipboard();
    bool TryReadClipboardBytes(uint format, int maxBytes, out byte[] bytes);
    void Sleep(int milliseconds);
}

internal sealed class Win32PrivacyNative : IWindowsPrivacyNative
{
    public static readonly Win32PrivacyNative Instance = new();

    public bool IsWindows => OperatingSystem.IsWindows();

    public uint RegisterClipboardFormat(string formatName) => Win32Api.RegisterClipboardFormatW(formatName);

    public bool IsClipboardFormatAvailable(uint format) => Win32Api.IsClipboardFormatAvailable(format);

    public bool OpenClipboard(nint hWndNewOwner) => Win32Api.OpenClipboard(hWndNewOwner);

    public bool CloseClipboard() => Win32Api.CloseClipboard();

    public bool TryReadClipboardBytes(uint format, int maxBytes, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        var handle = Win32Api.GetClipboardData(format);
        if (handle == 0)
        {
            return false;
        }

        var size = (int)Math.Min((ulong)Win32Api.GlobalSize(handle), (ulong)maxBytes);
        if (size <= 0)
        {
            return false;
        }

        var ptr = Win32Api.GlobalLock(handle);
        if (ptr == 0)
        {
            return false;
        }

        try
        {
            var buf = new byte[size];
            Marshal.Copy(ptr, buf, 0, size);
            bytes = buf;
            return true;
        }
        finally
        {
            Win32Api.GlobalUnlock(handle);
        }
    }

    public void Sleep(int milliseconds) => Thread.Sleep(milliseconds);
}

/// <summary>
/// Thin internal seam over Win32 atomic clipboard read/write syscalls so WindowsClipboardGateway's
/// format priority, privacy/cloud-upload gating, rich format handling, sensitive-flag tagging,
/// and sequence tracking can be verified deterministically without touching the host OS clipboard.
/// </summary>
internal interface IWindowsClipboardNative
{
    bool IsWindows { get; }
    uint RegisterClipboardFormat(string formatName);
    bool OpenClipboard(nint hWndNewOwner);
    bool CloseClipboard();
    bool EmptyClipboard();
    bool IsClipboardFormatAvailable(uint format);
    uint GetClipboardSequenceNumber();
    bool TryReadInt32Format(uint format, out int value);
    bool TryReadRawFormat(uint format, int maxBytes, out byte[] bytes);
    string? TryReadUnicodeText(int maxBytes);
    string[]? TryReadFileDropList(int maxFiles);
    bool TrySetFormat(uint format, byte[] bytes);
    void Sleep(int milliseconds);
}

internal sealed class Win32ClipboardNative : IWindowsClipboardNative
{
    public static readonly Win32ClipboardNative Instance = new();

    public bool IsWindows => OperatingSystem.IsWindows();

    public uint RegisterClipboardFormat(string formatName) => Win32Api.RegisterClipboardFormatW(formatName);

    public bool OpenClipboard(nint hWndNewOwner) => Win32Api.OpenClipboard(hWndNewOwner);

    public bool CloseClipboard() => Win32Api.CloseClipboard();

    public bool EmptyClipboard() => Win32Api.EmptyClipboard();

    public bool IsClipboardFormatAvailable(uint format) => Win32Api.IsClipboardFormatAvailable(format);

    public uint GetClipboardSequenceNumber() => Win32Api.GetClipboardSequenceNumber();

    public bool TryReadInt32Format(uint format, out int value)
    {
        value = 0;
        var hData = Win32Api.GetClipboardData(format);
        if (hData == 0) return false;

        var size = (ulong)Win32Api.GlobalSize(hData);
        if (size < 4) return false;

        var ptr = Win32Api.GlobalLock(hData);
        if (ptr == 0) return false;

        try
        {
            value = Marshal.ReadInt32(ptr);
            return true;
        }
        finally
        {
            Win32Api.GlobalUnlock(hData);
        }
    }

    public bool TryReadRawFormat(uint format, int maxBytes, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        var hData = Win32Api.GetClipboardData(format);
        if (hData == 0) return false;

        var rawSize = (ulong)Win32Api.GlobalSize(hData);
        if (rawSize == 0 || rawSize > (ulong)maxBytes) return false;

        var ptr = Win32Api.GlobalLock(hData);
        if (ptr == 0) return false;

        try
        {
            var buf = new byte[(int)rawSize];
            Marshal.Copy(ptr, buf, 0, buf.Length);
            bytes = buf;
            return true;
        }
        finally
        {
            Win32Api.GlobalUnlock(hData);
        }
    }

    public string? TryReadUnicodeText(int maxBytes)
    {
        var hData = Win32Api.GetClipboardData(Win32Api.CF_UNICODETEXT);
        if (hData == 0) return null;

        var rawSize = (ulong)Win32Api.GlobalSize(hData);
        if (rawSize == 0 || rawSize > (ulong)maxBytes) return null;

        var ptr = Win32Api.GlobalLock(hData);
        if (ptr == 0) return null;

        try
        {
            return Marshal.PtrToStringUni(ptr);
        }
        finally
        {
            Win32Api.GlobalUnlock(hData);
        }
    }

    public string[]? TryReadFileDropList(int maxFiles)
    {
        var hDrop = Win32Api.GetClipboardData(Win32Api.CF_HDROP);
        if (hDrop == 0) return null;

        var count = Win32Api.DragQueryFileW(hDrop, 0xFFFFFFFF, null, 0);
        if (count == 0 || count > (uint)maxFiles) return null;

        var paths = new List<string>((int)count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (uint i = 0; i < count; i++)
        {
            var len = Win32Api.DragQueryFileW(hDrop, i, null, 0);
            if (len == 0 || len > 32767) continue;

            var buf = new char[len + 1];
            var written = Win32Api.DragQueryFileW(hDrop, i, buf, (uint)buf.Length);
            if (written > 0)
            {
                var path = new string(buf, 0, (int)written);
                if (!string.IsNullOrWhiteSpace(path) && seen.Add(path))
                {
                    paths.Add(path);
                }
            }
        }

        return paths.Count > 0 ? paths.ToArray() : null;
    }

    public bool TrySetFormat(uint format, byte[] bytes)
    {
        var hMem = Win32Api.GlobalAlloc(Win32Api.GMEM_MOVEABLE, (nuint)bytes.Length);
        if (hMem == 0) return false;

        var ptr = Win32Api.GlobalLock(hMem);
        if (ptr == 0)
        {
            Win32Api.GlobalFree(hMem);
            return false;
        }

        try
        {
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
        }
        finally
        {
            Win32Api.GlobalUnlock(hMem);
        }

        if (Win32Api.SetClipboardData(format, hMem) == 0)
        {
            Win32Api.GlobalFree(hMem);
            return false;
        }

        return true;
    }

    public void Sleep(int milliseconds) => Thread.Sleep(milliseconds);
}

/// <summary>
/// Thin internal seam over Win32 foreground window, UIPI elevation, caret, DWM, and SendInput calls.
/// </summary>
internal interface IForegroundWindowNative
{
    bool IsWindows { get; }
    bool IsWindows11OrGreater { get; }
    int CurrentProcessId { get; }
    uint CurrentThreadId { get; }
    long TickCount64 { get; }
    bool IsCurrentProcessElevated();
    nint GetForegroundWindow();
    bool IsWindow(nint hwnd);
    bool IsWindowVisible(nint hwnd);
    bool IsIconic(nint hwnd);
    uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    string? GetWindowClassName(nint hwnd);
    string? TryGetProcessNameByPid(uint pid);
    uint FindUwpChildProcessId(nint hostHwnd, uint hostPid);
    bool TryIsProcessElevated(uint pid, out bool isElevated, out int lastError);
    bool GetGuiThreadInfo(uint threadId, out Win32Api.GUITHREADINFO info);
    bool ClientToScreen(nint hwnd, ref Win32Api.POINT point);
    bool GetWindowRect(nint hwnd, out Win32Api.RECT rect);
    bool GetCursorPos(out Win32Api.POINT point);
    bool TryGetTaskbarRect(out Win32Api.RECT rect)
    {
        rect = default;
        return false;
    }
    (int Left, int Top, int Width, int Height)? TryGetMsaaCaretLocation(nint hwnd);
    bool ShowWindow(nint hwnd, int cmdShow);
    nint GetWindowLongPtr(nint hwnd, int index);
    bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);
    bool BringWindowToTop(nint hwnd);
    bool AllowSetForegroundWindow(uint processId);
    bool SetForegroundWindow(nint hwnd);
    bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
    short GetAsyncKeyState(int vKey);
    uint MapVirtualKey(uint code, uint mapType);
    uint SendInput(Win32Api.INPUT[] inputs, out int lastError);
    int DwmSetWindowAttribute(nint hwnd, int attribute, int value);
    int DwmFlush();
    bool TryGetClientAreaAnimationsEnabled(out bool enabled);
    Task DelayAsync(int milliseconds, CancellationToken ct);
    nint SetForegroundWinEventHook(Win32Api.WinEventDelegate callback) => 0;
    bool UnhookWinEvent(nint hook) => true;
}

internal sealed class Win32ForegroundWindowNative : IForegroundWindowNative
{
    public static readonly Win32ForegroundWindowNative Instance = new();

    public bool IsWindows => OperatingSystem.IsWindows();
    public bool IsWindows11OrGreater => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
    public int CurrentProcessId => Environment.ProcessId;
    public uint CurrentThreadId => Win32Api.GetCurrentThreadId();
    public long TickCount64 => Environment.TickCount64;

    public bool IsCurrentProcessElevated()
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

    public nint GetForegroundWindow() => Win32Api.GetForegroundWindow();
    public bool IsWindow(nint hwnd) => Win32Api.IsWindow(hwnd);
    public bool IsWindowVisible(nint hwnd) => Win32Api.IsWindowVisible(hwnd);
    public bool IsIconic(nint hwnd) => Win32Api.IsIconic(hwnd);

    public uint GetWindowThreadProcessId(nint hwnd, out uint processId)
        => Win32Api.GetWindowThreadProcessId(hwnd, out processId);

    public string? GetWindowClassName(nint hwnd)
    {
        var buffer = new char[256];
        var len = Win32Api.GetClassNameW(hwnd, buffer, buffer.Length);
        return len > 0 ? new string(buffer, 0, len) : null;
    }

    public string? TryGetProcessNameByPid(uint pid)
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

    public uint FindUwpChildProcessId(nint hostHwnd, uint hostPid)
    {
        uint foundPid = 0;
        Win32Api.EnumChildWindows(hostHwnd, (childHwnd, lParam) =>
        {
            _ = lParam;
            _ = Win32Api.GetWindowThreadProcessId(childHwnd, out var childPid);
            if (childPid != 0 && childPid != hostPid)
            {
                foundPid = childPid;
                return false;
            }

            return true;
        }, 0);
        return foundPid;
    }

    public bool TryIsProcessElevated(uint pid, out bool isElevated, out int lastError)
    {
        isElevated = false;
        lastError = 0;

        var hProcess = Win32Api.OpenProcess(Win32Api.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProcess == 0)
        {
            lastError = Marshal.GetLastWin32Error();
            return false;
        }

        try
        {
            isElevated = IsProcessHandleElevated(hProcess);
            return true;
        }
        finally
        {
            Win32Api.CloseHandle(hProcess);
        }
    }

    public bool GetGuiThreadInfo(uint threadId, out Win32Api.GUITHREADINFO info)
    {
        info = new Win32Api.GUITHREADINFO
        {
            cbSize = (uint)Marshal.SizeOf<Win32Api.GUITHREADINFO>()
        };
        return Win32Api.GetGUIThreadInfo(threadId, ref info);
    }

    public bool ClientToScreen(nint hwnd, ref Win32Api.POINT point) => Win32Api.ClientToScreen(hwnd, ref point);
    public bool GetWindowRect(nint hwnd, out Win32Api.RECT rect) => Win32Api.GetWindowRect(hwnd, out rect);
    public bool GetCursorPos(out Win32Api.POINT point) => Win32Api.GetCursorPos(out point);

    public bool TryGetTaskbarRect(out Win32Api.RECT rect)
    {
        var data = new Win32Api.APPBARDATA
        {
            cbSize = (uint)Marshal.SizeOf<Win32Api.APPBARDATA>()
        };
        if (Win32Api.SHAppBarMessage(Win32Api.ABM_GETTASKBARPOS, ref data) != 0)
        {
            rect = data.rc;
            return true;
        }

        rect = default;
        return false;
    }

    public (int Left, int Top, int Width, int Height)? TryGetMsaaCaretLocation(nint hwnd)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var iidAccessible = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
        if (Win32Api.AccessibleObjectFromWindow(hwnd, Win32Api.OBJID_CARET, ref iidAccessible, out var obj) == 0 &&
            obj is IAccessibleCaret acc)
        {
            try
            {
                acc.accLocation(out var left, out var top, out var width, out var height, 0);
                return (left, top, width, height);
            }
            finally
            {
                Marshal.ReleaseComObject(obj);
            }
        }

        return null;
    }

    public bool ShowWindow(nint hwnd, int cmdShow) => Win32Api.ShowWindow(hwnd, cmdShow);
    public nint GetWindowLongPtr(nint hwnd, int index) => Win32Api.GetWindowLongPtr(hwnd, index);

    public bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags)
        => Win32Api.SetWindowPos(hwnd, insertAfter, x, y, cx, cy, flags);

    public bool BringWindowToTop(nint hwnd) => Win32Api.BringWindowToTop(hwnd);
    public bool AllowSetForegroundWindow(uint processId) => Win32Api.AllowSetForegroundWindow(processId);
    public bool SetForegroundWindow(nint hwnd) => Win32Api.SetForegroundWindow(hwnd);
    public bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach) => Win32Api.AttachThreadInput(idAttach, idAttachTo, attach);
    public short GetAsyncKeyState(int vKey) => Win32Api.GetAsyncKeyState(vKey);
    public uint MapVirtualKey(uint code, uint mapType) => Win32Api.MapVirtualKeyW(code, mapType);

    public uint SendInput(Win32Api.INPUT[] inputs, out int lastError)
    {
        var sent = Win32Api.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Win32Api.INPUT>());
        lastError = sent != inputs.Length ? Marshal.GetLastWin32Error() : 0;
        return sent;
    }

    public int DwmSetWindowAttribute(nint hwnd, int attribute, int value)
        => Win32Api.DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));

    public int DwmFlush() => Win32Api.DwmFlush();

    public bool TryGetClientAreaAnimationsEnabled(out bool enabled)
        => Win32Api.SystemParametersInfoW(Win32Api.SPI_GETCLIENTAREAANIMATION, 0, out enabled, 0);

    public Task DelayAsync(int milliseconds, CancellationToken ct) => Task.Delay(milliseconds, ct);

    public nint SetForegroundWinEventHook(Win32Api.WinEventDelegate callback)
        => Win32Api.SetWinEventHook(
            Win32Api.EVENT_SYSTEM_FOREGROUND,
            Win32Api.EVENT_SYSTEM_FOREGROUND,
            0,
            callback,
            0,
            0,
            Win32Api.WINEVENT_OUTOFCONTEXT | Win32Api.WINEVENT_SKIPOWNPROCESS);

    public bool UnhookWinEvent(nint hook) => Win32Api.UnhookWinEvent(hook);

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
}

/// <summary>
/// Thin internal seam over Win32 rich clipboard format P/Invoke calls (CF_HTML / CF_RTF / CF_UNICODETEXT)
/// so WindowsRichClipboardFormatService can be unit-tested without mutating host OS clipboard state.
/// </summary>
internal interface IWindowsRichClipboardNative
{
    bool IsWindows { get; }
    uint RegisterClipboardFormat(string formatName);
    bool IsClipboardFormatAvailable(uint formatId);
    bool OpenClipboard(nint ownerHwnd);
    bool CloseClipboard();
    bool EmptyClipboard();
    bool TryReadRawFormat(uint formatId, int maxBytes, out byte[] rawBytes);
    bool TrySetFormat(uint formatId, byte[] bytes);
    void Sleep(int milliseconds);
}

internal sealed class Win32RichClipboardNative : IWindowsRichClipboardNative
{
    public static readonly Win32RichClipboardNative Instance = new();

    public bool IsWindows => OperatingSystem.IsWindows();
    public uint RegisterClipboardFormat(string formatName) => Win32Api.RegisterClipboardFormatW(formatName);
    public bool IsClipboardFormatAvailable(uint formatId) => Win32Api.IsClipboardFormatAvailable(formatId);
    public bool OpenClipboard(nint ownerHwnd) => Win32Api.OpenClipboard(ownerHwnd);
    public bool CloseClipboard() => Win32Api.CloseClipboard();
    public bool EmptyClipboard() => Win32Api.EmptyClipboard();

    public bool TryReadRawFormat(uint formatId, int maxBytes, out byte[] rawBytes)
    {
        rawBytes = Array.Empty<byte>();
        var handle = Win32Api.GetClipboardData(formatId);
        if (handle == 0)
        {
            return false;
        }

        var rawSize = (ulong)Win32Api.GlobalSize(handle);
        if (rawSize == 0 || rawSize > (ulong)maxBytes)
        {
            return false;
        }

        var ptr = Win32Api.GlobalLock(handle);
        if (ptr == 0)
        {
            return false;
        }

        try
        {
            var raw = new byte[(int)rawSize];
            Marshal.Copy(ptr, raw, 0, raw.Length);
            rawBytes = raw;
            return true;
        }
        finally
        {
            Win32Api.GlobalUnlock(handle);
        }
    }

    public bool TrySetFormat(uint formatId, byte[] bytes)
    {
        var hMem = Win32Api.GlobalAlloc(Win32Api.GMEM_MOVEABLE, (nuint)bytes.Length);
        if (hMem == 0)
        {
            return false;
        }

        var ptr = Win32Api.GlobalLock(hMem);
        if (ptr == 0)
        {
            Win32Api.GlobalFree(hMem);
            return false;
        }

        try
        {
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
        }
        finally
        {
            Win32Api.GlobalUnlock(hMem);
        }

        if (Win32Api.SetClipboardData(formatId, hMem) == 0)
        {
            Win32Api.GlobalFree(hMem);
            return false;
        }

        return true;
    }

    public void Sleep(int milliseconds) => Thread.Sleep(milliseconds);
}

/// <summary>
/// Thin internal seam over HKCU Run and StartupApproved registry operations so WindowsStartupService
/// can be unit-tested deterministically without touching the developer or CI host registry.
/// </summary>
internal interface IWindowsStartupRegistryNative
{
    bool IsWindows { get; }
    string? CurrentProcessPath { get; }
    string? ReadRunCommand(string runKeyPath, string valueName);
    byte[]? ReadStartupApprovedBytes(string approvedKeyPath, string valueName);
    bool TryWriteRunCommand(string runKeyPath, string valueName, string command);
    void ResetStartupApprovedIfPresent(string approvedKeyPath, string valueName, byte[] enabledBytes);
    bool TryDeleteRunCommand(string runKeyPath, string valueName);
}

internal sealed class Win32StartupRegistryNative : IWindowsStartupRegistryNative
{
    public static readonly Win32StartupRegistryNative Instance = new();

    public bool IsWindows => OperatingSystem.IsWindows();
    public string? CurrentProcessPath => Environment.ProcessPath;

    public string? ReadRunCommand(string runKeyPath, string valueName)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        using var runKey = Registry.CurrentUser.OpenSubKey(runKeyPath, writable: false);
        return runKey?.GetValue(valueName) as string;
    }

    public byte[]? ReadStartupApprovedBytes(string approvedKeyPath, string valueName)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        using var approvedKey = Registry.CurrentUser.OpenSubKey(approvedKeyPath, writable: false);
        return approvedKey?.GetValue(valueName) as byte[];
    }

    public bool TryWriteRunCommand(string runKeyPath, string valueName, string command)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        using var key = Registry.CurrentUser.CreateSubKey(runKeyPath, writable: true);
        if (key is null)
        {
            return false;
        }

        key.SetValue(valueName, command);
        return true;
    }

    public void ResetStartupApprovedIfPresent(string approvedKeyPath, string valueName, byte[] enabledBytes)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var approvedKey = Registry.CurrentUser.OpenSubKey(approvedKeyPath, writable: true);
        if (approvedKey is not null && approvedKey.GetValue(valueName) is not null)
        {
            approvedKey.SetValue(valueName, enabledBytes, RegistryValueKind.Binary);
        }
    }

    public bool TryDeleteRunCommand(string runKeyPath, string valueName)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        using var key = Registry.CurrentUser.CreateSubKey(runKeyPath, writable: true);
        if (key is null)
        {
            return false;
        }

        key.DeleteValue(valueName, throwOnMissingValue: false);
        return true;
    }
}

/// <summary>
/// Shared message-thread invoker seam implemented by WindowsMessageWindow.
/// </summary>
internal interface IWindowsMessageInvoker
{
    T Invoke<T>(Func<nint, T> action);
    void Invoke(Action<nint> action);
}

/// <summary>
/// Thin internal seam over WindowsMessageWindow &amp; Win32 RegisterHotKey/UnregisterHotKey syscalls
/// so WindowsGlobalHotkeyService's ID allocation, rollback, prefix cleanup, and dispatch logic can be unit-tested.
/// </summary>
internal interface IWindowsHotkeyWindow : IWindowsMessageInvoker
{
    event EventHandler<int>? HotkeyTriggered;
}

internal interface IWindowsHotkeyNative
{
    bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint vk, out int lastWin32Error);
    bool UnregisterHotKey(nint hwnd, int id);
}

internal sealed class Win32HotkeyNative : IWindowsHotkeyNative
{
    public static readonly Win32HotkeyNative Instance = new();

    public bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint vk, out int lastWin32Error)
    {
        var ok = Win32Api.RegisterHotKey(hwnd, id, modifiers, vk);
        lastWin32Error = ok ? 0 : Marshal.GetLastWin32Error();
        return ok;
    }

    public bool UnregisterHotKey(nint hwnd, int id) => Win32Api.UnregisterHotKey(hwnd, id);
}

internal interface IWindowsClipboardMonitorWindow : IWindowsMessageInvoker
{
    event EventHandler? ClipboardUpdated;
}

internal interface IWindowsClipboardListenerNative
{
    bool AddClipboardFormatListener(nint hwnd, out int lastWin32Error);
    bool RemoveClipboardFormatListener(nint hwnd);
}

internal sealed class Win32ClipboardListenerNative : IWindowsClipboardListenerNative
{
    public static readonly Win32ClipboardListenerNative Instance = new();

    public bool AddClipboardFormatListener(nint hwnd, out int lastWin32Error)
    {
        var ok = Win32Api.AddClipboardFormatListener(hwnd);
        lastWin32Error = ok ? 0 : Marshal.GetLastWin32Error();
        return ok;
    }

    public bool RemoveClipboardFormatListener(nint hwnd) => Win32Api.RemoveClipboardFormatListener(hwnd);
}

internal interface IWindowsAccentColorNative
{
    bool IsWindows { get; }
    bool TryReadDwmColorValues(out object? accentColor, out object? colorizationColor);
}

internal sealed class Win32AccentColorNative : IWindowsAccentColorNative
{
    public static readonly Win32AccentColorNative Instance = new();

    public bool IsWindows => OperatingSystem.IsWindows();

    public bool TryReadDwmColorValues(out object? accentColor, out object? colorizationColor)
    {
        accentColor = null;
        colorizationColor = null;
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
        if (key is null)
        {
            return false;
        }

        accentColor = key.GetValue("AccentColor");
        colorizationColor = key.GetValue("ColorizationColor");
        return true;
    }
}

[StructLayout(LayoutKind.Sequential)]
internal struct DpapiDataBlob
{
    public int cbData;
    public IntPtr pbData;
}

internal interface IWindowsDpapiNative
{
    bool IsWindows { get; }
    bool CryptProtectData(ref DpapiDataBlob dataIn, ref DpapiDataBlob entropy, uint flags, out DpapiDataBlob dataOut, out int lastWin32Error);
    bool CryptUnprotectData(ref DpapiDataBlob dataIn, ref DpapiDataBlob entropy, uint flags, out DpapiDataBlob dataOut, out int lastWin32Error);
    void LocalFree(IntPtr hMem);
}

internal sealed class Win32DpapiNative : IWindowsDpapiNative
{
    public static readonly Win32DpapiNative Instance = new();

    public bool IsWindows => OperatingSystem.IsWindows();

    public bool CryptProtectData(ref DpapiDataBlob dataIn, ref DpapiDataBlob entropy, uint flags, out DpapiDataBlob dataOut, out int lastWin32Error)
    {
        var ok = CryptProtectDataNative(ref dataIn, null, ref entropy, IntPtr.Zero, IntPtr.Zero, flags, out dataOut);
        lastWin32Error = ok ? 0 : Marshal.GetLastWin32Error();
        return ok;
    }

    public bool CryptUnprotectData(ref DpapiDataBlob dataIn, ref DpapiDataBlob entropy, uint flags, out DpapiDataBlob dataOut, out int lastWin32Error)
    {
        var ok = CryptUnprotectDataNative(ref dataIn, IntPtr.Zero, ref entropy, IntPtr.Zero, IntPtr.Zero, flags, out dataOut);
        lastWin32Error = ok ? 0 : Marshal.GetLastWin32Error();
        return ok;
    }

    public void LocalFree(IntPtr hMem) => LocalFreeNative(hMem);

    [DllImport("crypt32.dll", EntryPoint = "CryptProtectData", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectDataNative(
        ref DpapiDataBlob pDataIn,
        string? szDataDescr,
        ref DpapiDataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DpapiDataBlob pDataOut);

    [DllImport("crypt32.dll", EntryPoint = "CryptUnprotectData", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectDataNative(
        ref DpapiDataBlob pDataIn,
        IntPtr ppszDataDescr,
        ref DpapiDataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DpapiDataBlob pDataOut);

    [DllImport("kernel32.dll", EntryPoint = "LocalFree", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr LocalFreeNative(IntPtr hMem);
}
