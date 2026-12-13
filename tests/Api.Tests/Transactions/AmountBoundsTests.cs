using System.Net;
using Budgeting.Api.Accounts;
using Budgeting.Api.Import;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// Amounts from outside are bounded before they are saved (AGENTS.md), because the engine's arithmetic is checked: one row
/// beyond <see cref="ImportPlanner.MaxCents"/> either way would make every budget read throw. Every write path that stores a
/// transaction amount, a split line, an opening figure, a valuation, a reconcile's bank balance or a loan repayment refuses
/// one with a 400 in plain words, and nothing is saved. All names and figures are invented.
/// </summary>
public class AmountBoundsTests(TestHost host) : IClassFixture<TestHost>
{
    private const long Max = ImportPlanner.MaxCents;
    private const string Beyond = "is beyond the largest amount the app can hold.";
    private readonly TestApi _api = new(host.CreateClient());

    private async Task<List<Transaction>> RowsAsync(Guid accountId)
    {
        List<Transaction> rows = [];
        await host.WithDbAsync(async db => rows = await db.Set<Transaction>().AsNoTracking().Where(t => t.AccountId == accountId).ToListAsync());
        return rows;
    }

    [Fact]
    public async Task Ingest_refuses_a_row_beyond_the_largest_amount_and_imports_nothing()
    {
        var account = await _api.CreateAccount(Budgets.BudgetKit.Name("Ingest bound"));

        var response = await _api.Post($"/api/ingest/accounts/{account}/transactions", new
        {
            source = "testbank",
            transactions = new object[]
            {
                new { importId = "big:a", date = "2026-11-14", amountCents = 9_000_000_000_000_000_000L, payeeName = "Corner Deli" },
                new { importId = "big:b", date = "2026-11-14", amountCents = 9_000_000_000_000_000_000L, payeeName = "Corner Deli" },
            },
        });

        Assert.Equal($"Transaction 1 (big:a): its amount {Beyond} Nothing was imported.", await TestApi.Problem(response, HttpStatusCode.BadRequest));
        Assert.Empty(await RowsAsync(account));
    }

    [Fact]
    public async Task Ingest_takes_the_largest_amount_either_way()
    {
        var account = await _api.CreateAccount(Budgets.BudgetKit.Name("Ingest edge"));
        var result = await _api.Ingest(account,
            new { importId = "edge:a", date = "2026-11-14", amountCents = Max, payeeName = "Corner Deli" },
            new { importId = "edge:b", date = "2026-11-14", amountCents = -Max, payeeName = "Corner Deli" });
        Assert.Equal(2, result.GetProperty("created").GetInt32());
    }

    [Fact]
    public async Task A_hand_entry_beyond_the_largest_amount_is_refused()
    {
        var account = await _api.CreateAccount(Budgets.BudgetKit.Name("Hand bound"));
        var category = await _api.Spending();

        var response = await _api.Post("/api/transactions", new { accountId = account, date = "2026-11-10", amountCents = Max + 1, categoryId = category });

        Assert.Equal($"The amount {Beyond}", await TestApi.Problem(response, HttpStatusCode.BadRequest));
        Assert.Empty(await RowsAsync(account));
        await _api.CreateTransaction(new { accountId = account, date = "2026-11-10", amountCents = -Max, categoryId = category });
    }

    [Fact]
    public async Task An_edit_to_an_amount_beyond_the_largest_is_refused_and_the_row_keeps_its_amount()
    {
        var account = await _api.CreateAccount(Budgets.BudgetKit.Name("Edit bound"));
        var id = (await _api.CreateTransaction(new { accountId = account, date = "2026-11-10", amountCents = -1_000, categoryId = await _api.Spending() })).Id();

        var response = await _api.Patch($"/api/transactions/{id}", new { amountCents = -Max - 1 });

        Assert.Equal($"The amount {Beyond}", await TestApi.Problem(response, HttpStatusCode.BadRequest));
        Assert.Equal(-1_000, Assert.Single(await RowsAsync(account)).AmountCents);
    }

    [Fact]
    public async Task Split_lines_that_wrap_round_to_add_up_are_refused()
    {
        var account = await _api.CreateAccount(Budgets.BudgetKit.Name("Split bound"));
        var category = await _api.Spending();

        // long.MaxValue twice wraps round to -2, the row's amount.
        var response = await _api.Post("/api/transactions", new
        {
            accountId = account, date = "2026-11-10", amountCents = -2L,
            splits = new[] { new { categoryId = category, amountCents = long.MaxValue }, new { categoryId = category, amountCents = long.MaxValue } },
        });

        Assert.Equal($"A split line's amount {Beyond}", await TestApi.Problem(response, HttpStatusCode.BadRequest));
        Assert.Empty(await RowsAsync(account));
    }

    [Fact]
    public async Task A_transfer_of_the_smallest_long_is_refused_before_its_other_leg_is_made_and_nothing_is_stored()
    {
        var from = await _api.CreateAccount(Budgets.BudgetKit.Name("Transfer bound from"));
        var to = await _api.CreateAccount(Budgets.BudgetKit.Name("Transfer bound to"));

        var response = await _api.Post("/api/transactions", new { accountId = from, date = "2026-11-10", amountCents = long.MinValue, transferAccountId = to });

        Assert.Equal($"The amount {Beyond}", await TestApi.Problem(response, HttpStatusCode.BadRequest));
        Assert.Empty(await RowsAsync(from));
        Assert.Empty(await RowsAsync(to));
        await _api.Get($"/api/accounts/{to}/transactions");
        await _api.Get("/api/accounts");
    }

    [Fact]
    public async Task An_opening_figure_beyond_the_largest_amount_is_refused_for_every_kind()
    {
        foreach (var (group, kind) in new[] { ("cash", (string?)null), ("tracking", "property") })
        {
            var name = Budgets.BudgetKit.Name("Opening bound");
            var response = await _api.Post("/api/accounts", new { name, group, trackingKind = kind, openingCents = Max + 1, asAt = "2026-11-01" });
            Assert.Equal($"The opening figure {Beyond}", await TestApi.Problem(response, HttpStatusCode.BadRequest));
            var stored = true;
            await host.WithDbAsync(async db => stored = await db.Set<Account>().AnyAsync(a => a.Name == name));
            Assert.False(stored);
        }
    }

    [Fact]
    public async Task A_valuation_beyond_the_largest_amount_is_refused()
    {
        var house = await _api.CreateAccount(Budgets.BudgetKit.Name("Valuation bound"), group: "tracking", openingCents: 50_000_000, trackingKind: "property");

        var response = await _api.Post($"/api/accounts/{house}/valuations", new { date = "2026-11-20", amountCents = -Max - 1 });

        Assert.Equal($"The value {Beyond}", await TestApi.Problem(response, HttpStatusCode.BadRequest));
        Assert.Single((await _api.Get($"/api/accounts/{house}/valuations")).GetProperty("valuations").EnumerateArray());
    }

    [Fact]
    public async Task A_reconcile_with_a_bank_balance_beyond_the_largest_amount_is_refused_and_changes_nothing()
    {
        var account = await _api.CreateAccount(Budgets.BudgetKit.Name("Reconcile bound"), openingCents: 10_000);

        var response = await _api.Post($"/api/accounts/{account}/reconcile", new { bankBalanceCents = long.MinValue, addBalancingTransaction = true });

        Assert.Equal($"The bank balance {Beyond}", await TestApi.Problem(response, HttpStatusCode.BadRequest));
        var row = Assert.Single(await RowsAsync(account));
        Assert.NotEqual(TransactionState.Reconciled, row.State);
    }

    [Fact]
    public async Task A_balancing_row_beyond_the_largest_amount_is_refused()
    {
        // Each figure is within the bound; the difference between them is not.
        var account = await _api.CreateAccount(Budgets.BudgetKit.Name("Balancing bound"), openingCents: -Max);

        var response = await _api.Post($"/api/accounts/{account}/reconcile", new { bankBalanceCents = Max, addBalancingTransaction = true });

        Assert.Equal($"The difference from the bank balance {Beyond}", await TestApi.Problem(response, HttpStatusCode.BadRequest));
        Assert.Single(await RowsAsync(account));
    }

    [Fact]
    public async Task A_loan_repayment_beyond_the_largest_amount_is_refused()
    {
        var name = Budgets.BudgetKit.Name("Loan bound");
        var response = await _api.Post("/api/accounts", new
        {
            name, group = "loan", openingCents = -1_000_000, asAt = "2026-11-01",
            loan = new { rateBasisPoints = 615, repaymentCents = Max + 1, frequency = "monthly", nextDue = "2026-12-01" },
        });
        Assert.Equal($"The repayment {Beyond}", await TestApi.Problem(response, HttpStatusCode.BadRequest));
    }

    /// <summary>Two rows no write path makes any more, stored straight into the database (data from before the bound).</summary>
    private static async Task<Guid> StoreHugeRowsAsync(FixedDateApp app, bool card = false)
    {
        var account = await app.Api.CreateAccount("Everyday", group: card ? "credit" : "cash");
        var category = card ? await app.Api.Spending() : (Guid?)null;
        await app.WithDbAsync(async db =>
        {
            for (var i = 0; i < 2; i++)
                db.Add(new Transaction
                {
                    AccountId = account, Date = new DateOnly(2026, 11, 10 + i), AmountCents = card ? -5_000_000_000_000_000_000L : 5_000_000_000_000_000_000L,
                    IsIncome = !card, CategoryId = category, State = TransactionState.Cleared, CreatedAt = DateTimeOffset.UtcNow,
                });
            await db.SaveChangesAsync();
        });
        return account;
    }

    private const string CouldNotWorkOut = "The budget could not be worked out from the stored data: an amount is beyond the largest amount the app can hold.";

    [Fact]
    public async Task Stored_amounts_that_overflow_answer_the_budget_read_with_409_and_words_not_a_bare_500()
    {
        using var app = new FixedDateApp("2026-11-20");
        await StoreHugeRowsAsync(app);
        Assert.Equal(CouldNotWorkOut, await TestApi.Problem(await app.Api.GetResponse("/api/budget/2026-11"), HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Stored_card_spending_that_overflows_answers_the_budget_read_with_409_and_words()
    {
        using var app = new FixedDateApp("2026-11-20");
        await StoreHugeRowsAsync(app, card: true);
        Assert.Equal(CouldNotWorkOut, await TestApi.Problem(await app.Api.GetResponse("/api/budget/2026-11"), HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Stored_amounts_that_overflow_answer_the_reports_with_409_and_words()
    {
        using var app = new FixedDateApp("2026-11-20");
        await StoreHugeRowsAsync(app);
        foreach (var report in new[] { "profit-loss", "net-worth", "balances" })
            Assert.Equal(CouldNotWorkOut, await TestApi.Problem(await app.Api.GetResponse($"/api/reports/{report}?range=all"), HttpStatusCode.Conflict));
    }

    /// <summary>
    /// What the engine's checked arithmetic throws on stored amounts it cannot add (an overflow, which the card step also throws
    /// when its figures cannot be shared) answers the same 409 words as the engine's refusal of a row, never a bare 500; its own
    /// message never reaches a person. Anything else (a bug, an empty sequence) is not dressed up as an amount: it takes the
    /// ordinary 500 path with its Error event.
    /// </summary>
    [Fact]
    public void Only_an_overflow_or_the_engines_refusal_of_a_row_answers_the_stored_data_words()
    {
        var overflow = new OverflowException("not shown");
        Assert.True(Budgeting.Api.Budget.BudgetComputation.IsStoredDataRefusal(overflow));
        var problem = Budgeting.Api.Budget.BudgetComputation.CouldNotWorkOut(overflow);
        Assert.Equal((409, CouldNotWorkOut), (problem.Status, problem.Message));
        Assert.True(Budgeting.Api.Budget.BudgetComputation.IsStoredDataRefusal(new ArgumentException("a row the engine refuses")));
        Assert.False(Budgeting.Api.Budget.BudgetComputation.IsStoredDataRefusal(new InvalidOperationException("an engine bug")));
        Assert.False(Budgeting.Api.Budget.BudgetComputation.IsStoredDataRefusal(new NullReferenceException()));
    }
}
