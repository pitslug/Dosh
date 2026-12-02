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
}
