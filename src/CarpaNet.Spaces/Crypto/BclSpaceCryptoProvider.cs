using System.Security.Cryptography;

namespace CarpaNet.Spaces.Crypto;

internal sealed class BclSpaceCryptoProvider : ISpaceCryptoProvider
{
    public static readonly BclSpaceCryptoProvider Instance = new();

    public Task<P256KeyMaterial> GenerateP256Async()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = key.ExportParameters(includePrivateParameters: true);
        return Task.FromResult(new P256KeyMaterial(Pad(p.D!), Pad(p.Q.X!), Pad(p.Q.Y!)));
    }

    public Task<byte[]> EcdhAsync(P256KeyMaterial key, byte[] peerUncompressed)
    {
        using var self = ECDiffieHellman.Create(PrivateParameters(key));
        using var peer = ECDiffieHellman.Create(PublicParameters(peerUncompressed));
        return Task.FromResult(self.DeriveRawSecretAgreement(peer.PublicKey));
    }

    public Task<byte[]> SignEs256Async(P256KeyMaterial key, byte[] data)
    {
        using var ecdsa = ECDsa.Create(PrivateParameters(key));
        return Task.FromResult(ecdsa.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    public Task<byte[]> HmacSha256Async(byte[] key, byte[] data) => Task.FromResult(HMACSHA256.HashData(key, data));

    public Task<byte[]> HkdfExtractAsync(byte[] salt, byte[] ikm) => Task.FromResult(HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt));

    public Task<byte[]> HkdfExpandAsync(byte[] prk, byte[] info, int length) => Task.FromResult(HKDF.Expand(HashAlgorithmName.SHA256, prk, length, info));

    internal static ECParameters PrivateParameters(P256KeyMaterial key) => new()
    {
        Curve = ECCurve.NamedCurves.nistP256,
        D = key.D,
        Q = new ECPoint { X = key.X, Y = key.Y },
    };

    internal static ECParameters PublicParameters(byte[] uncompressed)
    {
        if (uncompressed.Length != 65 || uncompressed[0] != 0x04)
        {
            throw new ArgumentException("Expected an uncompressed P-256 point.", nameof(uncompressed));
        }

        return new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = uncompressed.AsSpan(1, 32).ToArray(), Y = uncompressed.AsSpan(33, 32).ToArray() },
        };
    }

    private static byte[] Pad(byte[] value)
    {
        if (value.Length == 32)
        {
            return value;
        }

        var result = new byte[32];
        value.CopyTo(result, 32 - value.Length);
        return result;
    }
}
