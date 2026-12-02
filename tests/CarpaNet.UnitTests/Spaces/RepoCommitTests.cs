using System.Text;
using System.Text.Json;
using CarpaNet.Spaces;
using CarpaNet.Spaces.Internal;
using CarpaNet.Spaces.Star;
using Xunit;

namespace CarpaNet.UnitTests.Spaces;

public class RepoCommitTests
{
    private static readonly JsonElement Fixture = SpaceFixtures.Load("star.json");
    private static readonly ATCid CidA = new("bafyreie5737gdxlw5i64vzichcalba3z2v5n6icifvx5xytvske7mr3hpm");
    private static readonly ATCid CidB = new("bafyreihbbdzotzgzk4wuchate4ysgi4svnwnkgay3evuw2d4no3xcs6gsa");

    private static SpaceCommit CommitFrom(JsonElement c) => new(
        c.GetProperty("ver").GetInt64(),
        c.GetProperty("repo").GetString()!,
        c.GetProperty("space").GetString()!,
        c.GetProperty("rev").GetString()!,
        SpaceFixtures.Hex(c.GetProperty("data")));

    [Fact]
    public void HashesRecordsAsPathAndCidElements()
    {
        var commit = new RepoCommit().Add("com.example.post", "a", CidA);
        Assert.Equal(new LtHash().Add($"com.example.post/a/{CidA.Value}"), commit.SetHash);
    }

    [Fact]
    public void DistinguishesPathsAndCids()
    {
        Assert.NotEqual(new RepoCommit().Add("com.example.post", "a", CidA).SetHash, new RepoCommit().Add("com.example.post", "b", CidA).SetHash);
        Assert.NotEqual(new RepoCommit().Add("com.example.post", "a", CidA).SetHash, new RepoCommit().Add("com.example.post", "a", CidB).SetHash);
    }

    [Fact]
    public void ApplyOp_CreatesUpdatesAndDeletes()
    {
        var commit = new RepoCommit();
        commit.ApplyOp(new RepoOp("com.example.post", "a", CidA, null));
        Assert.Equal(new RepoCommit().Add("com.example.post", "a", CidA).SetHash, commit.SetHash);

        commit.ApplyOp(new RepoOp("com.example.post", "a", CidB, CidA));
        Assert.Equal(new RepoCommit().Add("com.example.post", "a", CidB).SetHash, commit.SetHash);

        commit.ApplyOp(new RepoOp("com.example.post", "a", null, CidB));
        Assert.True(commit.SetHash.IsEmpty);
    }

    [Fact]
    public void MatchesOnlyTheCommitOfItsContents()
    {
        var repo = new RepoCommit().Add("com.example.post", "a", CidA);
        var commit = repo.ToCommit("at:space/did:plc:a/com.example.forum/general", "did:plc:alice", "3mwcj3b6uak2f");
        Assert.True(repo.Matches(commit));
        repo.Add("com.example.post", "b", CidB);
        Assert.False(repo.Matches(commit));
    }

    [Fact]
    public async Task VerifiesTheReferenceRepoArchive()
    {
        var repo = Fixture.GetProperty("repo");
        await using var archive = await SpaceRepoArchive.OpenAsync(new MemoryStream(Convert.FromBase64String(repo.GetProperty("star").GetString()!)));
        var expectedCommit = CommitFrom(repo.GetProperty("commit"));
        Assert.Equal(expectedCommit.Data, archive.Commit.Data);
        Assert.Equal(expectedCommit.Rev, archive.Commit.Rev);

        var records = await archive.ReadAllAsync();
        var expected = repo.GetProperty("records").EnumerateArray().ToList();
        Assert.Equal(expected.Count, records.Count);
        for (var i = 0; i < records.Count; i++)
        {
            Assert.Equal(expected[i].GetProperty("collection").GetString(), records[i].Collection);
            Assert.Equal(expected[i].GetProperty("rkey").GetString(), records[i].RecordKey);
            Assert.Equal(expected[i].GetProperty("cid").GetString(), records[i].Cid.Value);
            Assert.True(JsonElement.DeepEquals(expected[i].GetProperty("value"), records[i].Value));
            Assert.Equal(records[i].Cid, Drisl.CidForJson(records[i].Value));
        }

        var state = RepoCommit.FromState(Convert.FromBase64String(repo.GetProperty("state").GetString()!));
        Assert.True(state.Matches(archive.Commit));
    }

    [Fact]
    public async Task VerifiesTheReferenceEmptyRepo()
    {
        var empty = Fixture.GetProperty("emptyRepo");
        await using var archive = await SpaceRepoArchive.OpenAsync(new MemoryStream(Convert.FromBase64String(empty.GetProperty("star").GetString()!)));
        Assert.Empty(await archive.ReadAllAsync());
    }

    [Fact]
    public async Task RejectsRecordsThatDoNotMatchTheCommit()
    {
        var bytes = Convert.FromBase64String(Fixture.GetProperty("repo").GetProperty("star").GetString()!);
        var reader = await StarReader.OpenAsync(new MemoryStream(bytes));
        var pairs = new List<StarPair>();
        await foreach (var p in reader.ReadPairsAsync())
        {
            pairs.Add(p);
        }

        var dropped = StarWriter.Write(reader.MetaBytes, pairs.Take(2));
        await using var archive = await SpaceRepoArchive.OpenAsync(new MemoryStream(dropped));
        var ex = await Assert.ThrowsAsync<SpaceRepoVerificationException>(() => archive.ReadAllAsync());
        Assert.Equal("records do not match the commit data", ex.Message);
    }

    [Fact]
    public async Task RejectsRecordsOutOfOrder_AndBadPaths_AndNonMaps()
    {
        var meta = Fixture.GetProperty("repo");
        var bytes = Convert.FromBase64String(meta.GetProperty("star").GetString()!);
        var reader = await StarReader.OpenAsync(new MemoryStream(bytes));
        var pairs = new List<StarPair>();
        await foreach (var p in reader.ReadPairsAsync())
        {
            pairs.Add(p);
        }

        async Task<SpaceRepoVerificationException> Read(IEnumerable<StarPair> ps)
        {
            await using var archive = await SpaceRepoArchive.OpenAsync(new MemoryStream(StarWriter.Write(reader.MetaBytes, ps)));
            return await Assert.ThrowsAsync<SpaceRepoVerificationException>(() => archive.ReadAllAsync());
        }

        Assert.StartsWith("records out of order", (await Read(new[] { pairs[1], pairs[0] })).Message);
        Assert.StartsWith("invalid record path", (await Read(new[] { new StarPair(Encoding.UTF8.GetBytes("nope"), pairs[0].Value) })).Message);
        Assert.StartsWith("invalid NSID", (await Read(new[] { new StarPair(Encoding.UTF8.GetBytes("bad/abc"), pairs[0].Value) })).Message);
        Assert.StartsWith("invalid record at", (await Read(new[] { new StarPair(pairs[0].Key, new byte[] { 0x01 }) })).Message);
    }

    [Fact]
    public async Task RejectsAnUnsupportedCommitVersion()
    {
        var meta = Drisl.Encode(JsonDocument.Parse("""{"$type":"atproto-space-repo","ver":2,"repo":"did:plc:alice","space":"at:space/did:plc:a/com.example.forum/general","rev":"3mwcj3b6uak2f","data":{"$bytes":"AAAA"}}""").RootElement);
        var ex = await Assert.ThrowsAsync<SpaceRepoVerificationException>(() => SpaceRepoArchive.OpenAsync(new MemoryStream(StarWriter.Write(meta, Array.Empty<StarPair>()))));
        Assert.Equal("unsupported commit version: 2", ex.Message);
    }

    [Fact]
    public void Drisl_RoundTripsLinksAndBytes()
    {
        var json = JsonDocument.Parse("""{"b":{"$bytes":"AQID"},"l":{"$link":"bafyreie5737gdxlw5i64vzichcalba3z2v5n6icifvx5xytvske7mr3hpm"},"n":-5,"s":"x","a":[true,null]}""").RootElement;
        var back = Drisl.Decode(Drisl.Encode(json));
        Assert.True(JsonElement.DeepEquals(json, back));
    }
}
