using System.Buffers.Binary;
using System.Text;

namespace NetClip.Core.Services;

/// <summary>
/// Encodes and decodes compact NetClip LAN pairing tokens ("NC2-...") containing
/// host, TCP port, device name, and AES-256-GCM shared key with an integrity tag.
/// </summary>
public sealed record ParsedLanPairingCode(
    string Host,
    int Port,
    string DeviceName,
    string SharedKey);

public static class LanPairingCodeHelper
{
    public const string Prefix = "NC2-";

    public static string Encode(string host, int port, string deviceName, string sharedKey)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            throw new ArgumentException("Host is required.", nameof(host));
        }

        if (string.IsNullOrWhiteSpace(sharedKey))
        {
            throw new ArgumentException("Shared key is required.", nameof(sharedKey));
        }

        var safeHost = host.Trim();
        var safePort = Math.Clamp(port, 1, 65535);
        var safeName = string.IsNullOrWhiteSpace(deviceName) ? safeHost : deviceName.Trim();
        var safeKey = sharedKey.Trim();

        var hostBytes = Encoding.UTF8.GetBytes(safeHost);
        var nameBytes = Encoding.UTF8.GetBytes(safeName);
        var keyBytes = Encoding.UTF8.GetBytes(safeKey);

        if (hostBytes.Length > 255)
        {
            throw new ArgumentException("Pairing field exceeds maximum length of 255 UTF-8 bytes.", nameof(host));
        }

        if (nameBytes.Length > 255)
        {
            throw new ArgumentException("Pairing field exceeds maximum length of 255 UTF-8 bytes.", nameof(deviceName));
        }

        if (keyBytes.Length > 255)
        {
            throw new ArgumentException("Pairing field exceeds maximum length of 255 UTF-8 bytes.", nameof(sharedKey));
        }

        // Format: [version=2][port:2][hostLen:1][host][nameLen:1][name][keyLen:1][key][checksum:4]
        var bodyLen = 1 + 2 + 1 + hostBytes.Length + 1 + nameBytes.Length + 1 + keyBytes.Length;
        var buffer = new byte[bodyLen + 4];
        var offset = 0;

        buffer[offset++] = 2;
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(offset, 2), (ushort)safePort);
        offset += 2;

        buffer[offset++] = (byte)hostBytes.Length;
        hostBytes.CopyTo(buffer, offset);
        offset += hostBytes.Length;

        buffer[offset++] = (byte)nameBytes.Length;
        nameBytes.CopyTo(buffer, offset);
        offset += nameBytes.Length;

        buffer[offset++] = (byte)keyBytes.Length;
        keyBytes.CopyTo(buffer, offset);
        offset += keyBytes.Length;

        var checksum = ComputeChecksum(buffer.AsSpan(0, bodyLen));
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset, 4), checksum);

        var base64Url = Convert.ToBase64String(buffer)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

        return Prefix + base64Url;
    }

    public static bool TryDecode(string? code, out ParsedLanPairingCode? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        var trimmed = code.Trim();
        if (!trimmed.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var rawToken = trimmed[Prefix.Length..];
        var token = rawToken.Replace('-', '+').Replace('_', '/');
        var pad = (4 - (token.Length % 4)) % 4;
        if (pad > 0)
        {
            token += new string('=', pad);
        }

        byte[] raw;
        try
        {
            raw = Convert.FromBase64String(token);
        }
        catch (FormatException)
        {
            return false;
        }

        // Enforce canonical RFC 4648 §3.5 Base64Url encoding so non-zero trailing padding bits cannot slip past tampering checks
        var canonical = Convert.ToBase64String(raw)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        if (!string.Equals(rawToken.TrimEnd('='), canonical, StringComparison.Ordinal))
        {
            return false;
        }

        if (raw.Length < 10)
        {
            return false;
        }

        var bodyLen = raw.Length - 4;
        var expectedChecksum = BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(bodyLen, 4));
        if (ComputeChecksum(raw.AsSpan(0, bodyLen)) != expectedChecksum)
        {
            return false;
        }

        var offset = 0;
        var version = raw[offset++];
        if (version != 2)
        {
            return false;
        }

        var port = BinaryPrimitives.ReadUInt16BigEndian(raw.AsSpan(offset, 2));
        offset += 2;
        if (port == 0)
        {
            return false;
        }

        if (!TryReadSegment(raw, bodyLen, ref offset, out var host) ||
            !TryReadSegment(raw, bodyLen, ref offset, out var deviceName) ||
            !TryReadSegment(raw, bodyLen, ref offset, out var sharedKey) ||
            offset != bodyLen)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(sharedKey))
        {
            return false;
        }

        parsed = new ParsedLanPairingCode(host, port, deviceName, sharedKey);
        return true;
    }

    private static bool TryReadSegment(byte[] raw, int bodyLen, ref int offset, out string value)
    {
        value = string.Empty;
        if (offset >= bodyLen)
        {
            return false;
        }

        var len = raw[offset++];
        if (offset + len > bodyLen)
        {
            return false;
        }

        value = Encoding.UTF8.GetString(raw, offset, len);
        offset += len;
        return true;
    }

    private static uint ComputeChecksum(ReadOnlySpan<byte> data)
    {
        // Lightweight FNV-1a 32-bit integrity check (zero external package dependency)
        uint hash = 2166136261;
        foreach (var b in data)
        {
            hash ^= b;
            hash *= 16777619;
        }

        return hash;
    }
}
