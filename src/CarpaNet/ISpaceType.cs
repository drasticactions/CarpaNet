using System.Collections.Generic;

namespace CarpaNet;

/// <summary>
/// A space type, declared by a lexicon def with <c>"type": "space"</c>.
/// The source generator emits one implementation per space def.
/// </summary>
public interface ISpaceType
{
    /// <summary>
    /// Gets the NSID of the space type, e.g. <c>com.example.forum</c>.
    /// </summary>
    string SpaceType { get; }

    /// <summary>
    /// Gets the key type of the space: <c>any</c>, <c>tid</c>, <c>nsid</c> or <c>literal:&lt;value&gt;</c>.
    /// </summary>
    string KeyType { get; }

    /// <summary>
    /// Gets the title shown on consent screens, if any.
    /// </summary>
    string? Title { get; }

    /// <summary>
    /// Gets the record collections the space type declares.
    /// </summary>
    IReadOnlyList<string> Collections { get; }
}

/// <summary>
/// Helpers for <see cref="ISpaceType"/>.
/// </summary>
public static class SpaceTypeExtensions
{
    private const string LiteralPrefix = "literal:";

    /// <summary>
    /// Gets the literal space key, or null when the key type is not a literal.
    /// </summary>
    public static string? LiteralKey(this ISpaceType spaceType)
    {
        return spaceType.KeyType.StartsWith(LiteralPrefix, System.StringComparison.Ordinal)
            ? spaceType.KeyType.Substring(LiteralPrefix.Length)
            : null;
    }

    /// <summary>
    /// Whether the space type declares a collection.
    /// </summary>
    public static bool HasCollection(this ISpaceType spaceType, string collection)
    {
        foreach (var c in spaceType.Collections)
        {
            if (c == collection)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Builds the URI of a space of this type. The key may be omitted for a literal key type.
    /// </summary>
    /// <exception cref="System.ArgumentException">The key does not fit the key type.</exception>
    public static ATSpaceUri SpaceUriFor(this ISpaceType spaceType, string authority, string? spaceKey = null)
    {
        var literal = spaceType.LiteralKey();
        if (spaceKey == null)
        {
            spaceKey = literal ?? throw new System.ArgumentException($"A space key is required for {spaceType.SpaceType} spaces.", nameof(spaceKey));
        }
        else if (literal != null && spaceKey != literal)
        {
            throw new System.ArgumentException($"The space key of {spaceType.SpaceType} spaces must be '{literal}'.", nameof(spaceKey));
        }
        else if (spaceType.KeyType == "tid" && !ATSyntax.IsTid(spaceKey))
        {
            throw new System.ArgumentException($"The space key of {spaceType.SpaceType} spaces must be a TID.", nameof(spaceKey));
        }
        else if (spaceType.KeyType == "nsid" && !ATSyntax.IsNsid(spaceKey))
        {
            throw new System.ArgumentException($"The space key of {spaceType.SpaceType} spaces must be an NSID.", nameof(spaceKey));
        }

        return ATSpaceUri.Create(authority, spaceType.SpaceType, spaceKey);
    }

    /// <summary>
    /// Whether a space URI is of this space type.
    /// </summary>
    public static bool IsTypeOf(this ISpaceType spaceType, ATSpaceUri uri) => uri.SpaceType == spaceType.SpaceType;
}
