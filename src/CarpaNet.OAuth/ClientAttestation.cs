using System;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace CarpaNet.OAuth.Crypto;

/// <summary>
/// Creates client attestations: a confidential client's proof of identity to a space host, for spaces that only grant
/// access to specific apps.
/// </summary>
public static class ClientAttestation
{
    /// <summary>
    /// The JWT <c>typ</c> of a client attestation.
    /// </summary>
    public const string Type = "atproto-client-attestation+jwt";

    /// <summary>
    /// The audience of an attestation for the space host of <paramref name="spaceAuthority"/>.
    /// </summary>
    public static string SpaceHostAudience(string spaceAuthority) => $"{spaceAuthority}#atproto_pds";

    /// <summary>
    /// Creates a client attestation signed with a key from the client's JWKS.
    /// </summary>
    /// <param name="clientId">The client ID.</param>
    /// <param name="audience">The space host, e.g. from <see cref="SpaceHostAudience(string)"/>.</param>
    /// <param name="keyPair">The signing key, published in the client's JWKS.</param>
    /// <param name="keyId">The key's <c>kid</c> in the JWKS.</param>
    /// <param name="expiresInSeconds">The lifetime (default 60 seconds).</param>
    public static async Task<string> CreateAsync(string clientId, string audience, DPoPKeyPair keyPair, string? keyId = null, int expiresInSeconds = 60)
    {
        if (string.IsNullOrEmpty(clientId))
        {
            throw new ArgumentException("Client ID is required.", nameof(clientId));
        }

        if (string.IsNullOrEmpty(audience))
        {
            throw new ArgumentException("Audience is required.", nameof(audience));
        }

        var now = DateTimeOffset.UtcNow;
        var header = new JwtHeader
        {
            Alg = keyPair.Algorithm,
            Typ = Type,
            Kid = string.IsNullOrEmpty(keyId) ? null : keyId,
        };
        var payload = new ClientAssertionPayload
        {
            Iss = clientId,
            Sub = clientId,
            Aud = audience,
            Jti = Pkce.GenerateNonce(16),
            Iat = now.ToUnixTimeSeconds(),
            Exp = now.AddSeconds(expiresInSeconds).ToUnixTimeSeconds(),
        };

        var headerBase64 = Pkce.Base64UrlEncode(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(header, OAuthJsonContext.Default.JwtHeader)));
        var payloadBase64 = Pkce.Base64UrlEncode(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, OAuthJsonContext.Default.ClientAssertionPayload)));
        var signingInput = $"{headerBase64}.{payloadBase64}";
        var signature = await keyPair.SignDataAsync(Encoding.UTF8.GetBytes(signingInput)).ConfigureAwait(false);
        return $"{signingInput}.{Pkce.Base64UrlEncode(signature)}";
    }
}
