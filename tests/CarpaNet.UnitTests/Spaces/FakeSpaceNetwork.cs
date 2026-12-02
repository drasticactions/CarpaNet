using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;
using CarpaNet.Identity;
using CarpaNet.Spaces;
using CarpaNet.Spaces.Http;
using CarpaNet.Spaces.Internal;
using CarpaNet.Spaces.Star;
using CarpaNet.UnitTests.Http;

namespace CarpaNet.UnitTests.Spaces;

// An in-memory atproto network with one space: the user's PDS, another member's PDS and the space host
internal sealed class FakeSpaceNetwork
{
    public const string User = "did:plc:user";
    public const string Member = "did:plc:member";
    public const string Authority = "did:plc:authority";
    public const string Collection = "com.example.post";

    public static readonly Uri UserPds = new("https://pds.user.test");
    public static readonly Uri MemberPds = new("https://pds.member.test");
    public static readonly Uri AuthorityPds = new("https://pds.authority.test");
    public static readonly ATSpaceUri Space = ATSpaceUri.Parse($"at:space/{Authority}/com.example.forum/general");

    private readonly SpaceKeyPair _memberKem;
    private readonly Dictionary<string, JsonElement> _memberRecords = new(StringComparer.Ordinal);

    private FakeSpaceNetwork(SpaceKeyPair memberKem, SpaceKeyPair rotatedKem)
    {
        _memberKem = memberKem;
        RotatedKem = rotatedKem;
        Handler = new RecordingHandler(Respond);
    }

    public RecordingHandler Handler { get; }

    public SpaceKeyPair RotatedKem { get; }

    // The KEM key the member's host uses; the cached DID doc may name an older one
    public SpaceKeyPair HostKem { get; set; } = null!;

    public SpaceKeyPair PublishedKem { get; set; } = null!;

    public int CredentialsIssued { get; private set; }

    public int DelegationTokensIssued { get; private set; }

    public string? LastCredentialKey { get; private set; }

    public string? LastAuthorizeBody { get; private set; }

    public int UnauthorizedResponses { get; set; }

    public bool TamperAlways { get; set; }

    public bool SpaceDeleted { get; set; }

    public string Rev { get; set; } = "3mwcj3b6uak2f";

    public List<(string Rev, string Collection, string Rkey, string? Cid, string? Prev, JsonElement? Value)> Ops { get; } = new();

    public Func<RecordedRequest, HttpResponseMessage?>? Override { get; set; }

    public static async Task<FakeSpaceNetwork> CreateAsync()
    {
        var kem = await SpaceKeyPair.GenerateAsync();
        var rotated = await SpaceKeyPair.GenerateAsync();
        var network = new FakeSpaceNetwork(kem, rotated) { HostKem = kem, PublishedKem = kem };
        network.PutRecord("a", """{"$type":"com.example.post","text":"first"}""");
        network.PutRecord("b", """{"$type":"com.example.post","text":"second","n":2}""");
        return network;
    }

    public void PutRecord(string rkey, string json)
    {
        _memberRecords[$"{Collection}/{rkey}"] = JsonDocument.Parse(json).RootElement.Clone();
    }

    public void RemoveRecord(string rkey) => _memberRecords.Remove($"{Collection}/{rkey}");

    public LtHash MemberRepo()
    {
        var hash = new LtHash();
        foreach (var (path, value) in _memberRecords)
        {
            var (collection, rkey) = SpaceRepoArchive.ParseRecordPath(path);
            hash.AddRecord(collection, rkey, Drisl.CidForJson(value).Value);
        }

        return hash;
    }

    public Commit MemberCommit() => new(1, Member, Space.Value, Rev, MemberRepo().Digest());

    public readonly record struct Commit(long Ver, string Repo, string Space, string Rev, byte[] Data);

    public string CidOf(string rkey) => Drisl.CidForJson(_memberRecords[$"{Collection}/{rkey}"]).Value;

    public async Task<IdentityResolver> CreateResolverAsync()
    {
        var cache = new MemoryIdentityCache();
        await cache.SetDidDocumentAsync(User, DidDoc(User, UserPds, null));
        await cache.SetDidDocumentAsync(Member, DidDoc(Member, MemberPds, _memberKem));
        await cache.SetDidDocumentAsync(Authority, DidDoc(Authority, AuthorityPds, null));
        return new IdentityResolver(new HttpClient(Handler), cache: cache);
    }

    public async Task<ATProtoClient> CreateUserClientAsync()
    {
        var access = XrpcRequestPipelineTests.CreateJwt(User, DateTimeOffset.UtcNow.AddHours(2), "access");
        var refresh = XrpcRequestPipelineTests.CreateJwt(User, DateTimeOffset.UtcNow.AddDays(30), "refresh");
        var options = XrpcRequestPipelineTests.CreateOptions(new HttpClient(Handler));
        options.IdentityResolver = await CreateResolverAsync();
        return ATProtoClient.CreateWithRestoredSession(access, refresh, User, "user.test", UserPds, options);
    }

    public async Task<ATProtoClient> CreateAnonymousClientAsync()
    {
        var options = XrpcRequestPipelineTests.CreateOptions(new HttpClient(Handler));
        options.IdentityResolver = await CreateResolverAsync();
        return ATProtoClient.Create(options);
    }

    public static DidDocument DidDoc(string did, Uri pds, SpaceKeyPair? kem)
    {
        var doc = new DidDocument
        {
            Id = did,
            Service = new List<DidService>
            {
                new() { Id = "#atproto_pds", Type = "AtprotoPersonalDataServer", ServiceEndpoint = pds.ToString().TrimEnd('/') },
            },
        };
        if (kem != null)
        {
            doc.VerificationMethod.Add(new VerificationMethod
            {
                Id = $"{did}#atproto_kem",
                Type = "Multikey",
                Controller = did,
                PublicKeyMultibase = kem.DidKey.Substring("did:key:".Length),
            });
        }

        return doc;
    }

    public static string CreateCredential(string keyId, long lifetime = 600, long issuedAgo = 0)
    {
        var iat = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - issuedAgo;
        var header = """{"alg":"ES256","typ":"atproto-space-credential+jwt","kid":"#atproto"}""";
        var payload = $$$"""{"iss":"{{{Authority}}}","sub":"{{{Space.Value}}}","iat":{{{iat}}},"exp":{{{iat + lifetime}}},"jti":"{{{Guid.NewGuid():N}}}","cnf":{"kid":"{{{keyId}}}"}}""";
        return $"{Bytes.ToBase64Url(Encoding.UTF8.GetBytes(header))}.{Bytes.ToBase64Url(Encoding.UTF8.GetBytes(payload))}.c2ln";
    }

    private HttpResponseMessage Respond(RecordedRequest request)
    {
        var overridden = Override?.Invoke(request);
        if (overridden != null)
        {
            return overridden;
        }

        var nsid = request.Uri.AbsolutePath.StartsWith("/xrpc/", StringComparison.Ordinal) ? request.Uri.AbsolutePath.Substring(6) : null;
        var query = HttpUtility.ParseQueryString(request.Uri.Query);

        if (request.Uri.Host == "plc.directory")
        {
            var did = Uri.UnescapeDataString(request.Uri.AbsolutePath.TrimStart('/'));
            var doc = did switch
            {
                Member => DidDoc(Member, MemberPds, PublishedKem),
                User => DidDoc(User, UserPds, null),
                Authority => DidDoc(Authority, AuthorityPds, null),
                _ => null,
            };
            return doc == null
                ? XrpcRequestPipelineTests.Status(HttpStatusCode.NotFound)
                : XrpcRequestPipelineTests.Json(JsonSerializer.Serialize(doc));
        }

        if (request.Uri.Host == AuthorityPds.Host)
        {
            return nsid switch
            {
                "com.atproto.space.authorizeSpaceSync" => Authorize(request),
                "com.atproto.space.listWriters" => WithCredential(request, Authority, () => XrpcRequestPipelineTests.Json(
                    $$"""{"repos":[{"$type":"com.atproto.space.defs#repoWrite","repo":"{{Member}}","repoRev":"{{Rev}}","data":{"$bytes":"{{Convert.ToBase64String(MemberCommit().Data).TrimEnd('=')}}"},"spaceRev":"3mwcj3b6uak3a"}]}""")),
                _ => XrpcRequestPipelineTests.Status(HttpStatusCode.NotImplemented),
            };
        }

        if (request.Uri.Host == UserPds.Host)
        {
            if (request.Header("Authorization")?.StartsWith("Bearer ", StringComparison.Ordinal) != true)
            {
                return XrpcRequestPipelineTests.Json("""{"error":"AuthRequired"}""", HttpStatusCode.Unauthorized);
            }

            switch (nsid)
            {
                case "com.atproto.space.getDelegationToken":
                    DelegationTokensIssued++;
                    return XrpcRequestPipelineTests.Json("""{"token":"delegation-token"}""");
                case "com.atproto.space.getRecord":
                    return XrpcRequestPipelineTests.Json($$$"""{"uri":"{{{Space.RecordUri(User, query["collection"]!, query["rkey"]!)}}}","cid":"bafyreie5737gdxlw5i64vzichcalba3z2v5n6icifvx5xytvske7mr3hpm","value":{"$type":"com.example.post","text":"mine"}}""");
                default:
                    return XrpcRequestPipelineTests.Json("""{"ok":true}""");
            }
        }

        if (request.Uri.Host == MemberPds.Host)
        {
            return WithCredential(request, Member, () => MemberResponse(nsid, query, request));
        }

        return XrpcRequestPipelineTests.Status(HttpStatusCode.NotFound);
    }

    private HttpResponseMessage Authorize(RecordedRequest request)
    {
        if (SpaceDeleted)
        {
            return XrpcRequestPipelineTests.Json("""{"error":"SpaceDeleted","message":"gone"}""", HttpStatusCode.BadRequest);
        }

        LastAuthorizeBody = Encoding.UTF8.GetString(request.Body!);
        using var body = JsonDocument.Parse(request.Body!);
        LastCredentialKey = body.RootElement.GetProperty("credentialKey").GetString()!;
        CredentialsIssued++;
        return XrpcRequestPipelineTests.Json($$"""{"credential":"{{CreateCredential(LastCredentialKey)}}","spaceRev":"3mwcj3b6uak3a"}""");
    }

    private HttpResponseMessage WithCredential(RecordedRequest request, string audience, Func<HttpResponseMessage> respond)
    {
        var headers = SpaceFixtures.Headers(request.Headers);
        if (UnauthorizedResponses > 0)
        {
            UnauthorizedResponses--;
            return XrpcRequestPipelineTests.Json("""{"error":"InvalidCredential"}""", HttpStatusCode.Unauthorized);
        }

        if (headers(SpaceSignature.AudienceHeader) != audience || LastCredentialKey == null)
        {
            return XrpcRequestPipelineTests.Json("""{"error":"AuthRequired"}""", HttpStatusCode.Unauthorized);
        }

        SpaceSignatureTests.Verify(headers, LastCredentialKey);
        return respond();
    }

    private HttpResponseMessage MemberResponse(string? nsid, System.Collections.Specialized.NameValueCollection query, RecordedRequest request)
    {
        if (query["space"] != Space.Value || query["repo"] != Member)
        {
            return XrpcRequestPipelineTests.Json("""{"error":"RepoNotFound"}""", HttpStatusCode.BadRequest);
        }

        switch (nsid)
        {
            case "com.atproto.space.getRecord":
            {
                var path = $"{query["collection"]}/{query["rkey"]}";
                if (!_memberRecords.TryGetValue(path, out var value))
                {
                    return XrpcRequestPipelineTests.Json("""{"error":"RecordNotFound"}""", HttpStatusCode.BadRequest);
                }

                var uri = Space.RecordUri(Member, query["collection"]!, query["rkey"]!);
                var cid = Drisl.CidForJson(value).Value;
                var response = XrpcRequestPipelineTests.Json(JsonSerializer.Serialize(new Dictionary<string, object> { ["uri"] = uri, ["cid"] = cid, ["value"] = value }));
                return WithMac(response, request, SpaceMac.RecordProfile, mac => SpaceMac.CreateRecordHeadersAsync(uri, cid, mac.Params, mac.Label, mac.Secret));
            }

            case "com.atproto.space.getLatestCommit":
            {
                var commit = MemberCommit();
                var response = XrpcRequestPipelineTests.Json($$"""{"commit":{{CommitJson(commit)}}}""");
                return WithMac(response, request, SpaceMac.CommitProfile, mac => SpaceMac.CreateCommitHeadersAsync(commit.Ver, commit.Repo, commit.Space, commit.Rev, commit.Data, mac.Params, mac.Label, mac.Secret));
            }

            case "com.atproto.space.listRepoOps":
            {
                var commit = MemberCommit();
                var since = query["since"];
                var ops = Ops.Where(o => since == null || string.CompareOrdinal(o.Rev, since) > 0).Select(o =>
                {
                    var entry = new Dictionary<string, object?> { ["rev"] = o.Rev, ["collection"] = o.Collection, ["rkey"] = o.Rkey, ["cid"] = o.Cid, ["prev"] = o.Prev };
                    if (o.Value != null)
                    {
                        entry["value"] = o.Value;
                    }

                    return entry;
                }).ToList();
                var json = $$"""{"ops":{{JsonSerializer.Serialize(ops)}},"commit":{{CommitJson(commit)}}}""";
                return WithMac(XrpcRequestPipelineTests.Json(json), request, SpaceMac.CommitProfile, mac => SpaceMac.CreateCommitHeadersAsync(commit.Ver, commit.Repo, commit.Space, commit.Rev, commit.Data, mac.Params, mac.Label, mac.Secret));
            }

            case "com.atproto.space.getRepo":
            {
                var commit = MemberCommit();
                var meta = Drisl.Encode(JsonDocument.Parse($$$"""{"$type":"atproto-space-repo","ver":1,"repo":"{{{commit.Repo}}}","space":"{{{commit.Space}}}","rev":"{{{commit.Rev}}}","data":{"$bytes":"{{{Convert.ToBase64String(commit.Data).TrimEnd('=')}}}"}}""").RootElement);
                var pairs = _memberRecords
                    .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .Select(kv => new StarPair(Encoding.UTF8.GetBytes(kv.Key), Drisl.Encode(kv.Value)));
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(StarWriter.Write(meta, pairs)) };
                response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/vnd.dasl.star");
                return WithMac(response, request, SpaceMac.CommitProfile, mac => SpaceMac.CreateCommitHeadersAsync(commit.Ver, commit.Repo, commit.Space, commit.Rev, commit.Data, mac.Params, mac.Label, mac.Secret));
            }

            case "com.atproto.space.listRecords":
            {
                var records = _memberRecords.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => new Dictionary<string, object>
                {
                    ["uri"] = Space.RecordUri(Member, kv.Key.Split('/')[0], kv.Key.Split('/')[1]),
                    ["collection"] = kv.Key.Split('/')[0],
                    ["rkey"] = kv.Key.Split('/')[1],
                    ["cid"] = Drisl.CidForJson(kv.Value).Value,
                    ["value"] = kv.Value,
                });
                return XrpcRequestPipelineTests.Json($$"""{"records":{{JsonSerializer.Serialize(records)}}}""");
            }

            default:
                return XrpcRequestPipelineTests.Status(HttpStatusCode.NotImplemented);
        }
    }

    private HttpResponseMessage WithMac(HttpResponseMessage response, RecordedRequest request, string profile, Func<(string Params, string Label, byte[] Secret), Task<Dictionary<string, string>>> create)
    {
        var acceptSignature = request.Header("Accept-Signature");
        if (acceptSignature == null)
        {
            return response;
        }

        var requests = StructuredFields.ParseDictionary(acceptSignature);
        var (label, list) = Rfc9421.MembersWithTag(requests, profile).Single();
        var keyShare = list.Parameters.GetString("keyid")!;
        var secret = SpaceKem.DecapsulateAsync(HostKem, keyShare).GetAwaiter().GetResult();
        if (TamperAlways)
        {
            secret = new byte[32];
        }

        var headers = create((StructuredFields.SerializeInnerList(list), label, secret)).GetAwaiter().GetResult();
        foreach (var (name, value) in headers)
        {
            response.Headers.TryAddWithoutValidation(name, value);
        }

        return response;
    }

    private static string CommitJson(Commit commit) =>
        $$$"""{"ver":{{{commit.Ver}}},"repo":"{{{commit.Repo}}}","space":"{{{commit.Space}}}","rev":"{{{commit.Rev}}}","data":{"$bytes":"{{{Convert.ToBase64String(commit.Data).TrimEnd('=')}}}"}}""";
}
