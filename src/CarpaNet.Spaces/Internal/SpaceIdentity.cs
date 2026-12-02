using CarpaNet.Identity;

namespace CarpaNet.Spaces.Internal;

// Resolves the PDS and #atproto_kem key of a DID
internal sealed class SpaceIdentity
{
    private readonly IdentityResolver _resolver;

    public SpaceIdentity(IdentityResolver resolver)
    {
        _resolver = resolver;
    }

    public async Task<Uri> ResolvePdsAsync(string did, bool skipCache, CancellationToken cancellationToken)
    {
        var doc = await _resolver.ResolveDidAsync(did, skipCache, cancellationToken).ConfigureAwait(false);
        var endpoint = doc.PdsEndpoint;
        if (string.IsNullOrEmpty(endpoint) || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
        {
            throw new IdentityResolutionException($"No PDS endpoint for {did}");
        }

        return uri;
    }

    // A document without a KEM key is resolved again, as the key may have been added since it was cached
    public async Task<string> ResolveKemKeyAsync(string did, bool skipCache, CancellationToken cancellationToken)
    {
        var doc = await _resolver.ResolveDidAsync(did, skipCache, cancellationToken).ConfigureAwait(false);
        var key = KemKey(doc);
        if (key != null)
        {
            return key;
        }

        if (!skipCache)
        {
            return await ResolveKemKeyAsync(did, true, cancellationToken).ConfigureAwait(false);
        }

        throw new SpaceKemException($"No #atproto_kem key for {did}");
    }

    private static string? KemKey(DidDocument doc)
    {
        foreach (var vm in doc.VerificationMethod)
        {
            if (vm.Id != null &&
                (vm.Id.EndsWith("#atproto_kem", StringComparison.Ordinal)) &&
                !string.IsNullOrEmpty(vm.PublicKeyMultibase))
            {
                return P256DidKey.FormatMultibase(vm.PublicKeyMultibase!);
            }
        }

        return null;
    }
}
