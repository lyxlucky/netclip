using NetClip.Core.Models;

namespace NetClip.Core.Abstractions;

public interface ILanPeerRepository
{
    Task<IReadOnlyList<LanPeer>> GetAllAsync(CancellationToken ct = default);
    Task<LanPeer> UpsertAsync(LanPeer peer, CancellationToken ct = default);
    Task UpdateStatusAsync(
        long peerId,
        bool isOnline,
        int? latencyMs,
        string? errorCode,
        string? errorMessage,
        DateTimeOffset attemptUtc,
        CancellationToken ct = default);
    Task DeleteAsync(long peerId, CancellationToken ct = default);
    Task UpdateEndpointAsync(long peerId, string host, int port, string? deviceName, string? deviceId, CancellationToken ct = default)
        => Task.CompletedTask;
}

public interface ILanSyncService : IAsyncDisposable
{
    event EventHandler? PeersChanged;
    event EventHandler<LanSyncErrorState>? SyncErrorOccurred;
    event EventHandler<ClipboardEntry>? ClipReceivedFromPeer;

    bool IsRunning { get; }
    int ListenPort { get; }
    string LocalDeviceName { get; }
    string LocalDeviceId => string.Empty;
    string LocalKeyFingerprint { get; }
    LanSyncErrorState? LastError { get; }

    Task StartAsync(int port, string sharedKey, string deviceName, CancellationToken ct = default);
    Task StopAsync(CancellationToken ct = default);

    Task<IReadOnlyList<LanPeer>> GetPeersAsync(CancellationToken ct = default);
    Task<LanPeer> AddOrUpdatePeerAsync(LanPeer peer, CancellationToken ct = default);
    Task RemovePeerAsync(long peerId, CancellationToken ct = default);

    Task<IReadOnlyList<DiscoveredLanPeer>> DiscoverPeersAsync(int port, TimeSpan timeout, CancellationToken ct = default);
    Task<LanHandshakeResult> TestHandshakeAsync(string host, int port, string sharedKey, CancellationToken ct = default);
    Task<int> ProbePeersHealthAsync(CancellationToken ct = default) => Task.FromResult(0);
    IReadOnlyList<LanSyncTransferLogEntry> GetRecentTransferLogs() => Array.Empty<LanSyncTransferLogEntry>();

    Task<(bool Succeeded, string? ErrorCode, string? ErrorMessage)> SendClipToPeerAsync(
        LanPeer peer,
        ClipboardEntry entry,
        CancellationToken ct = default);

    Task<(int SentCount, int FailedCount)> BroadcastClipAsync(
        ClipboardEntry entry,
        CancellationToken ct = default);

    string ComputeKeyFingerprint(string sharedKey);
}
