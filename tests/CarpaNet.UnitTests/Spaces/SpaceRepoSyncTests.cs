using System.Security.Cryptography;
using System.Text.Json;
using CarpaNet.Spaces;
using CarpaNet.Spaces.Internal;
using Xunit;

namespace CarpaNet.UnitTests.Spaces;

public class SpaceRepoSyncTests
{
    private const string Repo = "did:plc:member";
    private const string Collection = "com.example.post";
    private static readonly string Space = "at:space/did:plc:authority/com.example.forum/general";

    private static JsonElement Value(string text) => JsonDocument.Parse($$"""{"$type":"com.example.post","text":"{{text}}"}""").RootElement.Clone();

    private static string Cid(JsonElement value) => Drisl.CidForJson(value).Value;

    private static (RepoHead Head, Dictionary<string, string> Store) Start(params (string Rkey, JsonElement Value)[] records)
    {
        var repo = new RepoCommit();
        var store = new Dictionary<string, string>();
        foreach (var (rkey, value) in records)
        {
            repo.Add(Collection, rkey, new ATCid(Cid(value)));
            store[rkey] = Cid(value);
        }

        return (new RepoHead("3mwcj3b6uak2a", repo.SetHash.State()), store);
    }

    private static CidLookup Lookup(Dictionary<string, string> store) =>
        (_, rkey) => ValueTask.FromResult<ATCid?>(store.TryGetValue(rkey, out var cid) ? new ATCid(cid) : (ATCid?)null);

    private static SpaceCommit CommitOf(params (string Rkey, JsonElement Value)[] records)
    {
        var repo = new RepoCommit();
        foreach (var (rkey, value) in records)
        {
            repo.Add(Collection, rkey, new ATCid(Cid(value)));
        }

        return repo.ToCommit(Space, Repo, "3mwcj3b6uak2c");
    }

    [Fact]
    public async Task AppliesCreatesUpdatesAndDeletes()
    {
        var a = Value("a");
        var b = Value("b");
        var a2 = Value("a2");
        var c = Value("c");
        var (head, store) = Start(("a", a), ("b", b));
        var state = new RepoSyncState(Repo, head, Lookup(store));

        await state.ApplyAsync("3mwcj3b6uak2b", Collection, "a", Cid(a2), Cid(a), a2);
        await state.ApplyAsync("3mwcj3b6uak2b", Collection, "b", null, Cid(b), null);
        await state.ApplyAsync("3mwcj3b6uak2c", Collection, "c", Cid(c), null, null);
        state.Complete(CommitOf(("a", a2), ("c", c)));

        var missing = Assert.Single(state.MissingValues);
        Assert.Equal("c", missing.RecordKey);
        state.SetValue(missing, Cid(c), c);

        var changes = state.ToChanges();
        Assert.Equal(3, changes.Changes.Count);
        Assert.Equal("3mwcj3b6uak2c", changes.Head.Rev);
        Assert.True(RepoCommit.FromState(changes.Head.State).Matches(changes.Commit));
        Assert.Null(changes.Changes.Single(ch => ch.RecordKey == "b").Cid);
        Assert.Equal(Cid(a), changes.Changes.Single(ch => ch.RecordKey == "a").Prev?.Value);
    }

    [Fact]
    public async Task ARecordCreatedThenDeleted_IsNotAChange()
    {
        var c = Value("c");
        var (head, store) = Start();
        var state = new RepoSyncState(Repo, head, Lookup(store));
        await state.ApplyAsync("3mwcj3b6uak2b", Collection, "c", Cid(c), null, c);
        await state.ApplyAsync("3mwcj3b6uak2c", Collection, "c", null, Cid(c), null);
        state.Complete(CommitOf());
        Assert.Empty(state.ToChanges().Changes);
    }

    [Fact]
    public async Task RejectsOperationsOutOfOrder_OrDivergent()
    {
        var a = Value("a");
        var (head, store) = Start(("a", a));

        var state = new RepoSyncState(Repo, head, Lookup(store));
        await Assert.ThrowsAsync<RepoGapException>(async () => await state.ApplyAsync("3mwcj3b6uak2a", Collection, "x", Cid(a), null, null));

        state = new RepoSyncState(Repo, head, Lookup(store));
        await state.ApplyAsync("3mwcj3b6uak2c", Collection, "x", Cid(a), null, null);
        await Assert.ThrowsAsync<RepoGapException>(async () => await state.ApplyAsync("3mwcj3b6uak2b", Collection, "y", Cid(a), null, null));

        state = new RepoSyncState(Repo, head, Lookup(store));
        await Assert.ThrowsAsync<RepoGapException>(async () => await state.ApplyAsync("3mwcj3b6uak2b", Collection, "a", Cid(a), null, null));
    }

    [Fact]
    public async Task RejectsAValueThatDoesNotMatchItsCid()
    {
        var (head, store) = Start();
        var state = new RepoSyncState(Repo, head, Lookup(store));
        await Assert.ThrowsAsync<SpaceRepoVerificationException>(async () => await state.ApplyAsync("3mwcj3b6uak2b", Collection, "a", Cid(Value("x")), null, Value("y")));
    }

    [Fact]
    public async Task RejectsAStateThatDoesNotMatchTheCommit()
    {
        var a = Value("a");
        var (head, store) = Start(("a", a));
        var state = new RepoSyncState(Repo, head, Lookup(store));
        Assert.Throws<RepoGapException>(() => state.Complete(CommitOf()));
    }

    [Fact]
    public async Task SnapshotThroughTheClient_IsVerifiedAndReadable()
    {
        var network = await FakeSpaceNetwork.CreateAsync();
        var client = new SpaceATProtoClient(await network.CreateUserClientAsync(), FakeSpaceNetwork.Space);
        var star = await client.QueryBytesAsync(
            "com.atproto.space.getRepo",
            new[] { new KeyValuePair<string, string>("space", FakeSpaceNetwork.Space.Value), new KeyValuePair<string, string>("repo", FakeSpaceNetwork.Member) },
            null);

        var snapshot = await SpaceRepoSync.ReadSnapshotAsync(star);
        Assert.Equal(2, snapshot.Records.Count);
        Assert.True(RepoCommit.FromState(snapshot.Head.State).Matches(snapshot.Commit));

        var pull = SpaceRepoSync.SnapshotPull(FakeSpaceNetwork.Member, snapshot, null);
        Assert.Equal(RepoPullKind.Snapshot, pull.Kind);
        Assert.Throws<RepoGapException>(() => SpaceRepoSync.SnapshotPull(FakeSpaceNetwork.Member, snapshot, new RepoHead("3zzzzzzzzzzzz", snapshot.Head.State)));
    }

    [Fact]
    public void VerifiesBlobs()
    {
        var bytes = new byte[] { 1, 2, 3 };
        var cid = RawCid(bytes);
        SpaceRepoSync.VerifyBlob(cid, bytes);
        Assert.Throws<SpaceRepoVerificationException>(() => SpaceRepoSync.VerifyBlob(cid, new byte[] { 4 }));
        Assert.Throws<ArgumentException>(() => SpaceRepoSync.VerifyBlob(Cid(Value("a")), bytes));
    }

    [Fact]
    public void ClassifiesRecords()
    {
        var space = new ForumSpace();
        Assert.Null(SpaceRepoSync.Classify(space, Collection, Value("a")));
        Assert.NotNull(SpaceRepoSync.Classify(space, "com.example.other", Value("a")));
        Assert.NotNull(SpaceRepoSync.Classify(space, Collection, JsonDocument.Parse("{}").RootElement));
        Assert.NotNull(SpaceRepoSync.Classify(space, "com.example.thread", JsonDocument.Parse("""{"$type":"com.example.thread"}""").RootElement));
    }

    [Fact]
    public void ClassifiesUnavailableRepos()
    {
        Assert.True(SpaceRepoSync.IsUnavailableRepo(new ATProtoException("x", "RepoTakendown")));
        Assert.False(SpaceRepoSync.IsUnavailableRepo(new ATProtoException("x", "SpaceNotFound")));
        Assert.True(SpaceRepoSync.IsRepoNotFound(new ATProtoException("x", "RepoNotFound")));
        Assert.True(SpaceRepoSync.IsRecoverableSyncFailure(new RepoGapException("x")));
    }

    private static string RawCid(byte[] bytes)
    {
        var hash = SHA256.HashData(bytes);
        var cid = new byte[] { 0x01, 0x55, 0x12, 0x20 }.Concat(hash).ToArray();
        return ATCid.FromBytes(cid).Value;
    }

    private sealed class ForumSpace : ISpaceType
    {
        public string SpaceType => "com.example.forum";

        public string KeyType => "any";

        public string? Title => null;

        public IReadOnlyList<string> Collections => new[] { "com.example.post" };
    }
}
