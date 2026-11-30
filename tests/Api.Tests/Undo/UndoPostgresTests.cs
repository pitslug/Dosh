using System.Net;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Undo;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Undo;

/// <summary>
/// Undo on Postgres, which keeps timestamps to the microsecond (docs/SPEC.md 4.14). The clock reads have sub-microsecond
/// parts, so a timestamp stored without being cut would no longer equal its image and every undo would be stale.
/// Skipped unless TEST_POSTGRES is set (CI).
/// </summary>
public class UndoPostgresTests
{
    [PostgresFact]
    public async Task A_plain_row_added_undone_redone_and_undone_compares_equal_after_each_round_trip()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        await app.RoundTripAsync(() => app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -4520, payeeName = "Corner Grocer", categoryId = food }));
    }

    [PostgresFact]
    public async Task A_reconcile_with_a_balancing_row_undoes_and_redoes_on_postgres()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -4520, categoryId = food, cleared = true });
        var balance = (await app.Api.Account(cash)).Cents("clearedBalanceCents");
        await app.RoundTripAsync(() => app.Api.Ok(app.Api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = balance + 100, addBalancingTransaction = true })));
    }

    [PostgresFact]
    public async Task An_undo_that_raises_one_category_racing_a_put_that_raises_another_cannot_together_take_unallocated_below_zero()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync(openingCents: 0);
        var fun = await app.Api.NewCategory("Fun");
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-02", amountCents = 100_000, isIncome = true, cleared = true });
        await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{food}", new { allocatedCents = 100_000 }));
        var decrease = UndoApp.StepOf(await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{food}", new { allocatedCents = 0 })));
        HttpStatusCode? raced = null;
        app.Race.When = db => db.ChangeTracker.Entries<UndoStep>().Any(e => e.State == EntityState.Modified);
        app.Race.Race = async () => raced = (await app.Api.Put($"/api/budget/2026-11/categories/{fun}", new { allocatedCents = 100_000 })).StatusCode;

        var undo = await app.UndoResponse(decrease);

        Assert.True(app.Race.Ran);
        Assert.Contains(HttpStatusCode.Conflict, new[] { undo.StatusCode, raced!.Value });
        Assert.True((await app.Api.Get("/api/budget/2026-11")).Cents("unallocatedCents") >= 0);
    }
}
