using System.Numerics;

namespace CarpaNet.Spaces.Internal;

// P-256 did:key encoding: multibase base58btc over the p256-pub multicodec and a compressed point
internal static class P256DidKey
{
    public const string Prefix = "did:key:";

    private static readonly byte[] Multicodec = { 0x80, 0x24 };

    private static readonly BigInteger P = BigInteger.Parse("115792089210356248762697446949407573530086143415290314195533631308867097853951");
    private static readonly BigInteger B = BigInteger.Parse("041058363725152142129326129780047268409114441015993725554835256314039467401291");

    public static bool IsP256DidKey(string? value)
    {
        return TryParse(value, out _);
    }

    public static string Format(ReadOnlySpan<byte> uncompressed)
    {
        var compressed = Compress(uncompressed);
        var bytes = new byte[Multicodec.Length + compressed.Length];
        Multicodec.CopyTo(bytes, 0);
        compressed.CopyTo(bytes, Multicodec.Length);
        return Prefix + "z" + Base58Btc.Encode(bytes);
    }

    public static string FormatMultibase(string multibase) => Prefix + multibase;

    // Returns the uncompressed point (0x04 || x || y)
    public static bool TryParse(string? value, out byte[] uncompressed)
    {
        uncompressed = Array.Empty<byte>();
        if (value == null || !value.StartsWith(Prefix + "z", StringComparison.Ordinal))
        {
            return false;
        }

        byte[] bytes;
        try
        {
            bytes = Base58Btc.Decode(value.Substring(Prefix.Length + 1));
        }
        catch (FormatException)
        {
            return false;
        }

        if (bytes.Length != Multicodec.Length + 33 || bytes[0] != Multicodec[0] || bytes[1] != Multicodec[1])
        {
            return false;
        }

        var point = Decompress(bytes.AsSpan(Multicodec.Length));
        if (point == null)
        {
            return false;
        }

        uncompressed = point;
        return true;
    }

    public static byte[] Parse(string value)
    {
        return TryParse(value, out var point) ? point : throw new FormatException("Not a P-256 did:key.");
    }

    public static byte[] Compress(ReadOnlySpan<byte> uncompressed)
    {
        if (uncompressed.Length != 65 || uncompressed[0] != 0x04)
        {
            throw new ArgumentException("Expected an uncompressed P-256 point.", nameof(uncompressed));
        }

        var result = new byte[33];
        result[0] = (byte)((uncompressed[64] & 1) == 0 ? 0x02 : 0x03);
        uncompressed.Slice(1, 32).CopyTo(result.AsSpan(1));
        return result;
    }

    public static byte[]? Decompress(ReadOnlySpan<byte> compressed)
    {
        if (compressed.Length != 33 || (compressed[0] != 0x02 && compressed[0] != 0x03))
        {
            return null;
        }

        var x = new BigInteger(compressed.Slice(1, 32), isUnsigned: true, isBigEndian: true);
        if (x >= P)
        {
            return null;
        }

        // y^2 = x^3 - 3x + b
        var rhs = Mod(BigInteger.ModPow(x, 3, P) - 3 * x + B);
        var y = BigInteger.ModPow(rhs, (P + 1) / 4, P);
        if (BigInteger.ModPow(y, 2, P) != rhs)
        {
            return null;
        }

        var odd = compressed[0] == 0x03;
        if (!y.IsEven != odd)
        {
            y = P - y;
        }

        var result = new byte[65];
        result[0] = 0x04;
        compressed.Slice(1, 32).CopyTo(result.AsSpan(1));
        WriteFixed(y, result.AsSpan(33, 32));
        return result;
    }

    private static BigInteger Mod(BigInteger value)
    {
        var r = value % P;
        return r.Sign < 0 ? r + P : r;
    }

    private static void WriteFixed(BigInteger value, Span<byte> destination)
    {
        var bytes = value.ToByteArray(isUnsigned: true, isBigEndian: true);
        destination.Clear();
        bytes.CopyTo(destination.Slice(destination.Length - bytes.Length));
    }
}
