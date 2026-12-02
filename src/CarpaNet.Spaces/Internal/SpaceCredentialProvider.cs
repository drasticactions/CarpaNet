namespace CarpaNet.Spaces.Internal;

// Obtains, caches and renews the credential for one space
internal sealed class SpaceCredentialProvider
{
    private readonly IATProtoClient _inner;
    private readonly ISpaceBindings _bindings;
    private readonly ATSpaceUri _space;
    private readonly SpaceClientOptions _options;
    private readonly SpaceIdentity _identity;
    private readonly ISpaceCredentialStore _store;
    private readonly object _lock = new();
    private Task<SpaceCredential>? _pending;

    public SpaceCredentialProvider(IATProtoClient inner, ISpaceBindings bindings, ATSpaceUri space, SpaceClientOptions options, SpaceIdentity identity)
    {
        _inner = inner;
        _bindings = bindings;
        _space = space;
        _options = options;
        _identity = identity;
        _store = options.CredentialStore ?? new MemorySpaceCredentialStore();
    }

    private string StoreKey => $"{_space.Value}|{_options.ClientIdentity ?? _inner.AuthenticatedDid ?? "anonymous"}";

    public async Task<SpaceCredential> GetAsync(bool renew, CancellationToken cancellationToken)
    {
        if (!renew)
        {
            var cached = await _store.GetAsync(StoreKey, cancellationToken).ConfigureAwait(false);
            if (cached != null && !cached.NeedsRenewal)
            {
                return cached;
            }
        }

        // Concurrent requests share one mint
        Task<SpaceCredential> task;
        lock (_lock)
        {
            if (_pending == null || _pending.IsCompleted)
            {
                _pending = MintAsync(renew, cancellationToken);
            }

            task = _pending;
        }

        return await task.ConfigureAwait(false);
    }

    private async Task<SpaceCredential> MintAsync(bool renew, CancellationToken cancellationToken)
    {
        // A renewal re-resolves the authority, in case it moved
        var serviceTask = _identity.ResolvePdsAsync(_space.Authority, renew, cancellationToken);
        var delegationTask = GetDelegationTokenAsync(cancellationToken);
        var attestationTask = _options.ClientAttestationProvider?.Invoke(SpaceToken.SpaceHostAudience(_space.Authority), cancellationToken)
            ?? Task.FromResult<string>(null!);
        await Task.WhenAll(serviceTask, delegationTask, attestationTask).ConfigureAwait(false);

        var key = await SpaceKeyPair.GenerateAsync().ConfigureAwait(false);
        var host = _inner.WithRequestOptions(new XrpcRequestOptions { ServiceUrl = serviceTask.Result, DisableProxy = true });

        (string Credential, string? SpaceRev) result;
        try
        {
            result = await _bindings.AuthorizeAsync(host, _space, key.DidKey, delegationTask.Result, attestationTask.Result, cancellationToken).ConfigureAwait(false);
        }
        catch (ATProtoException ex) when (ex.ErrorCode == "SpaceDeleted")
        {
            // Syncers drop a deleted space, credential included
            await _store.RemoveAsync(StoreKey, cancellationToken).ConfigureAwait(false);
            throw;
        }

        var credential = SpaceCredential.Parse(result.Credential, key, result.SpaceRev);
        await _store.SetAsync(StoreKey, credential, cancellationToken).ConfigureAwait(false);
        return credential;
    }

    private Task<string?> GetDelegationTokenAsync(CancellationToken cancellationToken)
    {
        if (_options.DelegationTokenProvider != null)
        {
            return _options.DelegationTokenProvider(_space, cancellationToken);
        }

        return _options.UseSessionDelegation && _inner.IsAuthenticated
            ? _bindings.GetDelegationTokenAsync(_inner, _space, cancellationToken)
            : Task.FromResult<string?>(null);
    }
}
