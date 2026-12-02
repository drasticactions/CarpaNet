using System.Text.Json;
using CarpaNet.Identity;
using CarpaNet.Spaces;
using CarpaNet.UnitTests.Http;
using Xunit;

namespace CarpaNet.UnitTests.Spaces;

// Runs against an atproto dev-env with spaces enabled when CARPANET_SPACES_DEVENV is set to its PDS URL
public sealed class DevEnvFactAttribute : FactAttribute
{
    public DevEnvFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CARPANET_SPACES_DEVENV")))
        {
            Skip = "Set CARPANET_SPACES_DEVENV to a dev-env PDS URL to run.";
        }
    }
}

public class SpaceDevEnvTests
{
    private static string Env(string name, string fallback) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : fallback;

    private static IEnumerable<KeyValuePair<string, string>> Params(params (string Key, string Value)[] values) =>
        values.Select(v => new KeyValuePair<string, string>(v.Key, v.Value)).ToList();

    private static async Task<ATProtoClient> LoginAsync(IdentityResolver resolver, string handle, string password)
    {
        var options = XrpcRequestPipelineTests.CreateOptions(new HttpClient());
        options.IdentityResolver = resolver;
        var client = ATProtoClient.Create(options);
        await client.LoginAsync(handle, password, new Uri(Env("CARPANET_SPACES_DEVENV", "http://localhost:2583")));
        return client;
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    // A procedure with no output body
    private static async Task CallAsync(ATProtoClient client, string nsid, string json)
    {
        var request = new XrpcRequest(HttpMethod.Post, nsid) { Body = XrpcBody.FromBytes(System.Text.Encoding.UTF8.GetBytes(json), "application/json") };
        using var response = await client.SendXrpcAsync(request);
        if (!response.IsSuccessStatusCode)
        {
            await CarpaNet.Http.XrpcHttpHandler.ThrowForErrorResponseAsync(response);
        }
    }

    [DevEnvFact]
    public async Task MemberspaceRoundTrip()
    {
        using var resolver = new IdentityResolver(new HttpClient(), plcDirectoryUrl: Env("CARPANET_SPACES_DEVENV_PLC", "http://localhost:2582"));
        using var alice = await LoginAsync(resolver, Env("CARPANET_SPACES_DEVENV_USER", "alice.test"), Env("CARPANET_SPACES_DEVENV_PASSWORD", "hunter2"));
        using var bob = await LoginAsync(resolver, Env("CARPANET_SPACES_DEVENV_MEMBER", "bob.test"), Env("CARPANET_SPACES_DEVENV_PASSWORD", "hunter2"));

        var created = await alice.PostAsync<JsonElement, JsonElement>(
            "com.atproto.space.createSpace",
            Json("""{"spaceType":"com.example.forum","policy":{"$type":"com.atproto.memberspace.policy"}}"""));
        var space = ATSpaceUri.Parse(created.GetProperty("space").GetString()!);

        try
        {
            await CallAsync(
                alice,
                "com.atproto.memberspace.putMembers",
                ($$"""{"space":"{{space}}","members":[{"did":"{{bob.AuthenticatedDid}}","read":true,"write":true}]}"""));

            var bindings = new TestSpaceBindings();
            using var aliceSpace = new SpaceATProtoClient(alice, space, bindings);
            using var bobSpace = new SpaceATProtoClient(bob, space, bindings);

            async Task<string> WriteAsync(SpaceATProtoClient client, string text)
            {
                var output = await client.PostAsync<JsonElement, JsonElement>(
                    "com.atproto.space.createRecord",
                    Json($$$"""{"space":"{{{space}}}","repo":"{{{client.AuthenticatedDid}}}","collection":"com.example.post","record":{"$type":"com.example.post","text":"{{{text}}}"}}"""));
                return output.GetProperty("uri").GetString()!.Split('/').Last();
            }

            await WriteAsync(aliceSpace, "from alice");
            var rkey = await WriteAsync(bobSpace, "from bob");

            // Verified read of another member's record
            var record = await aliceSpace.GetAsync<JsonElement>("com.atproto.space.getRecord", Params(("space", space.Value), ("repo", bob.AuthenticatedDid!), ("collection", "com.example.post"), ("rkey", rkey)));
            Assert.Equal("from bob", record.GetProperty("value").GetProperty("text").GetString());

            // Every writer's repo, verified
            var writers = await aliceSpace.GetAsync<JsonElement>("com.atproto.space.listWriters", Params(("space", space.Value)));
            var repos = writers.GetProperty("repos").EnumerateArray().Select(r => r.GetProperty("repo").GetString()!).ToList();
            Assert.Contains(bob.AuthenticatedDid, repos);
            foreach (var repo in repos.Where(r => r != alice.AuthenticatedDid))
            {
                var star = await aliceSpace.QueryBytesAsync("com.atproto.space.getRepo", Params(("space", space.Value), ("repo", repo)), null);
                await using var archive = await SpaceRepoArchive.OpenAsync(new MemoryStream(star));
                Assert.NotEmpty(await archive.ReadAllAsync());
            }

            // Incremental sync: the ops since a known revision, under a verified commit
            var commit = await aliceSpace.GetAsync<JsonElement>("com.atproto.space.getLatestCommit", Params(("space", space.Value), ("repo", bob.AuthenticatedDid!)));
            var since = commit.GetProperty("commit").GetProperty("rev").GetString()!;
            await WriteAsync(bobSpace, "later");
            var ops = await aliceSpace.GetAsync<JsonElement>("com.atproto.space.listRepoOps", Params(("space", space.Value), ("repo", bob.AuthenticatedDid!), ("since", since)));
            Assert.Single(ops.GetProperty("ops").EnumerateArray());

            var credential = await bobSpace.AuthorizeAsync(renew: true);
            Assert.NotNull(credential.SpaceRev);
        }
        finally
        {
            await CallAsync(alice, "com.atproto.space.deleteSpace", $$"""{"space":"{{space}}"}""");
        }
    }

    [DevEnvFact]
    public async Task NotificationRegistration()
    {
        using var resolver = new IdentityResolver(new HttpClient(), plcDirectoryUrl: Env("CARPANET_SPACES_DEVENV_PLC", "http://localhost:2582"));
        using var alice = await LoginAsync(resolver, Env("CARPANET_SPACES_DEVENV_USER", "alice.test"), Env("CARPANET_SPACES_DEVENV_PASSWORD", "hunter2"));

        var created = await alice.PostAsync<JsonElement, JsonElement>(
            "com.atproto.space.createSpace",
            Json("""{"spaceType":"com.example.forum","policy":{"$type":"com.atproto.memberspace.policy"}}"""));
        var space = ATSpaceUri.Parse(created.GetProperty("space").GetString()!);

        var port = 2598;
        using var listener = new System.Net.HttpListener();
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
        var notified = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirmed = false;
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                System.Net.HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync();
                }
                catch
                {
                    return;
                }

                using var doc = await JsonDocument.ParseAsync(context.Request.InputStream);
                if (context.Request.Url!.AbsolutePath.EndsWith("confirmRegistration") && doc.RootElement.GetProperty("token").GetString() == "test-token")
                {
                    confirmed = true;
                    var body = System.Text.Encoding.UTF8.GetBytes($$"""{"challenge":"{{doc.RootElement.GetProperty("challenge").GetString()}}"}""");
                    context.Response.ContentType = "application/json";
                    await context.Response.OutputStream.WriteAsync(body);
                }
                else if (context.Request.Url!.AbsolutePath.EndsWith("notifySpaceUpdate"))
                {
                    notified.TrySetResult(doc.RootElement.GetProperty("update").Clone());
                }

                context.Response.Close();
            }
        });

        try
        {
            using var anonymous = ATProtoClient.Create(XrpcRequestPipelineTests.CreateOptions(new HttpClient()));
            var bindings = new TestSpaceBindings { Notify = ($"http://localhost:{port}", "test-token") };
            using var syncer = new SpaceATProtoClient(anonymous, space, bindings, new SpaceClientOptions
            {
                IdentityResolver = resolver,
                DelegationTokenProvider = (s, ct) => bindings.GetDelegationTokenAsync(alice, s, ct),
            });
            await syncer.AuthorizeAsync();
            Assert.True(confirmed);

            await alice.PostAsync<JsonElement, JsonElement>(
                "com.atproto.space.createRecord",
                Json($$$"""{"space":"{{{space}}}","repo":"{{{alice.AuthenticatedDid}}}","collection":"com.example.post","record":{"$type":"com.example.post","text":"x"}}"""));

            var update = await notified.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal("com.atproto.space.defs#repoWrite", update.GetProperty("$type").GetString());
            Assert.Equal(alice.AuthenticatedDid, update.GetProperty("repo").GetString());
        }
        finally
        {
            listener.Close();
            await CallAsync(alice, "com.atproto.space.deleteSpace", $$"""{"space":"{{space}}"}""");
        }
    }
}
