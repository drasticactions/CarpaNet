using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CarpaNet;

/// <summary>
/// A reference to a permissioned space: <c>at:space/{authority}/{type}/{skey}</c>.
/// </summary>
[JsonConverter(typeof(ATSpaceUriJsonConverter))]
public readonly struct ATSpaceUri : IEquatable<ATSpaceUri>
{
    /// <summary>
    /// The prefix of every space URI.
    /// </summary>
    public const string Prefix = "at:space/";

    private ATSpaceUri(string authority, string spaceType, string spaceKey)
    {
        Authority = authority;
        SpaceType = spaceType;
        SpaceKey = spaceKey;
        Value = $"{Prefix}{authority}/{spaceType}/{spaceKey}";
    }

    /// <summary>
    /// Gets the URI string.
    /// </summary>
    public string Value { get; }

    /// <summary>
    /// Gets the DID of the space authority.
    /// </summary>
    public string Authority { get; }

    /// <summary>
    /// Gets the NSID of the space type.
    /// </summary>
    public string SpaceType { get; }

    /// <summary>
    /// Gets the space key.
    /// </summary>
    public string SpaceKey { get; }

    /// <summary>
    /// Gets whether this value holds a parsed URI (false for <c>default</c>).
    /// </summary>
    public bool IsValid => Value != null;

    /// <summary>
    /// Creates a space URI from its parts.
    /// </summary>
    /// <exception cref="ArgumentException">A part is not valid.</exception>
    public static ATSpaceUri Create(string authority, string spaceType, string spaceKey)
    {
        if (!ATSyntax.IsDid(authority))
        {
            throw new ArgumentException($"Invalid space authority DID: '{authority}'", nameof(authority));
        }

        if (!ATSyntax.IsNsid(spaceType))
        {
            throw new ArgumentException($"Invalid space type NSID: '{spaceType}'", nameof(spaceType));
        }

        if (!ATSyntax.IsRecordKey(spaceKey))
        {
            throw new ArgumentException($"Invalid space key: '{spaceKey}'", nameof(spaceKey));
        }

        return new ATSpaceUri(authority, spaceType, spaceKey);
    }

    /// <summary>
    /// Parses a space URI. A URI naming a record within a space is not a space URI.
    /// </summary>
    public static bool TryParse(string? value, out ATSpaceUri uri)
    {
        uri = default;
        if (value == null || !value.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var parts = value.Substring(Prefix.Length).Split('/');
        if (parts.Length != 3 ||
            !ATSyntax.IsDid(parts[0]) ||
            !ATSyntax.IsNsid(parts[1]) ||
            !ATSyntax.IsRecordKey(parts[2]))
        {
            return false;
        }

        uri = new ATSpaceUri(parts[0], parts[1], parts[2]);
        return true;
    }

    /// <summary>
    /// Parses a space URI.
    /// </summary>
    /// <exception cref="FormatException">The value is not a valid space URI.</exception>
    public static ATSpaceUri Parse(string value)
    {
        return TryParse(value, out var uri) ? uri : throw new FormatException($"Invalid space URI: '{value}'");
    }

    /// <summary>
    /// Gets the URI of a record in this space.
    /// </summary>
    public string RecordUri(string repo, string collection, string recordKey)
    {
        if (!ATSyntax.IsDid(repo))
        {
            throw new ArgumentException($"Invalid repo DID: '{repo}'", nameof(repo));
        }

        if (!ATSyntax.IsNsid(collection))
        {
            throw new ArgumentException($"Invalid collection NSID: '{collection}'", nameof(collection));
        }

        if (!ATSyntax.IsRecordKey(recordKey))
        {
            throw new ArgumentException($"Invalid record key: '{recordKey}'", nameof(recordKey));
        }

        return $"{Value}/{repo}/{collection}/{recordKey}";
    }

    /// <inheritdoc/>
    public bool Equals(ATSpaceUri other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is ATSpaceUri other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;

    /// <inheritdoc/>
    public override string ToString() => Value ?? string.Empty;

    /// <summary>Equality operator.</summary>
    public static bool operator ==(ATSpaceUri left, ATSpaceUri right) => left.Equals(right);

    /// <summary>Inequality operator.</summary>
    public static bool operator !=(ATSpaceUri left, ATSpaceUri right) => !left.Equals(right);
}

/// <summary>
/// JSON converter for <see cref="ATSpaceUri"/>.
/// </summary>
public sealed class ATSpaceUriJsonConverter : JsonConverter<ATSpaceUri>
{
    /// <inheritdoc/>
    public override ATSpaceUri Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var value = reader.GetString();
        return ATSpaceUri.TryParse(value, out var uri) ? uri : throw new JsonException($"Invalid space URI: '{value}'");
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, ATSpaceUri value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.Value);
    }
}
