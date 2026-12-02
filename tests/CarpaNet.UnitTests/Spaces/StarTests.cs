using System.Text.Json;
using CarpaNet.Spaces;
using CarpaNet.Spaces.Internal;
using CarpaNet.Spaces.Star;
using Xunit;

namespace CarpaNet.UnitTests.Spaces;

public class StarTests
{
    private static readonly JsonElement Fixture = SpaceFixtures.Load("star.json");

    private static byte[] Meta(string type) => Drisl.Encode(JsonDocument.Parse($"{{\"$type\":\"{type}\"}}").RootElement);

    private static async Task<(StarReader Reader, List<StarPair> Pairs)> ReadAll(byte[] star, StarReadOptions? options = null)
    {
        var reader = await StarReader.OpenAsync(new MemoryStream(star), options);
        var pairs = new List<StarPair>();
        await foreach (var pair in reader.ReadPairsAsync())
        {
            pairs.Add(pair);
        }

        return (reader, pairs);
    }

    [Fact]
    public async Task ReadsTheReferenceArchive()
    {
        var generic = Fixture.GetProperty("generic");
        var (reader, pairs) = await ReadAll(Convert.FromBase64String(generic.GetProperty("star").GetString()!));
        Assert.Equal("com.example.test", reader.MetaType);
        Assert.Equal(1, reader.Meta.GetProperty("n").GetInt64());
        Assert.Equal(2, pairs.Count);
        Assert.Equal(new byte[] { 1 }, pairs[0].Key);
        Assert.Equal(200, pairs[0].Value.Length);
        Assert.Empty(pairs[1].Value);
    }

    [Fact]
    public async Task WritesWhatItReads()
    {
        var star = StarWriter.Write(Meta("test"), new[] { new StarPair(new byte[] { 1, 2 }, new byte[] { 3, 4, 5 }) });
        var (_, pairs) = await ReadAll(star);
        Assert.Equal(new byte[] { 3, 4, 5 }, Assert.Single(pairs).Value);
    }

    [Fact]
    public async Task AcceptsLengthsUpToEachLimit_AndRejectsOver()
    {
        var meta = Meta("test");
        var star = StarWriter.Write(meta, new[] { new StarPair(new byte[] { 1, 2 }, new byte[] { 3, 4, 5 }) });
        var exact = new StarReadOptions { MaxMetaLength = meta.Length, MaxKeyLength = 2, MaxValueLength = 3 };
        await ReadAll(star, exact);

        var ex = await Assert.ThrowsAsync<StarFormatException>(() => ReadAll(star, new StarReadOptions { MaxMetaLength = meta.Length - 1 }));
        Assert.Equal($"length {meta.Length} exceeds limit of {meta.Length - 1}", ex.Message);
        await Assert.ThrowsAsync<StarFormatException>(() => ReadAll(star, new StarReadOptions { MaxKeyLength = 1 }));
        await Assert.ThrowsAsync<StarFormatException>(() => ReadAll(star, new StarReadOptions { MaxValueLength = 2 }));
    }

    [Fact]
    public async Task RejectsBadMagic()
    {
        var star = StarWriter.Write(Meta("test"), Array.Empty<StarPair>());
        star[0] = 0;
        var ex = await Assert.ThrowsAsync<StarFormatException>(() => ReadAll(star));
        Assert.Equal("invalid magic bytes", ex.Message);
    }

    [Fact]
    public async Task RejectsNonCanonicalVarints()
    {
        var meta = Meta("test");
        var bytes = new List<byte> { 0x2a, 0x6c, 0x01, 0x00 };
        bytes.Add((byte)(meta.Length | 0x80));
        bytes.Add(0x00);
        bytes.AddRange(meta);
        bytes.Add(0x00);
        var ex = await Assert.ThrowsAsync<StarFormatException>(() => ReadAll(bytes.ToArray()));
        Assert.Equal("non-canonical varint", ex.Message);
    }

    [Fact]
    public async Task RejectsTruncatedInput()
    {
        var star = StarWriter.Write(Meta("test"), new[] { new StarPair(new byte[] { 1 }, new byte[] { 2, 3 }) });
        for (var length = 0; length < star.Length; length++)
        {
            var ex = await Assert.ThrowsAsync<StarFormatException>(() => ReadAll(star.AsSpan(0, length).ToArray()));
            Assert.True(ex.Message is "unexpected end of archive" or "invalid magic bytes", ex.Message);
        }
    }

    [Fact]
    public async Task RejectsTrailingBytes_AndBadControlBytes()
    {
        var star = StarWriter.Write(Meta("test"), Array.Empty<StarPair>());
        var trailing = star.Concat(new byte[] { 0 }).ToArray();
        var ex = await Assert.ThrowsAsync<StarFormatException>(() => ReadAll(trailing));
        Assert.Equal("unexpected bytes after end of archive", ex.Message);

        star[^1] = 0x02;
        ex = await Assert.ThrowsAsync<StarFormatException>(() => ReadAll(star));
        Assert.Equal("invalid control byte: 2", ex.Message);
    }

    [Fact]
    public async Task RejectsMetadataWithoutAType_OrNotCanonical()
    {
        var noType = Drisl.Encode(JsonDocument.Parse("{\"a\":1}").RootElement);
        await Assert.ThrowsAsync<StarFormatException>(() => ReadAll(StarWriter.Write(noType, Array.Empty<StarPair>())));

        // Keys out of canonical (length-first) order
        var unsorted = new byte[] { 0xa2, 0x65, 0x24, 0x74, 0x79, 0x70, 0x65, 0x61, 0x74, 0x61, 0x62, 0x01 };
        var ex = await Assert.ThrowsAsync<StarFormatException>(() => ReadAll(StarWriter.Write(unsorted, Array.Empty<StarPair>())));
        Assert.Equal("metadata is not canonical DRISL", ex.Message);
    }

    [Fact]
    public void EncodesVarints()
    {
        Assert.Equal(new byte[] { 0 }, StarWriter.EncodeVarint(0));
        Assert.Equal(new byte[] { 0x7f }, StarWriter.EncodeVarint(127));
        Assert.Equal(new byte[] { 0x80, 0x01 }, StarWriter.EncodeVarint(128));
        Assert.Equal(new byte[] { 0xac, 0x02 }, StarWriter.EncodeVarint(300));
    }
}
