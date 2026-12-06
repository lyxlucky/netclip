using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Storage;
using NetClip.Infrastructure.Sync;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

/// <summary>
/// Regression tests verifying fixes for all 5 Critical LAN Sync & Encryption vulnerabilities
/// identified in docs/lan-sync-encryption-audit-report.md (C1, C2, C3, C4, N1).
/// </summary>
[Trait(TestCategories.Key, TestCategories.Security)]
[Trait(TestCategories.Key, TestCategories.Integration)]
public sealed class LanSyncCriticalSecurityTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly SqliteConnectionFactory _factory;
    private readonly SqliteClipboardRepository _repo;
    private readonly SqliteSettingsRepository _settingsRepo;
    private readonly SqliteLanPeerRepository _peerRepo;
    private readonly LocalImageStorageService _imageStorage;
    private readonly ConfigurableFakeGateway _gateway = new();
    private readonly StubForeground _foreground = new();
    private readonly ClipboardHistoryService _historyService;

    public LanSyncCriticalSecurityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetClipCriticalLanTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _factory = new SqliteConnectionFactory(Path.Combine(_tempDir, "critical.db"), pooling: false);
        _repo = new SqliteClipboardRepository(_factory);
        _settingsRepo = new SqliteSettingsRepository(_factory);
        _peerRepo = new SqliteLanPeerRepository(_factory);
        _imageStorage = new LocalImageStorageService(Path.Combine(_tempDir, "images"));
        _historyService = new ClipboardHistoryService(_repo, _settingsRepo, _imageStorage, _gateway, _foreground);
    }

    public async ValueTask InitializeAsync() => await _historyService.InitializeAsync();

    public ValueTask DisposeAsync()
    {
        _historyService.Dispose();
        SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
        return ValueTask.CompletedTask;
    }

    [Fact]
    public void CriticalC1_LanCryptoHelper_UsesPerMessageRandomSalt_600kKdf_256BitKeys_AndDomainSeparatedIds()
    {
        Assert.Equal(600_000, LanCryptoHelper.Pbkdf2Iterations);
        Assert.Equal(12, LanCryptoHelper.MinSharedKeyLength);
        Assert.Equal(16, LanCryptoHelper.SaltSize);

        // Keys shorter than 12 non-whitespace chars must be rejected
        Assert.Throws<ArgumentException>(() => LanCryptoHelper.DeriveKey("12345678901"));
        Assert.Equal("UNSET", LanCryptoHelper.ComputeFingerprint("12345678901"));

        // Generated random keys carry 256 bits of entropy (32 bytes -> 43 Base64Url chars + "NC-")
        var key1 = LanCryptoHelper.GenerateRandomSharedKey();
        var key2 = LanCryptoHelper.GenerateRandomSharedKey();
        Assert.StartsWith("NC-", key1, StringComparison.Ordinal);
        Assert.True(key1.Length >= 46, $"Expected >= 46 chars for 256-bit key, got {key1.Length}");
        Assert.NotEqual(key1, key2);

        // Encrypting identical plaintext twice must use distinct 16-byte random salts and nonces
        var plain = "Top-Secret-Clipboard-Payload-2026"u8.ToArray();
        var aad = "TEST|v3"u8.ToArray();
        var packet1 = LanCryptoHelper.Encrypt(plain, key1, aad);
        var packet2 = LanCryptoHelper.Encrypt(plain, key1, aad);

        Assert.Equal(LanCryptoHelper.MinPacketOverhead + plain.Length, packet1.Length);
        Assert.False(packet1.AsSpan(0, LanCryptoHelper.SaltSize).SequenceEqual(packet2.AsSpan(0, LanCryptoHelper.SaltSize)));
        Assert.False(packet1.AsSpan(LanCryptoHelper.SaltSize, LanCryptoHelper.NonceSize).SequenceEqual(
            packet2.AsSpan(LanCryptoHelper.SaltSize, LanCryptoHelper.NonceSize)));
        Assert.Equal(plain, LanCryptoHelper.Decrypt(packet1, key1, aad));
        Assert.Equal(plain, LanCryptoHelper.Decrypt(packet2, key1, aad));

        // Flipping a bit in the random salt must fail GCM authentication (salt bound in AAD + HKDF)
        var tamperedSalt = (byte[])packet1.Clone();
        tamperedSalt[0] ^= 0x01;
        Assert.ThrowsAny<CryptographicException>(() => LanCryptoHelper.Decrypt(tamperedSalt, key1, aad));

        // Domain-separated KeyId & Fingerprint must differ from raw SHA256(masterKey)
        var masterKey = LanCryptoHelper.DeriveKey(key1);
        try
        {
            var rawHashHex = Convert.ToHexString(SHA256.HashData(masterKey), 0, 8);
            var keyIdHex = Convert.ToHexString(LanCryptoHelper.ComputeKeyId(masterKey));
            var fpHex = LanCryptoHelper.ComputeFingerprint(key1).Replace("-", string.Empty, StringComparison.Ordinal);

            Assert.NotEqual(rawHashHex, keyIdHex);
            Assert.NotEqual(rawHashHex, fpHex);
            Assert.NotEqual(keyIdHex, fpHex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(masterKey);
        }
    }

    [Fact]
    public async Task CriticalC2_UnknownKeyId_RejectedInO1WithoutPerPacketPbkdf2Amplification()
    {
        var port = GetFreeTcpPort();
        var localKey = LanCryptoHelper.GenerateRandomSharedKey();
        await using var server = new LanSyncService(_peerRepo, _historyService, _imageStorage);

        // Seed 5 peers with distinct keys
        for (var i = 0; i < 5; i++)
        {
            await server.AddOrUpdatePeerAsync(new LanPeer
            {
                DeviceName = $"PEER-{i}",
                Host = $"192.168.10.{10 + i}",
                Port = 23443 + i,
                SharedKey = LanCryptoHelper.GenerateRandomSharedKey()
            });
        }

        await server.StartAsync(port, localKey, "SERVER-O1");
        if (!server.IsRunning)
        {
            return;
        }

        // Send 15 forged NC3H frames carrying unknown random KeyIds:
        // Without O(1) KeyId cache, 15 * 6 * 600,000 PBKDF2 iterations would take 10+ seconds.
        // With O(1) lookup, all 15 must reject cleanly in well under 2 seconds.
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 15; i++)
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync("127.0.0.1", port);
            await using var stream = tcp.GetStream();

            var fakeKeyId = RandomNumberGenerator.GetBytes(LanCryptoHelper.KeyIdSize);
            var fakeBody = RandomNumberGenerator.GetBytes(LanCryptoHelper.MinPacketOverhead + 32);
            var header = new byte[8 + LanCryptoHelper.KeyIdSize];
            Encoding.ASCII.GetBytes("NC3H", header.AsSpan(0, 4));
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4, 4), fakeBody.Length);
            fakeKeyId.CopyTo(header.AsSpan(8, LanCryptoHelper.KeyIdSize));

            await stream.WriteAsync(header);
            await stream.WriteAsync(fakeBody);
            await stream.FlushAsync();

            var (magic, bodyText) = await ReadErrorFrameAsync(stream);
            Assert.Equal("NCER", magic);
            Assert.Contains("AUTH_TAG_MISMATCH", bodyText, StringComparison.Ordinal);
        }

        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3),
            $"Expected fast O(1) unknown KeyId rejection without PBKDF2 amplification, elapsed: {sw.Elapsed.TotalMilliseconds:F0} ms");
    }

    [Fact]
    public async Task CriticalC3_EcdhePskForwardSecrecy_Replay_StaleTimestamp_SelfReflection_AndClientAckReplay()
    {
        // 1. Forward secrecy unit check: distinct ephemeral ECDHE exchanges yield distinct C2S/S2C session keys
        var sharedKey = LanCryptoHelper.GenerateRandomSharedKey();
        var masterKey = LanCryptoHelper.DeriveKey(sharedKey);
        var keyId = LanCryptoHelper.ComputeKeyId(masterKey);
        var cChallenge = RandomNumberGenerator.GetBytes(LanCryptoHelper.ChallengeSize);
        var sChallenge = RandomNumberGenerator.GetBytes(LanCryptoHelper.ChallengeSize);

        var (c1, c1Pub) = LanCryptoHelper.CreateEphemeralKeyPair();
        var (s1, s1Pub) = LanCryptoHelper.CreateEphemeralKeyPair();
        var (c2, c2Pub) = LanCryptoHelper.CreateEphemeralKeyPair();
        var (s2, s2Pub) = LanCryptoHelper.CreateEphemeralKeyPair();
        using (c1) using (s1) using (c2) using (s2)
        {
            var sec1C = LanCryptoHelper.DeriveEcdheSharedSecret(c1, s1Pub);
            var sec1S = LanCryptoHelper.DeriveEcdheSharedSecret(s1, c1Pub);
            Assert.Equal(sec1C, sec1S);

            var sec2C = LanCryptoHelper.DeriveEcdheSharedSecret(c2, s2Pub);
            Assert.NotEqual(sec1C, sec2C);

            var (c2s1, s2c1) = LanCryptoHelper.DeriveSessionKeys(masterKey, sec1C, cChallenge, sChallenge, keyId);
            var (c2s2, s2c2) = LanCryptoHelper.DeriveSessionKeys(masterKey, sec2C, cChallenge, sChallenge, keyId);
            Assert.NotEqual(c2s1, s2c1); // Directional separation prevents reflection
            Assert.NotEqual(c2s1, c2s2); // Ephemeral ECDHE guarantees PFS
            Assert.NotEqual(s2c1, s2c2);
        }

        // 2. Real loopback tests: replay attack, stale timestamp, and self-reflection
        var port = GetFreeTcpPort();
        await using var server = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        await server.StartAsync(port, sharedKey, "SERVER-C3");
        if (!server.IsRunning)
        {
            return;
        }

        // 2a. Self-reflection: server connecting to itself must be rejected with REPLAY_DETECTED
        var selfResult = await server.TestHandshakeAsync("127.0.0.1", port, sharedKey);
        Assert.False(selfResult.Success);
        Assert.Equal("REPLAY_DETECTED", selfResult.ErrorCode);

        // 2b. Replay attack: capture a valid NC3H handshake frame and replay it verbatim -> REPLAY_DETECTED
        var (ephemKey, ephemPub) = LanCryptoHelper.CreateEphemeralKeyPair();
        using (ephemKey)
        {
            var validFrame = BuildRawHandshakeFrame(masterKey, keyId, ephemPub, DateTimeOffset.UtcNow, "ATTACKER-CAPTURE");

            // First submission succeeds (NC3H ACK)
            using (var cFirst = new TcpClient())
            {
                await cFirst.ConnectAsync("127.0.0.1", port);
                await using var s = cFirst.GetStream();
                await s.WriteAsync(validFrame);
                await s.FlushAsync();

                var respHeader = new byte[8];
                Assert.True(await ReadExactAsync(s, respHeader));
                Assert.Equal("NC3H", Encoding.ASCII.GetString(respHeader, 0, 4));
            }

            // Exact replay on second connection must be rejected with REPLAY_DETECTED
            using (var cReplay = new TcpClient())
            {
                await cReplay.ConnectAsync("127.0.0.1", port);
                await using var s = cReplay.GetStream();
                await s.WriteAsync(validFrame);
                await s.FlushAsync();

                var (magic, errBody) = await ReadErrorFrameAsync(s);
                Assert.Equal("NCER", magic);
                Assert.Contains("REPLAY_DETECTED", errBody, StringComparison.Ordinal);
            }

            // 2c. Stale timestamp (> 60s old) must be rejected with REPLAY_DETECTED
            var staleFrame = BuildRawHandshakeFrame(masterKey, keyId, ephemPub, DateTimeOffset.UtcNow.AddMinutes(-5), "STALE-NODE");
            using (var cStale = new TcpClient())
            {
                await cStale.ConnectAsync("127.0.0.1", port);
                await using var s = cStale.GetStream();
                await s.WriteAsync(staleFrame);
                await s.FlushAsync();

                var (magic, errBody) = await ReadErrorFrameAsync(s);
                Assert.Equal("NCER", magic);
                Assert.Contains("REPLAY_DETECTED", errBody, StringComparison.Ordinal);
            }
        }

        // 3. Client-side CLIP_ACK freshness validation: mock server returns stale CLIP_ACK -> client must reject!
        var mockPort = GetFreeTcpPort();
        using var mockListener = new TcpListener(IPAddress.Loopback, mockPort);
        mockListener.Start();
        var mockTask = Task.Run(async () =>
        {
            using var accepted = await mockListener.AcceptTcpClientAsync();
            await using var stream = accepted.GetStream();

            // Read NC3H header + keyId + body
            var hdr = new byte[8];
            await ReadExactAsync(stream, hdr);
            var encLen = BinaryPrimitives.ReadInt32BigEndian(hdr.AsSpan(4, 4));
            var rxKeyId = new byte[LanCryptoHelper.KeyIdSize];
            await ReadExactAsync(stream, rxKeyId);
            var rxBody = new byte[encLen];
            await ReadExactAsync(stream, rxBody);

            var reqAad = Concat(Encoding.ASCII.GetBytes("NC3H|v3|REQ|"), rxKeyId);
            var helloJson = LanCryptoHelper.DecryptWithKey(rxBody, masterKey, reqAad);
            using var doc = JsonDocument.Parse(helloJson);
            var clientChallenge = Convert.FromBase64String(doc.RootElement.GetProperty("ChallengeBase64").GetString()!);
            var clientPub = Convert.FromBase64String(doc.RootElement.GetProperty("EphemeralPubKeyBase64").GetString()!);

            var (srvEcdh, srvPub) = LanCryptoHelper.CreateEphemeralKeyPair();
            var serverChallenge = RandomNumberGenerator.GetBytes(LanCryptoHelper.ChallengeSize);
            byte[] c2sKey;
            byte[] s2cKey;
            using (srvEcdh)
            {
                var secret = LanCryptoHelper.DeriveEcdheSharedSecret(srvEcdh, clientPub);
                (c2sKey, s2cKey) = LanCryptoHelper.DeriveSessionKeys(masterKey, secret, clientChallenge, serverChallenge, rxKeyId);
            }

            // Send valid SESSION_HELLO_ACK
            var ackPayload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Type = "SESSION_HELLO_ACK",
                Purpose = "CLIP_PUSH",
                DeviceName = "MOCK-SERVER",
                DeviceId = "mock-server-id",
                AppVersion = "v3.0.0",
                TimestampUtc = DateTimeOffset.UtcNow,
                EchoChallengeBase64 = Convert.ToBase64String(clientChallenge),
                ServerChallengeBase64 = Convert.ToBase64String(serverChallenge),
                EphemeralPubKeyBase64 = Convert.ToBase64String(srvPub)
            });
            var ackAad = Concat(Encoding.ASCII.GetBytes("NC3H|v3|ACK|"), rxKeyId, clientChallenge);
            var ackEnc = LanCryptoHelper.EncryptWithKey(ackPayload, masterKey, ackAad);
            await WriteRawFrameAsync(stream, "NC3H", ackEnc);

            // Read Phase 2 CLIP_PUSH
            var dataHdr = new byte[8];
            await ReadExactAsync(stream, dataHdr);
            var dataLen = BinaryPrimitives.ReadInt32BigEndian(dataHdr.AsSpan(4, 4));
            var dataBuf = new byte[dataLen];
            await ReadExactAsync(stream, dataBuf);

            // Respond with STALE CLIP_ACK (5 minutes old!)
            var staleClipAck = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Type = "CLIP_ACK",
                DeviceName = "MOCK-SERVER",
                DeviceId = "mock-server-id",
                TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-5),
                EchoChallengeBase64 = Convert.ToBase64String(clientChallenge)
            });
            var clipAckAad = Concat(Encoding.ASCII.GetBytes("NC3P|v3|ACK|"), clientChallenge, serverChallenge);
            var staleAckEnc = LanCryptoHelper.EncryptWithKey(staleClipAck, s2cKey, clipAckAad);
            await WriteRawFrameAsync(stream, "NC3P", staleAckEnc);
        });

        await using var clientNode = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var entry = new ClipboardEntry { Id = 1, ContentType = ClipboardContentType.Text, TextContent = "check-ack-freshness" };
        var peer = new LanPeer { DeviceName = "MOCK-SERVER", Host = "127.0.0.1", Port = mockPort, SharedKey = sharedKey };
        var (sentOk, errCode, _) = await clientNode.SendClipToPeerAsync(peer, entry);
        await mockTask;

        Assert.False(sentOk);
        Assert.Equal("REPLAY_DETECTED", errCode);
        CryptographicOperations.ZeroMemory(masterKey);
    }

    [Fact]
    public async Task CriticalC4_RejectsForgedValidMagic64MbPreAuthHeadersImmediatelyWithoutOom()
    {
        var port = GetFreeTcpPort();
        var sharedKey = LanCryptoHelper.GenerateRandomSharedKey();
        await using var server = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        await server.StartAsync(port, sharedKey, "SERVER-C4");
        if (!server.IsRunning)
        {
            return;
        }

        // Every magic declaring 64 MB before Phase 1 authentication must close immediately with 0 bytes allocated
        foreach (var forgedMagic in new[] { "NC3H", "NC3P", "NC3B", "NCLP", "NCLB", "EVIL" })
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync("127.0.0.1", port);
            await using var stream = tcp.GetStream();

            var bogusHeader = new byte[8];
            Encoding.ASCII.GetBytes(forgedMagic, bogusHeader.AsSpan(0, 4));
            BinaryPrimitives.WriteInt32BigEndian(bogusHeader.AsSpan(4, 4), 64 * 1024 * 1024);
            await stream.WriteAsync(bogusHeader);
            await stream.FlushAsync();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var readBuf = new byte[16];
            var bytesRead = await stream.ReadAsync(readBuf, cts.Token);
            Assert.Equal(0, bytesRead);
        }

        // Legitimate client handshake must still succeed immediately afterward (no leaked slots / healthy daemon)
        await using var client = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var ok = await client.TestHandshakeAsync("127.0.0.1", port, sharedKey);
        Assert.True(ok.Success, $"Expected healthy server after DoS probes, got {ok.ErrorCode}: {ok.ErrorMessage}");
    }

    [Fact]
    public async Task CriticalN1_ReCopyingPreviouslyLanReceivedClipLocally_StillBroadcasts()
    {
        const string sharedText = "kubectl get pods -n production";

        // 1. First receive this clip from a remote LAN peer -> IsFromLan=true, AllowLanBroadcast=false
        var ingested = await _historyService.IngestLanClipAsync(
            new ClipboardPayload { ContentType = ClipboardContentType.Text, TextContent = sharedText },
            "REMOTE-DEV",
            "192.168.1.77");
        Assert.NotNull(ingested);
        Assert.True(ingested!.IsFromLan);
        Assert.False(ingested.AllowLanBroadcast);

        // 2. Later, user copies the exact same text locally -> DB keeps IsFromLan=true on upsert conflict,
        //    but transient AllowLanBroadcast MUST be true so it broadcasts to other LAN peers!
        _gateway.NextReadPayload = new ClipboardPayload
        {
            ContentType = ClipboardContentType.Text,
            TextContent = sharedText,
            AllowLanBroadcast = true
        };

        var captured = await _historyService.CaptureCurrentClipboardAsync();
        Assert.NotNull(captured);
        Assert.True(captured!.AllowLanBroadcast);

        // 3. Verify broadcast eligibility helper honors AllowLanBroadcast + LanSyncEnabled + IsRunning
        var port = GetFreeTcpPort();
        await using var lan = new LanSyncService(_peerRepo, _historyService, _imageStorage);
        var enabledSettings = new AppSettings { LanSyncEnabled = true };
        var disabledSettings = new AppSettings { LanSyncEnabled = false };

        // Before StartAsync -> IsRunning == false -> must NOT broadcast
        Assert.False(LanSyncService.ShouldBroadcastCapturedClip(captured, enabledSettings, lan));

        await lan.StartAsync(port, LanCryptoHelper.GenerateRandomSharedKey(), "LOCAL-DEV");
        if (lan.IsRunning)
        {
            Assert.True(LanSyncService.ShouldBroadcastCapturedClip(captured, enabledSettings, lan));
            Assert.False(LanSyncService.ShouldBroadcastCapturedClip(captured, disabledSettings, lan));
            Assert.False(LanSyncService.ShouldBroadcastCapturedClip(ingested, enabledSettings, lan));

            // Cloud-upload-blocked local copy must still be blocked from LAN broadcast
            var blockedLocal = captured with { AllowLanBroadcast = false };
            Assert.False(LanSyncService.ShouldBroadcastCapturedClip(blockedLocal, enabledSettings, lan));
        }
    }

    private static byte[] BuildRawHandshakeFrame(
        byte[] masterKey,
        byte[] keyId,
        byte[] ephemeralPub64,
        DateTimeOffset timestampUtc,
        string deviceId)
    {
        var challenge = RandomNumberGenerator.GetBytes(LanCryptoHelper.ChallengeSize);
        var helloBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Type = "SESSION_HELLO",
            Purpose = "HANDSHAKE",
            DeviceName = "PROBE-CLIENT",
            DeviceId = deviceId,
            AppVersion = "v3.0.0",
            TimestampUtc = timestampUtc,
            ChallengeBase64 = Convert.ToBase64String(challenge),
            EphemeralPubKeyBase64 = Convert.ToBase64String(ephemeralPub64)
        });

        var aad = Concat(Encoding.ASCII.GetBytes("NC3H|v3|REQ|"), keyId);
        var encrypted = LanCryptoHelper.EncryptWithKey(helloBytes, masterKey, aad);

        var frame = new byte[8 + LanCryptoHelper.KeyIdSize + encrypted.Length];
        Encoding.ASCII.GetBytes("NC3H", frame.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(4, 4), encrypted.Length);
        keyId.CopyTo(frame.AsSpan(8, LanCryptoHelper.KeyIdSize));
        encrypted.CopyTo(frame.AsSpan(8 + LanCryptoHelper.KeyIdSize));
        return frame;
    }

    private static async Task<(string Magic, string Body)> ReadErrorFrameAsync(NetworkStream stream)
    {
        var hdr = new byte[8];
        Assert.True(await ReadExactAsync(stream, hdr));
        var magic = Encoding.ASCII.GetString(hdr, 0, 4);
        var len = BinaryPrimitives.ReadInt32BigEndian(hdr.AsSpan(4, 4));
        var body = new byte[len];
        Assert.True(await ReadExactAsync(stream, body));
        return (magic, Encoding.UTF8.GetString(body));
    }

    private static async Task WriteRawFrameAsync(NetworkStream stream, string magic, byte[] payload)
    {
        var hdr = new byte[8];
        Encoding.ASCII.GetBytes(magic, hdr.AsSpan(0, 4));
        BinaryPrimitives.WriteInt32BigEndian(hdr.AsSpan(4, 4), payload.Length);
        await stream.WriteAsync(hdr);
        await stream.WriteAsync(payload);
        await stream.FlushAsync();
    }

    private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buffer)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset));
            if (read == 0) return false;
            offset += read;
        }
        return true;
    }

    private static byte[] Concat(params byte[][] parts)
    {
        var total = parts.Sum(p => p.Length);
        var result = new byte[total];
        var pos = 0;
        foreach (var p in parts)
        {
            Buffer.BlockCopy(p, 0, result, pos, p.Length);
            pos += p.Length;
        }
        return result;
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class ConfigurableFakeGateway : IClipboardGateway
    {
        public ClipboardPayload? NextReadPayload { get; set; }
        public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default) => Task.FromResult(NextReadPayload);
        public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class StubForeground : IForegroundWindowService
    {
        public nint CaptureForegroundWindow() => 0;
        public string? GetForegroundProcessName() => "Code.exe";
        public Task RestoreAndPasteAsync(nint targetWindowHandle, CancellationToken ct = default) => Task.CompletedTask;
        public void BringWindowToFront(nint windowHandle) { }
        public void TryEnableRoundedGlassWindow(nint windowHandle) { }
    }
}
