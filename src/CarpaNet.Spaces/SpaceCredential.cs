using CarpaNet.Spaces.Http;

namespace CarpaNet.Spaces;

/// <summary>
/// A space credential together with the key it is bound to (its <c>cnf.kid</c>).
/// </summary>
public sealed class SpaceCredential
{
    // Renew this long before expiry, capped at half the lifetime
    private const long RenewalMarginSeconds = 60;

    private readonly Dictionary<string, Task<Dictionary<string, string>>> _headers = new(StringComparer.Ordinal);
    private readonly object _lock = new();

    private SpaceCredential(string token, SpaceKeyPair key, SpaceToken parsed, string? spaceRev)
    {
        Token = token;
        Key = key;
        SpaceRev = spaceRev;
        ExpiresAt = DateTimeOffset.FromUnixTimeSeconds(parsed.ExpiresAt);
        var margin = Math.Min(RenewalMarginSeconds, (parsed.ExpiresAt - parsed.IssuedAt) / 2);
        RenewAt = DateTimeOffset.FromUnixTimeSeconds(parsed.ExpiresAt - margin);
    }

    /// <summary>Gets the credential JWT.</summary>
    public string Token { get; }

    /// <summary>Gets the key the credential is bound to.</summary>
    public SpaceKeyPair Key { get; }

    /// <summary>
    /// Gets the space revision when the credential was issued, or null before the space's first update.
    /// A syncer that last saw an earlier revision has missed updates.
    /// </summary>
    public string? SpaceRev { get; }

    /// <summary>Gets when the credential expires.</summary>
    public DateTimeOffset ExpiresAt { get; }

    /// <summary>Gets when the credential should be renewed.</summary>
    public DateTimeOffset RenewAt { get; }

    /// <summary>Gets whether the credential should be renewed now.</summary>
    public bool NeedsRenewal => DateTimeOffset.UtcNow >= RenewAt;

    /// <summary>
    /// Parses a credential and checks that it is bound to <paramref name="key"/>.
    /// </summary>
    /// <exception cref="SpaceTokenException">The token is not an unexpired space credential bound to the key.</exception>
    public static SpaceCredential Parse(string token, SpaceKeyPair key, string? spaceRev = null)
    {
        var parsed = SpaceToken.Parse(SpaceTokenType.Credential, token);
        if (parsed.IsExpired())
        {
            throw new SpaceTokenException("token expired", "JwtExpired");
        }

        if (parsed.ConfirmationKeyId != key.DidKey)
        {
            throw new SpaceTokenException("space credential is not bound to the requested key", "BadJwtCnf");
        }

        return new SpaceCredential(token, key, parsed, spaceRev);
    }

    // The signature covers only the credential and audience, so headers are reused per audience
    internal Task<Dictionary<string, string>> HeadersAsync(string audience)
    {
        lock (_lock)
        {
            if (_headers.TryGetValue(audience, out var existing) && !existing.IsFaulted && !existing.IsCanceled)
            {
                return existing;
            }

            var task = SpaceSignature.CreateHeadersAsync($"{SpaceSignature.AuthorizationScheme} {Token}", audience, Key);
            _headers[audience] = task;
            return task;
        }
    }
}

/// <summary>
/// Stores space credentials, keyed by space URI and client identity.
/// </summary>
/// <remarks>
/// A credential grants read access to a space: a persistent store must protect it like a session.
/// </remarks>
public interface ISpaceCredentialStore
{
    /// <summary>Gets a credential, or null.</summary>
    Task<SpaceCredential?> GetAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Stores a credential.</summary>
    Task SetAsync(string key, SpaceCredential credential, CancellationToken cancellationToken = default);

    /// <summary>Removes a credential.</summary>
    Task RemoveAsync(string key, CancellationToken cancellationToken = default);
}

/// <summary>
/// An in-memory <see cref="ISpaceCredentialStore"/>.
/// </summary>
public sealed class MemorySpaceCredentialStore : ISpaceCredentialStore
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SpaceCredential> _credentials = new(StringComparer.Ordinal);

    /// <inheritdoc/>
    public Task<SpaceCredential?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        if (_credentials.TryGetValue(key, out var credential) && credential.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            _credentials.TryRemove(key, out _);
            credential = null;
        }

        return Task.FromResult(credential);
    }

    /// <inheritdoc/>
    public Task SetAsync(string key, SpaceCredential credential, CancellationToken cancellationToken = default)
    {
        _credentials[key] = credential;
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        _credentials.TryRemove(key, out _);
        return Task.CompletedTask;
    }
}
