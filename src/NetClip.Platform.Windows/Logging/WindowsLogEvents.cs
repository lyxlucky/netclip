using Microsoft.Extensions.Logging;

namespace NetClip.Platform.Windows.Logging;

/// <summary>
/// Source-generated structured log definitions for Windows native clipboard monitoring,
/// Win32 message pump, global hotkeys, foreground focus/SendInput, WinRT OCR, DPAPI, and startup registry
/// (EventIds 2000–2049, 6000–6059).
/// </summary>
internal static partial class WindowsLogEvents
{
    public const double SlowClipboardIoThresholdMs = 150.0;

    // --- 2000-2049: Clipboard Monitor, Privacy Inspector & Gateway ---
    [LoggerMessage(EventId = 2001, Level = LogLevel.Information,
        Message = "Windows clipboard format listener started (Hwnd={Hwnd}).")]
    public static partial void ClipboardMonitorStarted(this ILogger logger, nint hwnd);

    [LoggerMessage(EventId = 2002, Level = LogLevel.Information,
        Message = "Windows clipboard format listener stopped.")]
    public static partial void ClipboardMonitorStopped(this ILogger logger);

    [LoggerMessage(EventId = 2003, Level = LogLevel.Error,
        Message = "AddClipboardFormatListener failed (Hwnd={Hwnd}, Win32Error={Win32Error}). Clipboard monitoring is inactive!")]
    public static partial void AddClipboardFormatListenerFailed(this ILogger logger, nint hwnd, int win32Error);

    [LoggerMessage(EventId = 2010, Level = LogLevel.Trace,
        Message = "Skipped self-written clipboard update (SequenceNumber={SequenceNumber}).")]
    public static partial void ClipboardSelfWriteSkipped(this ILogger logger, uint sequenceNumber);

    [LoggerMessage(EventId = 2011, Level = LogLevel.Trace,
        Message = "Skipped duplicate clipboard sequence notification (SequenceNumber={SequenceNumber}).")]
    public static partial void ClipboardDuplicateSeqSkipped(this ILogger logger, uint sequenceNumber);

    [LoggerMessage(EventId = 2020, Level = LogLevel.Information,
        Message = "Clipboard privacy inspector blocked capture (Reason={Reason}).")]
    public static partial void PrivacyInspectorBlocked(this ILogger logger, string reason);

    [LoggerMessage(EventId = 2021, Level = LogLevel.Warning,
        Message = "Clipboard privacy inspector could not open clipboard after {Attempts} attempts; failing closed.")]
    public static partial void PrivacyInspectorOpenFailedFailClosed(this ILogger logger, int attempts);

    [LoggerMessage(EventId = 2030, Level = LogLevel.Debug,
        Message = "Atomic Win32 clipboard read completed (ContentType={ContentType}, RichFormats={RichFormatCount}, AllowLan={AllowLan}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void Win32ClipboardReadCompleted(this ILogger logger, string contentType, int richFormatCount, bool allowLan, double elapsedMs);

    [LoggerMessage(EventId = 2031, Level = LogLevel.Warning,
        Message = "Slow Win32 clipboard read detected (ContentType={ContentType}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void Win32ClipboardReadSlow(this ILogger logger, string contentType, double elapsedMs);

    [LoggerMessage(EventId = 2032, Level = LogLevel.Warning,
        Message = "Atomic Win32 clipboard read failed: {ErrorMessage}.")]
    public static partial void Win32ClipboardReadFailed(this ILogger logger, Exception exception, string errorMessage);

    [LoggerMessage(EventId = 2033, Level = LogLevel.Debug,
        Message = "Win32 clipboard write completed for entry #{EntryId} (ContentType={ContentType}, SequenceNumber={SequenceNumber}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void Win32ClipboardWriteCompleted(this ILogger logger, long entryId, string contentType, uint sequenceNumber, double elapsedMs);

    [LoggerMessage(EventId = 2034, Level = LogLevel.Warning,
        Message = "Win32 clipboard write failed for entry #{EntryId} (ContentType={ContentType}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void Win32ClipboardWriteFailed(this ILogger logger, long entryId, string contentType, double elapsedMs);

    // --- 6000-6009: WindowsMessageWindow ---
    [LoggerMessage(EventId = 6001, Level = LogLevel.Information,
        Message = "Win32 message-only window initialized (Hwnd={Hwnd}, ThreadId={ThreadId}).")]
    public static partial void MessageWindowInitialized(this ILogger logger, nint hwnd, int threadId);

    [LoggerMessage(EventId = 6002, Level = LogLevel.Critical,
        Message = "Failed to initialize Win32 message-only window.")]
    public static partial void MessageWindowInitFailed(this ILogger logger, Exception exception);

    [LoggerMessage(EventId = 6003, Level = LogLevel.Error,
        Message = "Unhandled managed exception caught inside Win32 WndProc (Msg=0x{MsgHex:X4}); swallowed to keep message pump alive.")]
    public static partial void WndProcExceptionCaught(this ILogger logger, Exception exception, uint msgHex);

    [LoggerMessage(EventId = 6004, Level = LogLevel.Warning,
        Message = "PostMessageW(WM_APP_INVOKE) failed during Invoke (Hwnd={Hwnd}, Win32Error={Win32Error}).")]
    public static partial void MessageWindowPostFailed(this ILogger logger, nint hwnd, int win32Error);

    [LoggerMessage(EventId = 6005, Level = LogLevel.Debug,
        Message = "Win32 message loop exited (PendingActionsFaulted={PendingFaulted}).")]
    public static partial void MessageWindowExited(this ILogger logger, int pendingFaulted);

    // --- 6010-6019: WindowsGlobalHotkeyService ---
    [LoggerMessage(EventId = 6010, Level = LogLevel.Information,
        Message = "Registered global hotkey '{ActionId}' -> {Gesture} (HotkeyId=0x{HotkeyId:X4}).")]
    public static partial void HotkeyRegistered(this ILogger logger, string actionId, string gesture, int hotkeyId);

    [LoggerMessage(EventId = 6011, Level = LogLevel.Warning,
        Message = "Failed to register global hotkey '{ActionId}' -> {Gesture} (Win32Error={Win32Error}, RolledBack={RolledBack}).")]
    public static partial void HotkeyRegistrationFailed(this ILogger logger, string actionId, string gesture, int win32Error, bool rolledBack);

    [LoggerMessage(EventId = 6012, Level = LogLevel.Debug,
        Message = "Unregistered global hotkey '{ActionId}' (HotkeyId=0x{HotkeyId:X4}).")]
    public static partial void HotkeyUnregistered(this ILogger logger, string actionId, int hotkeyId);

    [LoggerMessage(EventId = 6013, Level = LogLevel.Debug,
        Message = "Unregistered {Count} global hotkeys (Scope={Scope}).")]
    public static partial void HotkeysBulkUnregistered(this ILogger logger, int count, string scope);

    [LoggerMessage(EventId = 6014, Level = LogLevel.Debug,
        Message = "Global hotkey triggered (ActionId={ActionId}, HotkeyId=0x{HotkeyId:X4}).")]
    public static partial void HotkeyTriggered(this ILogger logger, string actionId, int hotkeyId);

    // --- 6020-6029: WindowsForegroundWindowService ---
    [LoggerMessage(EventId = 6020, Level = LogLevel.Debug,
        Message = "WindowsForegroundWindowService initialized (CurrentProcessElevated={IsElevated}, HookInstalled={HookInstalled}).")]
    public static partial void ForegroundServiceInitialized(this ILogger logger, bool isElevated, bool hookInstalled);

    [LoggerMessage(EventId = 6021, Level = LogLevel.Warning,
        Message = "Focus confirmation timed out before SendInput (TargetProcess={TargetProcess}, TargetHwnd={TargetHwnd}, DelayMs={DelayMs}).")]
    public static partial void ForegroundFocusRestoreTimedOut(this ILogger logger, string targetProcess, nint targetHwnd, int delayMs);

    [LoggerMessage(EventId = 6022, Level = LogLevel.Warning,
        Message = "SendInput injected fewer events than expected (Sent={Sent}, Expected={Expected}, Shortcut={Shortcut}, Win32Error={Win32Error}).")]
    public static partial void SendInputIncomplete(this ILogger logger, uint sent, int expected, string shortcut, int win32Error);

    [LoggerMessage(EventId = 6023, Level = LogLevel.Debug,
        Message = "MSAA caret lookup failed for Hwnd={Hwnd}: {ErrorMessage}.")]
    public static partial void MsaaCaretLookupFailed(this ILogger logger, nint hwnd, string errorMessage);

    [LoggerMessage(EventId = 6024, Level = LogLevel.Debug,
        Message = "DWM window attribute call failed for Hwnd={Hwnd} (Attribute={Attribute}): {ErrorMessage}.")]
    public static partial void DwmWindowAttributeFailed(this ILogger logger, nint hwnd, string attribute, string errorMessage);

    // --- 6030-6039: WindowsMediaOcrService ---
    [LoggerMessage(EventId = 6030, Level = LogLevel.Information,
        Message = "Windows OCR completed (ImageBytes={ImageBytes}, LineCount={LineCount}, CharCount={CharCount}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void WindowsOcrCompleted(this ILogger logger, int imageBytes, int lineCount, int charCount, double elapsedMs);

    [LoggerMessage(EventId = 6031, Level = LogLevel.Warning,
        Message = "Windows OCR timed out after {TimeoutSec}s (ImageBytes={ImageBytes}).")]
    public static partial void WindowsOcrTimedOut(this ILogger logger, double timeoutSec, int imageBytes);

    [LoggerMessage(EventId = 6032, Level = LogLevel.Warning,
        Message = "Windows OCR failed (ExitCode={ExitCode}, ElapsedMs={ElapsedMs:F1}): {ErrorSummary}.")]
    public static partial void WindowsOcrFailed(this ILogger logger, int exitCode, double elapsedMs, string errorSummary);

    [LoggerMessage(EventId = 6033, Level = LogLevel.Warning,
        Message = "Windows OCR threw unexpected exception (ElapsedMs={ElapsedMs:F1}).")]
    public static partial void WindowsOcrException(this ILogger logger, Exception exception, double elapsedMs);

    // --- 6040-6049: WindowsDpapiSecretProtector ---
    [LoggerMessage(EventId = 6040, Level = LogLevel.Error,
        Message = "Windows DPAPI CryptProtectData failed (Win32Error={Win32Error}). Refusing to persist plaintext secret.")]
    public static partial void DpapiProtectFailed(this ILogger logger, int win32Error);

    [LoggerMessage(EventId = 6041, Level = LogLevel.Error,
        Message = "Windows DPAPI CryptProtectData returned an empty buffer.")]
    public static partial void DpapiProtectEmptyBuffer(this ILogger logger);

    [LoggerMessage(EventId = 6042, Level = LogLevel.Warning,
        Message = "Stored DPAPI secret has invalid Base64 payload.")]
    public static partial void DpapiInvalidBase64(this ILogger logger);

    [LoggerMessage(EventId = 6043, Level = LogLevel.Warning,
        Message = "Windows DPAPI CryptUnprotectData failed (Win32Error={Win32Error}). Database may have been migrated from another user/machine.")]
    public static partial void DpapiUnprotectFailed(this ILogger logger, int win32Error);

    // --- 6050-6059: WindowsStartupService & WindowsAccentColorHelper ---
    [LoggerMessage(EventId = 6050, Level = LogLevel.Information,
        Message = "Updated Windows startup registry entry (Enabled={Enabled}, StartMinimized={StartMinimized}).")]
    public static partial void WindowsStartupUpdated(this ILogger logger, bool enabled, bool startMinimized);

    [LoggerMessage(EventId = 6051, Level = LogLevel.Warning,
        Message = "Skipped or failed updating Windows startup registry entry (Enabled={Enabled}, Reason={Reason}).")]
    public static partial void WindowsStartupFailed(this ILogger logger, Exception? exception, bool enabled, string reason);

    [LoggerMessage(EventId = 6055, Level = LogLevel.Debug,
        Message = "Failed reading Windows DWM accent color from registry: {ErrorMessage}.")]
    public static partial void WindowsAccentColorReadFailed(this ILogger logger, string errorMessage);
}
