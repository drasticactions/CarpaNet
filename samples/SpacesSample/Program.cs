using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using CarpaNet;
using CarpaNet.Identity;
using CarpaNet.Spaces;
using ComAtproto.Memberspace;
using ComAtproto.Space;
using ComExample.Spaces;
using SpacesSample;
using Thread = ComExample.Spaces.Thread;

// Defaults target a local atproto dev-env (pnpm dev-env)
var pds = new Uri(Arg("--pds") ?? "http://localhost:2583");
var plc = Arg("--plc") ?? "http://localhost:2582";
var handle = Arg("--handle") ?? "alice.test";
var password = Arg("--password") ?? "hunter2";
var memberHandle = Arg("--member") ?? "bob.test";
var memberPassword = Arg("--member-password") ?? "hunter2";
var keep = args.Contains("--keep");
var notifyPort = int.Parse(Arg("--notify-port") ?? "2599");

using var resolver = new IdentityResolver(new HttpClient(), plcDirectoryUrl: plc);
var bindings = new SpaceBindings(ATProtoClientFactory.CreateJsonOptions());

using var alice = ATProtoClientFactory.CreateSessionClient(identityResolver: resolver);
await alice.LoginAsync(handle, password, pds);
Console.WriteLine($"Logged in as {alice.AuthenticatedDid}");

// Create a memberspace of the example forum type
var created = await alice.ComAtprotoSpaceCreateSpaceAsync(new CreateSpaceInput
{
    SpaceType = ForumSpace.Nsid,
    Policy = new Policy(),
});
var space = created.Space;
Console.WriteLine($"Created {space}");

try
{
    // Add a member with read and write access
    using var bob = ATProtoClientFactory.CreateSessionClient(identityResolver: resolver);
    await bob.LoginAsync(memberHandle, memberPassword, pds);
    await alice.ComAtprotoMemberspacePutMembersAsync(new PutMembersInput
    {
        Space = space,
        Members = new List<DefsMember> { new() { Did = new ATDid(bob.AuthenticatedDid!), Read = true, Write = true } },
    });
    Console.WriteLine($"Added {bob.AuthenticatedDid} as a member");

    // Each account writes a thread to its own repo in the space
    using var aliceSpace = new SpaceATProtoClient(alice, space, bindings);
    using var bobSpace = new SpaceATProtoClient(bob, space, bindings);
    await CreateThreadAsync(aliceSpace, "Hello from alice");
    var bobThread = await CreateThreadAsync(bobSpace, "Hello from bob");

    // The writer set, from the space host
    var writers = await aliceSpace.ComAtprotoSpaceListWritersAsync(new ListWritersParameters { Space = space });
    foreach (var writer in writers.Repos)
    {
        if (writer is DefsRepoWrite w)
        {
            Console.WriteLine($"Writer {w.Repo} at {w.RepoRev}");
        }
    }

    // Alice reads bob's record: routed to bob's PDS with the space credential, verified against its MAC
    var rkey = bobThread.Uri.ToString().Split('/').Last();
    var record = await aliceSpace.ComAtprotoSpaceGetRecordAsync(new GetRecordParameters
    {
        Space = space,
        Repo = new ATDid(bob.AuthenticatedDid!),
        Collection = Thread.RecordType,
        Rkey = rkey,
    });
    var thread = record.Value.Deserialize(TypeInfo<Thread>(alice));
    Console.WriteLine($"Verified record {record.Uri}: {thread?.Title}");

    // Bob's whole repo, verified against its commit
    var star = await aliceSpace.ComAtprotoSpaceGetRepoAsync(new GetRepoParameters { Space = space, Repo = new ATDid(bob.AuthenticatedDid!) });
    await using var archive = await SpaceRepoArchive.OpenAsync(new MemoryStream(star));
    var entries = await archive.ReadAllAsync();
    Console.WriteLine($"Verified repo of {archive.Repo} at {archive.Rev}: {entries.Count} record(s)");

    // List each writer's threads (listed records are not covered by a MAC)
    foreach (var did in new[] { alice.AuthenticatedDid!, bob.AuthenticatedDid! })
    {
        var listed = await aliceSpace.ComAtprotoSpaceListRecordsAsync(new ListRecordsParameters
        {
            Space = space,
            Repo = new ATDid(did),
            Collection = Thread.RecordType,
        });
        foreach (var r in listed.Records)
        {
            Console.WriteLine($"Listed {did}/{r.Collection}/{r.Rkey}: {r.Value?.Deserialize(TypeInfo<Thread>(alice))?.Title}");
        }
    }

    // A sync service: no session of its own, delegation tokens from the user, notified of updates
    using var endpoint = new NotifyEndpoint(notifyPort, "sync-token", ATProtoClientFactory.CreateJsonOptions());
    var syncBindings = new SpaceBindings(ATProtoClientFactory.CreateJsonOptions())
    {
        Notify = new AuthorizeSpaceSyncNotify { Endpoint = endpoint.Url, Token = "sync-token" },
    };
    using var anonymous = ATProtoClientFactory.CreateClient(identityResolver: resolver);
    using var syncer = new SpaceATProtoClient(anonymous, space, syncBindings, new SpaceClientOptions
    {
        DelegationTokenProvider = (s, ct) => bindings.GetDelegationTokenAsync(alice, s, ct),
    });
    var credential = await syncer.AuthorizeAsync();
    Console.WriteLine($"Sync service registered for notifications at space revision {credential.SpaceRev}");

    await CreateThreadAsync(bobSpace, "A later thread from bob");
    var update = await endpoint.NextUpdateAsync(TimeSpan.FromSeconds(30));
    Console.WriteLine(update is DefsRepoWrite write
        ? $"Notified: {write.Repo} advanced to {write.RepoRev}"
        : $"Notified: {update.GetType().Name}");
}
finally
{
    if (!keep)
    {
        await alice.ComAtprotoSpaceDeleteSpaceAsync(new DeleteSpaceInput { Space = space });
        Console.WriteLine($"Deleted {space}");
    }
}

async Task<CreateRecordOutput> CreateThreadAsync(SpaceATProtoClient client, string title)
{
    var thread = new Thread { Title = title, CreatedAt = DateTimeOffset.UtcNow };
    var output = await client.ComAtprotoSpaceCreateRecordAsync(new CreateRecordInput
    {
        Space = client.Space,
        Repo = new ATDid(client.AuthenticatedDid!),
        Collection = Thread.RecordType,
        Record = JsonSerializer.SerializeToElement(thread, TypeInfo<Thread>(client)),
    });
    Console.WriteLine($"Created {output.Uri}");
    return output;
}

static JsonTypeInfo<T> TypeInfo<T>(IATProtoClient client) =>
    (JsonTypeInfo<T>)((IXrpcRequestClient)client).JsonOptions.GetTypeInfo(typeof(T));

string? Arg(string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}
