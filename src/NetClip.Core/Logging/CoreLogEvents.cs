using Microsoft.Extensions.Logging;

namespace NetClip.Core.Logging;

/// <summary>
/// Source-generated high-performance structured log definitions for NetClip.Core
/// clipboard history lifecycle, capture pipeline, auto-rules, and paste execution (EventIds 3000–3059).
/// </summary>
internal static partial class CoreLogEvents
{
    // --- 3000-3009: History Service Lifecycle & Maintenance ---
    [LoggerMessage(EventId = 3001, Level = LogLevel.Information,
        Message = "Initialized ClipboardHistoryService (MaxHistoryItems={MaxHistoryItems}, MaxClipSizeMB={MaxClipSizeMB}, AutoExpireDays={AutoExpireDays}, CaptureEnabled={CaptureEnabled}).")]
    public static partial void HistoryServiceInitialized(this ILogger logger, int maxHistoryItems, int maxClipSizeMB, int autoExpireDays, bool captureEnabled);

    [LoggerMessage(EventId = 3002, Level = LogLevel.Information,
        Message = "Auto-expired {ExpiredCount} unprotected clipboard entries older than {AutoExpireDays} days ({Trigger}).")]
    public static partial void EntriesAutoExpired(this ILogger logger, int expiredCount, int autoExpireDays, string trigger);

    [LoggerMessage(EventId = 3003, Level = LogLevel.Warning,
        Message = "Periodic auto-expiration failed: {ErrorMessage}.")]
    public static partial void PeriodicAutoExpireFailed(this ILogger logger, Exception exception, string errorMessage);

    [LoggerMessage(EventId = 3004, Level = LogLevel.Information,
        Message = "Temporarily paused clipboard capture for {Minutes:F1} min (UntilUtc={ExpiresAtUtc:O}).")]
    public static partial void CapturePausedTemporarily(this ILogger logger, double minutes, DateTimeOffset expiresAtUtc);

    [LoggerMessage(EventId = 3005, Level = LogLevel.Information,
        Message = "Temporary clipboard capture pause cleared ({Reason}).")]
    public static partial void CapturePauseCleared(this ILogger logger, string reason);

    [LoggerMessage(EventId = 3006, Level = LogLevel.Information,
        Message = "Orphan image cleanup removed {DeletedCount} files ({ReclaimedBytes} bytes).")]
    public static partial void HistoryOrphanImagesCleaned(this ILogger logger, int deletedCount, long reclaimedBytes);

    [LoggerMessage(EventId = 3007, Level = LogLevel.Debug,
        Message = "Orphan image cleanup found 0 unreferenced PNG files.")]
    public static partial void HistoryOrphanImagesNoneFound(this ILogger logger);

    // --- 3010-3019: Clipboard Capture Pipeline ---
    [LoggerMessage(EventId = 3010, Level = LogLevel.Debug,
        Message = "Skipped clipboard capture from ignored app '{SourceApp}'.")]
    public static partial void CaptureSkippedIgnoredApp(this ILogger logger, string sourceApp);

    [LoggerMessage(EventId = 3011, Level = LogLevel.Information,
        Message = "Skipped clipboard capture due to privacy clipboard format (Reason={PrivacyReason}).")]
    public static partial void CaptureSkippedPrivacyFormat(this ILogger logger, string privacyReason);

    [LoggerMessage(EventId = 3012, Level = LogLevel.Warning,
        Message = "Skipped clipboard capture exceeding size quota (ContentType={ContentType}, ByteSize={ByteSize}, LimitBytes={LimitBytes}).")]
    public static partial void CaptureSkippedSizeQuota(this ILogger logger, string contentType, long byteSize, long limitBytes);

    [LoggerMessage(EventId = 3013, Level = LogLevel.Debug,
        Message = "Suppressed self-written clipboard echo (ContentType={ContentType}, Hash8={Hash8}).")]
    public static partial void CaptureSuppressedSelfWrite(this ILogger logger, string contentType, string hash8);

    [LoggerMessage(EventId = 3014, Level = LogLevel.Information,
        Message = "Captured clipboard entry #{EntryId} (Type={ContentType}, Semantic={SemanticKind}, Bytes={ByteSize}, Hash8={Hash8}, SourceApp={SourceApp}, MatchedGroupId={MatchedGroupId}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void ClipboardEntryCaptured(this ILogger logger, long entryId, string contentType, string semanticKind, long byteSize, string hash8, string sourceApp, long? matchedGroupId, double elapsedMs);

    [LoggerMessage(EventId = 3015, Level = LogLevel.Warning,
        Message = "Auto-rule #{RuleId} evaluation failed: {ErrorMessage}.")]
    public static partial void AutoRuleEvaluationFailed(this ILogger logger, long ruleId, string errorMessage);

    // --- 3020-3029: Clipboard Writeback, Undo & Lifecycle ---
    [LoggerMessage(EventId = 3020, Level = LogLevel.Warning,
        Message = "Failed to read stored image '{ImageFile}' for entry #{EntryId}.")]
    public static partial void StoredImageReadFailed(this ILogger logger, string imageFile, long entryId);

    [LoggerMessage(EventId = 3021, Level = LogLevel.Warning,
        Message = "Clipboard gateway failed to write entry #{EntryId} (ContentType={ContentType}).")]
    public static partial void ClipboardWritebackFailed(this ILogger logger, long entryId, string contentType);

    [LoggerMessage(EventId = 3022, Level = LogLevel.Warning,
        Message = "Clipboard gateway failed to write transient text (CharLength={CharLength}).")]
    public static partial void TransientTextWriteFailed(this ILogger logger, int charLength);

    [LoggerMessage(EventId = 3023, Level = LogLevel.Information,
        Message = "Restored {RestoredCount} deleted clipboard entry(ies) via Undo.")]
    public static partial void EntriesRestoredViaUndo(this ILogger logger, int restoredCount);

    [LoggerMessage(EventId = 3024, Level = LogLevel.Warning,
        Message = "Deferred cleanup of image '{ImageFile}' failed.")]
    public static partial void DeferredImageCleanupFailed(this ILogger logger, Exception exception, string imageFile);

    [LoggerMessage(EventId = 3025, Level = LogLevel.Information,
        Message = "Copied clipboard entry #{EntryId} to system clipboard (Type={ContentType}, PlainText={ForcePlainText}, CountAsPaste={CountAsPaste}).")]
    public static partial void EntryCopiedToClipboard(this ILogger logger, long entryId, string contentType, bool forcePlainText, bool countAsPaste);

    [LoggerMessage(EventId = 3026, Level = LogLevel.Information,
        Message = "Updated AppSettings (CaptureEnabled={CaptureEnabled}, MaxHistory={MaxHistoryItems}, LanEnabled={LanSyncEnabled}, LogLevel={LogLevel}).")]
    public static partial void AppSettingsUpdated(this ILogger logger, bool captureEnabled, int maxHistoryItems, bool lanSyncEnabled, string logLevel);

    // --- 3030-3039: PasteExecutionCoordinator ---
    [LoggerMessage(EventId = 3030, Level = LogLevel.Information,
        Message = "Auto-paste executed (TargetProcess={TargetProcess}, Shortcut={Shortcut}, DelayMs={DelayMs}, Succeeded={Succeeded}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void AutoPasteCompleted(this ILogger logger, string targetProcess, string shortcut, int delayMs, bool succeeded, double elapsedMs);

    [LoggerMessage(EventId = 3031, Level = LogLevel.Warning,
        Message = "UIPI blocked SendInput to elevated window (TargetProcess={TargetProcess}, Shortcut={Shortcut}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void AutoPasteBlockedByUipi(this ILogger logger, string targetProcess, string shortcut, double elapsedMs);

    [LoggerMessage(EventId = 3032, Level = LogLevel.Warning,
        Message = "Auto-paste failed to restore focus or send shortcut (TargetProcess={TargetProcess}, Shortcut={Shortcut}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void AutoPasteFailed(this ILogger logger, string targetProcess, string shortcut, double elapsedMs);

    // --- 3040-3049: LaTeX Detection & URL Policy Evaluation ---
    [LoggerMessage(EventId = 3040, Level = LogLevel.Debug,
        Message = "LaTeX formula detected (MatchKind={MatchKind}, FormulaCount={FormulaCount}, Confidence={ConfidenceScore}, CharLength={CharLength}, Truncated={Truncated}).")]
    public static partial void LatexFormulaDetected(this ILogger logger, string matchKind, int formulaCount, int confidenceScore, int charLength, bool truncated);

    [LoggerMessage(EventId = 3041, Level = LogLevel.Warning,
        Message = "LaTeX detection safety guard triggered (Reason={Reason}, CharLength={CharLength}).")]
    public static partial void LatexDetectionGuardTriggered(this ILogger logger, string reason, int charLength);

    [LoggerMessage(EventId = 3045, Level = LogLevel.Debug,
        Message = "URL preview policy evaluated (UrlHost={UrlHost}, UrlHash8={UrlHash8}, Allowed={Allowed}, BlockedReason={BlockedReason}).")]
    public static partial void UrlPreviewPolicyEvaluated(this ILogger logger, string urlHost, string urlHash8, bool allowed, string blockedReason);
}
