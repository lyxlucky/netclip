using System.Security.Cryptography;
using System.Text;

namespace NetClip.Infrastructure.Sync;

/// <summary>
/// Authenticated AES-256-GCM framing and ECDHE-PSK session key agreement for NetClip LAN P2P sync (v3).
/// - Master key derivation: PBKDF2-HMAC-SHA256 (600,000 iterations) with bounded in-memory key cache
///   (eliminates per-packet PBKDF2 CPU DoS while preserving strong offline brute-force resistance).
/// - Per-message encryption: fresh 16-byte random salt + HKDF-SHA256 unique message key + 96-bit random nonce
///   with salt bound into GCM AAD. Wire blob layout: [16B salt][12B nonce][16B GCM auth tag][ciphertext].
/// - Forward secrecy: ephemeral NIST P-256 ECDHE + PSK hybrid session key derivation yielding distinct
///   client-to-server (C2S) and server-to-client (S2C) keys.
/// - Domain-separated HMAC-SHA256 KeyId (8B) and display fingerprint (64-bit).
/// </summary>
public static class LanCryptoHelper
{
    public const int SaltSize = 16;
    public const int NonceSize = 12;
    public const int TagSize = 16;
    public const int KeySize = 32;
    public const int KeyIdSize = 8;
    public const int ChallengeSize = 16;
    public const int EphemeralPublicKeySize = 64;
    public const int MinPacketOverhead = SaltSize + NonceSize + TagSize; // 44 bytes
    public const int MinSharedKeyLength = 12;
    public const int Pbkdf2Iterations = 600_000;

    private const int MaxMasterKeyCacheEntries = 64;

    private static readonly byte[] MasterKeyDomainSalt =
        Encoding.UTF8.GetBytes("NetClip-AES256GCM-MasterKey-PBKDF2-v3");
    private static readonly byte[] MsgKeyInfo =
        Encoding.UTF8.GetBytes("NetClip-AES256GCM-MsgKey-v3");
    private static readonly byte[] KeyIdDomainLabel =
        Encoding.UTF8.GetBytes("NetClip-KeyId-v3");
    private static readonly byte[] FingerprintDomainLabel =
        Encoding.UTF8.GetBytes("NetClip-KeyFingerprint-v3");
    private static readonly byte[] C2SKeyInfoPrefix =
        Encoding.UTF8.GetBytes("NetClip-v3-C2S-Key|");
    private static readonly byte[] S2CKeyInfoPrefix =
        Encoding.UTF8.GetBytes("NetClip-v3-S2C-Key|");

    // Cache keyed by SHA-256 of normalized sharedKey so plaintext secrets are not retained as dictionary keys.
    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, byte[]> MasterKeyCache = new(StringComparer.Ordinal);
    private static readonly Queue<string> CacheOrder = new();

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
            var cacheLookupHash = Convert.ToHexString(SHA256.HashData(passwordBytes));
            lock (CacheLock)
            {
                if (MasterKeyCache.TryGetValue(cacheLookupHash, out var cached))
                {
                    var copy = new byte[KeySize];
                    Buffer.BlockCopy(cached, 0, copy, 0, KeySize);
                    return copy;
                }
            }

            var derived = Rfc2898DeriveBytes.Pbkdf2(
                passwordBytes,
                MasterKeyDomainSalt,
                Pbkdf2Iterations,
                HashAlgorithmName.SHA256,
                KeySize);

            lock (CacheLock)
            {
                if (!MasterKeyCache.ContainsKey(cacheLookupHash))
                {
                    if (MasterKeyCache.Count >= MaxMasterKeyCacheEntries && CacheOrder.Count > 0)
                    {
                        var oldestKey = CacheOrder.Dequeue();
                        if (MasterKeyCache.Remove(oldestKey, out var evicted))
                        {
                            CryptographicOperations.ZeroMemory(evicted);
                        }
                    }

                    var cachedCopy = new byte[KeySize];
                    Buffer.BlockCopy(derived, 0, cachedCopy, 0, KeySize);
                    MasterKeyCache[cacheLookupHash] = cachedCopy;
                    CacheOrder.Enqueue(cacheLookupHash);
                }
            }

            return derived;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
        }
    }

    public static void ClearDerivedKeyCache()
    {
        lock (CacheLock)
        {
            foreach (var entry in MasterKeyCache.Values)
            {
                CryptographicOperations.ZeroMemory(entry);
            }

            MasterKeyCache.Clear();
            CacheOrder.Clear();
        }
    }

    public static byte[] ComputeKeyId(string sharedKey)
    {
        var masterKey = DeriveKey(sharedKey);
        try
        {
            return ComputeKeyId(masterKey);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(masterKey);
        }
    }

    public static byte[] ComputeKeyId(ReadOnlySpan<byte> masterKey)
    {
        if (masterKey.Length != KeySize)
        {
            throw new ArgumentException($"Master key must be {KeySize} bytes.", nameof(masterKey));
        }

        Span<byte> mac = stackalloc byte[32];
        try
        {
            HMACSHA256.HashData(masterKey, KeyIdDomainLabel, mac);
            return mac[..KeyIdSize].ToArray();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(mac);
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
            Span<byte> mac = stackalloc byte[32];
            try
            {
                HMACSHA256.HashData(key, FingerprintDomainLabel, mac);
                var hex = Convert.ToHexString(mac[..8]);
                return $"{hex[..4]}-{hex[4..8]}-{hex[8..12]}-{hex[12..16]}";
            }
            finally
            {
                CryptographicOperations.ZeroMemory(mac);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// Generates a cryptographically strong 256-bit (32-byte) random shared key encoded as Base64Url.
    /// </summary>
    public static string GenerateRandomSharedKey()
    {
        Span<byte> bytes = stackalloc byte[32];
        try
        {
            RandomNumberGenerator.Fill(bytes);
            var token = Convert.ToBase64String(bytes)
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
            return $"NC-{token}";
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public static byte[] Encrypt(
        ReadOnlySpan<byte> plaintext,
        string sharedKey,
        ReadOnlySpan<byte> associatedData = default)
    {
        var masterKey = DeriveKey(sharedKey);
        try
        {
            return EncryptWithKey(plaintext, masterKey, associatedData);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(masterKey);
        }
    }

    public static byte[] Decrypt(
        ReadOnlySpan<byte> packet,
        string sharedKey,
        ReadOnlySpan<byte> associatedData = default)
    {
        var masterKey = DeriveKey(sharedKey);
        try
        {
            return DecryptWithKey(packet, masterKey, associatedData);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(masterKey);
        }
    }

    /// <summary>
    /// Encrypts using a 32-byte key (master key or ephemeral session key) with a fresh 16-byte random salt
    /// + HKDF-SHA256 per-message key derivation + AES-256-GCM (96-bit random nonce).
    /// Wire layout: [16B random salt][12B random nonce][16B GCM auth tag][ciphertext].
    /// </summary>
    public static byte[] EncryptWithKey(
        ReadOnlySpan<byte> plaintext,
        ReadOnlySpan<byte> key32,
        ReadOnlySpan<byte> associatedData = default)
    {
        if (key32.Length != KeySize)
        {
            throw new ArgumentException($"Encryption key must be {KeySize} bytes.", nameof(key32));
        }

        var output = new byte[MinPacketOverhead + plaintext.Length];
        var salt = output.AsSpan(0, SaltSize);
        var nonce = output.AsSpan(SaltSize, NonceSize);
        var tag = output.AsSpan(SaltSize + NonceSize, TagSize);
        var ciphertext = output.AsSpan(MinPacketOverhead);

        RandomNumberGenerator.Fill(salt);
        RandomNumberGenerator.Fill(nonce);

        Span<byte> messageKey = stackalloc byte[KeySize];
        var effectiveAad = BuildEffectiveAad(salt, associatedData);
        try
        {
            HKDF.DeriveKey(HashAlgorithmName.SHA256, key32, messageKey, salt, MsgKeyInfo);
            using var aes = new AesGcm(messageKey, TagSize);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, effectiveAad);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(messageKey);
        }
    }

    public static byte[] DecryptWithKey(
        ReadOnlySpan<byte> packet,
        ReadOnlySpan<byte> key32,
        ReadOnlySpan<byte> associatedData = default)
    {
        if (key32.Length != KeySize)
        {
            throw new ArgumentException($"Decryption key must be {KeySize} bytes.", nameof(key32));
        }

        if (packet.Length < MinPacketOverhead)
        {
            throw new CryptographicException("Encrypted LAN packet is truncated.");
        }

        var salt = packet[..SaltSize];
        var nonce = packet.Slice(SaltSize, NonceSize);
        var tag = packet.Slice(SaltSize + NonceSize, TagSize);
        var ciphertext = packet[MinPacketOverhead..];
        var plaintext = new byte[ciphertext.Length];

        Span<byte> messageKey = stackalloc byte[KeySize];
        var effectiveAad = BuildEffectiveAad(salt, associatedData);
        try
        {
            HKDF.DeriveKey(HashAlgorithmName.SHA256, key32, messageKey, salt, MsgKeyInfo);
            using var aes = new AesGcm(messageKey, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, effectiveAad);
            return plaintext;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(messageKey);
        }
    }

    public static (ECDiffieHellman KeyPair, byte[] PublicKey64) CreateEphemeralKeyPair()
    {
        var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        try
        {
            var parameters = ecdh.ExportParameters(includePrivateParameters: false);
            var pub = new byte[EphemeralPublicKeySize];
            CopyCoordinateRightAligned(parameters.Q.X!, pub.AsSpan(0, 32));
            CopyCoordinateRightAligned(parameters.Q.Y!, pub.AsSpan(32, 32));
            return (ecdh, pub);
        }
        catch
        {
            ecdh.Dispose();
            throw;
        }
    }

    public static byte[] DeriveEcdheSharedSecret(ECDiffieHellman localKeyPair, ReadOnlySpan<byte> remotePublicKey64)
    {
        if (remotePublicKey64.Length != EphemeralPublicKeySize)
        {
            throw new CryptographicException("Invalid ephemeral public key length.");
        }

        var remoteParams = new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint
            {
                X = remotePublicKey64[..32].ToArray(),
                Y = remotePublicKey64[32..64].ToArray()
            }
        };

        using var remoteKey = ECDiffieHellman.Create(remoteParams);
        return localKeyPair.DeriveRawSecretAgreement(remoteKey.PublicKey);
    }

    /// <summary>
    /// Derives forward-secret directional session keys (Client->Server and Server->Client)
    /// combining the ephemeral ECDHE shared secret, the static master PSK, both random challenges, and the KeyId.
    /// </summary>
    public static (byte[] ClientToServerKey, byte[] ServerToClientKey) DeriveSessionKeys(
        ReadOnlySpan<byte> masterKey32,
        ReadOnlySpan<byte> ecdheSharedSecret,
        ReadOnlySpan<byte> clientChallenge16,
        ReadOnlySpan<byte> serverChallenge16,
        ReadOnlySpan<byte> keyId8)
    {
        if (masterKey32.Length != KeySize)
            throw new ArgumentException("Invalid master key length.", nameof(masterKey32));
        if (ecdheSharedSecret.Length == 0)
            throw new ArgumentException("Invalid ECDHE secret.", nameof(ecdheSharedSecret));
        if (clientChallenge16.Length != ChallengeSize)
            throw new ArgumentException("Invalid handshake challenge length.", nameof(clientChallenge16));
        if (serverChallenge16.Length != ChallengeSize)
            throw new ArgumentException("Invalid handshake challenge length.", nameof(serverChallenge16));
        if (keyId8.Length != KeyIdSize)
            throw new ArgumentException("Invalid KeyId length.", nameof(keyId8));

        var ikm = new byte[ecdheSharedSecret.Length + masterKey32.Length];
        Span<byte> salt = stackalloc byte[ChallengeSize * 2];
        Span<byte> c2sInfo = stackalloc byte[C2SKeyInfoPrefix.Length + KeyIdSize];
        Span<byte> s2cInfo = stackalloc byte[S2CKeyInfoPrefix.Length + KeyIdSize];
        try
        {
            ecdheSharedSecret.CopyTo(ikm.AsSpan(0, ecdheSharedSecret.Length));
            masterKey32.CopyTo(ikm.AsSpan(ecdheSharedSecret.Length, masterKey32.Length));

            clientChallenge16.CopyTo(salt[..ChallengeSize]);
            serverChallenge16.CopyTo(salt[ChallengeSize..]);

            C2SKeyInfoPrefix.CopyTo(c2sInfo);
            keyId8.CopyTo(c2sInfo[C2SKeyInfoPrefix.Length..]);

            S2CKeyInfoPrefix.CopyTo(s2cInfo);
            keyId8.CopyTo(s2cInfo[S2CKeyInfoPrefix.Length..]);

            var c2sKey = new byte[KeySize];
            var s2cKey = new byte[KeySize];
            HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, c2sKey, salt, c2sInfo);
            HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, s2cKey, salt, s2cInfo);
            return (c2sKey, s2cKey);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(ikm);
        }
    }

    private static byte[] BuildEffectiveAad(ReadOnlySpan<byte> salt, ReadOnlySpan<byte> associatedData)
    {
        var combined = new byte[salt.Length + associatedData.Length];
        salt.CopyTo(combined.AsSpan(0, salt.Length));
        if (!associatedData.IsEmpty)
        {
            associatedData.CopyTo(combined.AsSpan(salt.Length, associatedData.Length));
        }

        return combined;
    }

    private static void CopyCoordinateRightAligned(byte[] coord, Span<byte> destination)
    {
        if (coord.Length > destination.Length)
        {
            throw new CryptographicException("Unexpected P-256 coordinate length.");
        }

        destination.Clear();
        coord.CopyTo(destination[(destination.Length - coord.Length)..]);
    }
}
