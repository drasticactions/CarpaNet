using System.Security.Cryptography;
using CarpaNet.Spaces;
using CarpaNet.Spaces.Http;
using CarpaNet.Spaces.Internal;
using Xunit;

namespace CarpaNet.UnitTests.Spaces;

public class SpaceSignatureTests
{
    // Host-side verification, as verifyCredentialSig does
    internal static void Verify(Func<string, string?> getHeader, string keyId)
    {
        var authorization = getHeader("authorization") ?? throw new SpaceSignatureException("missing authorization");
        var audience = getHeader(SpaceSignature.AudienceHeader) ?? throw new SpaceSignatureException("missing audience");
        var (signatureParams, signature) = Rfc9421.FindSignature(
            getHeader("signature-input"),
            getHeader("signature"),
            new Rfc9421.Requirements(SpaceSignature.Tag, SpaceSignature.Components, SpaceSignature.Alg, keyId),
            m => new SpaceSignatureException(m));

        var key = P256DidKey.Parse(keyId);
        var signatureBase = Rfc9421.SignatureBase(SpaceSignature.Components, new[] { authorization, audience }, signatureParams);
        using var ecdsa = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = key.AsSpan(1, 32).ToArray(), Y = key.AsSpan(33, 32).ToArray() },
        });
        if (signature.Length != 64 || !ecdsa.VerifyData(signatureBase, signature, HashAlgorithmName.SHA256))
        {
            throw new SpaceSignatureException("invalid HTTP message signature");
        }
    }

    [Fact]
    public async Task VerifiesTheReferenceSignature_AndFormatsTheSameInput()
    {
        var f = SpaceFixtures.Load("http-signature.json");
        var headers = f.GetProperty("headers");
        var keyId = f.GetProperty("key").GetProperty("didKey").GetString()!;
        Verify(SpaceFixtures.Headers(headers), keyId);

        var key = SpaceFixtures.Key(f.GetProperty("key"));
        var ours = await SpaceSignature.CreateHeadersAsync(f.GetProperty("authorization").GetString()!, f.GetProperty("audience").GetString()!, key);
        Assert.Equal(headers.GetProperty("signature-input").GetString(), ours["Signature-Input"]);
        Assert.Equal(headers.GetProperty("authorization").GetString(), ours["Authorization"]);
        Assert.Equal(headers.GetProperty("atproto-space-audience").GetString(), ours["atproto-space-audience"]);
        Verify(SpaceFixtures.Headers(ours), keyId);
    }

    [Fact]
    public async Task SignsWithACompactSignature()
    {
        var key = await SpaceKeyPair.GenerateAsync();
        var headers = await SpaceSignature.CreateHeadersAsync("Atproto-Space-Credential x.y.z", "did:plc:alice", key);
        Assert.Equal("sig=(\"authorization\" \"atproto-space-audience\");tag=\"atproto-space-credential\"", headers["Signature-Input"]);
        var sig = headers["Signature"];
        Assert.StartsWith("sig=:", sig);
        Assert.Equal(64, Convert.FromBase64String(sig.Substring(5, sig.Length - 6)).Length);
    }

    [Fact]
    public async Task RejectsAnotherKey()
    {
        var key = await SpaceKeyPair.GenerateAsync();
        var other = await SpaceKeyPair.GenerateAsync();
        var headers = await SpaceSignature.CreateHeadersAsync("Atproto-Space-Credential x.y.z", "did:plc:alice", key);
        Assert.Throws<SpaceSignatureException>(() => Verify(SpaceFixtures.Headers(headers), other.DidKey));
    }

    [Fact]
    public async Task RejectsChangedValues()
    {
        var key = await SpaceKeyPair.GenerateAsync();
        var headers = await SpaceSignature.CreateHeadersAsync("Atproto-Space-Credential x.y.z", "did:plc:alice", key);
        headers["atproto-space-audience"] = "did:plc:bob";
        Assert.Throws<SpaceSignatureException>(() => Verify(SpaceFixtures.Headers(headers), key.DidKey));
    }

    [Fact]
    public async Task IgnoresWhitespaceAroundValues()
    {
        var key = await SpaceKeyPair.GenerateAsync();
        var headers = await SpaceSignature.CreateHeadersAsync("Atproto-Space-Credential x.y.z", "did:plc:alice", key);
        headers["atproto-space-audience"] = "  did:plc:alice ";
        Verify(SpaceFixtures.Headers(headers), key.DidKey);
    }

    [Fact]
    public void FindsSignatureByTagUnderAnyLabel()
    {
        var input = "a=(\"x\");tag=\"other\", b=(\"authorization\" \"atproto-space-audience\");tag=\"atproto-space-credential\";created=1";
        var signature = "a=:AAAA:, b=:AQID:";
        var (signatureParams, sig) = Rfc9421.FindSignature(
            input,
            signature,
            new Rfc9421.Requirements(SpaceSignature.Tag, SpaceSignature.Components, SpaceSignature.Alg, "did:key:x"),
            m => new SpaceSignatureException(m));
        Assert.Equal("(\"authorization\" \"atproto-space-audience\");tag=\"atproto-space-credential\";created=1", signatureParams);
        Assert.Equal(new byte[] { 1, 2, 3 }, sig);
    }

    [Theory]
    [InlineData("a=(\"authorization\" \"atproto-space-audience\");tag=\"atproto-space-credential\", b=(\"authorization\" \"atproto-space-audience\");tag=\"atproto-space-credential\"", "a=:AQID:, b=:AQID:")]
    [InlineData("a=(\"authorization\");tag=\"atproto-space-credential\"", "a=:AQID:")]
    [InlineData("a=(\"atproto-space-audience\" \"authorization\");tag=\"atproto-space-credential\"", "a=:AQID:")]
    [InlineData("a=(\"authorization\" \"atproto-space-audience\");tag=\"atproto-space-credential\";alg=\"ed25519\"", "a=:AQID:")]
    [InlineData("a=(\"authorization\" \"atproto-space-audience\");tag=\"atproto-space-credential\";keyid=\"did:key:other\"", "a=:AQID:")]
    [InlineData("a=(\"authorization\" \"atproto-space-audience\");tag=\"atproto-space-credential\"", "a=\"AQID\"")]
    [InlineData("a=(\"authorization\" \"atproto-space-audience\");tag=\"atproto-space-credential\"", "a=:AQID:;x=1")]
    [InlineData("a=(\"authorization\" \"atproto-space-audience\";tag=\"atproto-space-credential\"", "a=:AQID:")]
    [InlineData("a=(\"authorization\" \"atproto-space-audience\");tag=\"atproto-space-credential\"", "b=:AQID:")]
    public void RejectsUnmetRequirements(string input, string signature)
    {
        Assert.Throws<SpaceSignatureException>(() => Rfc9421.FindSignature(
            input,
            signature,
            new Rfc9421.Requirements(SpaceSignature.Tag, SpaceSignature.Components, SpaceSignature.Alg, "did:key:x"),
            m => new SpaceSignatureException(m)));
    }
}
