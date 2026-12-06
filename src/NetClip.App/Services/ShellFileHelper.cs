using System.Diagnostics;

namespace NetClip.App.Services;

/// <summary>
/// Cross-platform helper to reveal a file or directory in the OS file manager
/// (e.g. explorer.exe /select,"path" on Windows).
/// </summary>
public static class ShellFileHelper
{
    public static bool RevealInExplorer(string? path) => RevealInExplorer(path, out _);

    public static bool RevealInExplorer(string? path, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            errorMessage = "文件路径为空";
            return false;
        }

        var fullPath = Path.GetFullPath(path);
        var existsAsFile = File.Exists(fullPath);
        var existsAsDir = Directory.Exists(fullPath);

        if (!existsAsFile && !existsAsDir)
        {
            var parent = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
            {
                return OpenDirectory(parent, out errorMessage);
            }

            errorMessage = "文件或目录已不存在";
            return false;
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{fullPath}\"",
                    UseShellExecute = true
                });
                return true;
            }

            if (OperatingSystem.IsMacOS())
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "open",
                    Arguments = $"-R \"{fullPath}\"",
                    UseShellExecute = false
                });
                return true;
            }

            var targetDir = existsAsDir ? fullPath : (Path.GetDirectoryName(fullPath) ?? fullPath);
            Process.Start(new ProcessStartInfo
            {
                FileName = "xdg-open",
                Arguments = $"\"{targetDir}\"",
                UseShellExecute = false
            });
            return true;
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger(nameof(ShellFileHelper)).ShellOperationFailed(ex, "RevealInExplorer", ex.Message);
            errorMessage = $"无法打开资源管理器：{ex.Message}";
            return false;
        }
    }

    public static bool OpenDirectory(string directoryPath) => OpenDirectory(directoryPath, out _);

    public static bool OpenDirectory(string directoryPath, out string? errorMessage)
    {
        errorMessage = null;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = OperatingSystem.IsWindows() ? "explorer.exe" : (OperatingSystem.IsMacOS() ? "open" : "xdg-open"),
                Arguments = $"\"{directoryPath}\"",
                UseShellExecute = OperatingSystem.IsWindows()
            });
            return true;
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger(nameof(ShellFileHelper)).ShellOperationFailed(ex, "OpenDirectory", ex.Message);
            errorMessage = $"无法打开目录：{ex.Message}";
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
            errorMessage = "无效的网页链接地址";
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
            errorMessage = $"无法打开链接：{ex.Message}";
            return false;
        }
    }
}
