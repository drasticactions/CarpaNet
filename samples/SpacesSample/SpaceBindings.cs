using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using CarpaNet;
using CarpaNet.Spaces;
using ComAtproto.Space;

namespace SpacesSample;

// The space protocol bound to this project's generated com.atproto.space.* types
public sealed class SpaceBindings : ISpaceBindings
{
    private readonly JsonSerializerOptions _json;

    public SpaceBindings(JsonSerializerOptions json)
    {
        _json = json;
    }

    // Registers for notifications with each credential, when set
    public AuthorizeSpaceSyncNotify? Notify { get; set; }

    public SpaceRoute Route(XrpcRequest request, ATSpaceUri space, string? authenticatedDid)
    {
        if (request.Method != HttpMethod.Get || Param(request, "space") != space.Value)
        {
            return SpaceRoute.Inner;
        }

        var repo = Param(request, "repo");
        switch (request.Nsid)
        {
            // The user's own repo uses the session; other repos go to their host with the credential
            case "com.atproto.space.getRecord":
                return repo == authenticatedDid ? SpaceRoute.Inner : SpaceRoute.WithCredential(repo!, SpaceMacProfile.Record);
            case "com.atproto.space.getLatestCommit":
            case "com.atproto.space.getRepo":
            case "com.atproto.space.listRepoOps":
                return repo == authenticatedDid ? SpaceRoute.Inner : SpaceRoute.WithCredential(repo!, SpaceMacProfile.Commit);
            case "com.atproto.space.listRecords":
            case "com.atproto.space.getBlob":
            case "com.atproto.space.listBlobs":
                return repo == authenticatedDid ? SpaceRoute.Inner : SpaceRoute.WithCredential(repo!);

            // The writer set always takes a credential, from the space host
            case "com.atproto.space.listWriters":
                return SpaceRoute.WithCredential(space.Authority);
            default:
                return SpaceRoute.Inner;
        }
    }

    public async Task<string?> GetDelegationTokenAsync(IATProtoClient userClient, ATSpaceUri space, CancellationToken cancellationToken)
    {
        var output = await userClient.ComAtprotoSpaceGetDelegationTokenAsync(new GetDelegationTokenParameters { Space = space }, cancellationToken);
        return output.Token;
    }

    public async Task<(string Credential, string? SpaceRev)> AuthorizeAsync(
        IATProtoClient hostClient,
        ATSpaceUri space,
        string credentialKey,
        string? delegationToken,
        string? clientAttestation,
        CancellationToken cancellationToken)
    {
        var output = await hostClient.ComAtprotoSpaceAuthorizeSpaceSyncAsync(
            new AuthorizeSpaceSyncInput
            {
                Space = space,
                CredentialKey = credentialKey,
                DelegationToken = delegationToken,
                ClientAttestation = clientAttestation,
                Notify = Notify,
            },
            cancellationToken);
        return (output.Credential, output.SpaceRev);
    }

    public async Task VerifyAsync(SpaceResponse response, CancellationToken cancellationToken)
    {
        switch (response.Request.Nsid)
        {
            case "com.atproto.space.getRecord":
                var record = JsonSerializer.Deserialize(response.Body, TypeInfo<GetRecordOutput>())!;
                await response.VerifyRecordAsync(Param(response.Request, "collection")!, Param(response.Request, "rkey")!, record.Uri.ToString(), record.Cid, record.Value);
                break;
            case "com.atproto.space.getLatestCommit":
                await VerifyCommitAsync(response, JsonSerializer.Deserialize(response.Body, TypeInfo<GetLatestCommitOutput>())!.Commit);
                break;
            case "com.atproto.space.listRepoOps":
                await VerifyCommitAsync(response, JsonSerializer.Deserialize(response.Body, TypeInfo<ListRepoOpsOutput>())!.Commit);
                break;
            case "com.atproto.space.getRepo":
                await response.VerifyRepoArchiveAsync(cancellationToken);
                break;
        }
    }

    private static Task VerifyCommitAsync(SpaceResponse response, DefsCommit commit) =>
        response.VerifyCommitAsync(commit.Ver, commit.Repo.ToString(), commit.Space.ToString(), commit.Rev, commit.Data);

    private JsonTypeInfo<T> TypeInfo<T>() => (JsonTypeInfo<T>)_json.GetTypeInfo(typeof(T));

    private static string? Param(XrpcRequest request, string name) =>
        request.Parameters?.FirstOrDefault(p => p.Key == name).Value;
}
