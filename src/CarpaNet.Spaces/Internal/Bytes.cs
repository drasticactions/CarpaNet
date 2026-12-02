using System.Text;

namespace CarpaNet.Spaces.Internal;

internal static class Bytes
{
    public static byte[] Utf8(string value) => Encoding.UTF8.GetBytes(value);

    // Big-endian, as TLS-style wire encodings use
    public static byte[] UInt16BE(int value)
    {
        if (value < 0 || value > 0xffff)
        {
            throw new ArgumentOutOfRangeException(nameof(value));
        }

        return new[] { (byte)(value >> 8), (byte)(value & 0xff) };
    }

    public static byte[] Concat(params byte[][] parts)
    {
        var length = 0;
        foreach (var part in parts)
        {
            length += part.Length;
        }

        var result = new byte[length];
        var offset = 0;
        foreach (var part in parts)
        {
            Buffer.BlockCopy(part, 0, result, offset, part.Length);
            offset += part.Length;
        }

        return result;
    }

    // Constant time in where the inputs differ
    public static bool TimingSafeEqual(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(a, b);
    }

    // Lexicographic byte order; a prefix sorts first
    public static int Compare(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b) => a.SequenceCompareTo(b);

    public static string ToBase64Url(ReadOnlySpan<byte> data)
    {
        return Convert.ToBase64String(data.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static byte[] FromBase64Url(string value)
    {
        var s = value.Replace('-', '+').Replace('_', '/');
        switch (s.Length % 4)
        {
            case 2: s += "=="; break;
            case 3: s += "="; break;
            case 1: throw new FormatException("Invalid base64url length.");
        }

        return Convert.FromBase64String(s);
    }

    public static byte[] FromBase64Lenient(string value)
    {
        var s = value.TrimEnd('=');
        switch (s.Length % 4)
        {
            case 2: s += "=="; break;
            case 3: s += "="; break;
            case 1: throw new FormatException("Invalid base64 length.");
        }

        return Convert.FromBase64String(s);
    }
}
