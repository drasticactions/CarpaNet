using System.Formats.Cbor;
using System.Reflection;
using CarpaNet.Cbor;
using Xunit;

namespace CarpaNet.UnitTests.Generation;

public class OptionalCborPropertyTests
{
    private const string Lexicon = """
        {
          "lexicon": 1,
          "id": "com.example.optional",
          "defs": {
            "main": {
              "type": "record",
              "key": "tid",
              "record": {
                "type": "object",
                "required": ["name"],
                "properties": {
                  "name": { "type": "string" },
                  "did": { "type": "string", "format": "did" },
                  "uri": { "type": "string", "format": "at-uri" },
                  "handle": { "type": "string", "format": "handle" },
                  "ident": { "type": "string", "format": "at-identifier" },
                  "space": { "type": "string", "format": "space-ref" },
                  "link": { "type": "cid-link" },
                  "count": { "type": "integer" },
                  "flag": { "type": "boolean" },
                  "at": { "type": "string", "format": "datetime" }
                }
              }
            }
          }
        }
        """;

    private static readonly Lazy<GeneratorTestHarness.GeneratorRun> Run = new(() => GeneratorTestHarness.Run(new[] { Lexicon }));

    private static readonly Lazy<Assembly> Generated = new(() => GeneratorTestHarness.CompileAndLoad(Run.Value));

    private static Type RecordType => Generated.Value.GetTypes().Single(t => t.Name == "Optional");

    private static CborSerializerContext Context =>
        (CborSerializerContext)Generated.Value.GetType("CarpaNet.Cbor.ATProtoCborContext", throwOnError: true)!.GetProperty("Default")!.GetValue(null)!;

    private static byte[] Serialize(object value) =>
        (byte[])typeof(CborSerializerContext).GetMethod(nameof(CborSerializerContext.Serialize))!.MakeGenericMethod(RecordType).Invoke(Context, new[] { value })!;

    private static object Deserialize(byte[] bytes) =>
        typeof(CborSerializerContext).GetMethods()
            .First(m => m.Name == nameof(CborSerializerContext.Deserialize) && m.IsGenericMethodDefinition && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(ReadOnlyMemory<byte>))
            .MakeGenericMethod(RecordType)
            .Invoke(Context, new object[] { new ReadOnlyMemory<byte>(bytes) })!;

    private static List<string> Keys(byte[] bytes)
    {
        var reader = new CborReader(bytes, CborConformanceMode.Lax);
        var keys = new List<string>();
        var count = reader.ReadStartMap();
        for (var i = 0; i < count; i++)
        {
            keys.Add(reader.ReadTextString());
            reader.SkipValue();
        }

        return keys;
    }

    [Fact]
    public void UnsetOptionalProperties_AreOmitted_AndRoundTrip()
    {
        var record = Activator.CreateInstance(RecordType)!;
        RecordType.GetProperty("Name")!.SetValue(record, "n");

        var bytes = Serialize(record);
        Assert.Equal(new[] { "name", "$type" }.OrderBy(k => k), Keys(bytes).OrderBy(k => k));

        var back = Deserialize(bytes);
        foreach (var name in new[] { "Did", "Uri", "Handle", "Ident", "Space", "Link", "Count", "Flag", "At" })
        {
            Assert.Null(RecordType.GetProperty(name)!.GetValue(back));
        }
    }

    [Fact]
    public void SetOptionalProperties_RoundTrip()
    {
        var record = Activator.CreateInstance(RecordType)!;
        RecordType.GetProperty("Name")!.SetValue(record, "n");
        RecordType.GetProperty("Did")!.SetValue(record, new ATDid("did:plc:abc"));
        RecordType.GetProperty("Uri")!.SetValue(record, new ATUri("at://did:plc:abc/com.example.optional/1"));
        RecordType.GetProperty("Handle")!.SetValue(record, new ATHandle("alice.test"));
        RecordType.GetProperty("Ident")!.SetValue(record, new ATIdentifier("alice.test"));
        RecordType.GetProperty("Space")!.SetValue(record, ATSpaceUri.Parse("at:space/did:plc:abc/com.example.forum/general"));
        RecordType.GetProperty("Link")!.SetValue(record, new ATCid("bafyreie5737gdxlw5i64vzichcalba3z2v5n6icifvx5xytvske7mr3hpm"));
        RecordType.GetProperty("Count")!.SetValue(record, 0L);
        RecordType.GetProperty("Flag")!.SetValue(record, false);
        RecordType.GetProperty("At")!.SetValue(record, new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));

        var back = Deserialize(Serialize(record));
        Assert.Equal(new ATDid("did:plc:abc"), RecordType.GetProperty("Did")!.GetValue(back));
        Assert.Equal(new ATUri("at://did:plc:abc/com.example.optional/1"), RecordType.GetProperty("Uri")!.GetValue(back));
        Assert.Equal(new ATHandle("alice.test"), RecordType.GetProperty("Handle")!.GetValue(back));
        Assert.Equal("alice.test", RecordType.GetProperty("Ident")!.GetValue(back)!.ToString());
        Assert.Equal(ATSpaceUri.Parse("at:space/did:plc:abc/com.example.forum/general"), RecordType.GetProperty("Space")!.GetValue(back));
        Assert.Equal(new ATCid("bafyreie5737gdxlw5i64vzichcalba3z2v5n6icifvx5xytvske7mr3hpm"), RecordType.GetProperty("Link")!.GetValue(back));
        Assert.Equal(0L, RecordType.GetProperty("Count")!.GetValue(back));
        Assert.Equal(false, RecordType.GetProperty("Flag")!.GetValue(back));
        Assert.NotNull(RecordType.GetProperty("At")!.GetValue(back));
    }

    [Fact]
    public void ExplicitNulls_ReadAsUnset()
    {
        var writer = new CborWriter(CborConformanceMode.Lax);
        writer.WriteStartMap(7);
        writer.WriteTextString("name");
        writer.WriteTextString("n");
        foreach (var key in new[] { "did", "uri", "handle", "ident", "space", "link" })
        {
            writer.WriteTextString(key);
            writer.WriteNull();
        }

        writer.WriteEndMap();
        var back = Deserialize(writer.Encode());
        foreach (var name in new[] { "Did", "Uri", "Handle", "Ident", "Space", "Link" })
        {
            Assert.Null(RecordType.GetProperty(name)!.GetValue(back));
        }
    }

    [Fact]
    public void GeneratedCode_HasNoNullabilityWarnings()
    {
        var warnings = Run.Value.Compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Warning && d.Id.StartsWith("CS86", StringComparison.Ordinal))
            .Select(d => d.ToString())
            .ToList();
        Assert.Empty(warnings);
    }
}
