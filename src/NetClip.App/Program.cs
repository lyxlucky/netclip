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
        var logsDir = Path.Combine(SqliteConnectionFactory.GetDefaultDataDirectory(), "logs");
        using var logger = new RollingFileLogger(logsDir);
        App.StartupLogger = logger;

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
            logger.LogInfo("Program", $"Starting NetClip desktop application (OS={Environment.OSVersion}, .NET={Environment.Version}).");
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
