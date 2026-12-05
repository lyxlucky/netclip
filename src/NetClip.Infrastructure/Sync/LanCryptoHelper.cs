using System.Security.Cryptography;
using System.Text;

namespace NetClip.Infrastructure.Sync;

/// <summary>
/// Authenticated AES-256-GCM framing for NetClip LAN P2P clipboard synchronization.
/// Wire blob layout: [12-byte random nonce][16-byte GCM auth tag][ciphertext].
/// </summary>
public static class LanCryptoHelper
{
    public const int NonceSize = 12;
    public const int TagSize = 16;

    public static byte[] DeriveKey(string sharedKey)
    {
        var material = Encoding.UTF8.GetBytes("NetClip-AES256GCM-v1:" + (sharedKey ?? string.Empty));
        return SHA256.HashData(material);
    }

    public static string ComputeFingerprint(string sharedKey)
    {
        if (string.IsNullOrWhiteSpace(sharedKey))
        {
            return "UNSET";
        }

        var digest = SHA256.HashData(DeriveKey(sharedKey));
        var hex = Convert.ToHexString(digest, 0, 8);
        return $"{hex[..4]}-{hex[4..8]}-{hex[8..12]}-{hex[12..16]}";
    }

    public static string GenerateRandomSharedKey()
    {
        Span<byte> bytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(bytes);
        var hex = Convert.ToHexString(bytes);
        return $"NC-{hex[..8]}-{hex[8..16]}-{hex[16..24]}-{hex[24..32]}";
    }

    public static byte[] Encrypt(ReadOnlySpan<byte> plaintext, string sharedKey)
    {
        var key = DeriveKey(sharedKey);
        var output = new byte[NonceSize + TagSize + plaintext.Length];
        var nonce = output.AsSpan(0, NonceSize);
        var tag = output.AsSpan(NonceSize, TagSize);
        var ciphertext = output.AsSpan(NonceSize + TagSize);

        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plaintext, ciphertext, tag);
        return output;
    }

    public static byte[] Decrypt(ReadOnlySpan<byte> packet, string sharedKey)
    {
        if (packet.Length < NonceSize + TagSize)
        {
            throw new CryptographicException("Encrypted LAN packet is truncated.");
        }

        var key = DeriveKey(sharedKey);
        var nonce = packet[..NonceSize];
        var tag = packet.Slice(NonceSize, TagSize);
        var ciphertext = packet[(NonceSize + TagSize)..];
        var plaintext = new byte[ciphertext.Length];

        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(nonce, ciphertext, tag, plaintext);
        return plaintext;
    }
}
