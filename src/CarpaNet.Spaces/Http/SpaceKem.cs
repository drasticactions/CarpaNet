using CarpaNet.Spaces.Crypto;
using CarpaNet.Spaces.Internal;

namespace CarpaNet.Spaces.Http;

// The syncer's key share and the per-request secret it derives
internal sealed class Encapsulation
{
    public Encapsulation(string keyShare, byte[] sharedSecret)
    {
        KeyShare = keyShare;
        SharedSecret = sharedSecret;
    }

    // HPKE's enc as a did:key, sent as the keyid of the MAC request
    public string KeyShare { get; }

    public byte[] SharedSecret { get; }
}

// HPKE secret export (RFC 9180 §6.2) with DHKEM(P-256, HKDF-SHA256), HKDF-SHA256 and the export-only AEAD
internal static class SpaceKem
{
    private static readonly byte[] Info = Bytes.Utf8("atproto-mac");
    private static readonly byte[] HpkeVersion = Bytes.Utf8("HPKE-v1");
    private static readonly byte[] KemId = Bytes.Concat(Bytes.Utf8("KEM"), Bytes.UInt16BE(0x0010));
    private static readonly byte[] SuiteId = Bytes.Concat(Bytes.Utf8("HPKE"), Bytes.UInt16BE(0x0010), Bytes.UInt16BE(0x0001), Bytes.UInt16BE(0xffff));
    private static readonly byte[] ModeBase = { 0x00 };
    private static readonly byte[] Empty = Array.Empty<byte>();

    // Syncer side: a fresh ephemeral key per request, against the author's #atproto_kem key
    public static async Task<Encapsulation> EncapsulateAsync(string authorKemKey, SpaceKeyPair? ephemeral = null)
    {
        var authorKey = KeyBytes(authorKemKey);
        ephemeral ??= await SpaceKeyPair.GenerateAsync().ConfigureAwait(false);
        var dh = await ephemeral.EcdhAsync(authorKey).ConfigureAwait(false);
        var secret = await DeriveSharedSecretAsync(dh, ephemeral.PublicKey, authorKey).ConfigureAwait(false);
        return new Encapsulation(ephemeral.DidKey, secret);
    }

    // Repo host side
    public static async Task<byte[]> DecapsulateAsync(SpaceKeyPair authorKem, string keyShare)
    {
        var enc = KeyBytes(keyShare);
        var dh = await authorKem.EcdhAsync(enc).ConfigureAwait(false);
        return await DeriveSharedSecretAsync(dh, enc, authorKem.PublicKey).ConfigureAwait(false);
    }

    // SetupBaseS followed by an export with an empty exporter context
    private static async Task<byte[]> DeriveSharedSecretAsync(byte[] dh, byte[] enc, byte[] authorKey)
    {
        var crypto = SpaceCrypto.Provider;

        var eaePrk = await LabeledExtractAsync(crypto, KemId, Empty, "eae_prk", dh).ConfigureAwait(false);
        var kemSecret = await LabeledExpandAsync(crypto, KemId, eaePrk, "shared_secret", Bytes.Concat(enc, authorKey), 32).ConfigureAwait(false);

        var pskIdHash = await LabeledExtractAsync(crypto, SuiteId, Empty, "psk_id_hash", Empty).ConfigureAwait(false);
        var infoHash = await LabeledExtractAsync(crypto, SuiteId, Empty, "info_hash", Info).ConfigureAwait(false);
        var context = Bytes.Concat(ModeBase, pskIdHash, infoHash);
        var secret = await LabeledExtractAsync(crypto, SuiteId, kemSecret, "secret", Empty).ConfigureAwait(false);
        var exporterSecret = await LabeledExpandAsync(crypto, SuiteId, secret, "exp", context, 32).ConfigureAwait(false);

        return await LabeledExpandAsync(crypto, SuiteId, exporterSecret, "sec", Empty, 32).ConfigureAwait(false);
    }

    private static Task<byte[]> LabeledExtractAsync(ISpaceCryptoProvider crypto, byte[] id, byte[] salt, string label, byte[] ikm)
    {
        return crypto.HkdfExtractAsync(salt, Bytes.Concat(HpkeVersion, id, Bytes.Utf8(label), ikm));
    }

    private static Task<byte[]> LabeledExpandAsync(ISpaceCryptoProvider crypto, byte[] id, byte[] prk, string label, byte[] info, int length)
    {
        return crypto.HkdfExpandAsync(prk, Bytes.Concat(Bytes.UInt16BE(length), HpkeVersion, id, Bytes.Utf8(label), info), length);
    }

    // HPKE encodes keys uncompressed, though did:key uses the compressed form
    private static byte[] KeyBytes(string didKey)
    {
        return P256DidKey.TryParse(didKey, out var key)
            ? key
            : throw new SpaceKemException("KEM key must be a P-256 did:key");
    }
}
