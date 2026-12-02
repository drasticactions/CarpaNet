using System.Text.Json;
using CarpaNet.Spaces.Http;
using CarpaNet.Spaces.Internal;

namespace CarpaNet.Spaces;

/// <summary>
/// The parts of the space protocol that use lexicon methods. Implement it with the bindings generated for your own
/// <c>com.atproto.space.*</c> lexicons; <see cref="SpaceATProtoClient"/> handles the rest.
/// </summary>
public interface ISpaceBindings
{
    /// <summary>
    /// Decides how a request is sent: through the inner client with the user's session, or to another host with the
    /// space credential (and optionally a MAC request).
    /// </summary>
    SpaceRoute Route(XrpcRequest request, ATSpaceUri space, string? authenticatedDid);

    /// <summary>
    /// Requests a delegation token from the user's PDS, for a space credential. Returns null when none is needed.
    /// </summary>
    /// <param name="userClient">The user's client.</param>
    /// <param name="space">The space.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<string?> GetDelegationTokenAsync(IATProtoClient userClient, ATSpaceUri space, CancellationToken cancellationToken);

    /// <summary>
    /// Exchanges the inputs for a space credential at the space host.
    /// </summary>
    /// <param name="hostClient">A client that sends to the space host, without the user's session.</param>
    /// <param name="space">The space.</param>
    /// <param name="credentialKey">The <c>did:key</c> the credential is bound to.</param>
    /// <param name="delegationToken">The delegation token, if any.</param>
    /// <param name="clientAttestation">The client attestation, if any.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The credential JWT, and the space's revision if it reported one.</returns>
    Task<(string Credential, string? SpaceRev)> AuthorizeAsync(
        IATProtoClient hostClient,
        ATSpaceUri space,
        string credentialKey,
        string? delegationToken,
        string? clientAttestation,
        CancellationToken cancellationToken);

    /// <summary>
    /// Verifies a response that was sent with a MAC request, by reading its body and calling the checks on
    /// <paramref name="response"/>. Throw <see cref="SpaceRepoVerificationException"/> on a mismatch.
    /// </summary>
    Task VerifyAsync(SpaceResponse response, CancellationToken cancellationToken);
}

/// <summary>
/// The MAC a request asks for.
/// </summary>
public enum SpaceMacProfile
{
    /// <summary>A MAC over the response's commit header.</summary>
    Commit,

    /// <summary>A MAC over the response's record header.</summary>
    Record,
}

/// <summary>
/// How a request is sent.
/// </summary>
public readonly struct SpaceRoute
{
    private SpaceRoute(string? audience, SpaceMacProfile? mac)
    {
        Audience = audience;
        Mac = mac;
    }

    /// <summary>Through the inner client, unchanged.</summary>
    public static SpaceRoute Inner => default;

    /// <summary>Gets the DID whose PDS receives the request with the space credential, or null for <see cref="Inner"/>.</summary>
    public string? Audience { get; }

    /// <summary>Gets the MAC the request asks for, if any.</summary>
    public SpaceMacProfile? Mac { get; }

    /// <summary>
    /// To the PDS of <paramref name="audience"/>, with the space credential, optionally asking for a MAC.
    /// </summary>
    public static SpaceRoute WithCredential(string audience, SpaceMacProfile? mac = null) =>
        new(audience ?? throw new ArgumentNullException(nameof(audience)), mac);
}

/// <summary>
/// A response sent with a MAC request, with the checks a binding calls once it has read the body.
/// </summary>
public sealed class SpaceResponse
{
    private readonly Encapsulation _encapsulation;
    private readonly Func<string, string?> _getHeader;

    internal SpaceResponse(XrpcRequest request, ATSpaceUri space, string audience, byte[] body, Encapsulation encapsulation, Func<string, string?> getHeader)
    {
        Request = request;
        Space = space;
        Audience = audience;
        Body = body;
        _encapsulation = encapsulation;
        _getHeader = getHeader;
    }

    /// <summary>Gets the request.</summary>
    public XrpcRequest Request { get; }

    /// <summary>Gets the space.</summary>
    public ATSpaceUri Space { get; }

    /// <summary>Gets the DID whose host answered: the repo for repo reads.</summary>
    public string Audience { get; }

    /// <summary>Gets the body.</summary>
    public byte[] Body { get; }

    /// <summary>
    /// Checks a commit: it must be of a known version, for this space and the audience's repo, and covered by the MAC.
    /// </summary>
    /// <exception cref="SpaceRepoVerificationException">The commit is for another space or repo, or of another version.</exception>
    /// <exception cref="SpaceMacException">The MAC does not match.</exception>
    public Task VerifyCommitAsync(long ver, string repo, string space, string rev, byte[] data)
    {
        if (ver != SpaceRepoArchive.Version)
        {
            throw new SpaceRepoVerificationException($"unsupported commit version: {ver}");
        }

        if (repo != Audience)
        {
            throw new SpaceRepoVerificationException($"commit is for another repo: {repo}");
        }

        if (space != Space.Value)
        {
            throw new SpaceRepoVerificationException($"commit is for another space: {space}");
        }

        return SpaceMac.VerifyCommitAsync(ver, repo, space, rev, data, _encapsulation, _getHeader);
    }

    /// <summary>
    /// Checks a record: it must be the one requested, covered by the MAC, and its value must encode to its CID.
    /// </summary>
    /// <param name="collection">The requested collection.</param>
    /// <param name="recordKey">The requested record key.</param>
    /// <param name="uri">The record URI from the body.</param>
    /// <param name="cid">The record CID from the body.</param>
    /// <param name="value">The record value from the body.</param>
    /// <exception cref="SpaceRepoVerificationException">The record is not the one requested, or its value does not match.</exception>
    /// <exception cref="SpaceMacException">The MAC does not match.</exception>
    public async Task VerifyRecordAsync(string collection, string recordKey, string uri, string cid, JsonElement value)
    {
        var expected = Space.RecordUri(Audience, collection, recordKey);
        if (uri != expected)
        {
            throw new SpaceRepoVerificationException($"record is not the one requested: {uri}");
        }

        if (!new ATCid(cid).IsValid)
        {
            throw new SpaceRepoVerificationException($"invalid record cid: {cid}");
        }

        await SpaceMac.VerifyRecordAsync(uri, cid, _encapsulation, _getHeader).ConfigureAwait(false);
        if (!ValueMatchesCid(value, cid))
        {
            throw new SpaceRepoVerificationException("record value does not match its cid");
        }
    }

    /// <summary>
    /// Checks a repo archive body: its metadata is checked as a commit, and its entries against the metadata.
    /// </summary>
    public async Task VerifyRepoArchiveAsync(CancellationToken cancellationToken = default)
    {
        await using var archive = await SpaceRepoArchive.OpenAsync(new MemoryStream(Body), cancellationToken: cancellationToken).ConfigureAwait(false);
        await VerifyCommitAsync(archive.Ver, archive.Repo, archive.Space, archive.Rev, archive.Data).ConfigureAwait(false);
        await archive.ReadAllAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether a record value (in the JSON data model) encodes to <paramref name="cid"/>.
    /// </summary>
    public static bool ValueMatchesCid(JsonElement value, string cid)
    {
        try
        {
            return Drisl.CidForJson(value).Value == cid;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// Checks a blob against its raw CID.
    /// </summary>
    /// <exception cref="ArgumentException">The CID is not a raw CID.</exception>
    /// <exception cref="SpaceRepoVerificationException">The blob does not match.</exception>
    public static void VerifyBlob(string cid, byte[] bytes)
    {
        var parsed = new ATCid(cid);
        if (!parsed.IsValid || parsed.Multicodec != ATCid.MulticodecRaw)
        {
            throw new ArgumentException($"{cid} is not a raw CID.", nameof(cid));
        }

        if (parsed.MultihashType != ATCid.MultihashSha256 ||
            !System.Security.Cryptography.SHA256.HashData(bytes).AsSpan().SequenceEqual(parsed.Hash))
        {
            throw new SpaceRepoVerificationException($"Blob {cid} failed verification");
        }
    }
}
