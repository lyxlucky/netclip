using System.Security.Cryptography;
using BenchmarkDotNet.Attributes;
using NetClip.Infrastructure.Sync;

namespace NetClip.Benchmarks;

[MemoryDiagnoser]
public class LanCryptoBenchmarks
{
    private byte[] _sessionKey = null!;
    private byte[] _smallPayload = null!;
    private byte[] _imagePayload = null!;
    private byte[] _aad = null!;
    private byte[] _encryptedSmall = null!;

    [GlobalSetup]
    public void Setup()
    {
        _sessionKey = RandomNumberGenerator.GetBytes(LanCryptoHelper.KeySize);
        _smallPayload = RandomNumberGenerator.GetBytes(1024);
        _imagePayload = RandomNumberGenerator.GetBytes(512 * 1024);
        _aad = "NC3B|C2S|v3"u8.ToArray();
        _encryptedSmall = LanCryptoHelper.EncryptWithKey(_smallPayload, _sessionKey, _aad);
    }

    [Benchmark]
    public byte[] Encrypt_1KB_AesGcm() => LanCryptoHelper.EncryptWithKey(_smallPayload, _sessionKey, _aad);

    [Benchmark]
    public byte[] Decrypt_1KB_AesGcm() => LanCryptoHelper.DecryptWithKey(_encryptedSmall, _sessionKey, _aad);

    [Benchmark]
    public byte[] Encrypt_512KB_Png_AesGcm() => LanCryptoHelper.EncryptWithKey(_imagePayload, _sessionKey, _aad);
}
