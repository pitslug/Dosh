using System.Net;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Undo;

/// <summary>
/// Undo holds every row it relied on at the revision read (docs/SPEC.md 4.14), the rows it left alone included: a transfer's
/// other leg that the step only carries to show the transfer is still the same transfer (security review of 21 December 2026).
/// </summary>
public class UndoHoldsContextTests
{
    private static bool UndoSaving(DbContext db) =>
        db.ChangeTracker.Entries<Budgeting.Api.Undo.UndoStep>().Any(e => e.State == EntityState.Modified);

    [Fact]
    public async Task A_change_to_the_other_leg_interleaved_before_the_undos_save_fails_the_undo_and_is_kept()
    {
        using var app = new UndoApp();
        var (cash, _) = await app.HouseholdAsync();
        var savings = await app.Api.CreateAccount("Savings", openingCents: 0);
        var leg = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -2_000, transferAccountId = savings })).Id();
        var other = (await app.RowAsync(leg))!.TransferPairId!.Value;
        Guid otherLeg = default;
        await app.WithDbAsync(async db => otherLeg = (await db.Set<Transaction>().SingleAsync(t => t.TransferPairId == other && t.Id != leg)).Id);
        // The step changes this leg only; the other leg is in it as context.
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{leg}", new { memo = "rent share" })));

        // After the undo has read and judged both legs, the other leg's date moves (a tie the step relied on).
        app.Race.When = UndoSaving;
        app.Race.Race = () => app.WithDbAsync(async db =>
        {
            var row = await db.Set<Transaction>().SingleAsync(t => t.Id == otherLeg);
            row.Date = new DateOnly(2026, 11, 13);
            await db.SaveChangesAsync();
        });

        var response = await app.UndoResponse(step);

        Assert.True(app.Race.Ran);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("rent share", (await app.RowAsync(leg))!.Memo);
        Assert.Equal(new DateOnly(2026, 11, 13), (await app.RowAsync(otherLeg))!.Date);
    }
}
