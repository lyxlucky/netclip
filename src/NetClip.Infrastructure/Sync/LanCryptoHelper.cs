using System.Security.Cryptography;
using System.Text;

namespace NetClip.Infrastructure.Sync;

/// <summary>
/// Authenticated AES-256-GCM framing for NetClip LAN P2P clipboard synchronization.
/// Wire blob layout: [12-byte random nonce][16-byte GCM auth tag][ciphertext].
/// Keys are derived via PBKDF2-HMAC-SHA256 (100,000 iterations) with domain-separated salt,
/// empty/weak keys are rejected, and key buffers are zeroed immediately after use.
/// </summary>
public static class LanCryptoHelper
{
    public const int NonceSize = 12;
    public const int TagSize = 16;
    public const int KeySize = 32;
    public const int MinSharedKeyLength = 8;

    private const int Pbkdf2Iterations = 100_000;
    private static readonly byte[] DomainSalt = Encoding.UTF8.GetBytes("NetClip-AES256GCM-PBKDF2-Salt-v2");

    public static byte[] DeriveKey(string sharedKey)
    {
        if (string.IsNullOrWhiteSpace(sharedKey) || sharedKey.Trim().Length < MinSharedKeyLength)
        {
            throw new ArgumentException(
                $"LAN sync shared key must be at least {MinSharedKeyLength} non-whitespace characters.",
                nameof(sharedKey));
        }

        var passwordBytes = Encoding.UTF8.GetBytes(sharedKey.Trim());
        try
        {
            return Rfc2898DeriveBytes.Pbkdf2(
                passwordBytes,
                DomainSalt,
                Pbkdf2Iterations,
                HashAlgorithmName.SHA256,
                KeySize);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
        }
    }

    public static string ComputeFingerprint(string sharedKey)
    {
        if (string.IsNullOrWhiteSpace(sharedKey) || sharedKey.Trim().Length < MinSharedKeyLength)
        {
            return "UNSET";
        }

        var key = DeriveKey(sharedKey);
        try
        {
            var digest = SHA256.HashData(key);
            var hex = Convert.ToHexString(digest, 0, 8);
            return $"{hex[..4]}-{hex[4..8]}-{hex[8..12]}-{hex[12..16]}";
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static string GenerateRandomSharedKey()
    {
        Span<byte> bytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(bytes);
        var hex = Convert.ToHexString(bytes);
        return $"NC-{hex[..8]}-{hex[8..16]}-{hex[16..24]}-{hex[24..32]}";
    }

    public static byte[] Encrypt(
        ReadOnlySpan<byte> plaintext,
        string sharedKey,
        ReadOnlySpan<byte> associatedData = default)
    {
        var key = DeriveKey(sharedKey);
        try
        {
            var output = new byte[NonceSize + TagSize + plaintext.Length];
            var nonce = output.AsSpan(0, NonceSize);
            var tag = output.AsSpan(NonceSize, TagSize);
            var ciphertext = output.AsSpan(NonceSize + TagSize);

            RandomNumberGenerator.Fill(nonce);
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, associatedData);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static byte[] Decrypt(
        ReadOnlySpan<byte> packet,
        string sharedKey,
        ReadOnlySpan<byte> associatedData = default)
    {
        if (packet.Length < NonceSize + TagSize)
        {
            throw new CryptographicException("Encrypted LAN packet is truncated.");
        }

        var key = DeriveKey(sharedKey);
        try
        {
            var nonce = packet[..NonceSize];
            var tag = packet.Slice(NonceSize, TagSize);
            var ciphertext = packet[(NonceSize + TagSize)..];
            var plaintext = new byte[ciphertext.Length];

            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, associatedData);
            return plaintext;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }
}
