using System.Net;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Undo;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// Bulk setCategory to Unallocated (<c>isIncome: true</c>, docs/SPEC.md 4.4): every ticked or matched row that may take income
/// becomes income, and a row <see cref="TransactionShape.Check"/> refuses income on (anything off a cash account) is left alone
/// and counted in <c>skippedNoIncome</c>, beside the existing skips. Each test works in a budget of its own. All names and
/// figures are invented.
/// </summary>
public class BulkIncomeTests(TestHost host) : IClassFixture<TestHost>
{
    private static readonly object Loan = new { rateBasisPoints = 600, repaymentCents = 150000, frequency = "monthly", nextDue = "2026-12-01" };

    private readonly TestApi _admin = new(host.CreateClient());

    private async Task<TestApi> NewBudget() => _admin.ForBudget(await BudgetKit.CreateBudgetAsync(_admin.Client, BudgetKit.Name("Bulk income")));

    private static Task<HttpResponseMessage> Bulk(TestApi api, object body) => api.Post("/api/transactions/bulk", body);

    private async Task<Transaction> Stored(TestApi api, Guid id)
    {
        Transaction? row = null;
        await host.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == id), api.BudgetId);
        return row!;
    }

    private static int Count(System.Text.Json.JsonElement result, string name) => result.GetProperty(name).GetInt32();

    private static async Task Reconcile(TestApi api, Guid account)
    {
        var cleared = (await api.Account(account)).Cents("clearedBalanceCents");
        var result = await api.Ok(api.Post($"/api/accounts/{account}/reconcile", new { bankBalanceCents = cleared, addBalancingTransaction = false }));
        Assert.True(result.GetProperty("reconciled").GetBoolean());
    }

    [Fact]
    public async Task Ticked_rows_become_income_and_rows_off_a_cash_account_are_left_alone_and_counted()
    {
        var api = await NewBudget();
        var food = await api.NewCategory("Bi Food");
        var cash = await api.CreateAccount("Bi Cash", openingCents: 100000);
        var card = await api.CreateAccount("Bi Card", group: "credit");
        var loan = await api.CreateAccount("Bi Loan", group: "loan", openingCents: -500000, loan: Loan);
        var tracking = await api.CreateAccount("Bi Super", group: "tracking", openingCents: 500000, trackingKind: "super");

        var refund = (await api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = 4000, categoryId = food, payeeName = "Bi Market", cleared = true })).Id();
        var already = (await api.CreateTransaction(new { accountId = cash, date = "2026-11-06", amountCents = 9000, isIncome = true, payeeName = "Bi Office" })).Id();
        var onCard = (await api.CreateTransaction(new { accountId = card, date = "2026-11-07", amountCents = 1500, categoryId = food, payeeName = "Bi Market" })).Id();
        var onLoan = (await api.CreateTransaction(new { accountId = loan, date = "2026-11-08", amountCents = -2000, payeeName = "Bi Lender" })).Id();
        var onTracking = (await api.CreateTransaction(new { accountId = tracking, date = "2026-11-08", amountCents = 3000, categoryId = food, payeeName = "Bi Fund" })).Id();
        var transfer = (await api.CreateTransaction(new { accountId = cash, date = "2026-11-09", amountCents = -2500, transferAccountId = card })).Id();

        var result = await api.Ok(Bulk(api, new { ids = new[] { refund, already, onCard, onLoan, onTracking, transfer }, action = "setCategory", isIncome = true }));

        Assert.Equal((1, 1, 3, 1), (Count(result, "changed"), Count(result, "unchanged"), Count(result, "skippedNoIncome"), Count(result, "skippedTransfers")));
        var changed = await Stored(api, refund);
        Assert.True(changed.IsIncome);
        Assert.Null(changed.CategoryId);
        Assert.Equal((food, false), ((await Stored(api, onCard)).CategoryId!.Value, (await Stored(api, onCard)).IsIncome));
        Assert.False((await Stored(api, onLoan)).IsIncome);
        Assert.Equal(food, (await Stored(api, onTracking)).CategoryId);
        Assert.False((await Stored(api, transfer)).IsIncome);
    }

    [Fact]
    public async Task A_reconciled_cash_row_becomes_income_and_stays_reconciled()
    {
        var api = await NewBudget();
        var food = await api.NewCategory("Bi Rec Food");
        var cash = await api.CreateAccount("Bi Rec Cash", openingCents: 100000);
        var row = (await api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = 4000, categoryId = food, payeeName = "Bi Market", cleared = true })).Id();
        await Reconcile(api, cash);
        var balance = (await api.Account(cash)).Cents("balanceCents");

        var result = await api.Ok(Bulk(api, new { ids = new[] { row }, action = "setCategory", isIncome = true }));

        Assert.Equal((1, 0), (Count(result, "changed"), Count(result, "skippedReconciled")));
        var stored = await Stored(api, row);
        Assert.Equal((true, (Guid?)null, TransactionState.Reconciled), (stored.IsIncome, stored.CategoryId, stored.State));
        Assert.Equal(balance, (await api.Account(cash)).Cents("balanceCents"));
    }

    [Fact]
    public async Task The_filter_form_takes_income_and_counts_every_matched_row_once()
    {
        var api = await NewBudget();
        var food = await api.NewCategory("Bi Filter Food");
        var cash = await api.CreateAccount("Bi Filter Cash", openingCents: 100000, asAt: "2026-11-01");
        var card = await api.CreateAccount("Bi Filter Card", group: "credit");
        await api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = 4000, categoryId = food, payeeName = "Bi Market" });
        await api.CreateTransaction(new { accountId = cash, date = "2026-11-06", amountCents = 9000, isIncome = true, payeeName = "Bi Office" });
        await api.CreateTransaction(new { accountId = card, date = "2026-11-07", amountCents = -1500, categoryId = food, payeeName = "Bi Market" });
        await api.CreateTransaction(new
        {
            accountId = cash, date = "2026-11-09", amountCents = -5000, payeeName = "Bi Market",
            splits = new[] { new { categoryId = food, amountCents = -3000 }, new { categoryId = food, amountCents = -2000 } },
        });
        await api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = -2000, transferAccountId = card });
        var read = await api.Get("/api/transactions?limit=5000");
        var shown = read.GetProperty("totalCount").GetInt32();

        var result = await api.Ok(Bulk(api, new { action = "setCategory", isIncome = true, filter = new { }, expectedCount = shown, fingerprint = read.GetProperty("fingerprint").GetString() }));

        // The plain cash row, the income row, the card row, the split, both legs of the transfer, and the starting balances.
        Assert.Equal((1, 1, 1, 1, 2),
            (Count(result, "changed"), Count(result, "unchanged"), Count(result, "skippedNoIncome"), Count(result, "skippedSplits"),
             Count(result, "skippedTransfers")));
        Assert.True(Count(result, "skippedStartingBalances") >= 1);
        Assert.Equal(shown, Count(result, "changed") + Count(result, "unchanged") + Count(result, "skippedNoIncome") + Count(result, "skippedSplits")
            + Count(result, "skippedTransfers") + Count(result, "skippedStartingBalances"));
    }

    [Fact]
    public async Task The_read_counts_the_reconciled_rows_a_change_to_Unallocated_reaches_apart_from_those_a_category_reaches()
    {
        var api = await NewBudget();
        var food = await api.NewCategory("Bi Count Food");
        var cash = await api.CreateAccount("Bi Count Cash", openingCents: 100000);
        var card = await api.CreateAccount("Bi Count Card", group: "credit");
        await api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = -4000, categoryId = food, payeeName = "Bi Market", cleared = true });
        await api.CreateTransaction(new { accountId = card, date = "2026-11-05", amountCents = -1500, categoryId = food, payeeName = "Bi Market", cleared = true });
        await api.CreateTransaction(new { accountId = card, date = "2026-11-06", amountCents = -1700, categoryId = food, payeeName = "Bi Market", cleared = true });
        await Reconcile(api, cash);
        await Reconcile(api, card);
        await api.CreateTransaction(new { accountId = cash, date = "2026-11-07", amountCents = -900, categoryId = food, payeeName = "Bi Market" });

        var read = await api.Get("/api/transactions?limit=5000");

        // Three reconciled plain rows a category reaches; of them only the cash row may take income.
        Assert.Equal(3, read.GetProperty("reconciledCount").GetInt32());
        Assert.Equal(1, read.GetProperty("reconciledIncomeCount").GetInt32());
        Assert.Equal(0, (await api.Get($"/api/transactions?accountId={card}&limit=5000")).GetProperty("reconciledIncomeCount").GetInt32());
    }

    [Fact]
    public async Task A_change_to_Unallocated_undoes_to_each_category_and_redoes_to_income()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        var reconciled = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = 2500, categoryId = food, payeeName = "Bi Undo Shop", cleared = true })).Id();
        await Reconcile(app.Api, cash);
        var open = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = 1200, categoryId = food, payeeName = "Bi Undo Shop" })).Id();
        async Task<Transaction> Row(Guid id)
        {
            Transaction? row = null;
            await app.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == id));
            return row!;
        }

        var step = await app.RoundTripAsync(() => app.Api.Ok(Bulk(app.Api, new { ids = new[] { reconciled, open }, action = "setCategory", isIncome = true })));

        // The round trip ends undone: each row has its category back, not income, its state as it was.
        Assert.Equal((food, false, TransactionState.Reconciled), ((await Row(reconciled)).CategoryId!.Value, (await Row(reconciled)).IsIncome, (await Row(reconciled)).State));
        Assert.Equal((food, false, TransactionState.Uncleared), ((await Row(open)).CategoryId!.Value, (await Row(open)).IsIncome, (await Row(open)).State));
        await app.Redo(step);
        Assert.Equal(((Guid?)null, true, TransactionState.Reconciled), ((await Row(reconciled)).CategoryId, (await Row(reconciled)).IsIncome, (await Row(reconciled)).State));
        Assert.Equal(((Guid?)null, true, TransactionState.Uncleared), ((await Row(open)).CategoryId, (await Row(open)).IsIncome, (await Row(open)).State));
    }

    [Fact]
    public async Task A_category_and_income_together_or_neither_are_refused_in_words()
    {
        var api = await NewBudget();
        var food = await api.NewCategory("Bi Words Food");
        var cash = await api.CreateAccount("Bi Words Cash");
        var row = (await api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = -4000, categoryId = food, payeeName = "Bi Market" })).Id();

        Assert.Equal("Income goes to Unallocated, so it takes no category.",
            await TestApi.Problem(await Bulk(api, new { ids = new[] { row }, action = "setCategory", categoryId = food, isIncome = true }), HttpStatusCode.BadRequest));
        Assert.Equal("setCategory needs a categoryId, or isIncome: true for Unallocated.",
            await TestApi.Problem(await Bulk(api, new { ids = new[] { row }, action = "setCategory" }), HttpStatusCode.BadRequest));
        Assert.Equal("setCategory needs a categoryId, or isIncome: true for Unallocated.",
            await TestApi.Problem(await Bulk(api, new { ids = new[] { row }, action = "setCategory", isIncome = false }), HttpStatusCode.BadRequest));
        Assert.Equal(food, (await Stored(api, row)).CategoryId);
    }
}
