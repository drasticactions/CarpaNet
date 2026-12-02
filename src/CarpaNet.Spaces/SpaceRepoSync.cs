using System.Security.Cryptography;
using System.Text.Json;

namespace CarpaNet.Spaces;

/// <summary>
/// Lexicon-independent helpers for reading and syncing space repos. Use them with the bindings generated for
/// your own <c>com.atproto.space.*</c> lexicons, called through a <see cref="SpaceATProtoClient"/>.
/// </summary>
public static class SpaceRepoSync
{
    private static readonly HashSet<string> UnavailableRepoErrors = new(StringComparer.Ordinal)
    {
        "RepoNotFound",
        "RepoTakendown",
        "RepoSuspended",
        "RepoDeactivated",
    };

    /// <summary>
    /// Whether an error means a repo holds no readable data (not found, taken down, suspended or deactivated).
    /// </summary>
    public static bool IsUnavailableRepo(Exception exception) =>
        exception is ATProtoException ex && ex.ErrorCode != null && UnavailableRepoErrors.Contains(ex.ErrorCode);

    /// <summary>
    /// Whether an error means the repo's host does not have it, so any copy of it is to be dropped.
    /// </summary>
    public static bool IsRepoNotFound(Exception exception) => exception is ATProtoException { ErrorCode: "RepoNotFound" };

    /// <summary>
    /// Whether an incremental sync failure can be recovered with a full snapshot.
    /// </summary>
    public static bool IsRecoverableSyncFailure(Exception exception) => exception is RepoGapException or SpaceRepoVerificationException;

    /// <summary>
    /// Reads a repo archive (the bytes of <c>getRepo</c>, verified by <see cref="SpaceATProtoClient"/>) into a snapshot.
    /// </summary>
    public static async Task<RepoSnapshot> ReadSnapshotAsync(byte[] star, CancellationToken cancellationToken = default)
    {
        await using var archive = await SpaceRepoArchive.OpenAsync(new MemoryStream(star), cancellationToken: cancellationToken).ConfigureAwait(false);
        var records = await archive.ReadAllAsync(cancellationToken).ConfigureAwait(false);
        var state = new RepoCommit();
        foreach (var record in records)
        {
            state.Add(record.Collection, record.RecordKey, record.Cid);
        }

        return new RepoSnapshot(archive.Commit, new RepoHead(archive.Commit.Rev, state.SetHash.State()), records);
    }

    /// <summary>
    /// A snapshot as a pull result, checking it is not older than a known head.
    /// </summary>
    /// <exception cref="RepoGapException">The snapshot is older than <paramref name="head"/>.</exception>
    public static RepoPull SnapshotPull(string repo, RepoSnapshot snapshot, RepoHead? head)
    {
        if (head != null && string.CompareOrdinal(snapshot.Commit.Rev, head.Rev) < 0)
        {
            throw new RepoGapException($"Repo {repo} is older than its known state");
        }

        return RepoPull.FromSnapshot(snapshot);
    }

    /// <summary>
    /// Checks a blob against its raw CID.
    /// </summary>
    /// <exception cref="ArgumentException">The CID is not a raw CID.</exception>
    /// <exception cref="SpaceRepoVerificationException">The blob does not match.</exception>
    public static void VerifyBlob(string cid, byte[] bytes)
    {
        var parsed = new ATCid(cid);
        if (!parsed.IsValid || parsed.Multicodec != ATCid.MulticodecRaw)
        {
            throw new ArgumentException($"{cid} is not a raw CID.", nameof(cid));
        }

        if (parsed.MultihashType != ATCid.MultihashSha256 || !SHA256.HashData(bytes).AsSpan().SequenceEqual(parsed.Hash))
        {
            throw new SpaceRepoVerificationException($"Blob {cid} failed verification");
        }
    }

    /// <summary>
    /// Why a record is invalid for a space type, or null when it is of a declared collection and stored under its own
    /// <c>$type</c>.
    /// </summary>
    public static string? Classify(ISpaceType spaceType, string collection, JsonElement? value)
    {
        if (value is not JsonElement v || v.ValueKind != JsonValueKind.Object || !v.TryGetProperty("$type", out var type))
        {
            return "record has no $type";
        }

        if (type.ValueKind != JsonValueKind.String)
        {
            return "record $type is not a string";
        }

        if (type.GetString() != collection)
        {
            return $"record $type {type.GetString()} is stored under {collection}";
        }

        return spaceType.HasCollection(collection) ? null : $"{collection} is not a collection of {spaceType.SpaceType} spaces";
    }
}
