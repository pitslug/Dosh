using System.Net;
using System.Text.Json;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Undo;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// A transfer arriving as one leg only (owner, 5 December 2026; SPEC 2.4 and 4.4). A stored leg is lone by the engine's one
/// rule (<c>TransferPairs</c>: no other row sharing its <c>TransferPairId</c> mirrors it), and a lone leg is everywhere the plain
/// row it is in the budget: it is flagged as needing a category, counted, and choosing a category (or Unallocated) turns it into
/// an ordinary row with that category, which the server accepts. The flag's answer is tested end to end. All names and figures
/// are invented.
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
    public async Task Choosing_a_category_on_a_lone_leg_makes_it_an_ordinary_row_with_that_category(string toGroup)
    {
        // The register's answer to the flag: the quick pick and the edit row send the category alone.
        var (app, cash, other, lone) = await LoneLegAsync(toGroup);
        using var _ = app;
        var spending = await app.Api.Spending();

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{lone}", new { categoryId = spending }));

        var row = Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), lone);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("transferAccountId").ValueKind);
        Assert.Equal(spending, row.GetProperty("categoryId").GetGuid());
        Assert.False(row.GetProperty("loneLeg").GetBoolean());
        Assert.False(row.GetProperty("needsCategory").GetBoolean());
        Assert.Equal(0, (await app.Api.Account(cash)).GetProperty("attentionCount").GetInt32());
        Assert.Equal(0, await RowsOn(app, other));
        await app.WithDbAsync(async db => Assert.Null((await db.Set<Transaction>().SingleAsync(t => t.Id == lone)).TransferPairId));
        var month = await app.Month("2026-12");
        Assert.Equal(0, month.Cents("uncategorisedCents"));
        Assert.Equal(-20_000, month.Figures(spending).Cents("activityCents"));
    }

    [Fact]
    public async Task Choosing_Unallocated_on_a_lone_cash_leg_makes_it_income()
    {
        var (app, cash, _, lone) = await LoneLegAsync("cash");
        using var _ = app;

        await app.Api.Ok(app.Api.Patch($"/api/transactions/{lone}", new { isIncome = true }));

        var row = Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), lone);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("transferAccountId").ValueKind);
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
    public async Task A_reconciled_lone_leg_takes_a_category_only_after_an_unlock()
    {
        // Its transfer stays locked (a reconciled row's category may change, its transfer may not), so its answer is Unlock and
        // edit; the register offers no Change category on it.
        var (app, cash, _, lone) = await LoneLegAsync("cash");
        using var _ = app;
        var spending = await app.Api.Spending();
        await app.WithDbAsync(async db =>
        {
            (await db.Set<Transaction>().SingleAsync(t => t.Id == lone)).State = TransactionState.Reconciled;
            await db.SaveChangesAsync();
        });

        await TestApi.Problem(await app.Api.Patch($"/api/transactions/{lone}", new { categoryId = spending }), HttpStatusCode.Conflict);
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{lone}", new { unlock = true }));
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{lone}", new { categoryId = spending }));
        var row = Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), lone);
        Assert.Equal(spending, row.GetProperty("categoryId").GetGuid());
        Assert.Equal("cleared", row.Str("state"));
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
        Assert.Equal(savings, row.GetProperty("transferAccountId").GetGuid());
        Assert.True(row.GetProperty("loneLeg").GetBoolean());

        await app.Redo(step);
        row = Row(await app.Api.Get($"/api/accounts/{cash}/transactions"), lone);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("transferAccountId").ValueKind);
        Assert.False(row.GetProperty("needsCategory").GetBoolean());
    }
}
