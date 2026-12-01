using System.Net;
using System.Text.Json;
using Budgeting.Api.Tests.Undo;
using Budgeting.Api.Transactions;
using static Budgeting.Api.Tests.Ingest.ImportKit;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// Save in the register's edit row on a row waiting for approval sends <c>approveIfReady: true</c> (owner, 1 December 2026:
/// "If I edit an import row then click save, it should clear"). The server approves and clears the row in the same write
/// when the row then may be cleared (as the tick would), and otherwise saves it as an ordinary edit that stays waiting.
/// Each test has its own database (<see cref="UndoApp"/>). All names and figures are invented.
/// </summary>
public sealed class SaveApprovesTests : IDisposable
{
    private readonly UndoApp _app = new();
    private TestApi Api => _app.Api;

    public void Dispose() => _app.Dispose();

    private async Task<Guid> Waiting(Guid account, string importId, long amountCents = -4200, string payeeName = "Corner Grocer")
    {
        var result = await Api.Ingest(account, new { importId, date = "2026-11-12", amountCents, payeeName });
        return result.GetProperty("results")[0].GetProperty("transactionId").GetGuid();
    }

    private Task<JsonElement> Save(Guid id, object body) => Api.Ok(Api.Patch($"/api/transactions/{id}", body));

    private async Task<int> AttentionCount(Guid account) => (await Api.Account(account)).GetProperty("attentionCount").GetInt32();

    private static void AssertApproved(JsonElement t)
    {
        Assert.Equal("cleared", t.Str("state"));
        Assert.False(t.GetProperty("needsApproval").GetBoolean());
        Assert.False(t.GetProperty("needsAttention").GetBoolean());
    }

    private static void AssertWaiting(JsonElement t)
    {
        Assert.Equal("uncleared", t.Str("state"));
        Assert.True(t.GetProperty("needsApproval").GetBoolean());
    }

    [Fact]
    public async Task Saving_a_waiting_row_with_a_category_approves_and_clears_it_in_one_undo_step()
    {
        var (cash, food) = await _app.HouseholdAsync();
        var row = await Waiting(cash, "bank:save-1");
        Assert.Equal(1, await AttentionCount(cash));
        var steps = await _app.StepCountAsync();

        var saved = await Save(row, new { categoryId = food, memo = "weekly shop", approveIfReady = true });

        AssertApproved(saved);
        Assert.Equal(food, saved.GetProperty("categoryId").GetGuid());
        Assert.Equal(0, await AttentionCount(cash));
        Assert.Equal(steps + 1, await _app.StepCountAsync());
    }

    [Fact]
    public async Task Undoing_the_save_puts_the_row_back_uncleared_and_waiting_with_its_old_fields_and_redo_approves_it_again()
    {
        var (cash, food) = await _app.HouseholdAsync();
        var row = await Waiting(cash, "bank:save-undo");

        await _app.RoundTripAsync(() => Save(row, new { categoryId = food, memo = "weekly shop", approveIfReady = true }));

        var stored = await _app.RowAsync(row);
        Assert.Equal((TransactionState.Uncleared, true, (Guid?)null, ""), (stored!.State, stored.NeedsApproval, stored.CategoryId, stored.Memo));
        Assert.Equal(1, await AttentionCount(cash));
    }

    [Fact]
    public async Task A_waiting_row_saved_still_without_a_category_is_saved_and_stays_waiting()
    {
        var (cash, _) = await _app.HouseholdAsync();
        var row = await Waiting(cash, "bank:save-nocat");

        var saved = await Save(row, new { memo = "ask about this", approveIfReady = true });

        AssertWaiting(saved);
        Assert.Equal("ask about this", saved.Str("memo"));
        Assert.True(saved.GetProperty("needsCategory").GetBoolean());
        Assert.Equal(1, await AttentionCount(cash));
    }

    [Fact]
    public async Task The_flag_on_a_hand_entered_uncleared_row_is_ignored()
    {
        var (cash, food) = await _app.HouseholdAsync();
        var row = (await Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -900, payeeName = "Bakery", categoryId = food })).Id();

        var saved = await Save(row, new { memo = "rolls", approveIfReady = true });

        Assert.Equal("uncleared", saved.Str("state"));
        Assert.False(saved.GetProperty("needsApproval").GetBoolean());
    }

    [Fact]
    public async Task The_flag_alone_approves_a_waiting_row_that_already_has_a_category()
    {
        var (cash, food) = await _app.HouseholdAsync();
        var row = await Waiting(cash, "bank:save-flag-only");
        AssertWaiting(await Save(row, new { categoryId = food }));

        AssertApproved(await Save(row, new { approveIfReady = true }));
        Assert.Equal(0, await AttentionCount(cash));
    }

    [Fact]
    public async Task The_flag_set_to_false_approves_nothing()
    {
        var (cash, food) = await _app.HouseholdAsync();
        var row = await Waiting(cash, "bank:save-false");

        AssertWaiting(await Save(row, new { categoryId = food, approveIfReady = false }));
    }

    [Fact]
    public async Task The_flag_with_cleared_or_state_is_refused()
    {
        var (cash, food) = await _app.HouseholdAsync();
        var row = await Waiting(cash, "bank:save-both");

        await TestApi.Problem(await Api.Patch($"/api/transactions/{row}", new { categoryId = food, cleared = false, approveIfReady = true }), HttpStatusCode.BadRequest);
        await TestApi.Problem(await Api.Patch($"/api/transactions/{row}", new { state = "uncleared", approveIfReady = true }), HttpStatusCode.BadRequest);
        AssertWaiting(await Api.Transaction(cash, row));
    }

    [Fact]
    public async Task A_waiting_plain_row_on_a_loan_with_no_category_is_approved()
    {
        var loan = await Api.CreateAccount("Home loan", group: "loan", openingCents: -40000000,
            loan: new { rateBasisPoints = 600, repaymentCents = 150000, frequency = "monthly", nextDue = "2026-12-01" });
        var row = await Waiting(loan, "bank:loan-interest", -175000, "Interest");

        var saved = await Save(row, new { approveIfReady = true });

        Assert.Equal("cleared", saved.Str("state"));
        Assert.False(saved.GetProperty("needsApproval").GetBoolean());
        Assert.Equal(0, await AttentionCount(loan));
    }

    [Fact]
    public async Task A_waiting_row_saved_as_a_split_with_every_line_categorised_is_approved()
    {
        var (cash, food) = await _app.HouseholdAsync();
        var fuel = await Api.NewCategory("Fuel");
        var row = await Waiting(cash, "bank:save-split", -6000, "Service station");

        var saved = await Save(row, new
        {
            splits = new[] { new { categoryId = food, amountCents = -1500L }, new { categoryId = fuel, amountCents = -4500L } },
            approveIfReady = true,
        });

        AssertApproved(saved);
        Assert.Equal(2, saved.GetProperty("splits").GetArrayLength());
        var stored = await _app.RowAsync(saved.GetProperty("splits")[0].Id());
        Assert.Equal((TransactionState.Cleared, false), (stored!.State, stored.NeedsApproval));
    }

    [Fact]
    public async Task The_ingest_body_cannot_carry_the_flag()
    {
        var (cash, _) = await _app.HouseholdAsync();
        var result = await Api.Ingest(cash, new { importId = "bank:ingest-flag", date = "2026-11-12", amountCents = -1200L, payeeName = "Kiosk", approveIfReady = true });

        var row = result.GetProperty("results")[0].GetProperty("transactionId").GetGuid();
        AssertWaiting(await Api.Transaction(cash, row));
    }

    [Fact]
    public async Task On_an_imported_transfer_between_cash_accounts_only_the_saved_leg_is_approved_as_the_tick_would()
    {
        var (cash, _) = await _app.HouseholdAsync();
        var savings = await Api.CreateAccount("Savings");
        var added = await AddAsync(_app.Services,
            Transfer(cash, "bank:tr-out", savings, "bank:tr-in", -20000, state: TransactionState.Uncleared) with { NeedsApproval = true });

        var saved = await Save(added.TransactionId!.Value, new { memo = "to savings", approveIfReady = true });

        AssertApproved(saved);
        var other = await _app.RowAsync(added.OtherTransactionId!.Value);
        Assert.Equal((TransactionState.Uncleared, true), (other!.State, other.NeedsApproval));
    }

    [Fact]
    public async Task An_imported_transfer_between_cash_and_a_loan_with_no_category_stays_waiting_until_it_has_one()
    {
        var (cash, food) = await _app.HouseholdAsync();
        var loan = await Api.CreateAccount("Car loan", group: "loan", openingCents: -1500000,
            loan: new { rateBasisPoints = 700, repaymentCents = 40000, frequency = "monthly", nextDue = "2026-12-01" });
        var added = await AddAsync(_app.Services,
            Transfer(cash, "bank:loan-out", loan, "bank:loan-in", -40000, state: TransactionState.Uncleared) with { NeedsApproval = true });
        var cashLeg = added.TransactionId!.Value;

        AssertWaiting(await Save(cashLeg, new { memo = "repayment", approveIfReady = true }));

        AssertApproved(await Save(cashLeg, new { categoryId = food, approveIfReady = true }));
        var loanLeg = await _app.RowAsync(added.OtherTransactionId!.Value);
        Assert.Equal(TransactionState.Uncleared, loanLeg!.State);
    }

    [Fact]
    public async Task A_waiting_leg_whose_other_leg_is_reconciled_is_approved_and_the_reconciled_leg_is_unchanged()
    {
        var (cash, _) = await _app.HouseholdAsync();
        var savings = await Api.CreateAccount("Rainy day");
        var added = await AddAsync(_app.Services,
            Transfer(cash, "bank:rec-out", savings, "bank:rec-in", -30000, state: TransactionState.Uncleared,
                otherState: TransactionState.Cleared, otherNeedsApproval: false) with { NeedsApproval = true });
        await Api.Ok(Api.Post($"/api/accounts/{savings}/reconcile", new { bankBalanceCents = 30000, addBalancingTransaction = false }));

        AssertApproved(await Save(added.TransactionId!.Value, new { approveIfReady = true }));
        var other = await _app.RowAsync(added.OtherTransactionId!.Value);
        Assert.Equal(TransactionState.Reconciled, other!.State);
    }
}
