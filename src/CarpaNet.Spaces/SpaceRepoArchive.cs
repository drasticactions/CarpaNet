using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using CarpaNet.Spaces.Internal;
using CarpaNet.Spaces.Star;

namespace CarpaNet.Spaces;

/// <summary>
/// A record of a space repo, read from its archive.
/// </summary>
public sealed class SpaceRepoRecord
{
    /// <summary>
    /// Creates a record.
    /// </summary>
    public SpaceRepoRecord(string collection, string recordKey, ATCid cid, byte[] bytes, JsonElement value)
    {
        Collection = collection;
        RecordKey = recordKey;
        Cid = cid;
        Bytes = bytes;
        Value = value;
    }

    /// <summary>Gets the collection NSID.</summary>
    public string Collection { get; }

    /// <summary>Gets the record key.</summary>
    public string RecordKey { get; }

    /// <summary>Gets the record CID.</summary>
    public ATCid Cid { get; }

    /// <summary>Gets the record's DAG-CBOR bytes.</summary>
    public byte[] Bytes { get; }

    /// <summary>Gets the record as JSON.</summary>
    public JsonElement Value { get; }
}

/// <summary>
/// A space repo read from a STAR archive (<c>atproto-space-repo</c> profile). Its records are checked
/// against the commit as they are read: all of them must be read before trusting any.
/// </summary>
public sealed class SpaceRepoArchive : IAsyncDisposable
{
    /// <summary>
    /// The archive profile.
    /// </summary>
    public const string StarType = "atproto-space-repo";

    /// <summary>
    /// The maximum size of a record's encoding.
    /// </summary>
    public const int MaxRecordSize = 1024 * 1024;

    private readonly StarReader _reader;

    private SpaceRepoArchive(StarReader reader, SpaceCommit commit)
    {
        _reader = reader;
        Commit = commit;
    }

    /// <summary>
    /// Gets the repo commit from the archive's metadata. Not authenticated on its own.
    /// </summary>
    public SpaceCommit Commit { get; }

    internal static StarReadOptions Limits => new()
    {
        MaxMetaLength = 64 * 1024,
        MaxKeyLength = 4 * 1024,
        MaxValueLength = MaxRecordSize,
    };

    /// <summary>
    /// Opens a repo archive without authenticating its commit. Records are still checked against it.
    /// </summary>
    /// <exception cref="SpaceRepoVerificationException">The archive is malformed.</exception>
    public static async Task<SpaceRepoArchive> OpenAsync(Stream star, bool leaveOpen = false, CancellationToken cancellationToken = default)
    {
        StarReader reader;
        try
        {
            reader = await StarReader.OpenAsync(star, Limits, leaveOpen, cancellationToken).ConfigureAwait(false);
        }
        catch (StarFormatException ex)
        {
            throw new SpaceRepoVerificationException($"invalid repo archive: {ex.Message}", ex);
        }

        try
        {
            var commit = ParseMeta(reader.Meta);
            if (commit.Ver != SpaceCommit.CurrentVersion)
            {
                throw new SpaceRepoVerificationException($"unsupported commit version: {commit.Ver}");
            }

            return new SpaceRepoArchive(reader, commit);
        }
        catch
        {
            await reader.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Reads every record and returns them once the repo matches its commit.
    /// </summary>
    public async Task<IReadOnlyList<SpaceRepoRecord>> ReadAllAsync(CancellationToken cancellationToken = default)
    {
        var records = new List<SpaceRepoRecord>();
        await foreach (var record in ReadRecordsAsync(cancellationToken).ConfigureAwait(false))
        {
            records.Add(record);
        }

        return records;
    }

    /// <summary>
    /// Streams the records. Throws once the archive ends if the records do not match the commit.
    /// </summary>
    /// <exception cref="SpaceRepoVerificationException">A record is malformed or out of order, or the records do not match the commit.</exception>
    public async IAsyncEnumerable<SpaceRepoRecord> ReadRecordsAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var repo = new RepoCommit();
        byte[]? prevKey = null;

        await using var pairs = ReadPairsAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
        while (await pairs.MoveNextAsync().ConfigureAwait(false))
        {
            var pair = pairs.Current;
            var path = Encoding.UTF8.GetString(pair.Key);
            var (collection, rkey) = ParseRecordPath(path);

            if (prevKey != null && Internal.Bytes.Compare(pair.Key, prevKey) <= 0)
            {
                throw new SpaceRepoVerificationException($"records out of order at {path}");
            }

            prevKey = pair.Key;

            if (!Drisl.IsMap(pair.Value))
            {
                throw new SpaceRepoVerificationException($"invalid record at {path}");
            }

            JsonElement value;
            try
            {
                value = Drisl.Decode(pair.Value);
            }
            catch (FormatException ex)
            {
                throw new SpaceRepoVerificationException($"invalid record cbor at {path}", ex);
            }

            var cid = Drisl.CidForBytes(pair.Value);
            repo.Add(collection, rkey, cid);
            yield return new SpaceRepoRecord(collection, rkey, cid, pair.Value, value);
        }

        if (!repo.Matches(Commit))
        {
            throw new SpaceRepoVerificationException("records do not match the commit data");
        }
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => _reader.DisposeAsync();

    /// <summary>
    /// Splits a record path into its collection and record key.
    /// </summary>
    /// <exception cref="SpaceRepoVerificationException">The path is not valid.</exception>
    public static (string Collection, string RecordKey) ParseRecordPath(string path)
    {
        var parts = path.Split('/');
        if (parts.Length != 2)
        {
            throw new SpaceRepoVerificationException($"invalid record path: {path}");
        }

        if (!ATSyntax.IsNsid(parts[0]))
        {
            throw new SpaceRepoVerificationException($"invalid NSID in record path: {path}");
        }

        if (!ATSyntax.IsRecordKey(parts[1]))
        {
            throw new SpaceRepoVerificationException($"invalid record key in record path: {path}");
        }

        return (parts[0], parts[1]);
    }

    private async IAsyncEnumerable<StarPair> ReadPairsAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var e = _reader.ReadPairsAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
        while (true)
        {
            StarPair pair;
            try
            {
                if (!await e.MoveNextAsync().ConfigureAwait(false))
                {
                    yield break;
                }

                pair = e.Current;
            }
            catch (StarFormatException ex)
            {
                throw new SpaceRepoVerificationException($"invalid repo archive: {ex.Message}", ex);
            }

            yield return pair;
        }
    }

    internal static SpaceCommit ParseMeta(JsonElement meta)
    {
        try
        {
            if (meta.GetProperty("$type").GetString() != StarType)
            {
                throw new SpaceRepoVerificationException($"invalid repo metadata: $type must be {StarType}");
            }

            return ParseCommit(meta);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new SpaceRepoVerificationException($"invalid repo metadata: {ex.Message}", ex);
        }
    }

    // Reads com.atproto.space.defs#commit from its JSON form
    internal static SpaceCommit ParseCommit(JsonElement value)
    {
        var ver = value.GetProperty("ver").GetInt64();
        var repo = value.GetProperty("repo").GetString()!;
        var space = value.GetProperty("space").GetString()!;
        var rev = value.GetProperty("rev").GetString()!;
        var data = Internal.Bytes.FromBase64Lenient(value.GetProperty("data").GetProperty("$bytes").GetString()!);
        if (!ATSyntax.IsDid(repo) || !ATSpaceUri.TryParse(space, out _) || !ATSyntax.IsTid(rev))
        {
            throw new FormatException("invalid commit fields");
        }

        return new SpaceCommit(ver, repo, space, rev, data);
    }
}
