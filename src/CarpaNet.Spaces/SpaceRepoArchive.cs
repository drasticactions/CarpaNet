using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using CarpaNet.Spaces.Internal;
using CarpaNet.Spaces.Star;

namespace CarpaNet.Spaces;

/// <summary>
/// An entry of a space repo archive: a record path and its DAG-CBOR bytes.
/// </summary>
public sealed class SpaceArchiveEntry
{
    internal SpaceArchiveEntry(string collection, string recordKey, string cid, byte[] bytes, JsonElement value)
    {
        Collection = collection;
        RecordKey = recordKey;
        Cid = cid;
        Bytes = bytes;
        Value = value;
    }

    /// <summary>Gets the collection.</summary>
    public string Collection { get; }

    /// <summary>Gets the record key.</summary>
    public string RecordKey { get; }

    /// <summary>Gets the CID of the bytes.</summary>
    public string Cid { get; }

    /// <summary>Gets the DAG-CBOR bytes.</summary>
    public byte[] Bytes { get; }

    /// <summary>Gets the value as JSON, for deserializing into a generated type.</summary>
    public JsonElement Value { get; }
}

/// <summary>
/// A space repo archive (STAR, <c>atproto-space-repo</c> profile). Entries are checked against the metadata's
/// <c>data</c> as they are read: all of them must be read before trusting any.
/// </summary>
public sealed class SpaceRepoArchive : IAsyncDisposable
{
    /// <summary>
    /// The archive profile.
    /// </summary>
    public const string StarType = "atproto-space-repo";

    /// <summary>
    /// The archive format version this package supports.
    /// </summary>
    public const long Version = 1;

    /// <summary>
    /// The maximum size of a record's encoding.
    /// </summary>
    public const int MaxRecordSize = 1024 * 1024;

    private readonly StarReader _reader;

    private SpaceRepoArchive(StarReader reader, long ver, string repo, string space, string rev, byte[] data)
    {
        _reader = reader;
        Ver = ver;
        Repo = repo;
        Space = space;
        Rev = rev;
        Data = data;
    }

    /// <summary>Gets the format version from the metadata.</summary>
    public long Ver { get; }

    /// <summary>Gets the repo DID from the metadata.</summary>
    public string Repo { get; }

    /// <summary>Gets the space URI from the metadata.</summary>
    public string Space { get; }

    /// <summary>Gets the revision from the metadata.</summary>
    public string Rev { get; }

    /// <summary>Gets the set hash digest from the metadata.</summary>
    public byte[] Data { get; }

    internal static StarReadOptions Limits => new()
    {
        MaxMetaLength = 64 * 1024,
        MaxKeyLength = 4 * 1024,
        MaxValueLength = MaxRecordSize,
    };

    /// <summary>
    /// Opens an archive. The metadata is not authenticated on its own; entries are still checked against it.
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
            var meta = reader.Meta;
            long ver;
            string repo;
            string space;
            string rev;
            byte[] data;
            try
            {
                if (meta.GetProperty("$type").GetString() != StarType)
                {
                    throw new FormatException($"$type must be {StarType}");
                }

                ver = meta.GetProperty("ver").GetInt64();
                repo = meta.GetProperty("repo").GetString()!;
                space = meta.GetProperty("space").GetString()!;
                rev = meta.GetProperty("rev").GetString()!;
                data = Bytes.FromBase64Lenient(meta.GetProperty("data").GetProperty("$bytes").GetString()!);
                if (!ATSyntax.IsDid(repo) || !ATSpaceUri.TryParse(space, out _) || !ATSyntax.IsTid(rev))
                {
                    throw new FormatException("invalid metadata fields");
                }
            }
            catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException)
            {
                throw new SpaceRepoVerificationException($"invalid repo metadata: {ex.Message}", ex);
            }

            if (ver != Version)
            {
                throw new SpaceRepoVerificationException($"unsupported commit version: {ver}");
            }

            return new SpaceRepoArchive(reader, ver, repo, space, rev, data);
        }
        catch
        {
            await reader.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Reads every entry and returns them once they match the metadata's <c>data</c>.
    /// </summary>
    public async Task<IReadOnlyList<SpaceArchiveEntry>> ReadAllAsync(CancellationToken cancellationToken = default)
    {
        var entries = new List<SpaceArchiveEntry>();
        await foreach (var entry in ReadEntriesAsync(cancellationToken).ConfigureAwait(false))
        {
            entries.Add(entry);
        }

        return entries;
    }

    /// <summary>
    /// Streams the entries. Throws once the archive ends if they do not match the metadata's <c>data</c>.
    /// </summary>
    /// <exception cref="SpaceRepoVerificationException">An entry is malformed or out of order, or the entries do not match.</exception>
    public async IAsyncEnumerable<SpaceArchiveEntry> ReadEntriesAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var hash = new LtHash();
        byte[]? prevKey = null;

        await using var pairs = ReadPairsAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
        while (await pairs.MoveNextAsync().ConfigureAwait(false))
        {
            var pair = pairs.Current;
            var path = Encoding.UTF8.GetString(pair.Key);
            var (collection, rkey) = ParseRecordPath(path);

            if (prevKey != null && Bytes.Compare(pair.Key, prevKey) <= 0)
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

            var cid = Drisl.CidForBytes(pair.Value).Value;
            hash.AddRecord(collection, rkey, cid);
            yield return new SpaceArchiveEntry(collection, rkey, cid, pair.Value, value);
        }

        if (!hash.Matches(Data))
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
}
