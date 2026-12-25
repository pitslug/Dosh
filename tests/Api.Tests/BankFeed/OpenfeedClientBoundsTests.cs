using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Budgeting.Api.BankFeed;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// The protocol client's edges (docs/SPEC.md 4.18): empty last pages, discovery refusals, token answers with empty values,
/// redacted tokens, malformed PAR and discovery answers, paging bounds, the DPoP nonce on data calls, items without their
/// ids, oversized answers, and a configured address with a trailing slash. All values are synthetic.
/// </summary>
public class OpenfeedClientBoundsTests
{
    private static readonly Uri Redirect = new("https://budget.example.net/api/budgets/00000000-0000-0000-0000-000000000001/bank-feed/callback");
    private const string TokenPath = "/oauth2/token";
    private const string AccountsPath = "/v1/banking/accounts";
    private const string TransactionsPath = "/v1/banking/accounts/acct-1/transactions";
    private const string BalancePath = "/v1/banking/accounts/acct-1/balance";
    private const string NoRecords = "no_records_found_at_offset_limit";

    private static Task<OpenfeedResult<List<OpenfeedTransaction>>> Transactions(BankFeedApp app, BankFeedSigning keys) =>
        app.WithClientAsync(c => c.TransactionsAsync(keys, StubOpenfeed.AccessToken, "acct-1", new DateOnly(2026, 1, 1), CancellationToken.None));

    private static Task<OpenfeedResult<OpenfeedToken>> Refresh(BankFeedApp app, BankFeedSigning keys) =>
        app.WithClientAsync(c => c.RefreshAsync(keys, StubOpenfeed.ClientId, "stored-refresh-token", CancellationToken.None));

    private static Task<OpenfeedResult<Uri>> Push(BankFeedApp app, BankFeedSigning keys) =>
        app.WithClientAsync(c => c.PushAsync(keys, StubOpenfeed.ClientId, Redirect, "challenge", "state", "nonce", CancellationToken.None));

    private static string TokenBody(string access, string? refresh, string? grant)
    {
        var body = new JsonObject { ["access_token"] = access, ["token_type"] = "DPoP", ["expires_in"] = 3600 };
        if (refresh is not null) body["refresh_token"] = refresh;
        if (grant is not null) body["authorization_details"] = new JsonArray(new JsonObject { ["grant_id"] = grant });
        return body.ToJsonString();
    }

    // ---------- 1. an empty last page ----------

    [Fact]
    public async Task No_records_at_the_first_offset_is_an_empty_list()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.Answer(TransactionsPath, HttpStatusCode.BadRequest, StubOpenfeed.Error(NoRecords));

        var read = await Transactions(app, keys);

        Assert.Equal(OpenfeedOutcome.Ok, read.Outcome);
        Assert.Empty(read.Value!);
        Assert.DoesNotContain(app.Logs.Lines, l => l.Contains("openfeed call refused", StringComparison.Ordinal));
    }

    [Fact]
    public async Task No_records_on_a_later_page_ends_the_read_with_the_rows_so_far()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("t1"), StubOpenfeed.Transaction("t2")]);
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("t3")]);
        app.Openfeed.Intercept = uri => uri.Query.Contains("offset=1000", StringComparison.Ordinal)
            ? StubOpenfeed.Response(HttpStatusCode.BadRequest, StubOpenfeed.Error(NoRecords))
            : null;

        var read = await Transactions(app, keys);

        Assert.Equal(OpenfeedOutcome.Ok, read.Outcome);
        Assert.Equal(["t1", "t2"], read.Value!.Select(t => t.Id));
        Assert.Equal(2, app.Openfeed.Requests.Count);
    }

    [Fact]
    public async Task Another_400_on_a_collection_is_still_transient()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.Answer(TransactionsPath, HttpStatusCode.BadRequest, StubOpenfeed.Error("invalid_limit"));

        Assert.Equal(OpenfeedOutcome.Transient, (await Transactions(app, keys)).Outcome);
    }

    // ---------- 2. discovery refusals ----------

    [Theory]
    [InlineData(401, "invalid_token")]
    [InlineData(402, "credit_exhausted")]
    [InlineData(403, "disclosure_grant_required")]
    public async Task Any_discovery_refusal_is_transient_for_a_refresh_and_a_push(int status, string code)
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.Answer(StubOpenfeed.DiscoveryPath, (HttpStatusCode)status, StubOpenfeed.Error(code));
        app.Openfeed.Answer(StubOpenfeed.DiscoveryPath, (HttpStatusCode)status, StubOpenfeed.Error(code));

        Assert.Equal(OpenfeedOutcome.Transient, (await Refresh(app, keys)).Outcome);
        Assert.Equal(OpenfeedOutcome.Transient, (await Push(app, keys)).Outcome);
        Assert.All(app.Openfeed.Requests, r => Assert.Equal(StubOpenfeed.DiscoveryPath, r.Uri.AbsolutePath));
    }

    // ---------- 3. empty token values ----------

    [Fact]
    public async Task An_empty_refresh_token_or_grant_id_reads_as_none()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.Answer(TokenPath, HttpStatusCode.OK, TokenBody(StubOpenfeed.AccessToken, "", ""));

        var token = await Refresh(app, keys);

        Assert.Equal(OpenfeedOutcome.Ok, token.Outcome);
        Assert.Null(token.Value!.RefreshToken);
        Assert.Null(token.Value.GrantId);
    }

    [Fact]
    public async Task An_empty_access_token_is_a_transient_refusal()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.Answer(TokenPath, HttpStatusCode.OK, TokenBody("", StubOpenfeed.RefreshToken, StubOpenfeed.GrantId));

        var token = await Refresh(app, keys);

        Assert.Equal(OpenfeedOutcome.Transient, token.Outcome);
        Assert.Null(token.Value);
    }

    // ---------- 5. tokens never printed ----------

    [Fact]
    public void A_token_and_a_result_holding_one_print_neither_token()
    {
        var token = new OpenfeedToken(StubOpenfeed.AccessToken, StubOpenfeed.RefreshToken, StubOpenfeed.GrantId);
        var result = OpenfeedResult<OpenfeedToken>.Done(token);

        foreach (var text in new[] { token.ToString(), result.ToString() })
        {
            Assert.DoesNotContain(StubOpenfeed.AccessToken, text, StringComparison.Ordinal);
            Assert.DoesNotContain(StubOpenfeed.RefreshToken, text, StringComparison.Ordinal);
            Assert.Contains(StubOpenfeed.GrantId, text, StringComparison.Ordinal);
        }
    }

    // ---------- 6. malformed PAR and discovery answers ----------

    [Fact]
    public async Task A_request_uri_too_long_to_be_an_address_is_transient()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.Answer("/oauth2/par", HttpStatusCode.Created,
            new JsonObject { ["request_uri"] = "urn:ietf:params:oauth:request_uri:" + new string('a', 5000), ["expires_in"] = 60 }.ToJsonString());

        var pushed = await Push(app, keys);

        Assert.Equal(OpenfeedOutcome.Transient, pushed.Outcome);
    }

    [Theory]
    [InlineData("par", "https://auth.feed.example/oauth2/par?x=1")]
    [InlineData("par", "https://auth.feed.example/oauth2/par#f")]
    [InlineData("token", "https://auth.feed.example/oauth2/token?x=1")]
    [InlineData("token", "https://auth.feed.example/oauth2/token#f")]
    [InlineData("authorize", "https://auth.feed.example/oauth2/authorize#f")]
    public async Task A_discovered_endpoint_with_a_fragment_or_a_query_on_PAR_or_token_is_refused(string which, string url)
    {
        await using var app = BankFeedApp.Start();
        switch (which)
        {
            case "par": app.Openfeed.ParUrl = url; break;
            case "token": app.Openfeed.TokenUrl = url; break;
            default: app.Openfeed.AuthorizeUrl = url; break;
        }

        var discovered = await app.WithClientAsync(c => c.DiscoverAsync(CancellationToken.None));

        Assert.Equal(OpenfeedOutcome.Transient, discovered.Outcome);
    }

    [Fact]
    public async Task An_authorisation_endpoint_with_a_query_is_accepted_and_extended()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.AuthorizeUrl = StubOpenfeed.AuthorizeEndpoint + "?tenant=a";

        var pushed = await Push(app, keys);

        Assert.Equal(OpenfeedOutcome.Ok, pushed.Outcome);
        Assert.StartsWith(StubOpenfeed.AuthorizeEndpoint + "?tenant=a&client_id=", pushed.Value!.AbsoluteUri, StringComparison.Ordinal);
    }

    // ---------- 7 and 8. paging bounds ----------

    [Fact]
    public async Task A_links_next_seen_before_ends_the_read_as_transient()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("t1")]);
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("t2")]);
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("t3")]);
        app.Openfeed.NextFor[1] = $"{StubOpenfeed.Api}{TransactionsPath}?oldestDate=2026-01-01&limit=1000&offset=1000"; // page 1 links to itself

        var read = await Transactions(app, keys);

        Assert.Equal(OpenfeedOutcome.Transient, read.Outcome);
        Assert.Equal(2, app.Openfeed.Requests.Count);
    }

    [Fact]
    public async Task A_read_past_the_page_limit_is_too_much_not_a_missing_answer()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        for (var i = 0; i <= OpenfeedClient.MaxPages; i++) app.Openfeed.TransactionPages.Add([]);

        var read = await Transactions(app, keys);

        Assert.Equal(OpenfeedOutcome.TooMuch, read.Outcome);
        Assert.Equal(OpenfeedClient.MaxPages, app.Openfeed.Requests.Count);
    }

    [Fact]
    public async Task A_read_past_the_row_limit_is_too_much_not_a_missing_answer()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        var pages = OpenfeedClient.MaxItems / 1000 + 1;
        for (var p = 0; p < pages; p++)
            app.Openfeed.TransactionPages.Add(Enumerable.Range(0, 1000).Select(i => new JsonObject { ["transactionId"] = $"t{p}-{i}", ["accountId"] = "acct-1" }).ToList());

        var read = await Transactions(app, keys);

        Assert.Equal(OpenfeedOutcome.TooMuch, read.Outcome);
        Assert.Null(read.Value);
    }

    [Fact]
    public async Task Accounts_missing_their_id_are_left_out_and_transactions_missing_ids_are_kept_for_the_mapping_to_count()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        var noId = StubOpenfeed.Transaction("x");
        noId.Remove("transactionId");
        var noAccount = StubOpenfeed.Transaction("y");
        noAccount.Remove("accountId");
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("t1"), noId, noAccount, StubOpenfeed.Transaction("")]);
        app.Openfeed.Accounts.Add(new JsonObject { ["displayName"] = "No id", ["providerName"] = "Example Bank" });
        app.Openfeed.Accounts.Add(new JsonObject { ["accountId"] = "acct-2", ["displayName"] = "Everyday", ["providerName"] = "Example Bank" });

        var transactions = await Transactions(app, keys);
        var accounts = await app.WithClientAsync(c => c.AccountsAsync(keys, StubOpenfeed.AccessToken, CancellationToken.None));

        Assert.Equal(["t1", "", "y", ""], transactions.Value!.Select(t => t.Id));
        Assert.Equal(["acct-2"], accounts.Value!.Select(a => a.Id));
    }

    [Fact]
    public async Task A_page_of_transactions_larger_than_the_limit_is_too_much()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        var huge = new StringBuilder("{\"data\":[{\"transactionId\":\"t1\",\"description\":\"");
        huge.Append('a', OpenfeedClient.MaxBodyBytes);
        huge.Append("\"}],\"links\":{}}");
        app.Openfeed.Answer(TransactionsPath, HttpStatusCode.OK, huge.ToString());

        Assert.Equal(OpenfeedOutcome.TooMuch, (await Transactions(app, keys)).Outcome);
    }

    // ---------- what a transaction's text may hold (security review, 25 December 2026) ----------

    /// <summary>Texts whose cut could change what is stored: long, padded, split by an emoji at each limit, or blank until late.</summary>
    public static TheoryData<string> Texts => new()
    {
        new string('a', 5000),
        "  Corner" + new string(' ', 3000) + "shop\t\n" + new string('b', 3000),
        new string('c', 199) + char.ConvertFromUtf32(0x1F600) + new string('c', 799) + char.ConvertFromUtf32(0x1F600) + new string('c', 50),
        new string('d', 198) + char.ConvertFromUtf32(0x1F600) + " " + new string('d', 797) + " " + char.ConvertFromUtf32(0x1F600) + "e",
        new string(' ', 4000) + "Late",
        new string(' ', 4000),
        "Short",
    };

    [Theory]
    [MemberData(nameof(Texts))]
    public async Task A_transactions_text_is_cut_as_it_is_read_and_maps_to_the_same_row(string text)
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        var sent = new List<JsonObject>();
        foreach (var (merchant, description, reference) in new[] { (text, text, text), (null, text, text), ("Shop", text, null), (null, null, text), (text, (string?)null, null) })
        {
            var one = StubOpenfeed.Transaction("t" + sent.Count);
            one["merchantName"] = merchant;
            one["description"] = description;
            one["reference"] = reference;
            sent.Add(one);
        }
        app.Openfeed.TransactionPages.Add(sent);

        var read = (await Transactions(app, keys)).Value!;

        Assert.Equal(sent.Count, read.Count);
        for (var i = 0; i < sent.Count; i++)
        {
            Assert.True((read[i].MerchantName?.Length ?? 0) <= 200, "the merchant was kept past what is stored");
            Assert.True((read[i].Description?.Length ?? 0) <= 1000, "the description was kept past what is stored");
            Assert.True((read[i].Reference?.Length ?? 0) <= 1000, "the reference was kept past what is stored");
            var whole = read[i] with { MerchantName = (string?)sent[i]["merchantName"], Description = (string?)sent[i]["description"], Reference = (string?)sent[i]["reference"] };
            Assert.Equal(FeedRows.Map(whole, "acct-1", new DateOnly(2026, 1, 1), TimeZoneInfo.Utc), FeedRows.Map(read[i], "acct-1", new DateOnly(2026, 1, 1), TimeZoneInfo.Utc));
        }
    }

    [Fact]
    public async Task What_a_row_is_judged_by_is_kept_whole_however_long()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        var stem = new string('x', 5000);
        var padded = StubOpenfeed.Transaction(stem + "2", amount: "-12.34" + new string('0', 3000));
        padded["status"] = "POSTED" + new string(' ', 3000);
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction(stem + "1"), padded]);

        var read = (await Transactions(app, keys)).Value!;

        // Two ids that differ only at the end stay two rows, and a status that is not exactly POSTED is not made one by a cut.
        Assert.Equal([stem + "1", stem + "2"], read.Select(r => r.Id));
        Assert.Equal((null, (FeedSkip?)FeedSkip.Pending), FeedRows.Map(read[1], "acct-1", new DateOnly(2026, 1, 1), TimeZoneInfo.Utc));
        Assert.Equal(-1234, FeedRows.Map(read[1] with { Status = "POSTED" }, "acct-1", new DateOnly(2026, 1, 1), TimeZoneInfo.Utc).Row!.AmountCents);
    }

    [Fact]
    public async Task A_read_that_keeps_too_much_text_in_all_is_too_much()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        for (var page = 0; page < 5; page++) app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction(new string('x', 15 * 1024 * 1024) + page)]);

        var read = await Transactions(app, keys);

        Assert.Equal(OpenfeedOutcome.TooMuch, read.Outcome);
        Assert.Null(read.Value);
    }

    [Fact]
    public async Task An_accounts_names_are_cut_as_they_are_read()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.Accounts.Add(new JsonObject
        {
            ["accountId"] = "acct-long", ["displayName"] = new string('n', 5000), ["maskedNumber"] = new string('9', 5000), ["providerName"] = new string('p', 5000),
        });

        var read = (await app.WithClientAsync(c => c.AccountsAsync(keys, StubOpenfeed.AccessToken, CancellationToken.None))).Value!.Single(a => a.Id == "acct-long");

        Assert.Equal((200, 50, 200), (read.Name.Length, read.MaskedNumber!.Length, read.Institution!.Length));
    }

    [Fact]
    public async Task An_oversized_refusal_page_from_a_proxy_is_transient_not_too_much()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.Answer(TransactionsPath, HttpStatusCode.BadGateway, new string('a', OpenfeedClient.MaxBodyBytes + 1));

        Assert.Equal(OpenfeedOutcome.Transient, (await Transactions(app, keys)).Outcome);
    }

    [Fact]
    public async Task An_answer_larger_than_the_limit_is_transient()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        var huge = new StringBuilder("{\"version\":\"V1\",\"data\":[{\"accountId\":\"acct-1\",\"displayName\":\"");
        huge.Append('a', OpenfeedClient.MaxBodyBytes);
        huge.Append("\"}],\"meta\":{\"limit\":1000,\"offset\":0},\"links\":{\"self\":\"x\"}}");
        app.Openfeed.Answer(AccountsPath, HttpStatusCode.OK, huge.ToString());

        var accounts = await app.WithClientAsync(c => c.AccountsAsync(keys, StubOpenfeed.AccessToken, CancellationToken.None));

        Assert.Equal(OpenfeedOutcome.Transient, accounts.Outcome);
    }

    // ---------- 8. the DPoP nonce on data calls ----------

    private static string NonceError() => new JsonObject { ["error"] = "use_dpop_nonce" }.ToJsonString();

    private const string NonceChallenge = @"DPoP error=""use_dpop_nonce"", algs=""PS256""";

    [Fact]
    public async Task A_data_call_answered_400_use_dpop_nonce_is_retried_once_with_the_nonce()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.Answer(BalancePath, HttpStatusCode.BadRequest, NonceError(), (DpopProof.NonceHeaderName, "data-nonce-1"));

        var balance = await app.WithClientAsync(c => c.BalanceAsync(keys, StubOpenfeed.AccessToken, "acct-1", CancellationToken.None));

        Assert.Equal(OpenfeedOutcome.Ok, balance.Outcome);
        var sent = app.Openfeed.To(BalancePath).ToList();
        Assert.Equal(2, sent.Count);
        Assert.Equal("data-nonce-1", (string?)Jwt.Parse(sent[1].Headers["DPoP"]).Payload["nonce"]);
        Assert.Equal(DpopProof.Ath(StubOpenfeed.AccessToken), (string?)Jwt.Parse(sent[1].Headers["DPoP"]).Payload["ath"]);
    }

    [Fact]
    public async Task A_data_call_answered_401_with_a_use_dpop_nonce_challenge_is_retried_once_with_the_nonce()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        app.Openfeed.Answer(AccountsPath, HttpStatusCode.Unauthorized, null, ("WWW-Authenticate", NonceChallenge), (DpopProof.NonceHeaderName, "data-nonce-2"));

        var accounts = await app.WithClientAsync(c => c.AccountsAsync(keys, StubOpenfeed.AccessToken, CancellationToken.None));

        Assert.Equal(OpenfeedOutcome.Ok, accounts.Outcome);
        var sent = app.Openfeed.To(AccountsPath).ToList();
        Assert.Equal(2, sent.Count);
        Assert.Equal("data-nonce-2", (string?)Jwt.Parse(sent[1].Headers["DPoP"]).Payload["nonce"]);
    }

    [Fact]
    public async Task A_second_nonce_demand_on_a_data_call_is_not_retried_in_either_form()
    {
        await using var app = BankFeedApp.Start();
        using var keys = await app.SigningAsync();
        for (var i = 0; i < 3; i++)
            app.Openfeed.Answer(BalancePath, HttpStatusCode.BadRequest, NonceError(), (DpopProof.NonceHeaderName, $"n{i}"));
        for (var i = 0; i < 3; i++)
            app.Openfeed.Answer(AccountsPath, HttpStatusCode.Unauthorized, null, ("WWW-Authenticate", NonceChallenge), (DpopProof.NonceHeaderName, $"m{i}"));

        var balance = await app.WithClientAsync(c => c.BalanceAsync(keys, StubOpenfeed.AccessToken, "acct-1", CancellationToken.None));
        var accounts = await app.WithClientAsync(c => c.AccountsAsync(keys, StubOpenfeed.AccessToken, CancellationToken.None));

        Assert.NotEqual(OpenfeedOutcome.Ok, balance.Outcome);
        Assert.Equal(OpenfeedOutcome.Unauthorised, accounts.Outcome);
        Assert.Equal(2, app.Openfeed.To(BalancePath).Count());
        Assert.Equal(2, app.Openfeed.To(AccountsPath).Count());
    }

    // ---------- nit: a trailing slash on the configured addresses ----------

    [Fact]
    public async Task A_configured_issuer_or_API_with_a_trailing_slash_matches_discovery_without_one()
    {
        await using var app = BankFeedApp.Start(settings: [(BankFeedOptions.IssuerKey, StubOpenfeed.Issuer + "/"), (BankFeedOptions.ApiKey, StubOpenfeed.Api + "/")]);
        using var keys = await app.SigningAsync();

        var pushed = await Push(app, keys);

        Assert.Equal(OpenfeedOutcome.Ok, pushed.Outcome);
        var par = Assert.Single(app.Openfeed.Requests, r => r.Uri.ToString() == StubOpenfeed.ParEndpoint);
        Assert.Equal(StubOpenfeed.Api, par.Form["resource"]);
        Assert.Equal(StubOpenfeed.Issuer, (string?)Jwt.Parse(par.Form["client_assertion"]).Payload["aud"]);
        var discovery = Assert.Single(app.Openfeed.Requests, r => r.Uri.AbsolutePath == StubOpenfeed.DiscoveryPath);
        Assert.Equal(StubOpenfeed.Issuer + StubOpenfeed.DiscoveryPath, discovery.Uri.ToString());
    }
}
