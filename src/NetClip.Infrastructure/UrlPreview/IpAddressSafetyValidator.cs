using System.Net;
using System.Net.Sockets;

namespace NetClip.Infrastructure.UrlPreview;

/// <summary>
/// L4 SSRF / DNS Rebinding IP safety validator.
/// Rejects all non-publicly-routable IPv4 and IPv6 ranges (loopback, RFC 1918, link-local / cloud metadata,
/// CGNAT, documentation/benchmark, multicast, broadcast, ULA, IPv4-mapped IPv6, NAT64 embedded IPv4).
/// </summary>
public static class IpAddressSafetyValidator
{
    public static bool IsPublicRoutable(IPAddress address)
        => ValidatePublicRoutable(address, out _);

    public static bool ValidatePublicRoutable(IPAddress address, out string blockedReason)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return ValidateIPv4(address.GetAddressBytes(), out blockedReason);
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv4MappedToIPv6)
            {
                return ValidateIPv4(address.MapToIPv4().GetAddressBytes(), out blockedReason);
            }

            var b = address.GetAddressBytes();
            return ValidateIPv6(address, b, out blockedReason);
        }

        blockedReason = "unsupported_address_family";
        return false;
    }

    private static bool ValidateIPv4(byte[] b, out string blockedReason)
    {
        if (b.Length != 4)
        {
            blockedReason = "invalid_ipv4";
            return false;
        }

        var b0 = b[0];
        var b1 = b[1];
        var b2 = b[2];

        // 0.0.0.0/8 ("This host on this network")
        if (b0 == 0)
        {
            blockedReason = "reserved_ipv4";
            return false;
        }

        // 10.0.0.0/8 (RFC 1918)
        if (b0 == 10)
        {
            blockedReason = "private_ipv4";
            return false;
        }

        // 100.64.0.0/10 (RFC 6598 CGNAT)
        if (b0 == 100 && (b1 & 0xC0) == 64)
        {
            blockedReason = "cgnat";
            return false;
        }

        // 127.0.0.0/8 (Loopback)
        if (b0 == 127)
        {
            blockedReason = "loopback";
            return false;
        }

        // 169.254.0.0/16 (Link-Local & Cloud IMDS 169.254.169.254)
        if (b0 == 169 && b1 == 254)
        {
            blockedReason = "link_local";
            return false;
        }

        // 172.16.0.0/12 (RFC 1918)
        if (b0 == 172 && (b1 & 0xF0) == 16)
        {
            blockedReason = "private_ipv4";
            return false;
        }

        // 192.0.0.0/24 (IETF Protocol Assignments)
        if (b0 == 192 && b1 == 0 && b2 == 0)
        {
            blockedReason = "reserved_ipv4";
            return false;
        }

        // 192.0.2.0/24 (TEST-NET-1)
        if (b0 == 192 && b1 == 0 && b2 == 2)
        {
            blockedReason = "reserved_ipv4";
            return false;
        }

        // 192.88.99.0/24 (Deprecated 6to4 Relay Anycast, RFC 7526)
        if (b0 == 192 && b1 == 88 && b2 == 99)
        {
            blockedReason = "reserved_ipv4";
            return false;
        }

        // 192.168.0.0/16 (RFC 1918)
        if (b0 == 192 && b1 == 168)
        {
            blockedReason = "private_ipv4";
            return false;
        }

        // 198.18.0.0/15 (Benchmarking)
        if (b0 == 198 && (b1 & 0xFE) == 18)
        {
            blockedReason = "reserved_ipv4";
            return false;
        }

        // 198.51.100.0/24 (TEST-NET-2)
        if (b0 == 198 && b1 == 51 && b2 == 100)
        {
            blockedReason = "reserved_ipv4";
            return false;
        }

        // 203.0.113.0/24 (TEST-NET-3)
        if (b0 == 203 && b1 == 0 && b2 == 113)
        {
            blockedReason = "reserved_ipv4";
            return false;
        }

        // 224.0.0.0/4 (Multicast)
        if ((b0 & 0xF0) == 224)
        {
            blockedReason = "multicast";
            return false;
        }

        // 240.0.0.0/4 (Reserved & Broadcast 255.255.255.255)
        if ((b0 & 0xF0) == 240)
        {
            blockedReason = "reserved_ipv4";
            return false;
        }

        blockedReason = string.Empty;
        return true;
    }

    private static bool ValidateIPv6(IPAddress address, byte[] b, out string blockedReason)
    {
        if (b.Length != 16)
        {
            blockedReason = "invalid_ipv6";
            return false;
        }

        // ::1/128 (Loopback)
        if (IPAddress.IsLoopback(address))
        {
            blockedReason = "loopback";
            return false;
        }

        // ::/128 (Unspecified)
        if (address.Equals(IPAddress.IPv6None))
        {
            blockedReason = "reserved_ipv6";
            return false;
        }

        // NAT64 well-known prefix 64:ff9b::/96 -> unwrap embedded IPv4
        if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B &&
            b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0 &&
            b[8] == 0 && b[9] == 0 && b[10] == 0 && b[11] == 0)
        {
            return ValidateIPv4([b[12], b[13], b[14], b[15]], out blockedReason);
        }

        // NAT64 local-use prefix 64:ff9b:1::/48 -> block
        if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B && b[4] == 0x00 && b[5] == 0x01)
        {
            blockedReason = "private_ipv6";
            return false;
        }

        // Deprecated IPv4-compatible IPv6 ::a.b.c.d (first 12 bytes zero) -> unwrap embedded IPv4
        var first12Zero = true;
        for (var i = 0; i < 12; i++)
        {
            if (b[i] != 0)
            {
                first12Zero = false;
                break;
            }
        }

        if (first12Zero)
        {
            return ValidateIPv4([b[12], b[13], b[14], b[15]], out blockedReason);
        }

        // IPv4-translated IPv6 ::ffff:0:a.b.c.d/96 (RFC 2765) -> unwrap embedded IPv4
        if (b[0] == 0 && b[1] == 0 && b[2] == 0 && b[3] == 0 &&
            b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0 &&
            b[8] == 0xFF && b[9] == 0xFF && b[10] == 0 && b[11] == 0)
        {
            return ValidateIPv4([b[12], b[13], b[14], b[15]], out blockedReason);
        }

        // 6to4 tunneling 2002::/16 (RFC 3056) embeds an IPv4 address in bytes 2..5 -> unwrap and validate
        if (b[0] == 0x20 && b[1] == 0x02)
        {
            return ValidateIPv4([b[2], b[3], b[4], b[5]], out blockedReason);
        }

        // Teredo tunneling 2001:0000::/32 (RFC 4380) -> block
        if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00)
        {
            blockedReason = "reserved_ipv6";
            return false;
        }

        // 100::/64 (Discard-Only)
        if (b[0] == 0x01 && b[1] == 0x00 &&
            b[2] == 0 && b[3] == 0 && b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0)
        {
            blockedReason = "reserved_ipv6";
            return false;
        }

        // 2001:db8::/32 (Documentation)
        if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8)
        {
            blockedReason = "reserved_ipv6";
            return false;
        }

        // fc00::/7 (Unique Local Address)
        if ((b[0] & 0xFE) == 0xFC)
        {
            blockedReason = "private_ipv6";
            return false;
        }

        // fe80::/10 (Link-Local)
        if (b[0] == 0xFE && (b[1] & 0xC0) == 0x80)
        {
            blockedReason = "link_local";
            return false;
        }

        // fec0::/10 (Deprecated Site-Local)
        if (b[0] == 0xFE && (b[1] & 0xC0) == 0xC0)
        {
            blockedReason = "private_ipv6";
            return false;
        }

        // ff00::/8 (Multicast)
        if (b[0] == 0xFF)
        {
            blockedReason = "multicast";
            return false;
        }

        blockedReason = string.Empty;
        return true;
    }
}
