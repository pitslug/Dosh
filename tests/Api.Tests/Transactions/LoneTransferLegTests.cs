using System.Net;
using System.Text.Json;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Ingest;
using Budgeting.Api.Tests.Undo;
using Budgeting.Api.Transactions;
using Budgeting.Api.Accounts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// A transfer arriving as one leg only (owner, 5 December 2026; SPEC 2.4 and 4.4). A stored leg is lone by the engine's one
/// rule (<c>TransferPairs</c>: no other row sharing its <c>TransferPairId</c> mirrors it), and a lone leg is everywhere the plain
/// row it is in the budget: it is flagged as needing a category and counted, and a category (or Unallocated) chosen for it is
/// simply its category: the server accepts it, keeps its stored transfer, and the flag goes. A reconciled one takes it and stays
/// reconciled. The flag's answer is tested end to end. All names and figures are invented.
/// </summary>
public class LoneTransferLegTests
{
    private static readonly object Loan = new { rateBasisPoints = 600, repaymentCents = 150000, frequency = "monthly", nextDue = "2027-01-01" };

    private static JsonElement Row(JsonElement list, Guid id) =>
        list.GetProperty("transactions").EnumerateArray().Single(t => t.GetProperty("id").GetGuid() == id);

    /// <summary>A transfer of 200.00 out of an account of <paramref name="fromGroup"/> to one of <paramref name="toGroup"/>, then its other leg removed.</summary>
    private static async Task<(FixedDateApp App, Guid From, Guid To, Guid Lone)> LoneLegAsync(string toGroup, string fromGroup = "cash")
    {
        var app = new FixedDateApp("2026-12-10");
        var from = await app.Api.CreateAccount("Here", group: fromGroup, openingCents: fromGroup == "cash" ? 100_000 : 0, asAt: "2026-12-01",
            loan: fromGroup == "loan" ? Loan : null);
        var to = await app.Api.CreateAccount("Other side", group: toGroup, openingCents: 0, asAt: "2026-12-01", loan: toGroup == "loan" ? Loan : null);
        var created = await app.Api.CreateTransaction(new { accountId = from, date = "2026-12-05", amountCents = -20_000, transferAccountId = to });
        var lone = created.GetProperty("id").GetGuid();
        await app.WithDbAsync(async db =>
        {
            db.Remove(await db.Set<Transaction>().SingleAsync(t => t.AccountId == to && !t.IsStartingBalance));
            await db.SaveChangesAsync();
        });
        return (app, from, to, lone);
    }

    private static async Task<int> RowsOn(FixedDateApp app, Guid account)
    {
        var count = 0;
        await app.WithDbAsync(async db => count = await db.Set<Transaction>().CountAsync(t => t.AccountId == account && !t.IsStartingBalance));
        return count;
    }

    [Theory]
    [InlineData("cash")]
    [InlineData("credit")]
    public async Task A_cash_leg_whose_other_leg_is_missing_asks_for_a_category_and_counts_as_uncategorised(string toGroup)
    {
        var (app, cash, _, lone) = await LoneLegAsync(toGroup);
        using var _ = app;

        var row = Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), lone);
        Assert.True(row.GetProperty("loneLeg").GetBoolean());
        Assert.True(row.GetProperty("needsCategory").GetBoolean());
        Assert.True(row.GetProperty("needsAttention").GetBoolean());
        Assert.True(row.GetProperty("countsToCategorise").GetBoolean());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("transferCategory").ValueKind);
        Assert.Equal(1, (await app.Api.Account(cash)).GetProperty("attentionCount").GetInt32());

        var all = await app.Api.Get("/api/transactions?category=none");
        Assert.Contains(all.GetProperty("transactions").EnumerateArray(), t => t.GetProperty("id").GetGuid() == lone);
        Assert.Equal(1, all.GetProperty("toCategoriseCount").GetInt32());
        // Hiding transfers never hides it: in the budget it is an ordinary row.
        var hidden = await app.Api.Get("/api/transactions?transfers=hide");
        Assert.Contains(hidden.GetProperty("transactions").EnumerateArray(), t => t.GetProperty("id").GetGuid() == lone);

        Assert.Equal(-20_000, (await app.Month("2026-12")).Cents("uncategorisedCents"));
    }

    [Fact]
    public async Task A_transfer_with_both_legs_asks_for_nothing()
    {
        using var app = new FixedDateApp("2026-12-10");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-12-01");
        var savings = await app.Api.CreateAccount("Savings", openingCents: 0, asAt: "2026-12-01");
        var created = await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-05", amountCents = -20_000, transferAccountId = savings });

        var row = Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), created.Id());
        Assert.False(row.GetProperty("loneLeg").GetBoolean());
        Assert.False(row.GetProperty("needsCategory").GetBoolean());
        Assert.Equal(0, (await app.Api.Account(cash)).GetProperty("attentionCount").GetInt32());
        Assert.Equal(0, (await app.Month("2026-12")).Cents("uncategorisedCents"));
    }

    [Theory]
    [InlineData("cash")]
    [InlineData("credit")]
    public async Task Choosing_a_category_on_a_lone_leg_is_simply_its_category_and_the_flag_goes(string toGroup)
    {
        // The register's answer to the flag: the quick pick and the edit row send the category alone. Its stored transfer and
        // pair id are kept; it is still lone, and the budget counts it under that category.
        var (app, cash, other, lone) = await LoneLegAsync(toGroup);
        using var _ = app;
        var spending = await app.Api.Spending();
        Guid? pairBefore = null;
        await app.WithDbAsync(async db => pairBefore = (await db.Set<Transaction>().SingleAsync(t => t.Id == lone)).TransferPairId);

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{lone}", new { categoryId = spending }));

        var row = Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), lone);
        Assert.Equal(other, row.GetProperty("transferAccountId").GetGuid());
        Assert.Equal(spending, row.GetProperty("categoryId").GetGuid());
        Assert.True(row.GetProperty("loneLeg").GetBoolean());
        Assert.False(row.GetProperty("needsCategory").GetBoolean());
        Assert.Equal(0, (await app.Api.Account(cash)).GetProperty("attentionCount").GetInt32());
        Assert.Equal(0, await RowsOn(app, other));
        await app.WithDbAsync(async db => Assert.Equal(pairBefore, (await db.Set<Transaction>().SingleAsync(t => t.Id == lone)).TransferPairId));
        var month = await app.Month("2026-12");
        Assert.Equal(0, month.Cents("uncategorisedCents"));
        Assert.Equal(-20_000, month.Figures(spending).Cents("activityCents"));
    }

    [Fact]
    public async Task Choosing_Unallocated_on_a_lone_cash_leg_makes_it_income()
    {
        var (app, cash, other, lone) = await LoneLegAsync("cash");
        using var _ = app;

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{lone}", new { isIncome = true }));

        var row = Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), lone);
        Assert.Equal(other, row.GetProperty("transferAccountId").GetGuid());
        Assert.True(row.GetProperty("isIncome").GetBoolean());
        Assert.False(row.GetProperty("needsCategory").GetBoolean());
    }

    [Fact]
    public async Task A_lone_card_leg_is_flagged_counts_as_no_payment_and_takes_a_category_as_card_spending()
    {
        // The two card-leg gaps of 3 December 2026: a card leg to cash, or to another card, arriving alone was payment activity
        // with no cash behind it. As the plain card row it is, uncategorised, it has no budget effect and asks for a category;
        // the category chosen makes it card spending on that category.
        foreach (var toGroup in new[] { "cash", "credit" })
        {
            var (app, card, _, lone) = await LoneLegAsync(toGroup, fromGroup: "credit");
            using var _ = app;
            var paymentCategory = (await app.Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();

            var row = Row(await app.Api.Get($"/api/accounts/{card}/transactions"), lone);
            Assert.True(row.GetProperty("loneLeg").GetBoolean());
            Assert.True(row.GetProperty("needsCategory").GetBoolean());
            var month = await app.Month("2026-12");
            Assert.Equal(0, month.Figures(paymentCategory).Cents("availableCents"));

            var spending = await app.Api.Spending();
            await app.Allocate("2026-12", spending, 20_000);
            await app.Api.Ok(app.Api.Patch($"/api/transactions/{lone}", new { categoryId = spending }));
            month = await app.Month("2026-12");
            Assert.Equal(0, month.Figures(spending).Cents("availableCents"));
            Assert.Equal(20_000, month.Figures(paymentCategory).Cents("availableCents"));
        }
    }

    [Fact]
    public async Task Naming_a_payee_with_no_transfer_makes_it_an_ordinary_row()
    {
        // As for any stored transfer: transferAccountId null with a payee unlinks it (the edit row sends this when Payee names a payee).
        var (app, cash, _, lone) = await LoneLegAsync("cash");
        using var _ = app;
        var spending = await app.Api.Spending();

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{lone}", new { transferAccountId = (Guid?)null, payeeName = "Lone Leg Newsagent", categoryId = spending }));
        var row = Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), lone);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("transferAccountId").ValueKind);
        Assert.Equal("Lone Leg Newsagent", row.Str("payeeName"));
        Assert.False(row.GetProperty("loneLeg").GetBoolean());
    }

    [Fact]
    public async Task An_edit_that_chooses_no_category_leaves_the_leg_lone_and_creates_no_other_leg()
    {
        var (app, cash, other, lone) = await LoneLegAsync("cash");
        using var _ = app;
        Guid? pairBefore = null;
        await app.WithDbAsync(async db => pairBefore = (await db.Set<Transaction>().SingleAsync(t => t.Id == lone)).TransferPairId);

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{lone}", new { memo = "Still on its own" }));
        // Its stored transfer is untouched: the same other account and the same pair id.
        await app.WithDbAsync(async db => Assert.Equal(pairBefore, (await db.Set<Transaction>().SingleAsync(t => t.Id == lone)).TransferPairId));
        Assert.NotNull(pairBefore);

        var row = Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), lone);
        Assert.Equal(other, row.GetProperty("transferAccountId").GetGuid());
        Assert.True(row.GetProperty("loneLeg").GetBoolean());
        Assert.Equal("Still on its own", row.Str("memo"));
        Assert.Equal(0, await RowsOn(app, other));
    }

    [Fact]
    public async Task A_lone_leg_with_no_category_cannot_be_cleared()
    {
        var (app, _, _, lone) = await LoneLegAsync("cash");
        using var _ = app;

        var refusal = await TestApi.Problem(await app.Api.Patch($"/api/transactions/{lone}", new { cleared = true }), HttpStatusCode.Conflict);
        Assert.Contains("Choose a category before clearing this transaction.", refusal);
    }

    [Fact]
    public async Task Naming_the_other_account_again_makes_it_a_whole_transfer()
    {
        var (app, cash, other, lone) = await LoneLegAsync("cash");
        using var _ = app;

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{lone}", new { transferAccountId = other }));

        var row = Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), lone);
        Assert.False(row.GetProperty("loneLeg").GetBoolean());
        Assert.False(row.GetProperty("needsCategory").GetBoolean());
        Assert.Equal(1, await RowsOn(app, other));
        Assert.Equal(0, (await app.Month("2026-12")).Cents("uncategorisedCents"));
    }

    [Fact]
    public async Task A_leg_sharing_its_pair_id_with_one_that_does_not_mirror_it_is_lone_and_its_answer_leaves_the_other_alone()
    {
        // Both legs survive, but the far leg's date differs: neither is the other's pair. Each is flagged; answering one never
        // removes or changes the other, and deleting one deletes only it.
        using var app = new FixedDateApp("2026-12-10");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-12-01");
        var savings = await app.Api.CreateAccount("Savings", openingCents: 0, asAt: "2026-12-01");
        var lone = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-05", amountCents = -20_000, transferAccountId = savings })).Id();
        Guid far = default;
        await app.WithDbAsync(async db =>
        {
            var leg = await db.Set<Transaction>().SingleAsync(t => t.AccountId == savings && !t.IsStartingBalance);
            leg.Date = new DateOnly(2026, 12, 6);
            far = leg.Id;
            await db.SaveChangesAsync();
        });
        Assert.True(Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), lone).GetProperty("loneLeg").GetBoolean());
        Assert.True(Row(await app.Api.Get($"/api/accounts/{savings}/transactions"), far).GetProperty("needsCategory").GetBoolean());
        Assert.Equal(0, (await app.Month("2026-12")).Cents("uncategorisedCents")); // -200.00 + 200.00, each uncategorised

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{lone}", new { categoryId = await app.Api.Spending() }));
        var farRow = Row(await app.Api.Get($"/api/accounts/{savings}/transactions"), far);
        Assert.Equal(cash, farRow.GetProperty("transferAccountId").GetGuid());
        Assert.True(farRow.GetProperty("loneLeg").GetBoolean());
        Assert.Equal(JsonValueKind.Null, farRow.GetProperty("categoryId").ValueKind);

        await app.Api.Ok(app.Api.Delete($"/api/transactions/{far}"));
        Assert.Equal(0, await RowsOn(app, savings));
        Assert.Equal(1, await RowsOn(app, cash));
    }

    [Fact]
    public async Task Deleting_a_lone_leg_whose_pair_id_another_row_shares_deletes_only_it()
    {
        using var app = new FixedDateApp("2026-12-10");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-12-01");
        var savings = await app.Api.CreateAccount("Savings", openingCents: 0, asAt: "2026-12-01");
        var lone = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-05", amountCents = -20_000, transferAccountId = savings })).Id();
        await app.WithDbAsync(async db =>
        {
            (await db.Set<Transaction>().SingleAsync(t => t.AccountId == savings && !t.IsStartingBalance)).AmountCents = 15_000;
            await db.SaveChangesAsync();
        });

        await app.Api.Ok(app.Api.Delete($"/api/transactions/{lone}"));
        Assert.Equal(1, await RowsOn(app, savings));
    }

    [Fact]
    public async Task A_reconciled_lone_leg_takes_a_category_and_stays_reconciled()
    {
        // Its category is simply its category, which the lock leaves open; its transfer stays locked.
        var (app, cash, other, lone) = await LoneLegAsync("cash");
        using var _ = app;
        var spending = await app.Api.Spending();
        await app.WithDbAsync(async db =>
        {
            (await db.Set<Transaction>().SingleAsync(t => t.Id == lone)).State = TransactionState.Reconciled;
            await db.SaveChangesAsync();
        });

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{lone}", new { categoryId = spending }));
        var row = Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), lone);
        Assert.Equal(spending, row.GetProperty("categoryId").GetGuid());
        Assert.Equal("reconciled", row.Str("state"));
        Assert.Equal(other, row.GetProperty("transferAccountId").GetGuid());

        var refusal = await TestApi.Problem(await app.Api.Patch($"/api/transactions/{lone}", new { transferAccountId = (Guid?)null }), HttpStatusCode.Conflict);
        Assert.Contains(ReconciledLock.Refusal, refusal);
    }

    [Fact]
    public async Task A_cleared_lone_leg_with_no_category_stops_a_reconcile()
    {
        var (app, cash, _, lone) = await LoneLegAsync("cash");
        using var _ = app;
        await app.WithDbAsync(async db =>
        {
            (await db.Set<Transaction>().SingleAsync(t => t.Id == lone)).State = TransactionState.Cleared;
            await db.SaveChangesAsync();
        });

        var response = await app.Api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = 80_000, addBalancingTransaction = false });
        Assert.Contains("1 cleared transaction needs a category.", await TestApi.Problem(response, HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task A_lone_loan_leg_asks_for_nothing_and_a_lone_cash_leg_to_a_loan_keeps_its_category()
    {
        // A plain row on a loan takes no category, so neither does a lone loan leg; a lone cash leg with a category has one.
        var (app, loan, _, lone) = await LoneLegAsync("cash", fromGroup: "loan");
        using var _ = app;
        Assert.False(Row(await app.Api.Get($"/api/accounts/{loan}/transactions"), lone).GetProperty("needsCategory").GetBoolean());
        Assert.Equal(0, (await app.Api.Account(loan)).GetProperty("attentionCount").GetInt32());

        var (app2, cash, _, lone2) = await LoneLegAsync("loan");
        using var __ = app2;
        var row = Row(await app2.Api.Get($"/api/accounts/{cash}/transactions"), lone2);
        Assert.True(row.GetProperty("loneLeg").GetBoolean());
        Assert.False(row.GetProperty("needsCategory").GetBoolean());
        Assert.Equal(-20_000, (await app2.Month("2026-12")).Figures(row.GetProperty("categoryId").GetGuid()).Cents("activityCents"));
    }

    [Fact]
    public async Task Bulk_clear_judges_a_lone_leg_as_the_plain_row_it_is()
    {
        // A lone cash leg to cash with no category, and a lone cash leg to a loan with none: neither may be cleared, and the tick
        // gives the second no loan payment category (it is no loan payment: no money reached the loan).
        var (app, cash, _, lone) = await LoneLegAsync("cash");
        using var _ = app;
        var (app2, cash2, _, loneToLoan) = await LoneLegAsync("loan");
        using var __ = app2;
        await app2.WithDbAsync(async db =>
        {
            (await db.Set<Transaction>().SingleAsync(t => t.Id == loneToLoan)).CategoryId = null;
            await db.SaveChangesAsync();
        });

        var result = await app.Api.Ok(app.Api.Post("/api/transactions/bulk", new { ids = new[] { lone }, action = "clear" }));
        Assert.Equal(1, result.GetProperty("skippedNoCategory").GetInt32());
        Assert.Equal("uncleared", Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), lone).Str("state"));

        result = await app2.Api.Ok(app2.Api.Post("/api/transactions/bulk", new { ids = new[] { loneToLoan }, action = "clear" }));
        Assert.Equal(1, result.GetProperty("skippedNoCategory").GetInt32());
        var row = Row(await app2.Api.Get($"/api/accounts/{cash2}/transactions"), loneToLoan);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("categoryId").ValueKind);
        Assert.True(row.GetProperty("needsCategory").GetBoolean());
    }

    [Fact]
    public async Task A_lone_leg_made_a_whole_transfer_again_takes_a_pair_id_of_its_own()
    {
        // The far leg survives on another day, so both are lone. Naming the account again gives the row a new other leg; the
        // surviving far leg must not share the new pair's id, or all three would be lone.
        using var app = new FixedDateApp("2026-12-10");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-12-01");
        var savings = await app.Api.CreateAccount("Savings", openingCents: 0, asAt: "2026-12-01");
        var lone = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-05", amountCents = -20_000, transferAccountId = savings })).Id();
        await app.WithDbAsync(async db =>
        {
            (await db.Set<Transaction>().SingleAsync(t => t.AccountId == savings && !t.IsStartingBalance)).Date = new DateOnly(2026, 12, 6);
            await db.SaveChangesAsync();
        });

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{lone}", new { transferAccountId = savings }));
        Assert.False(Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), lone).GetProperty("loneLeg").GetBoolean());
        var savingsRows = (await app.Api.Get($"/api/accounts/{savings}/transactions")).GetProperty("transactions").EnumerateArray()
            .Where(t => !t.GetProperty("isStartingBalance").GetBoolean()).ToList();
        Assert.Equal(2, savingsRows.Count);
        Assert.Single(savingsRows, t => t.GetProperty("loneLeg").GetBoolean());
    }

    [Fact]
    public async Task A_lone_leg_kept_lone_takes_no_payee_and_cannot_move_account()
    {
        var (app, cash, _, lone) = await LoneLegAsync("cash");
        using var _ = app;
        var elsewhere = await app.Api.CreateAccount("Elsewhere", openingCents: 0, asAt: "2026-12-01");

        // As on any transfer, Payee text alone is ignored: the leg keeps no payee and stays lone.
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{lone}", new { payeeName = "Lone Payee Words" }));
        var row = Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), lone);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("payeeId").ValueKind);
        Assert.True(row.GetProperty("loneLeg").GetBoolean());

        var refusal = await TestApi.Problem(await app.Api.Patch($"/api/transactions/{lone}", new { accountId = elsewhere }), HttpStatusCode.Conflict);
        Assert.Contains(TransactionWriter.LoneLegMoveRefusal, refusal);
    }

    [Fact]
    public async Task All_accounts_totals_count_a_lone_leg_by_its_own_amount()
    {
        // A lone loan leg holding a category (hand-made data): in a category's totals it adds its own 200.00 in, as the plain row
        // it is, never its missing cash leg's 200.00 out.
        var (app, loan, _, lone) = await LoneLegAsync("cash", fromGroup: "loan");
        using var _ = app;
        var category = await app.Api.NewCategory("Lone total category");
        await app.WithDbAsync(async db =>
        {
            var row = await db.Set<Transaction>().SingleAsync(t => t.Id == lone);
            row.CategoryId = category;
            row.AmountCents = 20_000;
            await db.SaveChangesAsync();
        });

        var all = await app.Api.Get($"/api/transactions?category={category}");
        Assert.Equal(20_000, all.Cents("inCents"));
        Assert.Equal(0, all.Cents("outCents"));
    }

    [Fact]
    public async Task A_category_merge_moves_a_lone_leg_as_the_plain_row_it_is()
    {
        // A lone cash leg to a loan with an ordinary category (as stored before 4 December 2026): judged as a loan payment it
        // could take only the loan's payment category, so the merge was refused; as the plain row it is, it moves.
        var (app, cash, _, lone) = await LoneLegAsync("loan");
        using var _ = app;
        var source = await app.Api.NewCategory("Lone merge source");
        var target = await app.Api.NewCategory("Lone merge target");
        await app.WithDbAsync(async db =>
        {
            (await db.Set<Transaction>().SingleAsync(t => t.Id == lone)).CategoryId = source;
            await db.SaveChangesAsync();
        });

        await app.Api.Ok(app.Api.Post($"/api/categories/{source}/merge", new { intoId = target }));
        Assert.Equal(target, Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), lone).GetProperty("categoryId").GetGuid());
    }

    [Fact]
    public async Task Undoing_the_answer_puts_the_lone_leg_back_and_redo_answers_it_again()
    {
        using var app = new UndoApp();
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-11-01");
        var savings = await app.Api.CreateAccount("Savings", openingCents: 0, asAt: "2026-11-01");
        var lone = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = -20_000, transferAccountId = savings })).Id();
        await app.WithDbAsync(async db =>
        {
            db.Remove(await db.Set<Transaction>().SingleAsync(t => t.AccountId == savings && !t.IsStartingBalance));
            await db.SaveChangesAsync();
        });
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{lone}", new { categoryId = await app.Api.Spending() })));

        await app.Undo(step);
        var row = Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), lone);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("categoryId").ValueKind);
        Assert.True(row.GetProperty("needsCategory").GetBoolean());

        await app.Redo(step);
        row = Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), lone);
        Assert.Equal(savings, row.GetProperty("transferAccountId").GetGuid());
        Assert.False(row.GetProperty("needsCategory").GetBoolean());
    }

    /// <summary>A cleared lone loan leg (a plain loan row in the budget, so it needs no category) in an <see cref="UndoApp"/>.</summary>
    private static async Task<(UndoApp App, Guid Loan, Guid Lone)> ClearedLoneLoanLegAsync()
    {
        var app = new UndoApp();
        var loan = await app.Api.CreateAccount("Lone loan", group: "loan", openingCents: -500_000, asAt: "2026-11-01", loan: Loan);
        var cash = await app.Api.CreateAccount("Lone cash", openingCents: 100_000, asAt: "2026-11-01");
        var lone = (await app.Api.CreateTransaction(new { accountId = loan, date = "2026-11-05", amountCents = 20_000, transferAccountId = cash })).Id();
        await app.WithDbAsync(async db =>
        {
            db.Remove(await db.Set<Transaction>().SingleAsync(t => t.AccountId == cash && !t.IsStartingBalance));
            var row = await db.Set<Transaction>().SingleAsync(t => t.Id == lone);
            row.State = TransactionState.Cleared;
            row.CategoryId = null;
            await db.SaveChangesAsync();
        });
        return (app, loan, lone);
    }

    [Fact]
    public async Task Undo_judges_a_lone_leg_as_the_plain_row_it_is_after_an_edit()
    {
        // As a transfer between a loan and cash it would need a category to stay cleared, so undo was refused; as the plain loan
        // row it is in the budget, it needs none.
        var (app, loan, lone) = await ClearedLoneLoanLegAsync();
        using var _ = app;
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{lone}", new { memo = "Lone memo" })));

        await app.Undo(step);
        Assert.Equal("", Row(await app.Api.Get($"/api/accounts/{loan}/transactions"), lone).Str("memo"));
    }

    [Fact]
    public async Task Undo_judges_a_lone_leg_as_the_plain_row_it_is_after_a_delete()
    {
        var (app, loan, lone) = await ClearedLoneLoanLegAsync();
        using var _ = app;
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Delete($"/api/transactions/{lone}")));

        await app.Undo(step);
        Assert.True(Row(await app.Api.Get($"/api/accounts/{loan}/transactions"), lone).GetProperty("loneLeg").GetBoolean());
    }

    [Fact]
    public async Task Bulk_setCategory_reaches_a_lone_leg_as_the_plain_row_it_is()
    {
        var (app, cash, other, lone) = await LoneLegAsync("cash");
        using var _ = app;
        var spending = await app.Api.Spending();

        var result = await app.Api.Ok(app.Api.Post("/api/transactions/bulk", new { ids = new[] { lone }, action = "setCategory", categoryId = spending }));
        Assert.Equal(1, result.GetProperty("changed").GetInt32());
        Assert.Equal(0, result.GetProperty("skippedTransfers").GetInt32());
        var row = Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), lone);
        Assert.Equal(spending, row.GetProperty("categoryId").GetGuid());
        Assert.Equal(other, row.GetProperty("transferAccountId").GetGuid());
    }

    [Fact]
    public async Task Everything_matching_no_category_reaches_lone_legs_and_counts_a_reconciled_one()
    {
        // All accounts' category=none, everything matching: a reconciled lone leg is counted in reconciledCount (and in
        // reconciledIncomeCount, on a cash account), and the filter-form write gives both lone legs the category.
        var (app, cash, _, lone) = await LoneLegAsync("cash");
        using var _ = app;
        var far = await app.Api.CreateAccount("Far side", openingCents: 0, asAt: "2026-12-01");
        var second = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-06", amountCents = -5_000, transferAccountId = far })).Id();
        await app.WithDbAsync(async db =>
        {
            db.Remove(await db.Set<Transaction>().SingleAsync(t => t.AccountId == far && !t.IsStartingBalance));
            (await db.Set<Transaction>().SingleAsync(t => t.Id == second)).State = TransactionState.Reconciled;
            await db.SaveChangesAsync();
        });
        var spending = await app.Api.Spending();

        var list = await app.Api.Get("/api/transactions?category=none");
        Assert.Equal(2, list.GetProperty("totalCount").GetInt32());
        Assert.Equal(1, list.GetProperty("reconciledCount").GetInt32());
        Assert.Equal(1, list.GetProperty("reconciledIncomeCount").GetInt32());

        var result = await app.Api.Ok(app.Api.Post("/api/transactions/bulk", new { filter = new { category = "none" }, expectedCount = 2, fingerprint = list.GetProperty("fingerprint").GetString(), action = "setCategory", categoryId = spending }));
        Assert.Equal(2, result.GetProperty("changed").GetInt32());
        var rows = (await app.Api.Get($"/api/accounts/{cash}/transactions")).GetProperty("transactions").EnumerateArray().ToList();
        Assert.Equal(spending, rows.Single(t => t.Id() == lone).GetProperty("categoryId").GetGuid());
        Assert.Equal(spending, rows.Single(t => t.Id() == second).GetProperty("categoryId").GetGuid());
        Assert.Equal("reconciled", rows.Single(t => t.Id() == second).Str("state"));
    }

    [Fact]
    public async Task Bulk_refuses_a_payment_category_on_a_lone_card_leg_and_skips_it_for_income()
    {
        var (app, card, _, lone) = await LoneLegAsync("cash", fromGroup: "credit");
        using var _ = app;
        var payment = (await app.Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();

        await TestApi.Problem(await app.Api.Post("/api/transactions/bulk", new { ids = new[] { lone }, action = "setCategory", categoryId = payment }), HttpStatusCode.BadRequest);
        var income = await app.Api.Ok(app.Api.Post("/api/transactions/bulk", new { ids = new[] { lone }, action = "setCategory", isIncome = true }));
        Assert.Equal(1, income.GetProperty("skippedNoIncome").GetInt32());
    }

    [Fact]
    public async Task Making_a_lone_leg_whole_refuses_a_closed_account()
    {
        // The made-whole transfer is a new one: a closed account takes no new leg, though the lone leg already names it.
        var (app, _, other, lone) = await LoneLegAsync("cash");
        using var _ = app;
        await app.Api.Ok(app.Api.Post($"/api/accounts/{other}/close", null));

        var refusal = await TestApi.Problem(await app.Api.Patch($"/api/transactions/{lone}", new { transferAccountId = other }), HttpStatusCode.Conflict);
        Assert.Contains("is closed. Reopen it to transfer to it.", refusal);
        Assert.Equal(0, await RowsOn(app, other));
    }

    [Fact]
    public async Task The_importer_never_deletes_or_repoints_a_row_sharing_a_lone_legs_pair_id()
    {
        // An imported transfer whose far leg moved a day here: both legs are lone. Rewriting the near leg as the same transfer is
        // refused rather than mirroring the far leg back, and removing the near leg removes it alone.
        var (app, cash, other, _) = await LoneLegAsync("cash");
        using var _ = app;
        await ImportKit.AddAsync(app.Services, ImportKit.Transfer(cash, "src:lone-near", other, "src:lone-far", -3000, date: "2026-12-07"));
        await app.WithDbAsync(async db =>
        {
            (await db.Set<Transaction>().SingleAsync(t => t.ImportId == "src:lone-far")).Date = new DateOnly(2026, 12, 8);
            await db.SaveChangesAsync();
        });

        await ImportKit.InScopeAsync(app.Services, async (sp, db) =>
        {
            var row = await db.Set<Transaction>().SingleAsync(t => t.ImportId == "src:lone-near");
            await Assert.ThrowsAsync<ApiProblem>(() =>
                sp.GetRequiredService<TransactionWriter>().ApplyImportedAsync(row, ImportKit.Transfer(cash, "src:lone-near", other, "src:lone-far", -3000, date: "2026-12-07")));
        });
        await ImportKit.InScopeAsync(app.Services, async (sp, db) =>
        {
            await sp.GetRequiredService<TransactionWriter>().RemoveImportedAsync(await db.Set<Transaction>().SingleAsync(t => t.ImportId == "src:lone-near"));
            await db.SaveChangesAsync();
        });
        await app.WithDbAsync(async db =>
        {
            Assert.False(await db.Set<Transaction>().AnyAsync(t => t.ImportId == "src:lone-near"));
            Assert.Equal(new DateOnly(2026, 12, 8), (await db.Set<Transaction>().SingleAsync(t => t.ImportId == "src:lone-far")).Date);
        });
    }
}
