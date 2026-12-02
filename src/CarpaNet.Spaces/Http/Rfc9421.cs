using System.Text;
using CarpaNet.Spaces.Internal;

namespace CarpaNet.Spaces.Http;

// RFC 9421 helpers shared by credential signatures and MACs
internal static class Rfc9421
{
    public sealed class Requirements
    {
        public Requirements(string tag, IReadOnlyList<SfItem> components, string alg, string keyId)
        {
            Tag = tag;
            Components = components;
            Alg = alg;
            KeyId = keyId;
        }

        public string Tag { get; }

        public IReadOnlyList<SfItem> Components { get; }

        public string Alg { get; }

        public string KeyId { get; }
    }

    // A covered component list without parameters, e.g. ("authorization" "atproto-space-audience")
    public static string FormatComponents(IReadOnlyList<SfItem> components)
    {
        return StructuredFields.SerializeInnerList(new SfInnerList(components));
    }

    // The signature base (RFC 9421 §2.5) for components whose values are given in order
    public static byte[] SignatureBase(IReadOnlyList<SfItem> components, IReadOnlyList<string> values, string signatureParams)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < components.Count; i++)
        {
            sb.Append(StructuredFields.SerializeItem(components[i])).Append(": ").Append(values[i].Trim()).Append('\n');
        }

        sb.Append("\"@signature-params\": ").Append(signatureParams);
        return Bytes.Utf8(sb.ToString());
    }

    // The members of a Signature-Input or Accept-Signature field tagged `tag`
    public static List<(string Label, SfInnerList Params)> MembersWithTag(SfDictionary members, string tag)
    {
        var tagged = new List<(string, SfInnerList)>();
        foreach (var entry in members.Entries)
        {
            if (entry.Value is SfInnerList list && list.Parameters.GetString("tag") == tag)
            {
                tagged.Add((entry.Key, list));
            }
        }

        return tagged;
    }

    // Finds the one signature tagged with the required tag and checks it meets the requirements
    public static (string SignatureParams, byte[] Signature) FindSignature(
        string? inputField,
        string? signatureField,
        Requirements required,
        Func<string, Exception> error)
    {
        if (inputField == null || signatureField == null)
        {
            throw error("missing or malformed signature headers");
        }

        SfDictionary inputs;
        SfDictionary signatures;
        try
        {
            inputs = StructuredFields.ParseDictionary(inputField);
            signatures = StructuredFields.ParseDictionary(signatureField);
        }
        catch (FormatException)
        {
            throw error("missing or malformed signature headers");
        }

        var tagged = MembersWithTag(inputs, required.Tag);
        if (tagged.Count > 1)
        {
            throw error($"more than one signature with tag \"{required.Tag}\"");
        }

        var signature = tagged.Count == 1 ? GetSignature(signatures, tagged[0].Label) : null;
        if (signature == null)
        {
            throw error($"missing or malformed signature with tag \"{required.Tag}\"");
        }

        var list = tagged[0].Params;
        var expected = FormatComponents(required.Components);
        if (FormatComponents(list.Items) != expected)
        {
            throw error($"signature must cover exactly {expected}, in order");
        }

        if (list.Parameters.TryGet("alg", out var alg) && !Equals(alg, required.Alg))
        {
            throw error($"signature algorithm must be {required.Alg}");
        }

        if (list.Parameters.TryGet("keyid", out var keyId) && !Equals(keyId, required.KeyId))
        {
            throw error("signature keyid does not match the expected key");
        }

        return (StructuredFields.SerializeInnerList(list), signature);
    }

    private static byte[]? GetSignature(SfDictionary signatures, string label)
    {
        if (!signatures.TryGet(label, out var member) ||
            member is not SfItem item ||
            item.Value is not byte[] bytes ||
            item.Parameters.Count != 0)
        {
            return null;
        }

        return bytes;
    }
}
