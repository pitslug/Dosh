using System.Net;
using System.Text.Json.Nodes;
using Budgeting.Api.BankFeed;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// The openfeed protocol client against <see cref="StubOpenfeed"/> (docs/SPEC.md 4.18): discovery and its issuer check,
/// PAR, the code exchange and refresh with DPoP and one nonce retry, the banking reads with <c>ath</c> and pages, the
/// outcome of every refusal, and nothing from a response in the log. All values are synthetic.
/// </summary>
public class OpenfeedClientTests
{
    private static readonly Uri Redirect = new("https://budget.example.net/api/budgets/00000000-0000-0000-0000-000000000001/bank-feed/callback");
    private const string TokenPath = "/oauth2/token";
    private const string AccountsPath = "/v1/banking/accounts";

    private static Task<OpenfeedResult<Uri>> Push(BankFeedApp app, BankFeedSigning keys) =>
        app.WithClientAsync(c => c.PushAsync(keys, StubOpenfeed.ClientId, Redirect, "challenge-abc", "state-def", "nonce-ghi", CancellationToken.None));

    private static Task<OpenfeedResult<OpenfeedToken>> Exchange(BankFeedApp app, BankFeedSigning keys) =>
        app.WithClientAsync(c => c.ExchangeAsync(keys, StubOpenfeed.ClientId, "code-123", "verifier-456", Redirect, CancellationToken.None));

    // ---------- discovery ----------

    [Fact]
    public async Task A_discovery_document_naming_another_issuer_is_refused_and_nothing_else_is_sent()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.DiscoveryIssuer = "https://auth.lookalike.example";

        var discovered = await app.WithClientAsync(c => c.DiscoverAsync(CancellationToken.None));
        var pushed = await Push(app, keys);
        var exchanged = await Exchange(app, keys);

        Assert.Equal(OpenfeedOutcome.Transient, discovered.Outcome);
        Assert.Null(discovered.Value);
        Assert.Equal(OpenfeedOutcome.Transient, pushed.Outcome);
        Assert.Equal(OpenfeedOutcome.Transient, exchanged.Outcome);
        Assert.All(app.Openfeed.Requests, r => Assert.Equal(StubOpenfeed.DiscoveryPath, r.Uri.AbsolutePath));
        Assert.Equal(3, app.Openfeed.Requests.Count); // asked again each time: a refused document is not kept
    }

    [Fact]
    public async Task Discovery_reads_the_endpoints_once_and_keeps_them()
    {
        await using var app = BankFeedApp.Start();

        var first = await app.WithClientAsync(c => c.DiscoverAsync(CancellationToken.None));
        var second = await app.WithClientAsync(c => c.DiscoverAsync(CancellationToken.None));

        Assert.Equal(OpenfeedOutcome.Ok, first.Outcome);
        Assert.Equal(new OpenfeedDiscovery(StubOpenfeed.Issuer, new Uri(StubOpenfeed.ParEndpoint), new Uri(StubOpenfeed.AuthorizeEndpoint), new Uri(StubOpenfeed.TokenEndpoint)), first.Value);
        Assert.Equal(first.Value, second.Value);
        var request = Assert.Single(app.Openfeed.Requests);
        Assert.Equal(StubOpenfeed.Issuer + StubOpenfeed.DiscoveryPath, request.Uri.ToString());
    }

    // ---------- PAR ----------

    [Fact]
    public async Task The_PAR_form_carries_every_field_with_a_client_assertion_and_no_secret_and_answers_the_authorisation_address()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();

        var pushed = await Push(app, keys);

        Assert.Equal(OpenfeedOutcome.Ok, pushed.Outcome);
        Assert.Equal(StubOpenfeed.AuthorizeEndpoint + "?client_id=" + StubOpenfeed.ClientId + "&request_uri=" + Uri.EscapeDataString(StubOpenfeed.RequestUri),
            pushed.Value!.AbsoluteUri);
        var par = Assert.Single(app.Openfeed.Requests, r => r.Uri.ToString() == StubOpenfeed.ParEndpoint);
        Assert.Equal(HttpMethod.Post, par.Method);
        Assert.StartsWith("application/x-www-form-urlencoded", par.Headers["Content-Type"], StringComparison.Ordinal);
        Assert.Equal(
            ["client_assertion", "client_assertion_type", "client_id", "code_challenge", "code_challenge_method", "grant_management_action", "nonce",
                "redirect_uri", "resource", "response_type", "scope", "state"],
            par.Form.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(ClientAssertion.Type, par.Form["client_assertion_type"]);
        Assert.Equal(StubOpenfeed.ClientId, par.Form["client_id"]);
        Assert.Equal("code", par.Form["response_type"]);
        Assert.Equal(Redirect.AbsoluteUri, par.Form["redirect_uri"]);
        Assert.Equal("openid openfeed-au:data:banking:read", par.Form["scope"]);
        Assert.Equal(StubOpenfeed.Api, par.Form["resource"]);
        Assert.Equal("challenge-abc", par.Form["code_challenge"]);
        Assert.Equal("S256", par.Form["code_challenge_method"]);
        Assert.Equal("nonce-ghi", par.Form["nonce"]);
        Assert.Equal("state-def", par.Form["state"]);
        Assert.Equal("create", par.Form["grant_management_action"]);
        Assert.DoesNotContain(par.Form.Keys, k => k.Contains("secret", StringComparison.OrdinalIgnoreCase));
        Assert.False(par.Headers.ContainsKey("Authorization"));
        var assertion = Jwt.Parse(par.Form["client_assertion"]);
        Assert.Equal(StubOpenfeed.Issuer, (string?)assertion.Payload["aud"]);
        Assert.Equal(StubOpenfeed.ClientId, (string?)assertion.Payload["iss"]);
        Assert.Equal(keys.ClientKid, (string?)assertion.Header["kid"]);
    }

    // ---------- token endpoint ----------

    [Fact]
    public async Task The_code_exchange_sends_a_DPoP_proof_for_the_token_endpoint_and_the_resource_and_reads_the_grant()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();

        var exchanged = await Exchange(app, keys);

        Assert.Equal(OpenfeedOutcome.Ok, exchanged.Outcome);
        Assert.Equal(StubOpenfeed.AccessToken, exchanged.Value!.AccessToken);
        Assert.Equal(StubOpenfeed.RefreshToken, exchanged.Value.RefreshToken);
        Assert.Equal(StubOpenfeed.GrantId, exchanged.Value.GrantId);
        var token = Assert.Single(app.Openfeed.To(TokenPath));
        Assert.Equal(
            ["client_assertion", "client_assertion_type", "client_id", "code", "code_verifier", "grant_type", "redirect_uri", "resource"],
            token.Form.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(StubOpenfeed.ClientId, token.Form["client_id"]);
        Assert.Equal("authorization_code", token.Form["grant_type"]);
        Assert.Equal("code-123", token.Form["code"]);
        Assert.Equal("verifier-456", token.Form["code_verifier"]);
        Assert.Equal(StubOpenfeed.Api, token.Form["resource"]);
        var proof = Jwt.Parse(token.Headers["DPoP"]);
        Assert.Equal(StubOpenfeed.TokenEndpoint, (string?)proof.Payload["htu"]);
        Assert.Equal("POST", (string?)proof.Payload["htm"]);
        Assert.False(proof.Payload.ContainsKey("ath"));
        Assert.False(proof.Payload.ContainsKey("nonce"));
    }

    [Fact]
    public async Task A_token_answer_with_no_grant_reads_as_no_grant_yet()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.TokenHasGrant = false;

        var exchanged = await Exchange(app, keys);

        Assert.Equal(OpenfeedOutcome.Ok, exchanged.Outcome);
        Assert.Null(exchanged.Value!.GrantId);
    }

    [Fact]
    public async Task A_refresh_sends_the_refresh_token_and_the_resource_with_a_DPoP_proof()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();

        var refreshed = await app.WithClientAsync(c => c.RefreshAsync(keys, StubOpenfeed.ClientId, "stored-refresh-token", CancellationToken.None));

        Assert.Equal(OpenfeedOutcome.Ok, refreshed.Outcome);
        var token = Assert.Single(app.Openfeed.To(TokenPath));
        Assert.Equal(["client_assertion", "client_assertion_type", "client_id", "grant_type", "refresh_token", "resource"], token.Form.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(StubOpenfeed.ClientId, token.Form["client_id"]);
        Assert.Equal("refresh_token", token.Form["grant_type"]);
        Assert.Equal("stored-refresh-token", token.Form["refresh_token"]);
        Assert.Equal(StubOpenfeed.Api, token.Form["resource"]);
        Assert.Equal(StubOpenfeed.TokenEndpoint, (string?)Jwt.Parse(token.Headers["DPoP"]).Payload["htu"]);
    }

    [Fact]
    public async Task A_use_dpop_nonce_answer_is_retried_once_with_the_nonce_and_a_fresh_assertion_and_the_nonce_is_kept_for_the_next_call()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.AskForNonce("nonce-one");

        var exchanged = await Exchange(app, keys);
        var refreshed = await app.WithClientAsync(c => c.RefreshAsync(keys, StubOpenfeed.ClientId, "stored-refresh-token", CancellationToken.None));

        Assert.Equal(OpenfeedOutcome.Ok, exchanged.Outcome);
        Assert.Equal(OpenfeedOutcome.Ok, refreshed.Outcome);
        var sent = app.Openfeed.To(TokenPath).ToList();
        Assert.Equal(3, sent.Count);
        var proofs = sent.Select(s => Jwt.Parse(s.Headers["DPoP"]).Payload).ToList();
        Assert.False(proofs[0].ContainsKey("nonce"));
        Assert.Equal("nonce-one", (string?)proofs[1]["nonce"]);
        Assert.Equal("nonce-one", (string?)proofs[2]["nonce"]); // kept for the endpoint
        Assert.NotEqual((string?)proofs[0]["jti"], (string?)proofs[1]["jti"]);
        Assert.NotEqual((string?)Jwt.Parse(sent[0].Form["client_assertion"]).Payload["jti"], (string?)Jwt.Parse(sent[1].Form["client_assertion"]).Payload["jti"]);
    }

    [Fact]
    public async Task A_second_use_dpop_nonce_answer_is_not_retried_again()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.AskForNonce("nonce-one");
        app.Openfeed.AskForNonce("nonce-two");
        app.Openfeed.AskForNonce("nonce-three");

        var exchanged = await Exchange(app, keys);

        Assert.Equal(OpenfeedOutcome.Transient, exchanged.Outcome);
        Assert.Equal(2, app.Openfeed.To(TokenPath).Count());
    }

    /// <summary>
    /// Only revoked consent forces a reconnect (owner, 12 December 2026): the token endpoint's <c>invalid_grant</c> (the
    /// refresh token is no longer accepted) is Unauthorised; <c>invalid_client</c>, a bare 401 and any other code are
    /// Transient, so the next run tries again.
    /// </summary>
    [Theory]
    [InlineData(400, "invalid_grant", OpenfeedOutcome.Unauthorised)]
    [InlineData(401, "invalid_grant", OpenfeedOutcome.Unauthorised)]
    [InlineData(401, "invalid_client", OpenfeedOutcome.Transient)]
    [InlineData(400, "invalid_client", OpenfeedOutcome.Transient)]
    [InlineData(401, "invalid_token", OpenfeedOutcome.Transient)]
    [InlineData(401, "", OpenfeedOutcome.Transient)]
    public async Task Only_invalid_grant_from_the_token_endpoint_is_unauthorised(int status, string error, OpenfeedOutcome outcome)
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.Answer(TokenPath, (HttpStatusCode)status,
            error.Length == 0 ? null : new JsonObject { ["error"] = error, ["error_description"] = StubOpenfeed.BodyMarker }.ToJsonString());

        var refreshed = await app.WithClientAsync(c => c.RefreshAsync(keys, StubOpenfeed.ClientId, "stored-refresh-token", CancellationToken.None));

        Assert.Equal(outcome, refreshed.Outcome);
    }

    // ---------- text a client cannot read ----------

    /// <summary>A JSON string holding a lone surrogate escape: valid JSON that <c>JsonElement.GetString</c> refuses.</summary>
    private static readonly string LoneSurrogate = "x" + (char)92 + "uD800y";

    private static HttpResponseMessage Page(string itemJson) =>
        StubOpenfeed.Response(HttpStatusCode.OK, "{\"data\":[" + itemJson + "],\"links\":{}}");

    [Fact]
    public async Task A_lone_surrogate_in_one_member_costs_only_that_member_never_the_page()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.Intercept = uri => uri.AbsolutePath switch
        {
            AccountsPath => Page("{\"accountId\":\"acct-1\",\"displayName\":\"" + LoneSurrogate + "\",\"providerName\":\"Example Bank\"}"),
            "/v1/banking/accounts/acct-1/transactions" => Page(
                "{\"transactionId\":\"t1\",\"status\":\"POSTED\",\"amount\":\"-1.00\",\"description\":\"" + LoneSurrogate + "\"},"
                + "{\"transactionId\":\"" + LoneSurrogate + "\",\"status\":\"POSTED\",\"amount\":\"-2.00\"}"),
            "/v1/banking/accounts/acct-2/transactions" => StubOpenfeed.Response(HttpStatusCode.BadRequest, "{\"code\":\"" + LoneSurrogate + "\"}"),
            _ => null,
        };

        var accounts = await app.WithClientAsync(c => c.AccountsAsync(keys, StubOpenfeed.AccessToken, CancellationToken.None));
        var transactions = await app.WithClientAsync(c => c.TransactionsAsync(keys, StubOpenfeed.AccessToken, "acct-1", new DateOnly(2026, 1, 1), CancellationToken.None));
        var refusal = await app.WithClientAsync(c => c.TransactionsAsync(keys, StubOpenfeed.AccessToken, "acct-2", new DateOnly(2026, 1, 1), CancellationToken.None));

        // The unreadable name is no name; the rest of the account reads.
        var account = Assert.Single(accounts.Value!);
        Assert.Equal(("acct-1", "", "Example Bank"), (account.Id, account.Name, account.Institution));
        // The unreadable description is none; the unreadable id is an empty id, which the mapping skips and counts (NoId).
        Assert.Equal(OpenfeedOutcome.Ok, transactions.Outcome);
        Assert.Equal([("t1", (string?)null, "-1.00"), ("", null, "-2.00")], transactions.Value!.Select(t => (t.Id, t.Description, t.Amount)));
        // A refusal whose code cannot be read is still a refusal.
        Assert.Equal(OpenfeedOutcome.Transient, refusal.Outcome);
    }

    [Fact]
    public async Task Control_characters_in_a_bank_accounts_name_number_and_institution_are_read_as_white_space()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.Accounts.Add(new JsonObject
        {
            ["accountId"] = "acct-1", ["displayName"] = "Every" + (char)0 + "day" + (char)7 + (char)10 + " Account", ["maskedNumber"] = "xxxx" + (char)0 + "1234",
            ["providerName"] = (char)27 + "Example" + (char)13 + (char)10 + "Bank" + (char)0,
        });

        var accounts = await app.WithClientAsync(c => c.AccountsAsync(keys, StubOpenfeed.AccessToken, CancellationToken.None));

        var account = Assert.Single(accounts.Value!);
        Assert.Equal(("Every day Account", "xxxx 1234", "Example Bank"), (account.Name, account.MaskedNumber, account.Institution));
    }

    // ---------- banking data ----------

    [Fact]
    public async Task Data_calls_send_the_token_as_DPoP_with_a_proof_carrying_ath_and_the_address_as_sent()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.Accounts.Add(new JsonObject
        {
            ["accountId"] = "acct-1", ["displayName"] = "Everyday", ["maskedNumber"] = "xxxx1234", ["providerId"] = "p1",
            ["providerName"] = "Example Bank", ["status"] = "OPEN", ["productCategory"] = "TRANS_AND_SAVINGS_ACCOUNTS",
        });

        var accounts = await app.WithClientAsync(c => c.AccountsAsync(keys, StubOpenfeed.AccessToken, CancellationToken.None));

        Assert.Equal(OpenfeedOutcome.Ok, accounts.Outcome);
        Assert.Equal(new OpenfeedAccount("acct-1", "Everyday", "xxxx1234", "Example Bank", "OPEN", "TRANS_AND_SAVINGS_ACCOUNTS"), Assert.Single(accounts.Value!));
        var sent = Assert.Single(app.Openfeed.To(AccountsPath));
        Assert.Equal("DPoP " + StubOpenfeed.AccessToken, sent.Headers["Authorization"]);
        var proof = Jwt.Parse(sent.Headers["DPoP"]).Payload;
        Assert.Equal(DpopProof.Ath(StubOpenfeed.AccessToken), (string?)proof["ath"]);
        Assert.Equal("GET", (string?)proof["htm"]);
        Assert.Equal(DpopProof.Htu(sent.Uri), (string?)proof["htu"]);
    }

    [Fact]
    public async Task An_account_id_with_an_equals_sign_is_sent_raw_and_its_proof_names_it_raw()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        const string id = "LTmpbiyxCpprM5TA3nTSK_sKPcV-O-h7OEI=";

        var balance = await app.WithClientAsync(c => c.BalanceAsync(keys, StubOpenfeed.AccessToken, id, CancellationToken.None));

        Assert.Equal(OpenfeedOutcome.Ok, balance.Outcome);
        Assert.Equal(new OpenfeedBalance("-120.50", "4879.50", "5000.00", "AUD"), balance.Value);
        var sent = Assert.Single(app.Openfeed.Requests);
        Assert.Equal($"{StubOpenfeed.Api}/v1/banking/accounts/{id}/balance", sent.Uri.ToString());
        Assert.Equal($"/v1/banking/accounts/{id}/balance", sent.Uri.AbsolutePath);
        Assert.Equal($"{StubOpenfeed.Api}/v1/banking/accounts/{id}/balance", (string?)Jwt.Parse(sent.Headers["DPoP"]).Payload["htu"]);
    }

    [Fact]
    public async Task Three_pages_of_transactions_are_joined_through_links_next_from_the_oldest_date()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("t1"), StubOpenfeed.Transaction("t2")]);
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("t3")]);
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("t4", amount: "250.00")]);

        var read = await app.WithClientAsync(c => c.TransactionsAsync(keys, StubOpenfeed.AccessToken, "acct-1", new DateOnly(2026, 1, 1), CancellationToken.None));

        Assert.Equal(OpenfeedOutcome.Ok, read.Outcome);
        Assert.Equal(["t1", "t2", "t3", "t4"], read.Value!.Select(t => t.Id));
        Assert.Equal(new OpenfeedTransaction("t4", "acct-1", "250.00", "AUD", "POSTED", "2026-11-02T03:04:05Z", null, null, null,
            "INVENTED SHOP 0001", null, "Invented Shop"), read.Value![3]);
        var sent = app.Openfeed.Requests.ToList();
        Assert.Equal(3, sent.Count);
        Assert.Contains("oldestDate=2026-01-01", sent[0].Uri.Query, StringComparison.Ordinal);
        Assert.All(sent, s => Assert.Equal(DpopProof.Htu(s.Uri), (string?)Jwt.Parse(s.Headers["DPoP"]).Payload["htu"]));
        Assert.Contains("offset=2000", sent[2].Uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_links_next_on_another_host_is_not_followed()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("t1")]);
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("t2")]);
        app.Openfeed.NextFor[0] = "https://elsewhere.example/v1/banking/accounts/acct-1/transactions?offset=1000";

        var read = await app.WithClientAsync(c => c.TransactionsAsync(keys, StubOpenfeed.AccessToken, "acct-1", new DateOnly(2026, 1, 1), CancellationToken.None));

        Assert.Equal(OpenfeedOutcome.Transient, read.Outcome);
        Assert.Null(read.Value);
        Assert.Single(app.Openfeed.Requests);
        Assert.DoesNotContain(app.Openfeed.Requests, r => r.Uri.Host == "elsewhere.example");
    }

    [Theory]
    [InlineData("accounts", 401, "invalid_token", OpenfeedOutcome.Unauthorised)]
    [InlineData("accounts", 402, "credit_exhausted", OpenfeedOutcome.CreditsOut)]
    [InlineData("accounts", 403, "disclosure_grant_required", OpenfeedOutcome.GrantRevoked)]
    [InlineData("accounts", 403, "", OpenfeedOutcome.Transient)]
    [InlineData("accounts", 403, "something_else", OpenfeedOutcome.Transient)]
    [InlineData("accounts", 429, "rate_limited", OpenfeedOutcome.Transient)]
    [InlineData("accounts", 500, "boom", OpenfeedOutcome.Transient)]
    [InlineData("accounts", 503, "", OpenfeedOutcome.Transient)]
    [InlineData("balance", 403, "balance_unavailable", OpenfeedOutcome.BalanceUnavailable)]
    [InlineData("balance", 403, "disclosure_grant_required", OpenfeedOutcome.GrantRevoked)]
    [InlineData("balance", 403, "account_not_in_scope", OpenfeedOutcome.BalanceUnavailable)]
    [InlineData("balance", 403, "", OpenfeedOutcome.BalanceUnavailable)]
    [InlineData("balance", 402, "credit_exhausted", OpenfeedOutcome.CreditsOut)]
    [InlineData("balance", 400, "bad_request", OpenfeedOutcome.BalanceUnavailable)]
    [InlineData("balance", 401, "invalid_token", OpenfeedOutcome.BalanceUnavailable)]
    [InlineData("balance", 404, "not_found", OpenfeedOutcome.BalanceUnavailable)]
    [InlineData("balance", 429, "", OpenfeedOutcome.BalanceUnavailable)]
    [InlineData("balance", 502, "balance_temporarily_unavailable", OpenfeedOutcome.Transient)]
    [InlineData("transactions", 403, "account_not_in_scope", OpenfeedOutcome.NotShared)]
    [InlineData("transactions", 403, "disclosure_grant_required", OpenfeedOutcome.GrantRevoked)]
    [InlineData("transactions", 403, "", OpenfeedOutcome.Transient)]
    [InlineData("transactions", 401, "invalid_token", OpenfeedOutcome.Unauthorised)]
    [InlineData("transactions", 429, "", OpenfeedOutcome.Transient)]
    public async Task Each_refusal_gives_its_outcome_and_only_the_outcome_and_status_reach_the_log(string call, int status, string code, OpenfeedOutcome outcome)
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        var path = call switch
        {
            "accounts" => AccountsPath,
            "balance" => "/v1/banking/accounts/acct-1/balance",
            _ => "/v1/banking/accounts/acct-1/transactions",
        };
        app.Openfeed.Answer(path, (HttpStatusCode)status, code.Length == 0 ? null : StubOpenfeed.Error(code));

        var got = call switch
        {
            "accounts" => (await app.WithClientAsync(c => c.AccountsAsync(keys, StubOpenfeed.AccessToken, CancellationToken.None))).Outcome,
            "balance" => (await app.WithClientAsync(c => c.BalanceAsync(keys, StubOpenfeed.AccessToken, "acct-1", CancellationToken.None))).Outcome,
            _ => (await app.WithClientAsync(c => c.TransactionsAsync(keys, StubOpenfeed.AccessToken, "acct-1", new DateOnly(2026, 1, 1), CancellationToken.None))).Outcome,
        };

        Assert.Equal(outcome, got);
        var line = Assert.Single(app.Logs.Lines, l => l.Contains("openfeed call refused", StringComparison.Ordinal));
        Assert.Contains($"openfeed call refused {outcome} {status}", line, StringComparison.Ordinal);
        Assert.DoesNotContain(StubOpenfeed.BodyMarker, app.Logs.All, StringComparison.Ordinal);
        if (code.Length > 0) Assert.DoesNotContain(code, app.Logs.All, StringComparison.Ordinal);
        Assert.DoesNotContain(StubOpenfeed.AccessToken, app.Logs.All, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_answer_and_an_unreadable_answer_are_transient_and_no_message_or_body_is_logged()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.Answer(AccountsPath, HttpStatusCode.OK, "{ not json " + StubOpenfeed.BodyMarker);

        var unreadable = await app.WithClientAsync(c => c.AccountsAsync(keys, StubOpenfeed.AccessToken, CancellationToken.None));
        app.Openfeed.Throw = new HttpRequestException("synthetic-connection-failure-" + StubOpenfeed.BodyMarker);
        var unanswered = await app.WithClientAsync(c => c.AccountsAsync(keys, StubOpenfeed.AccessToken, CancellationToken.None));
        var refresh = await app.WithClientAsync(c => c.RefreshAsync(keys, StubOpenfeed.ClientId, StubOpenfeed.RefreshToken, CancellationToken.None));

        Assert.Equal(OpenfeedOutcome.Transient, unreadable.Outcome);
        Assert.Equal(OpenfeedOutcome.Transient, unanswered.Outcome);
        Assert.Equal(OpenfeedOutcome.Transient, refresh.Outcome);
        Assert.DoesNotContain(StubOpenfeed.BodyMarker, app.Logs.All, StringComparison.Ordinal);
        Assert.DoesNotContain(StubOpenfeed.RefreshToken, app.Logs.All, StringComparison.Ordinal);
        Assert.Contains(app.Logs.Lines, l => l.Contains("openfeed call refused Transient 200", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_token_or_assertion_never_reaches_the_log_on_a_refused_exchange()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.Answer(TokenPath, HttpStatusCode.BadRequest,
            new JsonObject { ["error"] = "invalid_request", ["error_description"] = StubOpenfeed.BodyMarker }.ToJsonString());

        var exchanged = await Exchange(app, keys);

        Assert.Equal(OpenfeedOutcome.Transient, exchanged.Outcome);
        var assertion = app.Openfeed.To(TokenPath).Single().Form["client_assertion"];
        Assert.DoesNotContain(assertion, app.Logs.All, StringComparison.Ordinal);
        Assert.DoesNotContain("code-123", app.Logs.All, StringComparison.Ordinal);
        Assert.DoesNotContain("verifier-456", app.Logs.All, StringComparison.Ordinal);
        Assert.DoesNotContain(StubOpenfeed.BodyMarker, app.Logs.All, StringComparison.Ordinal);
    }
}
