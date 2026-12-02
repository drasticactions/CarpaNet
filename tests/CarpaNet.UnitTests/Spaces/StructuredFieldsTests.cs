using CarpaNet.Spaces.Http;
using Xunit;

namespace CarpaNet.UnitTests.Spaces;

public class StructuredFieldsTests
{
    [Theory]
    [InlineData("a=1, b=2", "a=1, b=2")]
    [InlineData("a=1,b=2", "a=1, b=2")]
    [InlineData("a=1 ,\tb=2", "a=1, b=2")]
    [InlineData("a, b;x=1", "a, b;x=1")]
    [InlineData("a, b;x=?1", "a, b;x")]
    [InlineData("a=?1", "a")]
    [InlineData("a=?0", "a=?0")]
    [InlineData("a=\"x\\\"y\\\\z\"", "a=\"x\\\"y\\\\z\"")]
    [InlineData("a=tok/en:1", "a=tok/en:1")]
    [InlineData("a=:AQID:", "a=:AQID:")]
    [InlineData("a=-12.5", "a=-12.5")]
    [InlineData("a=(1 2 \"x\");p=?0, b=()", "a=(1 2 \"x\");p=?0, b=()")]
    [InlineData("a=1, a=2", "a=2")]
    [InlineData("a=1;x=1;x=2", "a=1;x=2")]
    [InlineData("  a=1", "a=1")]
    public void RoundTripsDictionaries(string input, string expected)
    {
        Assert.Equal(expected, StructuredFields.SerializeDictionary(StructuredFields.ParseDictionary(input)));
    }

    [Theory]
    [InlineData("a=1,")]
    [InlineData("A=1")]
    [InlineData("a=\"unterminated")]
    [InlineData("a=\"bad\\escape\"")]
    [InlineData("a=1234567890123456")]
    [InlineData("a=1.2345")]
    [InlineData("a=(1 2")]
    [InlineData("a=?2")]
    [InlineData("a=:!!:")]
    [InlineData("a=1 b=2")]
    [InlineData("a=@1")]
    public void RejectsInvalidDictionaries(string input)
    {
        Assert.ThrowsAny<FormatException>(() => StructuredFields.ParseDictionary(input));
    }

    [Fact]
    public void ParsesBareItemTypes()
    {
        var dict = StructuredFields.ParseDictionary("i=42, d=1.5, s=\"x\", t=tok, b=:AQID:, f=?0");
        Assert.True(dict.TryGet("i", out var i) && ((SfItem)i).Value is long l && l == 42);
        Assert.True(dict.TryGet("d", out var d) && ((SfItem)d).Value is decimal m && m == 1.5m);
        Assert.True(dict.TryGet("s", out var s) && ((SfItem)s).Value is "x");
        Assert.True(dict.TryGet("t", out var t) && ((SfItem)t).Value is SfToken { Value: "tok" });
        Assert.True(dict.TryGet("b", out var b) && ((SfItem)b).Value is byte[] { Length: 3 });
        Assert.True(dict.TryGet("f", out var f) && ((SfItem)f).Value is false);
    }
}
