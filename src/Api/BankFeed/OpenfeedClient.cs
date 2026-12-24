using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Logging;

namespace Budgeting.Api.BankFeed;

/// <summary>
/// Discovery documents already accepted, per configured issuer, for <see cref="KeepFor"/> (a singleton cache, never
/// state). A refused document is never kept, so the next call asks again.
/// </summary>
public sealed class OpenfeedDiscoveryCache(TimeProvider time)
{
    public static readonly TimeSpan KeepFor = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<string, (OpenfeedDiscovery Discovery, DateTimeOffset At)> _kept = new(StringComparer.Ordinal);

    public OpenfeedDiscovery? Get(string issuer) =>
        _kept.TryGetValue(issuer, out var kept) && time.GetUtcNow() - kept.At < KeepFor ? kept.Discovery : null;

    public void Keep(string issuer, OpenfeedDiscovery discovery) => _kept[issuer] = (discovery, time.GetUtcNow());
}

/// <summary>
/// The openfeed protocol client (docs/SPEC.md 4.18): discovery, PAR with <c>private_key_jwt</c>, the code exchange and
/// refresh with DPoP-bound tokens, and the Sharing API's banking reads. It never throws for an HTTP answer or for no
/// answer: every call returns an <see cref="OpenfeedResult{T}"/>. Every request gets its handler from
/// <see cref="BankFeedHttpHandlerFactory"/> and goes only to the discovery document's endpoints (accepted only when its
/// <c>issuer</c> is the configured issuer) or to the configured data API; a <c>links.next</c> elsewhere is not followed.
/// A DPoP <c>use_dpop_nonce</c> answer is retried exactly once with the nonce given, and the latest nonce per endpoint is
/// kept in <see cref="DpopNonces"/>. Nothing from a response (body, header value), no token, assertion or address and
/// no exception message is logged: a call that does not come to Ok writes one event with the outcome and status only.
/// </summary>
public sealed class OpenfeedClient(BankFeedOptions options, BankFeedHttpHandlerFactory handlers, DpopNonces nonces, OpenfeedDiscoveryCache cache,
    TimeProvider time, ILoggerFactory loggers)
{
    public const string Scope = "openid openfeed-au:data:banking:read";

    /// <summary>One limit for a whole exchange, body included.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The largest answer read; anything bigger is <see cref="OpenfeedOutcome.TooMuch"/> on a page of transactions and
    /// <see cref="OpenfeedOutcome.Transient"/> anywhere else.
    /// </summary>
    public const int MaxBodyBytes = 16 * 1024 * 1024;

    /// <summary>The most pages one collection read follows (1,000 rows a page); past it a read of transactions is <see cref="OpenfeedOutcome.TooMuch"/>.</summary>
    public const int MaxPages = 200;

    /// <summary>The most rows one collection read keeps; past it a read of transactions is <see cref="OpenfeedOutcome.TooMuch"/>.</summary>
    public const int MaxItems = 100_000;

    /// <summary>
    /// The most characters of text one collection read keeps (128 MB of memory): 640 a row at <see cref="MaxItems"/>, about twice what a bank's
    /// row holds. What people read is cut to what is stored as it is read (<see cref="Kept"/>); an id, an amount, a date or
    /// a status is judged whole, so nothing about it is cut, and this is what bounds them. Past it a read of transactions is
    /// <see cref="OpenfeedOutcome.TooMuch"/>.
    /// </summary>
    public const long MaxTextKept = 64L * 1024 * 1024;

    /// <summary>The longest <c>request_uri</c> a PAR answer may give.</summary>
    public const int MaxRequestUriLength = 2048;

    private const string DiscoveryPath = "/.well-known/openid-configuration";
    private const string NoRecordsCode = "no_records_found_at_offset_limit";
    private readonly ILogger _logger = loggers.CreateLogger(AppEvents.BankFeedCategory);

    // ---------- discovery ----------

    public async Task<OpenfeedResult<OpenfeedDiscovery>> DiscoverAsync(CancellationToken ct)
    {
        var issuer = options.IssuerText;
        if (cache.Get(issuer) is { } kept) return OpenfeedResult<OpenfeedDiscovery>.Done(kept);

        var answer = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, issuer.TrimEnd('/') + DiscoveryPath), ct);
        // Any refusal of the discovery document, whatever its status or body, says nothing about a token, a grant or
        // credits: it is Transient.
        if (answer.Status is not (>= 200 and < 300)) return Refuse<OpenfeedDiscovery>(OpenfeedOutcome.Transient, answer);
        var discovery = Read(answer, root =>
        {
            // The document must name the configured issuer (a trailing slash aside), or nothing it lists is used.
            if (Text(root, "issuer") is not { } named || !string.Equals(named.TrimEnd('/'), issuer, StringComparison.Ordinal)) return null;
            return Endpoint(root, "pushed_authorization_request_endpoint", queryAllowed: false) is { } par
                && Endpoint(root, "authorization_endpoint", queryAllowed: true) is { } authorize
                && Endpoint(root, "token_endpoint", queryAllowed: false) is { } token
                ? new OpenfeedDiscovery(named, par, authorize, token)
                : null;
        });
        if (discovery is null) return Refuse<OpenfeedDiscovery>(OpenfeedOutcome.Transient, answer);
        cache.Keep(issuer, discovery);
        return OpenfeedResult<OpenfeedDiscovery>.Done(discovery);
    }

    // ---------- PAR ----------

    /// <summary>Pushes the authorisation request and returns the address to send the person to.</summary>
    public async Task<OpenfeedResult<Uri>> PushAsync(BankFeedSigning keys, string clientId, Uri redirectUri, string codeChallenge, string state, string nonce,
        CancellationToken ct)
    {
        var discovered = await DiscoverAsync(ct);
        if (discovered.Value is not { } discovery) return OpenfeedResult<Uri>.Refused(discovered.Outcome);

        var answer = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, discovery.Par)
        {
            Content = Form(
                ("client_id", clientId),
                ("client_assertion_type", ClientAssertion.Type),
                ("client_assertion", Assertion(keys, clientId, discovery)),
                ("response_type", "code"),
                ("redirect_uri", redirectUri.AbsoluteUri),
                ("scope", Scope),
                ("resource", options.ApiText),
                ("code_challenge", codeChallenge),
                ("code_challenge_method", "S256"),
                ("nonce", nonce),
                ("state", state),
                ("grant_management_action", "create")),
        }, ct);
        if (Refusal(answer, Path.Plain) is { } refused) return Refuse<Uri>(refused, answer);
        var requestUri = Read(answer, root => Text(root, "request_uri"));
        if (string.IsNullOrEmpty(requestUri) || requestUri.Length > MaxRequestUriLength) return Refuse<Uri>(OpenfeedOutcome.Transient, answer);

        var authorize = discovery.Authorize.AbsoluteUri;
        var separator = authorize.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        return Uri.TryCreate(authorize + separator + "client_id=" + Uri.EscapeDataString(clientId) + "&request_uri=" + Uri.EscapeDataString(requestUri),
            UriKind.Absolute, out var address)
            ? OpenfeedResult<Uri>.Done(address)
            : Refuse<Uri>(OpenfeedOutcome.Transient, answer);
    }

    // ---------- token endpoint ----------

    public Task<OpenfeedResult<OpenfeedToken>> ExchangeAsync(BankFeedSigning keys, string clientId, string code, string verifier, Uri redirectUri,
        CancellationToken ct) =>
        TokenAsync(keys, clientId, discovery =>
        [
            ("client_id", clientId),
            ("client_assertion_type", ClientAssertion.Type),
            ("client_assertion", Assertion(keys, clientId, discovery)),
            ("grant_type", "authorization_code"),
            ("code", code),
            ("code_verifier", verifier),
            ("redirect_uri", redirectUri.AbsoluteUri),
            ("resource", options.ApiText),
        ], ct);

    public Task<OpenfeedResult<OpenfeedToken>> RefreshAsync(BankFeedSigning keys, string clientId, string refreshToken, CancellationToken ct) =>
        TokenAsync(keys, clientId, discovery =>
        [
            ("client_id", clientId),
            ("client_assertion_type", ClientAssertion.Type),
            ("client_assertion", Assertion(keys, clientId, discovery)),
            ("grant_type", "refresh_token"),
            ("refresh_token", refreshToken),
            ("resource", options.ApiText),
        ], ct);

    /// <summary>A token request with a DPoP proof; the form is built afresh for each attempt, so each carries a new assertion.</summary>
    private async Task<OpenfeedResult<OpenfeedToken>> TokenAsync(BankFeedSigning keys, string clientId, Func<OpenfeedDiscovery, (string, string)[]> form,
        CancellationToken ct)
    {
        var discovered = await DiscoverAsync(ct);
        if (discovered.Value is not { } discovery) return OpenfeedResult<OpenfeedToken>.Refused(discovered.Outcome);

        var answer = await SendWithDpopAsync(keys, HttpMethod.Post, discovery.Token, accessToken: null, () => Form(form(discovery)), ct);
        if (Refusal(answer, Path.Token) is { } refused) return Refuse<OpenfeedToken>(refused, answer);
        var token = Read(answer, root =>
        {
            if (Text(root, "access_token") is not { Length: > 0 } access) return null;
            string? grant = null;
            if (root.TryGetProperty("authorization_details", out var details) && details.ValueKind == JsonValueKind.Array
                && details.GetArrayLength() > 0 && details[0].ValueKind == JsonValueKind.Object)
                grant = NoneIfEmpty(Text(details[0], "grant_id"));
            return new OpenfeedToken(access, NoneIfEmpty(Text(root, "refresh_token")), grant);
        });
        return token is null ? Refuse<OpenfeedToken>(OpenfeedOutcome.Transient, answer) : OpenfeedResult<OpenfeedToken>.Done(token);
    }

    // ---------- banking data ----------

    public Task<OpenfeedResult<List<OpenfeedAccount>>> AccountsAsync(BankFeedSigning keys, string accessToken, CancellationToken ct) =>
        PagesAsync(keys, accessToken, DataUri("/v1/banking/accounts"), Path.Plain, OpenfeedOutcome.Transient, item =>
            Text(item, "accountId") is { Length: > 0 } id
                ? new OpenfeedAccount(id, Kept(item, "displayName", FieldLimits.Name) ?? "", Kept(item, "maskedNumber", BankLinkConfiguration.MaskedNumberLength),
                    Kept(item, "providerName", FieldLimits.Name), Text(item, "status"), Text(item, "productCategory"))
                : null,
            a => Length(a.Id, a.Name, a.MaskedNumber, a.Institution, a.Status, a.ProductCategory), ct);

    public async Task<OpenfeedResult<OpenfeedBalance>> BalanceAsync(BankFeedSigning keys, string accessToken, string accountId, CancellationToken ct)
    {
        var url = DataUri("/v1/banking/accounts/" + AccountPath(accountId) + "/balance");
        var answer = await SendWithDpopAsync(keys, HttpMethod.Get, url, accessToken, null, ct);
        if (Refusal(answer, Path.Balance) is { } refused) return Refuse<OpenfeedBalance>(refused, answer);
        var balance = Read(answer, root =>
            root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
                ? new OpenfeedBalance(Text(data, "currentBalance"), Text(data, "availableBalance"), Text(data, "creditLimit"), Text(data, "currency"))
                : null);
        return balance is null ? Refuse<OpenfeedBalance>(OpenfeedOutcome.Transient, answer) : OpenfeedResult<OpenfeedBalance>.Done(balance);
    }

    /// <summary>
    /// One account's detail, only its loan figures (docs/SPEC.md 4.25): the answer also carries the full account number, so
    /// nothing but the members named here is ever taken from it.
    /// </summary>
    public async Task<OpenfeedResult<OpenfeedLoan>> LoanAsync(BankFeedSigning keys, string accessToken, string accountId, CancellationToken ct)
    {
        var answer = await SendWithDpopAsync(keys, HttpMethod.Get, DataUri("/v1/banking/accounts/" + AccountPath(accountId)), accessToken, null, ct);
        if (Refusal(answer, Path.Account) is { } refused) return Refuse<OpenfeedLoan>(refused, answer);
        var detail = Read(answer, root =>
        {
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return null;
            var rates = data.TryGetProperty("lendingRates", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object)
                    .Select(r => new OpenfeedLendingRate(Text(r, "rate"), Text(r, "rateType"))).ToList()
                : [];
            var has = data.TryGetProperty("loan", out var loan) && loan.ValueKind == JsonValueKind.Object;
            string? OfLoan(string name) => has ? Text(loan, name) : null;
            return new OpenfeedLoan(rates, OfLoan("minInstalmentAmount"), OfLoan("minInstalmentCurrency"), OfLoan("repaymentFrequency"), OfLoan("nextInstalmentDate"));
        });
        return detail is null ? Refuse<OpenfeedLoan>(OpenfeedOutcome.Transient, answer) : OpenfeedResult<OpenfeedLoan>.Done(detail);
    }

    public Task<OpenfeedResult<List<OpenfeedTransaction>>> TransactionsAsync(BankFeedSigning keys, string accessToken, string accountId, DateOnly oldest,
        CancellationToken ct)
    {
        var url = DataUri("/v1/banking/accounts/" + AccountPath(accountId) + "/transactions?oldestDate="
            + oldest.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "&limit=1000");
        // Every transaction is kept, a missing id as empty: the mapping skips one with no transaction id and counts it
        // (FeedSkip.NoId), so none disappears uncounted. The description is a payee or a memo there, so it is cut to the longer.
        return PagesAsync<OpenfeedTransaction>(keys, accessToken, url, Path.Account, OpenfeedOutcome.TooMuch, item =>
            new OpenfeedTransaction(Text(item, "transactionId") ?? "", Text(item, "accountId") ?? "", Text(item, "amount"), Text(item, "currency"),
                Text(item, "status"), Text(item, "postedDateTime"), Text(item, "executionDateTime"), Text(item, "valueDateTime"),
                Text(item, "transactionDate"), Kept(item, "description", FieldLimits.Memo), Kept(item, "reference", FieldLimits.Memo), Kept(item, "merchantName", FieldLimits.Name)),
            t => Length(t.Id, t.AccountId, t.Amount, t.Currency, t.Status, t.PostedDateTime, t.ExecutionDateTime, t.ValueDateTime, t.TransactionDate,
                t.Description, t.Reference, t.MerchantName), ct);
    }

    /// <summary>
    /// Every page of a collection, joined. <c>links.next</c> is followed only while it is an absolute <c>https</c> address
    /// on the configured data API's host and port; one anywhere else ends the read as <see cref="OpenfeedOutcome.Transient"/>,
    /// as does a <c>links.next</c> seen before. A read past <see cref="MaxPages"/>, more than <see cref="MaxItems"/> rows, more
    /// text than <see cref="MaxTextKept"/> (each item's by <paramref name="lengthOf"/>) or a page past <see cref="MaxBodyBytes"/> is <paramref name="tooMuch"/>: for transactions <see cref="OpenfeedOutcome.TooMuch"/>
    /// (asking again brings the same history, so only a later start date helps), for the account list Transient.
    /// A 400 <c>no_records_found_at_offset_limit</c> ends the read with the rows so far. An item missing what its record
    /// needs is left out.
    /// </summary>
    private async Task<OpenfeedResult<List<T>>> PagesAsync<T>(BankFeedSigning keys, string accessToken, Uri first, Path path, OpenfeedOutcome tooMuch,
        Func<JsonElement, T?> item, Func<T, long> lengthOf, CancellationToken ct) where T : class
    {
        var all = new List<T>();
        var kept = 0L;
        var visited = new HashSet<string>(StringComparer.Ordinal) { first.AbsoluteUri };
        Uri? url = first;
        for (var page = 0; url is not null; page++)
        {
            if (page == MaxPages) return Refuse<List<T>>(tooMuch, null);
            var answer = await SendWithDpopAsync(keys, HttpMethod.Get, url, accessToken, null, ct);
            if (answer.TooLarge) return Refuse<List<T>>(tooMuch, answer);
            // An offset past the end is an empty last page, not a refusal.
            if (answer.Status == 400 && ErrorCode(answer.Body) == NoRecordsCode) break;
            if (Refusal(answer, path) is { } refused) return Refuse<List<T>>(refused, answer);
            var read = Read(answer, root =>
            {
                if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return null;
                var items = new List<T>();
                foreach (var element in data.EnumerateArray())
                {
                    if (element.ValueKind == JsonValueKind.Object && item(element) is { } value) items.Add(value);
                }
                string? next = null;
                if (root.TryGetProperty("links", out var links) && links.ValueKind == JsonValueKind.Object) next = Text(links, "next");
                return new Page<T>(items, next);
            });
            if (read is null) return Refuse<List<T>>(OpenfeedOutcome.Transient, answer);
            all.AddRange(read.Items);
            kept += read.Items.Sum(lengthOf);
            if (all.Count > MaxItems || kept > MaxTextKept) return Refuse<List<T>>(tooMuch, answer);
            if (string.IsNullOrEmpty(read.Next))
            {
                url = null;
            }
            else
            {
                if (!Uri.TryCreate(read.Next, UriKind.Absolute, out var next) || !OnApiHost(next)) return Refuse<List<T>>(OpenfeedOutcome.Transient, answer);
                if (!visited.Add(next.AbsoluteUri)) return Refuse<List<T>>(OpenfeedOutcome.Transient, answer); // a page seen before

                url = next;
            }
        }
        return OpenfeedResult<List<T>>.Done(all);
    }

    private sealed record Page<T>(List<T> Items, string? Next);

    private bool OnApiHost(Uri next) =>
        next.Scheme == Uri.UriSchemeHttps
        && string.Equals(next.Host, options.Api.Host, StringComparison.OrdinalIgnoreCase)
        && next.Port == options.Api.Port
        && next.UserInfo.Length == 0;

    private Uri DataUri(string pathAndQuery) => new(options.ApiText.TrimEnd('/') + pathAndQuery);

    /// <summary>A bank account id goes into a path raw (so a <c>=</c> stays raw), so it must have the fixed shape first.</summary>
    private static string AccountPath(string accountId) =>
        BankFeedIds.IsBankAccountId(accountId) ? accountId : throw new ArgumentException("The bank account id does not have the expected shape.", nameof(accountId));

    // ---------- sending ----------

    /// <summary>What came back: a status and body, or nothing (<see cref="Status"/> null; <see cref="TooLarge"/> when a body past <see cref="MaxBodyBytes"/> was not read).</summary>
    private sealed record Answer(int? Status, string? Body, string? Nonce, bool AsksForNonce, bool TooLarge = false);

    private string Assertion(BankFeedSigning keys, string clientId, OpenfeedDiscovery discovery) =>
        ClientAssertion.Create(keys.Client, keys.ClientKid, clientId, discovery.Issuer, time.GetUtcNow(), Guid.NewGuid());

    /// <summary>
    /// A request carrying a DPoP proof (and, with an access token, <c>Authorization: DPoP</c> and <c>ath</c>). The latest
    /// nonce kept for the endpoint goes in the first proof; a <c>use_dpop_nonce</c> answer is retried exactly once with
    /// the nonce it gave, and a second one is returned as it is.
    /// </summary>
    private async Task<Answer> SendWithDpopAsync(BankFeedSigning keys, HttpMethod method, Uri url, string? accessToken, Func<HttpContent>? content,
        CancellationToken ct)
    {
        var endpoint = DpopProof.Htu(url);
        var nonce = nonces.For(endpoint);
        for (var attempt = 0; ; attempt++)
        {
            var sentNonce = nonce;
            var answer = await SendAsync(() =>
            {
                var request = new HttpRequestMessage(method, url) { Content = content?.Invoke() };
                request.Headers.TryAddWithoutValidation(DpopProof.HeaderName,
                    DpopProof.Create(keys.Dpop, method, url, time.GetUtcNow(), Guid.NewGuid(), accessToken, sentNonce));
                if (accessToken is not null) request.Headers.TryAddWithoutValidation("Authorization", "DPoP " + accessToken);
                return request;
            }, ct);
            if (answer.Nonce is { } given) nonces.Remember(endpoint, given);
            if (attempt == 0 && answer.AsksForNonce && answer.Nonce is { } fresh)
            {
                nonce = fresh;
                continue;
            }
            return answer;
        }
    }

    /// <summary>
    /// One request, on the one client <see cref="BankFeedHttpHandlerFactory.Client"/> keeps. No answer (a connection failure,
    /// an address the handler refuses, the time limit, an answer too large to read) is a null status.
    /// </summary>
    private async Task<Answer> SendAsync(Func<HttpRequestMessage> build, CancellationToken requestAborted)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        timeout.CancelAfter(Timeout);
        var ct = timeout.Token;
        var client = handlers.Client;
        using var request = build();
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var status = (int)response.StatusCode;
            var nonce = response.Headers.TryGetValues(DpopProof.NonceHeaderName, out var values) ? values.FirstOrDefault() : null;
            var body = await ReadBodyAsync(response.Content, ct);
            // Too large is "too much" only for an answer that succeeded: a proxy's or a server's oversized error page is no answer.
            if (body is null) return new Answer(null, null, null, false, TooLarge: status is >= 200 and < 300);
            var asks = (status == 400 && ErrorCode(body) == "use_dpop_nonce")
                || (status == 401 && response.Headers.TryGetValues("WWW-Authenticate", out var challenges)
                    && challenges.Any(c => c.Contains("use_dpop_nonce", StringComparison.Ordinal)));
            return new Answer(status, body, string.IsNullOrEmpty(nonce) ? null : nonce, asks);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || Auth.OutboundHttp.IsRefusal(ex)
            || (ex is OperationCanceledException && !requestAborted.IsCancellationRequested))
        {
            return new Answer(null, null, null, false);
        }
    }

    /// <summary>The body as text, or null when it is larger than <see cref="MaxBodyBytes"/>.</summary>
    private static async Task<string?> ReadBodyAsync(HttpContent content, CancellationToken ct)
    {
        if (content.Headers.ContentLength > MaxBodyBytes) return null;
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes) return null;
            buffer.Write(chunk, 0, read);
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    // ---------- outcomes ----------

    /// <summary>Which kind of address was called, for the 403 and 4xx rules.</summary>
    private enum Path
    {
        /// <summary>Discovery, PAR, or the account list: not about one account.</summary>
        Plain,

        /// <summary>The token endpoint.</summary>
        Token,

        /// <summary>One account's transactions or detail.</summary>
        Account,

        /// <summary>One account's live balance.</summary>
        Balance,
    }

    /// <summary>
    /// The outcome of an answer that is not a success, or null for a success. On a balance, any 4xx is BalanceUnavailable
    /// (openfeed relays the bank's refusal there, a 401 included) except 403 <c>disclosure_grant_required</c> (GrantRevoked)
    /// and 402 <c>credit_exhausted</c> (CreditsOut). Elsewhere: 401 is Unauthorised; 402 CreditsOut; a 403
    /// naming <c>disclosure_grant_required</c> GrantRevoked, <c>balance_unavailable</c> BalanceUnavailable, an empty 403
    /// Transient, and any other 403 NotShared on one account's own path (Transient elsewhere). The token endpoint's
    /// <c>invalid_grant</c> (a refresh token no longer accepted, 400 or 401) is Unauthorised, and only it: only revoked
    /// consent forces a reconnect (owner, 12 December 2026), so the token endpoint's <c>invalid_client</c>, a bare 401 and
    /// any other 401 are Transient and the next run tries again. Everything else (429, 5xx, no answer) is Transient.
    /// </summary>
    private static OpenfeedOutcome? Refusal(Answer answer, Path path)
    {
        if (answer.Status is not { } status) return OpenfeedOutcome.Transient;
        if (status is >= 200 and < 300) return null;
        var code = ErrorCode(answer.Body);
        if (path == Path.Balance && status is >= 400 and < 500)
        {
            return (status, code) switch
            {
                (403, "disclosure_grant_required") => OpenfeedOutcome.GrantRevoked,
                (402, "credit_exhausted") => OpenfeedOutcome.CreditsOut,
                _ => OpenfeedOutcome.BalanceUnavailable,
            };
        }
        if (path == Path.Token && status is 400 or 401) return code == "invalid_grant" ? OpenfeedOutcome.Unauthorised : OpenfeedOutcome.Transient;
        return status switch
        {
            401 => OpenfeedOutcome.Unauthorised,
            402 => OpenfeedOutcome.CreditsOut,
            403 when code == "disclosure_grant_required" => OpenfeedOutcome.GrantRevoked,
            403 when code == "balance_unavailable" => OpenfeedOutcome.BalanceUnavailable,
            403 when string.IsNullOrWhiteSpace(answer.Body) => OpenfeedOutcome.Transient,
            403 when path == Path.Account => OpenfeedOutcome.NotShared,
            429 => OpenfeedOutcome.Transient,
            _ => OpenfeedOutcome.Transient,
        };
    }

    /// <summary>The error code of a refusal body: openfeed's <c>code</c>, or OAuth's <c>error</c>; null when there is none.</summary>
    private static string? ErrorCode(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            return Text(doc.RootElement, "code") ?? Text(doc.RootElement, "error");
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // Valid JSON can still hold text no string can carry (a lone surrogate escape), which GetString refuses with
            // InvalidOperationException: an answer that cannot be read, never an exception for the caller.
            return null;
        }
    }

    private OpenfeedResult<T> Refuse<T>(OpenfeedOutcome outcome, Answer? answer)
    {
        AppEvents.BankFeedOpenfeedRefused(_logger, outcome.ToString(), answer?.Status);
        return OpenfeedResult<T>.Refused(outcome);
    }

    /// <summary>The value <paramref name="read"/> takes from a JSON object body, or null when the body is not one or lacks it.</summary>
    private static T? Read<T>(Answer answer, Func<JsonElement, T?> read) where T : class
    {
        if (string.IsNullOrWhiteSpace(answer.Body)) return null;
        try
        {
            using var doc = JsonDocument.Parse(answer.Body);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? read(doc.RootElement) : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // Valid JSON can still hold text no string can carry (a lone surrogate escape), which GetString refuses with
            // InvalidOperationException: an answer that cannot be read, never an exception for the caller.
            return null;
        }
    }

    /// <summary>
    /// A member as text: a string as it is, a number as its JSON text (never parsed), anything else null. Total: a member no
    /// string can carry (a lone surrogate escape, which <c>GetString</c> refuses with <see cref="InvalidOperationException"/>,
    /// as a lookup by name does when one sits in a name beside it) is null, so one unreadable member costs that member only,
    /// never the page or the link (a transaction whose id is unreadable is counted as <see cref="FeedSkip.NoId"/>).
    /// </summary>
    private static string? Text(JsonElement o, string name)
    {
        try
        {
            return o.TryGetProperty(name, out var v)
                ? v.ValueKind switch
                {
                    JsonValueKind.String => v.GetString(),
                    JsonValueKind.Number => v.GetRawText(),
                    _ => null,
                }
                : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// A member people read, cleaned and cut to the <paramref name="max"/> characters stored as it is read, so a read of
    /// many pages never holds text it would only cut later. Cleaning and cutting again (<see cref="FeedRows.Map"/>) changes nothing.
    /// </summary>
    private static string? Kept(JsonElement o, string name, int max) => FeedRows.Clean(Text(o, name)) is { } clean ? TextCut.Within(clean, max) : null;

    private static long Length(params string?[] texts)
    {
        var length = 0L;
        foreach (var text in texts) length += text?.Length ?? 0;
        return length;
    }

    /// <summary>
    /// An endpoint from discovery: an absolute https address with no user or fragment, and no query unless
    /// <paramref name="queryAllowed"/> (the authorisation endpoint only; PAR and the token endpoint take a form body and
    /// their address is a DPoP <c>htu</c>), or null.
    /// </summary>
    private static Uri? Endpoint(JsonElement root, string name, bool queryAllowed) =>
        Text(root, name) is { } text && Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && (queryAllowed || uri.Query.Length == 0)
            ? uri
            : null;

    private static string? NoneIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static FormUrlEncodedContent Form(params (string Name, string Value)[] fields) =>
        new(fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)));
}
