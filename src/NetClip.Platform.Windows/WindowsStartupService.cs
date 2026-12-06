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

    public static bool IsStartupApprovedDisabled(byte[]? rawBytes)
        => rawBytes is { Length: >= 1 } && (rawBytes[0] & 0x01) != 0;

    public static string? ExtractExecutablePathFromCommand(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return null;
        }

        var trimmed = command.Trim();
        if (trimmed.StartsWith('"'))
        {
            var endQuote = trimmed.IndexOf('"', 1);
            return endQuote > 1 ? trimmed[1..endQuote].Trim() : trimmed.Trim('"');
        }

        var firstSpace = trimmed.IndexOf(' ');
        return firstSpace > 0 ? trimmed[..firstSpace].Trim() : trimmed;
    }

    public StartupRegistrationState GetStartupState(string? executablePath = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            return StartupRegistrationState.Unsupported;
        }

        try
        {
            using var runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var rawCommand = runKey?.GetValue(ValueName) as string;
            if (string.IsNullOrWhiteSpace(rawCommand))
            {
                return StartupRegistrationState.Disabled;
            }

            try
            {
                using var approvedKey = Registry.CurrentUser.OpenSubKey(StartupApprovedRunKeyPath, writable: false);
                if (approvedKey?.GetValue(ValueName) is byte[] approvedBytes && IsStartupApprovedDisabled(approvedBytes))
                {
                    return StartupRegistrationState.DisabledByTaskManager;
                }
            }
            catch
            {
                // Ignore read issues on optional StartupApproved key
            }

            var registeredPath = ExtractExecutablePathFromCommand(rawCommand);
            var currentPath = executablePath ?? Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(registeredPath) &&
                !string.IsNullOrWhiteSpace(currentPath) &&
                !string.Equals(Path.GetFileName(currentPath), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var normRegistered = Path.GetFullPath(registeredPath);
                    var normCurrent = Path.GetFullPath(currentPath);
                    if (!string.Equals(normRegistered, normCurrent, StringComparison.OrdinalIgnoreCase))
                    {
                        return StartupRegistrationState.PathMismatch;
                    }
                }
                catch
                {
                    if (!string.Equals(registeredPath, currentPath, StringComparison.OrdinalIgnoreCase))
                    {
                        return StartupRegistrationState.PathMismatch;
                    }
                }
            }

            return StartupRegistrationState.Enabled;
        }
        catch (Exception ex)
        {
            _logger.WindowsStartupFailed(ex, enabled: true, "registry_query_exception");
            return StartupRegistrationState.Disabled;
        }
    }

    public bool SetLaunchAtStartup(bool enabled, string? executablePath = null)
        => SetLaunchAtStartup(enabled, startMinimized: false, executablePath);

    public bool SetLaunchAtStartup(bool enabled, bool startMinimized, string? executablePath = null)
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

                key.SetValue(ValueName, BuildRunCommand(path, startMinimized));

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

            _logger.WindowsStartupUpdated(enabled, startMinimized);
            return true;
        }
        catch (Exception ex)
        {
            _logger.WindowsStartupFailed(ex, enabled, "registry_exception");
            return false;
        }
    }
}
