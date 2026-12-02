using System.Text.Json;
using CarpaNet.Spaces;

namespace CarpaNet.UnitTests.Spaces;

// Vectors generated from the reference TypeScript packages (see fixtures/gen)
internal static class SpaceFixtures
{
    public static JsonElement Load(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Spaces", "fixtures", name);
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.Clone();
    }

    public static byte[] Hex(string value) => Convert.FromHexString(value);

    public static byte[] Hex(JsonElement value) => Convert.FromHexString(value.GetString()!);

    public static SpaceKeyPair Key(JsonElement info) =>
        SpaceKeyPair.Import(Hex(info.GetProperty("d")), Hex(info.GetProperty("x")), Hex(info.GetProperty("y")));

    public static Func<string, string?> Headers(JsonElement headers)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in headers.EnumerateObject())
        {
            map[p.Name] = p.Value.GetString()!;
        }

        return name => map.TryGetValue(name, out var v) ? v : null;
    }

    public static Func<string, string?> Headers(IDictionary<string, string> headers)
    {
        var map = new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase);
        return name => map.TryGetValue(name, out var v) ? v : null;
    }
}
