using System.Net.Http;
using System.Text.Json;
using CarpaNet.Http;

namespace CarpaNet.Spaces.Internal;

// Obtains, caches and renews the credential for one space
internal sealed class SpaceCredentialProvider
{
    private const string AuthorizeSpaceSync = "com.atproto.space.authorizeSpaceSync";
    private const string GetDelegationToken = "com.atproto.space.getDelegationToken";

    private readonly IXrpcRequestClient _xrpc;
    private readonly IATProtoClient _inner;
    private readonly ATSpaceUri _space;
    private readonly SpaceClientOptions _options;
    private readonly SpaceIdentity _identity;
    private readonly ISpaceCredentialStore _store;
    private readonly object _lock = new();
    private Task<SpaceCredential>? _pending;

    public SpaceCredentialProvider(IATProtoClient inner, IXrpcRequestClient xrpc, ATSpaceUri space, SpaceClientOptions options, SpaceIdentity identity)
    {
        _inner = inner;
        _xrpc = xrpc;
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
        try
        {
            // A renewal re-resolves the authority, in case it moved
            var serviceTask = _identity.ResolvePdsAsync(_space.Authority, renew, cancellationToken);
            var delegationTask = GetDelegationTokenAsync(cancellationToken);
            var attestationTask = _options.ClientAttestationProvider?.Invoke(SpaceToken.SpaceHostAudience(_space.Authority), cancellationToken)
                ?? Task.FromResult<string>(null!);
            var notifyTask = _options.NotifyRegistrationProvider?.Invoke(_space, cancellationToken)
                ?? Task.FromResult<NotifyRegistration?>(null);
            await Task.WhenAll(serviceTask, delegationTask, attestationTask, notifyTask).ConfigureAwait(false);

            var key = await SpaceKeyPair.GenerateAsync().ConfigureAwait(false);
            var body = AuthorizeBody(key.DidKey, delegationTask.Result, attestationTask.Result, notifyTask.Result);

            var request = new XrpcRequest(HttpMethod.Post, AuthorizeSpaceSync)
            {
                Body = XrpcBody.FromBytes(body, "application/json"),
                Options = new XrpcRequestOptions { ServiceUrl = serviceTask.Result, DisableProxy = true },
            };

            using var response = await _xrpc.SendXrpcAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                try
                {
                    await XrpcHttpHandler.ThrowForErrorResponseAsync(response, cancellationToken: cancellationToken).ConfigureAwait(false);
                }
                catch (ATProtoException ex) when (ex.ErrorCode == "SpaceDeleted")
                {
                    // Syncers drop a deleted space, credential included
                    await _store.RemoveAsync(StoreKey, cancellationToken).ConfigureAwait(false);
                    throw;
                }
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            string token;
            string? spaceRev = null;
            using (var doc = JsonDocument.Parse(bytes))
            {
                var root = doc.RootElement;
                token = root.TryGetProperty("credential", out var c) && c.ValueKind == JsonValueKind.String
                    ? c.GetString()!
                    : throw new SpaceTokenException("authorizeSpaceSync returned no credential");
                if (root.TryGetProperty("spaceRev", out var rev) && rev.ValueKind == JsonValueKind.String)
                {
                    spaceRev = rev.GetString();
                }
            }

            var credential = SpaceCredential.Parse(token, key, spaceRev);
            await _store.SetAsync(StoreKey, credential, cancellationToken).ConfigureAwait(false);
            return credential;
        }
        catch (JsonException ex)
        {
            throw new SpaceTokenException("authorizeSpaceSync returned malformed JSON", "BadJwt", ex);
        }
    }

    private async Task<string?> GetDelegationTokenAsync(CancellationToken cancellationToken)
    {
        if (_options.DelegationTokenProvider != null)
        {
            return await _options.DelegationTokenProvider(_space, cancellationToken).ConfigureAwait(false);
        }

        if (!_options.UseSessionDelegation || !_inner.IsAuthenticated)
        {
            return null;
        }

        var request = new XrpcRequest(HttpMethod.Get, GetDelegationToken)
        {
            Parameters = new[] { new KeyValuePair<string, string>("space", _space.Value) },
            Options = new XrpcRequestOptions { DisableProxy = true },
        };
        using var response = await _xrpc.SendXrpcAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            await XrpcHttpHandler.ThrowForErrorResponseAsync(response, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(bytes);
        return doc.RootElement.TryGetProperty("token", out var token) && token.ValueKind == JsonValueKind.String
            ? token.GetString()
            : throw new SpaceTokenException("getDelegationToken returned no token");
    }

    private byte[] AuthorizeBody(string credentialKey, string? delegationToken, string? clientAttestation, NotifyRegistration? notify)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("space", _space.Value);
            writer.WriteString("credentialKey", credentialKey);
            if (delegationToken != null)
            {
                writer.WriteString("delegationToken", delegationToken);
            }

            if (clientAttestation != null)
            {
                writer.WriteString("clientAttestation", clientAttestation);
            }

            if (notify != null)
            {
                writer.WriteStartObject("notify");
                writer.WriteString("endpoint", notify.Endpoint);
                writer.WriteString("token", notify.Token);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        return stream.ToArray();
    }
}
