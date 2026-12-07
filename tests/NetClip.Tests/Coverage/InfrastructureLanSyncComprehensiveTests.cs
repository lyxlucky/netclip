using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using AwesomeAssertions;
using NetClip.Core.Models;
using NetClip.Infrastructure.Sync;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Coverage;

[Trait(TestCategories.Key, TestCategories.Unit)]
[Trait(TestCategories.Key, TestCategories.Security)]
public sealed class InfrastructureLanSyncComprehensiveTests
{
    [Fact]
    public void LanCryptoHelper_AndLanNetworkHelper_CoverValidationDiscoveryTargetsAndPngGuards()
    {
        // LanCryptoHelper validation & cache helpers
        LanCryptoHelper.ClearDerivedKeyCache();
        var keyId = LanCryptoHelper.ComputeKeyId("StrongLanSecretKey_123456");
        keyId.Should().HaveCount(LanCryptoHelper.KeyIdSize);

        FluentActions.Invoking(() => LanCryptoHelper.ComputeKeyId(new byte[16])).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => LanCryptoHelper.EncryptWithKey("hi"u8, new byte[16], "aad"u8)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => LanCryptoHelper.DecryptWithKey(new byte[64], new byte[16], "aad"u8)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => LanCryptoHelper.DecryptWithKey(new byte[10], new byte[32], "aad"u8)).Should().Throw<System.Security.Cryptography.CryptographicException>();

        var kp = LanCryptoHelper.CreateEphemeralKeyPair();
        using (kp.KeyPair)
        {
            FluentActions.Invoking(() => LanCryptoHelper.DeriveEcdheSharedSecret(kp.KeyPair, new byte[32])).Should().Throw<System.Security.Cryptography.CryptographicException>();
        }

        FluentActions.Invoking(() => LanCryptoHelper.DeriveSessionKeys(new byte[16], [1, 2], new byte[16], new byte[16], new byte[8])).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => LanCryptoHelper.DeriveSessionKeys(new byte[32], [], new byte[16], new byte[16], new byte[8])).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => LanCryptoHelper.DeriveSessionKeys(new byte[32], [1, 2], new byte[8], new byte[16], new byte[8])).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => LanCryptoHelper.DeriveSessionKeys(new byte[32], [1, 2], new byte[16], new byte[8], new byte[8])).Should().Throw<ArgumentException>();

        // LanNetworkHelper: null normalize, IPv6 & RFC1918 boundaries, empty preferred IPv4
        LanNetworkHelper.NormalizeRemoteAddress(null).Should().Be("unknown");
        LanNetworkHelper.IsPrivateRfc1918(IPAddress.IPv6Loopback).Should().BeFalse();
        LanNetworkHelper.IsApipa(IPAddress.IPv6Loopback).Should().BeFalse();
        LanNetworkHelper.IsPrivateRfc1918(IPAddress.Parse("172.15.0.1")).Should().BeFalse();
        LanNetworkHelper.IsPrivateRfc1918(IPAddress.Parse("172.16.0.1")).Should().BeTrue();
        LanNetworkHelper.IsPrivateRfc1918(IPAddress.Parse("172.32.0.1")).Should().BeFalse();
        LanNetworkHelper.SelectPreferredLanIpv4([]).Should().BeNull();

        // SelectDiscoveryInterfaceTargets: physical preferred over virtual, null mask skipped, broadcast calc, dedup
        var mask24 = IPAddress.Parse("255.255.255.0");
        var mixedCandidates = new[]
        {
            new LanInterfaceCandidate("Ethernet", "Intel Ethernet", NetworkInterfaceType.Ethernet, OperationalStatus.Up, IPAddress.Parse("192.168.10.25"), mask24, HasIPv4Gateway: true),
            new LanInterfaceCandidate("EthernetDup", "Intel Ethernet", NetworkInterfaceType.Ethernet, OperationalStatus.Up, IPAddress.Parse("192.168.10.25"), mask24, HasIPv4Gateway: true),
            new LanInterfaceCandidate("NoMask", "Intel", NetworkInterfaceType.Ethernet, OperationalStatus.Up, IPAddress.Parse("192.168.11.25"), null, HasIPv4Gateway: true),
            new LanInterfaceCandidate("vEthernet (WSL)", "Hyper-V Virtual", NetworkInterfaceType.Ethernet, OperationalStatus.Up, IPAddress.Parse("172.24.0.1"), mask24, HasIPv4Gateway: false)
        };
        var physicalTargets = LanNetworkHelper.SelectDiscoveryInterfaceTargets(mixedCandidates);
        physicalTargets.Should().ContainSingle();
        physicalTargets[0].LocalAddress.Should().Be(IPAddress.Parse("192.168.10.25"));
        physicalTargets[0].BroadcastAddress.Should().Be(IPAddress.Parse("192.168.10.255"));

        // Fallback to virtual adapter when no physical NIC exists (still skips APIPA & Tunnel)
        var virtualOnly = new[]
        {
            new LanInterfaceCandidate("APIPA", "Link", NetworkInterfaceType.Ethernet, OperationalStatus.Up, IPAddress.Parse("169.254.1.2"), mask24, HasIPv4Gateway: false),
            new LanInterfaceCandidate("Tun0", "Tunnel", NetworkInterfaceType.Tunnel, OperationalStatus.Up, IPAddress.Parse("10.8.0.2"), mask24, HasIPv4Gateway: false),
            new LanInterfaceCandidate("vEthernet (Docker)", "Docker Virtual", NetworkInterfaceType.Ethernet, OperationalStatus.Up, IPAddress.Parse("172.17.0.2"), IPAddress.Parse("255.255.0.0"), HasIPv4Gateway: false)
        };
        var virtualTargets = LanNetworkHelper.SelectDiscoveryInterfaceTargets(virtualOnly);
        virtualTargets.Should().ContainSingle();
        virtualTargets[0].BroadcastAddress.Should().Be(IPAddress.Parse("172.17.255.255"));

        // TryValidatePngPayload: minimal PNG (no IHDR) bad declared dims, IHDR invalid dims
        byte[] minimalPng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        LanNetworkHelper.TryValidatePngPayload(minimalPng, -1, 10, out _, out _).Should().BeFalse();
        LanNetworkHelper.TryValidatePngPayload(minimalPng, 10, 0, out _, out _).Should().BeFalse();
        LanNetworkHelper.TryValidatePngPayload(minimalPng, 10, 20, out var vw, out var vh).Should().BeTrue();
        vw.Should().Be(10);
        vh.Should().Be(20);

        var badIhdrPng = new byte[24];
        Buffer.BlockCopy(minimalPng, 0, badIhdrPng, 0, 8);
        badIhdrPng[12] = (byte)'I';
        badIhdrPng[13] = (byte)'H';
        badIhdrPng[14] = (byte)'D';
        badIhdrPng[15] = (byte)'R';
        BinaryPrimitives.WriteInt32BigEndian(badIhdrPng.AsSpan(16, 4), 100);
        BinaryPrimitives.WriteInt32BigEndian(badIhdrPng.AsSpan(20, 4), 20000);
        LanNetworkHelper.TryValidatePngPayload(badIhdrPng, 100, 100, out _, out _).Should().BeFalse();
    }

    [Fact]
    [Trait(TestCategories.Key, TestCategories.Integration)]
    public async Task LanSyncService_ValidationGuards_DisabledPeerErrorCode_RichFormats_AndHealthProbe()
    {
        await using var senderFx = await NetClipWorkspaceFixture.CreateAsync("LanSendCov");
        await using var receiverFx = await NetClipWorkspaceFixture.CreateAsync("LanRecvCov");
        await using var sender = senderFx.CreateLanSyncService();
        await using var receiver = receiverFx.CreateLanSyncService();

        const string sharedKey = "SharedSecret_LanSync_Coverage_1234";
        var recvPort = GetFreeTcpPort();

        // Start receiver with blank deviceName (tests fallback) & verify LocalKeyFingerprint
        await receiver.StartAsync(recvPort, sharedKey, "   ");
        receiver.IsRunning.Should().BeTrue();
        receiver.LocalKeyFingerprint.Should().NotBeNullOrWhiteSpace();

        // TestHandshakeAsync input validation guards
        (await sender.TestHandshakeAsync("   ", recvPort, sharedKey)).ErrorCode.Should().Be("INVALID_HOST");
        (await sender.TestHandshakeAsync("127.0.0.1", recvPort, "short")).ErrorCode.Should().Be("EMPTY_KEY");

        // Wrong key -> AUTH_TAG_MISMATCH
        var wrongKey = await sender.TestHandshakeAsync("127.0.0.1", recvPort, "WrongSharedSecretKey_9999999999");
        wrongKey.Success.Should().BeFalse();
        wrongKey.ErrorCode.Should().Be("AUTH_TAG_MISMATCH");

        // Valid handshake
        var okHandshake = await sender.TestHandshakeAsync("127.0.0.1", recvPort, sharedKey);
        okHandshake.Success.Should().BeTrue();

        // SendClipToPeer guards: ReceiveOnly -> DIRECTION_BLOCKED, short key -> EMPTY_KEY
        var sampleEntry = await senderFx.HistoryService.CreateManualTextClipAsync("hello-lan-rich");
        sampleEntry.Should().NotBeNull();
        await senderFx.ClipboardRepository.SaveFormatsAsync(
            sampleEntry!.Id,
            [new ClipboardFormatData(ClipboardFormatNames.Html, "<b>hello-lan-rich</b>"u8.ToArray())]);

        var receiveOnlyPeer = await sender.AddOrUpdatePeerAsync(new LanPeer
        {
            DeviceName = "RecvOnly",
            Host = "127.0.0.1",
            Port = recvPort,
            SharedKey = sharedKey,
            Direction = LanSyncDirection.ReceiveOnly,
            IsEnabled = true
        });
        (await sender.SendClipToPeerAsync(receiveOnlyPeer, sampleEntry)).ErrorCode.Should().Be("DIRECTION_BLOCKED");

        var shortKeyPeer = await sender.AddOrUpdatePeerAsync(new LanPeer
        {
            DeviceName = "ShortKey",
            Host = "127.0.0.1",
            Port = recvPort,
            SharedKey = "tiny",
            Direction = LanSyncDirection.Bidirectional,
            IsEnabled = true
        });
        (await sender.SendClipToPeerAsync(shortKeyPeer, sampleEntry)).ErrorCode.Should().Be("EMPTY_KEY");

        // Normal peer with rich AdditionalFormats round-trips cleanly
        var activePeer = await sender.AddOrUpdatePeerAsync(new LanPeer
        {
            DeviceName = "ActiveRecv",
            Host = "127.0.0.1",
            Port = recvPort,
            SharedKey = sharedKey,
            Direction = LanSyncDirection.Bidirectional,
            IsEnabled = true
        });
        var richResult = await sender.SendClipToPeerAsync(activePeer, sampleEntry);
        richResult.Succeeded.Should().BeTrue();

        var receivedEntries = await receiverFx.ClipboardRepository.QueryAsync(new ClipboardQuery { Limit = 20 });
        var receivedRich = receivedEntries.Single(e => e.TextContent == "hello-lan-rich");
        (await receiverFx.ClipboardRepository.GetFormatsAsync(receivedRich.Id)).Should().ContainSingle();

        // REGRESSION: Disabled peer on receiver side returns PEER_DISABLED (not DIRECTION_BLOCKED!)
        var senderPort = GetFreeTcpPort();
        await sender.StartAsync(senderPort, sharedKey, "SenderNode");
        await receiver.AddOrUpdatePeerAsync(new LanPeer
        {
            DeviceName = "SenderNode",
            DeviceId = sender.LocalDeviceId,
            Host = "127.0.0.1",
            Port = senderPort,
            SharedKey = sharedKey,
            Direction = LanSyncDirection.Bidirectional,
            IsEnabled = false
        });
        var disabledRes = await sender.SendClipToPeerAsync(activePeer, sampleEntry);
        disabledRes.Succeeded.Should().BeFalse();
        disabledRes.ErrorCode.Should().Be("PEER_DISABLED");

        // ProbePeersHealthAsync on enabled peers
        var unreachablePort = GetFreeTcpPort();
        var offlinePeer = await sender.AddOrUpdatePeerAsync(new LanPeer
        {
            DeviceName = "OfflinePeer",
            Host = "127.0.0.1",
            Port = unreachablePort,
            SharedKey = sharedKey,
            Direction = LanSyncDirection.Bidirectional,
            IsEnabled = true
        });
        await sender.ProbePeersHealthAsync();
        (await sender.GetPeersAsync()).Single(p => p.Id == offlinePeer.Id).IsOnline.Should().BeFalse();

        await sender.RemovePeerAsync(offlinePeer.Id);
        await sender.RemovePeerAsync(activePeer.Id);
        await sender.RemovePeerAsync(receiveOnlyPeer.Id);
        await sender.RemovePeerAsync(shortKeyPeer.Id);
        await sender.ProbePeersHealthAsync();

        await sender.StopAsync();
        await receiver.StopAsync();
    }

    [Fact]
    [Trait(TestCategories.Key, TestCategories.Integration)]
    public async Task LanSyncService_UdpDiscoveryLoop_ReceivesProbeAndRepliesAndFiltersSelf()
    {
        await using var fx = await NetClipWorkspaceFixture.CreateAsync("LanUdpCov");
        await using var service = fx.CreateLanSyncService();

        string? replyText = null;
        for (var attempt = 0; attempt < 3 && replyText is null; attempt++)
        {
            var port = GetFreeTcpAndUdpDiscoveryPort();
            await service.StartAsync(port, "UdpDiscoverySecretKey_123456", "UdpServerNode");
            service.IsRunning.Should().BeTrue();

            try
            {
                using var probeClient = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                // Send an unrecognized datagram first (should be ignored), then the exact discovery probe
                var ignoredBytes = Encoding.UTF8.GetBytes("NETCLIP_DISCOVER_V1|InvalidExtra");
                await probeClient.SendAsync(ignoredBytes, new IPEndPoint(IPAddress.Loopback, port + 1));
                var probeBytes = Encoding.UTF8.GetBytes("NETCLIP_DISCOVER_V1");
                await probeClient.SendAsync(probeBytes, new IPEndPoint(IPAddress.Loopback, port + 1));

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                var reply = await probeClient.ReceiveAsync(cts.Token);
                replyText = Encoding.UTF8.GetString(reply.Buffer);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset && attempt < 2)
            {
                // Transient Windows WSAECONNRESET if another parallel process/test claimed (port + 1) UDP between probe and bind
                await service.StopAsync();
            }
        }

        replyText.Should().NotBeNull();
        replyText!.Should().StartWith("NETCLIP_HERE_V1|UdpServerNode|");
        replyText.Should().Contain(service.LocalDeviceId);

        await service.StopAsync();
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Any, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static int GetFreeTcpAndUdpDiscoveryPort()
    {
        for (var attempt = 0; attempt < 32; attempt++)
        {
            using var tcp = new TcpListener(IPAddress.Any, 0);
            tcp.Start();
            var port = ((IPEndPoint)tcp.LocalEndpoint).Port;
            if (port >= 65535)
            {
                tcp.Stop();
                continue;
            }

            try
            {
                using var udp = new UdpClient();
                udp.Client.Bind(new IPEndPoint(IPAddress.Any, port + 1));
                tcp.Stop();
                return port;
            }
            catch (SocketException)
            {
                tcp.Stop();
            }
        }

        return GetFreeTcpPort();
    }
}
