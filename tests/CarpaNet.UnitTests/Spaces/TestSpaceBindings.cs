using System.Net.Http;
using System.Text;
using System.Text.Json;
using CarpaNet.Http;
using CarpaNet.Spaces;

namespace CarpaNet.UnitTests.Spaces;

// Bindings over raw JSON, standing in for a project's generated types
internal sealed class TestSpaceBindings : ISpaceBindings
{
    public SpaceRoute Route(XrpcRequest request, ATSpaceUri space, string? authenticatedDid)
    {
        if (request.Method != HttpMethod.Get ||
            !request.Nsid.StartsWith("com.atproto.space.", StringComparison.Ordinal) ||
            request.Nsid is "com.atproto.space.getDelegationToken" or "com.atproto.space.listSpaces" ||
            Param(request, "space") != space.Value)
        {
            return SpaceRoute.Inner;
        }

        var repo = Param(request, "repo");
        if (repo != null)
        {
            if (repo == authenticatedDid)
            {
                return SpaceRoute.Inner;
            }

            return request.Nsid switch
            {
                "com.atproto.space.getRecord" => SpaceRoute.WithCredential(repo, SpaceMacProfile.Record),
                "com.atproto.space.getLatestCommit" or "com.atproto.space.getRepo" or "com.atproto.space.listRepoOps" => SpaceRoute.WithCredential(repo, SpaceMacProfile.Commit),
                _ => SpaceRoute.WithCredential(repo),
            };
        }

        return request.Nsid == "com.atproto.space.listWriters" || authenticatedDid == null
            ? SpaceRoute.WithCredential(space.Authority)
            : SpaceRoute.Inner;
    }

    public async Task<string?> GetDelegationTokenAsync(IATProtoClient userClient, ATSpaceUri space, CancellationToken cancellationToken)
    {
        var output = await userClient.GetAsync<JsonElement>("com.atproto.space.getDelegationToken", new[] { new KeyValuePair<string, string>("space", space.Value) }, cancellationToken);
        return output.GetProperty("token").GetString();
    }

    public async Task<(string Credential, string? SpaceRev)> AuthorizeAsync(IATProtoClient hostClient, ATSpaceUri space, string credentialKey, string? delegationToken, string? clientAttestation, CancellationToken cancellationToken)
    {
        var input = new Dictionary<string, object?> { ["space"] = space.Value, ["credentialKey"] = credentialKey };
        if (delegationToken != null)
        {
            input["delegationToken"] = delegationToken;
        }

        if (clientAttestation != null)
        {
            input["clientAttestation"] = clientAttestation;
        }

        if (Notify != null)
        {
            input["notify"] = new Dictionary<string, string> { ["endpoint"] = Notify.Value.Endpoint, ["token"] = Notify.Value.Token };
        }

        var request = new XrpcRequest(HttpMethod.Post, "com.atproto.space.authorizeSpaceSync")
        {
            Body = XrpcBody.FromBytes(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(input)), "application/json"),
        };
        using var response = await ((IXrpcRequestClient)hostClient).SendXrpcAsync(request, cancellationToken);
        var output = await XrpcHttpHandler.ProcessResponseAsync<JsonElement>(response, TestHelpers.CreateJsonOptions(), cancellationToken: cancellationToken);
        return (output.GetProperty("credential").GetString()!, output.TryGetProperty("spaceRev", out var rev) ? rev.GetString() : null);
    }

    public (string Endpoint, string Token)? Notify { get; set; }

    public async Task VerifyAsync(SpaceResponse response, CancellationToken cancellationToken)
    {
        switch (response.Request.Nsid)
        {
            case "com.atproto.space.getRecord":
                using (var doc = JsonDocument.Parse(response.Body))
                {
                    var r = doc.RootElement;
                    await response.VerifyRecordAsync(
                        Param(response.Request, "collection")!,
                        Param(response.Request, "rkey")!,
                        r.GetProperty("uri").GetString()!,
                        r.GetProperty("cid").GetString()!,
                        r.GetProperty("value"));
                }

                break;
            case "com.atproto.space.getLatestCommit":
            case "com.atproto.space.listRepoOps":
                using (var doc = JsonDocument.Parse(response.Body))
                {
                    var c = doc.RootElement.GetProperty("commit");
                    await response.VerifyCommitAsync(
                        c.GetProperty("ver").GetInt64(),
                        c.GetProperty("repo").GetString()!,
                        c.GetProperty("space").GetString()!,
                        c.GetProperty("rev").GetString()!,
                        FromBase64(c.GetProperty("data").GetProperty("$bytes").GetString()!));
                }

                break;
            case "com.atproto.space.getRepo":
                await response.VerifyRepoArchiveAsync(cancellationToken);
                break;
        }
    }

    // atproto writes $bytes without padding
    private static byte[] FromBase64(string value) =>
        Convert.FromBase64String(value.PadRight(value.Length + ((4 - (value.Length % 4)) % 4), '='));

    private static string? Param(XrpcRequest request, string name) =>
        request.Parameters?.FirstOrDefault(p => p.Key == name).Value;
}
