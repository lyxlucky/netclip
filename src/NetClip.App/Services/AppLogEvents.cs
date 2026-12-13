using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace NetClip.App.Services;

/// <summary>
/// Lightweight ambient logger factory accessor for Avalonia Views and static UI helpers
/// that are instantiated outside constructor DI. Configured once during startup.
/// </summary>
public static class AppLoggerHub
{
    private static ILoggerFactory _factory = NullLoggerFactory.Instance;

    public static void Configure(ILoggerFactory? factory)
        => _factory = factory ?? NullLoggerFactory.Instance;

    public static ILogger<T> CreateLogger<T>() => _factory.CreateLogger<T>();

    public static ILogger CreateLogger(string categoryName) => _factory.CreateLogger(categoryName);
}

/// <summary>
/// Source-generated structured log definitions for NetClip.App lifecycle,
/// UI commands/windows, AsyncBitmapCache, Shell helpers, and global error handlers (EventIds 1000–1099, 7000–7099).
/// </summary>
internal static partial class AppLogEvents
{
    public const double SlowBitmapDecodeThresholdMs = 100.0;

    // --- 1000-1099: Lifecycle & Global Error Boundaries ---
    [LoggerMessage(EventId = 1003, Level = LogLevel.Warning,
        Message = "Failed to signal primary NetClip instance via EventWaitHandle.")]
    public static partial void SingleInstanceSignalFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1004, Level = LogLevel.Information,
        Message = "Primary instance received activation signal from secondary process.")]
    public static partial void SingleInstanceActivationReceived(this ILogger logger);

    [LoggerMessage(EventId = 1010, Level = LogLevel.Information,
        Message = "Bootstrap complete (TotalMs={TotalMs:F1}, HistoryInitMs={HistoryInitMs:F1}, LanStartMs={LanStartMs:F1}, HotkeySyncMs={HotkeySyncMs:F1}, StartMinimized={StartMinimized}, OnboardingRequired={OnboardingRequired}, Db={DbFile}).")]
    public static partial void BootstrapCompleted(this ILogger logger, double totalMs, double historyInitMs, double lanStartMs, double hotkeySyncMs, bool startMinimized, bool onboardingRequired, string dbFile);

    [LoggerMessage(EventId = 1011, Level = LogLevel.Information,
        Message = "Starting minimized to system tray.")]
    public static partial void StartingMinimizedToTray(this ILogger logger);

    [LoggerMessage(EventId = 1012, Level = LogLevel.Critical,
        Message = "Application bootstrap failed.")]
    public static partial void BootstrapFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1020, Level = LogLevel.Information,
        Message = "Shutdown requested; releasing services, windows, and native hooks.")]
    public static partial void ShutdownRequested(this ILogger logger);

    [LoggerMessage(EventId = 1021, Level = LogLevel.Debug,
        Message = "Startup orphan image cleanup ended with exception: {ErrorMessage}.")]
    public static partial void StartupOrphanCleanupError(this ILogger logger, string errorMessage);

    [LoggerMessage(EventId = 1022, Level = LogLevel.Warning,
        Message = "Error while stopping LAN sync during application shutdown.")]
    public static partial void ShutdownLanStopFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1025, Level = LogLevel.Information,
        Message = "Launching verified Inno Setup updater '{InstallerFileName}' and exiting for in-place upgrade.")]
    public static partial void LaunchingUpdateInstaller(this ILogger logger, string installerFileName);

    [LoggerMessage(EventId = 1026, Level = LogLevel.Warning,
        Message = "Failed to launch update installer '{InstallerFileName}': {ErrorMessage}.")]
    public static partial void LaunchUpdateInstallerFailed(this ILogger logger, Exception? exception, string installerFileName, string errorMessage);

    [LoggerMessage(EventId = 1027, Level = LogLevel.Debug,
        Message = "Background startup update check finished with error: {ErrorMessage}.")]
    public static partial void StartupUpdateCheckError(this ILogger logger, string errorMessage);

    [LoggerMessage(EventId = 1030, Level = LogLevel.Debug,
        Message = "Dispatching global hotkey action '{ActionId}' (TargetProcess={TargetProcess}).")]
    public static partial void HotkeyActionDispatched(this ILogger logger, string actionId, string targetProcess);

    [LoggerMessage(EventId = 1031, Level = LogLevel.Warning,
        Message = "Auto-writing received LAN clip #{EntryId} to system clipboard failed: {ErrorMessage}.")]
    public static partial void LanAutoClipboardWriteFailed(this ILogger logger, long entryId, string errorMessage);

    [LoggerMessage(EventId = 1032, Level = LogLevel.Warning,
        Message = "Global plain-text paste failed.")]
    public static partial void GlobalPlainTextPasteFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1033, Level = LogLevel.Warning,
        Message = "Direct clip hotkey paste failed for entry #{EntryId}.")]
    public static partial void DirectClipHotkeyPasteFailed(this ILogger logger, Exception exception, long entryId);

    [LoggerMessage(EventId = 1092, Level = LogLevel.Error,
        Message = "Unhandled Avalonia UI thread exception.")]
    public static partial void UiThreadUnhandledException(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1093, Level = LogLevel.Error,
        Message = "UI action '{Context}' failed.")]
    public static partial void UiActionFailed(this ILogger logger, Exception exception, string context);

    [LoggerMessage(EventId = 1094, Level = LogLevel.Warning,
        Message = "Clipboard capture handler failed.")]
    public static partial void ClipboardCaptureHandlerFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1095, Level = LogLevel.Warning,
        Message = "Failed converting clipboard BMP ({ByteCount} bytes) to PNG.")]
    public static partial void BmpToPngConversionFailed(this ILogger logger, Exception exception, int byteCount);

    // --- 7000-7069: UI ViewModels, Views, Bitmap Cache & Shell ---
    [LoggerMessage(EventId = 7010, Level = LogLevel.Warning,
        Message = "ViewModel operation '{Operation}' failed in {ViewModel}.")]
    public static partial void ViewModelOperationFailed(this ILogger logger, Exception exception, string viewModel, string operation);

    [LoggerMessage(EventId = 7040, Level = LogLevel.Error,
        Message = "View action '{Action}' failed in {ViewName}.")]
    public static partial void ViewActionFailed(this ILogger logger, Exception exception, string viewName, string action);

    [LoggerMessage(EventId = 7050, Level = LogLevel.Warning,
        Message = "AsyncBitmapCache failed decoding '{FileName}' (DecodeWidth={DecodeWidth}).")]
    public static partial void BitmapDecodeFailed(this ILogger logger, Exception exception, string fileName, int decodeWidth);

    [LoggerMessage(EventId = 7051, Level = LogLevel.Warning,
        Message = "Slow bitmap decode detected for '{FileName}' (DecodeWidth={DecodeWidth}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void BitmapDecodeSlow(this ILogger logger, string fileName, int decodeWidth, double elapsedMs);

    [LoggerMessage(EventId = 7055, Level = LogLevel.Warning,
        Message = "Shell operation '{Operation}' failed: {ErrorMessage}.")]
    public static partial void ShellOperationFailed(this ILogger logger, Exception exception, string operation, string errorMessage);

    // --- 7070-7079: LaTeX Offscreen Rendering & Export ---
    public const double SlowLatexRenderThresholdMs = 80.0;

    [LoggerMessage(EventId = 7070, Level = LogLevel.Debug,
        Message = "LaTeX render completed (FormulaHash8={FormulaHash8}, DisplayMode={DisplayMode}, Size={PixelWidth}x{PixelHeight}, CacheHit={CacheHit}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void LatexRenderCompleted(this ILogger logger, string formulaHash8, bool displayMode, int pixelWidth, int pixelHeight, bool cacheHit, double elapsedMs);

    [LoggerMessage(EventId = 7071, Level = LogLevel.Warning,
        Message = "Slow LaTeX render detected (FormulaHash8={FormulaHash8}, CharLength={CharLength}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void LatexRenderSlow(this ILogger logger, string formulaHash8, int charLength, double elapsedMs);

    [LoggerMessage(EventId = 7072, Level = LogLevel.Debug,
        Message = "LaTeX syntax parse failed (FormulaHash8={FormulaHash8}, CharLength={CharLength}, ErrorSummary={ErrorSummary}).")]
    public static partial void LatexRenderSyntaxFailed(this ILogger logger, string formulaHash8, int charLength, string errorSummary);

    [LoggerMessage(EventId = 7073, Level = LogLevel.Warning,
        Message = "Unexpected error during LaTeX render (FormulaHash8={FormulaHash8}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void LatexRenderUnexpectedError(this ILogger logger, Exception exception, string formulaHash8, double elapsedMs);

    [LoggerMessage(EventId = 7074, Level = LogLevel.Information,
        Message = "Copied rendered LaTeX PNG to clipboard (Size={PixelWidth}x{PixelHeight}, Bytes={PngBytes}, DpiScale={DpiScale:F1}).")]
    public static partial void LatexPngCopiedToClipboard(this ILogger logger, int pixelWidth, int pixelHeight, int pngBytes, float dpiScale);

    [LoggerMessage(EventId = 7075, Level = LogLevel.Warning,
        Message = "LaTeX render pipeline stage failed (FormulaHash8={FormulaHash8}, Stage={Stage}, Size={PixelWidth}x{PixelHeight}).")]
    public static partial void LatexRenderStageFailed(this ILogger logger, string formulaHash8, string stage, int pixelWidth, int pixelHeight);
}
