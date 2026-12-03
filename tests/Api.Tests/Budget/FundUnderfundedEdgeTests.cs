using System.Net;
using System.Text.Json;
using Budgeting.Api.Logging;
using Budgeting.Api.Tests.Undo;
using Budgeting.Api.Undo;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// Edges of fund underfunded (docs/SPEC.md 4.6) not covered by <see cref="FundBelowZeroTests"/> and
/// <see cref="FundFromCategoryTests"/>: what <c>belowZero</c> binds from, a parent named with <c>belowZero</c>, and from a
/// category: a stale undo, the source's bound and a second press. All names and figures are invented.
/// </summary>
public class FundUnderfundedEdgeTests
{
    private static List<(Guid, long)> Pairs(JsonElement list) =>
        list.EnumerateArray().Select(f => (f.GetProperty("categoryId").GetGuid(), f.Cents("amountCents"))).ToList();

    // ---- Below zero ----

    public static TheoryData<object> NotABoolean => new() { "true", 1 };

    [Theory]
    [MemberData(nameof(NotABoolean))]
    public async Task Below_zero_that_is_not_a_boolean_is_refused_with_the_bind_words_and_nothing_is_funded(object belowZero)
    {
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Everyday", openingCents: 10_000, asAt: "2026-12-01");
        var rent = await app.Category("Rent");
        await app.SetNeed(rent, "monthly", 40_000);

        var response = await app.Api.Post("/api/budget/2026-12/fund-underfunded", new { belowZero });

        Assert.Equal(RequestLog.UnreadableDetail, await TestApi.Problem(response, HttpStatusCode.BadRequest));
        Assert.Equal(0, (await app.Month("2026-12")).Figures(rent).Cents("allocatedCents"));
    }

    [Fact]
    public async Task Below_zero_with_a_parent_in_category_ids_funds_each_of_its_line_items_in_full()
    {
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Everyday", openingCents: 10_000, asAt: "2026-12-01");
        var group = await app.Api.CreateGroup("Home");
        var house = await app.Api.CreateCategory(group, "House");
        var repairs = await app.Api.CreateCategory(group, "Repairs", parentId: house);
        var garden = await app.Api.CreateCategory(group, "Garden", parentId: house);
        var phone = await app.Category("Phone");
        await app.SetNeed(repairs, "monthly", 30_000);
        await app.SetNeed(garden, "monthly", 5_000);
        await app.SetNeed(phone, "monthly", 2_000);

        var result = await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-underfunded", new { categoryIds = new[] { house }, belowZero = true }));

        Assert.Equal([(repairs, 30_000L), (garden, 5_000L)], Pairs(result.GetProperty("funded")));
        Assert.Empty(result.GetProperty("leftShort").EnumerateArray());
        var month = result.GetProperty("month");
        Assert.Equal(-25_000, month.Cents("unallocatedCents"));
        Assert.Equal(0, month.Figures(phone).Cents("allocatedCents"));
    }

    // ---- From a category ----

    /// <summary>500.00 in the bank; Holiday (no need) holds 300.00; Rent needs 200.00 and Power 150.00.</summary>
    private static async Task<(FixedDateApp App, Guid Holiday, Guid Rent, Guid Power)> HouseholdAsync()
    {
        var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Everyday", openingCents: 50_000, asAt: "2026-12-01");
        var holiday = await app.Category("Holiday");
        var rent = await app.Category("Rent");
        var power = await app.Category("Power");
        await app.SetNeed(rent, "monthly", 20_000);
        await app.SetNeed(power, "monthly", 15_000);
        await app.Allocate("2026-12", holiday, 30_000);
        return (app, holiday, rent, power);
    }

    private static Task<HttpResponseMessage> FundFrom(TestApi api, Guid from, object? categoryIds = null, string month = "2026-12") =>
        api.Post($"/api/budget/{month}/fund-underfunded", new { fromCategoryId = from, categoryIds });

    [Fact]
    public async Task A_later_change_to_the_source_makes_the_undo_stale_and_nothing_changes()
    {
        using var app = new UndoApp();
        var (_, food) = await app.HouseholdAsync(openingCents: 100_000);
        var savings = await app.Api.NewCategory("Savings pot");
        await app.Api.Ok(app.Api.Put($"/api/categories/{food}/need", new { kind = "monthly", amountCents = 40_000 }));
        await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{savings}", new { allocatedCents = 90_000 }));
        var step = UndoApp.StepOf(await app.Api.Ok(FundFrom(app.Api, savings, month: "2026-11")));
        // Only the source changes afterwards; the funded category is as the step left it.
        await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{savings}", new { allocatedCents = 45_000 }));
        var before = await app.StateAsync();

        Assert.Equal("This was changed afterwards, so it cannot be undone.",
            await UndoApp.Refused(await app.UndoResponse(step), HttpStatusCode.Conflict, UndoService.StaleCode));
        Assert.Equal(before, await app.StateAsync());
    }

    [Fact]
    public async Task Taking_from_a_source_whose_allocation_would_go_beyond_the_largest_amount_is_refused_and_nothing_changes()
    {
        // October and November each hold the largest allocation and December takes the largest away, so December still
        // holds 10,000,000,000.00 with nothing needed: all of it is spare. Taking 50.00 of it for Rent would put December's
        // allocation 50.00 beyond the bound.
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Everyday", openingCents: 10_000, asAt: "2026-10-01");
        var vault = await app.Category("Vault");
        var rent = await app.Category("Rent");
        await app.Allocate("2026-10", vault, 1_000_000_000_000);
        await app.Allocate("2026-11", vault, 1_000_000_000_000);
        await app.Allocate("2026-12", vault, -1_000_000_000_000);
        await app.SetNeed(rent, "monthly", 5_000);
        var before = await app.Month("2026-12");
        Assert.True(before.CategoryIn(vault).GetProperty("funding").Cents("spareCents") >= 5_000);

        var detail = await TestApi.Problem(await FundFrom(app.Api, vault), HttpStatusCode.BadRequest);

        Assert.Equal("This would take an allocation beyond the largest amount the app can hold.", detail);
        Assert.Equal(before.GetRawText(), (await app.Month("2026-12")).GetRawText());
    }

    [Fact]
    public async Task A_second_press_after_a_partial_take_funds_only_what_is_still_spare_and_a_third_funds_nothing()
    {
        var (app, holiday, rent, power) = await HouseholdAsync();
        using var _ = app;

        var first = await app.Api.Ok(FundFrom(app.Api, holiday, categoryIds: new[] { rent }));
        Assert.Equal([(rent, 20_000L)], Pairs(first.GetProperty("funded")));
        Assert.Equal(10_000, first.GetProperty("month").Figures(holiday).Cents("allocatedCents"));

        var second = await app.Api.Ok(FundFrom(app.Api, holiday));
        Assert.Equal([(power, 10_000L)], Pairs(second.GetProperty("funded")));
        Assert.Equal([(power, 5_000L)], Pairs(second.GetProperty("leftShort")));
        Assert.Equal(0, second.GetProperty("month").Figures(holiday).Cents("allocatedCents"));

        var third = await app.Api.Ok(FundFrom(app.Api, holiday));
        Assert.Equal(0, third.Cents("allocatedCents"));
        Assert.Empty(third.GetProperty("funded").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, third.GetProperty("undoStepId").ValueKind);
        var month = third.GetProperty("month");
        Assert.Equal((0L, 20_000L, 10_000L), (month.Figures(holiday).Cents("allocatedCents"), month.Figures(rent).Cents("allocatedCents"), month.Figures(power).Cents("allocatedCents")));
    }

    // ---- Which months hold it back ----

    [Fact]
    public async Task Funding_a_past_month_is_held_to_the_lowest_Unallocated_of_every_month_from_it_to_today()
    {
        // Owner, 3 December 2026: 1,000.00 in the bank in September and 300.00 overspent on Repairs there, which comes off
        // October's Unallocated and later ones; 100.00 more in November. September holds 1,000.00 unallocated, October 700.00,
        // today's November 800.00. Rent needs 900.00 in September: the press takes the lowest of the three, 700.00, which
        // leaves October at 0.00. (Until 3 December 2026 it took the smaller of September's and today's, 800.00, and left
        // October 100.00 below zero.)
        using var app = new FixedDateApp("2026-11-20");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-09-01");
        var repairs = await app.Category("Repairs");
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-09-15", amountCents = -30_000, categoryId = repairs });
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = 10_000, payeeName = "Bonus", isIncome = true });
        var rent = await app.Category("Rent");
        await app.SetNeed(rent, "monthly", 90_000);
        Assert.Equal((100_000L, 70_000L, 80_000L), await UnallocatedAsync(app));
        // The read's figure comes from the same purse.
        Assert.Equal(70_000, (await app.Month("2026-09")).GetProperty("fund").Cents("fromUnallocatedCents"));

        var result = await app.Api.Ok(app.Api.Post("/api/budget/2026-09/fund-underfunded", new { categoryIds = new[] { rent } }));

        Assert.Equal([(rent, 70_000L)], Pairs(result.GetProperty("funded")));
        Assert.Equal([(rent, 20_000L)], Pairs(result.GetProperty("leftShort")));
        Assert.Equal((30_000L, 0L, 10_000L), await UnallocatedAsync(app));
    }

    [Fact]
    public async Task Funding_a_later_month_is_held_to_the_lowest_Unallocated_of_every_month_from_today_to_it()
    {
        // Today November; 800.00 in the bank, 300.00 overspent on Repairs in November (it comes off December's Unallocated and
        // later ones) and 200.00 income in January. November holds 800.00 unallocated, December 500.00, January 700.00. Rent
        // needs 900.00 in January: the press takes the lowest, December's 500.00 (until 3 December 2026, the smaller of
        // January's and today's, 700.00, which left December 200.00 below zero).
        using var app = new FixedDateApp("2026-11-20");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 80_000, asAt: "2026-11-01");
        var repairs = await app.Category("Repairs");
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = -30_000, categoryId = repairs });
        await app.Api.CreateTransaction(new { accountId = cash, date = "2027-01-05", amountCents = 20_000, payeeName = "Bonus", isIncome = true });
        var rent = await app.Category("Rent");
        await app.SetNeed(rent, "monthly", 90_000);
        Assert.Equal((80_000L, 50_000L, 70_000L), ((await app.Month("2026-11")).Cents("unallocatedCents"),
            (await app.Month("2026-12")).Cents("unallocatedCents"), (await app.Month("2027-01")).Cents("unallocatedCents")));
        Assert.Equal(50_000, (await app.Month("2027-01")).GetProperty("fund").Cents("fromUnallocatedCents"));

        var result = await app.Api.Ok(app.Api.Post("/api/budget/2027-01/fund-underfunded", new { categoryIds = new[] { rent } }));

        Assert.Equal([(rent, 50_000L)], Pairs(result.GetProperty("funded")));
        foreach (var m in new[] { "2026-11", "2026-12", "2027-01" })
            Assert.True((await app.Month(m)).Cents("unallocatedCents") >= 0, m);
    }

    /// <summary>Unallocated in September, October and November 2026.</summary>
    private static async Task<(long, long, long)> UnallocatedAsync(FixedDateApp app) =>
        ((await app.Month("2026-09")).Cents("unallocatedCents"), (await app.Month("2026-10")).Cents("unallocatedCents"),
            (await app.Month("2026-11")).Cents("unallocatedCents"));
}
