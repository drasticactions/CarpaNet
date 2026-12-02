using System.Buffers.Binary;
using System.Security.Cryptography;
using CarpaNet.Spaces.Internal;

namespace CarpaNet.Spaces;

/// <summary>
/// A homomorphic set hash. Each element expands with BLAKE3 to 1024 little-endian u16 lanes,
/// which are summed into the state mod 2^16, so the state depends only on the current set.
/// </summary>
public sealed class LtHash : IEquatable<LtHash>
{
    /// <summary>
    /// The size of the state in bytes.
    /// </summary>
    public const int StateBytes = Lanes * 2;

    private const int Lanes = 1024;

    private readonly byte[] _state = new byte[StateBytes];

    /// <summary>
    /// Creates an empty set hash.
    /// </summary>
    public LtHash()
    {
    }

    /// <summary>
    /// Creates a set hash from a saved state.
    /// </summary>
    public LtHash(ReadOnlySpan<byte> state)
    {
        if (state.Length != StateBytes)
        {
            throw new ArgumentException($"LtHash state must be {StateBytes} bytes, got {state.Length}.", nameof(state));
        }

        state.CopyTo(_state);
    }

    /// <summary>
    /// Adds an element.
    /// </summary>
    public LtHash Add(string element)
    {
        var lanes = Expand(element);
        for (var i = 0; i < StateBytes; i += 2)
        {
            var sum = (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(_state.AsSpan(i)) + BinaryPrimitives.ReadUInt16LittleEndian(lanes.AsSpan(i)));
            BinaryPrimitives.WriteUInt16LittleEndian(_state.AsSpan(i), sum);
        }

        return this;
    }

    /// <summary>
    /// Removes an element.
    /// </summary>
    public LtHash Remove(string element)
    {
        var lanes = Expand(element);
        for (var i = 0; i < StateBytes; i += 2)
        {
            var diff = (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(_state.AsSpan(i)) - BinaryPrimitives.ReadUInt16LittleEndian(lanes.AsSpan(i)));
            BinaryPrimitives.WriteUInt16LittleEndian(_state.AsSpan(i), diff);
        }

        return this;
    }

    /// <summary>
    /// Gets a copy of the state, for persistence.
    /// </summary>
    public byte[] State() => (byte[])_state.Clone();

    /// <summary>
    /// Gets the SHA-256 digest of the state.
    /// </summary>
    public byte[] Digest() => SHA256.HashData(_state);

    /// <summary>
    /// Gets whether the set is empty.
    /// </summary>
    public bool IsEmpty
    {
        get
        {
            foreach (var b in _state)
            {
                if (b != 0)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <inheritdoc/>
    public bool Equals(LtHash? other) => other != null && _state.AsSpan().SequenceEqual(other._state);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is LtHash other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => BinaryPrimitives.ReadInt32LittleEndian(Digest());

    private static byte[] Expand(string element)
    {
        var output = new byte[StateBytes];
        Blake3.Hasher.Hash(Bytes.Utf8(element), output);
        return output;
    }
}
