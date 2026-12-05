using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;

namespace NetClip.Infrastructure.Sync;

/// <summary>
/// Real LAN P2P encrypted clipboard synchronization daemon ("Ditto Friends"):
/// - UDP broadcast discovery (listenPort + 1)
/// - TCP framed listener (default :23443) with AES-256-GCM + AAD authenticated packets
/// - Replay protection (timestamp window + nonce cache), peer direction enforcement,
///   pre-allocation magic validation, per-connection timeouts, and bounded concurrency.
/// </summary>
public sealed class LanSyncService : ILanSyncService
{
    private const string LogCategory = nameof(LanSyncService);
    private const string MagicHeader = "NCLP";
    private const string BinaryMagicHeader = "NCLB";
    private const string ErrorMagicHeader = "NCER";
    private const string DiscoveryProbe = "NETCLIP_DISCOVER_V1";
    private const string DiscoveryReplyPrefix = "NETCLIP_HERE_V1|";
    private const int MaxPacketBytes = 64 * 1024 * 1024;
    private const int MaxErrorPacketBytes = 4096;
    private const int MaxConcurrentConnections = 16;
    private const int MaxBroadcastConcurrency = 4;
    private const int MaxReplayCacheEntries = 4096;
    private static readonly TimeSpan MaxClockSkew = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan IncomingHeaderTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan IncomingBodyTimeout = TimeSpan.FromSeconds(30);

    private static readonly byte[] RequestAad = Encoding.ASCII.GetBytes("NCLP|v2|REQ");
    private static readonly byte[] BinaryRequestAad = Encoding.ASCII.GetBytes("NCLB|v2|REQ");
    private static readonly byte[] ResponseAad = Encoding.ASCII.GetBytes("NCLP|v2|ACK");

    private static readonly Dictionary<string, string> SafeRemoteErrorMessages = new(StringComparer.Ordinal)
    {
        ["AUTH_TAG_MISMATCH"] = "对端拒绝连接：AES-256 共享密钥不一致（AUTH_TAG_MISMATCH）。",
        ["DIRECTION_BLOCKED"] = "对端当前同步策略禁止接收外部推送（DIRECTION_BLOCKED）。",
        ["REPLAY_DETECTED"] = "对端拒绝了过期或重复的数据帧（REPLAY_DETECTED）。",
        ["UNSUPPORTED_TYPE"] = "对端不支持同步该类型的剪贴板内容。",
        ["PROTOCOL_ERROR"] = "对端报告协议帧格式无效。",
        ["SYNC_REJECTED"] = "对端拒绝接收该剪辑。"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly ILanPeerRepository _peerRepository;
    private readonly IClipboardHistoryService _historyService;
    private readonly IImageStorageService _imageStorage;
    private readonly IAppLogger _logger;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly SemaphoreSlim _connectionGate = new(MaxConcurrentConnections, MaxConcurrentConnections);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _seenNonces = new(StringComparer.Ordinal);

    private TcpListener? _tcpListener;
    private UdpClient? _udpDiscoveryListener;
    private CancellationTokenSource? _daemonCts;
    private Task? _tcpAcceptLoop;
    private Task? _udpListenLoop;
    private string _sharedKey = string.Empty;
    private int _disposed;

    public LanSyncService(
        ILanPeerRepository peerRepository,
        IClipboardHistoryService historyService,
        IImageStorageService imageStorage,
        IAppLogger? logger = null)
    {
        _peerRepository = peerRepository;
        _historyService = historyService;
        _imageStorage = imageStorage;
        _logger = logger ?? NullAppLogger.Instance;
        LocalDeviceName = Environment.MachineName;
    }

    public event EventHandler? PeersChanged;
    public event EventHandler<LanSyncErrorState>? SyncErrorOccurred;
    public event EventHandler<ClipboardEntry>? ClipReceivedFromPeer;

    public bool IsRunning { get; private set; }
    public int ListenPort { get; private set; } = AppSettings.DefaultLanSyncPort;
    public string LocalDeviceName { get; private set; }
    public string LocalKeyFingerprint => ComputeKeyFingerprint(_sharedKey);
    public LanSyncErrorState? LastError { get; private set; }

    public string ComputeKeyFingerprint(string sharedKey) => LanCryptoHelper.ComputeFingerprint(sharedKey);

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
            _daemonCts = new CancellationTokenSource();

            try
            {
                _tcpListener = new TcpListener(IPAddress.Any, ListenPort);
                _tcpListener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _tcpListener.Start();
                IsRunning = true;
                _tcpAcceptLoop = Task.Run(() => RunTcpAcceptLoopAsync(_tcpListener, _daemonCts.Token));
                _logger.LogInfo(LogCategory, $"LAN Sync TCP listener started on 0.0.0.0:{ListenPort} ({LocalDeviceName}).");
            }
            catch (Exception ex)
            {
                IsRunning = false;
                _logger.LogWarning(LogCategory, $"Unable to bind LAN Sync TCP port {ListenPort}: {ex.Message}");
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
                _logger.LogWarning(LogCategory, $"Unable to bind LAN discovery UDP port {ListenPort + 1}: {ex.Message}");
            }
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
            KeyFingerprint = ComputeKeyFingerprint(peer.SharedKey)
        };

        var saved = await _peerRepository.UpsertAsync(normalized, ct).ConfigureAwait(false);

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
        if (LastError?.PeerId == peerId)
        {
            LastError = null;
        }

        PeersChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<IReadOnlyList<DiscoveredLanPeer>> DiscoverPeersAsync(int port, TimeSpan timeout, CancellationToken ct = default)
    {
        var discoveryPort = Math.Clamp(port, 1024, 65534) + 1;
        var found = new Dictionary<string, DiscoveredLanPeer>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var udp = new UdpClient(0);
            udp.EnableBroadcast = true;
            var probeBytes = Encoding.UTF8.GetBytes(DiscoveryProbe);
            var sw = Stopwatch.StartNew();

            // Send UDP discovery to both limited broadcast and each active IPv4 NIC's directed subnet broadcast
            var broadcastTargets = GetDirectedBroadcastAddresses();
            foreach (var addr in broadcastTargets)
            {
                try
                {
                    await udp.SendAsync(probeBytes, new IPEndPoint(addr, discoveryPort), ct).ConfigureAwait(false);
                }
                catch
                {
                    // Ignore unreachable virtual/VPN interfaces
                }
            }

            using var deadlineCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadlineCts.CancelAfter(timeout);

            while (!deadlineCts.IsCancellationRequested)
            {
                try
                {
                    var result = await udp.ReceiveAsync(deadlineCts.Token).ConfigureAwait(false);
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
                    if (!int.TryParse(parts[1], out var remoteTcpPort))
                    {
                        remoteTcpPort = port;
                    }

                    var osVer = parts[2].Trim();
                    var appVer = parts[3].Trim();
                    var host = result.RemoteEndPoint.Address.ToString();

                    if (string.Equals(remoteName, LocalDeviceName, StringComparison.OrdinalIgnoreCase) &&
                        remoteTcpPort == ListenPort)
                    {
                        continue;
                    }

                    var key = $"{host}:{remoteTcpPort}";
                    found[key] = new DiscoveredLanPeer(
                        remoteName,
                        host,
                        remoteTcpPort,
                        osVer,
                        appVer,
                        Math.Max(1, (int)sw.ElapsedMilliseconds));
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (SocketException)
                {
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(LogCategory, $"LAN discovery scan failed: {ex.Message}");
        }

        return found.Values.OrderBy(p => p.LatencyMs).ToList();
    }

    public async Task<LanHandshakeResult> TestHandshakeAsync(
        string host,
        int port,
        string sharedKey,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return new LanHandshakeResult(false, ErrorCode: "INVALID_HOST", ErrorMessage: "请输入目标主机 IP 或计算机名。");
        }

        if (string.IsNullOrWhiteSpace(sharedKey) || sharedKey.Trim().Length < LanCryptoHelper.MinSharedKeyLength)
        {
            return new LanHandshakeResult(
                false,
                ErrorCode: "EMPTY_KEY",
                ErrorMessage: $"AES-256-GCM 共享配对密钥长度至少需要 {LanCryptoHelper.MinSharedKeyLength} 位。");
        }

        var trimmedHost = host.Trim();
        var sw = Stopwatch.StartNew();
        try
        {
            using var client = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(4));

            await client.ConnectAsync(trimmedHost, port, timeoutCts.Token).ConfigureAwait(false);
            await using var stream = client.GetStream();

            var req = new WireEnvelope
            {
                Type = "HANDSHAKE_REQ",
                DeviceName = LocalDeviceName,
                AppVersion = "v1.0.0",
                TimestampUtc = DateTimeOffset.UtcNow
            };

            await WriteEncryptedFrameAsync(stream, req, sharedKey, RequestAad, timeoutCts.Token).ConfigureAwait(false);
            var (ack, errorCode, errorMessage) = await ReadEncryptedFrameAsync(stream, sharedKey, ResponseAad, timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();

            if (errorCode is not null)
            {
                return new LanHandshakeResult(false, LatencyMs: (int)sw.ElapsedMilliseconds, ErrorCode: errorCode, ErrorMessage: errorMessage);
            }

            if (ack is null || !string.Equals(ack.Type, "HANDSHAKE_ACK", StringComparison.Ordinal))
            {
                return new LanHandshakeResult(false, LatencyMs: (int)sw.ElapsedMilliseconds, ErrorCode: "PROTOCOL_ERROR", ErrorMessage: "对端返回了无效的握手响应。");
            }

            if (!IsTimestampFresh(ack.TimestampUtc))
            {
                return new LanHandshakeResult(false, LatencyMs: (int)sw.ElapsedMilliseconds, ErrorCode: "REPLAY_DETECTED", ErrorMessage: "对端握手响应时间戳已过期或系统时钟偏差过大。");
            }

            var endpoint = $"{trimmedHost}:{port}";
            if (LastError is not null && string.Equals(LastError.Endpoint, endpoint, StringComparison.OrdinalIgnoreCase))
            {
                LastError = null;
            }

            return new LanHandshakeResult(
                Success: true,
                RemoteDeviceName: ack.DeviceName ?? trimmedHost,
                KeyFingerprint: ComputeKeyFingerprint(sharedKey),
                LatencyMs: Math.Max(1, (int)sw.ElapsedMilliseconds));
        }
        catch (AuthenticationTagMismatchException)
        {
            return new LanHandshakeResult(
                false,
                ErrorCode: "AUTH_TAG_MISMATCH",
                ErrorMessage: "AES-256-GCM 共享密钥校验失败（AUTH_TAG_MISMATCH）。");
        }
        catch (CryptographicException)
        {
            return new LanHandshakeResult(
                false,
                ErrorCode: "AUTH_TAG_MISMATCH",
                ErrorMessage: "AES-256-GCM 共享密钥校验失败（AUTH_TAG_MISMATCH）。");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new LanHandshakeResult(false, ErrorCode: "CANCELED", ErrorMessage: "握手测试已取消。");
        }
        catch (OperationCanceledException)
        {
            return new LanHandshakeResult(
                false,
                ErrorCode: "CONNECTION_TIMEOUT",
                ErrorMessage: $"连接 {trimmedHost}:{port} 超时，请检查目标主机防火墙是否放行入站 TCP 端口。");
        }
        catch (SocketException ex)
        {
            return new LanHandshakeResult(
                false,
                ErrorCode: "CONNECTION_REFUSED",
                ErrorMessage: $"无法连接到 {trimmedHost}:{port}：{ex.SocketErrorCode}");
        }
        catch (Exception ex)
        {
            return new LanHandshakeResult(
                false,
                ErrorCode: "SYNC_ERROR",
                ErrorMessage: ex.Message);
        }
    }

    public async Task<(bool Succeeded, string? ErrorCode, string? ErrorMessage)> SendClipToPeerAsync(
        LanPeer peer,
        ClipboardEntry entry,
        CancellationToken ct = default)
    {
        if (peer.Direction == LanSyncDirection.ReceiveOnly)
        {
            return (false, "DIRECTION_BLOCKED", $"节点 {peer.DeviceName} 当前策略为「仅接收对端」，不向外发送。");
        }

        if (entry.ContentType == ClipboardContentType.Files)
        {
            return (false, "UNSUPPORTED_TYPE", "局域网同步暂不支持直接传输本地文件路径列表（CF_HDROP）。");
        }

        var effectiveKey = string.IsNullOrWhiteSpace(peer.SharedKey) ? _sharedKey : peer.SharedKey;
        if (string.IsNullOrWhiteSpace(effectiveKey) || effectiveKey.Trim().Length < LanCryptoHelper.MinSharedKeyLength)
        {
            return (false, "EMPTY_KEY", $"节点 {peer.DeviceName} 未配置有效的 AES-256 共享密钥。");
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
            var wireFormats = formats.Select(f => new WireFormatDto(f.FormatName, Convert.ToBase64String(f.Data))).ToList();

            using var client = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(6));

            await client.ConnectAsync(peer.Host, peer.Port, timeoutCts.Token).ConfigureAwait(false);
            await using var stream = client.GetStream();

            var envelope = new WireEnvelope
            {
                Type = "CLIP_PUSH",
                DeviceName = LocalDeviceName,
                AppVersion = "v1.0.0",
                TimestampUtc = now,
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
                // LAN 2.0 binary frame (NCLB): zero Base64 33% bloat for PNG images
                await WriteEncryptedBinaryFrameAsync(stream, envelope, rawImageBytes, effectiveKey, BinaryRequestAad, timeoutCts.Token).ConfigureAwait(false);
            }
            else
            {
                await WriteEncryptedFrameAsync(stream, envelope, effectiveKey, RequestAad, timeoutCts.Token).ConfigureAwait(false);
            }
            var (ack, errorCode, errorMessage) = await ReadEncryptedFrameAsync(stream, effectiveKey, ResponseAad, timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();

            if (errorCode is not null || ack is null || !string.Equals(ack.Type, "CLIP_ACK", StringComparison.Ordinal))
            {
                var code = errorCode ?? "SYNC_REJECTED";
                var msg = errorMessage ?? "对端拒绝接收或密钥不匹配。";
                await RecordPeerErrorAsync(peer, code, msg, now, ct).ConfigureAwait(false);
                return (false, code, msg);
            }

            if (peer.Id > 0)
            {
                await _peerRepository.UpdateStatusAsync(peer.Id, true, Math.Max(1, (int)sw.ElapsedMilliseconds), null, null, now, ct).ConfigureAwait(false);
            }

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
            return (false, "CANCELED", "已取消发送。");
        }
        catch (Exception ex)
        {
            var (code, msg) = ClassifyException(ex, peer);
            await RecordPeerErrorAsync(peer, code, msg, now, ct).ConfigureAwait(false);
            return (false, code, msg);
        }
    }

    public async Task<(int SentCount, int FailedCount)> BroadcastClipAsync(ClipboardEntry entry, CancellationToken ct = default)
    {
        var peers = await _peerRepository.GetAllAsync(ct).ConfigureAwait(false);
        var targets = peers.Where(p => p.Direction != LanSyncDirection.ReceiveOnly).ToList();
        if (targets.Count == 0)
        {
            return (0, 0);
        }

        using var throttle = new SemaphoreSlim(MaxBroadcastConcurrency, MaxBroadcastConcurrency);
        var tasks = targets.Select(async p =>
        {
            await throttle.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await SendClipToPeerAsync(p, entry, ct).ConfigureAwait(false);
            }
            finally
            {
                throttle.Release();
            }
        }).ToArray();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        var sent = results.Count(r => r.Succeeded);
        return (sent, results.Length - sent);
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
                    _logger.LogWarning(LogCategory, "Max concurrent LAN sync connections reached; rejecting incoming connection.");
                    client.Dispose();
                    continue;
                }

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await HandleIncomingClientAsync(client, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        _connectionGate.Release();
                    }
                }, CancellationToken.None);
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
                _logger.LogWarning(LogCategory, $"TCP accept error: {ex.Message}");
            }
        }
    }

    private async Task HandleIncomingClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                var remoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "unknown";
                await using var stream = client.GetStream();

                var frameRead = await ReadRawFrameWithTimeoutsAsync(stream, ct).ConfigureAwait(false);
                if (frameRead is null)
                {
                    return;
                }

                var (magic, rawFrame) = frameRead.Value;
                var isBinaryFrame = string.Equals(magic, BinaryMagicHeader, StringComparison.Ordinal);

                // Extract 12-byte GCM nonce for replay detection
                if (rawFrame.Length < LanCryptoHelper.NonceSize + LanCryptoHelper.TagSize)
                {
                    return;
                }

                using var ioCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                ioCts.CancelAfter(IncomingBodyTimeout);

                var peers = await _peerRepository.GetAllAsync(ioCts.Token).ConfigureAwait(false);
                WireEnvelope? envelope = null;
                byte[]? binaryAttachment = null;
                var matchedKey = string.Empty;
                LanPeer? matchedPeer = null;

                var requestAad = isBinaryFrame ? BinaryRequestAad : RequestAad;
                if (TryDecryptIncomingFrame(rawFrame, _sharedKey, requestAad, isBinaryFrame, out envelope, out binaryAttachment))
                {
                    matchedKey = _sharedKey;
                    matchedPeer = peers.FirstOrDefault(p =>
                        string.Equals(p.Host, remoteIp, StringComparison.OrdinalIgnoreCase));
                }
                else
                {
                    foreach (var p in peers)
                    {
                        if (!string.IsNullOrWhiteSpace(p.SharedKey) &&
                            TryDecryptIncomingFrame(rawFrame, p.SharedKey, requestAad, isBinaryFrame, out envelope, out binaryAttachment))
                        {
                            matchedKey = p.SharedKey;
                            matchedPeer = p;
                            break;
                        }
                    }
                }

                if (envelope is null)
                {
                    await WritePlainErrorFrameAsync(stream, "AUTH_TAG_MISMATCH", "AES-256-GCM 共享密钥校验失败。", ioCts.Token).ConfigureAwait(false);
                    return;
                }

                // Replay protection: verify timestamp freshness + unique GCM nonce
                var nonceKey = Convert.ToHexString(rawFrame, 0, LanCryptoHelper.NonceSize);
                if (!IsTimestampFresh(envelope.TimestampUtc) || !TryRegisterNonce(nonceKey, DateTimeOffset.UtcNow))
                {
                    _logger.LogWarning(LogCategory, $"Rejected stale or replayed LAN frame from {remoteIp}.");
                    await WritePlainErrorFrameAsync(stream, "REPLAY_DETECTED", "拒绝过期或重复的数据帧。", ioCts.Token).ConfigureAwait(false);
                    return;
                }

                if (string.Equals(envelope.Type, "HANDSHAKE_REQ", StringComparison.Ordinal))
                {
                    var ack = new WireEnvelope
                    {
                        Type = "HANDSHAKE_ACK",
                        DeviceName = LocalDeviceName,
                        AppVersion = "v1.0.0",
                        TimestampUtc = DateTimeOffset.UtcNow
                    };
                    await WriteEncryptedFrameAsync(stream, ack, matchedKey, ResponseAad, ioCts.Token).ConfigureAwait(false);
                    return;
                }

                if (string.Equals(envelope.Type, "CLIP_PUSH", StringComparison.Ordinal))
                {
                    // Enforce configured peer direction: SendOnly peers must not push into local history
                    if (matchedPeer is not null && matchedPeer.Direction == LanSyncDirection.SendOnly)
                    {
                        _logger.LogWarning(LogCategory, $"Blocked incoming CLIP_PUSH from SendOnly peer '{matchedPeer.DeviceName}' ({remoteIp}).");
                        await WritePlainErrorFrameAsync(stream, "DIRECTION_BLOCKED", "当前节点策略禁止接收该对端推送。", ioCts.Token).ConfigureAwait(false);
                        return;
                    }

                    if (!Enum.IsDefined(typeof(ClipboardContentType), envelope.ContentType))
                    {
                        await WritePlainErrorFrameAsync(stream, "PROTOCOL_ERROR", "无效的剪贴板内容类型。", ioCts.Token).ConfigureAwait(false);
                        return;
                    }

                    var contentType = (ClipboardContentType)envelope.ContentType;
                    if (contentType == ClipboardContentType.Files)
                    {
                        await WritePlainErrorFrameAsync(stream, "UNSUPPORTED_TYPE", "不支持同步本地文件路径列表。", ioCts.Token).ConfigureAwait(false);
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
                            await WritePlainErrorFrameAsync(stream, "PROTOCOL_ERROR", "图片 Base64 数据损坏。", ioCts.Token).ConfigureAwait(false);
                            return;
                        }
                    }

                    var formats = new List<ClipboardFormatData>();
                    if (envelope.Formats is not null)
                    {
                        foreach (var f in envelope.Formats)
                        {
                            if (string.IsNullOrWhiteSpace(f.FormatName) || string.IsNullOrWhiteSpace(f.DataBase64))
                            {
                                continue;
                            }

                            try
                            {
                                formats.Add(new ClipboardFormatData(f.FormatName, Convert.FromBase64String(f.DataBase64)));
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
                        ImageWidth = envelope.ImageWidth,
                        ImageHeight = envelope.ImageHeight,
                        SourceApp = envelope.SourceApp,
                        AdditionalFormats = formats
                    };

                    var saved = await _historyService.IngestLanClipAsync(
                        payload,
                        envelope.DeviceName ?? remoteIp,
                        remoteIp,
                        ioCts.Token).ConfigureAwait(false);

                    if (saved is null)
                    {
                        await WritePlainErrorFrameAsync(stream, "SYNC_REJECTED", "剪辑被本地策略拦截或超出体积上限。", ioCts.Token).ConfigureAwait(false);
                        return;
                    }

                    var ack = new WireEnvelope
                    {
                        Type = "CLIP_ACK",
                        DeviceName = LocalDeviceName,
                        TimestampUtc = DateTimeOffset.UtcNow
                    };
                    await WriteEncryptedFrameAsync(stream, ack, matchedKey, ResponseAad, ioCts.Token).ConfigureAwait(false);
                    ClipReceivedFromPeer?.Invoke(this, saved);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(LogCategory, $"Incoming LAN sync connection ended: {ex.Message}");
            }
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
        }

        return _seenNonces.TryAdd(nonceKey, nowUtc);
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
                var reply = $"{DiscoveryReplyPrefix}{safeName}|{ListenPort}|{osLabel}|NetClip v1.0";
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

    private static IReadOnlyList<IPAddress> GetDirectedBroadcastAddresses()
    {
        var results = new HashSet<IPAddress> { IPAddress.Broadcast };
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork || unicast.IPv4Mask is null)
                    {
                        continue;
                    }

                    var ipBytes = unicast.Address.GetAddressBytes();
                    var maskBytes = unicast.IPv4Mask.GetAddressBytes();
                    if (ipBytes.Length == 4 && maskBytes.Length == 4)
                    {
                        var broadcastBytes = new byte[4];
                        for (var i = 0; i < 4; i++)
                        {
                            broadcastBytes[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
                        }

                        results.Add(new IPAddress(broadcastBytes));
                    }
                }
            }
        }
        catch
        {
            // Fallback to IPAddress.Broadcast only
        }

        return results.ToList();
    }

    private static bool TryDecryptIncomingFrame(
        byte[] encryptedFrame,
        string sharedKey,
        ReadOnlySpan<byte> aad,
        bool isBinaryFrame,
        out WireEnvelope? envelope,
        out byte[]? binaryAttachment)
    {
        envelope = null;
        binaryAttachment = null;
        if (string.IsNullOrWhiteSpace(sharedKey) || sharedKey.Trim().Length < LanCryptoHelper.MinSharedKeyLength)
        {
            return false;
        }

        try
        {
            var plain = LanCryptoHelper.Decrypt(encryptedFrame, sharedKey, aad);
            if (!isBinaryFrame)
            {
                envelope = JsonSerializer.Deserialize<WireEnvelope>(plain, JsonOptions);
                return envelope is not null;
            }

            // Binary v2 payload layout: [4-byte big-endian metaLen][UTF-8 WireEnvelope JSON][raw binary bytes]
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

    private static async Task WriteEncryptedBinaryFrameAsync(
        NetworkStream stream,
        WireEnvelope envelope,
        byte[] binaryPayload,
        string sharedKey,
        ReadOnlyMemory<byte> aad,
        CancellationToken ct)
    {
        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(envelope, JsonOptions);
        var combined = new byte[4 + jsonBytes.Length + binaryPayload.Length];
        BinaryPrimitives.WriteInt32BigEndian(combined.AsSpan(0, 4), jsonBytes.Length);
        Buffer.BlockCopy(jsonBytes, 0, combined, 4, jsonBytes.Length);
        Buffer.BlockCopy(binaryPayload, 0, combined, 4 + jsonBytes.Length, binaryPayload.Length);

        var encrypted = LanCryptoHelper.Encrypt(combined, sharedKey, aad.Span);
        var header = new byte[8];
        Encoding.ASCII.GetBytes(BinaryMagicHeader, header);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4, 4), encrypted.Length);
        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        await stream.WriteAsync(encrypted, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task WriteEncryptedFrameAsync(
        NetworkStream stream,
        WireEnvelope envelope,
        string sharedKey,
        ReadOnlyMemory<byte> aad,
        CancellationToken ct)
    {
        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(envelope, JsonOptions);
        var encrypted = LanCryptoHelper.Encrypt(jsonBytes, sharedKey, aad.Span);
        var header = new byte[8];
        Encoding.ASCII.GetBytes(MagicHeader, header);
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

    private static async Task<(string Magic, byte[] Payload)?> ReadRawFrameWithTimeoutsAsync(NetworkStream stream, CancellationToken ct)
    {
        var header = new byte[8];
        using (var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            headerCts.CancelAfter(IncomingHeaderTimeout);
            if (!await ReadExactAsync(stream, header, headerCts.Token).ConfigureAwait(false))
            {
                return null;
            }
        }

        // Validate magic BEFORE allocating any payload buffer to prevent unauthenticated OOM DoS
        var magic = Encoding.ASCII.GetString(header, 0, 4);
        if (!string.Equals(magic, MagicHeader, StringComparison.Ordinal) &&
            !string.Equals(magic, BinaryMagicHeader, StringComparison.Ordinal))
        {
            return null;
        }

        var length = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4, 4));
        if (length < LanCryptoHelper.NonceSize + LanCryptoHelper.TagSize || length > MaxPacketBytes)
        {
            return null;
        }

        var payload = new byte[length];
        using (var bodyCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            bodyCts.CancelAfter(IncomingBodyTimeout);
            if (!await ReadExactAsync(stream, payload, bodyCts.Token).ConfigureAwait(false))
            {
                return null;
            }
        }

        return (magic, payload);
    }

    private static async Task<(WireEnvelope? Envelope, string? ErrorCode, string? ErrorMessage)> ReadEncryptedFrameAsync(
        NetworkStream stream,
        string sharedKey,
        ReadOnlyMemory<byte> aad,
        CancellationToken ct)
    {
        var header = new byte[8];
        if (!await ReadExactAsync(stream, header, ct).ConfigureAwait(false))
        {
            return (null, "CONNECTION_CLOSED", "对端在完成加密握手前断开了连接。");
        }

        var magic = Encoding.ASCII.GetString(header, 0, 4);
        var length = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4, 4));

        if (string.Equals(magic, ErrorMagicHeader, StringComparison.Ordinal))
        {
            if (length <= 0 || length > MaxErrorPacketBytes)
            {
                return (null, "PROTOCOL_ERROR", "收到非法长度的错误帧。");
            }

            var errPayload = new byte[length];
            if (!await ReadExactAsync(stream, errPayload, ct).ConfigureAwait(false))
            {
                return (null, "CONNECTION_CLOSED", "数据帧读取不完整。");
            }

            var text = Encoding.UTF8.GetString(errPayload);
            var parts = text.Split(':', 3);
            var rawCode = parts.Length >= 2 ? parts[1].Trim() : "AUTH_TAG_MISMATCH";
            if (!SafeRemoteErrorMessages.TryGetValue(rawCode, out var safeMessage))
            {
                rawCode = "SYNC_REJECTED";
                safeMessage = SafeRemoteErrorMessages[rawCode];
            }

            return (null, rawCode, safeMessage);
        }

        if (!string.Equals(magic, MagicHeader, StringComparison.Ordinal))
        {
            return (null, "PROTOCOL_ERROR", "对端协议头不匹配。");
        }

        if (length < LanCryptoHelper.NonceSize + LanCryptoHelper.TagSize || length > MaxPacketBytes)
        {
            return (null, "PROTOCOL_ERROR", "收到非法长度的数据帧。");
        }

        var payload = new byte[length];
        if (!await ReadExactAsync(stream, payload, ct).ConfigureAwait(false))
        {
            return (null, "CONNECTION_CLOSED", "数据帧读取不完整。");
        }

        var plain = LanCryptoHelper.Decrypt(payload, sharedKey, aad.Span);
        var env = JsonSerializer.Deserialize<WireEnvelope>(plain, JsonOptions);
        return (env, null, null);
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
            ("AUTH_TAG_MISMATCH", $"与 {peer.DeviceName} 握手失败：AES-256 共享密钥不一致或认证标签无效。"),
        OperationCanceledException =>
            ("CONNECTION_TIMEOUT", $"与 {peer.DeviceName} ({peer.Endpoint}) 连接超时，请检查防火墙入站端口。"),
        SocketException sockEx =>
            ("CONNECTION_REFUSED", $"无法连接到 {peer.DeviceName} ({peer.Endpoint})：{sockEx.SocketErrorCode}"),
        _ => ("SYNC_ERROR", ex.Message)
    };

    private async Task StopCoreAsync()
    {
        IsRunning = false;
        try { _daemonCts?.Cancel(); } catch { }
        try { _tcpListener?.Stop(); } catch { }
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

        _daemonCts?.Dispose();
        _daemonCts = null;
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

    private sealed class WireEnvelope
    {
        public string Type { get; set; } = string.Empty;
        public string? DeviceName { get; set; }
        public string? AppVersion { get; set; }
        public DateTimeOffset TimestampUtc { get; set; }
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
