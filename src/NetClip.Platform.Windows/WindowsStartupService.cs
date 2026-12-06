using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using NetClip.Core.Abstractions;
using NetClip.Platform.Windows.Logging;

namespace NetClip.Platform.Windows;

public sealed class WindowsStartupService : IStartupRegistrationService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupApprovedRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ValueName = "NetClip";

    // Standard Windows 10/11 StartupApproved "Enabled" 12-byte marker
    private static readonly byte[] StartupApprovedEnabledBytes =
        [0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];

    public const string MinimizedArgument = "--minimized";

    private readonly ILogger<WindowsStartupService> _logger;

    public WindowsStartupService(ILogger<WindowsStartupService>? logger = null)
    {
        _logger = logger ?? NullLogger<WindowsStartupService>.Instance;
    }

    public static string BuildRunCommand(string executablePath, bool startMinimized = true)
        => startMinimized ? $"\"{executablePath}\" {MinimizedArgument}" : $"\"{executablePath}\"";

    public bool SetLaunchAtStartup(bool enabled, string? executablePath = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                _logger.WindowsStartupFailed(null, enabled, "registry_run_key_null");
                return false;
            }

            if (enabled)
            {
                var path = executablePath ?? Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(path))
                {
                    _logger.WindowsStartupFailed(null, enabled, "empty_executable_path");
                    return false;
                }

                // Never register bare dotnet.exe host without DLL arguments
                if (string.Equals(Path.GetFileName(path), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
                {
                    _logger.WindowsStartupFailed(null, enabled, "refused_dotnet_host_path");
                    return false;
                }

                key.SetValue(ValueName, BuildRunCommand(path, startMinimized: true));

                // Ensure Windows 11 Task Manager "StartupApproved" flag is reset to Enabled
                try
                {
                    using var approvedKey = Registry.CurrentUser.OpenSubKey(StartupApprovedRunKeyPath, writable: true);
                    if (approvedKey is not null && approvedKey.GetValue(ValueName) is not null)
                    {
                        approvedKey.SetValue(ValueName, StartupApprovedEnabledBytes, RegistryValueKind.Binary);
                    }
                }
                catch (Exception ex)
                {
                    _logger.WindowsStartupFailed(ex, enabled, "startup_approved_key_write_failed");
                }
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }

            _logger.WindowsStartupUpdated(enabled, startMinimized: true);
            return true;
        }
        catch (Exception ex)
        {
            _logger.WindowsStartupFailed(ex, enabled, "registry_exception");
            return false;
        }
    }
}
