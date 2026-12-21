namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// SPEC 4.6: a hand allocation is never refused for want of money (owner, 1 December 2026); Unallocated may go below
/// zero and that figure is the warning. Fund underfunded by default still never takes Unallocated below zero, in the viewed
/// month or today's: its purse is the smaller of the two. Only by choice (<c>belowZero: true</c>, owner 3 December 2026) does
/// it go below zero; that is <see cref="FundBelowZeroTests"/>. Invented figures.
/// </summary>
public class AllocationLimitTests
{
    private static async Task<(FixedDateApp App, Guid Category)> WithIncome(long cents)
    {
        var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Everyday", openingCents: cents, asAt: "2026-12-01");
        return (app, await app.Category("Groceries"));
    }

    /// <summary>
    /// Today is in December. November: 100.00 opening balance, nothing allocated, 300.00 cash overspent in B, so
    /// December's Unallocated starts at -200.00 and November's at 100.00.
    /// </summary>
    private static async Task<FixedDateApp> WithTodaysUnallocatedNegative()
    {
        var app = new FixedDateApp("2026-12-10");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 10000, asAt: "2026-11-01");
        var b = await app.Category("B");
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -30000, categoryId = b });
        Assert.Equal(-20000, (await app.Month("2026-12")).Cents("unallocatedCents"));
        return app;
    }

    [Fact]
    public async Task Allocating_more_than_is_unallocated_is_saved_and_Unallocated_reads_below_zero()
    {
        var (app, groceries) = await WithIncome(50000);
        using var _ = app;
        await app.Allocate("2026-12", groceries, 20000);

        var month = await app.Api.Ok(app.Api.Put($"/api/budget/2026-12/categories/{groceries}", new { allocatedCents = 50001 }));

        Assert.Equal(50001, month.Figures(groceries).Cents("allocatedCents"));
        Assert.Equal(-1, month.Cents("unallocatedCents"));
        Assert.Equal(-1, (await app.Month("2026-12")).Cents("unallocatedCents"));
    }

    [Theory]
    [InlineData(1_000_000_000_001)]
    [InlineData(-1_000_000_000_001)]
    public async Task An_allocation_beyond_the_largest_amount_either_way_is_refused_and_nothing_changes(long cents)
    {
        var (app, groceries) = await WithIncome(50000);
        using var _ = app;
        await app.Allocate("2026-12", groceries, 20000);

        Assert.Equal("That amount is beyond the largest amount the app can hold.",
            await TestApi.Problem(await app.Api.Put($"/api/budget/2026-12/categories/{groceries}", new { allocatedCents = cents }), System.Net.HttpStatusCode.BadRequest));
        Assert.Equal(20000, (await app.Month("2026-12")).Figures(groceries).Cents("allocatedCents"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_move_that_would_take_either_sides_allocation_beyond_the_largest_amount_is_refused_and_nothing_changes(bool into)
    {
        // Security review of 21 December 2026: each side's result is bounded, as every other allocation write bounds it.
        var (app, groceries) = await WithIncome(50000);
        using var _ = app;
        await app.Allocate("2026-12", groceries, into ? 1_000_000_000_000 : -1_000_000_000_000);

        var move = into
            ? new { fromCategoryId = (Guid?)null, toCategoryId = (Guid?)groceries, amountCents = 1L }
            : new { fromCategoryId = (Guid?)groceries, toCategoryId = (Guid?)null, amountCents = 1L };
        Assert.Equal("This would take an allocation beyond the largest amount the app can hold.",
            await TestApi.Problem(await app.Api.Post("/api/budget/2026-12/moves", move), System.Net.HttpStatusCode.BadRequest));
        Assert.Equal(into ? 1_000_000_000_000 : -1_000_000_000_000, (await app.Month("2026-12")).Figures(groceries).Cents("allocatedCents"));
    }

    [Theory]
    [InlineData(1_000_000_000_000)]
    [InlineData(-1_000_000_000_000)]
    public async Task An_allocation_of_exactly_the_largest_amount_either_way_is_saved(long cents)
    {
        var (app, groceries) = await WithIncome(50000);
        using var _ = app;

        var month = await app.Api.Ok(app.Api.Put($"/api/budget/2026-12/categories/{groceries}", new { allocatedCents = cents }));

        Assert.Equal(cents, month.Figures(groceries).Cents("allocatedCents"));
    }

    [Fact]
    public async Task Allocating_exactly_what_is_unallocated_succeeds()
    {
        var (app, groceries) = await WithIncome(50000);
        using var _ = app;

        var month = await app.Api.Ok(app.Api.Put($"/api/budget/2026-12/categories/{groceries}", new { allocatedCents = 50000 }));

        Assert.Equal(0, month.Cents("unallocatedCents"));
    }

    [Fact]
    public async Task Allocating_to_next_month_from_this_months_money_succeeds_and_reduces_this_month()
    {
        var (app, groceries) = await WithIncome(50000);
        using var _ = app;

        await app.Allocate("2027-01", groceries, 40000);

        Assert.Equal(10000, (await app.Month("2026-12")).Cents("unallocatedCents"));
        Assert.Equal(10000, (await app.Month("2027-01")).Cents("unallocatedCents"));
    }

    [Fact]
    public async Task Allocating_to_next_month_more_than_is_in_hand_is_saved_and_takes_this_month_below_zero()
    {
        var (app, groceries) = await WithIncome(50000);
        using var _ = app;
        await app.Allocate("2026-12", groceries, 30000);

        await app.Api.Ok(app.Api.Put($"/api/budget/2027-01/categories/{groceries}", new { allocatedCents = 30000 }));

        Assert.Equal(30000, (await app.Month("2027-01")).Figures(groceries).Cents("allocatedCents"));
        Assert.Equal(-10000, (await app.Month("2026-12")).Cents("unallocatedCents"));
    }

    [Fact]
    public async Task An_allocation_is_saved_in_todays_month_and_an_earlier_one_while_todays_Unallocated_is_already_negative()
    {
        using var app = await WithTodaysUnallocatedNegative();
        var groceries = await app.Category("Groceries");

        var december = await app.Api.Ok(app.Api.Put($"/api/budget/2026-12/categories/{groceries}", new { allocatedCents = 200 }));
        var november = await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{groceries}", new { allocatedCents = 200 }));

        Assert.Equal(-20200, december.Cents("unallocatedCents"));
        // November's own 200.00, and December's 200.00 drawn from it because December has no income of its own.
        Assert.Equal(9600, november.Cents("unallocatedCents"));
        Assert.Equal(-20400, (await app.Month("2026-12")).Cents("unallocatedCents"));
    }

    [Fact]
    public async Task Fund_underfunded_on_a_past_month_never_takes_todays_Unallocated_below_zero()
    {
        // Today is in December. November: 1,000.00 income, nothing allocated, 300.00 cash overspent in B.
        using var app = new FixedDateApp("2026-12-10");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-11-01");
        var a = await app.Category("A");
        var b = await app.Category("B");
        await app.SetNeed(a, "monthly", 100000);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -30000, categoryId = b });

        var result = await app.Api.Ok(app.Api.Post("/api/budget/2026-11/fund-underfunded", new { }));

        Assert.Equal(70000, result.Cents("allocatedCents"));
        Assert.Equal(30000, result.GetProperty("leftShort")[0].Cents("amountCents"));
        Assert.Equal(0, (await app.Month("2026-12")).Cents("unallocatedCents"));
    }

    [Fact]
    public async Task Fund_underfunded_on_the_current_month_funds_up_to_its_Unallocated()
    {
        var (app, groceries) = await WithIncome(50000);
        using var _ = app;
        await app.SetNeed(groceries, "monthly", 80000);

        var result = await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-underfunded", new { }));

        Assert.Equal(50000, result.Cents("allocatedCents"));
        Assert.Equal(0, result.GetProperty("month").Cents("unallocatedCents"));
    }

    [Fact]
    public async Task Fund_underfunded_hands_out_nothing_while_Unallocated_is_already_negative_and_reports_all_of_it_left_short()
    {
        using var app = await WithTodaysUnallocatedNegative();
        var groceries = await app.Category("Groceries");
        await app.SetNeed(groceries, "monthly", 5000);

        var result = await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-underfunded", new { }));

        Assert.Equal(0, result.Cents("allocatedCents"));
        var shortfall = result.GetProperty("leftShort").EnumerateArray().Single(s => s.GetProperty("categoryId").GetGuid() == groceries);
        Assert.Equal(5000, shortfall.Cents("amountCents"));
        Assert.Equal(-20000, (await app.Month("2026-12")).Cents("unallocatedCents"));
    }

    [Fact]
    public async Task Fund_underfunded_on_a_past_month_with_money_in_hand_hands_out_nothing_while_todays_Unallocated_is_negative()
    {
        // November's Unallocated is 100.00 and December's (today's) -200.00: the purse is the smaller, so nothing.
        using var app = await WithTodaysUnallocatedNegative();
        Assert.Equal(10000, (await app.Month("2026-11")).Cents("unallocatedCents"));
        var rates = await app.Category("Rates");
        await app.SetNeed(rates, "monthly", 5000);

        var result = await app.Api.Ok(app.Api.Post("/api/budget/2026-11/fund-underfunded", new { }));

        Assert.Equal(0, result.Cents("allocatedCents"));
        Assert.Empty(result.GetProperty("funded").EnumerateArray());
        var shortfall = result.GetProperty("leftShort").EnumerateArray().Single(s => s.GetProperty("categoryId").GetGuid() == rates);
        Assert.Equal(5000, shortfall.Cents("amountCents"));
        Assert.Equal(0, (await app.Month("2026-11")).Figures(rates).Cents("allocatedCents"));
        Assert.Equal(-20000, (await app.Month("2026-12")).Cents("unallocatedCents"));
    }

    [Fact]
    public async Task Raising_and_lowering_are_both_saved_while_Unallocated_is_negative()
    {
        var (app, groceries) = await WithIncome(50000);
        using var _ = app;
        await app.Allocate("2026-12", groceries, 50000);
        var cash = (await app.Api.Get("/api/accounts")).EnumerateArray().Single().Id();
        // Correcting the opening balance down leaves more allocated than the money held.
        var opening = (await app.Api.Transactions(cash)).EnumerateArray().Single();
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{opening.Id()}", new { amountCents = 30000 }));
        Assert.Equal(-20000, (await app.Month("2026-12")).Cents("unallocatedCents"));

        var raised = await app.Api.Ok(app.Api.Put($"/api/budget/2026-12/categories/{groceries}", new { allocatedCents = 50001 }));
        Assert.Equal(-20001, raised.Cents("unallocatedCents"));
        var lowered = await app.Api.Ok(app.Api.Put($"/api/budget/2026-12/categories/{groceries}", new { allocatedCents = 45000 }));

        Assert.Equal(-15000, lowered.Cents("unallocatedCents"));
    }
}
