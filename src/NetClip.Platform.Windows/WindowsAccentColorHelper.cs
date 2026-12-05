using Microsoft.Win32;

namespace NetClip.Platform.Windows;

/// <summary>
/// Reads the active Windows 11 DWM Accent Color so Settings -> Appearance ("自动同步 Windows 系统强调色")
/// can match the user's OS color palette in real time.
/// </summary>
public static class WindowsAccentColorHelper
{
    public static string? TryGetSystemAccentColorHex()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            var raw = key?.GetValue("AccentColor") ?? key?.GetValue("ColorizationColor");
            if (raw is int signed)
            {
                var abgr = unchecked((uint)signed);
                // DWM AccentColor is stored as 0xAABBGGRR
                var r = (byte)(abgr & 0xFF);
                var g = (byte)((abgr >> 8) & 0xFF);
                var b = (byte)((abgr >> 16) & 0xFF);
                return $"#{r:X2}{g:X2}{b:X2}";
            }
        }
        catch
        {
            // Ignore registry access failures
        }

        return null;
    }
}
