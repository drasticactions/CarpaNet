using CarpaNet.Spaces.Internal;

namespace CarpaNet.Spaces;

/// <summary>
/// A commit to the current state of a space repo (<c>com.atproto.space.defs#commit</c>). Not signed:
/// the repo host authenticates it to each syncer with a MAC.
/// </summary>
public sealed class SpaceCommit
{
    /// <summary>
    /// The commit format version this package supports.
    /// </summary>
    public const long CurrentVersion = 1;

    /// <summary>
    /// Creates a commit.
    /// </summary>
    public SpaceCommit(long ver, string repo, string space, string rev, byte[] data)
    {
        Ver = ver;
        Repo = repo;
        Space = space;
        Rev = rev;
        Data = data;
    }

    /// <summary>Gets the commit format version.</summary>
    public long Ver { get; }

    /// <summary>Gets the DID of the repo.</summary>
    public string Repo { get; }

    /// <summary>Gets the space URI.</summary>
    public string Space { get; }

    /// <summary>Gets the repo revision (a TID).</summary>
    public string Rev { get; }

    /// <summary>Gets the SHA-256 digest of the repo's LtHash state.</summary>
    public byte[] Data { get; }
}

/// <summary>
/// A record operation: a create has no <see cref="Prev"/>, a delete no <see cref="Cid"/>, an update both.
/// </summary>
public sealed class RepoOp
{
    /// <summary>
    /// Creates an operation.
    /// </summary>
    public RepoOp(string collection, string recordKey, ATCid? cid, ATCid? prev)
    {
        Collection = collection;
        RecordKey = recordKey;
        Cid = cid;
        Prev = prev;
    }

    /// <summary>Gets the collection NSID.</summary>
    public string Collection { get; }

    /// <summary>Gets the record key.</summary>
    public string RecordKey { get; }

    /// <summary>Gets the CID after the operation, or null for a delete.</summary>
    public ATCid? Cid { get; }

    /// <summary>Gets the CID before the operation, or null for a create.</summary>
    public ATCid? Prev { get; }
}

/// <summary>
/// The contents of a space repo, as an LtHash over its records.
/// </summary>
public sealed class RepoCommit
{
    /// <summary>
    /// Creates a commit over the given set hash, or an empty repo.
    /// </summary>
    public RepoCommit(LtHash? setHash = null)
    {
        SetHash = setHash ?? new LtHash();
    }

    /// <summary>
    /// Gets the set hash.
    /// </summary>
    public LtHash SetHash { get; }

    /// <summary>
    /// Creates a repo from a saved LtHash state; null is an empty repo.
    /// </summary>
    public static RepoCommit FromState(byte[]? state) => new(state == null ? new LtHash() : new LtHash(state));

    /// <summary>
    /// The element a record contributes to a repo's set hash: <c>{collection}/{rkey}/{cid}</c>.
    /// </summary>
    public static string SetHashElement(string collection, string recordKey, ATCid cid) => $"{collection}/{recordKey}/{cid.Value}";

    /// <summary>
    /// Adds a record.
    /// </summary>
    public RepoCommit Add(string collection, string recordKey, ATCid cid)
    {
        SetHash.Add(SetHashElement(collection, recordKey, cid));
        return this;
    }

    /// <summary>
    /// Removes a record.
    /// </summary>
    public RepoCommit Remove(string collection, string recordKey, ATCid cid)
    {
        SetHash.Remove(SetHashElement(collection, recordKey, cid));
        return this;
    }

    /// <summary>
    /// Applies an operation.
    /// </summary>
    public RepoCommit ApplyOp(RepoOp op)
    {
        if (op.Prev is ATCid prev)
        {
            Remove(op.Collection, op.RecordKey, prev);
        }

        if (op.Cid is ATCid cid)
        {
            Add(op.Collection, op.RecordKey, cid);
        }

        return this;
    }

    /// <summary>
    /// Whether the contents match a commit. Verify the commit first: on its own this says nothing about authenticity.
    /// </summary>
    public bool Matches(SpaceCommit commit) => Bytes.TimingSafeEqual(SetHash.Digest(), commit.Data);

    /// <summary>
    /// Builds a commit over the current contents.
    /// </summary>
    public SpaceCommit ToCommit(string space, string repo, string rev) => new(SpaceCommit.CurrentVersion, repo, space, rev, SetHash.Digest());
}
