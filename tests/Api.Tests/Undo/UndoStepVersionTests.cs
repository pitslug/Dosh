using System.Net;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Undo;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Undo;

/// <summary>
/// A step's state is checked with a version that rises on every undo and redo (docs/SPEC.md 4.14), so an undo that read the
/// step before another undo and redo of it both finished cannot land on what it read: a flag that flipped twice reads as
/// unchanged, a version does not. Interleaved by hand before the allocation undo's transaction, on any database. Each test
/// has its own database. All names and figures are invented.
/// </summary>
public class UndoStepVersionTests
{
    [Fact]
    public async Task An_allocation_undo_whose_step_was_undone_and_redone_after_it_read_the_step_is_refused_and_changes_nothing()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync(openingCents: 0);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-02", amountCents = 100_000, isIncome = true, cleared = true });
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{food}", new { allocatedCents = 30_000 })));
        app.BeforeTransaction.Race = async () =>
        {
            await app.Undo(step);
            await app.Redo(step);
        };

        var response = await app.UndoResponse(step);

        Assert.True(app.BeforeTransaction.Ran);
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        Assert.Equal(30_000, (await app.Api.Get("/api/budget/2026-11")).Figures(food).Cents("allocatedCents"));
        await app.WithDbAsync(async db => Assert.False((await db.Set<UndoStep>().AsNoTracking().SingleAsync(s => s.Id == step)).IsUndone));
    }

    [Fact]
    public async Task Every_undo_and_redo_raises_the_steps_version_and_a_repeat_does_not()
    {
        using var app = new UndoApp();
        var (_, food) = await app.HouseholdAsync();
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{food}", new { allocatedCents = 30_000 })));
        async Task<int> VersionAsync()
        {
            var v = -1;
            await app.WithDbAsync(async db => v = (await db.Set<UndoStep>().AsNoTracking().SingleAsync(s => s.Id == step)).Version);
            return v;
        }

        Assert.Equal(0, await VersionAsync());
        await app.Undo(step);
        Assert.Equal(1, await VersionAsync());
        await app.Undo(step);
        Assert.Equal(1, await VersionAsync());
        await app.Redo(step);
        Assert.Equal(2, await VersionAsync());
    }
}
