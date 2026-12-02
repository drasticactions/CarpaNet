using CarpaNet.Spaces.Crypto;
using CarpaNet.Spaces.Internal;

namespace CarpaNet.Spaces;

/// <summary>
/// A P-256 key pair, such as the key a space credential is bound to.
/// </summary>
public sealed class SpaceKeyPair
{
    private SpaceKeyPair(P256KeyMaterial material)
    {
        Material = material;
        PublicKey = material.PublicKeyUncompressed();
        DidKey = P256DidKey.Format(PublicKey);
    }

    /// <summary>
    /// Gets the public key as a <c>did:key</c>.
    /// </summary>
    public string DidKey { get; }

    /// <summary>
    /// Gets the uncompressed public key (<c>0x04 || x || y</c>).
    /// </summary>
    public byte[] PublicKey { get; }

    internal P256KeyMaterial Material { get; }

    /// <summary>
    /// Generates a new key pair.
    /// </summary>
    public static async Task<SpaceKeyPair> GenerateAsync()
    {
        var material = await SpaceCrypto.Provider.GenerateP256Async().ConfigureAwait(false);
        return new SpaceKeyPair(material);
    }

    /// <summary>
    /// Imports a key pair from its private scalar and public coordinates (32 bytes each, big-endian).
    /// </summary>
    public static SpaceKeyPair Import(byte[] d, byte[] x, byte[] y)
    {
        return new SpaceKeyPair(new P256KeyMaterial(d.ToArray(), x.ToArray(), y.ToArray()));
    }

    /// <summary>
    /// Exports the private scalar and public coordinates, e.g. to persist a credential.
    /// </summary>
    public (byte[] D, byte[] X, byte[] Y) Export() => (Material.D.ToArray(), Material.X.ToArray(), Material.Y.ToArray());

    /// <summary>
    /// Signs data with ES256, returning the raw <c>r || s</c> signature.
    /// </summary>
    public Task<byte[]> SignAsync(byte[] data) => SpaceCrypto.Provider.SignEs256Async(Material, data);

    internal Task<byte[]> EcdhAsync(byte[] peerUncompressed) => SpaceCrypto.Provider.EcdhAsync(Material, peerUncompressed);
}
