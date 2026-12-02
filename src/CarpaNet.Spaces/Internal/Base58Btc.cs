using System.Text;

namespace CarpaNet.Spaces.Internal;

internal static class Base58Btc
{
    private const string Alphabet = "123456789ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz";

    public static string Encode(ReadOnlySpan<byte> data)
    {
        var zeros = 0;
        while (zeros < data.Length && data[zeros] == 0)
        {
            zeros++;
        }

        var digits = new List<int>();
        for (var i = zeros; i < data.Length; i++)
        {
            var carry = (int)data[i];
            for (var j = 0; j < digits.Count; j++)
            {
                carry += digits[j] << 8;
                digits[j] = carry % 58;
                carry /= 58;
            }

            while (carry > 0)
            {
                digits.Add(carry % 58);
                carry /= 58;
            }
        }

        var sb = new StringBuilder(zeros + digits.Count);
        sb.Append('1', zeros);
        for (var i = digits.Count - 1; i >= 0; i--)
        {
            sb.Append(Alphabet[digits[i]]);
        }

        return sb.ToString();
    }

    public static byte[] Decode(string value)
    {
        var zeros = 0;
        while (zeros < value.Length && value[zeros] == '1')
        {
            zeros++;
        }

        var bytes = new List<int>();
        for (var i = zeros; i < value.Length; i++)
        {
            var carry = Alphabet.IndexOf(value[i]);
            if (carry < 0)
            {
                throw new FormatException($"Invalid base58 character '{value[i]}'.");
            }

            for (var j = 0; j < bytes.Count; j++)
            {
                carry += bytes[j] * 58;
                bytes[j] = carry & 0xff;
                carry >>= 8;
            }

            while (carry > 0)
            {
                bytes.Add(carry & 0xff);
                carry >>= 8;
            }
        }

        var result = new byte[zeros + bytes.Count];
        for (var i = 0; i < bytes.Count; i++)
        {
            result[result.Length - 1 - i] = (byte)bytes[i];
        }

        return result;
    }
}
