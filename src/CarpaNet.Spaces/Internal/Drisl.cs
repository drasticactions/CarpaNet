using System.Formats.Cbor;
using System.Security.Cryptography;
using System.Text.Json;
using CarpaNet.Cbor;

namespace CarpaNet.Spaces.Internal;

// DRISL (DAG-CBOR) to and from the atproto JSON data model ($link and $bytes)
internal static class Drisl
{
    private const CborTag CidTag = (CborTag)42;

    public static ATCid CidForBytes(byte[] cbor) => ATCid.FromSha256Hash(SHA256.HashData(cbor));

    public static ATCid CidForJson(JsonElement value) => CidForBytes(Encode(value));

    public static bool IsMap(byte[] cbor) => cbor.Length > 0 && (cbor[0] >> 5) == 5;

    // Throws FormatException on malformed input
    public static JsonElement Decode(byte[] cbor)
    {
        try
        {
            var reader = new CborReader(cbor, CborConformanceMode.Lax);
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                ReadValue(reader, writer, 0);
            }

            if (reader.BytesRemaining != 0)
            {
                throw new FormatException("unexpected bytes after value");
            }

            using var doc = JsonDocument.Parse(stream.ToArray());
            return doc.RootElement.Clone();
        }
        catch (CborContentException ex)
        {
            throw new FormatException(ex.Message, ex);
        }
        catch (InvalidOperationException ex)
        {
            throw new FormatException(ex.Message, ex);
        }
    }

    public static byte[] Encode(JsonElement value)
    {
        var writer = new CborWriter(CborConformanceMode.Lax);
        WriteValue(writer, value);
        return writer.Encode();
    }

    private static void ReadValue(CborReader reader, Utf8JsonWriter writer, int depth)
    {
        if (depth > 128)
        {
            throw new FormatException("value is nested too deeply");
        }

        switch (reader.PeekState())
        {
            case CborReaderState.UnsignedInteger:
            case CborReaderState.NegativeInteger:
                writer.WriteNumberValue(reader.ReadInt64());
                break;
            case CborReaderState.TextString:
                writer.WriteStringValue(reader.ReadTextString());
                break;
            case CborReaderState.ByteString:
                writer.WriteStartObject();
                writer.WriteString("$bytes", Convert.ToBase64String(reader.ReadByteString()).TrimEnd('='));
                writer.WriteEndObject();
                break;
            case CborReaderState.Boolean:
                writer.WriteBooleanValue(reader.ReadBoolean());
                break;
            case CborReaderState.Null:
                reader.ReadNull();
                writer.WriteNullValue();
                break;
            case CborReaderState.DoublePrecisionFloat:
            case CborReaderState.SinglePrecisionFloat:
            case CborReaderState.HalfPrecisionFloat:
                writer.WriteNumberValue(reader.ReadDouble());
                break;
            case CborReaderState.Tag:
                if (reader.ReadTag() != CidTag)
                {
                    throw new FormatException("unsupported CBOR tag");
                }

                var cid = reader.ReadByteString();
                if (cid.Length < 2 || cid[0] != 0x00)
                {
                    throw new FormatException("invalid CID link");
                }

                writer.WriteStartObject();
                writer.WriteString("$link", ATCid.FromBytes(cid.AsSpan(1).ToArray()).Value);
                writer.WriteEndObject();
                break;
            case CborReaderState.StartArray:
                reader.ReadStartArray();
                writer.WriteStartArray();
                while (reader.PeekState() != CborReaderState.EndArray)
                {
                    ReadValue(reader, writer, depth + 1);
                }

                reader.ReadEndArray();
                writer.WriteEndArray();
                break;
            case CborReaderState.StartMap:
                reader.ReadStartMap();
                writer.WriteStartObject();
                while (reader.PeekState() != CborReaderState.EndMap)
                {
                    if (reader.PeekState() != CborReaderState.TextString)
                    {
                        throw new FormatException("map keys must be strings");
                    }

                    writer.WritePropertyName(reader.ReadTextString());
                    ReadValue(reader, writer, depth + 1);
                }

                reader.ReadEndMap();
                writer.WriteEndObject();
                break;
            default:
                throw new FormatException($"unsupported CBOR value: {reader.PeekState()}");
        }
    }

    private static void WriteValue(CborWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
                writer.WriteNull();
                break;
            case JsonValueKind.True:
                writer.WriteBoolean(true);
                break;
            case JsonValueKind.False:
                writer.WriteBoolean(false);
                break;
            case JsonValueKind.String:
                writer.WriteTextString(value.GetString()!);
                break;
            case JsonValueKind.Number:
                if (value.TryGetInt64(out var l))
                {
                    writer.WriteInt64(l);
                }
                else
                {
                    writer.WriteDouble(value.GetDouble());
                }

                break;
            case JsonValueKind.Array:
                writer.WriteStartArray(value.GetArrayLength());
                foreach (var item in value.EnumerateArray())
                {
                    WriteValue(writer, item);
                }

                writer.WriteEndArray();
                break;
            case JsonValueKind.Object:
                WriteObject(writer, value);
                break;
            default:
                throw new FormatException($"unsupported JSON value: {value.ValueKind}");
        }
    }

    private static void WriteObject(CborWriter writer, JsonElement value)
    {
        var properties = new List<JsonProperty>();
        foreach (var property in value.EnumerateObject())
        {
            properties.Add(property);
        }

        if (properties.Count == 1 && properties[0].Value.ValueKind == JsonValueKind.String)
        {
            if (properties[0].Name == "$link")
            {
                var cid = new ATCid(properties[0].Value.GetString()!).ToBytes();
                var bytes = new byte[cid.Length + 1];
                cid.CopyTo(bytes, 1);
                writer.WriteTag(CidTag);
                writer.WriteByteString(bytes);
                return;
            }

            if (properties[0].Name == "$bytes")
            {
                writer.WriteByteString(Bytes.FromBase64Lenient(properties[0].Value.GetString()!));
                return;
            }
        }

        properties.Sort((a, b) => DagCborKeyComparer.Instance.Compare(a.Name, b.Name));
        writer.WriteStartMap(properties.Count);
        foreach (var property in properties)
        {
            writer.WriteTextString(property.Name);
            WriteValue(writer, property.Value);
        }

        writer.WriteEndMap();
    }
}
