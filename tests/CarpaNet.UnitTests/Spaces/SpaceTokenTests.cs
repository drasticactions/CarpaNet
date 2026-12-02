using System.Text;
using System.Text.Json;
using CarpaNet.Spaces;
using CarpaNet.Spaces.Internal;
using Xunit;

namespace CarpaNet.UnitTests.Spaces;

public class SpaceTokenTests
{
    private static readonly JsonElement Fixture = SpaceFixtures.Load("tokens.json");

    [Fact]
    public void ParsesReferenceTokens()
    {
        var delegation = SpaceToken.Parse(SpaceTokenType.Delegation, Fixture.GetProperty("delegation").GetProperty("jwt").GetString()!);
        Assert.Equal("did:plc:alice", delegation.Issuer);
        Assert.Equal("did:plc:authority#atproto_pds", delegation.Audience);
        Assert.Equal("#atproto", delegation.Kid);

        var credential = SpaceToken.Parse(SpaceTokenType.Credential, Fixture.GetProperty("credential").GetProperty("jwt").GetString()!);
        Assert.Equal(Fixture.GetProperty("bound").GetProperty("didKey").GetString(), credential.ConfirmationKeyId);
        Assert.Equal("at:space/did:plc:authority/com.example.forum/general", credential.Subject);
        Assert.Equal(Fixture.GetProperty("credential").GetProperty("payload").GetProperty("exp").GetInt64(), credential.ExpiresAt);

        var attestation = SpaceToken.Parse(SpaceTokenType.ClientAttestation, Fixture.GetProperty("attestation").GetProperty("jwt").GetString()!);
        Assert.Equal("https://app.example/client-metadata.json", attestation.Issuer);
        Assert.Equal("key-1", attestation.Kid);
    }

    [Fact]
    public void RejectsTheWrongType()
    {
        var jwt = Fixture.GetProperty("delegation").GetProperty("jwt").GetString()!;
        var ex = Assert.Throws<SpaceTokenException>(() => SpaceToken.Parse(SpaceTokenType.Credential, jwt));
        Assert.Equal("BadJwtType", ex.Code);
    }

    [Theory]
    [InlineData("not.a.jwt.at.all", "BadJwt")]
    [InlineData("abc", "BadJwt")]
    public void RejectsMalformedTokens(string jwt, string code)
    {
        var ex = Assert.Throws<SpaceTokenException>(() => SpaceToken.Parse(SpaceTokenType.Credential, jwt));
        Assert.Equal(code, ex.Code);
    }

    [Theory]
    [InlineData("{\"alg\":\"ES256\",\"typ\":\"atproto-space-credential+jwt\",\"kid\":\"#atproto\"}", "{\"iss\":\"did:plc:a\",\"sub\":\"s\",\"iat\":100,\"exp\":200,\"jti\":\"j\"}", "BadJwtCnf")]
    [InlineData("{\"alg\":\"ES256\",\"typ\":\"atproto-space-credential+jwt\",\"kid\":\"#atproto\"}", "{\"iss\":\"did:plc:a\",\"sub\":\"s\",\"iat\":100,\"exp\":5000,\"jti\":\"j\",\"cnf\":{\"kid\":\"did:key:x\"}}", "BadJwt")]
    [InlineData("{\"alg\":\"ES256\",\"typ\":\"atproto-space-credential+jwt\",\"kid\":\"#other\"}", "{\"iss\":\"did:plc:a\",\"sub\":\"s\",\"iat\":100,\"exp\":200,\"jti\":\"j\",\"cnf\":{\"kid\":\"did:key:x\"}}", "BadJwt")]
    [InlineData("{\"alg\":\"ES256\",\"typ\":\"atproto-space-credential+jwt\",\"kid\":\"#atproto\"}", "{\"sub\":\"s\",\"iat\":100,\"exp\":200,\"jti\":\"j\",\"cnf\":{\"kid\":\"did:key:x\"}}", "BadJwtIss")]
    [InlineData("{\"alg\":\"ES256\",\"typ\":\"atproto-space-credential+jwt\",\"kid\":\"#atproto\"}", "{\"iss\":\"did:plc:a\",\"iat\":100,\"exp\":200,\"jti\":\"j\",\"cnf\":{\"kid\":\"did:key:x\"}}", "BadJwtSub")]
    [InlineData("{\"alg\":\"ES256\",\"typ\":\"atproto-space-credential+jwt\",\"kid\":\"#atproto\"}", "{\"iss\":\"did:plc:a\",\"sub\":\"s\",\"iat\":100,\"exp\":200,\"cnf\":{\"kid\":\"did:key:x\"}}", "BadJwt")]
    public void RejectsInvalidCredentials(string header, string payload, string code)
    {
        var jwt = $"{Bytes.ToBase64Url(Encoding.UTF8.GetBytes(header))}.{Bytes.ToBase64Url(Encoding.UTF8.GetBytes(payload))}.c2ln";
        var ex = Assert.Throws<SpaceTokenException>(() => SpaceToken.Parse(SpaceTokenType.Credential, jwt));
        Assert.Equal(code, ex.Code);
    }

    [Fact]
    public void RejectsAnAttestationWhoseIssuerIsNotTheSubject()
    {
        var header = "{\"alg\":\"ES256\",\"typ\":\"atproto-client-attestation+jwt\"}";
        var payload = "{\"iss\":\"a\",\"sub\":\"b\",\"aud\":\"x\",\"iat\":100,\"exp\":200,\"jti\":\"j\"}";
        var jwt = $"{Bytes.ToBase64Url(Encoding.UTF8.GetBytes(header))}.{Bytes.ToBase64Url(Encoding.UTF8.GetBytes(payload))}.c2ln";
        var ex = Assert.Throws<SpaceTokenException>(() => SpaceToken.Parse(SpaceTokenType.ClientAttestation, jwt));
        Assert.Equal("BadJwtIss", ex.Code);
    }

    [Fact]
    public async Task CreatesAClientAttestation_ThatParses_AndVerifies()
    {
        var key = await SpaceKeyPair.GenerateAsync();
        var jwt = await SpaceToken.CreateClientAttestationAsync("https://app.example/client.json", SpaceToken.SpaceHostAudience("did:plc:authority"), key, "k1");
        var token = SpaceToken.Parse(SpaceTokenType.ClientAttestation, jwt);
        Assert.Equal("ES256", token.Alg);
        Assert.Equal("k1", token.Kid);
        Assert.Equal("did:plc:authority#atproto_pds", token.Audience);
        Assert.Equal(60, token.ExpiresAt - token.IssuedAt);

        var parts = jwt.Split('.');
        using var ecdsa = System.Security.Cryptography.ECDsa.Create(new System.Security.Cryptography.ECParameters
        {
            Curve = System.Security.Cryptography.ECCurve.NamedCurves.nistP256,
            Q = new System.Security.Cryptography.ECPoint { X = key.PublicKey[1..33], Y = key.PublicKey[33..] },
        });
        Assert.True(ecdsa.VerifyData(Encoding.UTF8.GetBytes($"{parts[0]}.{parts[1]}"), Bytes.FromBase64Url(parts[2]), System.Security.Cryptography.HashAlgorithmName.SHA256));
    }

    [Fact]
    public void BuildsAnUnsignedAttestationLikeTheReference()
    {
        var (header, payload) = SpaceToken.BuildClientAttestation("https://app.example/client-metadata.json", "did:plc:authority#atproto_pds", "key-1");
        using var h = JsonDocument.Parse(header);
        using var p = JsonDocument.Parse(payload);
        var expectedHeader = Fixture.GetProperty("unsignedAttestation").GetProperty("header");
        Assert.Equal(expectedHeader.GetProperty("typ").GetString(), h.RootElement.GetProperty("typ").GetString());
        Assert.Equal(expectedHeader.GetProperty("kid").GetString(), h.RootElement.GetProperty("kid").GetString());
        Assert.False(h.RootElement.TryGetProperty("alg", out _));

        var keys = p.RootElement.EnumerateObject().Select(x => x.Name).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        var expectedKeys = Fixture.GetProperty("unsignedAttestation").GetProperty("payloadKeys").EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Equal(expectedKeys, keys);
    }

    [Fact]
    public void ChecksExpiryWithClockSkew()
    {
        var token = SpaceToken.Parse(SpaceTokenType.Credential, Fixture.GetProperty("credential").GetProperty("jwt").GetString()!);
        var exp = DateTimeOffset.FromUnixTimeSeconds(token.ExpiresAt);
        Assert.False(token.IsExpired(exp.AddSeconds(-10)));
        Assert.False(token.IsExpired(exp.AddSeconds(4)));
        Assert.True(token.IsExpired(exp.AddSeconds(5)));
    }

    [Fact]
    public async Task RejectsAnExpiredCredential()
    {
        var key = await SpaceKeyPair.GenerateAsync();
        var ex = Assert.Throws<SpaceTokenException>(() => SpaceCredential.Parse(FakeSpaceNetwork.CreateCredential(key.DidKey, 600, issuedAgo: 700), key));
        Assert.Equal("JwtExpired", ex.Code);
    }
}
