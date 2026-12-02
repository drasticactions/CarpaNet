using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CarpaNet;

/// <summary>
/// JSON converter for lexicon <c>bytes</c> values, written as <c>{"$bytes": "&lt;base64&gt;"}</c>.
/// A plain base64 string is also accepted when reading.
/// </summary>
public sealed class ATBytesJsonConverter : JsonConverter<byte[]>
{
    private const string BytesKey = "$bytes";

    /// <inheritdoc/>
    public override byte[]? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                return null;
            case JsonTokenType.String:
                return Decode(reader.GetString()!);
            case JsonTokenType.StartObject:
                byte[]? value = null;
                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    if (reader.TokenType != JsonTokenType.PropertyName)
                    {
                        throw new JsonException("Invalid $bytes object.");
                    }

                    var name = reader.GetString();
                    reader.Read();
                    if (name == BytesKey && reader.TokenType == JsonTokenType.String)
                    {
                        value = Decode(reader.GetString()!);
                    }
                    else
                    {
                        reader.Skip();
                    }
                }

                return value ?? throw new JsonException("Missing $bytes value.");
            default:
                throw new JsonException($"Unexpected token {reader.TokenType} for bytes.");
        }
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, byte[] value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString(BytesKey, Convert.ToBase64String(value).TrimEnd('='));
        writer.WriteEndObject();
    }

    private static byte[] Decode(string value)
    {
        var s = value.TrimEnd('=');
        switch (s.Length % 4)
        {
            case 2: s += "=="; break;
            case 3: s += "="; break;
            case 1: throw new JsonException("Invalid base64 length.");
        }

        try
        {
            return Convert.FromBase64String(s);
        }
        catch (FormatException ex)
        {
            throw new JsonException("Invalid base64 in bytes value.", ex);
        }
    }
}
