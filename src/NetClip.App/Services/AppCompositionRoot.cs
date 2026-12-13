using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetClip.App.Services.Latex;
using NetClip.Core.Abstractions;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Logging;
using NetClip.Infrastructure.Ocr;
using NetClip.Infrastructure.Storage;
using NetClip.Infrastructure.Sync;
using NetClip.Infrastructure.Updates;
using NetClip.Infrastructure.UrlPreview;
using NetClip.Platform.Windows;
using Serilog;
using SkiaSharp;

namespace NetClip.App.Services;

/// <summary>
/// Composition root for NetClip desktop services.
/// Extracted from App.axaml.cs so DI wiring (both Windows and cross-platform fallback graphs)
/// can be verified by automated integration tests without spinning up a live desktop lifetime.
/// </summary>
public static class AppCompositionRoot
{
    public static ServiceProvider BuildServiceProvider(
        ResolvedStoragePaths storagePaths,
        NetClipLoggingRuntime loggingRuntime,
        bool? useWindowsPlatform = null,
        Func<byte[], (byte[] PngBytes, int Width, int Height)?>? bmpToPngConverter = null,
        Action<IServiceCollection>? configureOverrides = null)
    {
        ArgumentNullException.ThrowIfNull(storagePaths);
        ArgumentNullException.ThrowIfNull(loggingRuntime);

        var services = new ServiceCollection();
        ConfigureServices(
            services,
            storagePaths,
            loggingRuntime,
            useWindowsPlatform ?? OperatingSystem.IsWindows(),
            bmpToPngConverter ?? ConvertBmpBytesToPng);

        configureOverrides?.Invoke(services);
        return services.BuildServiceProvider();
    }

    public static void ConfigureServices(
        IServiceCollection services,
        ResolvedStoragePaths storagePaths,
        NetClipLoggingRuntime loggingRuntime,
        bool useWindowsPlatform,
        Func<byte[], (byte[] PngBytes, int Width, int Height)?>? bmpToPngConverter = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(storagePaths);
        ArgumentNullException.ThrowIfNull(loggingRuntime);

        var converter = bmpToPngConverter ?? ConvertBmpBytesToPng;

        services.AddSingleton<ILoggingControlService>(loggingRuntime);
        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.SetMinimumLevel(LogLevel.Trace);
            builder.AddSerilog(loggingRuntime.RootSerilogLogger, dispose: false);
        });

        services.AddSingleton(storagePaths);
        services.AddSingleton(sp => new SqliteConnectionFactory(
            storagePaths.DatabasePath,
            pooling: true,
            logger: sp.GetRequiredService<ILogger<SqliteConnectionFactory>>()));
        services.AddSingleton<IClipboardRepository, SqliteClipboardRepository>();
        services.AddSingleton<ISettingsRepository, SqliteSettingsRepository>();
        services.AddSingleton<ILanPeerRepository, SqliteLanPeerRepository>();
        services.AddSingleton<IUrlPreviewRepository, SqliteUrlPreviewRepository>();
        services.AddSingleton<IImageStorageService>(sp => new LocalImageStorageService(
            storagePaths.ImagesDirectory,
            sp.GetRequiredService<ILogger<LocalImageStorageService>>()));
        services.AddSingleton<IDataTransferService, DataTransferService>();
        services.AddSingleton<IUserErrorMessageMapper>(UserErrorMessageMapper.Default);
        services.AddSingleton<IClipDisplayFormatter>(ClipDisplayFormatter.Default);
        services.AddSingleton<GitHubUpdateCheckService>(sp => new GitHubUpdateCheckService(
            logger: sp.GetRequiredService<ILogger<GitHubUpdateCheckService>>(),
            updatesStagingDirectory: Path.Combine(storagePaths.StoragePointerDirectory ?? storagePaths.DataDirectory, "updates"),
            errorMapper: sp.GetRequiredService<IUserErrorMessageMapper>()));
        services.AddSingleton<IAppUpdateService>(sp => sp.GetRequiredService<GitHubUpdateCheckService>());
        services.AddSingleton<IUpdateCheckService>(sp => sp.GetRequiredService<GitHubUpdateCheckService>());
        services.AddSingleton<ILatexRenderService, SkiaLatexRenderer>();
        services.AddSingleton<AsyncLatexRenderCache>();

        if (useWindowsPlatform)
        {
            services.AddSingleton<WindowsMediaOcrService>();
            services.AddSingleton<ISecretProtector, WindowsDpapiSecretProtector>();
            services.AddSingleton<WindowsMessageWindow>();
            services.AddSingleton<WindowsClipboardGateway>(sp => new WindowsClipboardGateway(
                sp.GetRequiredService<WindowsMessageWindow>(),
                bmpToPngConverter: converter,
                pngToDibConverter: SkiaLatexRenderer.ConvertPngToDib,
                logger: sp.GetRequiredService<ILogger<WindowsClipboardGateway>>()));
            services.AddSingleton<IClipboardGateway>(sp => sp.GetRequiredService<WindowsClipboardGateway>());
            services.AddSingleton<IClipboardMonitor>(sp => new WindowsClipboardMonitor(
                sp.GetRequiredService<WindowsMessageWindow>(),
                sp.GetRequiredService<WindowsClipboardGateway>().IsSelfWrittenSequence,
                sp.GetRequiredService<ILogger<WindowsClipboardMonitor>>()));
            services.AddSingleton<IClipboardPrivacyInspector, WindowsClipboardPrivacyInspector>();
            services.AddSingleton<IRichClipboardFormatService, WindowsRichClipboardFormatService>();
            services.AddSingleton<IGlobalHotkeyService, WindowsGlobalHotkeyService>();
            services.AddSingleton<IForegroundWindowService>(sp =>
                new WindowsForegroundWindowService(
                    sp.GetRequiredService<WindowsMessageWindow>(),
                    sp.GetRequiredService<ILogger<WindowsForegroundWindowService>>()));
            services.AddSingleton<IStartupRegistrationService, WindowsStartupService>();
        }
        else
        {
            services.AddSingleton<ISecretProtector>(NullSecretProtector.Instance);
            services.AddSingleton<AvaloniaClipboardGateway>();
            services.AddSingleton<IClipboardGateway>(sp => sp.GetRequiredService<AvaloniaClipboardGateway>());
            services.AddSingleton<IClipboardMonitor>(_ => new PollingClipboardMonitor());
            services.AddSingleton<IClipboardPrivacyInspector>(NullClipboardPrivacyInspector.Instance);
            services.AddSingleton<IRichClipboardFormatService>(NullRichClipboardFormatService.Instance);
            services.AddSingleton<IGlobalHotkeyService, NoOpGlobalHotkeyService>();
            services.AddSingleton<IForegroundWindowService, NoOpForegroundWindowService>();
            services.AddSingleton<IStartupRegistrationService, NoOpStartupRegistrationService>();
        }

        services.AddSingleton<IClipboardHistoryService, ClipboardHistoryService>();
        services.AddSingleton<IUrlPreviewService>(sp => new UrlPreviewService(
            sp.GetRequiredService<IUrlPreviewRepository>(),
            () => sp.GetRequiredService<IClipboardHistoryService>().CurrentSettings,
            storagePaths.UrlPreviewCacheDirectory,
            sp.GetRequiredService<ILogger<UrlPreviewService>>()));
        services.AddSingleton<HttpClient>(_ => new HttpClient(new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AutomaticDecompression = System.Net.DecompressionMethods.All
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
        });
        services.AddSingleton<IOcrProvider>(sp => new BaiduOcrProvider(
            sp.GetRequiredService<HttpClient>(),
            logger: sp.GetRequiredService<ILogger<BaiduOcrProvider>>()));
        services.AddSingleton<IOcrProvider>(sp => new TencentOcrProvider(
            sp.GetRequiredService<HttpClient>(),
            logger: sp.GetRequiredService<ILogger<TencentOcrProvider>>()));
        services.AddSingleton<IOcrProvider>(sp => new AliyunOcrProvider(
            sp.GetRequiredService<HttpClient>(),
            logger: sp.GetRequiredService<ILogger<AliyunOcrProvider>>()));
        services.AddSingleton<IOcrManagerService>(sp => new OcrRouterService(
            () => sp.GetRequiredService<IClipboardHistoryService>().CurrentSettings,
            useWindowsPlatform
                ? sp.GetRequiredService<WindowsMediaOcrService>()
                : PluggablePlaceholderOcrService.Instance,
            sp.GetServices<IOcrProvider>(),
            sp.GetRequiredService<ILogger<OcrRouterService>>()));
        services.AddSingleton<IOcrService>(sp => sp.GetRequiredService<IOcrManagerService>());
        services.AddSingleton<ILanSyncService, LanSyncService>();
        services.AddSingleton<PasteExecutionCoordinator>();
        services.AddSingleton<GlobalHotkeyOrchestrator>();
    }

    public static (byte[] PngBytes, int Width, int Height)? ConvertBmpBytesToPng(byte[] bmpBytes)
    {
        if (bmpBytes is null || bmpBytes.Length == 0)
        {
            return null;
        }

        try
        {
            using var bitmap = SKBitmap.Decode(bmpBytes);
            if (bitmap is null || bitmap.Width <= 0 || bitmap.Height <= 0)
            {
                return null;
            }

            using var image = SKImage.FromBitmap(bitmap);
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            if (encoded is null)
            {
                return null;
            }

            var png = encoded.ToArray();
            return png.Length > 0 ? (png, bitmap.Width, bitmap.Height) : null;
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<App>().BmpToPngConversionFailed(ex, bmpBytes.Length);
            return null;
        }
    }
}
