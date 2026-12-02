using System.Reflection;
using System.Text.Json;
using CarpaNet.Cbor;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace CarpaNet.UnitTests.Generation;

public class SpaceGenerationTests
{
    private const string ForumSpace = """
        {
          "lexicon": 1,
          "id": "com.example.forum",
          "defs": {
            "main": {
              "type": "space",
              "key": "any",
              "title": "Example \"Forum\"",
              "collections": ["com.example.forum.thread", "com.example.forum.reply"]
            }
          }
        }
        """;

    private const string Bookmarks = """
        {
          "lexicon": 1,
          "id": "com.example.bookmarks",
          "defs": {
            "main": { "type": "space", "key": "literal:self", "collections": [] }
          }
        }
        """;

    private const string Thread = """
        {
          "lexicon": 1,
          "id": "com.example.forum.thread",
          "defs": {
            "main": {
              "type": "record",
              "key": "tid",
              "record": {
                "type": "object",
                "required": ["title", "space"],
                "properties": {
                  "title": { "type": "string" },
                  "space": { "type": "string", "format": "space-ref" },
                  "origin": { "type": "string", "format": "space-ref" }
                }
              }
            }
          }
        }
        """;

    private const string GetThing = """
        {
          "lexicon": 1,
          "id": "com.example.getThing",
          "defs": {
            "main": {
              "type": "query",
              "parameters": {
                "type": "params",
                "required": ["space"],
                "properties": {
                  "space": { "type": "string", "format": "space-ref" },
                  "other": { "type": "string", "format": "space-ref" }
                }
              },
              "output": {
                "encoding": "application/json",
                "schema": {
                  "type": "object",
                  "required": ["space"],
                  "properties": { "space": { "type": "string", "format": "space-ref" } }
                }
              }
            }
          }
        }
        """;

    private static readonly Lazy<GeneratorTestHarness.GeneratorRun> Run = new(() =>
        GeneratorTestHarness.Run(new[] { ForumSpace, Bookmarks, Thread, GetThing }));

    private static readonly Lazy<Assembly> Generated = new(() => GeneratorTestHarness.CompileAndLoad(Run.Value));

    [Fact]
    public void SpaceDef_EmitsDescriptor()
    {
        var type = Generated.Value.GetTypes().Single(t => t.Name == "ForumSpace");
        var instance = (ISpaceType)type.GetField("Instance")!.GetValue(null)!;

        Assert.Equal("com.example.forum", instance.SpaceType);
        Assert.Equal("any", instance.KeyType);
        Assert.Equal("Example \"Forum\"", instance.Title);
        Assert.Equal(new[] { "com.example.forum.thread", "com.example.forum.reply" }, instance.Collections);
    }

    [Fact]
    public void SpaceDef_WithLiteralKeyAndNoTitle()
    {
        var type = Generated.Value.GetTypes().Single(t => t.Name == "BookmarksSpace");
        var instance = (ISpaceType)type.GetField("Instance")!.GetValue(null)!;

        Assert.Null(instance.Title);
        Assert.Empty(instance.Collections);
        Assert.Equal("self", instance.LiteralKey());
        Assert.Equal("at:space/did:plc:abc/com.example.bookmarks/self", instance.SpaceUriFor("did:plc:abc").Value);
    }

    [Fact]
    public void SpaceRef_MapsToATSpaceUri()
    {
        var thread = Generated.Value.GetTypes().Single(t => t.Name == "Thread");
        Assert.Equal(typeof(ATSpaceUri), thread.GetProperty("Space")!.PropertyType);
        Assert.Equal(typeof(ATSpaceUri?), thread.GetProperty("Origin")!.PropertyType);

        var output = Generated.Value.GetTypes().Single(t => t.Name == "GetThingOutput");
        Assert.Equal(typeof(ATSpaceUri), output.GetProperty("Space")!.PropertyType);
    }

    [Fact]
    public void SpaceRef_RoundTripsJsonAndCbor()
    {
        var thread = Generated.Value.GetTypes().Single(t => t.Name == "Thread");
        const string json = """{"$type":"com.example.forum.thread","title":"t","space":"at:space/did:plc:abc/com.example.forum/general"}""";
        var value = JsonSerializer.Deserialize(json, thread, JsonOptions())!;
        var space = (ATSpaceUri)thread.GetProperty("Space")!.GetValue(value)!;
        Assert.Equal("did:plc:abc", space.Authority);
        Assert.Equal("general", space.SpaceKey);

        var written = JsonSerializer.Serialize(value, thread, JsonOptions());
        Assert.Contains("\"space\":\"at:space/did:plc:abc/com.example.forum/general\"", written);

        var context = (CborSerializerContext)Generated.Value.GetType("CarpaNet.Cbor.ATProtoCborContext", throwOnError: true)!
            .GetProperty("Default")!.GetValue(null)!;
        var serialize = typeof(CborSerializerContext).GetMethod(nameof(CborSerializerContext.Serialize))!.MakeGenericMethod(thread);
        var bytes = (byte[])serialize.Invoke(context, new[] { value })!;
        var deserialize = typeof(CborSerializerContext).GetMethods().First(m => m.Name == nameof(CborSerializerContext.Deserialize) && m.IsGenericMethodDefinition && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(ReadOnlyMemory<byte>)).MakeGenericMethod(thread);
        var back = deserialize.Invoke(context, new object[] { new ReadOnlyMemory<byte>(bytes) })!;
        Assert.Equal(space, (ATSpaceUri)thread.GetProperty("Space")!.GetValue(back)!);
    }

    [Fact]
    public void SpaceRef_InvalidJson_Throws()
    {
        var thread = Generated.Value.GetTypes().Single(t => t.Name == "Thread");
        const string json = """{"$type":"com.example.forum.thread","title":"t","space":"at://did:plc:abc/com.example.forum/general"}""";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json, thread, JsonOptions()));
    }

    [Fact]
    public void SpaceRef_Parameters_AreFormatted()
    {
        Assert.Contains("(\"space\", Space.ToString()!)", Run.Value.AllSource);
        Assert.Contains("(\"other\", Other.ToString()!)", Run.Value.AllSource);
    }

    [Fact]
    public void DeclaredRecords_AreBoundToTheirSpace()
    {
        var bindings = Run.Value.Sources["SpaceRecordBindings.g.cs"];
        Assert.Contains("public partial class Thread : global::CarpaNet.Spaces.ISpaceRecord<global::ComExample.ForumSpace>", bindings);
        Assert.Contains("static string global::CarpaNet.Spaces.ISpaceRecord<global::ComExample.ForumSpace>.Collection => RecordType;", bindings);
        Assert.False(Run.Value.Sources.ContainsKey("SpaceHelpers.g.cs"));
    }

    [Fact]
    public void WithoutCarpaNetSpaces_NoBindingsAreEmitted()
    {
        var run = GeneratorTestHarness.Run(new[] { ForumSpace, Thread }, excludeAssemblies: new[] { "CarpaNet.Spaces" });
        GeneratorTestHarness.AssertCompiles(run);
        Assert.False(run.Sources.ContainsKey("SpaceRecordBindings.g.cs"));
        Assert.Contains("class ForumSpace", run.AllSource);
    }

    [Fact]
    public void Bindings_ConstrainGenericCodeToDeclaredCollections()
    {
        const string code = """
            public static class Use
            {
                public static string Collection<T>() where T : CarpaNet.Spaces.ISpaceRecord<ComExample.ForumSpace> => T.Collection;
                public static string Declared() => Collection<ComExample.Forum.Thread>();
            }
            """;
        const string undeclared = """
            public static class UseBad
            {
                public static string Collection<T>() where T : CarpaNet.Spaces.ISpaceRecord<ComExample.BookmarksSpace> => T.Collection;
                public static string Undeclared() => Collection<ComExample.Forum.Thread>();
            }
            """;
        var options = new CSharpParseOptions(LanguageVersion.Latest);
        var ok = Run.Value.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(code, options));
        Assert.Empty(ok.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));

        var bad = Run.Value.Compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(undeclared, options));
        Assert.Contains(bad.GetDiagnostics(), d => d.Id == "CS0311");
    }

    private static JsonSerializerOptions JsonOptions()
    {
        var contextType = Generated.Value.GetType("CarpaNet.Json.ATProtoJsonContext", throwOnError: true)!;
        return (JsonSerializerOptions)contextType.GetProperty("DefaultOptions")!.GetValue(null)!;
    }
}
