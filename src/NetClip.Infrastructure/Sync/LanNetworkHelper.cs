using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace NetClip.Infrastructure.Sync;

public sealed record LanInterfaceCandidate(
    string Name,
    string Description,
    NetworkInterfaceType InterfaceType,
    OperationalStatus Status,
    IPAddress Address,
    IPAddress? IPv4Mask,
    bool HasIPv4Gateway);

/// <summary>
/// Network interface selection, IP normalization, directed broadcast resolution,
/// and incoming image/format payload validation helpers for LAN sync.
/// </summary>
public static class LanNetworkHelper
{
    public const int MaxImageDimension = 16384;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static readonly string[] VirtualAdapterKeywords =
    [
        "vethernet", "wsl", "hyper-v", "vmware", "virtualbox", "vbox",
        "docker", "tailscale", "zerotier", "wireguard", "wintun", "tap-",
        "tun ", "virtual", "hamachi", "radmin", "clash", "mihomo", "sing-box",
        "nordlynx", "openvpn", "loopback", "bluetooth"
    ];

    public static string NormalizeRemoteAddress(IPAddress? address)
    {
        if (address is null)
        {
            return "unknown";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            return address.MapToIPv4().ToString();
        }

        return address.ToString();
    }

    public static bool IsVirtualAdapter(string? name, string? description, NetworkInterfaceType type)
    {
        if (type is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
        {
            return true;
        }

        foreach (var keyword in VirtualAdapterKeywords)
        {
            if ((!string.IsNullOrWhiteSpace(name) && name.Contains(keyword, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(description) && description.Contains(keyword, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsPrivateRfc1918(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var b = address.GetAddressBytes();
        return b[0] == 10 ||
               (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
               (b[0] == 192 && b[1] == 168);
    }

    public static bool IsApipa(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var b = address.GetAddressBytes();
        return b[0] == 169 && b[1] == 254;
    }

    /// <summary>
    /// Scores active IPv4 NIC candidates and picks the real physical LAN interface (Ethernet/Wi-Fi with gateway)
    /// over virtual adapters (WSL, Hyper-V, VMware, VirtualBox, Docker, VPN TUN/TAP).
    /// </summary>
    public static string? SelectPreferredLanIpv4(IEnumerable<LanInterfaceCandidate> candidates)
    {
        LanInterfaceCandidate? best = null;
        var bestScore = int.MinValue;

        foreach (var c in candidates)
        {
            if (c.Status != OperationalStatus.Up ||
                c.Address.AddressFamily != AddressFamily.InterNetwork ||
                IPAddress.IsLoopback(c.Address) ||
                IsApipa(c.Address))
            {
                continue;
            }

            var score = 0;
            if (c.HasIPv4Gateway) score += 100;
            if (c.InterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT)
            {
                score += 60;
            }
            else if (c.InterfaceType == NetworkInterfaceType.Wireless80211)
            {
                score += 55;
            }

            if (IsPrivateRfc1918(c.Address)) score += 25;
            if (IsVirtualAdapter(c.Name, c.Description, c.InterfaceType)) score -= 250;

            if (score > bestScore)
            {
                bestScore = score;
                best = c;
            }
        }

        return best?.Address.ToString();
    }

    public static string ResolvePreferredLanHost()
    {
        try
        {
            var candidates = EnumerateActiveIpv4Candidates();
            return SelectPreferredLanIpv4(candidates) ?? Environment.MachineName;
        }
        catch
        {
            return Environment.MachineName;
        }
    }

    public static IReadOnlyList<LanInterfaceCandidate> EnumerateActiveIpv4Candidates()
    {
        var list = new List<LanInterfaceCandidate>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }

            IPInterfaceProperties props;
            try
            {
                props = nic.GetIPProperties();
            }
            catch
            {
                continue;
            }

            var hasGateway = props.GatewayAddresses.Any(g =>
                g.Address.AddressFamily == AddressFamily.InterNetwork &&
                !IPAddress.Any.Equals(g.Address));

            foreach (var unicast in props.UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork ||
                    IPAddress.IsLoopback(unicast.Address))
                {
                    continue;
                }

                list.Add(new LanInterfaceCandidate(
                    nic.Name,
                    nic.Description,
                    nic.NetworkInterfaceType,
                    nic.OperationalStatus,
                    unicast.Address,
                    unicast.IPv4Mask,
                    hasGateway));
            }
        }

        return list;
    }

    public static IReadOnlyList<(IPAddress LocalAddress, IPAddress BroadcastAddress)> GetDiscoveryInterfaceTargets()
    {
        try
        {
            return SelectDiscoveryInterfaceTargets(EnumerateActiveIpv4Candidates());
        }
        catch
        {
            // Fallback handled by caller via IPAddress.Broadcast
            return [];
        }
    }

    internal static IReadOnlyList<(IPAddress LocalAddress, IPAddress BroadcastAddress)> SelectDiscoveryInterfaceTargets(
        IEnumerable<LanInterfaceCandidate> candidateSource)
    {
        var results = new List<(IPAddress LocalAddress, IPAddress BroadcastAddress)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var candidates = candidateSource as IReadOnlyList<LanInterfaceCandidate> ?? [.. candidateSource];
        // Prefer non-virtual interfaces; only include virtual adapters if no physical NIC exists
        var physical = candidates
            .Where(c => !IsApipa(c.Address) && !IsVirtualAdapter(c.Name, c.Description, c.InterfaceType))
            .ToList();
        var selected = physical.Count > 0
            ? physical
            : candidates.Where(c => !IsApipa(c.Address) && c.InterfaceType != NetworkInterfaceType.Tunnel).ToList();

        foreach (var c in selected)
        {
            if (c.IPv4Mask is null) continue;
            var ipBytes = c.Address.GetAddressBytes();
            var maskBytes = c.IPv4Mask.GetAddressBytes();
            if (ipBytes.Length != 4 || maskBytes.Length != 4) continue;

            var broadcastBytes = new byte[4];
            for (var i = 0; i < 4; i++)
            {
                broadcastBytes[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
            }

            var broadcastIp = new IPAddress(broadcastBytes);
            var key = $"{c.Address}->{broadcastIp}";
            if (seen.Add(key))
            {
                results.Add((c.Address, broadcastIp));
            }
        }

        return results;
    }

    /// <summary>
    /// Validates incoming PNG bytes: requires valid 8-byte PNG signature, and if an IHDR chunk
    /// is present, verifies decoded dimensions are within [1, MaxImageDimension].
    /// </summary>
    public static bool TryValidatePngPayload(
        ReadOnlySpan<byte> bytes,
        int? declaredWidth,
        int? declaredHeight,
        out int? validatedWidth,
        out int? validatedHeight)
    {
        validatedWidth = null;
        validatedHeight = null;

        if (bytes.Length < PngSignature.Length || !bytes[..PngSignature.Length].SequenceEqual(PngSignature))
        {
            return false;
        }

        // If full PNG IHDR chunk is present (bytes 12..24), parse and trust actual IHDR dimensions
        if (bytes.Length >= 24 &&
            bytes[12] == (byte)'I' && bytes[13] == (byte)'H' &&
            bytes[14] == (byte)'D' && bytes[15] == (byte)'R')
        {
            var w = BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(16, 4));
            var h = BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(20, 4));
            if (w <= 0 || h <= 0 || w > MaxImageDimension || h > MaxImageDimension)
            {
                return false;
            }

            validatedWidth = w;
            validatedHeight = h;
            return true;
        }

        // Minimal PNG header (e.g. unit test fixtures): validate declared dimensions if supplied
        if (declaredWidth.HasValue && (declaredWidth.Value <= 0 || declaredWidth.Value > MaxImageDimension))
        {
            return false;
        }

        if (declaredHeight.HasValue && (declaredHeight.Value <= 0 || declaredHeight.Value > MaxImageDimension))
        {
            return false;
        }

        validatedWidth = declaredWidth;
        validatedHeight = declaredHeight;
        return true;
    }
}
