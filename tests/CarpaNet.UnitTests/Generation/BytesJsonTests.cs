using System.Reflection;
using System.Text.Json;
using Xunit;

namespace CarpaNet.UnitTests.Generation;

public class BytesJsonTests
{
    private const string Lexicon = """
        {
          "lexicon": 1,
          "id": "com.example.bytes",
          "defs": {
            "main": {
              "type": "query",
              "output": {
                "encoding": "application/json",
                "schema": {
                  "type": "object",
                  "required": ["data"],
                  "properties": {
                    "data": { "type": "bytes" },
                    "extra": { "type": "bytes" },
                    "list": { "type": "array", "items": { "type": "bytes" } }
                  }
                }
              }
            }
          }
        }
        """;

    private static readonly Lazy<Assembly> Generated = new(() => GeneratorTestHarness.CompileAndLoad(GeneratorTestHarness.Run(new[] { Lexicon })));

    private static Type OutputType => Generated.Value.GetTypes().Single(t => t.Name == "BytesOutput");

    private static JsonSerializerOptions Options =>
        (JsonSerializerOptions)Generated.Value.GetType("CarpaNet.Json.ATProtoJsonContext", throwOnError: true)!.GetProperty("DefaultOptions")!.GetValue(null)!;

    [Fact]
    public void ReadsAndWritesTheBytesObjectForm()
    {
        var output = JsonSerializer.Deserialize("""{"data":{"$bytes":"AQID"},"list":[{"$bytes":"BA"}]}""", OutputType, Options)!;
        Assert.Equal(new byte[] { 1, 2, 3 }, (byte[])OutputType.GetProperty("Data")!.GetValue(output)!);
        Assert.Null(OutputType.GetProperty("Extra")!.GetValue(output));
        Assert.Equal(new byte[] { 4 }, ((List<byte[]>)OutputType.GetProperty("List")!.GetValue(output)!)[0]);

        var json = JsonSerializer.Serialize(output, OutputType, Options);
        Assert.Contains("\"data\":{\"$bytes\":\"AQID\"}", json);
        Assert.Contains("\"list\":[{\"$bytes\":\"BA\"}]", json);
        Assert.DoesNotContain("extra", json);
    }

    [Fact]
    public void AcceptsAPlainBase64String()
    {
        var output = JsonSerializer.Deserialize("""{"data":"AQID"}""", OutputType, Options)!;
        Assert.Equal(new byte[] { 1, 2, 3 }, (byte[])OutputType.GetProperty("Data")!.GetValue(output)!);
    }
}
