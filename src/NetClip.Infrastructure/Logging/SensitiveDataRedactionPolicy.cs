using NetClip.Core.Logging;
using NetClip.Core.Models;
using Serilog.Core;
using Serilog.Events;

namespace NetClip.Infrastructure.Logging;

/// <summary>
/// Prevents accidental secret or clipboard plaintext leakage when domain objects
/// (ClipboardEntry, ClipboardPayload, AppSettings, LanPeer) are destructured into structured logs.
/// </summary>
public sealed class SensitiveDataRedactionPolicy : IDestructuringPolicy
{
    public bool TryDestructure(
        object value,
        ILogEventPropertyValueFactory propertyValueFactory,
        out LogEventPropertyValue result)
    {
        switch (value)
        {
            case ClipboardEntry entry:
                result = new StructureValue(
                [
                    new LogEventProperty("Id", new ScalarValue(entry.Id)),
                    new LogEventProperty("ContentType", new ScalarValue(entry.ContentType.ToString())),
                    new LogEventProperty("SemanticKind", new ScalarValue(entry.SemanticKind.ToString())),
                    new LogEventProperty("Hash8", new ScalarValue(LogCorrelation.Hash8(entry.ContentHash))),
                    new LogEventProperty("ByteSize", new ScalarValue(entry.ByteSize)),
                    new LogEventProperty("SourceApp", new ScalarValue(entry.SourceApp ?? string.Empty)),
                    new LogEventProperty("IsPinned", new ScalarValue(entry.IsPinned)),
                    new LogEventProperty("IsFromLan", new ScalarValue(entry.IsFromLan)),
                    new LogEventProperty("FileCount", new ScalarValue(entry.FilePaths.Count)),
                    new LogEventProperty("HasImage", new ScalarValue(!string.IsNullOrWhiteSpace(entry.ImagePath)))
                ], nameof(ClipboardEntry));
                return true;

            case ClipboardPayload payload:
                result = new StructureValue(
                [
                    new LogEventProperty("ContentType", new ScalarValue(payload.ContentType.ToString())),
                    new LogEventProperty("TextLength", new ScalarValue(payload.TextContent?.Length ?? 0)),
                    new LogEventProperty("ImageBytes", new ScalarValue(payload.ImagePngBytes?.Length ?? 0)),
                    new LogEventProperty("FileCount", new ScalarValue(payload.FilePaths.Count)),
                    new LogEventProperty("RichFormatCount", new ScalarValue(payload.AdditionalFormats.Count)),
                    new LogEventProperty("SourceApp", new ScalarValue(payload.SourceApp ?? string.Empty))
                ], nameof(ClipboardPayload));
                return true;

            case AppSettings settings:
                result = new StructureValue(
                [
                    new LogEventProperty("MaxHistoryItems", new ScalarValue(settings.MaxHistoryItems)),
                    new LogEventProperty("MaxClipSizeMB", new ScalarValue(settings.MaxClipSizeMB)),
                    new LogEventProperty("AutoExpireDays", new ScalarValue(settings.AutoExpireDays)),
                    new LogEventProperty("CaptureEnabled", new ScalarValue(settings.CaptureEnabled)),
                    new LogEventProperty("LanSyncEnabled", new ScalarValue(settings.LanSyncEnabled)),
                    new LogEventProperty("LanSyncPort", new ScalarValue(settings.LanSyncPort)),
                    new LogEventProperty("HasLanSharedKey", new ScalarValue(!string.IsNullOrWhiteSpace(settings.LanSyncSharedKey))),
                    new LogEventProperty("OcrProvider", new ScalarValue(settings.OcrProvider.ToString())),
                    new LogEventProperty("HasCloudOcrCredentials", new ScalarValue(OcrProviderMetadata.HasAnyCloudCredentials(settings))),
                    new LogEventProperty("IgnoredAppCount", new ScalarValue(settings.IgnoredApps.Count)),
                    new LogEventProperty("LogLevel", new ScalarValue(settings.LogLevel.ToString())),
                    new LogEventProperty("ThemeMode", new ScalarValue(settings.ThemeMode.ToString()))
                ], nameof(AppSettings));
                return true;

            case LanPeer peer:
                result = new StructureValue(
                [
                    new LogEventProperty("Id", new ScalarValue(peer.Id)),
                    new LogEventProperty("DeviceName", new ScalarValue(peer.DeviceName)),
                    new LogEventProperty("DeviceId", new ScalarValue(peer.DeviceId ?? string.Empty)),
                    new LogEventProperty("Host", new ScalarValue(peer.Host)),
                    new LogEventProperty("Port", new ScalarValue(peer.Port)),
                    new LogEventProperty("KeyFingerprint", new ScalarValue(peer.KeyFingerprint)),
                    new LogEventProperty("Direction", new ScalarValue(peer.Direction.ToString())),
                    new LogEventProperty("IsEnabled", new ScalarValue(peer.IsEnabled)),
                    new LogEventProperty("IsOnline", new ScalarValue(peer.IsOnline))
                ], nameof(LanPeer));
                return true;

            default:
                result = null!;
                return false;
        }
    }
}
