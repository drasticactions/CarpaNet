using System.Text.Json;
using CarpaNet.Spaces.Internal;

namespace CarpaNet.Spaces;

/// <summary>
/// Applies a repo's operation log to a known state, checking each operation against it and the result
/// against the repo's commit.
/// </summary>
public sealed class RepoSyncState
{
    private readonly string _repo;
    private readonly RepoHead _head;
    private readonly CidLookup _lookup;
    private readonly RepoCommit _state;
    private readonly Dictionary<string, RecordChange> _changes = new(StringComparer.Ordinal);
    private readonly List<string> _order = new();
    private string _rev;

    /// <summary>
    /// Starts from a known state.
    /// </summary>
    public RepoSyncState(string repo, RepoHead head, CidLookup lookup)
    {
        _repo = repo ?? throw new ArgumentNullException(nameof(repo));
        _head = head ?? throw new ArgumentNullException(nameof(head));
        _lookup = lookup ?? throw new ArgumentNullException(nameof(lookup));
        _state = RepoCommit.FromState(head.State);
        _rev = head.Rev;
    }

    /// <summary>
    /// Applies one operation.
    /// </summary>
    /// <exception cref="RepoGapException">The operation is out of order or does not fit the state.</exception>
    /// <exception cref="SpaceRepoVerificationException">The value does not match its CID.</exception>
    public async ValueTask ApplyAsync(string rev, string collection, string recordKey, string? cid, string? prev, JsonElement? value)
    {
        // Operations sharing a revision were applied together
        if (string.CompareOrdinal(rev, _head.Rev) <= 0 || string.CompareOrdinal(rev, _rev) < 0)
        {
            throw new RepoGapException($"Repo {_repo} operations are out of order");
        }

        _rev = rev;
        var path = $"{collection}/{recordKey}";
        _changes.TryGetValue(path, out var change);
        var current = change != null ? change.Cid : await _lookup(collection, recordKey).ConfigureAwait(false);
        ATCid? prevCid = prev == null ? (ATCid?)null : new ATCid(prev);
        if (prevCid?.Value != current?.Value)
        {
            throw new RepoGapException($"Repo {_repo} diverged at {path}");
        }

        ATCid? newCid = cid == null ? (ATCid?)null : new ATCid(cid);
        if (value is JsonElement v && v.ValueKind != JsonValueKind.Undefined &&
            (cid == null || !SpaceVerifier.VerifyValueCid(v, cid)))
        {
            throw new SpaceRepoVerificationException($"Record {path} failed verification");
        }

        var kept = value is JsonElement e && e.ValueKind != JsonValueKind.Undefined ? e.Clone() : (JsonElement?)null;
        _state.ApplyOp(new RepoOp(collection, recordKey, newCid, prevCid));
        if (change == null)
        {
            _changes[path] = new RecordChange(collection, recordKey, newCid, prevCid, kept);
            _order.Add(path);
        }
        else
        {
            change.Cid = newCid;
            change.Value = kept;
        }
    }

    /// <summary>
    /// Checks the state against the repo's commit, after the last page.
    /// </summary>
    /// <exception cref="RepoGapException">The state does not match the commit.</exception>
    public void Complete(SpaceCommit commit)
    {
        if (!_state.Matches(commit))
        {
            throw new RepoGapException($"Repo {_repo} diverged from its commit");
        }

        Commit = commit;
    }

    /// <summary>
    /// Gets the commit, once complete.
    /// </summary>
    public SpaceCommit? Commit { get; private set; }

    /// <summary>
    /// Gets the changes still missing a value: a value is only listed with the last operation on its record.
    /// </summary>
    public IEnumerable<RecordChange> MissingValues => _order.Select(p => _changes[p]).Where(c => c.Cid != null && c.Value == null).ToList();

    /// <summary>
    /// Fills in a value fetched for a change.
    /// </summary>
    /// <exception cref="RepoGapException">The record changed while syncing.</exception>
    public void SetValue(RecordChange change, string cid, JsonElement value)
    {
        if (change.Cid?.Value != cid)
        {
            throw new RepoGapException($"Repo {_repo} changed while syncing");
        }

        change.Value = value.Clone();
    }

    /// <summary>
    /// Gets the result. A record created then deleted since the head is left out.
    /// </summary>
    public RepoChanges ToChanges()
    {
        var commit = Commit ?? throw new InvalidOperationException("The sync is not complete.");
        var changes = _order.Select(p => _changes[p]).Where(c => c.Cid != null || c.Prev != null).ToList();
        return new RepoChanges(commit, new RepoHead(commit.Rev, _state.SetHash.State()), changes);
    }
}
