using Microsoft.Extensions.Logging;

namespace NetClip.Core.Logging;

/// <summary>
/// Creates lightweight cross-layer correlation scopes (CaptureId / PasteId / SyncSessionId / TransferId)
/// and provides privacy-safe log metadata sanitizers.
/// </summary>
public static class LogCorrelation
{
    public const string CorrelationIdPropertyName = "CorrelationId";

    public static string NewCaptureId() => $"cap:{NewShortHex()}";
    public static string NewPasteId() => $"paste:{NewShortHex()}";
    public static string NewSyncSessionId() => $"lan:{NewShortHex()}";
    public static string NewTransferId() => $"xfer:{NewShortHex()}";

    public static IDisposable? BeginCaptureScope(ILogger logger, out string captureId)
    {
        captureId = NewCaptureId();
        return BeginCorrelationScope(logger, captureId);
    }

    public static IDisposable? BeginPasteScope(ILogger logger, out string pasteId)
    {
        pasteId = NewPasteId();
        return BeginCorrelationScope(logger, pasteId);
    }

    public static IDisposable? BeginSyncScope(ILogger logger, out string syncSessionId)
    {
        syncSessionId = NewSyncSessionId();
        return BeginCorrelationScope(logger, syncSessionId);
    }

    public static IDisposable? BeginTransferScope(ILogger logger, out string transferId)
    {
        transferId = NewTransferId();
        return BeginCorrelationScope(logger, transferId);
    }

    public static IDisposable? BeginCorrelationScope(ILogger logger, string correlationId)
    {
        return logger.BeginScope(new KeyValuePair<string, object?>[]
        {
            new(CorrelationIdPropertyName, correlationId)
        });
    }

    public static string Hash8(string? contentHash)
    {
        if (string.IsNullOrWhiteSpace(contentHash))
        {
            return "none";
        }

        var trimmed = contentHash.Trim();
        return trimmed.Length <= 8 ? trimmed : trimmed[..8];
    }

    public static string FileNameOnly(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "(none)";
        }

        try
        {
            return Path.GetFileName(path);
        }
        catch
        {
            return "(invalid)";
        }
    }

    private static string NewShortHex()
    {
        Span<byte> bytes = stackalloc byte[3];
        Random.Shared.NextBytes(bytes);
        return Convert.ToHexStringLower(bytes);
    }
}
