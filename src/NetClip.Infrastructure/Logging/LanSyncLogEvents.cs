using Microsoft.Extensions.Logging;

namespace NetClip.Infrastructure.Logging;

/// <summary>
/// Source-generated high-performance structured log definitions for LAN Sync v3
/// lifecycle, discovery, heartbeat, outbound/inbound sync, and security auditing (EventIds 5000–5069).
/// </summary>
internal static partial class LanSyncLogEvents
{
    // --- 5000-5009: Listener Lifecycle ---
    [LoggerMessage(EventId = 5001, Level = LogLevel.Information,
        Message = "LAN Sync v3 TCP listener started on 0.0.0.0:{Port} (DeviceName={DeviceName}, DeviceId={DeviceId}).")]
    public static partial void LanTcpListenerStarted(this ILogger logger, int port, string deviceName, string deviceId);

    [LoggerMessage(EventId = 5002, Level = LogLevel.Warning,
        Message = "LAN Sync TCP listener failed to bind port {Port}: {ErrorMessage}.")]
    public static partial void LanTcpListenerBindFailed(this ILogger logger, Exception exception, int port, string errorMessage);

    [LoggerMessage(EventId = 5003, Level = LogLevel.Warning,
        Message = "Unable to bind LAN discovery UDP port {UdpPort}: {ErrorMessage}.")]
    public static partial void LanUdpBindFailed(this ILogger logger, int udpPort, string errorMessage);

    [LoggerMessage(EventId = 5004, Level = LogLevel.Information,
        Message = "LAN Sync service stopped (Port={Port}).")]
    public static partial void LanSyncStopped(this ILogger logger, int port);

    // --- 5010-5019: Discovery & Heartbeat ---
    [LoggerMessage(EventId = 5010, Level = LogLevel.Information,
        Message = "LAN discovery scan completed on UDP :{UdpPort} (FoundPeers={FoundCount}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void LanDiscoveryCompleted(this ILogger logger, int udpPort, int foundCount, double elapsedMs);

    [LoggerMessage(EventId = 5011, Level = LogLevel.Warning,
        Message = "LAN discovery scan failed: {ErrorMessage}.")]
    public static partial void LanDiscoveryFailed(this ILogger logger, string errorMessage);

    [LoggerMessage(EventId = 5012, Level = LogLevel.Information,
        Message = "LAN peer #{PeerId} '{DeviceName}' ({Endpoint}) transitioned Online (LatencyMs={LatencyMs}).")]
    public static partial void LanPeerTransitionedOnline(this ILogger logger, long peerId, string deviceName, string endpoint, int? latencyMs);

    [LoggerMessage(EventId = 5013, Level = LogLevel.Information,
        Message = "LAN peer #{PeerId} '{DeviceName}' ({Endpoint}) transitioned Offline (ErrorCode={ErrorCode}).")]
    public static partial void LanPeerTransitionedOffline(this ILogger logger, long peerId, string deviceName, string endpoint, string errorCode);

    [LoggerMessage(EventId = 5014, Level = LogLevel.Debug,
        Message = "LAN heartbeat cycle skipped: {ErrorMessage}.")]
    public static partial void LanHeartbeatCycleSkipped(this ILogger logger, string errorMessage);

    // --- 5020-5029: Outbound Sync & Broadcast ---
    [LoggerMessage(EventId = 5020, Level = LogLevel.Information,
        Message = "Broadcasted clip #{EntryId} to {TargetCount} LAN peer(s) (Succeeded={SentCount}, Failed={FailedCount}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void LanClipBroadcastCompleted(this ILogger logger, long entryId, int targetCount, int sentCount, int failedCount, double elapsedMs);

    [LoggerMessage(EventId = 5021, Level = LogLevel.Information,
        Message = "Sent clip #{EntryId} to peer '{DeviceName}' ({Endpoint}, Type={ContentType}, Bytes={ByteSize}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void LanClipSent(this ILogger logger, long entryId, string deviceName, string endpoint, string contentType, long byteSize, double elapsedMs);

    [LoggerMessage(EventId = 5022, Level = LogLevel.Warning,
        Message = "Failed to send clip #{EntryId} to peer '{DeviceName}' ({Endpoint}, ErrorCode={ErrorCode}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void LanClipSendFailed(this ILogger logger, long entryId, string deviceName, string endpoint, string errorCode, double elapsedMs);

    [LoggerMessage(EventId = 5023, Level = LogLevel.Debug,
        Message = "Queued clip #{EntryId} for offline retry on peer #{PeerId} '{DeviceName}' (ErrorCode={ErrorCode}).")]
    public static partial void LanClipQueuedForOfflineRetry(this ILogger logger, long entryId, long peerId, string deviceName, string errorCode);

    // --- 5030-5039: Inbound Sync ---
    [LoggerMessage(EventId = 5030, Level = LogLevel.Information,
        Message = "Received clip #{EntryId} from LAN peer '{PeerName}' ({RemoteIp}, Type={ContentType}, Bytes={ByteSize}, ElapsedMs={ElapsedMs:F1}).")]
    public static partial void LanClipReceived(this ILogger logger, long entryId, string peerName, string remoteIp, string contentType, long byteSize, double elapsedMs);

    [LoggerMessage(EventId = 5031, Level = LogLevel.Debug,
        Message = "Incoming LAN sync connection from {RemoteIp} ended: {ErrorMessage}.")]
    public static partial void LanIncomingConnectionEnded(this ILogger logger, string remoteIp, string errorMessage);

    // --- 5040-5059: Security Audit Events ---
    [LoggerMessage(EventId = 5040, Level = LogLevel.Warning,
        Message = "Max concurrent LAN sync connections reached; rejecting incoming connection.")]
    public static partial void LanMaxConnectionsRejected(this ILogger logger);

    [LoggerMessage(EventId = 5041, Level = LogLevel.Warning,
        Message = "TCP accept loop error: {ErrorMessage}.")]
    public static partial void LanTcpAcceptError(this ILogger logger, string errorMessage);

    [LoggerMessage(EventId = 5042, Level = LogLevel.Warning,
        Message = "Security audit: rejected LAN handshake from {RemoteIp} (Reason={Reason}).")]
    public static partial void LanSecurityHandshakeRejected(this ILogger logger, string remoteIp, string reason);

    [LoggerMessage(EventId = 5043, Level = LogLevel.Warning,
        Message = "Security audit: blocked incoming CLIP_PUSH from {RemoteIp} (PeerName='{PeerName}', Policy={PolicyReason}).")]
    public static partial void LanSecurityPolicyBlocked(this ILogger logger, string remoteIp, string peerName, string policyReason);

    [LoggerMessage(EventId = 5044, Level = LogLevel.Warning,
        Message = "Security audit: rejected Phase 2 LAN frame from {RemoteIp} (Reason={Reason}, FrameType='{FrameType}').")]
    public static partial void LanSecurityDataFrameRejected(this ILogger logger, string remoteIp, string reason, string frameType);

    [LoggerMessage(EventId = 5045, Level = LogLevel.Warning,
        Message = "Security audit: rejected invalid PNG payload or out-of-range dimensions from {RemoteIp}.")]
    public static partial void LanSecurityInvalidPngRejected(this ILogger logger, string remoteIp);
}
