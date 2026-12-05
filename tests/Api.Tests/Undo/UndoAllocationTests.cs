using System.Net;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Categories;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Undo;

/// <summary>Undoing and redoing allocations (docs/SPEC.md 4.14, "Undoing an allocation step").</summary>
public class UndoAllocationTests
{
    private static async Task<(Guid Cash, Guid Food, Guid Fun)> FundedHouseholdAsync(UndoApp app, long incomeCents = 100_000)
    {
        var (cash, food) = await app.HouseholdAsync(openingCents: 0);
        var fun = await app.Api.NewCategory("Fun");
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-02", amountCents = incomeCents, isIncome = true, cleared = true });
        return (cash, food, fun);
    }

    private static Task<System.Text.Json.JsonElement> Put(UndoApp app, string month, Guid category, long cents) =>
        app.Api.Ok(app.Api.Put($"/api/budget/{month}/categories/{category}", new { allocatedCents = cents }));

    [Fact]
    public async Task Setting_an_allocation_undoes_and_redoes_exactly_in_this_month_and_a_later_one()
    {
        using var app = new UndoApp();
        var (_, food, _) = await FundedHouseholdAsync(app);
        await Put(app, "2026-11", food, 10_000);

        var november = await app.RoundTripAsync(() => Put(app, "2026-11", food, 30_000));
        var december = await app.RoundTripAsync(() => Put(app, "2026-12", food, 20_000));

        var body = await app.Redo(december);
        Assert.Equal(("allocation", "2026-12"), (body.Str("kind"), body.GetProperty("months")[0].GetString()));
        Assert.Empty(body.GetProperty("transactionIds").EnumerateArray());
        Assert.Equal("2026-11", (await app.Undo(november)).GetProperty("months")[0].GetString());
    }

    [Fact]
    public async Task Setting_the_same_amount_records_no_step_and_a_read_carries_none()
    {
        using var app = new UndoApp();
        var (_, food, _) = await FundedHouseholdAsync(app);
        await Put(app, "2026-11", food, 10_000);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, (await Put(app, "2026-11", food, 10_000)).GetProperty("undoStepId").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, (await app.Api.Get("/api/budget/2026-11")).GetProperty("undoStepId").ValueKind);
    }

    [Fact]
    public async Task Fund_underfunded_undoes_and_redoes_every_allocation_it_wrote()
    {
        using var app = new UndoApp();
        var (_, food, fun) = await FundedHouseholdAsync(app);
        await app.Api.Ok(app.Api.Put($"/api/categories/{food}/need", new { kind = "monthly", amountCents = 40_000 }));
        await app.Api.Ok(app.Api.Put($"/api/categories/{fun}/need", new { kind = "monthly", amountCents = 5_000 }));
        await Put(app, "2026-11", fun, 1_000);

        var step = await app.RoundTripAsync(() => app.Api.Ok(app.Api.Post("/api/budget/2026-11/fund-underfunded", new { })));

        Assert.Equal(["2026-11"], (await app.Redo(step)).GetProperty("months").EnumerateArray().Select(m => m.GetString()));
    }

    [Fact]
    public async Task Fund_until_next_pay_undoes_and_redoes_both_months_it_wrote_as_one_step()
    {
        using var app = new UndoApp();
        var (_, _, fun) = await FundedHouseholdAsync(app);
        await app.Api.Ok(app.Api.Put($"/api/categories/{fun}/need", new { kind = "monthly", amountCents = 5_000, mode = "setAside" }));
        // Today is Friday 20 November; paid on the 5th, so through Friday 4 December, which reaches December's first Friday.
        await app.Api.Ok(app.Api.Post("/api/scheduled-items", new
        {
            kind = "pay", name = "Jordan", amountCents = 100_000, startDate = "2026-11-01", schedule = new { pattern = "monthlyOnDay", dayOfMonth = 5 },
        }));

        var step = await app.RoundTripAsync(() => app.Api.Ok(app.Api.Post("/api/budget/2026-11/fund-until-pay", new { })));

        Assert.Equal(["2026-11", "2026-12"], (await app.Redo(step)).GetProperty("months").EnumerateArray().Select(m => m.GetString()));
    }

    [Fact]
    public async Task Fund_until_next_pay_raises_a_later_months_existing_allocation_in_its_own_row_and_undo_puts_it_back()
    {
        using var app = new UndoApp();
        var (_, _, fun) = await FundedHouseholdAsync(app);
        await app.Api.Ok(app.Api.Put($"/api/categories/{fun}/need", new { kind = "monthly", amountCents = 5_000, mode = "setAside" }));
        // December already holds 5.00. Today is Friday 20 November; paid on the 5th, so through Friday 4 December: December's
        // first Friday is one share of four, 12.50, of which 5.00 is there, so December gets 7.50 more.
        await Put(app, "2026-12", fun, 500);
        await app.Api.Ok(app.Api.Post("/api/scheduled-items", new
        {
            kind = "pay", name = "Jordan", amountCents = 100_000, startDate = "2026-11-01", schedule = new { pattern = "monthlyOnDay", dayOfMonth = 5 },
        }));

        var step = await app.RoundTripAsync(() => app.Api.Ok(app.Api.Post("/api/budget/2026-11/fund-until-pay", new { })));
        Assert.Equal([500L], await DecemberRowsAsync());
        var answer = await app.Redo(step);

        Assert.Equal([1_250L], await DecemberRowsAsync());
        Assert.Equal(["2026-11", "2026-12"], answer.GetProperty("months").EnumerateArray().Select(m => m.GetString()));

        async Task<List<long>> DecemberRowsAsync()
        {
            var rows = new List<long>();
            await app.WithDbAsync(async db => rows = await db.Set<Allocation>().Where(a => a.CategoryId == fun && a.Month == 202612)
                .Select(a => a.AmountCents).ToListAsync());
            return rows;
        }
    }

    [Fact]
    public async Task A_later_allocation_to_the_same_category_and_month_makes_the_step_stale()
    {
        using var app = new UndoApp();
        var (_, food, _) = await FundedHouseholdAsync(app);
        var step = UndoApp.StepOf(await Put(app, "2026-11", food, 30_000));
        await Put(app, "2026-11", food, 35_000);
        var before = await app.StateAsync();

        Assert.Equal("This was changed afterwards, so it cannot be undone.",
            await UndoApp.Refused(await app.UndoResponse(step), HttpStatusCode.Conflict, "undo_stale"));
        Assert.Equal(before, await app.StateAsync());
    }

    [Fact]
    public async Task Undoing_a_decrease_after_the_money_was_allocated_elsewhere_is_saved_and_Unallocated_reads_below_zero()
    {
        using var app = new UndoApp();
        var (_, food, fun) = await FundedHouseholdAsync(app, incomeCents: 100_000);
        await Put(app, "2026-11", food, 100_000);
        var decrease = UndoApp.StepOf(await Put(app, "2026-11", food, 0));
        await Put(app, "2026-11", fun, 100_000);

        await app.Undo(decrease);

        var november = await app.Api.Get("/api/budget/2026-11");
        Assert.Equal(100_000, november.Figures(food).Cents("allocatedCents"));
        Assert.Equal(-100_000, november.Cents("unallocatedCents"));
        await app.Redo(decrease);
        Assert.Equal(0, (await app.Api.Get("/api/budget/2026-11")).Cents("unallocatedCents"));
    }

    [Fact]
    public async Task Redoing_an_increase_while_Unallocated_is_already_below_zero_is_saved()
    {
        using var app = new UndoApp();
        var (_, food, fun) = await FundedHouseholdAsync(app, incomeCents: 100_000);
        var increase = UndoApp.StepOf(await Put(app, "2026-11", food, 40_000));
        await app.Undo(increase);
        await Put(app, "2026-11", fun, 150_000);
        Assert.Equal(-50_000, (await app.Api.Get("/api/budget/2026-11")).Cents("unallocatedCents"));

        await app.Redo(increase);

        var november = await app.Api.Get("/api/budget/2026-11");
        Assert.Equal(40_000, november.Figures(food).Cents("allocatedCents"));
        Assert.Equal(-90_000, november.Cents("unallocatedCents"));
    }

    [Fact]
    public async Task Undoing_an_increase_is_always_allowed_even_with_unallocated_below_zero()
    {
        using var app = new UndoApp();
        var (cash, food, _) = await FundedHouseholdAsync(app, incomeCents: 100_000);
        var increase = UndoApp.StepOf(await Put(app, "2026-11", food, 100_000));
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-02", amountCents = -100_000, categoryId = food, cleared = true });
        await app.Undo(increase);
    }

    [Fact]
    public async Task A_category_made_a_parent_or_deleted_since_makes_the_undo_refused()
    {
        using var app = new UndoApp();
        var (_, food, fun) = await FundedHouseholdAsync(app);
        await Put(app, "2026-11", food, 10_000);
        await Put(app, "2026-11", fun, 10_000);
        var foodBack = UndoApp.StepOf(await Put(app, "2026-11", food, 0));
        var funBack = UndoApp.StepOf(await Put(app, "2026-11", fun, 0));
        var group = Guid.Empty;
        await app.WithDbAsync(async db => group = (await db.Set<Budgeting.Api.Categories.Category>().FindAsync(food))!.GroupId);
        await app.Api.CreateCategory(group, "Fruit", parentId: food);
        await app.Api.Ok(app.Api.Delete($"/api/categories/{fun}"));

        Assert.Equal("This cannot be undone: Groceries holds line items. Allocate to its line items instead.",
            await UndoApp.Refused(await app.UndoResponse(foodBack), HttpStatusCode.Conflict, "undo_refused"));
        Assert.Equal("This cannot be undone: something it used has since been deleted.",
            await UndoApp.Refused(await app.UndoResponse(funBack), HttpStatusCode.Conflict, "undo_refused"));
    }
}
