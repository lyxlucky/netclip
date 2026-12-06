using Avalonia;
using Avalonia.Headless;
using NetClip.Tests.Ui;

[assembly: AvaloniaTestApplication(typeof(HeadlessTestAppBuilder))]

namespace NetClip.Tests.Ui;

public sealed class HeadlessTestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<HeadlessTestApp>()
            .WithInterFont()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions
            {
                UseHeadlessDrawing = false
            });
}
