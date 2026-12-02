# Spaces

Spaces hold atproto data with an access perimeter: personal data, gated content, private groups. Requires the `CarpaNet.Spaces` package.

A space is identified by `at:space/{authority}/{type}/{skey}`. Each account that writes to a space keeps its own repo in it, on its own PDS. To read other members' repos, a client exchanges a delegation token for a space credential at the space host (the authority's PDS). It signs each request with the key the credential is bound to, and checks each response against a MAC from the repo's host.

## What the package does and does not contain

`CarpaNet.Spaces` contains no lexicon types. You add the `com.atproto.space.*` lexicons to your project, and the source generator creates the types and methods. A lexicon update needs only a rebuild.

The package contains:

- `SpaceATProtoClient`: a client for one space. It obtains and renews the credential, signs requests, asks for and checks MACs, and retries once on a rejected credential or a failed check.
- Protocol pieces that have no lexicon: `LtHash` and `SpaceSetHash`, `SpaceRepoArchive` (STAR repo archives), `SpaceToken`, `SpaceKeyPair`, `SpaceCredential` and its stores.
- `ISpaceBindings`: the interface you implement with your generated types, for the parts of the protocol that call lexicon methods.

The source generator also emits a descriptor for each space type (`"type": "space"`), and adds `ISpaceRecord<TSpace>` to each record type that the space type declares.

## Add the lexicons

```xml
<ItemGroup>
  <ProjectReference Include="CarpaNet.Spaces" />
  <LexiconFiles Include="lexicons\*.json" />  <!-- your space type and record lexicons -->
  <LexiconResolve Include="com.atproto.space.getDelegationToken" />
  <LexiconResolve Include="com.atproto.space.authorizeSpaceSync" />
  <LexiconResolve Include="com.atproto.space.createSpace" />
  <LexiconResolve Include="com.atproto.space.createRecord" />
  <LexiconResolve Include="com.atproto.space.getRecord" />
  <LexiconResolve Include="com.atproto.space.getRepo" />
  <LexiconResolve Include="com.atproto.space.listWriters" />
  <LexiconResolve Include="com.atproto.memberspace.putMembers" />
</ItemGroup>
```

A space type lexicon:

```json
{
  "lexicon": 1,
  "id": "com.example.spaces.forum",
  "defs": {
    "main": { "type": "space", "key": "any", "collections": ["com.example.spaces.thread"] }
  }
}
```

This generates `ComExample.Spaces.ForumSpace` (an `ISpaceType`). `ComExample.Spaces.Thread` then implements `ISpaceRecord<ForumSpace>`, so you can restrict generic code to the collections the space type declares.

## Implement the bindings

`ISpaceBindings` has four members:

| Member | What it does |
|--------|--------------|
| `Route` | Decides whether a request goes through the user's session, or to another host with the credential. It also says which MAC to ask for. |
| `GetDelegationTokenAsync` | Calls `getDelegationToken` with the user's client. |
| `AuthorizeAsync` | Calls `authorizeSpaceSync` at the space host. Add a notification registration here if you need one. |
| `VerifyAsync` | Reads a MAC'd response body with your types and calls the checks on `SpaceResponse`. |

```csharp
public async Task VerifyAsync(SpaceResponse response, CancellationToken cancellationToken)
{
    switch (response.Request.Nsid)
    {
        case "com.atproto.space.getRecord":
            var record = JsonSerializer.Deserialize(response.Body, TypeInfo<GetRecordOutput>())!;
            await response.VerifyRecordAsync(collection, rkey, record.Uri.ToString(), record.Cid, record.Value);
            break;
        case "com.atproto.space.getLatestCommit":
            var c = JsonSerializer.Deserialize(response.Body, TypeInfo<GetLatestCommitOutput>())!.Commit;
            await response.VerifyCommitAsync(c.Ver, c.Repo.ToString(), c.Space.ToString(), c.Rev, c.Data);
            break;
        case "com.atproto.space.getRepo":
            await response.VerifyRepoArchiveAsync(cancellationToken);
            break;
    }
}
```

`samples/SpacesSample/SpaceBindings.cs` is a complete implementation.

## Use a space

```csharp
var created = await client.ComAtprotoSpaceCreateSpaceAsync(new CreateSpaceInput
{
    SpaceType = ForumSpace.Nsid,
    Policy = new ComAtproto.Memberspace.Policy(),
});

using var space = new SpaceATProtoClient(client, created.Space, new SpaceBindings(jsonOptions));

// Generated methods work unchanged. A read of another member's repo goes to that member's PDS with the
// space credential, and the response is verified before it is deserialized.
var record = await space.ComAtprotoSpaceGetRecordAsync(new GetRecordParameters
{
    Space = created.Space,
    Repo = new ATDid(memberDid),
    Collection = Thread.RecordType,
    Rkey = rkey,
});

// A whole repo, checked against its commit
var star = await space.ComAtprotoSpaceGetRepoAsync(new GetRepoParameters { Space = created.Space, Repo = new ATDid(memberDid) });
await using var archive = await SpaceRepoArchive.OpenAsync(new MemoryStream(star));
foreach (var entry in await archive.ReadAllAsync())
{
    Console.WriteLine($"{entry.Collection}/{entry.RecordKey}");
}
```

A failed check throws `SpaceRepoVerificationException`. XRPC errors such as `SpaceNotFound`, `AppNotAuthorized` and `SpaceDeleted` throw `ATProtoException` with that error code.

## Sync services

A sync service reads spaces without a user session. Give `SpaceATProtoClient` an unauthenticated client, and get delegation tokens from wherever your users' sessions are:

```csharp
var options = new SpaceClientOptions
{
    DelegationTokenProvider = (space, ct) => app.IssueDelegationTokenAsync(space, ct),
    ClientAttestationProvider = (audience, ct) => ClientAttestation.CreateAsync(clientId, audience, clientKey, keyId),
};
using var reader = new SpaceATProtoClient(publicClient, spaceUri, bindings, options);
```

To keep a copy of a repo, keep an `LtHash` of its records with `SpaceSetHash.AddRecord` and `RemoveRecord`, and compare it with a verified commit's `data` using `SpaceSetHash.Matches`.

## OAuth scopes

Access to spaces is granted with `space:` scopes:

```csharp
var scopes = new ScopeSet()
    .AddAtproto()
    .AddSpace("com.example.spaces.forum", authority: "*");   // read, and write the declared collections

scopes.MatchesSpace("com.example.spaces.forum", authorityDid, "general", SpaceActions.Read);
```

## Browser (WebAssembly)

`CarpaNet.Spaces` targets `net10.0-browser` and `net11.0-browser`, and uses WebCrypto for P-256, ECDH and HMAC there. `tests/CarpaNet.Spaces.WasmSmoke/run.sh` runs the crypto checks under Node.
