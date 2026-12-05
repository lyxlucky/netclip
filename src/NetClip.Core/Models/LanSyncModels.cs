namespace NetClip.Core.Models;

public enum LanSyncDirection
{
    Bidirectional = 0,
    SendOnly = 1,
    ReceiveOnly = 2
}

public sealed record LanPeer
{
    public long Id { get; init; }
    public string DeviceName { get; init; } = string.Empty;
    public string Host { get; init; } = string.Empty;
    public int Port { get; init; } = 23443;
    public string SharedKey { get; init; } = string.Empty;
    public string KeyFingerprint { get; init; } = string.Empty;
    public LanSyncDirection Direction { get; init; } = LanSyncDirection.Bidirectional;
    public bool IsOnline { get; init; }
    public int? LatencyMs { get; init; }
    public string? LastErrorCode { get; init; }
    public string? LastErrorMessage { get; init; }
    public DateTimeOffset? LastAttemptUtc { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    public string Endpoint => $"{Host}:{Port}";
    public string DirectionLabel => Direction switch
    {
        LanSyncDirection.Bidirectional => "双向同步",
        LanSyncDirection.SendOnly => "仅发送给对端",
        LanSyncDirection.ReceiveOnly => "仅接收对端",
        _ => "双向同步"
    };
    public string ShortDirectionLabel => Direction switch
    {
        LanSyncDirection.Bidirectional => "双向",
        LanSyncDirection.SendOnly => "仅发送",
        LanSyncDirection.ReceiveOnly => "仅接收",
        _ => "双向"
    };
    public string LastOctetHint
    {
        get
        {
            var idx = Host.LastIndexOf('.');
            return idx >= 0 && idx < Host.Length - 1 ? Host[idx..] : Host;
        }
    }
    public bool HasError => !string.IsNullOrWhiteSpace(LastErrorCode);
    public bool IsOfflineNoError => !IsOnline && !HasError;
}

public sealed record DiscoveredLanPeer(
    string DeviceName,
    string Host,
    int Port,
    string OsVersion,
    string AppVersion,
    int LatencyMs);

public sealed record LanHandshakeResult(
    bool Success,
    string? RemoteDeviceName = null,
    string? KeyFingerprint = null,
    int LatencyMs = 0,
    string? ErrorCode = null,
    string? ErrorMessage = null);

public sealed record LanSyncErrorState(
    long PeerId,
    string PeerName,
    string Endpoint,
    string ErrorCode,
    string ErrorMessage,
    DateTimeOffset LastAttemptUtc);
