using System.Runtime.CompilerServices;
using System.Text.Json;
using CarpaNet.Spaces.Internal;

namespace CarpaNet.Spaces.Star;

/// <summary>
/// Length limits for reading a STAR archive. STAR sets none of its own.
/// </summary>
public sealed class StarReadOptions
{
    /// <summary>Gets or sets the maximum metadata length.</summary>
    public long MaxMetaLength { get; set; } = long.MaxValue;

    /// <summary>Gets or sets the maximum key length.</summary>
    public long MaxKeyLength { get; set; } = long.MaxValue;

    /// <summary>Gets or sets the maximum value length.</summary>
    public long MaxValueLength { get; set; } = long.MaxValue;
}

/// <summary>
/// A key/value pair of a STAR archive.
/// </summary>
public sealed class StarPair
{
    /// <summary>
    /// Creates a pair.
    /// </summary>
    public StarPair(byte[] key, byte[] value)
    {
        Key = key;
        Value = value;
    }

    /// <summary>Gets the key.</summary>
    public byte[] Key { get; }

    /// <summary>Gets the value.</summary>
    public byte[] Value { get; }
}

/// <summary>
/// Reads a STAR archive (<c>application/vnd.dasl.star</c>): a DAG-CBOR metadata header, then
/// key/value pairs each preceded by <c>0x01</c>, then <c>0x00</c>. Lengths are shortest-form varints.
/// </summary>
public sealed class StarReader : IAsyncDisposable
{
    private static readonly byte[] Magic = { 0x2a, 0x6c, 0x01, 0x00 };
    private const byte ControlPair = 0x01;
    private const byte ControlEnd = 0x00;
    private const int MaxVarintBytes = 9;

    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private readonly StarReadOptions _options;
    private readonly byte[] _buffer = new byte[16 * 1024];
    private int _bufferPos;
    private int _bufferLength;
    private bool _pairsRead;

    private StarReader(Stream stream, bool leaveOpen, StarReadOptions options, byte[] metaBytes, JsonElement meta, string metaType)
    {
        _stream = stream;
        _leaveOpen = leaveOpen;
        _options = options;
        MetaBytes = metaBytes;
        Meta = meta;
        MetaType = metaType;
    }

    private StarReader(Stream stream, bool leaveOpen, StarReadOptions options)
        : this(stream, leaveOpen, options, Array.Empty<byte>(), default, string.Empty)
    {
    }

    /// <summary>Gets the raw DAG-CBOR metadata.</summary>
    public byte[] MetaBytes { get; private set; }

    /// <summary>Gets the decoded metadata.</summary>
    public JsonElement Meta { get; private set; }

    /// <summary>Gets the metadata's <c>$type</c>, which names the archive's profile.</summary>
    public string MetaType { get; private set; }

    /// <summary>
    /// Opens an archive, reading its header. Pairs are read lazily with <see cref="ReadPairsAsync"/>.
    /// </summary>
    /// <exception cref="StarFormatException">The header is malformed or exceeds a limit.</exception>
    public static async Task<StarReader> OpenAsync(Stream stream, StarReadOptions? options = null, bool leaveOpen = false, CancellationToken cancellationToken = default)
    {
        var reader = new StarReader(stream ?? throw new ArgumentNullException(nameof(stream)), leaveOpen, options ?? new StarReadOptions());
        try
        {
            var magic = await reader.ReadExactAsync(Magic.Length, cancellationToken).ConfigureAwait(false);
            if (!magic.AsSpan().SequenceEqual(Magic))
            {
                throw new StarFormatException("invalid magic bytes");
            }

            var metaBytes = await reader.ReadFrameAsync(reader._options.MaxMetaLength, cancellationToken).ConfigureAwait(false);
            reader.MetaBytes = metaBytes;
            (reader.Meta, reader.MetaType) = ParseMeta(metaBytes);
            return reader;
        }
        catch
        {
            await reader.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Reads the pairs to the end of the archive. Can be enumerated once.
    /// </summary>
    /// <exception cref="StarFormatException">The archive is malformed or exceeds a limit.</exception>
    public async IAsyncEnumerable<StarPair> ReadPairsAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (_pairsRead)
        {
            throw new InvalidOperationException("The pairs were already read.");
        }

        _pairsRead = true;
        while (true)
        {
            var control = await ReadByteAsync(cancellationToken).ConfigureAwait(false);
            if (control == ControlEnd)
            {
                break;
            }

            if (control != ControlPair)
            {
                throw new StarFormatException($"invalid control byte: {control}");
            }

            var key = await ReadFrameAsync(_options.MaxKeyLength, cancellationToken).ConfigureAwait(false);
            var value = await ReadFrameAsync(_options.MaxValueLength, cancellationToken).ConfigureAwait(false);
            yield return new StarPair(key, value);
        }

        if (await FillAsync(cancellationToken).ConfigureAwait(false) > 0)
        {
            throw new StarFormatException("unexpected bytes after end of archive");
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (!_leaveOpen)
        {
            await _stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static (JsonElement Meta, string Type) ParseMeta(byte[] bytes)
    {
        JsonElement meta;
        try
        {
            meta = Drisl.Decode(bytes);
        }
        catch (FormatException ex)
        {
            throw new StarFormatException("invalid metadata", ex);
        }

        if (meta.ValueKind != JsonValueKind.Object ||
            !meta.TryGetProperty("$type", out var type) ||
            type.ValueKind != JsonValueKind.String)
        {
            throw new StarFormatException("metadata must be a map with a $type");
        }

        // The decoder accepts some non-canonical forms, so check that the metadata re-encodes the same
        if (!Drisl.Encode(meta).AsSpan().SequenceEqual(bytes))
        {
            throw new StarFormatException("metadata is not canonical DRISL");
        }

        return (meta, type.GetString()!);
    }

    private async Task<byte[]> ReadFrameAsync(long maxLength, CancellationToken cancellationToken)
    {
        var length = await ReadVarintAsync(cancellationToken).ConfigureAwait(false);
        if (length > (ulong)maxLength)
        {
            throw new StarFormatException($"length {length} exceeds limit of {maxLength}");
        }

        if (length > int.MaxValue)
        {
            throw new StarFormatException($"length {length} is too large");
        }

        return await ReadExactAsync((int)length, cancellationToken).ConfigureAwait(false);
    }

    // Unsigned varint: 7 bits per byte, least significant first; STAR forbids padding
    private async Task<ulong> ReadVarintAsync(CancellationToken cancellationToken)
    {
        ulong value = 0;
        for (var i = 0; i < MaxVarintBytes; i++)
        {
            var b = await ReadByteAsync(cancellationToken).ConfigureAwait(false);
            value |= (ulong)(b & 0x7f) << (7 * i);
            if (b < 0x80)
            {
                if (b == 0 && i > 0)
                {
                    throw new StarFormatException("non-canonical varint");
                }

                return value;
            }
        }

        throw new StarFormatException("varint too long");
    }

    private async Task<byte> ReadByteAsync(CancellationToken cancellationToken)
    {
        if (_bufferPos == _bufferLength && await FillAsync(cancellationToken).ConfigureAwait(false) == 0)
        {
            throw new StarFormatException("unexpected end of archive");
        }

        return _buffer[_bufferPos++];
    }

    private async Task<byte[]> ReadExactAsync(int length, CancellationToken cancellationToken)
    {
        var result = new byte[length];
        var offset = 0;
        while (offset < length)
        {
            if (_bufferPos == _bufferLength && await FillAsync(cancellationToken).ConfigureAwait(false) == 0)
            {
                throw new StarFormatException("unexpected end of archive");
            }

            var count = Math.Min(length - offset, _bufferLength - _bufferPos);
            Buffer.BlockCopy(_buffer, _bufferPos, result, offset, count);
            _bufferPos += count;
            offset += count;
        }

        return result;
    }

    private async Task<int> FillAsync(CancellationToken cancellationToken)
    {
        if (_bufferPos < _bufferLength)
        {
            return _bufferLength - _bufferPos;
        }

        _bufferPos = 0;
        _bufferLength = await _stream.ReadAsync(_buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
        return _bufferLength;
    }
}
