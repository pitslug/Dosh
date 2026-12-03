using System.Text.Json;
using Budgeting.Api.Transactions;
using static Budgeting.Api.Tests.Ingest.ImportKit;

namespace Budgeting.Api.Tests.Undo;

/// <summary>
/// Save on a row waiting for approval (<c>approveIfReady: true</c>, docs/SPEC.md 4.8) and the undo journal (4.14): a save
/// that changes nothing records no step, and an approve made on a split or on one leg of a transfer undoes and redoes
/// exactly. Each test has its own database. All names and figures are invented.
/// </summary>
public sealed class UndoApproveIfReadyTests : IDisposable
{
    private readonly UndoApp _app = new();
    private TestApi Api => _app.Api;

    public void Dispose() => _app.Dispose();

    private async Task<Guid> Waiting(Guid account, string importId, long amountCents = -4200, string payeeName = "Corner Grocer") =>
        (await Api.Ingest(account, new { importId, date = "2026-11-12", amountCents, payeeName }))
            .GetProperty("results")[0].GetProperty("transactionId").GetGuid();

    private Task<JsonElement> Save(Guid id, object body) => Api.Ok(Api.Patch($"/api/transactions/{id}", body));

    [Fact]
    public async Task The_flag_alone_on_a_waiting_row_with_no_category_changes_nothing_and_records_no_step()
    {
        var (cash, _) = await _app.HouseholdAsync();
        var row = await Waiting(cash, "bank:flag-nothing");
        var steps = await _app.StepCountAsync();
        var before = await _app.StateAsync();

        var saved = await Save(row, new { approveIfReady = true });

        Assert.Equal(JsonValueKind.Null, saved.GetProperty("undoStepId").ValueKind);
        Assert.Equal(steps, await _app.StepCountAsync());
        Assert.Equal(before, await _app.StateAsync());
    }

    [Fact]
    public async Task Approving_a_waiting_row_by_saving_it_as_a_split_undoes_and_redoes_exactly()
    {
        var (cash, food) = await _app.HouseholdAsync();
        var fuel = await Api.NewCategory("Fuel");
        var row = await Waiting(cash, "bank:approve-split", -6000, "Service station");

        var step = await _app.RoundTripAsync(() => Save(row, new
        {
            splits = new[] { new { categoryId = food, amountCents = -1500L }, new { categoryId = fuel, amountCents = -4500L } },
            approveIfReady = true,
        }));

        var stored = (await _app.RowAsync(row))!;
        Assert.Equal((TransactionState.Uncleared, true), (stored.State, stored.NeedsApproval));
        Assert.Empty((await Api.Transaction(cash, row)).GetProperty("splits").EnumerateArray());

        // The round trip ends undone: what the write itself did is read after redoing it.
        await _app.Redo(step);
        var redone = (await _app.RowAsync(row))!;
        Assert.Equal((TransactionState.Cleared, false), (redone.State, redone.NeedsApproval));
        Assert.Equal(2, (await Api.Transaction(cash, row)).GetProperty("splits").GetArrayLength());
    }

    [Fact]
    public async Task Approving_one_leg_of_an_imported_transfer_undoes_and_redoes_exactly_and_leaves_the_other_leg_waiting()
    {
        var (cash, _) = await _app.HouseholdAsync();
        var savings = await Api.CreateAccount("Savings");
        var added = await AddAsync(_app.Services,
            Transfer(cash, "bank:leg-out", savings, "bank:leg-in", -20000, state: TransactionState.Uncleared) with { NeedsApproval = true });
        var leg = added.TransactionId!.Value;

        var step = await _app.RoundTripAsync(() => Save(leg, new { memo = "to savings", approveIfReady = true }));

        var stored = (await _app.RowAsync(leg))!;
        Assert.Equal((TransactionState.Uncleared, true, ""), (stored.State, stored.NeedsApproval, stored.Memo));

        // The round trip ends undone: the other leg's state is read after redoing the write, when it could have changed.
        await _app.Redo(step);
        var redone = (await _app.RowAsync(leg))!;
        Assert.Equal((TransactionState.Cleared, false, "to savings"), (redone.State, redone.NeedsApproval, redone.Memo));
        var other = (await _app.RowAsync(added.OtherTransactionId!.Value))!;
        Assert.Equal((TransactionState.Uncleared, true), (other.State, other.NeedsApproval));
    }
}
