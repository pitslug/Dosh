using Budgeting.Api.Transactions;

namespace Budgeting.Api.Tests.Undo;

/// <summary>
/// docs/SPEC.md 4.14, step 5: an undo is refused when a row it writes is on an account closed since, but the other leg of a
/// transfer that the change left alone is a context row, never written, so its account may be closed. The pair pinned here:
/// a hand tick on a transfer whose other account has closed is allowed, and undoing and redoing that tick are too. All names
/// and figures are invented.
/// </summary>
public class UndoClosedOtherAccountTests
{
    [Fact]
    public async Task A_tick_on_a_transfer_whose_other_account_closed_is_allowed_and_undoing_and_redoing_it_are_too()
    {
        using var app = new UndoApp();
        var (cash, _) = await app.HouseholdAsync();
        var jar = await app.Api.CreateAccount("Holiday Jar", asAt: "2026-11-01");
        var toJar = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = -20_000, transferAccountId = jar })).Id();
        // The money comes back, so the jar is empty and may close.
        await app.Api.CreateTransaction(new { accountId = jar, date = "2026-11-11", amountCents = -20_000, transferAccountId = cash });
        await app.Api.Ok(app.Api.Post($"/api/accounts/{jar}/close", null));

        var tick = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{toJar}", new { cleared = true })));
        Assert.Equal(TransactionState.Cleared, (await app.RowAsync(toJar))!.State);

        await app.Undo(tick);
        Assert.Equal(TransactionState.Uncleared, (await app.RowAsync(toJar))!.State);
        await app.Redo(tick);
        Assert.Equal(TransactionState.Cleared, (await app.RowAsync(toJar))!.State);
    }
}
