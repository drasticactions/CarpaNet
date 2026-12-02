using CarpaNet.Spaces.Crypto;
using CarpaNet.Spaces.Internal;

namespace CarpaNet.Spaces.Http;

// Commits and records are authenticated with an hmac-sha256 HTTP message signature keyed by the KEM secret
internal static class SpaceMac
{
    public const string CommitProfile = "atproto-space-commit";
    public const string RecordProfile = "atproto-space-record";
    public const string Alg = "hmac-sha256";
    public const string Label = "mac";

    // The header each profile's MAC covers
    public static string CoveredHeader(string profile) => profile;

    // A MAC covers its profile's header, flagged sf
    public static IReadOnlyList<SfItem> Components(string profile) => new[]
    {
        new SfItem(CoveredHeader(profile), SfParameters.Of(("sf", true))),
    };

    // e.g. mac=("atproto-space-commit";sf);keyid="did:key:zDna...";tag="atproto-space-commit"
    public static string FormatRequest(string profile, string keyShare)
    {
        var parameters = SfParameters.Of(("keyid", keyShare), ("tag", profile));
        return $"{Label}={StructuredFields.SerializeInnerList(new SfInnerList(Components(profile), parameters))}";
    }

    public static async Task VerifyCommitAsync(long ver, string repo, string space, string rev, byte[] data, Encapsulation encapsulation, Func<string, string?> getHeader)
    {
        var fields = await VerifyAsync(CommitProfile, encapsulation, getHeader).ConfigureAwait(false);
        var headerData = BareItem(fields, "data") as byte[];
        var matches =
            BareItem(fields, "ver") is long headerVer && headerVer == ver &&
            BareItem(fields, "repo") as string == repo &&
            BareItem(fields, "space") as string == space &&
            BareItem(fields, "rev") as string == rev &&
            headerData != null && headerData.AsSpan().SequenceEqual(data);
        if (!matches)
        {
            throw new SpaceMacException("commit does not match its MAC");
        }
    }

    public static async Task VerifyRecordAsync(string uri, string cid, Encapsulation encapsulation, Func<string, string?> getHeader)
    {
        var fields = await VerifyAsync(RecordProfile, encapsulation, getHeader).ConfigureAwait(false);
        if (BareItem(fields, "uri") as string != uri || BareItem(fields, "cid") as string != cid)
        {
            throw new SpaceMacException("record does not match its MAC");
        }
    }

    // Host side; used by tests
    public static Task<Dictionary<string, string>> CreateCommitHeadersAsync(long ver, string repo, string space, string rev, byte[] data, string requestedSignatureParams, string label, byte[] sharedSecret)
    {
        var header = new SfDictionary();
        header.Set("ver", new SfItem(ver));
        header.Set("repo", new SfItem(repo));
        header.Set("space", new SfItem(space));
        header.Set("rev", new SfItem(rev));
        header.Set("data", new SfItem(data));
        return CreateHeadersAsync(CommitProfile, StructuredFields.SerializeDictionary(header), requestedSignatureParams, label, sharedSecret);
    }

    // Host side; used by tests
    public static Task<Dictionary<string, string>> CreateRecordHeadersAsync(string uri, string cid, string requestedSignatureParams, string label, byte[] sharedSecret)
    {
        var header = new SfDictionary();
        header.Set("uri", new SfItem(uri));
        header.Set("cid", new SfItem(cid));
        return CreateHeadersAsync(RecordProfile, StructuredFields.SerializeDictionary(header), requestedSignatureParams, label, sharedSecret);
    }

    private static async Task<Dictionary<string, string>> CreateHeadersAsync(string profile, string coveredHeader, string signatureParams, string label, byte[] sharedSecret)
    {
        var signatureBase = Rfc9421.SignatureBase(Components(profile), new[] { coveredHeader }, signatureParams);
        var mac = await SpaceCrypto.Provider.HmacSha256Async(sharedSecret, signatureBase).ConfigureAwait(false);
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [CoveredHeader(profile)] = coveredHeader,
            ["Signature-Input"] = $"{label}={signatureParams}",
            ["Signature"] = $"{label}=:{Convert.ToBase64String(mac)}:",
        };
    }

    // Checks the MAC for a profile and returns the fields of the header it covers
    private static async Task<SfDictionary> VerifyAsync(string profile, Encapsulation encapsulation, Func<string, string?> getHeader)
    {
        var components = Components(profile);
        var (signatureParams, signature) = Rfc9421.FindSignature(
            getHeader("signature-input"),
            getHeader("signature"),
            new Rfc9421.Requirements(profile, components, Alg, encapsulation.KeyShare),
            m => new SpaceMacException(m));

        var header = CoveredHeader(profile);
        var value = getHeader(header) ?? throw new SpaceMacException($"missing or malformed {header} header");
        SfDictionary fields;
        try
        {
            fields = StructuredFields.ParseDictionary(value);
        }
        catch (FormatException)
        {
            throw new SpaceMacException($"malformed {header} header");
        }

        // The sf flag covers the header as re-serialized from its parsed form
        var signatureBase = Rfc9421.SignatureBase(components, new[] { StructuredFields.SerializeDictionary(fields) }, signatureParams);
        var expected = await SpaceCrypto.Provider.HmacSha256Async(encapsulation.SharedSecret, signatureBase).ConfigureAwait(false);
        if (!Bytes.TimingSafeEqual(expected, signature))
        {
            throw new SpaceMacException("MAC does not match");
        }

        return fields;
    }

    private static object? BareItem(SfDictionary fields, string key)
    {
        return fields.TryGet(key, out var member) && member is SfItem item ? item.Value : null;
    }
}
