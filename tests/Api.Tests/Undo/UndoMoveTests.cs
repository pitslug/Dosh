using System.Net;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Budgets;

namespace Budgeting.Api.Tests.Undo;

/// <summary>A move is one allocation step (docs/SPEC.md 4.14): undo restores both sides, redo re-applies both.</summary>
public class UndoMoveTests
{
    private static async Task<(Guid Food, Guid Fun)> FundedAsync(UndoApp app)
    {
        var (cash, food) = await app.HouseholdAsync(openingCents: 0);
        var fun = await app.Api.NewCategory("Fun");
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-02", amountCents = 100_000, isIncome = true, cleared = true });
        await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{food}", new { allocatedCents = 40_000 }));
        return (food, fun);
    }

    private static Task<System.Text.Json.JsonElement> Move(UndoApp app, string month, Guid? from, Guid? to, long cents) =>
        app.Api.Ok(app.Api.Post($"/api/budget/{month}/moves", new { fromCategoryId = from, toCategoryId = to, amountCents = cents }));

    [Fact]
    public async Task A_move_is_one_step_whose_undo_restores_both_allocations_and_redo_moves_again()
    {
        using var app = new UndoApp();
        var (food, fun) = await FundedAsync(app);
        var steps = await app.StepCountAsync();

        var step = await app.RoundTripAsync(() => Move(app, "2026-11", food, fun, 15_000));

        Assert.Equal(steps + 1, await app.StepCountAsync());
        var body = await app.Redo(step);
        Assert.Equal(("allocation", "2026-11"), (body.Str("kind"), body.GetProperty("months")[0].GetString()));
        var november = await app.Api.Get("/api/budget/2026-11");
        Assert.Equal(25_000, november.Figures(food).Cents("allocatedCents"));
        Assert.Equal(15_000, november.Figures(fun).Cents("allocatedCents"));
    }

    [Fact]
    public async Task A_move_in_an_earlier_month_and_one_from_Unallocated_each_undo_and_redo_exactly()
    {
        using var app = new UndoApp();
        var (food, fun) = await FundedAsync(app);
        await app.Api.Ok(app.Api.Put($"/api/budget/2026-10/categories/{food}", new { allocatedCents = 1_000 }));

        await app.RoundTripAsync(() => Move(app, "2026-10", food, fun, 600));
        await app.RoundTripAsync(() => Move(app, "2026-11", null, fun, 2_500));
        await app.RoundTripAsync(() => Move(app, "2026-11", food, null, 2_500));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_later_change_to_either_side_makes_the_move_stale(bool changeTheFromSide)
    {
        using var app = new UndoApp();
        var (food, fun) = await FundedAsync(app);
        var step = UndoApp.StepOf(await Move(app, "2026-11", food, fun, 15_000));
        await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{(changeTheFromSide ? food : fun)}", new { allocatedCents = 16_000 }));
        var before = await app.StateAsync();

        Assert.Equal("This was changed afterwards, so it cannot be undone.",
            await UndoApp.Refused(await app.UndoResponse(step), HttpStatusCode.Conflict, "undo_stale"));
        Assert.Equal(before, await app.StateAsync());
    }

    [Fact]
    public async Task A_move_that_removed_an_allocation_row_undoes_and_redoes_exactly()
    {
        using var app = new UndoApp();
        var (food, _) = await FundedAsync(app);

        await app.RoundTripAsync(() => Move(app, "2026-11", food, null, 40_000));
    }

    [PostgresFact]
    public async Task Two_moves_out_of_the_same_category_at_once_save_one_and_answer_the_other_409()
    {
        // A move reads both allocations and writes them back; only the serialisable transaction stops a move that read
        // Groceries before the other saved from writing over it.
        using var app = new UndoApp();
        var (food, fun) = await FundedAsync(app);
        HttpStatusCode? raced = null;
        app.Race.When = db => db.ChangeTracker.Entries<Budgeting.Api.Categories.Allocation>().Any(e => e.Entity.CategoryId == food);
        app.Race.Race = async () => raced = (await app.Api.Post("/api/budget/2026-11/moves", new { fromCategoryId = food, toCategoryId = fun, amountCents = 10_000 })).StatusCode;

        var first = await app.Api.Post("/api/budget/2026-11/moves", new { fromCategoryId = food, toCategoryId = fun, amountCents = 15_000 });

        Assert.True(app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, raced);
        Assert.Equal(HttpStatusCode.Conflict, first.StatusCode);
        var november = await app.Api.Get("/api/budget/2026-11");
        Assert.Equal(30_000, november.Figures(food).Cents("allocatedCents"));
        Assert.Equal(10_000, november.Figures(fun).Cents("allocatedCents"));
    }
}
