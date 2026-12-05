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
    public string? DeviceId { get; init; }
    public string Host { get; init; } = string.Empty;
    public int Port { get; init; } = 23443;
    public string SharedKey { get; init; } = string.Empty;
    public string KeyFingerprint { get; init; } = string.Empty;
    public LanSyncDirection Direction { get; init; } = LanSyncDirection.Bidirectional;
    public bool IsEnabled { get; init; } = true;
    public bool IsOnline { get; init; }
    public int? LatencyMs { get; init; }
    public string? LastErrorCode { get; init; }
    public string? LastErrorMessage { get; init; }
    public DateTimeOffset? LastAttemptUtc { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    public string Endpoint => $"{Host}:{Port}";
    public string EnabledToggleLabel => IsEnabled ? "已启用" : "已停用";
    public string StatusSummaryLabel => !IsEnabled
        ? "已暂停同步"
        : (IsOnline
            ? (LatencyMs.HasValue ? $"在线 · {LatencyMs}ms" : "在线")
            : (HasError ? $"异常 ({LastErrorCode})" : "离线"));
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
    public bool CanSendFromTray => IsEnabled && IsOnline && Direction != LanSyncDirection.ReceiveOnly;
    public string TrayTooltipText
    {
        get
        {
            var lines = new List<string>(4)
            {
                $"{DeviceName} ({Endpoint})",
                $"状态：{StatusSummaryLabel} · {DirectionLabel}"
            };
            if (!IsEnabled)
            {
                lines.Add("不可发送：该节点已停用");
            }
            else if (Direction == LanSyncDirection.ReceiveOnly)
            {
                lines.Add("不可发送：该节点配置为仅接收模式");
            }
            else if (!IsOnline)
            {
                lines.Add("不可发送：节点当前离线");
            }

            if (!string.IsNullOrWhiteSpace(LastErrorMessage))
            {
                lines.Add($"最近错误：{LastErrorMessage}");
            }

            return string.Join(Environment.NewLine, lines);
        }
    }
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
    string? ErrorMessage = null,
    string? RemoteDeviceId = null);

public sealed record LanSyncErrorState(
    long PeerId,
    string PeerName,
    string Endpoint,
    string ErrorCode,
    string ErrorMessage,
    DateTimeOffset LastAttemptUtc);

public sealed record LanSyncTransferLogEntry(
    DateTimeOffset TimestampUtc,
    string Direction,
    string PeerName,
    string Endpoint,
    long ByteSize,
    int DurationMs,
    bool Succeeded,
    string? ErrorCode = null)
{
    public string DisplayLine => Succeeded
        ? $"[{TimestampUtc.ToLocalTime():HH:mm:ss}] {Direction} {PeerName} ({Endpoint}) · {ByteSize:N0} B · {DurationMs}ms"
        : $"[{TimestampUtc.ToLocalTime():HH:mm:ss}] {Direction} {PeerName} ({Endpoint}) 失败 ({ErrorCode ?? "ERR"})";
}
