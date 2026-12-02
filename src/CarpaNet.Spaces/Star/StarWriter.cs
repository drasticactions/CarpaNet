namespace CarpaNet.Spaces.Star;

// Writing is host-side; kept internal for tests
internal static class StarWriter
{
    public static byte[] Write(byte[] metaCbor, IEnumerable<StarPair> pairs)
    {
        using var ms = new MemoryStream();
        ms.Write(new byte[] { 0x2a, 0x6c, 0x01, 0x00 });
        WriteFrame(ms, metaCbor);
        foreach (var pair in pairs)
        {
            ms.WriteByte(0x01);
            WriteFrame(ms, pair.Key);
            WriteFrame(ms, pair.Value);
        }

        ms.WriteByte(0x00);
        return ms.ToArray();
    }

    public static byte[] EncodeVarint(ulong value)
    {
        var bytes = new List<byte>();
        while (value >= 0x80)
        {
            bytes.Add((byte)((value & 0x7f) | 0x80));
            value >>= 7;
        }

        bytes.Add((byte)value);
        return bytes.ToArray();
    }

    private static void WriteFrame(Stream stream, byte[] bytes)
    {
        stream.Write(EncodeVarint((ulong)bytes.Length));
        stream.Write(bytes);
    }
}
