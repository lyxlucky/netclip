using System.Runtime.InteropServices;

namespace NetClip.Tests.E2E.Harness;

/// <summary>
/// Minimal Win32 Unicode text clipboard helper for E2E clipboard-capture verification.
/// Always runs clipboard operations safely with retry to tolerate concurrent clipboard watchers.
/// </summary>
internal static partial class WindowsClipboardTestHelper
{
    private const uint CfUnicodeText = 13;
    private const uint GmemMoveable = 0x0002;

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenClipboard(nint hWndNewOwner);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseClipboard();

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EmptyClipboard();

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint SetClipboardData(uint uFormat, nint hMem);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint GetClipboardData(uint uFormat);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsClipboardFormatAvailable(uint format);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GlobalAlloc(uint uFlags, nuint dwBytes);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GlobalLock(nint hMem);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalUnlock(nint hMem);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GlobalFree(nint hMem);

    public static string? TryGetUnicodeText()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            if (!OpenClipboard(nint.Zero))
            {
                Thread.Sleep(25);
                continue;
            }

            try
            {
                if (!IsClipboardFormatAvailable(CfUnicodeText))
                {
                    return null;
                }

                var handle = GetClipboardData(CfUnicodeText);
                if (handle == nint.Zero)
                {
                    return null;
                }

                var ptr = GlobalLock(handle);
                if (ptr == nint.Zero)
                {
                    return null;
                }

                try
                {
                    return Marshal.PtrToStringUni(ptr);
                }
                finally
                {
                    GlobalUnlock(handle);
                }
            }
            finally
            {
                CloseClipboard();
            }
        }

        return null;
    }

    public static bool TrySetUnicodeText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        for (var attempt = 0; attempt < 15; attempt++)
        {
            if (!OpenClipboard(nint.Zero))
            {
                Thread.Sleep(30);
                continue;
            }

            try
            {
                if (!EmptyClipboard())
                {
                    continue;
                }

                var chars = text.ToCharArray();
                var byteCount = (nuint)((chars.Length + 1) * sizeof(char));
                var hGlobal = GlobalAlloc(GmemMoveable, byteCount);
                if (hGlobal == nint.Zero)
                {
                    continue;
                }

                var ptr = GlobalLock(hGlobal);
                if (ptr == nint.Zero)
                {
                    GlobalFree(hGlobal);
                    continue;
                }

                try
                {
                    Marshal.Copy(chars, 0, ptr, chars.Length);
                    Marshal.WriteInt16(ptr, chars.Length * sizeof(char), 0);
                }
                finally
                {
                    GlobalUnlock(hGlobal);
                }

                if (SetClipboardData(CfUnicodeText, hGlobal) == nint.Zero)
                {
                    GlobalFree(hGlobal);
                    continue;
                }

                return true;
            }
            finally
            {
                CloseClipboard();
            }
        }

        return false;
    }
}
