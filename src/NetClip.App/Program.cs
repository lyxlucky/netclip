using Avalonia;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Logging;

namespace NetClip.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var storagePaths = StoragePathResolver.Resolve();
        using var logger = new RollingFileLogger(storagePaths.LogsDirectory);
        App.StartupLogger = logger;
        App.ResolvedStoragePaths = storagePaths;
        App.StartMinimizedRequested = args.Any(a =>
            string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "/minimized", StringComparison.OrdinalIgnoreCase));

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var ex = e.ExceptionObject as Exception;
            logger.LogFatal(
                "AppDomain",
                $"Unhandled AppDomain exception (IsTerminating={e.IsTerminating}, Object={e.ExceptionObject?.GetType().FullName ?? "null"})",
                ex);
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            logger.LogError("TaskScheduler", "Unobserved task exception caught.", e.Exception);
            e.SetObserved();
        };

        using var instanceGuard = new SingleInstanceGuard();
        if (!instanceGuard.IsPrimaryInstance)
        {
            logger.LogInfo("Program", "Secondary instance detected; signaling primary instance and exiting.");
            instanceGuard.SignalPrimaryInstance();
            return;
        }

        App.InstanceGuard = instanceGuard;

        try
        {
            logger.LogInfo(
                "Program",
                $"Starting NetClip desktop application (OS={Environment.OSVersion}, .NET={Environment.Version}, Portable={storagePaths.IsPortableMode}, DB='{storagePaths.DatabasePath}').");
            BuildAvaloniaApp()
                .StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            logger.LogFatal("Program", "Fatal exception in Avalonia desktop lifetime.", ex);
            throw;
        }
        finally
        {
            logger.LogInfo("Program", "NetClip process exiting.");
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
