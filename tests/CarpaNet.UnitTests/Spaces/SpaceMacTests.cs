using CarpaNet.Spaces;
using CarpaNet.Spaces.Http;
using Xunit;

namespace CarpaNet.UnitTests.Spaces;

public class SpaceMacTests
{
    private static readonly System.Text.Json.JsonElement Fixture = SpaceFixtures.Load("mac.json");

    private static Encapsulation Encapsulation(byte[]? secret = null) => new(
        Fixture.GetProperty("keyShare").GetString()!,
        secret ?? SpaceFixtures.Hex(Fixture.GetProperty("sharedSecret")));

    private static FakeSpaceNetwork.Commit Commit()
    {
        var v = Fixture.GetProperty("commit").GetProperty("value");
        return new FakeSpaceNetwork.Commit(
            v.GetProperty("ver").GetInt64(),
            v.GetProperty("repo").GetString()!,
            v.GetProperty("space").GetString()!,
            v.GetProperty("rev").GetString()!,
            SpaceFixtures.Hex(v.GetProperty("data")));
    }

    private static Task VerifyAsync(FakeSpaceNetwork.Commit c, Encapsulation e, Func<string, string?> headers) =>
        SpaceMac.VerifyCommitAsync(c.Ver, c.Repo, c.Space, c.Rev, c.Data, e, headers);

    private static Task<Dictionary<string, string>> CreateAsync(FakeSpaceNetwork.Commit c, string signatureParams, string label, byte[] secret) =>
        SpaceMac.CreateCommitHeadersAsync(c.Ver, c.Repo, c.Space, c.Rev, c.Data, signatureParams, label, secret);

    private static Dictionary<string, string> CommitHeaders()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Fixture.GetProperty("commit").GetProperty("headers").EnumerateObject())
        {
            map[p.Name] = p.Value.GetString()!;
        }

        return map;
    }

    [Fact]
    public void FormatsRequestsLikeTheReference()
    {
        var keyShare = Fixture.GetProperty("keyShare").GetString()!;
        Assert.Equal(Fixture.GetProperty("commit").GetProperty("request").GetString(), SpaceMac.FormatRequest(SpaceMac.CommitProfile, keyShare));
        Assert.Equal(Fixture.GetProperty("record").GetProperty("request").GetString(), SpaceMac.FormatRequest(SpaceMac.RecordProfile, keyShare));
    }

    [Fact]
    public async Task VerifiesReferenceCommitMac()
    {
        await VerifyAsync(Commit(), Encapsulation(), SpaceFixtures.Headers(CommitHeaders()));
    }

    [Fact]
    public async Task CreatesTheReferenceCommitHeaders()
    {
        var signatureParams = Fixture.GetProperty("commit").GetProperty("signatureParams").GetString()!;
        var headers = await CreateAsync(Commit(), signatureParams, SpaceMac.Label, Encapsulation().SharedSecret);
        var expected = CommitHeaders();
        Assert.Equal(expected["atproto-space-commit"], headers["atproto-space-commit"]);
        Assert.Equal(expected["signature-input"], headers["Signature-Input"]);
        Assert.Equal(expected["signature"], headers["Signature"]);
    }

    [Fact]
    public async Task VerifiesReferenceRecordMac()
    {
        var record = Fixture.GetProperty("record");
        await SpaceMac.VerifyRecordAsync(
            record.GetProperty("uri").GetString()!,
            record.GetProperty("cid").GetString()!,
            Encapsulation(),
            SpaceFixtures.Headers(record.GetProperty("headers")));
    }

    [Fact]
    public async Task RejectsAnotherSharedSecret()
    {
        var ex = await Assert.ThrowsAsync<SpaceMacException>(() =>
            VerifyAsync(Commit(), Encapsulation(new byte[32]), SpaceFixtures.Headers(CommitHeaders())));
        Assert.Contains("MAC does not match", ex.Message);
    }

    [Fact]
    public async Task RejectsATamperedHeader()
    {
        var headers = CommitHeaders();
        headers["atproto-space-commit"] = headers["atproto-space-commit"].Replace("3mwcj3b6uak2f", "3mwcj3b6uak2g");
        await Assert.ThrowsAsync<SpaceMacException>(() => VerifyAsync(Commit(), Encapsulation(), SpaceFixtures.Headers(headers)));
    }

    [Fact]
    public async Task RejectsACommitThatDoesNotMatchTheHeader()
    {
        var c = Commit();
        var other = c with { Rev = "3mwcj3b6uak2g" };
        var ex = await Assert.ThrowsAsync<SpaceMacException>(() => VerifyAsync(other, Encapsulation(), SpaceFixtures.Headers(CommitHeaders())));
        Assert.Contains("does not match its MAC", ex.Message);
    }

    [Fact]
    public async Task IgnoresInsignificantWhitespace()
    {
        var headers = CommitHeaders();
        headers["atproto-space-commit"] = headers["atproto-space-commit"].Replace(", ", ",   ");
        await VerifyAsync(Commit(), Encapsulation(), SpaceFixtures.Headers(headers));
    }

    [Theory]
    [InlineData("(\"atproto-space-commit\";sf);tag=\"atproto-space-commit\";created=1700000000;keyid=\"{0}\"")]
    [InlineData("(\"atproto-space-commit\";sf);tag=\"atproto-space-commit\"")]
    [InlineData("(\"atproto-space-commit\";sf);keyid=\"{0}\";tag=\"atproto-space-commit\";alg=\"hmac-sha256\"")]
    public async Task AcceptsOtherParametersFromTheHost(string paramsFormat)
    {
        var signatureParams = string.Format(paramsFormat, Fixture.GetProperty("keyShare").GetString());
        var headers = await CreateAsync(Commit(), signatureParams, "other", Encapsulation().SharedSecret);
        await VerifyAsync(Commit(), Encapsulation(), SpaceFixtures.Headers(headers));
    }

    [Theory]
    [InlineData("(\"atproto-space-commit\";sf);keyid=\"did:key:zDnaeiAaQi9WgMeD7FpbYmLET69YCKgbkVz5hWZKH3VmXLhPX\";tag=\"atproto-space-commit\"")]
    [InlineData("(\"atproto-space-commit\";sf);tag=\"atproto-space-commit\";alg=\"hmac-sha512\"")]
    [InlineData("(\"atproto-space-commit\");tag=\"atproto-space-commit\"")]
    [InlineData("(\"atproto-space-record\";sf);tag=\"atproto-space-commit\"")]
    public async Task RejectsUnmetRequirements(string signatureParams)
    {
        var headers = await CreateAsync(Commit(), signatureParams, "mac", Encapsulation().SharedSecret);
        await Assert.ThrowsAsync<SpaceMacException>(() => VerifyAsync(Commit(), Encapsulation(), SpaceFixtures.Headers(headers)));
    }

    [Fact]
    public async Task RejectsMissingHeaders()
    {
        var headers = CommitHeaders();
        headers.Remove("signature");
        await Assert.ThrowsAsync<SpaceMacException>(() => VerifyAsync(Commit(), Encapsulation(), SpaceFixtures.Headers(headers)));

        headers = CommitHeaders();
        headers.Remove("atproto-space-commit");
        await Assert.ThrowsAsync<SpaceMacException>(() => VerifyAsync(Commit(), Encapsulation(), SpaceFixtures.Headers(headers)));
    }

    [Fact]
    public async Task RecordMacIsNotACommitMac()
    {
        var record = Fixture.GetProperty("record");
        await Assert.ThrowsAsync<SpaceMacException>(() =>
            VerifyAsync(Commit(), Encapsulation(), SpaceFixtures.Headers(record.GetProperty("headers"))));
    }

    [Fact]
    public async Task RejectsARecordMacForAnotherCid()
    {
        var record = Fixture.GetProperty("record");
        await Assert.ThrowsAsync<SpaceMacException>(() => SpaceMac.VerifyRecordAsync(
            record.GetProperty("uri").GetString()!,
            "bafyreie5737gdxlw5i64vzichcalba3z2v5n6icifvx5xytvske7mr3hpm",
            Encapsulation(),
            SpaceFixtures.Headers(record.GetProperty("headers"))));
    }
}
