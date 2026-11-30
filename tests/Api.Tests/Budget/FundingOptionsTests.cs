using System.Text.Json;

namespace Budgeting.Api.Tests.Budget;

/// <summary>The quick funding options of a leaf category: what each would set the month's allocation to (brief 5.4).</summary>
public class FundingOptionsTests
{
    /// <summary>Groceries needs 400.00 a month. Allocated 300, 400, 500 and spent 100, 200, 600 in September to November.</summary>
    private static async Task<Guid> ThreeMonthsOfGroceries(FixedDateApp app)
    {
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-09-01");
        var groceries = await app.Category("Groceries");
        await app.SetNeed(groceries, "monthly", 40000);
        foreach (var (month, allocated, spent) in new[] { ("2026-09", 30000, 10000), ("2026-10", 40000, 20000), ("2026-11", 50000, 60000) })
        {
            await app.Allocate(month, groceries, allocated);
            await app.Api.CreateTransaction(new { accountId = cash, date = month + "-15", amountCents = -spent, categoryId = groceries });
        }
        return groceries;
    }

    private static JsonElement Funding(JsonElement month, Guid category) => month.CategoryIn(category).GetProperty("funding");

    [Fact]
    public async Task Last_month_and_the_three_month_averages_come_from_the_months_before_the_one_viewed()
    {
        using var app = new FixedDateApp("2026-12-10");
        var groceries = await ThreeMonthsOfGroceries(app);

        var funding = Funding(await app.Month("2026-12"), groceries);

        Assert.Equal(50000, funding.Cents("lastMonthAllocatedCents"));
        Assert.Equal(60000, funding.Cents("lastMonthSpentCents"));
        Assert.Equal(40000, funding.Cents("averageAllocatedCents"));
        Assert.Equal(30000, funding.Cents("averageSpentCents"));
        Assert.Equal(3, funding.GetProperty("averageMonths").GetInt32());
    }

    [Fact]
    public async Task Funding_to_needed_adds_what_is_underfunded_and_trimming_takes_back_what_is_over()
    {
        using var app = new FixedDateApp("2026-12-10");
        var groceries = await ThreeMonthsOfGroceries(app);
        // 300.00 is left over from November, so December's top-up need is 100.00.
        await app.Allocate("2026-12", groceries, 4000);

        var short_ = Funding(await app.Month("2026-12"), groceries);
        Assert.Equal(10000, short_.Cents("toNeededCents"));
        Assert.Equal(0, short_.Cents("overfundedCents"));

        await app.Allocate("2026-12", groceries, 25000);
        var over = Funding(await app.Month("2026-12"), groceries);
        Assert.Equal(25000, over.Cents("toNeededCents"));
        Assert.Equal(15000, over.Cents("overfundedCents"));
    }

    [Fact]
    public async Task The_averages_never_reach_back_before_the_budgets_first_month()
    {
        using var app = new FixedDateApp("2026-12-10");
        var groceries = await ThreeMonthsOfGroceries(app);

        var first = Funding(await app.Month("2026-09"), groceries);
        Assert.Equal(JsonValueKind.Null, first.GetProperty("lastMonthAllocatedCents").ValueKind);
        Assert.Equal(JsonValueKind.Null, first.GetProperty("averageSpentCents").ValueKind);
        Assert.Equal(0, first.GetProperty("averageMonths").GetInt32());

        var second = Funding(await app.Month("2026-10"), groceries);
        Assert.Equal(30000, second.Cents("averageAllocatedCents"));
        Assert.Equal(10000, second.Cents("averageSpentCents"));
        Assert.Equal(1, second.GetProperty("averageMonths").GetInt32());
    }

    [Fact]
    public async Task A_refund_month_counts_as_nothing_spent_and_a_category_with_no_need_is_never_overfunded()
    {
        using var app = new FixedDateApp("2026-12-10");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000000, asAt: "2026-11-01");
        var gifts = await app.Category("Gifts");
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-20", amountCents = 5000, categoryId = gifts });
        await app.Allocate("2026-12", gifts, 9000);

        var funding = Funding(await app.Month("2026-12"), gifts);

        Assert.Equal(0, funding.Cents("lastMonthSpentCents"));
        Assert.Equal(0, funding.Cents("overfundedCents"));
        Assert.Equal(9000, funding.Cents("toNeededCents"));
    }

    [Fact]
    public async Task A_category_that_holds_line_items_has_no_funding_options_of_its_own()
    {
        using var app = new FixedDateApp("2026-12-10");
        var group = await app.Api.CreateGroup("Bills");
        var utilities = await app.Api.CreateCategory(group, "Utilities");
        var power = await app.Api.CreateCategory(group, "Power", utilities);

        var month = await app.Month("2026-12");

        Assert.Equal(JsonValueKind.Null, month.CategoryIn(utilities).GetProperty("funding").ValueKind);
        Assert.Equal(JsonValueKind.Object, month.CategoryIn(power).GetProperty("funding").ValueKind);
    }
}
