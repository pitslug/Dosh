using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// Loans on the bank feed (docs/SPEC.md 4.22), against <see cref="StubOpenfeed"/>: linking a loan that already exists, what
/// its rows take from their payee, and a repayment as two rows, one on each account. All names and figures are invented.
/// </summary>
public class BankFeedLoanTests
{
    private const string LoanBank = "acct-loan-1";
    private const string CashBank = "acct-loan-cash-1";
    private const string Interest = "INVENTED INTEREST CHARGED";

    private static object Terms => new { rateBasisPoints = 500, repaymentCents = 80000, frequency = "monthly", nextDue = "2026-12-21" };

    private static Task<Guid> LoanAsync(TestApi api, long openingCents = 0, string? name = null) =>
        api.CreateAccount(name ?? BudgetKit.Name("Invented Loan"), "loan", openingCents, loan: Terms);

    private static async Task<Guid> PaymentCategoryAsync(TestApi api, Guid loan) => (await api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();

    private static Task<HttpResponseMessage> PutLink(BankFeedApp app, Guid account, Guid connection, string bank = LoanBank) =>
        app.Keep(app.Client().PutAsJsonAsync($"/api/budgets/{TestHost.DefaultBudgetId}/accounts/{account}/bank-link",
            new { connectionId = connection, bankAccountId = bank, startDate = "2026-11-01" }));

    /// <summary>The bank's current balance for <paramref name="bank"/>, once.</summary>
    private static void Balance(BankFeedApp app, string current, string bank = LoanBank) =>
        app.Openfeed.Answer(PullKit.DataPath(bank, "balance"), HttpStatusCode.OK, new JsonObject
        {
            ["version"] = "V1",
            ["data"] = new JsonObject { ["accountId"] = bank, ["currentBalance"] = current, ["currency"] = "AUD" },
        }.ToJsonString());

    /// <summary>What the bank lists from now on, each bank account its own.</summary>
    private static void Pages(BankFeedApp app, params (string Bank, JsonObject[] Rows)[] lists) => app.Openfeed.Intercept = uri =>
    {
        foreach (var (bank, rows) in lists)
            if (uri.AbsolutePath == PullKit.DataPath(bank, "transactions"))
                return StubOpenfeed.Response(HttpStatusCode.OK, new JsonObject
                {
                    ["version"] = "V1",
                    ["data"] = new JsonArray(rows.Select(r => (JsonNode)r.DeepClone()).ToArray()),
                    ["links"] = new JsonObject { ["self"] = uri.ToString() },
                }.ToJsonString());
        return null;
    };

    private static JsonObject Row(string id, string date, string amount, string merchant = Interest) => MatchKit.Bank(id, date, amount, merchant, merchant + " 42");

    /// <summary>A loan with a starting balance of -5,000.00, linked directly, and its connection.</summary>
    private static async Task<(TestApi Api, Guid Loan, Guid Connection)> LinkedLoanAsync(BankFeedApp app, params JsonObject[] rows)
    {
        var api = new TestApi(app.Client());
        var loan = await LoanAsync(api, -500000);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, loan, LoanBank);
        Pages(app, (LoanBank, rows));
        return (api, loan, connection);
    }

    private static async Task<Transaction> FedAsync(BankFeedApp app, Guid account, string id, string bank = LoanBank) =>
        Assert.Single(await PullKit.RowsAsync(app, account), r => r.ImportId == FeedRows.ImportIdFor(bank, id));

    private static async Task<int> AttentionAsync(TestApi api, Guid account) => (await api.Account(account)).GetProperty("attentionCount").GetInt32();

    /// <summary>Adds a loan with its bank feed in one request; <paramref name="loan"/> null leaves the terms out.</summary>
    private static Task<HttpResponseMessage> CreateLinked(BankFeedApp app, string name, Guid connection, object? loan) =>
        app.Keep(app.Client().PostAsJsonAsync($"/api/budgets/{TestHost.DefaultBudgetId}/accounts",
            new { name, group = "loan", loan, bankLink = new { connectionId = connection, bankAccountId = LoanBank, startDate = "2026-11-01" } }));

    // ---------------------------------------------------------------- linking

    [Theory]
    [InlineData("1000.00")]
    [InlineData("-1000.00")]
    public async Task A_new_loan_is_added_with_its_bank_feed_its_terms_and_the_banks_balance_as_money_owed(string bankBalance)
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, LoanBank);
        Balance(app, bankBalance);
        Pages(app, (LoanBank, [Row("tx-1", "2026-11-02", "-12.34"), Row("tx-2", "2026-11-03", "50.00", "INVENTED REPAYMENT")]));

        // The bank feed tests run on the real clock, and an account reports its next repayment from today on.
        var nextDue = DateOnly.FromDateTime(DateTime.Today).AddDays(10).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var made = await BankFeedApp.Json(await CreateLinked(app, BudgetKit.Name("Invented Loan"), connection,
            new { rateBasisPoints = 500, repaymentCents = 80000, frequency = "monthly", nextDue }));

        var loan = Guid.Parse((string)made["id"]!);
        var rows = await MatchKit.AllOnAsync(app, loan);
        var opening = Assert.Single(rows, r => r.IsStartingBalance);
        Assert.Equal((new DateOnly(2026, 10, 31), -100000 + 1234 - 5000), (opening.Date, opening.AmountCents));
        Assert.Equal(2, rows.Count(r => r.ImportId is not null && r.NeedsApproval && r.CategoryId is null));
        var account = await api.Account(loan);
        Assert.Equal(-100000, account.Cents("balanceCents"));
        Assert.Equal("working", account.GetProperty("bankFeed").GetProperty("state").GetString());
        var terms = account.GetProperty("loan");
        Assert.Equal((500, 80000L, "monthly", nextDue), (terms.GetProperty("rateBasisPoints").GetInt32(), terms.Cents("repaymentCents"),
            terms.GetProperty("frequency").GetString(), terms.GetProperty("nextDue").GetString()));
        await app.Db(async db =>
        {
            // The first rate holds from the starting balance's day, as a loan added with a typed figure has it from its date.
            Assert.Equal(new DateOnly(2026, 10, 31), Assert.Single(await db.Set<Budgeting.Api.Accounts.LoanRate>().IgnoreQueryFilters().Where(r => r.AccountId == loan).ToListAsync()).FromDate);
        });
        var need = await api.Get($"/api/categories/{await PaymentCategoryAsync(api, loan)}/need");
        Assert.Equal("byDate", need.GetProperty("kind").GetString());
    }

    public static TheoryData<string, string> BadTerms => new()
    {
        { "null", "A loan needs its terms: rateBasisPoints, repaymentCents, frequency and nextDue." },
        { """{"repaymentCents":80000,"frequency":"monthly","nextDue":"2026-12-21"}""", "loan.rateBasisPoints is required." },
        { """{"rateBasisPoints":500,"frequency":"monthly","nextDue":"2026-12-21"}""", "loan.repaymentCents is required." },
        { """{"rateBasisPoints":500,"repaymentCents":80000,"frequency":"monthly"}""", "loan.nextDue is required." },
    };

    [Theory]
    [MemberData(nameof(BadTerms))]
    public async Task A_new_loan_whose_terms_are_refused_sends_nothing_to_the_bank_and_adds_nothing(string terms, string words)
    {
        await using var app = BankFeedApp.Start();
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, LoanBank);
        var name = BudgetKit.Name("Invented Loan");

        var response = await CreateLinked(app, name, connection, JsonNode.Parse(terms));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(words, await BankFeedApp.Detail(response));
        Assert.Empty(app.Openfeed.Requests);
        await app.Db(async db => Assert.False(await db.Set<Budgeting.Api.Accounts.Account>().IgnoreQueryFilters().AnyAsync(a => a.Name == name)));
    }

    [Fact]
    public async Task A_loan_that_has_rows_is_linked_with_no_starting_balance()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var loan = await LoanAsync(api, -500000);
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, LoanBank);
        Pages(app, (LoanBank, [Row("tx-1", "2026-11-02", "-12.34")]));

        var view = await BankFeedApp.Json(await PutLink(app, loan, connection));

        Assert.Equal("working", (string?)view["state"]);
        var rows = await MatchKit.AllOnAsync(app, loan);
        Assert.Equal(-500000, Assert.Single(rows, r => r.IsStartingBalance).AmountCents); // the one the loan was made with
        Assert.Equal((-1234L, TransactionState.Uncleared, true),
            (rows.Single(r => r.ImportId is not null).AmountCents, rows.Single(r => r.ImportId is not null).State, rows.Single(r => r.ImportId is not null).NeedsApproval));
        Assert.Equal(-501234, (await api.Account(loan)).Cents("balanceCents"));
    }

    [Theory]
    [InlineData("1000.00")]
    [InlineData("-1000.00")]
    public async Task A_loan_with_no_rows_starts_from_the_banks_balance_as_money_owed_whichever_sign_it_comes_with(string bankBalance)
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var loan = await LoanAsync(api);
        Assert.Empty(await MatchKit.AllOnAsync(app, loan));
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, LoanBank);
        Balance(app, bankBalance);
        Pages(app, (LoanBank, [Row("tx-1", "2026-11-02", "-12.34"), Row("tx-2", "2026-11-03", "50.00", "INVENTED REPAYMENT")]));

        await BankFeedApp.Json(await PutLink(app, loan, connection));

        var start = Assert.Single(await MatchKit.AllOnAsync(app, loan), r => r.IsStartingBalance);
        Assert.Equal((new DateOnly(2026, 10, 31), -100000L - (-1234 + 5000)), (start.Date, start.AmountCents));
        Assert.Equal(-100000, (await api.Account(loan)).Cents("balanceCents"));
    }

    [Fact]
    public async Task A_paid_out_loan_with_no_rows_gets_no_starting_balance()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var loan = await LoanAsync(api);
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, LoanBank);
        Balance(app, "0.00");

        await BankFeedApp.Json(await PutLink(app, loan, connection));

        Assert.Empty(await MatchKit.AllOnAsync(app, loan));
    }

    [Fact]
    public async Task A_bank_balance_owed_past_the_largest_amount_is_refused_rather_than_failing()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var loan = await LoanAsync(api);
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, LoanBank);
        var most = Budgeting.Api.Import.ImportPlanner.MaxCents;
        Balance(app, $"{most / 100}.{most % 100:00}");
        Pages(app, (LoanBank, [Row("tx-1", "2026-11-03", "50.00")]));

        var response = await PutLink(app, loan, connection);

        Assert.Equal((HttpStatusCode.Conflict, "bank_feed_account_unavailable"), (response.StatusCode, await BankFeedApp.Code(response)));
        Assert.Empty(await MatchKit.AllOnAsync(app, loan));
    }

    [Fact]
    public async Task An_account_made_a_loan_while_the_bank_is_read_is_not_linked_as_the_kind_it_was()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await api.CreateAccount(BudgetKit.Name("Changing"));
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, LoanBank);
        Balance(app, "1000.00");
        app.BeforeSave.Arm(db => db.ChangeTracker.Entries<BankConnection>().Any(e => e.State == EntityState.Modified),
            async () => await api.Ok(api.Patch($"/api/accounts/{account}", new { group = "loan", loan = Terms })));

        var response = await PutLink(app, account, connection);

        Assert.True(app.BeforeSave.Ran);
        Assert.Equal((HttpStatusCode.Conflict, "bank_feed_busy"), (response.StatusCode, await BankFeedApp.Code(response)));
        Assert.Empty(await MatchKit.AllOnAsync(app, account));
        Assert.Null((await api.Account(account)).GetProperty("bankFeed").GetString());
    }

    [Fact]
    public async Task Moving_a_loans_start_date_earlier_keeps_what_is_owed()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var loan = await LoanAsync(api);
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, LoanBank);
        Balance(app, "1000.00");
        var first = Row("tx-1", "2026-11-02", "-12.34");
        Pages(app, (LoanBank, [first]));
        await BankFeedApp.Json(await PutLink(app, loan, connection));
        Pages(app, (LoanBank, [Row("tx-0", "2026-10-15", "50.00", "INVENTED REPAYMENT"), first]));

        var answer = await BankFeedApp.Json(await app.Keep(app.Client().PatchAsync($"/api/budgets/{TestHost.DefaultBudgetId}/accounts/{loan}/bank-link",
            JsonContent.Create(new { startDate = "2026-10-01" }))));

        Assert.Equal((1, "moved"), (answer["added"]!.GetValue<int>(), (string?)answer["startingBalance"]));
        var start = Assert.Single(await MatchKit.AllOnAsync(app, loan), r => r.IsStartingBalance);
        Assert.Equal((new DateOnly(2026, 9, 30), -100000L + 1234 - 5000), (start.Date, start.AmountCents));
        Assert.Equal(-100000, (await api.Account(loan)).Cents("balanceCents"));
    }

    // ---------------------------------------------------------------- what comes in

    [Fact]
    public async Task A_fed_loan_row_takes_no_category_from_its_payee_and_is_ticked_without_one()
    {
        await using var app = BankFeedApp.Start();
        var (api, loan, connection) = await LinkedLoanAsync(app, Row("tx-1", "2026-11-02", "-12.34"), Row("tx-2", "2026-11-03", "-5.00", "Invented Income"));
        var cash = await PullKit.AccountAsync(app);
        var category = await api.Spending();
        await api.CreateTransaction(new { accountId = cash, date = "2026-10-20", amountCents = -100, payeeName = Interest, categoryId = category });
        await api.CreateTransaction(new { accountId = cash, date = "2026-10-20", amountCents = 100, payeeName = "Invented Income", isIncome = true });

        await PullKit.PullAsync(app, connection);

        var row = await FedAsync(app, loan, "tx-1");
        Assert.NotNull(row.PayeeId);
        Assert.Equal(((Guid?)null, false), (row.CategoryId, row.IsIncome));
        var other = await FedAsync(app, loan, "tx-2");
        Assert.Equal(((Guid?)null, false), (other.CategoryId, other.IsIncome));
        var shown = await api.Transaction(loan, row.Id);
        Assert.Equal((false, true), (shown.GetProperty("needsCategory").GetBoolean(), shown.GetProperty("needsAttention").GetBoolean()));
        Assert.Equal(2, await AttentionAsync(api, loan));

        await api.Ok(api.Patch($"/api/transactions/{row.Id}", new { state = "cleared" }));

        var ticked = await FedAsync(app, loan, "tx-1");
        Assert.Equal((TransactionState.Cleared, false, (Guid?)null), (ticked.State, ticked.NeedsApproval, ticked.CategoryId));
        Assert.Equal(1, await AttentionAsync(api, loan));

        // The bulk clear takes the other the same way.
        await api.Ok(api.Post("/api/transactions/bulk", new { ids = new[] { other.Id }, action = "clear" }));
        Assert.Equal(0, await AttentionAsync(api, loan));
    }

    [Fact]
    public async Task An_ingested_loan_row_takes_no_category_from_its_payee()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var loan = await LoanAsync(api, -500000);
        var cash = await PullKit.AccountAsync(app);
        await api.CreateTransaction(new { accountId = cash, date = "2026-10-20", amountCents = -100, payeeName = "Invented Lender", categoryId = await api.Spending() });

        var id = (await api.Ingest(loan, new { importId = "http:1", date = "2026-11-06", amountCents = -1500, payeeName = "Invented Lender" }))
            .GetProperty("results")[0].GetProperty("transactionId").GetGuid();

        var row = (await MatchKit.RowAsync(app, id))!;
        Assert.NotNull(row.PayeeId);
        Assert.Equal(((Guid?)null, false), (row.CategoryId, row.IsIncome));
    }

    [Fact]
    public async Task A_loan_row_a_payee_rule_moves_takes_no_category()
    {
        await using var app = BankFeedApp.Start();
        var (api, loan, connection) = await LinkedLoanAsync(app, Row("tx-1", "2026-11-02", "-12.34"), Row("tx-2", "2026-11-03", "-5.00"));
        var cash = await PullKit.AccountAsync(app);
        await api.CreateTransaction(new { accountId = cash, date = "2026-10-20", amountCents = -100, payeeName = "Invented Lender", categoryId = await api.Spending() });
        await PullKit.PullAsync(app, connection);
        var edited = await FedAsync(app, loan, "tx-1");

        var answer = await api.Ok(api.Patch($"/api/transactions/{edited.Id}", new { payeeName = "Invented Lender" }));

        Assert.Equal(1, answer.GetProperty("ruleMade").GetProperty("moved").GetInt32());
        var moved = await FedAsync(app, loan, "tx-2");
        Assert.NotEqual(edited.PayeeId, moved.PayeeId);
        Assert.Equal(((Guid?)null, false), (moved.CategoryId, moved.IsIncome));
    }

    [Fact]
    public async Task A_pull_and_the_rows_of_a_loan_leave_its_terms_and_repayment_need_alone()
    {
        await using var app = BankFeedApp.Start();
        var (api, loan, connection) = await LinkedLoanAsync(app, Row("tx-1", "2026-11-02", "-12.34"), Row("tx-2", "2026-11-03", "800.00", "INVENTED REPAYMENT"));
        var terms = (await api.Account(loan)).GetProperty("loan").GetRawText();
        var need = (await api.Get($"/api/categories/{await PaymentCategoryAsync(api, loan)}/need")).GetRawText();

        var pull = await PullKit.PullAsync(app, connection);

        Assert.Equal(2, Assert.Single(pull.Links).Value.Created);
        Assert.Equal(terms, (await api.Account(loan)).GetProperty("loan").GetRawText());
        Assert.Equal(need, (await api.Get($"/api/categories/{await PaymentCategoryAsync(api, loan)}/need")).GetRawText());
        // A second pull adds nothing.
        Assert.Equal((0, 2), (await PullKit.PullAsync(app, connection)).Links.Values.Select(c => (c.Created, c.AlreadyIn)).Single());
    }

    // ---------------------------------------------------------------- repayments

    [Fact]
    public async Task A_typed_payment_matches_both_bank_rows_as_they_arrive()
    {
        await using var app = BankFeedApp.Start();
        var (api, loan, connection) = await LinkedLoanAsync(app);
        var cash = await PullKit.AccountAsync(app);
        await PullKit.LinkAsync(app, connection, cash, CashBank);
        var payment = await PaymentCategoryAsync(api, loan);
        await api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = -80000, transferAccountId = loan, categoryId = payment, cleared = true });
        Pages(app, (CashBank, [Row("tx-c", "2026-11-11", "-800.00", "INVENTED LOAN REPAYMENT")]), (LoanBank, [Row("tx-l", "2026-11-11", "800.00", "INVENTED REPAYMENT RECEIVED")]));

        var pull = await PullKit.PullAsync(app, connection);

        Assert.Equal((0, 2), (pull.Links.Values.Sum(c => c.Created), pull.Links.Values.Sum(c => c.Matched)));
        var cashLeg = await FedAsync(app, cash, "tx-c", CashBank);
        var loanLeg = await FedAsync(app, loan, "tx-l");
        Assert.NotNull(cashLeg.TransferPairId);
        Assert.Equal(cashLeg.TransferPairId, loanLeg.TransferPairId);
        Assert.Equal((payment, (Guid?)null), (cashLeg.CategoryId, loanLeg.CategoryId));
        Assert.Equal(cashLeg.Date, loanLeg.Date);
    }

    [Fact]
    public async Task A_fed_repayment_on_each_account_gives_the_same_budget_as_one_payment_between_them()
    {
        await using var app = BankFeedApp.Start();
        async Task<(TestApi Api, Guid Cash, Guid Loan, Guid Payment)> HouseholdAsync()
        {
            var api = new TestApi(app.Client()).ForBudget(await BudgetKit.CreateBudgetAsync(app.Client(), BudgetKit.Name("Loan budget")));
            var cash = await api.CreateAccount("Everyday", openingCents: 300000);
            var loan = await LoanAsync(api, -500000, "Invented Loan");
            var payment = await PaymentCategoryAsync(api, loan);
            await api.Ok(api.Put($"/api/budget/2026-11/categories/{payment}", new { allocatedCents = 90000 }));
            return (api, cash, loan, payment);
        }

        async Task<string> FiguresAsync(TestApi api)
        {
            var months = new List<string>();
            foreach (var month in new[] { "2026-11", "2026-12" })
                months.Add(BudgetKit.WithoutIds((await api.Get($"/api/budget/{month}")).GetRawText()));
            return string.Join(Environment.NewLine, months);
        }

        var paid = await HouseholdAsync();
        await paid.Api.CreateTransaction(new { accountId = paid.Cash, date = "2026-11-11", amountCents = -80000, transferAccountId = paid.Loan, categoryId = paid.Payment, cleared = true });

        var fed = await HouseholdAsync();
        Assert.NotEqual(await FiguresAsync(paid.Api), await FiguresAsync(fed.Api)); // before the repayment
        var connection = await PullKit.SeedConnectionAsync(app, budgetId: fed.Api.BudgetId);
        await PullKit.LinkAsync(app, connection, fed.Cash, CashBank, budgetId: fed.Api.BudgetId);
        await PullKit.LinkAsync(app, connection, fed.Loan, LoanBank, budgetId: fed.Api.BudgetId);
        Pages(app, (CashBank, [Row("tx-c", "2026-11-11", "-800.00", "INVENTED LOAN REPAYMENT")]), (LoanBank, [Row("tx-l", "2026-11-11", "800.00", "INVENTED REPAYMENT RECEIVED")]));
        await PullKit.PullAsync(app, connection, fed.Api.BudgetId);
        await fed.Api.Ok(fed.Api.Patch($"/api/transactions/{(await FedAsync(app, fed.Cash, "tx-c", CashBank)).Id}", new { categoryId = fed.Payment, state = "cleared" }));
        await fed.Api.Ok(fed.Api.Patch($"/api/transactions/{(await FedAsync(app, fed.Loan, "tx-l")).Id}", new { state = "cleared" }));

        Assert.Equal(await FiguresAsync(paid.Api), await FiguresAsync(fed.Api));
        foreach (var (one, other) in new[] { (paid.Cash, fed.Cash), (paid.Loan, fed.Loan) })
            Assert.Equal((await paid.Api.Account(one)).Cents("balanceCents"), (await fed.Api.Account(other)).Cents("balanceCents"));
    }

    // ---------------------------------------------------------------- reconciling

    [Fact]
    public async Task A_fed_loan_reconciles_to_the_banks_balance_once_its_rows_are_ticked()
    {
        await using var app = BankFeedApp.Start();
        var (api, loan, connection) = await LinkedLoanAsync(app, Row("tx-1", "2026-11-02", "-12.34"));
        await PullKit.PullAsync(app, connection);
        var row = await FedAsync(app, loan, "tx-1");
        await api.Ok(api.Patch($"/api/transactions/{row.Id}", new { state = "cleared" }));

        await api.Ok(api.Post($"/api/accounts/{loan}/reconcile", new { bankBalanceCents = -501234, addBalancingTransaction = false }));

        var rows = await MatchKit.AllOnAsync(app, loan);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal(TransactionState.Reconciled, r.State));
        // The next pull brings the reconciled row in no second time.
        await PullKit.PullAsync(app, connection);
        Assert.Equal(2, (await MatchKit.AllOnAsync(app, loan)).Count);
    }
}
