namespace CarpaNet.Spaces.Http;

// Signs requests authorized by a space credential (ecdsa-p256-sha256)
internal static class SpaceSignature
{
    public const string Label = "sig";
    public const string Alg = "ecdsa-p256-sha256";
    public const string Tag = "atproto-space-credential";
    public const string AudienceHeader = "atproto-space-audience";
    public const string AuthorizationScheme = "Atproto-Space-Credential";

    // A credential use covers the credential and its audience DID, in that order
    public static readonly IReadOnlyList<SfItem> Components = new[]
    {
        new SfItem("authorization"),
        new SfItem(AudienceHeader),
    };

    public static async Task<Dictionary<string, string>> CreateHeadersAsync(string authorization, string audience, SpaceKeyPair key)
    {
        var signatureInput = StructuredFields.SerializeInnerList(
            new SfInnerList(Components, SfParameters.Of(("tag", Tag))));
        var signatureBase = Rfc9421.SignatureBase(Components, new[] { authorization, audience }, signatureInput);
        var signature = await key.SignAsync(signatureBase).ConfigureAwait(false);

        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Authorization"] = authorization,
            [AudienceHeader] = audience,
            ["Signature-Input"] = $"{Label}={signatureInput}",
            ["Signature"] = $"{Label}=:{Convert.ToBase64String(signature)}:",
        };
    }
}
