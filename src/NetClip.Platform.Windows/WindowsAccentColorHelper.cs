using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using NetClip.Platform.Windows.Logging;

namespace NetClip.Platform.Windows;

/// <summary>
/// Reads the active Windows 11 DWM Accent Color so Settings -> Appearance ("自动同步 Windows 系统强调色")
/// can match the user's OS color palette.
/// </summary>
public static class WindowsAccentColorHelper
{
    public static string? TryGetSystemAccentColorHex(ILogger? logger = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (key is null)
            {
                return null;
            }

            // DWM AccentColor is stored as 0xAABBGGRR (ABGR)
            if (key.GetValue("AccentColor") is int accentSigned)
            {
                return DecodeAbgrToHex(unchecked((uint)accentSigned));
            }

            // DWM ColorizationColor fallback is stored as 0xAARRGGBB (ARGB)
            if (key.GetValue("ColorizationColor") is int colorizationSigned)
            {
                return DecodeArgbToHex(unchecked((uint)colorizationSigned));
            }
        }
        catch (Exception ex)
        {
            (logger ?? NullLogger.Instance).WindowsAccentColorReadFailed(ex.Message);
        }

        return null;
    }

    public static string DecodeAbgrToHex(uint abgr)
    {
        var r = (byte)(abgr & 0xFF);
        var g = (byte)((abgr >> 8) & 0xFF);
        var b = (byte)((abgr >> 16) & 0xFF);
        return $"#{r:X2}{g:X2}{b:X2}";
    }

    public static string DecodeArgbToHex(uint argb)
    {
        var r = (byte)((argb >> 16) & 0xFF);
        var g = (byte)((argb >> 8) & 0xFF);
        var b = (byte)(argb & 0xFF);
        return $"#{r:X2}{g:X2}{b:X2}";
    }
}
