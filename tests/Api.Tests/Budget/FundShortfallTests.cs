using System.Text.Json;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// The Fund shortfall option (owner, 2 December 2026; docs/SPEC.md 4.9, "Funding options"): it sets the allocation to
/// add the larger of what the need still asks this month and what the category is overspent by, so afterwards the
/// month's need is met and Available is not below zero. Invented figures.
/// </summary>
public class FundShortfallTests
{
    private static JsonElement Figures(JsonElement month, Guid id) => month.Figures(id);
    private static long Shortfall(JsonElement month, Guid id) => month.CategoryIn(id).GetProperty("funding").Cents("toCoverShortfallCents");

    private static async Task<(FixedDateApp App, Guid Cash)> Household(string asAt = "2026-12-01")
    {
        var app = new FixedDateApp("2026-12-10");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: asAt);
        return (app, cash);
    }

    private static Task Spend(FixedDateApp app, Guid account, string date, long cents, Guid category) =>
        app.Api.CreateTransaction(new { accountId = account, date, amountCents = -cents, categoryId = category });

    [Fact]
    public async Task With_a_need_and_no_overspending_it_adds_what_the_need_still_asks()
    {
        var (app, _) = await Household();
        using var _ = app;
        var groceries = await app.Category("Groceries");
        await app.SetNeed(groceries, "monthly", 40_000);
        await app.Allocate("2026-12", groceries, 10_000);

        var month = await app.Month("2026-12");

        Assert.Equal(30_000, Figures(month, groceries).Cents("underfundedCents"));
        Assert.Equal(40_000, Shortfall(month, groceries));
    }

    [Fact]
    public async Task With_overspending_and_no_need_it_adds_the_overspend()
    {
        var (app, cash) = await Household();
        using var _ = app;
        var gifts = await app.Category("Gifts");
        await Spend(app, cash, "2026-12-05", 5_000, gifts);

        Assert.Equal(5_000, Shortfall(await app.Month("2026-12"), gifts));
    }

    [Fact]
    public async Task With_both_it_adds_the_larger_so_the_need_is_met_and_Available_is_not_below_zero()
    {
        // Need 200.00, allocated 100.00, spent 250.00: the need asks 100.00 more, the overspend is 150.00, so it adds 150.00.
        var (app, cash) = await Household();
        using var _ = app;
        var dining = await app.Category("Dining");
        await app.SetNeed(dining, "monthly", 20_000);
        await app.Allocate("2026-12", dining, 10_000);
        await Spend(app, cash, "2026-12-05", 25_000, dining);

        var before = await app.Month("2026-12");
        Assert.Equal(10_000, Figures(before, dining).Cents("underfundedCents"));
        Assert.Equal(-15_000, Figures(before, dining).Cents("availableCents"));
        Assert.Equal(25_000, Shortfall(before, dining));

        await app.Allocate("2026-12", dining, Shortfall(before, dining));

        var after = await app.Month("2026-12");
        Assert.Equal(0, Figures(after, dining).Cents("underfundedCents"));
        Assert.Equal(0, Figures(after, dining).Cents("availableCents"));
    }

    [Fact]
    public async Task With_neither_it_sets_the_allocation_it_already_has_so_it_adds_nothing()
    {
        var (app, _) = await Household();
        using var _ = app;
        var spare = await app.Category("Spare");
        await app.Allocate("2026-12", spare, 2_000);

        Assert.Equal(2_000, Shortfall(await app.Month("2026-12"), spare));
    }

    [Fact]
    public async Task A_past_months_figure_reads_that_months_overspending()
    {
        var (app, cash) = await Household(asAt: "2026-11-01");
        using var _ = app;
        var fuel = await app.Category("Fuel");
        await Spend(app, cash, "2026-11-20", 7_000, fuel);

        Assert.Equal(7_000, Shortfall(await app.Month("2026-11"), fuel));
        Assert.Equal(0, Shortfall(await app.Month("2026-12"), fuel));
    }

    [Fact]
    public async Task A_line_item_has_its_own_figure_and_its_parent_has_no_options()
    {
        var (app, cash) = await Household();
        using var _ = app;
        var group = await app.Api.CreateGroup("Bills");
        var utilities = await app.Api.CreateCategory(group, "Utilities");
        var power = await app.Api.CreateCategory(group, "Power", utilities);
        await Spend(app, cash, "2026-12-05", 3_000, power);

        var month = await app.Month("2026-12");

        Assert.Equal(3_000, Shortfall(month, power));
        Assert.Equal(JsonValueKind.Null, month.CategoryIn(utilities).GetProperty("funding").ValueKind);
    }

    [Fact]
    public async Task Cash_overspending_is_covered_and_comes_off_nothing_next_month()
    {
        var (app, cash) = await Household();
        using var _ = app;
        var dining = await app.Category("Dining");
        await Spend(app, cash, "2026-12-05", 8_000, dining);
        var before = await app.Month("2026-12");
        Assert.Equal(8_000, Figures(before, dining).Cents("cashOverspentCents"));

        await app.Allocate("2026-12", dining, Shortfall(before, dining));

        var after = await app.Month("2026-12");
        Assert.Equal(0, Figures(after, dining).Cents("availableCents"));
        Assert.Equal(0, Figures(after, dining).Cents("cashOverspentCents"));
    }

    [Fact]
    public async Task Card_overspending_reads_as_negative_Available_and_covering_it_moves_the_whole_spend_to_the_cards_payment_category()
    {
        var (app, _) = await Household();
        using var _ = app;
        var card = await app.Api.CreateAccount("Visa", group: "credit", openingCents: 0, asAt: "2026-12-01");
        var dining = await app.Category("Dining");
        await Spend(app, card, "2026-12-05", 8_000, dining);

        var before = await app.Month("2026-12");
        // Debt, not cash (SPEC 2.4): Available reads -80.00 and all of it is credit overspending.
        Assert.Equal(-8_000, Figures(before, dining).Cents("availableCents"));
        Assert.Equal(8_000, Figures(before, dining).Cents("creditOverspentCents"));
        Assert.Equal(0, Figures(before, dining).Cents("cashOverspentCents"));
        Assert.Equal(8_000, Shortfall(before, dining));
        var payment = before.AllCategories().Single(c => c.Str("name") == "Visa" && c.Str("kind") == "cardPayment").Id();
        Assert.Equal(0, Figures(before, payment).Cents("availableCents"));

        await app.Allocate("2026-12", dining, Shortfall(before, dining));

        var after = await app.Month("2026-12");
        Assert.Equal(0, Figures(after, dining).Cents("availableCents"));
        Assert.Equal(0, Figures(after, dining).Cents("creditOverspentCents"));
        Assert.Equal(8_000, Figures(after, payment).Cents("availableCents"));
    }
}
