using System.Text.Json;

namespace CarpaNet.Spaces;

/// <summary>
/// A record of a declared collection of space type <typeparamref name="TSpace"/>. The source generator adds this
/// interface to the record types a space def lists.
/// </summary>
public interface ISpaceRecord<TSpace>
    where TSpace : ISpaceType
{
    /// <summary>
    /// Gets the collection NSID of the record type.
    /// </summary>
    static abstract string Collection { get; }
}

/// <summary>
/// The state of a repo as known to a syncer.
/// </summary>
public sealed class RepoHead
{
    /// <summary>
    /// Creates a head.
    /// </summary>
    public RepoHead(string rev, byte[] state)
    {
        Rev = rev;
        State = state;
    }

    /// <summary>Gets the revision of the commit the state matches.</summary>
    public string Rev { get; }

    /// <summary>Gets the LtHash state of the repo's records.</summary>
    public byte[] State { get; }
}

/// <summary>
/// Looks up the CID of a record in the syncer's copy of a repo, or null when it has none.
/// </summary>
public delegate ValueTask<ATCid?> CidLookup(string collection, string recordKey);

/// <summary>
/// A change to a record since a known state.
/// </summary>
public sealed class RecordChange
{
    internal RecordChange(string collection, string recordKey, ATCid? cid, ATCid? prev, JsonElement? value)
    {
        Collection = collection;
        RecordKey = recordKey;
        Cid = cid;
        Prev = prev;
        Value = value;
    }

    /// <summary>Gets the collection.</summary>
    public string Collection { get; }

    /// <summary>Gets the record key.</summary>
    public string RecordKey { get; }

    /// <summary>Gets the CID after the sync, or null if the record was deleted.</summary>
    public ATCid? Cid { get; internal set; }

    /// <summary>Gets the CID before the sync, or null if the record was created.</summary>
    public ATCid? Prev { get; internal set; }

    /// <summary>Gets the record value, unless it was deleted.</summary>
    public JsonElement? Value { get; internal set; }
}

/// <summary>
/// The changes to a repo since a known state.
/// </summary>
public sealed class RepoChanges
{
    internal RepoChanges(SpaceCommit commit, RepoHead head, IReadOnlyList<RecordChange> changes)
    {
        Commit = commit;
        Head = head;
        Changes = changes;
    }

    /// <summary>Gets the repo's current commit.</summary>
    public SpaceCommit Commit { get; }

    /// <summary>Gets the new head.</summary>
    public RepoHead Head { get; }

    /// <summary>Gets one change per record, as of the commit.</summary>
    public IReadOnlyList<RecordChange> Changes { get; }
}

/// <summary>
/// A repo read in full and verified.
/// </summary>
public sealed class RepoSnapshot
{
    internal RepoSnapshot(SpaceCommit commit, RepoHead head, IReadOnlyList<SpaceRepoRecord> records)
    {
        Commit = commit;
        Head = head;
        Records = records;
    }

    /// <summary>Gets the repo's commit.</summary>
    public SpaceCommit Commit { get; }

    /// <summary>Gets the head to sync from later.</summary>
    public RepoHead Head { get; }

    /// <summary>Gets the records.</summary>
    public IReadOnlyList<SpaceRepoRecord> Records { get; }
}

/// <summary>
/// How a repo was brought up to date.
/// </summary>
public enum RepoPullKind
{
    /// <summary>With the changes since the known state.</summary>
    Changes,

    /// <summary>With a full snapshot.</summary>
    Snapshot,

    /// <summary>As an empty repo: its host does not have it, so any copy is to be dropped.</summary>
    Empty,
}

/// <summary>
/// How a repo was pulled.
/// </summary>
public sealed class RepoPull
{
    private RepoPull(RepoPullKind kind, RepoChanges? changes, RepoSnapshot? snapshot)
    {
        Kind = kind;
        Changes = changes;
        Snapshot = snapshot;
    }

    /// <summary>Gets how the repo was brought up to date.</summary>
    public RepoPullKind Kind { get; }

    /// <summary>Gets the changes, for <see cref="RepoPullKind.Changes"/>.</summary>
    public RepoChanges? Changes { get; }

    /// <summary>Gets the snapshot, for <see cref="RepoPullKind.Snapshot"/>.</summary>
    public RepoSnapshot? Snapshot { get; }

    /// <summary>Gets the new head, or null for an empty repo.</summary>
    public RepoHead? Head => Changes?.Head ?? Snapshot?.Head;

    /// <summary>Creates an incremental result.</summary>
    public static RepoPull FromChanges(RepoChanges changes) => new(RepoPullKind.Changes, changes, null);

    /// <summary>Creates a snapshot result.</summary>
    public static RepoPull FromSnapshot(RepoSnapshot snapshot) => new(RepoPullKind.Snapshot, null, snapshot);

    /// <summary>Creates an empty result.</summary>
    public static RepoPull Empty() => new(RepoPullKind.Empty, null, null);
}
