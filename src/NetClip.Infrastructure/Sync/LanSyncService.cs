using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Logging;
using NetClip.Core.Models;
using NetClip.Infrastructure.Logging;

namespace NetClip.Infrastructure.Sync;

/// <summary>
/// Real LAN P2P encrypted clipboard synchronization daemon ("Ditto Friends", Protocol v3):
/// - UDP broadcast discovery (listenPort + 1)
/// - Two-phase authenticated TCP protocol (default :23443):
///   Phase 1 ("NC3H", hard <= 4 KB pre-auth cap): O(1) KeyId lookup against in-memory cached
///     PBKDF2-600k master keys + ephemeral NIST P-256 ECDHE-PSK mutual handshake with random challenges,
///     timestamp freshness, nonce/challenge replay cache, and self-reflection rejection.
///   Phase 2 ("NC3P" JSON / "NC3B" binary PNG, only post-auth): Forward-secret directional session keys
///     (C2S / S2C) with per-message random salt + HKDF-SHA256 + AES-256-GCM + full session-bound AAD.
/// </summary>
public sealed class LanSyncService : ILanSyncService
{
    private const string HandshakeMagicHeader = "NC3H";
    private const string DataMagicHeader = "NC3P";
    private const string BinaryDataMagicHeader = "NC3B";
    private const string ErrorMagicHeader = "NCER";
    private const string DiscoveryProbe = "NETCLIP_DISCOVER_V1";
    private const string DiscoveryReplyPrefix = "NETCLIP_HERE_V1|";

    public const int MaxHandshakeFrameBytes = 4096;
    public const int MaxPacketBytes = 64 * 1024 * 1024;
    private const int MaxErrorPacketBytes = 4096;
    private const int MaxConcurrentConnections = 16;
    private const int MaxBroadcastConcurrency = 4;
    private const int MaxReplayCacheEntries = 4096;
    private const int MaxDiscoveredPeers = 64;
    private const int MaxWireFormatsCount = 8;
    private const int MaxTotalWireFormatsBytes = 16 * 1024 * 1024;

    private static readonly TimeSpan MaxClockSkew = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan IncomingHeaderTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan IncomingBodyTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ClientConnectTimeout = TimeSpan.FromSeconds(4);

    private static readonly byte[] HandshakeReqAadPrefix = Encoding.ASCII.GetBytes("NC3H|v3|REQ|");
    private static readonly byte[] HandshakeAckAadPrefix = Encoding.ASCII.GetBytes("NC3H|v3|ACK|");
    private static readonly byte[] DataJsonAadPrefix = Encoding.ASCII.GetBytes("NC3P|v3|DATA|");
    private static readonly byte[] DataBinaryAadPrefix = Encoding.ASCII.GetBytes("NC3B|v3|DATA|");
    private static readonly byte[] ClipAckAadPrefix = Encoding.ASCII.GetBytes("NC3P|v3|ACK|");

    private static readonly string AppVersionString = ResolveAppVersionString();
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan OfflineRetryEntryTtl = TimeSpan.FromMinutes(15);
    private static readonly int[] PortBindRetryDelaysMs = [60, 120, 180, 240];
    private const int MaxTransferLogEntries = 50;
    private const int MaxPendingRetriesPerPeer = 3;

    private static readonly Dictionary<string, string> SafeRemoteErrorKeys = new(StringComparer.Ordinal)
    {
        ["AUTH_TAG_MISMATCH"] = LKeys.Infra_Lan_ErrCodeAuthTagMismatch,
        ["DIRECTION_BLOCKED"] = LKeys.Infra_Lan_ErrCodeDirectionBlocked,
        ["PEER_DISABLED"] = LKeys.Infra_Lan_ErrCodePeerDisabled,
        ["REPLAY_DETECTED"] = LKeys.Infra_Lan_ErrCodeReplayDetected,
        ["UNSUPPORTED_TYPE"] = LKeys.Infra_Lan_ErrCodeUnsupportedType,
        ["CLIP_TOO_LARGE"] = LKeys.Infra_Lan_ErrCodeClipTooLarge,
        ["PORT_BIND_FAILED"] = LKeys.Infra_Lan_ErrCodePortBindFailed,
        ["PROTOCOL_ERROR"] = LKeys.Infra_Lan_ErrCodeProtocolError,
        ["SYNC_REJECTED"] = LKeys.Infra_Lan_ErrCodeSyncRejected
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly ILanPeerRepository _peerRepository;
    private readonly IClipboardHistoryService _historyService;
    private readonly IImageStorageService _imageStorage;
    private readonly ILogger<LanSyncService> _logger;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly SemaphoreSlim _connectionGate = new(MaxConcurrentConnections, MaxConcurrentConnections);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _seenNonces = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<long, Task> _activeClientTasks = new();
    private readonly ConcurrentDictionary<long, (int Failures, DateTimeOffset NextRetryUtc)> _peerBackoff = new();
    private readonly ConcurrentDictionary<long, Queue<(ClipboardEntry Entry, DateTimeOffset EnqueuedUtc)>> _offlineRetryQueues = new();
    private readonly ConcurrentQueue<LanSyncTransferLogEntry> _transferLogs = new();
    private readonly string _localInstanceId = Guid.NewGuid().ToString("N");
    private long _clientTaskSeq;

    // In-memory pre-derived key lookup cache (eliminates per-packet SQLite + PBKDF2 CPU DoS)
    private readonly object _keyCacheLock = new();
    private Dictionary<string, KeyCacheBucket> _keyCacheById = new(StringComparer.Ordinal);
    private IReadOnlyList<LanPeer> _cachedPeers = Array.Empty<LanPeer>();

    private TcpListener? _tcpListener;
    private UdpClient? _udpDiscoveryListener;
    private CancellationTokenSource? _daemonCts;
    private Task? _tcpAcceptLoop;
    private Task? _udpListenLoop;
    private Task? _heartbeatLoop;
    private string _sharedKey = string.Empty;
    private int _disposed;

    public LanSyncService(
        ILanPeerRepository peerRepository,
        IClipboardHistoryService historyService,
        IImageStorageService imageStorage,
        ILogger<LanSyncService>? logger = null)
    {
        _peerRepository = peerRepository;
        _historyService = historyService;
        _imageStorage = imageStorage;
        _logger = logger ?? NullLogger<LanSyncService>.Instance;
        LocalDeviceName = Environment.MachineName;
    }

    public event EventHandler? PeersChanged;
    public event EventHandler<LanSyncErrorState>? SyncErrorOccurred;
    public event EventHandler<ClipboardEntry>? ClipReceivedFromPeer;

    public bool IsRunning { get; private set; }
    public int ListenPort { get; private set; } = AppSettings.DefaultLanSyncPort;
    public string LocalDeviceName { get; private set; }
    public string LocalDeviceId =>
        !string.IsNullOrWhiteSpace(_historyService.CurrentSettings.LanDeviceId)
            ? _historyService.CurrentSettings.LanDeviceId.Trim()
            : _localInstanceId;
    public string LocalKeyFingerprint => ComputeKeyFingerprint(_sharedKey);
    public LanSyncErrorState? LastError { get; private set; }

    public string ComputeKeyFingerprint(string sharedKey) => LanCryptoHelper.ComputeFingerprint(sharedKey);

    public IReadOnlyList<LanSyncTransferLogEntry> GetRecentTransferLogs()
        => _transferLogs.Reverse().ToArray();

    /// <summary>
    /// Determines whether a locally captured clipboard entry should be automatically broadcast to LAN peers.
    /// Enforces transient AllowLanBroadcast, LanSyncEnabled, LanAutoBroadcastEnabled, LanAutoSyncImages,
    /// LanMaxAutoSyncSizeMB, and listener IsRunning.
    /// </summary>
    public static bool ShouldBroadcastCapturedClip(
        ClipboardEntry? captured,
        AppSettings settings,
        ILanSyncService? lanSyncService)
    {
        if (captured is null ||
            !captured.AllowLanBroadcast ||
            !settings.LanSyncEnabled ||
            !settings.LanAutoBroadcastEnabled ||
            lanSyncService is not { IsRunning: true })
        {
            return false;
        }

        if (!settings.LanAutoSyncImages && captured.ContentType == ClipboardContentType.Image)
        {
            return false;
        }

        var maxAutoBytes = (long)Math.Clamp(settings.LanMaxAutoSyncSizeMB, 1, 64) * 1024L * 1024L;
        if (captured.ByteSize > maxAutoBytes)
        {
            return false;
        }

        return true;
    }

    public async Task StartAsync(int port, string sharedKey, string deviceName, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);

            ListenPort = Math.Clamp(port, 1024, 65534);
            _sharedKey = string.IsNullOrWhiteSpace(sharedKey) || sharedKey.Trim().Length < LanCryptoHelper.MinSharedKeyLength
                ? LanCryptoHelper.GenerateRandomSharedKey()
                : sharedKey.Trim();
            LocalDeviceName = string.IsNullOrWhiteSpace(deviceName)
                ? Environment.MachineName
                : deviceName.Trim().Replace('|', '-');

            await RefreshKeyCacheAsync(ct).ConfigureAwait(false);
            _daemonCts = new CancellationTokenSource();

            Exception? bindException = null;
            TcpListener? startedListener = null;
            for (var attempt = 0; attempt <= PortBindRetryDelaysMs.Length; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                TcpListener? candidate = null;
                try
                {
                    candidate = new TcpListener(IPAddress.Any, ListenPort);
                    if (OperatingSystem.IsWindows())
                    {
                        candidate.Server.ExclusiveAddressUse = true;
                    }
                    else
                    {
                        candidate.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    }

                    candidate.Start();
                    startedListener = candidate;
                    bindException = null;
                    break;
                }
                catch (SocketException sockEx) when (
                    attempt < PortBindRetryDelaysMs.Length &&
                    sockEx.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
                {
                    try { candidate?.Stop(); } catch { }
                    try { candidate?.Dispose(); } catch { }
                    bindException = sockEx;
                    await Task.Delay(PortBindRetryDelaysMs[attempt], ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    try { candidate?.Stop(); } catch { }
                    try { candidate?.Dispose(); } catch { }
                    bindException = ex;
                    break;
                }
            }

            if (startedListener is not null)
            {
                _tcpListener = startedListener;
                IsRunning = true;
                if (LastError?.ErrorCode == "PORT_BIND_FAILED")
                {
                    LastError = null;
                }

                _tcpAcceptLoop = Task.Run(() => RunTcpAcceptLoopAsync(_tcpListener, _daemonCts.Token));
                _logger.LanTcpListenerStarted(ListenPort, LocalDeviceName, LocalDeviceId);
            }
            else
            {
                var ex = bindException ?? new SocketException((int)SocketError.AddressAlreadyInUse);
                IsRunning = false;
                var errMsg = Loc.F(LKeys.Infra_Lan_ListenFailed, ListenPort, ex.Message);
                _logger.LanTcpListenerBindFailed(ex, ListenPort, ex.Message);
                var bindError = new LanSyncErrorState(0, LocalDeviceName, $"0.0.0.0:{ListenPort}", "PORT_BIND_FAILED", errMsg, DateTimeOffset.UtcNow);
                LastError = bindError;
                PeersChanged?.Invoke(this, EventArgs.Empty);
                SyncErrorOccurred?.Invoke(this, bindError);
                return;
            }

            try
            {
                var discoveryPort = ListenPort + 1;
                _udpDiscoveryListener = new UdpClient();
                _udpDiscoveryListener.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _udpDiscoveryListener.Client.Bind(new IPEndPoint(IPAddress.Any, discoveryPort));
                _udpDiscoveryListener.EnableBroadcast = true;
                _udpListenLoop = Task.Run(() => RunUdpDiscoveryLoopAsync(_udpDiscoveryListener, _daemonCts.Token));
            }
            catch (Exception ex)
            {
                _logger.LanUdpBindFailed(ListenPort + 1, ex.Message);
            }

            _heartbeatLoop = Task.Run(() => RunHeartbeatLoopAsync(_daemonCts.Token));
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
            if (string.Equals(LastError?.ErrorCode, "PORT_BIND_FAILED", StringComparison.OrdinalIgnoreCase))
            {
                LastError = null;
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public Task<IReadOnlyList<LanPeer>> GetPeersAsync(CancellationToken ct = default)
        => _peerRepository.GetAllAsync(ct);

    public async Task<LanPeer> AddOrUpdatePeerAsync(LanPeer peer, CancellationToken ct = default)
    {
        var normalized = peer with
        {
            DeviceName = string.IsNullOrWhiteSpace(peer.DeviceName) ? peer.Host : peer.DeviceName.Trim(),
            Host = peer.Host.Trim(),
            Port = Math.Clamp(peer.Port, 1, 65535),
            SharedKey = peer.SharedKey.Trim(),
            KeyFingerprint = ComputeKeyFingerprint(peer.SharedKey)
        };

        var saved = await _peerRepository.UpsertAsync(normalized, ct).ConfigureAwait(false);
        await RefreshKeyCacheAsync(ct).ConfigureAwait(false);

        // Clear stale error banner once the peer recovers cleanly
        if (saved.IsOnline && string.IsNullOrEmpty(saved.LastErrorCode) &&
            LastError is not null &&
            (LastError.PeerId == saved.Id ||
             string.Equals(LastError.Endpoint, saved.Endpoint, StringComparison.OrdinalIgnoreCase)))
        {
            LastError = null;
        }

        PeersChanged?.Invoke(this, EventArgs.Empty);
        return saved;
    }

    public async Task RemovePeerAsync(long peerId, CancellationToken ct = default)
    {
        await _peerRepository.DeleteAsync(peerId, ct).ConfigureAwait(false);
        await RefreshKeyCacheAsync(ct).ConfigureAwait(false);
        if (LastError?.PeerId == peerId)
        {
            LastError = null;
        }

        PeersChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<IReadOnlyList<DiscoveredLanPeer>> DiscoverPeersAsync(int port, TimeSpan timeout, CancellationToken ct = default)
    {
        var discoveryPort = Math.Clamp(port, 1024, 65534) + 1;
        var found = new ConcurrentDictionary<string, DiscoveredLanPeer>(StringComparer.OrdinalIgnoreCase);
        var scanStart = Stopwatch.GetTimestamp();

        try
        {
            var probeBytes = Encoding.UTF8.GetBytes(DiscoveryProbe);
            var sw = Stopwatch.StartNew();
            var sockets = new List<UdpClient>();

            try
            {
                // Bind dedicated per-NIC sockets so Windows multi-NIC/VPN routing delivers directed subnet broadcasts reliably
                var nicTargets = LanNetworkHelper.GetDiscoveryInterfaceTargets();
                foreach (var (localAddr, broadcastAddr) in nicTargets)
                {
                    try
                    {
                        var nicUdp = new UdpClient(new IPEndPoint(localAddr, 0));
                        nicUdp.EnableBroadcast = true;
                        sockets.Add(nicUdp);
                        await nicUdp.SendAsync(probeBytes, new IPEndPoint(broadcastAddr, discoveryPort), ct).ConfigureAwait(false);
                    }
                    catch
                    {
                        // Ignore unreachable virtual/VPN interfaces
                    }
                }

                // Fallback general broadcast socket (also handles loopback/single-NIC environments)
                try
                {
                    var fallbackUdp = new UdpClient(0);
                    fallbackUdp.EnableBroadcast = true;
                    sockets.Add(fallbackUdp);
                    await fallbackUdp.SendAsync(probeBytes, new IPEndPoint(IPAddress.Broadcast, discoveryPort), ct).ConfigureAwait(false);
                }
                catch
                {
                    // Ignore broadcast failures on isolated networks
                }

                if (sockets.Count == 0)
                {
                    return Array.Empty<DiscoveredLanPeer>();
                }

                using var deadlineCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadlineCts.CancelAfter(timeout);

                var receiveTasks = sockets.Select(udp => ReceiveDiscoveryRepliesAsync(udp, sw, found, deadlineCts.Token)).ToArray();
                await Task.WhenAll(receiveTasks).ConfigureAwait(false);
            }
            finally
            {
                foreach (var s in sockets)
                {
                    try { s.Dispose(); } catch { }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LanDiscoveryFailed(ex.Message);
        }

        _logger.LanDiscoveryCompleted(discoveryPort, found.Count, Stopwatch.GetElapsedTime(scanStart).TotalMilliseconds);
        return found.Values.OrderBy(p => p.LatencyMs).ToList();
    }

    private async Task ReceiveDiscoveryRepliesAsync(
        UdpClient udp,
        Stopwatch sw,
        ConcurrentDictionary<string, DiscoveredLanPeer> found,
        CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && found.Count < MaxDiscoveredPeers)
        {
            try
            {
                var result = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                var msg = Encoding.UTF8.GetString(result.Buffer);
                if (!msg.StartsWith(DiscoveryReplyPrefix, StringComparison.Ordinal))
                {
                    continue;
                }

                var parts = msg[DiscoveryReplyPrefix.Length..].Split('|');
                if (parts.Length < 4)
                {
                    continue;
                }

                var remoteName = parts[0].Trim();
                if (string.IsNullOrWhiteSpace(remoteName) ||
                    !int.TryParse(parts[1], out var remoteTcpPort) ||
                    remoteTcpPort < 1 || remoteTcpPort > 65535)
                {
                    continue;
                }

                var osVer = parts[2].Trim();
                var appVer = parts[3].Trim();
                var remoteInstanceId = parts.Length >= 5 ? parts[4].Trim() : null;
                var host = LanNetworkHelper.NormalizeRemoteAddress(result.RemoteEndPoint.Address);

                if (!string.IsNullOrEmpty(remoteInstanceId))
                {
                    if (string.Equals(remoteInstanceId, LocalDeviceId, StringComparison.Ordinal) ||
                        string.Equals(remoteInstanceId, _localInstanceId, StringComparison.Ordinal))
                    {
                        continue;
                    }
                }
                else if (string.Equals(remoteName, LocalDeviceName, StringComparison.OrdinalIgnoreCase) &&
                         remoteTcpPort == ListenPort)
                {
                    continue;
                }

                var key = $"{host}:{remoteTcpPort}";
                if (found.Count < MaxDiscoveredPeers || found.ContainsKey(key))
                {
                    found[key] = new DiscoveredLanPeer(
                        remoteName,
                        host,
                        remoteTcpPort,
                        osVer,
                        appVer,
                        Math.Max(1, (int)sw.ElapsedMilliseconds));
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
        }
    }

    public async Task<LanHandshakeResult> TestHandshakeAsync(
        string host,
        int port,
        string sharedKey,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return new LanHandshakeResult(false, ErrorCode: "INVALID_HOST", ErrorMessage: Loc.T(LKeys.Infra_Lan_InvalidHost));
        }

        if (string.IsNullOrWhiteSpace(sharedKey) || sharedKey.Trim().Length < LanCryptoHelper.MinSharedKeyLength)
        {
            return new LanHandshakeResult(
                false,
                ErrorCode: "EMPTY_KEY",
                ErrorMessage: Loc.F(LKeys.Infra_Lan_KeyTooShort, LanCryptoHelper.MinSharedKeyLength));
        }

        var trimmedHost = host.Trim();
        var sw = Stopwatch.StartNew();
        try
        {
            using var client = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(ClientConnectTimeout);

            await client.ConnectAsync(trimmedHost, port, timeoutCts.Token).ConfigureAwait(false);
            await using var stream = client.GetStream();

            var (session, errorCode, errorMessage) = await EstablishClientSessionAsync(
                stream,
                sharedKey,
                purpose: "HANDSHAKE",
                timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();

            if (errorCode is not null || session is null)
            {
                return new LanHandshakeResult(
                    false,
                    LatencyMs: (int)sw.ElapsedMilliseconds,
                    ErrorCode: errorCode ?? "PROTOCOL_ERROR",
                    ErrorMessage: errorMessage ?? Loc.T(LKeys.Infra_Lan_InvalidHandshakeResp));
            }

            using (session)
            {
                var endpoint = $"{trimmedHost}:{port}";
                if (LastError is not null && string.Equals(LastError.Endpoint, endpoint, StringComparison.OrdinalIgnoreCase))
                {
                    LastError = null;
                }

                return new LanHandshakeResult(
                    Success: true,
                    RemoteDeviceName: session.RemoteDeviceName ?? trimmedHost,
                    KeyFingerprint: ComputeKeyFingerprint(sharedKey),
                    LatencyMs: Math.Max(1, (int)sw.ElapsedMilliseconds),
                    RemoteDeviceId: session.RemoteDeviceId);
            }
        }
        catch (AuthenticationTagMismatchException)
        {
            return new LanHandshakeResult(
                false,
                ErrorCode: "AUTH_TAG_MISMATCH",
                ErrorMessage: Loc.T(LKeys.Infra_Lan_KeyVerifyFailed));
        }
        catch (CryptographicException)
        {
            return new LanHandshakeResult(
                false,
                ErrorCode: "AUTH_TAG_MISMATCH",
                ErrorMessage: Loc.T(LKeys.Infra_Lan_KeyVerifyFailed));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new LanHandshakeResult(false, ErrorCode: "CANCELED", ErrorMessage: Loc.T(LKeys.Infra_Lan_HandshakeCanceled));
        }
        catch (OperationCanceledException)
        {
            return new LanHandshakeResult(
                false,
                ErrorCode: "CONNECTION_TIMEOUT",
                ErrorMessage: Loc.F(LKeys.Infra_Lan_ConnectTimeout, trimmedHost, port));
        }
        catch (SocketException ex)
        {
            return new LanHandshakeResult(
                false,
                ErrorCode: "CONNECTION_REFUSED",
                ErrorMessage: Loc.F(LKeys.Infra_Lan_ConnectFailed, trimmedHost, port, ex.SocketErrorCode));
        }
        catch (Exception ex)
        {
            return new LanHandshakeResult(
                false,
                ErrorCode: "SYNC_ERROR",
                ErrorMessage: ex.Message);
        }
    }

    public Task<(bool Succeeded, string? ErrorCode, string? ErrorMessage)> SendClipToPeerAsync(
        LanPeer peer,
        ClipboardEntry entry,
        CancellationToken ct = default)
        => SendClipToPeerInternalAsync(peer, entry, isBackgroundBroadcast: false, ct);

    private async Task<(bool Succeeded, string? ErrorCode, string? ErrorMessage)> SendClipToPeerInternalAsync(
        LanPeer peer,
        ClipboardEntry entry,
        bool isBackgroundBroadcast,
        CancellationToken ct)
    {
        using var syncScope = LogCorrelation.BeginSyncScope(_logger, out _);
        if (!peer.IsEnabled)
        {
            return (false, "PEER_DISABLED", Loc.F(LKeys.Infra_Lan_PeerPaused, peer.DeviceName));
        }

        if (peer.Direction == LanSyncDirection.ReceiveOnly)
        {
            return (false, "DIRECTION_BLOCKED", Loc.F(LKeys.Infra_Lan_PeerReceiveOnly, peer.DeviceName));
        }

        if (entry.ContentType == ClipboardContentType.Files)
        {
            return (false, "UNSUPPORTED_TYPE", Loc.T(LKeys.Infra_Lan_UnsupportedFilePaths));
        }

        var effectiveKey = string.IsNullOrWhiteSpace(peer.SharedKey) ? _sharedKey : peer.SharedKey;
        if (string.IsNullOrWhiteSpace(effectiveKey) || effectiveKey.Trim().Length < LanCryptoHelper.MinSharedKeyLength)
        {
            return (false, "EMPTY_KEY", Loc.F(LKeys.Infra_Lan_PeerEmptyKey, peer.DeviceName));
        }

        var now = DateTimeOffset.UtcNow;
        var sw = Stopwatch.StartNew();
        try
        {
            byte[]? rawImageBytes = null;
            if (entry.ContentType == ClipboardContentType.Image && !string.IsNullOrWhiteSpace(entry.ImagePath))
            {
                var bytes = await _imageStorage.ReadPngAsync(entry.ImagePath, ct).ConfigureAwait(false);
                if (bytes is { Length: > 0 })
                {
                    rawImageBytes = bytes;
                }
            }

            var formats = await _historyService.GetEntryFormatsAsync(entry.Id, ct).ConfigureAwait(false);
            var wireFormats = new List<WireFormatDto>();
            long totalFormatBytes = 0;
            foreach (var f in formats)
            {
                if (wireFormats.Count >= MaxWireFormatsCount || f.Data.Length == 0 || string.IsNullOrWhiteSpace(f.FormatName))
                {
                    continue;
                }

                if (totalFormatBytes + f.Data.Length > MaxTotalWireFormatsBytes)
                {
                    break;
                }

                totalFormatBytes += f.Data.Length;
                wireFormats.Add(new WireFormatDto(f.FormatName, Convert.ToBase64String(f.Data)));
            }

            // Pre-check total payload size against protocol hard cap BEFORE opening TCP connection
            var estimatedBytes = (long)(rawImageBytes?.Length ?? 0) +
                                 Encoding.UTF8.GetByteCount(entry.TextContent ?? string.Empty) +
                                 (totalFormatBytes * 4L / 3L) + 4096L;
            if (estimatedBytes > MaxPacketBytes)
            {
                const string code = "CLIP_TOO_LARGE";
                var msg = Loc.F(LKeys.Infra_Lan_ClipExceedsFrameLimit, MaxPacketBytes / (1024 * 1024));
                _logger.LanClipSendFailed(entry.Id, peer.DeviceName, peer.Endpoint, code, sw.Elapsed.TotalMilliseconds);
                await RecordPeerErrorAsync(peer, code, msg, now, ct).ConfigureAwait(false);
                return (false, code, msg);
            }

            using var client = new TcpClient();
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                connectCts.CancelAfter(ClientConnectTimeout);
                await client.ConnectAsync(peer.Host, peer.Port, connectCts.Token).ConfigureAwait(false);
            }

            // Dynamic transfer timeout scaled by payload size (8s base + 1s/MB, capped at 60s)
            var dynamicTimeoutSeconds = Math.Clamp(8 + (int)(estimatedBytes / (1024 * 1024)), 8, 60);
            using var transferCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            transferCts.CancelAfter(TimeSpan.FromSeconds(dynamicTimeoutSeconds));
            await using var stream = client.GetStream();

            // Phase 1: Authenticated ECDHE-PSK handshake (establishes forward-secret C2S / S2C session keys)
            var (session, hsErrCode, hsErrMsg) = await EstablishClientSessionAsync(
                stream,
                effectiveKey,
                purpose: "CLIP_PUSH",
                transferCts.Token).ConfigureAwait(false);
            if (hsErrCode is not null || session is null)
            {
                var code = hsErrCode ?? "SYNC_REJECTED";
                var msg = hsErrMsg ?? Loc.T(LKeys.Infra_Lan_PeerRejectedOrKeyMismatch);
                _logger.LanClipSendFailed(entry.Id, peer.DeviceName, peer.Endpoint, code, sw.Elapsed.TotalMilliseconds);
                await RecordPeerErrorAsync(peer, code, msg, now, ct).ConfigureAwait(false);
                return (false, code, msg);
            }

            using (session)
            {
                // Phase 2: Send clip encrypted with forward-secret C2S session key + session-bound AAD
                var envelope = new WireEnvelope
                {
                    Type = "CLIP_PUSH",
                    DeviceName = LocalDeviceName,
                    DeviceId = LocalDeviceId,
                    AppVersion = AppVersionString,
                    TimestampUtc = DateTimeOffset.UtcNow,
                    EchoChallengeBase64 = Convert.ToBase64String(session.ServerChallenge),
                    ContentType = (int)entry.ContentType,
                    TextContent = entry.TextContent,
                    ImageBase64 = null,
                    ImageWidth = entry.ImageWidth,
                    ImageHeight = entry.ImageHeight,
                    SourceApp = entry.SourceApp,
                    Formats = wireFormats
                };

                if (rawImageBytes is { Length: > 0 })
                {
                    var binAad = BuildSessionAad(DataBinaryAadPrefix, session.ClientChallenge, session.ServerChallenge);
                    await WriteEncryptedBinaryDataFrameAsync(
                        stream,
                        envelope,
                        rawImageBytes,
                        session.ClientToServerKey,
                        binAad,
                        transferCts.Token).ConfigureAwait(false);
                }
                else
                {
                    var jsonAad = BuildSessionAad(DataJsonAadPrefix, session.ClientChallenge, session.ServerChallenge);
                    await WriteEncryptedDataFrameAsync(
                        stream,
                        DataMagicHeader,
                        envelope,
                        session.ClientToServerKey,
                        jsonAad,
                        transferCts.Token).ConfigureAwait(false);
                }

                // Verify forward-secret CLIP_ACK bound to this exact ephemeral session + fresh timestamp + echoed challenge
                var ackAad = BuildSessionAad(ClipAckAadPrefix, session.ClientChallenge, session.ServerChallenge);
                var (ack, errorCode, errorMessage) = await ReadEncryptedDataFrameAsync(
                    stream,
                    DataMagicHeader,
                    session.ServerToClientKey,
                    ackAad,
                    MaxHandshakeFrameBytes,
                    transferCts.Token).ConfigureAwait(false);
                sw.Stop();

                if (errorCode is not null || ack is null || !string.Equals(ack.Type, "CLIP_ACK", StringComparison.Ordinal))
                {
                    var code = errorCode ?? "SYNC_REJECTED";
                    var msg = errorMessage ?? Loc.T(LKeys.Infra_Lan_PeerRejectedOrKeyMismatch);
                    _logger.LanClipSendFailed(entry.Id, peer.DeviceName, peer.Endpoint, code, sw.Elapsed.TotalMilliseconds);
                    await RecordPeerErrorAsync(peer, code, msg, now, ct).ConfigureAwait(false);
                    return (false, code, msg);
                }

                if (!IsTimestampFresh(ack.TimestampUtc) ||
                    !VerifyEchoChallenge(ack.EchoChallengeBase64, session.ClientChallenge))
                {
                    const string code = "REPLAY_DETECTED";
                    var msg = Loc.T(LKeys.Infra_Lan_AckReplayDetected);
                    _logger.LanClipSendFailed(entry.Id, peer.DeviceName, peer.Endpoint, code, sw.Elapsed.TotalMilliseconds);
                    await RecordPeerErrorAsync(peer, code, msg, now, ct).ConfigureAwait(false);
                    return (false, code, msg);
                }

                if (peer.Id > 0)
                {
                    _peerBackoff.TryRemove(peer.Id, out _);
                    if (!string.IsNullOrWhiteSpace(session.RemoteDeviceId) &&
                        !string.Equals(peer.DeviceId, session.RemoteDeviceId, StringComparison.Ordinal))
                    {
                        await _peerRepository.UpdateEndpointAsync(peer.Id, peer.Host, peer.Port, session.RemoteDeviceName, session.RemoteDeviceId, ct).ConfigureAwait(false);
                        await RefreshKeyCacheAsync(ct).ConfigureAwait(false);
                    }

                    await _peerRepository.UpdateStatusAsync(peer.Id, true, Math.Max(1, (int)sw.ElapsedMilliseconds), null, null, now, ct).ConfigureAwait(false);
                }
            }

            RecordTransferLog("send", peer.DeviceName, peer.Endpoint, entry.ByteSize, Math.Max(1, (int)sw.ElapsedMilliseconds), succeeded: true);
            _logger.LanClipSent(entry.Id, peer.DeviceName, peer.Endpoint, entry.ContentType.ToString(), entry.ByteSize, sw.Elapsed.TotalMilliseconds);

            if (LastError?.PeerId == peer.Id ||
                string.Equals(LastError?.Endpoint, peer.Endpoint, StringComparison.OrdinalIgnoreCase))
            {
                LastError = null;
            }

            PeersChanged?.Invoke(this, EventArgs.Empty);
            return (true, null, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return (false, "CANCELED", Loc.T(LKeys.Infra_Lan_SendCanceled));
        }
        catch (Exception ex)
        {
            var (code, msg) = ClassifyException(ex, peer);
            RecordTransferLog("send", peer.DeviceName, peer.Endpoint, entry.ByteSize, Math.Max(1, (int)sw.ElapsedMilliseconds), succeeded: false, code);

            // During background broadcasts, expected offline states (refused/timeout) trigger backoff + offline retry queue
            // instead of spamming the red security alert banner.
            if (isBackgroundBroadcast && IsExpectedOfflineError(code) && peer.Id > 0)
            {
                RecordPeerOfflineBackoff(peer.Id);
                EnqueueOfflineRetry(peer.Id, entry);
                _logger.LanClipQueuedForOfflineRetry(entry.Id, peer.Id, peer.DeviceName, code);
                await _peerRepository.UpdateStatusAsync(peer.Id, false, null, null, null, now, ct).ConfigureAwait(false);
                PeersChanged?.Invoke(this, EventArgs.Empty);
                return (false, code, msg);
            }

            _logger.LanClipSendFailed(entry.Id, peer.DeviceName, peer.Endpoint, code, sw.Elapsed.TotalMilliseconds);
            await RecordPeerErrorAsync(peer, code, msg, now, ct).ConfigureAwait(false);
            return (false, code, msg);
        }
    }

    public async Task<(int SentCount, int FailedCount)> BroadcastClipAsync(ClipboardEntry entry, CancellationToken ct = default)
    {
        var peers = await _peerRepository.GetAllAsync(ct).ConfigureAwait(false);
        var targets = peers.Where(p => p.IsEnabled && p.Direction != LanSyncDirection.ReceiveOnly).ToList();
        if (targets.Count == 0)
        {
            return (0, 0);
        }

        var sw = Stopwatch.GetTimestamp();
        var now = DateTimeOffset.UtcNow;
        using var throttle = new SemaphoreSlim(MaxBroadcastConcurrency, MaxBroadcastConcurrency);
        var tasks = targets.Select(async p =>
        {
            // Skip peers currently in offline exponential backoff, queueing the clip for delivery once back online
            if (p.Id > 0 && _peerBackoff.TryGetValue(p.Id, out var backoff) && now < backoff.NextRetryUtc)
            {
                EnqueueOfflineRetry(p.Id, entry);
                return (Succeeded: false, ErrorCode: (string?)"PEER_OFFLINE_BACKOFF", ErrorMessage: (string?)Loc.T(LKeys.Infra_Lan_OfflineBackoffQueued));
            }

            await throttle.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await SendClipToPeerInternalAsync(p, entry, isBackgroundBroadcast: true, ct).ConfigureAwait(false);
            }
            finally
            {
                throttle.Release();
            }
        }).ToArray();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        var sent = results.Count(r => r.Succeeded);
        var failed = results.Length - sent;
        _logger.LanClipBroadcastCompleted(entry.Id, targets.Count, sent, failed, Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
        return (sent, failed);
    }

    public async Task<int> ProbePeersHealthAsync(CancellationToken ct = default)
    {
        var peers = await _peerRepository.GetAllAsync(ct).ConfigureAwait(false);
        var enabled = peers.Where(p => p.IsEnabled).ToList();
        if (enabled.Count == 0)
        {
            return 0;
        }

        var onlineCount = 0;
        var now = DateTimeOffset.UtcNow;
        foreach (var peer in enabled)
        {
            ct.ThrowIfCancellationRequested();
            var effectiveKey = string.IsNullOrWhiteSpace(peer.SharedKey) ? _sharedKey : peer.SharedKey;
            if (string.IsNullOrWhiteSpace(effectiveKey) || effectiveKey.Trim().Length < LanCryptoHelper.MinSharedKeyLength)
            {
                continue;
            }

            var res = await TestHandshakeAsync(peer.Host, peer.Port, effectiveKey, ct).ConfigureAwait(false);
            if (res.Success)
            {
                onlineCount++;
                _peerBackoff.TryRemove(peer.Id, out _);

                if (peer.Id > 0)
                {
                    if (!string.IsNullOrWhiteSpace(res.RemoteDeviceId) &&
                        !string.Equals(peer.DeviceId, res.RemoteDeviceId, StringComparison.Ordinal))
                    {
                        await _peerRepository.UpdateEndpointAsync(peer.Id, peer.Host, peer.Port, res.RemoteDeviceName, res.RemoteDeviceId, ct).ConfigureAwait(false);
                        await RefreshKeyCacheAsync(ct).ConfigureAwait(false);
                    }

                    await _peerRepository.UpdateStatusAsync(peer.Id, true, res.LatencyMs, null, null, now, ct).ConfigureAwait(false);
                    if (!peer.IsOnline)
                    {
                        _logger.LanPeerTransitionedOnline(peer.Id, peer.DeviceName, peer.Endpoint, res.LatencyMs);
                    }
                    if (LastError?.PeerId == peer.Id)
                    {
                        LastError = null;
                    }

                    // Peer recovered -> drain any queued offline clips automatically
                    await DrainOfflineRetryQueueAsync(peer, ct).ConfigureAwait(false);
                }
            }
            else if (peer.Id > 0)
            {
                if (IsExpectedOfflineError(res.ErrorCode))
                {
                    RecordPeerOfflineBackoff(peer.Id);
                    await _peerRepository.UpdateStatusAsync(peer.Id, false, null, null, null, now, ct).ConfigureAwait(false);
                    if (peer.IsOnline)
                    {
                        _logger.LanPeerTransitionedOffline(peer.Id, peer.DeviceName, peer.Endpoint, res.ErrorCode ?? "OFFLINE");
                    }
                }
                else
                {
                    if (peer.IsOnline)
                    {
                        _logger.LanPeerTransitionedOffline(peer.Id, peer.DeviceName, peer.Endpoint, res.ErrorCode ?? "SYNC_ERROR");
                    }

                    await RecordPeerErrorAsync(peer, res.ErrorCode ?? "SYNC_ERROR", res.ErrorMessage ?? Loc.T(LKeys.Infra_Lan_HeartbeatFailed), now, ct).ConfigureAwait(false);
                }
            }
        }

        PeersChanged?.Invoke(this, EventArgs.Empty);
        return onlineCount;
    }

    private async Task RunHeartbeatLoopAsync(CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(HeartbeatInterval);
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (!IsRunning || !_historyService.CurrentSettings.LanHeartbeatEnabled)
                {
                    continue;
                }

                try
                {
                    await ProbePeersHealthAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LanHeartbeatCycleSkipped(ex.Message);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static bool IsExpectedOfflineError(string? code) =>
        code is "CONNECTION_REFUSED" or "CONNECTION_TIMEOUT";

    private void RecordPeerOfflineBackoff(long peerId)
    {
        var now = DateTimeOffset.UtcNow;
        _peerBackoff.AddOrUpdate(
            peerId,
            _ => (1, now.AddSeconds(30)),
            (_, prev) =>
            {
                var failures = Math.Min(prev.Failures + 1, 5);
                var delaySec = Math.Min(300, 30 * (1 << (failures - 1)));
                return (failures, now.AddSeconds(delaySec));
            });
    }

    private void EnqueueOfflineRetry(long peerId, ClipboardEntry entry)
    {
        if (peerId <= 0 || entry.ContentType == ClipboardContentType.Files)
        {
            return;
        }

        var queue = _offlineRetryQueues.GetOrAdd(peerId, _ => new Queue<(ClipboardEntry, DateTimeOffset)>());
        lock (queue)
        {
            while (queue.Count >= MaxPendingRetriesPerPeer)
            {
                queue.Dequeue();
            }

            queue.Enqueue((entry, DateTimeOffset.UtcNow));
        }
    }

    private async Task DrainOfflineRetryQueueAsync(LanPeer peer, CancellationToken ct)
    {
        if (peer.Id <= 0 || peer.Direction == LanSyncDirection.ReceiveOnly || !peer.IsEnabled)
        {
            return;
        }

        if (!_offlineRetryQueues.TryGetValue(peer.Id, out var queue))
        {
            return;
        }

        List<ClipboardEntry> pending;
        var cutoff = DateTimeOffset.UtcNow - OfflineRetryEntryTtl;
        lock (queue)
        {
            if (queue.Count == 0)
            {
                return;
            }

            pending = new List<ClipboardEntry>(queue.Count);
            while (queue.Count > 0)
            {
                var (item, enqueuedUtc) = queue.Dequeue();
                if (enqueuedUtc >= cutoff)
                {
                    pending.Add(item);
                }
            }
        }

        foreach (var entry in pending)
        {
            if (ct.IsCancellationRequested) break;
            var (ok, _, _) = await SendClipToPeerInternalAsync(peer, entry, isBackgroundBroadcast: true, ct).ConfigureAwait(false);
            if (!ok)
            {
                break;
            }
        }
    }

    private void RecordTransferLog(
        string direction,
        string peerName,
        string endpoint,
        long byteSize,
        int durationMs,
        bool succeeded,
        string? errorCode = null)
    {
        _transferLogs.Enqueue(new LanSyncTransferLogEntry(
            DateTimeOffset.UtcNow,
            direction,
            peerName,
            endpoint,
            byteSize,
            durationMs,
            succeeded,
            errorCode));
        while (_transferLogs.Count > MaxTransferLogEntries)
        {
            _transferLogs.TryDequeue(out _);
        }
    }

    private async Task<(EstablishedSession? Session, string? ErrorCode, string? ErrorMessage)> EstablishClientSessionAsync(
        NetworkStream stream,
        string sharedKey,
        string purpose,
        CancellationToken ct)
    {
        var masterKey = LanCryptoHelper.DeriveKey(sharedKey);
        byte[]? keyId = null;
        try
        {
            keyId = LanCryptoHelper.ComputeKeyId(masterKey);
            var clientChallenge = new byte[LanCryptoHelper.ChallengeSize];
            RandomNumberGenerator.Fill(clientChallenge);

            var (clientEcdh, clientPub64) = LanCryptoHelper.CreateEphemeralKeyPair();
            using (clientEcdh)
            {
                var hello = new HandshakeEnvelope
                {
                    Type = "SESSION_HELLO",
                    Purpose = purpose,
                    DeviceName = LocalDeviceName,
                    DeviceId = LocalDeviceId,
                    AppVersion = AppVersionString,
                    TimestampUtc = DateTimeOffset.UtcNow,
                    ChallengeBase64 = Convert.ToBase64String(clientChallenge),
                    EphemeralPubKeyBase64 = Convert.ToBase64String(clientPub64)
                };

                var reqAad = BuildHandshakeReqAad(keyId);
                await WriteHandshakeRequestFrameAsync(stream, hello, masterKey, keyId, reqAad, ct).ConfigureAwait(false);

                var ackAad = BuildHandshakeAckAad(keyId, clientChallenge);
                var (ack, errCode, errMsg) = await ReadHandshakeAckFrameAsync(stream, masterKey, ackAad, ct).ConfigureAwait(false);
                if (errCode is not null)
                {
                    return (null, errCode, errMsg);
                }

                if (ack is null || !string.Equals(ack.Type, "SESSION_HELLO_ACK", StringComparison.Ordinal))
                {
                    return (null, "PROTOCOL_ERROR", Loc.T(LKeys.Infra_Lan_InvalidHandshakeResp));
                }

                if (!IsTimestampFresh(ack.TimestampUtc))
                {
                    return (null, "REPLAY_DETECTED", Loc.T(LKeys.Infra_Lan_HandshakeTimestampExpired));
                }

                if (string.Equals(ack.DeviceId, LocalDeviceId, StringComparison.Ordinal))
                {
                    return (null, "REPLAY_DETECTED", Loc.T(LKeys.Infra_Lan_HandshakeSelfReflected));
                }

                if (!VerifyEchoChallenge(ack.EchoChallengeBase64, clientChallenge) ||
                    !TryDecodeExactBytes(ack.ServerChallengeBase64, LanCryptoHelper.ChallengeSize, out var serverChallenge) ||
                    !TryDecodeExactBytes(ack.EphemeralPubKeyBase64, LanCryptoHelper.EphemeralPublicKeySize, out var serverPub64))
                {
                    return (null, "PROTOCOL_ERROR", Loc.T(LKeys.Infra_Lan_HandshakeChallengeFailed));
                }

                var ecdheSecret = LanCryptoHelper.DeriveEcdheSharedSecret(clientEcdh, serverPub64);
                try
                {
                    var (c2sKey, s2cKey) = LanCryptoHelper.DeriveSessionKeys(
                        masterKey,
                        ecdheSecret,
                        clientChallenge,
                        serverChallenge,
                        keyId);

                    return (new EstablishedSession(
                        c2sKey,
                        s2cKey,
                        clientChallenge,
                        serverChallenge,
                        ack.DeviceName,
                        ack.DeviceId), null, null);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(ecdheSecret);
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(masterKey);
            if (keyId is not null)
            {
                CryptographicOperations.ZeroMemory(keyId);
            }
        }
    }

    private async Task RecordPeerErrorAsync(LanPeer peer, string errorCode, string errorMessage, DateTimeOffset attemptUtc, CancellationToken ct)
    {
        if (peer.Id > 0)
        {
            await _peerRepository.UpdateStatusAsync(peer.Id, false, null, errorCode, errorMessage, attemptUtc, ct).ConfigureAwait(false);
        }

        var error = new LanSyncErrorState(peer.Id, peer.DeviceName, peer.Endpoint, errorCode, errorMessage, attemptUtc);
        LastError = error;
        PeersChanged?.Invoke(this, EventArgs.Empty);
        SyncErrorOccurred?.Invoke(this, error);
    }

    private async Task RunTcpAcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                if (!await _connectionGate.WaitAsync(0, ct).ConfigureAwait(false))
                {
                    _logger.LanMaxConnectionsRejected();
                    client.Dispose();
                    continue;
                }

                var taskId = Interlocked.Increment(ref _clientTaskSeq);
                var clientTask = Task.Run(async () =>
                {
                    try
                    {
                        await HandleIncomingClientAsync(client, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        _activeClientTasks.TryRemove(taskId, out _);
                        try { _connectionGate.Release(); } catch (ObjectDisposedException) { }
                    }
                }, CancellationToken.None);
                _activeClientTasks[taskId] = clientTask;
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LanTcpAcceptError(ex.Message);
            }
        }
    }

    private async Task HandleIncomingClientAsync(TcpClient client, CancellationToken ct)
    {
        using var syncScope = LogCorrelation.BeginSyncScope(_logger, out _);
        var startedAt = Stopwatch.GetTimestamp();
        var remoteIp = "unknown";
        using (client)
        {
            try
            {
                remoteIp = LanNetworkHelper.NormalizeRemoteAddress((client.Client.RemoteEndPoint as IPEndPoint)?.Address);
                await using var stream = client.GetStream();

                // Phase 1: Strictly enforce NC3H magic and <= 4 KB cap BEFORE allocating any payload buffer
                var handshakeRead = await ReadIncomingHandshakeFrameAsync(stream, ct).ConfigureAwait(false);
                if (handshakeRead is null)
                {
                    return;
                }

                var (keyId, rawHandshakePacket) = handshakeRead.Value;
                var keyIdHex = Convert.ToHexString(keyId);

                CancellationTokenSource ioCts;
                try
                {
                    ioCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                using (ioCts)
                {
                    ioCts.CancelAfter(IncomingBodyTimeout);

                    // O(1) lookup against in-memory pre-derived key cache (ZERO SQLite & ZERO PBKDF2 per incoming packet)
                    if (!TryResolveCachedKey(keyIdHex, remoteIp, remoteDeviceName: null, out var matchedMasterKey, out var matchedPeer))
                    {
                        _logger.LanSecurityHandshakeRejected(remoteIp, "unknown_key_id");
                        await WritePlainErrorFrameAsync(stream, "AUTH_TAG_MISMATCH", Loc.T(LKeys.Infra_Lan_ServerKeyVerifyFailed), ioCts.Token).ConfigureAwait(false);
                        return;
                    }

                    try
                    {
                        var reqAad = BuildHandshakeReqAad(keyId);
                        HandshakeEnvelope? hello;
                        try
                        {
                            var plainHello = LanCryptoHelper.DecryptWithKey(rawHandshakePacket, matchedMasterKey, reqAad);
                            hello = JsonSerializer.Deserialize<HandshakeEnvelope>(plainHello, JsonOptions);
                        }
                        catch (CryptographicException)
                        {
                            _logger.LanSecurityHandshakeRejected(remoteIp, "auth_tag_mismatch");
                            await WritePlainErrorFrameAsync(stream, "AUTH_TAG_MISMATCH", Loc.T(LKeys.Infra_Lan_ServerKeyVerifyFailed), ioCts.Token).ConfigureAwait(false);
                            return;
                        }
                        catch (JsonException)
                        {
                            _logger.LanSecurityHandshakeRejected(remoteIp, "invalid_handshake_json");
                            await WritePlainErrorFrameAsync(stream, "PROTOCOL_ERROR", Loc.T(LKeys.Infra_Lan_ServerInvalidHandshakeJson), ioCts.Token).ConfigureAwait(false);
                            return;
                        }

                        if (hello is null ||
                            !string.Equals(hello.Type, "SESSION_HELLO", StringComparison.Ordinal) ||
                            !TryDecodeExactBytes(hello.ChallengeBase64, LanCryptoHelper.ChallengeSize, out var clientChallenge) ||
                            !TryDecodeExactBytes(hello.EphemeralPubKeyBase64, LanCryptoHelper.EphemeralPublicKeySize, out var clientPub64))
                        {
                            _logger.LanSecurityHandshakeRejected(remoteIp, "invalid_session_hello");
                            await WritePlainErrorFrameAsync(stream, "PROTOCOL_ERROR", Loc.T(LKeys.Infra_Lan_ServerInvalidHandshakeReq), ioCts.Token).ConfigureAwait(false);
                            return;
                        }

                        // Self-reflection guard
                        if (string.IsNullOrWhiteSpace(hello.DeviceId) ||
                            string.Equals(hello.DeviceId, LocalDeviceId, StringComparison.Ordinal))
                        {
                            _logger.LanSecurityHandshakeRejected(remoteIp, "self_reflection");
                            await WritePlainErrorFrameAsync(stream, "REPLAY_DETECTED", Loc.T(LKeys.Infra_Lan_ServerSelfReflectedFrame), ioCts.Token).ConfigureAwait(false);
                            return;
                        }

                        // Re-resolve matchedPeer with authenticated hello.DeviceId + hello.DeviceName (supports DHCP auto-roam & hostname SendOnly)
                        matchedPeer = TryMatchPeerByIdentity(keyIdHex, remoteIp, hello.DeviceName, hello.DeviceId) ?? matchedPeer;

                        // Replay protection: timestamp freshness + unique (salt, nonce, challenge) registration
                        var replayKey = string.Concat(
                            "H:",
                            Convert.ToHexString(rawHandshakePacket, 0, LanCryptoHelper.SaltSize + LanCryptoHelper.NonceSize),
                            ":",
                            Convert.ToHexString(clientChallenge));
                        if (!IsTimestampFresh(hello.TimestampUtc) || !TryRegisterNonce(replayKey, DateTimeOffset.UtcNow))
                        {
                            _logger.LanSecurityHandshakeRejected(remoteIp, "stale_or_replayed_handshake");
                            await WritePlainErrorFrameAsync(stream, "REPLAY_DETECTED", Loc.T(LKeys.Infra_Lan_ServerReplayFrame), ioCts.Token).ConfigureAwait(false);
                            return;
                        }

                        var isClipPush = string.Equals(hello.Purpose, "CLIP_PUSH", StringComparison.Ordinal);
                        if (isClipPush)
                        {
                            if (_historyService.CurrentSettings.LanRequirePairedPeerWhitelist && matchedPeer is null)
                            {
                                _logger.LanSecurityPolicyBlocked(remoteIp, hello.DeviceName ?? "(unknown)", "strict_whitelist");
                                await WritePlainErrorFrameAsync(stream, "SYNC_REJECTED", Loc.T(LKeys.Infra_Lan_ServerWhitelistOnly), ioCts.Token).ConfigureAwait(false);
                                return;
                            }

                            if (matchedPeer is { IsEnabled: false })
                            {
                                _logger.LanSecurityPolicyBlocked(remoteIp, matchedPeer.DeviceName, "peer_disabled");
                                await WritePlainErrorFrameAsync(stream, "DIRECTION_BLOCKED", Loc.T(LKeys.Infra_Lan_ServerPeerPaused), ioCts.Token).ConfigureAwait(false);
                                return;
                            }

                            if (matchedPeer is { Direction: LanSyncDirection.SendOnly })
                            {
                                _logger.LanSecurityPolicyBlocked(remoteIp, matchedPeer.DeviceName, "peer_send_only");
                                await WritePlainErrorFrameAsync(stream, "DIRECTION_BLOCKED", Loc.T(LKeys.Infra_Lan_ServerDirectionBlocked), ioCts.Token).ConfigureAwait(false);
                                return;
                            }
                        }

                        // Derive ephemeral forward-secret directional session keys (C2S / S2C)
                        var serverChallenge = new byte[LanCryptoHelper.ChallengeSize];
                        RandomNumberGenerator.Fill(serverChallenge);

                        var (serverEcdh, serverPub64) = LanCryptoHelper.CreateEphemeralKeyPair();
                        byte[] c2sKey;
                        byte[] s2cKey;
                        using (serverEcdh)
                        {
                            var ecdheSecret = LanCryptoHelper.DeriveEcdheSharedSecret(serverEcdh, clientPub64);
                            try
                            {
                                (c2sKey, s2cKey) = LanCryptoHelper.DeriveSessionKeys(
                                    matchedMasterKey,
                                    ecdheSecret,
                                    clientChallenge,
                                    serverChallenge,
                                    keyId);
                            }
                            finally
                            {
                                CryptographicOperations.ZeroMemory(ecdheSecret);
                            }
                        }

                        try
                        {
                            var helloAck = new HandshakeEnvelope
                            {
                                Type = "SESSION_HELLO_ACK",
                                Purpose = hello.Purpose,
                                DeviceName = LocalDeviceName,
                                DeviceId = LocalDeviceId,
                                AppVersion = AppVersionString,
                                TimestampUtc = DateTimeOffset.UtcNow,
                                EchoChallengeBase64 = Convert.ToBase64String(clientChallenge),
                                ServerChallengeBase64 = Convert.ToBase64String(serverChallenge),
                                EphemeralPubKeyBase64 = Convert.ToBase64String(serverPub64)
                            };

                            if (!isClipPush)
                            {
                                await AutoRoamAndMarkIncomingPeerOnlineAsync(matchedPeer, remoteIp, hello.DeviceName, hello.DeviceId, ioCts.Token).ConfigureAwait(false);
                            }

                            var ackAad = BuildHandshakeAckAad(keyId, clientChallenge);
                            await WriteEncryptedDataFrameAsync(
                                stream,
                                HandshakeMagicHeader,
                                helloAck,
                                matchedMasterKey,
                                ackAad,
                                ioCts.Token).ConfigureAwait(false);

                            if (!isClipPush)
                            {
                                return;
                            }

                            // Phase 2: Authenticated & forward-secret data frame (now permitted up to MaxPacketBytes)
                            var dataRead = await ReadAuthenticatedDataFrameAsync(stream, ioCts.Token).ConfigureAwait(false);
                            if (dataRead is null)
                            {
                                return;
                            }

                            var (dataMagic, encryptedDataPayload) = dataRead.Value;
                            var isBinaryFrame = string.Equals(dataMagic, BinaryDataMagicHeader, StringComparison.Ordinal);
                            var dataAad = BuildSessionAad(
                                isBinaryFrame ? DataBinaryAadPrefix : DataJsonAadPrefix,
                                clientChallenge,
                                serverChallenge);

                            if (!TryDecryptPhase2Frame(
                                    encryptedDataPayload,
                                    c2sKey,
                                    dataAad,
                                    isBinaryFrame,
                                    out var envelope,
                                    out var binaryAttachment) ||
                                envelope is null)
                            {
                                _logger.LanSecurityDataFrameRejected(remoteIp, "phase2_auth_tag_mismatch", isBinaryFrame ? "BINARY" : "JSON");
                                await WritePlainErrorFrameAsync(stream, "AUTH_TAG_MISMATCH", Loc.T(LKeys.Infra_Lan_ServerSessionAuthFailed), ioCts.Token).ConfigureAwait(false);
                                return;
                            }

                            if (!string.Equals(envelope.Type, "CLIP_PUSH", StringComparison.Ordinal))
                            {
                                _logger.LanSecurityDataFrameRejected(remoteIp, "unknown_frame_type", envelope.Type ?? "(null)");
                                await WritePlainErrorFrameAsync(stream, "PROTOCOL_ERROR", Loc.T(LKeys.Infra_Lan_ServerInvalidFrameType), ioCts.Token).ConfigureAwait(false);
                                return;
                            }

                            if (!IsTimestampFresh(envelope.TimestampUtc) ||
                                !VerifyEchoChallenge(envelope.EchoChallengeBase64, serverChallenge))
                            {
                                _logger.LanSecurityDataFrameRejected(remoteIp, "stale_or_unauthenticated_phase2", envelope.Type);
                                await WritePlainErrorFrameAsync(stream, "REPLAY_DETECTED", Loc.T(LKeys.Infra_Lan_ServerExpiredOrSessionMismatch), ioCts.Token).ConfigureAwait(false);
                                return;
                            }

                            if (!Enum.IsDefined(typeof(ClipboardContentType), envelope.ContentType))
                            {
                                await WritePlainErrorFrameAsync(stream, "PROTOCOL_ERROR", Loc.T(LKeys.Infra_Lan_ServerInvalidContentType), ioCts.Token).ConfigureAwait(false);
                                return;
                            }

                            var contentType = (ClipboardContentType)envelope.ContentType;
                            if (contentType == ClipboardContentType.Files)
                            {
                                await WritePlainErrorFrameAsync(stream, "UNSUPPORTED_TYPE", Loc.T(LKeys.Infra_Lan_ServerUnsupportedFiles), ioCts.Token).ConfigureAwait(false);
                                return;
                            }

                            byte[]? imageBytes = binaryAttachment is { Length: > 0 } ? binaryAttachment : null;
                            if (imageBytes is null && contentType == ClipboardContentType.Image && !string.IsNullOrWhiteSpace(envelope.ImageBase64))
                            {
                                try
                                {
                                    imageBytes = Convert.FromBase64String(envelope.ImageBase64);
                                }
                                catch (FormatException)
                                {
                                    await WritePlainErrorFrameAsync(stream, "PROTOCOL_ERROR", Loc.T(LKeys.Infra_Lan_ServerCorruptImageBase64), ioCts.Token).ConfigureAwait(false);
                                    return;
                                }
                            }

                            int? validatedImgW = envelope.ImageWidth;
                            int? validatedImgH = envelope.ImageHeight;
                            if (contentType == ClipboardContentType.Image)
                            {
                                if (imageBytes is null ||
                                    !LanNetworkHelper.TryValidatePngPayload(
                                        imageBytes,
                                        envelope.ImageWidth,
                                        envelope.ImageHeight,
                                        out validatedImgW,
                                        out validatedImgH))
                                {
                                    _logger.LanSecurityInvalidPngRejected(remoteIp);
                                    await WritePlainErrorFrameAsync(stream, "PROTOCOL_ERROR", Loc.T(LKeys.Infra_Lan_ServerInvalidPng), ioCts.Token).ConfigureAwait(false);
                                    return;
                                }
                            }

                            var formats = new List<ClipboardFormatData>();
                            if (envelope.Formats is not null)
                            {
                                long decodedFormatBytes = 0;
                                foreach (var f in envelope.Formats)
                                {
                                    if (formats.Count >= MaxWireFormatsCount)
                                    {
                                        break;
                                    }

                                    if (string.IsNullOrWhiteSpace(f.FormatName) || string.IsNullOrWhiteSpace(f.DataBase64))
                                    {
                                        continue;
                                    }

                                    // Pre-decode Base64 size budget check before allocating byte[]
                                    var estimatedDecoded = (f.DataBase64.Length * 3L) / 4L;
                                    if (estimatedDecoded <= 0 || decodedFormatBytes + estimatedDecoded > MaxTotalWireFormatsBytes)
                                    {
                                        continue;
                                    }

                                    try
                                    {
                                        var decoded = Convert.FromBase64String(f.DataBase64);
                                        if (decoded.Length > 0 && decodedFormatBytes + decoded.Length <= MaxTotalWireFormatsBytes)
                                        {
                                            decodedFormatBytes += decoded.Length;
                                            formats.Add(new ClipboardFormatData(f.FormatName, decoded));
                                        }
                                    }
                                    catch (FormatException)
                                    {
                                        // Skip malformed format entry safely
                                    }
                                }
                            }

                            var payload = new ClipboardPayload
                            {
                                ContentType = contentType,
                                TextContent = envelope.TextContent,
                                ImagePngBytes = imageBytes,
                                ImageWidth = validatedImgW,
                                ImageHeight = validatedImgH,
                                SourceApp = envelope.SourceApp,
                                AdditionalFormats = formats
                            };

                            var saved = await _historyService.IngestLanClipAsync(
                                payload,
                                envelope.DeviceName ?? hello.DeviceName ?? remoteIp,
                                remoteIp,
                                ioCts.Token).ConfigureAwait(false);

                            if (saved is null)
                            {
                                await WritePlainErrorFrameAsync(stream, "SYNC_REJECTED", Loc.T(LKeys.Infra_Lan_ServerPolicyRejected), ioCts.Token).ConfigureAwait(false);
                                return;
                            }

                            var peerLabel = envelope.DeviceName ?? hello.DeviceName ?? remoteIp;
                            RecordTransferLog("receive", peerLabel, remoteIp, saved.ByteSize, 1, succeeded: true);
                            _logger.LanClipReceived(saved.Id, peerLabel, remoteIp, saved.ContentType.ToString(), saved.ByteSize, Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
                            await AutoRoamAndMarkIncomingPeerOnlineAsync(matchedPeer, remoteIp, hello.DeviceName, hello.DeviceId, ioCts.Token).ConfigureAwait(false);

                            var clipAck = new WireEnvelope
                            {
                                Type = "CLIP_ACK",
                                DeviceName = LocalDeviceName,
                                DeviceId = LocalDeviceId,
                                TimestampUtc = DateTimeOffset.UtcNow,
                                EchoChallengeBase64 = Convert.ToBase64String(clientChallenge)
                            };
                            var clipAckAad = BuildSessionAad(ClipAckAadPrefix, clientChallenge, serverChallenge);
                            await WriteEncryptedDataFrameAsync(
                                stream,
                                DataMagicHeader,
                                clipAck,
                                s2cKey,
                                clipAckAad,
                                ioCts.Token).ConfigureAwait(false);

                            ClipReceivedFromPeer?.Invoke(this, saved);
                        }
                        finally
                        {
                            CryptographicOperations.ZeroMemory(c2sKey);
                            CryptographicOperations.ZeroMemory(s2cKey);
                        }
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(matchedMasterKey);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LanIncomingConnectionEnded(remoteIp, ex.Message);
            }
        }
    }

    private async Task RefreshKeyCacheAsync(CancellationToken ct)
    {
        var peers = await _peerRepository.GetAllAsync(ct).ConfigureAwait(false);
        var nextCache = new Dictionary<string, KeyCacheBucket>(StringComparer.Ordinal);

        if (!string.IsNullOrWhiteSpace(_sharedKey) && _sharedKey.Trim().Length >= LanCryptoHelper.MinSharedKeyLength)
        {
            var localMaster = LanCryptoHelper.DeriveKey(_sharedKey);
            var localKeyIdHex = Convert.ToHexString(LanCryptoHelper.ComputeKeyId(localMaster));
            nextCache[localKeyIdHex] = new KeyCacheBucket(localMaster, isLocalKey: true);
        }

        foreach (var peer in peers)
        {
            if (string.IsNullOrWhiteSpace(peer.SharedKey) || peer.SharedKey.Trim().Length < LanCryptoHelper.MinSharedKeyLength)
            {
                continue;
            }

            var peerMaster = LanCryptoHelper.DeriveKey(peer.SharedKey);
            var peerKeyIdHex = Convert.ToHexString(LanCryptoHelper.ComputeKeyId(peerMaster));
            if (nextCache.TryGetValue(peerKeyIdHex, out var existing))
            {
                CryptographicOperations.ZeroMemory(peerMaster);
                existing.Peers.Add(peer);
            }
            else
            {
                var bucket = new KeyCacheBucket(peerMaster, isLocalKey: false);
                bucket.Peers.Add(peer);
                nextCache[peerKeyIdHex] = bucket;
            }
        }

        Dictionary<string, KeyCacheBucket> oldCache;
        lock (_keyCacheLock)
        {
            oldCache = _keyCacheById;
            _keyCacheById = nextCache;
            _cachedPeers = peers;
        }

        ZeroKeyCacheBuckets(oldCache);
    }

    private void ClearKeyCache()
    {
        Dictionary<string, KeyCacheBucket> oldCache;
        lock (_keyCacheLock)
        {
            oldCache = _keyCacheById;
            _keyCacheById = new Dictionary<string, KeyCacheBucket>(StringComparer.Ordinal);
            _cachedPeers = Array.Empty<LanPeer>();
        }

        ZeroKeyCacheBuckets(oldCache);
    }

    private static void ZeroKeyCacheBuckets(Dictionary<string, KeyCacheBucket> buckets)
    {
        foreach (var bucket in buckets.Values)
        {
            CryptographicOperations.ZeroMemory(bucket.MasterKey);
        }

        buckets.Clear();
    }

    private bool TryResolveCachedKey(
        string keyIdHex,
        string remoteIp,
        string? remoteDeviceName,
        out byte[] masterKeyCopy,
        out LanPeer? matchedPeer)
    {
        masterKeyCopy = Array.Empty<byte>();
        matchedPeer = null;

        lock (_keyCacheLock)
        {
            if (!_keyCacheById.TryGetValue(keyIdHex, out var bucket))
            {
                return false;
            }

            masterKeyCopy = new byte[LanCryptoHelper.KeySize];
            Buffer.BlockCopy(bucket.MasterKey, 0, masterKeyCopy, 0, LanCryptoHelper.KeySize);

            matchedPeer = MatchPeerLocked(bucket, remoteIp, remoteDeviceName);
            return true;
        }
    }

    private LanPeer? TryMatchPeerByIdentity(string keyIdHex, string remoteIp, string? remoteDeviceName, string? remoteDeviceId)
    {
        lock (_keyCacheLock)
        {
            return _keyCacheById.TryGetValue(keyIdHex, out var bucket)
                ? MatchPeerLocked(bucket, remoteIp, remoteDeviceName, remoteDeviceId)
                : null;
        }
    }

    private LanPeer? MatchPeerLocked(
        KeyCacheBucket bucket,
        string remoteIp,
        string? remoteDeviceName,
        string? remoteDeviceId = null)
    {
        // 1. Highest-priority match: persistent DeviceId (survives DHCP IP changes)
        if (!string.IsNullOrWhiteSpace(remoteDeviceId))
        {
            var byBucketId = bucket.Peers.FirstOrDefault(p =>
                string.Equals(p.DeviceId, remoteDeviceId, StringComparison.Ordinal));
            if (byBucketId is not null) return byBucketId;

            var byAnyId = _cachedPeers.FirstOrDefault(p =>
                string.Equals(p.DeviceId, remoteDeviceId, StringComparison.Ordinal));
            if (byAnyId is not null) return byAnyId;
        }

        // 2. IP match within key bucket
        var byBucketIp = bucket.Peers.FirstOrDefault(p =>
            string.Equals(p.Host, remoteIp, StringComparison.OrdinalIgnoreCase));
        if (byBucketIp is not null) return byBucketIp;

        // 3. Hostname / DeviceName match within key bucket
        if (!string.IsNullOrWhiteSpace(remoteDeviceName))
        {
            var byBucketName = bucket.Peers.FirstOrDefault(p =>
                string.Equals(p.Host, remoteDeviceName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.DeviceName, remoteDeviceName, StringComparison.OrdinalIgnoreCase));
            if (byBucketName is not null) return byBucketName;
        }

        // 4. Fallback IP or hostname across all cached peers
        var byAnyIp = _cachedPeers.FirstOrDefault(p =>
            string.Equals(p.Host, remoteIp, StringComparison.OrdinalIgnoreCase));
        if (byAnyIp is not null) return byAnyIp;

        if (!string.IsNullOrWhiteSpace(remoteDeviceName))
        {
            var byAnyName = _cachedPeers.FirstOrDefault(p =>
                string.Equals(p.Host, remoteDeviceName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.DeviceName, remoteDeviceName, StringComparison.OrdinalIgnoreCase));
            if (byAnyName is not null) return byAnyName;
        }

        return !bucket.IsLocalKey ? bucket.Peers.FirstOrDefault() : null;
    }

    private async Task AutoRoamAndMarkIncomingPeerOnlineAsync(
        LanPeer? peer,
        string remoteIp,
        string? remoteDeviceName,
        string? remoteDeviceId,
        CancellationToken ct)
    {
        if (peer is null || peer.Id <= 0)
        {
            return;
        }

        try
        {
            var now = DateTimeOffset.UtcNow;
            _peerBackoff.TryRemove(peer.Id, out _);

            // Auto-roam DHCP IP changes when an authenticated peer matched by persistent DeviceId arrives from a new IP
            var shouldUpdateEndpoint =
                (!string.IsNullOrWhiteSpace(remoteDeviceId) && !string.Equals(peer.DeviceId, remoteDeviceId, StringComparison.Ordinal)) ||
                (!string.IsNullOrWhiteSpace(peer.DeviceId) &&
                 string.Equals(peer.DeviceId, remoteDeviceId, StringComparison.Ordinal) &&
                 IPAddress.TryParse(peer.Host, out _) &&
                 IPAddress.TryParse(remoteIp, out _) &&
                 !string.Equals(peer.Host, remoteIp, StringComparison.OrdinalIgnoreCase));

            if (shouldUpdateEndpoint)
            {
                var nextHost = !string.IsNullOrWhiteSpace(peer.DeviceId) &&
                               string.Equals(peer.DeviceId, remoteDeviceId, StringComparison.Ordinal) &&
                               IPAddress.TryParse(peer.Host, out _) &&
                               IPAddress.TryParse(remoteIp, out _)
                    ? remoteIp
                    : peer.Host;

                await _peerRepository.UpdateEndpointAsync(peer.Id, nextHost, peer.Port, remoteDeviceName, remoteDeviceId, ct).ConfigureAwait(false);
                await RefreshKeyCacheAsync(ct).ConfigureAwait(false);
            }

            await _peerRepository.UpdateStatusAsync(peer.Id, true, peer.LatencyMs ?? 1, null, null, now, ct).ConfigureAwait(false);
            if (LastError?.PeerId == peer.Id)
            {
                LastError = null;
            }

            PeersChanged?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
            // Never fail a completed sync due to non-critical status touch
        }
    }

    private static bool IsTimestampFresh(DateTimeOffset timestampUtc)
    {
        if (timestampUtc == default)
        {
            return false;
        }

        var delta = (DateTimeOffset.UtcNow - timestampUtc).Duration();
        return delta <= MaxClockSkew;
    }

    private bool TryRegisterNonce(string nonceKey, DateTimeOffset nowUtc)
    {
        if (_seenNonces.Count >= MaxReplayCacheEntries)
        {
            var cutoff = nowUtc - TimeSpan.FromMinutes(2);
            foreach (var kv in _seenNonces)
            {
                if (kv.Value < cutoff)
                {
                    _seenNonces.TryRemove(kv.Key, out _);
                }
            }

            // Fail-closed if replay cache remains saturated within the active 2-minute window
            if (_seenNonces.Count >= MaxReplayCacheEntries)
            {
                return false;
            }
        }

        return _seenNonces.TryAdd(nonceKey, nowUtc);
    }

    private static bool VerifyEchoChallenge(string? echoBase64, ReadOnlySpan<byte> expectedChallenge)
    {
        return TryDecodeExactBytes(echoBase64, expectedChallenge.Length, out var actual) &&
               CryptographicOperations.FixedTimeEquals(actual, expectedChallenge);
    }

    private static bool TryDecodeExactBytes(string? base64, int expectedLength, out byte[] decoded)
    {
        decoded = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(base64))
        {
            return false;
        }

        try
        {
            var bytes = Convert.FromBase64String(base64);
            if (bytes.Length != expectedLength)
            {
                return false;
            }

            decoded = bytes;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static byte[] BuildHandshakeReqAad(ReadOnlySpan<byte> keyId)
    {
        var aad = new byte[HandshakeReqAadPrefix.Length + keyId.Length];
        HandshakeReqAadPrefix.CopyTo(aad, 0);
        keyId.CopyTo(aad.AsSpan(HandshakeReqAadPrefix.Length));
        return aad;
    }

    private static byte[] BuildHandshakeAckAad(ReadOnlySpan<byte> keyId, ReadOnlySpan<byte> clientChallenge)
    {
        var aad = new byte[HandshakeAckAadPrefix.Length + keyId.Length + clientChallenge.Length];
        HandshakeAckAadPrefix.CopyTo(aad, 0);
        keyId.CopyTo(aad.AsSpan(HandshakeAckAadPrefix.Length));
        clientChallenge.CopyTo(aad.AsSpan(HandshakeAckAadPrefix.Length + keyId.Length));
        return aad;
    }

    private static byte[] BuildSessionAad(
        ReadOnlySpan<byte> prefix,
        ReadOnlySpan<byte> clientChallenge,
        ReadOnlySpan<byte> serverChallenge)
    {
        var aad = new byte[prefix.Length + clientChallenge.Length + serverChallenge.Length];
        prefix.CopyTo(aad.AsSpan(0, prefix.Length));
        clientChallenge.CopyTo(aad.AsSpan(prefix.Length, clientChallenge.Length));
        serverChallenge.CopyTo(aad.AsSpan(prefix.Length + clientChallenge.Length, serverChallenge.Length));
        return aad;
    }

    private async Task RunUdpDiscoveryLoopAsync(UdpClient udp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var result = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                var message = Encoding.UTF8.GetString(result.Buffer);
                if (!string.Equals(message, DiscoveryProbe, StringComparison.Ordinal))
                {
                    continue;
                }

                var osLabel = OperatingSystem.IsWindows()
                    ? (Environment.OSVersion.Version.Build >= 22000 ? "Windows 11" : "Windows 10")
                    : Environment.OSVersion.Platform.ToString();
                var safeName = LocalDeviceName.Replace('|', '-');
                var reply = $"{DiscoveryReplyPrefix}{safeName}|{ListenPort}|{osLabel}|NetClip {AppVersionString}|{LocalDeviceId}";
                var replyBytes = Encoding.UTF8.GetBytes(reply);
                await udp.SendAsync(replyBytes, result.RemoteEndPoint, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                // Ignore transient UDP socket errors
            }
        }
    }

    private static bool TryDecryptPhase2Frame(
        byte[] encryptedFrame,
        ReadOnlySpan<byte> sessionKey,
        ReadOnlySpan<byte> aad,
        bool isBinaryFrame,
        out WireEnvelope? envelope,
        out byte[]? binaryAttachment)
    {
        envelope = null;
        binaryAttachment = null;
        try
        {
            var plain = LanCryptoHelper.DecryptWithKey(encryptedFrame, sessionKey, aad);
            if (!isBinaryFrame)
            {
                envelope = JsonSerializer.Deserialize<WireEnvelope>(plain, JsonOptions);
                return envelope is not null;
            }

            // Binary payload layout: [4-byte big-endian metaLen][UTF-8 WireEnvelope JSON][raw binary bytes]
            if (plain.Length < 4)
            {
                return false;
            }

            var metaLen = BinaryPrimitives.ReadInt32BigEndian(plain.AsSpan(0, 4));
            if (metaLen <= 0 || 4 + metaLen > plain.Length)
            {
                return false;
            }

            envelope = JsonSerializer.Deserialize<WireEnvelope>(plain.AsSpan(4, metaLen), JsonOptions);
            if (envelope is null)
            {
                return false;
            }

            var attachLen = plain.Length - 4 - metaLen;
            if (attachLen > 0)
            {
                binaryAttachment = new byte[attachLen];
                Buffer.BlockCopy(plain, 4 + metaLen, binaryAttachment, 0, attachLen);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task WriteHandshakeRequestFrameAsync(
        NetworkStream stream,
        HandshakeEnvelope envelope,
        ReadOnlyMemory<byte> masterKey,
        ReadOnlyMemory<byte> keyId,
        ReadOnlyMemory<byte> aad,
        CancellationToken ct)
    {
        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(envelope, JsonOptions);
        var encrypted = LanCryptoHelper.EncryptWithKey(jsonBytes, masterKey.Span, aad.Span);
        if (encrypted.Length > MaxHandshakeFrameBytes)
        {
            throw new InvalidOperationException("Handshake frame exceeds maximum allowed size.");
        }

        var header = new byte[8 + LanCryptoHelper.KeyIdSize];
        Encoding.ASCII.GetBytes(HandshakeMagicHeader, header.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4, 4), encrypted.Length);
        keyId.Span.CopyTo(header.AsSpan(8, LanCryptoHelper.KeyIdSize));

        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        await stream.WriteAsync(encrypted, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task WriteEncryptedDataFrameAsync<T>(
        NetworkStream stream,
        string magicHeader,
        T envelope,
        ReadOnlyMemory<byte> key32,
        ReadOnlyMemory<byte> aad,
        CancellationToken ct)
    {
        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(envelope, JsonOptions);
        var encrypted = LanCryptoHelper.EncryptWithKey(jsonBytes, key32.Span, aad.Span);
        var header = new byte[8];
        Encoding.ASCII.GetBytes(magicHeader, header);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4, 4), encrypted.Length);
        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        await stream.WriteAsync(encrypted, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task WriteEncryptedBinaryDataFrameAsync(
        NetworkStream stream,
        WireEnvelope envelope,
        byte[] binaryPayload,
        ReadOnlyMemory<byte> sessionKey,
        ReadOnlyMemory<byte> aad,
        CancellationToken ct)
    {
        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(envelope, JsonOptions);
        var combined = new byte[4 + jsonBytes.Length + binaryPayload.Length];
        BinaryPrimitives.WriteInt32BigEndian(combined.AsSpan(0, 4), jsonBytes.Length);
        Buffer.BlockCopy(jsonBytes, 0, combined, 4, jsonBytes.Length);
        Buffer.BlockCopy(binaryPayload, 0, combined, 4 + jsonBytes.Length, binaryPayload.Length);

        var encrypted = LanCryptoHelper.EncryptWithKey(combined, sessionKey.Span, aad.Span);
        var header = new byte[8];
        Encoding.ASCII.GetBytes(BinaryDataMagicHeader, header);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4, 4), encrypted.Length);
        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        await stream.WriteAsync(encrypted, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task WritePlainErrorFrameAsync(NetworkStream stream, string errorCode, string errorMessage, CancellationToken ct)
    {
        var errBytes = Encoding.UTF8.GetBytes($"ERR:{errorCode}:{errorMessage}");
        var header = new byte[8];
        Encoding.ASCII.GetBytes(ErrorMagicHeader, header);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4, 4), errBytes.Length);
        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        await stream.WriteAsync(errBytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads Phase 1 unauthenticated handshake frame. Strictly rejects any magic != "NC3H"
    /// and any declared length > 4096 bytes BEFORE allocating any payload buffer (prevents OOM DoS).
    /// </summary>
    private static async Task<(byte[] KeyId, byte[] EncryptedPayload)?> ReadIncomingHandshakeFrameAsync(
        NetworkStream stream,
        CancellationToken ct)
    {
        var header = new byte[8];
        using (var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            headerCts.CancelAfter(IncomingHeaderTimeout);
            if (!await ReadExactAsync(stream, header, headerCts.Token).ConfigureAwait(false))
            {
                return null;
            }

            var magic = Encoding.ASCII.GetString(header, 0, 4);
            if (!string.Equals(magic, HandshakeMagicHeader, StringComparison.Ordinal))
            {
                return null;
            }

            var length = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4, 4));
            if (length < LanCryptoHelper.MinPacketOverhead || length > MaxHandshakeFrameBytes)
            {
                return null;
            }

            var keyId = new byte[LanCryptoHelper.KeyIdSize];
            if (!await ReadExactAsync(stream, keyId, headerCts.Token).ConfigureAwait(false))
            {
                return null;
            }

            var payload = new byte[length];
            if (!await ReadExactAsync(stream, payload, headerCts.Token).ConfigureAwait(false))
            {
                return null;
            }

            return (keyId, payload);
        }
    }

    /// <summary>
    /// Reads Phase 2 data frame AFTER Phase 1 ECDHE-PSK authentication has already succeeded.
    /// </summary>
    private static async Task<(string Magic, byte[] Payload)?> ReadAuthenticatedDataFrameAsync(
        NetworkStream stream,
        CancellationToken ct)
    {
        var header = new byte[8];
        if (!await ReadExactAsync(stream, header, ct).ConfigureAwait(false))
        {
            return null;
        }

        var magic = Encoding.ASCII.GetString(header, 0, 4);
        if (!string.Equals(magic, DataMagicHeader, StringComparison.Ordinal) &&
            !string.Equals(magic, BinaryDataMagicHeader, StringComparison.Ordinal))
        {
            return null;
        }

        var length = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4, 4));
        if (length < LanCryptoHelper.MinPacketOverhead || length > MaxPacketBytes)
        {
            return null;
        }

        var payload = new byte[length];
        if (!await ReadExactAsync(stream, payload, ct).ConfigureAwait(false))
        {
            return null;
        }

        return (magic, payload);
    }

    private static async Task<(HandshakeEnvelope? Envelope, string? ErrorCode, string? ErrorMessage)> ReadHandshakeAckFrameAsync(
        NetworkStream stream,
        ReadOnlyMemory<byte> masterKey,
        ReadOnlyMemory<byte> aad,
        CancellationToken ct)
    {
        var (rawPayload, errCode, errMsg) = await ReadClientResponseFrameAsync(
            stream,
            HandshakeMagicHeader,
            MaxHandshakeFrameBytes,
            ct).ConfigureAwait(false);
        if (errCode is not null || rawPayload is null)
        {
            return (null, errCode, errMsg);
        }

        var plain = LanCryptoHelper.DecryptWithKey(rawPayload, masterKey.Span, aad.Span);
        var env = JsonSerializer.Deserialize<HandshakeEnvelope>(plain, JsonOptions);
        return (env, null, null);
    }

    private static async Task<(WireEnvelope? Envelope, string? ErrorCode, string? ErrorMessage)> ReadEncryptedDataFrameAsync(
        NetworkStream stream,
        string expectedMagic,
        ReadOnlyMemory<byte> sessionKey,
        ReadOnlyMemory<byte> aad,
        int maxAllowedBytes,
        CancellationToken ct)
    {
        var (rawPayload, errCode, errMsg) = await ReadClientResponseFrameAsync(
            stream,
            expectedMagic,
            maxAllowedBytes,
            ct).ConfigureAwait(false);
        if (errCode is not null || rawPayload is null)
        {
            return (null, errCode, errMsg);
        }

        var plain = LanCryptoHelper.DecryptWithKey(rawPayload, sessionKey.Span, aad.Span);
        var env = JsonSerializer.Deserialize<WireEnvelope>(plain, JsonOptions);
        return (env, null, null);
    }

    private static async Task<(byte[]? Payload, string? ErrorCode, string? ErrorMessage)> ReadClientResponseFrameAsync(
        NetworkStream stream,
        string expectedMagic,
        int maxAllowedBytes,
        CancellationToken ct)
    {
        var header = new byte[8];
        if (!await ReadExactAsync(stream, header, ct).ConfigureAwait(false))
        {
            return (null, "CONNECTION_CLOSED", Loc.T(LKeys.Infra_Lan_ClosedBeforeHandshake));
        }

        var magic = Encoding.ASCII.GetString(header, 0, 4);
        var length = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4, 4));

        if (string.Equals(magic, ErrorMagicHeader, StringComparison.Ordinal))
        {
            if (length <= 0 || length > MaxErrorPacketBytes)
            {
                return (null, "PROTOCOL_ERROR", Loc.T(LKeys.Infra_Lan_InvalidErrorFrameLen));
            }

            var errPayload = new byte[length];
            if (!await ReadExactAsync(stream, errPayload, ct).ConfigureAwait(false))
            {
                return (null, "CONNECTION_CLOSED", Loc.T(LKeys.Infra_Lan_IncompleteFrame));
            }

            var text = Encoding.UTF8.GetString(errPayload);
            var parts = text.Split(':', 3);
            var rawCode = parts.Length >= 2 ? parts[1].Trim() : "AUTH_TAG_MISMATCH";
            if (!SafeRemoteErrorKeys.TryGetValue(rawCode, out var safeMessageKey))
            {
                rawCode = "SYNC_REJECTED";
                safeMessageKey = SafeRemoteErrorKeys[rawCode];
            }

            return (null, rawCode, Loc.T(safeMessageKey));
        }

        if (!string.Equals(magic, expectedMagic, StringComparison.Ordinal))
        {
            return (null, "PROTOCOL_ERROR", Loc.T(LKeys.Infra_Lan_ProtocolHeaderMismatch));
        }

        if (length < LanCryptoHelper.MinPacketOverhead || length > maxAllowedBytes)
        {
            return (null, "PROTOCOL_ERROR", Loc.T(LKeys.Infra_Lan_InvalidDataFrameLen));
        }

        var payload = new byte[length];
        if (!await ReadExactAsync(stream, payload, ct).ConfigureAwait(false))
        {
            return (null, "CONNECTION_CLOSED", Loc.T(LKeys.Infra_Lan_IncompleteFrame));
        }

        return (payload, null, null);
    }

    private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (read == 0)
            {
                return false;
            }

            offset += read;
        }

        return true;
    }

    private static (string Code, string Message) ClassifyException(Exception ex, LanPeer peer) => ex switch
    {
        AuthenticationTagMismatchException or CryptographicException =>
            ("AUTH_TAG_MISMATCH", Loc.F(LKeys.Infra_Lan_PeerHandshakeKeyMismatch, peer.DeviceName)),
        OperationCanceledException =>
            ("CONNECTION_TIMEOUT", Loc.F(LKeys.Infra_Lan_PeerConnectTimeout, peer.DeviceName, peer.Endpoint)),
        SocketException sockEx =>
            ("CONNECTION_REFUSED", Loc.F(LKeys.Infra_Lan_PeerConnectRefused, peer.DeviceName, peer.Endpoint, sockEx.SocketErrorCode)),
        _ => ("SYNC_ERROR", ex.Message)
    };

    private async Task StopCoreAsync()
    {
        var wasRunning = IsRunning;
        IsRunning = false;
        try { _daemonCts?.Cancel(); } catch { }
        try { _tcpListener?.Stop(); } catch { }
        try { _tcpListener?.Dispose(); } catch { }
        try { _udpDiscoveryListener?.Close(); } catch { }
        try { _udpDiscoveryListener?.Dispose(); } catch { }
        _tcpListener = null;
        _udpDiscoveryListener = null;

        if (_tcpAcceptLoop is not null)
        {
            try { await _tcpAcceptLoop.WaitAsync(TimeSpan.FromMilliseconds(300)).ConfigureAwait(false); } catch { }
            _tcpAcceptLoop = null;
        }

        if (_udpListenLoop is not null)
        {
            try { await _udpListenLoop.WaitAsync(TimeSpan.FromMilliseconds(300)).ConfigureAwait(false); } catch { }
            _udpListenLoop = null;
        }

        if (_heartbeatLoop is not null)
        {
            try { await _heartbeatLoop.WaitAsync(TimeSpan.FromMilliseconds(300)).ConfigureAwait(false); } catch { }
            _heartbeatLoop = null;
        }

        var inFlight = _activeClientTasks.Values.ToArray();
        if (inFlight.Length > 0)
        {
            try { await Task.WhenAll(inFlight).WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); } catch { }
        }

        _daemonCts?.Dispose();
        _daemonCts = null;
        ClearKeyCache();
        if (wasRunning)
        {
            _logger.LanSyncStopped(ListenPort);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
            _lifecycleGate.Dispose();
            _connectionGate.Dispose();
        }
    }

    private static string ResolveAppVersionString()
    {
        var ver = typeof(LanSyncService).Assembly.GetName().Version;
        return ver is not null ? $"v{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)} (proto v3)" : "v1.0.0 (proto v3)";
    }

    private sealed class KeyCacheBucket(byte[] masterKey, bool isLocalKey)
    {
        public byte[] MasterKey { get; } = masterKey;
        public bool IsLocalKey { get; } = isLocalKey;
        public List<LanPeer> Peers { get; } = new();
    }

    private sealed class EstablishedSession(
        byte[] c2sKey,
        byte[] s2cKey,
        byte[] clientChallenge,
        byte[] serverChallenge,
        string? remoteDeviceName,
        string? remoteDeviceId) : IDisposable
    {
        public byte[] ClientToServerKey { get; } = c2sKey;
        public byte[] ServerToClientKey { get; } = s2cKey;
        public byte[] ClientChallenge { get; } = clientChallenge;
        public byte[] ServerChallenge { get; } = serverChallenge;
        public string? RemoteDeviceName { get; } = remoteDeviceName;
        public string? RemoteDeviceId { get; } = remoteDeviceId;

        public void Dispose()
        {
            CryptographicOperations.ZeroMemory(ClientToServerKey);
            CryptographicOperations.ZeroMemory(ServerToClientKey);
        }
    }

    private sealed class HandshakeEnvelope
    {
        public string Type { get; set; } = string.Empty;
        public string Purpose { get; set; } = string.Empty;
        public string? DeviceName { get; set; }
        public string? DeviceId { get; set; }
        public string? AppVersion { get; set; }
        public DateTimeOffset TimestampUtc { get; set; }
        public string? ChallengeBase64 { get; set; }
        public string? EchoChallengeBase64 { get; set; }
        public string? ServerChallengeBase64 { get; set; }
        public string? EphemeralPubKeyBase64 { get; set; }
    }

    private sealed class WireEnvelope
    {
        public string Type { get; set; } = string.Empty;
        public string? DeviceName { get; set; }
        public string? DeviceId { get; set; }
        public string? AppVersion { get; set; }
        public DateTimeOffset TimestampUtc { get; set; }
        public string? EchoChallengeBase64 { get; set; }
        public int ContentType { get; set; }
        public string? TextContent { get; set; }
        public string? ImageBase64 { get; set; }
        public int? ImageWidth { get; set; }
        public int? ImageHeight { get; set; }
        public string? SourceApp { get; set; }
        public List<WireFormatDto>? Formats { get; set; }
    }

    private sealed record WireFormatDto(string FormatName, string DataBase64);
}
