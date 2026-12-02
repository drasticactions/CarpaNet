namespace CarpaNet.Spaces.Crypto;

// P-256 private key material (big-endian, 32 bytes each)
internal sealed class P256KeyMaterial
{
    public P256KeyMaterial(byte[] d, byte[] x, byte[] y)
    {
        if (d.Length != 32 || x.Length != 32 || y.Length != 32)
        {
            throw new ArgumentException("P-256 key components must be 32 bytes.");
        }

        D = d;
        X = x;
        Y = y;
    }

    public byte[] D { get; }

    public byte[] X { get; }

    public byte[] Y { get; }

    public byte[] PublicKeyUncompressed()
    {
        var result = new byte[65];
        result[0] = 0x04;
        X.CopyTo(result, 1);
        Y.CopyTo(result, 33);
        return result;
    }
}

// Async-only so that the browser provider can use WebCrypto
internal interface ISpaceCryptoProvider
{
    Task<P256KeyMaterial> GenerateP256Async();

    // Returns the raw x-coordinate of the shared point
    Task<byte[]> EcdhAsync(P256KeyMaterial key, byte[] peerUncompressed);

    // Returns the raw r || s signature
    Task<byte[]> SignEs256Async(P256KeyMaterial key, byte[] data);

    Task<byte[]> HmacSha256Async(byte[] key, byte[] data);

    Task<byte[]> HkdfExtractAsync(byte[] salt, byte[] ikm);

    Task<byte[]> HkdfExpandAsync(byte[] prk, byte[] info, int length);
}

internal static class SpaceCrypto
{
    private static ISpaceCryptoProvider? _override;

    public static ISpaceCryptoProvider Provider =>
        _override ??
#if BROWSER
        BrowserSpaceCryptoProvider.Instance;
#else
        BclSpaceCryptoProvider.Instance;
#endif

    // Test hook
    internal static IDisposable Use(ISpaceCryptoProvider provider)
    {
        var previous = _override;
        _override = provider;
        return new Restore(() => _override = previous);
    }

    // HKDF (RFC 5869) built on HMAC, for providers without separate extract and expand
    public static async Task<byte[]> HkdfExtractWithHmacAsync(ISpaceCryptoProvider provider, byte[] salt, byte[] ikm)
    {
        // An empty salt is the same as HashLen zeros
        return await provider.HmacSha256Async(salt.Length == 0 ? new byte[32] : salt, ikm).ConfigureAwait(false);
    }

    public static async Task<byte[]> HkdfExpandWithHmacAsync(ISpaceCryptoProvider provider, byte[] prk, byte[] info, int length)
    {
        if (length <= 0 || length > 255 * 32)
        {
            throw new ArgumentOutOfRangeException(nameof(length));
        }

        var result = new byte[length];
        var previous = Array.Empty<byte>();
        var offset = 0;
        for (var i = 1; offset < length; i++)
        {
            var input = new byte[previous.Length + info.Length + 1];
            previous.CopyTo(input, 0);
            info.CopyTo(input, previous.Length);
            input[input.Length - 1] = (byte)i;
            previous = await provider.HmacSha256Async(prk, input).ConfigureAwait(false);
            var count = Math.Min(previous.Length, length - offset);
            Buffer.BlockCopy(previous, 0, result, offset, count);
            offset += count;
        }

        return result;
    }

    private sealed class Restore : IDisposable
    {
        private readonly Action _action;

        public Restore(Action action) => _action = action;

        public void Dispose() => _action();
    }
}
