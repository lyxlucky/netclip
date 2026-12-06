using System.Diagnostics;
using Avalonia;
using Avalonia.Logging;
using Microsoft.Extensions.Logging;
using NetClip.App.Services;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Logging;

namespace NetClip.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var startedAt = Stopwatch.GetTimestamp();
        Loc.ApplyLanguage(AppLanguage.Auto);
        ProcessRestartHelper.WaitForParentExitIfRequested(args);
        var storagePaths = StoragePathResolver.Resolve();
        var loggingOptions = NetClipLoggingHost.ParseBootstrapOptions(args);
        using var loggingRuntime = NetClipLoggingHost.Initialize(storagePaths, loggingOptions);

        AppLoggerHub.Configure(loggingRuntime.LoggerFactory);
        Logger.Sink = new AvaloniaLoggingBridge(loggingRuntime.LoggerFactory);

        App.LoggingRuntime = loggingRuntime;
        App.ResolvedStoragePaths = storagePaths;
        App.StartMinimizedRequested = args.Any(a =>
            string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "/minimized", StringComparison.OrdinalIgnoreCase));

        var programLogger = loggingRuntime.CreateLogger("NetClip.App.Program");
        var domainLogger = loggingRuntime.CreateLogger("AppDomain");
        var taskLogger = loggingRuntime.CreateLogger("TaskScheduler");

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var ex = e.ExceptionObject as Exception;
            domainLogger.LogCritical(
                new EventId(1090, "UnhandledAppDomainException"),
                ex,
                "Unhandled AppDomain exception (IsTerminating={IsTerminating}, ExceptionType={ExceptionType}).",
                e.IsTerminating,
                e.ExceptionObject?.GetType().FullName ?? "null");
            if (e.IsTerminating)
            {
                loggingRuntime.Dispose();
            }
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            taskLogger.LogError(
                new EventId(1091, "UnobservedTaskException"),
                e.Exception,
                "Unobserved task exception caught.");
            e.SetObserved();
        };

        using var instanceGuard = new SingleInstanceGuard(loggingRuntime.CreateLogger<SingleInstanceGuard>());
        if (!instanceGuard.IsPrimaryInstance)
        {
            programLogger.LogInformation(
                new EventId(1002, "SecondaryInstanceExit"),
                "Secondary instance detected (Pid={Pid}); signaling primary instance and exiting.",
                Environment.ProcessId);
            instanceGuard.SignalPrimaryInstance();
            return;
        }

        App.InstanceGuard = instanceGuard;

        try
        {
            programLogger.LogInformation(
                new EventId(1001, "ApplicationStarting"),
                "Starting NetClip desktop application (OS={OsVersion}, .NET={DotNetVersion}, Portable={IsPortable}, LogLevel={LogLevel}, LevelSource={LevelSource}, StartMinimized={StartMinimized}, DB={DbPath}).",
                Environment.OSVersion.ToString(),
                Environment.Version.ToString(),
                storagePaths.IsPortableMode,
                loggingRuntime.EffectiveLevel,
                loggingRuntime.EffectiveLevelSource,
                App.StartMinimizedRequested,
                storagePaths.DatabasePath);

            BuildAvaloniaApp()
                .StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            programLogger.LogCritical(
                new EventId(1090, "DesktopLifetimeFatal"),
                ex,
                "Fatal exception in Avalonia desktop lifetime.");
            throw;
        }
        finally
        {
            var uptimeSec = Stopwatch.GetElapsedTime(startedAt).TotalSeconds;
            programLogger.LogInformation(
                new EventId(1009, "ApplicationExiting"),
                "NetClip process exiting (UptimeSec={UptimeSec:F1}, DroppedLogEvents={DroppedCount}).",
                uptimeSec,
                loggingRuntime.DroppedEventCount);
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont();
}
