using CarpaNet.Spaces;
using CarpaNet.Spaces.Http;
using CarpaNet.Spaces.Internal;
using Xunit;

namespace CarpaNet.UnitTests.Spaces;

public class SpaceKemTests
{
    [Fact]
    public async Task MatchesReferenceVectors()
    {
        foreach (var c in SpaceFixtures.Load("kem.json").GetProperty("cases").EnumerateArray())
        {
            var author = SpaceFixtures.Key(c.GetProperty("author"));
            var ephemeral = SpaceFixtures.Key(c.GetProperty("ephemeral"));
            Assert.Equal(c.GetProperty("author").GetProperty("didKey").GetString(), author.DidKey);
            Assert.Equal(c.GetProperty("keyShare").GetString(), ephemeral.DidKey);

            var encapsulation = await SpaceKem.EncapsulateAsync(author.DidKey, ephemeral);
            Assert.Equal(ephemeral.DidKey, encapsulation.KeyShare);
            Assert.Equal(SpaceFixtures.Hex(c.GetProperty("sharedSecret")), encapsulation.SharedSecret);

            Assert.Equal(encapsulation.SharedSecret, await SpaceKem.DecapsulateAsync(author, encapsulation.KeyShare));
        }
    }

    [Fact]
    public async Task DerivesTheSecretTheAuthorDecapsulates()
    {
        var author = await SpaceKeyPair.GenerateAsync();
        var encapsulation = await SpaceKem.EncapsulateAsync(author.DidKey);
        Assert.Equal(encapsulation.SharedSecret, await SpaceKem.DecapsulateAsync(author, encapsulation.KeyShare));
    }

    [Fact]
    public async Task UsesAFreshKeySharePerEncapsulation()
    {
        var author = await SpaceKeyPair.GenerateAsync();
        var a = await SpaceKem.EncapsulateAsync(author.DidKey);
        var b = await SpaceKem.EncapsulateAsync(author.DidKey);
        Assert.NotEqual(a.KeyShare, b.KeyShare);
        Assert.NotEqual(a.SharedSecret, b.SharedSecret);
    }

    [Fact]
    public async Task DerivesAnotherSecretUnderAnotherAuthorKey()
    {
        var author = await SpaceKeyPair.GenerateAsync();
        var other = await SpaceKeyPair.GenerateAsync();
        var encapsulation = await SpaceKem.EncapsulateAsync(author.DidKey);
        Assert.NotEqual(encapsulation.SharedSecret, await SpaceKem.DecapsulateAsync(other, encapsulation.KeyShare));
    }

    [Theory]
    [InlineData("did:key:zQ3shokFTS3brHcDQrn82RUDfCZESWL1ZdCEJwekUDPQiYBme")]
    [InlineData("did:key:nope")]
    [InlineData("did:plc:abc")]
    public async Task RejectsKeysThatAreNotP256(string key)
    {
        await Assert.ThrowsAsync<SpaceKemException>(() => SpaceKem.EncapsulateAsync(key));
    }

    // Export-only DHKEM(P-256, HKDF-SHA256) keys from the HPKE test vectors, with info "atproto-mac"
    [Fact]
    public async Task MatchesHpkeSecretExport()
    {
        var enc = SpaceFixtures.Hex("04d804370b7e24b94749eb1dc8df6d4d4a5d75f9effad01739ebcad5c54a40d57aaa8b4190fc124dbde2e4f1e1d1b012a3bc4038157dc29b55533a932306d8d38d");
        var skRm = SpaceFixtures.Hex("62c3868357a464f8461d03aa0182c7cebcde841036aea7230ddc7339f1088346");
        var expected = SpaceFixtures.Hex("2060e0558d1b34c10086bc137f849bb79ba59fcdc30544418e35c9cd301f0d0d");

        using var ecdsa = System.Security.Cryptography.ECDsa.Create(new System.Security.Cryptography.ECParameters
        {
            Curve = System.Security.Cryptography.ECCurve.NamedCurves.nistP256,
            D = skRm,
        });
        var p = ecdsa.ExportParameters(true);
        var author = SpaceKeyPair.Import(skRm, p.Q.X!, p.Q.Y!);

        Assert.Equal(expected, await SpaceKem.DecapsulateAsync(author, P256DidKey.Format(enc)));
    }

    [Fact]
    public void DidKey_CompressesAndDecompresses()
    {
        foreach (var c in SpaceFixtures.Load("kem.json").GetProperty("cases").EnumerateArray())
        {
            var info = c.GetProperty("author");
            var expected = new byte[65];
            expected[0] = 4;
            SpaceFixtures.Hex(info.GetProperty("x")).CopyTo(expected, 1);
            SpaceFixtures.Hex(info.GetProperty("y")).CopyTo(expected, 33);

            Assert.True(P256DidKey.TryParse(info.GetProperty("didKey").GetString(), out var point));
            Assert.Equal(expected, point);
            Assert.Equal(info.GetProperty("didKey").GetString(), P256DidKey.Format(point));
        }
    }
}
