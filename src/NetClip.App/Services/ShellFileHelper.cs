using System.Diagnostics;
using NetClip.Core.Localization;

namespace NetClip.App.Services;

/// <summary>
/// Cross-platform helper to reveal a file or directory in the OS file manager
/// (e.g. explorer.exe /select,"path" on Windows).
/// </summary>
public static class ShellFileHelper
{
    private static readonly char[] UnsafePathControlChars = ['\0', '\r', '\n'];

    public static bool RevealInExplorer(string? path) => RevealInExplorer(path, out _);

    public static bool RevealInExplorer(string? path, out string? errorMessage)
    {
        if (!TryBuildRevealStartInfo(
                path,
                OperatingSystem.IsWindows(),
                OperatingSystem.IsMacOS(),
                out var startInfo,
                out errorMessage) || startInfo is null)
        {
            return false;
        }

        try
        {
            Process.Start(startInfo);
            return true;
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger(nameof(ShellFileHelper)).ShellOperationFailed(ex, "RevealInExplorer", ex.Message);
            errorMessage = Loc.F(LKeys.Shell_RevealFailed, ex.Message);
            return false;
        }
    }

    public static bool OpenDirectory(string directoryPath) => OpenDirectory(directoryPath, out _);

    public static bool OpenDirectory(string directoryPath, out string? errorMessage)
    {
        if (!TryBuildOpenDirectoryStartInfo(
                directoryPath,
                OperatingSystem.IsWindows(),
                OperatingSystem.IsMacOS(),
                out var startInfo,
                out errorMessage) || startInfo is null)
        {
            return false;
        }

        try
        {
            Process.Start(startInfo);
            return true;
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger(nameof(ShellFileHelper)).ShellOperationFailed(ex, "OpenDirectory", ex.Message);
            errorMessage = Loc.F(LKeys.Shell_OpenDirFailed, ex.Message);
            return false;
        }
    }

    internal static bool TryBuildRevealStartInfo(
        string? path,
        bool isWindows,
        bool isMacOs,
        out ProcessStartInfo? startInfo,
        out string? errorMessage)
    {
        startInfo = null;
        errorMessage = null;

        if (!TryNormalizeLocalPath(path, out var fullPath, out errorMessage))
        {
            return false;
        }

        var existsAsFile = File.Exists(fullPath);
        var existsAsDir = Directory.Exists(fullPath);

        if (!existsAsFile && !existsAsDir)
        {
            var parent = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
            {
                return TryBuildOpenDirectoryStartInfo(parent, isWindows, isMacOs, out startInfo, out errorMessage);
            }

            errorMessage = Loc.T(LKeys.Shell_PathMissing);
            return false;
        }

        if (isWindows)
        {
            // explorer.exe /select,"path" parses raw command-line quotes; reject embedded quotes defensively
            if (fullPath.Contains('"'))
            {
                errorMessage = Loc.T(LKeys.Shell_PathMissing);
                return false;
            }

            startInfo = new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{fullPath}\"",
                UseShellExecute = true
            };
            return true;
        }

        if (isMacOs)
        {
            var macPsi = new ProcessStartInfo
            {
                FileName = "open",
                UseShellExecute = false
            };
            macPsi.ArgumentList.Add("-R");
            macPsi.ArgumentList.Add(fullPath);
            startInfo = macPsi;
            return true;
        }

        var targetDir = existsAsDir ? fullPath : (Path.GetDirectoryName(fullPath) ?? fullPath);
        var linuxPsi = new ProcessStartInfo
        {
            FileName = "xdg-open",
            UseShellExecute = false
        };
        linuxPsi.ArgumentList.Add(targetDir);
        startInfo = linuxPsi;
        return true;
    }

    internal static bool TryBuildOpenDirectoryStartInfo(
        string? directoryPath,
        bool isWindows,
        bool isMacOs,
        out ProcessStartInfo? startInfo,
        out string? errorMessage)
    {
        startInfo = null;
        errorMessage = null;

        if (!TryNormalizeLocalPath(directoryPath, out var fullDir, out errorMessage))
        {
            return false;
        }

        if (!Directory.Exists(fullDir))
        {
            errorMessage = Loc.T(LKeys.Shell_PathMissing);
            return false;
        }

        var psi = new ProcessStartInfo
        {
            FileName = isWindows ? "explorer.exe" : (isMacOs ? "open" : "xdg-open"),
            UseShellExecute = false
        };
        psi.ArgumentList.Add(fullDir);
        startInfo = psi;
        return true;
    }

    private static bool TryNormalizeLocalPath(string? rawPath, out string fullPath, out string? errorMessage)
    {
        fullPath = string.Empty;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(rawPath))
        {
            errorMessage = Loc.T(LKeys.Shell_EmptyPath);
            return false;
        }

        if (rawPath.IndexOfAny(UnsafePathControlChars) >= 0)
        {
            errorMessage = Loc.T(LKeys.Shell_PathMissing);
            return false;
        }

        try
        {
            fullPath = Path.GetFullPath(rawPath.Trim());
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            errorMessage = Loc.F(LKeys.Shell_RevealFailed, ex.Message);
            return false;
        }
    }

    public static bool OpenExternalUrl(string? url) => OpenExternalUrl(url, out _);

    public static bool OpenExternalUrl(string? url, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            errorMessage = Loc.T(LKeys.Shell_InvalidUrl);
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = uri.AbsoluteUri,
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger(nameof(ShellFileHelper)).ShellOperationFailed(ex, "OpenExternalUrl", ex.Message);
            errorMessage = Loc.F(LKeys.Shell_OpenUrlFailed, ex.Message);
            return false;
        }
    }
}
