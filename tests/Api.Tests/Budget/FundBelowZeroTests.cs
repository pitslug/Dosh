using System.Text.Json;
using Budgeting.Api.Budget;
using Budgeting.Api.Tests.Undo;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// Fund underfunded by choice below zero (owner, 3 December 2026; docs/SPEC.md 4.6): <c>belowZero: true</c> funds every
/// underfunded category the call covers in full and lets Unallocated go below zero; the read's <c>fund</c> figures come
/// from the same plan as the write. All names and figures are invented.
/// </summary>
public class FundBelowZeroTests
{
    private static List<(Guid, long)> Pairs(JsonElement list) =>
        list.EnumerateArray().Select(f => (f.GetProperty("categoryId").GetGuid(), f.Cents("amountCents"))).ToList();

    [Fact]
    public async Task Below_zero_funds_every_underfunded_category_in_full_and_Unallocated_reads_below_zero()
    {
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Everyday", openingCents: 50_000, asAt: "2026-12-01");
        var rent = await app.Category("Rent");
        var power = await app.Category("Power");
        await app.SetNeed(rent, "monthly", 40_000);
        await app.SetNeed(power, "monthly", 30_000);

        var result = await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-underfunded", new { belowZero = true }));

        Assert.Equal(70_000, result.Cents("allocatedCents"));
        Assert.Equal([(rent, 40_000L), (power, 30_000L)], Pairs(result.GetProperty("funded")));
        Assert.Empty(result.GetProperty("leftShort").EnumerateArray());
        var month = result.GetProperty("month");
        Assert.Equal(-20_000, month.Cents("unallocatedCents"));
        Assert.Equal(0, month.Figures(rent).Cents("underfundedCents"));
        Assert.Equal(0, month.Figures(power).Cents("underfundedCents"));
        Assert.Equal(-20_000, (await app.Month("2026-12")).Cents("unallocatedCents"));
    }

    [Fact]
    public async Task Below_zero_funds_while_Unallocated_is_already_negative()
    {
        using var app = new FixedDateApp("2026-12-10");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 10_000, asAt: "2026-11-01");
        var spent = await app.Category("Spent");
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -30_000, categoryId = spent });
        var water = await app.Category("Water");
        await app.SetNeed(water, "monthly", 5_000);

        var result = await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-underfunded", new { belowZero = true }));

        Assert.Equal(5_000, result.Cents("allocatedCents"));
        Assert.Empty(result.GetProperty("leftShort").EnumerateArray());
        Assert.Equal(-25_000, result.GetProperty("month").Cents("unallocatedCents"));
    }

    [Fact]
    public async Task Below_zero_with_category_ids_funds_only_those_in_full()
    {
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Everyday", openingCents: 10_000, asAt: "2026-12-01");
        var rates = await app.Category("Rates");
        var phone = await app.Category("Phone");
        await app.SetNeed(rates, "monthly", 40_000);
        await app.SetNeed(phone, "monthly", 30_000);

        var result = await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-underfunded", new { categoryIds = new[] { phone }, belowZero = true }));

        Assert.Equal([(phone, 30_000L)], Pairs(result.GetProperty("funded")));
        Assert.Empty(result.GetProperty("leftShort").EnumerateArray());
        var month = result.GetProperty("month");
        Assert.Equal(-20_000, month.Cents("unallocatedCents"));
        Assert.Equal(0, month.Figures(rates).Cents("allocatedCents"));
    }

    [Fact]
    public async Task Below_zero_skips_hidden_categories()
    {
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Everyday", openingCents: 0, asAt: "2026-12-01");
        var shown = await app.Category("Shown need");
        var hidden = await app.Category("Hidden need");
        await app.SetNeed(shown, "monthly", 10_000);
        await app.SetNeed(hidden, "monthly", 20_000);
        await app.Api.Ok(app.Api.Patch($"/api/categories/{hidden}", new { isHidden = true }));

        var result = await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-underfunded", new { belowZero = true }));

        Assert.Equal([(shown, 10_000L)], Pairs(result.GetProperty("funded")));
        Assert.Equal(0, result.GetProperty("month").Figures(hidden).Cents("allocatedCents"));
        Assert.Equal(-10_000, result.GetProperty("month").Cents("unallocatedCents"));
    }

    [Fact]
    public async Task Below_zero_false_behaves_as_the_empty_body()
    {
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Everyday", openingCents: 50_000, asAt: "2026-12-01");
        var rent = await app.Category("Rent");
        await app.SetNeed(rent, "monthly", 80_000);

        var result = await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-underfunded", new { belowZero = false }));

        Assert.Equal(50_000, result.Cents("allocatedCents"));
        Assert.Equal([(rent, 30_000L)], Pairs(result.GetProperty("leftShort")));
        Assert.Equal(0, result.GetProperty("month").Cents("unallocatedCents"));
    }

    /// <summary>
    /// Today is in December. November: 1,000.00 opening balance and 300.00 cash overspent in Spent, so November's
    /// Unallocated is 1,000.00 and December's 700.00. Rent needs 900.00 a month and Insurance 400.00.
    /// </summary>
    private static async Task<(FixedDateApp App, Guid Rent, Guid Insurance)> PastMonthAboveTodays()
    {
        var app = new FixedDateApp("2026-12-10");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-11-01");
        var rent = await app.Category("Rent");
        var insurance = await app.Category("Insurance");
        var spent = await app.Category("Spent");
        await app.SetNeed(rent, "monthly", 90_000);
        await app.SetNeed(insurance, "monthly", 40_000);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -30_000, categoryId = spent });
        Assert.Equal(100_000, (await app.Month("2026-11")).Cents("unallocatedCents"));
        Assert.Equal(70_000, (await app.Month("2026-12")).Cents("unallocatedCents"));
        return (app, rent, insurance);
    }

    [Fact]
    public async Task The_reads_fund_figures_are_the_total_underfunded_and_the_smaller_of_the_months_and_todays_Unallocated()
    {
        var (app, _, _) = await PastMonthAboveTodays();
        using var _ = app;

        var fund = (await app.Month("2026-11")).GetProperty("fund");

        Assert.Equal(130_000, fund.Cents("underfundedCents"));
        Assert.Equal(70_000, fund.Cents("fromUnallocatedCents"));
    }

    [Fact]
    public async Task The_default_write_adds_exactly_the_reads_from_Unallocated_figure()
    {
        var (app, _, _) = await PastMonthAboveTodays();
        using var _ = app;
        var fund = (await app.Month("2026-11")).GetProperty("fund");

        var result = await app.Api.Ok(app.Api.Post("/api/budget/2026-11/fund-underfunded", new { }));

        Assert.Equal(fund.Cents("fromUnallocatedCents"), result.Cents("allocatedCents"));
        var after = result.GetProperty("month").GetProperty("fund");
        Assert.Equal(60_000, after.Cents("underfundedCents"));
        Assert.Equal(0, after.Cents("fromUnallocatedCents"));
    }

    [Fact]
    public async Task The_below_zero_write_adds_exactly_the_reads_underfunded_figure()
    {
        var (app, _, _) = await PastMonthAboveTodays();
        using var _ = app;
        var fund = (await app.Month("2026-11")).GetProperty("fund");

        var result = await app.Api.Ok(app.Api.Post("/api/budget/2026-11/fund-underfunded", new { belowZero = true }));

        Assert.Equal(fund.Cents("underfundedCents"), result.Cents("allocatedCents"));
        var after = result.GetProperty("month").GetProperty("fund");
        Assert.Equal(0, after.Cents("underfundedCents"));
        Assert.Equal(0, after.Cents("fromUnallocatedCents"));
        Assert.Equal(-60_000, (await app.Month("2026-12")).Cents("unallocatedCents"));
    }

    [Fact]
    public async Task The_reads_fund_figures_leave_hidden_categories_out()
    {
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-12-01");
        var shown = await app.Category("Shown need");
        var hidden = await app.Category("Hidden need");
        await app.SetNeed(shown, "monthly", 10_000);
        await app.SetNeed(hidden, "monthly", 20_000);
        await app.Api.Ok(app.Api.Patch($"/api/categories/{hidden}", new { isHidden = true }));

        var fund = (await app.Month("2026-12")).GetProperty("fund");

        Assert.Equal(10_000, fund.Cents("underfundedCents"));
        Assert.Equal(10_000, fund.Cents("fromUnallocatedCents"));
    }

    [Fact]
    public async Task With_nothing_underfunded_the_reads_fund_figures_are_zero()
    {
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-12-01");
        await app.Category("No need");

        var fund = (await app.Month("2026-12")).GetProperty("fund");

        Assert.Equal(0, fund.Cents("underfundedCents"));
        Assert.Equal(0, fund.Cents("fromUnallocatedCents"));
    }

    [Fact]
    public async Task Below_zero_is_one_undo_step_that_puts_back_every_allocation_and_each_writes_a_funded_row_with_no_gap()
    {
        using var app = new UndoApp();
        var (_, food) = await app.HouseholdAsync(openingCents: 10_000);
        var fuel = await app.Api.NewCategory("Fuel");
        await app.Api.Ok(app.Api.Put($"/api/categories/{food}/need", new { kind = "monthly", amountCents = 40_000 }));
        await app.Api.Ok(app.Api.Put($"/api/categories/{fuel}/need", new { kind = "monthly", amountCents = 20_000 }));
        await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{fuel}", new { allocatedCents = 5_000 }));

        var funded = await app.Api.Ok(app.Api.Post("/api/budget/2026-11/fund-underfunded", new { belowZero = true }));
        Assert.Equal(55_000, funded.Cents("allocatedCents"));
        Assert.Equal(-50_000, funded.GetProperty("month").Cents("unallocatedCents"));
        var step = UndoApp.StepOf(funded);

        static List<string> Lines(JsonElement moves) => moves.GetProperty("lines").EnumerateArray()
            .Select(l => $"{l.Str("line")} {(l.GetProperty("kind").ValueKind == JsonValueKind.Null ? "-" : l.Str("kind"))} {l.Cents("beforeCents")}>{l.Cents("afterCents")}").ToList();
        Assert.Equal(["change fundedUnderfunded 0>40000"], Lines(await app.Api.Get($"/api/budget/2026-11/categories/{food}/moves")));
        Assert.Equal(["change fundedUnderfunded 5000>20000", "change set 0>5000"], Lines(await app.Api.Get($"/api/budget/2026-11/categories/{fuel}/moves")));

        await app.Undo(step);
        var november = await app.Api.Get("/api/budget/2026-11");
        Assert.Equal(0, november.Figures(food).Cents("allocatedCents"));
        Assert.Equal(5_000, november.Figures(fuel).Cents("allocatedCents"));
        Assert.Equal(5_000, november.Cents("unallocatedCents"));
    }

    [Fact]
    public async Task Below_zero_round_trips_through_undo_and_redo()
    {
        using var app = new UndoApp();
        var (_, food) = await app.HouseholdAsync(openingCents: 10_000);
        var fuel = await app.Api.NewCategory("Fuel");
        await app.Api.Ok(app.Api.Put($"/api/categories/{food}/need", new { kind = "monthly", amountCents = 40_000 }));
        await app.Api.Ok(app.Api.Put($"/api/categories/{fuel}/need", new { kind = "monthly", amountCents = 20_000 }));

        var step = await app.RoundTripAsync(() => app.Api.Ok(app.Api.Post("/api/budget/2026-11/fund-underfunded", new { belowZero = true })));

        Assert.Equal(["2026-11"], (await app.Redo(step)).GetProperty("months").EnumerateArray().Select(m => m.GetString()));
        Assert.Equal(-50_000, (await app.Api.Get("/api/budget/2026-11")).Cents("unallocatedCents"));
    }

    [Fact]
    public async Task A_second_below_zero_press_funds_nothing_and_records_no_step()
    {
        using var app = new UndoApp();
        var (_, food) = await app.HouseholdAsync(openingCents: 0);
        await app.Api.Ok(app.Api.Put($"/api/categories/{food}/need", new { kind = "monthly", amountCents = 40_000 }));
        await app.Api.Ok(app.Api.Post("/api/budget/2026-11/fund-underfunded", new { belowZero = true }));
        var steps = await app.StepCountAsync();

        var again = await app.Api.Ok(app.Api.Post("/api/budget/2026-11/fund-underfunded", new { belowZero = true }));

        Assert.Equal(0, again.Cents("allocatedCents"));
        Assert.Empty(again.GetProperty("funded").EnumerateArray());
        Assert.Empty(again.GetProperty("leftShort").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, again.GetProperty("undoStepId").ValueKind);
        Assert.Equal(steps, await app.StepCountAsync());
        Assert.Equal(-40_000, again.GetProperty("month").Cents("unallocatedCents"));
    }

    /// <summary>
    /// A weekly need of the largest amount asks for four or five times it in a month, above the largest allocation: below
    /// zero refuses it with fund a period's words, as the PUT, the move and fund a period do, and saves nothing.
    /// </summary>
    [Fact]
    public async Task Below_zero_that_would_take_an_allocation_beyond_the_largest_amount_is_refused_and_saves_nothing()
    {
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Everyday", openingCents: 0, asAt: "2026-12-01");
        var huge = await app.Category("Huge weekly");
        var small = await app.Category("Small monthly");
        await app.SetNeed(huge, "weekly", BudgetService.MaxMoveCents);
        await app.SetNeed(small, "monthly", 1_000);

        var response = await app.Api.Post("/api/budget/2026-12/fund-underfunded", new { belowZero = true });

        Assert.Equal("This would take an allocation beyond the largest amount the app can hold.",
            await TestApi.Problem(response, System.Net.HttpStatusCode.BadRequest));
        var month = await app.Month("2026-12");
        Assert.Equal(0, month.Figures(huge).Cents("allocatedCents"));
        Assert.Equal(0, month.Figures(small).Cents("allocatedCents"));
    }

    // ---- The plan itself, a pure function ----

    private static readonly Guid A = Guid.Parse("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid B = Guid.Parse("00000000-0000-0000-0000-00000000000b");
    private static readonly Guid C = Guid.Parse("00000000-0000-0000-0000-00000000000c");

    private static readonly Budgeting.Engine.YearMonth M = new(2026, 12);
    private static readonly Budgeting.Engine.YearMonth Next = new(2027, 1);

    private static readonly UnderfundedFunding.Target[] Three = [new(A, M, 20_000), new(B, M, 30_000), new(C, M, 10_000)];

    [Fact]
    public void A_limited_purse_funds_in_order_and_the_last_one_partly()
    {
        var plan = UnderfundedFunding.Plan(Three, purseCents: 35_000);

        Assert.Equal([new FundedCategory(A, 20_000), new FundedCategory(B, 15_000)], plan.Funded);
        Assert.Equal([new FundedCategory(B, 15_000), new FundedCategory(C, 10_000)], plan.LeftShort);
        Assert.Equal(35_000, plan.TotalCents);
    }

    [Fact]
    public void An_unlimited_purse_funds_everything_in_full()
    {
        var plan = UnderfundedFunding.Plan(Three, purseCents: null);

        Assert.Equal(Three.Select(t => new FundedCategory(t.CategoryId, t.Cents)), plan.Funded);
        Assert.Empty(plan.LeftShort);
        Assert.Equal(60_000, plan.TotalCents);
    }

    [Fact]
    public void An_empty_purse_funds_nothing_and_leaves_every_target_short()
    {
        var plan = UnderfundedFunding.Plan(Three, purseCents: 0);

        Assert.Empty(plan.Funded);
        Assert.Equal(Three.Select(t => new FundedCategory(t.CategoryId, t.Cents)), plan.LeftShort);
        Assert.Equal(0, plan.TotalCents);
    }

    [Fact]
    public void Targets_with_nothing_underfunded_are_neither_funded_nor_short()
    {
        var plan = UnderfundedFunding.Plan([new(A, M, 0), new(B, M, -500), new(C, M, 10_000)], purseCents: null);

        Assert.Equal([new FundedCategory(C, 10_000)], plan.Funded);
        Assert.Empty(plan.LeftShort);
    }

    [Fact]
    public void A_target_in_several_months_is_funded_in_the_order_given_and_added_up_per_category()
    {
        // Fund until next pay's shape (SPEC 4.6): A in two months, then B; the purse runs out in A's second month.
        var plan = UnderfundedFunding.Plan([new(A, M, 10_000), new(A, Next, 5_000), new(B, M, 2_000)], purseCents: 12_000);

        Assert.Equal([new(A, M, 10_000), new UnderfundedFunding.FundedPart(A, Next, 2_000)], plan.FundedParts);
        Assert.Equal([new(A, Next, 3_000), new UnderfundedFunding.FundedPart(B, M, 2_000)], plan.ShortParts);
        Assert.Equal([new FundedCategory(A, 12_000)], plan.Funded);
        Assert.Equal([new FundedCategory(A, 3_000), new FundedCategory(B, 2_000)], plan.LeftShort);
    }
}
