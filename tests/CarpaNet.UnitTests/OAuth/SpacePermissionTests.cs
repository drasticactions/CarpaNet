using System.Text.Json;
using CarpaNet.OAuth.Crypto;
using CarpaNet.OAuth.Scopes;
using CarpaNet.Spaces;
using CarpaNet.UnitTests.Spaces;
using Xunit;

namespace CarpaNet.UnitTests.OAuth;

public class SpacePermissionTests
{
    private static readonly JsonElement Fixture = SpaceFixtures.Load("space-permission.json");

    [Fact]
    public void ParsesAndFormatsLikeTheReference()
    {
        foreach (var c in Fixture.GetProperty("parse").EnumerateArray())
        {
            var input = c.GetProperty("input").GetString()!;
            var expected = c.GetProperty("output").ValueKind == JsonValueKind.Null ? null : c.GetProperty("output").GetString();
            var parsed = SpacePermission.TryParse(input, out var permission);
            Assert.True(expected != null == parsed, input);
            if (expected != null)
            {
                Assert.Equal(expected, permission!.ToString());
                Assert.Equal(expected, AtprotoScope.NormalizeValue(input));
            }
        }
    }

    [Fact]
    public void MatchesLikeTheReference()
    {
        foreach (var c in Fixture.GetProperty("matches").EnumerateArray())
        {
            var scope = c.GetProperty("scope").GetString()!;
            var target = c.GetProperty("target");
            var permission = SpacePermission.Parse(scope);
            Assert.True(c.GetProperty("expected").GetBoolean() == Matches(permission, target), $"{scope} {target}");
        }
    }

    [Fact]
    public void ScopeNeededFor_MatchesTheReference()
    {
        foreach (var c in Fixture.GetProperty("needed").EnumerateArray())
        {
            var t = c.GetProperty("target");
            var (type, authority, skey) = (t.GetProperty("spaceType").GetString()!, t.GetProperty("authority").GetString()!, t.GetProperty("skey").GetString()!);
            var actual = t.TryGetProperty("manage", out var manage)
                ? SpacePermission.ScopeNeededForManage(type, authority, skey, ParseManage(manage.GetString()!))
                : SpacePermission.ScopeNeededFor(type, authority, skey, ParseAction(t.GetProperty("action").GetString()!), t.TryGetProperty("collection", out var col) ? col.GetString() : null);
            Assert.Equal(c.GetProperty("scope").GetString(), actual);
        }
    }

    [Fact]
    public void ScopeSet_MatchesSpaceScopes()
    {
        var set = ScopeSet.Parse("atproto space:com.example.forum?authority=*&action=read space:com.example.bookmarks?manage=update");
        Assert.True(set.MatchesSpace("com.example.forum", "did:plc:a", "general", SpaceActions.Read));
        Assert.True(set.MatchesSpace("com.example.forum", "did:plc:a", "general", SpaceActions.ReadSelf));
        Assert.False(set.MatchesSpace("com.example.forum", "did:plc:a", "general", SpaceActions.Create, "com.example.post"));
        Assert.False(set.MatchesSpaceManage("com.example.bookmarks", "did:plc:a", "self", SpaceManageOps.Update));
        Assert.Equal("space:com.example.forum?authority=*", new ScopeSet().AddSpace("com.example.forum", "*").ToString());
    }

    [Fact]
    public void ResolvesSelf_AndFillsDefaultCollections()
    {
        var permission = SpacePermission.Parse("space:com.example.forum");
        Assert.False(permission.Matches("com.example.forum", "did:plc:me", "general", SpaceActions.Read));
        var resolved = permission.WithResolvedAuthority("did:plc:me");
        Assert.True(resolved.Matches("com.example.forum", "did:plc:me", "general", SpaceActions.Read));
        Assert.False(resolved.Matches("com.example.forum", "did:plc:me", "general", SpaceActions.Create, "com.example.post"));
        var filled = resolved.WithDefaultCollections(new[] { "com.example.post" });
        Assert.True(filled.Matches("com.example.forum", "did:plc:me", "general", SpaceActions.Create, "com.example.post"));
    }

    [Fact]
    public void RejectsInvalidValues()
    {
        Assert.Throws<ArgumentException>(() => new SpacePermission("not-an-nsid"));
        Assert.Throws<ArgumentException>(() => new SpacePermission("com.example.forum", "alice.test"));
        Assert.Throws<ArgumentException>(() => new SpacePermission("com.example.forum", actions: SpaceActions.None));
    }

    [Fact]
    public async Task ClientAttestation_ParsesAsASpaceToken()
    {
        using var key = await DPoPKeyPair.GenerateAsync();
        var jwt = await ClientAttestation.CreateAsync("https://app.example/client.json", ClientAttestation.SpaceHostAudience("did:plc:authority"), key, "k1");
        var token = SpaceToken.Parse(SpaceTokenType.ClientAttestation, jwt);
        Assert.Equal("ES256", token.Alg);
        Assert.Equal("k1", token.Kid);
        Assert.Equal("https://app.example/client.json", token.Issuer);
        Assert.Equal("did:plc:authority#atproto_pds", token.Audience);
        Assert.Equal(60, token.ExpiresAt - token.IssuedAt);
    }

    private static bool Matches(SpacePermission p, JsonElement t)
    {
        var (type, authority, skey) = (t.GetProperty("spaceType").GetString()!, t.GetProperty("authority").GetString()!, t.GetProperty("skey").GetString()!);
        if (t.TryGetProperty("manage", out var manage))
        {
            return p.MatchesManage(type, authority, skey, ParseManage(manage.GetString()!));
        }

        return p.Matches(type, authority, skey, ParseAction(t.GetProperty("action").GetString()!), t.TryGetProperty("collection", out var c) ? c.GetString() : null);
    }

    private static SpaceActions ParseAction(string value) => value switch
    {
        "read_self" => SpaceActions.ReadSelf,
        "read" => SpaceActions.Read,
        "create" => SpaceActions.Create,
        "update" => SpaceActions.Update,
        "delete" => SpaceActions.Delete,
        _ => SpaceActions.None,
    };

    private static SpaceManageOps ParseManage(string value) => value switch
    {
        "create" => SpaceManageOps.Create,
        "update" => SpaceManageOps.Update,
        "delete" => SpaceManageOps.Delete,
        _ => SpaceManageOps.None,
    };
}
