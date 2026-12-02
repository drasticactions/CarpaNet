using System.Text.Json;
using CarpaNet.Spaces.Internal;

namespace CarpaNet.Spaces.Crypto;

// WebCrypto provider; HKDF is built on HMAC since WebCrypto cannot run extract and expand separately
internal sealed class BrowserSpaceCryptoProvider : ISpaceCryptoProvider
{
    public static readonly BrowserSpaceCryptoProvider Instance = new();

    public async Task<P256KeyMaterial> GenerateP256Async()
    {
        await BrowserSpaceCryptoInterop.EnsureInitializedAsync().ConfigureAwait(false);
        var json = await BrowserSpaceCryptoInterop.GenerateKeyAsync().ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        return new P256KeyMaterial(
            Bytes.FromBase64Url(root.GetProperty("d").GetString()!),
            Bytes.FromBase64Url(root.GetProperty("x").GetString()!),
            Bytes.FromBase64Url(root.GetProperty("y").GetString()!));
    }

    public async Task<byte[]> EcdhAsync(P256KeyMaterial key, byte[] peerUncompressed)
    {
        if (peerUncompressed.Length != 65 || peerUncompressed[0] != 0x04)
        {
            throw new ArgumentException("Expected an uncompressed P-256 point.", nameof(peerUncompressed));
        }

        await BrowserSpaceCryptoInterop.EnsureInitializedAsync().ConfigureAwait(false);
        var result = await BrowserSpaceCryptoInterop.EcdhAsync(
            Bytes.ToBase64Url(key.X),
            Bytes.ToBase64Url(key.Y),
            Bytes.ToBase64Url(key.D),
            Bytes.ToBase64Url(peerUncompressed.AsSpan(1, 32)),
            Bytes.ToBase64Url(peerUncompressed.AsSpan(33, 32))).ConfigureAwait(false);
        return Convert.FromBase64String(result);
    }

    public async Task<byte[]> SignEs256Async(P256KeyMaterial key, byte[] data)
    {
        await BrowserSpaceCryptoInterop.EnsureInitializedAsync().ConfigureAwait(false);
        var result = await BrowserSpaceCryptoInterop.SignEs256Async(
            Bytes.ToBase64Url(key.X),
            Bytes.ToBase64Url(key.Y),
            Bytes.ToBase64Url(key.D),
            Convert.ToBase64String(data)).ConfigureAwait(false);
        return Convert.FromBase64String(result);
    }

    public async Task<byte[]> HmacSha256Async(byte[] key, byte[] data)
    {
        await BrowserSpaceCryptoInterop.EnsureInitializedAsync().ConfigureAwait(false);
        var result = await BrowserSpaceCryptoInterop.HmacSha256Async(
            Convert.ToBase64String(key),
            Convert.ToBase64String(data)).ConfigureAwait(false);
        return Convert.FromBase64String(result);
    }

    public Task<byte[]> HkdfExtractAsync(byte[] salt, byte[] ikm) => SpaceCrypto.HkdfExtractWithHmacAsync(this, salt, ikm);

    public Task<byte[]> HkdfExpandAsync(byte[] prk, byte[] info, int length) => SpaceCrypto.HkdfExpandWithHmacAsync(this, prk, info, length);
}
