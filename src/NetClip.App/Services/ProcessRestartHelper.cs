using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using NetClip.Core.Localization;

namespace NetClip.App.Services;

/// <summary>
/// Coordinates clean single-instance process restarts and async-aware DI teardown so
/// exclusive resources (LAN Sync TCP/UDP listeners, Win32 global hotkeys, SQLite pools,
/// Serilog log handles, and the single-instance mutex) are fully released before the
/// restarted instance binds them.
/// </summary>
public static class ProcessRestartHelper
{
    public const string WaitPidArgument = "--wait-pid";
    public static readonly TimeSpan DefaultParentExitWaitTimeout = TimeSpan.FromSeconds(8);
    public static readonly TimeSpan DefaultServiceDisposeTimeout = TimeSpan.FromSeconds(5);

    public static ProcessStartInfo BuildRestartProcessStartInfo(string executablePath, int currentProcessId)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new ArgumentException("Executable path cannot be empty.", nameof(executablePath));
        }

        var workingDir = Path.GetDirectoryName(executablePath);
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = false,
            WorkingDirectory = string.IsNullOrWhiteSpace(workingDir) ? Environment.CurrentDirectory : workingDir
        };

        if (currentProcessId > 0)
        {
            startInfo.ArgumentList.Add(WaitPidArgument);
            startInfo.ArgumentList.Add(currentProcessId.ToString(CultureInfo.InvariantCulture));
        }

        return startInfo;
    }

    public static bool TryParseWaitPid(string[]? args, out int pid)
    {
        pid = 0;
        if (args is null || args.Length == 0)
        {
            return false;
        }

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.IsNullOrWhiteSpace(arg))
            {
                continue;
            }

            string? rawValue = null;
            if (arg.StartsWith(WaitPidArgument + "=", StringComparison.OrdinalIgnoreCase))
            {
                rawValue = arg[(WaitPidArgument.Length + 1)..];
            }
            else if (string.Equals(arg, WaitPidArgument, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                rawValue = args[i + 1];
            }

            if (rawValue is not null &&
                int.TryParse(rawValue.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
                parsed > 0 &&
                parsed != Environment.ProcessId)
            {
                pid = parsed;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// When launched via an in-app restart (<c>--wait-pid &lt;pid&gt;</c>), waits briefly for the
    /// exiting parent NetClip process to finish releasing OS handles before acquiring the
    /// single-instance mutex, opening exclusive log files, or binding LAN Sync ports.
    /// </summary>
    public static bool WaitForParentExitIfRequested(
        string[]? args,
        TimeSpan? timeout = null,
        string? expectedProcessName = null)
    {
        if (!TryParseWaitPid(args, out var waitPid))
        {
            return false;
        }

        var effectiveTimeout = timeout ?? DefaultParentExitWaitTimeout;
        var timeoutMs = (int)Math.Clamp(effectiveTimeout.TotalMilliseconds, 0, int.MaxValue);

        try
        {
            using var parent = Process.GetProcessById(waitPid);
            if (parent.HasExited)
            {
                return true;
            }

            var targetName = string.IsNullOrWhiteSpace(expectedProcessName)
                ? GetCurrentProcessNameSafe()
                : expectedProcessName.Trim();
            if (!string.IsNullOrWhiteSpace(targetName))
            {
                string parentName;
                try
                {
                    parentName = parent.ProcessName;
                }
                catch
                {
                    return true;
                }

                // Guard against OS PID reuse by verifying the process name matches
                if (!string.Equals(parentName, targetName, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return parent.WaitForExit(timeoutMs);
        }
        catch (ArgumentException)
        {
            // Parent already exited before GetProcessById was called
            return true;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Executes the deterministic restart handoff sequence:
    /// 1. Release exclusive hooks & network listeners (LAN Sync TCP/UDP, hotkeys, clipboard monitor, SQLite pools).
    /// 2. Spawn the replacement process.
    /// 3. Only after spawn succeeds, release the single-instance mutex and shut down the current process.
    /// 4. If spawning fails, invoke rollback so the running instance stays healthy.
    /// </summary>
    public static bool ExecuteRestart(
        Action releaseResourcesBeforeSpawn,
        Func<bool> startNewProcess,
        Action releaseSingleInstanceAndShutdown,
        Action<Exception>? onStartFailedRollback = null)
    {
        ArgumentNullException.ThrowIfNull(releaseResourcesBeforeSpawn);
        ArgumentNullException.ThrowIfNull(startNewProcess);
        ArgumentNullException.ThrowIfNull(releaseSingleInstanceAndShutdown);

        releaseResourcesBeforeSpawn();

        bool started;
        try
        {
            started = startNewProcess();
            if (!started)
            {
                throw new InvalidOperationException(Loc.T(LKeys.App_Restart_SpawnFailed));
            }
        }
        catch (Exception ex)
        {
            onStartFailedRollback?.Invoke(ex);
            return false;
        }

        releaseSingleInstanceAndShutdown();
        return true;
    }

    /// <summary>
    /// Safely disposes a DI <see cref="ServiceProvider"/> that contains <see cref="IAsyncDisposable"/>-only
    /// singletons (such as <c>LanSyncService</c>). Synchronous <see cref="ServiceProvider.Dispose"/> throws
    /// <see cref="InvalidOperationException"/> and aborts Avalonia shutdown before the message loop exits.
    /// </summary>
    public static Exception? DisposeServiceProviderSafely(
        ServiceProvider? serviceProvider,
        TimeSpan? timeout = null)
    {
        if (serviceProvider is null)
        {
            return null;
        }

        var effectiveTimeout = timeout ?? DefaultServiceDisposeTimeout;
        try
        {
            // Execute DisposeAsync on a thread-pool worker so it never deadlocks on a UI SynchronizationContext
            var disposeTask = Task.Run(async () => await serviceProvider.DisposeAsync().ConfigureAwait(false));
            disposeTask.Wait(effectiveTimeout);
            return null;
        }
        catch (AggregateException aggEx)
        {
            return aggEx.Flatten().InnerExceptions.FirstOrDefault() ?? aggEx;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    private static string GetCurrentProcessNameSafe()
    {
        try
        {
            using var current = Process.GetCurrentProcess();
            return current.ProcessName;
        }
        catch
        {
            return string.Empty;
        }
    }
}
