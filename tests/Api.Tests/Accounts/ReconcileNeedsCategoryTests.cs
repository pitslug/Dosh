using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Accounts;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Accounts;

/// <summary>
/// A reconcile never locks a cleared row that still needs a category (<see cref="TransactionRules.NeedsCategory"/>): such a
/// row can only be one stored before the category rule, and once reconciled it could not be given one without asking. The
/// reconcile is refused, naming how many, and nothing changes. All names and figures are invented.
/// </summary>
public class ReconcileNeedsCategoryTests(TestHost host) : IClassFixture<TestHost>
{
    private static readonly object Loan = new { rateBasisPoints = 600, repaymentCents = 150000, frequency = "monthly", nextDue = "2026-12-01" };

    private readonly TestApi _api = new(host.CreateClient());

    /// <summary>An uncategorised row cleared as rows were before the category rule: through ingest, then cleared in the database.</summary>
    private async Task<Guid> OldClearedUncategorised(Guid account, string importId, long cents = -2500)
    {
        var id = (await _api.Ingest(account, new { importId, date = "2026-11-05", amountCents = cents, payeeName = "Rn Old Shop" }))
            .GetProperty("results")[0].GetProperty("transactionId").GetGuid();
        await host.WithDbAsync(async db =>
        {
            var row = await db.Set<Transaction>().SingleAsync(t => t.Id == id);
            row.State = TransactionState.Cleared;
            row.NeedsApproval = false;
            await db.SaveChangesAsync();
        });
        return id;
    }

    private async Task<(int Rows, int Reconciled, int Records)> Counts(Guid account)
    {
        (int, int, int) counts = default;
        await host.WithDbAsync(async db =>
        {
            var rows = await db.Set<Transaction>().AsNoTracking().Where(t => t.AccountId == account).ToListAsync();
            counts = (rows.Count, rows.Count(t => t.State == TransactionState.Reconciled), await db.Set<Reconciliation>().CountAsync(r => r.AccountId == account));
        });
        return counts;
    }

    private Task<HttpResponseMessage> Reconcile(Guid account, long bankBalanceCents, bool balancing = false) =>
        _api.Post($"/api/accounts/{account}/reconcile", new { bankBalanceCents, addBalancingTransaction = balancing });

    [Fact]
    public async Task A_cleared_row_that_needs_a_category_refuses_the_reconcile_and_changes_nothing()
    {
        var card = await _api.CreateAccount("Rn Card", group: "credit");
        await OldClearedUncategorised(card, "rn-card-1");
        await OldClearedUncategorised(card, "rn-card-2");
        var cleared = (await _api.Account(card)).Cents("clearedBalanceCents");
        var before = await Counts(card);

        var response = await Reconcile(card, cleared);

        var detail = await TestApi.Problem(response, HttpStatusCode.Conflict);
        Assert.Equal("2 cleared transactions need a category. Give them one, or mark them not cleared, before reconciling.", detail);
        Assert.Equal("reconcile_needs_category", JsonNode.Parse(await response.Content.ReadAsStringAsync())!["code"]!.GetValue<string>());
        Assert.Equal(before, await Counts(card));
    }

    [Fact]
    public async Task A_balancing_row_is_not_added_when_the_reconcile_is_refused()
    {
        var card = await _api.CreateAccount("Rn Balancing Card", group: "credit");
        await OldClearedUncategorised(card, "rn-bal-1");
        var cleared = (await _api.Account(card)).Cents("clearedBalanceCents");
        var before = await Counts(card);

        var detail = await TestApi.Problem(await Reconcile(card, cleared - 700, balancing: true), HttpStatusCode.Conflict);

        Assert.Equal("1 cleared transaction needs a category. Give it one, or mark it not cleared, before reconciling.", detail);
        Assert.Equal(before, await Counts(card));
    }

    [Fact]
    public async Task Once_the_row_has_a_category_the_reconcile_locks_it()
    {
        var food = await _api.NewCategory("Rn Food");
        var card = await _api.CreateAccount("Rn Fixed Card", group: "credit");
        var row = await OldClearedUncategorised(card, "rn-fixed-1");
        await _api.Ok(_api.Patch($"/api/transactions/{row}", new { categoryId = food }));
        var cleared = (await _api.Account(card)).Cents("clearedBalanceCents");

        var result = await _api.Ok(Reconcile(card, cleared));

        Assert.True(result.GetProperty("reconciled").GetBoolean());
        Assert.Equal(TransactionState.Reconciled, await StateOf(row));
    }

    [Fact]
    public async Task A_plain_row_on_a_loan_takes_no_category_so_it_is_locked()
    {
        var loan = await _api.CreateAccount("Rn Loan", group: "loan", openingCents: -500000, loan: Loan);
        var row = await OldClearedUncategorised(loan, "rn-loan-1", 2500);
        var cleared = (await _api.Account(loan)).Cents("clearedBalanceCents");

        var result = await _api.Ok(Reconcile(loan, cleared));

        Assert.True(result.GetProperty("reconciled").GetBoolean());
        Assert.Equal(TransactionState.Reconciled, await StateOf(row));
    }

    [Fact]
    public async Task A_bank_balance_that_does_not_match_still_answers_with_the_difference_first()
    {
        var card = await _api.CreateAccount("Rn Differ Card", group: "credit");
        await OldClearedUncategorised(card, "rn-differ-1");
        var cleared = (await _api.Account(card)).Cents("clearedBalanceCents");

        var result = await _api.Ok(Reconcile(card, cleared - 700));

        Assert.False(result.GetProperty("reconciled").GetBoolean());
        Assert.Equal(-700, result.GetProperty("differenceCents").GetInt64());
    }

    private async Task<JsonElement> Reconciled(Guid account)
    {
        var result = await _api.Ok(Reconcile(account, (await _api.Account(account)).Cents("clearedBalanceCents")));
        Assert.True(result.GetProperty("reconciled").GetBoolean());
        return result;
    }

    [Fact]
    public async Task A_cleared_transfer_between_cash_and_a_card_takes_no_category_so_it_is_locked()
    {
        var cash = await _api.CreateAccount("Rn Pay Cash", openingCents: 100000);
        var card = await _api.CreateAccount("Rn Pay Card", group: "credit");
        var leg = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-06", amountCents = -3000, transferAccountId = card, cleared = true })).Id();

        await Reconciled(cash);

        Assert.Equal(TransactionState.Reconciled, await StateOf(leg));
    }

    [Fact]
    public async Task A_cleared_loan_payment_with_no_category_refuses_from_either_side_until_its_cash_leg_has_one()
    {
        var cash = await _api.CreateAccount("Rn Loan Pay Cash", openingCents: 100000);
        var loan = await _api.CreateAccount("Rn Loan Pay Loan", group: "loan", openingCents: -500000, loan: Loan);
        var payment = (await _api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();
        var cashLeg = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-06", amountCents = -30000, transferAccountId = loan, cleared = true })).Id();
        // As a payment stored before the category rule: no category on either leg, both cleared.
        await host.WithDbAsync(async db =>
        {
            var pair = (await db.Set<Transaction>().SingleAsync(t => t.Id == cashLeg)).TransferPairId;
            var legs = await db.Set<Transaction>().Where(t => t.TransferPairId == pair).ToListAsync();
            foreach (var leg in legs) { leg.CategoryId = null; leg.IsIncome = false; leg.State = TransactionState.Cleared; }
            await db.SaveChangesAsync();
        });
        const string one = "1 cleared transaction needs a category. Give it one, or mark it not cleared, before reconciling.";

        Assert.Equal(one, await TestApi.Problem(await Reconcile(cash, (await _api.Account(cash)).Cents("clearedBalanceCents")), HttpStatusCode.Conflict));
        Assert.Equal(one, await TestApi.Problem(await Reconcile(loan, (await _api.Account(loan)).Cents("clearedBalanceCents")), HttpStatusCode.Conflict));

        await host.WithDbAsync(async db =>
        {
            (await db.Set<Transaction>().SingleAsync(t => t.Id == cashLeg)).CategoryId = payment;
            await db.SaveChangesAsync();
        });
        await Reconciled(loan);
        await Reconciled(cash);
        Assert.Equal(TransactionState.Reconciled, await StateOf(cashLeg));
    }

    [Fact]
    public async Task A_cleared_split_whose_lines_carry_categories_is_locked()
    {
        var food = await _api.NewCategory("Rn Split Food");
        var fuel = await _api.NewCategory("Rn Split Fuel");
        var card = await _api.CreateAccount("Rn Split Card", group: "credit");
        var split = (await _api.CreateTransaction(new
        {
            accountId = card, date = "2026-11-06", amountCents = -5000, payeeName = "Rn Split Shop", cleared = true,
            splits = new[] { new { categoryId = food, amountCents = -3000 }, new { categoryId = fuel, amountCents = -2000 } },
        })).Id();

        await Reconciled(card);

        Assert.Equal(TransactionState.Reconciled, await StateOf(split));
    }

    private async Task<TransactionState> StateOf(Guid id)
    {
        var state = TransactionState.Uncleared;
        await host.WithDbAsync(async db => state = (await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == id)).State);
        return state;
    }
}
