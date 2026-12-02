using System.Net;
using System.Text.Json;
using CarpaNet.Spaces;
using CarpaNet.UnitTests.Http;
using Xunit;

namespace CarpaNet.UnitTests.Spaces;

public class SpaceATProtoClientTests
{
    private static IEnumerable<KeyValuePair<string, string>> Params(params (string Key, string Value)[] values) =>
        values.Select(v => new KeyValuePair<string, string>(v.Key, v.Value)).ToList();

    private static IEnumerable<KeyValuePair<string, string>> RecordParams(string repo, string rkey = "a") =>
        Params(("space", FakeSpaceNetwork.Space.Value), ("repo", repo), ("collection", FakeSpaceNetwork.Collection), ("rkey", rkey));

    private static async Task<(FakeSpaceNetwork Network, SpaceATProtoClient Client)> CreateAsync(bool anonymous = false, SpaceClientOptions? options = null)
    {
        var network = await FakeSpaceNetwork.CreateAsync();
        IATProtoClient inner = anonymous ? await network.CreateAnonymousClientAsync() : await network.CreateUserClientAsync();
        return (network, new SpaceATProtoClient(inner, FakeSpaceNetwork.Space, options));
    }

    [Fact]
    public async Task OwnRepo_UsesTheSession()
    {
        var (network, client) = await CreateAsync();
        var record = await client.GetAsync<JsonElement>("com.atproto.space.getRecord", RecordParams(FakeSpaceNetwork.User));

        Assert.Equal("mine", record.GetProperty("value").GetProperty("text").GetString());
        var request = Assert.Single(network.Handler.Requests);
        Assert.Equal(FakeSpaceNetwork.UserPds.Host, request.Uri.Host);
        Assert.StartsWith("Bearer ", request.Header("Authorization"));
        Assert.Null(request.Header("Accept-Signature"));
        Assert.Equal(0, network.CredentialsIssued);
    }

    [Fact]
    public async Task Writes_UseTheSession()
    {
        var (network, client) = await CreateAsync();
        await client.PostAsync<JsonElement, JsonElement>("com.atproto.space.createRecord", JsonDocument.Parse("{}").RootElement);

        var request = Assert.Single(network.Handler.Requests);
        Assert.Equal(FakeSpaceNetwork.UserPds.Host, request.Uri.Host);
        Assert.StartsWith("Bearer ", request.Header("Authorization"));
    }

    [Fact]
    public async Task OtherRepo_GoesToItsHost_WithASignedCredential_AndIsVerified()
    {
        var (network, client) = await CreateAsync();
        var record = await client.GetAsync<JsonElement>("com.atproto.space.getRecord", RecordParams(FakeSpaceNetwork.Member));

        Assert.Equal("first", record.GetProperty("value").GetProperty("text").GetString());
        Assert.Equal(1, network.CredentialsIssued);
        Assert.Equal(1, network.DelegationTokensIssued);
        Assert.Contains("\"delegationToken\":\"delegation-token\"", network.LastAuthorizeBody);

        var request = network.Handler.Requests.Last();
        Assert.Equal(FakeSpaceNetwork.MemberPds.Host, request.Uri.Host);
        Assert.StartsWith("Atproto-Space-Credential ", request.Header("Authorization"));
        Assert.Equal(FakeSpaceNetwork.Member, request.Header("atproto-space-audience"));
        Assert.StartsWith("mac=(\"atproto-space-record\";sf);keyid=\"did:key:", request.Header("Accept-Signature"));
        Assert.Null(request.Header("atproto-proxy"));
    }

    [Fact]
    public async Task ReusesTheCredential_AndUsesAFreshKeySharePerRequest()
    {
        var (network, client) = await CreateAsync();
        await client.GetAsync<JsonElement>("com.atproto.space.getRecord", RecordParams(FakeSpaceNetwork.Member));
        await client.GetAsync<JsonElement>("com.atproto.space.getRecord", RecordParams(FakeSpaceNetwork.Member, "b"));

        Assert.Equal(1, network.CredentialsIssued);
        var macRequests = network.Handler.Requests.Where(r => r.Uri.Host == FakeSpaceNetwork.MemberPds.Host).ToList();
        Assert.Equal(2, macRequests.Count);
        Assert.NotEqual(macRequests[0].Header("Accept-Signature"), macRequests[1].Header("Accept-Signature"));
        Assert.Equal(macRequests[0].Header("Signature"), macRequests[1].Header("Signature"));
    }

    [Fact]
    public async Task ConcurrentRequests_ShareOneCredential()
    {
        var (network, client) = await CreateAsync();
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => client.GetAsync<JsonElement>("com.atproto.space.getLatestCommit", Params(("space", FakeSpaceNetwork.Space.Value), ("repo", FakeSpaceNetwork.Member)))));
        Assert.Equal(1, network.CredentialsIssued);
    }

    [Fact]
    public async Task VerifiesCommits_AndRepos()
    {
        var (network, client) = await CreateAsync();
        var commit = await client.GetAsync<JsonElement>("com.atproto.space.getLatestCommit", Params(("space", FakeSpaceNetwork.Space.Value), ("repo", FakeSpaceNetwork.Member)));
        Assert.Equal(network.Rev, commit.GetProperty("commit").GetProperty("rev").GetString());

        var star = await client.QueryBytesAsync("com.atproto.space.getRepo", Params(("space", FakeSpaceNetwork.Space.Value), ("repo", FakeSpaceNetwork.Member)), null);
        await using var archive = await SpaceRepoArchive.OpenAsync(new MemoryStream(star));
        Assert.Equal(2, (await archive.ReadAllAsync()).Count);
    }

    [Fact]
    public async Task SpaceWideReads_GoToTheSpaceHost()
    {
        var (network, client) = await CreateAsync();
        var writers = await client.GetAsync<JsonElement>("com.atproto.space.listWriters", Params(("space", FakeSpaceNetwork.Space.Value)));

        Assert.Equal(FakeSpaceNetwork.Member, writers.GetProperty("repos")[0].GetProperty("repo").GetString());
        var request = network.Handler.Requests.Last();
        Assert.Equal(FakeSpaceNetwork.AuthorityPds.Host, request.Uri.Host);
        Assert.Equal(FakeSpaceNetwork.Authority, request.Header("atproto-space-audience"));
        Assert.Null(request.Header("Accept-Signature"));
    }

    [Fact]
    public async Task OtherSpaces_AndOtherMethods_PassThrough()
    {
        var (network, client) = await CreateAsync();
        await client.GetAsync<JsonElement>("com.atproto.space.getRecord", Params(("space", "at:space/did:plc:x/com.example.forum/other"), ("repo", FakeSpaceNetwork.User), ("collection", "com.example.post"), ("rkey", "a")));
        await client.GetAsync<JsonElement>("com.atproto.space.getDelegationToken", Params(("space", FakeSpaceNetwork.Space.Value)));
        await client.GetAsync<JsonElement>("com.example.other", Params(("space", FakeSpaceNetwork.Space.Value)));

        Assert.All(network.Handler.Requests, r => Assert.Equal(FakeSpaceNetwork.UserPds.Host, r.Uri.Host));
        Assert.Equal(0, network.CredentialsIssued);
    }

    [Fact]
    public async Task Retries401_WithANewCredential()
    {
        var (network, client) = await CreateAsync();
        network.UnauthorizedResponses = 1;
        var record = await client.GetAsync<JsonElement>("com.atproto.space.getRecord", RecordParams(FakeSpaceNetwork.Member));

        Assert.Equal("first", record.GetProperty("value").GetProperty("text").GetString());
        Assert.Equal(2, network.CredentialsIssued);
    }

    [Fact]
    public async Task Persistent401_SurfacesAsAnError()
    {
        var (network, client) = await CreateAsync();
        network.UnauthorizedResponses = 5;
        var ex = await Assert.ThrowsAnyAsync<ATProtoException>(() => client.GetAsync<JsonElement>("com.atproto.space.getRecord", RecordParams(FakeSpaceNetwork.Member)));
        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
        Assert.Equal(2, network.CredentialsIssued);
    }

    [Fact]
    public async Task RotatedKemKey_IsReresolvedOnce()
    {
        var (network, client) = await CreateAsync();
        network.HostKem = network.RotatedKem;
        network.PublishedKem = network.RotatedKem;

        var record = await client.GetAsync<JsonElement>("com.atproto.space.getRecord", RecordParams(FakeSpaceNetwork.Member));
        Assert.Equal("first", record.GetProperty("value").GetProperty("text").GetString());
        Assert.Contains(network.Handler.Requests, r => r.Uri.Host == "plc.directory");
    }

    [Fact]
    public async Task VerificationFailure_Throws_AfterOneRetry()
    {
        var (network, client) = await CreateAsync();
        network.TamperAlways = true;

        var ex = await Assert.ThrowsAsync<SpaceRepoVerificationException>(() => client.GetAsync<JsonElement>("com.atproto.space.getRecord", RecordParams(FakeSpaceNetwork.Member)));
        Assert.IsType<SpaceMacException>(ex.InnerException);
        Assert.Equal(2, network.Handler.Requests.Count(r => r.Uri.Host == FakeSpaceNetwork.MemberPds.Host));
    }

    [Fact]
    public async Task MissingMac_FailsVerification()
    {
        var (network, client) = await CreateAsync();
        network.Override = r => r.Uri.Host == FakeSpaceNetwork.MemberPds.Host
            ? XrpcRequestPipelineTests.Json("""{"commit":{"ver":1,"repo":"did:plc:member","space":"at:space/did:plc:authority/com.example.forum/general","rev":"3mwcj3b6uak2f","data":{"$bytes":"AAAA"}}}""")
            : null;

        await Assert.ThrowsAsync<SpaceRepoVerificationException>(() => client.GetAsync<JsonElement>("com.atproto.space.getLatestCommit", Params(("space", FakeSpaceNetwork.Space.Value), ("repo", FakeSpaceNetwork.Member))));
    }

    [Fact]
    public async Task XrpcErrors_PassThrough()
    {
        var (network, client) = await CreateAsync();
        var ex = await Assert.ThrowsAnyAsync<ATProtoException>(() => client.GetAsync<JsonElement>("com.atproto.space.getRecord", RecordParams(FakeSpaceNetwork.Member, "missing")));
        Assert.Equal("RecordNotFound", ex.ErrorCode);
    }

    [Fact]
    public async Task SpaceDeleted_RemovesTheCredential()
    {
        var store = new MemorySpaceCredentialStore();
        var (network, client) = await CreateAsync(options: new SpaceClientOptions { CredentialStore = store });
        await client.AuthorizeAsync();
        network.SpaceDeleted = true;

        var ex = await Assert.ThrowsAnyAsync<ATProtoException>(() => client.AuthorizeAsync(renew: true));
        Assert.Equal("SpaceDeleted", ex.ErrorCode);
        Assert.Null(await store.GetAsync($"{FakeSpaceNetwork.Space.Value}|{FakeSpaceNetwork.User}"));
    }

    [Fact]
    public async Task Authorize_ReturnsSpaceRev_AndSendsAttestationAndNotify()
    {
        string? audience = null;
        var options = new SpaceClientOptions
        {
            ClientAttestationProvider = (aud, _) =>
            {
                audience = aud;
                return Task.FromResult("attestation-jwt");
            },
            NotifyRegistrationProvider = (_, _) => Task.FromResult<NotifyRegistration?>(new NotifyRegistration("https://sync.example", "tok")),
        };
        var (network, client) = await CreateAsync(options: options);
        var credential = await client.AuthorizeAsync();

        Assert.Equal("3mwcj3b6uak3a", credential.SpaceRev);
        Assert.Equal("did:plc:authority#atproto_pds", audience);
        Assert.Contains("\"clientAttestation\":\"attestation-jwt\"", network.LastAuthorizeBody);
        Assert.Contains("\"notify\":{\"endpoint\":\"https://sync.example\",\"token\":\"tok\"}", network.LastAuthorizeBody);
        Assert.Equal(credential.Key.DidKey, network.LastCredentialKey);
    }

    [Fact]
    public async Task SyncService_UsesItsOwnDelegationTokens()
    {
        var options = new SpaceClientOptions { DelegationTokenProvider = (_, _) => Task.FromResult<string?>("from-app") };
        var (network, client) = await CreateAsync(anonymous: true, options);
        await client.GetAsync<JsonElement>("com.atproto.space.listWriters", Params(("space", FakeSpaceNetwork.Space.Value)));

        Assert.Contains("\"delegationToken\":\"from-app\"", network.LastAuthorizeBody);
        Assert.Equal(0, network.DelegationTokensIssued);
    }

    [Fact]
    public async Task PublicSpaces_NeedNoDelegationToken()
    {
        var (network, client) = await CreateAsync(anonymous: true);
        await client.GetAsync<JsonElement>("com.atproto.space.getRecord", RecordParams(FakeSpaceNetwork.Member));
        Assert.DoesNotContain("delegationToken", network.LastAuthorizeBody);
    }

    [Fact]
    public async Task Credential_RenewsBeforeExpiry()
    {
        var key = await SpaceKeyPair.GenerateAsync();
        var credential = SpaceCredential.Parse(FakeSpaceNetwork.CreateCredential(key.DidKey, 600), key);
        Assert.False(credential.NeedsRenewal);
        Assert.Equal(TimeSpan.FromSeconds(60), credential.ExpiresAt - credential.RenewAt);

        var shortLived = SpaceCredential.Parse(FakeSpaceNetwork.CreateCredential(key.DidKey, 20), key);
        Assert.Equal(TimeSpan.FromSeconds(10), shortLived.ExpiresAt - shortLived.RenewAt);

        var other = await SpaceKeyPair.GenerateAsync();
        Assert.Throws<SpaceTokenException>(() => SpaceCredential.Parse(FakeSpaceNetwork.CreateCredential(other.DidKey), key));
    }
}
