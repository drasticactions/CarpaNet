using CarpaNet.Spaces;
using Xunit;

namespace CarpaNet.UnitTests.Spaces;

public class LtHashTests
{
    [Fact]
    public void MatchesReferenceVectors()
    {
        var fixtures = SpaceFixtures.Load("lthash.json");
        foreach (var c in fixtures.GetProperty("cases").EnumerateArray())
        {
            var hash = new LtHash();
            foreach (var e in c.GetProperty("elements").EnumerateArray())
            {
                hash.Add(e.GetString()!);
            }

            Assert.Equal(Convert.FromBase64String(c.GetProperty("state").GetString()!), hash.State());
            Assert.Equal(c.GetProperty("digest").GetString(), Convert.ToHexString(hash.Digest()).ToLowerInvariant());
        }

        var removal = fixtures.GetProperty("removal");
        var h = new LtHash().Add("x").Add("y").Remove("x");
        Assert.Equal(Convert.FromBase64String(removal.GetProperty("state").GetString()!), h.State());

        var negative = new LtHash().Remove("z");
        Assert.Equal(Convert.FromBase64String(fixtures.GetProperty("negative").GetProperty("state").GetString()!), negative.State());
    }

    [Fact]
    public void StartsAsZeroState()
    {
        var hash = new LtHash();
        Assert.Equal(new byte[LtHash.StateBytes], hash.State());
        Assert.True(hash.IsEmpty);
        Assert.True(RepoCommit.FromState(null).SetHash.IsEmpty);
    }

    [Fact]
    public void AddThenRemove_ReturnsToZero()
    {
        var hash = new LtHash().Add("a").Remove("a");
        Assert.True(hash.IsEmpty);
    }

    [Fact]
    public void IsOrderIndependent()
    {
        var a = new LtHash().Add("a").Add("b").Add("c");
        var b = new LtHash().Add("c").Add("a").Add("b");
        Assert.Equal(a, b);
        Assert.Equal(a.Digest(), b.Digest());
    }

    [Fact]
    public void DistinguishesElements()
    {
        Assert.NotEqual(new LtHash().Add("a"), new LtHash().Add("b"));
    }

    [Fact]
    public void IsAMultiset()
    {
        var twice = new LtHash().Add("a").Add("a");
        Assert.NotEqual(new LtHash().Add("a"), twice);
        Assert.False(twice.IsEmpty);
    }

    [Fact]
    public void ResumesFromState()
    {
        var hash = new LtHash().Add("a");
        var resumed = new LtHash(hash.State()).Add("b");
        Assert.Equal(new LtHash().Add("a").Add("b"), resumed);
    }

    [Fact]
    public void RejectsWrongStateLength()
    {
        Assert.Throws<ArgumentException>(() => new LtHash(new byte[10]));
    }

    [Fact]
    public void DoesNotAliasState()
    {
        var state = new LtHash().Add("a").State();
        var hash = new LtHash(state);
        state[0] ^= 0xff;
        Assert.NotEqual(state, hash.State());

        var handed = hash.State();
        handed[0] ^= 0xff;
        Assert.NotEqual(handed, hash.State());
    }

    [Fact]
    public void DigestsKnownSet()
    {
        var hash = new LtHash().Add("one").Add("two");
        Assert.Equal("ae05cb6d224379d9710c290c8529945c5b0e0fde9ead30b9699057ce701c63e7", Convert.ToHexString(hash.Digest()).ToLowerInvariant());
    }
}
