using System.Text.Json;
using Xunit;

namespace CarpaNet.UnitTests;

public class ATSpaceUriTests
{
    [Fact]
    public void Parse_ReadsParts()
    {
        var uri = ATSpaceUri.Parse("at:space/did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.group/default");
        Assert.Equal("did:plc:ewvi7nxzyoun6zhxrhs64oiz", uri.Authority);
        Assert.Equal("app.bsky.group", uri.SpaceType);
        Assert.Equal("default", uri.SpaceKey);
        Assert.Equal("at:space/did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.group/default", uri.ToString());
    }

    [Theory]
    [InlineData("at://did:plc:abc/com.example.forum/general")]
    [InlineData("at:space/alice.test/com.example.forum/general")]
    [InlineData("at:space/did:plc:abc/notansid/general")]
    [InlineData("at:space/did:plc:abc/com.example.forum")]
    [InlineData("at:space/did:plc:abc/com.example.forum/..")]
    [InlineData("at:space/did:plc:abc/com.example.forum/general/did:plc:def/com.example.post/3jui7kd54zh2y")]
    [InlineData("at:space/did:plc:abc/com.example.forum/general/")]
    [InlineData("")]
    public void TryParse_RejectsInvalid(string value)
    {
        Assert.False(ATSpaceUri.TryParse(value, out _));
        Assert.Throws<FormatException>(() => ATSpaceUri.Parse(value));
    }

    [Fact]
    public void Create_ValidatesParts()
    {
        Assert.Equal("at:space/did:plc:abc/com.example.forum/general", ATSpaceUri.Create("did:plc:abc", "com.example.forum", "general").Value);
        Assert.Throws<ArgumentException>(() => ATSpaceUri.Create("alice.test", "com.example.forum", "general"));
        Assert.Throws<ArgumentException>(() => ATSpaceUri.Create("did:plc:abc", "forum", "general"));
        Assert.Throws<ArgumentException>(() => ATSpaceUri.Create("did:plc:abc", "com.example.forum", "a/b"));
    }

    [Fact]
    public void RecordUri_AppendsRecordPath()
    {
        var uri = ATSpaceUri.Parse("at:space/did:plc:abc/com.example.forum/general");
        Assert.Equal(
            "at:space/did:plc:abc/com.example.forum/general/did:plc:def/com.example.post/3jui7kd54zh2y",
            uri.RecordUri("did:plc:def", "com.example.post", "3jui7kd54zh2y"));
    }

    [Fact]
    public void Equality_ByValue()
    {
        var a = ATSpaceUri.Parse("at:space/did:plc:abc/com.example.forum/general");
        var b = ATSpaceUri.Create("did:plc:abc", "com.example.forum", "general");
        Assert.Equal(a, b);
        Assert.True(a == b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.False(default(ATSpaceUri).IsValid);
    }

    [Fact]
    public void Json_RoundTrips()
    {
        var uri = ATSpaceUri.Parse("at:space/did:plc:abc/com.example.forum/general");
        var json = JsonSerializer.Serialize(uri);
        Assert.Equal("\"at:space/did:plc:abc/com.example.forum/general\"", json);
        Assert.Equal(uri, JsonSerializer.Deserialize<ATSpaceUri>(json));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ATSpaceUri>("\"at://did:plc:abc\""));
    }

    [Theory]
    [InlineData("tid", "3jui7kd54zh2y", true)]
    [InlineData("tid", "general", false)]
    [InlineData("nsid", "com.example.thing", true)]
    [InlineData("any", "anything-goes", true)]
    [InlineData("literal:self", "self", true)]
    [InlineData("literal:self", "other", false)]
    public void SpaceUriFor_ChecksKeyType(string keyType, string key, bool valid)
    {
        var type = new TestSpace(keyType);
        if (valid)
        {
            Assert.Equal(key, type.SpaceUriFor("did:plc:abc", key).SpaceKey);
        }
        else
        {
            Assert.Throws<ArgumentException>(() => type.SpaceUriFor("did:plc:abc", key));
        }
    }

    [Theory]
    [InlineData("3jui7kd54zh2y", true)]
    [InlineData("zzzzzzzzzzzzz", false)]
    [InlineData("3jui7kd54zh2", false)]
    public void IsTid(string value, bool valid) => Assert.Equal(valid, ATSyntax.IsTid(value));

    private sealed class TestSpace : ISpaceType
    {
        public TestSpace(string keyType) => KeyType = keyType;

        public string SpaceType => "com.example.forum";

        public string KeyType { get; }

        public string? Title => null;

        public IReadOnlyList<string> Collections => Array.Empty<string>();
    }
}
