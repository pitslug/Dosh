using System.Text.Json;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// Funding is judged on what a category holds for the month, carried in plus allocated, not on the month's allocation alone
/// (owner, 3 December 2026, docs/SPEC.md 2.2 "Underfunded"). 25.00 a week, top up: 100.00 in December 2026 (four
/// Fridays); 700.00 allocated in November and unspent is carried in, so Needed is 0.00 and the surplus is 600.00.
/// Invented figures.
/// </summary>
public class HeldForMonthTests
{
    private static async Task<(FixedDateApp App, Guid Pocket)> CarriedInAsync(long decemberCents)
    {
        var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var pocket = await app.Category("Pocket money");
        await app.Api.Ok(app.Api.Put($"/api/categories/{pocket}/need", new { kind = "weekly", amountCents = 2_500, mode = "topUp" }));
        await app.Allocate("2026-11", pocket, 70_000);
        await app.Allocate("2026-12", pocket, decemberCents);
        return (app, pocket);
    }

    private static JsonElement Funding(JsonElement month, Guid id) => month.CategoryIn(id).GetProperty("funding");

    [Fact]
    public async Task Money_moved_out_that_leaves_the_month_figure_held_is_covered_and_funding_offers_nothing()
    {
        // 580.00 moved out in December: it holds 120.00 against 100.00.
        var (app, pocket) = await CarriedInAsync(-58_000);
        using var _ = app;

        var month = await app.Month("2026-12");
        var figures = month.Figures(pocket);
        Assert.Equal((0L, 0L, "covered", 12_000L), (figures.Cents("monthNeededCents"), figures.Cents("underfundedCents"), figures.Str("status"), figures.Cents("availableCents")));
        var funding = Funding(month, pocket);
        Assert.Equal((-58_000L, 0L), (funding.Cents("toNeededCents"), funding.Cents("periodAddCents")));

        var funded = await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-underfunded", new { }));
        Assert.Equal(0, funded.Cents("allocatedCents"));
        Assert.Equal(-58_000, funded.GetProperty("month").Figures(pocket).Cents("allocatedCents"));
    }

    [Fact]
    public async Task Money_moved_out_beyond_the_surplus_is_short_by_exactly_what_is_missing_and_fund_underfunded_adds_only_that()
    {
        // 650.00 moved out: it holds 50.00 against 100.00, so it is 50.00 short, not 650.00.
        var (app, pocket) = await CarriedInAsync(-65_000);
        using var _ = app;

        var month = await app.Month("2026-12");
        var figures = month.Figures(pocket);
        Assert.Equal((0L, 5_000L, "short"), (figures.Cents("monthNeededCents"), figures.Cents("underfundedCents"), figures.Str("status")));
        var funding = Funding(month, pocket);
        Assert.Equal((-60_000L, 5_000L), (funding.Cents("toNeededCents"), funding.Cents("periodAddCents")));

        var funded = await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-underfunded", new { }));
        Assert.Equal(5_000, funded.Cents("allocatedCents"));
        var after = funded.GetProperty("month").Figures(pocket);
        Assert.Equal((-60_000L, 0L, "covered", 10_000L), (after.Cents("allocatedCents"), after.Cents("underfundedCents"), after.Str("status"), after.Cents("availableCents")));
    }

    [Fact]
    public async Task Funding_the_period_beyond_the_surplus_adds_exactly_the_shortfall_then_nothing()
    {
        var (app, pocket) = await CarriedInAsync(-65_000);
        using var _ = app;

        var result = await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-period", new { categoryId = pocket, scale = "week" }));
        Assert.Equal(5_000, result.Cents("allocatedCents"));
        var month = await app.Month("2026-12");
        Assert.Equal(0, month.Figures(pocket).Cents("underfundedCents"));
        Assert.Equal(0, Funding(month, pocket).Cents("periodAddCents"));
    }

    [Fact]
    public async Task Fund_to_Plan_counts_the_surplus_so_the_read_and_the_write_agree_and_a_second_press_adds_nothing()
    {
        // Plan is 108.33, funded as 108.34 (owner, 3 December 2026); 600.00 is held beyond December's 100.00, so the month
        // aims at -491.66: with 580.00 moved out it adds 88.34, not 688.34 (owner, 3 December 2026).
        var (app, pocket) = await CarriedInAsync(-58_000);
        using var _ = app;

        var month = await app.Month("2026-12");
        Assert.Equal(8_834, Funding(month, pocket).Cents("planAddCents"));
        var result = await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-period", new { categoryId = pocket, scale = "month", to = "plan" }));
        Assert.Equal(8_834, result.Cents("allocatedCents"));

        var after = await app.Month("2026-12");
        Assert.Equal(-49_166, after.Figures(pocket).Cents("allocatedCents"));
        Assert.Equal(0, Funding(after, pocket).Cents("planAddCents"));
        var again = await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-period", new { categoryId = pocket, scale = "month", to = "plan" }));
        Assert.Equal(0, again.Cents("allocatedCents"));
        Assert.Equal(-49_166, (await app.Month("2026-12")).Figures(pocket).Cents("allocatedCents"));
    }

    // ---- Needs by a date ----

    /// <summary>28.00 by the 15th of each month from <paramref name="startDate"/>; 100.00 allocated in November, unspent.</summary>
    private static async Task<(FixedDateApp App, Guid Streaming)> NeedByDateAsync(string startDate, long decemberCents)
    {
        var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var streaming = await app.Category("Streaming");
        await app.MonthlyBill("Streaming", streaming, 2_800, 15, startDate);
        await app.Allocate("2026-11", streaming, 10_000);
        await app.Allocate("2026-12", streaming, decemberCents);
        return (app, streaming);
    }

    [Theory]
    [InlineData(-6_000, 0L, "covered", -6_000L)] // 100.00 carried into December's cycle, 60.00 moved out: holds 40.00 towards 28.00
    [InlineData(-8_000, 800L, "short", -7_200L)] // holds 20.00: 8.00 short
    public async Task A_need_by_a_date_with_a_surplus_in_its_cycle_is_short_only_by_what_was_moved_out_beyond_it(long december, long underfunded, string status, long toNeeded)
    {
        var (app, streaming) = await NeedByDateAsync("2026-12-01", december);
        using var _ = app;

        var month = await app.Month("2026-12");
        var figures = month.Figures(streaming);
        Assert.Equal((0L, underfunded, status), (figures.Cents("monthNeededCents"), figures.Cents("underfundedCents"), figures.Str("status")));
        Assert.Equal(toNeeded, Funding(month, streaming).Cents("toNeededCents"));
    }

    [Fact]
    public async Task A_need_by_a_date_in_a_month_before_its_start_asks_nothing_so_money_moved_out_of_what_was_carried_in_is_covered()
    {
        // Counting from 15 January 2027, so December is in no cycle: 100.00 carried in, 60.00 moved out, 40.00 held towards nothing.
        var (app, streaming) = await NeedByDateAsync("2027-01-01", -6_000);
        using var _ = app;

        var month = await app.Month("2026-12");
        var figures = month.Figures(streaming);
        Assert.Equal((0L, 0L, "covered"), (figures.Cents("monthNeededCents"), figures.Cents("underfundedCents"), figures.Str("status")));
        var funding = Funding(month, streaming);
        Assert.Equal((-6_000L, 0L, 0L), (funding.Cents("toNeededCents"), funding.Cents("periodAddCents"), funding.Cents("planAddCents")));

        var funded = await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-underfunded", new { }));
        Assert.Equal(0, funded.Cents("allocatedCents"));
        Assert.Equal(-6_000, funded.GetProperty("month").Figures(streaming).Cents("allocatedCents"));
    }

    // ---- Totals ----

    [Fact]
    public async Task A_parent_and_its_group_leave_out_a_line_item_covered_by_its_surplus()
    {
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var group = await app.Api.CreateGroup("Home");
        var household = await app.Api.CreateCategory(group, "Household");
        var cleaning = await app.Api.CreateCategory(group, "Cleaning", parentId: household);
        var internet = await app.Api.CreateCategory(group, "Internet", parentId: household);
        // Cleaning: 25.00 a week, 700.00 carried in, 580.00 moved out, so it holds 120.00 against 100.00 and is covered.
        await app.Api.Ok(app.Api.Put($"/api/categories/{cleaning}/need", new { kind = "weekly", amountCents = 2_500, mode = "topUp" }));
        await app.Allocate("2026-11", cleaning, 70_000);
        await app.Allocate("2026-12", cleaning, -58_000);
        // Internet: 10.00 a week, nothing allocated, so 40.00 short.
        await app.Api.Ok(app.Api.Put($"/api/categories/{internet}/need", new { kind = "weekly", amountCents = 1_000, mode = "topUp" }));

        var month = await app.Month("2026-12");
        Assert.Equal((0L, 4_000L), (month.Figures(cleaning).Cents("underfundedCents"), month.Figures(internet).Cents("underfundedCents")));
        Assert.Equal(4_000, month.Figures(household).Cents("underfundedCents"));
        var home = month.GetProperty("groups").EnumerateArray().Single(g => g.Id() == group);
        Assert.Equal(4_000, home.GetProperty("totals").Cents("underfundedCents"));
    }
}
