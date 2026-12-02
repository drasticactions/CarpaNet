using System.Text.Json;
using CarpaNet.Spaces.Http;

namespace CarpaNet.Spaces.Internal;

// Checks a MAC'd response body against the request, before generated code reads it
internal static class SpaceVerifier
{
    public static async Task VerifyResponseAsync(
        string nsid,
        ATSpaceUri space,
        string repo,
        IEnumerable<KeyValuePair<string, string>>? parameters,
        byte[] body,
        Encapsulation encapsulation,
        Func<string, string?> getHeader,
        CancellationToken cancellationToken)
    {
        switch (nsid)
        {
            case "com.atproto.space.getRecord":
                var uri = space.RecordUri(repo, Param(parameters, "collection"), Param(parameters, "rkey"));
                using (var doc = ParseJson(body))
                {
                    await VerifyRecordAsync(doc.RootElement, uri, encapsulation, getHeader).ConfigureAwait(false);
                }

                break;

            case "com.atproto.space.getLatestCommit":
            case "com.atproto.space.listRepoOps":
                using (var doc = ParseJson(body))
                {
                    if (!doc.RootElement.TryGetProperty("commit", out var commit))
                    {
                        throw new SpaceRepoVerificationException("response has no commit");
                    }

                    await VerifyCommitAsync(ParseCommit(commit), space, repo, encapsulation, getHeader).ConfigureAwait(false);
                }

                break;

            case "com.atproto.space.getRepo":
                await using (var archive = await SpaceRepoArchive.OpenAsync(new MemoryStream(body), cancellationToken: cancellationToken).ConfigureAwait(false))
                {
                    await VerifyCommitAsync(archive.Commit, space, repo, encapsulation, getHeader).ConfigureAwait(false);
                    await archive.ReadAllAsync(cancellationToken).ConfigureAwait(false);
                }

                break;
        }
    }

    // A commit must be for the requested space and repo, of a known version, and covered by the MAC
    public static async Task VerifyCommitAsync(SpaceCommit commit, ATSpaceUri space, string repo, Encapsulation encapsulation, Func<string, string?> getHeader)
    {
        if (commit.Ver != SpaceCommit.CurrentVersion)
        {
            throw new SpaceRepoVerificationException($"unsupported commit version: {commit.Ver}");
        }

        if (commit.Repo != repo)
        {
            throw new SpaceRepoVerificationException($"commit is for another repo: {commit.Repo}");
        }

        if (commit.Space != space.Value)
        {
            throw new SpaceRepoVerificationException($"commit is for another space: {commit.Space}");
        }

        await SpaceMac.VerifyCommitAsync(commit, encapsulation, getHeader).ConfigureAwait(false);
    }

    // The record must be the one requested, covered by the MAC, and its value must encode to its cid
    public static async Task VerifyRecordAsync(JsonElement record, string uri, Encapsulation encapsulation, Func<string, string?> getHeader)
    {
        var recordUri = String(record, "uri");
        if (recordUri != uri)
        {
            throw new SpaceRepoVerificationException($"record is not the one requested: {recordUri}");
        }

        var cid = String(record, "cid");
        if (cid == null || !new ATCid(cid).IsValid)
        {
            throw new SpaceRepoVerificationException($"invalid record cid: {cid}");
        }

        await SpaceMac.VerifyRecordAsync(uri, cid, encapsulation, getHeader).ConfigureAwait(false);

        if (!record.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Object)
        {
            throw new SpaceRepoVerificationException("record has no value");
        }

        if (VerifyValueCid(value, cid) == false)
        {
            throw new SpaceRepoVerificationException("record value does not match its cid");
        }
    }

    public static bool VerifyValueCid(JsonElement value, string cid)
    {
        try
        {
            return Drisl.CidForJson(value).Value == cid;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static SpaceCommit ParseCommit(JsonElement commit)
    {
        try
        {
            return SpaceRepoArchive.ParseCommit(commit);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new SpaceRepoVerificationException($"invalid commit: {ex.Message}", ex);
        }
    }

    private static JsonDocument ParseJson(byte[] body)
    {
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            throw new SpaceRepoVerificationException("response is not valid JSON", ex);
        }
    }

    private static string? String(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string Param(IEnumerable<KeyValuePair<string, string>>? parameters, string name)
    {
        if (parameters != null)
        {
            foreach (var p in parameters)
            {
                if (p.Key == name)
                {
                    return p.Value;
                }
            }
        }

        throw new SpaceRepoVerificationException($"request has no {name}");
    }
}
