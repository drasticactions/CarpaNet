using CarpaNet.Identity;

namespace CarpaNet.Spaces;

/// <summary>
/// Provides the delegation token exchanged for a space credential. Returns null for spaces with public read access.
/// </summary>
public delegate Task<string?> DelegationTokenProvider(ATSpaceUri space, CancellationToken cancellationToken);

/// <summary>
/// Provides a client attestation addressed to a space host (<paramref name="audience"/>), for spaces that only grant
/// access to specific apps.
/// </summary>
public delegate Task<string> ClientAttestationProvider(string audience, CancellationToken cancellationToken);

/// <summary>
/// Provides the registration for notifications of updates to a space, sent with every credential request.
/// Returns null not to register.
/// </summary>
public delegate Task<NotifyRegistration?> NotifyRegistrationProvider(ATSpaceUri space, CancellationToken cancellationToken);

/// <summary>
/// Where, and with what token, the space host notifies a syncer of updates
/// (with <c>com.atproto.space.notifySpaceUpdate</c>).
/// </summary>
public sealed class NotifyRegistration
{
    /// <summary>
    /// Creates a registration.
    /// </summary>
    public NotifyRegistration(string endpoint, string token)
    {
        Endpoint = endpoint;
        Token = token;
    }

    /// <summary>Gets the base HTTPS URL notification methods are called against.</summary>
    public string Endpoint { get; }

    /// <summary>Gets the opaque token sent with each notification. Keep it the same across credentials.</summary>
    public string Token { get; }
}

/// <summary>
/// Options for <see cref="SpaceATProtoClient"/>.
/// </summary>
public sealed class SpaceClientOptions
{
    /// <summary>
    /// Gets or sets the delegation token provider. When null and the client is authenticated, tokens are
    /// requested from the user's PDS. Set <see cref="UseSessionDelegation"/> to false to send none.
    /// </summary>
    public DelegationTokenProvider? DelegationTokenProvider { get; set; }

    /// <summary>
    /// Gets or sets whether to request delegation tokens with the user's session when no provider is set. Default true.
    /// </summary>
    public bool UseSessionDelegation { get; set; } = true;

    /// <summary>
    /// Gets or sets the client attestation provider.
    /// </summary>
    public ClientAttestationProvider? ClientAttestationProvider { get; set; }

    /// <summary>
    /// Gets or sets the notification registration provider.
    /// </summary>
    public NotifyRegistrationProvider? NotifyRegistrationProvider { get; set; }

    /// <summary>
    /// Gets or sets the credential store. Defaults to a new <see cref="MemorySpaceCredentialStore"/>.
    /// </summary>
    public ISpaceCredentialStore? CredentialStore { get; set; }

    /// <summary>
    /// Gets or sets the identity of this client in the credential store, e.g. the user DID or a service name.
    /// Defaults to the authenticated DID, or <c>anonymous</c>.
    /// </summary>
    public string? ClientIdentity { get; set; }

    /// <summary>
    /// Gets or sets the identity resolver used to find PDS endpoints and KEM keys. Defaults to the inner client's.
    /// </summary>
    public IdentityResolver? IdentityResolver { get; set; }
}
