using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Budgeting.Api.BankFeed;
using Microsoft.AspNetCore.WebUtilities;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// Stands in for openfeed (docs/SPEC.md 4.18). Every request the bank feed makes lands here, so no test reaches the
/// network. Serves discovery, PAR, the token endpoint and the banking data from invented values at invented hosts, and
/// records every request (method, address, headers, form body). A test scripts an answer for a path with
/// <see cref="Answer"/> (answers queue, one per request; with none left the default answer comes back). All data is
/// synthetic.
/// </summary>
public sealed class StubOpenfeed : HttpMessageHandler
{
    public const string Issuer = "https://auth.feed.example";
    public const string Api = "https://api.feed.example";
    public const string Consent = "https://app.feed.example/grants/disclosure";
    public const string ParEndpoint = "https://auth.feed.example/oauth2/par";
    public const string AuthorizeEndpoint = "https://auth.feed.example/oauth2/authorize";
    public const string TokenEndpoint = "https://auth.feed.example/oauth2/token";
    public const string DiscoveryPath = "/.well-known/openid-configuration";

    public const string ClientId = "app-6f1d2c3b-4a5e-4f60-8a7b-9c0d1e2f3a4b";
    public const string AppId = "0b1c2d3e-4f50-4617-8829-3a4b5c6d7e8f";
    public const string GrantId = "5e6f7a8b-9c0d-4e1f-a2b3-c4d5e6f7a8b9";
    public const string RequestUri = "urn:ietf:params:oauth:request_uri:invented-request-1";
    public const string AccessToken = "invented-access-token-a1b2c3";
    public const string RefreshToken = "invented-refresh-token-d4e5f6";

    /// <summary>The refresh token a refresh answers with while <see cref="RotateOnRefresh"/> is set: a rotated one.</summary>
    public const string RotatedRefreshToken = "invented-refresh-token-r7s8t9";

    /// <summary>A marker in every body the stub answers, so a test can show no body reached the log.</summary>
    public const string BodyMarker = "invented-provider-body-91ab";

    public sealed record Seen(HttpMethod Method, Uri Uri, Dictionary<string, string> Headers, Dictionary<string, string> Form);

    public ConcurrentQueue<Seen> Requests { get; } = new();

    /// <summary>The discovery document's <c>issuer</c>.</summary>
    public string DiscoveryIssuer { get; set; } = Issuer;

    /// <summary>Whether a token answer carries <c>authorization_details[0].grant_id</c>.</summary>
    public bool TokenHasGrant { get; set; } = true;

    /// <summary>Whether a <c>grant_type=refresh_token</c> answer carries <see cref="RotatedRefreshToken"/> rather than <see cref="RefreshToken"/>.</summary>
    public bool RotateOnRefresh { get; set; } = true;

    /// <summary>
    /// While set, a <c>grant_type=refresh_token</c> request waits for it before it is answered (honouring the caller's
    /// cancellation, as a real exchange would), after completing <see cref="RefreshReached"/>.
    /// </summary>
    public TaskCompletionSource? RefreshHold { get; set; }

    public TaskCompletionSource RefreshReached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>As <see cref="RefreshHold"/>, for a <c>grant_type=authorization_code</c> request (the callback's exchange).</summary>
    public TaskCompletionSource? ExchangeHold { get; set; }

    public TaskCompletionSource ExchangeReached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Thrown for every request while set, as a connection failure would be.</summary>
    public Exception? Throw { get; set; }

    private readonly ConcurrentDictionary<string, ConcurrentQueue<Func<HttpResponseMessage>>> _scripted = new(StringComparer.Ordinal);

    /// <summary>Queues one answer for a request whose path (no query) is <paramref name="path"/>.</summary>
    public void Answer(string path, HttpStatusCode status, string? body = null, params (string Name, string Value)[] headers) =>
        _scripted.GetOrAdd(path, _ => new()).Enqueue(() => Response(status, body, headers));

    /// <summary>A refusal body carrying <see cref="BodyMarker"/>, in the shape of openfeed's <c>ErrorResponse</c>.</summary>
    public static string Error(string code) => new JsonObject { ["code"] = code, ["message"] = BodyMarker }.ToJsonString();

    /// <summary>The token endpoint's DPoP nonce refusal: 400 <c>use_dpop_nonce</c> with the nonce in a header.</summary>
    public void AskForNonce(string nonce) =>
        Answer(new Uri(TokenEndpoint).AbsolutePath, HttpStatusCode.BadRequest,
            new JsonObject { ["error"] = "use_dpop_nonce", ["error_description"] = BodyMarker }.ToJsonString(), (DpopProof.NonceHeaderName, nonce));

    /// <summary>The accounts served by <c>GET /v1/banking/accounts</c>, one page.</summary>
    public List<JsonObject> Accounts { get; } = [];

    /// <summary>Pages of transactions served for any account; each page but the last links to the next.</summary>
    public List<List<JsonObject>> TransactionPages { get; } = [];

    /// <summary>Overrides the <c>links.next</c> of the transaction page at an index (0 is the first).</summary>
    public Dictionary<int, string> NextFor { get; } = [];

    /// <summary>The endpoints the discovery document lists.</summary>
    public string ParUrl { get; set; } = ParEndpoint;
    public string AuthorizeUrl { get; set; } = AuthorizeEndpoint;
    public string TokenUrl { get; set; } = TokenEndpoint;

    /// <summary>Asked first for every request; an answer it gives is used instead of anything else.</summary>
    public Func<Uri, HttpResponseMessage?>? Intercept { get; set; }

    /// <summary>A response for <see cref="Intercept"/> or a test: the status, an optional JSON body and headers.</summary>
    public static HttpResponseMessage Response(HttpStatusCode status, string? body = null, params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage(status);
        if (body is not null) response.Content = new StringContent(body, Encoding.UTF8, "application/json");
        foreach (var (name, value) in headers) response.Headers.TryAddWithoutValidation(name, value);
        return response;
    }

    public IEnumerable<Seen> To(string path) => Requests.Where(r => r.Uri.AbsolutePath == path);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in request.Headers) headers[h.Key] = string.Join(",", h.Value);
        var form = new Dictionary<string, string>(StringComparer.Ordinal);
        if (request.Content is not null)
        {
            foreach (var h in request.Content.Headers) headers[h.Key] = string.Join(",", h.Value);
            var text = await request.Content.ReadAsStringAsync(cancellationToken);
            foreach (var (key, value) in QueryHelpers.ParseQuery(text)) form[key] = value.ToString();
        }
        var uri = request.RequestUri!;
        Requests.Enqueue(new Seen(request.Method, uri, headers, form));
        if (Throw is { } ex) throw ex;
        if (RefreshHold is { } hold && form.GetValueOrDefault("grant_type") == "refresh_token")
        {
            RefreshReached.TrySetResult();
            await hold.Task.WaitAsync(cancellationToken);
        }
        if (ExchangeHold is { } exchangeHold && form.GetValueOrDefault("grant_type") == "authorization_code")
        {
            ExchangeReached.TrySetResult();
            await exchangeHold.Task.WaitAsync(cancellationToken);
        }
        if (Intercept?.Invoke(uri) is { } intercepted) return intercepted;

        if (_scripted.TryGetValue(uri.AbsolutePath, out var queue) && queue.TryDequeue(out var scripted)) return scripted();

        var origin = uri.GetLeftPart(UriPartial.Authority);
        if (origin == Issuer && uri.AbsolutePath == DiscoveryPath)
            return Json(new JsonObject
            {
                ["issuer"] = DiscoveryIssuer,
                ["pushed_authorization_request_endpoint"] = ParUrl,
                ["authorization_endpoint"] = AuthorizeUrl,
                ["token_endpoint"] = TokenUrl,
                ["dpop_signing_alg_values_supported"] = new JsonArray("PS256"),
            });
        if (uri.ToString() == ParEndpoint)
            return Json(new JsonObject { ["request_uri"] = RequestUri, ["expires_in"] = 60 }, HttpStatusCode.Created);
        if (uri.ToString() == TokenEndpoint)
        {
            var token = new JsonObject
            {
                ["access_token"] = AccessToken,
                ["token_type"] = "DPoP",
                ["refresh_token"] = RotateOnRefresh && form.GetValueOrDefault("grant_type") == "refresh_token" ? RotatedRefreshToken : RefreshToken,
                ["expires_in"] = 3600,
            };
            if (TokenHasGrant) token["authorization_details"] = new JsonArray(new JsonObject { ["type"] = "openfeed", ["grant_id"] = GrantId });
            return Json(token);
        }
        if (origin == Api && uri.AbsolutePath == "/v1/banking/accounts")
            return Json(Page(Accounts.Select(a => (JsonNode)a.DeepClone()), uri, next: null));
        if (origin == Api && uri.AbsolutePath.StartsWith("/v1/banking/accounts/", StringComparison.Ordinal))
        {
            var rest = uri.AbsolutePath["/v1/banking/accounts/".Length..];
            if (rest.EndsWith("/balance", StringComparison.Ordinal))
                return Json(new JsonObject
                {
                    ["version"] = "V1",
                    ["data"] = new JsonObject
                    {
                        ["accountId"] = rest[..^"/balance".Length],
                        ["currentBalance"] = "-120.50",
                        ["availableBalance"] = "4879.50",
                        ["creditLimit"] = "5000.00",
                        ["currency"] = "AUD",
                    },
                });
            if (rest.EndsWith("/transactions", StringComparison.Ordinal))
            {
                var offset = int.TryParse(QueryHelpers.ParseQuery(uri.Query).GetValueOrDefault("offset").ToString(), out var o) ? o : 0;
                var index = offset / 1000;
                var page = index < TransactionPages.Count ? TransactionPages[index] : [];
                string? next = index + 1 < TransactionPages.Count ? $"{Api}{uri.AbsolutePath}?oldestDate=2026-01-01&limit=1000&offset={offset + 1000}" : null;
                if (NextFor.TryGetValue(index, out var forced)) next = forced;
                return Json(Page(page.Select(t => (JsonNode)t.DeepClone()), uri, next));
            }
        }
        return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent(Error("not_found")) };
    }

    private static JsonObject Page(IEnumerable<JsonNode> data, Uri self, string? next)
    {
        var links = new JsonObject { ["self"] = self.ToString() };
        if (next is not null) links["next"] = next;
        return new JsonObject
        {
            ["version"] = "V1",
            ["data"] = new JsonArray(data.ToArray()),
            ["meta"] = new JsonObject { ["limit"] = 1000, ["offset"] = 0 },
            ["links"] = links,
        };
    }

    private static HttpResponseMessage Json(JsonObject body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };

    /// <summary>An invented transaction.</summary>
    public static JsonObject Transaction(string id, string accountId = "acct-1", string amount = "-12.34") => new()
    {
        ["transactionId"] = id,
        ["accountId"] = accountId,
        ["amount"] = amount,
        ["currency"] = "AUD",
        ["status"] = "POSTED",
        ["postedDateTime"] = "2026-11-02T03:04:05Z",
        ["description"] = "INVENTED SHOP 0001",
        ["merchantName"] = "Invented Shop",
    };
}

internal sealed class StubOpenfeedFactory(StubOpenfeed stub) : BankFeedHttpHandlerFactory
{
    private int _created;

    /// <summary>How many handlers were made: the client is meant to make one and keep it.</summary>
    public int Created => Volatile.Read(ref _created);

    public override HttpMessageHandler Create()
    {
        Interlocked.Increment(ref _created);
        return stub;
    }
}

/// <summary>The test host's default: any request to openfeed fails the test loudly, so none can reach the network.</summary>
internal sealed class NoOpenfeedFactory : BankFeedHttpHandlerFactory
{
    public override HttpMessageHandler Create() => new Refusing();

    private sealed class Refusing : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A test tried to reach openfeed without StubOpenfeed.");
    }
}
