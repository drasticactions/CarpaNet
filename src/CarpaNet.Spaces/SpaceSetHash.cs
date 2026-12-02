namespace CarpaNet.Spaces;

/// <summary>
/// The set hash of a space repo: an <see cref="LtHash"/> over one element per record. Its digest is a commit's <c>data</c>.
/// </summary>
public static class SpaceSetHash
{
    /// <summary>
    /// The element a record contributes: <c>{collection}/{rkey}/{cid}</c>.
    /// </summary>
    public static string Element(string collection, string recordKey, string cid) => $"{collection}/{recordKey}/{cid}";

    /// <summary>
    /// Adds a record.
    /// </summary>
    public static LtHash AddRecord(this LtHash hash, string collection, string recordKey, string cid) => hash.Add(Element(collection, recordKey, cid));

    /// <summary>
    /// Removes a record.
    /// </summary>
    public static LtHash RemoveRecord(this LtHash hash, string collection, string recordKey, string cid) => hash.Remove(Element(collection, recordKey, cid));

    /// <summary>
    /// Whether the set matches a commit's <c>data</c>. Check the commit's MAC first: on its own this says nothing about authenticity.
    /// </summary>
    public static bool Matches(this LtHash hash, byte[] data) => Internal.Bytes.TimingSafeEqual(hash.Digest(), data);
}
