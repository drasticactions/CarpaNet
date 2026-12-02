using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CarpaNet.Spaces.Internal;

namespace CarpaNet.Spaces;

/// <summary>
/// The kinds of space token.
/// </summary>
public enum SpaceTokenType
{
    /// <summary>A user's authorization for an app to request a space credential (<c>atproto-space-delegation+jwt</c>).</summary>
    Delegation,

    /// <summary>A space authority's grant to read a space (<c>atproto-space-credential+jwt</c>).</summary>
    Credential,

    /// <summary>An OAuth client's proof of identity to a space host (<c>atproto-client-attestation+jwt</c>).</summary>
    ClientAttestation,
}

/// <summary>
/// A parsed space token. Parsing checks structure only, not the signature.
/// </summary>
public sealed class SpaceToken
{
    /// <summary>The <c>typ</c> of a delegation token.</summary>
    public const string DelegationTyp = "atproto-space-delegation+jwt";

    /// <summary>The <c>typ</c> of a space credential.</summary>
    public const string CredentialTyp = "atproto-space-credential+jwt";

    /// <summary>The <c>typ</c> of a client attestation.</summary>
    public const string ClientAttestationTyp = "atproto-client-attestation+jwt";

    /// <summary>Allowed clock skew in seconds.</summary>
    public const int ClockSkewSeconds = 5;

    /// <summary>The maximum lifetime of a space credential in seconds.</summary>
    public const int CredentialMaxAgeSeconds = 3600;

    private SpaceToken(SpaceTokenType type, string alg, string typ, string? kid, string iss, string sub, string? aud, long iat, long exp, string jti, string? cnfKid)
    {
        Type = type;
        Alg = alg;
        Typ = typ;
        Kid = kid;
        Issuer = iss;
        Subject = sub;
        Audience = aud;
        IssuedAt = iat;
        ExpiresAt = exp;
        Id = jti;
        ConfirmationKeyId = cnfKid;
    }

    /// <summary>Gets the token type.</summary>
    public SpaceTokenType Type { get; }

    /// <summary>Gets the signing algorithm.</summary>
    public string Alg { get; }

    /// <summary>Gets the header <c>typ</c>.</summary>
    public string Typ { get; }

    /// <summary>Gets the header <c>kid</c>.</summary>
    public string? Kid { get; }

    /// <summary>Gets the issuer.</summary>
    public string Issuer { get; }

    /// <summary>Gets the subject: the space URI, or the client ID for an attestation.</summary>
    public string Subject { get; }

    /// <summary>Gets the audience.</summary>
    public string? Audience { get; }

    /// <summary>Gets the issue time (Unix seconds).</summary>
    public long IssuedAt { get; }

    /// <summary>Gets the expiry time (Unix seconds).</summary>
    public long ExpiresAt { get; }

    /// <summary>Gets the token ID.</summary>
    public string Id { get; }

    /// <summary>Gets the key the token is bound to (<c>cnf.kid</c>).</summary>
    public string? ConfirmationKeyId { get; }

    /// <summary>
    /// Whether the token has expired, allowing <see cref="ClockSkewSeconds"/> of clock skew.
    /// </summary>
    public bool IsExpired(DateTimeOffset? now = null) =>
        (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds() - ClockSkewSeconds >= ExpiresAt;

    /// <summary>
    /// The audience of a delegation token or client attestation for a space host.
    /// </summary>
    public static string SpaceHostAudience(string spaceDid) => $"{spaceDid}#atproto_pds";

    /// <summary>
    /// Parses a token and checks its structure.
    /// </summary>
    /// <exception cref="SpaceTokenException">The token is malformed or of another type.</exception>
    public static SpaceToken Parse(SpaceTokenType type, string jwt)
    {
        var (typ, kid, requireAud, requireCnf) = Spec(type);
        var parts = jwt?.Split('.') ?? Array.Empty<string>();
        if (parts.Length != 3)
        {
            throw new SpaceTokenException("malformed token: expected 3 parts");
        }

        using var header = DecodePart(parts[0], "header");
        using var payload = DecodePart(parts[1], "payload");
        var h = header.RootElement;
        var p = payload.RootElement;

        var headerTyp = GetString(h, "typ");
        if (headerTyp != typ)
        {
            throw new SpaceTokenException($"wrong token type: expected \"{typ}\", got \"{headerTyp}\"", "BadJwtType");
        }

        var alg = GetString(h, "alg");
        if (string.IsNullOrEmpty(alg))
        {
            throw new SpaceTokenException("missing token \"alg\"");
        }

        var headerKid = GetString(h, "kid");
        if (kid != null && headerKid != kid)
        {
            throw new SpaceTokenException($"wrong token \"kid\": expected \"{kid}\", got \"{headerKid}\"");
        }

        var iss = GetString(p, "iss");
        if (string.IsNullOrEmpty(iss))
        {
            throw new SpaceTokenException("missing token \"iss\"", "BadJwtIss");
        }

        var sub = GetString(p, "sub");
        if (string.IsNullOrEmpty(sub))
        {
            throw new SpaceTokenException("missing token \"sub\"", "BadJwtSub");
        }

        var exp = GetNumber(p, "exp") ?? throw new SpaceTokenException("missing token \"exp\"");
        var aud = GetString(p, "aud");
        if (requireAud && string.IsNullOrEmpty(aud))
        {
            throw new SpaceTokenException("missing token \"aud\"", "BadJwtAudience");
        }

        string? cnfKid = null;
        if (p.TryGetProperty("cnf", out var cnf) && cnf.ValueKind == JsonValueKind.Object)
        {
            cnfKid = GetString(cnf, "kid");
        }

        if (requireCnf && !ATSyntax.IsDid(cnfKid))
        {
            throw new SpaceTokenException("missing token \"cnf.kid\"", "BadJwtCnf");
        }

        var jti = GetString(p, "jti");
        if (string.IsNullOrEmpty(jti))
        {
            throw new SpaceTokenException($"a {type} token requires a \"jti\"");
        }

        var iat = GetNumber(p, "iat");
        if (type == SpaceTokenType.Credential &&
            (iat == null || exp <= iat || exp - iat > CredentialMaxAgeSeconds))
        {
            throw new SpaceTokenException("invalid space credential lifetime");
        }

        if (type == SpaceTokenType.ClientAttestation && iss != sub)
        {
            throw new SpaceTokenException("client attestation \"iss\" and \"sub\" must both be the client_id", "BadJwtIss");
        }

        return new SpaceToken(type, alg!, headerTyp!, headerKid, iss!, sub!, aud, iat ?? 0, exp, jti!, cnfKid);
    }

    /// <summary>
    /// Builds the header and payload JSON of a client attestation, for a signer that sets <c>alg</c> itself.
    /// </summary>
    public static (string HeaderJson, string PayloadJson) BuildClientAttestation(string clientId, string audience, string? kid = null, int expiresInSeconds = 60)
    {
        return (WriteHeader(null, ClientAttestationTyp, kid), WritePayload(clientId, clientId, audience, expiresInSeconds));
    }

    /// <summary>
    /// Creates a client attestation signed with ES256.
    /// </summary>
    public static async Task<string> CreateClientAttestationAsync(string clientId, string audience, SpaceKeyPair key, string? kid = null, int expiresInSeconds = 60)
    {
        var header = WriteHeader("ES256", ClientAttestationTyp, kid);
        var payload = WritePayload(clientId, clientId, audience, expiresInSeconds);
        var signingInput = $"{Bytes.ToBase64Url(Encoding.UTF8.GetBytes(header))}.{Bytes.ToBase64Url(Encoding.UTF8.GetBytes(payload))}";
        var signature = await key.SignAsync(Encoding.UTF8.GetBytes(signingInput)).ConfigureAwait(false);
        return $"{signingInput}.{Bytes.ToBase64Url(signature)}";
    }

    private static (string Typ, string? Kid, bool RequireAud, bool RequireCnf) Spec(SpaceTokenType type) => type switch
    {
        SpaceTokenType.Delegation => (DelegationTyp, "#atproto", true, false),
        SpaceTokenType.Credential => (CredentialTyp, "#atproto", false, true),
        SpaceTokenType.ClientAttestation => (ClientAttestationTyp, null, true, false),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    private static JsonDocument DecodePart(string part, string name)
    {
        try
        {
            return JsonDocument.Parse(Bytes.FromBase64Url(part));
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            throw new SpaceTokenException($"could not parse token {name}: {ex.Message}", "BadJwt", ex);
        }
    }

    private static string? GetString(JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object &&
               element.TryGetProperty(name, out var value) &&
               value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static long? GetNumber(JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object &&
               element.TryGetProperty(name, out var value) &&
               value.ValueKind == JsonValueKind.Number &&
               value.TryGetInt64(out var n)
            ? n
            : null;
    }

    private static string WriteHeader(string? alg, string typ, string? kid)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            if (alg != null)
            {
                writer.WriteString("alg", alg);
            }

            writer.WriteString("typ", typ);
            if (!string.IsNullOrEmpty(kid))
            {
                writer.WriteString("kid", kid);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string WritePayload(string iss, string sub, string aud, int expiresInSeconds)
    {
        var iat = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var jti = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("iss", iss);
            writer.WriteString("sub", sub);
            writer.WriteString("aud", aud);
            writer.WriteNumber("iat", iat);
            writer.WriteNumber("exp", iat + expiresInSeconds);
            writer.WriteString("jti", jti);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
