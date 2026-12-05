using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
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
/// - TCP framed listener (default :23443) with AES-256-GCM authenticated packets
/// - Explicit AUTH_TAG_MISMATCH / connection failure diagnostics for Screen 17 Scenario C
/// </summary>
public sealed class LanSyncService : ILanSyncService
{
    private const string LogCategory = nameof(LanSyncService);
    private const string MagicHeader = "NCLP";
    private const string DiscoveryProbe = "NETCLIP_DISCOVER_V1";
    private const string DiscoveryReplyPrefix = "NETCLIP_HERE_V1|";
    private const int MaxPacketBytes = 64 * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly ILanPeerRepository _peerRepository;
    private readonly IClipboardHistoryService _historyService;
    private readonly IImageStorageService _imageStorage;
    private readonly IAppLogger _logger;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);

    private TcpListener? _tcpListener;
    private UdpClient? _udpDiscoveryListener;
    private CancellationTokenSource? _daemonCts;
    private Task? _tcpAcceptLoop;
    private Task? _udpListenLoop;
    private string _sharedKey = string.Empty;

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
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);

            ListenPort = Math.Clamp(port, 1024, 65534);
            _sharedKey = string.IsNullOrWhiteSpace(sharedKey) ? LanCryptoHelper.GenerateRandomSharedKey() : sharedKey;
            LocalDeviceName = string.IsNullOrWhiteSpace(deviceName) ? Environment.MachineName : deviceName.Trim();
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

            await udp.SendAsync(probeBytes, new IPEndPoint(IPAddress.Broadcast, discoveryPort), ct).ConfigureAwait(false);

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

        if (string.IsNullOrWhiteSpace(sharedKey))
        {
            return new LanHandshakeResult(false, ErrorCode: "EMPTY_KEY", ErrorMessage: "AES-256-GCM 共享配对密钥不能为空。");
        }

        var sw = Stopwatch.StartNew();
        try
        {
            using var client = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(4));

            await client.ConnectAsync(host.Trim(), port, timeoutCts.Token).ConfigureAwait(false);
            await using var stream = client.GetStream();

            var req = new WireEnvelope
            {
                Type = "HANDSHAKE_REQ",
                DeviceName = LocalDeviceName,
                AppVersion = "v2.4.0",
                TimestampUtc = DateTimeOffset.UtcNow
            };

            await WriteEncryptedFrameAsync(stream, req, sharedKey, timeoutCts.Token).ConfigureAwait(false);
            var (ack, errorCode, errorMessage) = await ReadEncryptedFrameAsync(stream, sharedKey, timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();

            if (errorCode is not null)
            {
                return new LanHandshakeResult(false, LatencyMs: (int)sw.ElapsedMilliseconds, ErrorCode: errorCode, ErrorMessage: errorMessage);
            }

            if (ack is null || !string.Equals(ack.Type, "HANDSHAKE_ACK", StringComparison.Ordinal))
            {
                return new LanHandshakeResult(false, LatencyMs: (int)sw.ElapsedMilliseconds, ErrorCode: "PROTOCOL_ERROR", ErrorMessage: "对端返回了无效的握手响应。");
            }

            return new LanHandshakeResult(
                Success: true,
                RemoteDeviceName: ack.DeviceName ?? host.Trim(),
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
        catch (OperationCanceledException)
        {
            return new LanHandshakeResult(
                false,
                ErrorCode: "CONNECTION_TIMEOUT",
                ErrorMessage: $"连接 {host}:{port} 超时，请检查目标主机防火墙是否放行入站 TCP 端口。");
        }
        catch (SocketException ex)
        {
            return new LanHandshakeResult(
                false,
                ErrorCode: "CONNECTION_REFUSED",
                ErrorMessage: $"无法连接到 {host}:{port}：{ex.SocketErrorCode}");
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

        var now = DateTimeOffset.UtcNow;
        var sw = Stopwatch.StartNew();
        try
        {
            string? imageBase64 = null;
            if (entry.ContentType == ClipboardContentType.Image && !string.IsNullOrWhiteSpace(entry.ImagePath))
            {
                var bytes = await _imageStorage.ReadPngAsync(entry.ImagePath, ct).ConfigureAwait(false);
                if (bytes is { Length: > 0 })
                {
                    imageBase64 = Convert.ToBase64String(bytes);
                }
            }

            var formats = await _historyService.GetEntryFormatsAsync(entry.Id, ct).ConfigureAwait(false);
            var wireFormats = formats.Select(f => new WireFormatDto(f.FormatName, Convert.ToBase64String(f.Data))).ToList();

            var effectiveKey = string.IsNullOrWhiteSpace(peer.SharedKey) ? _sharedKey : peer.SharedKey;
            using var client = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(6));

            await client.ConnectAsync(peer.Host, peer.Port, timeoutCts.Token).ConfigureAwait(false);
            await using var stream = client.GetStream();

            var envelope = new WireEnvelope
            {
                Type = "CLIP_PUSH",
                DeviceName = LocalDeviceName,
                AppVersion = "v2.4.0",
                TimestampUtc = now,
                ContentType = (int)entry.ContentType,
                TextContent = entry.TextContent,
                ImageBase64 = imageBase64,
                ImageWidth = entry.ImageWidth,
                ImageHeight = entry.ImageHeight,
                SourceApp = entry.SourceApp,
                Formats = wireFormats
            };

            await WriteEncryptedFrameAsync(stream, envelope, effectiveKey, timeoutCts.Token).ConfigureAwait(false);
            var (ack, errorCode, errorMessage) = await ReadEncryptedFrameAsync(stream, effectiveKey, timeoutCts.Token).ConfigureAwait(false);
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

            if (LastError?.PeerId == peer.Id)
            {
                LastError = null;
            }

            PeersChanged?.Invoke(this, EventArgs.Empty);
            return (true, null, null);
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
        var sent = 0;
        var failed = 0;

        foreach (var peer in targets)
        {
            var (ok, _, _) = await SendClipToPeerAsync(peer, entry, ct).ConfigureAwait(false);
            if (ok) sent++;
            else failed++;
        }

        return (sent, failed);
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
                _ = Task.Run(() => HandleIncomingClientAsync(client, ct), ct);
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

                // Try local shared key first, then fall back to any configured peer's shared key
                var rawFrame = await ReadRawFrameAsync(stream, ct).ConfigureAwait(false);
                if (rawFrame is null)
                {
                    return;
                }

                WireEnvelope? envelope = null;
                var matchedKey = _sharedKey;

                if (TryDecryptEnvelope(rawFrame, _sharedKey, out envelope))
                {
                    matchedKey = _sharedKey;
                }
                else
                {
                    var peers = await _peerRepository.GetAllAsync(ct).ConfigureAwait(false);
                    foreach (var p in peers)
                    {
                        if (!string.IsNullOrWhiteSpace(p.SharedKey) && TryDecryptEnvelope(rawFrame, p.SharedKey, out envelope))
                        {
                            matchedKey = p.SharedKey;
                            break;
                        }
                    }
                }

                if (envelope is null)
                {
                    await WritePlainErrorFrameAsync(stream, "AUTH_TAG_MISMATCH", "AES-256-GCM 共享密钥校验失败。", ct).ConfigureAwait(false);
                    return;
                }

                if (string.Equals(envelope.Type, "HANDSHAKE_REQ", StringComparison.Ordinal))
                {
                    var ack = new WireEnvelope
                    {
                        Type = "HANDSHAKE_ACK",
                        DeviceName = LocalDeviceName,
                        AppVersion = "v2.4.0",
                        TimestampUtc = DateTimeOffset.UtcNow
                    };
                    await WriteEncryptedFrameAsync(stream, ack, matchedKey, ct).ConfigureAwait(false);
                    return;
                }

                if (string.Equals(envelope.Type, "CLIP_PUSH", StringComparison.Ordinal))
                {
                    var contentType = (ClipboardContentType)envelope.ContentType;
                    byte[]? imageBytes = null;
                    if (contentType == ClipboardContentType.Image && !string.IsNullOrWhiteSpace(envelope.ImageBase64))
                    {
                        imageBytes = Convert.FromBase64String(envelope.ImageBase64);
                    }

                    var formats = envelope.Formats?
                        .Select(f => new ClipboardFormatData(f.FormatName, Convert.FromBase64String(f.DataBase64)))
                        .ToList() ?? new List<ClipboardFormatData>();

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
                        ct).ConfigureAwait(false);

                    var ack = new WireEnvelope
                    {
                        Type = "CLIP_ACK",
                        DeviceName = LocalDeviceName,
                        TimestampUtc = DateTimeOffset.UtcNow
                    };
                    await WriteEncryptedFrameAsync(stream, ack, matchedKey, ct).ConfigureAwait(false);

                    if (saved is not null)
                    {
                        ClipReceivedFromPeer?.Invoke(this, saved);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(LogCategory, $"Incoming LAN sync connection ended: {ex.Message}");
            }
        }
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

                var osLabel = OperatingSystem.IsWindows() ? "Windows 11" : Environment.OSVersion.Platform.ToString();
                var reply = $"{DiscoveryReplyPrefix}{LocalDeviceName}|{ListenPort}|{osLabel}|NetClip v2.4";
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

    private static bool TryDecryptEnvelope(byte[] encryptedFrame, string sharedKey, out WireEnvelope? envelope)
    {
        envelope = null;
        if (string.IsNullOrWhiteSpace(sharedKey))
        {
            return false;
        }

        try
        {
            var plain = LanCryptoHelper.Decrypt(encryptedFrame, sharedKey);
            envelope = JsonSerializer.Deserialize<WireEnvelope>(plain, JsonOptions);
            return envelope is not null;
        }
        catch
        {
            return false;
        }
    }

    private static async Task WriteEncryptedFrameAsync(NetworkStream stream, WireEnvelope envelope, string sharedKey, CancellationToken ct)
    {
        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(envelope, JsonOptions);
        var encrypted = LanCryptoHelper.Encrypt(jsonBytes, sharedKey);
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
        Encoding.ASCII.GetBytes("NCER", header);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4, 4), errBytes.Length);
        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        await stream.WriteAsync(errBytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task<byte[]?> ReadRawFrameAsync(NetworkStream stream, CancellationToken ct)
    {
        var header = new byte[8];
        if (!await ReadExactAsync(stream, header, ct).ConfigureAwait(false))
        {
            return null;
        }

        var magic = Encoding.ASCII.GetString(header, 0, 4);
        var length = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4, 4));
        if (length <= 0 || length > MaxPacketBytes)
        {
            return null;
        }

        var payload = new byte[length];
        if (!await ReadExactAsync(stream, payload, ct).ConfigureAwait(false))
        {
            return null;
        }

        if (string.Equals(magic, MagicHeader, StringComparison.Ordinal))
        {
            return payload;
        }

        return null;
    }

    private static async Task<(WireEnvelope? Envelope, string? ErrorCode, string? ErrorMessage)> ReadEncryptedFrameAsync(
        NetworkStream stream,
        string sharedKey,
        CancellationToken ct)
    {
        var header = new byte[8];
        if (!await ReadExactAsync(stream, header, ct).ConfigureAwait(false))
        {
            return (null, "CONNECTION_CLOSED", "对端在完成加密握手前断开了连接。");
        }

        var magic = Encoding.ASCII.GetString(header, 0, 4);
        var length = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4, 4));
        if (length <= 0 || length > MaxPacketBytes)
        {
            return (null, "PROTOCOL_ERROR", "收到非法长度的数据帧。");
        }

        var payload = new byte[length];
        if (!await ReadExactAsync(stream, payload, ct).ConfigureAwait(false))
        {
            return (null, "CONNECTION_CLOSED", "数据帧读取不完整。");
        }

        if (string.Equals(magic, "NCER", StringComparison.Ordinal))
        {
            var text = Encoding.UTF8.GetString(payload);
            var parts = text.Split(':', 3);
            var code = parts.Length >= 2 ? parts[1] : "AUTH_TAG_MISMATCH";
            var msg = parts.Length >= 3 ? parts[2] : "对端拒绝连接：AES-256 共享密钥不一致。";
            return (null, code, msg);
        }

        if (!string.Equals(magic, MagicHeader, StringComparison.Ordinal))
        {
            return (null, "PROTOCOL_ERROR", "对端协议头不匹配。");
        }

        var plain = LanCryptoHelper.Decrypt(payload, sharedKey);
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
        await StopAsync().ConfigureAwait(false);
        _lifecycleGate.Dispose();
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
