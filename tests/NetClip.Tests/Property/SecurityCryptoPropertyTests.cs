using System.Security.Cryptography;
using AwesomeAssertions;
using CsCheck;
using NetClip.Infrastructure.Sync;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Property;

[Trait(TestCategories.Key, TestCategories.Property)]
[Trait(TestCategories.Key, TestCategories.Security)]
public sealed class SecurityCryptoPropertyTests
{
    [Fact]
    public void EncryptWithKey_And_DecryptWithKey_AlwaysRoundTrip_AndDetectAnyBitFlip()
    {
        var keyGen = Gen.Byte.Array[LanCryptoHelper.KeySize];
        var plainGen = Gen.Byte.Array[0, 4096];
        var aadGen = Gen.Byte.Array[0, 128];

        Gen.Select(keyGen, plainGen, aadGen).Sample((key, plaintext, aad) =>
        {
            var packet = LanCryptoHelper.EncryptWithKey(plaintext, key, aad);
            packet.Length.Should().Be(plaintext.Length + LanCryptoHelper.MinPacketOverhead);

            var decrypted = LanCryptoHelper.DecryptWithKey(packet, key, aad);
            decrypted.Should().Equal(plaintext);

            // Flip a bit in salt, nonce, tag, or ciphertext -> authentication MUST fail
            var flipIndex = (plaintext.Length + aad.Length) % packet.Length;
            var tampered = (byte[])packet.Clone();
            tampered[flipIndex] ^= 0x01;

            var act = () => LanCryptoHelper.DecryptWithKey(tampered, key, aad);
            act.Should().Throw<CryptographicException>();

            // Wrong AAD MUST fail authentication
            var wrongAad = new byte[aad.Length + 1];
            Buffer.BlockCopy(aad, 0, wrongAad, 0, aad.Length);
            wrongAad[^1] = 0x5A;
            var aadAct = () => LanCryptoHelper.DecryptWithKey(packet, key, wrongAad);
            aadAct.Should().Throw<CryptographicException>();
        }, iter: 120);
    }

    [Fact]
    public void DeriveKey_AlwaysRejectsKeysShorterThanMinimumLength()
    {
        Gen.String[0, LanCryptoHelper.MinSharedKeyLength - 1].Sample(weakKey =>
        {
            var act = () => LanCryptoHelper.DeriveKey(weakKey);
            act.Should().Throw<ArgumentException>();
        }, iter: 100);
    }

    [Fact]
    public void GenerateRandomSharedKey_AlwaysMeetsStrengthRequirements_AndProducesUniqueKeys()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < 32; i++)
        {
            var key = LanCryptoHelper.GenerateRandomSharedKey();
            key.Should().StartWith("NC-");
            key.Length.Should().BeGreaterThanOrEqualTo(40);
            seen.Add(key).Should().BeTrue();
        }
    }
}
