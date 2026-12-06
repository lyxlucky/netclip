using NetClip.Core.Localization;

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
    public string EnabledToggleLabel => IsEnabled ? Loc.T(LKeys.Common_Enabled) : Loc.T(LKeys.Common_Disabled);
    public string StatusSummaryLabel => !IsEnabled
        ? Loc.T(LKeys.Core_Lan_StatusPaused)
        : (IsOnline
            ? (LatencyMs.HasValue ? Loc.F(LKeys.Core_Lan_StatusOnlineLatency, LatencyMs.Value) : Loc.T(LKeys.Core_Lan_StatusOnline))
            : (HasError ? Loc.F(LKeys.Core_Lan_StatusError, LastErrorCode) : Loc.T(LKeys.Core_Lan_StatusOffline)));
    public string DirectionLabel => Direction switch
    {
        LanSyncDirection.Bidirectional => Loc.T(LKeys.Core_Lan_DirectionBidirectional),
        LanSyncDirection.SendOnly => Loc.T(LKeys.Core_Lan_DirectionSendOnly),
        LanSyncDirection.ReceiveOnly => Loc.T(LKeys.Core_Lan_DirectionReceiveOnly),
        _ => Loc.T(LKeys.Core_Lan_DirectionBidirectional)
    };
    public string ShortDirectionLabel => Direction switch
    {
        LanSyncDirection.Bidirectional => Loc.T(LKeys.Core_Lan_DirectionShortBidirectional),
        LanSyncDirection.SendOnly => Loc.T(LKeys.Core_Lan_DirectionShortSendOnly),
        LanSyncDirection.ReceiveOnly => Loc.T(LKeys.Core_Lan_DirectionShortReceiveOnly),
        _ => Loc.T(LKeys.Core_Lan_DirectionShortBidirectional)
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
                Loc.F(LKeys.Core_Lan_TooltipStatusLine, StatusSummaryLabel, DirectionLabel)
            };
            if (!IsEnabled)
            {
                lines.Add(Loc.T(LKeys.Core_Lan_TooltipCannotSendDisabled));
            }
            else if (Direction == LanSyncDirection.ReceiveOnly)
            {
                lines.Add(Loc.T(LKeys.Core_Lan_TooltipCannotSendReceiveOnly));
            }
            else if (!IsOnline)
            {
                lines.Add(Loc.T(LKeys.Core_Lan_TooltipCannotSendOffline));
            }

            if (!string.IsNullOrWhiteSpace(LastErrorMessage))
            {
                lines.Add(Loc.F(LKeys.Core_Lan_TooltipLastError, LastErrorMessage));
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
    private string DisplayDirection => Direction switch
    {
        "send" => Loc.T(LKeys.Core_Lan_LogDirectionSend),
        "receive" => Loc.T(LKeys.Core_Lan_LogDirectionReceive),
        _ => Direction
    };

    public string DisplayLine => Succeeded
        ? $"[{TimestampUtc.ToLocalTime():HH:mm:ss}] {DisplayDirection} {PeerName} ({Endpoint}) · {ByteSize:N0} B · {DurationMs}ms"
        : Loc.F(LKeys.Core_Lan_TransferLogFailed, TimestampUtc.ToLocalTime().ToString("HH:mm:ss"), DisplayDirection, PeerName, Endpoint, ErrorCode ?? "ERR");
}
