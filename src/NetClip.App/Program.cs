using Avalonia;
using NetClip.App.Services;

namespace NetClip.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        using var instanceGuard = new SingleInstanceGuard();
        if (!instanceGuard.IsPrimaryInstance)
        {
            instanceGuard.SignalPrimaryInstance();
            return;
        }

        App.InstanceGuard = instanceGuard;

        BuildAvaloniaApp()
            .StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
