using System.Net;
using System.Net.Http;
using System.Text.Json;
using CarpaNet.Auth;
using CarpaNet.Identity;
using CarpaNet.Spaces.Http;
using CarpaNet.Spaces.Internal;

namespace CarpaNet.Spaces;

/// <summary>
/// A client for one space. Wraps another client and routes <c>com.atproto.space.*</c> requests for the space:
/// the user's own repo and all writes go through the inner client with the user's session; other repos and
/// space-wide reads go to their host with the space credential, signed, and verified against the host's MAC.
/// </summary>
/// <remarks>
/// Generated API methods work unchanged on this client. Requests for other methods or other spaces pass
/// through to the inner client.
/// </remarks>
public sealed class SpaceATProtoClient : IATProtoClient, IXrpcRequestClient, IDisposable
{
    private const string SpacePrefix = "com.atproto.space.";
    private const string AcceptSignatureHeader = "Accept-Signature";

    private readonly IXrpcRequestClient _xrpc;
    private readonly SpaceIdentity _identity;
    private readonly SpaceCredentialProvider _credentials;
    private readonly IdentityResolver? _ownedResolver;

    /// <summary>
    /// Creates a client for a space.
    /// </summary>
    /// <param name="inner">The client to send through: the user's session, or an unauthenticated client for a sync service.
    /// It must implement <see cref="IXrpcRequestClient"/>.</param>
    /// <param name="space">The space.</param>
    /// <param name="options">Options.</param>
    public SpaceATProtoClient(IATProtoClient inner, ATSpaceUri space, SpaceClientOptions? options = null)
    {
        Inner = inner ?? throw new ArgumentNullException(nameof(inner));
        if (!space.IsValid)
        {
            throw new ArgumentException("A space URI is required.", nameof(space));
        }

        _xrpc = inner as IXrpcRequestClient
            ?? throw new ArgumentException($"{inner.GetType().Name} does not implement {nameof(IXrpcRequestClient)}.", nameof(inner));
        Space = space;
        Options = options ?? new SpaceClientOptions();

        var resolver = Options.IdentityResolver ?? inner.IdentityResolver;
        if (resolver == null)
        {
            resolver = _ownedResolver = new IdentityResolver();
        }

        _identity = new SpaceIdentity(resolver);
        _credentials = new SpaceCredentialProvider(inner, _xrpc, space, Options, _identity);
    }

    /// <summary>Gets the inner client.</summary>
    public IATProtoClient Inner { get; }

    /// <summary>Gets the space.</summary>
    public ATSpaceUri Space { get; }

    /// <summary>Gets the options.</summary>
    public SpaceClientOptions Options { get; }

    /// <inheritdoc/>
    public Uri BaseUrl => Inner.BaseUrl;

    /// <inheritdoc/>
    public bool IsAuthenticated => Inner.IsAuthenticated;

    /// <inheritdoc/>
    public string? AuthenticatedDid => Inner.AuthenticatedDid;

    /// <inheritdoc/>
    public IdentityResolver? IdentityResolver => Inner.IdentityResolver;

    /// <inheritdoc/>
    public ITokenProvider? TokenProvider => Inner.TokenProvider;

    /// <inheritdoc/>
    public HttpClient HttpClient => Inner.HttpClient;

    /// <inheritdoc/>
    public IReadOnlyList<string>? LabelerDids => Inner.LabelerDids;

    /// <inheritdoc/>
    public JsonSerializerOptions JsonOptions => _xrpc.JsonOptions;

    /// <summary>
    /// Obtains the space credential (a new one with <paramref name="renew"/>). Credentials are otherwise obtained on
    /// first use: call this to check early that the space grants access, or to register for notifications.
    /// </summary>
    /// <exception cref="ATProtoException">The credential cannot be obtained, e.g. <c>SpaceNotFound</c>,
    /// <c>AppNotAuthorized</c> or <c>SpaceDeleted</c>.</exception>
    public Task<SpaceCredential> AuthorizeAsync(bool renew = false, CancellationToken cancellationToken = default)
        => _credentials.GetAsync(renew, cancellationToken);

    /// <inheritdoc/>
    public async Task<HttpResponseMessage> SendXrpcAsync(XrpcRequest request, CancellationToken cancellationToken = default)
    {
        if (request == null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        var route = Route(request);
        if (route.Audience == null)
        {
            return await _xrpc.SendXrpcAsync(request, cancellationToken).ConfigureAwait(false);
        }

        return route.MacProfile == null
            ? await SendWithCredentialAsync(request, route.Audience, null, cancellationToken).ConfigureAwait(false)
            : await SendVerifiedAsync(request, route.Audience, route.MacProfile, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task<TOutput> GetAsync<TOutput>(string nsid, IEnumerable<KeyValuePair<string, string>>? parameters = null, CancellationToken cancellationToken = default)
        => this.QueryAsync<TOutput>(nsid, parameters, null, cancellationToken);

    /// <inheritdoc/>
    public Task<TOutput> GetAsync<TOutput>(string nsid, string proxyServiceDid, IEnumerable<KeyValuePair<string, string>>? parameters = null, CancellationToken cancellationToken = default)
        => this.QueryAsync<TOutput>(nsid, parameters, new XrpcRequestOptions { ProxyServiceDid = proxyServiceDid }, cancellationToken);

    /// <inheritdoc/>
    public Task<TOutput> PostAsync<TInput, TOutput>(string nsid, TInput? input, CancellationToken cancellationToken = default)
        => this.ProcedureAsync<TInput, TOutput>(nsid, null, input, null, cancellationToken);

    /// <inheritdoc/>
    public Task<TOutput> PostAsync<TInput, TOutput>(string nsid, string proxyServiceDid, TInput? input, CancellationToken cancellationToken = default)
        => this.ProcedureAsync<TInput, TOutput>(nsid, null, input, new XrpcRequestOptions { ProxyServiceDid = proxyServiceDid }, cancellationToken);

    /// <inheritdoc/>
    public IAsyncEnumerable<TMessage> SubscribeAsync<TMessage>(string nsid, IEnumerable<KeyValuePair<string, string>>? parameters = null, CancellationToken cancellationToken = default)
        => Inner.SubscribeAsync<TMessage>(nsid, parameters, cancellationToken);

    /// <inheritdoc/>
    public void Dispose() => _ownedResolver?.Dispose();

    internal static string? MacProfileFor(string nsid) => nsid switch
    {
        "com.atproto.space.getRecord" => SpaceMac.RecordProfile,
        "com.atproto.space.getLatestCommit" => SpaceMac.CommitProfile,
        "com.atproto.space.getRepo" => SpaceMac.CommitProfile,
        "com.atproto.space.listRepoOps" => SpaceMac.CommitProfile,
        _ => null,
    };

    // Which host, if any, a request goes to with the space credential (null: the inner client)
    private (string? Audience, string? MacProfile) Route(XrpcRequest request)
    {
        if (request.Method != HttpMethod.Get ||
            !request.Nsid.StartsWith(SpacePrefix, StringComparison.Ordinal) ||
            request.Options?.ServiceUrl != null)
        {
            return (null, null);
        }

        switch (request.Nsid)
        {
            case "com.atproto.space.getDelegationToken":
            case "com.atproto.space.listSpaces":
                return (null, null);
        }

        if (Param(request, "space") != Space.Value)
        {
            return (null, null);
        }

        var repo = Param(request, "repo");
        if (repo != null)
        {
            // The user's own repo uses the user's session
            if (repo == AuthenticatedDid)
            {
                return (null, null);
            }

            return (repo, MacProfileFor(request.Nsid));
        }

        // The space as a whole goes to the space host. The authority itself uses its session, except for
        // the writer set, which takes a credential.
        if (request.Nsid != "com.atproto.space.listWriters" && IsAuthenticated)
        {
            return (null, null);
        }

        return (Space.Authority, null);
    }

    private static string? Param(XrpcRequest request, string name)
    {
        if (request.Parameters == null)
        {
            return null;
        }

        foreach (var p in request.Parameters)
        {
            if (p.Key == name)
            {
                return p.Value;
            }
        }

        return null;
    }

    // Retries once with a new credential on 401
    private async Task<HttpResponseMessage> SendWithCredentialAsync(
        XrpcRequest request,
        string audience,
        Func<Task<KeyValuePair<string, string>>>? extraHeader,
        CancellationToken cancellationToken)
    {
        var response = await SendOnceAsync(request, audience, extraHeader, renew: false, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.Unauthorized || cancellationToken.IsCancellationRequested)
        {
            return response;
        }

        response.Dispose();
        return await SendOnceAsync(request, audience, extraHeader, renew: true, cancellationToken).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendOnceAsync(
        XrpcRequest request,
        string audience,
        Func<Task<KeyValuePair<string, string>>>? extraHeader,
        bool renew,
        CancellationToken cancellationToken)
    {
        // Resolve first, to avoid a credential request when the host cannot be found
        var service = await _identity.ResolvePdsAsync(audience, renew, cancellationToken).ConfigureAwait(false);
        var credential = await _credentials.GetAsync(renew, cancellationToken).ConfigureAwait(false);
        var headers = new Dictionary<string, string>(await credential.HeadersAsync(audience).ConfigureAwait(false), StringComparer.OrdinalIgnoreCase);
        if (extraHeader != null)
        {
            var header = await extraHeader().ConfigureAwait(false);
            headers[header.Key] = header.Value;
        }

        var options = new XrpcRequestOptions { ServiceUrl = service, DisableProxy = true, Headers = headers };
        var routed = new XrpcRequest(request.Method, request.Nsid)
        {
            Parameters = request.Parameters,
            Body = request.Body,
            Options = XrpcRequestOptions.Combine(options, request.Options),
        };
        return await _xrpc.SendXrpcAsync(routed, cancellationToken).ConfigureAwait(false);
    }

    // Asks for a MAC and verifies the response; on failure re-resolves the KEM key and retries once
    private async Task<HttpResponseMessage> SendVerifiedAsync(XrpcRequest request, string repo, string profile, CancellationToken cancellationToken)
    {
        Exception? failure = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var kemKey = await _identity.ResolveKemKeyAsync(repo, attempt > 0, cancellationToken).ConfigureAwait(false);

            // A key share is used once, even on retries
            Encapsulation? encapsulation = null;
            var response = await SendWithCredentialAsync(
                request,
                repo,
                async () =>
                {
                    encapsulation = await SpaceKem.EncapsulateAsync(kemKey).ConfigureAwait(false);
                    return new KeyValuePair<string, string>(AcceptSignatureHeader, SpaceMac.FormatRequest(profile, encapsulation.KeyShare));
                },
                cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return response;
            }

            try
            {
                var body = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                await SpaceVerifier.VerifyResponseAsync(request.Nsid, Space, repo, request.Parameters, body, encapsulation!, name => GetHeader(response, name), cancellationToken).ConfigureAwait(false);
                ReplaceContent(response, body);
                return response;
            }
            catch (Exception ex) when (ex is SpaceMacException or SpaceRepoVerificationException)
            {
                response.Dispose();
                failure = ex;
            }
        }

        throw new SpaceRepoVerificationException($"{request.Nsid} from {repo} failed verification", failure);
    }

    private static string? GetHeader(HttpResponseMessage response, string name)
    {
        if (response.Headers.TryGetValues(name, out var values) ||
            response.Content.Headers.TryGetValues(name, out values))
        {
            return string.Join(", ", values);
        }

        return null;
    }

    private static void ReplaceContent(HttpResponseMessage response, byte[] body)
    {
        var content = new ByteArrayContent(body);
        foreach (var header in response.Content.Headers)
        {
            if (!header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        response.Content.Dispose();
        response.Content = content;
    }
}
