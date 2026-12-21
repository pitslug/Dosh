using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// Moving money between categories in one month (docs/SPEC.md 4.6, "Move"): two ordinary allocation changes in one
/// save, any month, never refused for want of money. Invented figures.
/// </summary>
public class MoveTests
{
    private static Task<HttpResponseMessage> Move(FixedDateApp app, string month, Guid? from, Guid? to, long amountCents, string query = "") =>
        app.Api.Post($"/api/budget/{month}/moves{query}", new { fromCategoryId = from, toCategoryId = to, amountCents });

    /// <summary>
    /// Today is in December. November: 1,000.00 opening balance, 500.00 allocated to Fuel, 300.00 spent from Groceries
    /// with nothing allocated, so Groceries is 300.00 cash overspent in November. November's Unallocated is 500.00 and
    /// December's 200.00 (the overspending comes off the next month).
    /// </summary>
    private static async Task<(FixedDateApp App, Guid Groceries, Guid Fuel)> NovemberOverspentAsync()
    {
        var app = new FixedDateApp("2026-12-10");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-11-01");
        var groceries = await app.Category("Groceries");
        var fuel = await app.Category("Fuel");
        await app.Allocate("2026-11", fuel, 50_000);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -30_000, categoryId = groceries });
        Assert.Equal(-30_000, (await app.Month("2026-11")).Figures(groceries).Cents("availableCents"));
        Assert.Equal(20_000, (await app.Month("2026-12")).Cents("unallocatedCents"));
        return (app, groceries, fuel);
    }

    [Fact]
    public async Task Moving_between_two_categories_lowers_one_allocation_and_raises_the_other_by_the_amount()
    {
        var (app, groceries, fuel) = await NovemberOverspentAsync();
        using var _ = app;

        var month = await app.Api.Ok(Move(app, "2026-11", fuel, groceries, 12_345));

        Assert.Equal(37_655, month.Figures(fuel).Cents("allocatedCents"));
        Assert.Equal(12_345, month.Figures(groceries).Cents("allocatedCents"));
        Assert.Equal(50_000, month.Cents("unallocatedCents"));
        Assert.Equal("2026-11", month.Str("month"));
        Assert.Equal(JsonValueKind.String, month.GetProperty("undoStepId").ValueKind);
    }

    [Fact]
    public async Task Covering_a_past_months_overspending_brings_its_Available_to_zero_and_raises_the_next_months_Unallocated_by_the_same_amount()
    {
        var (app, groceries, fuel) = await NovemberOverspentAsync();
        using var _ = app;

        await app.Api.Ok(Move(app, "2026-11", fuel, groceries, 30_000));

        var november = await app.Month("2026-11");
        Assert.Equal(0, november.Figures(groceries).Cents("availableCents"));
        Assert.Equal(20_000, november.Figures(fuel).Cents("availableCents"));
        Assert.Equal(50_000, november.Cents("unallocatedCents"));
        var december = await app.Month("2026-12");
        Assert.Equal(50_000, december.Cents("unallocatedCents"));
        Assert.Equal(20_000, december.Figures(fuel).Cents("availableCents"));
        Assert.Equal(0, december.Figures(groceries).Cents("availableCents"));
    }

    [Fact]
    public async Task Covering_from_Unallocated_is_a_plain_increase_and_moving_to_Unallocated_a_plain_decrease()
    {
        var (app, groceries, fuel) = await NovemberOverspentAsync();
        using var _ = app;

        var covered = await app.Api.Ok(Move(app, "2026-11", null, groceries, 30_000));
        Assert.Equal(30_000, covered.Figures(groceries).Cents("allocatedCents"));
        Assert.Equal(50_000, covered.Figures(fuel).Cents("allocatedCents"));
        Assert.Equal(20_000, covered.Cents("unallocatedCents"));

        var returned = await app.Api.Ok(Move(app, "2026-11", fuel, null, 10_000));
        Assert.Equal(40_000, returned.Figures(fuel).Cents("allocatedCents"));
        Assert.Equal(30_000, returned.Cents("unallocatedCents"));
        // November is now fully covered, so December starts with November's 300.00 and nothing taken off it.
        Assert.Equal(30_000, (await app.Month("2026-12")).Cents("unallocatedCents"));
    }

    [Fact]
    public async Task A_move_is_never_refused_for_want_of_money_and_may_take_an_allocation_below_zero()
    {
        var (app, groceries, fuel) = await NovemberOverspentAsync();
        using var _ = app;

        var month = await app.Api.Ok(Move(app, "2026-11", groceries, fuel, 10_000));
        Assert.Equal(-10_000, month.Figures(groceries).Cents("allocatedCents"));
        Assert.Equal(60_000, month.Figures(fuel).Cents("allocatedCents"));

        var fromUnallocated = await app.Api.Ok(Move(app, "2026-11", null, fuel, 90_000));
        Assert.Equal(-40_000, fromUnallocated.Cents("unallocatedCents"));
    }

    [Fact]
    public async Task A_move_that_brings_an_allocation_to_zero_removes_its_row()
    {
        var (app, _, fuel) = await NovemberOverspentAsync();
        using var a = app;

        await app.Api.Ok(Move(app, "2026-11", fuel, null, 50_000));

        // Read past the budget filter, so the check cannot pass on an unset budget.
        var rows = -1;
        await app.WithDbAsync(async db => rows = await db.Set<Budgeting.Api.Categories.Allocation>().IgnoreQueryFilters().CountAsync(r => r.CategoryId == fuel));
        Assert.Equal(0, rows);
    }

    [Fact]
    public async Task The_answer_is_the_month_at_the_scale_and_mode_asked()
    {
        var (app, groceries, fuel) = await NovemberOverspentAsync();
        using var _ = app;

        var month = await app.Api.Ok(Move(app, "2026-11", fuel, groceries, 100, "?scale=month&mode=plan"));

        var plain = await app.Month("2026-11", "?scale=month&mode=plan");
        Assert.Equal(plain.GetProperty("scale").GetRawText(), month.GetProperty("scale").GetRawText());
        Assert.Equal(plain.GetProperty("mode").GetRawText(), month.GetProperty("mode").GetRawText());
    }

    [Fact]
    public async Task A_category_holding_line_items_is_refused_on_either_side_and_nothing_changes()
    {
        var (app, groceries, _) = await NovemberOverspentAsync();
        using var a = app;
        var group = await app.Api.CreateGroup("Household");
        var house = await app.Api.CreateCategory(group, "House");
        await app.Api.CreateCategory(group, "Repairs", parentId: house);
        var before = (await app.Month("2026-11")).GetRawText();

        var from = await TestApi.Problem(await Move(app, "2026-11", house, groceries, 100), HttpStatusCode.Conflict);
        var to = await TestApi.Problem(await Move(app, "2026-11", groceries, house, 100), HttpStatusCode.Conflict);

        Assert.Equal("House holds line items. Allocate to its line items instead.", from);
        Assert.Equal(from, to);
        Assert.Equal(before, (await app.Month("2026-11")).GetRawText());
    }

    [Fact]
    public async Task An_unknown_category_on_either_side_is_not_found()
    {
        var (app, groceries, _) = await NovemberOverspentAsync();
        using var a = app;
        var unknown = Guid.NewGuid();

        Assert.Equal($"There is no category with id {unknown}.",
            await TestApi.Problem(await Move(app, "2026-11", unknown, groceries, 100), HttpStatusCode.NotFound));
        Assert.Equal($"There is no category with id {unknown}.",
            await TestApi.Problem(await Move(app, "2026-11", groceries, unknown, 100), HttpStatusCode.NotFound));
    }

    [Fact]
    public async Task Both_sides_Unallocated_the_same_category_twice_and_an_amount_that_is_not_positive_are_refused()
    {
        var (app, groceries, _) = await NovemberOverspentAsync();
        using var a = app;
        var before = (await app.Month("2026-11")).GetRawText();

        Assert.Equal("Choose a category to move money from or to.",
            await TestApi.Problem(await Move(app, "2026-11", null, null, 100), HttpStatusCode.BadRequest));
        Assert.Equal("Money cannot be moved from a category to itself.",
            await TestApi.Problem(await Move(app, "2026-11", groceries, groceries, 100), HttpStatusCode.BadRequest));
        Assert.Equal("amountCents must be more than zero.",
            await TestApi.Problem(await Move(app, "2026-11", null, groceries, 0), HttpStatusCode.BadRequest));
        Assert.Equal("amountCents must be more than zero.",
            await TestApi.Problem(await Move(app, "2026-11", null, groceries, -100), HttpStatusCode.BadRequest));
        Assert.Equal("amountCents must be more than zero.",
            await TestApi.Problem(await app.Api.Post("/api/budget/2026-11/moves", new { toCategoryId = groceries }), HttpStatusCode.BadRequest));
        Assert.Contains("beyond the largest amount",
            await TestApi.Problem(await Move(app, "2026-11", null, groceries, 1_000_000_000_001), HttpStatusCode.BadRequest));
        Assert.Equal(before, (await app.Month("2026-11")).GetRawText());
    }

    [Fact]
    public async Task A_move_of_exactly_the_largest_amount_is_saved()
    {
        var (app, groceries, _) = await NovemberOverspentAsync();
        using var a = app;

        var month = await app.Api.Ok(Move(app, "2026-11", null, groceries, 1_000_000_000_000));

        Assert.Equal(1_000_000_000_000, month.Figures(groceries).Cents("allocatedCents"));
    }

    [Fact]
    public async Task A_month_outside_the_date_bounds_is_refused()
    {
        var (app, groceries, _) = await NovemberOverspentAsync();
        using var a = app;

        await TestApi.Problem(await Move(app, "1899-12", null, groceries, 100), HttpStatusCode.BadRequest);
        await TestApi.Problem(await Move(app, "3000-01", null, groceries, 100), HttpStatusCode.BadRequest);
    }
}
