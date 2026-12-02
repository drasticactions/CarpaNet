using System.Reflection;
using System.Text.Json;
using CarpaNet.Spaces;
using CarpaNet.Spaces.Http;

var failures = 0;

async Task Check(string name, Func<Task<bool>> test)
{
    try
    {
        var ok = await test();
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}");
        failures += ok ? 0 : 1;
    }
    catch (Exception ex)
    {
        Console.WriteLine($"FAIL {name}: {ex}");
        failures++;
    }
}

JsonElement Load(string name)
{
    using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)!;
    return JsonDocument.Parse(stream).RootElement.Clone();
}

byte[] Hex(JsonElement e) => Convert.FromHexString(e.GetString()!);

SpaceKeyPair Key(JsonElement e) => SpaceKeyPair.Import(Hex(e.GetProperty("d")), Hex(e.GetProperty("x")), Hex(e.GetProperty("y")));

Func<string, string?> Headers(JsonElement e) => name =>
    e.EnumerateObject().FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Value is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

await Check("lthash", () =>
{
    foreach (var c in Load("lthash.json").GetProperty("cases").EnumerateArray())
    {
        var hash = new LtHash();
        foreach (var e in c.GetProperty("elements").EnumerateArray())
        {
            hash.Add(e.GetString()!);
        }

        if (Convert.ToHexString(hash.Digest()).ToLowerInvariant() != c.GetProperty("digest").GetString())
        {
            return Task.FromResult(false);
        }
    }

    return Task.FromResult(true);
});

await Check("kem", async () =>
{
    foreach (var c in Load("kem.json").GetProperty("cases").EnumerateArray())
    {
        var author = Key(c.GetProperty("author"));
        var encapsulation = await SpaceKem.EncapsulateAsync(author.DidKey, Key(c.GetProperty("ephemeral")));
        if (!encapsulation.SharedSecret.AsSpan().SequenceEqual(Hex(c.GetProperty("sharedSecret"))) ||
            !(await SpaceKem.DecapsulateAsync(author, encapsulation.KeyShare)).AsSpan().SequenceEqual(encapsulation.SharedSecret))
        {
            return false;
        }
    }

    return true;
});

await Check("kem random keys", async () =>
{
    var author = await SpaceKeyPair.GenerateAsync();
    var encapsulation = await SpaceKem.EncapsulateAsync(author.DidKey);
    return (await SpaceKem.DecapsulateAsync(author, encapsulation.KeyShare)).AsSpan().SequenceEqual(encapsulation.SharedSecret);
});

await Check("mac", async () =>
{
    var f = Load("mac.json");
    var encapsulation = new Encapsulation(f.GetProperty("keyShare").GetString()!, Hex(f.GetProperty("sharedSecret")));
    var v = f.GetProperty("commit").GetProperty("value");
    await SpaceMac.VerifyCommitAsync(v.GetProperty("ver").GetInt64(), v.GetProperty("repo").GetString()!, v.GetProperty("space").GetString()!, v.GetProperty("rev").GetString()!, Hex(v.GetProperty("data")), encapsulation, Headers(f.GetProperty("commit").GetProperty("headers")));
    var r = f.GetProperty("record");
    await SpaceMac.VerifyRecordAsync(r.GetProperty("uri").GetString()!, r.GetProperty("cid").GetString()!, encapsulation, Headers(r.GetProperty("headers")));
    return SpaceResponse.ValueMatchesCid(r.GetProperty("value"), r.GetProperty("cid").GetString()!);
});

await Check("credential signature", async () =>
{
    var f = Load("http-signature.json");
    var headers = await SpaceSignature.CreateHeadersAsync(f.GetProperty("authorization").GetString()!, f.GetProperty("audience").GetString()!, Key(f.GetProperty("key")));
    var sig = headers["Signature"];
    return headers["Signature-Input"] == f.GetProperty("headers").GetProperty("signature-input").GetString() &&
        Convert.FromBase64String(sig.Substring(5, sig.Length - 6)).Length == 64;
});

Console.WriteLine(failures == 0 ? "All checks passed" : $"{failures} check(s) failed");
return failures == 0 ? 0 : 1;
